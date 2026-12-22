#!/usr/bin/env bash
# Checks what tools/remote-test.sh, tools/merge-when-green.sh and tools/local-ci.sh do when GitHub's hourly API limit is used
# up (#966), with a fake gh and a fake sleep: nothing here uses the network, waits, builds or runs a test. The gate and
# remote-test.sh run whole; the gate in a small repository of its own, whose tools/local-ci.sh only notes that it ran.
# Run from a clone: bash tools/test-rate-limit.sh
# Needs git and awk.
set -euo pipefail
tools=$(cd "$(dirname "$0")" && pwd)
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
export FAKE=$tmp/fake HOME=$tmp/home GIT_CONFIG_GLOBAL=/dev/null GIT_CONFIG_NOSYSTEM=1
export GIT_AUTHOR_NAME=t GIT_AUTHOR_EMAIL=t@example.org GIT_COMMITTER_NAME=t GIT_COMMITTER_EMAIL=t@example.org
unset GIT_DIR GIT_WORK_TREE GIT_INDEX_FILE
mkdir -p "$FAKE/bin" "$HOME"
failures=0
check() { # <name> <command>...: passes when the command does
  local name=$1
  shift
  if "$@"; then echo "ok   $name"; else echo "FAIL $name"; sed 's/^/    /' "$FAKE/out" 2>/dev/null || true; failures=$((failures + 1)); fi
}

# The fake gh notes each call in $FAKE/calls and answers from the case's $FAKE/answer.sh, in which `limited` refuses as
# GitHub does at the limit (a body on stdout, the reason on stderr) and `first <name>` is true only the first time.
cat > "$FAKE/bin/gh" <<'EOF'
#!/usr/bin/env bash
all=$(printf '%s ' "$@" | tr '\n' ' ')
echo "$all" >> "$FAKE/calls"
limited() { echo '{"message":"API rate limit exceeded"}'; echo "gh: API rate limit exceeded for user ID 1. (HTTP 403)" >&2; exit 1; }
first() { [ ! -e "$FAKE/first.$1" ] && touch "$FAKE/first.$1"; }
if [ "$1 $2" = "api rate_limit" ]; then cat "$FAKE/reset"; exit 0; fi
. "$FAKE/answer.sh"
echo "fake gh: no answer for: $all" >&2
exit 9
EOF
printf '#!/usr/bin/env bash\necho "$1" >> "$FAKE/sleeps"\n' > "$FAKE/bin/sleep"
chmod +x "$FAKE/bin/gh" "$FAKE/bin/sleep"
export PATH="$FAKE/bin:$PATH"
# case_start <seconds until the reset, or 0 when no budget is empty>: a new case; its answers come from stdin.
case_start() {
  rm -f "$FAKE"/first.* "$FAKE/out"
  : > "$FAKE/calls"; : > "$FAKE/sleeps"
  if [ "$1" -eq 0 ]; then echo 0; else echo $(($(date +%s) + $1)); fi > "$FAKE/reset"
  cat > "$FAKE/answer.sh"
}
run() { code=0; "$@" > "$FAKE/out" 2>&1 || code=$?; }
said() { grep -qF -- "$1" "$FAKE/out"; }
last_line() { tail -1 "$FAKE/out" | grep -qF -- "$1"; }
calls() { [ "$(grep -cF -- "$2" "$FAKE/calls")" -eq "$1" ]; } # <times> <text>
exit_is() { [ "$code" -eq "$1" ]; }
slept_about() { awk -v want="$1" '$1 >= want - 30 && $1 <= want + 30 { found = 1 } END { exit !found }' "$FAKE/sleeps"; }
sleeps_are() { [ "$(tr '\n' ' ' < "$FAKE/sleeps")" = "$1 " ]; }
never_slept() { [ ! -s "$FAKE/sleeps" ]; }

