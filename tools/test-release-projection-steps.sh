#!/usr/bin/env bash
# Checks the steps of infra/live/release.sh that tools/test-release-projections.sh replaces with stubs (#826), without
# Azure: asking the new image what its first start would build (the job check-new-projections and the answer in its log),
# stopping the old server (its revisions), and coming back after a release that failed once the old server was stopped.
# The whole script runs with fake az, curl and sleep commands first on PATH. The fake az plays the job, which has a log
# only while it runs, and keeps the server's revisions in a file: one active at a time, and a deactivated one keeps its
# replica for a while. Nothing reaches Azure or the network, so this shows what the script does with Azure's answers, not
# that Azure gives them: what still has to be seen there is listed in infra/README.md, live, "New projections".
#
# Run from a clone: bash tools/test-release-projection-steps.sh        (needs git and sed; also runs in bash 3.2)
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"

tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
failures=0
old=registry.test/server@sha256:0001 old_web=registry.test/web@sha256:0001
new=registry.test/server@sha256:0826 new_web=registry.test/web@sha256:0826

mkdir -p "$tmp/tree" "$tmp/bin"
cp -R infra "$tmp/tree/"
rm -f "$tmp/tree/infra/.env"
# release.sh needs bash 4.4 (inherit_errexit); an older bash runs it without that option, which these cases do not need.
if ! (shopt -s inherit_errexit) 2>/dev/null; then sed -i.bak 's/^shopt -s inherit_errexit.*//' "$tmp/tree/infra/live/release.sh"; fi

# ---- fake commands ----------------------------------------------------------------------------------------------------

cat > "$tmp/bin/az" <<'EOF'
#!/usr/bin/env bash
# The az of tools/test-release-projection-steps.sh: never reaches Azure. State in the current folder: calls (the log;
# lines starting with "= " say what happened), revisions (the server's: name, active, replicas, image; the last is the
# newest), web (the web app's image), log (the job's log, @RUN@ for the run it was asked for), and one file a setting.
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
case "$all" in
  " extension show "*) [ ! -f no-extension ] ;;
  " postgres flexible-server show "*) echo Ready ;;
  " containerapp job show -n check-new-projections "*) if [ -f no-job ]; then echo "(ResourceNotFound)" >&2; exit 3; fi ;;
  " containerapp job show "*) echo pg-test.postgres.database.azure.com ;;
  " containerapp job update -n check-new-projections "*)
    say "ask $image"; echo "${settings#CheckNewProjections__Run=}" > run; echo 0 > looks ;;
  " containerapp job update "*) ;;
  " containerapp job start "*) say "start $name"; echo "$name-1" ;;
  " containerapp job execution show -n check-new-projections "*)
    echo $(( $(cat looks) + 1 )) > looks
    if [ "$(cat looks)" -lt 3 ]; then echo Running; else setting ends Succeeded; fi ;;
  " containerapp job execution show "*) echo Succeeded ;;
  " containerapp job logs show "*)
    if [ "$(cat looks)" -eq 0 ] || [ ! -f log ]; then echo "ERROR: No replicas found for execution" >&2; exit 1; fi
    sed "s/@RUN@/$(cat run)/g" log ;;
  " containerapp revision list "*)
    if [ -f list-fails ]; then echo "ERROR: (ServiceUnavailable)" >&2; exit 1; fi
    if [ -f list-is-empty ]; then exit 0; fi
    sed "s/\$/$(printf '\r')/" revisions
    if [ -f leaving ]; then
      left=$(( $(cat leaving) - 1 )); echo "$left" > leaving
      if [ "$left" -eq 0 ]; then replace '$2 == "False" && $3 != "None" { $3 = 0 } { print }'; say "old server gone"; fi
    fi ;;
  " containerapp revision show "*) awk -F '\t' -v r="$revision" '$1 == r { print $2 }' revisions ;;
  " containerapp revision deactivate "*) say "deactivate $revision"; setting stays 2 > leaving; replace -v r="$revision" '$1 == r { $2 = "False" } { print }' ;;
  " containerapp revision activate "*) say "activate $revision"; replace -v r="$revision" '$1 == r { $2 = "True"; $3 = 1 } { print }' ;;
  " containerapp revision restart "*) say "restart $name" ;;
  " containerapp update -n server "*)
    say "update server $image"
    replace '{ $2 = "False"; $3 = 0; print }'
    printf 'server--%s\tTrue\t1\t%s\n' "$(( $(wc -l < revisions) + 1 ))" "$image" >> revisions ;;
  " containerapp update -n web "*) say "update web $image"; echo "$image" > web ;;
  " containerapp show -n web "*) case "$query" in *"join("*) echo "web--1 web--1 $(cat web)" ;; *image*) cat web ;; *) echo web--1 ;; esac ;;
  " containerapp show -n server "*)
    case "$query" in
      *runningStatus*) echo Running ;;
      *"join("*) echo "$(newest 1) $(setting ready "$(newest 1)") $(newest 4)" ;;
      *latestRevisionName*) newest 1 ;;
      *image*) newest 4 ;;
    esac ;;
  *) echo "The fake az does not know: az$all" >&2; exit 2 ;;
esac
EOF
printf '#!/usr/bin/env bash\nprintf 200\n' > "$tmp/bin/curl"
printf '#!/usr/bin/env bash\nexit 0\n' > "$tmp/bin/sleep"
chmod +x "$tmp/bin/az" "$tmp/bin/curl" "$tmp/bin/sleep"

# ---- running a case ---------------------------------------------------------------------------------------------------

