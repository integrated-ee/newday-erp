#!/usr/bin/env bash
# Runs inside the PostgreSQL container (copied there by tools/backup-local.sh, #369). Dumps one database and runs
# the checks in the same snapshot, so the counts describe exactly what the dump holds even while the server writes.
# Usage (in the container): bash backup-db-in-container.sh <db> <work dir holding checks.sql>
# Writes <work dir>/<db>.dump and <work dir>/counts-<db>.txt. The password comes from the container's environment.
set -euo pipefail
db="$1"; work="$2"
export PGPASSWORD="$POSTGRES_PASSWORD"
user="$POSTGRES_USER"

coproc PSQL { psql -U "$user" -d "$db" -At -q -v ON_ERROR_STOP=1; }
echo "begin transaction isolation level repeatable read, read only; select pg_export_snapshot();" >&"${PSQL[1]}"
read -r -t 60 snapshot <&"${PSQL[0]}"
[ -n "$snapshot" ] || { echo "no snapshot for $db" >&2; exit 1; }

pg_dump -U "$user" -d "$db" -Fc --snapshot="$snapshot" -f "$work/$db.dump"

echo "\\i $work/checks.sql" >&"${PSQL[1]}"
echo "select 'END-OF-CHECKS';" >&"${PSQL[1]}"
: > "$work/counts-$db.txt"
while read -r -t 300 line <&"${PSQL[0]}"; do
  [ "$line" = END-OF-CHECKS ] && break
  printf '%s\n' "$line" >> "$work/counts-$db.txt"
done
[ "$line" = END-OF-CHECKS ] || { echo "the checks of $db did not finish" >&2; exit 1; }
echo "commit;" >&"${PSQL[1]}"
exec {PSQL[1]}>&-
wait
pg_restore --list "$work/$db.dump" > /dev/null
