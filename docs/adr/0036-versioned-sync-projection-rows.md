# ADR 0036: Synchronous projection rows that keep their versions

Status: accepted (orchestrator, #151). Date: 2026-12-04. Builds on ADR 0018 (synchronous projections keyed by event
data) and ADR 0006 (versioned master data).

**Context.** The manufacturing spec (docs/specs/manufacturing.md, "Lot dimensions") says a lot's measured attributes
are kept "versioned": `lot.correct-attributes` writes a new version of the lot and keeps the earlier one (MF233:
`LoadVersion(stock-lot/…, 1)` still shows the weight received). The lot row, though, is a synchronous projection of the
stock movements (PR #457): a receipt of a lot at one location and an issue of it at another must both commit without
reading the lot row's version (INV83, `LotReadIsolationTests`). A record would give the history but make every lot
movement read and write it with a version read, so two locations would conflict again. Synchronous projection rows had
no version history: only records (`record_version`) did.

**Decision.**
1. `IModuleBuilder.SyncProjectionByKeys<TState>(category, eventTypes, keys, apply, keepVersions)` registers a
   synchronous projection that folds several event types, each of which may change several rows. With
   `keepVersions: true` the kernel keeps every version of every row of the category, in the commit that folds it.
2. PostgreSQL: kernel schema 12 adds `projection_row_version` (`category`, `key`, `version`, `state`), append-only like
   `record_version`; the commit inserts each folded version of such a row (every event's fold, not only the last of the
   commit). `LoadVersion` reads `record_version`, then `projection_row_version`. The in-memory kernel keeps the same
   versions in its version index.
3. Rows keep no command id, company or time: the events that folded them carry those. The change log (`record_version`,
   record history, activity log, personal-data scans) is unchanged.
4. Inventory registers the lot row (`inventory.lot`) this way, folding `stock.movement-posted` and
   `lot.attributes-corrected`. A correction is an event on `inventory.lot-correction/{company}:{item}:{lot}`, so it is
   in the event log and a replay rebuilds the row's versions in order.

**Consequences.** A row's versions are as many as the events folded into it, so a category that keeps versions writes
one more row per fold; only categories that need history should opt in. A keep-versions category first built from the
event log on the kernel's first use (`sync_projection`) gets its current rows but no earlier versions; the lot category
was built before schema 12, so lots moved before it have history from their next fold on.

**Rebuilds and null versions** (review of PR #509). `PostgresKernel.RebuildProjectionsAsync` deletes and refolds the
`stream` table only; `projection_row_version` is append-only (its trigger refuses `DELETE`), so a rebuild leaves the kept
versions as they are. Folds are deterministic and a row's version is the count of its folds, so a rebuild from the same
log folds the same versions with the same numbers, and the kept versions still match the rebuilt rows. If a fold's code
changes, older kept versions keep the shape they were committed with, as `record_version` keeps a record's; recomputing
them would need the append-only rule lifted for rebuilds, which is not done. A fold that leaves a row null is a version
too, of a row that exists: both kernels keep it, and `LoadVersion` returns it with a null state (PostgreSQL stores SQL
`NULL`); a fold from nothing to null writes nothing (#627, [kernel-ids-audit](../specs/kernel-ids-audit.md) section 3a).
Since a rebuild cannot renumber kept versions, the first-use build and `RebuildProjectionsAsync` refuse, naming the row's
category and key, when a rebuilt row's version is below its highest kept version; the database owner then corrects the
row's kept versions with the append-only trigger lifted (recovery in `docs/system/components/Kernel.md`, schema 16).
Schema 16 marks every folded category for a refold (`sync_projection.built_at = '-infinity'`) rather than forgetting it,
so the first start refolds the registered categories and still removes the rows of retired ones.
