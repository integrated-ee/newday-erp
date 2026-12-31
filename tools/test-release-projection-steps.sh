#!/usr/bin/env bash
# Checks the steps of infra/live/release.sh that tools/test-release-projections.sh replaces with stubs (#826), without
# Azure: asking the new image what its first start would build (the job check-new-projections and the answer in its log),
# stopping the old server (its revisions), the checks after the roll, and what a release that failed or was interrupted
# says and leaves for the next one. The whole script runs with fake az, curl and sleep commands first on PATH. The fake az
# plays the job, which has a log only while it runs, and keeps the server's revisions in a file: one active at a time, and
# a deactivated one keeps its replica for a while. Nothing reaches Azure or the network, so this shows what the script does
# with Azure's answers, not that Azure gives them: what still has to be seen there is listed in infra/README.md, live, "New
# projections".
#
# Run from a clone: bash tools/test-release-projection-steps.sh        (needs git, perl and sed; also runs in bash 3.2)
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"

tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
failures=0
old=registry.test/server@sha256:0001 old_web=registry.test/web@sha256:0001
new=registry.test/server@sha256:0826 new_web=registry.test/web@sha256:0826
third=registry.test/server@sha256:0999 third_web=registry.test/web@sha256:0999

mkdir -p "$tmp/tree" "$tmp/bin"
cp -R infra "$tmp/tree/"
rm -f "$tmp/tree/infra/.env"
script="$tmp/tree/infra/live/release.sh"
# How the script meets a bash that is too old, whatever this one is.
sed 's/^shopt -s inherit_errexit/shopt -s an_option_no_bash_has/' "$script" > "$tmp/tree/infra/live/old-bash.sh"
# release.sh needs bash 4.4 (inherit_errexit); an older bash runs it without that option, which these cases do not need.
if ! (shopt -s inherit_errexit) 2>/dev/null; then sed -i.bak 's/^shopt -s inherit_errexit.*//' "$script"; fi

# ---- fake commands ----------------------------------------------------------------------------------------------------

cat > "$tmp/bin/az" <<'EOF'
#!/usr/bin/env bash
# The az of tools/test-release-projection-steps.sh: never reaches Azure. State in the current folder: calls (the log;
# lines starting with "= " say what happened), revisions (the server's: name, active, replicas, image; the last is the
# newest), ready (the server's revision that became ready last), web and web-revision (the web app's image, and the number
# of its newest revision), log and ends (the job's log, @RUN@ for the run it was asked for, and how the job ends), later-log
# and later-ends (the same once the new server has answered; without them: nothing left to build), and one file a setting,
# such as lingers: at how many looks at the revisions an old one is still active after an update, or name-lags: for which app
# and for how many looks Azure still names the newest revision from before the update; name-fails: the first look at the name
# after the server's update fails.
set -eu
all=" $* " name="" query="" image="" revision="" settings=""
while [ $# -gt 0 ]; do
  case "$1" in
    -n) name=$2 ;; --query) query=$2 ;; --image) image=$2 ;; --revision) revision=$2 ;; --set-env-vars) settings=$2 ;;
  esac
  shift
