#!/usr/bin/env bash
# Brings a branch up to date with main: merges origin/main into the branch checked out in <worktree> (#422).
#
# Every merge to main used to make open PRs conflict in the generated contract files (contracts/*.json start with
# a "version": "sha256:..." that changes with every contract change). This script resolves exactly those conflicts:
#   - conflicts only in generated files: takes main's side, regenerates every generated file from the merged code
#     (NEWDAY_UPDATE_CONTRACTS=1 on the drift tests, then `npm run contracts:generate`), checks that a second
#     contract run is clean, builds the solution (Release, warnings as errors) and commits the merge;
#   - a conflict in any other file: lists the files and stops with the merge in progress (resolve it, or
#     `git -C <worktree> merge --abort`);
#   - a merge without conflicts is built (and regenerated when both sides changed generated files) before it is
#     committed, so a semantic conflict shows up here and not 30 minutes later in local CI.
# The generated files (keep this list in step with .gitattributes):
#   contracts/openapi.json, contracts/mcp-tools.json, contracts/ui-metadata.json  (tests/NewDay.Contracts.Tests)
#   tests/NewDay.Contracts.Tests/Snapshots/**                                     (the same tests, toy module)
#   web/src/api/generated/**                                                      (web/scripts/generate-contracts.mjs)
#   docs/system/reference/**                                                      (tools/system-docs.py generate, #446)
# .gitattributes gives them merge=binary (git's built-in driver, no local config needed): git never writes conflict
# markers into them, it keeps the branch's side and reports the conflict, and this script replaces it with main's.
#
# The merge commit's message is git's default; PRs are squash-merged, so it never reaches main.
# It never pushes unless --push is given, and never force-pushes.
#
# --no-build does all of the above except the Release build of the solution, for a time when the machine must stay
# quiet (a measurement runs): it still regenerates (the contract tests build their own project), commits the merge and
# says last, in capitals, that the build is still to do. It does not go with --push: build first, then push.
#
# index.lock (#892). The script never runs a git command beside another: it reads the conflicted files with
# git diff-files, which never writes the index, all of them before it changes the first. It used to read them with
# the porcelain git diff through a pipe while the loop ran git checkout on each name; that git diff prints the names
# and then refreshes the index under index.lock (diff.autoRefreshIndex), which during a merge=binary conflict it always
# does, so a checkout that came quickly enough failed with "index.lock': File exists" (#890, #888). Each git command
# here that writes the index (merge, checkout, rm, add, commit) waits while another git command holds index.lock (an
# editor waiting for a commit message, an IDE, another agent) and then runs, for at most MERGE_MAIN_LOCK_WAIT seconds
# (default 60); then it stops and names the lock. It never removes a lock: one that a stopped git left behind is for
# a person to remove, once they know that no git command runs in the worktree.
#
# Usage: tools/merge-main.sh <worktree> [--push | --no-build]
# Needs: .NET 10 SDK, Node 22.15+ (for web/src/api/generated). No Docker: the contract tests need no database.
# Checked by tools/test-merge-main.sh (no .NET, Node or network needed).
set -euo pipefail
# Never inherited: with it, the contract tests could not see PostgreSQL-backed behaviour (tools/local-ci.sh --fast).
unset NEWDAY_SKIP_POSTGRES_TESTS
usage="usage: merge-main.sh <worktree> [--push | --no-build]"
wt="${1:?$usage}"
shift
push=0 build=1
for arg in "$@"; do
  case "$arg" in
    --push) push=1 ;;
    --no-build) build=0 ;;
    *) echo "$usage" >&2; exit 2 ;;
  esac
done
if [ "$push" -eq 1 ] && [ "$build" -eq 0 ]; then
  echo "merge-main: --no-build does not go with --push: build the merge first, then push" >&2
  exit 2
fi
lock_wait="${MERGE_MAIN_LOCK_WAIT:-60}"
case "$lock_wait" in
  ''|*[!0-9]*) echo "merge-main: MERGE_MAIN_LOCK_WAIT must be a whole number of seconds, not '$lock_wait'" >&2; exit 2 ;;
