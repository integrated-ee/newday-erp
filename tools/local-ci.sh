#!/usr/bin/env bash
# Local CI: the checks of .github/workflows/ci.yml, run on this machine instead of GitHub Actions
# (Villem, 2 Dec 2026: no Actions during development for now). The merge gate requires its result.
#
# Runs on a clean, detached worktree of one commit (never on a working copy): every project in a solution; Release
# build with warnings as errors; every test; no high or critical vulnerable package; web build, unit tests and mock
# e2e; the real-stack acceptance test. On success it records a commit status `local-ci` = success on that commit in
# GitHub (statuses are free and need no Actions); on failure a `failure` status. The log stays in
# ~/.newday-ci/<sha>.log: every stage with its start time and duration, and a timing summary at the end (#422).
#
# What runs side by side (#422; the checks are the same as before, only their order changed):
#   - npm ci and the Playwright browser install run while .NET builds;
#   - after the build: the tests of NewDay.slnx (dotnet test runs its test assemblies in parallel already), beside
#     them the spike solutions' tests and the vulnerable-package scan (mostly network);
#   - after the .NET tests: the web build and unit tests, then the mock e2e and the real-stack acceptance test side by
#     side, each on its own ports. The acceptance test runs the E2E host from the Release build (no Debug build).
# The web tests wait for the .NET tests on purpose: the .NET tests use every core, and a vitest test that waits for
# the page failed beside them (#422), as .NET tests time out under CPU load (#394).
#
# Usage: tools/local-ci.sh [--fast] <commit-ish> [--no-status]
# Needs: .NET 10 SDK, Node 22, Docker running.
#
# --fast (#422; the PR gate, target about 5 minutes) checks only what the commit's change can break, against its merge
# base with origin/main (for a commit already on main: against its first parent). It posts the status
# `local-ci-fast`; the full run posts `local-ci` and runs on main at fixed times (tools/main-ci.sh, #608). It runs:
#   - every project in a solution, and the Release build of NewDay.slnx with warnings as errors;
#   - the test projects the change touches (#608): a changed test project; tests/NewDay.X.Tests and
#     tests/NewDay.X.*.Tests for a changed src/ or tools/ project NewDay.X; Kernel.Tests and Kernel.Postgres.Tests for
#     a kernel project; Host.Tests for Server, Host, ServiceDefaults, AppHost, E2EHost. Dependent projects are left to
#     the scheduled full run (NEWDAY_CI_FAST_DEPENDENTS=1 selects them as before). NewDay.Architecture.Tests always;
#     NewDay.Contracts.Tests whole when contracts/, src/NewDay.Contracts*, docs/system/reference/ or its own tests
#     changed, else for any changed src/*.cs its drift and schema classes and the changed modules' contract classes;
#     Kernel.Postgres.Tests whenever the PostgreSQL tests run (below);
#     the demo tool's API-target classes of NewDay.DemoData.Tests (fast_demo_api_filter) when contracts/,
#     src/NewDay.Contracts* or docs/system/reference/ changed (#635): tools/NewDay.DemoData reads the API over HTTP, so
#     no project reference ties it to a changed response shape. They run in their own stage with PostgreSQL, also when
#     the other PostgreSQL tests are skipped (and with NEWDAY_CI_POSTGRES=skip), so a change to contracts/ or the
#     reference alone needs Docker; not when the whole project already runs with PostgreSQL. A response shape changed
#     in a module without regenerating contracts/ is not caught here (the contract drift check fails it instead);
#     every test project when a build-wide file changed (Directory.*.props, global.json, NewDay.slnx, ...);
#   - the PostgreSQL (Testcontainers) tests when the change touches the core or what PostgreSQL stores: a file in
#     src/NewDay.Kernel*, src/NewDay.Host, src/NewDay.Server or src/NewDay.ServiceDefaults; PostgreSQL code (a src/ file named *Postgres* or using
#     Npgsql, NewDay.Kernel.Postgres.Tests outside Unit/); a file that registers a read model or projection
#     (`.ReadModel<`, `.SyncProjection*<`, `.RecordProjection<`, `.Projection<`); or a build-wide file. They are skipped for module-only logic changes and for
#     changes outside .NET (web, docs, tools); the log and the commit status say which and why. Skipped means:
#     NewDay.Kernel.Postgres.Tests runs only its Unit/ classes, and PostgresFixture reports its tests as skipped
#     (NEWDAY_SKIP_POSTGRES_TESTS=1). A test whose class fixture needs PostgreSQL cannot skip itself (xUnit v3 reports
#     any exception from a class fixture as a failure), nor can a CsCheck Sample/SampleAsync property whose samples
#     reach PostgreSQL (its "Set seed" failure wraps the skip; any other CsCheck form stays a real failure);
#     postgres_skips_only accepts exactly those failures. Test classes that catch the skip exception and assert on
#     its message are left out by name (postgres_catching_classes);
#   - when the PostgreSQL tests are skipped but the change touches the tests of a project that needs PostgreSQL (#965):
#     those tests with PostgreSQL, in their own stage. The changed test classes when only files with test classes
#     changed that no other file of the project names; else (a helper, a base class, test data, the project file) the whole
#     project, which then leaves the ordinary stage, and so does a project that links in a changed file of another one
#     (Compile Include). NEWDAY_CI_POSTGRES=skip skips these too;
#   - whenever a stage needs PostgreSQL, `docker info` before the build, so a missing Docker says so at once;
#   - a spike solution's build and tests only when that spike changed;
#   - the vulnerable-package scan only when package versions can have changed (Directory.Packages.props, a .csproj);
#   - the web build and unit tests (vitest) only when web/ or contracts/ changed; never the e2e tests;
#   - the system documentation check (tools/system-docs.py, #446): pages for touched components, generated reference;
#   - the third-party notices check (tools/third-party-notices.py, #658), after the build, in fast and full runs.
# The commit status when GitHub's hourly API limit is used up (#966): the run waits for the reset at its end, 30 minutes at
# most. A result that still cannot be posted is kept in ~/.newday-ci/unposted and posted by the next run or merge gate.
# Overrides, for measuring and debugging only (refused when a status is recorded): NEWDAY_CI_BASE=<commit> diffs
# against that commit; NEWDAY_CI_POSTGRES=run or skip decides the PostgreSQL tests (not the demo API stage, #635).
# Concurrent runs: NEWDAY_CI_SLOTS runs at a time (locks ~/.newday-ci/lock, lock-1, ...). The default is 2 when the
# machine has at least 32 GB of memory and Docker at least 12 GB, else 1: the PostgreSQL test containers of two runs
# need the memory, and too little made tests flaky (#394, #395). Slot n uses the e2e ports 5199/5181/5174 + 10*n,
# so a local `aspire run` on 5173/5180 can keep running. A lock whose run died (its process is gone), or that has had
# no owner for 10 minutes, is taken over.
# Test projects: a run tests NEWDAY_CI_TEST_PROJECTS projects at a time (1 to 1024). The default is one per 8 GB of the
# run's share of the memory (the machine's, divided by the slots; rounded), at most one per core and at least 2: with
# one per core a 32 GB machine ran out of memory, and PostgreSQL and its containers timed out (#802).
set -euo pipefail
# A script that does not parse would stop part-way and could look like a pass (#455): refuse to run it.
bash -n "$0" || { echo "local-ci.sh: syntax error in $0; nothing was run" >&2; exit 2; }
# The blob id of this script, in every status it posts: the merge gate accepts a success only from origin/main's
# current local-ci.sh, never from a stale or modified copy (#459).
script_id=$(git hash-object "$0" | cut -c1-12)
# Only test_fast sets this, for its own test run; one left in the shell would skip PostgreSQL tests in a full run.
unset NEWDAY_SKIP_POSTGRES_TESTS
usage="usage: local-ci.sh [--fast] <commit-ish> [--no-status]"
target=""
record_status=1
fast=0
for arg in "$@"; do
  case "$arg" in
    --no-status) record_status=0 ;;
    --fast) fast=1 ;;
    -*) echo "$usage" >&2; exit 2 ;;
    *) [ -z "$target" ] || { echo "$usage" >&2; exit 2; }; target=$arg ;;
  esac