done
say() { echo "= $*" >> calls; }
setting() { if [ -f "$1" ]; then cat "$1"; else echo "${2:-}"; fi; }
replace() { awk -F '\t' -v OFS='\t' "$@" revisions > revisions.new; mv revisions.new revisions; }
newest() { tail -n 1 revisions | cut -f "$1"; }
starts() { if [ ! -f never-ready ]; then newest 1 > ready; fi; }
later() { [ -f answered ]; }
newest_of() { if [ "$1" = server ]; then newest 1; else echo "web--$(setting web-revision 1)"; fi; }
lags() { if [ -f name-lags ] && [ "$(cut -d' ' -f1 name-lags)" = "$1" ]; then newest_of "$1" > "before-$1"; cut -d' ' -f2 name-lags > "lagging-$1"; rm name-lags; fi; }
latest() {  # <app> : its latestRevisionName, as Azure gives it
  if [ -f name-fails ] && [ -f updated ]; then rm name-fails; echo "ERROR: (ServiceUnavailable)" >&2; exit 1; fi
  if [ ! -f "lagging-$1" ]; then newest_of "$1"; return; fi
  cat "before-$1"; left=$(( $(cat "lagging-$1") - 1 )); echo "$left" > "lagging-$1"; if [ "$left" -eq 0 ]; then rm "lagging-$1"; fi
}
case "$all" in
  " extension show "*) [ ! -f no-extension ] ;;
  " postgres flexible-server show "*) echo Ready ;;
  " containerapp job show -n check-new-projections "*)
    if [ -f no-job ]; then echo "(ResourceNotFound)" >&2; exit 3; fi
    if [ -f job-show-fails ]; then echo "ERROR: (ServiceUnavailable)" >&2; exit 1; fi ;;
  " containerapp job list "*)
    if [ -f job-list-fails ]; then echo "ERROR: (ServiceUnavailable)" >&2; exit 1; fi
    if [ ! -f job-list-is-empty ]; then printf '%s\r\n' migrate dbinit; if [ ! -f no-job ]; then printf '%s\r\n' check-new-projections rebuild-projections; fi; fi ;;
  " containerapp job show "*) echo pg-test.postgres.database.azure.com ;;
  " containerapp job update -n check-new-projections "*|" containerapp job update -n rebuild-projections "*)
    if [ -f no-job ]; then echo "(ResourceNotFound)" >&2; exit 3; fi
    if [ "$name" = rebuild-projections ]; then say "rebuild job $image"; exit 0; fi
    if [ -f job-update-fails ]; then echo "ERROR: (ServiceUnavailable)" >&2; exit 1; fi
    say "ask $image"; echo "${settings#CheckNewProjections__Run=}" > run; echo 0 > looks ;;
  " containerapp job update "*) ;;
  " containerapp job start "*) say "start $name"; pause; echo "$name-1" ;;
  " containerapp job execution show -n check-new-projections "*)
    echo $(( $(cat looks) + 1 )) > looks
    if [ "$(cat looks)" -lt 3 ]; then echo Running; elif later; then setting later-ends Succeeded; else setting ends Succeeded; fi ;;
  " containerapp job execution show "*) if [ -f "$name-fails" ]; then echo Failed; else echo Succeeded; fi ;;
  " containerapp job logs show -n check-new-projections "*)
    file=log
    if later; then
      file=later-log
      if [ ! -f later-log ] && [ ! -f later-silent ]; then echo "newday-check-new-projections run=@RUN@ exit=0 count=0 names= end" > later-log; fi
    fi
    if later && [ -f later-empty ]; then exit 0; fi
    if [ "$(cat looks)" -eq 0 ] || [ ! -f "$file" ]; then echo "ERROR: No replicas found for execution" >&2; exit 1; fi
    sed "s/@RUN@/$(cat run)/g" "$file" ;;
  " containerapp job logs show "*) echo "the log of $name" ;;
  " containerapp revision list "*)
    if [ -f slow-list ] && [ -f updated ]; then say "list the revisions"; pause; fi
    if [ -f list-fails ]; then echo "ERROR: (ServiceUnavailable)" >&2; exit 1; fi
    if [ -f list-is-empty ]; then exit 0; fi
    if [ -f lingering ]; then
      left=$(( $(cat lingering) - 1 )); echo "$left" > lingering
      if [ "$left" -eq 0 ]; then rm lingering; replace -v r="$(newest 1)" '$1 != r { $2 = "False"; $3 = 0 } { print }'; say "Azure deactivates the old server"; fi
    fi
    if [ -f list-lacks-the-new ] && [ -f answered ]; then sed '$d' revisions; exit 0; fi
    sed "s/\$/$(printf '\r')/" revisions
    if [ -f leaving ]; then
      left=$(( $(cat leaving) - 1 )); echo "$left" > leaving
      if [ "$left" -eq 0 ]; then replace '$2 == "False" && $3 != "None" { $3 = 0 } { print }'; say "old server gone"; fi
    fi ;;
  " containerapp replica list "*)
    if [ -f replicas-fail ]; then echo "ERROR: (ServiceUnavailable)" >&2; exit 1; fi
    say "replicas of $revision"
    if [ -f hidden ] && [ "$(cat hidden)" -gt 0 ]; then echo $(( $(cat hidden) - 1 )) > hidden; echo "$revision-7d5f-x1"; fi ;;
  " containerapp revision show "*) awk -F '\t' -v r="$revision" '$1 == r { print $2 }' revisions ;;
  " containerapp revision deactivate "*)
    say "deactivate $revision"
    if ! awk -F '\t' -v r="$revision" '$1 == r { print $3 }' revisions | grep -qx 0; then setting stays 2 > leaving; fi  # 0: it sleeps
    replace -v r="$revision" '$1 == r { $2 = "False" } { print }' ;;
  " containerapp revision set-mode "*)
    if [ -f set-mode-fails ] || { [ -f single-fails ] && [ -f answered ]; }; then echo "ERROR: (ServiceUnavailable)" >&2; exit 1; fi
    case "$all" in *" --mode multiple "*) echo Multiple > mode ;; *" --mode single "*) echo Single > mode ;; *) exit 2 ;; esac
    if [ "$(cat mode)" = Single ]; then replace -v r="$(cat ready)" '$1 != r { $2 = "False"; $3 = 0 } { print }'; fi
    say "mode $(cat mode)" ;;
  " containerapp revision activate "*) say "activate $revision"; replace -v r="$revision" '$1 == r { $2 = "True"; $3 = 1 } { print }'; starts ;;
  " containerapp revision restart "*) say "restart $name"; if [ "$name" = server ]; then starts; fi ;;
  " containerapp update -n server "*)
    if [ -f update-refused ]; then say "update server $image"; echo "ERROR: (InvalidParameterValueInContainerTemplate) manifest unknown" >&2; exit 1; fi
    lags server
    # In single mode Azure starts the revision that worked last again when none is active, whoever stopped it (seen on dev).
    if [ "$(setting mode Single)" = Single ] && ! grep -q "$(printf '\tTrue\t')" revisions; then cat ready > revive; fi
    if [ -f lingers ]; then mv lingers lingering; elif [ "$(setting mode Single)" = Single ]; then replace '{ $2 = "False"; $3 = 0; print }'; fi
    if [ -f revive ]; then replace -v r="$(cat revive)" '$1 == r { $2 = "True"; $3 = 1 } { print }'; fi
    if [ -f list-fails-later ]; then touch list-fails; fi
    if [ -f list-is-empty-later ]; then touch list-is-empty; fi
    printf 'server--%s\tTrue\t1\t%s\n' "$(( $(tail -n 1 revisions | sed 's/^server--\([0-9]*\).*/\1/') + 1 ))" "$image" >> revisions; starts
    touch updated; say "update server $image"; pause ;;
  " containerapp update -n web "*)
    lags web; echo "$image" > web; echo $(( $(setting web-revision 1) + 1 )) > web-revision
    say "update web $image"; pause ;;
  " containerapp show -n web "*)
    case "$query" in *"join("*) r="$(latest web)"; echo "$r $r $(cat web)" ;; *image*) cat web ;; *) latest web ;; esac ;;
  " containerapp show -n server "*)
    case "$query" in
      *runningStatus*) echo Running ;;
      *activeRevisionsMode*) setting mode Single ;;
      *"join("*) r="$(latest server)"; echo "$r $(cat ready) $(newest 4)" ;;
      *latestReadyRevisionName*) if [ ! -f no-ready ]; then cat ready; fi ;;
      *latestRevisionName*) latest server ;;
      *image*) newest 4 ;;
    esac ;;
  *) echo "The fake az does not know: az$all" >&2; exit 2 ;;
esac
EOF
cat > "$tmp/bin/curl" <<'EOF'
#!/usr/bin/env bash
# The new server answers. With revive-later, that old revision is active again from then on.
touch answered
if [ -f revive-later ]; then
  awk -F '\t' -v OFS='\t' -v r="$(cat revive-later)" '$1 == r { $2 = "True"; $3 = 1 } { print }' revisions > revisions.new
  mv revisions.new revisions
fi
printf 200
EOF
cat > "$tmp/bin/sleep" <<'EOF'
#!/usr/bin/env bash
# Does not wait.
echo "$1" >> waits
if [ "$1" = 40 ]; then echo "= wait 40 seconds" >> calls; pause; fi
EOF
cat > "$tmp/bin/pause" <<'EOF'
#!/usr/bin/env bash
# For a case that interrupts the release: when what happened last is in the file moments, waits there for the signal. One to
# the group ends this too, and one to the release alone comes with the file signalled.
if [ ! -f moments ] || ! grep -qFx -- "$(tail -n 1 calls)" moments; then exit 0; fi
for _ in $(seq 1 600); do if [ -f signalled ]; then break; fi; /bin/sleep 0.1; done
EOF
chmod +x "$tmp/bin/az" "$tmp/bin/curl" "$tmp/bin/sleep" "$tmp/bin/pause"
# The fakes must be what runs. If not, for whatever reason, stop here; and a real az would find nobody signed in.
export AZURE_CONFIG_DIR="$tmp/no-azure-profile"
for fake in az curl sleep; do
  if [ "$(PATH="$tmp/bin:$PATH" command -v "$fake")" != "$tmp/bin/$fake" ]; then echo "The fake $fake is not the one that would run. Nothing was run." >&2; exit 2; fi
