#!/usr/bin/env bash
# Backs up the local New Day stack (aspire run): every database of the local PostgreSQL and the server's blob folder.
# A stopgap until production backups (#45); see docs/runbooks/local-backup.md. Issue #369.
#
# Usage: tools/backup-local.sh [--to DIR] [--blobs DIR | --no-blobs] [--keep N] [--keep-keys-days D]
#   --to DIR             where backups go (default: $NEWDAY_BACKUP_DIR or ~/newday-backups)
#   --blobs DIR          the server's blob folder (default: $NEWDAY_BLOB_DIR or src/NewDay.Server/.data/blobs of
#                        this checkout); a missing folder is an error unless --no-blobs is given
#   --keep N             after a good backup, delete all but the newest N complete backups (N >= 1; default: keep all)
#   --keep-keys-days D   delete the keys/ part of backups older than D days (default 14, the key-store backup
#                        retention of docs/specs/slice-4/personal-data.md open question 2; 0 keeps keys forever)
#
# Writes DIR/<UTC timestamp>/ with:
#   data/<db>.dump      pg_dump -Fc of each database except the key database
#   keys/<db>.dump      the key database ({db}_keys), kept apart as the erasure design expects (#51)
#   globals.sql         roles, without password hashes
#   blobs.tar.gz        the blob folder (attachments, rendered PDFs), and blobs-list.txt, its sorted file list
#   checks.sql          the checks used, so a later drill compares like with like
#   counts-<db>.txt     the checks' output, taken in the dump's own snapshot
#   manifest.txt        sha256 and size of every file; written last, so a folder without it is not a backup
# The database password is used inside the container only and never printed or written.
set -euo pipefail
# Git Bash must not rewrite container paths (/tmp/...); host paths are converted explicitly (host()).
export MSYS_NO_PATHCONV=1

root="$(cd "$(dirname "$0")/.." && pwd)"
to="${NEWDAY_BACKUP_DIR:-$HOME/newday-backups}"
blobs="${NEWDAY_BLOB_DIR:-$root/src/NewDay.Server/.data/blobs}"
no_blobs=""
keep=""
keep_keys_days=14
while [ $# -gt 0 ]; do
  case "$1" in
    --to) to="$2"; shift 2 ;;
    --blobs) blobs="$2"; shift 2 ;;
    --no-blobs) no_blobs=1; shift ;;
    --keep) keep="$2"; shift 2 ;;
    --keep-keys-days) keep_keys_days="$2"; shift 2 ;;
    *) echo "unknown argument: $1" >&2; exit 2 ;;
  esac
done
if [ -n "$keep" ] && ! [[ $keep =~ ^[1-9][0-9]*$ ]]; then echo "--keep needs a whole number of at least 1" >&2; exit 2; fi
[[ $keep_keys_days =~ ^[0-9]+$ ]] || { echo "--keep-keys-days needs a whole number" >&2; exit 2; }
command -v cygpath > /dev/null 2>&1 && to="$(cygpath -u "$to")" && blobs="$(cygpath -u "$blobs")"
if [ -z "$no_blobs" ] && [ ! -d "$blobs" ]; then
  echo "No blob folder at $blobs. Run from the checkout the stack runs from, pass --blobs DIR, or --no-blobs." >&2
  exit 1
fi

container=$(docker ps --filter volume=newday-postgres-data --format '{{.Names}}' | head -n 1)
if [ -z "$container" ]; then
  echo "No running container uses the volume newday-postgres-data. Start the stack (aspire run) first." >&2
  exit 1
fi

stamp=$(date -u +%Y%m%dT%H%M%SZ)
dir="$to/$stamp"
mkdir -p "$to"
mkdir "$dir"   # not -p: two runs in the same second must not share a folder
mkdir "$dir/data" "$dir/keys"
cp "$root/tools/backup-counts.sql" "$dir/checks.sql"

work="/tmp/newday-backup-$stamp"
in_container() { docker exec -i "$container" "$@"; }
# docker cp needs a host path Docker understands: a Windows path under Git Bash.
host() { if command -v cygpath > /dev/null 2>&1; then cygpath -w "$1"; else printf '%s' "$1"; fi; }
cleanup() { docker exec "$container" rm -rf "$work" > /dev/null 2>&1 || true; }
trap cleanup EXIT
in_container mkdir -p "$work"
MSYS_NO_PATHCONV=1 docker cp "$(host "$root/tools/backup-db-in-container.sh")" "$container:$work/dump.sh" > /dev/null
MSYS_NO_PATHCONV=1 docker cp "$(host "$dir/checks.sql")" "$container:$work/checks.sql" > /dev/null

