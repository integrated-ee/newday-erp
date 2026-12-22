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
# Needs gh, signed in with write access to the repository.
set -euo pipefail
# The body is one function, read whole before it runs: a checkout or pull in this clone while the script waits for
# the run (a quarter of an hour) changes the file under it, and bash would go on reading the new file at the old place.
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
  if ! head=$(gh api "repos/$repo/git/ref/heads/$branch" --jq .object.sha 2>"$tmp/error"); then
    if grep -q 'HTTP 404' "$tmp/error"; then echo "remote-test: $repo has no branch $branch; push it first" >&2; exit 2; fi
    echo "remote-test: cannot read the branch $branch from GitHub: $(cat "$tmp/error")" >&2
    exit 1
  fi
  local_head=$(git rev-parse --verify -q "refs/heads/$branch" 2>/dev/null || true)
  if [ -n "$local_head" ] && [ "$local_head" != "$head" ]; then
    echo "remote-test: note: the local $branch is at ${local_head:0:12}, GitHub's at ${head:0:12}; the run tests GitHub's"
  fi

  # The run is found by a request id in its name (ci.yml's run-name), not by being the latest run of the branch.
  request="rt-$(date -u +%Y%m%dT%H%M%S)-$$-$RANDOM"
  if ! out=$(gh workflow run "$workflow" -R "$repo" --ref "$branch" \
    -f "projects=$asked" -f "filter=$filter" -f "web=$web" -f "request=$request" 2>&1); then
    echo "$out" >&2
    if echo "$out" | grep -qi 'unexpected inputs'; then
      echo "remote-test: the $workflow of $branch predates remote-test.sh; merge origin/main into it" >&2
    fi
    exit 1
  fi
  run_id=""
  for _ in $(seq 1 60); do
    run_id=$(gh run list -R "$repo" --workflow "$workflow" --branch "$branch" --event workflow_dispatch --limit 50 \
      --json databaseId,displayTitle --jq ".[] | select(.displayTitle | startswith(\"[$request] \")) | .databaseId" \
      2>/dev/null | head -1 || true)
    [ -z "$run_id" ] || break
    sleep 2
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
  while :; do
    if state=$(gh run view "$run_id" -R "$repo" --json status,jobs --jq '[.status, (.jobs | length),
        ([.jobs[] | select(.status == "completed")] | length),
        ([.jobs[] | select(.conclusion == "failure" or .conclusion == "timed_out" or .conclusion == "cancelled")] | length)]
        | @tsv' 2>/dev/null); then
      misses=0
      IFS=$'\t' read -r status total finished failing <<< "$state"
      progress="$status: $finished of $total jobs finished, $failing failed"
      if [ "$progress" != "$last" ]; then echo "remote-test: [$(elapsed)] $progress"; last=$progress; fi
      [ "$status" != completed ] || break
    else
      misses=$((misses + 1))
      [ "$misses" -lt 10 ] || { echo "remote-test: cannot read run $run_id from GitHub: $url" >&2; exit 1; }
    fi
    if [ $(($(date +%s) - started)) -gt 10800 ]; then
      echo "remote-test: gave up waiting after 3 hours; the run goes on: $url" >&2
      exit 1
    fi
    sleep 20
  done
  trap - INT

  run_view() { # gh run view of the run with these arguments, tried twice
    gh run view "$run_id" -R "$repo" "$@" 2>/dev/null || { sleep 5; gh run view "$run_id" -R "$repo" "$@"; }
  }
  info=$(run_view --json conclusion,headSha --jq '[.conclusion, .headSha] | @tsv') \
    || { echo "remote-test: FAILED: cannot read run $run_id from GitHub $url" >&2; exit 1; }
  IFS=$'\t' read -r conclusion run_sha <<< "$info"
  jobs=$(run_view --json jobs --jq '.jobs[] | [.databaseId, .conclusion, .name] | @tsv') \
    || { echo "remote-test: FAILED: cannot read the jobs of run $run_id from GitHub $url" >&2; exit 1; }
  # Each test job uploads test-results-<project>: its .trx and summary.txt (result, counts, the failed tests). A job whose
  # summary is missing counts as failed, so a failed download is tried once more.
  gh run download "$run_id" -R "$repo" -D "$tmp" -p 'test-results-*' >/dev/null 2>&1 \
    || { sleep 5; rm -rf "$tmp"/test-results-*; gh run download "$run_id" -R "$repo" -D "$tmp" -p 'test-results-*' >/dev/null 2>&1; } \
    || true

  esc=$(printf '\033')
  bom=$(printf '\357\273\277')
  job_log() { # <job id>: the end of the log of the job's failed steps, without time stamps, colours and step scripts
    gh run view "$run_id" -R "$repo" --job "$1" --log-failed 2>/dev/null | cut -f3- \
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
