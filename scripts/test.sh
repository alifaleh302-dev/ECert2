#!/usr/bin/env bash
#
# test.sh — build and run the full ECert test suite serially.
#
# The suite creates and drops throwaway MySQL databases, so two runs must never overlap.
# Every run is therefore wrapped in an advisory flock; the lock file defaults to the shared
# /workspace/.test.lock and falls back to a writable temp location when that is unavailable.
#
# Usage:
#   scripts/test.sh [dotnet test arguments...]
#   scripts/test.sh --filter FullyQualifiedName~Concurrency
#
# Environment overrides:
#   ECERT_TEST_MYSQL_SERVER / _PORT / _USER / _PASSWORD   MySQL connection
#   ECERT_TEST_LOCK                                       lock file path
#   DOTNET                                                dotnet executable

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

LOCK="${ECERT_TEST_LOCK:-/workspace/.test.lock}"
if ! ( : >>"$LOCK" ) 2>/dev/null; then
    LOCK="${TMPDIR:-/tmp}/ecert-test.lock"
    echo "Falling back to lock file ${LOCK}." >&2
fi

cd "$ROOT"

echo "==> Building ECert.slnx"
if ! "$DOTNET" build ECert.slnx; then
    echo "Build failed." >&2
    exit 1
fi

# Blocking exclusive lock; released automatically when the script exits.
exec 9>"$LOCK"
echo "==> Waiting for the test lock (${LOCK})"
if ! flock 9; then
    echo "Could not acquire the test lock." >&2
    exit 1
fi

echo "==> Running the full suite serially"
"$DOTNET" test ECert.slnx --no-build "$@"
status=$?

echo "==> Test run finished with exit code ${status}"
exit "$status"
