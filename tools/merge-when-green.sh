#!/usr/bin/env bash
# The merge gate (GitHub's free plan has no branch protection for private repos).
# Merges a PR only when:
#   1. the branch contains the latest main (otherwise it updates the branch and runs CI again),
#   2. local CI (tools/local-ci.sh) passed on the head commit: a `local-ci-fast` or `local-ci` success status
#      (docs-only PRs need none); GitHub Actions do not run during development (Villem, 2 Dec 2026). The PR gate
#      is fast CI; full CI runs on main once per batch (tools/main-ci.sh; Villem, 3 Dec 2026, #422),
#   3. PRs touching protected paths carry the `villem-approved` label (only Villem adds it),
#   4. the head commit did not change between the checks and the merge: the protected-path and approved-test
#      checks read the files from that exact commit (git diff), so a PR of any size is checked whole (#389).
# When GitHub's hourly API limit is used up it says so and waits for the reset, 30 minutes at most per question (#966).
# A gate that does not merge always says so in its last line.
# Usage: tools/merge-when-green.sh <pr-number>
set -euo pipefail
pr="${1:?usage: merge-when-green.sh <pr-number>}"
ci_script=""
merge_errors=$(mktemp "${TMPDIR:-/tmp}/gate-merge.XXXXXX")
finish() {
  local code=$?
  rm -f "$merge_errors" ${ci_script:+"$ci_script"}
  [ "$code" -eq 0 ] || echo "merge-when-green: #$pr is not merged (exit $code)" >&2
}
trap finish EXIT
repo="integrated-ee/newday-erp"
protected='^(docs/specs/|docs/design/[^/]+\.md$|CLAUDE\.md$|\.claude/agents/|\.github/|tools/merge-when-green\.sh$)'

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

# count_of <list> <grep argument>...: how many lines of the list match. It fails when they could not be counted, for example
# on a full disk (bash writes a here-string to a file): that must stop the gate, never read as "none".
count_of() {
  local list=$1 n
  shift
  n=$(grep -c "$@" <<< "$list" || true)
  [ -n "$n" ] || { echo "The changed files of #$pr could not be read; not merging." >&2; return 1; }
  echo "$n"
}

