#!/usr/bin/env bash
# Checks the release's decision about projections (#826) in infra/live/release.sh without Azure: the script runs with
# fake az, curl and sleep commands first on PATH, which log every call and answer the queries the script makes, so
# nothing reaches Azure or the network. A version whose first start builds a projection (a new synchronous projection
# category, one marked for a refold, or a new or changed list index: ADR 0022 and ADR 0023 item 7, ADR 0015 item 4) must
# not run beside the old one, because what the old server commits after the build is missing from the new rows. The
# new image says whether it would (NewDay.Server check-new-projections: exit 0 nothing, 3 something, anything else it
# could not tell); a release without new projections keeps rolling the old revision over to the new one as before.
#
# The script under test defines, at the top level (`name() {` ... a closing `}` in the first column), the two steps that
# talk to Azure for this. The check replaces their bodies with stubs and leaves everything else as it is:
#   new_projections <server-image>  asks the new image (check-new-projections against the live database) which
#                                   projections its first start would build; prints their names on standard output;
#                                   returns 0 when none, 3 when some, anything else when it could not tell.
#   stop_old_server                 stops the running server revision, and with it the server's workers, and returns
#                                   once none of its replicas runs; non-zero when it could not.
# The release asks twice. The first question decides about the old server; new_projections above stands for it. The second
# comes after the roll, once the new server answers, and is not stubbed: the script runs the job check-new-projections and
# reads the answer in its log, one line
#   newday-check-new-projections run=<run> exit=<0|3|...> count=<n> names=<a>,<b> end
# where <run> is what the release gave the job as CheckNewProjections__Run. The fake az answers it with that line (nothing
# is left to build, and the job ends Succeeded), and lists the server's revisions as Azure does: the new one active, the
# old one inactive once it is stopped or replaced.
# What is checked: the first question is asked once, with the new server image, after the migration job and before the
# server's image changes; 0 rolls the apps as before and stops nothing; 3 stops the old server once, before the server's image
# changes, then rolls, and prints the names; any other answer, or a stop that fails, rolls nothing and fails the release;
# --database-only stops and rolls nothing whatever the answer; apps stopped on purpose are left alone. After the roll only
# the whole answer that nothing is left to build ends the release well: no answer, an answer with names, or (after a stop)
# a revision list without any revision fails it, and it says what to do.
#
# Run from a clone: bash tools/test-release-projections.sh [release-script]   (default: infra/live/release.sh)
# Needs git, awk and sed. release.sh needs bash 4.4 (inherit_errexit); under an older bash (macOS's 3.2) the copy runs
# without that option, which changes nothing these cases look at.
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
src="${1:-infra/live/release.sh}"
[ -f "$src" ] || { echo "test-release-projections: $src not found" >&2; exit 2; }

tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
failures=0

old_server="registry.test/server@sha256:0001" old_web="registry.test/web@sha256:0001"
new_server="registry.test/server@sha256:0826" new_web="registry.test/web@sha256:0826"

# ---- the release script, with the two Azure steps stubbed -----------------------------------------------------------

for step in new_projections stop_old_server; do
  if ! grep -Eq "^$step\(\)[[:blank:]]*\{" "$src"; then
    echo "FAIL $src does not define $step() at the top level (see the header of this check)"
    failures=$((failures + 1))
  fi
done

cat > "$tmp/stubs.sh" <<'EOF'
# Stubs of tools/test-release-projections.sh for the two steps that talk to Azure (#826).
new_projections() {
  echo "= check ${1:-}" >> "$RELEASE_TEST_CALLS"
  if [ -n "${RELEASE_TEST_NAMES:-}" ]; then printf '%s\n' $RELEASE_TEST_NAMES; fi
  return "${RELEASE_TEST_CHECK:-0}"
}
stop_old_server() {
  echo "= stop-old-server" >> "$RELEASE_TEST_CALLS"
  if [ "${RELEASE_TEST_STOP:-0}" -ne 0 ]; then return "$RELEASE_TEST_STOP"; fi
  awk -F '\t' -v OFS='\t' '{ $2 = "False"; $3 = 0; print }' "$RELEASE_TEST_STATE/revisions" > "$RELEASE_TEST_STATE/revisions.new"
  mv "$RELEASE_TEST_STATE/revisions.new" "$RELEASE_TEST_STATE/revisions"
}
EOF

