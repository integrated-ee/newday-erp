#!/usr/bin/env bash
# Restore drill for a backup made by tools/backup-local.sh (#369). Restores it into a throwaway PostgreSQL container
# of the backup's major version that removes itself (docker run --rm), runs the checks the backup was taken with
# (its own checks.sql) and compares them with the backup-time output: every table's row count, the trial balance per
# company and account, and the ledger invariants. Also checks the blob archive against its file list. It never
# touches the running stack. Exit 0 only when everything matches.
#
# Usage: tools/restore-local.sh BACKUP_DIR
set -euo pipefail

dir="${1:?usage: restore-local.sh BACKUP_DIR}"
dir="$(cd "$dir" && pwd)"
[ -f "$dir/manifest.txt" ] || { echo "$dir has no manifest.txt: not a complete backup" >&2; exit 1; }

echo "Checking checksums"
files=0
while IFS='|' read -r kind name size sum; do
  [ "$kind" = file ] || continue
  files=$((files + 1))
  [ -f "$dir/$name" ] || { echo "  missing: $name" >&2; exit 1; }
  [ "$(sha256sum "$dir/$name" | cut -d' ' -f1)" = "$sum" ] || { echo "  checksum differs: $name" >&2; exit 1; }
done < "$dir/manifest.txt"
[ -f "$dir/checks.sql" ] || { echo "the backup has no checks.sql" >&2; exit 1; }

# Every counts file needs its dump, and every dump its counts file; at least one data dump.
ls "$dir"/data/*.dump > /dev/null 2>&1 || { echo "the backup has no data dump" >&2; exit 1; }
for f in "$dir"/data/*.dump "$dir"/keys/*.dump; do
  [ -f "$f" ] || continue
  [ -f "$dir/counts-$(basename "$f" .dump).txt" ] || { echo "no counts for $(basename "$f")" >&2; exit 1; }
done
for c in "$dir"/counts-*.txt; do
  db=$(basename "$c" .txt); db=${db#counts-}
  [ -f "$dir/data/$db.dump" ] || [ -f "$dir/keys/$db.dump" ] || { echo "no dump for $db" >&2; exit 1; }
done

if grep -q '^blobs|none$' "$dir/manifest.txt"; then
  echo "No blobs in this backup (taken with --no-blobs)"
else
  [ -f "$dir/blobs.tar.gz" ] && [ -f "$dir/blobs-list.txt" ] || { echo "the blob archive or its list is missing" >&2; exit 1; }
  tar --force-local -tzf "$dir/blobs.tar.gz" > "$dir/.blobs-check.tmp" || { echo "the blob archive cannot be read" >&2; exit 1; }
  if grep -v '/$' "$dir/.blobs-check.tmp" | LC_ALL=C sort | diff -q - "$dir/blobs-list.txt" > /dev/null; then
    echo "Blob archive: $(wc -l < "$dir/blobs-list.txt" | tr -d ' ') files, as listed at backup time"
    rm -f "$dir/.blobs-check.tmp"
  else
    rm -f "$dir/.blobs-check.tmp"; echo "the blob archive differs from its list" >&2; exit 1
  fi
fi

major=$(grep '^postgres|' "$dir/manifest.txt" | cut -d'|' -f2 | cut -d. -f1)
[[ $major =~ ^[0-9]+$ ]] || major=17

# Windows (Git Bash) needs a Windows path for the bind mount and no conversion of the container paths.
mount="$dir"
command -v cygpath > /dev/null 2>&1 && mount="$(cygpath -w "$dir")"
name="newday-restore-drill-$$"
echo "Restoring into a throwaway postgres:$major container ($name, removed when it stops)"
MSYS_NO_PATHCONV=1 docker run --rm -i --name "$name" \
  -e POSTGRES_PASSWORD=restore-drill -e PGPASSWORD=restore-drill \
  -v "$mount:/backup:ro" \
  "postgres:$major" bash -s <<'DRILL'
set -euo pipefail
docker-entrypoint.sh postgres > /tmp/pg.log 2>&1 &
for i in $(seq 1 60); do pg_isready -h 127.0.0.1 -U postgres -q && break; sleep 1; done
sleep 2; pg_isready -h 127.0.0.1 -U postgres -q
psql -h 127.0.0.1 -U postgres -q -f /backup/globals.sql > /dev/null 2>&1 || true
rc=0
for f in /backup/data/*.dump /backup/keys/*.dump; do
  [ -f "$f" ] || continue
  db=$(basename "$f" .dump)
  createdb -h 127.0.0.1 -U postgres "$db"
  pg_restore -h 127.0.0.1 -U postgres -d "$db" --exit-on-error "$f"
  psql -h 127.0.0.1 -U postgres -d "$db" -At -q -v ON_ERROR_STOP=1 -f /backup/checks.sql > "/tmp/counts-$db.txt"
  if diff -u "/backup/counts-$db.txt" "/tmp/counts-$db.txt" > "/tmp/diff-$db.txt"; then
    echo "  $db: $(grep -c '^table|' "/tmp/counts-$db.txt") tables and $(grep -c '^balance|' "/tmp/counts-$db.txt") account balances match"
  else
    echo "  $db: DIFFERS from the backup-time checks:"; cat "/tmp/diff-$db.txt"; rc=1
  fi
  if grep -q '^ledger|' "/tmp/counts-$db.txt"; then
    line=$(grep '^ledger|' "/tmp/counts-$db.txt")
    echo "  $db ledger: $line"
    case "$line" in
      *"|balanced|true|unbalanced_entries|0") ;;
      *) echo "  $db: the ledger does not balance"; rc=1 ;;
    esac
  fi
done
exit $rc
DRILL
echo "Restore drill passed: $dir"
