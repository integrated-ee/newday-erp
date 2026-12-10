# M2 proposed public signatures (#151)

The test author's proposal for the public surface M2 adds, with the spec's names and M1's patterns. The compiling form
is in `Stubs/ManufacturingM2.Stubs.cs`, `Stubs/InventoryM2.Stubs.cs` and `PendingMembers.cs`; this page is the index.
The implementation moves each stub type into `src/` and deletes it from the test project (a type in both places is
CS0436, an error), deletes each extension block once the real member exists, and replaces each `PendingMembers` body
with the `with` expression in its comment. Nothing else in the tests should need to change; if a shape here is wrong,
say so and change the test with the reviewer, not silently.

## NewDay.Kernel

- `sealed record CostObjectRef(string Kind, string Id)` (`ToString()` = `kind:id`); `static class CostObjectKinds { ProductionOrder = "production-order" }`.
- `JournalLine.CostObject` (`CostObjectRef?`, optional trailing) and `JournalLine.EarlierSale` (`bool`, CA lines on COGS that adjust a sale of an earlier period; MF185).

## NewDay.Modules.Manufacturing

Enums: `ProductionOrderStatus {Draft, Released, Closed, Cancelled}`, `ProductionSharing {Planned, EquivalentUnits}`,
`CostElement` (six, fixed order), `VarianceType {MaterialUsage, MaterialCost, LabourRate, LabourEfficiency, MachineRate,
MachineEfficiency, Overhead, Subcontracting}`, `ProductionPostingKind {Consumption, Time, Output}`,
`ProductionMovementKind {Release, Change, Progress, Consumption, Time, Output, Reversal, Close, Reopen, OverheadReduction}`,
`OverheadBehaviour {Variable, Fixed}`. Value: `ProductionUnit(ItemNo, Lot?, Serial?)`.

Commands (contract names):

| Record | Contract | Notes |
|---|---|---|
| `CreateProductionOrder(CommandId, ItemNo, LocationCode, StartDate, Quantity, DueDate?, Sharing = Planned, BomAlternative?, Dimensions?)` | `production.create-order` | |
| `ChangeProductionOrder(CommandId, OrderNo, PostingDate, Quantity?, StartDate?, DueDate?, Components?, Operations?)` | `production.change-order` | `PostingDate`: choice C2 |
| `ReleaseProductionOrder(CommandId, OrderNo, PostingDate)` | `production.release-order` | |
| `CancelProductionOrder(CommandId, OrderNo)` | `production.cancel-order` | `[RequiresReason]` |
| `CloseProductionOrder(CommandId, OrderNo, PostingDate)` / `ReopenProductionOrder(...)` | `production.close-order` / `production.reopen-order` | `[RequiresReason]` |
| `PostProductionConsumption(CommandId, OrderNo, PostingDate, Lines: ProductionConsumptionLine(Quantity, ComponentLineNo?, ItemNo?, LocationCode?, Bin?, Lot?, Serials?, ForUnit?))` | `production.post-consumption` | |
| `PostProductionTime(CommandId, OrderNo, PostingDate, Lines: ProductionTimeLine(OperationNo, Hours, LabourHours?, Quantity?, ForUnit?))` | `production.post-time` | |
| `ReportProductionProgress(CommandId, OrderNo, PostingDate, Progress)` | `production.report-progress` | |
| `PostProductionOutput(CommandId, OrderNo, PostingDate, Lines: ProductionOutputLine(Quantity, OutputLineNo?, Bin?, Lot?, LotExpiry?, Serials?))` | `production.post-output` | |
| `ReverseProductionPosting(CommandId, DocumentNo, PostingDate)` | `production.reverse-posting` | `[RequiresReason]` |
| `AdjustProductionCost(CommandId, OrderNo, FromVersion?, ToVersion?, Sources: CostNoticeRun?)` | `production.adjust-cost` | worker |
| `SettleProductionVariances(CommandId, OrderNo, Period)` | `production.settle-variances` | `Period` = the month's first day (C15) |
| `SettleFixedOverhead(CommandId, RuleCode, Period, ActualFixedOverhead)` | `production.settle-fixed-overhead` | |
| `ReserveProductionMaterial(CommandId, OrderNo, ComponentLineNo, Quantity, Lot?, Serials?)` | `production.reserve` | |
| `ReleaseProductionReservation(CommandId, OrderNo, ComponentLineNo)` | `production.release-reservation` | |