# The script's own definitions of the two steps are left out (a one-line definition too).
strip='
/^(new_projections|stop_old_server)\(\)[[:blank:]]*\{/ { if ($0 ~ /\}[[:blank:]]*$/) next; skip = 1; next }
skip { if ($0 ~ /^}/) skip = 0; next }
{ print }'
if [ "${BASH_VERSINFO[0]}" -gt 4 ] || { [ "${BASH_VERSINFO[0]}" -eq 4 ] && [ "${BASH_VERSINFO[1]}" -ge 4 ]; }; then
  errexit='s/^$//'
else
  errexit='s/^shopt -s inherit_errexit.*/shopt -s inherit_errexit 2>\/dev\/null || true/'
fi

tree="$tmp/tree"
mkdir -p "$tree"
cp -R infra "$tree/"
rm -f "$tree/infra/.env"
{
  sed -n 1p "$src"
  cat "$tmp/stubs.sh"
  sed 1d "$src" | awk "$strip" | sed "$errexit"
} > "$tree/infra/live/release.sh"

# ---- fake commands ----------------------------------------------------------------------------------------------------

bin="$tmp/bin"
mkdir -p "$bin"
cat > "$bin/az" <<'EOF'
#!/usr/bin/env bash
# The az of tools/test-release-projections.sh: never reaches Azure. Logs the call, keeps each app's image and revision
# in $RELEASE_TEST_STATE, and answers the queries infra/live/release.sh makes. Lines starting with "= " say what happened.
# The server's revisions are in the file revisions (name, active, replicas, image; the newest last), and the run that the
# job check-new-projections was given is in the file run.
set -eu
log="$RELEASE_TEST_CALLS" state="$RELEASE_TEST_STATE"
echo "az $*" >> "$log"
all=" $* " name="" query="" image="" settings=""
while [ $# -gt 0 ]; do
  case "$1" in
    -n|--name) name="${2:-}"; shift ;;
    --query) query="${2:-}"; shift ;;
    --image) image="${2:-}"; shift ;;
    --set-env-vars) settings="${2:-}"; shift ;;
  esac
  shift
done
case "$all" in
  " containerapp job update "*)
    if [ "$name" = check-new-projections ]; then echo "${settings#CheckNewProjections__Run=}" > "$state/run"; fi
    echo "= job-image $name $image" >> "$log" ;;
  " containerapp job start "*) echo "= job-start $name" >> "$log"; echo "$name-execution-1" ;;
  " containerapp job execution show -n check-new-projections "*)  # exit code 3 counts as Failed
    if [ -n "${RELEASE_TEST_SECOND_NAMES:-}" ]; then echo "Failed"; else echo "Succeeded"; fi ;;
  " containerapp job execution show "*) echo "Succeeded" ;;
  " containerapp job logs show -n check-new-projections "*)
    if [ "${RELEASE_TEST_SECOND:-}" = empty ]; then exit 0; fi
    names="${RELEASE_TEST_SECOND_NAMES:-}" exit_code=0
    if [ -n "$names" ]; then exit_code=3; fi
    set -- $names
    echo "2026-12-22T10:00:00Z Database not reachable yet; retrying."
    echo "2026-12-22T10:00:01Z newday-check-new-projections run=$(cat "$state/run") exit=$exit_code count=$# names=$(echo "$names" | tr ' ' ',') end" ;;
  " containerapp revision list -n server "*)
    if [ "${RELEASE_TEST_LIST:-}" = empty ]; then exit 0; fi
    if [ "${RELEASE_TEST_LIST:-}" = empty-after-roll ] && [ -f "$state/rolled" ]; then exit 0; fi
    cat "$state/revisions" ;;
  " containerapp job show "*) echo "pg-test.postgres.database.azure.com" ;;
  " postgres flexible-server show "*) echo "Ready" ;;
  " containerapp revision restart "*) echo "= restart $name" >> "$log" ;;
  " containerapp update "*)
    if [ -n "$image" ]; then echo "$image" > "$state/image.$name"; fi
    echo $(( $(cat "$state/revision.$name") + 1 )) > "$state/revision.$name"
    if [ "$name" = server ]; then
      awk -F '\t' -v OFS='\t' '{ $2 = "False"; $3 = 0; print }' "$state/revisions" > "$state/revisions.new"
      printf 'server--%s\tTrue\t1\t%s\n' "$(cat "$state/revision.server")" "$(cat "$state/image.server")" >> "$state/revisions.new"
      mv "$state/revisions.new" "$state/revisions"
      touch "$state/rolled"
    fi
    echo "= update $name $image" >> "$log" ;;
  " containerapp show "*)
    case "$query" in
      *runningStatus*) cat "$state/status" ;;
      *"join("*) r="$name--$(cat "$state/revision.$name")"; echo "$r $r $(cat "$state/image.$name")" ;;
      *latestRevisionName*|*latestReadyRevisionName*) echo "$name--$(cat "$state/revision.$name")" ;;
      *image*) cat "$state/image.$name" ;;
    esac ;;
