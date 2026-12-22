#!/usr/bin/env bash
# Entra sign-in for the live environment: makes the app registration people sign in through (once) and
# the certificate the server proves itself to Entra with. The certificate is made inside the live Key
# Vault and only its public half is given to the registration, so no secret passes through this computer.
# Run after the first deploy.sh has made the vault, by a person who may register applications in the
# Entra directory and has Key Vault Certificates Officer on the live vault (deploy.sh gives that to
# whoever deploys). Needs bash 4.4 or newer; macOS brings 3.2.
#
#   infra/live/entra.sh            make whatever is missing: the registration, its ID token claims, the
#                                  certificate, their link
#   infra/live/entra.sh --rotate   make a new certificate and add it to the registration
#
# Prints the two lines for infra/.env. After --rotate the registration accepts both certificates: wait
# half an hour (the environment reads a new Key Vault version only now and then), restart the server,
# remove the old certificate from the registration and check at once that signing in still works
# (infra/README.md, "Signing in").
set -euo pipefail
# inherit_errexit: a command that fails inside $(...) stops the script too. The option came with bash 4.4.
shopt -s inherit_errexit 2>/dev/null || { echo "entra.sh needs bash 4.4 or newer; this is $BASH_VERSION. On a Mac: brew install bash." >&2; exit 1; }
export MSYS_NO_PATHCONV=1  # Git Bash on Windows: keep /subscriptions/... scopes as they are

rotate=false
case "${1:-}" in
  '') ;;
  --rotate) rotate=true ;;
  *) echo "usage: entra.sh [--rotate]" >&2; exit 1 ;;
esac

. "$(dirname "$0")/../env.sh"  # the environment's identifiers: infra/.env or the environment (#654)
sub="$AZURE_SUBSCRIPTION_ID"
. "$(dirname "$0")/place.sh"   # location and rg: where the environment is, from main.bicepparam
name="New Day ERP live sign-in"
redirect="https://api.live.newdayerp.com/signin-entra"  # the server's IdentityPaths.EntraCallback
certificate="identity-entra-client"  # its Key Vault secret is what the server reads as identity-entra-client-certificate

vault="$(az keyvault list -g "$rg" --subscription "$sub" --query "[0].name" -o tsv)"
[ -n "$vault" ] || { echo "No Key Vault in $rg yet: run infra/live/deploy.sh first." >&2; exit 1; }

# The registration goes into the directory `az` is signed in to. It must be the subscription's own: its
# users are the ones who may sign in (NEWDAY_ENTRA_TENANT_ID below).
tenant="$(az account show --subscription "$sub" --query tenantId -o tsv)"
signed_in="$(az account show --query tenantId -o tsv)"
if [ "$signed_in" != "$tenant" ]; then
  echo "az is signed in to another directory than the subscription's. Run: az login --tenant $tenant" >&2
  exit 1
fi
me="$(az ad signed-in-user show --query id -o tsv)"

work="$(cd "$(mktemp -d)" && (pwd -W 2>/dev/null || pwd))"
trap 'rm -rf "$work"' EXIT

# Which registration: the one infra/.env names, else the one with our name. A name proves nothing (anyone
# in the directory may register an application under it), so one found by name must be ours to adopt.
app_id="${NEWDAY_ENTRA_CLIENT_ID:-}"
if [ -n "$app_id" ]; then
  az ad app show --id "$app_id" --query appId -o tsv > /dev/null \
    || { echo "NEWDAY_ENTRA_CLIENT_ID names no app registration in this directory." >&2; exit 1; }
else
  matches="$(az ad app list --filter "displayName eq '$name'" --query "[].appId" -o tsv)"
  count="$(printf '%s' "$matches" | grep -c . || true)"
  if [ "$count" -gt 1 ]; then
    echo "$count app registrations are named '$name'. Set NEWDAY_ENTRA_CLIENT_ID to the right one, or remove the others." >&2
    exit 1
  fi
  app_id="$matches"
  if [ -n "$app_id" ]; then
    owned="$(az ad app owner list --id "$app_id" --query "[?id=='$me'].id | [0]" -o tsv)"
    [ -n "$owned" ] || { echo "An app registration named '$name' exists, but you do not own it. Not using it. If it is the right one, set NEWDAY_ENTRA_CLIENT_ID to its client id (infra/.env)." >&2; exit 1; }
  fi
fi

# The ID token's optional claims. The email and whether the directory owns its domain (xms_edov): an
# invitation is matched to a verified email only. When the person signed in at Microsoft (auth_time): the
# server's sign-in time, which step-up and the commands only a person signed in may run (filing a VAT
# return or an annual report, reopening or hard-closing a fiscal year, #813; creating or regenerating a
# payment file, confirming a bank import, setting a vendor's callback phone, recording the callback,
# confirming the bank account change, unarchiving a company, #859) need. Without auth_time those are
# refused to everyone who signs in with Microsoft.
wanted="email xms_edov auth_time"
# A JSON list of ID token claims, one per name given.
id_claims() { local out="" c; for c in "$@"; do out="$out${out:+, }{ \"name\": \"$c\" }"; done; printf '[ %s ]' "$out"; }
# shellcheck disable=SC2086  # the names are single words
printf '{ "idToken": %s }\n' "$(id_claims $wanted)" > "$work/claims.json"

if [ -z "$app_id" ]; then
  # Multi-tenant on purpose: the server accepts only the multi-tenant authority and checks the directory
  # itself (Identity:Entra:AllowedTenants).
  app_id="$(az ad app create --display-name "$name" --sign-in-audience AzureADMultipleOrgs \
    --web-redirect-uris "$redirect" --enable-id-token-issuance false \
    --optional-claims @"$work/claims.json" --query appId -o tsv)"
  [ -n "$app_id" ] || { echo "The app registration was not created." >&2; exit 1; }
  # Not every creator becomes an owner by itself, and the next run adopts by name only what is owned.
  owned="$(az ad app owner list --id "$app_id" --query "[?id=='$me'].id | [0]" -o tsv)"
  [ -n "$owned" ] || az ad app owner add --id "$app_id" --owner-object-id "$me"
  echo "created the app registration '$name'" >&2
