# M4 proposed public signatures (#523)

The compiling form is `Stubs/OrdersM4.Stubs.cs`, `Stubs/ManufacturingM4.Stubs.cs` and `M4PendingMembers.cs`. The
implementation moves each stub type into `src/` and deletes it here (CS0436), and replaces each pending member's body
with the expression its exception message names. If a shape is wrong, change it with the reviewer, not silently.
Written against main before M3 (#516) merged: the tests use only purchase invoice line members that are on main.

## NewDay.Modules.Orders

- `enum PurchaseOrderLineKind { Item, Subcontract }` (wire `item`, `subcontract`; default `Item`).
- `PurchaseOrderLineInput`: `ItemNo` becomes `string?` (required only for `item` lines, MF192); gains trailing
  `Kind` (`PurchaseOrderLineKind`, default `Item`), `ProductionOrderNo` (`string?`, reference `production-order`) and
  `OperationNo` (`int?`), each labelled en and et. Same lines on `purchase.create-order` and `purchase.change-order`.
- `PurchaseOrderLine` (event and state line): gains `Kind`, `ProductionOrderNo`, `OperationNo`; `ItemNo` and
  `LocationCode` are empty or null on a subcontract line (the implementation's choice; the tests do not read them).
- `sealed record SubcontractUnit(string ItemNo, string? Lot = null, string? Serial = null)`;
  `PurchaseReceiptLineInput.ForUnit` (`SubcontractUnit?`, trailing) (erratum E43).
- `ReceivedNotInvoicedRow` gains trailing optional `ProductionOrderNo` (`string?`) and `OperationNo` (`int?`), null on
  item lines; a subcontract line's row has `ItemNo` = the production order's output item and `LocationCode` = "" (E52).
- The exclusive slot **`purchase.subcontract-link`**, declared by Orders and provided by Manufacturing (no test names
  it; a proposal): `ProviderSlot<SubcontractLinkRequest, SubcontractLinkAnswer?>`, chained from null so "no provider" is
  `purchase.subcontract-unavailable` (`lines[i].kind`). The request carries the vendor, the purpose (order lines on create
  or change; receipt lines; receipt reversal; invoice or credit memo difference) and per line (index, production order,
  operation, quantity, value, `forUnit`); the answer the errors, and for receipts the GRNI account of the output item's
  product group (and the price-difference and capitalisation accounts for the by-nature pair). Manufacturing's
  contributors on `purchase.post-receipt`, `purchase.reverse-receipt`, `purchase.post-invoice`,
  `purchase.post-credit-memo` and their reversals append the order's rows and events in the same commit.
- Errors: `purchase.subcontract-unavailable` (`lines[i].kind`); typed `purchase.*` refusals on a line's missing or extra references
  (erratum E51: the implementer names the codes and lists them in an erratum).
- `purchase.post-return-shipment` naming a subcontract receipt line: `purchase.return-line-not-allowed` (MF147).

## NewDay.Modules.Manufacturing

- `ProductionOperation.DoneQuantity` (`decimal`, init, default 0): what subcontract receipts did, net of reversals.
- Events, in the order stream:
  - `[ContractName("production.subcontract-received")] ProductionSubcontractReceived(OrderNo, OperationNo, ReceiptNo,
    ReceiptLineNo, PurchaseOrderNo, VendorId, PostingDate, Quantity, Value, ForUnit: ProductionUnit?, MovementVersion)`;
  - `[ContractName("production.subcontract-receipt-reversed")] ProductionSubcontractReceiptReversed(OrderNo, OperationNo,
    ReceiptNo, ReceiptLineNo, PostingDate, Quantity, Value, MovementVersion)` (erratum E48).
- A production movement row for each (kind proposal: `ProductionMovementKind.Subcontract`, and the reversal as
  `Reversal` with `ReversedKind` null or a new kind), carrying the cost line on the `subcontracting` element with its
  `forUnit`; the invoice or credit memo difference as a row or a notice (the implementation's choice; the tests check
  only the cost stream's `Charged`, pools and outputs).
- Read **`production.subcontract-proposals`**: rows `SubcontractProposalRow(Id, OrderNo, ItemNo, OperationNo,
  WorkCenterCode, VendorId, Quantity, UnitPrice)` (erratum E49), paged like the other production lists.
- Errors (already in the error table): `production.operation-not-subcontracted` (`lines[i].operationNo`),
  `production.subcontract-vendor-mismatch` (`vendorId`, args `vendor`), and on subcontract lines and receipts
  `production.order-not-found`, `production.order-not-released` (`lines[i].productionOrderNo`), `production.order-closed`
  (suggesting `production.reopen-order`), `production.unit-invalid` (`lines[i].forUnit`), `production.backdated`
  (`postingDate`, erratum E47).

## Contracts

- MF192: the line members above on `purchase.create-order` and `purchase.change-order` (no `oneOf`/`anyOf`), `itemNo`
  not required; `forUnit` on `purchase.post-receipt` lines (E43). MF193: both events. The proposals read in the UI
  metadata. en and et texts for the three M4 codes (`tests/NewDay.Contracts.Tests/ManufacturingM4ContractTests.cs`).
