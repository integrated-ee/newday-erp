#!/usr/bin/env bash
# Checks tools/merge-main.sh (#422, #892) on throwaway repositories: a bare origin whose main changed src/b.txt and a
# clone on the branch "feature" that changed src/a.txt, both with every generated file regenerated, so that all of
# them conflict as contracts/ did on #888 and #904. The clone has this repository's .gitattributes (merge=binary). Fake
# dotnet, npm and python3 come first on PATH: the fake contract tests "regenerate" contracts/ from src/, the fake web
# and reference generators follow from that, the fake build only records that it ran. No .NET, Node, network or user
# git settings are used; git and bash (3.2 or later) are.
#   1. Only generated files conflict, and git's own index refresh is slow: the script takes main's side of them,
#      regenerates them from the merged sources, builds and commits the merge, and no git command of its own meets
#      index.lock. The slow refresh is real git: 64 MB dated in the future stay "racily clean", so every refresh
#      hashes them again while it holds index.lock. Before #892 the porcelain git diff that fed the loop over the
#      conflicts did such a refresh after printing the names, beside the loop's git checkout, which then failed with
#      "index.lock': File exists"; in the repository the refresh is shorter, so it failed only sometimes.
#   2. index.lock is there when the script starts (another git command runs) and goes 2 s later: git merge waits.
#   3. Another git command takes index.lock just as git merge starts and lets go right after (a fake git stands
#      between): the merge is tried again and goes through. git 2.43 (as in the dotnet/sdk:10.0 image) says
#      "Unable to write index" there, exits 1 and leaves a MERGE_HEAD without having merged anything, which the
#      script before #892 took for a merge and committed without main's changes; 2.50 refuses the merge outright.
#      The script undoes that MERGE_HEAD with git merge --abort and says so; when git left none, it aborts nothing.
#   4. Another git command takes index.lock while the contracts regenerate and lets go 2 s later: git add waits.
#   5. index.lock stays: with MERGE_MAIN_LOCK_WAIT=2 the script stops after 2 s with the merge in progress, names
#      the lock and leaves it where it is.
#   6. --no-build: merges, regenerates and commits, does not build, and says last that the build is still to do.
#      --no-build --push is refused before anything runs.
#   7. main deleted a toy snapshot that its generator no longer writes and that the branch changed: it is removed
#      (git rm); a generated file with a space in its name is taken from main.
#   8. A conflict outside the generated files: listed, the merge left in progress, nothing regenerated or built.
#   9. A person's merge of another branch lands while git merge waits for index.lock (it is made under the lock with
#      its own index, which then takes the place of the worktree's): the script stops, says that a merge it did not
#      start is in progress, and leaves that merge as it is. The script before this check took it for its own merge
#      of main, committed it and exited 0.
#  10. git merge loses index.lock to a person's git merge (a fake git stands between): of another branch, or of the
#      same main commit with the conflicts resolved, so that only the staged files tell it from git 2.43's MERGE_HEAD.
#      The script never aborts it: it stops and says so. The script before this check aborted it with
#      git merge --abort, which throws away what the merge staged, and committed its own merge.
#  11. --no-build, then a run with --push: main is already merged, so that run builds before it pushes, and does not
#      push when the build fails. Before this check it pushed the merge unbuilt.
# Run from a clone: bash tools/test-merge-main.sh [merge-main.sh to check, default tools/merge-main.sh]
# (an older copy, e.g. git show <commit>:tools/merge-main.sh > /some/file, shows how that version fared).
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
repo=$(pwd)
target=${1:-tools/merge-main.sh}
case "$target" in /*|[A-Za-z]:[\\/]*) ;; *) target="$repo/$target" ;; esac
[ -f "$target" ] || { echo "test-merge-main: $target not found" >&2; exit 2; }

tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
failures=0

# The sandboxes see neither this clone's nor the user's git settings, hooks or environment.
unset GIT_DIR GIT_WORK_TREE GIT_INDEX_FILE GIT_COMMON_DIR GIT_OBJECT_DIRECTORY GIT_ALTERNATE_OBJECT_DIRECTORIES
unset MERGE_MAIN_LOCK_WAIT NEWDAY_UPDATE_CONTRACTS
mkdir -p "$tmp/home"
: > "$tmp/home/.gitconfig"
export HOME="$tmp/home" XDG_CONFIG_HOME="$tmp/home/.config" GIT_CONFIG_GLOBAL="$tmp/home/.gitconfig" GIT_CONFIG_NOSYSTEM=1
export GIT_AUTHOR_NAME=test GIT_AUTHOR_EMAIL=test@example.invalid GIT_COMMITTER_NAME=test GIT_COMMITTER_EMAIL=test@example.invalid
export GIT_TERMINAL_PROMPT=0

# What the generators make of the sources, run in a clone's root. Shared by the fakes and the checks.
export FAKE_LIB="$tmp/generators.sh"
cat > "$FAKE_LIB" <<'EOF'
toy=tests/NewDay.Contracts.Tests/Snapshots/toy
render_contract() { echo "$1 of:"; cat src/*.txt; }
render_toy() { echo "toy $1"; }
render_web() { echo "// from contracts/openapi.json"; cat contracts/openapi.json; }
render_reference() { echo "# Commands"; cat contracts/ui-metadata.json; }
write_contracts() {
  local c
  for c in openapi ui-metadata mcp-tools; do render_contract "$c" > "contracts/$c.json"; render_toy "$c" > "$toy/$c.json"; done
}
write_web() { render_web > web/src/api/generated/openapi.ts; }
write_reference() { render_reference > docs/system/reference/commands.md; }
EOF

bin="$tmp/bin"
mkdir -p "$bin"
# dotnet: --list-sdks for the script's .NET root; the contract drift tests write contracts/ from src/ and the toy
# snapshots, as the real ones do (NEWDAY_UPDATE_CONTRACTS=1), or check them; FAKE_HOLD_LOCK=<seconds>|stay makes the writing run take index.lock as
# another git command would, and let go after that many seconds or never; the build records that it ran and fails
# when FAKE_BUILD_FAIL is set.
cat > "$bin/dotnet" <<'EOF'
#!/usr/bin/env bash
set -euo pipefail
. "$FAKE_LIB"
echo "dotnet $*" >> "$FAKE_CALLS"
case "${1:-}" in
  --list-sdks) echo "10.0.100 [$(cd "$(dirname "$0")" && pwd)/sdk]" ;;
  test)
    if [ "${NEWDAY_UPDATE_CONTRACTS:-}" = 1 ]; then
      write_contracts
      if [ -n "${FAKE_HOLD_LOCK:-}" ]; then
        lock="$(git rev-parse --git-path index).lock"
        : > "$lock"
        if [ "$FAKE_HOLD_LOCK" != stay ]; then (sleep "$FAKE_HOLD_LOCK"; rm -f "$lock") > /dev/null 2>&1 < /dev/null & fi
      fi
    else
      for c in openapi ui-metadata mcp-tools; do
        [ "$(render_contract "$c")" = "$(cat "contracts/$c.json")" ] || { echo "Failed: 1 (contracts/$c.json)"; exit 1; }
        [ "$(render_toy "$c")" = "$(cat "$toy/$c.json")" ] || { echo "Failed: 1 ($toy/$c.json)"; exit 1; }
      done
    fi
    echo "Passed: 3" ;;
  build)
    [ -z "${FAKE_BUILD_FAIL:-}" ] || { echo "error CS0001: the fake build fails"; exit 1; }
    echo "Build succeeded." ;;
  *) echo "fake dotnet: unexpected: $*" >&2; exit 2 ;;
esac
EOF
# npm, run in web/: ci, contracts:generate (from contracts/openapi.json) and contracts:check.
cat > "$bin/npm" <<'EOF'
#!/usr/bin/env bash
set -euo pipefail
. "$FAKE_LIB"
echo "npm $*" >> "$FAKE_CALLS"
cd ..
case "$*" in
  "ci --no-audit --no-fund") mkdir -p web/node_modules ;;
  "run contracts:generate") write_web ;;
  "run contracts:check") [ "$(render_web)" = "$(cat web/src/api/generated/openapi.ts)" ] ;;
  *) echo "fake npm: unexpected: $*" >&2; exit 2 ;;
esac
EOF
# python3: passes the script's version check; tools/system-docs.py generate writes the reference from ui-metadata.json.
cat > "$bin/python3" <<'EOF'
#!/usr/bin/env bash
set -euo pipefail
. "$FAKE_LIB"
case "${1:-}" in
  -c) exit 0 ;;
  tools/system-docs.py) echo "python3 $*" >> "$FAKE_CALLS"; [ "${2:-}" = generate ]; write_reference ;;
  *) echo "fake python3: unexpected: $*" >&2; exit 2 ;;
esac
EOF
chmod +x "$bin/dotnet" "$bin/npm" "$bin/python3"
# shellcheck source=/dev/null
. "$FAKE_LIB"

# new_sandbox <dir> [<base step> <main step> <feature step>]: <dir>/origin.git and <dir>/wt as described above. Each
# step is a command run in the clone's root before that commit is regenerated and made.
new_sandbox() {
  local d=$1 base_step=${2:-:} main_step=${3:-:} feature_step=${4:-:}
  mkdir -p "$d"
  : > "$d/calls"
  git init -q --bare -b main "$d/origin.git"
  git init -q -b start "$d/wt"
  (
    cd "$d/wt"
    git remote add origin "$d/origin.git"
    cp "$repo/.gitattributes" .gitattributes
    printf 'node_modules/\n' > .gitignore
    mkdir -p src contracts tools web/src/api/generated docs/system/reference tests/NewDay.Contracts.Tests/Snapshots/toy
    echo '<Solution />' > NewDay.slnx
    echo '# stands in for the reference generator' > tools/system-docs.py
    echo '{}' > web/package-lock.json
    echo 'a: first' > src/a.txt
    echo 'b: first' > src/b.txt
    $base_step
    write_contracts; write_web; write_reference
    git add -A; git commit -q -m base
    git checkout -q -b upstream
    echo 'b: main' > src/b.txt
    $main_step
    write_contracts; write_web; write_reference
    git add -A; git commit -q -m "main changes b"
    git push -q origin upstream:main
    git checkout -q -b feature start
    echo 'a: feature' > src/a.txt
    $feature_step
    write_contracts; write_web; write_reference
    git add -A; git commit -q -m "feature changes a"
    git branch -q -D upstream start
  )
}
# lock_of <clone>: the clone's index lock.
lock_of() {
  local p
  p=$(git -C "$1" rev-parse --git-path index)
  case "$p" in /*|[A-Za-z]:[\\/]*) echo "$p.lock" ;; *) echo "$1/$p.lock" ;; esac
}
# run <dir> [<option>...]: the script under test on <dir>/wt with the fakes first on PATH (after $case_path, a folder
# and a colon, when set) and $case_env (assignments without spaces) in its environment; $code is its exit code,
# <dir>/out its output, <dir>/calls what the fakes did.
case_env=""
case_path=""
run() {
  local d=$1
  shift
  code=0
  (cd "$d/wt" && env PATH="$case_path$bin:$PATH" FAKE_CALLS="$d/calls" ${case_env:-} "$BASH" "$target" "$d/wt" "$@") > "$d/out" 2>&1 || code=$?
}
problems=""
want() { problems="$problems; $1"; }
# report <name> <dir>: ok, or FAIL with what went wrong and the end of the script's output.
report() {
  if [ -z "$problems" ]; then
    echo "ok   $1"
  else
    echo "FAIL $1:${problems#;}"
    tail -n 25 "$2/out" | sed 's/^/    | /'
    failures=$((failures + 1))
  fi
  problems=""
}
# merged <dir>: the merge of origin/main is committed with both sides' sources and every generated file made from
# them; nothing is left conflicted, staged, changed or locked.
merged() {
  local w="$1/wt" f
  [ "$code" -eq 0 ] || want "exit code $code, expected 0"
  if git -C "$w" rev-parse -q --verify MERGE_HEAD > /dev/null; then want "the merge is still in progress"; fi
  [ "$(git -C "$w" rev-parse -q --verify HEAD^2 || true)" = "$(git -C "$w" rev-parse origin/main)" ] || want "HEAD is not a merge of origin/main"
  [ "$(git -C "$w" log -1 --format=%s)" = "Merge remote-tracking branch 'origin/main' into feature" ] \
    || want "the merge's message is not the usual one: $(git -C "$w" log -1 --format=%s)"
  [ "$(git -C "$w" show HEAD:src/a.txt)" = "a: feature" ] || want "the branch's src/a.txt is lost"
  [ "$(git -C "$w" show HEAD:src/b.txt)" = "b: main" ] || want "main's src/b.txt is missing"
  for f in openapi ui-metadata mcp-tools; do
    [ "$(git -C "$w" show "HEAD:contracts/$f.json")" = "$(cd "$w" && render_contract "$f")" ] || want "contracts/$f.json is not regenerated from the merged sources"
    [ "$(git -C "$w" show "HEAD:$toy/$f.json")" = "$(render_toy "$f")" ] || want "$toy/$f.json is not regenerated"
  done
  [ "$(git -C "$w" show HEAD:web/src/api/generated/openapi.ts)" = "$(cd "$w" && render_web)" ] || want "web/src/api/generated/openapi.ts is not regenerated"
  [ "$(git -C "$w" show HEAD:docs/system/reference/commands.md)" = "$(cd "$w" && render_reference)" ] || want "docs/system/reference/commands.md is not regenerated"
  [ -z "$(git -C "$w" status --porcelain)" ] || want "the worktree is not clean: $(git -C "$w" status --porcelain | tr '\n' ' ')"
  [ ! -e "$(lock_of "$w")" ] || want "index.lock is left behind"
}
built() { grep -qx 'dotnet build NewDay.slnx -c Release -warnaserror' "$1/calls"; }

# 1.
d="$tmp/racy"
big() { dd if=/dev/zero of=big.bin bs=1048576 count=64 2> /dev/null; }
new_sandbox "$d" big
touch -t 209901010000 "$d/wt/big.bin"
run "$d"
merged "$d"
built "$d" || want "it did not build"
if grep -q 'index\.lock' "$d/out"; then want "a git command met index.lock: $(grep -m1 'index\.lock' "$d/out")"; fi
grep -q "took main's side of contracts/mcp-tools.json contracts/openapi.json contracts/ui-metadata.json" "$d/out" \
  || want "it did not say that it took main's side of the contracts"
report "generated-only conflicts while git's refresh holds index.lock: main's side, regenerated, built, committed" "$d"

# 2.
d="$tmp/lock-at-start"
new_sandbox "$d"
lock=$(lock_of "$d/wt")
: > "$lock"
(sleep 2; rm -f "$lock") &
remover=$!
run "$d"
wait "$remover" || true
merged "$d"
grep -q 'git merge waits for it' "$d/out" || want "it did not say that git merge waited for the lock"
report "index.lock there at the start, gone 2 s later: git merge waits, the merge goes through" "$d"

# 3.
d="$tmp/lock-taken-at-merge"
new_sandbox "$d"
mkdir -p "$d/gitbin"
cat > "$d/gitbin/git" <<'EOF'
#!/usr/bin/env bash
# The first "git merge --no-ff" finds index.lock taken by another git command, which lets go once the merge has
# failed on it; every other call goes to the real git.
if [ "${1:-}" = merge ] && [ "${2:-}" = --no-ff ] && [ ! -e "$FAKE_RACE_DONE" ]; then
  : > "$FAKE_RACE_DONE"
  lock="$("$REAL_GIT" rev-parse --git-path index).lock"
  : > "$lock"
  "$REAL_GIT" "$@" && code=0 || code=$?
  if "$REAL_GIT" rev-parse -q --verify MERGE_HEAD > /dev/null; then : > "$FAKE_RACE_DONE.stray"; fi
  rm -f "$lock"
  exit "$code"
fi
exec "$REAL_GIT" "$@"
EOF
chmod +x "$d/gitbin/git"
case_path="$d/gitbin:"
case_env="REAL_GIT=$(command -v git) FAKE_RACE_DONE=$d/race-done"
run "$d"
case_path=""
case_env=""
[ -e "$d/race-done" ] || want "the fake git never took the lock"
merged "$d"
grep -q 'git merge waits for it' "$d/out" || want "it did not say that git merge waited for the lock"
if [ -e "$d/race-done.stray" ]; then
  stray="git left a MERGE_HEAD, undone and said"
  grep -q 'undoing that with git merge --abort' "$d/out" || want "git left a MERGE_HEAD and the script did not say that it undid it"
else
  stray="git left no MERGE_HEAD, nothing aborted"
  if grep -q 'git merge --abort' "$d/out"; then want "git left no MERGE_HEAD, yet the script aborted a merge"; fi
fi
report "index.lock taken just as git merge starts: the merge is tried again and goes through ($stray)" "$d"

# 4.
d="$tmp/lock-while-regenerating"
new_sandbox "$d"
case_env="FAKE_HOLD_LOCK=2"
run "$d"
case_env=""
merged "$d"
built "$d" || want "it did not build"
grep -q 'git add waits for it' "$d/out" || want "it did not say that git add waited for the lock"
report "another git command holds index.lock for 2 s while the contracts regenerate: git add waits" "$d"

# 5.
d="$tmp/lock-stays"
new_sandbox "$d"
case_env="FAKE_HOLD_LOCK=stay MERGE_MAIN_LOCK_WAIT=2"
run "$d"
case_env=""
lock=$(lock_of "$d/wt")
[ "$code" -eq 1 ] || want "exit code $code, expected 1"
[ -e "$lock" ] || want "the lock is gone: the script must never remove it"
grep -q 'index\.lock is still there after 2 s, so git add cannot run' "$d/out" || want "it did not name the lock and the command waiting for it"
grep -q 'never removes the lock' "$d/out" || want "it did not say that it leaves the lock alone"
git -C "$d/wt" rev-parse -q --verify MERGE_HEAD > /dev/null || want "the merge is not left in progress"
grep -q 'the merge is in progress' "$d/out" || want "it did not say that the merge is in progress"
if built "$d"; then want "it built"; fi
rm -f "$lock"
report "index.lock stays: stops after MERGE_MAIN_LOCK_WAIT=2 s, names it, leaves it and the merge in progress" "$d"

# 6.
d="$tmp/no-build"
new_sandbox "$d"
run "$d" --no-build
merged "$d"
if built "$d"; then want "it built"; fi
grep -q '^dotnet test tests/NewDay.Contracts.Tests' "$d/calls" || want "it did not regenerate the contracts"
tail -n 3 "$d/out" | grep -q 'NOT BUILT: --no-build skipped the Release build, so the build is still to do' \
  || want "its last lines do not say that the build is still to do"
report "--no-build: merged, regenerated and committed, not built, and says last that the build is still to do" "$d"

d="$tmp/no-build-push"
new_sandbox "$d"
head_before=$(git -C "$d/wt" rev-parse HEAD)
run "$d" --no-build --push
[ "$code" -eq 2 ] || want "exit code $code, expected 2"
[ "$(git -C "$d/wt" rev-parse HEAD)" = "$head_before" ] || want "HEAD moved"
if git -C "$d/wt" rev-parse -q --verify MERGE_HEAD > /dev/null; then want "a merge started"; fi
[ ! -s "$d/calls" ] || want "it ran $(head -1 "$d/calls")"
report "--no-build --push is refused before anything runs" "$d"

# 7.
d="$tmp/deleted-and-spaced"
snapshot=$toy/old.json
base6() { echo 'toy: first' > "$snapshot"; echo 'types: first' > 'web/src/api/generated/my types.ts'; }
main6() { rm -f "$snapshot"; echo 'types: main' > 'web/src/api/generated/my types.ts'; }
feature6() { echo 'toy: feature' > "$snapshot"; echo 'types: feature' > 'web/src/api/generated/my types.ts'; }
new_sandbox "$d" base6 main6 feature6
run "$d"
merged "$d"
if git -C "$d/wt" cat-file -e "HEAD:$snapshot" 2> /dev/null; then want "$snapshot, which main deleted, is still there"; fi
[ "$(git -C "$d/wt" show 'HEAD:web/src/api/generated/my types.ts')" = 'types: main' ] || want "'my types.ts' is not main's"
report "main deleted a generated file the branch changed: removed; a name with a space is taken from main" "$d"

# 8.
d="$tmp/other-conflict"
main7() { echo 'a: main' > src/a.txt; }
new_sandbox "$d" : main7 :
run "$d"
[ "$code" -eq 1 ] || want "exit code $code, expected 1"
grep -qx '  src/a.txt' "$d/out" || want "it did not list src/a.txt"
git -C "$d/wt" rev-parse -q --verify MERGE_HEAD > /dev/null || want "the merge is not left in progress"
if grep -qE '^dotnet (test|build)' "$d/calls"; then want "it regenerated or built"; fi
report "a conflict outside the generated files: listed, merge left in progress, nothing regenerated or built" "$d"

# person_branch <dir>: the branch "other" in <dir>/wt, feature plus other.txt, made without touching that worktree.
person_branch() {
  git -C "$1/wt" worktree add -q -b other "$1/other" feature
  echo 'other: person' > "$1/other/other.txt"
  git -C "$1/other" add other.txt
  git -C "$1/other" commit -q -m "other adds other.txt"
  git -C "$1/wt" worktree remove "$1/other"
}
# left_alone <dir> <head> <merge head>: the script stopped with code 1, said that a merge it did not start is in
# progress, committed and built nothing, and that merge is still in progress.
left_alone() {
  local w="$1/wt"
  [ "$code" -eq 1 ] || want "exit code $code, expected 1"
  grep -q 'a merge that this script did not start is in progress' "$1/out" || want "it did not say that a merge it did not start is in progress"
  [ "$(git -C "$w" rev-parse HEAD)" = "$2" ] || want "HEAD moved: $(git -C "$w" log -1 --format=%s)"
  [ "$(git -C "$w" rev-parse -q --verify MERGE_HEAD || true)" = "$3" ] || want "the person's merge is no longer in progress"
  if built "$1"; then want "it built"; fi
}

# 9.
d="$tmp/person-merges-during-wait"
new_sandbox "$d"
person_branch "$d"
w="$d/wt"
head_before=$(git -C "$w" rev-parse HEAD)
lock=$(lock_of "$w")
: > "$lock"
(
  sleep 2
  # The person's git merge holds index.lock: it writes a new index and puts it in place of the old one, then lets go.
  cp "${lock%.lock}" "$d/person.index" \
    && (cd "$w" && GIT_INDEX_FILE="$d/person.index" git merge -q --no-ff --no-commit other) > "$d/person.out" 2>&1 \
    && mv "$d/person.index" "${lock%.lock}" \
    || echo "the person's merge failed" > "$d/person.failed"
  rm -f "$lock"
) &
person=$!
case_env="MERGE_MAIN_LOCK_WAIT=30"
run "$d"
case_env=""
wait "$person" || true
[ ! -e "$d/person.failed" ] || want "the person's merge failed: $(cat "$d/person.out")"
grep -q 'git merge waits for it' "$d/out" || want "it did not say that git merge waited for the lock"
left_alone "$d" "$head_before" "$(git -C "$w" rev-parse other)"
git -C "$w" diff --cached --name-only | grep -qx 'other.txt' || want "what the person's merge staged is gone"
report "a person's merge of another branch lands while git merge waits for index.lock: stops, leaves that merge alone" "$d"

# 10.
# The first "git merge --no-ff" loses index.lock to a person's git merge of $FAKE_PERSON_MERGES (with -X $FAKE_PERSON_X
# when set), which still holds the lock for a second after the merge fails on it, as git 2.50 fails; every other call
# goes to the real git.
person_git() {
  mkdir -p "$1/gitbin"
  cat > "$1/gitbin/git" <<'EOF'
#!/usr/bin/env bash
if [ "${1:-}" = merge ] && [ "${2:-}" = --no-ff ] && [ ! -e "$FAKE_RACE_DONE" ]; then
  "$REAL_GIT" merge -q --no-ff --no-commit ${FAKE_PERSON_X:+-X "$FAKE_PERSON_X"} "$FAKE_PERSON_MERGES" > "$FAKE_RACE_DONE" 2>&1
  lock="$("$REAL_GIT" rev-parse --git-path index).lock"
  : > "$lock"
  (sleep 1; rm -f "$lock") > /dev/null 2>&1 < /dev/null &
  echo "fatal: Unable to write index." >&2
  exit 128
fi
exec "$REAL_GIT" "$@"
EOF
  chmod +x "$1/gitbin/git"
}
d="$tmp/person-merges-other-at-merge"
new_sandbox "$d"
person_branch "$d"
person_git "$d"
w="$d/wt"
head_before=$(git -C "$w" rev-parse HEAD)
case_path="$d/gitbin:"
case_env="REAL_GIT=$(command -v git) FAKE_RACE_DONE=$d/race-done FAKE_PERSON_MERGES=other"
run "$d"
case_path=""
case_env=""
[ -e "$d/race-done" ] || want "the fake git never ran the person's merge"
left_alone "$d" "$head_before" "$(git -C "$w" rev-parse other)"
git -C "$w" diff --cached --name-only | grep -qx 'other.txt' || want "what the person's merge staged is gone"
if grep -q 'undoing that' "$d/out"; then want "it said that it aborts the merge"; fi
report "git merge loses index.lock to a person's merge of another branch: not aborted, stops, leaves it alone" "$d"

d="$tmp/person-merges-main-at-merge"
new_sandbox "$d"
person_git "$d"
w="$d/wt"
head_before=$(git -C "$w" rev-parse HEAD)
case_path="$d/gitbin:"
case_env="REAL_GIT=$(command -v git) FAKE_RACE_DONE=$d/race-done FAKE_PERSON_MERGES=origin/main FAKE_PERSON_X=theirs"
run "$d"
case_path=""
case_env=""
[ -e "$d/race-done" ] || want "the fake git never ran the person's merge"
left_alone "$d" "$head_before" "$(git -C "$w" rev-parse origin/main)"
[ -z "$(git -C "$w" ls-files -u)" ] || want "the person's merge left unmerged files: the case is not the one meant"
git -C "$w" diff --cached --name-only | grep -qx 'src/b.txt' || want "what the person's merge staged is gone"
if grep -q 'undoing that' "$d/out"; then want "it said that it aborts the merge"; fi
report "git merge loses index.lock to a person's resolved merge of the same main commit: not aborted, stops" "$d"

# 11.
d="$tmp/no-build-then-push"
new_sandbox "$d"
run "$d" --no-build
merged "$d"
if built "$d"; then want "the --no-build run built"; fi
: > "$d/calls"
case_env="FAKE_BUILD_FAIL=1"
run "$d" --push
case_env=""
[ "$code" -eq 1 ] || want "with a failing build: exit code $code, expected 1"
built "$d" || want "with a failing build: it did not build"
if git -C "$d/origin.git" rev-parse -q --verify refs/heads/feature > /dev/null; then want "with a failing build: it pushed"; fi
: > "$d/calls"
run "$d" --push
[ "$code" -eq 0 ] || want "exit code $code, expected 0"
built "$d" || want "it did not build before the push"
[ "$(git -C "$d/origin.git" rev-parse -q --verify refs/heads/feature || true)" = "$(git -C "$d/wt" rev-parse HEAD)" ] \
  || want "the merge is not pushed"
report "--no-build, then --push: built before the push, and not pushed when the build fails" "$d"

if [ "$failures" -eq 0 ]; then echo "test-merge-main: all passed"; else echo "test-merge-main: $failures failed"; exit 1; fi
