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
eval "$(awk '/^(fast_select|fast_own_postgres|test_own_postgres|own_files_ran|check_docker|changed_files_containing)\(\) \{/,/^}/' tools/local-ci.sh)"
declare -F fast_select >/dev/null && declare -F fast_own_postgres >/dev/null && declare -F changed_files_containing >/dev/null \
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
  if grep -qhE "/$project\.csproj( |$)" "$runs/fast-tests" "$runs/fast-own-postgres"; then got=yes; fi
  if [ "$got" = "$want" ]; then echo "ok   $name"; else echo "FAIL $name: selected=$got, expected $want"; failures=$((failures + 1)); fi
}
expect_project "Localization.EE change runs its own tests" NewDay.Localization.EE.Tests yes src/NewDay.Localization.EE/ZzCheck.txt
expect_project "Localization.EE change does not run the conformance tests" NewDay.Conformance.EE.Tests no src/NewDay.Localization.EE/ZzCheck.txt
expect_project "a change in the conformance tests runs them" NewDay.Conformance.EE.Tests yes tests/NewDay.Conformance.EE.Tests/ZzCheck.txt

# Changed tests that need PostgreSQL run with it although the rest is skipped (#965). expect_own <name> <expected lines of
# fast-own-postgres> <NewDay.Host.Tests still an ordinary project: yes|no> [NAME=value ...] -- <path>=<content>...
expect_own() {
  local name=$1 want=$2 ordinary=$3 index=$tmp/index blob path content change got still=no note
  shift 3
  local -a env=()
  while [ "$1" != -- ]; do env+=("$1"); shift; done
  shift
  rm -f "$index"
  GIT_INDEX_FILE=$index git read-tree "$head"
  for change in "$@"; do
    path=${change%%=*}; content=${change#*=}
    blob=$(printf '%b\n' "$content" | git hash-object -w --stdin)
    GIT_INDEX_FILE=$index git update-index --add --cacheinfo "100644,$blob,$path"
  done
  sha=$(git commit-tree "$(GIT_INDEX_FILE=$index git write-tree)" -p "$head" -m "fast_select check (#965)")
  if ! (
    export NEWDAY_CI_BASE="$head" ${env[@]+"${env[@]}"}
    fast_select > "$tmp/out" 2>&1
    echo "$postgres_note" > "$tmp/note"
  ); then
    echo "FAIL $name: fast_select failed"; sed 's/^/    /' "$tmp/out"; failures=$((failures + 1)); return 0
  fi
  got=$(cat "$runs/fast-own-postgres"); note=$(cat "$tmp/note")
  if grep -q '/NewDay\.Host\.Tests\.csproj$' "$runs/fast-tests"; then still=yes; fi
  if [ "$got" != "$want" ]; then echo "FAIL $name: '$got', expected '$want'"; failures=$((failures + 1)); return 0; fi
  if [ "$still" != "$ordinary" ]; then echo "FAIL $name: ordinary=$still, expected $ordinary"; failures=$((failures + 1)); return 0; fi
  # The log and the commit status say so, exactly when it happens.
  if { [ -n "$want" ] && [[ "$note" != *"changed tests +PG"* ]]; } || { [ -z "$want" ] && [[ "$note" == *"+PG"* ]]; }; then
    echo "FAIL $name: the note is '$note'"; failures=$((failures + 1)); return 0
  fi
  echo "ok   $name"
}
host=tests/NewDay.Host.Tests
test_class='namespace A;\n\npublic sealed class ZzTests\n{\n    [Fact]\n    public void T() { }\n}'
helper='namespace A;\n\npublic sealed class ZzKit\n{\n}'
base_class='namespace A;\n\npublic abstract class ZzBase\n{\n    [Fact]\n    public void T() { }\n}'
expect_own "a changed host test class runs with PostgreSQL" "$host/NewDay.Host.Tests.csproj ZzTests" yes -- "$host/ZzTests.cs=$test_class"
expect_own "a changed helper runs its whole project with PostgreSQL, once" "$host/NewDay.Host.Tests.csproj whole" no -- "$host/ZzTests.cs=$test_class" "$host/ZzKit.cs=$helper"
expect_own "a changed base class of tests runs its whole project" "$host/NewDay.Host.Tests.csproj whole" no -- "$host/ZzBase.cs=$base_class"
expect_own "changed test data runs its whole project" "$host/NewDay.Host.Tests.csproj whole" no -- "$host/zz.json={}"
expect_own "a note beside the tests does not" "" yes -- "$host/ZZ.md=text"
expect_own "module code without its tests does not" "" no -- "src/NewDay.Modules.Sales/ZzCheck.txt=x"
expect_own "a test in a project without PostgreSQL does not" "" no -- "tests/NewDay.Architecture.Tests/ZzTests.cs=$test_class"
expect_own "a core change runs every PostgreSQL test already" "" yes -- "src/NewDay.Host/ZzCheck.txt=x" "$host/ZzTests.cs=$test_class"
expect_own "NEWDAY_CI_POSTGRES=skip skips them too" "" yes NEWDAY_CI_POSTGRES=skip -- "$host/ZzTests.cs=$test_class"
expect "a changed helper of the demo tests: its whole project runs, no extra API stage" fast_demo_api 0 -- contracts/zz-check.json tests/NewDay.DemoData.Tests/ZzKit.txt

other='namespace A;\n\npublic sealed class ZzOther\n{\n    [Fact]\n    public void T() => ZzTests.Help();\n}'
expect_own "a changed test class that another file names runs the whole project" "$host/NewDay.Host.Tests.csproj whole" no -- "$host/ZzTests.cs=$test_class" "$host/ZzOther.cs=$other"
expect_own "a helper that another project links in runs that project too" "tests/NewDay.DemoData.Tests/NewDay.DemoData.Tests.csproj whole
$host/NewDay.Host.Tests.csproj whole" no -- "$host/Identity/IdentityTestSupport.cs=$helper"

# A change of 3,000 files, what matters first (#970): the list is longer than a pipe holds, and grep -q stops at the first
# match. expect_many <name> <variable> <value> <path>
expect_many() {
  local index=$tmp/index blob got
  rm -f "$index"
  GIT_INDEX_FILE=$index git read-tree "$head"
  blob=$(echo x | git hash-object -w --stdin)
  { echo "$4"; awk 'BEGIN { for (i = 1; i <= 3000; i++) printf "zz/a-folder-with-a-long-name/file-number-%d.md\n", i }'; } \
    | awk -v blob="$blob" '{ printf "100644 %s\t%s\n", blob, $0 }' | GIT_INDEX_FILE=$index git update-index --index-info
  sha=$(git commit-tree "$(GIT_INDEX_FILE=$index git write-tree)" -p "$head" -m "fast_select check (#970)")
  got=$(export NEWDAY_CI_BASE="$head"; fast_select > "$tmp/out" 2>&1; eval "echo \"\$$2\"") || got="fast_select failed"
  if [[ "$got" == $3 ]]; then echo "ok   $1"; else echo "FAIL $1: $2=$got, expected $3"; failures=$((failures + 1)); fi
}
expect_many "contracts/ before 3,000 files: the web tests run" fast_web 1 contracts/aa.json
expect_many "contracts/ before 3,000 files: the demo API classes run" fast_demo_api 1 contracts/aa.json
expect_many "contracts/ before 3,000 files: all contract tests run" fast_contracts 1 contracts/aa.json
expect_many "a project file before 3,000 files: the vulnerable-package scan runs" fast_vulnerable 1 src/NewDay.Modules.Sales/Aa.csproj
expect_many "module code before 3,000 files: the drift tests run" fast_contracts 1 src/NewDay.Modules.Sales/Aa.cs
expect_many "module code before 3,000 files: the note says so" postgres_note "*module-only*" src/NewDay.Modules.Sales/Aa.cs
expect_many "a core change before 3,000 files: the PostgreSQL tests run" fast_postgres 1 src/NewDay.Host/Aa.cs
expect_many "a spike before 3,000 files: its tests run" fast_spikes "*[a-z]*" "$(dirname "$(echo "$other_solutions" | head -1)")/Aa.cs"

# What that stage runs, with a dotnet that only writes a result file: a filter for changed classes, none for a whole
# project, never the variable that skips PostgreSQL; and what counts as having run.
result() { # <class> <outcome>: one test of a result file, as VSTest writes it
  printf '<UnitTest name="T" storage="a.dll" id="%s"><Execution id="e" /><TestMethod codeBase="a.dll" adapterTypeName="x" className="%s" name="T" /></UnitTest>\n' "$1" "$1"
  printf '<UnitTestResult executionId="e" testId="%s" testName="T" outcome="%s" />\n' "$1" "$2"
}
run_own() { # <class and outcome of each test>...: runs the stage, its dotnet calls in $tmp/dotnet
  (
    cd "$tmp" && : > dotnet && rm -rf TestResults
    export NEWDAY_SKIP_POSTGRES_TESTS=1
    given=("$@")
    set -e
    dotnet() {
      echo "${NEWDAY_SKIP_POSTGRES_TESTS:-with PostgreSQL}: $*" >> "$tmp/dotnet"
      local folder i
      folder=$(echo "$*" | sed -E 's/.*--results-directory ([^ ]+).*/\1/')
      mkdir -p "$folder"
      for ((i = 0; i < ${#given[@]}; i += 2)); do result "${given[i]}" "${given[i + 1]}"; done > "$folder/a.trx"
    }
    printf 'tests/A.Tests/A.Tests.csproj One Two\ntests/B.Tests/B.Tests.csproj whole\n' > "$runs/fast-own-postgres"
    printf 'tests/A.Tests/A.Tests.csproj tests/A.Tests/One.cs One OneKit\ntests/A.Tests/A.Tests.csproj tests/A.Tests/Two.cs Two\n' > "$runs/fast-own-files"
    test_own_postgres > "$tmp/out"
  )
}
own_ok() { if [ "$2" = "$3" ]; then echo "ok   $1"; else echo "FAIL $1: '$2', expected '$3'"; failures=$((failures + 1)); fi; }
# A subshell called in a condition does not stop at its first failure, so its code is read after it.
own_code() { set +e; run_own "$@"; code=$?; set -e; }
own_code A.Tests.One Passed A.Tests.Two+Nested Failed
own_ok "the stage passes when each file ran a test, a nested class included" "$code" 0
own_ok "changed classes run by filter, a whole project without, both with PostgreSQL" \
  "$(sed -E 's/ -c Release .*own-postgres-[0-9]+//' "$tmp/dotnet")" \
  "with PostgreSQL: test tests/A.Tests/A.Tests.csproj --filter FullyQualifiedName~.One.|FullyQualifiedName~.One+|FullyQualifiedName~.Two.|FullyQualifiedName~.Two+
with PostgreSQL: test tests/B.Tests/B.Tests.csproj"
own_code
own_ok "changed classes of which no test ran fail the stage" "$code $(tail -1 "$tmp/out")" "1 Changed test files of which no test ran: tests/A.Tests/One.cs tests/A.Tests/Two.cs"
own_code A.Tests.One NotExecuted A.Tests.Two NotExecuted
own_ok "skipped tests are not tests that ran: a whole project of them fails" "$code $(tail -1 "$tmp/out")" "1 No test of tests/B.Tests/B.Tests.csproj ran"
own_code A.Tests.One Passed A.Tests.NotTwo Passed
own_ok "a changed file of which no test ran fails the stage and is named" "$code $(tail -1 "$tmp/out")" "1 Changed test files of which no test ran: tests/A.Tests/Two.cs"
own_code A.Tests.One Passed A.Tests.Two NotExecuted
own_ok "a file whose tests are all skipped by design passes" "$code" 0
own_ok "and the log says so" "$(grep -c '^tests/A.Tests/Two.cs: every test is skipped by design$' "$tmp/out")" 1

# Docker is asked before the build.
mode=" fast"
code=0; (docker() { return 1; }; check_docker) > "$tmp/out" 3> "$tmp/terminal" || code=$?
own_ok "without Docker the run stops" "$code" 1
own_ok "and says so on the terminal in one line" "$(cat "$tmp/terminal")" "local-ci fast: Docker does not answer; this change needs it for its PostgreSQL tests"
code=0; (docker() { [ "$1" = info ]; }; check_docker) > "$tmp/out" 3> "$tmp/terminal" || code=$?
own_ok "with Docker it says nothing" "$code$(cat "$tmp/out" "$tmp/terminal")" 0
own_ok "Docker is asked before the build" "$(sed -n '/^if \[ "$fast" -eq 1 \]; then$/,/^fi$/p' tools/local-ci.sh | grep -oE 'run_stage "(docker|build)"' | tr '\n' ' ')" 'run_stage "docker" run_stage "build" '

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