Events: `ProductionOrderCreated`, `ProductionOrderChanged`, `ProductionOrderReleased(OrderNo, PostingDate, CostSheet?,
ProductGroup, WipAccount)`, `ProductionOrderCancelled`, `ProductionOrderClosed`, `ProductionOrderReopened`,
`ProductionPosted(DocumentNo, OrderNo, Kind, PostingDate, MovementVersion, Lines: ProductionPostedLine(Line, ItemNo?,
ComponentLineNo?, OperationNo?, OutputLineNo?, Quantity, Hours, Value: CostElements, Lot?, Serials?, ForUnit?))`,
`ProductionPostingReversed`, `ProductionProgressReported`, `ProductionCostApplied(OrderNo, FromVersion, ToVersion,
FromNotice?, ToNotice?, BatchDate, DocumentNo?, Outputs: ProductionOutputChange[], AbnormalLoss, Dependants)`,
`ProductionVariancesSettled(OrderNo, Period, Fingerprint, DocumentNo?, Posted: VarianceAmount[])`,
`FixedOverheadSettled(RuleCode, Period, Hours, NormalCapacityHours, ActualFixedOverhead, Absorbed, Excess, DocumentNo?,
Reductions: FixedOverheadReduction(OrderNo, Hours, Amount)[])`, `ProductionMaterialReserved(OrderNo, ComponentLineNo,
ItemNo, LocationCode, Quantity, Lot?, Shortage)`, `ProductionReservationReleased`.

States: `ProductionOrderState` (`production-order/{company}:{no}`; components `ProductionComponent(LineNo, ItemNo,
LocationCode, ExpectedQuantity, ConsumedQuantity, Unplanned)`, operations `ProductionOperation(..., ActualHours)`,
outputs `ProductionOutput(..., OutputQuantity)`, `CostSheet?`, `LastDate?`, `OverOutputTolerancePercent`),
`ProductionPostingState` (`ReversedOn?`), `ProductionMovementRow`, `ProductionCostState`
(`production-cost/{company}:{order}`: `Position`, `NoticesApplied`, `SharedPool`, `UnitPools`, `Outputs:
ProductionOutputCost(Version, Line, ItemNo, Quantity, Lot?, Serial?, Direct, Shared, Attributed, Recognised,
StandardCredit?, Variances, Frozen, Reversed)`, `Charged`, `AbnormalLoss`, `Progress`, `Closed`).

Streams (`ProductionStreams`): categories `manufacturing.production-order`, `-posting`, `-cost`, `-movement`,
`-pending`, `-variance-pending`; keys `{company:D}:{order}` (movement: `:{version}`). Series `MO`, `MP`.

Reads (`ProductionReadNames`): `production.order` (record `ProductionOrderView`, with components' `Reserved` and
`Shortage`, `Warnings`, genealogy `Inputs` / `OutputsGenealogy`), `production.order-list` (`ProductionOrderListRow`),
`production.posting`, `production.posting-list`, `production.wip` (`ProductionWipRow(…, Charged, Attributed, Wip,
CostPending)`), `production.unit-costs` (`?orderNo`; `ProductionUnitCostRow(…, Direct, Shared, Attributed, Standard?,
Variance?, Variances?, Recognised, OnHand, ShipmentNo?, CustomerId?)`), `production.variances`
(`ProductionVarianceRow`), `production.absorption` (`?from&to`; `ProductionAbsorptionRow(…, WorkCenterCode?, RuleCode?,
Hours, Labour, Machine, Overhead, NormalCapacityHours?, ActualFixedOverhead?, VolumeVariance?, Warnings?)`),
`production.wip-reconciliation` (`WipReconciliationRow(…, LedgerWip, Charged, Attributed, Difference)`),
`production.fixed-overhead-actual` (`?ruleCode&period`; `FixedOverheadActualRow`).

Worker: `ProductionCostingWorker(IKernel, ICommittedReads, TenantId)`, actor `manufacturing.costing` (system),
`Task<IReadOnlyList<ProductionCostBatchAttempt>> HandleAsync(RecordedEvent, CancellationToken)`.