done
[ -n "$target" ] || { echo "$usage" >&2; exit 2; }
if [ "$record_status" -eq 1 ] && { [ -n "${NEWDAY_CI_BASE:-}" ] || [ -n "${NEWDAY_CI_POSTGRES:-}" ]; }; then
  echo "local-ci: NEWDAY_CI_BASE and NEWDAY_CI_POSTGRES are for measuring; use them with --no-status" >&2
  exit 2
fi
if [ "$fast" -eq 1 ]; then context=local-ci-fast; mode=" fast"; else context=local-ci; mode=""; fi
repo="integrated-ee/newday-erp"
root=$(git rev-parse --show-toplevel)
home_dir="$HOME/.newday-ci"
mkdir -p "$home_dir"

# Test executables find .NET through DOTNET_ROOT_<ARCH>, then DOTNET_ROOT. A shell profile that points them at
# another install (on the Mac, DOTNET_ROOT_ARM64 at Homebrew's dotnet@8) makes every test process fail to start,
# and xUnit only reports "No test is available". Use the .NET that builds: the root of the SDK on PATH.
case "$(uname -s)" in
  MINGW*|MSYS*|CYGWIN*) ;;
  *)
    dotnet_root=$(dotnet --list-sdks | tail -1 | sed -nE 's/.*\[(.*)\/sdk\]$/\1/p')
    [ -x "$dotnet_root/dotnet" ] || { echo "local-ci: cannot find the .NET root from 'dotnet --list-sdks'" >&2; exit 1; }
    unset DOTNET_ROOT_ARM64 DOTNET_ROOT_X64
    export DOTNET_ROOT="$dotnet_root"
    ;;
esac

git -C "$root" fetch -q origin
sha=$(git -C "$root" rev-parse --verify "$target^{commit}" 2>/dev/null || { git -C "$root" fetch -q origin "$target" && git -C "$root" rev-parse FETCH_HEAD; })
if [ "$fast" -eq 1 ]; then log="$home_dir/$sha.fast.log"; else log="$home_dir/$sha.log"; fi

# How many runs at a time: from the memory of the machine and of Docker (bytes; 0 when unknown).
gib=$((1024 * 1024 * 1024))
machine_memory() {
  case "$(uname -s)" in
    Darwin) sysctl -n hw.memsize 2>/dev/null || echo 0 ;;
    *) awk '/^MemTotal:/ {printf "%.0f\n", $2 * 1024}' /proc/meminfo 2>/dev/null || echo 0 ;;
  esac
}
docker_memory() { docker info --format '{{.MemTotal}}' 2>/dev/null || echo 0; }
if [ -n "${NEWDAY_CI_SLOTS:-}" ]; then
  slots="$NEWDAY_CI_SLOTS"
else
  slots=1
  mem=$(machine_memory)
  dmem=$(docker_memory)
  if [ "${mem:-0}" -ge $((32 * gib)) ] && [ "${dmem:-0}" -ge $((12 * gib)) ]; then slots=2; fi
fi
case "$slots" in ''|*[!0-9]*|0) echo "local-ci: NEWDAY_CI_SLOTS must be a positive number" >&2; exit 1 ;; esac
# How many test projects at a time (dotnet test -m:N; by default MSBuild takes one per core).
cores=$(getconf _NPROCESSORS_ONLN 2>/dev/null || nproc 2>/dev/null || echo 2)
if [ -n "${NEWDAY_CI_TEST_PROJECTS:-}" ]; then
  test_projects="$NEWDAY_CI_TEST_PROJECTS"
else
  mem=$(machine_memory)
  test_projects=$(((${mem:-0} / slots + 4 * gib) / (8 * gib)))
  if [ "$test_projects" -gt "$cores" ]; then test_projects=$cores; fi
  if [ "$test_projects" -lt 2 ]; then test_projects=2; fi
fi
# MSBuild refuses anything else, but only after the build.
case "$test_projects" in
  ''|*[!0-9]*|0*|?????*) valid=0 ;;
  *) valid=1; [ "$test_projects" -le 1024 ] || valid=0 ;;
esac
if [ "$valid" -eq 0 ]; then echo "local-ci: NEWDAY_CI_TEST_PROJECTS must be a number from 1 to 1024" >&2; exit 1; fi
lock_dir() { if [ "$1" -eq 0 ]; then echo "$home_dir/lock"; else echo "$home_dir/lock-$1"; fi; }

# Take a free slot (mkdir is atomic); give up after 3 hours. A lock whose owner process is gone is stale (a run killed
# so hard that its EXIT trap did not run) and is taken over. A run of the same commit already in progress is waited
# for, as both would write the same log.
# take_over_stale <lock dir>: removes the lock when its owner process is gone, or when it has had no owner for 10
# minutes. Atomic: the lock is renamed first, and deleted only if the renamed one is still the stale one.
take_over_stale() {
  local d=$1 owner pid moved
  [ -d "$d" ] || return 0
  owner=$(cat "$d/owner" 2>/dev/null || true)
  pid=${owner%% *}
  if [ -n "$pid" ]; then
    kill -0 "$pid" 2>/dev/null && return 0
  else
    [ -n "$(find "$d" -maxdepth 0 -mmin +10 2>/dev/null)" ] || return 0
  fi
  moved="$d.stale.$$"
  mv "$d" "$moved" 2>/dev/null || return 0
  if [ "$(cat "$moved/owner" 2>/dev/null || true)" = "$owner" ]; then
    echo "local-ci: took over the stale lock $d (${owner:-no owner})"
    rm -rf "$moved"
  else
    mv "$moved" "$d" 2>/dev/null || true # it was taken in between: give it back
  fi
}
# Take a free slot (mkdir is atomic); give up after 3 hours. A run of the same commit and mode whose process is alive is
# waited for, as both would write the same log.
slot=""
for _ in $(seq 1 1080); do
  for d in "$home_dir"/lock "$home_dir"/lock-*; do
    case "$d" in *.stale.*) continue ;; esac
    take_over_stale "$d"
  done
  if ! grep -qsx "[0-9]* $sha$mode" "$home_dir"/lock/owner "$home_dir"/lock-*/owner; then
    i=0
    while [ "$i" -lt "$slots" ]; do
      if mkdir "$(lock_dir "$i")" 2>/dev/null; then slot=$i; break; fi
      i=$((i + 1))
    done
    [ -z "$slot" ] || break
  fi
  sleep 10
done
[ -n "$slot" ] || { echo "Could not take a lock in $home_dir" >&2; exit 1; }
lock=$(lock_dir "$slot")
echo "$$ $sha$mode" > "$lock/owner"
work="$home_dir/wt-s$slot-${sha:0:12}"
runs="$home_dir/run-s$slot"
times="$runs/times"
started=$(date +%s)
postgres_note=""

