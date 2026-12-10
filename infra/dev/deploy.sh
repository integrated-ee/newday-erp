#!/usr/bin/env bash
# Deploys or updates the whole dev environment (idempotent). Run by a person with Owner on the subscription
# (it creates role assignments); routine app releases go through .github/workflows/deploy-dev.yml instead.
#
#   infra/dev/deploy.sh                     keep the images that are running (build them on first deploy)
#   SERVER_IMAGE=... WEB_IMAGE=... infra/dev/deploy.sh
#
# Steps: base resources (vault, network, registry) -> secrets in Key Vault (generated once, never printed)
# -> everything else (PostgreSQL, apps, schedule, DNS, certificates) -> migrations and rollout (release.sh).
# Needs az (signed in), bash, openssl; Docker only when no image is deployed yet.
set -euo pipefail
export MSYS_NO_PATHCONV=1  # Git Bash on Windows: keep /subscriptions/... scopes as they are

. "$(dirname "$0")/../env.sh"  # the environment's identifiers: infra/.env or the environment (#654)
sub="$AZURE_SUBSCRIPTION_ID"
location="swedencentral"
rg="rg-newdayerp-dev"
here="$(cd "$(dirname "$0")" && (pwd -W 2>/dev/null || pwd))"  # pwd -W: a Windows path in Git Bash
az_() { az "$@" --subscription "$sub"; }
# Container app start/stop: ARM actions (the az CLI has no command for them).
app_action() { az rest --method post -o none   --url "https://management.azure.com/subscriptions/$sub/resourceGroups/$rg/providers/Microsoft.App/containerApps/$1/$2?api-version=2024-03-01"; }

# main.bicepparam reads these two from the environment when az compiles it.
: "${NEWDAY_ALERT_EMAIL:?Set NEWDAY_ALERT_EMAIL (infra/env.example): budget and kill-switch alerts go there}"
export NEWDAY_ALERT_EMAIL NEWDAY_DEPLOYER_PRINCIPAL_ID="${NEWDAY_DEPLOYER_PRINCIPAL_ID:-}"
[ -n "$NEWDAY_DEPLOYER_PRINCIPAL_ID" ] \
  || echo "NEWDAY_DEPLOYER_PRINCIPAL_ID is empty: this deployment assigns no GitHub deploy rights (existing ones stay)." >&2

deploy() {
  az_ deployment sub create -l "$location" -n "newdayerp-dev-$(date +%Y%m%d%H%M%S)" \
    -f "$here/main.bicep" -p "$here/main.bicepparam" -p budgetStartDate="$(date +%Y-%m-01)" "$@" -o none
}

# 1. Base: resource groups, guard, budget, vault, network, registry, the apps' identity.
echo "== base" >&2
deploy -p deployApps=false

vault="$(az_ keyvault list -g "$rg" --query "[0].name" -o tsv)"
vault_id="$(az_ keyvault show -n "$vault" --query id -o tsv)"

# 2. Secrets. The person deploying gets secret and certificate officer rights on this vault only.
me="$(az ad signed-in-user show --query id -o tsv)"
for role in "Key Vault Secrets Officer" "Key Vault Certificates Officer"; do
  if [ -z "$(az role assignment list --assignee "$me" --scope "$vault_id" --role "$role" --query "[0].id" -o tsv)" ]; then
    az role assignment create --assignee-object-id "$me" --assignee-principal-type User --scope "$vault_id" --role "$role" -o none
  fi
done

retry() { for i in $(seq 1 30); do "$@" && return 0; sleep 10; done; return 1; }  # role assignments take a while

work="$(cd "$(mktemp -d)" && (pwd -W 2>/dev/null || pwd))"
trap 'rm -rf "$work"' EXIT

ensure_secret() {
  local name="$1"
  if ! retry az keyvault secret list --vault-name "$vault" --query "[?name=='$name'].name" -o tsv > "$work/found"; then
    echo "Cannot list secrets in $vault" >&2; exit 1
  fi
  if [ ! -s "$work/found" ]; then
    # 32 random characters from [A-Za-z0-9]: safe in connection strings and forms. Never printed.
    openssl rand -base64 48 | tr -dc 'A-Za-z0-9' | head -c 32 > "$work/value"
    az keyvault secret set --vault-name "$vault" -n "$name" --file "$work/value" --encoding utf-8 -o none
    rm -f "$work/value"
    echo "created secret $name" >&2
  fi
}