for attempt in 1 2 3; do
  git fetch -q origin main
  main_sha=$(git rev-parse origin/main)
  # The gate itself must be origin/main's (#459): a stale copy would apply old rules, such as trusting any success.
  if [ "$(git hash-object "$0")" != "$(git rev-parse "$main_sha:tools/merge-when-green.sh")" ]; then
    echo "This merge-when-green.sh is not origin/main's ($main_sha). Update the main checkout (git pull) and run it from there." >&2
    exit 1
  fi
  head_sha=$(gh_wait 30 pr view "$pr" -R "$repo" --json headRefOid --jq .headRefOid)
  [[ "$head_sha" =~ ^[0-9a-f]{40}$ ]] || { echo "GitHub named no head commit of #$pr: '$head_sha'" >&2; exit 1; }
  git fetch -q origin "$head_sha" 2>/dev/null || git fetch -q origin "pull/$pr/head"
  # The files this PR changes, read from the exact head commit that will be merged (#389): not `gh pr diff`, which
  # GitHub refuses over 300 files, nor the files API, which stops at 3000 and can change between the check and the
  # merge. main...head diffs from the merge base, so it is the PR's own changes also while the branch is behind; the
  # checks run before the branch is updated, so an unapproved PR is refused without being pushed to. --no-renames lists
  # a rename as a deletion and an addition, so renaming an approved test or a protected file counts as changing it.
  # Paths are printed as they are (core.quotePath=false); a path git still quotes (a quote, backslash, tab or newline
  # in its name) cannot be matched reliably, so such a PR is refused.
  files=$(git -c core.quotePath=false diff --name-only --no-renames "$main_sha...$head_sha")
  # The list goes to grep as a here-string, never through a pipe to grep -q: that stops at the first match, and with a list of more
  # than about 64 KB the writer then fails, which pipefail would turn into "no match" (review of #970).
  quoted=$(count_of "$files" '^"')
  if [ "$quoted" -gt 0 ]; then
    echo "#$pr changes a file whose name has a quote, backslash, tab or newline; the gate cannot check it. Rename it." >&2
    exit 2
  fi
  labels=$(gh_wait 30 pr view "$pr" -R "$repo" --json labels --jq '.labels[].name')
  guarded=$(count_of "$files" -E "$protected")
  if [ "$guarded" -gt 0 ] && ! grep -qx 'villem-approved' <<< "$labels"; then
    echo "#$pr changes protected paths (specs, design doc, CLAUDE.md, agents, CI, this gate) and needs the villem-approved label." >&2
    gh pr edit "$pr" -R "$repo" --add-label needs-villem >/dev/null || echo "The label needs-villem could not be added to #$pr." >&2
    exit 2
  fi
  # Approved tests are locked: a PR may add tests, but changing or deleting a test file that is
  # already on main (outside spikes/) needs Villem's label, so code is never "fixed" by editing tests.
  changed_tests=""
  while IFS= read -r f; do
    case "$f" in spikes/*) continue ;; tests/*|*/tests/*) ;; *) continue ;; esac
    if git cat-file -e "$main_sha:$f" 2>/dev/null; then changed_tests="$changed_tests $f"; fi
  done <<< "$files" || { echo "The changed files of #$pr could not be read; not merging." >&2; exit 1; }
  if [ -n "$changed_tests" ] && ! grep -qx 'villem-approved' <<< "$labels"; then
    echo "#$pr changes approved tests:$changed_tests — needs the villem-approved label." >&2
    gh pr edit "$pr" -R "$repo" --add-label needs-villem >/dev/null || echo "The label needs-villem could not be added to #$pr." >&2
    exit 2
  fi

  if ! git merge-base --is-ancestor "$main_sha" "$head_sha"; then
    echo "#$pr is behind main; updating the branch and re-running CI."
    gh_wait 30 pr update-branch "$pr" -R "$repo"
    sleep 15
    continue
  fi

  # A full run that failed on this commit blocks the merge also while its result waits on this machine to be posted.
  kept_failure() {
    [ "$(sed -n 1p "$HOME/.newday-ci/unposted/$head_sha.local-ci" 2>/dev/null)" = failure ] || return 1
    echo "The full local CI failed on #$pr ($head_sha), a result not yet on GitHub; not merging. Log: ~/.newday-ci/$head_sha.log" >&2
  }
  code_files=$(count_of "$files" -vE '^docs/|\.md$')
  if [ "$code_files" -gt 0 ]; then
    if kept_failure; then exit 1; fi
    # CI runs locally (tools/local-ci.sh; Villem, 2 Dec 2026: no GitHub Actions during development).
    # The head commit needs a `local-ci-fast` or `local-ci` success status (Villem, 3 Dec 2026, #422: the PR
    # gate is fast CI, full CI runs on main per batch); without one, run fast local CI on it now.
    # The combined status gives the latest state per context; the status list can lag behind a
    # status just posted, so after a run the state is read again for up to a minute.
    # A success counts only when origin/main's current local-ci.sh posted it (its blob id in the description,
    # #459): a status from a stale or modified copy of the script, or from before #455, is ignored and CI runs again.
    ci_id=$(git rev-parse "$main_sha:tools/local-ci.sh" | cut -c1-12)
    ci_state() {
      local lines
      lines=$(posted_statuses 30 "$head_sha") || return
      awk -F '\t' -v tag="[ci $ci_id]" '$1 == "" { next } first == "" { first = $2 }
        $1 == "local-ci" && ($2 == "failure" || $2 == "error") { failed = 1 }
        $2 == "success" && index($3, tag) == 1 { passed = 1 }
        END {
          if (failed) print "failure"
          else if (passed) print "success"
          else if (first == "") print "missing"
          else if (first == "success") print "unverified"
          else print first
        }' <<< "$lines"
    }
    # Waits until GitHub shows the success just posted (the read can lag behind the post).
    await_success() {
      local i
      for i in 1 2 3 4 5 6; do
        state=$(ci_state)
        [ "$state" = "success" ] && break
        [ "$i" -lt 6 ] && sleep 10
      done
      return 0
    }
    state=$(ci_state)
    # A pass that local-ci.sh could not post (#966) is posted now; the tests are not run again for it.
    if [ "$state" != "success" ]; then
      lines=$(posted_statuses 30 "$head_sha")
      for context in local-ci-fast local-ci; do
        unposted="$HOME/.newday-ci/unposted/$head_sha.$context"
        if [ "$(sed -n 1p "$unposted" 2>/dev/null)" = success ] && [[ "$(sed -n 2p "$unposted")" == "[ci $ci_id]"* ]] \
          && may_post_kept "$lines" "$context" "[ci $ci_id]"; then
          echo "#$pr: $context passed on $head_sha earlier; posting its result."
          gh_wait 30 api -X POST "repos/$repo/statuses/$head_sha" -f state=success -f context="$context" -f description="$(sed -n 2p "$unposted")" >/dev/null
          rm -f "$unposted"
          await_success
          break
        fi
      done
    fi
    if [ "$state" != "success" ]; then
      echo "#$pr: local CI is $state on $head_sha; running tools/local-ci.sh --fast."
      # origin/main's own local-ci.sh, as main-ci.sh does: never a stale copy in the checkout this gate runs from
      # (#459: an old, broken local-ci.sh in the checkout passed a PR without running any test).
      ci_script=$(mktemp "${TMPDIR:-/tmp}/gate-local-ci.XXXXXX")
      git -C "$(dirname "$0")/.." show "$main_sha:tools/local-ci.sh" > "$ci_script"
      if (cd "$(dirname "$0")/.." && bash "$ci_script" --fast "$head_sha"); then
        if [ -f "$HOME/.newday-ci/unposted/$head_sha.local-ci-fast" ]; then
          echo "#$pr: local CI passed on $head_sha, but its result could not be posted to GitHub. Run the gate again: it posts the result and does not run the tests again." >&2
          exit 1
        fi
        await_success
      else
        state=failure
      fi
    fi
    if [ "$state" != "success" ]; then
      echo "Local CI is $state on #$pr ($head_sha); not merging. Log: ~/.newday-ci/$head_sha.fast.log (full: $head_sha.log)" >&2
      exit 1
    fi
  fi
  # The checks above can be old by now: CI takes a quarter of an hour, and a wait for the API limit half an hour. When the
  # head, the labels or main changed since, everything is checked again. Main is read last, right before the merge.
  now=$(gh_wait 30 pr view "$pr" -R "$repo" --json headRefOid,labels --jq '.headRefOid, .labels[].name')
  if [ "$now" != "$head_sha${labels:+$'\n'$labels}" ]; then
    echo "#$pr has another head or other labels than when the gate checked it; checking again."
    continue
  fi
  git fetch -q origin main
  if [ "$(git rev-parse origin/main)" != "$main_sha" ]; then
    echo "main moved while #$pr was checked; checking again."
    continue
  fi
  if kept_failure; then exit 1; fi
  if ! gh pr merge "$pr" -R "$repo" --squash --delete-branch --match-head-commit "$head_sha" 2>"$merge_errors"; then
    cat "$merge_errors" >&2
    limited=no
    if grep -qi 'rate limit' "$merge_errors"; then
      limited=yes limit_waited=0 limit_pause=60
      wait_for_limit 30
    fi
    # gh can also fail after the merge, at the deletion of the branch: at the limit, or because a worktree holds the branch.
    # So the state of the PR decides. If a wait for the limit did not end in a merge, main may have moved meanwhile, so
    # everything is checked again.
    merged=$(gh_wait 30 pr view "$pr" -R "$repo" --json state --jq .state) || echo "GitHub did not say whether #$pr is merged; look there." >&2
    if [ "$merged" != MERGED ]; then
      if [ "$limited" = yes ]; then continue; fi
      exit 1
    fi
  fi
  echo "Merged #$pr at $head_sha"
  exit 0
done
echo "#$pr kept falling behind main, or the API limit came back; try again." >&2
exit 1