dbs=$(in_container sh -c 'PGPASSWORD=$POSTGRES_PASSWORD psql -U $POSTGRES_USER -d postgres -Atc "select datname from pg_database where not datistemplate and datname <> '"'"'postgres'"'"'"' | tr -d '\r')
data_dbs=$(printf '%s\n' $dbs | grep -v '_keys$' | sort || true)
key_dbs=$(printf '%s\n' $dbs | grep '_keys$' | sort || true)
[ -n "$data_dbs" ] || { echo "No databases found in $container." >&2; exit 1; }

echo "Backing up from $container to $dir"
in_container sh -c 'PGPASSWORD=$POSTGRES_PASSWORD pg_dumpall -U $POSTGRES_USER --globals-only --no-role-passwords' > "$dir/globals.sql"
# Data first, keys after: a key created after the data snapshot is harmless; a key missing for data in the dump is not.
for db in $data_dbs $key_dbs; do
  sub=data
  case "$db" in *_keys) sub=keys ;; esac
  in_container bash "$work/dump.sh" "$db" "$work"
  MSYS_NO_PATHCONV=1 docker cp "$container:$work/$db.dump" "$(host "$dir/$sub/$db.dump")" > /dev/null
  MSYS_NO_PATHCONV=1 docker cp "$container:$work/counts-$db.txt" "$(host "$dir/counts-$db.txt")" > /dev/null
  echo "  $db: $(wc -c < "$dir/$sub/$db.dump" | tr -d ' ') bytes, $(grep -c '^table|' "$dir/counts-$db.txt") tables"
done

if [ -z "$no_blobs" ]; then
  tar --force-local -czf "$dir/blobs.tar.gz" -C "$(dirname "$blobs")" "$(basename "$blobs")"
  tar --force-local -tzf "$dir/blobs.tar.gz" | grep -v '/$' | LC_ALL=C sort > "$dir/blobs-list.txt"
  echo "  blobs: $(wc -l < "$dir/blobs-list.txt" | tr -d ' ') files"
fi

{
  echo "created_utc|$stamp"
  echo "container|$container"
  echo "postgres|$(in_container sh -c 'PGPASSWORD=$POSTGRES_PASSWORD psql -U $POSTGRES_USER -d postgres -Atc "show server_version"' | tr -d '\r')"
  echo "checkout|$(git -C "$root" rev-parse HEAD 2>/dev/null || echo unknown)"
  echo "blobs|$([ -n "$no_blobs" ] && echo none || echo "$blobs")"
  (cd "$dir" && find . -type f ! -name 'manifest.txt*' | LC_ALL=C sort | while read -r f; do
    echo "file|${f#./}|$(wc -c < "$f" | tr -d ' ')|$(sha256sum "$f" | cut -d' ' -f1)"
  done)
} > "$dir/manifest.txt.tmp"
mv "$dir/manifest.txt.tmp" "$dir/manifest.txt"
echo "Backup done: $dir"

# Retention, only over complete backups (a folder with a manifest).
complete=$(ls -1d "$to"/[0-9]*T[0-9]*Z 2>/dev/null | while read -r d; do if [ -f "$d/manifest.txt" ]; then echo "$d"; fi; done | sort)
if [ "$keep_keys_days" -gt 0 ]; then
  cutoff=$(date -u -d "-$keep_keys_days days" +%Y%m%dT%H%M%SZ)
  for d in $complete; do
    if [[ "$(basename "$d")" < "$cutoff" ]] && [ -d "$d/keys" ]; then
      rm -rf "$d/keys"; echo "  removed keys/ of $(basename "$d") (older than $keep_keys_days days)"
    fi
  done
fi
if [ -n "$keep" ]; then
  printf '%s\n' $complete | head -n "-$keep" | while read -r old; do
    if [ -n "$old" ] && [ "$old" != "$dir" ]; then rm -rf "$old"; echo "  removed old backup $(basename "$old")"; fi
  done
fi
echo "Test it: tools/restore-local.sh \"$dir\""