# --- The shared functions -----------------------------------------------------------------------------------------------
functions_of() { awk '/^(wait_for_limit|gh_wait)\(\) \{/,/^}/' "$tools/$1"; }
check "the gate and remote-test.sh have the same functions" [ "$(functions_of merge-when-green.sh)" = "$(functions_of remote-test.sh)" ]
check "local-ci.sh has them too" [ "$(functions_of merge-when-green.sh)" = "$(functions_of local-ci.sh)" ]
eval "$(functions_of local-ci.sh)"
declare -F gh_wait wait_for_limit >/dev/null || { echo "test-rate-limit: gh_wait not found in tools/local-ci.sh" >&2; exit 2; }

case_start 600 <<'EOF'
first a && limited
echo answer; exit 0
EOF
run gh_wait 30 api something
check "at the limit it waits until the reset and asks again" slept_about 605
check "it says so" said "GitHub's API limit is used up; waiting until"
check "the refusal's body is not taken for the answer" [ "$(gh_wait 30 api something)" = answer ]
check "and it succeeds" exit_is 0

case_start 2400 <<'EOF'
limited
EOF
run gh_wait 30 api something
check "a reset later than the longest wait is not waited for" never_slept
check "it says so and exits 75" said "too long to wait here"
check "exit 75" exit_is 75
check "it asked only once" calls 1 "api something"

case_start 0 <<'EOF'
limited
EOF
run gh_wait 10 api something
check "with no empty budget it waits longer each time, and not for ever" sleeps_are "60 120 240"
check "and then exits 75" exit_is 75

case_start 600 <<'EOF'
echo "gh: Not Found (HTTP 404)" >&2; exit 4
EOF
run gh_wait 30 api something
check "any other failure is not waited for and keeps its exit code" exit_is 4
check "and its message" said "Not Found"
check "no wait" never_slept

# --- remote-test.sh -----------------------------------------------------------------------------------------------------
# The run: one job queued, then none queued, then the limit, then finished.
remote_answers() { # <conclusion of the test job> <result in its summary>
  cat <<EOF
conclusion=$1 result=$2
EOF
  cat <<'EOF'
case "$all" in
  *refs/heads/gone*) exit 0 ;;
  *"ref(qualifiedName"*) first ref && limited; echo 1111111111111111111111111111111111111111; exit 0 ;;
  "workflow run"*) first dispatch && limited; exit 0 ;;
  *actions/workflows/ci.yml/runs*) echo 77; exit 0 ;;
  *checkSuite*)
    sha=1111111111111111111111111111111111111111
    if first q1; then printf 'QUEUED\t-\t%s\n1\tQUEUED\t-\ttest A.Tests\n' $sha; exit 0; fi
    if first q2; then printf 'IN_PROGRESS\t-\t%s\n1\tIN_PROGRESS\t-\ttest A.Tests\n' $sha; exit 0; fi
    first q3 && limited
    printf 'COMPLETED\t%s\t%s\n1\tCOMPLETED\t%s\ttest A.Tests\n2\tCOMPLETED\tSKIPPED\tweb\n' $conclusion $sha $conclusion; exit 0 ;;
  "run download"*)
    dir=$(echo "$all" | sed -E 's/.* -D ([^ ]+) .*/\1/')
    [ ! -e "$dir/test-results-A.Tests" ] || { echo "file exists" >&2; exit 1; }
    mkdir -p "$dir/test-results-A.Tests"
    first download && limited
    echo "result=$result ran=3 passed=3 failed=0 skipped=0" > "$dir/test-results-A.Tests/summary.txt"; exit 0 ;;
