#!/usr/bin/env bash
# Checks what the PR gate accepts as "failed only because PostgreSQL tests are skipped" (tools/local-ci.sh
# postgres_skips_only: a class fixture's skip, the skip itself, and a CsCheck property's failure around the skip) on
# made-up test result files, without building or running any test (#667). A result file written on Windows holds a
# carriage return inside a message as the character reference &#xD;, one written on macOS or Linux holds a plain
# line feed; both forms must be accepted, and nothing else.
# Run from a clone: bash tools/test-postgres-skips.sh
# Needs git, perl and find, as the gate itself does.
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
# The function is taken from the script itself, so the check always tests the current copy.
eval "$(awk '/^postgres_skips_only\(\) \{/,/^}/' tools/local-ci.sh)"
declare -F postgres_skips_only >/dev/null \
  || { echo "test-postgres-skips: postgres_skips_only not found in tools/local-ci.sh" >&2; exit 2; }

tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
failures=0

# Messages are written with printf %b, so \n and \r in them are the two characters backslash and letter here and
# become a line feed and a carriage return in the file. No carriage return passes through a shell variable or a
# command substitution, which Git Bash on Windows does not keep.
own='$XunitDynamicSkip$PostgreSQL tests are skipped (NEWDAY_SKIP_POSTGRES_TESTS=1).'
skip="System.InvalidOperationException : $own"
fixture="Class fixture type 'NewDay.Host.Tests.Identity.SeededReadHost' threw in InitializeAsync"
# A CsCheck property (Check.SampleAsync) whose sample reached PostgreSQL: CsCheck's line, then the sample it found.
cscheck='CsCheck.CsCheckException : Set seed: "8QK2p3olEM04" or -e CsCheck_Seed=8QK2p3olEM04 to reproduce (1 shrinks, 2 skipped, 4 total).'
sample='L=37 [[CreateProject { ProjectCode = P-1, Tasks = &lt;&gt;z__ReadOnlySingleElementList`1[NewDay.Modules.Projects.ProjectTask] }]]'

