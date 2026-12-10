# ADR 0006: Versioned master data, projections and read models, simulate, hot streams

Status: accepted (issues #28, #29, #30; the lock-first default from #25). Date: 2026-11-05.

Decisions made in code for kernel part 2, where the design doc and ADRs 0001–0003 leave a choice
open, or where the code had drifted from the design doc.

## Versioned master data (#29)

1. **Master data and settings are versioned records, not event streams.** The design doc's
   event-sourcing boundary says so ("Master data and settings are versioned tables with a change
   log"), but ADR 0002 point 7 had made master data a stream whose history comes from its events.
   The code now follows the design doc: a module registers a record category with
   `IModuleBuilder.Record<TState>(category)`, a handler saves a whole new state with
   `Decision.Save(record, state)`, and every save is a new version that keeps the command that made
   it. Documents, postings and settlements stay event-sourced. ADR 0002 point 7 still holds for
   event-sourced streams; a record's history comes from its change log instead.
2. **Storage reuses the stream machinery.** A record's current version is its row in the `stream`
   table (its version is the record version), and every version is a row of the append-only
   `record_version` table (PostgreSQL) or `InMemoryKernel.RecordVersions`. So `IReadContext.Get`,
   read sets, advisory locks, phase-2 validation and reruns work for records exactly as for
   streams: two commands that change one record conflict, and the later one decides on the earlier
   one's version. `IReadContext.GetVersion` reads an earlier version; it records the record's
   current version, because versions up to it never change.
3. **A save is the whole state and is never null.** Master data is blocked, not deleted. A save of
   the wrong state type, into a category that is not a record category, or an event appended to a
   record category is refused `kernel.wrong-stream-kind`.
4. **Record changes publish no events.** Subscribers, async reactors and read models see only
   events, so they do not see master-data changes. A module that needs to react to one can still
   emit an event from the same handler into an event stream of its own. A change feed over
   `record_version` is open (it has the command id and time, and could be read like the event table).
5. **Set-back is a command, in two forms.** The kernel's generic `record.restore-version`
   (`RestoreRecordVersion(record, version)`) works for every record category; modules can add
   validators to it. Modules offer their own command where they want their own name and scope
   (`customer.restore-version`, scenario C4) with `MasterData.Restore`. Either one saves the old
   state as a new version, so the history keeps every change (design rule 4), and it refuses
   `record.not-found`, `record.version-not-found` (field `version`) or `record.not-a-record`
   (field `record`). Like `period.*`, the kernel's command is not on REST or MCP yet: a surface
   chooses whether to expose kernel commands.
6. **History.** `IRecordHistory.GetHistoryAsync` reads a record category's change log
   (`IKernelHistory.ReadRecordVersionsAsync`) and the audit records of its commands: one change per
   command, with actor, on-behalf-of, time, command name, before, after and the changed fields; the
   list of events is empty.
7. **Contributors cannot save records yet.** `Contribution` is unchanged; a localization module that
   needs its own fields on a core record (the design doc's "a field on Item is stored in the
   extension's table") will need it. Open.

## Projections and read models (#28)

8. **Two kinds of synchronous projection, both rows of the `stream` table, both written in the
   commit transaction.** The existing per-stream fold (`Projection<TState>`), and a projection keyed
   by event data (`SyncProjection<TEvent, TState>(category, key, apply)`), e.g. credit used per
   customer folded from invoice events of many streams. A keyed row's version counts the events
   folded into it. A plan that changes a row takes its lock exclusively and the store folds the
   plan's events into the row as committed, under that lock; a handler that reads the row records a
   version read. So validation against it (a credit limit, stock on hand) cannot be raced, while
   blind folds (a total, a counter) into one row never rerun each other. Only the kernel writes these
   rows. An event that would key a row with an invalid key (empty, or with '/') is refused
   `kernel.invalid-projection-key`: the projecting module often cannot validate another module's data.
9. **Rebuild.** `KernelRebuild.Streams` folds the event log (event streams and keyed rows) and takes
   each record's latest version from its change log; both kernels use it. `PostgresKernel`
   `.RebuildProjectionsAsync` rewrites the whole `stream` table from it under table locks, as a
   deployment step after a fold changed. Synchronous projections have no version number of their
   own: a fold change ships with that step. Open: detecting a changed fold automatically.
10. **Asynchronous read models are JSON rows keyed by text.** `ReadModel<TRow>(name, version,
    apply)` registers a pure fold from one committed event into the rows (`Get`/`Put`/`Delete`). On
    PostgreSQL, `ReadModelProjector` reads committed events like a subscriber (below the high-water
    mark, in transaction id and position order) and stores each batch's rows and the model's cursor
    in one transaction, under a transaction-scoped advisory lock per model, so every event takes
    effect exactly once and several projectors may run. Rows live in `read_model_row`, the version,
    cursor and last error in `read_model`. A rebuild reads the log in the same order as live delivery,
    so it gives identical rows. A fold that throws rolls its batch back and records the error
    (`ReadModelStatus.Error`); that model waits at the event before and is tried again on each
    catch-up, and other models go on.
11. **Per-projection version means rebuild in place.** When a read model's registered version is
    higher than the one its rows were built with, the next catch-up deletes its rows and folds the
    log again; until it has caught up the model lags. A projector with a lower version (an old build
    still running during a deployment) leaves the model alone. Building the new version beside the
    old one and switching is open, needed once logs are large.
12. **In memory, read models fold right after each commit is complete**, so module tests read them
    at once, and a failing fold stalls only its model (it is not retried until `RebuildReadModel`);
    `RebuildReadModel` folds one again from the log. The host does not run `ReadModelProjector`
    yet: there is no PostgreSQL kernel in the host yet. Typed queries with filters and aggregation
    (the design doc's `query` tool) are later work; `IReadModelStore` gives get, ordered pages and
    status.

## Simulate (#30)

13. **Simulate is still the execute path without the commit.** Its result now also carries the
    record versions a plan would save (`StepResult.Records`, `SavedRecord` with the version it would
    get; on the wire `StepOutcome.Records`), so a simulated country-pack setup lists every record it
    creates. Policy results are not in the result yet: there is no policy engine. Simulate's p95 for
    one document is measured by a test against PostgreSQL in Testcontainers (budget 100 ms).

## Hot streams (#25, decided on #194 item 12)

14. **Lock-first for hot streams is on by default** (`PostgresKernelOptions.HotStreams`). A stream or
    number series whose read changed between phases is hot for `HotStreamWindow` (10 s, on the
    kernel's clock). A plan whose phase-1 locks include a hot key takes them and decides on the locked
    view, whether phase 1 accepted or refused it; its phase-1 decision only names the locks and the
    rows to read. What this changes here is smaller than in the spike: the spike's optimistic path
    restarted from phase 1 on every conflict, while this kernel already decides again under its
    locks in the same transaction when a read changed (ADR 0003 point 4), so the cascade the spike
    measured does not arise from read changes. Lock-first adds that a hot plan's refusal is decided
    on current data (an optimistic plan returns a refusal decided on its snapshot) and that a hot
    plan never validates a stale decision first. Phase 1 cannot be skipped altogether, because a
    plan's locks are known only from a decision. The tracker is per process; instances of the kernel
    do not share it. Measuring the two modes under contention again belongs to a load run, not to CI.

## Other

15. **Schema version 2** adds `record_version`, `read_model` and `read_model_row`.
    `kernel_schema_version` keeps one row, the installed version.
16. **The in-memory kernel truncates commit times to microseconds**, as PostgreSQL stores them, so
    both kernels report the same `CommittedAt` under a real clock (#33 follow-up 3).
