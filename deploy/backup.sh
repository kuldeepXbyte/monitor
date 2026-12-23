#!/bin/sh
# Dumps the database once a day and deletes old dumps. PGHOST/PGUSER/PGPASSWORD/PGDATABASE say which database.
# BACKUP_ONCE=1 makes a single dump and exits (non-zero if it failed).
set -u
umask 077
dir="${BACKUP_DIR:-/backups}"
keep="${BACKUP_KEEP_DAYS:-14}"
while true; do
  file="$dir/dsecure-$(date +%F-%H%M).sql.gz"
  wait=86400
  # Written under a temporary name so a half-finished dump is never mistaken for a backup.
  if pg_dump --clean --if-exists -Z 6 -f "$file.part" && mv "$file.part" "$file"; then
    echo "backup written: $file"
    # Old dumps are only removed after a new one succeeded, so a broken database never empties the folder.
    find "$dir" -name 'dsecure-*.sql.gz' -mtime "+$keep" -delete
  else
    echo "BACKUP FAILED, retrying in 1 hour" >&2
    rm -f "$file.part"
    wait=3600
    [ "${BACKUP_ONCE:-}" = 1 ] && exit 1
  fi
  [ "${BACKUP_ONCE:-}" = 1 ] && exit 0
  sleep "$wait"
done
