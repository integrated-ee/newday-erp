#!/usr/bin/env bash
# Deploys or updates the whole live environment (idempotent). Run by a person with Owner on the
# subscription (it creates role assignments). Live has no deploy workflow: a release is this script, or
# build-images.sh followed by release.sh.
#
#   bash infra/live/deploy.sh                keep the images that are running (build them on first deploy)
#   SERVER_IMAGE=<server-image> WEB_IMAGE=<web-image> bash infra/live/deploy.sh      release a new version
#
# Lasting choices (region and resource group, private network, database size and name, always-on server,
# IP allow-list) go in main.bicepparam, not on the command line: the next deploy would silently undo a
# one-off override. For the same reason a hoster's own settings of the server go in infra/.env, not on the
# running server (infra/README.md, "A server with modules of your own").
#
# Steps: base resources (vault, registry, storage and its backup) -> secrets in Key Vault (generated once,
# never printed) -> on the very first deployment the database and the jobs, and the migration -> everything
# (PostgreSQL, apps, jobs, DNS, certificates) -> migrations and rollout (release.sh).
# Needs az (signed in), bash 4.4 or newer (macOS brings 3.2), openssl; Docker only when no image is deployed
# yet, or when the registry cannot fetch a third-party image itself.
set -euo pipefail
# inherit_errexit: a command that fails inside $(...) stops the script too. The option came with bash 4.4.
shopt -s inherit_errexit 2>/dev/null || { echo "deploy.sh needs bash 4.4 or newer; this is $BASH_VERSION. On a Mac: brew install bash." >&2; exit 1; }
export MSYS_NO_PATHCONV=1  # Git Bash on Windows: keep /subscriptions/... scopes as they are

. "$(dirname "$0")/../env.sh"  # the environment's identifiers: infra/.env or the environment (#654)
sub="$AZURE_SUBSCRIPTION_ID"
. "$(dirname "$0")/place.sh"   # location and rg: where the environment is, from main.bicepparam
environment="cae-newdayerp-live"
here="$(cd "$(dirname "$0")" && (pwd -W 2>/dev/null || pwd))"  # pwd -W: a Windows path in Git Bash
az_() { az "$@" --subscription "$sub"; }

# The network choice is Villem's: the template has no default and main.bicepparam records it (infra/README.md).
if ! grep -Eq '^param privateNetwork = (true|false)' "$here/main.bicepparam"; then
  echo "main.bicepparam does not say privateNetwork yet. Decide it first: infra/README.md, 'Private network or not'." >&2
  exit 1
fi

# main.bicepparam reads this from the environment when az compiles it.
: "${NEWDAY_ALERT_EMAIL:?Set NEWDAY_ALERT_EMAIL (infra/env.example): budget alerts go there}"
export NEWDAY_ALERT_EMAIL
# Entra sign-in is on when both are set (entra.sh prints them); main.bicepparam reads them as well.
export NEWDAY_ENTRA_CLIENT_ID="${NEWDAY_ENTRA_CLIENT_ID:-}" NEWDAY_ENTRA_TENANT_ID="${NEWDAY_ENTRA_TENANT_ID:-}"
if { [ -n "$NEWDAY_ENTRA_CLIENT_ID" ] && [ -z "$NEWDAY_ENTRA_TENANT_ID" ]; } || { [ -z "$NEWDAY_ENTRA_CLIENT_ID" ] && [ -n "$NEWDAY_ENTRA_TENANT_ID" ]; }; then
  echo "Set both NEWDAY_ENTRA_CLIENT_ID and NEWDAY_ENTRA_TENANT_ID, or neither (infra/env.example)." >&2
  exit 1
