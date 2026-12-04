#!/usr/bin/env bash
#
# wait-for-db.sh — block until MySQL accepts connections.
#
# Reuses the same ECERT_TEST_MYSQL_* variables the test suite reads, so it can be called
# from any working directory. When a local mysqladmin client is missing, it falls back to
# pinging through the dev-db Docker container.
#
# Exit codes: 0 = ready, 1 = timed out or no usable client.

set -uo pipefail

HOST="${ECERT_TEST_MYSQL_SERVER:-127.0.0.1}"
PORT="${ECERT_TEST_MYSQL_PORT:-3306}"
USER="${ECERT_TEST_MYSQL_USER:-ecert}"
PASSWORD="${ECERT_TEST_MYSQL_PASSWORD:-ecertpass}"
TIMEOUT="${DB_WAIT_TIMEOUT:-120}"
CONTAINER="${ECERT_MYSQL_CONTAINER:-ecert-mysql}"

ping_once() {
    if command -v mysqladmin >/dev/null 2>&1; then
        MYSQL_PWD="$PASSWORD" mysqladmin --connect-timeout=2 \
            -h"$HOST" -P"$PORT" -u"$USER" ping >/dev/null 2>&1 && return 0
    fi
    if command -v docker >/dev/null 2>&1 \
        && docker ps --format '{{.Names}}' 2>/dev/null | grep -qx "$CONTAINER"; then
        docker exec "$CONTAINER" mysqladmin --connect-timeout=2 \
            -u"$USER" -p"$PASSWORD" ping >/dev/null 2>&1 && return 0
    fi
    return 1
}

deadline=$((SECONDS + TIMEOUT))
while (( SECONDS < deadline )); do
    if ping_once; then
        echo "MySQL is ready on ${HOST}:${PORT}."
        exit 0
    fi
    sleep 2
done

echo "Timed out after ${TIMEOUT}s waiting for MySQL on ${HOST}:${PORT}." >&2
exit 1
