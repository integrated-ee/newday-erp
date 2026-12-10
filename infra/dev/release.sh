#!/usr/bin/env bash
# Rolls out a server and web image to the dev environment: starts PostgreSQL if the office-hours schedule
# has stopped it, runs the migration job (owner role) with the new server image, then updates the apps and
# waits for https://api.dev.newdayerp.com/health. Used by deploy.sh and the deploy-dev workflow.
# Usage: infra/dev/release.sh <server-image> <web-image>
set -euo pipefail
export MSYS_NO_PATHCONV=1  # Git Bash on Windows: keep /subscriptions/... scopes as they are

server_image="${1:?usage: release.sh <server-image> <web-image>}"
web_image="${2:?usage: release.sh <server-image> <web-image>}"
. "$(dirname "$0")/../env.sh"  # the environment's identifiers: infra/.env or the environment (#654)
sub="$AZURE_SUBSCRIPTION_ID"
rg="rg-newdayerp-dev"
pg="psql-newdayerp-dev"
api="https://api.dev.newdayerp.com"
az_() { az "$@" --subscription "$sub"; }
# Container app start/stop: ARM actions (the az CLI has no command for them).
app_action() { az rest --method post -o none   --url "https://management.azure.com/subscriptions/$sub/resourceGroups/$rg/providers/Microsoft.App/containerApps/$1/$2?api-version=2024-03-01"; }

# The kill switch stops the apps when the budget is spent; a deploy must not undo that.
status="$(az_ containerapp show -n server -g "$rg" --query properties.runningStatus -o tsv 2>/dev/null || true)"
if [ "$status" = "Stopped" ]; then
  echo "::error::The dev apps are stopped (budget kill switch?). Not deploying; see infra/README.md." >&2
  exit 1
fi

# The database: the `postgres` container app (fallback, see postgres-container.bicep) or the flexible
# server. The migration job's connection string says which one is in use.
db_host="$(az_ containerapp job show -n migrate -g "$rg" \
  --query "properties.template.containers[0].env[?name=='ConnectionStrings__newday'].value | [0]" -o tsv)"
if [[ "$db_host" == Host=postgres\;* ]]; then
  state="$(az_ containerapp show -n postgres -g "$rg" --query properties.runningStatus -o tsv)"
  if [ "$state" = "Stopped" ]; then
    echo "PostgreSQL is stopped (outside office hours); starting it. The 20:00 schedule stops it again." >&2
    app_action postgres start
  fi
  for _ in $(seq 1 60); do
    state="$(az_ containerapp show -n postgres -g "$rg" --query properties.runningStatus -o tsv)"
    [ "$state" = "Running" ] && break
    sleep 10
  done
  [ "$state" = "Running" ] || { echo "::error::The postgres container app is $state, not Running." >&2; exit 1; }
else
  state="$(az_ postgres flexible-server show -n "$pg" -g "$rg" --query state -o tsv)"
  if [ "$state" = "Stopped" ]; then
    echo "PostgreSQL is stopped (outside office hours); starting it. The 20:00 schedule stops it again." >&2
    az_ postgres flexible-server start -n "$pg" -g "$rg" -o none
  fi
  for _ in $(seq 1 60); do
    state="$(az_ postgres flexible-server show -n "$pg" -g "$rg" --query state -o tsv)"
    [ "$state" = "Ready" ] && break
    sleep 10
  done
  [ "$state" = "Ready" ] || { echo "::error::PostgreSQL is $state, not Ready." >&2; exit 1; }
fi

echo "Running migrations with $server_image" >&2
az_ containerapp job update -n migrate -g "$rg" --image "$server_image" -o none
execution="$(az_ containerapp job start -n migrate -g "$rg" --query name -o tsv)"
result="Running"
for _ in $(seq 1 60); do
  result="$(az_ containerapp job execution show -n migrate -g "$rg" --job-execution-name "$execution" --query properties.status -o tsv)"
  case "$result" in Succeeded|Failed|Stopped|Degraded) break ;; esac
  sleep 10
done
if [ "$result" != "Succeeded" ]; then
  echo "::error::Migration $execution ended $result." >&2
  az_ containerapp job logs show -n migrate -g "$rg" --execution "$execution" --container migrate --format text 2>/dev/null >&2 || true
  exit 1
fi

roll() {
  local app="$1" image="$2" current revision
  current="$(az_ containerapp show -n "$app" -g "$rg" --query "properties.template.containers[0].image" -o tsv)"
  if [ "$current" = "$image" ]; then
    # Same image: restart so the server picks up what the migration changed (e.g. the app role's password).
    revision="$(az_ containerapp show -n "$app" -g "$rg" --query properties.latestRevisionName -o tsv)"
    az_ containerapp revision restart -n "$app" -g "$rg" --revision "$revision" -o none
  else
    az_ containerapp update -n "$app" -g "$rg" --image "$image" -o none
  fi
}
roll server "$server_image"
roll web "$web_image"

echo "Waiting for $api/health" >&2
for _ in $(seq 1 30); do
  code="$(curl -s -o /dev/null -w '%{http_code}' --max-time 60 "$api/health" || true)"
  if [ "$code" = "200" ]; then echo "Healthy: $api/health" >&2; exit 0; fi
  sleep 10
done
echo "::error::$api/health did not answer 200 (last: $code)." >&2
exit 1
