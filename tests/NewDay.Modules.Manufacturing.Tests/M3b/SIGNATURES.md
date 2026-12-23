# M3b proposed public signatures (#522)

The compiling form is `Stubs/InventoryM3b.Stubs.cs` and `M3bPendingMembers.cs`. The implementation moves each stub
type into `src/` and deletes it here (CS0436), and replaces each pending member's body with the expression its
exception message names. If a shape is wrong, change it with the reviewer, not silently.

## NewDay.Modules.Inventory

- `[ContractName("cost.settle-cycle")] SettleCostCycle(Guid CommandId, string CycleKey, DateOnly Period, bool? UseFixedValues = null) : Command`;
  labels "Settle production cycle" / "Arvelda tootmistsükkel"; scope `cost.adjust`. `Period` is the month's first day
  (erratum E60); record keys, reads and error args keep `yyyy-MM`. `UseFixedValues` absent = the current settlement's basis (`false` if none), per MF265.
- `enum CycleBasis { Solved, Fixed }` (wire `solved`, `fixed`); `enum CycleFixedReason { Singular, Negative, Previous, Requested }` (E62);
  `enum CycleStatus { Settled, Stale, NotRun, Singular, Negative, Previous, Posting }` (wire `not-run`, …).
- `CostCycleSolution(string ItemNo, string LocationCode, string UnitCostFraction, decimal UnitCost)`: the fraction is
  reduced `n/d` with `d > 0` (an integer is `n/1`, a floored stream `0/1`); `UnitCost` is round6.
- `[ContractName("cost.cycle-settled")] CostCycleSettled(string CycleKey, DateOnly Period, IReadOnlyList<string> Members,
  CycleBasis Basis, CycleFixedReason? FixedReason, string Fingerprint, IReadOnlyList<CostCycleSolution> Solution,
  long? Cursor, string? DocumentNo) : Event`. `Cursor` is the next outbound line to post (null when the settlement is
  complete); `DocumentNo` the page's `CA` entry or null when nothing posted.
- Records (state of the streams named in the spec):
  - `CostCycleState(CycleKey, Period, Members, Basis, FixedReason?, Fingerprint, Solution, Cursor?, IReadOnlyList<string> Entries)`
    at `InventoryM3bStreams.CostCycle(company, key, period)`, category `inventory.cost-cycle`;
  - `CostCycleStreamState(ItemNo, LocationCode, Period, CycleKey, UnitCostFraction, UnitCost, Quantity, StartValue,
    ClosingQuantity, ClosingValue, Rest, bool Floored)` at `CostCycleStream(company, item, location, period)`, category
    `inventory.cost-cycle-stream`;
  - `CostCycleOrderRow(MemberItemNo, Period, OrderNo)` at `CostCycleOrder(company, memberItem, period, order)`, category
    `inventory.cost-cycle-order`.
- Reads: `InventoryM3bReadNames.Cycles = "cost.cycles"` (`?period`) → `CostCycleRow(Id, CycleKey, Members, Status,
  Basis?, Period)`; `InventoryM3bReadNames.Cycle = "cost.cycle"` (`?key&period`) → `CostCycleSystemRow` with `Kind`
  `stream` (Quantity = Q_s, KnownValue = K_s, Terms as text naming each source stream or order, UnitCostFraction,
  UnitCost, StartValue, ClosingValue, DroppedOut), `order` (OrderNo, ItemNo = the cycle output, Value = its settled
  value) or `loop` (a loop cut by a standard item: ItemNo, UnitCost = the actual, StandardUnitCost, Variance).
- `CycleSettlementAttempt(CompanyId Company, string CycleKey, string Period, Guid CommandId, CostBatchOutcome Outcome, TypedError? Error)`.
- `CostingWorker.SettleCyclesAsync(DateOnly today, CancellationToken)` → `IReadOnlyList<CycleSettlementAttempt>`
  (pending member, adopted as erratum E61): the worker's period-end pass. For every cycle with activity in a period that ended before `today`
  and is not closed, oldest period first, it sends `cost.settle-cycle` when the settlement is missing, stale, posting or
  `fixed` for reason `previous`, and records the outcome. Workers have no clock; the host calls it on its schedule
  (and `ManufacturingHarness.Today` drives it in tests). The command id is derived from (company, key, period,
  fingerprint, cursor, the number of times the period was settled so far (#1031)), so a redelivery is a duplicate.
- Errors (fields and args as the spec's table): `cost.cycle-not-found`, `cost.cycle-pending` (args `stream`,
  suggestion `cost.adjust` for a stock stream or `production.adjust-cost` for an order), `cost.cycle-up-to-date`,
  `cost.cycle-singular` (args `items`, `period`), `cost.cycle-negative-cost` (args `item`, `location`, `unitCost`
  at 6 decimals), `cost.cycle-fixed-value-missing` (args `item`, `location`), `cost.cycle-previous-unsettled` (field
  and args `period`), and the close blocker `cost.cycle-unsettled` (subject the cycle key, args `cycle`, `items`,
  `period`, `reason` one of `not-run`, `stale`, `singular`, `negative`, `previous`, `posting`).

## NewDay.Modules.Manufacturing

- `BomOutput.ProvisionalUnitCost` (`decimal?`, ≥ 0, 6 decimals) and `SaveBomVersion.ProvisionalUnitCost` (`decimal?`,
  the default for outputs without their own; an output's value wins, erratum E64) — pending members
  `WithProvisionalUnitCost`.
- Existing and used as is: `BomOutputRole.Returned`, `BomOutput.ReturnsComponent`, `ProductionCycle(Key, Members,
  FormedOn)` on the production graph row, `ProductionCostState`.
- Error `production.provisional-cost-missing` (field `lines[i]`, args `item`, suggestion `bom.save-version`).