fi
if [ -n "$NEWDAY_ENTRA_CLIENT_ID" ]; then
  # A value that is no id stops the server at start-up; the wrong directory refuses everyone.
  guid='^[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}$'
  if ! [[ "$NEWDAY_ENTRA_CLIENT_ID" =~ $guid && "$NEWDAY_ENTRA_TENANT_ID" =~ $guid ]]; then
    echo "NEWDAY_ENTRA_CLIENT_ID and NEWDAY_ENTRA_TENANT_ID must be ids as infra/live/entra.sh prints them." >&2
    exit 1
  fi
  if [ "${NEWDAY_ENTRA_TENANT_ID,,}" != "$(az account show --subscription "$sub" --query tenantId -o tsv)" ]; then
    echo "NEWDAY_ENTRA_TENANT_ID is not the subscription's directory: nobody could sign in." >&2
    exit 1
  fi
fi

# What a hoster added to the server; main.bicepparam reads it as well.
. "$here/server-settings.sh"
if ! check_server_settings; then
  echo "Nothing was deployed. Correct infra/.env (infra/env.example shows how these lines look)." >&2
  exit 1
fi
export NEWDAY_REQUIRED_CHANNELS="${NEWDAY_REQUIRED_CHANNELS:-}" NEWDAY_SERVER_SETTINGS="${NEWDAY_SERVER_SETTINGS:-}" NEWDAY_SERVER_SECRETS="${NEWDAY_SERVER_SECRETS:-}"

# What the running server has of it. A new requirement and a new image do not go in one run: this script gives the
# running image the settings first, and an image without the channel would then not start. And a deployment from a
# computer whose infra/.env lacks these lines would take them, and the check with them, from the server.
running_server="" required_now=""
deployed="$(az_ group exists -n "$rg" | tr -d '\r')"  # on a line of its own: a failure stops here and is not a "no"
if [ "$deployed" = "true" ]; then
  server_app() { az_ containerapp list -g "$rg" --query "[?name=='server'].properties.$1" -o tsv | tr -d '\r'; }
  running_server="$(server_app "template.containers[0].image | [0]")"
  required_now="$(server_app "template.containers[0].env[] | [?name=='EInvoicing__RequiredChannels'].value | [0]")"
  case "$required_now" in None|null) required_now="" ;; esac
  named_now="$(server_app "template.containers[0].env[] | [?starts_with(secretRef || '', 'ext-')].name")"
  lost="$(comm -23 <(sort <<< "$named_now") <(sed 's/=.*//' <<< "$NEWDAY_SERVER_SECRETS" | sort) | sed '/^$/d')"
  codes="$(comm -23 <(channel_codes "$required_now") <(channel_codes "$NEWDAY_REQUIRED_CHANNELS"))"
  if [ -n "$codes" ]; then lost="EInvoicing__RequiredChannels: ${codes//$'\n'/, }"$'\n'"$lost"; fi
  if [ -n "$lost" ] && [ "${NEWDAY_SETTINGS_OFF:-}" != "1" ]; then
    echo "The running server has these settings or required channels, and infra/.env does not name them:" >&2
    sed '/^$/d; s/^/  /' <<< "$lost" >&2
    echo "Deploying would take them away. Nothing was deployed. If that is meant, run with NEWDAY_SETTINGS_OFF=1." >&2
    exit 1
  fi
  # Only a warning: a setting that an older template had looks the same.
  unnamed="$(server_app "template.containers[0].env[].name" | settings_nobody_names)"
  if [ -n "$unnamed" ]; then
    echo "WARNING: this deployment takes away these settings of the running server. Neither the template nor infra/.env names them:" >&2
    sed 's/^/  /' <<< "$unnamed" >&2
  fi
