#!/usr/bin/env bash
# Builds the server and web images from this checkout and pushes them to the live registry.
# Usage: infra/live/build-images.sh <tag>      (prints the two image references, server then web)
# Needs Docker, bash 4.4 or newer (macOS brings 3.2) and `az` signed in with push rights on the registry
# (AcrPush; Owner has them).
#
# What the books run on must be a commit that passed CI on main: a checkout with uncommitted changes or
# files git does not know is refused (both would go into the images), and the references printed are by
# digest, so a tag that is pushed again later changes nothing that is deployed.
set -euo pipefail
# inherit_errexit: a command that fails inside $(...) stops the script too. The option came with bash 4.4.
shopt -s inherit_errexit 2>/dev/null || { echo "build-images.sh needs bash 4.4 or newer; this is $BASH_VERSION. On a Mac: brew install bash." >&2; exit 1; }
export MSYS_NO_PATHCONV=1  # Git Bash on Windows: keep /subscriptions/... scopes as they are

tag="${1:?usage: build-images.sh <tag>}"
. "$(dirname "$0")/../env.sh"  # the environment's identifiers: infra/.env or the environment (#654)
sub="$AZURE_SUBSCRIPTION_ID"
. "$(dirname "$0")/place.sh"   # location and rg: where the environment is, from main.bicepparam
root="$(cd "$(dirname "$0")/../.." && (pwd -W 2>/dev/null || pwd))"  # pwd -W: a Windows path in Git Bash

changed="$(git -C "$root" status --porcelain)"
if [ -n "$changed" ]; then
  echo "This checkout is not exactly a commit. Commit these (main.bicepparam included), or build from a" >&2
  echo "clean one, e.g. git worktree add ../newdayerp-live-build <commit>:" >&2
  echo "$changed" >&2
  exit 1
fi

registry="$(az acr list -g "$rg" --subscription "$sub" --query "[0].name" -o tsv)"
login_server="$(az acr show -n "$registry" --subscription "$sub" --query loginServer -o tsv)"
az acr login -n "$registry" --subscription "$sub" >&2

server_image="$login_server/newday-server:$tag"
web_image="$login_server/newday-web:$tag"

# What the web app talks to in the live environment; baked into the build. No scope list: the web app
# asks for the scopes the token service advertises in its discovery document (spec ui-permissions U92).
api_origin="https://api.live.newdayerp.com"

docker build -f "$root/src/NewDay.Server/Dockerfile" -t "$server_image" "$root" >&2
docker build -f "$root/web/Dockerfile" -t "$web_image" "$root" \
  --build-arg VITE_API_BASE_URL="$api_origin" \
  --build-arg VITE_OIDC_AUTHORITY="$api_origin" >&2
docker push "$server_image" >&2
docker push "$web_image" >&2

by_digest() {  # <repository> : what was just pushed under $tag, as <registry>/<repository>@<digest>
  local digest
  digest="$(az acr repository show -n "$registry" --subscription "$sub" --image "$1:$tag" --query digest -o tsv)"
  [ -n "$digest" ] || { echo "No digest for $1:$tag in $registry." >&2; return 1; }
  echo "$login_server/$1@$digest"
}
by_digest newday-server
by_digest newday-web
