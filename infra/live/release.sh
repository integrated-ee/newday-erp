#!/usr/bin/env bash
# Rolls out a server and web image to the live environment: runs the migration job (owner role) with the
# new server image, then the dbinit job (the app role's rights in the key database), then updates the
# apps, checks that the new revisions are the ones running and waits for
# https://api.live.newdayerp.com/health. Used by deploy.sh, or by hand after build-images.sh. Needs bash
# 4.4 or newer; macOS brings 3.2.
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
# projections"). Once the new server answers, its image is asked again: then nothing may be left to build. And
# no old server may run any more, whether this script stopped it or left that to Azure.
# --stop-old-server stops the old server before the migration, because that may fill tables too (#877).
#
# These are the real books. PostgreSQL keeps 35 days of point-in-time restore, so the state just before a
# release can always be brought back (infra/README.md, live, "Restore"); the time is printed below.
set -euo pipefail
# inherit_errexit: a command that fails inside $(...) stops the script too. The option came with bash 4.4.
shopt -s inherit_errexit 2>/dev/null || { echo "release.sh needs bash 4.4 or newer; this is $BASH_VERSION. On a Mac: brew install bash." >&2; exit 1; }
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
by_hand='infra/README.md, live, "Building everything again by hand"'
az_() { az "$@" --subscription "$sub"; }

# Is there really no such job? Only a list of the jobs shows that: one that has `migrate`, and not this one. A
# command on the job may fail for any reason.
no_job() {  # <job>
  local jobs
  jobs="$(az_ containerapp job list -g "$rg" --query "[].name" -o tsv | tr -d '\r')" || return 1
  grep -qx migrate <<< "$jobs" && ! grep -qx "$1" <<< "$jobs"
}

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
    if no_job check-new-projections; then
      echo "No job check-new-projections in $rg. This creates it, then makes this release:" >&2
      echo "  SERVER_IMAGE=$server_image WEB_IMAGE=$web_image bash infra/live/deploy.sh" >&2
    else
      echo "Cannot tell whether $rg has the job check-new-projections (see above). Nothing was changed: run the same release again." >&2
    fi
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

# What a job said that has ended. Azure's own command shows a log only while the job runs, and one that refuses at once is
# gone before anybody looks, so the log is read at every look and otherwise comes from Log Analytics, which has it some
# minutes later (infra/README.md, live, "New projections", reads it the same way).
stored_log() {  # <execution>
  local workspace seen=""
  workspace="$(az_ containerapp env show -n cae-newdayerp-live -g "$rg" --query properties.appLogsConfiguration.logAnalyticsConfiguration.customerId -o tsv < /dev/null | tr -d '\r')" || return 1
  [ -n "$workspace" ] || return 1
  for _ in $(seq 1 20); do
    seen="$(az_ monitor log-analytics query --workspace "$workspace" --query "[].Log_s" -o tsv --analytics-query \
      "ContainerAppConsoleLogs_CL | where ContainerGroupName_s startswith '$1' | order by _timestamp_d asc" < /dev/null)" || return 1
    if [ -n "$seen" ]; then echo "$seen"; return 0; fi
    sleep 15
  done
  return 1
}