done

# ---- running a case ---------------------------------------------------------------------------------------------------

n=0
case_() {  # <what> : a fresh live environment, the old server awake on its second revision
  n=$((n + 1)); what=$1; ok=true
  mkdir "$tmp/$n"; cd "$tmp/$n"
  printf 'server--1\tFalse\t0\tregistry.test/server@sha256:0000\nserver--2\tTrue\t1\t%s\n' "$old" > revisions
  echo server--2 > ready
  echo "$old_web" > web
}
answers() { printf '%s\n' "2026-12-22T10:00:00Z Database not reachable yet; retrying." "$1" > log; echo "$2" > ends; }  # <log line> <how the job ends>
answers_later() { echo "$1" > later-log; echo "$2" > later-ends; }  # the same for the question after the new server answered
marker() { echo "newday-check-new-projections run=${3:-@RUN@} exit=$1 count=$( [ -z "$2" ] && echo 0 || tr ',' '\n' <<< "$2" | grep -c .) names=$2 end"; }  # <exit> <names> [<run>]
start() { rm -f answered; code=0; out="$PWD/out"; : > calls; : > waits; }
release() {  # <release.sh arguments> : sets $code, and $out to the file with what it said; the state stays as it leaves it
  start
  AZURE_SUBSCRIPTION_ID=00000000-0000-0000-0000-000000000826 PATH="$tmp/bin:$PATH" \
    "$BASH" "$script" "$@" > "$out" 2>&1 < /dev/null || code=$?
}
again=""  # what has to happen after that for interrupted to send the signal a second time
interrupted() {  # <signal> <to the script alone, or to its group> <when this has happened> <release.sh arguments> : like release
  local signal=$1 to=$2 moment=$3 pid; shift 3
  start; rm -f signalled; printf '= %s\n' "$moment" ${again:+"$again"} > moments
  # A process group of its own, and the signals as in a terminal: when this test itself runs in the background or with
  # nohup, some are ignored, which a script cannot undo for what it starts.
  set -m
  AZURE_SUBSCRIPTION_ID=00000000-0000-0000-0000-000000000826 PATH="$tmp/bin:$PATH" \
    perl -e '@SIG{qw(HUP INT TERM)} = ("DEFAULT") x 3; exec @ARGV' "$BASH" "$script" "$@" > "$out" 2>&1 < /dev/null & pid=$!
  set +m
  for moment in "$moment" ${again:+"$again"}; do
    while kill -0 "$pid" 2>/dev/null && ! grep -qFx "= $moment" calls; do /bin/sleep 0.1; done
    if [ "$to" = group ]; then kill "-$signal" -- "-$pid"; else kill "-$signal" "$pid"; touch signalled; fi || true
  done
  wait "$pid" 2>/dev/null || code=$?
  rm moments
}
expect() {  # <what> <command...>
  local that=$1; shift
  if "$@"; then return; fi
  echo "FAIL $what: $that"
  if $ok; then echo "    exit code $code; what happened:"; grep '^= ' calls | sed 's/^/      /' || true; echo "    output:"; sed 's/^/      /' "$out"; fi
  ok=false; failures=$((failures + 1))
}
done_() { if $ok; then echo "ok   $what"; fi; }
succeeds() { [ "$code" -eq 0 ]; }
fails() { [ "$code" -ne 0 ]; }
says() { grep -qF -- "$1" "$out"; }
silent() { ! says "$1"; }
steps() { [ "$(grep '^= ' calls | grep -vE '^= (start (migrate|dbinit)|mode (Single|Multiple))$' | sed 's/^= //' | tr '\n' ';')" = "$1" ]; }  # exactly these, in this order
first() { [ "$(grep -nF -- "$1" "$out" | head -n 1 | cut -d: -f1)" -lt "$(grep -nF -- "$2" "$out" | head -n 1 | cut -d: -f1)" ]; }  # <said> <said later>
before() { [ "$(grep -nFx "= $1" calls | head -n 1 | cut -d: -f1)" -lt "$(grep -nFx "= $2" calls | head -n 1 | cut -d: -f1)" ]; }  # <happened> <later>
ask="ask $new;start check-new-projections;"
gone="wait 40 seconds;replicas of server--2;"             # what a stop looks at after the last replica by Azure's count
stop="deactivate server--2;old server gone;$gone"
roll_new="update server $new;update web $new_web;"
after="rebuild job $new;$ask"                              # once the new server answers
back="Go back:  bash infra/live/release.sh --stop-old-server"
rerun="Go on:    put right what failed and run the same release again."
rebuild="stop the server and run the job rebuild-projections"
look="Go on:    see whether an old revision of the server is active."

# ---- what the new image answers ---------------------------------------------------------------------------------------

case_ "nothing to build: the old server is not stopped"
answers "$(marker 0 "")" Succeeded
release "$new" "$new_web"
expect "the release succeeds" succeeds
expect "the image is asked, the apps roll, the rebuild's job follows and the image is asked again" steps "$ask$roll_new$after"
expect "it says what answers meanwhile" says "Nothing: the old server answers until the new one is ready."
expect "it says whose restore point counts" says "the restore point and the images that the first one printed count"
expect "it names what it released" says "Released: $new $new_web"
expect "a release that went well explains no way out" silent "Go on"
expect "it waits for the answers only" test "$(sort -u waits)" = 5
done_

case_ "the answer is found with what a log puts around it: a time stamp, JSON, a carriage return, twice"
answers "{\"TimeStamp\":\"2026-12-22\",\"Log\":\"$(marker 0 "")\"}" Succeeded
printf '2026-12-22T10:00:01Z %s\r\n' "$(marker 0 "")" >> log
release "$new" "$new_web"
expect "the release succeeds" succeeds
expect "the apps roll" steps "$ask$roll_new$after"
done_

