# Sourced by the live scripts (deploy.sh, entra.sh, release.sh, build-images.sh). Not run by itself.
#
# Where the live environment is: sets `location` (the Azure region) and `rg` (the resource group) from
# main.bicepparam, which the template reads as well, so one file says it. Each stands there on a line of
# its own, spelled like: param location = 'northeurope'
_live_params="$(CDPATH= cd -- "$(dirname "${BASH_SOURCE[0]}")" > /dev/null && pwd)/main.bicepparam"
_live_param() {  # <name> : the value of the line `param <name> = '<value>'` (tr: a file with Windows line endings)
  tr -d '\r' < "$_live_params" | sed -nE "s/^param $1 = '([A-Za-z0-9._()-]+)'[[:space:]]*(\/\/.*)?\$/\1/p"
}
location="$(_live_param location)"
rg="$(_live_param resourceGroupName)"
unset -f _live_param
unset _live_params
# Empty: the line is missing or spelled another way. White space: the file says it twice.
case "$location" in '' | *[[:space:]]*) location="" ;; esac
case "$rg" in '' | *[[:space:]]*) rg="" ;; esac
if [ -z "$location" ] || [ -z "$rg" ]; then
  echo "infra/live/main.bicepparam must say location and resourceGroupName, once each, on a line like: param location = 'northeurope'" >&2
  exit 1
fi
