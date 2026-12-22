#!/usr/bin/env bash
# Checks the PR gate's test selection (tools/local-ci.sh fast_select) on synthetic changes, without building or running
# any test (#635). Each case writes a tree object that adds one small file per listed path on top of HEAD and a
# commit object for it (no checkout, no hooks, nothing on a branch), runs fast_select against HEAD and checks one of
# its outputs. Run from a clone: bash tools/test-fast-select.sh
# Needs git and the .NET SDK (fast_select lists the solution's projects with `dotnet sln`).
set -euo pipefail
# Each run leaves a few unreferenced blobs, trees and commit objects in the object store; git gc removes them.
unset NEWDAY_CI_POSTGRES NEWDAY_CI_FAST_DEPENDENTS NEWDAY_CI_BASE
cd "$(git rev-parse --show-toplevel)"
# fast_select and its helper, taken from the script itself so the check always tests the current copy.
eval "$(awk '/^(fast_select|changed_files_containing)\(\) \{/,/^}/' tools/local-ci.sh)"
declare -F fast_select >/dev/null && declare -F changed_files_containing >/dev/null \
  || { echo "test-fast-select: fast_select not found in tools/local-ci.sh" >&2; exit 2; }

tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
runs=$tmp/runs
mkdir -p "$runs"
other_solutions=$(git ls-files '*.slnx' '*.sln' | grep -vx 'NewDay.slnx' || true)
head=$(git rev-parse HEAD)
failures=0

# synthetic_change <path>...: a commit object on top of HEAD that adds a small file at each path.
synthetic_change() {
  local index=$tmp/index blob tree p
  rm -f "$index"
  GIT_INDEX_FILE=$index git read-tree "$head"
  for p in "$@"; do
    blob=$(printf 'fast_select check (#635) %s\n' "$p" | git hash-object -w --stdin)
    GIT_INDEX_FILE=$index git update-index --add --cacheinfo "100644,$blob,$p"
  done
  tree=$(GIT_INDEX_FILE=$index git write-tree)
  git commit-tree "$tree" -p "$head" -m "fast_select check (#635)"
}

# expect <name> <variable> <expected value> [NAME=value ...] -- <path>...: runs fast_select on a change adding those
# paths, with the given environment overrides, and compares the variable.
expect() {
  local name=$1 var=$2 want=$3 got
  shift 3
  local -a env=()
  while [ "$1" != -- ]; do env+=("$1"); shift; done
  shift
  # fast_select reads the global $sha (the commit under test) and $base, as in local-ci.sh.
  sha=$(synthetic_change "$@")
  if ! (
    export NEWDAY_CI_BASE="$head" ${env[@]+"${env[@]}"}
    fast_select > "$tmp/out" 2>&1
    eval "echo \"\$$var\"" > "$tmp/got"
    echo "$fast_demo_api_filter" > "$tmp/filter"
  ); then
    echo "FAIL $name: fast_select failed"; sed 's/^/    /' "$tmp/out"; failures=$((failures + 1)); return 0
  fi
  got=$(cat "$tmp/got")
  if [ "$got" = "$want" ]; then echo "ok   $name"; else echo "FAIL $name: $var=$got, expected $want"; failures=$((failures + 1)); fi
}

expect "contracts/ change runs the demo API classes" fast_demo_api 1 -- contracts/zz-check.json
expect "generated reference change runs them" fast_demo_api 1 -- docs/system/reference/zz-check.md
expect "src/NewDay.Contracts change runs them" fast_demo_api 1 -- src/NewDay.Contracts/ZzCheck.txt
expect "kernel change with regenerated contracts (#614's shape) runs them" fast_demo_api 1 -- src/NewDay.Kernel.Abstractions/ZzCheck.txt contracts/zz-check.json
expect "web-only change does not" fast_demo_api 0 -- web/src/zz-check.ts
expect "module-only change without contracts does not" fast_demo_api 0 -- src/NewDay.Modules.Sales/ZzCheck.txt
expect "docs outside the reference do not" fast_demo_api 0 -- docs/system/components/ZzCheck.md
expect "demo tool + contracts, PostgreSQL skipped: the API classes still run" fast_demo_api 1 NEWDAY_CI_POSTGRES=skip -- tools/NewDay.DemoData/ZzCheck.txt contracts/zz-check.json
expect "demo tool + contracts, PostgreSQL on: the whole project runs, no extra stage" fast_demo_api 0 NEWDAY_CI_POSTGRES=run -- tools/NewDay.DemoData/ZzCheck.txt contracts/zz-check.json

# The Estonian annual report's conformance tests (docs/specs/annual-report.md decision 18, #89) run when their own files
# change and not for a change in Localization.EE, whose own tests do run.
# expect_project <name> <test project> <yes|no> <path>...
expect_project() {
  local name=$1 project=$2 want=$3 got=no
  shift 3
  sha=$(synthetic_change "$@")
  if ! (export NEWDAY_CI_BASE="$head"; fast_select > "$tmp/out" 2>&1); then
    echo "FAIL $name: fast_select failed"; sed 's/^/    /' "$tmp/out"; failures=$((failures + 1)); return 0
  fi
  if grep -q "/$project\.csproj$" "$runs/fast-tests"; then got=yes; fi
  if [ "$got" = "$want" ]; then echo "ok   $name"; else echo "FAIL $name: selected=$got, expected $want"; failures=$((failures + 1)); fi
}
expect_project "Localization.EE change runs its own tests" NewDay.Localization.EE.Tests yes src/NewDay.Localization.EE/ZzCheck.txt
expect_project "Localization.EE change does not run the conformance tests" NewDay.Conformance.EE.Tests no src/NewDay.Localization.EE/ZzCheck.txt
expect_project "a change in the conformance tests runs them" NewDay.Conformance.EE.Tests yes tests/NewDay.Conformance.EE.Tests/ZzCheck.txt

# The filter names the classes whose failure #635 is about (DD77 in SignInRequiredTests, DD120 in ManufacturingApiTests),
# and every class it names exists.
expect "filter is set" fast_demo_api 1 -- contracts/zz-check.json
filter=$(cat "$tmp/filter")
for c in SignInRequiredTests ManufacturingApiTests; do
  case "$filter" in *"NewDay.DemoData.Tests.$c."*) echo "ok   filter names $c" ;; *) echo "FAIL filter lacks $c"; failures=$((failures + 1)) ;; esac
done
for c in $(echo "$filter" | tr '|' '\n' | sed -nE 's/^FullyQualifiedName~NewDay\.DemoData\.Tests\.([A-Za-z0-9_]+)\.$/\1/p'); do
  if grep -qE "class $c[[:space:](:]" tests/NewDay.DemoData.Tests/*.cs; then echo "ok   class $c exists"; else echo "FAIL class $c not found"; failures=$((failures + 1)); fi
done

if [ "$failures" -eq 0 ]; then echo "test-fast-select: all passed"; else echo "test-fast-select: $failures failed"; exit 1; fi
