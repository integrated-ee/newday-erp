# Local backup and restore drill (stopgap until #45)

The local stack (`aspire run`) keeps its data in the Docker volume `newday-postgres-data` and in the blob folder `src/NewDay.Server/.data/blobs` of the checkout the stack runs from (`ai_erp`).

When that data is worth keeping, for example a company's books entered for a trial, one lost volume or folder loses it. Until production backups exist (#45), back it up with these tools. Issue #369.

## Back up

Run from the checkout the stack runs from, while the stack is running:

```bash
tools/backup-local.sh                                  # to ~/newday-backups/<UTC time>/
tools/backup-local.sh --to /d/Backups/newday --keep 30
```

Each backup is a folder. `manifest.txt` is written last, so a folder without it is not a backup.

| File | Content |
|---|---|
| `data/newday.dump` | `pg_dump -Fc` of the database: events, ledger, records, identity |
| `keys/newday_keys.dump` | the personal-data key database, dumped after the data |
| `globals.sql` | roles, without password hashes |
| `blobs.tar.gz`, `blobs-list.txt` | attachments and rendered PDFs, and the list of their files |
| `checks.sql` | the checks below, copied so a later drill compares like with like |
| `counts-<db>.txt` | the checks' output |
| `manifest.txt` | sha256 and size of every file, the PostgreSQL version and the checkout's commit |

The checks in `counts-<db>.txt` are taken **in the dump's own snapshot**, so they describe exactly what the dump holds even while the server writes. They are:
- the exact row count of every table;
- the trial balance per company and account;
- the ledger invariants: the whole ledger balances, and no entry is unbalanced.

The database password is used inside the container only. It is never printed or written.

Options:
- `--blobs DIR`: the blob folder, if the stack runs from another checkout. A missing folder is an error; pass `--no-blobs` to back up without it, on purpose.
- `--keep N`: keep the newest N complete backups (N ≥ 1).
- `--keep-keys-days D`: see personal data below.

## Test a backup (restore drill)

```bash
tools/restore-local.sh ~/newday-backups/<backup>
```

The drill:
1. checks every checksum, the dumps against the counts files, and the blob archive against its list;
2. restores the dumps into a throwaway container of the backup's PostgreSQL major version (`docker run --rm`, named `newday-restore-drill-<pid>`);
3. runs the backup's own `checks.sql` and compares the output with the backup-time output;
4. fails on any difference, or if the ledger does not balance.

It never touches the running stack. Run it after the first backup to a new place, and monthly.

First drill, 2 Dec 2026:
- 32 tables plus the key database;
- 74 account balances;
- 448 ledger lines, balanced;
- 6 blobs.

All matched. A copy with one changed balance failed the drill, as it should.

## Restore for real

