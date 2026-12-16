# Public and test-facing surface for #788 (cost-cycle pages and the cycle close blocker within the plan footprint)

The test author added these members (as stubs, dba7ad84) so the tests of `docs/specs/manufacturing.md`, "Amendment:
cost-cycle pages and the cycle close blocker within the plan footprint (#788)" (decisions 98–101, MF331–MF341) and COST34
in `docs/specs/costing.md` compile. The implementation (626008f7) gives them their behaviour: none of them is a stub any
more. No contract (command, event, read, error code) changes; `contracts/` and `docs/system/reference/` need no
regeneration for these members (the stream row is an internal record, not part of the contracts).

The #318 surface the tests use as is: `CommandPlan.DefaultMaxPlanFootprint`, `InMemoryKernel.MaxPlanFootprint` (init),
`PostgresKernelOptions.MaxPlanFootprint`, `KernelErrorCodes.PlanTooLarge` (args `command`, `limit`),
`InMemoryKernel.Seed` / `SeedRecord`.

## NewDay.Modules.Manufacturing

| File | Member | State |
| --- | --- | --- |
| `ManufacturingModule.cs` | `public ManufacturingModule(ProductionReadOptions options, CycleSettlementOptions cycleSettlement)` | implemented: the options reach the settlement, the reads and the close blocker |
| `ManufacturingModule.cs` | `internal CycleSettlementOptions CycleOptions { get; }` (default `new()`) | implemented |
| `ManufacturingModule.cs` | `public sealed record CycleSettlementOptions { public int? PageBudget { get; init; } public bool ReadAllLineValues { get; init; } }` | implemented |

Semantics the tests rely on:
- **`PageBudget`** (decision 99, "Test option"): when set, a page's budget is exactly this many names, replacing
  max(2,000 − B, 500) — no floor, no base subtracted (MF334 (c) sets 10, MF338 3–2,000, MF341 500, MF331/MF332/MF335
  1,940, MF337 1,937). A page still covers at least one valued line. The final block's names are counted against the same
  budget. Null (the default, and the product) is the product's budget. Set once at registration: never a mutable static.
  `PageKit.Unbounded` (1,000,000) is the tests' "unbounded budget (one page)".
- **`ReadAllLineValues`** (MF339): when true, every place that builds the cycle system (the settlement, `cost.cycles`,
  `cost.cycle`, the close blocker `cost.cycle-unsettled` and the worker's period-end pass) reads every line's current
  value, as the build before #788 did; false (the default) reads C1's values only. This is how MF339 reaches "the build
  before #788": `CycleSystem` is internal and its full-read build has no public seam, so the option is the seam. Both
  builds must give the same fingerprint, status, blockers, refusals and one-page settlement.

## NewDay.Modules.Inventory

| File | Member | State |
| --- | --- | --- |
| `CycleContracts.cs` | `CostCycleStreamState.ScanVersion` (`long?`, init) | implemented: set by every settlement's stream row |
| `CycleContracts.cs` | `CostCycleStreamState.LaterVersions` (`IReadOnlyList<long>?`, init) | implemented |
| `CycleContracts.cs` | `CostCycleStreamState.ScanNotice` (`long?`, init) | implemented |
| `CycleContracts.cs` | `CostCycleStreamState.LaterNotices` (`IReadOnlyList<long>?`, init) | implemented |

C3's marks (decision 100) on the `cost-cycle-stream/{company}:{item}:{location}:{period}` row. Null on all four is a row
written before #788 ("without marks"): the tests seed such rows with `SeedRecord(row with { ScanVersion = null, … })`
and expect the next period to read from version 1 and notice 1. A row written after #788 has all four set; an empty
list, not null, when nothing is listed (MF336: SPENT/PLANT's `LaterVersions` and both streams' `LaterNotices` are `[]`).
`ScanVersion` is the highest movement version (the `StockState.Version` numbering, as `inventory.movement` keys) the
run read; `LaterVersions` the versions up to it dated after the period's end, ascending. The notice marks are the stream
inbox's notice numbers (`InventoryM2Streams.CostNotice(company, target, n)`).

## Unchanged surface the tests assume

- `CostCycleState.Cursor` / `CostCycleSettled.Cursor`: the number of valued lines covered so far (0-based position of
  the next valued line in the rounding order); equal to the number of valued lines while only the final block is left;
  null after the final block (C2). Their XML documentation changes with the implementation.
- The line rows are keyed `{company}:{item}:{location}:{version}:{line}` in both `inventory.cost-movement` and
  `inventory.cost-cycle-line`; a page records a read of both rows of each of its own lines and saves the
  `inventory.cost-cycle-line` record of each line it changes, and nothing for lines it does not cover.
- The worker's batches end at 500 lines (C4); the tests observe it through the `cost.applied` batches only.

## Tests

| Scenario | Test |
| --- | --- |
| MF331 | `M3b/CyclePageTests.MF331_with_the_budget_fixed_at_1940_*` (exact boundaries), `MF331_with_the_products_budget_*` (run count, fill, footprint bound) |
| MF332 | `M3b/CyclePageTests.MF332_four_shipments_*` (exact, budget 1,940), `MF332_with_the_products_budget_*` |
| MF333 | `M3b/CycleCloseFootprintTests.MF333_*` |
| MF334 (a), (b) | `M3b/CyclePagePostgresTests.MF334a_*`, `MF334b_*` (PostgreSQL) |
| MF334 (c) | `M3b/CycleScanMarkTests.MF334c_*` |
| MF335 (a), (b) | `M3b/CyclePageTests.MF335_a_cursor_stored_as_changes_*`, `MF335_an_old_cursor_inside_the_rests_*` |
| MF336 | `M3b/CycleScanMarkTests.MF336_*` (two tests: the marks, rows without marks; the notice marks are asserted only as `scanNotice` set and `laterNotices` empty, no history built with the public commands sends a member stream a cost notice: cycle outputs are valued by the settlement, transfers between members are linear terms, charges revalue the receipt) |
| MF337 | `M3b/CyclePageTests.MF337_*` (budget 1,937) |
| MF338 | `M3b/CyclePagePropertyTests.MF338_property_*`, `MF338_the_fallback_with_a_floored_stream_settles_in_pages_*`, `MF338_the_fallback_with_a_floored_stream_split_into_two_pages_*`; `M3b/CyclePagePostgresTests.MF338_on_PostgreSQL_*` |
| MF339 | `M3b/CyclePagePropertyTests.MF339_property_*`, `MF339_the_builds_agree_on_*` |
| MF340 (a), (b) | `NewDay.Modules.Inventory.Tests/B/BatchTests.COST34_*` (the two approved tests, changed to 500-line batches) |
| MF340 (c) | `M3b/CycleCostBatchTests.MF340c_*` |
| MF341 | `M3b/CyclePageTests.MF341_*` (budget 500; records the footprints in the test output) |
| Tests changed (C3) | `M3b/M3bPropertyTests.P2_*`: stream rows compared without the scan marks (amended spec, needs `villem-approved` on #790) |
