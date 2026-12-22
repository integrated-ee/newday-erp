#!/usr/bin/env bash
# Rolls out a server and web image to the live environment: runs the migration job (owner role) with the
# new server image, then the dbinit job (the app role's rights in the key database), then updates the
# apps, checks that the new revisions are the ones running and waits for
# https://api.live.newdayerp.com/health. Used by deploy.sh, or by hand after build-images.sh.
#
#   infra/live/release.sh <server-image> <web-image>
#   infra/live/release.sh --stop-old-server <server-image> <web-image>   do not ask; stop the old server first
#   infra/live/release.sh --database-only <server-image>     the two jobs only (deploy.sh, first deployment)
#
# The old server answers until the new one is ready, except when the new version keeps a projection or a
# list index that the database does not have yet. Its first start builds it once, and what an old server
# commits after that is missing from it (#826). So after the migration the new image is asked what its
# first start would build. If anything, the old server stops before the new one starts: a short
# interruption. If the image cannot tell, nothing is stopped or rolled (infra/README.md, live, "New
# projections").
#
# These are the real books. PostgreSQL keeps 35 days of point-in-time restore, so the state just before a
# release can always be brought back (infra/README.md, live, "Restore"); the time is printed below.
set -euo pipefail
shopt -s inherit_errexit   # a command that fails inside $(...) stops the script too
export MSYS_NO_PATHCONV=1  # Git Bash on Windows: keep /subscriptions/... scopes as they are

usage="usage: release.sh [--stop-old-server] <server-image> <web-image> | release.sh --database-only <server-image>"
database_only=false
ask=true
case "${1:-}" in
  --database-only) database_only=true; shift ;;
  --stop-old-server) ask=false; shift ;;
esac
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

# What the question to the new image needs, looked at before anything changes.
if $ask && ! $database_only; then
  if ! az extension show -n containerapp -o none 2>/dev/null; then
    echo "az needs its containerapp extension to read the new image's answer: az extension add --name containerapp" >&2
    exit 1
  fi
  if ! az_ containerapp job show -n check-new-projections -g "$rg" -o none; then
    echo "No job check-new-projections in $rg (see above). Run infra/live/deploy.sh once: it creates the job, then releases." >&2
    exit 1
  fi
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

image_of() { az_ containerapp show -n "$1" -g "$rg" --query "properties.template.containers[0].image" -o tsv; }  # <app>

echo "Restore point before this release: $(date -u +%Y-%m-%dT%H:%M:%SZ)" >&2
old_server_image="" old_web_image=""
if ! $database_only; then
  old_server_image="$(image_of server)"
  old_web_image="$(image_of web)"
  echo "Images before this release: $old_server_image $old_web_image" >&2
fi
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

# Asks an image what its first start would build on the database: the job check-new-projections, which signs
# in as the server does and writes nothing. Prints the names of the projections and list indexes; returns 0
# when there are none, 3 when there are some, 1 when it cannot tell. Azure shows a job's log only while the
# job runs, so the job stays up for a minute after its answer (apps.bicep) and the log is read at every
# look. The answer counts only when the job then ends the way the answer says.
# (|| return 1 here and below: the callers handle the result, and there bash does not stop at an error.)
new_projections() {  # <server-image>
  local job="check-new-projections" run execution status="" seen log="" problem="" names answer=0
  run="release-$(date -u +%Y%m%d%H%M%S)-$RANDOM"  # tells this answer from any other
  az_ containerapp job update -n "$job" -g "$rg" --image "$1" --set-env-vars "CheckNewProjections__Run=$run" -o none || return 1
  execution="$(az_ containerapp job start -n "$job" -g "$rg" --query name -o tsv)" || return 1
  for _ in $(seq 1 90); do
    if ! grep -q " run=$run .* end" <<< "$log"; then
      if seen="$(az_ containerapp job logs show -n "$job" -g "$rg" --execution "$execution" --container "$job" \
          --tail 300 --format text 2>&1 < /dev/null)" && [ -n "$seen" ]; then log="$seen"; else problem="$seen"; fi
    fi
    status="$(az_ containerapp job execution show -n "$job" -g "$rg" --job-execution-name "$execution" --query properties.status -o tsv)" || status=""
    case "$status" in Succeeded|Failed|Stopped|Degraded) break ;; esac
    sleep 5
  done
  names="$(projection_answer "$run" <<< "$log")" || answer=$?
  case "$answer $status" in
    "0 Succeeded") return 0 ;;
    "3 Failed") echo "$names"; return 3 ;;
  esac
  echo "Job $job ($execution) ended ${status:-unknown}, without an answer that fits. What could be read of its log:" >&2
  sed 's/^/  /' <<< "${log:-nothing. $problem}" >&2
  return 1
}

# Reads the answer in the job's log on standard input: the one line
#   newday-check-new-projections run=<run> exit=<0|3> count=<n> names=<a,b,c> end
# that the server's check-new-projections mode prints last (src/NewDay.Host/ProjectionModes.cs). Prints the
# names and returns the exit code in it; returns 1 when the line is missing, cut short, of another run or
# does not add up.
projection_answer() {  # <run>
  local line exit_code count names found
  line="$(grep -oE "newday-check-new-projections run=$1 exit=[0-9]+ count=[0-9]+ names=[a-z0-9.,-]* end" | sort -u)" || return 1
  [ "$(grep -c . <<< "$line")" = 1 ] || return 1
  read -r _ _ exit_code count names _ <<< "$line"
  names="$(tr ',' '\n' <<< "${names#names=}")"
  found="$(grep -c . <<< "$names" || true)"
  [ "$count" = "count=$found" ] || return 1
  case "$exit_code $found" in
    "exit=0 0") return 0 ;;
    "exit=3 0") return 1 ;;
    "exit=3 "*) echo "$names"; return 3 ;;
  esac
  return 1
}