case_ "projections to build: the old server is deactivated, and the new one starts only when its replica is gone"
answers "$(marker 3 toy-credit.used,toy-customer-directory)" Failed
echo 4 > stays
release "$new" "$new_web"
expect "the release succeeds" succeeds
expect "only the active revision is deactivated, gone before the update, and gone for 40 seconds" steps "$ask$stop$roll_new$after"
expect "it stops after the migration, which the question needs" before "start migrate" "deactivate server--2"
expect "multiple revision mode comes before the stop, so the update does not start the old server again" before "mode Multiple" "deactivate server--2"
expect "single revision mode comes back once the new server has built everything" test "$(grep '^= ' calls | tail -n 1)" = "= mode Single"
expect "it ends in single revision mode" test "$(cat mode)" = Single
expect "it names toy-credit.used" says "  toy-credit.used"
expect "it names toy-customer-directory" says "  toy-customer-directory"
expect "it says that nothing answers meanwhile" says "does not answer until the new one is ready"
expect "it says how long the wait can take" says "can take five minutes"
expect "a release that went well explains no way out" silent "Go on"
done_

case_ "projections to build, and Azure refuses multiple revision mode: nothing is stopped"
answers "$(marker 3 "search.customer")" Failed
touch set-mode-fails
release "$new" "$new_web"
expect "the release fails" fails
expect "nothing is stopped or rolled" steps "$ask"
expect "it says so" says "This run stopped nothing."
done_

case_ "a run that failed left multiple revision mode, and this one stops nothing: single comes back at the end"
answers "$(marker 0 "")" Succeeded
echo Multiple > mode
release "$new" "$new_web"
expect "the release succeeds" succeeds
expect "single comes back before the new version rolls, so Azure deactivates the old one" before "mode Single" "update server $new"
expect "only the new server runs" test "$(grep -c "$(printf '\tTrue\t')" revisions)" = 1
done_

case_ "after a stop Azure refuses single revision mode at the end: the release is not finished, and running it again finishes it"
answers "$(marker 3 "search.customer")" Failed
touch single-fails
release "$new" "$new_web"
expect "the release fails" fails
expect "it says that the new server answers" says "The new server answers"
expect "the old server stays stopped" test "$(grep -c "$(printf '\tTrue\t')" revisions)" = 1
rm single-fails; answers "$(marker 0 "")" Succeeded
release "$new" "$new_web"
expect "the second run succeeds" succeeds
expect "it ends in single revision mode" test "$(cat mode)" = Single
done_

case_ "projections to build and the old server sleeps: it is deactivated all the same"
answers "$(marker 3 toy-credit.used)" Failed
printf 'server--2\tTrue\t0\t%s\n' "$old" > revisions
release "$new" "$new_web"
expect "the release succeeds" succeeds
expect "the sleeping revision is deactivated" steps "${ask}deactivate server--2;$gone$roll_new$after"
done_

# Anything but a whole answer of this run that fits how the job ended.
while IFS='|' read -r why line ends; do
  case_ "cannot tell: $why"
  answers "$line" "$ends"
  if [ -z "$line" ]; then rm log; fi
  release "$new" "$new_web"
  expect "the release fails" fails
  expect "nothing is stopped or rolled" steps "$ask"
  expect "it says how to go on without the question" says "infra/live/release.sh --stop-old-server $new $new_web"
  expect "it says that the old server goes on, and why not to leave it so" says "the old one goes on. But the database may be migrated"
  expect "the old server was not stopped, so no way back is explained" silent "Go back"
  done_
done <<EOF
the log could not be read||Succeeded
the log has no answer|Starting this version on the database builds nothing new.|Succeeded
the answer is of another run|$(marker 0 "" release-20261221000000-1)|Succeeded
the answer is cut short|newday-check-new-projections run=@RUN@ exit=3 count=2 names=toy-credit.used,toy-cus|Failed
the names do not add up|newday-check-new-projections run=@RUN@ exit=3 count=2 names=toy-credit.used end|Failed
something, but no names|newday-check-new-projections run=@RUN@ exit=3 count=0 names= end|Failed
nothing, but with names|newday-check-new-projections run=@RUN@ exit=0 count=1 names=toy-credit.used end|Succeeded
two answers|$(marker 0 "") $(marker 3 toy-credit.used)|Succeeded
the image says that it cannot tell|$(marker 1 "")|Failed
the answer is "nothing" and the job failed|$(marker 0 "")|Failed
the answer is "something" and the job succeeded|$(marker 3 toy-credit.used)|Succeeded
the job was stopped|$(marker 0 "")|Stopped
the job does not end|$(marker 0 "")|Running
EOF

case_ "no containerapp extension: refused before anything runs"
touch no-extension
release "$new" "$new_web"
expect "the release fails" fails
expect "nothing ran, not even the migration" test "$(grep -c '^= ' calls)" -eq 0
expect "it names the command that helps" says "az extension add --name containerapp"
done_

case_ "no job check-new-projections yet: refused before anything runs"
touch no-job
release "$new" "$new_web"
expect "the release fails" fails
expect "nothing ran, not even the migration" test "$(grep -c '^= ' calls)" -eq 0
expect "the command it gives releases these images, not the ones that run" says "SERVER_IMAGE=$new WEB_IMAGE=$new_web bash infra/live/deploy.sh"
done_

case_ "  ... but a job that Azure only does not show is not missing: nobody is sent to deploy.sh"
touch job-show-fails
release "$new" "$new_web"
expect "the release fails" fails
expect "nothing ran, not even the migration" test "$(grep -c '^= ' calls)" -eq 0
expect "it says what it does not know" says "Cannot tell whether rg-newdayerp-live-ne has the job check-new-projections"
expect "it does not say that there is none" silent "No job"
expect "nor how to create it" silent "infra/live/deploy.sh"
done_

case_ "cannot tell: the job does not take the new image"
touch job-update-fails
release "$new" "$new_web"
expect "the release fails" fails
expect "nothing is stopped or rolled" steps ""
expect "it says how to go on without the question" says "infra/live/release.sh --stop-old-server $new $new_web"
done_

case_ "a bash that is too old: refused at once, with the reason"
start
"$BASH" "$tmp/tree/infra/live/old-bash.sh" "$new" "$new_web" > "$out" 2>&1 < /dev/null || code=$?
expect "it fails" fails
expect "it says what it needs" says "release.sh needs bash 4.4 or newer"
expect "and nothing else" test "$(grep -c . "$out")" -eq 1
done_

case_ "the images that already run: no new version, and it does not look like one"
answers "$(marker 0 "")" Succeeded
release "$old" "$old_web"
expect "the release succeeds" succeeds
expect "it says so before it begins" says "this run brings no new version"
expect "and at the end" says "The same images as before run again: no new version."
expect "it does not say that it released something" silent "Released:"
expect "the server that runs is not called an old one" says "Nothing: the server that answers has this image already, so it only restarts."
done_