refused=false  # the migration refused the image before it opened the database
run_job() {  # <job> : start it, wait, show its log when it fails
  local job="$1" execution result="Running" log="" seen required=""
  execution="$(az_ containerapp job start -n "$job" -g "$rg" --query name -o tsv | tr -d '\r')"
  for _ in $(seq 1 120); do
    result="$(az_ containerapp job execution show -n "$job" -g "$rg" --job-execution-name "$execution" --query properties.status -o tsv | tr -d '\r')"
    if [ "$result" = Succeeded ]; then return 0; fi
    if seen="$(az_ containerapp job logs show -n "$job" -g "$rg" --execution "$execution" --container "$job" --tail 300 --format text 2>/dev/null < /dev/null)" \
        && [ -n "$seen" ]; then log="$seen"; fi
    case "$result" in Failed|Stopped|Degraded) break ;; esac
    sleep 5
  done
  echo "Job $job ($execution) ended $result." >&2
  if [ "$job" = migrate ]; then
    required="$(az_ containerapp job show -n migrate -g "$rg" --query "properties.template.containers[0].env[?name=='EInvoicing__RequiredChannels'].value | [0]" -o tsv | tr -d '\r')" || required=""
    case "$required" in None|null) required="" ;; esac
  fi
  if [ -z "$log" ] || { [ "$job" = migrate ] && ! grep -q "Unhandled exception" <<< "$log"; }; then
    if [ -n "$log" ]; then printf '%s\n' "$log" >&2; log=""; fi  # what there is of it so far
    if [ -n "$required" ]; then
      echo "This environment requires the e-invoice channels $required. An image without a module that connects them is refused" >&2
      echo "before the database changes. So look first whether this is the right image: $server_image" >&2
    fi
    # No server answers meanwhile, so nobody should have to wait for the way out.
    if $stopping && [ "$old_server_image" != "$server_image" ]; then
      printf '%s\n' "The old server is stopped. You need not wait for the log to bring it back:" "$(way_back)" >&2
    fi
    echo "Waiting for the job's log, which can take five minutes (Ctrl-C skips this)" >&2
    if seen="$(stored_log "$execution")"; then log="$seen"; fi
  fi
  if [ -n "$log" ]; then
    printf '%s\n' "$log" >&2
  else
    echo "Its whole log could not be read. infra/README.md, live, \"New projections\", says how to read it later; the run is $execution." >&2
  fi
  # The words of EInvoiceRequiredChannels.CheckBuild and From (src/NewDay.Modules.EInvoicing).
  if [ "$job" = migrate ] && grep -qE "The setting EInvoicing:RequiredChannels (requires|has|is written)" <<< "$log"; then
    refused=true
    echo "The migration refused $server_image before it opened the database: nothing in the database has changed." >&2
    echo "Release an image that connects the channels ${required:-in the message}, or correct NEWDAY_REQUIRED_CHANNELS and run deploy.sh" >&2
    echo "(infra/README.md, live, \"A server with modules of your own\")." >&2
  fi
  exit 1
}

image_of() { az_ containerapp show -n "$1" -g "$rg" --query "properties.template.containers[0].image" -o tsv | tr -d '\r'; }  # <app>
newest_revision() { az_ containerapp show -n "$1" -g "$rg" --query properties.latestRevisionName -o tsv | tr -d '\r'; }  # <app>

# ---- how a run that ends early says what to do --------------------------------------------------------------

stage=start      # start, migrating, migrated, rolling, then answers: the new server does
stopping=false   # the old server is stopped or may be, by this run or by one before it
others=""        # the old revisions that were active beside the new one at the last look
released=false   # everything is done
worked="" old_server_image="" old_web_image=""   # the revision that worked last, and the images from before
newest=""        # the server's newest revision at the start
keep=""          # the same if it is of this very version: then only the others are old
new_revision=""  # the new server's revision, once Azure has named it
go_on=""         # the way on when running the same release again is not enough

on_signal_exit() { trap 'exit 129' HUP; trap 'exit 130' INT; trap 'exit 143' TERM; }

# The app names its newest image, not the one that worked: a run that failed may have rolled web as well.
way_back() {
  local server_before="$old_server_image" web_before="$old_web_image" named=""
  if [ -z "$server_before" ] || [ "$server_before" = "$server_image" ]; then server_before="<server-image>" web_before="<web-image>"; fi
  if [ "$named_image" != "$old_server_image" ]; then web_before="<web-image>"; fi
  case "$server_before $web_before" in *"<"*) named=$'\n            with the images that the first run of this release printed' ;; esac
  echo "  Go back:  bash infra/live/release.sh --stop-old-server $server_before $web_before$named
            If its migration fails because the database is newer than that version, going back is not possible:
            go on, or restore to the restore point that the first run of this release printed
            (infra/README.md, live, \"Restore\")."
}

