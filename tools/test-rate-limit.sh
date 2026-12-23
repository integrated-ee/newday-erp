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
# grep is the real one, but cannot count while $FAKE/no-count exists (a here-string that a full disk has no room for).
printf '#!/usr/bin/env bash\nif [ -e "$FAKE/no-count" ] && [ "$1" = -c ]; then exit 1; fi\nexec %s "$@"\n' "$(command -v grep)" > "$FAKE/bin/grep"
chmod +x "$FAKE/bin/gh" "$FAKE/bin/sleep" "$FAKE/bin/grep"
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
not_said() { ! said "$1"; }
last_line() { tail -1 "$FAKE/out" | grep -qF -- "$1"; }
calls() { [ "$(grep -cF -- "$2" "$FAKE/calls")" -eq "$1" ]; } # <times> <text>
exit_is() { [ "$code" -eq "$1" ]; }
slept_about() { awk -v want="$1" '$1 >= want - 30 && $1 <= want + 30 { found = 1 } END { exit !found }' "$FAKE/sleeps"; }
sleeps_are() { [ "$(tr '\n' ' ' < "$FAKE/sleeps")" = "$1 " ]; }
never_slept() { [ ! -s "$FAKE/sleeps" ]; }

# --- The shared functions -----------------------------------------------------------------------------------------------
functions_of() { awk '/^(wait_for_limit|gh_wait)\(\) \{/,/^}/' "$tools/$1"; }
check "the gate and remote-test.sh have the same functions" [ "$(functions_of merge-when-green.sh)" = "$(functions_of remote-test.sh)" ]
kept_functions_of() { awk '/^(posted_statuses|may_post_kept)\(\) \{/,/^}/' "$tools/$1"; }
check "the gate and local-ci.sh judge a kept result alike" [ "$(kept_functions_of merge-when-green.sh)" = "$(kept_functions_of local-ci.sh)" ]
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
remote_answers() { # <conclusion of the run> <of its test job> <result in the summary, or none> [<number of jobs GitHub names>]
  echo "conclusion=$1 job=$2 result=$3 listed=${4:-2}"
  cat <<'EOF'
sha=1111111111111111111111111111111111111111
case "$all" in
  *refs/heads/gone*) exit 0 ;;
  *refs/heads/odd*) echo "not a commit"; exit 0 ;;
  *"ref(qualifiedName"*) first ref && limited; echo $sha; exit 0 ;;
  "workflow run"*) first dispatch && limited; exit 0 ;;
  *actions/workflows/ci.yml/runs*) echo 77; exit 0 ;;
  *checkSuite*)
    if first q1; then printf 'QUEUED\t-\t%s\t1\n1\tQUEUED\t-\ttest A.Tests\n' $sha; exit 0; fi
    if first q2; then printf 'IN_PROGRESS\t-\t%s\t1\n1\tIN_PROGRESS\t-\ttest A.Tests\n' $sha; exit 0; fi
    first q3 && limited
    printf 'COMPLETED\t%s\t%s\t%s\n1\tCOMPLETED\t%s\ttest A.Tests\n2\tCOMPLETED\tSKIPPED\tweb\n' $conclusion $sha $listed $job; exit 0 ;;
  "run download"*)
    dir=$(echo "$all" | sed -E 's/.* -D ([^ ]+) .*/\1/')
    [ ! -e "$dir/test-results-A.Tests" ] || { echo "file exists" >&2; exit 1; }
    mkdir -p "$dir/test-results-A.Tests"
    first download && limited
    [ $result = none ] || echo "result=$result ran=3 passed=3 failed=0 skipped=0" > "$dir/test-results-A.Tests/summary.txt"
    exit 0 ;;
  "run view"*--log-failed*) printf 'job\tstep\tthe end of the log\n'; exit 0 ;;