fi
new_requirement=false
if [ -n "$running_server" ] && [ -n "$(comm -13 <(channel_codes "$required_now") <(channel_codes "$NEWDAY_REQUIRED_CHANNELS"))" ]; then
  new_requirement=true
  if [ -n "${SERVER_IMAGE:-}" ] && [ "$SERVER_IMAGE" != "$running_server" ]; then
    echo "NEWDAY_REQUIRED_CHANNELS is new for the running server, and so is SERVER_IMAGE. Nothing was deployed. Take two steps:" >&2
    if [ -n "$required_now" ]; then echo "  1. set NEWDAY_REQUIRED_CHANNELS=$required_now in infra/.env, as the server has it now," >&2
    else echo "  1. leave NEWDAY_REQUIRED_CHANNELS out of infra/.env," >&2; fi
    echo "     keep the settings that the channel needs, and run this same command;" >&2
    echo "  2. set NEWDAY_REQUIRED_CHANNELS as it is now and run: bash infra/live/deploy.sh" >&2
    exit 1
  fi
fi

me="$(az ad signed-in-user show --query id -o tsv)"

deploy() {
  az_ deployment sub create -l "$location" -n "newdayerp-live-$(date +%Y%m%d%H%M%S)" \
    -f "$here/main.bicep" -p "$here/main.bicepparam" -p budgetStartDate="$(date +%Y-%m-01)" "$@" -o none
}
# The base needs nothing of what a hoster added, and the vault is not asked yet whether it has the secrets they name. If a
# secret itself stands where its name belongs, the deployment history must not get it.
deploy_base() { NEWDAY_REQUIRED_CHANNELS="" NEWDAY_SERVER_SETTINGS="" NEWDAY_SERVER_SECRETS="" deploy -p deployApps=false "$@"; }

# The file shares are registered with Azure Backup once. Asking again for shares that are already protected
# fails now and then ("Another operation is in progress on the selected item": one repeat of three on
# 9 Dec 2026), so a later run leaves the backup alone unless a share is unprotected. BACKUP_FILES=1 deploys
# the backup again on purpose, e.g. after a change to its policy.
# (tr -d '\r' here and below: in Git Bash on Windows az ends each line but the last with a carriage
# return, which would make a line never equal its like.)
backup_vault="rsv-newdayerp-live"  # backup.bicep's vault, by its name: a list has no promised order
has_backup_vault() {
  [ -n "$(az_ resource list -g "$rg" --resource-type Microsoft.RecoveryServices/vaults --query "[?name=='$backup_vault'].name" -o tsv)" ]
}
unprotected_shares() {  # the storage account's file shares that Azure Backup does not protect, one a line
  local storage shares protected=""
  storage="$(az_ storage account list -g "$rg" --query "[?starts_with(name, 'stnlive')].name | [0]" -o tsv)"  # base.bicep's account
  [ -n "$storage" ] || return 0
  shares="$(az_ storage share-rm list -g "$rg" --storage-account "$storage" --query "[].name" -o tsv | tr -d '\r')"
  if has_backup_vault; then
    # Registered with a policy that runs: Protected, IRPending (the first backup is still to come) and
    # ProtectionError (a backup failed: for whoever watches the backups, and nothing a deployment mends).
    # Stopped, paused or suspended protection does not count, so the backup is deployed again for it.
    protected="$(az_ backup item list -g "$rg" -v "$backup_vault" --backup-management-type AzureStorage \
      --workload-type AzureFileShare \
      --query "[?contains(['Protected', 'IRPending', 'ProtectionError'], properties.protectionState)].properties.friendlyName" \
      -o tsv | tr -d '\r')"
  fi
  comm -23 <(sort <<< "$shares") <(sort <<< "$protected") | sed '/^$/d'
}
backup_files=true
if [ "${BACKUP_FILES:-}" != "1" ] && [ "$(az_ group exists -n "$rg")" = "true" ]; then
  shares_at_risk="$(unprotected_shares)"
  if has_backup_vault && [ -z "$shares_at_risk" ]; then
    backup_files=false
  fi
fi

# 1. Base: resource group, budget, vault, storage and its backup, registry, the workloads' identities
# (and the network, when main.bicepparam asks for one).
echo "== base (backup of the file shares: $backup_files)" >&2
deploy_base -p backupFiles="$backup_files"
# A share that this run has just added is registered now, and a share without backup stops the run.
shares_at_risk="$(unprotected_shares)"
if [ -n "$shares_at_risk" ] && [ "$backup_files" = false ]; then
  echo "== backup of new file shares" >&2
  deploy_base -p backupFiles=true
  shares_at_risk="$(unprotected_shares)"