case_ "  ... and the same when only the web app is new"
answers "$(marker 0 "")" Succeeded
printf 'server--2\tFalse\t0\t%s\nserver--3\tTrue\t1\t%s\n' "$old" "$new" > revisions
echo server--3 > ready
release "$new" "$new_web"
expect "the release succeeds" succeeds
expect "the server only restarts" steps "${ask}restart server;update web $new_web;$after"
expect "it says so" says "Nothing: the server that answers has this image already, so it only restarts."
expect "it does not call it the old one" silent "the old server answers"
done_

# ---- stopping the old server -------------------------------------------------------------------------------------------

case_ "the old server's replica does not go away: the new one does not start"
answers "$(marker 3 toy-credit.used)" Failed
echo 1000 > stays
release "$new" "$new_web"
expect "the release fails" fails
expect "nothing rolls" steps "${ask}deactivate server--2;"
expect "it says how to go on" says "run the same release again"
expect "it says how to go back, with the images that ran" says "$back $old $old_web"
done_

what="  ... the same release again does not say that the old server answers, and names the same images"
release "$new" "$new_web"
expect "the release fails" fails
expect "it says that the server is stopped" says "The server that worked last is stopped"
expect "it does not say that it answers" silent "answers until"
expect "it says how to go back, with the images that ran" says "$back $old $old_web"
done_

what="  ... and going back starts that revision again"
printf 'server--2\tFalse\t0\t%s\n' "$old" > revisions; rm stays leaving
release --stop-old-server "$old" "$old_web"
expect "the release succeeds" succeeds
expect "nothing decides whether to stop; the stopped revision starts" steps "activate server--2;restart web;rebuild job $old;ask $old;start check-new-projections;"
done_

case_ "a replica outlives Azure's count of them: the new server waits for it"
answers "$(marker 3 toy-credit.used)" Failed
echo 3 > hidden
release "$new" "$new_web"
expect "the release succeeds" succeeds
expect "the replicas are listed until none is left" steps "${ask}$stop$(printf 'replicas of server--2;%.0s' 1 2 3)$roll_new$after"
done_

while IFS='|' read -r why file content; do
  case_ "whether a replica is left $why: the new server does not start"
  answers "$(marker 3 toy-credit.used)" Failed
  echo "$content" > "$file"
  release "$new" "$new_web"
  expect "the release fails" fails
  expect "nothing rolls" test "$(grep -cE '^= (update|activate|restart)' calls)" -eq 0
  expect "it names the revision" says "server--2 may still run"
  expect "it says how to go back" says "$back $old $old_web"
  done_
done <<EOF
is answered with one that stays|hidden|1000
cannot be read|replicas-fail|
EOF

case_ "a number of replicas that Azure does not give is not none"
answers "$(marker 3 toy-credit.used)" Failed
printf 'server--1\tFalse\tNone\tregistry.test/server@sha256:0000\nserver--2\tTrue\t1\t%s\n' "$old" > revisions
release "$new" "$new_web"
expect "the release fails" fails
expect "nothing rolls, although the last active one is gone" steps "${ask}deactivate server--2;old server gone;"
expect "it names the revision it cannot tell about" says "server--1 false None"
done_

for broken in list-fails list-is-empty; do
  case_ "the server's revisions cannot be read ($broken): the new one does not start"
  answers "$(marker 3 toy-credit.used)" Failed
  touch "$broken"
  release "$new" "$new_web"
  expect "the release fails" fails
  expect "nothing is stopped or rolled" steps "$ask"
  expect "it claims nothing about the old server" says "Cannot tell which server answers now"
  expect "it says why" says "Cannot tell which revisions of the server run."
  done_
done

# ---- a second run -------------------------------------------------------------------------------------------------------

failed_once() {  # a release that stopped the old server, and whose new one never became ready
  answers "$(marker 3 toy-credit.used)" Failed
  touch never-ready
  release "$new" "$new_web"
}

case_ "the new server does not become ready after the old one stopped"
failed_once
expect "the release fails" fails
expect "it does not say that the old one may still answer" silent "The old one may still"
expect "it says how to go back, with the images that ran" says "$back $old $old_web"
expect "it names the command to go on, which is not deploy.sh" says "The release is: bash infra/live/release.sh $new $new_web"
expect "it warns against deploy.sh" says "Not deploy.sh"
done_

case_ "the new server did not become ready, and the next run cannot tell which one worked: single mode does not come before the roll"
failed_once
rm never-ready; touch no-ready
answers "$(marker 0 "")" Succeeded
release "$new" "$new_web"
expect "no single mode before the new server is started again" test -z "$(sed '/^= \(activate\|restart\) server/,$d' calls | grep 'mode Single')"
expect "the new server is started again" test -n "$(grep -E '^= (activate server--3|restart server)' calls)"
done_

case_ "the new server did not become ready, for the runs after it"
failed_once
done_

what="  ... a second run that has nothing left to build: the old server stays stopped, and nothing says that it answers"
rm never-ready
answers "$(marker 0 "")" Succeeded
release "$new" "$new_web"
expect "the release succeeds" succeeds
expect "it says that the old server is stopped" says "The server that worked last is stopped"
expect "it does not say that it answers" silent "answers until"
expect "nor that it stops one that does" silent "does not answer until"
expect "it looks whether it is gone, and does not stop the new version's own revision" steps "$ask${gone}restart server;restart web;$after"
done_

case_ "a second run that cannot tell"
failed_once
rm log
release "$new" "$new_web"
expect "the release fails" fails
expect "nothing rolls" steps "$ask"
expect "it does not say that the old server answers or goes on" silent "the old one goes on"
expect "nor in other words" silent "answers until"
expect "it says how to go on" says "Go on:"
expect "the server's image to go back to is the one that worked; which web image that was, only the first run knows" says "$back $old <web-image>"
expect "it says so" says "with the images that the first run of this release printed"
expect "the migration went well, so the way on comes first" first "Go on:" "Go back:"
done_

case_ "a second run with another new image that fails too"
failed_once
release "$third" "$third_web"
expect "the release fails" fails
expect "the version that failed first is stopped as well" steps "ask $third;start check-new-projections;deactivate server--3;old server gone;wait 40 seconds;replicas of server--2;replicas of server--3;update server $third;update web $third_web;"
expect "the way back is the version that worked, not the one that failed first" says "$back $old <web-image>"
expect "and not" silent "$back $new"
done_

case_ "a second run whose migration fails: the server is still stopped, so it says how to get out"
failed_once
touch migrate-fails
release "$new" "$new_web"
expect "the release fails" fails
expect "it says how to go on" says "Go on:"
expect "it says how to go back" says "$back $old <web-image>"
expect "nothing answers until the migration succeeds, so the way back comes first" first "Go back:" "Go on:"
expect "it says why" says "The migration is not known to have succeeded, so try the way back first:"
done_