esac
EOF
cat > "$bin/curl" <<'EOF'
#!/usr/bin/env bash
echo "= health" >> "$RELEASE_TEST_CALLS"
printf 200
EOF
printf '#!/usr/bin/env bash\nexit 0\n' > "$bin/sleep"
chmod +x "$bin/az" "$bin/curl" "$bin/sleep"
# The fakes must be what runs. If not, for whatever reason, stop here; and a real az would find nobody signed in.
export AZURE_CONFIG_DIR="$tmp/no-azure-profile"
for fake in az curl sleep; do
  if [ "$(PATH="$bin:$PATH" command -v "$fake")" != "$bin/$fake" ]; then echo "The fake $fake is not the one that would run. Nothing was run." >&2; exit 2; fi
done

# ---- running a case ---------------------------------------------------------------------------------------------------

# release <case> [NAME=value ...] -- <release.sh arguments>: runs the stubbed copy from a fresh state (apps Running on the
# old images, revision 1) with those settings; sets $code, $calls (the call log) and $out (stdout and stderr). Settings:
#   RELEASE_TEST_CHECK=<n>        what new_projections returns (default 0)
#   RELEASE_TEST_NAMES="<a> <b>"  the names it prints
#   RELEASE_TEST_STOP=<n>         what stop_old_server returns (default 0)
#   RELEASE_TEST_APPS=Stopped     the apps were stopped on purpose (default Running)
#   RELEASE_TEST_SECOND=empty     the job that is asked after the roll ends Succeeded with an empty log
#   RELEASE_TEST_SECOND_NAMES="<a> <b>"  what that job says is left to build (default nothing)
#   RELEASE_TEST_LIST=empty-after-roll   Azure lists no revision of the server once its image has changed
#   RELEASE_TEST_LIST=empty       Azure never lists one, not before the roll either
case_no=0
release() {
  local name=$1 dir
  shift
  local -a settings=()
  while [ "$1" != -- ]; do settings+=("$1"); shift; done
  shift
  case_no=$((case_no + 1))
  current_case=$name
  case_failed=false
  dir="$tmp/case.$case_no"
  mkdir -p "$dir/state"
  calls="$dir/calls" out="$dir/out"
  : > "$calls"
  printf '%s\n' "$old_server" > "$dir/state/image.server"
  printf '%s\n' "$old_web" > "$dir/state/image.web"
  echo 1 > "$dir/state/revision.server"
  echo 1 > "$dir/state/revision.web"
  printf 'server--1\tTrue\t1\t%s\n' "$old_server" > "$dir/state/revisions"
  echo Running > "$dir/state/status"
  code=0
  (
    export RELEASE_TEST_CALLS="$calls" RELEASE_TEST_STATE="$dir/state" AZURE_SUBSCRIPTION_ID=00000000-0000-0000-0000-000000000826
    unset RELEASE_TEST_CHECK RELEASE_TEST_NAMES RELEASE_TEST_STOP RELEASE_TEST_APPS RELEASE_TEST_SECOND RELEASE_TEST_SECOND_NAMES RELEASE_TEST_LIST
    for setting in ${settings[@]+"${settings[@]}"}; do export "${setting?}"; done
    if [ "${RELEASE_TEST_APPS:-Running}" != Running ]; then echo "$RELEASE_TEST_APPS" > "$dir/state/status"; fi
    cd "$dir"
    PATH="$bin:$PATH" "$BASH" "$tree/infra/live/release.sh" "$@"
  ) > "$out" 2>&1 || code=$?
}