fi
if [ -n "$shares_at_risk" ]; then
  echo "These file shares are not backed up: $(tr '\n' ' ' <<< "$shares_at_risk")" >&2
  exit 1
fi

vault="$(az_ keyvault list -g "$rg" --query "[0].name" -o tsv)"
vault_id="$(az_ keyvault show -n "$vault" --query id -o tsv)"

# 2. Secrets. The person deploying gets secret and certificate officer rights on this vault only.
for role in "Key Vault Secrets Officer" "Key Vault Certificates Officer"; do
  assigned="$(az role assignment list --assignee "$me" --scope "$vault_id" --role "$role" --query "[0].id" -o tsv)"
  if [ -z "$assigned" ]; then
    az role assignment create --assignee-object-id "$me" --assignee-principal-type User --scope "$vault_id" --role "$role" -o none
  fi
done

retry() { for _ in $(seq 1 30); do "$@" && return 0; sleep 10; done; return 1; }  # role assignments take a while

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
    "subject": "CN=New Day live token service ($name)",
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
ensure_certificate identity-signing digitalSignature
ensure_certificate identity-encryption keyEncipherment

# Each certificate's policy asks Key Vault to mail the vault's certificate contacts 30 days before it
# expires; without a contact nobody is told. Not fatal: nothing in the deployment depends on it.
contacts="$(az keyvault certificate contact list --vault-name "$vault" --query "contactList[].emailAddress" -o tsv 2> /dev/null | tr -d '\r' || true)"
if ! grep -qixF "$NEWDAY_ALERT_EMAIL" <<< "$contacts"; then
  az keyvault certificate contact add --vault-name "$vault" --email "$NEWDAY_ALERT_EMAIL" -o none \
    || echo "Could not make the alert address the vault's certificate contact: nothing will warn before the certificates expire." >&2
fi

# Entra sign-in: the certificate belongs to the app registration, so entra.sh makes it, not this script.
# The vault's certificate and the registration named in infra/.env must be a pair, and a vault that holds
# the certificate means Entra sign-in is in use: deploying without the ids would switch it off for everyone.
if ! retry az keyvault certificate list --vault-name "$vault" --query "[?name=='identity-entra-client'].name" -o tsv > "$work/found"; then
  echo "Cannot list certificates in $vault" >&2; exit 1
fi
if [ -z "$NEWDAY_ENTRA_CLIENT_ID" ] && ! grep -qE '^param passwordSignIn = true' "$here/main.bicepparam"; then
  echo "WARNING: neither Entra nor password sign-in is on, so nobody can sign in after this deployment" >&2
  echo "(infra/README.md, \"The first person\")." >&2
fi
if [ -n "$NEWDAY_ENTRA_CLIENT_ID" ]; then
  if [ ! -s "$work/found" ]; then
    echo "NEWDAY_ENTRA_CLIENT_ID is set, but $vault has no certificate identity-entra-client: run infra/live/entra.sh first." >&2
    exit 1
  fi
  thumbprint="$(az keyvault certificate show --vault-name "$vault" -n identity-entra-client --query x509ThumbprintHex -o tsv | tr 'a-f' 'A-F')"
  held="$(az ad app credential list --id "$NEWDAY_ENTRA_CLIENT_ID" --cert --query "[].customKeyIdentifier" -o tsv | tr -d '\r' | tr 'a-f' 'A-F')"
  if [ -z "$thumbprint" ] || ! grep -qx "$thumbprint" <<< "$held"; then
    echo "The app registration NEWDAY_ENTRA_CLIENT_ID names does not hold the certificate identity-entra-client of $vault: run infra/live/entra.sh." >&2
    exit 1
  fi