1. Stop the stack.
2. Make one more backup of what is there, if anything.
3. Recreate the volume (Villem's decision: it deletes the current data).
4. Start PostgreSQL.
5. Restore:
   - `globals.sql`, then each dump into a database of the same name, with `pg_restore -d <db> --exit-on-error`;
   - `blobs.tar.gz` into `src/NewDay.Server/.data/`.
6. Start the stack. The kernel's migration at its first use moves the server's transaction counter if it has to
   (below).
7. Compare the trial balance with the report you trust (see personal data for the erasure log).

## The transaction counter after a restore (#430)

Events, journal entries and the subscribers' and read models' cursors keep the transaction ids of the server that wrote
them, and a cursor lets through only events with a higher id. On a new server, or a recreated volume, the counter
starts low, so without a fix new events would never reach the subscribers and read models.

**This is automatic.** The kernel's migration compares the highest `tx_id` stored in the kernel's tables with the
server's next transaction id, before anything else is written. With migration on (`Database:MigrateOnStartup`, the
local stack's default) that happens at the kernel's first use after the start; in a deployment it is the
`NewDay.Server migrate` job. When the counter is behind, it runs empty transactions until it is one past the highest
stored id. When it is ahead, the normal case, it only reads. Run the migration before anything posts on the restored
database: a server with `Database:MigrateOnStartup` off does not move the counter until the `migrate` job has run.

**The limit.** It runs at most `Database:MaxTransactionCatchUp` empty transactions: default 50,000,000, at most
1,000,000,000; 0 never moves the counter. Further behind, it refuses with `TransactionCounterBehindException` and
changes nothing. The message gives the highest stored id and the gap.

**What it costs.**
- WAL: about 40-50 bytes per id, so about 2 GB for 50 million. Make sure the server's disk has room.
- Time: roughly 200,000 ids a second on a laptop, slower on burstable servers (Azure's B-series), so 50 million take
  about four minutes locally and can take much longer there.
- The deployment's `migrate` job has a `replicaTimeout` of 600 s (`infra/live/apps.bicep`). For a large gap, raise
  it for that run, or advance the counter by hand first (below).
- An interrupted run is not lost: the ids it used stay used, and the next migration goes on from where the counter
  stands. Running it again converges.

**When it refuses,** either:
- raise `Database:MaxTransactionCatchUp` to at least the gap and migrate again; or
- advance the counter by hand, as the owner, with the highest stored id from the message, and migrate again:

  ```sql
  DO $$ BEGIN WHILE pg_current_xact_id() < '<highest stored id>'::xid8 LOOP COMMIT; END LOOP; END $$;
  ```

  Run it on its own: it fails inside `BEGIN`, with `psql -1`, or with other statements in the same `psql -c`. A
  session `statement_timeout` or `transaction_timeout` stops it; set them to 0 first.

A gap that large means the dump came from a server that has run far more transactions than this one. Moving the counter
that far takes long and needs autovacuum to keep up, which is why it is not done without asking.

The drill (`tools/restore-local.sh`) only compares the checks and never starts the kernel, so it has no counter step.
The kernel's tests restore a dump onto a fresh server behind it and check that new events reach subscribers and read
models (`RestoreTransactionCounterTests`).

## Personal data (#51)

- **What is sealed.** People's fields in events, records and read models are sealed (AES-GCM-SIV) under keys in `newday_keys`, and `data/` holds them sealed.
- **What is not sealed** (`docs/specs/slice-4/personal-data.md`, known limits):
  - e-mail recipients, inbound senders and the address-flag stream key, which are unattributed (#349);
  - files in `blobs.tar.gz`: invoices, PDFs and attachments, which name people in plaintext. Encrypting stored files is increment 2 of that spec.

  Treat the whole backup as personal data.
- **Erasure and old key backups.** Erasure replaces a key with a tombstone in the live key database. An older `keys/` dump still holds the old key, so restoring it would make an erased person readable again. Two rules follow:
  - **Retention.** `--keep-keys-days` (default 14) deletes the `keys/` part of backups older than that. 14 days is the key-store backup retention in the spec's open question 2; change it only together with that decision. Without its keys an old backup's sealed fields cannot be read; only the plaintext parts remain usable.
  - **Separation.** Keep `keys/` apart from `data/` if you copy backups elsewhere.
- **The erasure log.** It lives outside the databases, in the folder `PersonalData:ErasureLogDirectory`. Locally it is not configured yet, so erasure is refused (`erasure-log-missing`) and there is no log. Once it is configured:
  - Back up its folder apart from the databases. This script does not.
  - Never restore an older copy over the live log (PD37: the server refuses to start).
  - Start a restored database against the live log: when the log is ahead of the database, the kernel applies the missing erasures at start by itself (spec decision 7, PD40). There is no manual step.

## Not automated (Villem's decisions)

- **Schedule.** Only Windows is shown: Task Scheduler, daily while the machine is on, only after you choose it. On macOS or Linux, schedule the same command with cron or launchd.

  `schtasks /Create /SC DAILY /ST 22:00 /TN "New Day backup" /TR "\"C:\Program Files\Git\bin\bash.exe\" -lc 'cd /c/Users/<you>/projects/ai_erp && tools/backup-local.sh --keep 30'"`

  The backup needs the stack running. At a time when `aspire run` is not running it fails, and nobody is told. Check the task's *Last Run Result* now and then (Task Scheduler, or `schtasks /Query /TN "New Day backup" /V /FO LIST`).
- **A copy off this machine.** For example a OneDrive or external-disk folder for `data/` and the blobs, and another place for `keys/`. A backup on the same disk does not survive a lost laptop.