esac
EOF
}
case_start 300 < <(remote_answers SUCCESS passed)
run bash "$tools/remote-test.sh" some/branch A.Tests
check "remote-test: a run passes although the limit came at every step" exit_is 0
check "remote-test: it says that it passed" said "remote-test: PASSED"
check "remote-test: the test job is counted" said "1 of 1 test projects passed; 3 tests ran"
check "remote-test: it waited for each of the four" [ "$(grep -c '^30[0-9]$' "$FAKE/sleeps")" -eq 4 ]
check "remote-test: and said so each time" [ "$(grep -c "GitHub's API limit is used up; waiting" "$FAKE/out")" -eq 4 ]
check "remote-test: 60 seconds while a job is queued, 20 once none is" [ "$(grep -v '^30[0-9]$' "$FAKE/sleeps" | tr '\n' ' ')" = "10 60 20 " ]
check "remote-test: waiting asks only by GraphQL" [ "$(grep -c 'run view\|run list\|/jobs' "$FAKE/calls")" -eq 0 ]
check "remote-test: the run is started once" [ "$(grep -c '^workflow run' "$FAKE/calls")" -eq 2 ] # refused at the limit, then started

case_start 300 < <(remote_answers FAILURE failed)
run bash "$tools/remote-test.sh" some/branch A.Tests
check "remote-test: a failed job fails" exit_is 1
check "remote-test: and is named" said "FAILED (A.Tests)"

case_start 300 < <(remote_answers SUCCESS passed)
run bash "$tools/remote-test.sh" gone
check "remote-test: a branch GitHub does not have is exit 2" exit_is 2

# --- local-ci.sh: the commit status ---------------------------------------------------------------------------------------
eval "$(awk '/^(status|post_status|post_unposted)\(\) \{/,/^}/' "$tools/local-ci.sh")"
declare -F status post_status post_unposted >/dev/null || { echo "test-rate-limit: status not found in tools/local-ci.sh" >&2; exit 2; }
repo=o/r sha=2222222222222222222222222222222222222222 context=local-ci-fast script_id=abc record_status=1 home_dir=$HOME/.newday-ci
unposted=$home_dir/unposted/$sha.$context
posts='case "$all" in *"/statuses/"*) exit 0 ;; esac'

case_start 600 <<< "first a && limited; $posts"
run status success "Local CI fast passed"
check "local-ci: a result waits for the limit and is posted" calls 2 "state=success"
check "local-ci: nothing is kept then" [ ! -e "$unposted" ]

case_start 600 <<< limited
run status pending "Local CI fast running"
check "local-ci: the pending status never holds up the run" never_slept
check "local-ci: nor fails it" exit_is 0
check "local-ci: nor is it kept" [ ! -e "$unposted" ]

case_start 2400 <<< limited
run status success "Local CI fast passed"
check "local-ci: a result that cannot be posted is kept" [ "$(cat "$unposted" 2>/dev/null)" = "$(printf 'success\n[ci abc] Local CI fast passed')" ]
check "local-ci: it says so" said "could not be posted to GitHub"
check "local-ci: the run's own result stands" exit_is 0
run post_unposted
check "local-ci: the next run does not wait to post it" never_slept
check "local-ci: and keeps it" [ -e "$unposted" ]
case_start 0 <<< "$posts"
run post_unposted
check "local-ci: the next run after the reset posts it" calls 1 "statuses/$sha -f context=local-ci-fast -f state=success -f description=[ci abc] Local CI fast passed"
check "local-ci: once" [ ! -e "$unposted" ]

# --- merge-when-green.sh ----------------------------------------------------------------------------------------------------
# A repository with the real gate and a stand-in local-ci.sh; a branch with one code file is PR 5.
git init -q --bare -b main "$tmp/origin.git"
git init -q -b main "$tmp/clone"
cd "$tmp/clone"
git remote add origin "$tmp/origin.git"
mkdir tools
cp "$tools/merge-when-green.sh" tools/
cat > tools/local-ci.sh <<'EOF'
echo ran >> "$FAKE/tests"
. "$FAKE/local-ci.sh"
EOF
git add . && git -C "$tmp/clone" commit -qm main && git push -q origin main
git checkout -qb pr && echo x > code.cs && git add . && git -C "$tmp/clone" commit -qm pr && git push -q origin pr
git checkout -q main
pr_head=$(git rev-parse pr)
ci_id=$(git rev-parse main:tools/local-ci.sh | cut -c1-12)
kept=$HOME/.newday-ci/unposted/$pr_head.local-ci-fast
gate_answers() {
  echo "pr_head=$pr_head"
  cat <<'EOF'
case "$all" in
  *"--json headRefOid"*) first head && [ -e "$FAKE/limit" ] && limited; echo $pr_head; exit 0 ;;
  *"--json labels"*) exit 0 ;;
  *"--json state "*) if [ -e "$FAKE/merged" ]; then echo MERGED; else echo OPEN; fi; exit 0 ;;
  "api repos/"*"/status "*) if [ -e "$FAKE/posted" ]; then echo success; else echo missing; fi; exit 0 ;;
  *"/statuses/"*) touch "$FAKE/posted"; exit 0 ;;
  "pr merge"*) [ -e "$FAKE/limit" ] && first merge && { . "$FAKE/at-merge.sh"; limited; }; touch "$FAKE/merged"; exit 0 ;;
  "pr update-branch"*) echo "fake: behind" >&2; exit 8 ;;