elif [ -s "$work/found" ] && [ "${NEWDAY_ENTRA_OFF:-}" != "1" ]; then
  echo "$vault holds identity-entra-client, so people sign in through Entra, but infra/.env does not name the registration" >&2
  echo "(NEWDAY_ENTRA_CLIENT_ID, NEWDAY_ENTRA_TENANT_ID; infra/live/entra.sh prints them). Deploying so would switch" >&2
  echo "Entra sign-in off. If that is meant, run with NEWDAY_ENTRA_OFF=1." >&2
  exit 1
fi

# A hoster's own secrets: made by a person, because only they know the values. Names only are read here.
if [ -n "$NEWDAY_SERVER_SECRETS" ]; then
  if ! retry az keyvault secret list --vault-name "$vault" --query "[?attributes.enabled].name" -o tsv > "$work/found"; then
    echo "Cannot list secrets in $vault" >&2; exit 1
  fi
  missing="$(settings_without_secret < "$work/found")"
  if [ -n "$missing" ]; then
    echo "$vault has no enabled secret with the name that infra/.env gives for:" >&2
    sed 's/^/  /' <<< "$missing" >&2
    echo "(One that Key Vault keeps for a certificate is not seen here: infra/README.md, \"A server with modules of your own\".)" >&2
    echo "Put each value in a file and make the secret, then run this again:" >&2
    echo "  az keyvault secret set --vault-name $vault -n <name> --file <file> --encoding utf-8 -o none" >&2
    exit 1
  fi
fi

# 3. Images. Bicep keeps the running ones (the server must not run new code before its migration);
# release.sh then migrates and switches to SERVER_IMAGE/WEB_IMAGE if given. On the first deploy nothing
# runs yet: build the images from this checkout.
# Lists fail loudly (set -e); only a truly absent app gives an empty answer.
current_image() { az_ containerapp list -g "$rg" --query "[?name=='$1'].properties.template.containers[0].image | [0]" -o tsv; }
running_server="$(current_image server)"
running_web="$(current_image web)"
first_deployment=false
[ -n "$running_server" ] || first_deployment=true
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

# Third-party images are copied once into the live registry (no Docker Hub pulls at runtime) and pinned
# by digest, so they change only when someone imports a newer one on purpose.
registry="$(az_ acr list -g "$rg" --query "[0].name" -o tsv)"
login_server="$(az_ acr show -n "$registry" --query loginServer -o tsv)"
pinned() {  # <source on Docker Hub> <repository:tag in the live registry>
  local source="$1" image="$2" repository="${2%%:*}" present="" copied=false amd64 architecture digest
  # The tag, not only the repository: a copy that was interrupted leaves a repository without it.
  if [ -n "$(az_ acr repository list -n "$registry" --query "[?@=='$repository']" -o tsv)" ]; then
    present="$(az_ acr repository show-tags -n "$registry" --repository "$repository" --query "[?@=='${image#*:}']" -o tsv)"
  fi
  if [ -z "$present" ]; then
    # The registry fetches the image itself. Docker Hub often refuses that (429: Azure's addresses share
    # one anonymous allowance), and then the image goes through Docker on this computer instead.
    if ! az_ acr import -n "$registry" --source "$source" --image "$image" -o none; then
      echo "The registry could not import $source (see above); copying it through Docker on this computer." >&2
      # The environment runs linux/amd64. Pulled by that image's own digest, not by the tag: a computer
      # that already holds the tag for another platform (an Apple-silicon Mac) could push that one.
      amd64="$(docker buildx imagetools inspect "$source" \
        --format '{{range .Manifest.Manifests}}{{if and (eq .Platform.OS "linux") (eq .Platform.Architecture "amd64")}}{{.Digest}}{{end}}{{end}}' | tr -d '\r\n')"
      [ -n "$amd64" ] || { echo "No linux/amd64 image under $source." >&2; return 1; }
      az_ acr login -n "$registry" >&2
      docker pull "${source%:*}@$amd64" >&2
      docker tag "${source%:*}@$amd64" "$login_server/$image" >&2
      docker push "$login_server/$image" >&2
      copied=true
    fi
  fi
  digest="$(az_ acr repository show -n "$registry" --image "$image" --query digest -o tsv)"
  [ -n "$digest" ] || { echo "No digest for $image in $registry." >&2; return 1; }
  if $copied; then
    architecture="$(az_ acr repository show -n "$registry" --image "$repository@$digest" --query architecture -o tsv)"
    if [ "$architecture" != "amd64" ]; then
      echo "$image in $registry is for '$architecture', not amd64. Delete the repository $repository there and run again." >&2
      return 1
    fi
  fi
  echo "$login_server/$repository@$digest"
}
gotenberg_image="$(pinned docker.io/gotenberg/gotenberg:8 gotenberg:8)"
postgres_image="$(pinned docker.io/library/postgres:17 postgres:17)"

