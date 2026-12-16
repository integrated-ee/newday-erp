# ADR 0045: Synchronous projection keys that read the stream's state

Status: accepted with docs/specs/slice-4/period-close.md decision 20 (#318), which asked for this record ("the next
free number in `docs/adr`"; 0044 went to the journal entry kind meanwhile). Date: 2026-12-16. It builds on ADR 0017
(folds that see the stream's states) and ADR 0018 (multi-key synchronous projections).

**Context.** Period close must read only the projects that can block it (decision 19), so the Projects module keeps
bucket rows such as `projects.wip-open` and `projects.plan-invoiced`. Whether an event puts a project into one of those
rows, or takes it out, depends on the project ledger before and after the event: a project's first invoice in a month,
the last open WIP entry being invoiced, a plan line becoming invoiced. Until now a synchronous projection's row keys
were a function of the stream and the event alone (`SyncProjectionByKeys` with `Func<StreamId, Event, IReadOnlyList<string>>`);
only the fold saw the states (ADR 0017). A key function that only sees the event cannot tell "first invoice of the
month" from "another invoice", so it would have to key every row on every event: more writes, more row locks and no
"no key without a change".

**Decision.**
- *The overload.* `IModuleBuilder.SyncProjectionByKeys<TState>(category, eventTypes, Func<SyncFoldInput, IReadOnlyList<string>> keys,
  Func<string, TState?, SyncFoldInput, TState?> apply)`. `SyncFoldInput` is the stream, the event and the stream's
  state before and after the event. The key function returns zero or more keys and returns none for an event that
  changes nothing a row stores; the fold of each row gets its key and the same input. One registration per category,
  same guarantees as every synchronous projection: written in the commit transaction, folded in the plan overlay by
  simulate, in the read set of whoever reads a row, rebuilt identically by replay and `RebuildProjectionsAsync`.
- *Every router passes the states.* `ModuleCatalog.SyncProjectionsOf` (rows with their folds) and
  `ModuleCatalog.SyncProjectionRowsOf` (rows only) take the states before and after as required parameters. Their
  callers: the plan overlay's append (`OverlayStateView.Append`, which folds the stream anyway, so simulate and commit
  fold the same rows), `PlanRunner.CheckDecision` (the key check that answers `kernel.invalid-projection-key`) and
  `KernelRebuild` (replay, `RebuildProjectionsAsync`, first-use build), which rebuilds the states from the log before
  the keys.
- *A caller without states is stopped, not misrouted.* `SyncProjectionRowsOf(stream, event)` stays for callers that do
  not know the states (test helpers that route committed events). It throws `InvalidOperationException` when a
  state-aware registration folds the event, instead of calling its key function with null states. The registration
  carries `StateAwareKeys`; `ModuleCatalog.KeysReadStates(event)` says whether an event needs the states.
- *Folding only where it is needed.* `CheckDecision` folds a stream's events of the decision only when one of them
  reaches a state-aware registration (events before it wait, unfolded, and are folded then). A decision without such an
  event folds nothing there; the overlay folds every event when the step is appended, as before.

**Alternatives rejected.**
- *Key every row the event could touch and let the fold decide.* Correct, but every invoice of a bucket would rewrite
  and lock its rows even when nothing changes; decision 19's cost and concurrency figures would not hold.
- *Carry the membership change on the event* (a "first invoice in the month" flag). Events would hold derived read
  model facts, every emitting handler would have to compute them, and replay of older events, which lack the flag,
  could not rebuild the rows.
- *Optional states on `SyncProjectionRowsOf` (null when not given).* What the first implementation had; a caller that
  forgot them would silently route a state-aware event by null states and miss or misplace a row. Making them required
  and refusing the short form for state-aware events turns that into a compile error or an exception.

**Consequences.** The kernel API is additive: existing registrations are unchanged and never pay for a fold in the
decision check. Replay and rebuild compute the states of every stream whose events a wanted category folds, which they
already did for ADR 0017 folds. The first users are the Projects close rows; decision 20's foreign-currency rows were
withdrawn by the spec's erratum, so Ledger does not use the overload yet. Spec: docs/specs/slice-4/period-close.md
decisions 19 and 20; system documentation: docs/system/components/Kernel.md, "Synchronous projections keyed on the
stream's state".
