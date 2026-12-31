#!/usr/bin/env bash
# Builds the server and web images from this checkout and pushes them to the live registry.
# Usage: infra/live/build-images.sh <tag>      (prints the two image references, server then web)
# Needs Docker, bash 4.4 or newer (macOS brings 3.2) and `az` signed in with push rights on the registry
# (AcrPush; Owner has them).
#
# What the books run on must be a commit that passed CI on main: a checkout with uncommitted changes or
# files git does not know is refused (both would go into the images), and the references printed are by
# digest, so a tag that is pushed again later changes nothing that is deployed.
#
# A hoster with modules of their own builds the server from their own Dockerfile (#819): NEWDAY_SERVER_DOCKERFILE and
# NEWDAY_SERVER_CONTEXT in infra/.env, both or neither. The context is a folder of a git repository, and that repository
# must be exactly a commit too. The web image is always this repository's.
set -euo pipefail
# inherit_errexit: a command that fails inside $(...) stops the script too. The option came with bash 4.4.
shopt -s inherit_errexit 2>/dev/null || { echo "build-images.sh needs bash 4.4 or newer; this is $BASH_VERSION. On a Mac: brew install bash." >&2; exit 1; }
export MSYS_NO_PATHCONV=1  # Git Bash on Windows: keep /subscriptions/... scopes as they are

tag="${1:?usage: build-images.sh <tag>}"
. "$(dirname "$0")/../env.sh"  # the environment's identifiers: infra/.env or the environment (#654)
sub="$AZURE_SUBSCRIPTION_ID"
. "$(dirname "$0")/place.sh"   # location and rg: where the environment is, from main.bicepparam
root="$(cd "$(dirname "$0")/../.." && (pwd -W 2>/dev/null || pwd))"  # pwd -W: a Windows path in Git Bash

# Whatever git's settings hide: files it does not know, and changes inside a submodule.
changes() { git -C "$1" status --porcelain --untracked-files=normal --ignore-submodules=none; }
changed="$(changes "$root")"
if [ -n "$changed" ]; then
  echo "This checkout is not exactly a commit. Commit these (main.bicepparam included), or build from a" >&2
  echo "clean one, e.g. git worktree add ../newdayerp-live-build <commit>:" >&2
  echo "$changed" >&2
  exit 1
fi

folder() { (unset CDPATH; cd -- "$root" && cd -- "$1" 2>/dev/null && (pwd -W 2>/dev/null || pwd)); }  # <folder, full or from $root>
dockerfile="$root/src/NewDay.Server/Dockerfile"
context="$root"
if [ -n "${NEWDAY_SERVER_DOCKERFILE:-}" ] || [ -n "${NEWDAY_SERVER_CONTEXT:-}" ]; then
  if [ -z "${NEWDAY_SERVER_DOCKERFILE:-}" ] || [ -z "${NEWDAY_SERVER_CONTEXT:-}" ]; then
    echo "Set both NEWDAY_SERVER_DOCKERFILE and NEWDAY_SERVER_CONTEXT, or neither (infra/env.example)." >&2
    exit 1
  fi
  context="$(folder "$NEWDAY_SERVER_CONTEXT")" || { echo "NEWDAY_SERVER_CONTEXT is not a folder: $NEWDAY_SERVER_CONTEXT" >&2; exit 1; }
  beside="$(folder "$(dirname -- "$NEWDAY_SERVER_DOCKERFILE")")" && dockerfile="$beside/$(basename -- "$NEWDAY_SERVER_DOCKERFILE")" && [ -f "$dockerfile" ] \
    || { echo "NEWDAY_SERVER_DOCKERFILE is not a file: $NEWDAY_SERVER_DOCKERFILE" >&2; exit 1; }
  own="$(git -C "$context" rev-parse --show-toplevel 2>/dev/null)" || { echo "NEWDAY_SERVER_CONTEXT is not in a git repository: $context" >&2; exit 1; }
  if [ "$(git -C "$beside" rev-parse --show-toplevel 2>/dev/null)" != "$own" ] \
      || ! git -C "$beside" ls-files --error-unmatch -- "$(basename -- "$dockerfile")" > /dev/null 2>&1; then
    echo "NEWDAY_SERVER_DOCKERFILE must be a committed file of the repository that NEWDAY_SERVER_CONTEXT is in: $own" >&2
    exit 1
  fi
  changed="$(changes "$own")"
  if [ -n "$changed" ]; then
    echo "The repository of your own server is not exactly a commit: $own. Commit these, or build from a clean checkout of it:" >&2
    echo "$changed" >&2
    exit 1
  fi
  echo "Building the server from your own Dockerfile: $dockerfile" >&2
  echo "  with $own at $(git -C "$own" rev-parse HEAD), and the web app from this checkout at $(git -C "$root" rev-parse HEAD)" >&2
fi

registry="$(az acr list -g "$rg" --subscription "$sub" --query "[0].name" -o tsv)"
login_server="$(az acr show -n "$registry" --subscription "$sub" --query loginServer -o tsv)"
az acr login -n "$registry" --subscription "$sub" >&2

server_image="$login_server/newday-server:$tag"
web_image="$login_server/newday-web:$tag"

# What the web app talks to in the live environment; baked into the build. No scope list: the web app
# asks for the scopes the token service advertises in its discovery document (spec ui-permissions U92).
api_origin="https://api.live.newdayerp.com"

docker build -f "$dockerfile" -t "$server_image" "$context" >&2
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
