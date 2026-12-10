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
# Usage: tools/main-ci.sh [--no-status]
set -euo pipefail
unset NEWDAY_SKIP_POSTGRES_TESTS # a full run never skips PostgreSQL tests
case "${1:-}" in
  ""|--no-status) ;;
  *) echo "usage: main-ci.sh [--no-status]" >&2; exit 2 ;;
esac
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
standard_dir=$(mktemp -d "${TMPDIR:-/tmp}/main-ci-standard.XXXXXX")
trap 'rm -f "$script"; git -C "$here" worktree remove --force "$standard_dir" >/dev/null 2>&1 || true; rm -rf "$standard_dir"' EXIT
if git -C "$here" worktree add -q --detach "$standard_dir" "$sha" \
  && (cd "$standard_dir" && NEWDAY_PERFORMANCE=1 dotnet test tests/NewDay.DemoData.Tests --filter "Category=Performance" \
    --logger "console;verbosity=detailed" -- xUnit.ParallelizeTestCollections=false) > "$standard_log" 2>&1; then
  echo "main-ci: demo data standard run passed ($(grep -o 'DD60 standard run on local: [^,]*' "$standard_log" | head -1), log $standard_log)"
else
  echo "main-ci: demo data standard run FAILED (log $standard_log)" >&2
  result=FAILED
fi
took=$(($(date +%s) - start))
echo "$(date -u +%Y-%m-%dT%H:%M:%SZ) $result $sha $took $home_dir/$sha.log" >> "$home_dir/main-green.txt"
echo "main-ci: $result $sha (${took}s, log $home_dir/$sha.log)"
[ "$result" = PASSED ]