# gh_wait <minutes> <gh argument>...: runs gh and prints what it answered. When GitHub refuses because its hourly limit is
# used up (#966), it says so in one line, waits until the limit is reset and asks again; exit 75 when that would take more
# than <minutes> in all. $gh_errors holds gh's own message. wait_for_limit <minutes> is that wait alone. The reset time is
# the one `gh api rate_limit` names (the call is free); when no budget is empty there (GitHub also limits bursts), the
# wait is 1 minute, then 2, 4 and so on. The three scripts that use these functions run as single files, so each has its
# own copy; tools/test-rate-limit.sh compares them.
wait_for_limit() {
  local now reset left until
  now=$(date +%s)
  reset=$(gh api rate_limit --jq '[.resources.core, .resources.graphql] | map(select(.remaining == 0) | .reset) | max // 0' 2>/dev/null) || reset=0
  case "$reset" in ''|*[!0-9]*) reset=0 ;; esac
  if [ "$reset" -gt "$now" ]; then
    left=$((reset - now + 5))
  else
    left=${limit_pause:-60}
    limit_pause=$((left * 2))
  fi
  until=$(date -r "$((now + left))" +%H:%M 2>/dev/null || date -d "@$((now + left))" +%H:%M)
  if [ $((${limit_waited:-0} + left)) -gt $(($1 * 60)) ]; then
    echo "GitHub's API limit is used up; the next try would be at $until, too long to wait here" >&2
    return 75
  fi
  echo "GitHub's API limit is used up; waiting until $until" >&2
  sleep "$left"
  limit_waited=$((${limit_waited:-0} + left))
}
gh_wait() {
  local minutes=$1 out errors rc limit_waited=0 limit_pause=60
  shift
  errors=$(mktemp "${TMPDIR:-/tmp}/gh-wait.XXXXXX")
  while :; do
    rc=0
    out=$(gh "$@" 2>"$errors") || rc=$?
    if [ "$rc" -eq 0 ] || ! grep -qi 'rate limit' "$errors"; then break; fi
    wait_for_limit "$minutes" || { rc=75; : > "$errors"; break; }
  done
  gh_errors=$(cat "$errors")
  rm -f "$errors"
  [ -z "$gh_errors" ] || printf '%s\n' "$gh_errors" >&2
  [ "$rc" -eq 0 ] || return "$rc"
  [ -z "$out" ] || printf '%s\n' "$out"
}
# posted_statuses <minutes> <commit>: local CI's statuses on GitHub, a line each: context, state, description (tabs between).
posted_statuses() {
  gh_wait "$1" api "repos/$repo/commits/$2/status" \
    --jq '.statuses[] | select(.context == "local-ci-fast" or .context == "local-ci") | [.context, .state, .description // ""] | @tsv'
}
# may_post_kept <those lines> <context> <kept description>: whether a success kept on this machine may be posted now: only
# where GitHub has no result of that context, or a success of another local-ci.sh (the "[ci <id>]" tag); never over a failure.
may_post_kept() {
  local tag=${3%%]*}
  awk -F '\t' -v context="$2" -v tag="$tag]" '$1 == context && $2 != "pending" && !($2 == "success" && index($3, tag) != 1) { no = 1 }
    END { exit no }' <<< "$1"
}
# status <pending|success|failure> <text>: the commit status. A result is kept in a file until GitHub has it.
status() {
  [ "$record_status" -eq 1 ] || return 0
  local description unposted="$home_dir/unposted/$sha.$context"
  description=$(printf '[ci %s] %s' "$script_id" "$2" | cut -c1-140)
  if [ "$1" = pending ]; then
    post_status 0 "$sha" "$context" pending "$description" || echo "warning: could not record the commit status pending" >&2
    return 0
  fi
  mkdir -p "$home_dir/unposted"
  printf '%s\n%s\n' "$1" "$description" > "$unposted"
  if post_status 30 "$sha" "$context" "$1" "$description"; then
    rm -f "$unposted"
  else
    echo "warning: the result ($1) could not be posted to GitHub; the next local CI run or merge gate posts it, without running the tests again ($unposted)" >&2
  fi
}
post_status() { # <minutes to wait at most> <commit> <context> <state> <description>
  gh_wait "$1" api -X POST "repos/$repo/statuses/$2" -f context="$3" -f state="$4" -f description="$5" >/dev/null
}
# Posts the results earlier runs could not post. It does not wait: at the API limit it stops, and after any other failure
# it goes on with the next. A success is posted only where may_post_kept allows it, and dropped where GitHub has a result; a
# result that could not be posted for a week is dropped too.
post_unposted() {
  local f name lines rc
  [ "$record_status" -eq 1 ] && [ -d "$home_dir/unposted" ] || return 0
  find "$home_dir/unposted" -type f -mtime +7 -delete
  for f in "$home_dir"/unposted/*; do
    [ -f "$f" ] || continue
    name=$(basename "$f")
    rc=0
    if [ "$(sed -n 1p "$f")" = success ]; then
      lines=$(posted_statuses 0 "${name%%.*}") || rc=$?
      if [ "$rc" -eq 0 ] && ! may_post_kept "$lines" "${name#*.}" "$(sed -n 2p "$f")"; then rm -f "$f"; continue; fi
    fi
    [ "$rc" -ne 0 ] || post_status 0 "${name%%.*}" "${name#*.}" "$(sed -n 1p "$f")" "$(sed -n 2p "$f")" || rc=$?
    [ "$rc" -ne 75 ] || return 0
    [ "$rc" -eq 0 ] || continue
    rm -f "$f"
    echo "local-ci: posted the result of an earlier run on $name"
  done
}
fmt() { if [ "$1" -ge 60 ]; then echo "$(($1 / 60))m$(($1 % 60))s"; else echo "$1s"; fi; }
# Kills a process and its children (best effort: Git Bash has no pgrep, so there only the process itself goes).
kill_tree() {
  local child
  if command -v pgrep >/dev/null 2>&1; then
    for child in $(pgrep -P "$1" 2>/dev/null || true); do kill_tree "$child"; done
  fi
  kill "$1" 2>/dev/null || true
}
# One line: the total and every stage in the order it finished.
summary() {
  local total=$(($(date +%s) - started)) stages=""
  if [ -f "$times" ]; then
    stages=$(awk -F '\t' '{ d = $2; s = (d >= 60 ? int(d / 60) "m" d % 60 "s" : d "s");
      printf "%s%s %s%s", sep, $1, s, ($3 == "0" ? "" : " FAILED"); sep = ", " }' "$times")
  fi
  echo "local-ci$mode: timing $(fmt "$total") in all (slot $slot of $slots): $stages"
  [ -z "$postgres_note" ] || echo "local-ci$mode: $postgres_note"
}
cleanup() {
  code=$?
  # Fail closed (#455): success only when the run reached its end, whatever status the shell exited with.
  if [ "$code" -eq 0 ] && [ "$completed" -ne 1 ]; then
    echo "local-ci$mode: the run stopped before its end; treated as a failure" >&2
    code=1
  fi
  for p in $(jobs -p); do kill_tree "$p"; done
  wait 2>/dev/null || true
  # After a failure, the output of the background stages that were not joined yet, so the log shows what they did.
  for f in "$runs"/*.pid; do
    [ -f "$f" ] || continue
    id=$(basename "$f" .pid)
    [ -f "$runs/$id.joined" ] || { echo "== (stopped early) $id"; cat "$runs/$id.log"; } >> "$log" 2>/dev/null || true
  done
  git -C "$root" worktree remove --force "$work" >/dev/null 2>&1 || rm -rf "$work"
  rm -rf "$lock"
  timing=$(summary)
  echo "$timing" >> "$log"
  echo "$timing"
  if [ "$code" -eq 0 ]; then
    status success "Local CI$mode passed on $(hostname) in $(fmt $(($(date +%s) - started)))${postgres_note:+; $postgres_note}"
    echo "local-ci$mode: PASSED $sha (log $log)"
  else
    status failure "Local CI$mode failed on $(hostname); see ~/.newday-ci/$(basename "$log")${postgres_note:+; $postgres_note}"
    echo "local-ci$mode: FAILED $sha (exit $code, log $log)" >&2
  fi
  exit "$code"
}
completed=0
trap cleanup EXIT

rm -rf "$work" "$runs"
mkdir -p "$runs"
git -C "$root" worktree add -q --detach "$work" "$sha"
cd "$work"
export CI=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
# The e2e ports of this slot (web/playwright.config.ts, web/playwright.real.config.ts).
export E2E_PORT=$((5199 + 10 * slot)) E2E_SERVER_PORT=$((5181 + 10 * slot)) E2E_WEB_PORT=$((5174 + 10 * slot))
# The acceptance test runs the E2E host from the Release build below instead of building it again in Debug.
export E2E_HOST_RUN_ARGS="-c Release --no-build"
post_unposted
status pending "Local CI$mode running on $(hostname)"
echo "local-ci$mode: $sha in $work (slot $slot of $slots, $test_projects test projects at a time), log $log"

# run_stage <name> <command...>: one stage, with its start time and duration in the log and in $times. The command
# runs as an asynchronous job so that `set -e` holds inside it (bash ignores -e in a function called in a condition).
run_stage() {
  local name=$1 start rc=0 pid took
  shift
  start=$(date +%s)
  echo "== [$(date +%H:%M:%S)] $name"
  "$@" &
  pid=$!
  wait "$pid" || rc=$?
  took=$(($(date +%s) - start))
  echo "-- [$(date +%H:%M:%S)] $name: $([ "$rc" -eq 0 ] && echo passed || echo "FAILED (exit $rc)") in $(fmt "$took")"
  printf '%s\t%s\t%s\n' "$name" "$took" "$rc" >> "$times"
  return "$rc"
}
# start_stage <id> <name> <command...>: a stage in the background, with its output in its own file.
# join_stage <id>: waits for it, copies its output into the log, and fails when it failed.
start_stage() {
  local id=$1
  shift
  run_stage "$@" > "$runs/$id.log" 2>&1 &
  echo $! > "$runs/$id.pid"
}
join_stage() {
  local rc=0
  wait "$(cat "$runs/$1.pid")" || rc=$?
  cat "$runs/$1.log"
  touch "$runs/$1.joined"
  return "$rc"
}

solutions=$(git ls-files '*.slnx' '*.sln')
main_solution=$(echo "$solutions" | grep -x 'NewDay.slnx' || true)
other_solutions=$(echo "$solutions" | grep -vx 'NewDay.slnx' || true)
has_web=0
[ -f web/package.json ] && has_web=1

check_solutions() {
  local projects listed missing s d
  projects=$(git ls-files '*.csproj' | sort)
  if [ -n "$projects" ]; then
    [ -n "$solutions" ] || { echo "Projects exist but no solution file"; return 1; }
    listed=$(for s in $solutions; do d=$(dirname "$s"); dotnet sln "$s" list | tail -n +3 | sed 's#\\#/#g' | sed "s#^#$d/#; s#^\./##"; done | sort -u)
    missing=$(comm -23 <(echo "$projects") <(echo "$listed"))
    [ -z "$missing" ] || { echo "Projects not in any solution: $missing"; return 1; }
  fi
}
build_all() {
  local s
  for s in $solutions; do dotnet build "$s" -c Release -warnaserror; done
}
test_solution() { # <solution> <results folder>
  dotnet test "$1" -c Release --no-build "-m:$test_projects" --logger trx --results-directory "TestResults/$2"
}
test_other_solutions() {
  local s n=0
  for s in $other_solutions; do
    n=$((n + 1))
    test_solution "$s" "other-$n"
  done
}
vulnerable() {
  local s out
  for s in $solutions; do
    out=$(dotnet list "$s" package --vulnerable --include-transitive)
    echo "$out"
    if grep -qE '(High|Critical)' <<< "$out"; then echo "High or critical vulnerability in $s"; return 1; fi
  done
}
web_deps() { cd web && npm ci && npx playwright install chromium; }
# The build's last step writes the licence texts the web image serves (#658); a build without them fails here.
web_build_and_unit() {
  cd web && npm run build || return 1
  [ -s dist/third-party-licenses.txt ] || { echo "npm run build wrote no dist/third-party-licenses.txt"; return 1; }
  npm test
}
web_mock_e2e() { cd web && npm run test:e2e; }
web_real_e2e() { cd web && npm run test:e2e:real; }

# --fast: what the change touches. Writes $runs/fast-tests (test project paths) and sets the fast_* flags and
# postgres_note. File lists go through NUL-separated git output.
fast_select() {
  local base changed projects edges seeds all_tests affected hit reason=""
  base=${NEWDAY_CI_BASE:-$(git merge-base "$sha" origin/main)}
  [ "$base" != "$sha" ] || base=$(git rev-parse "$sha^")
  echo "Changes against $(git rev-parse --short "$base"):"
  changed=$(git -c core.quotePath=false diff --name-only "$base" "$sha")
  # A list goes to grep -q as a here-string, never through a pipe: with more than about 64 KB the writer fails when grep
  # stops at its first match, and pipefail would turn the match into "no match" (review of #970).
  echo "$changed" | sed 's/^/  /'
  projects=$(dotnet sln NewDay.slnx list | tail -n +3 | sed 's#\\#/#g')
  all_tests=$(echo "$projects" | grep '^tests/' || true)
  # Edges "project dependency" by project file path, from the ProjectReference items.
  edges=$(echo "$projects" | while IFS= read -r p; do
    [ -n "$p" ] || continue
    sed -n 's#.*ProjectReference Include="\([^"]*\)".*#\1#p' "$p" | sed 's#\\#/#g' | while IFS= read -r ref; do
      echo "$p $(dirname "$p")/$ref"
    done
  done | awk '{ n = split($2, parts, "/"); out = ""; k = 0
      for (i = 1; i <= n; i++) { if (parts[i] == "..") { k--; } else if (parts[i] != ".") { stack[++k] = parts[i]; } }
      for (i = 1; i <= k; i++) out = out (i > 1 ? "/" : "") stack[i]; print $1, out }')
  # The projects the changed files are in (the project whose folder holds the file).
  seeds=$(echo "$changed" | PROJECTS="$projects" awk 'BEGIN { n = split(ENVIRON["PROJECTS"], p, "\n"); for (i = 1; i <= n; i++) { d = p[i]; sub(/\/[^\/]*$/, "/", d); dir[i] = d } }
    { for (i = 1; i <= n; i++) if (index($0, dir[i]) == 1) print p[i] }' | sort -u)
  fast_all=0; fast_postgres=0; fast_vulnerable=0; fast_web=0
  # Why the PostgreSQL tests run: the first rule that matches.
  hit=$(echo "$changed" | grep -E '^(Directory\.[A-Za-z]+\.(props|targets)|global\.json|NewDay\.slnx|nuget\.config|\.editorconfig|(src|tests)/Directory\.[A-Za-z]+\.(props|targets))$' | head -1 || true)
  if [ -n "$hit" ]; then fast_all=1; reason="build-wide file $hit"; fi
  if [ -z "$reason" ]; then
    hit=$(echo "$changed" | grep -E '^src/NewDay\.(Kernel[^/]*|Host|Server|ServiceDefaults)/' | head -1 || true)
    [ -z "$hit" ] || reason="core change $hit"
  fi
  if [ -z "$reason" ]; then
    hit=$(echo "$changed" | grep -E '^src/.*Postgres[^/]*$|^tests/NewDay\.Kernel\.Postgres\.Tests/' | grep -v '^tests/NewDay\.Kernel\.Postgres\.Tests/Unit/' | head -1 || true)
    [ -z "$hit" ] || reason="PostgreSQL code $hit"
  fi
  if [ -z "$reason" ]; then
    hit=$(changed_files_containing 'src/*.cs' 'Npgsql')
    [ -z "$hit" ] || reason="PostgreSQL code $hit (Npgsql)"
  fi
  if [ -z "$reason" ]; then
    hit=$(changed_files_containing '*.cs' '\.(ReadModel|SyncProjection[A-Za-z]*|RecordProjection|Projection)[[:space:]]*[<(]')
    [ -z "$hit" ] || reason="read model or projection registration in $hit"
  fi
  [ -z "$reason" ] || fast_postgres=1
  case "${NEWDAY_CI_POSTGRES:-}" in
    run) fast_postgres=1; reason="NEWDAY_CI_POSTGRES=run" ;;
    skip) fast_postgres=0; reason="" ;;
  esac
  if [ "$fast_postgres" -eq 1 ]; then
    postgres_note="PostgreSQL tests ran ($reason)"
  elif [ "${NEWDAY_CI_POSTGRES:-}" = skip ]; then
    postgres_note="PostgreSQL tests skipped (NEWDAY_CI_POSTGRES=skip)"
  elif grep -qE '^(src|tests)/' <<< "$changed"; then
    postgres_note="PostgreSQL tests skipped (module-only change)"
  else
    postgres_note="PostgreSQL tests skipped (no .NET change)"
  fi
  if grep -qE '(^|/)Directory\.Packages\.props$|\.csproj$' <<< "$changed"; then fast_vulnerable=1; fi
  if grep -qE '^web/|^contracts/' <<< "$changed"; then fast_web=1; fi
  # Every project that depends on a seed, at any depth.
  affected=$(printf '%s\n' "$edges" | SEEDS="$seeds" awk 'BEGIN { n = split(ENVIRON["SEEDS"], s, "\n"); for (i = 1; i <= n; i++) if (s[i] != "") hit[s[i]] = 1 }
    { from[NR] = $1; to[NR] = $2 } END { do { more = 0; for (i = 1; i <= NR; i++) if (hit[to[i]] && !hit[from[i]]) { hit[from[i]] = 1; more = 1 } } while (more); for (p in hit) print p }')
  # #608: by default only the touched projects' own tests. A changed test project; for a changed src/ or tools/ project
  # NewDay.X, every tests/NewDay.X.Tests and tests/NewDay.X.*.Tests; the kernel projects map to Kernel.Tests and
  # Kernel.Postgres.Tests, the server-side projects to Host.Tests. Dependents are left to the scheduled full run
  # (main-ci.sh); NEWDAY_CI_FAST_DEPENDENTS=1 selects them as before.
  if [ "${NEWDAY_CI_FAST_DEPENDENTS:-}" != 1 ]; then
    affected=$(echo "$seeds" | while IFS= read -r p; do
      [ -n "$p" ] || continue
      if [ "${p#tests/}" != "$p" ]; then echo "$p"; continue; fi
      n=$(basename "$p" .csproj)
      if [[ "$n" == NewDay.Kernel* ]]; then
        echo "$all_tests" | grep -E '/NewDay\.Kernel(\.Postgres)?\.Tests\.csproj$' || true
      elif [[ " NewDay.Server NewDay.Host NewDay.ServiceDefaults NewDay.AppHost NewDay.E2EHost " == *" $n "* ]]; then
        echo "$all_tests" | grep -E '/NewDay\.Host\.Tests\.csproj$' || true
      else
        echo "$all_tests" | grep -E "^tests/${n//./\\.}(\.[A-Za-z0-9]+)*\.Tests/" || true
      fi
    done)
  fi
  # NewDay.Contracts.Tests: all of it when the contracts can have changed (contracts/, src/NewDay.Contracts*, the
  # generated reference, its own tests); for any other changed src/*.cs only the drift and schema classes and the
  # changed modules' contract classes (fast_contracts_filter), so a command record changed without regenerating
  # contracts/ still fails the gate.
  fast_contracts=0; fast_contracts_filter=""
  if [ "${NEWDAY_CI_FAST_DEPENDENTS:-}" = 1 ] || grep -qE '^contracts/|^src/NewDay\.Contracts[^/]*/|^docs/system/reference/|^tests/NewDay\.Contracts\.Tests/' <<< "$changed"; then
    fast_contracts=1
  elif grep -qE '^src/.*\.cs$' <<< "$changed"; then
    fast_contracts=1
    fast_contracts_filter="FullyQualifiedName!~NewDay.Contracts.Tests.|FullyQualifiedName~NewDay.Contracts.Tests.ContractDriftTests.|FullyQualifiedName~NewDay.Contracts.Tests.SchemaGenerationTests.|FullyQualifiedName~NewDay.Contracts.Tests.NullableEnumSchemaTests."
    for m in $(echo "$changed" | sed -nE 's#^src/NewDay\.Modules\.([A-Za-z]+)[./].*#\1#p' | sort -u); do
      fast_contracts_filter="$fast_contracts_filter|FullyQualifiedName~NewDay.Contracts.Tests.$m"
    done
  fi
  {
    if [ "$fast_all" -eq 1 ]; then echo "$all_tests"; else echo "$affected" | grep '^tests/' || true; fi
    echo "$all_tests" | grep -E '/NewDay\.Architecture\.Tests\.csproj$' || true
    [ "$fast_contracts" -eq 0 ] || echo "$all_tests" | grep -E '/NewDay\.Contracts\.Tests\.csproj$' || true
    # The kernel's PostgreSQL code is in src/NewDay.Kernel; when the PostgreSQL tests run, so does their project.
    [ "$fast_postgres" -eq 0 ] || echo "$all_tests" | grep -E '/NewDay\.Kernel\.Postgres\.Tests\.csproj$' || true
  } | grep -v '^$' | sort -u > "$runs/fast-tests"
  fast_own_postgres
  # #635: the demo tool (tools/NewDay.DemoData) reads the API over HTTP, so a changed query response or command contract
  # reaches it through no project reference (main went red on DD77 and DD120 after #614). When the contracts can have
  # changed, its API-target classes run in their own stage, with PostgreSQL (they need it). Not when the whole
  # project already runs here with PostgreSQL.
  # The classes that read the API's responses: the per-test hosts of the api target (ApiTargetTests, ApiReadFailureTests,
  # SignInRequiredTests: DD77) and the manufacturing run over the API (DD120's api half). TradingApiTests and
  # ApiFaithfulnessTests (proxy faults, a whole trading run each) are left to the scheduled full run to keep the gate fast.
  local fast_demo_api_classes="ApiTargetTests ApiReadFailureTests SignInRequiredTests ManufacturingApiTests"
  fast_demo_api=0
  fast_demo_api_filter=""
  if grep -qE '^contracts/|^src/NewDay\.Contracts[^/]*/|^docs/system/reference/' <<< "$changed"; then
    fast_demo_api=1
    if [ "$fast_postgres" -eq 1 ] && grep -q '/NewDay\.DemoData\.Tests\.csproj$' "$runs/fast-tests"; then fast_demo_api=0; fi
    if grep -q '/NewDay\.DemoData\.Tests\.csproj whole$' "$runs/fast-own-postgres"; then fast_demo_api=0; fi
  fi
  if [ "$fast_demo_api" -eq 1 ]; then
    for c in $fast_demo_api_classes; do
      fast_demo_api_filter="${fast_demo_api_filter:+$fast_demo_api_filter|}FullyQualifiedName~NewDay.DemoData.Tests.$c."
    done
  fi
  if [ "$fast_demo_api" -eq 1 ] && [ "$fast_postgres" -eq 0 ]; then postgres_note="$postgres_note; demo API +PG"; fi
  echo "Test projects:"; sed 's/^/  /' "$runs/fast-tests"
  echo "Demo API classes (#635): $([ "$fast_demo_api" -eq 1 ] && echo "run ($fast_demo_api_filter)" || echo skipped)"
  if [ -s "$runs/fast-own-postgres" ]; then
    postgres_note="$postgres_note; changed tests +PG"
    echo "Changed tests that run with PostgreSQL (#965):"; sed 's/^/  /' "$runs/fast-own-postgres"
  fi
  echo "local-ci-fast: $postgres_note"
  echo "Vulnerable scan: $([ "$fast_vulnerable" -eq 1 ] && echo run || echo skipped); web: $([ "$fast_web" -eq 1 ] && echo run || echo skipped)"
  fast_spikes=""
  for s in $other_solutions; do
    if grep -q "^$(dirname "$s")/" <<< "$changed"; then fast_spikes="$fast_spikes $s"; fi
  done
}
# #965: which changed tests run with PostgreSQL although the PostgreSQL tests are skipped. Writes $runs/fast-own-postgres, a
# line per project, "<test project> whole" or "<test project> <class> <class>...", takes the whole ones out of
# $runs/fast-tests, and writes $runs/fast-own-files, a line per changed test file: "<test project> <file> <class>...".
# A change in NewDay.Kernel.Postgres.Tests itself is not among them: its PostgreSQL tests then all run.
fast_own_postgres() {
  local p dir f link files linked classes found names
  : > "$runs/fast-own-postgres"; : > "$runs/fast-own-files"
  [ "$fast_postgres" -eq 0 ] && [ "${NEWDAY_CI_POSTGRES:-}" != skip ] || return 0
  for p in $all_tests; do
    dir=$(dirname "$p")
    files=""
    if [[ "$p" != */NewDay.Kernel.Postgres.Tests.csproj ]]; then
      files=$(awk -v d="$dir/" 'index($0, d) == 1' <<< "$changed" | grep -v '\.md$' || true)
    fi
    # Files of other test projects that this one compiles too: ..\Other.Tests\Folder\*.cs.
    linked=""
    while IFS= read -r link; do
      link="tests/${link#../}"
      while IFS= read -r f; do
        # shellcheck disable=SC2053 # the link is a pattern
        [ -z "$f" ] || [[ "$f" != $link ]] || linked=1
      done <<< "$(grep '^tests/.*\.cs$' <<< "$changed" || true)"
    done <<< "$(sed -nE 's/.*<Compile Include="(\.\.[^"]+)".*/\1/p' "$p" | tr '\\' '/')"
    [ -n "$files$linked" ] || continue
    git grep -qE 'PostgresFixture|Testcontainers|PostgreSqlBuilder' "$sha" -- "$dir/*.cs" || continue
    classes=""
    while IFS= read -r f; do
      [ -n "$f" ] || continue
      # A deleted source file has no tests left to run; what it was used for has changed too.
      if ! git cat-file -e "$sha:$f" 2>/dev/null; then [[ "$f" == *.cs ]] || linked=1; continue; fi
      found=""
      # The classes of a file with tests, when none is abstract: the tests of a base class run under other names.
      if [[ "$f" == *.cs ]] && git grep -qE '\[(Fact|Theory)' "$sha" -- "$f" \
        && ! git grep -qE '(^| )abstract ([a-z]+ )*class ' "$sha" -- "$f"; then
        found=$(git show "$sha:$f" | sed -nE 's/^(public |internal |sealed |static |partial )*class ([A-Za-z0-9_]+).*/\2/p' | tr '\n' ' ')
      fi
      if [ -z "$found" ]; then linked=1; continue; fi
      echo "$p $f $found" >> "$runs/fast-own-files"
      # A type of the file that another file of the project names is a helper of that file's tests.
      names=$(git show "$sha:$f" | sed -nE 's/^(public |internal |sealed |static |partial |readonly )*(class|record struct|record|struct|interface|enum) ([A-Za-z0-9_]+).*/\3/p' | sort -u | paste -sd '|' -)
      if git grep -qwE "($names)" "$sha" -- "$dir/*.cs" ":(exclude)$f"; then linked=1; fi
      classes="$classes $found"
    done <<< "$files"
    [ -z "$linked" ] || classes=whole
    [ -n "$classes" ] || continue
    echo "$p" $classes >> "$runs/fast-own-postgres"
    if [ "$classes" = whole ]; then
      grep -vxF "$p" "$runs/fast-tests" > "$runs/fast-tests.rest" || true
      mv "$runs/fast-tests.rest" "$runs/fast-tests"
    fi
  done
}
# changed_files_containing <pathspec> <extended regex>: the first changed file matching the pathspec whose content at
# $sha matches the regex (deleted files have no content and do not count).
changed_files_containing() {
  local f
  while IFS= read -r -d '' f; do
    if git grep -qE "$2" "$sha" -- "$f" 2>/dev/null; then echo "$f"; return 0; fi
  done < <(git diff -z --name-only --diff-filter=d "$base" "$sha" -- "$1")
}
build_main() { dotnet build NewDay.slnx -c Release -warnaserror; }
build_spikes() { local s; for s in $fast_spikes; do dotnet build "$s" -c Release -warnaserror; done; }
test_spikes() { local s n=0; for s in $fast_spikes; do n=$((n + 1)); test_solution "$s" "spike-$n"; done; }
test_fast() {
  # A solution of just the selected test projects, so dotnet test runs them in parallel as it does for NewDay.slnx.
  { echo '<Solution>'; sed 's#.*#  <Project Path="&" />#' "$runs/fast-tests"; echo '</Solution>'; } > FastCi.slnx
  cat FastCi.slnx
  local rc=0 filter=() expr="" unit c
  if [ "$fast_postgres" -eq 0 ]; then
    export NEWDAY_SKIP_POSTGRES_TESTS=1
    # Test classes that catch the fixture's exception and assert on its message: they fail for real without
    # PostgreSQL, so they are left out. A new such class fails fast CI (postgres_skips_only does not accept it): add
    # it here.
    for c in $postgres_catching_classes; do expr="${expr:+$expr&}FullyQualifiedName!~$c."; done
    # NewDay.Kernel.Postgres.Tests starts its own server: without PostgreSQL only its Unit/ classes run.
    if grep -q '/NewDay\.Kernel\.Postgres\.Tests\.csproj$' "$runs/fast-tests"; then
      unit=$(sed -nE 's/^(public |internal )?(sealed |static |abstract )*class ([A-Za-z0-9_]+).*/\3/p' tests/NewDay.Kernel.Postgres.Tests/Unit/*.cs \
        | sed 's/.*/FullyQualifiedName~NewDay.Kernel.Postgres.Tests.&./' | paste -sd '|' -)
      expr="${expr:+$expr&}(FullyQualifiedName!~NewDay.Kernel.Postgres.Tests.${unit:+|$unit})"
    fi
  fi
  if [ "$fast_all" -eq 0 ] && [ -n "${fast_contracts_filter:-}" ]; then expr="${expr:+$expr&}($fast_contracts_filter)"; fi
  [ -z "$expr" ] || { filter=(--filter "$expr"); echo "Filter: $expr"; }
  dotnet test FastCi.slnx -c Release --no-build "-m:$test_projects" --logger trx --results-directory TestResults/fast ${filter[@]+"${filter[@]}"} || rc=$?
  [ "$rc" -ne 0 ] && [ "$fast_postgres" -eq 0 ] || return "$rc"
  postgres_skips_only
}
# The demo tool's API-target classes (#635), with PostgreSQL whatever the rest of the fast run decided.
test_demo_api() {
  unset NEWDAY_SKIP_POSTGRES_TESTS
  dotnet test tests/NewDay.DemoData.Tests/NewDay.DemoData.Tests.csproj -c Release --no-build --logger trx \
    --results-directory TestResults/demo-api --filter "$fast_demo_api_filter"
  # A renamed class would match nothing and drop out silently: every class of the filter must have run.
  local c missing=""
  for c in $(echo "$fast_demo_api_filter" | tr '|' '\n' | sed -nE 's/^FullyQualifiedName~(.*)\.$/\1/p'); do
    grep -qs "className=\"$c\"" TestResults/demo-api/*.trx || missing="$missing $c"
  done
  [ -z "$missing" ] || { echo "Demo API classes that ran no test (renamed?):$missing"; return 1; }
}
# The changed tests that need PostgreSQL (#965), one project after the other. A project that runs whole must have run a
# test (a skipped one does not count), and so must every changed test file, unless every test of it was skipped.
test_own_postgres() {
  unset NEWDAY_SKIP_POSTGRES_TESTS
  local p classes c n=0 expr results
  while read -r p classes; do
    n=$((n + 1))
    results="TestResults/own-postgres-$n"
    expr=""
    if [ "$classes" != whole ]; then
      for c in $classes; do expr="${expr:+$expr|}FullyQualifiedName~.$c.|FullyQualifiedName~.$c+"; done
    fi
    echo "$p${expr:+, filter $expr}"
    dotnet test "$p" -c Release --no-build --logger trx --results-directory "$results" ${expr:+--filter "$expr"} < /dev/null
    own_files_ran "$p" "$results" "$classes"
  done < "$runs/fast-own-postgres"
}
own_files_ran() { # <test project> <folder of its result file> <whole, or its classes>
  local ran project f classes missing=""
  # A line per test class: its name, tests that ran, tests that were skipped.
  ran=$(find "$2" -name '*.trx' -print0 | xargs -0 perl -0777 -ne '
    my %class;
    while (/<UnitTest [^>]*?\bid="([^"]+)".*?<TestMethod [^>]*?\bclassName="([^"]+)"/gs) { $class{$1} = $2 }
    while (/<UnitTestResult ([^>]*)>/g) {
      my $a = $1;
      my ($id) = $a =~ /\btestId="([^"]+)"/; my ($outcome) = $a =~ /\boutcome="([^"]+)"/;
      my $c = $class{$id // ""} // "?";
      ($outcome // "") =~ /^(Passed|Failed)$/ ? $ran{$c}++ : $skipped{$c}++;
    }
    END { my %all = (%ran, %skipped); printf "%s %d %d\n", $_, $ran{$_} // 0, $skipped{$_} // 0 for sort keys %all }')
  [ "$3" != whole ] || awk '{ n += $2 } END { exit n == 0 }' <<< "$ran" || { echo "No test of $1 ran"; return 1; }
  while read -r project f classes; do
    [ "$project" = "$1" ] || continue
    case "$(CLASSES="$classes" awk 'BEGIN { n = split(ENVIRON["CLASSES"], c, " ") }
        { name = $1; sub(/^.*\./, "", name); sub(/\+.*/, "", name); for (i = 1; i <= n; i++) if (name == c[i]) { ran += $2; skipped += $3 } }
        END { print ran ? "ran" : skipped ? "skipped" : "missing" }' <<< "$ran")" in
      ran) ;;
      skipped) echo "$f: every test was skipped" ;;
      *) missing="$missing $f" ;;
    esac
  done < "$runs/fast-own-files"
  [ -z "$missing" ] || { echo "Changed test files of which no test ran:$missing"; return 1; }
}
# Before the build: a stage that needs PostgreSQL needs Docker. The line goes to the terminal as well as the log.
check_docker() {
  docker info >/dev/null 2>&1 && return 0
  echo "local-ci$mode: the PostgreSQL tests of this change need Docker, and Docker does not answer; start it and run again"
  echo "local-ci$mode: Docker does not answer; this change needs it for its PostgreSQL tests" >&3
  return 1
}
postgres_catching_classes="NewDay.Host.Tests.Identity.InviteLinks.WebClientRedirectTests"
# With NEWDAY_SKIP_POSTGRES_TESTS=1 a test that uses PostgresFixture is skipped, but two kinds of test fail instead. A
# test whose class fixture needs PostgreSQL (a host seeded through PostgresFixture): xUnit v3 reports any exception
# from a class fixture as a failure, Assert.Skip included, and those fixtures live in approved test files. And a test
# whose body is a CsCheck Check.Sample or Check.SampleAsync property: CsCheck takes the skip exception for a failing
# sample and throws its own CsCheckException ("Set seed: ...") with the skip as the inner exception. This accepts
# exactly those failures: every test assembly completed (one result file each, none aborted), and every failed test's
# message is
#   - xUnit's fixture-failure line followed by the fixture's skip exception,
#   - the skip exception itself, or
#   - CsCheck's `Set seed: "..."` line and the sample it found (any number of lines), then the skip exception as the
#     last line and the only inner exception: no other line starts with ----, which is how xUnit marks an inner
#     exception, so a CsCheck failure for any other reason, or any other CsCheck message, stays a real failure.
#     CsCheck reports only its smallest failing sample: when that sample is the skip, failures of other samples
#     show only in the full run on main.
# On Windows the result file writes a carriage return in a message as the character reference &#xD; (#667), so every
# one is removed like a raw one. tools/test-postgres-skips.sh checks every form with both line ends, and that nothing
# else is accepted.
postgres_skips_only() {
  local files expected verdict
  files=$(find TestResults/fast -name '*.trx')
  expected=$(wc -l < "$runs/fast-tests" | tr -d ' ')
  [ "$(echo "$files" | grep -c .)" -eq "$expected" ] || { echo "Expected $expected test result files"; return 1; }
  verdict=$(echo "$files" | tr '\n' '\0' | xargs -0 perl -0777 -ne '
    my $skip = q{System.InvalidOperationException : $XunitDynamicSkip$PostgreSQL tests are skipped (NEWDAY_SKIP_POSTGRES_TESTS=1).};
    my $own = q{$XunitDynamicSkip$PostgreSQL tests are skipped (NEWDAY_SKIP_POSTGRES_TESTS=1).};
    my $cscheck = q{CsCheck.CsCheckException : Set seed: "};
    $bad++ if /<ResultSummary outcome="(Aborted|Error|Timeout)"/;
    my (undef, @results) = split /<UnitTestResult /;
    for my $r (@results) {
      next unless $r =~ /^[^>]*outcome="Failed"/;
      my ($m) = $r =~ /<ErrorInfo>\s*<Message>(.*?)<\/Message>/s;
      $m = "" unless defined $m;
      $m =~ s/\r//g;
      $m =~ s/&#x0*[dD];//g;
      if ($m =~ /\A(?:Class|Collection|Assembly) fixture type \x27[^\x27\n]+\x27 threw in InitializeAsync\n---- \Q$skip\E\s*\z/
          || $m =~ /\A(?:System\.InvalidOperationException : )?\Q$own\E\s*\z/
          || $m =~ /\A\Q$cscheck\E[^\n]*(?:\n(?!----)[^\n]*)*\n---- \Q$skip\E\s*\z/) { $accepted++ } else { $fail++ }
    }
    END { printf "%d %d %d\n", $fail, $accepted, $bad }')
  set -- $verdict
  echo "Failed tests: $1 real, $2 only because PostgreSQL tests are skipped (accepted); aborted runs: $3"
  [ "$1" -eq 0 ] && [ "$3" -eq 0 ]
}
vulnerable_main() {
  local out
  out=$(dotnet list NewDay.slnx package --vulnerable --include-transitive)
  echo "$out"
  if grep -qE '(High|Critical)' <<< "$out"; then echo "High or critical vulnerability"; return 1; fi
}
web_fast_deps() { cd web && npm ci; }
# System documentation (#446): the generated reference matches the contracts, and (fast mode, the PR gate) every
# component the change touches has its docs/system/components page updated or a `Docs-Not-Needed:` trailer. A commit
# from before the rule has no tools/system-docs.py and is not checked.
find_python() {  # python3, or python / py on Windows (where python3 may be the Microsoft Store stub)
  local c
  for c in python3 python py; do
    if command -v "$c" >/dev/null 2>&1 && "$c" -c 'import sys; sys.exit(sys.version_info < (3, 8))' >/dev/null 2>&1; then
      echo "$c"; return 0
    fi
  done
  return 1
}
system_docs() {
  if [ ! -f tools/system-docs.py ]; then echo "No tools/system-docs.py at this commit; not checked."; return 0; fi
  local py base
  py=$(find_python) || { echo "No Python 3.8+ (python3, python or py) found"; return 1; }
  base=${NEWDAY_CI_BASE:-$(git merge-base "$sha" origin/main)}
  if [ "$fast" -eq 1 ] || [ "$base" != "$sha" ]; then
    # The PR gate (fast), or a full run on a PR head (merge-when-green accepts either status): pages and reference.
    [ "$base" != "$sha" ] || base=$(git rev-parse "$sha^")
    "$py" tools/system-docs.py check --base "$base" --head "$sha"
  else
    # A full run on a commit already on main: its PR was checked; the reference must still match.
    "$py" tools/system-docs.py check --reference-only
  fi
}
# Third-party notices (#658): THIRD-PARTY-NOTICES.md matches what ships and every licence is on the allowed list. Runs
# after the build, which restores src/NewDay.Server. A commit from before #658 has no generator and is not checked.
third_party_notices() {
  if [ ! -f tools/third-party-notices.py ]; then echo "No tools/third-party-notices.py at this commit; not checked."; return 0; fi
  local py
  py=$(find_python) || { echo "No Python 3.8+ (python3, python or py) found"; return 1; }
  "$py" tools/third-party-notices.py check
}
count_tests() {
  count=$(find TestResults -name '*.trx' -exec grep -ho 'total="[0-9]*"' {} + 2>/dev/null | grep -o '[0-9]*' | awk '{s+=$1} END {print s+0}')
  echo "Tests run: $count"
  [ "${count:-0}" -gt 0 ] || { echo "Solutions exist but no tests ran"; return 1; }
  # The full run never skips PostgreSQL tests.
  if [ "$fast" -eq 0 ] && find TestResults -name '*.trx' -exec grep -l 'XunitDynamicSkip\$PostgreSQL' {} + 2>/dev/null | grep -q .; then
    echo "PostgreSQL tests were skipped in a full run (NEWDAY_SKIP_POSTGRES_TESTS set?)"
    return 1
  fi
}

if [ "$fast" -eq 1 ]; then
  exec 3>&2 # the terminal, for what check_docker says there; closed after it, so that no build server keeps it open
  {
    run_stage "solutions" check_solutions
    run_stage "system docs" system_docs
    fast_select
    if [ "$fast_postgres" -eq 1 ] || [ "$fast_demo_api" -eq 1 ] || [ -s "$runs/fast-own-postgres" ]; then run_stage "docker" check_docker; fi
    exec 3>&-
    [ "$fast_web" -eq 0 ] || start_stage web-deps "npm ci" web_fast_deps
    run_stage "build" build_main
    run_stage "third-party notices" third_party_notices
    [ -z "$fast_spikes" ] || run_stage "spike build" build_spikes
    [ "$fast_vulnerable" -eq 0 ] || start_stage vulnerable "vulnerable packages" vulnerable_main
    [ -z "$fast_spikes" ] || start_stage spikes "spike tests" test_spikes
    run_stage ".NET tests ($(wc -l < "$runs/fast-tests" | tr -d ' ') projects)" test_fast
    [ ! -s "$runs/fast-own-postgres" ] || run_stage "changed tests with PostgreSQL" test_own_postgres
    [ "$fast_demo_api" -eq 0 ] || run_stage "demo API tests" test_demo_api
    [ -z "$fast_spikes" ] || join_stage spikes
    count_tests
    [ "$fast_vulnerable" -eq 0 ] || join_stage vulnerable
    if [ "$fast_web" -eq 1 ]; then
      join_stage web-deps
      run_stage "web build + unit" web_build_and_unit
    fi
  } > "$log" 2>&1
  completed=1
  exit 0
fi

{
  run_stage "solutions" check_solutions
  run_stage "system docs" system_docs
  [ "$has_web" -eq 0 ] || start_stage web-deps "npm ci + browser" web_deps
  run_stage "build" build_all
  run_stage "third-party notices" third_party_notices

  if [ -n "$solutions" ]; then
    start_stage vulnerable "vulnerable packages" vulnerable
    [ -z "$other_solutions" ] || start_stage other-tests "spike tests" test_other_solutions
  fi
  [ -z "$main_solution" ] || run_stage ".NET tests" test_solution "$main_solution" main
  [ -z "$other_solutions" ] || join_stage other-tests
  if [ -n "$solutions" ]; then
    count_tests
    join_stage vulnerable
  fi

  if [ "$has_web" -eq 1 ]; then
    join_stage web-deps
    run_stage "web build + unit" web_build_and_unit
    start_stage mock-e2e "mock e2e" web_mock_e2e
    if grep -q '"test:e2e:real"' web/package.json; then
      start_stage real-e2e "acceptance e2e" web_real_e2e
      join_stage real-e2e
    fi
    join_stage mock-e2e
  fi
} > "$log" 2>&1
completed=1