what="  ... but in a run that is itself the way back, the way on stays first"
release --stop-old-server "$old" "$old_web"
expect "the release fails" fails
expect "it does not send anyone back to where this run was going" first "Go on:" "Go back:"
expect "nor say so" silent "try the way back first"
done_

case_ "a first run whose migration fails: the old server goes on"
touch migrate-fails
release "$new" "$new_web"
expect "the release fails" fails
expect "it says so" says "No server was stopped or started, so the old one goes on."
expect "no way back is explained" silent "Go back"
done_

case_ "Azure names no ready revision: the script says so and claims nothing"
touch no-ready
answers "$(marker 0 "")" Succeeded
release "$new" "$new_web"
expect "the release succeeds" succeeds
expect "it says so" says "Cannot tell which server answers now"
expect "it does not say that the old server answers" silent "the old server answers"
done_

case_ "  ... and a release that fails then leaves the images open"
touch no-ready
failed_once
expect "the release fails" fails
expect "it does not name an image to go back to" says "$back <server-image> <web-image>"
done_

# ---- interrupted -------------------------------------------------------------------------------------------------------

# In the middle of a sleep: there a bash without a trap ignores a SIGINT that only it gets, and goes on.
while read -r signal expected to; do
  case_ "SIG$signal to the $to while it waits for the old server"
  answers "$(marker 3 toy-credit.used)" Failed
  interrupted "$signal" "$to" "wait 40 seconds" "$new" "$new_web"
  expect "it ends with $expected" test "$code" -eq "$expected"
  expect "it ends there" steps "${ask}deactivate server--2;old server gone;wait 40 seconds;"
  expect "it says how to go on" says "Go on:"
  expect "it says how to go back, with the images that ran" says "$back $old $old_web"
  done_
done <<EOF
INT 130 script
INT 130 group
TERM 143 script
HUP 129 group
EOF

case_ "Ctrl-C while the image is asked, with the old server stopped by a run before"
failed_once
interrupted INT group "start check-new-projections" "$new" "$new_web"
expect "it ends with 130" test "$code" -eq 130
expect "it says how to go on" says "Go on:"
expect "it says how to go back" says "$back $old <web-image>"
done_

# Interrupted while the apps roll, after a stop. The new server may have built by then, so an old one beside it is what the
# way on depends on, and only this run can still say it.
while IFS='|' read -r where moment; do
  case_ "Ctrl-C while the apps roll after a stop, and the old revision is active again ($where)"
  answers "$(marker 3 toy-credit.used)" Failed
  echo server--2 > revive
  interrupted INT group "$moment" "$new" "$new_web"
  expect "it ends with 130" test "$code" -eq 130
  expect "it ends there" test "$(grep '^= ' calls | tail -n 1)" = "= $moment"
  expect "it names the revision, and no other" says "An old server runs beside the new one (server--2)."
  expect "it does not say that the old server is stopped" silent "The old server is stopped"
  expect "the way on is the rebuild, not only the release again" says "Go on:    deactivate server--2, $rebuild"
  expect "it says why the release again is not enough" says "it sees only what runs then"
  done_
done <<EOF
during the web app's update|update web $new_web
during the server's own update|update server $new
EOF

while IFS='|' read -r where moment; do
  case_ "  ... and no old revision is active ($where): the same release again is enough"
  answers "$(marker 3 toy-credit.used)" Failed
  interrupted INT group "$moment" "$new" "$new_web"
  expect "it ends with 130" test "$code" -eq 130
  expect "every step can be repeated" says "$rerun"
  expect "there is no word of the job rebuild-projections" silent "rebuild-projections"
  expect "it says how to go back" says "$back $old $old_web"
  done_
done <<EOF
during the web app's update|update web $new_web
during the server's own update|update server $new
EOF

while IFS='|' read -r where moment state content; do
  case_ "  ... and nobody can tell ($where): a person has to look"
  answers "$(marker 3 toy-credit.used)" Failed
  echo "$content" > "$state"
  interrupted INT group "$moment" "$new" "$new_web"
  expect "it ends with 130" test "$code" -eq 130
  expect "it says so" says "Cannot tell whether an old server runs beside the new one."
  expect "it does not take the new one for an old one" silent "An old server runs"
  expect "the way on begins with a look at the revisions" says "$look"
  expect "and names the rebuild" says "the job rebuild-projections"
  done_
done <<EOF
Azure gives no list|update web $new_web|list-fails-later|
the list is empty|update web $new_web|list-is-empty-later|
the new one has no name yet|update server $new|name-lags|server 1000
its name cannot be read|update server $new|name-fails|
EOF

case_ "  ... and Ctrl-C again during that look: it ends the look, not the explanation"
answers "$(marker 3 toy-credit.used)" Failed
echo server--2 > revive; touch slow-list
again="list the revisions"
interrupted INT group "update web $new_web" "$new" "$new_web"
again=""
expect "it still ends with 130" test "$code" -eq 130
expect "the way on begins with a look at the revisions" says "$look"
expect "it says how to go back" says "$back $old $old_web"
done_

case_ "Ctrl-C once the new server answers, after a stop, and the old revision is active again"
echo server--2 > revive-later
interrupted INT group "start check-new-projections" --stop-old-server "$new" "$new_web"
expect "it ends with 130" test "$code" -eq 130
expect "the new server is known to answer" says "The new server answers at"
expect "the way on is the rebuild, not only the release again" says "Go on:    deactivate server--2, $rebuild"
done_

case_ "Ctrl-C while the apps roll and nothing was stopped: nothing was built, so the same release again is enough"
answers "$(marker 0 "")" Succeeded
echo 1000 > lingers
interrupted INT group "update web $new_web" "$new" "$new_web"
expect "it ends with 130" test "$code" -eq 130
expect "every step can be repeated" says "$rerun"
expect "it does not look again" silent "Looking once more"
done_

# ---- after the roll ----------------------------------------------------------------------------------------------------

case_ "Azure refuses the new image after the old server stopped"
answers "$(marker 3 toy-credit.used)" Failed
touch update-refused
release "$new" "$new_web"
expect "the release fails" fails
expect "nothing else is updated" steps "$ask${stop}update server $new;"
expect "no server runs, so the same release again is enough" says "$rerun"
expect "it says how to go back, with the images that ran" says "$back $old $old_web"
done_