esac

generated='^(contracts/(openapi|mcp-tools|ui-metadata)\.json|tests/NewDay\.Contracts\.Tests/Snapshots/.+|web/src/api/generated/.+|docs/system/reference/.+)$'

# As in local-ci.sh: test executables must find the .NET that builds, not another install a profile points at.
case "$(uname -s)" in
  MINGW*|MSYS*|CYGWIN*) ;;
  *)
    dotnet_root=$(dotnet --list-sdks | tail -1 | sed -nE 's/.*\[(.*)\/sdk\]$/\1/p')
    [ -x "$dotnet_root/dotnet" ] || { echo "merge-main: cannot find the .NET root from 'dotnet --list-sdks'" >&2; exit 1; }
    unset DOTNET_ROOT_ARM64 DOTNET_ROOT_X64
    export DOTNET_ROOT="$dotnet_root"
    ;;
esac
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

cd "$wt"
root=$(git rev-parse --show-toplevel)
cd "$root"
branch=$(git symbolic-ref --quiet --short HEAD) || { echo "merge-main: $root is not on a branch" >&2; exit 1; }
case "$branch" in main|master) echo "merge-main: $root is on $branch; run it on a feature branch" >&2; exit 1 ;; esac
if git rev-parse -q --verify MERGE_HEAD >/dev/null; then
  echo "merge-main: a merge is already in progress in $root; finish it or run 'git -C $root merge --abort'" >&2
  exit 1
fi
if ! git diff --quiet || ! git diff --cached --quiet; then
  echo "merge-main: $root has uncommitted changes; commit or stash them first" >&2
  exit 1
fi

log=$(mktemp "${TMPDIR:-/tmp}/merge-main.XXXXXX")
unmerged="$log.unmerged"
trap 'rm -f "$log" "$unmerged"' EXIT
# Runs a command with its output in $log; on failure shows the end of it. Exit codes are never read through a pipe.
quiet() {
  if "$@" >"$log" 2>&1; then return 0; fi
  tail -n 40 "$log" >&2
  return 1
}
fail() {
  echo "merge-main: $1" >&2
  echo "merge-main: the merge is still in progress in $root; fix it and commit, or 'git -C $root merge --abort'" >&2
  exit 1
}

