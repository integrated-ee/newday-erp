#!/usr/bin/env bash
# Checks the load wait of tools/main-ci.sh before the timed demo data runs (#916). On a quiet machine the runs start at
# once. On a loaded one it warns, reads the load every MAIN_CI_LOAD_POLL seconds and starts them when it has fallen to
# MAIN_CI_MAX_LOAD or MAIN_CI_LOAD_WAIT seconds have gone by. It never skips them and runs them as before: one
# `dotnet test` of the Performance tests with NEWDAY_PERFORMANCE=1 and the same arguments (their 10-minute limits are
# in the tests). A wrong setting stops it before the full run.
#
# Runs the current tools/main-ci.sh in a sandbox: a clone of a made-up repository whose main holds it and a fake
# tools/local-ci.sh, with fake dotnet, sysctl and sleep commands first on PATH (sysctl gives the loads of FAKE_LOADS,
# sleep only records) and HOME in the sandbox. Builds nothing and runs no test; takes a few seconds.
# Run from a clone: bash tools/test-main-ci.sh
# Needs git and awk.
set -euo pipefail
unset MAIN_CI_MAX_LOAD MAIN_CI_LOAD_WAIT MAIN_CI_LOAD_POLL
here=$(cd "$(dirname "$0")" && pwd)
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
failures=0

# The made-up repository: main holds the main-ci.sh under test and a fake local-ci.sh (the full run) that records its call.
git init -q --bare "$tmp/origin.git"
git init -q "$tmp/seed"
mkdir -p "$tmp/seed/tools"
cp "$here/main-ci.sh" "$tmp/seed/tools/main-ci.sh"
cat > "$tmp/seed/tools/local-ci.sh" <<'EOF'
#!/usr/bin/env bash
echo "local-ci $*" >> "$FAKE_RECORD/order"
EOF
git -C "$tmp/seed" add -A
git -C "$tmp/seed" -c user.name=test -c user.email=test@example.invalid commit -q -m "main"
git -C "$tmp/seed" push -q "$tmp/origin.git" HEAD:refs/heads/main
git clone -q -b main "$tmp/origin.git" "$tmp/clone"
sha=$(git -C "$tmp/clone" rev-parse origin/main)

# The fakes. Each records what it was asked in $FAKE_RECORD/order, in the order main-ci.sh asked.
mkdir -p "$tmp/bin"
cat > "$tmp/bin/dotnet" <<'EOF'
#!/usr/bin/env bash
case "${1:-}" in
  --list-sdks) echo "10.0.100 [$FAKE_RECORD/no-dotnet-here/sdk]" ;;
  test)
    echo "$* | NEWDAY_PERFORMANCE=${NEWDAY_PERFORMANCE:-} | head=$(git rev-parse HEAD)" >> "$FAKE_RECORD/order"
    echo "DD60 standard run on local: 5.43 min, 3500 plans, 80000 steps"
    echo "DD60 standard run on local: 5.43 min, 3500 plans, 80000 steps" # a log can hold a test's output twice
    echo "DD99 standard trading run on local: 6.10 min, 5000 plans, 90000 steps"
    echo "DD114 standard manufacturing run on local: 6.08 min, 6000 plans, 100000 steps"
    exit "${FAKE_TEST_EXIT:-0}"
    ;;
  *) echo "fake dotnet: not expected: $*" >&2; exit 3 ;;
