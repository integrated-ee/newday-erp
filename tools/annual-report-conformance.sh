#!/usr/bin/env bash
# Validates the Estonian annual report files with Arelle against the official et-gaap 2026 taxonomy
# (docs/specs/annual-report.md decision 18 and E7, #89): the tests of tests/NewDay.Conformance.EE.Tests.
#
# Full CI (tools/main-ci.sh) runs these tests; fast CI does not run them for a change in src/NewDay.Localization.EE. Run
# this after changing the EE-ANNUAL definition, its default mapping or the ee-xbrl format.
#
# Needs: .NET 10 SDK, Docker running. The first run builds the image with Python and the pinned Arelle and needs the
# network for it; the validation itself runs in a container without a network. The taxonomy package is committed in the test
# project; the tests fail, and never skip, when it is missing or is not the pinned one.
#
# Usage: tools/annual-report-conformance.sh [more arguments of dotnet test]
set -euo pipefail
root=$(cd "$(dirname "$0")/.." && pwd)
docker info >/dev/null 2>&1 || { echo "annual-report-conformance: Docker is not running" >&2; exit 1; }
exec dotnet test "$root/tests/NewDay.Conformance.EE.Tests" --filter "Category=Conformance" "$@"
