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
# Usage: tools/merge-when-green.sh <pr-number>
set -euo pipefail
ci_script=""
trap '[ -z "$ci_script" ] || rm -f "$ci_script"' EXIT
pr="${1:?usage: merge-when-green.sh <pr-number>}"
repo="integrated-ee/newday-erp"
protected='^(docs/specs/|docs/design/[^/]+\.md$|CLAUDE\.md$|\.claude/agents/|\.github/|tools/merge-when-green\.sh$)'

for attempt in 1 2 3; do
  git fetch -q origin main
  main_sha=$(git rev-parse origin/main)
  # The gate itself must be origin/main's (#459): a stale copy would apply old rules, such as trusting any success.
  if [ "$(git hash-object "$0")" != "$(git rev-parse "$main_sha:tools/merge-when-green.sh")" ]; then
    echo "This merge-when-green.sh is not origin/main's ($main_sha). Update the main checkout (git pull) and run it from there." >&2
    exit 1
  fi
  head_sha=$(gh pr view "$pr" -R "$repo" --json headRefOid --jq .headRefOid)
  git fetch -q origin "$head_sha" 2>/dev/null || git fetch -q origin "pull/$pr/head"
  # The files this PR changes, read from the exact head commit that will be merged (#389): not `gh pr diff`, which
  # GitHub refuses over 300 files, nor the files API, which stops at 3000 and can change between the check and the
  # merge. main...head diffs from the merge base, so it is the PR's own changes also while the branch is behind; the
  # checks run before the branch is updated, so an unapproved PR is refused without being pushed to. --no-renames lists
  # a rename as a deletion and an addition, so renaming an approved test or a protected file counts as changing it.
  # Paths are printed as they are (core.quotePath=false); a path git still quotes (a quote, backslash, tab or newline
  # in its name) cannot be matched reliably, so such a PR is refused.
  files=$(git -c core.quotePath=false diff --name-only --no-renames "$main_sha...$head_sha")
  if echo "$files" | grep -q '^"'; then
    echo "#$pr changes a file whose name has a quote, backslash, tab or newline; the gate cannot check it. Rename it." >&2
    exit 2
  fi
  labels=$(gh pr view "$pr" -R "$repo" --json labels --jq '.labels[].name')
  if echo "$files" | grep -qE "$protected" && ! echo "$labels" | grep -qx 'villem-approved'; then
    echo "#$pr changes protected paths (specs, design doc, CLAUDE.md, agents, CI, this gate) and needs the villem-approved label." >&2
    gh pr edit "$pr" -R "$repo" --add-label needs-villem >/dev/null
    exit 2
  fi
  # Approved tests are locked: a PR may add tests, but changing or deleting a test file that is
  # already on main (outside spikes/) needs Villem's label, so code is never "fixed" by editing tests.
  changed_tests=""
  while IFS= read -r f; do
    [ -n "$f" ] || continue
    if git cat-file -e "$main_sha:$f" 2>/dev/null; then changed_tests="$changed_tests $f"; fi
  done < <(echo "$files" | grep -E '(^|/)tests/' | grep -v '^spikes/' || true)
  if [ -n "$changed_tests" ] && ! echo "$labels" | grep -qx 'villem-approved'; then
    echo "#$pr changes approved tests:$changed_tests — needs the villem-approved label." >&2
    gh pr edit "$pr" -R "$repo" --add-label needs-villem >/dev/null
    exit 2
  fi

  if ! git merge-base --is-ancestor "$main_sha" "$head_sha"; then
    echo "#$pr is behind main; updating the branch and re-running CI."
    gh pr update-branch "$pr" -R "$repo"
    sleep 15
    continue
  fi

  if echo "$files" | grep -qvE '^docs/|\.md$'; then
    # CI runs locally (tools/local-ci.sh; Villem, 2 Dec 2026: no GitHub Actions during development).
    # The head commit needs a `local-ci-fast` or `local-ci` success status (Villem, 3 Dec 2026, #422: the PR
    # gate is fast CI, full CI runs on main per batch); without one, run fast local CI on it now.
    # The combined status gives the latest state per context; the status list can lag behind a
    # status just posted, so after a run the state is read again for up to a minute.
    # A success counts only when origin/main's current local-ci.sh posted it (its blob id in the description,
    # #459): a status from a stale or modified copy of the script, or from before #455, is ignored and CI runs again.
    ci_id=$(git rev-parse "$main_sha:tools/local-ci.sh" | cut -c1-12)
    ci_state() {
      gh api "repos/$repo/commits/$head_sha/status" \
        --jq '[.statuses[] | select(.context == "local-ci-fast" or .context == "local-ci")] as $ci
          | if any($ci[]; .context == "local-ci" and (.state == "failure" or .state == "error")) then "failure"
            elif any($ci[]; .state == "success" and ((.description // "") | startswith("[ci '"$ci_id"']"))) then "success"
            else ($ci[0].state // "missing") | if . == "success" then "unverified" else . end end'
    }
    state=$(ci_state)
    if [ "$state" != "success" ]; then
      echo "#$pr: local CI is $state on $head_sha; running tools/local-ci.sh --fast."
      # origin/main's own local-ci.sh, as main-ci.sh does: never a stale copy in the checkout this gate runs from
      # (#459: an old, broken local-ci.sh in the checkout passed a PR without running any test).
      ci_script=$(mktemp "${TMPDIR:-/tmp}/gate-local-ci.XXXXXX")
      git -C "$(dirname "$0")/.." show "$main_sha:tools/local-ci.sh" > "$ci_script"
      if (cd "$(dirname "$0")/.." && bash "$ci_script" --fast "$head_sha"); then
        # The run passed: wait until GitHub shows its success (the read can lag behind the post).
        for i in $(seq 1 6); do
          state=$(ci_state)
          [ "$state" = "success" ] && break
          [ "$i" -lt 6 ] && sleep 10
        done
      else
        state=failure
      fi
    fi
    if [ "$state" != "success" ]; then
      echo "Local CI is $state on #$pr ($head_sha); not merging. Log: ~/.newday-ci/$head_sha.fast.log (full: $head_sha.log)" >&2
      exit 1
    fi
  fi
  gh pr merge "$pr" -R "$repo" --squash --delete-branch --match-head-commit "$head_sha"
  echo "Merged #$pr at $head_sha"
  exit 0
done
echo "#$pr kept falling behind main; try again." >&2
exit 1
