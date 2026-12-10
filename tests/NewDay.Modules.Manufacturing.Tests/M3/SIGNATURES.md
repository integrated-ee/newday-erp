# M3 proposed public signatures (#516)

The compiling form is `Stubs/InventoryM3.Stubs.cs`, `Stubs/ManufacturingM3.Stubs.cs` and `M3PendingMembers.cs`. The
implementation moves each stub type into `src/` and deletes it here (CS0436), and replaces each pending member's body
with the expression its exception message names. If a shape is wrong, change it with the reviewer, not silently.

## NewDay.Modules.Inventory

- `[ContractName("inventory.set-late-cost-rule")] [RequiresReason] SetLateCostRule(Guid CommandId, int Rule, DateOnly ValidFrom)`; scope `inventory.setup`; labels "Set the late cost rule" / "Määra hilinenud kulude reegel".
- `[ContractName("inventory.late-cost-rule-set")] LateCostRuleSet(int Rule, DateOnly ValidFrom) : Event`.
- `LateCostRuleState(IReadOnlyList<LateCostRuleVersion> Versions)`, `LateCostRuleVersion(DateOnly ValidFrom, int Rule)`; record `InventoryM3Streams.LateCostRule(CompanyId)`, category `inventory.late-cost-rule`.
- `StockMovementKind.LandedCost` (wire `landed-cost`); `StockMovementRow.Rule` (`int?`, null = 1) on `price-difference` and `landed-cost` rows.
- Errors: `inventory.late-cost-rule-past` (field `validFrom`, args `date` = the later of the last closed period's end and the latest late-cost row's date).

## NewDay.Modules.Manufacturing

- `enum AllocationMethod { SalesValue, Physical, Ratio }` (wire `sales-value`, `physical`, `ratio`).
- `BomAllocation(AllocationMethod Method, IReadOnlyList<BomPriceListVersion>? PriceList = null, IReadOnlyList<BomWeight>? Weights = null)`, `BomPriceListVersion(DateOnly ValidFrom, IReadOnlyList<BomPrice> Prices)`, `BomPrice(string ItemNo, decimal Price)`, `BomWeight(string ItemNo, decimal Weight)`.
- `SaveBomVersion.Alternative` (`string?`, default `1`) and `.Allocation` (`BomAllocation?`); `CertifyBomVersion.Alternative`, `CloseBomVersion.Alternative` (erratum E25).
- `CreateProductionOrder.Batches` (`decimal?`) and `.Allocation` (`BomAllocation?`) (erratum E24); `BomAlternative` exists.
- `ProductionOrderState.Outputs[].Weight` is the per-unit weight the release took (sales value: the price).
- Errors and warnings: `production.byproduct-exceeds-joint` (a warning on the `production.order` record, MF133).

## NewDay.Modules.Inventory (items)

- `CreateItem.DefaultBomAlternative`, `UpdateItem.DefaultBomAlternative` (`string?`).

## NewDay.Modules.Purchasing

- `PurchaseLine.ChargeReceiptNo` (`string?`), `.ChargeReceiptLineNo` (`int?`): a landed-cost charge on an invoice or a
  standalone credit memo line (quantity 1, the amount as unit price; erratum E23).
- Errors: `purchase.charge-over-credited` (field `lines[n].unitPrice`, args `notCredited`).