fi

# A registration made before a claim was wanted (auth_time, #813) gets the wanted ID token claims it lacks.
# The update replaces all its optional claims, so the ones it has are sent back as they are (ID, access and
# SAML token claims, with any properties set on them) and the missing ones are added after them. Nothing is
# written when no claim is missing, so a second run changes nothing.
have="$(az ad app show --id "$app_id" --query "optionalClaims.idToken[].name" -o tsv | tr -d '\r')"
missing=""
for c in $wanted; do grep -qxF "$c" <<< "$have" || missing="$missing $c"; done
if [ -n "$missing" ]; then
  ids="$(az ad app show --id "$app_id" --query 'optionalClaims.idToken || `[]`' -o json | tr -d '\r')"
  access="$(az ad app show --id "$app_id" --query 'optionalClaims.accessToken || `[]`' -o json | tr -d '\r')"
  saml="$(az ad app show --id "$app_id" --query 'optionalClaims.saml2Token || `[]`' -o json | tr -d '\r')"
  # shellcheck disable=SC2086  # the names are single words
  added="$(id_claims $missing)"
  # The list it has without its closing bracket, then the added claims without their opening one.
  if [ -n "$have" ]; then ids="${ids%]*}, ${added#\[}"; else ids="$added"; fi
  printf '{ "idToken": %s, "accessToken": %s, "saml2Token": %s }\n' "$ids" "$access" "$saml" > "$work/claims-update.json"
  az ad app update --id "$app_id" --optional-claims @"$work/claims-update.json" -o none
  have="$(az ad app show --id "$app_id" --query "optionalClaims.idToken[].name" -o tsv | tr -d '\r')"
  for c in $wanted; do
    grep -qxF "$c" <<< "$have" || { echo "The registration still has no ID token claim $c after it was added." >&2; exit 1; }
  done
  echo "gave the registration the ID token claims:$missing" >&2
fi

# The directory's own copy of the app (its enterprise application), which a sign-in needs.
principal="$(az ad sp list --filter "appId eq '$app_id'" --query "[0].id" -o tsv)"
if [ -z "$principal" ]; then
  az ad sp create --id "$app_id" -o none
  echo "created the enterprise application of '$name'" >&2
fi

# The certificate, made and kept in Key Vault: the same kind as the token certificates (deploy.sh).
stored="$(az keyvault certificate list --vault-name "$vault" --query "[?name=='$certificate'].name" -o tsv)"
if $rotate || [ -z "$stored" ]; then
  cat > "$work/policy.json" <<EOF
{
  "issuerParameters": { "name": "Self" },
  "keyProperties": { "exportable": true, "keyType": "RSA", "keySize": 2048, "reuseKey": false },
  "secretProperties": { "contentType": "application/x-pkcs12" },
  "x509CertificateProperties": {
    "subject": "CN=New Day live sign-in client",
    "keyUsage": [ "digitalSignature" ],
    "validityInMonths": 24
  },
  "lifetimeActions": [ { "trigger": { "daysBeforeExpiry": 30 }, "action": { "actionType": "EmailContacts" } } ]
}
EOF
  az keyvault certificate create --vault-name "$vault" -n "$certificate" -p @"$work/policy.json" -o none
  echo "created a certificate in $vault ($certificate)" >&2
fi

# Give the registration the public half of the vault's current certificate, unless it has it already. A
# run that stopped between the two steps is completed by the next one.
thumbprint="$(az keyvault certificate show --vault-name "$vault" -n "$certificate" --query x509ThumbprintHex -o tsv | tr 'a-f' 'A-F')"
[ -n "$thumbprint" ] || { echo "Cannot read the certificate $certificate in $vault." >&2; exit 1; }
# One line per certificate the registration holds: thumbprint, then the day Entra stops accepting it.
held() { az ad app credential list --id "$app_id" --cert --query "[].[customKeyIdentifier, endDateTime]" -o tsv | tr -d '\r' | tr 'a-f' 'A-F'; }  # \r: Git Bash on Windows
list="$(held)"  # on its own line: a failing az stops the script, a grep that finds nothing does not
entry="$(grep "^$thumbprint"$'\t' <<< "$list" || true)"
if [ -z "$entry" ]; then
  # az reads the public certificate and its dates from the vault itself (--keyvault with --cert). Without
  # --years az lets the registration accept it for one year only, whatever the certificate says; with it,
  # az ends the acceptance when the certificate itself expires.
  az ad app credential reset --id "$app_id" --append --keyvault "$vault" --cert "$certificate" --years 2 \
    --display-name "live server $(date -u +%Y-%m-%dT%H:%MZ)" -o none 2> "$work/reset.err" \
    || { cat "$work/reset.err" >&2; exit 1; }
  list="$(held)"
  entry="$(grep "^$thumbprint"$'\t' <<< "$list" || true)"
  [ -n "$entry" ] || { echo "The registration does not show the certificate $thumbprint after it was added." >&2; exit 1; }
  echo "gave the registration the certificate $thumbprint" >&2
fi
echo "the registration accepts the certificate until $(cut -f2 <<< "$entry")" >&2

echo "Put these two lines in infra/.env (identifiers, not secrets), then run infra/live/deploy.sh:" >&2
echo "NEWDAY_ENTRA_CLIENT_ID=$app_id"
echo "NEWDAY_ENTRA_TENANT_ID=$tenant"