n=0
case_() {  # <what> : a fresh live environment, the old server awake on its second revision
  n=$((n + 1)); what=$1; ok=true
  mkdir "$tmp/$n"; cd "$tmp/$n"
  printf 'server--1\tFalse\t0\tregistry.test/server@sha256:0000\nserver--2\tTrue\t1\t%s\n' "$old" > revisions
  echo "$old_web" > web
}
answers() { printf '%s\n' "2026-12-22T10:00:00Z Database not reachable yet; retrying." "$1" > log; echo "$2" > ends; }  # <log line> <how the job ends>
marker() { echo "newday-check-new-projections run=${3:-@RUN@} exit=$1 count=$( [ -z "$2" ] && echo 0 || tr ',' '\n' <<< "$2" | grep -c .) names=$2 end"; }  # <exit> <names> [<run>]
release() {  # <release.sh arguments> : sets $code, and $out to the file with what it said; the state stays as it leaves it
  code=0; out="$PWD/out"; : > calls
  AZURE_SUBSCRIPTION_ID=00000000-0000-0000-0000-000000000826 PATH="$tmp/bin:$PATH" \
    "$BASH" "$tmp/tree/infra/live/release.sh" "$@" > "$out" 2>&1 < /dev/null || code=$?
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
steps() { [ "$(grep '^= ' calls | grep -vE '^= start (migrate|dbinit)$' | sed 's/^= //' | tr '\n' ';')" = "$1" ]; }  # exactly these, in this order
ask="ask $new;start check-new-projections;"
roll_new="update server $new;update web $new_web;"

# ---- what the new image answers ---------------------------------------------------------------------------------------

case_ "nothing to build: the old server is not stopped"
answers "$(marker 0 "")" Succeeded
release "$new" "$new_web"
expect "the release succeeds" succeeds
expect "the image is asked, then the apps roll" steps "$ask$roll_new"
done_

case_ "the answer is found with what a log puts around it: a time stamp, JSON, a carriage return, twice"
answers "{\"TimeStamp\":\"2026-12-22\",\"Log\":\"$(marker 0 "")\"}" Succeeded
printf '2026-12-22T10:00:01Z %s\r\n' "$(marker 0 "")" >> log
release "$new" "$new_web"
expect "the release succeeds" succeeds
expect "the apps roll" steps "$ask$roll_new"
done_

case_ "projections to build: the old server is deactivated, and the new one starts only when its replica is gone"
answers "$(marker 3 toy-credit.used,toy-customer-directory)" Failed
echo 4 > stays
release "$new" "$new_web"
expect "the release succeeds" succeeds
expect "only the active revision is deactivated, gone before the update" steps "${ask}deactivate server--2;old server gone;$roll_new"
expect "it names toy-credit.used" says "  toy-credit.used"
expect "it names toy-customer-directory" says "  toy-customer-directory"
expect "a release that went well explains no way back" silent "Go back"
done_

case_ "projections to build and the old server sleeps: it is deactivated all the same"
answers "$(marker 3 toy-credit.used)" Failed
printf 'server--2\tTrue\t0\t%s\n' "$old" > revisions
release "$new" "$new_web"
expect "the release succeeds" succeeds
expect "the sleeping revision is deactivated" steps "${ask}deactivate server--2;$roll_new"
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
expect "it names the script that creates the job" says "infra/live/deploy.sh"
done_

# ---- stopping the old server, and coming back ---------------------------------------------------------------------------

case_ "the old server's replica does not go away: the new one does not start"
answers "$(marker 3 toy-credit.used)" Failed
echo 1000 > stays
release "$new" "$new_web"
expect "the release fails" fails
expect "nothing rolls" steps "${ask}deactivate server--2;"
expect "it says how to go on" says "run the same release again"
expect "it says how to go back, with the images that ran" says "infra/live/release.sh --stop-old-server $old $old_web"
done_

what="  ... and going back starts that revision again"
printf 'server--2\tFalse\t0\t%s\n' "$old" > revisions
release --stop-old-server "$old" "$old_web"
expect "the release succeeds" succeeds
expect "nothing is asked; the stopped revision starts" steps "activate server--2;restart web;"
done_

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
  expect "it says why" says "Cannot tell which revisions of the server run."
  done_
done

case_ "the new server does not become ready after the old one stopped"
answers "$(marker 3 toy-credit.used)" Failed
echo server--2 > ready
release "$new" "$new_web"
expect "the release fails" fails
expect "it does not say that the old one may still serve" silent "The old one may still be serving"
expect "it says how to go back, with the images that ran" says "infra/live/release.sh --stop-old-server $old $old_web"
done_

what="  ... and the same release again does not stop the new version's own revision"
rm ready
release "$new" "$new_web"
expect "the release succeeds" succeeds
expect "it is asked again and restarted" steps "${ask}restart server;restart web;"
done_

case_ "going back from a new server that ran: it stops before the old version starts, and nothing is asked"
touch no-extension no-job
printf 'server--2\tFalse\t0\t%s\nserver--3\tTrue\t1\t%s\n' "$old" "$new" > revisions
echo "$new_web" > web
release --stop-old-server "$old" "$old_web"
expect "the release succeeds" succeeds
expect "stopped, then rolled to the old images" steps "deactivate server--3;old server gone;update server $old;update web $old_web;"
done_

case_ "an image named by a tag may have changed: a revision with the same tag counts as the old server"
printf 'server--2\tTrue\t1\tregistry.test/server:latest\n' > revisions
release --stop-old-server registry.test/server:latest "$new_web"
expect "the release succeeds" succeeds
expect "it is stopped and started again" steps "deactivate server--2;old server gone;activate server--2;update web $new_web;"
done_

if [ "$failures" -eq 0 ]; then echo "test-release-projection-steps: all passed"; else echo "test-release-projection-steps: $failures failed"; exit 1; fi