# At every end of the script, also after Ctrl-C or a closed terminal. It does not look at the exit code: after
# a signal that can be 0. The way on comes first, except after a migration that failed with the server stopped: that
# is seldom put right quickly, and nothing answers meanwhile.
explain() {
  if $released; then return; fi
  local now back forward back_first=false
  case "$stage" in rolling|answers) if $stopping && [ -z "$go_on" ]; then last_look; fi ;; esac
  if [ "$stage" = answers ]; then
    now="The new server answers at $api, but this release is not finished."
  elif $stopping && [ -z "$others" ]; then
    now="The old server is stopped, or may be, and no new one is known to work: $api may not answer."
    # Not when this run is itself the way back.
    if [ "$stage" = migrating ] && [ "$old_server_image" != "$server_image" ]; then
      back_first=true
      now="$now"$'\n'"The migration is not known to have succeeded, so try the way back first:"
    fi
  elif [ "$stage" = rolling ]; then
    now="The new version is not known to work. The old one may still be the one that answers."
  elif [ "$stage" = migrating ] || [ "$stage" = migrated ]; then
    if $refused; then  # nothing to finish: the old server and the database are as they were
      printf '\n%s\n' "No server was stopped or started, and the database is as it was." >&2
      return
    fi
    now="No server was stopped or started"
    if [ -n "$worked" ]; then now="$now, so the old one goes on"; fi
    cat >&2 <<END

$now. But the database may be migrated already, and if that raised its
schema, the old server cannot start again after it next sleeps. So do not leave it like this: run the release again.
END
    return
  else
    return
  fi
  forward="  Go on:    ${go_on:-put right what failed and run the same release again. Every step can be repeated.}"
  # deploy.sh sets single revision mode at its beginning, in which Azure may start the stopped server again.
  if $stopping; then
    forward="$forward
            The release is: bash infra/live/release.sh $($ask || echo "--stop-old-server ")$server_image $web_image
            Not deploy.sh, also when that made this release: it may start the old server again."
  fi
  back="$(way_back)"
  if $back_first; then printf '%s\n' "" "$now" "$back" "$forward" >&2; else printf '%s\n' "" "$now" "$forward" "$back" >&2; fi
}

# ---- the server's revisions ---------------------------------------------------------------------------------

# Every revision of the server: "<name> <active> <replicas> <image>", one a line, with tabs between.
server_revisions() {
  az_ containerapp revision list -n server -g "$rg" --all -o tsv \
    --query "[].[name, properties.active, properties.replicas, properties.template.containers[0].image]" < /dev/null | tr -d '\r'
}

# The old ones that are active or may still have a replica: "<name> <active> <replicas>". A missing number of
# replicas is not zero, and an empty list of revisions is an error, because the server has at least one.
old_server_revisions() {
  local revisions
  revisions="$(server_revisions)" || return 1
  [ -n "$revisions" ] || return 1
  awk -F '\t' -v keep="$keep" '$1 != keep && (tolower($2) != "false" || $3 != "0") { print $1, tolower($2), $3 }' <<< "$revisions"
}

# Stops the old server, and with it its workers: deactivates its revisions, also a sleeping one, which the
# next request would wake, and returns once none of them has a replica left. The number of replicas that Azure
# gives may run ahead of a container that is still ending (it gets 30 seconds), so 40 seconds later the
# replicas themselves are listed. The app is not stopped, so this release goes on and can be run again.
# (|| return 1 here and below: the callers handle the result, and there bash does not stop at an error.)
stop_old_server() {
  local left revision active old replicas look
  left="$(old_server_revisions)" || { echo "Cannot tell which revisions of the server run." >&2; return 1; }
  old="$(awk '{ print $1 }' <<< "$left")"
  # A run before this one may have stopped it: then the list does not have it any more.
  if [ -n "$worked" ] && [ "$worked" != "$keep" ]; then old="$(sort -u <<< "$old"$'\n'"$worked" | grep .)"; fi
  if [ -z "$old" ]; then return 0; fi
  while read -r revision active _; do
    if [ -n "$revision" ] && [ "$active" != "false" ]; then
      echo "Deactivating $revision" >&2
      az_ containerapp revision deactivate -n server -g "$rg" --revision "$revision" -o none < /dev/null || return 1
    fi
  done <<< "$left"
  for look in $(seq 1 60); do
    if left="$(old_server_revisions)" && [ -z "$left" ]; then break; fi
    if [ "$look" = 60 ]; then
      echo "An old server still runs after five minutes (revision, active, replicas): ${left:-unknown}" >&2
      return 1
    fi
    sleep 5
  done
  sleep 40
  while read -r revision; do
    for look in $(seq 1 12); do
      if replicas="$(az_ containerapp replica list -n server -g "$rg" --revision "$revision" --query "[].name" -o tsv < /dev/null)" \
          && [ -z "$replicas" ]; then break; fi
      if [ "$look" = 12 ]; then echo "$revision may still run (its replicas: ${replicas:-unknown})." >&2; return 1; fi
      sleep 5
    done
  done <<< "$old"
}