esac
EOF
}
gate() { # <seconds until the reset> <what local CI does>
  rm -f "$FAKE/tests" "$FAKE/merged" "$FAKE/posted" "$FAKE/limit"
  : > "$FAKE/at-merge.sh"
  echo "$2" > "$FAKE/local-ci.sh"
  case_start "$1" < <(gate_answers)
}
tests_ran() { [ "$(cat "$FAKE/tests" 2>/dev/null | wc -l | tr -d ' ')" -eq "$1" ]; }

gate 600 'touch "$FAKE/posted"'
touch "$FAKE/limit"
run bash tools/merge-when-green.sh 5
check "gate: it waits for the limit, tests and merges" said "Merged #5 at $pr_head"
check "gate: exit 0" exit_is 0
check "gate: it said what it waited for" said "GitHub's API limit is used up; waiting until"
check "gate: after a limit at the merge everything is checked again" calls 3 "--json headRefOid"
check "gate: the tests ran once" tests_ran 1

gate 600 'touch "$FAKE/posted"'
touch "$FAKE/limit"
echo 'touch "$FAKE/merged"' > "$FAKE/at-merge.sh"
run bash tools/merge-when-green.sh 5
check "gate: a limit after the merge itself is a merge" said "Merged #5 at $pr_head"
check "gate: and is not tried again" calls 1 "pr merge"

gate 2400 'touch "$FAKE/posted"'
touch "$FAKE/limit"
run bash tools/merge-when-green.sh 5
check "gate: a limit longer than 30 minutes stops it" exit_is 75
check "gate: it says why" said "too long to wait here"
check "gate: and that nothing was merged, in the last line" last_line "merge-when-green: #5 is not merged"
check "gate: nothing was merged" [ ! -e "$FAKE/merged" ]

mkdir -p "$(dirname "$kept")"
gate 0 'touch "$FAKE/posted"'
printf 'success\n[ci %s] Local CI fast passed\n' "$ci_id" > "$kept"
run bash tools/merge-when-green.sh 5
check "gate: a pass that was not posted is posted" said "posting its result"
check "gate: the tests are not run again for it" tests_ran 0
check "gate: and the PR is merged" [ -e "$FAKE/merged" ]
check "gate: the kept result is gone" [ ! -e "$kept" ]

gate 0 'touch "$FAKE/posted"'
printf 'success\n[ci 000000000000] Local CI fast passed\n' > "$kept"
run bash tools/merge-when-green.sh 5
check "gate: a kept pass of another local-ci.sh counts for nothing" tests_ran 1
rm -f "$kept"

gate 0 'touch "$FAKE/posted"'
printf 'failure\n[ci %s] Local CI fast failed\n' "$ci_id" > "$kept"
run bash tools/merge-when-green.sh 5
check "gate: a kept failure is never posted as a pass" tests_ran 1
rm -f "$kept"

gate 0 "printf 'success\n[ci $ci_id] passed\n' > '$kept'"
run bash tools/merge-when-green.sh 5
check "gate: a pass that could not be posted does not merge yet" [ ! -e "$FAKE/merged" ]
check "gate: it says to run the gate again" said "Run the gate again"
run bash tools/merge-when-green.sh 5
check "gate: run again, it merges" [ -e "$FAKE/merged" ]
check "gate: without running the tests again" tests_ran 1

gate 0 'exit 1'
run bash tools/merge-when-green.sh 5
check "gate: failed tests do not merge" [ ! -e "$FAKE/merged" ]
check "gate: and the last line says so" last_line "merge-when-green: #5 is not merged (exit 1)"

if [ "$failures" -eq 0 ]; then echo "test-rate-limit: all passed"; else echo "test-rate-limit: $failures failed"; exit 1; fi
