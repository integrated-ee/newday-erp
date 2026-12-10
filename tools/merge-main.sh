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
# Usage: tools/merge-main.sh <worktree> [--push]
# Needs: .NET 10 SDK, Node 22.15+ (for web/src/api/generated). No Docker: the contract tests need no database.
set -euo pipefail
# Never inherited: with it, the contract tests could not see PostgreSQL-backed behaviour (tools/local-ci.sh --fast).
unset NEWDAY_SKIP_POSTGRES_TESTS
usage="usage: merge-main.sh <worktree> [--push]"
wt="${1:?$usage}"
push=0
case "${2:-}" in
  "") ;;
  --push) push=1 ;;
  *) echo "$usage" >&2; exit 2 ;;
esac
[ $# -le 2 ] || { echo "$usage" >&2; exit 2; }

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
trap 'rm -f "$log"' EXIT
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
git merge --no-ff --no-commit -q origin/main >"$log" 2>&1 || true
git rev-parse -q --verify MERGE_HEAD >/dev/null || { cat "$log" >&2; echo "merge-main: git merge did not start" >&2; exit 1; }

conflicts=$(git -c core.quotePath=false diff --name-only --diff-filter=U)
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
# Paths read NUL-separated, so a name with a space or quote stays one path.
while IFS= read -r -d '' f; do
  echo "$f" | grep -qE "$generated" || continue
  if git cat-file -e "MERGE_HEAD:$f" 2>/dev/null; then
    git checkout -q MERGE_HEAD -- "$f"
  else
    git rm -q -- "$f"
  fi
done < <(git diff -z --name-only --diff-filter=U)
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
  git add -A -- contracts tests/NewDay.Contracts.Tests/Snapshots web/src/api/generated
fi
# The system reference is generated from contracts/ui-metadata.json (#446): always regenerate it, it is cheap.
if [ -f tools/system-docs.py ]; then
  py=$(for c in python3 python py; do command -v "$c" >/dev/null 2>&1 && "$c" -c 'import sys; sys.exit(sys.version_info < (3, 8))' >/dev/null 2>&1 && { echo "$c"; break; }; done)
  [ -n "$py" ] || fail "no Python 3.8+ (python3, python or py) found for tools/system-docs.py"
  quiet "$py" tools/system-docs.py generate || fail "tools/system-docs.py generate failed"
  git add -A -- docs/system/reference
fi

echo "merge-main: building NewDay.slnx (Release, warnings as errors)"
quiet dotnet build NewDay.slnx -c Release -warnaserror || fail "the merged code does not build"

if ! git diff --quiet; then
  echo "merge-main: the build or the generators changed files outside the generated ones:" >&2
  git diff --name-only | sed 's/^/  /' >&2
  fail "check these changes"
fi
[ -z "$(git -c core.quotePath=false diff --name-only --diff-filter=U)" ] || fail "unresolved conflicts remain"

git commit -q --no-edit
echo "merge-main: committed $(git rev-parse --short HEAD) on $branch$([ "$regenerate" -eq 1 ] && echo ', generated files regenerated')"
if [ "$push" -eq 1 ]; then
  git push -q origin "HEAD:refs/heads/$branch" \
    || fail "the merge is committed but the push was refused (the pre-push hook checks docs/system, #446): update the component pages or add a Docs-Not-Needed: trailer, then push"
  echo "merge-main: pushed $branch"
else
  echo "merge-main: not pushed (use --push, or git -C $root push)"
fi