stop_first() {
  if $stopping || { [ -n "$keep" ] && [ "$worked" = "$keep" ]; }; then
    echo "Making sure that no old server runs" >&2
  else
    echo "Stopping the old server: $api does not answer until the new one is ready" >&2
  fi
  echo "Waiting until its last replica is gone can take five minutes." >&2
  # In single revision mode an update starts the revision that worked last again, although it was deactivated, and
  # keeps it until the new one is ready (seen on dev, 30 Dec 2026). In multiple mode it stays as it is.
  if ! az_ containerapp revision set-mode -n server -g "$rg" --mode multiple -o none; then
    echo "Cannot set the server to multiple revision mode, in which a stopped server stays stopped. This run stopped nothing." >&2
    exit 1
  fi
  stopping=true  # before it is done: a stop that fails halfway may have stopped it
  stop_old_server || { echo "The old server is not known to have stopped, so no new one is started." >&2; exit 1; }
}

# Single revision mode, in which Azure deactivates an old revision once the new one is ready. Only while a ready server
# runs: with every revision stopped, Azure might start the one that worked last.
single_mode() {
  local mode
  mode="$(az_ containerapp show -n server -g "$rg" --query properties.configuration.activeRevisionsMode -o tsv | tr -d '\r')"
  case "$mode" in [Ss]ingle) return 0 ;; esac
  echo "Setting the server back to single revision mode" >&2
  az_ containerapp revision set-mode -n server -g "$rg" --mode single -o none
}

# Does an old server run beside the new one? Puts the active old revisions in others. Returns 0 when there is
# none, 1 when there is one, and 2 when it cannot tell: Azure gives no list, or one without the new revision.
beside_new() {
  local revisions
  others=""
  revisions="$(server_revisions)" || return 2
  others="$(awk -F '\t' -v new="$new_revision" \
    '$1 != "" && $1 != new && tolower($2) != "false" { printf "%s%s", sep, $1; sep = ", " }' <<< "$revisions")"
  if [ -n "$others" ]; then return 1; fi
  awk -F '\t' -v new="$new_revision" '$1 == new { listed = 1 } END { exit !listed }' <<< "$revisions" || return 2
}

# Says that one does, and what to do about it. The rebuild is left out only when no projection can miss anything:
# the new version built nothing, and the old server is the one from before, with no other version started since.
runs_beside() {
  echo "An old server runs beside the new one ($others)." >&2
  if ! $stopping && [ "$others" = "$worked" ] && [ "$others" = "$newest" ]; then
    echo "The new version built nothing, so no projection misses what the old one saves. But only one server may" >&2
    echo "run at a time: the workers and the erasure log expect that." >&2
    go_on="bash infra/live/release.sh --stop-old-server $server_image $web_image
            This stops the old server first and then makes the same release again."
  else
    echo "What the old one saves is missing from the projections that it does not know, and nothing notices. Nor would" >&2
    echo "the next run of this release: it sees only what runs then. So the rebuild comes first." >&2
    go_on="deactivate $others, stop the server and run the job rebuild-projections
            ($by_hand). Then run the same release again."
  fi
}

# Says that nobody knows. After a stop the next run of the release cannot find out either, so a person has to look.
cannot_see() {
  echo "Cannot tell whether an old server runs beside the new one." >&2
  if $stopping; then
    go_on="see whether an old revision of the server is active. If so, deactivate it, stop the server and run
            the job rebuild-projections ($by_hand).
            Then put right what failed and run the same release again."
  fi
}