# The database disk only grows (autogrow): ask for at least what it has, or the deployment would try to
# shrink it and fail. The largest server counts, so this also holds right after a restore.
storage_gb="$(az_ postgres flexible-server list -g "$rg" --query "max([].storage.storageSizeGb)" -o tsv)"
case "$storage_gb" in
  ''|None|null) storage_gb=32 ;;  # no server yet
  *[!0-9]*) echo "Cannot read the database disk size (got '$storage_gb')." >&2; exit 1 ;;
esac
[ "$storage_gb" -ge 32 ] || storage_gb=32

# backupFiles=false: the base step above has registered the shares with Azure Backup or found them
# protected; the later steps of this run need not ask again.
images=( -p gotenbergImage="$gotenberg_image" -p postgresImage="$postgres_image" -p postgresStorageGb="$storage_gb"
         -p backupFiles=false )

# 4. The very first deployment: the server cannot start before its role and tables exist, so the database
# and the jobs come first and the migration runs before any app is created.
if $first_deployment; then
  echo "== database and jobs (first deployment)" >&2
  deploy -p startApps=false -p serverImage="$server_image" -p webImage="$web_image" "${images[@]}"
  "$here/release.sh" --database-only "$server_image"
fi

# A requirement that is new: the migration job gets it first and runs with the image that runs now. It refuses, before
# the database changes, when that image lacks the channel, and the server is as it was.
if $new_requirement; then
  echo "== jobs (does the running image connect the channels that are now required?)" >&2
  deploy -p startApps=false -p serverImage="$running_server" -p webImage="$running_web" "${images[@]}"
  "$here/release.sh" --database-only "$running_server"
fi

# 5. Everything. Managed certificates are issued once; later deployments bind the existing ones.
# A failed check is an error: guessing "none" would unbind the domains while they are certified again.
count=0
environments="$(az_ containerapp env list -g "$rg" --query "[?name=='$environment'].name" -o tsv)"
if [ -n "$environments" ]; then
  count="$(az_ containerapp env certificate list -g "$rg" -n "$environment" --managed-certificates-only \
    --query "length([?name=='mc-api-live' || name=='mc-web-live'])" -o tsv)"
fi
certs_exist=false; [ "$count" = "2" ] && certs_exist=true

echo "== apps (running server $running_server, web $running_web; certificates exist: $certs_exist)" >&2
deploy -p serverImage="$running_server" -p webImage="$running_web" -p certificatesExist="$certs_exist" "${images[@]}"

# 6. Migrations, the key database's grants and rollout of the requested images.
if ! $first_deployment && [ "$server_image $web_image" = "$running_server $running_web" ]; then
  echo "== release (no new version: the images that the apps already have, server $server_image, web $web_image)" >&2
  echo "   for a new one: SERVER_IMAGE=<server-image> WEB_IMAGE=<web-image> bash infra/live/deploy.sh" >&2
else
  echo "== release (server $server_image, web $web_image)" >&2
fi
"$here/release.sh" "$server_image" "$web_image"