# The first line of the call log that is exactly <line>, or 0 when there is none.
line_of() { grep -nFx -- "$1" "$calls" | head -n 1 | cut -d: -f1 || true; }
count_of() { grep -cFx -- "$1" "$calls" || true; }
first_of() { local n; n=$(line_of "$1"); echo "${n:-0}"; }
updates() { grep -cE '^= (update|restart) ' "$calls" || true; }

# expect <what> <condition...>: one check of the current case; a failure shows the case's calls and output once.
expect() {
  local what=$1
  shift
  if "$@"; then return 0; fi
  echo "FAIL $current_case: $what"
  if ! $case_failed; then
    echo "    exit code $code; calls:"; sed 's/^/      /' "$calls"
    echo "    output:"; sed 's/^/      /' "$out"
  fi
  case_failed=true
  failures=$((failures + 1))
}

done_case() { if ! $case_failed; then echo "ok   $current_case"; fi; }

before() { local a b; a=$(first_of "$1"); b=$(first_of "$2"); [ "$a" -gt 0 ] && [ "$b" -gt 0 ] && [ "$a" -lt "$b" ]; }
is() { [ "$1" = "$2" ]; }
named() { grep -qF -- "$1" "$out"; }
unnamed() { ! named "$1"; }

# ---- cases ------------------------------------------------------------------------------------------------------------

release "nothing to build: the apps roll as before, nothing is stopped" RELEASE_TEST_CHECK=0 -- "$new_server" "$new_web"
expect "the release succeeds" is "$code" 0
expect "the new server image is asked exactly once" is "$(count_of "= check $new_server")" 1
expect "nothing else is asked" is "$(grep -c '^= check' "$calls" || true)" 1
expect "it is asked after the migration job" before "= job-start migrate" "= check $new_server"
expect "it is asked before the server's image changes" before "= check $new_server" "= update server $new_server"
expect "the old server is not stopped" is "$(grep -c '^= stop-old-server' "$calls" || true)" 0
expect "the server rolls to the new image" is "$(count_of "= update server $new_server")" 1
expect "the web app rolls to the new image" is "$(count_of "= update web $new_web")" 1
done_case

release "projections to build: the old server stops before the new one starts" RELEASE_TEST_CHECK=3 "RELEASE_TEST_NAMES=toy-credit.used toy-customer-directory" -- "$new_server" "$new_web"
expect "the release succeeds" is "$code" 0
expect "the new server image is asked exactly once" is "$(count_of "= check $new_server")" 1
expect "it is asked after the migration job" before "= job-start migrate" "= check $new_server"
expect "the old server is stopped exactly once" is "$(grep -c '^= stop-old-server' "$calls" || true)" 1
expect "it is stopped after the answer" before "= check $new_server" "= stop-old-server"
expect "it is stopped before the server's image changes" before "= stop-old-server" "= update server $new_server"
expect "the server rolls to the new image" is "$(count_of "= update server $new_server")" 1
expect "the web app rolls to the new image" is "$(count_of "= update web $new_web")" 1
expect "the release names toy-credit.used" named "toy-credit.used"
expect "the release names toy-customer-directory" named "toy-customer-directory"
done_case