esac
EOF
}
case_start 300 < <(remote_answers SUCCESS SUCCESS passed)
run bash "$tools/remote-test.sh" some/branch A.Tests
check "remote-test: a run passes although the limit came at every step" exit_is 0
check "remote-test: it says that it passed" said "remote-test: PASSED"
check "remote-test: the test job is counted" said "1 of 1 test projects passed; 3 tests ran"
check "remote-test: it waited for each of the four" [ "$(grep -c '^30[0-9]$' "$FAKE/sleeps")" -eq 4 ]
check "remote-test: and said so each time" [ "$(grep -c "GitHub's API limit is used up; waiting" "$FAKE/out")" -eq 4 ]
check "remote-test: 60 seconds while a job is queued, 20 once none is" [ "$(grep -v '^30[0-9]$' "$FAKE/sleeps" | tr '\n' ' ')" = "10 60 20 " ]
check "remote-test: waiting asks only by GraphQL" [ "$(grep -c 'run view\|run list\|/jobs' "$FAKE/calls")" -eq 0 ]
check "remote-test: the run is started once" [ "$(grep -c '^workflow run' "$FAKE/calls")" -eq 2 ] # refused at the limit, then started

remote_fails() { # <name> <remote_answers arguments>...
  local name=$1
  shift
  case_start 300 < <(remote_answers "$@")
  run bash "$tools/remote-test.sh" some/branch A.Tests
  check "remote-test: $name fails" exit_is 1
  check "remote-test: $name never says that it passed" not_said "PASSED"
}
remote_fails "a failed test job" FAILURE FAILURE failed
check "remote-test: and the job is named" said "FAILED (A.Tests)"
remote_fails "a run that failed although its jobs passed" FAILURE SUCCESS passed
remote_fails "a job that failed although its tests passed" SUCCESS FAILURE passed
remote_fails "a job that passed although its summary says failed" SUCCESS SUCCESS failed
remote_fails "a test job without a summary" SUCCESS SUCCESS none
remote_fails "a run with more jobs than were read" SUCCESS SUCCESS passed 101
remote_fails "a run whose number of jobs is no number" SUCCESS SUCCESS passed none

case_start 300 < <(remote_answers SUCCESS SUCCESS passed)
run bash "$tools/remote-test.sh" odd
check "remote-test: an answer that is no commit starts no run" calls 0 "workflow run"
check "remote-test: and fails" exit_is 1
case_start 300 < <(remote_answers SUCCESS SUCCESS passed)
run bash "$tools/remote-test.sh" gone
check "remote-test: a branch GitHub does not have is exit 2" exit_is 2

# --- local-ci.sh: the commit status ---------------------------------------------------------------------------------------
eval "$(awk '/^(status|post_status|post_unposted|posted_statuses|may_post_kept)\(\) \{/,/^}/' "$tools/local-ci.sh")"
declare -F status post_status post_unposted >/dev/null || { echo "test-rate-limit: status not found in tools/local-ci.sh" >&2; exit 2; }
repo=o/r sha=2222222222222222222222222222222222222222 context=local-ci-fast script_id=abc record_status=1 home_dir=$HOME/.newday-ci
unposted=$home_dir/unposted/$sha.$context
posts='case "$all" in *"/status "*) cat "$FAKE/statuses"; exit 0 ;; *"/statuses/"*) exit 0 ;; esac'
: > "$FAKE/statuses"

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

# What GitHub already has decides whether a kept success is posted.
kept_is() { # <posted|dropped> <name> <GitHub's line for the context>
  printf 'success\n[ci abc] Local CI fast passed\n' > "$unposted"
  case_start 0 <<< "$posts"
  printf '%b' "$3" > "$FAKE/statuses"
  run post_unposted
  check "local-ci: a kept success is $1 $2" calls "$([ "$1" = posted ] && echo 1 || echo 0)" "/statuses/"
  check "local-ci: and is gone then ($2)" [ ! -e "$unposted" ]
}
kept_is posted "where GitHub has nothing" ''
kept_is posted "where the run is pending" 'local-ci-fast\tpending\t[ci abc] running\n'
kept_is posted "where another script's success is" 'local-ci-fast\tsuccess\t[ci def] passed\n'
kept_is posted "beside a failure of the other context" 'local-ci\tfailure\t[ci abc] failed\n'
kept_is dropped "where the same script's success is" 'local-ci-fast\tsuccess\t[ci abc] passed\n'
kept_is dropped "where GitHub has a failure" 'local-ci-fast\tfailure\t[ci abc] failed\n'
kept_is dropped "where GitHub has a failure of another script" 'local-ci-fast\tfailure\t[ci def] failed\n'

: > "$FAKE/statuses"
printf 'failure\n[ci abc] Local CI failed\n' > "$home_dir/unposted/0000000000000000000000000000000000000000.local-ci"
printf 'failure\n[ci abc] Local CI failed\n' > "$home_dir/unposted/$sha.local-ci"
case_start 0 <<< 'case "$all" in *statuses/000000*) echo "gh: No commit found (HTTP 422)" >&2; exit 1 ;; *"/statuses/"*) exit 0 ;; esac'
run post_unposted
check "local-ci: a result that cannot be posted does not hold up the next" [ ! -e "$home_dir/unposted/$sha.local-ci" ]
check "local-ci: and is kept" [ -e "$home_dir/unposted/0000000000000000000000000000000000000000.local-ci" ]
printf 'failure\n[ci abc] Local CI failed\n' > "$home_dir/unposted/$sha.local-ci"
case_start 600 <<< limited
run post_unposted
check "local-ci: at the limit it stops at the first" calls 1 "/statuses/"
rm -f "$home_dir"/unposted/*

# --- merge-when-green.sh ----------------------------------------------------------------------------------------------------
# A repository with the real gate and a stand-in local-ci.sh. Every case has its own PR 5: a branch from main.
git init -q --bare -b main "$tmp/origin.git"
git init -q -b main "$tmp/clone"
cd "$tmp/clone"
git remote add origin "$tmp/origin.git"
mkdir -p tools tests docs/specs
cp "$tools/merge-when-green.sh" tools/
cat > tools/local-ci.sh <<'EOF'
commit=$2
echo ran >> "$FAKE/tests"
passes() { # as the real one: its own status on GitHub, and no result kept
  { grep -v '^local-ci-fast' "$FAKE/statuses" || true; printf 'local-ci-fast\tsuccess\t[ci %s] passed\n' "$(git rev-parse main:tools/local-ci.sh | cut -c1-12)"; } > "$FAKE/new"
  mv "$FAKE/new" "$FAKE/statuses"
  rm -f "$HOME/.newday-ci/unposted/$commit.local-ci-fast"
}
. "$FAKE/local-ci.sh"
EOF
echo test > tests/Approved.cs
commit() { git add -A && git -C "$tmp/clone" commit -qm "$1"; }
commit main && git push -q origin main
base=$(git rev-parse main)
ci_id=$(git rev-parse main:tools/local-ci.sh | cut -c1-12)
success="local-ci-fast\tsuccess\t[ci $ci_id] passed\n"
gate_answers() {
  echo "pr_head=$pr_head"
  cat <<'EOF'
fail() { echo "gh: Server Error (HTTP 500)" >&2; exit 1; }
trouble() { if [ -e "$FAKE/limit.$1" ] && first "limit.$1"; then limited; elif [ -e "$FAKE/error.$1" ]; then fail; fi; }
case "$all" in
  *"--json headRefOid,labels"*) trouble again; cat "$FAKE/head"; cat "$FAKE/labels"; exit 0 ;;
  *"--json headRefOid "*) trouble head; cat "$FAKE/head"; exit 0 ;;
  *"--json labels"*) trouble labels; cat "$FAKE/labels"; exit 0 ;;
  *"--json state "*) trouble state; if [ -e "$FAKE/merged" ]; then echo MERGED; else echo OPEN; fi; exit 0 ;;
  "api repos/"*"/status "*) trouble status; cat "$FAKE/statuses"; exit 0 ;;
  *"/statuses/"*)
    printf '%s\t%s\t%s\n' "$(echo "$all" | sed -E 's/.* context=([a-z-]+) .*/\1/')" "$(echo "$all" | sed -E 's/.* state=([a-z]+) .*/\1/')" "$(echo "$all" | sed -E 's/.* description=(.*) $/\1/')" >> "$FAKE/statuses"; exit 0 ;;
  "pr merge"*)
    if [ -e "$FAKE/limit.merge" ] && first merge; then . "$FAKE/at-merge.sh"; limited; fi
    if [ -e "$FAKE/error.merge" ]; then . "$FAKE/at-merge.sh"; echo "failed to delete local branch pr" >&2; exit 1; fi
    touch "$FAKE/merged"; exit 0 ;;
  "pr update-branch"*) touch "$FAKE/updated"; echo "fake: conflicts" >&2; exit 8 ;;
  "pr edit"*) exit 0 ;;
