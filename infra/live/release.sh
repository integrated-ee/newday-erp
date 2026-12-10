#!/usr/bin/env bash
# Rolls out a server and web image to the live environment: runs the migration job (owner role) with the
# new server image, then the dbinit job (the app role's rights in the key database), then updates the
# apps, checks that the new revisions are the ones running and waits for
# https://api.live.newdayerp.com/health. Used by deploy.sh, or by hand after build-images.sh.
#
#   infra/live/release.sh <server-image> <web-image>
#   infra/live/release.sh --database-only <server-image>     the two jobs only (deploy.sh, first deployment)
#
# These are the real books. PostgreSQL keeps 35 days of point-in-time restore, so the state just before a
# release can always be brought back (infra/README.md, live, "Restore"); the time is printed below.
set -euo pipefail
shopt -s inherit_errexit   # a command that fails inside $(...) stops the script too
export MSYS_NO_PATHCONV=1  # Git Bash on Windows: keep /subscriptions/... scopes as they are

usage="usage: release.sh <server-image> <web-image> | release.sh --database-only <server-image>"
database_only=false
if [ "${1:-}" = "--database-only" ]; then database_only=true; shift; fi
server_image="${1:?$usage}"
web_image=""
$database_only || web_image="${2:?$usage}"

. "$(dirname "$0")/../env.sh"  # the environment's identifiers: infra/.env or the environment (#654)
sub="$AZURE_SUBSCRIPTION_ID"
. "$(dirname "$0")/place.sh"   # location and rg: where the environment is, from main.bicepparam
api="https://api.live.newdayerp.com"
az_() { az "$@" --subscription "$sub"; }

# Someone stopped the apps on purpose: a release must not start them again behind their back.
status="$(az_ containerapp show -n server -g "$rg" --query properties.runningStatus -o tsv 2>/dev/null || true)"
if [ "$status" = "Stopped" ]; then
  echo "The live apps are stopped. Not releasing; start them first (infra/README.md)." >&2
  exit 1
fi

# The server the jobs talk to: after a restore that is the restored one (main.bicepparam).
pg_host="$(az_ containerapp job show -n dbinit -g "$rg" --query "properties.template.containers[0].env[?name=='PGHOST'].value | [0]" -o tsv)"
pg="${pg_host%%.*}"
[ -n "$pg" ] || { echo "Cannot tell which PostgreSQL server the jobs use." >&2; exit 1; }

state="Unknown"
for _ in $(seq 1 30); do
  state="$(az_ postgres flexible-server show -n "$pg" -g "$rg" --query state -o tsv)"
  [ "$state" = "Ready" ] && break
  sleep 10
done
[ "$state" = "Ready" ] || { echo "PostgreSQL $pg is $state, not Ready. Not releasing." >&2; exit 1; }

run_job() {  # <job> : start it, wait, show its log when it fails
  local job="$1" execution result="Running"
  execution="$(az_ containerapp job start -n "$job" -g "$rg" --query name -o tsv)"
  for _ in $(seq 1 60); do
    result="$(az_ containerapp job execution show -n "$job" -g "$rg" --job-execution-name "$execution" --query properties.status -o tsv)"
    case "$result" in Succeeded|Failed|Stopped|Degraded) break ;; esac
    sleep 10
  done
  if [ "$result" != "Succeeded" ]; then
    echo "Job $job ($execution) ended $result." >&2
    az_ containerapp job logs show -n "$job" -g "$rg" --execution "$execution" --container "$job" --format text 2>/dev/null >&2 || true
    exit 1
  fi
}

echo "Restore point before this release: $(date -u +%Y-%m-%dT%H:%M:%SZ)" >&2
echo "Running migrations on $pg with $server_image" >&2
az_ containerapp job update -n migrate -g "$rg" --image "$server_image" -o none
run_job migrate
# After migrate: the app role exists only once the first migration has created it.
echo "Granting the app role its rights in the key database" >&2
run_job dbinit

if $database_only; then
  echo "The database is ready." >&2
  exit 0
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

# The old revision keeps answering until the new one is ready, and for good if the new one never is: a
# healthy answer alone would not show which of them gave it.
settled() {  # <app> <image> : the newest revision is the ready one and runs this image
  local app="$1" image="$2" seen="" latest ready current
  for _ in $(seq 1 30); do
    seen="$(az_ containerapp show -n "$app" -g "$rg" -o tsv --query \
      "join(' ', [properties.latestRevisionName, properties.latestReadyRevisionName || 'none', properties.template.containers[0].image])")"
    read -r latest ready current <<< "$seen"
    if [ "$latest" = "$ready" ] && [ "$current" = "$image" ]; then return 0; fi
    sleep 10
  done
  echo "$app: the newest revision is not the ready one ($seen). The old one may still be serving." >&2
  return 1
}

roll server "$server_image"
roll web "$web_image"
settled server "$server_image"
settled web "$web_image"

# The request also wakes the server when it sleeps. With an IP allow-list, run this from an allowed address.
echo "Waiting for $api/health" >&2
code=""
for _ in $(seq 1 30); do
  code="$(curl -s -o /dev/null -w '%{http_code}' --max-time 60 "$api/health" || true)"
  if [ "$code" = "200" ]; then echo "Healthy: $api/health" >&2; exit 0; fi
  sleep 10
done
echo "$api/health did not answer 200 (last: $code)." >&2
exit 1
