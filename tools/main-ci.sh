#!/usr/bin/env bash
# The batch run (#422): full local CI (tools/local-ci.sh, every test, e2e included) on the current origin/main head.
# PRs merge on fast CI (`local-ci-fast`); this full run checks main at fixed times (#608: about every 6 hours while
# there are new merges). A red main is fixed
# before anything else merges (docs/process.md, "Fast CI on PRs, full CI on main").
#
# Prints `main-ci: PASSED <sha>` or `main-ci: FAILED <sha>` and appends one line to ~/.newday-ci/main-green.txt:
#   <UTC time> <PASSED|FAILED> <sha> <duration in seconds> <log>
# Records the `local-ci` commit status on that commit like any full run; pass --no-status to skip it.
#
# After the full run, the demo data standard runs (#406, spec demo-data.md DD60, DD99, DD114; about 25 minutes): the
# Performance tests of tests/NewDay.DemoData.Tests with NEWDAY_PERFORMANCE=1, one run at a time (each has its own
# 10-minute budget, measured alone; run side by side they share the machine), on a clean detached worktree of the same commit, log in
# ~/.newday-ci/<sha>-standard-run.log. It is not part of fast CI; a failure makes the batch run FAILED.
#
# Before the timed runs it reads the machine's load (#916, after #902: DD114 took 23 minutes under a load of 45 to 100
# on 10 cores and 6 minutes on a quiet machine). When the 1-minute load average is above MAIN_CI_MAX_LOAD (default:
# the number of cores) it warns and waits for the load to fall, reading it every MAIN_CI_LOAD_POLL seconds (default
# 30), up to MAIN_CI_LOAD_WAIT seconds (default 1800, half an hour). Then the runs start whatever the load: it never
# skips a run and never changes their 10-minute limits. The load goes in the standard run's log and summary, and each
# timed test prints the load during its own run. A system that gives no load average starts them at once. The duration
# in main-green.txt leaves the wait out.
#
# Usage: tools/main-ci.sh [--no-status]
set -euo pipefail
unset NEWDAY_SKIP_POSTGRES_TESTS # a full run never skips PostgreSQL tests
case "${1:-}" in
  ""|--no-status) ;;
  *) echo "usage: main-ci.sh [--no-status]" >&2; exit 2 ;;
esac
# The load the timed runs wait for, checked before the full run so that a wrong setting does not cost one.
cores=$(getconf _NPROCESSORS_ONLN 2>/dev/null || sysctl -n hw.ncpu 2>/dev/null || nproc 2>/dev/null || echo "${NUMBER_OF_PROCESSORS:-1}")
case "$cores" in ""|*[!0-9]*) cores=1 ;; esac
max_load=${MAIN_CI_MAX_LOAD:-$cores}
load_wait=${MAIN_CI_LOAD_WAIT:-1800}
load_poll=${MAIN_CI_LOAD_POLL:-30}
# At most 6 digits of seconds (11 days) and 10 characters of load, so that no setting overflows bash's arithmetic.
case "$max_load" in
  ""|.|*[!0-9.]*|*.*.*|???????????*) echo "main-ci: MAIN_CI_MAX_LOAD must be a number such as 10 or 7.5, at most 10 characters, not '$max_load'" >&2; exit 2 ;;
esac
case "$load_wait" in
  ""|*[!0-9]*|???????*) echo "main-ci: MAIN_CI_LOAD_WAIT must be a whole number of seconds, at most 999999, not '$load_wait'" >&2; exit 2 ;;
esac
case "$load_poll" in
  ""|*[!0-9]*|???????*) echo "main-ci: MAIN_CI_LOAD_POLL must be a whole number of seconds from 1 to 999999, not '$load_poll'" >&2; exit 2 ;;
