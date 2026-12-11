#!/usr/bin/env bash
# Builds docs/ with MkDocs and deploys it to the private site https://docs.newdayerp.com (#461).
# macOS and Linux (Git Bash on Windows is not supported: the venv layout differs).
#   tools/publish-docs.sh                 publish origin/main's committed docs/ (refuses unless main's full CI passed)
#   tools/publish-docs.sh --invite <email> print an invitation link for a reader; send it only to that person,
#                                          privately: whoever opens it gets the reader role.
# Needs Python 3, Node (npx) and an `az login` with access to the subscription. The deployment token is
# read through az on each run, passed to the deploy client in the environment (never on a command line, which npm
# logs), and never stored. Every page needs an Entra sign-in and the invited role `docsreader`.
set -euo pipefail
. "$(git rev-parse --show-toplevel)/infra/env.sh"  # the subscription: infra/.env or the environment (#654)
subscription="$AZURE_SUBSCRIPTION_ID"
group="rg-newdayerp-shared"
app="newdayerp-docs"
domain="docs.newdayerp.com"
repo="integrated-ee/newday-erp"
swa_cli="@azure/static-web-apps-cli@2.1.0"
root=$(git rev-parse --show-toplevel)
cd "$root"

if [ "${1:-}" = "--invite" ]; then
  email="${2:?usage: publish-docs.sh --invite <email>}"
  az staticwebapp users invite --subscription "$subscription" -g "$group" -n "$app" \
    --authentication-provider aad --user-details "$email" --roles docsreader \
    --domain "$domain" --invitation-expiration-in-hours 168 --query invitationUrl -o tsv
  exit 0
fi

# Only origin/main's committed files, and only once its full CI passed: never a working tree or a branch.
git fetch -q origin main
sha=$(git rev-parse origin/main)
ci=$(gh api "repos/$repo/commits/$sha/status" --jq '[.statuses[] | select(.context == "local-ci")][0].state // "missing"')
if [ "$ci" != "success" ] && [ "${NEWDAY_DOCS_ANY_CI:-}" != "1" ]; then
  echo "publish-docs: full CI (local-ci) is $ci on origin/main $sha; run tools/main-ci.sh first." >&2
  exit 1
fi
tmp=$(mktemp -d "${TMPDIR:-/tmp}/newday-docs.XXXXXX")
trap 'rm -rf "$tmp"' EXIT
git archive "$sha" docs mkdocs.yml tools/requirements-docs.txt | tar -x -C "$tmp"

venv="${NEWDAY_DOCS_VENV:-$HOME/.newday-docs-venv}"
[ -x "$venv/bin/python" ] || python3 -m venv "$venv"
"$venv/bin/pip" install -q --disable-pip-version-check -r "$tmp/tools/requirements-docs.txt"
(cd "$tmp" && NO_MKDOCS_2_WARNING=1 "$venv/bin/mkdocs" build --clean -q)

token=$(az staticwebapp secrets list --subscription "$subscription" -g "$group" -n "$app" --query properties.apiKey -o tsv)
[ -n "$token" ] || { echo "publish-docs: no deployment token from az" >&2; exit 1; }
SWA_CLI_DEPLOYMENT_TOKEN="$token" npx --yes --logs-max=0 "$swa_cli" deploy "$tmp/.docs-site" --env production >/dev/null
unset token
echo "publish-docs: deployed origin/main ${sha:0:7} to https://$domain"
