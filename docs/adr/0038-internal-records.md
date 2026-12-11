# ADR 0038: Internal records and the event-sourced production cost row

Status: accepted (implementer, #515; for the orchestrator's review). Date: 2026-12-05. Builds on ADR 0034
(manufacturing) and spec docs/specs/manufacturing.md erratum E87.

**Context.** The cost workers keep bookkeeping rows: Inventory's cost layer, take and notice rows, and Manufacturing's
production cost row. All were registered as versioned master data (`IModuleBuilder.Record`), so a person could set one
back with `record.restore-version`, their history and activity showed worker bookkeeping as master-data changes, and
the production cost row, which lists every output of the order, was saved whole on every batch: `record_version` grew
O(n²) per order.

**Decision.**
- `IModuleBuilder.InternalRecord<TState>(category)` registers rows that are stored exactly like records (whole saves,
  current state in `stream`, versions in `record_version`) but are not master data: `record.restore-version` refuses
  them `record.not-a-record`, and `IRecordHistory` returns no changes. The cost layer, take and notice rows use it. Their
  storage does not change, so existing databases need no migration. They stay records rather than events because
  `cost.adjust` writes events only into its own cost stream (COST71).
- The production cost row becomes an event stream under a new category, `manufacturing.production-cost-row`:
  `production.adjust-cost` appends `production.cost-row-changed` with the row's scalars and only the list entries (unit
  pools, outputs, cost lines, period marks, progress reports) that are new or changed, by index, plus each list's
  length, and the order detail only when it changed. The fold merges them. A batch therefore writes what it changed,
  not the whole history of the order, on lot-based and serial orders alike. Its history lists those events.
- The rows saved before #515 stay where they are, under `manufacturing.production-cost`, registered as an internal
  record that nothing writes any more. Every reader goes through `ProductionCostRows.Get`: the new stream, else the
  legacy row. An order's first costing batch after the upgrade reads the legacy row as its starting state and appends
  the whole row (`production.cost-row-changed` from nothing) as the stream's first event.
- All costing worker rows are internal: Inventory's cost inbox, notice, layer, take, line and COGS adjustment rows,
  and Manufacturing's legacy cost row, cycle settlement rows (`CostCycleState`, `CostCycleStreamState`,
  `CostCycleOrderRow`, `CostCycleLineState`), movement, pending, variance-pending, fixed-overhead hours and work-center
  absorption rows (#515 marked the first four; #539 applied `InternalRecord` to the remaining twelve).

**Alternatives rejected.**
- *A synchronous projection of the layer rows from `cost.applied`.* It meets COST71, but a newly registered sync
  projection is rebuilt from the event log on first use, which would empty the layer rows of an existing database.
- *Internal records that keep no versions.* That would need a second write path in both kernels. The layer, take and
  notice rows are of fixed size, so their versions grow linearly and do no harm.
- *Per-output rows for the production cost row.* The cost row's readers and tests read `ProductionCostState.Outputs`
  as one state. The delta event keeps that shape and bounds the writes.

**Consequences.**
- *Rebuild.* The event stream has its own category, so its events start at version 1 and nothing else shares its keys.
  Rebuilding the kernel's state from the log (`KernelRebuild`) folds each order's stream from its first event, the full
  row, and gets the same state; the legacy rows are records and keep their stored state. A separate category also
  keeps the next append from colliding with the legacy row's record versions (`UNIQUE (category, key, version)`).
- *Activity log.* Confirmed in #539: `IKernelHistory.FindActivityAsync` keeps listing all streams an audited command
  wrote (including internal records) for audit completeness, while the user-facing `activity.list` query resolves its
  `record` column exclusively through registered `RecordReads`, so internal records never surface as user records in the
  activity log UI. Restore and master-data history (`IRecordHistory`) treat them as internal; `ExplainService.GetHistoryAsync`
  reads only the latest version (`IKernelHistory.ReadLatestRecordVersionAsync`) rather than loading every past state.
- *Kernel.* No change to how either kernel stores or rebuilds rows: `InternalRecord` marks the category, which restore and the history read.
