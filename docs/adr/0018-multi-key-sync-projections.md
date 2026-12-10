# ADR 0018: Synchronous projections where one event changes several rows

Status: accepted for #161 (spec `docs/specs/slice-3/tax-returns.md`, "Tax lines" and K3). Date: 2026-12-01.

**Context.** A tax return is a projection over the tax lines of posted documents, and a line belongs to the tax period
that contains its tax date. `vat.file-return` must read exactly the lines of its period, inside the command's read set,
so that a posting committing at the same time either conflicts with the filing (and is rerun) or is seen by it (spec
K30). The synchronous projections of #28 do that for one row per event: `SyncProjection<TEvent, TState>(category, key,
apply)` folds an event into the row `{category}/{key(event)}`. A purchase invoice whose goods line falls in November
and whose service line falls in October (K3) has to reach two rows: its October lines into the October row, its
November lines into the November row.

**Decision.**

1. **`IModuleBuilder.SyncProjectionByKeys<TEvent, TState>(category, keys, apply)`.** `keys(stream, event)` returns the
   keys of every row the event changes (empty for none); `apply(key, row, event)` folds the event into one row and is
   given the row's key, so it can take only the event's part for that row. Everything else is the single-key
   projection: the fold runs in the commit transaction, a handler reads a row with `IReadContext.Get`, two commands
   that change a common row conflict, a row's version counts the events folded into it, and replay rebuilds identical
   rows. A key listed twice is folded once. The single-key overloads are now the same registration with zero or one
   key; their behaviour is unchanged.
2. **No change to either kernel's storage or commit path.** Both kernels already ask the catalog for "the rows an event
   changes" (`ModuleCatalog.SyncProjectionsOf`) and fold each, because an event type could already feed several
   single-key projections. The in-memory kernel, the PostgreSQL kernel, replay (`KernelRebuild`) and the plan runner's
   key check all go through that one method, so the change lives in `ModuleCatalog` only and is mirrored in both
   kernels by construction. No migration.
3. **One category per event type, as before.** A category still has exactly one registration. The tax returns module
   registers one category per document kind (`tax-returns.sales-invoice-lines`, `…-sales-credit-memo-lines`,
   `…-purchase-invoice-lines`, `…-purchase-credit-memo-lines`), keyed `{company}:{yyyy-MM}`, and a filing reads the
   four rows of each month of its period. Folding several event types into one category is a separate change (ADR 0017,
   services stream) and is not needed here.

**Consequences.** Postings of one document kind in one company and month now change a common row, so they conflict
and are rerun like two writers of one stream; they already did, because they draw from the same number series (SI,
SC, PI, PC), which is why the rows are per document kind and not one row per month. A month's row holds every tax line of that month for one document kind, so it grows with the
month's documents and each posting rewrites it (PostgreSQL stores it as one JSONB value). That is fine for the
volumes of this slice; a company posting tens of thousands of documents a month will want day-sized rows (the period
reads more rows, each smaller) — a change inside the tax returns module only, since the rows are rebuilt from the log.

**Existing databases (#271).** A synchronous projection folds only the events committed after it is registered, so
on a database with postings from before the tax returns module the rows would be empty and `vat.file-return` would
file too little. #271 (ADR 0015 item 4, merged into this branch) records the folded categories in `sync_projection`
and, on the kernel's first start, folds every registered category it has not folded yet from the whole event log
(`KernelRebuild.SyncProjectionRows`, which goes through the same `ModuleCatalog.SyncProjectionsOf`), so the
multi-key rows are built like any other and exist before the first command. This branch therefore merges after #271
(and #268). The in-memory kernel rebuilds from its log and needs nothing.

**Tests.** `tests/NewDay.Kernel.Postgres.Tests/Shared/MultiKeySyncProjectionScenarios.cs` (both kernels: one event,
several rows, each its own part, a duplicate key folded once, a later plan step sees the rows, replay rebuilds them);
the tax returns scenarios K3, K30 and K60; `TaxReturnUpgradeTests` (documents posted before the module was installed
are in the first filing, on PostgreSQL).