# For a run that ends early after a stop. The new server may have built projections by then. If an old one runs beside
# it, only the rebuild helps, and only this run can still say so. A second Ctrl-C ends this look and not the script.
last_look() {
  local beside=0
  trap : HUP INT TERM
  echo "Looking once more for an old server that runs (Ctrl-C skips this)" >&2
  if [ -z "$new_revision" ]; then  # it ended before Azure had named the new one, which may still name the one from before
    new_revision="$(newest_revision server)" || new_revision=""
    if [ "$new_revision" = "$newest" ] && [ -z "$keep" ]; then new_revision=""; fi
  fi
  if [ -n "$new_revision" ]; then
    beside_new || beside=$?
  else  # an active revision may then be the old one or the new one, so only a list without any says something
    server_revisions | awk -F '\t' 'tolower($2) != "false" { active = 1 } END { exit NR == 0 || active }' || beside=2
  fi
  case "$beside" in 0) ;; 1) runs_beside ;; *) cannot_see ;; esac
}

# ---- the question -------------------------------------------------------------------------------------------

# Asks an image what its first start would build on the database: the job check-new-projections, which signs
# in as the server does and writes nothing. Prints the names of the projections and list indexes; returns 0
# when there are none, 3 when there are some, and anything else when it cannot tell: 2 when the image may not
# know the question, and otherwise 1. An image from before #826 starts as a server in this job and fails, and an
# environment from before it has no such job. Azure shows a job's log only while the job runs, so the job stays
# up for a minute after its answer (apps.bicep) and the log is read at every look. The answer counts only when
# the job then ends the way the answer says.
ask_image() {  # <server-image>
  local job="check-new-projections" run execution status="" seen log="" problem="" names answer=0
  on_signal_exit  # it runs in $(...), which does not have the script's traps
  run="release-$(date -u +%Y%m%d%H%M%S)-$RANDOM"  # tells this answer from any other
  if ! az_ containerapp job update -n "$job" -g "$rg" --image "$1" --set-env-vars "CheckNewProjections__Run=$run" -o none; then
    if no_job "$job"; then return 2; fi
    return 1
  fi
  execution="$(az_ containerapp job start -n "$job" -g "$rg" --query name -o tsv)" || return 1
  for _ in $(seq 1 90); do
    if ! grep -q " run=$run .* end" <<< "$log"; then
      if seen="$(az_ containerapp job logs show -n "$job" -g "$rg" --execution "$execution" --container "$job" \
          --tail 300 --format text 2>&1 < /dev/null)" && [ -n "$seen" ]; then log="$seen"; else problem="${seen:-$problem}"; fi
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
  if [ "$status" = Failed ] && ! grep -q "newday-check-new-projections " <<< "$log"; then return 2; fi
  return 1
}

# The answer that decides whether the old server must stop first: anything but 0 and 3 is "cannot tell".
new_projections() {  # <server-image>
  ask_image "$1"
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

# ---- rolling the apps ---------------------------------------------------------------------------------------

rolled=""  # the revision that the last roll put the image on

roll() {  # <app> <image>
  local app="$1" image="$2" current before active
  rolled=""
  current="$(image_of "$app")"
  before="$(newest_revision "$app")"
  [ -n "$before" ] || { echo "Cannot tell which revision of $app is the newest, so $app is not touched." >&2; return 1; }
  if [ "$current" = "$image" ]; then
    active="$(az_ containerapp revision show -n "$app" -g "$rg" --revision "$before" --query properties.active -o tsv)"
    case "$active" in
      # A release that did not get further had stopped it.
      [Ff]alse*) az_ containerapp revision activate -n "$app" -g "$rg" --revision "$before" -o none ;;
      # Same image: restart so the server picks up what the migration changed (e.g. the app role's password).
      *) az_ containerapp revision restart -n "$app" -g "$rg" --revision "$before" -o none ;;
    esac
    rolled="$before"
    return 0
  fi
  az_ containerapp update -n "$app" -g "$rg" --image "$image" -o none
  # Azure may name the revision from before for a while yet. Taken for the new one it would look ready at once, and
  # the new one would look like an old server.
  for _ in $(seq 1 30); do
    if rolled="$(newest_revision "$app")" && [ -n "$rolled" ] && [ "$rolled" != "$before" ]; then return 0; fi
    sleep 10
  done
  rolled=""
  echo "Cannot tell which revision of $app is the new one: after five minutes Azure still names $before, as before the update." >&2
  return 1
}

