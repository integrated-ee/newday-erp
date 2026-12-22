#!/usr/bin/env bash
# Builds the server and web images from the working tree and pushes them to the dev registry.
# Usage: infra/dev/build-images.sh <tag>      (prints the two image references, server then web)
# Needs Docker and `az` signed in with push rights on the registry (AcrPush).
set -euo pipefail
export MSYS_NO_PATHCONV=1  # Git Bash on Windows: keep /subscriptions/... scopes as they are

tag="${1:?usage: build-images.sh <tag>}"
. "$(dirname "$0")/../env.sh"  # the environment's identifiers: infra/.env or the environment (#654)
sub="$AZURE_SUBSCRIPTION_ID"
rg="rg-newdayerp-dev"
root="$(cd "$(dirname "$0")/../.." && (pwd -W 2>/dev/null || pwd))"  # pwd -W: a Windows path in Git Bash

registry="$(az acr list -g "$rg" --subscription "$sub" --query "[0].name" -o tsv)"
login_server="$(az acr show -n "$registry" --subscription "$sub" --query loginServer -o tsv)"
az acr login -n "$registry" --subscription "$sub" >&2

server_image="$login_server/newday-server:$tag"
web_image="$login_server/newday-web:$tag"

# What the web app talks to in the dev environment. No scope list: the web app asks for the scopes the
# token service advertises in its discovery document (spec ui-permissions U92).
api_origin="https://api.dev.newdayerp.com"

docker build -f "$root/src/NewDay.Server/Dockerfile" -t "$server_image" "$root" >&2
docker build -f "$root/web/Dockerfile" -t "$web_image" "$root" \
  --build-arg VITE_API_BASE_URL="$api_origin" \
  --build-arg VITE_OIDC_AUTHORITY="$api_origin" >&2
docker push "$server_image" >&2
docker push "$web_image" >&2

echo "$server_image"
echo "$web_image"