esac
EOF
}
# gate <seconds until the reset> <what local CI does> [<file of the PR>...]: a new PR 5 (code.cs unless files are named)
gate() {
  local reset=$1 ci=$2 f
  shift 2
  rm -f "$FAKE"/{tests,merged,updated,statuses,labels,head} "$FAKE"/limit.* "$FAKE"/error.*
  : > "$FAKE/at-merge.sh"; : > "$FAKE/statuses"; : > "$FAKE/labels"
  echo "$ci" > "$FAKE/local-ci.sh"
  git push -qf origin "$base:refs/heads/main"
  git checkout -q --detach "$base" && git branch -qf main "$base"
  for f in "${@:-code.cs}"; do mkdir -p "$(dirname "$f")"; echo "x$reset" >> "$f"; done
  ${bulk:-true}
  commit pr
  pr_head=$(git rev-parse HEAD)
  git push -qf origin HEAD:refs/heads/pr
  git checkout -q main
  echo "$pr_head" > "$FAKE/head"
  kept=$HOME/.newday-ci/unposted/$pr_head
  mkdir -p "$HOME/.newday-ci/unposted"; rm -f "$HOME"/.newday-ci/unposted/*
  case_start "$reset" < <(gate_answers)
}
keep() { printf '%s\n[ci %s] Local CI result\n' "$2" "${3:-$ci_id}" > "$kept.$1"; } # <context> <result> [<script id>]
tests_ran() { [ "$(cat "$FAKE/tests" 2>/dev/null | wc -l | tr -d ' ')" -eq "$1" ]; }
merges() { run bash tools/merge-when-green.sh 5; check "gate: $1" [ -e "$FAKE/merged" ]; }
refuses() { # <name> <the reason it must give>
  run bash tools/merge-when-green.sh 5
  check "gate: $1" [ ! -e "$FAKE/merged" ]
  check "gate: $1: it says why" said "$2"
  check "gate: $1: the last line says that it did not merge" last_line "merge-when-green: #5 is not merged"
}

gate 600 passes
merges "a PR whose tests pass is merged"
check "gate: exit 0" exit_is 0
check "gate: it merges exactly the head it checked, squashed" calls 1 "pr merge 5 -R integrated-ee/newday-erp --squash --delete-branch --match-head-commit $pr_head "
check "gate: the tests ran once" tests_ran 1

gate 0 'exit 1'
refuses "failed tests do not merge" "Local CI is failure"
gate 0 'true'
refuses "local CI that ends well without a status does not merge" "Local CI is missing"
gate 0 passes
touch "$FAKE/error.status"
refuses "a status question that fails does not merge" "HTTP 500"
gate 0 'exit 1'
printf 'local-ci-fast\tsuccess\t[ci 000000000000] passed\n' > "$FAKE/statuses"
refuses "a success of another local-ci.sh does not count" "local CI is unverified"
gate 0 passes
printf "local-ci\tfailure\t[ci 000000000000] failed\n$success" > "$FAKE/statuses"
refuses "a failed full run blocks, whatever the fast run says" "local CI is failure"
gate 0 passes
echo "no commit" > "$FAKE/head"
refuses "an answer that is no commit does not merge" "named no head commit"

# Protected paths and approved tests.
gate 0 passes docs/specs/new.md
refuses "a protected path without the label is refused" "changes protected paths"
check "gate: with exit 2" exit_is 2
check "gate: it asks for the label" calls 1 "--add-label needs-villem"
gate 0 passes docs/specs/new.md
echo villem-approved > "$FAKE/labels"
merges "with the label it is merged"
gate 0 passes docs/specs/new.md
echo not-villem-approved > "$FAKE/labels"
refuses "another label is not the label" "changes protected paths"
gate 0 passes docs/specs/new.md
touch "$FAKE/error.labels"
refuses "a labels question that fails is not an approval" "HTTP 500"
check "gate: it stops at that question" calls 1 "--json labels"
check "gate: before it asks for the status" calls 0 "/status "
gate 600 passes docs/specs/new.md
touch "$FAKE/limit.labels"
refuses "nor is one that met the limit" "changes protected paths"
gate 0 passes tests/Approved.cs
refuses "a changed approved test without the label is refused" "changes approved tests"
gate 0 passes tests/New.cs
merges "a new test needs no label"

gate 0 passes docs/specs/new.md
touch "$FAKE/no-count"
refuses "a list of files that cannot be read is no list without protected paths" "could not be read"
rm "$FAKE/no-count"

# The gate itself must be main's (#459).
gate 0 passes
echo "# changed" >> tools/merge-when-green.sh
refuses "a changed copy of the gate refuses to run" "is not origin/main's"
check "gate: before it asks GitHub anything" calls 0 ""
git checkout -q -- tools/merge-when-green.sh

# Lists of more than 64 KB, what matters first (a pipe into grep -q would lose it).
many() { local i; mkdir -p zz/a-folder-with-a-long-name; for i in $(seq 1 3000); do : > "zz/a-folder-with-a-long-name/file-number-$i.md"; done; }
bulk=many
gate 0 passes docs/specs/new.md
refuses "a protected path before 3,000 other files is refused" "changes protected paths"
gate 0 passes A.cs
merges "a code file before 3,000 documents is merged"
check "gate: after its tests" tests_ran 1
gate 0 passes 'A"quote.md'
refuses "a file name the gate cannot check, before 3,000 others, is refused" "cannot check it"
bulk=true

# What changes while the tests run.
move_main='git -C "$FAKE/../clone" push -q origin "$(git -C "$FAKE/../clone" commit-tree -p main -m moved main^{tree})":refs/heads/main'
gate 0 "passes; $move_main"
refuses "main moved while the tests ran: not merged as it is" "main moved while"
check "gate: the branch is brought up to date instead" [ -e "$FAKE/updated" ]
gate 0 'passes; echo 3333333333333333333333333333333333333333 > "$FAKE/head"'
refuses "a new head while the tests ran is not merged" "another head or other labels"
gate 0 'passes; : > "$FAKE/labels"' docs/specs/new.md A.cs
echo villem-approved > "$FAKE/labels"
refuses "the label taken away while the tests ran: not merged" "changes protected paths"
check "gate: refused for the label" exit_is 2
gate 0 passes
touch "$FAKE/error.again"
refuses "the last look before the merge fails: not merged" "HTTP 500"

# The API limit.
gate 600 passes
touch "$FAKE/limit.head" "$FAKE/limit.status" "$FAKE/limit.labels" "$FAKE/limit.again" "$FAKE/limit.merge"
merges "it waits for the limit at every question and merges"
check "gate: it said what it waited for" said "GitHub's API limit is used up; waiting until"
check "gate: after a limit at the merge everything is checked again" calls 3 "--json labels"
check "gate: the tests ran once all the same" tests_ran 1

gate 600 passes
touch "$FAKE/limit.merge"
echo "$move_main" > "$FAKE/at-merge.sh"
refuses "main moved during a wait at the merge: not merged as it is" "is behind main"

gate 600 passes
touch "$FAKE/limit.merge"
echo 'touch "$FAKE/merged"' > "$FAKE/at-merge.sh"
merges "a limit after the merge itself is a merge"
check "gate: it says so" said "Merged #5 at $pr_head"
check "gate: and it is not tried again" calls 1 "pr merge"

# Any other error of the merge command: the state of the PR decides.
gate 0 passes
touch "$FAKE/error.merge"
echo 'touch "$FAKE/merged"' > "$FAKE/at-merge.sh"
merges "an error after the merge itself, at the deletion of the branch, is a merge"
check "gate: with exit 0" exit_is 0
check "gate: it says so" last_line "Merged #5 at $pr_head"
check "gate: and shows the error" said "failed to delete local branch"
check "gate: it is not tried again" calls 1 "pr merge"
gate 0 passes
touch "$FAKE/error.merge"
refuses "an error at the merge that leaves the PR open is no merge" "failed to delete local branch"
check "gate: it is not tried again" calls 1 "pr merge"
gate 0 passes
touch "$FAKE/error.merge" "$FAKE/error.state"
refuses "nor is one after which GitHub does not answer" "did not say whether #5 is merged"

gate 2400 passes
touch "$FAKE/limit.head"
refuses "a limit longer than 30 minutes stops it" "too long to wait here"
check "gate: with exit 75" exit_is 75
check "gate: it says why" said "too long to wait here"

# Results kept on this machine.
for context in local-ci-fast local-ci; do
  gate 0 passes
  keep $context success
  merges "a kept pass of $context is enough"
  check "gate: it is posted under its own name" calls 1 "-f state=success -f context=$context -f description=[ci $ci_id] Local CI result"
  check "gate: the tests are not run again for it" tests_ran 0
  check "gate: the kept result is gone" [ ! -e "$kept.$context" ]
done
gate 0 passes
keep local-ci-fast success 000000000000
merges "a kept pass of another local-ci.sh counts for nothing"
check "gate: it is not posted" calls 0 "/statuses/"
check "gate: the tests run" tests_ran 1
gate 0 'exit 1'
keep local-ci-fast success
printf 'local-ci-fast\tfailure\t[ci x] failed\n' > "$FAKE/statuses"
refuses "a kept pass never goes over a failure on GitHub" "local CI is failure"
check "gate: it is not posted" calls 0 "/statuses/"
gate 0 'exit 1'
keep local-ci-fast failure
refuses "a kept failure is no pass" "Local CI is failure"
gate 0 passes
keep local-ci failure
printf "$success" > "$FAKE/statuses"
refuses "a kept failure of the full run blocks a passed fast run" "The full local CI failed"
gate 0 'passes; printf "failure\n[ci x] failed\n" > "$HOME/.newday-ci/unposted/$2.local-ci"'
refuses "also one that came while the tests ran" "The full local CI failed"

gate 0 'printf "success\n[ci %s] passed\n" "$(git rev-parse main:tools/local-ci.sh | cut -c1-12)" > "$HOME/.newday-ci/unposted/$2.local-ci-fast"'
refuses "a pass that could not be posted does not merge yet" "could not be posted"
check "gate: it says to run the gate again" said "Run the gate again"
merges "run again, it merges"
check "gate: without running the tests again" tests_ran 1

if [ "$failures" -eq 0 ]; then echo "test-rate-limit: all passed"; else echo "test-rate-limit: $failures failed"; exit 1; fi
