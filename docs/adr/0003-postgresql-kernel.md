# ADR 0003: The PostgreSQL kernel

Status: accepted (issues #24, #25, #26, #27). Date: 2026-11-05.

Decisions made while porting the own-tables spike (`spikes/kernel`, results in
`docs/spikes/results/q1-q2-q4-q5-own-tables.md`) to `src/NewDay.Kernel/Postgres` (namespace
`NewDay.Kernel.Postgres`, inside the kernel project), where the design doc and ADR 0001 leave a
choice open.

1. **Own tables.** Q1 is decided: own tables, Marten rejected (spike #18). The executor reaches
   events only through the internal `EventStore` class (append in the kernel's transaction, read
   all, read by command, read committed below the high-water mark), which keeps the store's SQL in
   one place. The rule it keeps: nothing is written before the executor holds its locks.
2. **The event table is the transactional outbox.** Events commit in the same transaction as
   projections, journal and numbers. Subscribers read the `event` table below the high-water mark
   (`pg_snapshot_xmin`) in (transaction id, position) order and keep their cursor in
   `subscriber_position`. There is no second outbox table to keep in step. Async reactors are one
   such subscriber (`AsyncReactorDispatch`).
3. **Commit order** is the reworded invariant (#180): no event skipped; in commit order for any two
   commands that touch a common stream, number series or setting. It rests on taking every advisory
   lock before the first write, which the executor asserts after every lock it takes. Delivery is
   exactly once while a subscriber runs and at least once across a crash between handling and
   storing its position, so handlers stay idempotent; a stored position never moves backwards.
4. **Phase 2 decides again under its locks.** Phase 2 takes advisory locks in key order (shared for
   streams read, exclusive for streams written and series drawn, shared on the company's period
   calendar when the plan posts), then checks the read set. If a read changed, it runs the pure plan
   again on the locked view. That decision stands if the held locks cover it. If it needs more (for
   example the invoice stream of a new number), it tries them without waiting, since taking them out
   of key order must not deadlock; if one is busy, it starts over taking the union first. This is
   ADR 0001 point 2 made concrete: a number taken by another commit costs one more decision in the
   same transaction, not a new phase 1.
5. **Idempotency storage.** `plan_log` and `command_log` keep a SHA-256 of the canonical
   fingerprints (`KernelIdempotency`, shared with the in-memory kernel). A duplicate's result is
   rebuilt from `command_log` (the decided command and its numbers), `event` and the journal; read
   sets are not stored. A refusal checks the logs once more, so a retry racing its own first attempt
   gets the stored result rather than a refusal decided on the first attempt's effects.
6. **Built-in kernel commands.** Every catalog contains the kernel's own commands under the
   reserved name `kernel` (not listed in `ModuleCatalog.Modules`): `period.open`, `period.soft-close`,
   `period.close`, `period.reopen`, `number-series.define` (which gains families and the company prefixes record) and
   `number-series.index-prefixes` (system-only; #549, [spec](../specs/reservation-due-date-numbering-rules.md)). A host cannot leave out the period
   rule by forgetting a module, and finance and country packs create periods and series through
   commands like any other data. Only the kernel's handlers may write the calendar and series
   definition streams; another module's handler or a contributor that tries is refused
   `kernel.reserved-stream`, so no module can bypass their checks.
7. **Number series are per company.** `number_series` is keyed by (company, code) in the tenant's
   database; the in-memory kernel keys its series the same way. A trigger lets the counter only move
   forward. Per-year series are separate codes for now (e.g. `SI-2026`);
   a pattern with a yearly restart is a later change.
8. **Periods.** A company's calendar is one stream (`period/{company}`). The plan runner checks every
   journal entry's posting date and records the verdict as a value read, so closing another period
   never reruns a posting. A company with no periods has no period restriction, and the runner
   records no read for the empty calendar, so module read sets stay as they were; the PostgreSQL
   kernel instead checks every posting's date again under its shared calendar lock (unless the plan
   itself writes the calendar). Once a
   company has periods, a date outside all of them is refused (`period.not-open`). Soft-closed periods
   list the commands that may still post; the roles in the design doc come with authorization (#47).
9. **Compensation is module-owned.** The kernel gives every module `JournalEntry.Reverse` (negated
   lines, original tax date kept) and `PeriodCalendar.FirstOpenOnOrAfter` (the date in the first open
   period). Each posting command's compensating command lives in its module, e.g. the credit memo
   for a sales invoice.
10. **Unbalanced entries.** `JournalEntry` cannot be built unbalanced; a handler that tries
    (`UnbalancedEntryException`) is refused `kernel.unbalanced-entry`. The deferred trigger is the
    last line of defence for anything that reaches the table another way.
11. **Schema.** Migrations are a list in code (`KernelSchema`), applied in one transaction under an
    advisory lock and recorded in `kernel_schema_version`; a database newer than the code is refused,
    and a current one is not touched (no DDL). By default the kernel migrates on first use, which
    suits local development. In a deployment the role the application runs as should not own the
    kernel's tables, since an owner can disable triggers: migrate with an owner role and set
    `MigrateOnFirstUse` off. The roles themselves are an open deployment task.
12. **Audit and history on PostgreSQL** (ADR 0002, audit and explain). The commit batch writes
    `AuditTrail.Build` output to the append-only `audit_record` table (unique command id), so a
    committed command never lacks its record. Journal lines store `party_kind`/`party_id`.
    `PostgresKernel` implements `IKernelHistory` in SQL: totals with `SUM`/`COUNT`, pages keyset by
    entry id (so `PostedEntry.Sequence` is the entry id, increasing but not gapless), audit records,
    events by command and a stream's events. A database holds one tenant, so the tenant argument
    does not filter. Commit times are kept at microsecond precision everywhere.
13. **The high-water mark stays server-wide; catch-up waits for it.** `pg_snapshot_xmin` counts
    every transaction with an id on the server: another tenant's command, an autovacuum ANALYZE.
    While one runs, a poll can return nothing although events have committed; nothing is lost and
    delivery resumes when it ends. A per-database mark would mean telling which database each
    in-flight xid belongs to (`pg_stat_activity`), which is not consistent with the snapshot and
    could let a cursor pass a transaction that then commits, skipping its events. So the mark stays
    as it is, and "caught up" means "past every event committed before the call":
    `ReadModelProjector.CatchUpAsync` and `EventSubscriber.CatchUpAsync` wait for that, and
    `EventSubscriber.WaitUntilDeliverableAsync` waits until a poll can see everything committed so
    far. Tests use these instead of treating an empty poll as caught up (#208). A separate server per
    test class would not remove the cause, since autovacuum runs on every server.
