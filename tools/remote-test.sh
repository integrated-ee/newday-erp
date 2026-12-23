#!/usr/bin/env bash
# Runs the tests of a branch on GitHub's standard runners, waits for the run and prints what failed. The repository is
# public, so the runners are free, 20 jobs at a time (Villem, 22 Dec 2026). It starts .github/workflows/ci.yml by hand
# on the branch: the run uses the branch's head on GitHub (push first) and the branch's own ci.yml, so a change to the
# workflow is tried with the run. It does not post a commit status: the merge gate still needs local CI.
#
# Usage: tools/remote-test.sh <branch> [<test project>...] [--filter <expression>] [--web]
#   <test project>   NewDay.Kernel.Tests, Kernel.Tests, tests/NewDay.Kernel.Tests or its .csproj; one job each.
#                    None named: every test project of every solution (NewDay.slnx and the spikes), and the build and
#                    package checks (every solution in Release with warnings as errors, vulnerable packages, the
#                    generated system reference, the third-party notices). `none`: no .NET tests (use with --web).
#   --filter <expr>  dotnet test --filter for each named project. A project in which it selects no test fails.
#   --web            also the web build and unit tests, the mock e2e and the real-stack acceptance test.
#
# Prints a line per job, with the failed tests of a failed test job (from the summary.txt it uploads beside its .trx
# result file) or the end of a failed job's log, and the run's address. Exits 0 only when the run passed and every
# test job ran at least one test (#455); 1 when anything failed, was cancelled, timed out or ran no test, or GitHub
# could not be read; 2 on a usage error or a branch GitHub does not have. A run of every project takes about 16 minutes
# (22 Dec 2026). Ctrl-C stops the waiting, not the run.
# GitHub allows 5,000 REST calls an hour for the account (#966), so waiting uses none: a question is one GraphQL query,
# which has a budget of its own, every 60 seconds, and every 20 once no job is queued. When a limit is used up, the script
# says so, waits until it is reset and goes on.
# Needs gh, signed in with write access to the repository.
set -euo pipefail
# The body is one function, read whole before it runs: a checkout or pull in this clone while the script waits for
# the run (a quarter of an hour) changes the file under it, and bash would go on reading the new file at the old place.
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
main() {
  repo="integrated-ee/newday-erp"
  workflow="ci.yml"
  usage="usage: remote-test.sh <branch> [<test project>...] [--filter <expression>] [--web]"
  branch=""
  projects=()
  filter=""
  web=false
  while [ $# -gt 0 ]; do
    case "$1" in
      --filter) [ $# -ge 2 ] && [ -n "$2" ] || { echo "$usage" >&2; exit 2; }; filter=$2; shift 2 ;;
      --filter=?*) filter=${1#--filter=}; shift ;;
      --web) web=true; shift ;;
      -*) echo "$usage" >&2; exit 2 ;;
      "") echo "remote-test: an empty argument (no project named runs every test project)" >&2; exit 2 ;;
      *) if [ -z "$branch" ]; then branch=$1; else projects+=("$1"); fi; shift ;;
    esac
  done
  [ -n "$branch" ] || { echo "$usage" >&2; exit 2; }
  for p in ${projects[@]+"${projects[@]}"}; do
    case "$p" in *[!A-Za-z0-9._/-]*) echo "remote-test: not a test project: $p" >&2; exit 2 ;; esac
  done
  asked="${projects[*]-}"
  if [ -n "$filter" ] && [ -z "$asked" ]; then
    echo "remote-test: name the test projects to filter; a project in which the filter selects no test fails (#455)" >&2
    exit 2
  fi
  if [ "$asked" = none ] && [ "$web" = false ]; then echo "remote-test: 'none' without --web runs no test" >&2; exit 2; fi

  tmp=$(mktemp -d "${TMPDIR:-/tmp}/remote-test.XXXXXX")
  trap 'rm -rf "$tmp"' EXIT
  if ! head=$(gh_wait 70 api graphql -f owner="${repo%/*}" -f name="${repo#*/}" -f ref="refs/heads/$branch" \
    -f query='query($owner: String!, $name: String!, $ref: String!) { repository(owner: $owner, name: $name) { ref(qualifiedName: $ref) { target { oid } } } }' \
    --jq '.data.repository.ref.target.oid // ""'); then
    echo "remote-test: cannot read the branch $branch from GitHub" >&2
    exit 1
  fi
  if [ -z "$head" ]; then echo "remote-test: $repo has no branch $branch; push it first" >&2; exit 2; fi
  [[ "$head" =~ ^[0-9a-f]{40}$ ]] || { echo "remote-test: GitHub named no commit of $branch: '$head'" >&2; exit 1; }
  local_head=$(git rev-parse --verify -q "refs/heads/$branch" 2>/dev/null || true)
  if [ -n "$local_head" ] && [ "$local_head" != "$head" ]; then
    echo "remote-test: note: the local $branch is at ${local_head:0:12}, GitHub's at ${head:0:12}; the run tests GitHub's"
  fi

  # The run is found by a request id in its name (ci.yml's run-name), not by being the latest run of the branch.
  request="rt-$(date -u +%Y%m%dT%H%M%S)-$$-$RANDOM"
  if ! gh_wait 70 workflow run "$workflow" -R "$repo" --ref "$branch" \
    -f "projects=$asked" -f "filter=$filter" -f "web=$web" -f "request=$request" >/dev/null; then
    if echo "$gh_errors" | grep -qi 'unexpected inputs'; then
      echo "remote-test: the $workflow of $branch predates remote-test.sh; merge origin/main into it" >&2
    fi
    exit 1
  fi
  run_id=""
  for _ in $(seq 1 12); do
    sleep 10
    run_id=$(gh_wait 70 api -X GET "repos/$repo/actions/workflows/$workflow/runs" -f branch="$branch" -f event=workflow_dispatch -f per_page=50 \
      --jq "[.workflow_runs[] | select(.display_title | startswith(\"[$request] \")) | .id][0] // \"\"" || true)
    [ -z "$run_id" ] || break
  done
  [ -n "$run_id" ] || { echo "remote-test: the run of request $request did not show up on GitHub within 2 minutes" >&2; exit 1; }
  url="https://github.com/$repo/actions/runs/$run_id"
  echo "remote-test: run $run_id on $branch (${head:0:12}): ${asked:-every test project}${filter:+, filter $filter}$([ "$web" = false ] || echo ', web')"
  echo "remote-test: $url"
  trap 'echo; echo "remote-test: stopped waiting; the run goes on (gh run cancel $run_id -R $repo stops it): $url"; exit 130' INT

  started=$(date +%s)
  elapsed() { local s=$(($(date +%s) - started)); echo "$((s / 60))m$((s % 60))s"; }
  last=""
  misses=0
  # One query: the run's status, conclusion, commit and number of jobs, then its jobs (a job is a check run of the run's
  # check suite). A run has under 40 jobs; one with more than the query's 100 is refused, never judged on a part of them.
  read_run() {
    gh_wait 70 api graphql -f url="$url" -f query='query($url: URI!) { resource(url: $url) { ... on WorkflowRun { checkSuite {
        status conclusion commit { oid }
        checkRuns(first: 100) { totalCount nodes { databaseId name status conclusion } } } } } }' \
      --jq '.data.resource.checkSuite
        | ([.status, .conclusion // "-", .commit.oid, .checkRuns.totalCount] | @tsv),
          (.checkRuns.nodes[] | [.databaseId, .status, .conclusion // "-", .name] | @tsv)' > "$tmp/run" || return 1
    [ -s "$tmp/run" ]
  }
  while :; do
    pause=60
    if read_run; then
      misses=0
      IFS=$'\t' read -r status conclusion run_sha listed < "$tmp/run"
      if ! [[ "$listed" =~ ^[0-9]+$ ]] || [ "$listed" -ne "$(($(wc -l < "$tmp/run") - 1))" ]; then
        echo "remote-test: FAILED: run $run_id has '$listed' jobs, not the number that was read: $url" >&2
        exit 1
      fi
      read -r total finished failing queued <<< "$(tail -n +2 "$tmp/run" | awk -F '\t' '{ n++ } $2 == "COMPLETED" { c++ }
        $3 == "FAILURE" || $3 == "TIMED_OUT" || $3 == "CANCELLED" { f++ }
        $2 != "COMPLETED" && $2 != "IN_PROGRESS" { q++ } END { print n + 0, c + 0, f + 0, q + 0 }')"
      progress="$(echo "$status" | tr '[:upper:]' '[:lower:]'): $finished of $total jobs finished, $failing failed"
      if [ "$progress" != "$last" ]; then echo "remote-test: [$(elapsed)] $progress"; last=$progress; fi
      [ "$status" != COMPLETED ] || break
      if [ "$total" -gt 0 ] && [ "$queued" -eq 0 ]; then pause=20; fi
    else
      misses=$((misses + 1))
      [ "$misses" -lt 5 ] || { echo "remote-test: cannot read run $run_id from GitHub: $url" >&2; exit 1; }
    fi
    if [ $(($(date +%s) - started)) -gt 10800 ]; then
      echo "remote-test: gave up waiting after 3 hours; the run goes on: $url" >&2
      exit 1
    fi
    sleep "$pause"
  done
  trap - INT

  conclusion=$(echo "$conclusion" | tr '[:upper:]' '[:lower:]')
  jobs=$(tail -n +2 "$tmp/run" | awk -F '\t' -v OFS='\t' '{ print $1, tolower($3), $4 }')
  # Each test job uploads test-results-<project>: its .trx and summary.txt (result, counts, the failed tests). A job whose
  # summary is missing counts as failed, so a failed download is tried once more.
  # At the limit a download has stopped half way, and the next one refuses a folder that exists: each starts empty.
  fetch_results() {
    rm -rf "$tmp"/test-results-*
    gh run download "$run_id" -R "$repo" -D "$tmp" -p 'test-results-*' >/dev/null 2>"$tmp/error"
  }
  limit_waited=0 limit_pause=60
  until fetch_results; do
    if grep -qi 'rate limit' "$tmp/error"; then wait_for_limit 70 || break; continue; fi
    sleep 5
    fetch_results || true
    break
  done

  esc=$(printf '\033')
  bom=$(printf '\357\273\277')
  job_log() { # <job id>: the end of the log of the job's failed steps, without time stamps, colours and step scripts
    gh_wait 70 run view "$run_id" -R "$repo" --job "$1" --log-failed | cut -f3- \
      | sed -E "s/^$bom//; s/^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9:.]+Z ?//; s/$esc\[[0-9;]*m//g" \
      | awk '/^##\[group\]Run /{ skip = 1; next } skip && /^##\[endgroup\]/{ skip = 0; next } !skip' \
      | tail -n 40 | sed 's/^/      /' || true
  }
  bad=0
  test_jobs=0
  passed_jobs=0
  tests_ran=0
  failed_jobs=""
  echo "remote-test: run $run_id ${conclusion:-unknown} after $(elapsed) on ${run_sha:0:12}"
  [ "$run_sha" = "$head" ] || echo "remote-test: note: the run tested ${run_sha:0:12}, not ${head:0:12} (the branch moved)"
  while IFS=$'\t' read -r id job_conclusion name; do
    [ -n "$id" ] || continue
    case "$name" in
      "test "*)
        project=${name#test }
        summary="$tmp/test-results-$project/summary.txt"
        if [ "$job_conclusion" = skipped ]; then printf '  skipped  %s\n' "$name"; continue; fi
        test_jobs=$((test_jobs + 1))
        if [ ! -f "$summary" ]; then
          bad=1
          failed_jobs="${failed_jobs:+$failed_jobs, }$project"
          printf '  FAILED   %s (%s, no test results); the end of its log:\n' "$project" "$job_conclusion"
          job_log "$id"
          continue
        fi
        first=$(head -1 "$summary")
        result=$(echo "$first" | sed -nE 's/^result=([a-z]+) .*/\1/p')
        ran=$(echo "$first" | sed -nE 's/.* ran=([0-9]+) .*/\1/p')
        tests_ran=$((tests_ran + ${ran:-0}))
        counts=$(echo "$first" | sed -E 's/.* ran=([0-9]+) passed=([0-9]+) failed=([0-9]+) skipped=([0-9]+).*/\1 ran (\2 passed, \3 failed), \4 skipped/')
        if [ "$job_conclusion" = success ] && [ "$result" = passed ] && [ "${ran:-0}" -gt 0 ]; then
          passed_jobs=$((passed_jobs + 1))
          printf '  passed   %s: %s\n' "$project" "$counts"
        else
          bad=1
          failed_jobs="${failed_jobs:+$failed_jobs, }$project"
          printf '  FAILED   %s: %s\n' "$project" "$counts"
          if [ "$result" = passed ] && [ "$job_conclusion" != success ]; then
            echo "      the job failed ($job_conclusion) although its tests passed; the end of its log:"
            job_log "$id"
          else
            tail -n +2 "$summary" | sed 's/^/      /'
          fi
        fi
        ;;
      *)
        case "$job_conclusion" in
          success) printf '  passed   %s\n' "$name" ;;
          skipped) printf '  skipped  %s\n' "$name" ;;
          *)
            bad=1
            [ "$name" = result ] || failed_jobs="${failed_jobs:+$failed_jobs, }$name"
            printf '  FAILED   %s (%s); the end of its log:\n' "$name" "${job_conclusion:-not finished}"
            job_log "$id"
            ;;
        esac
        ;;
    esac
  done <<< "$jobs"
  [ "$conclusion" = success ] || bad=1
  if [ "$test_jobs" -eq 0 ] && [ "$asked" != none ]; then echo "remote-test: no test job ran (#455)"; bad=1; fi
  [ "$test_jobs" -eq 0 ] || echo "remote-test: $passed_jobs of $test_jobs test projects passed; $tests_ran tests ran"
  if [ "$bad" -eq 0 ]; then
    echo "remote-test: PASSED $url"
  else
    echo "remote-test: FAILED (${failed_jobs:-the run: ${conclusion:-unknown}}) $url" >&2
    exit 1
  fi
}
main ${1+"$@"}; exit
