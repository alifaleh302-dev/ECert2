#!/usr/bin/env bash
#
# test-coverage.sh — run the full suite under coverlet and print a line-coverage summary.
#
# Coverage is collected with coverlet.collector (XPlat Code Coverage) and written under
# ./artifacts/coverage. The run is serialised with the same flock used by test.sh.
#
# A threshold can be set with ECERT_COVERAGE_THRESHOLD (percent, default 0). By default a
# result below the threshold only prints a warning and never fails the build; set
# ECERT_COVERAGE_STRICT=1 to turn it into a non-zero exit code.
#
# Usage:
#   scripts/test-coverage.sh [dotnet test arguments...]

set -uo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

export ECERT_TEST_MYSQL_SERVER="${ECERT_TEST_MYSQL_SERVER:-127.0.0.1}"
export ECERT_TEST_MYSQL_PORT="${ECERT_TEST_MYSQL_PORT:-3306}"
export ECERT_TEST_MYSQL_USER="${ECERT_TEST_MYSQL_USER:-ecert}"
export ECERT_TEST_MYSQL_PASSWORD="${ECERT_TEST_MYSQL_PASSWORD:-ecertpass}"
export DOTNET_NOLOGO="${DOTNET_NOLOGO:-1}"
# The VSTest host warns when this is unset and then cannot persist its artifacts.
export VSTEST_ARTIFACTS_DIRECTORY="${VSTEST_ARTIFACTS_DIRECTORY:-${TMPDIR:-/tmp}/ecert-vstest-artifacts}"
mkdir -p "$VSTEST_ARTIFACTS_DIRECTORY"

DOTNET="${DOTNET:-dotnet}"
if ! command -v "$DOTNET" >/dev/null 2>&1; then
    for candidate in "$HOME/.dotnet/dotnet" /workspace/.dotnet/dotnet; do
        if [ -x "$candidate" ]; then DOTNET="$candidate"; break; fi
    done
fi

OUT="${ECERT_COVERAGE_DIR:-$ROOT/artifacts/coverage}"
THRESHOLD="${ECERT_COVERAGE_THRESHOLD:-0}"
STRICT="${ECERT_COVERAGE_STRICT:-0}"
LOCK="${ECERT_TEST_LOCK:-/workspace/.test.lock}"
if ! ( : >>"$LOCK" ) 2>/dev/null; then
    LOCK="${TMPDIR:-/tmp}/ecert-test.lock"
    echo "Falling back to lock file ${LOCK}." >&2
fi

cd "$ROOT"
rm -rf "$OUT"
mkdir -p "$OUT"

echo "==> Building ECert.slnx"
if ! "$DOTNET" build ECert.slnx; then
    echo "Build failed." >&2
    exit 1
fi

exec 9>"$LOCK"
echo "==> Waiting for the test lock (${LOCK})"
if ! flock 9; then
    echo "Could not acquire the test lock." >&2
    exit 1
fi

echo "==> Running the suite with coverlet (output: ${OUT})"
"$DOTNET" test ECert.slnx --no-build \
    --collect:"XPlat Code Coverage" \
    --results-directory "$OUT" "$@"
status=$?

if [ "$status" -ne 0 ]; then
    echo "Tests failed (exit ${status}); no coverage summary." >&2
    exit "$status"
fi

REPORT="$(find "$OUT" -name 'coverage.cobertura.xml' -type f 2>/dev/null | sort | tail -n 1)"
if [ -z "$REPORT" ]; then
    echo "No coverage.cobertura.xml was produced under ${OUT}." >&2
    exit 1
fi

# Cobertura stores the fraction (0..1) on the root <coverage> element.
RATE="$(grep -o 'line-rate="[0-9.]*"' "$REPORT" | head -n 1 | grep -o '[0-9.]*')"
if [ -z "$RATE" ]; then
    echo "Could not read line-rate from ${REPORT}." >&2
    exit 1
fi

PCT="$(awk -v r="$RATE" 'BEGIN { printf "%.2f", r * 100 }')"
echo "------------------------------------------------------------"
echo "Coverage report : ${REPORT}"
echo "Line coverage   : ${PCT}%"
echo "Threshold       : ${THRESHOLD}%"
echo "------------------------------------------------------------"

if awk -v p="$PCT" -v t="$THRESHOLD" 'BEGIN { exit !(p + 0 < t + 0) }'; then
    echo "WARNING: line coverage ${PCT}% is below the configured threshold ${THRESHOLD}%." >&2
    if [ "$STRICT" = "1" ]; then
        echo "ECERT_COVERAGE_STRICT=1, failing the run." >&2
        exit 2
    fi
fi

echo "==> Coverage run finished successfully."
exit 0