# An old revision that was not stopped keeps answering until the new one is ready, and for good if the new
# one never is: a healthy answer alone would not show which of them gave it.
settled() {  # <app> <image> : the newest revision is the ready one and runs this image
  local app="$1" image="$2" seen="" latest ready current beside
  for _ in $(seq 1 30); do
    # After a stop no old revision may be active, not even for a moment. Multiple mode keeps Azure from starting one;
    # this shows if one starts all the same.
    if $stopping; then
      beside=0
      beside_new || beside=$?
      if [ "$beside" = 1 ]; then runs_beside; return 1; fi  # 2, cannot tell: the last look at the end decides
    fi
    seen="$(az_ containerapp show -n "$app" -g "$rg" -o tsv --query \
      "join(' ', [properties.latestRevisionName, properties.latestReadyRevisionName || 'none', properties.template.containers[0].image])")"
    read -r latest ready current <<< "$seen"
    if [ "$latest" = "$ready" ] && [ "$current" = "$image" ]; then return 0; fi
    sleep 10
  done
  echo "$app: the newest revision is not the ready one ($seen)." >&2
  return 1
}

# ---- the release --------------------------------------------------------------------------------------------

echo "Restore point before this run: $(date -u +%Y-%m-%dT%H:%M:%SZ)" >&2
same=false
if ! $database_only; then
  # Which server worked last, and does it still run? Its image is the one to go back to. After a release that
  # failed, the app names the new version's image instead, and the server that worked may be stopped.
  named_image="$(image_of server)"
  old_web_image="$(image_of web)"
  worked="$(az_ containerapp show -n server -g "$rg" --query properties.latestReadyRevisionName -o tsv | tr -d '\r')" || worked=""
  line="$(server_revisions | awk -F '\t' -v worked="$worked" 'worked != "" && $1 == worked { print tolower($2), $4 }')" || line=""
  read -r active old_server_image <<< "$line"
  newest="$(newest_revision server)"
  # An image named by a tag may have changed under the same name, so only a digest shows the same version.
  case "$server_image" in *@sha256:*) if [ "$named_image" = "$server_image" ]; then keep="$newest"; fi ;; esac
  trap explain EXIT
  on_signal_exit
  case "$active $old_server_image" in
    "true "?*)
      if [ "$old_server_image $old_web_image" = "$server_image $web_image" ]; then same=true; fi
      echo "Images before this run: $old_server_image $old_web_image" >&2 ;;
    "false "?*)
      stopping=true
      echo "The server that worked last is stopped, as after a run of this release that failed: $api may not" >&2
      echo "answer until a new one is ready. It is $worked with the image $old_server_image" >&2 ;;
    *)
      worked="" old_server_image=""
      if [ "$named_image $old_web_image" = "$server_image $web_image" ]; then same=true; fi
      echo "Cannot tell which server answers now: Azure names no ready revision, or one that it does not list." >&2
      echo "Images that the apps name: $named_image $old_web_image" >&2 ;;
  esac
  echo "If a run of this release has failed before, the restore point and the images that the first one printed count." >&2
  echo "If one of them named the rebuild, that comes first: this run cannot see that an old server ran beside the new one." >&2
  if $same; then
    echo "Both images are the ones from before, so this run brings no new version: it migrates, checks and restarts." >&2
  fi
  # Before the migration: what that fills from the books is then complete.
  if ! $ask; then stop_first; fi
fi

stage=migrating
echo "Running migrations on $pg with $server_image" >&2
az_ containerapp job update -n migrate -g "$rg" --image "$server_image" -o none
run_job migrate
stage=migrated
# After migrate: the app role exists only once the first migration has created it.
echo "Granting the app role its rights in the key database" >&2
run_job dbinit

if $database_only; then
  echo "The database is ready." >&2
  exit 0
fi