# This worktree's index lock (a linked worktree has its own); git gives it relative to $root or absolute.
lock="$(git rev-parse --git-path index).lock"
case "$lock" in /*|[A-Za-z]:[\\/]*) ;; *) lock="$root/$lock" ;; esac
# Runs a git command that writes the index (merge, checkout, rm, add, commit) with its output in $log and no stdin.
# Such a command stops at once when index.lock exists ("Unable to create '.../index.lock': File exists", or for merge
# "Unable to write index"); it takes the lock before it changes anything, so it changed nothing and can run again.
# So while another git command holds the lock this waits and runs it again, for at most $lock_wait seconds; then
# lock_stuck. Messages are read in English (LC_ALL=C). Returns 1, with git's output in $log, for any other failure.
git_index() {
  local since=""
  while :; do
    if [ ! -e "$lock" ]; then
      if LC_ALL=C git "$@" </dev/null >"$log" 2>&1; then return 0; fi
      grep -qE 'index\.lock|Unable to write index' "$log" || return 1
      # Another git command took the lock first. git 2.43 then still says "Automatic merge failed" and leaves a
      # MERGE_HEAD behind without merging anything (2.50 does not): undo that before trying again, never commit it.
      if [ "$1" = merge ] && [ "${2:-}" != --abort ] && git rev-parse -q --verify MERGE_HEAD >/dev/null; then
        git_index merge --abort || {
          tail -n 20 "$log" >&2
          echo "merge-main: git merge could not write the index and left a MERGE_HEAD in $root without merging; 'git -C $root merge --abort' removes it" >&2
          exit 1
        }
      fi
    fi
    if [ -z "$since" ]; then
      since=$SECONDS
      echo "merge-main: another git command holds $lock; git $1 waits for it (at most $lock_wait s)" >&2
    fi
    [ $((SECONDS - since)) -lt "$lock_wait" ] || lock_stuck "$1"
    sleep 0.2
  done
}
# Stops when index.lock has not gone in time. Never removes it: it may belong to a git command that still runs.
lock_stuck() {
  if [ -e "$lock" ]; then
    echo "merge-main: $lock is still there after $lock_wait s, so git $1 cannot run. Another git command is still" >&2
    echo "  running in $root (an editor waiting for a commit message, an IDE, another agent's git), or one stopped" >&2
    echo "  without removing it. This script never removes the lock: remove it yourself only once you know that no" >&2
    echo "  git command runs there. MERGE_MAIN_LOCK_WAIT=<seconds> waits longer." >&2
  else
    tail -n 20 "$log" >&2
    echo "merge-main: git $1 kept failing on index.lock for $lock_wait s" >&2
  fi
  if git rev-parse -q --verify MERGE_HEAD >/dev/null; then
    echo "merge-main: the merge is in progress in $root; once the lock is gone, finish it and commit, or 'git -C $root merge --abort'" >&2
  fi
  exit 1
}

git fetch -q origin main
main_sha=$(git rev-parse origin/main)
if git merge-base --is-ancestor "$main_sha" HEAD; then
  echo "merge-main: $branch already contains origin/main (${main_sha:0:12})"
  if [ "$push" -eq 1 ]; then git push -q origin "HEAD:refs/heads/$branch"; fi
  exit 0
fi
base=$(git merge-base HEAD "$main_sha")
ours_generated=$(git -c core.quotePath=false diff --name-only "$base" HEAD | grep -E "$generated" || true)
theirs_generated=$(git -c core.quotePath=false diff --name-only "$base" "$main_sha" | grep -E "$generated" || true)

echo "merge-main: merging origin/main (${main_sha:0:12}) into $branch"
# Exit code 1 with a MERGE_HEAD is a merge with conflicts; without one, the merge did not start.
git_index merge --no-ff --no-commit -q origin/main || true
git rev-parse -q --verify MERGE_HEAD >/dev/null || { cat "$log" >&2; echo "merge-main: git merge did not start" >&2; exit 1; }

# The conflicts are read with git diff-files, which never writes the index (see index.lock above).
conflicts=$(git -c core.quotePath=false diff-files --name-only --diff-filter=U)
other=$(echo "$conflicts" | grep -vE "$generated" | grep -v '^$' || true)
if [ -n "$other" ]; then
  echo "merge-main: conflicts outside the generated files; resolve them by hand:" >&2
  echo "$other" | sed 's/^/  /' >&2
  gen=$(echo "$conflicts" | grep -E "$generated" || true)
  if [ -n "$gen" ]; then
    echo "  (also generated, rerun the regeneration after resolving: $(echo $gen))" >&2
  fi
  echo "merge-main: the merge is left in progress in $root ('git -C $root merge --abort' undoes it)" >&2
  exit 1
fi

gen_conflicts=$(echo "$conflicts" | grep -E "$generated" || true)
# All conflicted paths are read into a file before the first one is changed, so no git command runs beside another
# (#892); NUL-separated, so a name with a space or quote stays one path.
git diff-files -z --name-only --diff-filter=U >"$unmerged"
while IFS= read -r -d '' f; do
  printf '%s\n' "$f" | grep -qE "$generated" || continue
  if git cat-file -e "MERGE_HEAD:$f" 2>/dev/null; then
    git_index checkout -q MERGE_HEAD -- "$f" || { tail -n 20 "$log" >&2; fail "git checkout of main's side of $f failed"; }
  else
    git_index rm -q -- "$f" || { tail -n 20 "$log" >&2; fail "git rm of $f (main deleted it) failed"; }
  fi
done <"$unmerged"
[ -z "$gen_conflicts" ] || echo "merge-main: took main's side of $(echo "$gen_conflicts" | tr '\n' ' ')"

regenerate=0
[ -n "$gen_conflicts" ] && regenerate=1
[ -n "$ours_generated" ] && [ -n "$theirs_generated" ] && regenerate=1

if [ "$regenerate" -eq 1 ]; then
  drift='FullyQualifiedName~NewDay.Contracts.Tests.ContractDriftTests'
  echo "merge-main: regenerating contracts/ and the toy snapshots (NEWDAY_UPDATE_CONTRACTS=1)"
  quiet env NEWDAY_UPDATE_CONTRACTS=1 dotnet test tests/NewDay.Contracts.Tests -c Release --filter "$drift" \
    || fail "the contract tests did not build or run on the merged code"
  echo "merge-main: checking that a second contract run is clean"
  quiet dotnet test tests/NewDay.Contracts.Tests -c Release --no-build --filter "$drift" \
    || fail "the second contract run is not clean: the generator is not deterministic, or the merged code is broken"
  grep -qE 'Passed: +[1-9]' "$log" || { tail -n 20 "$log" >&2; fail "the drift tests did not run (filter $drift matched nothing?)"; }

  echo "merge-main: regenerating web/src/api/generated (npm run contracts:generate)"
  # node_modules must match the merged package-lock.json: install when it is missing or the merge changed the lock.
  if [ ! -d web/node_modules ] || ! git diff --cached --quiet HEAD -- web/package-lock.json; then
    (cd web && quiet npm ci --no-audit --no-fund) || fail "npm ci failed in web/"
  fi
  (cd web && quiet npm run contracts:generate && quiet npm run contracts:check) || fail "web contract generation failed"
  git_index add -A -- contracts tests/NewDay.Contracts.Tests/Snapshots web/src/api/generated \
    || { tail -n 20 "$log" >&2; fail "git add of the regenerated files failed"; }
fi
# The system reference is generated from contracts/ui-metadata.json (#446): always regenerate it, it is cheap.
if [ -f tools/system-docs.py ]; then
  py=$(for c in python3 python py; do command -v "$c" >/dev/null 2>&1 && "$c" -c 'import sys; sys.exit(sys.version_info < (3, 8))' >/dev/null 2>&1 && { echo "$c"; break; }; done)
  [ -n "$py" ] || fail "no Python 3.8+ (python3, python or py) found for tools/system-docs.py"
  quiet "$py" tools/system-docs.py generate || fail "tools/system-docs.py generate failed"
  git_index add -A -- docs/system/reference || { tail -n 20 "$log" >&2; fail "git add of docs/system/reference failed"; }
fi

if [ "$build" -eq 1 ]; then
  echo "merge-main: building NewDay.slnx (Release, warnings as errors)"
  quiet dotnet build NewDay.slnx -c Release -warnaserror || fail "the merged code does not build"
else
  echo "merge-main: skipping the Release build of NewDay.slnx (--no-build)"
fi

if ! git diff --quiet; then
  echo "merge-main: the build or the generators changed files outside the generated ones:" >&2
  git diff --name-only | sed 's/^/  /' >&2
  fail "check these changes"
fi
[ -z "$(git -c core.quotePath=false diff-files --name-only --diff-filter=U)" ] || fail "unresolved conflicts remain"

git_index commit -q --no-edit || { tail -n 20 "$log" >&2; fail "git commit failed"; }
echo "merge-main: committed $(git rev-parse --short HEAD) on $branch$([ "$regenerate" -eq 1 ] && echo ', generated files regenerated')"
if [ "$build" -eq 0 ]; then
  echo "merge-main: NOT BUILT: --no-build skipped the Release build, so the build is still to do. Before pushing, run"
  echo "merge-main:   dotnet build NewDay.slnx -c Release -warnaserror"
  echo "merge-main: in $root and fix what it finds. Not pushed."
elif [ "$push" -eq 1 ]; then
  git push -q origin "HEAD:refs/heads/$branch" \
    || fail "the merge is committed but the push was refused (the pre-push hook checks docs/system, #446): update the component pages or add a Docs-Not-Needed: trailer, then push"
  echo "merge-main: pushed $branch"
else
  echo "merge-main: not pushed (use --push, or git -C $root push)"
fi