# The server's revisions that run another image than the new one and are active or may still have a replica:
# "<name> <active> <replicas>", one a line. A missing number of replicas is not zero, and an empty list of
# revisions is an error, because the server has at least one. An image named by a tag may have changed under
# the same name, so a revision counts as the new version's own only when both name the same digest.
old_server_revisions() {
  local own="" revisions
  case "$server_image" in *@sha256:*) own="$server_image" ;; esac
  revisions="$(az_ containerapp revision list -n server -g "$rg" --all -o tsv \
    --query "[].[name, properties.active, properties.replicas, properties.template.containers[0].image]" < /dev/null | tr -d '\r')" || return 1
  [ -n "$revisions" ] || return 1
  awk -F '\t' -v own="$own" '$4 != own && (tolower($2) != "false" || $3 != "0") { print $1, tolower($2), $3 }' <<< "$revisions"
}

# Stops the old server, and with it its workers: deactivates its revisions, also a sleeping one, which the
# next request would wake, and returns once none of them has a replica left (Azure gives a container 30
# seconds to end). The app itself is not stopped, so this release goes on and can be run again.
stop_old_server() {
  local left revision active
  left="$(old_server_revisions)" || { echo "Cannot tell which revisions of the server run." >&2; return 1; }
  while read -r revision active _; do
    if [ -n "$revision" ] && [ "$active" != "false" ]; then
      echo "Deactivating $revision" >&2
      az_ containerapp revision deactivate -n server -g "$rg" --revision "$revision" -o none < /dev/null || return 1
    fi
  done <<< "$left"
  for _ in $(seq 1 60); do
    if left="$(old_server_revisions)" && [ -z "$left" ]; then return 0; fi
    sleep 5
  done
  echo "An old server still runs after five minutes (revision, active, replicas): ${left:-unknown}" >&2
  return 1
}

# How service comes back when the release fails after it began to stop the old server.
stopping=false
explain_stopped() {
  local code=$? before="$old_server_image $old_web_image"
  if [ "$code" -eq 0 ] || ! $stopping; then return; fi
  if [ "$old_server_image" = "$server_image" ]; then before="<server-image> <web-image>   (the first run of this release named them)"; fi
  cat >&2 <<EOF

This release stopped the old server, or tried to, and no new one is known to work: $api may not answer.
  Go on:    put right what failed and run the same release again. Every step can be repeated.
  Go back:  bash infra/live/release.sh --stop-old-server $before
            If its migration fails because the database is newer than that version, going back is not
            possible: go on, or restore to the restore point above (infra/README.md, live, "Restore").
EOF
}
trap explain_stopped EXIT

roll() {
  local app="$1" image="$2" current revision active
  current="$(image_of "$app")"
  if [ "$current" = "$image" ]; then
    revision="$(az_ containerapp show -n "$app" -g "$rg" --query properties.latestRevisionName -o tsv)"
    active="$(az_ containerapp revision show -n "$app" -g "$rg" --revision "$revision" --query properties.active -o tsv)"
    case "$active" in
      # A release that did not get further had stopped it.
      [Ff]alse*) az_ containerapp revision activate -n "$app" -g "$rg" --revision "$revision" -o none ;;
      # Same image: restart so the server picks up what the migration changed (e.g. the app role's password).
      *) az_ containerapp revision restart -n "$app" -g "$rg" --revision "$revision" -o none ;;
    esac
  else
    az_ containerapp update -n "$app" -g "$rg" --image "$image" -o none
  fi
}

# An old revision that was not stopped keeps answering until the new one is ready, and for good if the new
# one never is: a healthy answer alone would not show which of them gave it.
settled() {  # <app> <image> : the newest revision is the ready one and runs this image
  local app="$1" image="$2" seen="" latest ready current
  for _ in $(seq 1 30); do
    seen="$(az_ containerapp show -n "$app" -g "$rg" -o tsv --query \
      "join(' ', [properties.latestRevisionName, properties.latestReadyRevisionName || 'none', properties.template.containers[0].image])")"
    read -r latest ready current <<< "$seen"
    if [ "$latest" = "$ready" ] && [ "$current" = "$image" ]; then return 0; fi
    sleep 10
  done
  echo "$app: the newest revision is not the ready one ($seen)." >&2
  if [ "$app" != server ] || ! $stopping; then echo "The old one may still be serving." >&2; fi
  return 1
}

# May the old server run beside the new one?
stop=true
if $ask; then
  echo "Asking $server_image what its first start would build" >&2
  answer=0
  built="$(new_projections "$server_image")" || answer=$?
  case "$answer" in
    0) stop=false
       echo "Nothing: the old server answers until the new one is ready." >&2 ;;
    3) echo "These projections and list indexes, so the old server must stop first:" >&2
       sed 's/^/  /' <<< "$built" >&2 ;;
    *) cat >&2 <<EOF
It cannot tell, so nothing is stopped or rolled and the old server goes on. Do not leave it like this: the
database is migrated, and if that raised the schema, the old server cannot start again after it next sleeps.
Run the release again, or without the question, which stops the old server first:
  bash infra/live/release.sh --stop-old-server $server_image $web_image
EOF
       exit 1 ;;
  esac
fi
if $stop; then
  echo "Stopping the old server: $api does not answer until the new one is ready" >&2
  stopping=true  # before it is done: a stop that fails halfway may have stopped it
  stop_old_server || { echo "The old server is not known to have stopped, so the new one is not started." >&2; exit 1; }
fi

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