# May the old server run beside the new one?
if $ask; then
  echo "Asking $server_image what its first start would build" >&2
  answer=0
  built="$(new_projections "$server_image")" || answer=$?
  case "$answer" in
    0) if $stopping; then
         # No server answers, so it costs little to stop every other version too, such as one that did not work.
         echo "Nothing." >&2
         stop_first
       elif [ -n "$worked" ] && [ "$worked" = "$newest" ] && [ "$named_image" = "$server_image" ]; then
         echo "Nothing: the server that answers has this image already, so it only restarts." >&2
       elif [ -n "$worked" ]; then
         echo "Nothing: the old server answers until the new one is ready." >&2
       else
         echo "Nothing, so an old server may run until the new one is ready." >&2
       fi ;;
    3) echo "These projections and list indexes, so no old server may run beside the new one:" >&2
       sed 's/^/  /' <<< "$built" >&2
       stop_first ;;
    *) echo "It cannot tell, so no server is stopped or started. A release without the question stops the old one first:" >&2
       echo "  bash infra/live/release.sh --stop-old-server $server_image $web_image" >&2
       exit 1 ;;
  esac
fi

# A run that ended early may have left multiple mode, in which Azure would let the old server run on beside the new one.
# Only when Azure named the server that worked last and listed it as active: a run that could not tell may follow one
# that stopped it. The mode then stays, and the look at the end finds an old server that runs.
if ! $stopping && [ -n "$worked" ]; then single_mode; fi

stage=rolling
roll server "$server_image"
new_revision="$rolled"
roll web "$web_image"
settled server "$server_image"
settled web "$web_image"

# The request also wakes the server when it sleeps. With an IP allow-list, run this from an allowed address.
echo "Waiting for $api/health" >&2
code=""
for _ in $(seq 1 30); do
  code="$(curl -s -o /dev/null -w '%{http_code}' --max-time 60 "$api/health" || true)"
  [ "$code" = "200" ] && break
  sleep 10
done
[ "$code" = "200" ] || { echo "$api/health did not answer 200 (last: $code)." >&2; exit 1; }
echo "Healthy: $api/health" >&2
stage=answers

# From now on a rebuild by hand must use this version: an older one does not know everything it keeps.
az_ containerapp job update -n rebuild-projections -g "$rg" --image "$server_image" -o none ||
  echo "WARNING: the job rebuild-projections still has an older image (see above). Set it before it is used: $by_hand." >&2

# The server has built what it keeps before it answers (its start reads records), so nothing may be left. If
# something is, an old server has started after it: that one forgets what it does not know (ADR 0015 item 4).
echo "Asking the image again: nothing may be left to build" >&2
answer=0
missing="$(ask_image "$server_image")" || answer=$?
case "$answer" in
  0) ;;
  3) echo "The new server runs, but the database does not have these projections and list indexes of its version:" >&2
     sed 's/^/  /' <<< "$missing" >&2
     echo "An old server has started after it and removed them. Nobody should work in it before they are built again." >&2
     go_on="stop the server, with any old revision that is active, and run the job rebuild-projections
            ($by_hand). Then run the same release again."
     exit 1 ;;
  *) if $ask || [ "$answer" != 2 ]; then echo "It cannot tell whether anything is left to build." >&2; exit 1; fi
     echo "WARNING: it cannot tell. An image from before #826 does not know the question. If this one is newer, run the same release again." >&2 ;;
esac

# An old server that was stopped may not run again. One that was not gets five minutes: Azure deactivates it by
# itself, some time after the new one is ready.
echo "Looking for an old server that still runs" >&2
for _ in $(seq 1 30); do
  beside=0
  beside_new || beside=$?
  if [ "$beside" = 0 ]; then break; fi
  if [ "$beside" = 1 ] && $stopping; then break; fi
  sleep 10
done
case "$beside" in
  0) ;;
  1) runs_beside; exit 1 ;;
  *) cannot_see; exit 1 ;;
esac

# Back to single revision mode, for the next release. Only after the look above: single mode deactivates an old revision
# that came back, and then nobody would hear of it. And one more look, because the change itself may start one.
if $stopping; then
  single_mode
  beside=0
  beside_new || beside=$?
  case "$beside" in
    0) ;;
    1) runs_beside; exit 1 ;;
    *) cannot_see; exit 1 ;;
  esac
fi

if $same; then echo "Done. The same images as before run again: no new version." >&2; else echo "Released: $server_image $web_image" >&2; fi
released=true
exit 0