esac
EOF
# The loads of FAKE_LOADS, one per reading, the last one again and again; "none": no load average. With FAKE_COMMA it
# writes a decimal comma unless LC_ALL is C, as macOS's sysctl does in an Estonian or German locale.
cat > "$tmp/bin/sysctl" <<'EOF'
#!/usr/bin/env bash
[ "$*" = "-n vm.loadavg" ] || { echo "fake sysctl: unknown oid $*" >&2; exit 1; }
n=$(cat "$FAKE_RECORD/readings" 2>/dev/null || echo 0)
echo $((n + 1)) > "$FAKE_RECORD/readings"
set -- $FAKE_LOADS
if [ "$n" -ge "$#" ]; then n=$(($# - 1)); fi
shift "$n"
echo "load $1" >> "$FAKE_RECORD/order"
[ "$1" != none ] || exit 1
if [ -n "${FAKE_COMMA:-}" ] && [ "${LC_ALL:-}" != C ]; then
  echo "{ ${1/./,} 1,00 1,00 }"
else
  echo "{ $1 1.00 1.00 }"
fi
EOF
# Records the wait; with FAKE_SLEEP_FAILS it fails, with FAKE_SLEEP_REAL it waits for real.
cat > "$tmp/bin/sleep" <<'EOF'
#!/usr/bin/env bash
echo "sleep $*" >> "$FAKE_RECORD/order"
[ -z "${FAKE_SLEEP_FAILS:-}" ] || exit 1
[ -z "${FAKE_SLEEP_REAL:-}" ] || /bin/sleep "$@"
EOF
chmod +x "$tmp/bin/dotnet" "$tmp/bin/sysctl" "$tmp/bin/sleep"
cores=$(getconf _NPROCESSORS_ONLN 2>/dev/null || nproc 2>/dev/null || echo 1)
run_tests="test tests/NewDay.DemoData.Tests --filter Category=Performance --logger console;verbosity=detailed -- xUnit.ParallelizeTestCollections=false | NEWDAY_PERFORMANCE=1 | head=$sha"

fail() {
  echo "FAIL $name: $*" >&2
  echo "  --- what main-ci.sh printed:" >&2
  sed 's/^/  /' "$rec/out" >&2
  echo "  --- what it asked, in order:" >&2
  sed 's/^/  /' "$rec/order" >&2 2>/dev/null || true
  failures=$((failures + 1))
}

# main_ci <name> [VAR=value]...: runs main-ci.sh --no-status in the sandbox with the given environment; sets code, rec.
main_ci() {
  name=$1
  shift
  rec="$tmp/case-$name"
  mkdir -p "$rec/home"
  : > "$rec/order"
  code=0
  env PATH="$tmp/bin:$PATH" HOME="$rec/home" FAKE_RECORD="$rec" FAKE_LOADS=1 "$@" \
    bash "$tmp/clone/tools/main-ci.sh" --no-status > "$rec/out" 2>&1 || code=$?
}

# expect_order <line>...: what main-ci.sh asked the fakes, exactly, in order.
expect_order() {
  local want
  want=$(printf '%s\n' "$@")
  [ "$(cat "$rec/order")" = "$want" ] || fail "asked, in order, not as wanted:"$'\n'"$want"
}

says() { grep -qF -- "$1" "$rec/out" || fail "did not say: $1"; }
never_says() { if grep -qF -- "$1" "$rec/out"; then fail "said: $1"; fi; }

# The line appended to ~/.newday-ci/main-green.txt keeps its form: <UTC time> <result> <sha> <seconds> <log>.
recorded() {
  local file="$rec/home/.newday-ci/main-green.txt"
  [ "$(wc -l < "$file" | tr -d ' ')" = 1 ] || fail "main-green.txt has not exactly one line"
  grep -qE "^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z $1 $sha [0-9]+ $rec/home/.newday-ci/$sha\\.log\$" "$file" \
    || fail "main-green.txt line not '<time> $1 $sha <seconds> <log>': $(cat "$file")"
}

ok() { [ "$failures" -gt "$1" ] || echo "ok $name"; }

# 1. A quiet machine: one reading after the full run, no wait, then the runs. The load is the first line of their log.
before=$failures
main_ci quiet MAIN_CI_MAX_LOAD=10 FAKE_LOADS=2.5
[ "$code" = 0 ] || fail "exit $code"
expect_order "local-ci $sha --no-status" "load 2.5" "$run_tests"
says "main-ci: machine load 2.5 (1-minute average) on $cores cores, at most 10; the timed runs start"
says "main-ci: demo data standard run passed (DD60 standard run on local: 5.43 min; DD99 standard trading run on local: 6.10 min; DD114 standard manufacturing run on local: 6.08 min; started at load 2.5 on $cores cores; log $rec/home/.newday-ci/$sha-standard-run.log)"
never_says "warning"
[ "$(head -1 "$rec/home/.newday-ci/$sha-standard-run.log")" = "main-ci: machine load 2.5 (1-minute average) on $cores cores, at most 10; the timed runs start" ] \
  || fail "the run's log does not start with the load"
grep -qF "DD114 standard manufacturing run on local: 6.08 min" "$rec/home/.newday-ci/$sha-standard-run.log" || fail "the run's log lost the tests' output"
recorded PASSED
ok "$before"

# 2. A loaded machine whose load falls: it warns, reads every 30 s, and starts the runs once the load is at most 10.
before=$failures
main_ci falls MAIN_CI_MAX_LOAD=10 MAIN_CI_LOAD_POLL=30 MAIN_CI_LOAD_WAIT=1800 FAKE_LOADS="25 18.5 6"
[ "$code" = 0 ] || fail "exit $code"
expect_order "local-ci $sha --no-status" "load 25" "sleep 30" "load 18.5" "sleep 30" "load 6" "$run_tests"
says "main-ci: warning: machine load 25 (1-minute average) on $cores cores is above 10; the timed runs (10 minutes each) can fail on a loaded machine (#902). Waiting up to 1800s for it to fall, reading it every 30s"
says "main-ci: machine load 6 after 60s, at most 10; the timed runs start"
says "started at load 6 on $cores cores after waiting 60s; log"
recorded PASSED
ok "$before"

# 3. A load that stays high: it waits the whole MAIN_CI_LOAD_WAIT (the last wait cut to what is left), then runs them anyway.
before=$failures
main_ci stays MAIN_CI_MAX_LOAD=10 MAIN_CI_LOAD_POLL=30 MAIN_CI_LOAD_WAIT=100 FAKE_LOADS=40
[ "$code" = 0 ] || fail "exit $code"
expect_order "local-ci $sha --no-status" "load 40" "sleep 30" "load 40" "sleep 30" "load 40" "sleep 30" "load 40" "sleep 10" "load 40" "$run_tests"
says "main-ci: warning: machine load still 40 after 100s, above 10; the timed runs start anyway, their limits unchanged."
says "main-ci: demo data standard run passed (DD60 standard run on local: 5.43 min;"
says "started at load 40 on $cores cores, above 10 after waiting 100s; log"
recorded PASSED
ok "$before"

# 4. No wait allowed (MAIN_CI_LOAD_WAIT=0): it warns and runs them at once. The default limit is the number of cores.
before=$failures
main_ci no-wait MAIN_CI_LOAD_WAIT=0 FAKE_LOADS=100000
[ "$code" = 0 ] || fail "exit $code"
expect_order "local-ci $sha --no-status" "load 100000" "$run_tests"
says "main-ci: warning: machine load 100000 (1-minute average) on $cores cores is above $cores;"
says "main-ci: warning: machine load still 100000 after 0s, above $cores;"
recorded PASSED
ok "$before"
before=$failures
main_ci default-limit FAKE_LOADS=0.01
[ "$code" = 0 ] || fail "exit $code"
expect_order "local-ci $sha --no-status" "load 0.01" "$run_tests"
says "main-ci: machine load 0.01 (1-minute average) on $cores cores, at most $cores; the timed runs start"
ok "$before"

# 5. A run that fails after the wait: FAILED as before, with the load it started at.
before=$failures
main_ci fails MAIN_CI_MAX_LOAD=10 MAIN_CI_LOAD_POLL=30 MAIN_CI_LOAD_WAIT=30 FAKE_LOADS=40 FAKE_TEST_EXIT=1
[ "$code" = 1 ] || fail "exit $code, not 1"
expect_order "local-ci $sha --no-status" "load 40" "sleep 30" "load 40" "$run_tests"
says "main-ci: demo data standard run FAILED (started at load 40 on $cores cores, above 10 after waiting 30s; log $rec/home/.newday-ci/$sha-standard-run.log)"
says "main-ci: FAILED $sha"
recorded FAILED
ok "$before"

# 6. A wrong setting stops it before the full run, with exit 2; a number with a leading zero is a number. A setting too
# long for bash's arithmetic (19 digits overflow it) is wrong too.
for setting in MAIN_CI_LOAD_WAIT=abc MAIN_CI_LOAD_WAIT=-5 MAIN_CI_LOAD_POLL=0 MAIN_CI_LOAD_POLL=00 MAIN_CI_MAX_LOAD=1.2.3 MAIN_CI_MAX_LOAD=ten MAIN_CI_MAX_LOAD=. \
  MAIN_CI_LOAD_WAIT=9999999999999999999 MAIN_CI_LOAD_WAIT=1000000 MAIN_CI_LOAD_POLL=1000000 MAIN_CI_MAX_LOAD=12345678901; do
  before=$failures
  main_ci "setting-$setting" "$setting"
  [ "$code" = 2 ] || fail "exit $code, not 2"
  expect_order
  says "main-ci: ${setting%%=*} must be"
  [ ! -e "$rec/home/.newday-ci/main-green.txt" ] || fail "recorded a run"
  ok "$before"
done
before=$failures
main_ci leading-zero MAIN_CI_LOAD_POLL=08 MAIN_CI_LOAD_WAIT=09 MAIN_CI_MAX_LOAD=7.5 FAKE_LOADS="8 7"
[ "$code" = 0 ] || fail "exit $code"
expect_order "local-ci $sha --no-status" "load 8" "sleep 8" "load 7" "$run_tests"
ok "$before"
before=$failures
main_ci longest-settings MAIN_CI_LOAD_POLL=999999 MAIN_CI_LOAD_WAIT=999999 MAIN_CI_MAX_LOAD=1234567.89 FAKE_LOADS=1
[ "$code" = 0 ] || fail "exit $code"
expect_order "local-ci $sha --no-status" "load 1" "$run_tests"
ok "$before"

# 8. In an Estonian or German locale macOS's sysctl writes "12,5": the load is read in the C locale, and compared there.
before=$failures
main_ci comma-locale LC_ALL= FAKE_COMMA=1 MAIN_CI_MAX_LOAD=10 MAIN_CI_LOAD_POLL=30 FAKE_LOADS="12.5 7.5"
[ "$code" = 0 ] || fail "exit $code"
expect_order "local-ci $sha --no-status" "load 12.5" "sleep 30" "load 7.5" "$run_tests"
says "main-ci: warning: machine load 12.5 (1-minute average) on $cores cores is above 10;"
says "main-ci: machine load 7.5 after 30s, at most 10; the timed runs start"
ok "$before"

# 9. A sleep that fails ends the wait, and the runs start; the result is recorded.
before=$failures
main_ci sleep-fails FAKE_SLEEP_FAILS=1 MAIN_CI_MAX_LOAD=10 MAIN_CI_LOAD_POLL=30 MAIN_CI_LOAD_WAIT=100 FAKE_LOADS=40
[ "$code" = 0 ] || fail "exit $code"
expect_order "local-ci $sha --no-status" "load 40" "sleep 30" "$run_tests"
says "main-ci: warning: the wait for a quiet machine stopped after 0s: sleep failed. The timed runs start, their limits unchanged"
says "started at load 40 on $cores cores, above 10, after a wait cut short at 0s; log"
recorded PASSED
ok "$before"

# 10. The duration recorded in main-green.txt leaves the wait out: five seconds of real waiting are not in it.
before=$failures
main_ci duration FAKE_SLEEP_REAL=1 MAIN_CI_MAX_LOAD=10 MAIN_CI_LOAD_POLL=1 MAIN_CI_LOAD_WAIT=5 FAKE_LOADS=40
[ "$code" = 0 ] || fail "exit $code"
expect_order "local-ci $sha --no-status" "load 40" "sleep 1" "load 40" "sleep 1" "load 40" "sleep 1" "load 40" "sleep 1" "load 40" "sleep 1" "load 40" "$run_tests"
recorded PASSED
took=$(awk '{ print $4 }' "$rec/home/.newday-ci/main-green.txt")
[ "${took:-5}" -lt 5 ] || fail "the recorded duration ${took}s holds the 5 s wait"
says "main-ci: PASSED $sha (${took}s, log"
ok "$before"

# 7. A system without a load average: the runs start at once; a load that can no longer be read ends the wait. Where
# /proc/loadavg exists main-ci.sh reads it after sysctl, so these are checked only where it does not (macOS).
if [ -r /proc/loadavg ]; then
  echo "skipped no-load-average, load-gone: this system has /proc/loadavg"
else
  before=$failures
  main_ci no-load-average FAKE_LOADS=none
  [ "$code" = 0 ] || fail "exit $code"
  expect_order "local-ci $sha --no-status" "load none" "$run_tests"
  says "main-ci: this system gives no load average; the timed runs start without waiting for a quiet machine"
  says "; no load average on this system; log"
  recorded PASSED
  ok "$before"
  before=$failures
  main_ci load-gone MAIN_CI_MAX_LOAD=10 MAIN_CI_LOAD_POLL=30 MAIN_CI_LOAD_WAIT=1800 FAKE_LOADS="40 none"
  [ "$code" = 0 ] || fail "exit $code"
  expect_order "local-ci $sha --no-status" "load 40" "sleep 30" "load none" "$run_tests"
  says "main-ci: the machine's load could not be read after 30s; the timed runs start"
  says "; started after waiting 30s, the load no longer read; log"
  ok "$before"
fi

if [ "$failures" -gt 0 ]; then
  echo "test-main-ci: $failures failed" >&2
  exit 1
fi
echo "test-main-ci: all passed"
