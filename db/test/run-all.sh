#!/usr/bin/env bash
# Builds a throwaway VoltDB from the repo inside a SQL Server container, the way the
# integration tests do: test baseline, then every migration in order — then 001 onward
# AGAIN, because those promise to be safe to re-run and the second pass is what checks it.
#
#   docker run -d --name volt-sql-test -e ACCEPT_EULA=Y -e 'MSSQL_SA_PASSWORD=Volt_Test_Pass1!' \
#     -p 14333:1433 mcr.microsoft.com/mssql/server:2022-latest
#   db/test/run-all.sh            # container name defaults to volt-sql-test
#
# Never point this at a real database: it DROPS VoltDB first.
set -euo pipefail

CONTAINER="${1:-volt-sql-test}"
PASSWORD="${MSSQL_SA_PASSWORD:-Volt_Test_Pass1!}"
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
SQLCMD=(docker exec "$CONTAINER" /opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -P "$PASSWORD" -b)

docker exec "$CONTAINER" mkdir -p /tmp/volt
docker cp "$ROOT/db/test/000_baseline_users_learningcontent.sql" "$CONTAINER:/tmp/volt/" >/dev/null
for f in "$ROOT"/db/migrations/*.sql; do docker cp "$f" "$CONTAINER:/tmp/volt/" >/dev/null; done

"${SQLCMD[@]}" -Q "IF DB_ID('VoltDB') IS NOT NULL BEGIN ALTER DATABASE VoltDB SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE VoltDB; END; CREATE DATABASE VoltDB;"
"${SQLCMD[@]}" -i /tmp/volt/000_baseline_users_learningcontent.sql >/dev/null

for pass in 1 2; do
  for f in "$ROOT"/db/migrations/*.sql; do
    name="$(basename "$f")"
    # 000 builds the Assessment schema from nothing and makes no re-run promise.
    if [ "$pass" = 2 ] && [ "$name" = "000_AssessmentSchema.sql" ]; then continue; fi
    if ! out="$("${SQLCMD[@]}" -i "/tmp/volt/$name" 2>&1)"; then
      echo "FAILED (pass $pass): $name"; echo "$out" | tail -20; exit 1
    fi
  done
  echo "pass $pass: all migrations applied"
done
