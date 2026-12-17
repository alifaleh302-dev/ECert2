#!/usr/bin/env bash
#
# dev-db.sh — provide a local MySQL 8 for the test suite.
#
# Idempotent: if a MySQL server already answers on HOST:PORT with the test credentials it is
# reused as-is; otherwise a Docker container named ecert-mysql is started (or restarted) and
# published on the same port. In both cases the `ecert` database is created if missing.
#
# Works from any working directory. All values are overridable through the environment.

set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

HOST="${ECERT_TEST_MYSQL_SERVER:-127.0.0.1}"
PORT="${ECERT_TEST_MYSQL_PORT:-3306}"
USER="${ECERT_TEST_MYSQL_USER:-ecert}"
PASSWORD="${ECERT_TEST_MYSQL_PASSWORD:-ecertpass}"
DATABASE="${ECERT_TEST_MYSQL_DATABASE:-ecert}"
CONTAINER="${ECERT_MYSQL_CONTAINER:-ecert-mysql}"
ROOT_PASSWORD="${ECERT_MYSQL_ROOT_PASSWORD:-rootpass}"
IMAGE="${ECERT_MYSQL_IMAGE:-mysql:8.0}"

server_ready() {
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

run_sql() {
    local sql="$1"
    if command -v mysql >/dev/null 2>&1; then
        MYSQL_PWD="$PASSWORD" mysql -h"$HOST" -P"$PORT" -u"$USER" -e "$sql"
        return
    fi
    docker exec -i "$CONTAINER" mysql -u"$USER" -p"$PASSWORD" -e "$sql"
}

if server_ready; then
    echo "Reusing the MySQL server already listening on ${HOST}:${PORT}."
else
    if ! command -v docker >/dev/null 2>&1; then
        echo "No MySQL is reachable on ${HOST}:${PORT} and Docker is not installed." >&2
        exit 1
    fi
    if ! docker info >/dev/null 2>&1; then
        echo "No MySQL is reachable and the Docker daemon is not available." >&2
        echo "Start Docker (or a local MySQL) and retry." >&2
        exit 1
    fi

    if docker ps -a --format '{{.Names}}' | grep -qx "$CONTAINER"; then
        echo "Reusing Docker container '${CONTAINER}'."
        if [ "$(docker inspect -f '{{.State.Running}}' "$CONTAINER")" != "true" ]; then
            docker start "$CONTAINER" >/dev/null
        fi
    else
        echo "Creating Docker container '${CONTAINER}' (${IMAGE}) on ${HOST}:${PORT}..."
        docker run -d --name "$CONTAINER" \
            -e MYSQL_ROOT_PASSWORD="$ROOT_PASSWORD" \
            -e MYSQL_DATABASE="$DATABASE" \
            -e MYSQL_USER="$USER" \
            -e MYSQL_PASSWORD="$PASSWORD" \
            -p "${PORT}:3306" \
            "$IMAGE" >/dev/null
    fi

    # The container needs a moment before it accepts connections.
    "$ROOT/scripts/wait-for-db.sh"
fi

run_sql "CREATE DATABASE IF NOT EXISTS \`${DATABASE}\` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;"

# The mysql image creates the app user with rights on its own database only, but the test suite
# creates ecert_test_* databases. Grant the pattern from inside the container as root.
if command -v docker >/dev/null 2>&1 \
    && docker ps --format '{{.Names}}' 2>/dev/null | grep -qx "$CONTAINER"; then
    docker exec "$CONTAINER" mysql -uroot -p"$ROOT_PASSWORD" -e \
        "GRANT ALL PRIVILEGES ON \`ecert\_test\_%\`.* TO '${USER}'@'%'; FLUSH PRIVILEGES;" \
        >/dev/null 2>&1 \
        || echo "Warning: could not grant test-database privileges to '${USER}'; the test suite may fail." >&2
fi

echo "MySQL is ready. Database '${DATABASE}' exists; user '${USER}' can create test databases."