esac
load_wait=$((10#$load_wait))
load_poll=$((10#$load_poll))
if [ "$load_poll" -eq 0 ]; then
  echo "main-ci: MAIN_CI_LOAD_POLL must be a whole number of seconds from 1 to 999999, not '${MAIN_CI_LOAD_POLL:-}'" >&2
  exit 2
fi
here=$(cd "$(dirname "$0")" && pwd)
home_dir="$HOME/.newday-ci"
mkdir -p "$home_dir"
git -C "$here" fetch -q origin main
sha=$(git -C "$here" rev-parse origin/main)
echo "main-ci: full local CI on origin/main $sha"
# main's own local-ci.sh, so the batch run checks main with main's rules, not with this checkout's.
script=$(mktemp "${TMPDIR:-/tmp}/main-ci-local-ci.XXXXXX")
trap 'rm -f "$script"' EXIT
git -C "$here" show "$sha:tools/local-ci.sh" > "$script"
start=$(date +%s)
result=PASSED
cd "$here" && bash "$script" "$sha" ${1:+"$1"} || result=FAILED
# The standard run's test process must find the same .NET as local-ci.sh does (a profile's DOTNET_ROOT_ARM64 may
# point at Homebrew's dotnet@8, and the test host then fails to start).
case "$(uname -s)" in
  MINGW*|MSYS*|CYGWIN*) ;;
  *)
    dotnet_root=$(dotnet --list-sdks | tail -1 | sed -nE 's/.*\[(.*)\/sdk\]$/\1/p')
    if [ -x "$dotnet_root/dotnet" ]; then
      unset DOTNET_ROOT_ARM64 DOTNET_ROOT_X64
      export DOTNET_ROOT="$dotnet_root"
    fi
    ;;
esac

# The demo data standard run (DD40-DD60), after the full run so that only one heavy run uses the machine at a time.
standard_log="$home_dir/$sha-standard-run.log"
: > "$standard_log"
say() { echo "main-ci: $*"; echo "main-ci: $*" >> "$standard_log" || true; }
warn() { echo "main-ci: warning: $*" >&2; echo "main-ci: warning: $*" >> "$standard_log" || true; }

# The 1-minute load average now (sysctl on macOS, /proc/loadavg on Linux); nothing where the system gives none or it
# cannot be read. In the C locale: in an Estonian or German one, macOS's sysctl writes a decimal comma.
load_now() {
  local out
  if out=$(LC_ALL=C sysctl -n vm.loadavg 2>/dev/null); then
    out=$(echo "$out" | tr -d '{}' | LC_ALL=C awk '{ print $1 }') || out=""
  elif [ -r /proc/loadavg ]; then
    out=$(LC_ALL=C awk '{ print $1 }' /proc/loadavg 2>/dev/null) || out=""
  else
    out=""
  fi
  case "$out" in
    ""|.|*[!0-9.]*) ;;
    *) echo "$out" ;;
  esac
}
above() { LC_ALL=C awk -v load="$1" -v most="$max_load" 'BEGIN { exit !(load + 0 > most + 0) }'; }

# Waits up to load_wait seconds for the load to be at most max_load; never fails, never skips. Sets load_note.
wait_for_quiet() {
  local load waited=0 step
  load=$(load_now)
  if [ -z "$load" ]; then
    say "this system gives no load average; the timed runs start without waiting for a quiet machine"
    load_note="no load average on this system"
    return 0
  fi
  if ! above "$load"; then
    say "machine load $load (1-minute average) on $cores cores, at most $max_load; the timed runs start"
    load_note="started at load $load on $cores cores"
    return 0
  fi
  warn "machine load $load (1-minute average) on $cores cores is above $max_load; the timed runs (10 minutes each) can fail on a loaded machine (#902). Waiting up to ${load_wait}s for it to fall, reading it every ${load_poll}s"
  while [ "$waited" -lt "$load_wait" ]; do
    step=$load_poll
    if [ "$step" -gt $((load_wait - waited)) ]; then
      step=$((load_wait - waited))
    fi
    if ! sleep "$step"; then
      warn "the wait for a quiet machine stopped after ${waited}s: sleep failed. The timed runs start, their limits unchanged"
      load_note="started at load $load on $cores cores, above $max_load, after a wait cut short at ${waited}s"
      return 0
    fi
    waited=$((waited + step))
    load=$(load_now)
    if [ -z "$load" ]; then
      say "the machine's load could not be read after ${waited}s; the timed runs start"
      load_note="started after waiting ${waited}s, the load no longer read"
      return 0
    fi
    if ! above "$load"; then
      say "machine load $load after ${waited}s, at most $max_load; the timed runs start"
      load_note="started at load $load on $cores cores after waiting ${waited}s"
      return 0
    fi
  done
  warn "machine load still $load after ${waited}s, above $max_load; the timed runs start anyway, their limits unchanged. If one fails, compare the load each test printed in $standard_log"
  load_note="started at load $load on $cores cores, above $max_load after waiting ${waited}s"
}
load_note=""
waiting_since=$(date +%s)
wait_for_quiet
load_waited=$(($(date +%s) - waiting_since))

standard_dir=$(mktemp -d "${TMPDIR:-/tmp}/main-ci-standard.XXXXXX")
trap 'rm -f "$script"; git -C "$here" worktree remove --force "$standard_dir" >/dev/null 2>&1 || true; rm -rf "$standard_dir"' EXIT
if git -C "$here" worktree add -q --detach "$standard_dir" "$sha" \
  && (cd "$standard_dir" && NEWDAY_PERFORMANCE=1 dotnet test tests/NewDay.DemoData.Tests --filter "Category=Performance" \
    --logger "console;verbosity=detailed" -- xUnit.ParallelizeTestCollections=false) >> "$standard_log" 2>&1; then
  times=$(grep -oE 'DD[0-9]+ standard [a-z ]*run on local: [^,]*' "$standard_log" | awk '!seen[$0]++ { printf "%s%s", (n++ ? "; " : ""), $0 }' || true)
  echo "main-ci: demo data standard run passed (${times:-no times printed}; $load_note; log $standard_log)"
else
  echo "main-ci: demo data standard run FAILED ($load_note; log $standard_log)" >&2
  result=FAILED
fi
# The duration leaves out the wait for a quiet machine, so it stays the time the runs took.
took=$(($(date +%s) - start - load_waited))
echo "$(date -u +%Y-%m-%dT%H:%M:%SZ) $result $sha $took $home_dir/$sha.log" >> "$home_dir/main-green.txt"
echo "main-ci: $result $sha (${took}s, log $home_dir/$sha.log)"
[ "$result" = PASSED ]