# The name of the newest revision tells the new server from an old one.
while IFS='|' read -r app fails; do
  case_ "Azure still names the revision of $app from before the update for a while${fails:+, and once it does not answer}: the release waits"
  answers "$(marker 3 toy-credit.used)" Failed
  echo "$app 3" > name-lags
  if [ -n "$fails" ]; then touch "$fails"; fi
  release "$new" "$new_web"
  expect "the release succeeds" succeeds
  expect "each app is updated once" steps "$ask$stop$roll_new$after"
  expect "it waited for the name" grep -qx 10 waits
  expect "it names what it released" says "Released: $new $new_web"
  done_
done <<EOF
server|
server|name-fails
web|
EOF

case_ "  ... and when the server's new name never comes, the release fails, and the new server is not taken for an old one"
answers "$(marker 3 toy-credit.used)" Failed
echo "server 1000" > name-lags
release "$new" "$new_web"
expect "the release fails" fails
expect "the web app is left alone" steps "$ask${stop}update server $new;"
expect "it says why" says "Cannot tell which revision of server is the new one: after five minutes Azure still names server--2"
expect "it names no old server" silent "An old server runs"
expect "one of the two is active, so a person has to look" says "$look"
done_

case_ "  ... and when the web app's never comes"
answers "$(marker 0 "")" Succeeded
echo "web 1000" > name-lags
release "$new" "$new_web"
expect "the release fails" fails
expect "it says why" says "Cannot tell which revision of web is the new one: after five minutes Azure still names web--1"
expect "it does not say that it released something" silent "Released:"
done_

case_ "the update brings the old revision back beside the new one"
answers "$(marker 3 toy-credit.used)" Failed
echo server--2 > revive
release "$new" "$new_web"
expect "the release fails" fails
expect "at the first look, before anything else" steps "$ask$stop$roll_new"
expect "it names the revision" says "An old server runs beside the new one (server--2)."
expect "it does not say that the old server is stopped as well" silent "The old server is stopped"
expect "the way on is the rebuild, not only the release again" says "Go on:    deactivate server--2, $rebuild"
expect "it says why the release again is not enough" says "it sees only what runs then"
done_

case_ "the old revision comes back when the new server already answers"
answers "$(marker 3 toy-credit.used)" Failed
echo server--2 > revive-later
release "$new" "$new_web"
expect "the release fails" fails
expect "the new server is known to answer" says "The new server answers at"
expect "it names the revision" says "An old server runs beside the new one (server--2)."
expect "the way on is the rebuild, not only the release again" says "Go on:    deactivate server--2, $rebuild"
expect "it does not say that it released something" silent "Released:"
done_

case_ "a release that stops nothing: Azure takes its time to deactivate the old revision, and the release waits for it"
answers "$(marker 0 "")" Succeeded
echo 5 > lingers
release "$new" "$new_web"
expect "the release succeeds" succeeds
expect "it does not stop the old server itself" steps "$ask$roll_new${after}Azure deactivates the old server;"
expect "it names what it released" says "Released: $new $new_web"
done_

case_ "  ... but when the old revision stays active, the release fails"
answers "$(marker 0 "")" Succeeded
echo 1000 > lingers
release "$new" "$new_web"
expect "the release fails" fails
expect "it stops nothing" steps "$ask$roll_new$after"
expect "the new server is known to answer" says "The new server answers at"
expect "it names the revision" says "An old server runs beside the new one (server--2)."
expect "the way on stops it" says "Go on:    bash infra/live/release.sh --stop-old-server $new $new_web"
expect "nothing was built, so there is no word of the job rebuild-projections" silent "$rebuild"
expect "it says how to go back" says "$back $old $old_web"
expect "it does not say that it released something" silent "Released:"
done_

what="  ... and that way on stops the old server, leaves the new one alone and ends well"
rm lingering
release --stop-old-server "$new" "$new_web"
expect "the release succeeds" succeeds
expect "only the old revision is deactivated" steps "${stop}restart server;restart web;$after"
expect "it does not say that the API stops answering" silent "does not answer until"
done_

# The new version has built nothing in this run. But it, or another version, was there before, and may have built.
while IFS='|' read -r who image; do
  case_ "an old revision stays active, and $who had started after it: only the rebuild is safe"
  answers "$(marker 0 "")" Succeeded
  printf 'server--2\tTrue\t1\t%s\nserver--3\tFalse\t0\t%s\n' "$old" "$image" > revisions
  echo 1000 > lingers
  release "$new" "$new_web"
  expect "the release fails" fails
  expect "it names the revision" says "An old server runs beside the new one (server--2)."
  expect "the way on is the rebuild, not only the release again" says "Go on:    deactivate server--2, $rebuild"
  expect "it does not say that it released something" silent "Released:"
  done_
done <<EOF
this version|$new
another one|$third
EOF

case_ "  ... and so when it is not the one that answered before"
answers "$(marker 0 "")" Succeeded
printf 'server--1\tTrue\t1\t%s\nserver--2\tTrue\t1\t%s\n' "$third" "$old" > revisions
echo server--1 > revive
release "$new" "$new_web"
expect "the release fails" fails
expect "the way on is the rebuild, not only the release again" says "Go on:    deactivate server--1, $rebuild"
done_

# What Azure lists of the server's revisions says nothing: it fails, is empty, or does not have the new one.
while IFS='|' read -r when answer ends file; do
  case_ "whether an old server runs cannot be told, $when ($file)"
  answers "$(marker "$answer" "$( [ "$answer" = 0 ] || echo toy-credit.used)")" "$ends"
  touch "$file"
  release "$new" "$new_web"
  expect "the release fails" fails
  expect "the new server is known to answer" says "The new server answers at"
  expect "it says why" says "Cannot tell whether an old server runs beside the new one."
  expect "the way on" says "$( [ "$answer" = 0 ] && echo "$rerun" || echo "$look")"
  expect "it looks no further" silent "Looking once more"
  expect "it does not say that it released something" silent "Released:"
  done_
done <<EOF
after a stop|3|Failed|list-fails-later
after a stop|3|Failed|list-is-empty-later
after a stop|3|Failed|list-lacks-the-new
after a release that stops nothing|0|Succeeded|list-fails-later
after a release that stops nothing|0|Succeeded|list-is-empty-later
after a release that stops nothing|0|Succeeded|list-lacks-the-new
neither before the roll nor after it|0|Succeeded|list-fails
neither before the roll nor after it|0|Succeeded|list-is-empty
EOF

