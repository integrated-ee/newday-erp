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
# It merges the commit that origin/main names after its fetch, also when another worktree's fetch moves origin/main
# meanwhile, with the message git gives a merge of origin/main; PRs are squash-merged, so it never reaches main.
# It never pushes unless --push is given, and never force-pushes.
#
# --no-build does all of the above except the Release build of the solution, for a time when the machine must stay
# quiet (a measurement runs): it still regenerates (the contract tests build their own project), commits the merge and
# says last, in capitals, that the build is still to do. It does not go with --push. A later run with --push finds
# main already merged and builds before it pushes, as it does on every --push.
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
# A merge it did not start (a person's, another agent's) is never taken for its own, committed or aborted. Right before
# git merge runs, also after a wait, no merge may be in progress and nothing uncommitted; after it, MERGE_HEAD must be
# the commit it merges, and it must still be before each later git command that writes the index; the commit must
# have it as its second parent. Otherwise the script stops there and leaves the worktree as it is. It aborts only the
# MERGE_HEAD that git 2.43 leaves when git merge cannot take index.lock, and says so: while the lock is free, and
# again after any wait, that MERGE_HEAD must be the commit it merges, with no file unmerged and nothing staged.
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
# Stops when something is uncommitted: at the start, and again right before git merge runs.
uncommitted() {
  if ! git diff --quiet || ! git diff --cached --quiet; then
    echo "merge-main: $root has uncommitted changes; commit or stash them first" >&2
    exit 1
  fi
}
uncommitted
# Stops, touching nothing, when a merge is in progress that this script did not start ($1: its MERGE_HEAD).
not_ours() {
  echo "merge-main: a merge that this script did not start is in progress in $root (MERGE_HEAD $1); it is left as it is: finish it or 'git -C $root merge --abort', then run this again" >&2
  exit 1
}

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
# lock_stuck. Right before each try, while the lock is free, it runs $guard (a function that stops the script when the
# worktree is no longer as this script left it). Messages are read in English (LC_ALL=C). Returns 1, with git's output
# in $log, for any other failure.
guard=""
git_index() {
  local since=""
  while :; do
    if [ ! -e "$lock" ]; then
      [ -z "$guard" ] || "$guard"
      if LC_ALL=C git "$@" </dev/null >"$log" 2>&1; then return 0; fi
      grep -qE 'index\.lock|Unable to write index' "$log" || return 1
      # Another git command took the lock first.
      if [ "$1" = merge ] && git rev-parse -q --verify MERGE_HEAD >/dev/null; then
        undo_stray_merge
      fi
    fi
    lock_pause "$1"
  done
}
# One step of a wait for index.lock: says so the first time, stops after $lock_wait s ($1: the git command waiting;
# $since: the caller's start of the wait, empty before the first step).
lock_pause() {
  if [ -z "$since" ]; then
    since=$SECONDS
    echo "merge-main: another git command holds $lock; git $1 waits for it (at most $lock_wait s)" >&2
  fi
  [ $((SECONDS - since)) -lt "$lock_wait" ] || lock_stuck "$1"
  sleep 0.2
}
# git 2.43 answers a merge that cannot take index.lock with "Unable to write index", exit 1 and a MERGE_HEAD without
# having merged anything (2.50 refuses outright). That MERGE_HEAD is undone with git merge --abort, but only when it can
# be nothing else, checked while the lock is free and again after any wait: it names $main_sha, no file is unmerged
# and nothing is staged. Anything else is a merge that this script did not start, which it leaves as it is.
undo_stray_merge() {
  local since="" head
  while :; do
    if [ ! -e "$lock" ]; then
      head=$(git rev-parse -q --verify MERGE_HEAD || true)
      [ -n "$head" ] || return 0
      if [ "$head" != "$main_sha" ] || [ -n "$(git ls-files -u)" ] || ! git diff-index --cached --quiet HEAD --; then
        not_ours "$head"
      fi
      echo "merge-main: git merge could not take index.lock and left a MERGE_HEAD without merging anything (git 2.43 does); undoing that with git merge --abort" >&2
      if LC_ALL=C git merge --abort </dev/null >"$log" 2>&1; then return 0; fi
      grep -q 'index\.lock' "$log" || { tail -n 20 "$log" >&2; echo "merge-main: git merge --abort failed in $root" >&2; exit 1; }
    fi
    lock_pause "merge --abort"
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
# The commit merged from here on; origin/main itself can move meanwhile (a fetch in another worktree of the clone).
main_sha=$(git rev-parse origin/main)
if git merge-base --is-ancestor "$main_sha" HEAD; then
  echo "merge-main: $branch already contains origin/main (${main_sha:0:12})"
  if [ "$push" -eq 1 ]; then
    # A run with --no-build may have made that merge: it is built before it is pushed, as a merge before its commit.
    echo "merge-main: building NewDay.slnx before the push (Release, warnings as errors)"
    quiet dotnet build NewDay.slnx -c Release -warnaserror || { echo "merge-main: $branch does not build; not pushed" >&2; exit 1; }
    git push -q origin "HEAD:refs/heads/$branch"
    echo "merge-main: pushed $branch"
  fi
  exit 0
fi
base=$(git merge-base HEAD "$main_sha")
ours_generated=$(git -c core.quotePath=false diff --name-only "$base" HEAD | grep -E "$generated" || true)
theirs_generated=$(git -c core.quotePath=false diff --name-only "$base" "$main_sha" | grep -E "$generated" || true)

echo "merge-main: merging origin/main (${main_sha:0:12}) into $branch"
# Right before each try of git merge, also after a wait: still no merge in progress and nothing uncommitted.
ready_to_merge() {
  local head
  head=$(git rev-parse -q --verify MERGE_HEAD || true)
  [ -z "$head" ] || not_ours "$head"
  uncommitted
}
# The pinned commit, with the message a merge of origin/main gets. Exit code 1 with a MERGE_HEAD is a merge with
# conflicts; without one, the merge did not start. A MERGE_HEAD that names anything but $main_sha is someone else's.
guard=ready_to_merge
git_index merge --no-ff --no-commit -q -m "Merge remote-tracking branch 'origin/main' into $branch" "$main_sha" || true
merge_head=$(git rev-parse -q --verify MERGE_HEAD || true)
[ -n "$merge_head" ] || { cat "$log" >&2; echo "merge-main: git merge did not start" >&2; exit 1; }
[ "$merge_head" = "$main_sha" ] || not_ours "$merge_head"
# From here on every git command that writes the index first checks that the merge in progress is still this one.
ours_merge() {
  local head
  head=$(git rev-parse -q --verify MERGE_HEAD || true)
  [ "$head" != "$main_sha" ] || return 0
  [ -n "$head" ] || { echo "merge-main: the merge of origin/main is no longer in progress in $root: another git command committed or aborted it. Stopped; see 'git -C $root log -1'" >&2; exit 1; }
  not_ours "$head"
}
guard=ours_merge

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
  if git cat-file -e "$main_sha:$f" 2>/dev/null; then
    git_index checkout -q "$main_sha" -- "$f" || { tail -n 20 "$log" >&2; fail "git checkout of main's side of $f failed"; }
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
# The guard ran right before git commit; another git command could still have changed the merge in the moment between.
if [ "$(git rev-parse -q --verify HEAD^2 || true)" != "$main_sha" ]; then
  echo "merge-main: the commit just made, $(git rev-parse --short HEAD), does not merge origin/main (${main_sha:0:12}): another git command changed the merge in progress in $root just before it. Not pushed; check it with 'git -C $root show HEAD'" >&2
  exit 1
fi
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