# expect <name> <wanted exit code> <wanted "real accepted aborted" counts> (<outcome> <message>)...
# Writes a result file holding one test result per pair and runs the function on it. The message "(none)" writes a
# result without a message. Wanted counts "" means the function must not get as far as counting.
# Settings, given as assignments before the call:
#   shape=windows      the file as Windows writes it: a byte order mark, CRLF between elements (default: LF, no mark)
#   summary=<outcome>  the outcome of the whole run in the file (default: Failed)
#   files=<n>          how many result files there are, each with the same content (default: 1)
#   listed=<n>         how many test projects the gate ran, which is how many result files it expects (default: 1)
expect() {
  local name=$1 want_code=$2 want_counts=$3 dir file eol='\n' out code got i
  shift 3
  dir=$(mktemp -d "$tmp/case.XXXXXX")
  mkdir -p "$dir/TestResults/fast" "$dir/runs"
  file=$dir/TestResults/fast/1.trx
  : > "$file"
  if [ "${shape:-}" = windows ]; then eol='\r\n'; printf '\357\273\277' > "$file"; fi
  printf '<TestRun>%b<Results>%b' "$eol" "$eol" >> "$file"
  while [ $# -gt 0 ]; do
    printf '<UnitTestResult testName="T" outcome="%s">%b' "$1" "$eol" >> "$file"
    if [ "$2" != "(none)" ]; then
      printf '<Output>%b<ErrorInfo>%b<Message>%b</Message>%b</ErrorInfo>%b</Output>%b' \
        "$eol" "$eol" "$2" "$eol" "$eol" "$eol" >> "$file"
    fi
    printf '</UnitTestResult>%b' "$eol" >> "$file"
    shift 2
  done
  printf '</Results>%b<ResultSummary outcome="%s" />%b</TestRun>%b' "$eol" "${summary:-Failed}" "$eol" "$eol" >> "$file"
  i=2; while [ "$i" -le "${files:-1}" ]; do cp "$file" "$dir/TestResults/fast/$i.trx"; i=$((i + 1)); done
  i=1; while [ "$i" -le "${listed:-1}" ]; do echo "test project $i"; i=$((i + 1)); done > "$dir/runs/fast-tests"
  code=0
  out=$(cd "$dir" && runs="$dir/runs" postgres_skips_only) || code=$?
  got=$(echo "$out" | sed -nE 's/^Failed tests: ([0-9]+) real, ([0-9]+) only because.*aborted runs: ([0-9]+)$/\1 \2 \3/p')
  if [ "$code" -eq "$want_code" ] && [ "$got" = "$want_counts" ]; then echo "ok   $name"
  else
    echo "FAIL $name: exit $code, counts '$got' (real accepted aborted), expected exit $want_code, '$want_counts'"
    failures=$((failures + 1))
  fi
}

# Accepted: the gate passes.
expect "fixture skip, line feed (macOS, Linux) is accepted" 0 "0 1 0" \
  Failed "$fixture\n---- $skip"
shape=windows expect "fixture skip, &#xD; and line feed (Windows) is accepted" 0 "0 1 0" \
  Failed "$fixture&#xD;\n---- $skip"
expect "fixture skip, raw carriage return and line feed is accepted" 0 "0 1 0" \
  Failed "$fixture\r\n---- $skip"
expect "the reference in lower case with a leading zero is the same character" 0 "0 1 0" \
  Failed "$fixture&#x0d;\n---- $skip"
expect "a collection fixture and an assembly fixture are accepted like a class fixture" 0 "0 2 0" \
  Failed "Collection fixture type 'A.B' threw in InitializeAsync\n---- $skip" \
  Failed "Assembly fixture type 'A.B' threw in InitializeAsync\n---- $skip"
expect "the skip exception itself is accepted, with and without its type" 0 "0 2 0" \
  Failed "$skip" Failed "$own"
expect "passed and skipped tests are not counted" 0 "0 0 0" \
  Passed "(none)" NotExecuted "(none)"
shape=windows files=2 listed=2 expect "two test projects, two result files, are accepted" 0 "0 2 0" \
  Failed "$fixture&#xD;\n---- $skip"
expect "a CsCheck property around the skip, line feed (macOS, Linux), is accepted" 0 "0 1 0" \
  Failed "$cscheck\n$sample\n---- $skip"
shape=windows expect "a CsCheck property around the skip, &#xD; and line feed (Windows), is accepted" 0 "0 1 0" \
  Failed "$cscheck&#xD;\n$sample&#xD;\n---- $skip"
expect "a CsCheck sample of several lines is accepted" 0 "0 1 0" \
  Failed "$cscheck\n(initial 3,\n named [+22, =16],\n quote(A,1,43))\n---- $skip"

# Real: the gate fails.
expect "an assertion failure is real" 1 "1 0 0" \
  Failed "Assert.Equal() Failure: Values differ"
expect "a failed test without a message is real" 1 "1 0 0" \
  Failed "(none)"
shape=windows expect "a fixture that failed for another reason is real" 1 "1 0 0" \
  Failed "$fixture&#xD;\n---- System.InvalidOperationException : The container did not start."
shape=windows expect "a fixture skip followed by more text is real" 1 "1 0 0" \
  Failed "$fixture&#xD;\n---- $skip&#xD;\nand then something else"
expect "text before the fixture line is real" 1 "1 0 0" \
  Failed "Assert.True() Failure\n$fixture\n---- $skip"
expect "the skip exception followed by more text is real" 1 "1 0 0" \
  Failed "$skip\nand then something else"
expect "another character reference between the lines is real" 1 "1 0 0" \
  Failed "$fixture&#x9;\n---- $skip"
expect "the text &#xD; in a message (written &amp;#xD;) is not a carriage return" 1 "1 0 0" \
  Failed "$fixture&amp;#xD;\n---- $skip"
shape=windows expect "one real failure among accepted ones still fails" 1 "1 2 0" \
  Failed "$fixture&#xD;\n---- $skip" \
  Failed "Assert.True() Failure" \
  Failed "$fixture\n---- $skip"
shape=windows expect "a CsCheck failure with another inner exception is real" 1 "1 0 0" \
  Failed "$cscheck&#xD;\n$sample&#xD;\n---- Assert.Equal() Failure: Values differ&#xD;\nExpected: 1&#xD;\nActual:   2"
expect "a CsCheck failure around another InvalidOperationException is real" 1 "1 0 0" \
  Failed "$cscheck\n$sample\n---- System.InvalidOperationException : The container did not start."
expect "a CsCheck message ending in the skip with another inner-exception line is real" 1 "1 0 0" \
  Failed "$cscheck\n$sample\n---- Assert.True() Failure\n---- $skip"
shape=windows expect "the same with &#xD; and line feed (Windows) is real" 1 "1 0 0" \
  Failed "$cscheck&#xD;\n$sample&#xD;\n---- Assert.True() Failure&#xD;\n---- $skip"
expect "the skip nested under another inner exception of CsCheck's is real" 1 "1 0 0" \
  Failed "$cscheck\n$sample\n---- System.AggregateException : One or more errors occurred.\n-------- $skip"
expect "a CsCheck skip followed by more text is real" 1 "1 0 0" \
  Failed "$cscheck\n$sample\n---- $skip\nand then something else"
expect "text before the CsCheck line is real" 1 "1 0 0" \
  Failed "Assert.True() Failure\n$cscheck\n$sample\n---- $skip"
expect "another CsCheck message around the skip is real" 1 "1 0 0" \
  Failed "CsCheck.CsCheckException : Return values differ: CsCheck_Seed=8QK2p3olEM04\n---- $skip"
expect "the skip without its type inside a CsCheck failure is real" 1 "1 0 0" \
  Failed "$cscheck\n$sample\n---- $own"
shape=windows expect "a real CsCheck failure next to an accepted CsCheck skip still fails" 1 "1 1 0" \
  Failed "$cscheck&#xD;\n$sample&#xD;\n---- $skip" \
  Failed "$cscheck&#xD;\n$sample&#xD;\n---- Assert.True() Failure"
summary=Aborted expect "an aborted run fails even with no failed test" 1 "0 0 1" \
  Passed "(none)"
files=2 expect "more result files than test projects is refused" 1 "" \
  Failed "$fixture\n---- $skip"
listed=2 expect "fewer result files than test projects is refused" 1 "" \
  Failed "$fixture\n---- $skip"

if [ "$failures" -eq 0 ]; then echo "test-postgres-skips: all passed"; else echo "test-postgres-skips: $failures failed"; exit 1; fi