ensure_certificate() {
  local name="$1" usage="$2"
  if ! retry az keyvault certificate list --vault-name "$vault" --query "[?name=='$name'].name" -o tsv > "$work/found"; then
    echo "Cannot list certificates in $vault" >&2; exit 1
  fi
  if [ ! -s "$work/found" ]; then
    cat > "$work/policy.json" <<EOF
{
  "issuerParameters": { "name": "Self" },
  "keyProperties": { "exportable": true, "keyType": "RSA", "keySize": 2048, "reuseKey": false },
  "secretProperties": { "contentType": "application/x-pkcs12" },
  "x509CertificateProperties": {
    "subject": "CN=New Day dev token service ($name)",
    "keyUsage": [ "$usage" ],
    "validityInMonths": 24
  },
  "lifetimeActions": [ { "trigger": { "daysBeforeExpiry": 30 }, "action": { "actionType": "EmailContacts" } } ]
}
EOF
    az keyvault certificate create --vault-name "$vault" -n "$name" -p @"$work/policy.json" -o none
    echo "created certificate $name" >&2
  fi
}

echo "== secrets in $vault" >&2
ensure_secret db-owner-password
ensure_secret db-app-password
ensure_secret identity-dev-password-admin
ensure_secret identity-dev-password-accountant
ensure_certificate identity-signing digitalSignature
ensure_certificate identity-encryption keyEncipherment

# 3. Images. Bicep keeps the running ones (the server must not run new code before its migration);
# release.sh then migrates and switches to SERVER_IMAGE/WEB_IMAGE if given. On the first deploy nothing
# runs yet: build the images from this working tree.
# Lists fail loudly (set -e); only a truly absent app gives an empty answer.
current_image() { az_ containerapp list -g "$rg" --query "[?name=='$1'].properties.template.containers[0].image | [0]" -o tsv; }
running_server="$(current_image server)"
running_web="$(current_image web)"
if [ -z "$running_server" ] || [ -z "$running_web" ]; then
  if [ -z "${SERVER_IMAGE:-}" ] || [ -z "${WEB_IMAGE:-}" ]; then
    echo "== building images" >&2
    mapfile -t built < <("$here/build-images.sh" "$(git -C "$here" rev-parse --short=12 HEAD)")
    SERVER_IMAGE="${SERVER_IMAGE:-${built[0]}}"
    WEB_IMAGE="${WEB_IMAGE:-${built[1]}}"
  fi
  running_server="${running_server:-$SERVER_IMAGE}"
  running_web="${running_web:-$WEB_IMAGE}"
fi
server_image="${SERVER_IMAGE:-$running_server}"
web_image="${WEB_IMAGE:-$running_web}"

# 4. Everything else. Managed certificates are issued once; later deployments bind the existing ones.
# A failed check is an error: guessing "none" would unbind the domains while they are certified again.
count=0
if [ -n "$(az_ containerapp env list -g "$rg" --query "[?name=='cae-newdayerp-dev'].name" -o tsv)" ]; then
  count="$(az_ containerapp env certificate list -g "$rg" -n cae-newdayerp-dev --managed-certificates-only \
    --query "length([?name=='mc-api-dev' || name=='mc-app-dev'])" -o tsv)"
fi
certs_exist=false; [ "$count" = "2" ] && certs_exist=true
# PostgreSQL image for the container fallback: copied once into the dev registry (no Docker Hub pulls at
# runtime) and pinned by digest, so it changes only when someone re-imports it on purpose.
registry="$(az_ acr list -g "$rg" --query "[0].name" -o tsv)"
login_server="$(az_ acr show -n "$registry" --query loginServer -o tsv)"
if [ -z "$(az_ acr repository list -n "$registry" --query "[?@=='postgres']" -o tsv)" ]; then
  az_ acr import -n "$registry" --source docker.io/library/postgres:17 --image postgres:17 -o none
fi
postgres_image="$login_server/postgres@$(az_ acr repository show -n "$registry" --image postgres:17 --query digest -o tsv)"

# Two PostgreSQL containers must never share the data directory: a template change starts a new revision
# before the old one stops, so stop the database first (release.sh starts it again).
if [ "$(az_ containerapp list -g "$rg" --query "[?name=='postgres'].properties.runningStatus | [0]" -o tsv)" = "Running" ]; then
  echo "== stopping the postgres container app for the update" >&2
  app_action postgres stop
fi

echo "== apps (running server $running_server, web $running_web; certificates exist: $certs_exist)" >&2
deploy -p serverImage="$running_server" -p webImage="$running_web" -p certificatesExist="$certs_exist" \
  -p postgresImage="$postgres_image"

# 5. Migrations and rollout of the requested images.
echo "== release (server $server_image, web $web_image)" >&2
"$here/release.sh" "$server_image" "$web_image"