for answer in 1 2; do
  release "the check cannot tell (exit $answer): nothing is stopped or rolled, the release fails" RELEASE_TEST_CHECK=$answer -- "$new_server" "$new_web"
  expect "the release fails" test "$code" -ne 0
  expect "the new server image was asked" is "$(count_of "= check $new_server")" 1
  expect "the old server is not stopped" is "$(grep -c '^= stop-old-server' "$calls" || true)" 0
  expect "no app changes image or restarts" is "$(updates)" 0
  done_case
done

release "the old server does not stop: the new one does not start, the release fails" RELEASE_TEST_CHECK=3 RELEASE_TEST_NAMES=toy-credit.used RELEASE_TEST_STOP=1 -- "$new_server" "$new_web"
expect "the release fails" test "$code" -ne 0
expect "the stop was tried" is "$(grep -c '^= stop-old-server' "$calls" || true)" 1
expect "no app changes image or restarts" is "$(updates)" 0
done_case

release "--database-only: nothing is stopped or rolled, whatever the new image would build" RELEASE_TEST_CHECK=3 RELEASE_TEST_NAMES=toy-credit.used -- --database-only "$new_server"
expect "the release succeeds" is "$code" 0
expect "the migration job ran with the new image" is "$(count_of "= job-image migrate $new_server")" 1
expect "the old server is not stopped" is "$(grep -c '^= stop-old-server' "$calls" || true)" 0
expect "no app changes image or restarts" is "$(updates)" 0
done_case

release "apps stopped on purpose: nothing is asked, stopped or rolled" RELEASE_TEST_APPS=Stopped RELEASE_TEST_CHECK=3 RELEASE_TEST_NAMES=toy-credit.used -- "$new_server" "$new_web"
expect "the release fails" test "$code" -ne 0
expect "no job runs" is "$(grep -c '^= job-start' "$calls" || true)" 0
expect "nothing is asked" is "$(grep -c '^= check' "$calls" || true)" 0
expect "the old server is not stopped" is "$(grep -c '^= stop-old-server' "$calls" || true)" 0
expect "no app changes image or restarts" is "$(updates)" 0
done_case

release "after the roll the job ends well but its log is empty: that is no answer, the release fails" RELEASE_TEST_SECOND=empty -- "$new_server" "$new_web"
expect "the release fails" test "$code" -ne 0
expect "the server had rolled to the new image" is "$(count_of "= update server $new_server")" 1
expect "the new image is asked again after the roll" before "= update server $new_server" "= job-start check-new-projections"
expect "it does not say that it released something" unnamed "Released:"
expect "it says what to do" named "Go on:"
expect "the way on is the same release again" named "run the same release again"
done_case

release "after the roll projections are left to build: the release names them and fails" "RELEASE_TEST_SECOND_NAMES=toy-credit.used toy-customer-directory" -- "$new_server" "$new_web"
expect "the release fails" test "$code" -ne 0
expect "the server had rolled to the new image" is "$(count_of "= update server $new_server")" 1
expect "the new image is asked again after the roll" before "= update server $new_server" "= job-start check-new-projections"
expect "the release names toy-credit.used" named "toy-credit.used"
expect "the release names toy-customer-directory" named "toy-customer-directory"
expect "it does not say that it released something" unnamed "Released:"
expect "it says what to do" named "Go on:"
expect "the way on is the rebuild" named "run the job rebuild-projections"
done_case

# Whether Azure listed the old one before the roll makes no difference: after it, the new one at least must be there.
for list in empty-after-roll empty; do
  release "after the roll Azure lists no revision of the server ($list): whether an old one runs is unknown, the release fails" RELEASE_TEST_CHECK=3 RELEASE_TEST_NAMES=toy-credit.used "RELEASE_TEST_LIST=$list" -- "$new_server" "$new_web"
  expect "the release fails" test "$code" -ne 0
  expect "the old server was stopped before the roll" before "= stop-old-server" "= update server $new_server"
  expect "it says what it does not know" named "Cannot tell whether an old server runs beside the new one"
  expect "it does not say that it released something" unnamed "Released:"
  expect "it says what to do" named "Go on:"
  done_case
done

if [ "$failures" -eq 0 ]; then echo "test-release-projections: all passed"; else echo "test-release-projections: $failures failed"; exit 1; fi