case_ "something is missing again after the roll: an old server has started after the new one"
answers "$(marker 0 "")" Succeeded
answers_later "$(marker 3 toy-credit.used,toy-customer-directory)" Failed
release "$new" "$new_web"
expect "the release fails" fails
expect "it names toy-credit.used" says "  toy-credit.used"
expect "it names toy-customer-directory" says "  toy-customer-directory"
expect "the way on is the rebuild, not only the release again" says "Go on:    stop the server, with any old revision that is active, and run the job rebuild-projections"
expect "it does not say that it released something" silent "Released:"
done_

case_ "the image cannot tell after the roll"
answers "$(marker 0 "")" Succeeded
answers_later "$(marker 1 "")" Failed
release "$new" "$new_web"
expect "the release fails" fails
expect "it says that the new server answers" says "The new server answers at"
expect "every step can be repeated" says "$rerun"
done_

# --stop-old-server forgives a job that fails without a word: the image may not know the question. One that ends the
# job well does.
while IFS='|' read -r ends why file option; do
  case_ "after the roll the job ends $ends and its log $why: no answer${option:+, also with $option}"
  answers "$(marker 0 "")" Succeeded
  touch "$file"; echo "$ends" > later-ends
  release ${option:+"$option"} "$new" "$new_web"
  expect "the release fails" fails
  expect "it says that the new server answers" says "The new server answers at"
  expect "it says what it does not know" says "It cannot tell whether anything is left to build."
  expect "every step can be repeated" says "$rerun"
  expect "it does not say that it released something" silent "Released:"
  done_
done <<EOF
Failed|cannot be read|later-silent|
Failed|is empty|later-empty|
Succeeded|cannot be read|later-silent|
Succeeded|cannot be read|later-silent|--stop-old-server
Succeeded|is empty|later-empty|--stop-old-server
Succeeded|is empty|later-empty|
EOF

what="  ... and the same release again, once the log can be read, ends well"
rm later-empty
release "$new" "$new_web"
expect "the release succeeds" succeeds
expect "the new server only restarts" steps "${ask}restart server;restart web;$after"
done_

# ---- without the question ----------------------------------------------------------------------------------------------

case_ "going back from a new server that ran: it stops before the old version's migration, and nothing decides"
touch no-extension
printf 'server--2\tFalse\t0\t%s\nserver--3\tTrue\t1\t%s\n' "$old" "$new" > revisions
echo server--3 > ready
echo "$new_web" > web
release --stop-old-server "$old" "$old_web"
expect "the release succeeds" succeeds
expect "stopped, then rolled to the old images" steps "deactivate server--3;old server gone;wait 40 seconds;replicas of server--3;update server $old;update web $old_web;rebuild job $old;ask $old;start check-new-projections;"
expect "it is stopped before the migration" before "replicas of server--3" "start migrate"
done_

while IFS='|' read -r why line; do
  case_ "  ... to an image from before the question, whose job fails $why: warned, not refused"
  answers_later "$line" Failed
  if [ -z "$line" ]; then rm later-log; touch later-silent; fi
  release --stop-old-server "$new" "$new_web"
  expect "the release succeeds" succeeds
  expect "it warns that nothing was answered" says "WARNING: it cannot tell. An image from before #826 does not know the question."
  expect "it names what it released" says "Released: $new $new_web"
  done_
done <<EOF
with something else in its log|Unhandled exception. System.InvalidOperationException: no signing certificate
before its log can be read|
EOF

case_ "  ... but not when the image knows the question and cannot tell"
answers_later "$(marker 1 "")" Failed
release --stop-old-server "$new" "$new_web"
expect "the release fails" fails
expect "it says what it does not know" says "It cannot tell whether anything is left to build."
done_

case_ "  ... in an environment from before the two jobs: warned, not refused"
touch no-extension no-job
release --stop-old-server "$new" "$new_web"
expect "the release succeeds" succeeds
expect "the old server is stopped and the apps roll" steps "$stop$roll_new"
expect "it warns that the rebuild's job has another image" says "WARNING: the job rebuild-projections still has an older image"
expect "it warns that nothing was answered" says "WARNING: it cannot tell"
done_

while IFS='|' read -r why files; do
  case_ "  ... but not when the job only does not take the image, $why"
  touch $files
  release --stop-old-server "$new" "$new_web"
  expect "the release fails" fails
  expect "the new server is known to answer" says "The new server answers at"
  expect "it says what it does not know" says "It cannot tell whether anything is left to build."
  expect "every step can be repeated" says "$rerun"
  expect "it does not say that it released something" silent "Released:"
  done_
done <<EOF
and Azure lists it|job-update-fails
and Azure does not list the jobs|job-update-fails job-list-fails
and the list is empty, although the migration's job exists|job-update-fails job-list-is-empty
EOF

case_ "  ... but not when the answer is that something is missing"
answers_later "$(marker 3 toy-credit.used)" Failed
release --stop-old-server "$new" "$new_web"
expect "the release fails" fails
expect "it names toy-credit.used" says "  toy-credit.used"
done_

case_ "  ... and when the migration fails, nothing answers any more: the way back comes first"
touch migrate-fails
release --stop-old-server "$new" "$new_web"
expect "the release fails" fails
expect "the old server is stopped, and nothing rolls" steps "$stop"
expect "it says that nothing answers" says "The old server is stopped, or may be, and no new one is known to work"
expect "it says how to go back, with the images that ran" says "$back $old $old_web"
expect "before how to go on" first "Go back:" "Go on:"
expect "it says how to go on" says "$rerun"
done_

case_ "  ... and when the step after the migration fails, the way on stays first"
touch dbinit-fails
release --stop-old-server "$new" "$new_web"
expect "the release fails" fails
expect "nothing rolls" steps "$stop"
expect "the way on comes first" first "Go on:" "Go back:"
done_

case_ "  ... and when the old server does not stop, the migration does not run"
echo 1000 > stays
release --stop-old-server "$new" "$new_web"
expect "the release fails" fails
expect "nothing but the stop was tried" test "$(grep '^= ' calls)" = "$(printf '= mode Multiple\n= deactivate server--2')"
expect "it says how to go back" says "$back $old $old_web"
done_

case_ "an image named by a tag may have changed: a revision with the same tag counts as the old server"
printf 'server--2\tTrue\t1\tregistry.test/server:latest\n' > revisions
release --stop-old-server registry.test/server:latest "$new_web"
expect "the release succeeds" succeeds
expect "it is stopped and started again" steps "${stop}activate server--2;update web $new_web;rebuild job registry.test/server:latest;ask registry.test/server:latest;start check-new-projections;"
done_

if [ "$failures" -eq 0 ]; then echo "test-release-projection-steps: all passed"; else echo "test-release-projection-steps: $failures failed"; exit 1; fi