Added members on M1 types: `ManufacturingSettingsState.CapitalisationAccount` / `SetManufacturingSettings.CapitalisationAccount`;
`BomLine.AbnormalTolerancePercent`; `SaveBomVersion.OverOutputTolerancePercent`; `RoutingOperation.AbnormalTolerancePercent`;
`SetOverheadRule.Behaviour`, `NormalCapacityHours`, `ExpenseAccounts`, `ExpenseFilter: DimensionValueRef?`.

## NewDay.Modules.Inventory

- `LotAttribute {Width, Thickness, Length, Weight}`, `LotAttributes(Width?, Thickness?, Length?, Weight?)`;
  `CreateItem.LotAttributes`, `CreateItem.LengthIsQuantity`, `UpdateItem.LotAttributes`; `StockReceiptLine.LotAttributes`
  (and `PurchaseReceiptLineInput.LotAttributes` in Orders); `ItemState.LotAttributes`, `ItemState.LengthIsQuantity`;
  `StockLotState.Attributes`, `StockLotState.RemainingLength`.
- `[RequiresReason] CorrectLotAttributes(CommandId, ItemNo, Lot, Attributes)` → `lot.correct-attributes`, event
  `LotAttributesCorrected`.
- `OpeningValueBasis {Carrying, Fifo}`; `[RequiresReason] ChangeCostingMethod(CommandId, ItemNo, PostingDate, To,
  OpeningValue = Carrying, RestatementAccount?)` → `item.change-costing-method`; `ReverseCostingMethodChange(CommandId,
  ItemNo, PostingDate)` → `item.reverse-costing-method-change`; event `CostingMethodChanged`.
- `StockMovementKind.Consumption`, `.Output`, `.MethodChange`; `StockMovementLine.CostObject`.
- Reservations: `ReservationState(ItemNo, LocationCode, OrderNo, ComponentLineNo, Quantity, Lots: LotReservation(Lot?,
  Quantity)[], CreationSequence)` at `inventory.reservation/{company}:{item}:{location}:{order}:{line}`;
  `StockState.Reserved`, `StockState.ReservedByLot`.
- Costing part C: `CostLayerState(…, QuantityIn, BaseIn, QuantityLeft, BaseLeft, Revaluation, RevaluationLeft, Takes,
  QuantityTaken, Cursor)` at `inventory.cost-layer/{company}:{item}:{location}:{version}:{line}`; `CostTakeState`;
  `CostInboxState(Target, Counter, Applied, PendingMinDate?)` at `inventory.cost-inbox/{company}:{target}` with targets
  `stock:{item}:{location}` and `production:{order}`; `CostNoticeState(Target, N, Source, Date, Lines)` at
  `inventory.cost-notice/{company}:{target}:{n}`; `CostNoticeRun(FromNotice, ToNotice)`; `CostLayer.RevaluationLeft`.
- `InventoryPostingSetupState.ProductionConsumptionAccount` / `SetInventoryPostingSetup.ProductionConsumptionAccount`.
- Reads (`InventoryM2ReadNames`): `stock.lots` (`?itemNo` 1–20 comma-separated, `widthMin`, `widthMax`, `lengthMin`;
  `StockLotRow`), `stock.reservations` (`StockReservationRow`), `item.costing-method-change-effect` (`?itemNo&date`;
  `CostingMethodChangeEffectRow(…, Quantity, Carrying, FifoValue, Difference)`), `cogs.adjustments` (`?from&to&customerId&itemNo`;
  `CogsAdjustmentRow(…, ShipmentNo, ShipmentDate, CustomerId?, EarlierSale)`), `standard-cost.version-items`
  (`?versionCode`; `StandardCostVersionItemRow(Id, ItemNo, CurrentStandard?, NewStandard, Revaluation, Locations:
  StandardRevaluationPreview(LocationCode, Quantity, Revaluation)[])`).

## NewDay.Modules.Orders

- `ItemAvailabilityRow.ReservedForProduction`; `PurchaseReceiptLineInput.LotAttributes`.

## Open

- The income statement by nature (the v18 mapping) has no public read or report signature in this proposal; MF186
  checks its footing on account balances. The implementation should add the mapping's read and a test of its lines.
