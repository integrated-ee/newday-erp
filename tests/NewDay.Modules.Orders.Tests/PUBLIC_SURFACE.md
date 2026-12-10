# Public surface the orders O1 tests assume

Written by the test author from `docs/specs/orders.md` and ADR 0033 (#139, increment O1), before any implementation. Build
exactly these names; anything not listed is the implementer's choice. Member order of positional records matters only
where the tests construct the record (commands, command lines, `PurchaseLine`); for events, states and views the tests
read properties by name only.

## New project `src/NewDay.Modules.Orders` (namespace `NewDay.Modules.Orders`)

References Finance, Purchasing, Sales and Inventory (ADR 0033 item 1); none of them references it. Add it to the solution,
to `NewDay.Server.Distribution.Modules()`, and to `CoreAssemblies` in
`tests/NewDay.Architecture.Tests/CountryNeutralityTests.cs` (an expected edit of an existing test: the existing check
`The_core_project_list_covers_the_kernel_host_and_modules` fails as soon as the project exists until it is listed).

```csharp
public sealed class OrdersModule : IModule { public const string ModuleName = "orders"; }

public enum PurchaseOrderStatus { Draft, Issued, Cancelled, Closed }   // wire: draft, issued, cancelled, closed (list filter `status=issued`)
public enum FulfilmentStatus { None, Partial, Full }                 // receipt status and invoice status
```

### Commands (positional, in this order)

```csharp
[ContractName("order.set-posting-setup")]  SetOrderPostingSetup(Guid CommandId, string ProductGroup, string GrniAccount, string ShippedNotInvoicedAccount, string CogsAccount, string PriceDifferenceAccount)

[ContractName("purchase.create-order")]    CreatePurchaseOrder(Guid CommandId, Guid VendorId, DateOnly OrderDate, string LocationCode, IReadOnlyList<PurchaseOrderLineInput> Lines, string? Currency = null, DateOnly? ExpectedDate = null, string? VendorReference = null)
PurchaseOrderLineInput(string ItemNo, decimal Quantity, decimal? UnitPrice = null, string? LocationCode = null, string? Description = null, DateOnly? ExpectedDate = null, IReadOnlyList<DimensionValueRef>? Dimensions = null, int? LineNo = null)
[ContractName("purchase.change-order")]    ChangePurchaseOrder(Guid CommandId, string OrderNo, IReadOnlyList<PurchaseOrderLineInput> Lines, long? ExpectedVersion = null, Guid? VendorId = null, string? Currency = null, DateOnly? OrderDate = null, string? LocationCode = null, DateOnly? ExpectedDate = null, string? VendorReference = null)
                                           // header members left null stay as they are; Lines is the whole new line list (LineNo null = new line)
[ContractName("purchase.issue-order")]     IssuePurchaseOrder(Guid CommandId, string OrderNo)
[ContractName("purchase.cancel-order"), RequiresReason] CancelPurchaseOrder(Guid CommandId, string OrderNo)
[ContractName("purchase.close-order"), RequiresReason]  ClosePurchaseOrder(Guid CommandId, string OrderNo)
[ContractName("purchase.reopen-order")]    ReopenPurchaseOrder(Guid CommandId, string OrderNo)

[ContractName("purchase.post-receipt")]    PostPurchaseReceipt(Guid CommandId, string OrderNo, DateOnly PostingDate, IReadOnlyList<PurchaseReceiptLineInput> Lines, string? VendorDeliveryNote = null, bool Opening = false)
PurchaseReceiptLineInput(int OrderLineNo, decimal Quantity, string? Bin = null, string? Lot = null, DateOnly? LotExpiry = null, IReadOnlyList<string>? Serials = null)
[ContractName("purchase.reverse-receipt"), RequiresReason] ReversePurchaseReceipt(Guid CommandId, string ReceiptNo, DateOnly PostingDate)
```

Tool schemas (OR201, `OrdersContractTests`): `purchase.post-receipt` properties exactly `commandId, lines, opening, orderNo,
postingDate, vendorDeliveryNote` (required `commandId, lines, orderNo, postingDate`), lines exactly `bin, lot, lotExpiry,
orderLineNo, quantity, serials` (required `orderLineNo, quantity`); `purchase.create-order` properties exactly `commandId,
currency, expectedDate, lines, locationCode, orderDate, vendorId, vendorReference` (required `commandId, lines,
locationCode, orderDate, vendorId`), lines exactly `description, dimensions, expectedDate, itemNo, lineNo, locationCode,
quantity, unitPrice` (required `itemNo, quantity`; `unitPrice` optional because a defaulter fills it, OR12);
`order.set-posting-setup` properties exactly `cogsAccount, commandId, grniAccount, priceDifferenceAccount, productGroup,
shippedNotInvoicedAccount`.

References: `orderNo` → `purchase-order`; `receiptNo` on `purchase.reverse-receipt` → `purchase-receipt`; `vendorId` →
`vendor`; `itemNo` → `item`; `locationCode` → `location`; `bin` → `bin`; `lot` → `lot`; accounts → `posting-account`;
`productGroup` → `product-posting-group`. `lines[].orderLineNo` names a lookup (any entity) with filter `orderNo`;
`purchase.post-invoice` `lines[].receiptNo` names a lookup (any entity) with filter `vendorId`, and `lines[].receiptLineNo`
has a reference.

Scopes (`ScopeCatalog.Default.ScopeFor`): `purchase.create-order`, `-change-order`, `-issue-order`, `-cancel-order`,
`-close-order`, `-reopen-order` → `purchase.order`; `purchase.post-receipt`, `purchase.reverse-receipt` →
`purchase.receive`; `order.set-posting-setup` → `inventory.setup`.

Number series `PO` and `GR`, prefixes `PO-` and `GR-`, no padding (PO-1, GR-1), one per company (where they are defined
is the implementer's choice; the tests use them on a company with the Estonian pack).

### Events (contract names; properties the tests read)

```csharp
[ContractName("order.posting-setup-set")]          OrderPostingSetupSet { ... }
[ContractName("purchase.order-created")]           PurchaseOrderCreated { string No; Guid VendorId; DateOnly OrderDate; string Currency; IReadOnlyList<PurchaseOrderLine> Lines; decimal NetTotal }
PurchaseOrderLine { int LineNo; string ItemNo; string LocationCode; string Description; decimal Quantity; decimal UnitPrice; decimal Amount }
[ContractName("purchase.order-changed")]           PurchaseOrderChanged { string OrderNo; Guid VendorId; string Currency; IReadOnlyList<PurchaseOrderLine> Lines }   // the header and whole line list after the change
[ContractName("purchase.order-issued")]            PurchaseOrderIssued { string OrderNo; long IssuedVersion }
[ContractName("purchase.order-cancelled")]         PurchaseOrderCancelled { string OrderNo }
[ContractName("purchase.order-closed")]            PurchaseOrderClosed { string OrderNo }
[ContractName("purchase.order-reopened")]          PurchaseOrderReopened { string OrderNo }
[ContractName("purchase.order-received")]          PurchaseOrderReceived { string OrderNo; string ReceiptNo; IReadOnlyList<OrderLineQuantity> Lines }       // in the order stream
[ContractName("purchase.order-receipt-reversed")]  PurchaseOrderReceiptReversed { string OrderNo; string ReceiptNo; IReadOnlyList<OrderLineQuantity> Lines }   // quantity sign free (tests use |q|)
OrderLineQuantity { int LineNo; decimal Quantity }
[ContractName("purchase.receipt-posted")]          PurchaseReceiptPosted { string No; string OrderNo; Guid VendorId; DateOnly PostingDate; string? VendorDeliveryNote; bool Opening; IReadOnlyList<PurchaseReceiptPostedLine> Lines }
PurchaseReceiptPostedLine { int LineNo; int OrderLineNo; string ItemNo; string LocationCode; string? Bin; string? Lot; decimal Quantity; decimal UnitPrice; string Currency; decimal Rate; decimal SourceValue; decimal Value }
[ContractName("purchase.receipt-reversed")]        PurchaseReceiptReversed { string ReceiptNo; DateOnly PostingDate }
[ContractName("purchase.receipt-invoiced")]        PurchaseReceiptInvoiced { string ReceiptNo; string InvoiceNo; DateOnly PostingDate; IReadOnlyList<ReceiptInvoicedLine> Lines }
[ContractName("purchase.receipt-invoice-credited")] PurchaseReceiptInvoiceCredited { string ReceiptNo; string InvoiceNo; string CreditMemoNo; DateOnly PostingDate; IReadOnlyList<ReceiptInvoicedLine> Lines }
ReceiptInvoicedLine { int LineNo; decimal Quantity; decimal Cleared; decimal Amount; decimal Difference; decimal Share }
```

- Receipt lines are numbered 1, 2, … in the order of the command's lines (GR-2 line 2 is OR31's SHOP line).
- `PurchaseReceiptInvoiced.PostingDate` is the date GRNI is cleared: the invoice's posting date, or the credit memo
  reversal's date when a reversal matches the lines again (OR75, which emits `purchase.receipt-invoiced` again).
- `PurchaseReceiptInvoiceCredited.PostingDate` is the credit memo's posting date. Its lines carry the original take:
  `Quantity`, `Cleared` and `Amount` positive as invoiced, `Difference` = the invoice's D (A − C), and `Share` = the signed
  value of the reversing price-difference movement (−3.00 in OR74, −0.50 in OR77; 0 when nothing moved).
- `Share` on `purchase.receipt-invoiced` is the signed value of the price-difference movement (0 when there is none).
- The order stream, the receipt stream and the stock streams each get their own events, as OR30 lists.

### Streams and states (`OrderStreams`; keys `"{company:D}:{no}"` as the spec says)

```csharp
public static class OrderStreams
{
    StreamId PostingSetup(CompanyId company, string productGroup);   // order-posting-setup/{company}:{productGroup}
    StreamId AccountUses(CompanyId company);                         // order-account-uses/{company}, append-only
    StreamId PurchaseOrder(CompanyId company, string no);            // purchase-order/{company}:{no}
    StreamId PurchaseReceipt(CompanyId company, string no);          // purchase-receipt/{company}:{no}
}
OrderPostingSetupState { string ProductGroup; string GrniAccount; string ShippedNotInvoicedAccount; string CogsAccount; string PriceDifferenceAccount }
OrderAccountUsesRow                                                  // any shape; non-null once a setup named an account
```

The order stream's version is the order's version: create = 1, issue = 2 (OR13), each change +1.

### Account uses

Orders provides `FinanceSlots.AccountUses`: `new AccountUse(grni, "grni", "orders", NoDirectPosting: true)` and
`new AccountUse(sni, "shipped-not-invoiced", "orders", NoDirectPosting: true)` for every account any order setup ever
named. Using the same account again as GRNI (or SNI) of another group is allowed (OR6 test); naming an account with any
other use is `account.in-use`.

### Read names (`OrderReadNames`) and rows

| Constant | Value | Kind | Row / view | Filters |
| --- | --- | --- | --- | --- |
| `PostingSetup` | `order-posting-setup` | record, id = product group | `OrderPostingSetupView { string GrniAccount; string ShippedNotInvoicedAccount; string CogsAccount; string PriceDifferenceAccount; IReadOnlyList<TypedError> Warnings }` | |
| `PurchaseOrder` | `purchase-order` | record (+ lookup) | `PurchaseOrderView` below | |
| `PurchaseReceipt` | `purchase-receipt` | record (+ lookup) | `PurchaseReceiptView` below | |
| `PurchaseOrderList` | `purchase.order-list` | query, newest first | `PurchaseOrderListRow { string No; Guid VendorId; string Currency; decimal NetTotal; PurchaseOrderStatus Status; FulfilmentStatus ReceiptStatus; FulfilmentStatus InvoiceStatus; bool ChangedSinceIssue }` | `status`, `vendorId`, `itemNo`, `from`, `to` (yyyy-MM-dd, order date) |
| `OpenOrderLines` | `purchase.open-order-lines` | query, by expected date | `OpenPurchaseOrderLineRow { string OrderNo; int LineNo; string ItemNo; string LocationCode; decimal Outstanding }` | `vendorId`, `itemNo`, `locationCode`, `expectedTo` |
| `ReceivedNotInvoiced` | `purchase.received-not-invoiced` | query | `ReceivedNotInvoicedRow { Guid VendorId; string ReceiptNo; int ReceiptLineNo; string OrderNo; string ItemNo; decimal Quantity; decimal Value; decimal UnitPrice; string Currency }` | `vendorId`, `receiptNo`, `orderNo` |
| `ReceiptList` | `purchase.receipt-list` | query | `PurchaseReceiptListRow { string No; ... }` | |

```csharp
PurchaseOrderView { string No; Guid VendorId; string Currency; PurchaseOrderStatus Status; long Version; long? IssuedVersion; bool ChangedSinceIssue;
                    decimal NetTotal; FulfilmentStatus ReceiptStatus; IReadOnlyList<PurchaseOrderLineView> Lines; IReadOnlyList<string> Receipts;
                    IReadOnlyList<PurchaseOrderVersionView> Versions }
PurchaseOrderLineView { int LineNo; decimal Quantity; decimal UnitPrice; decimal Amount; IReadOnlyList<DimensionValueRef>? Dimensions;
                        decimal Received; decimal Invoiced; decimal Outstanding; decimal ClosedQuantity; FulfilmentStatus ReceiptStatus }
PurchaseOrderVersionView { long Version; string Command /* contract name */; Actor Actor; decimal NetTotal; IReadOnlyList<…> Lines /* Count read */ }
PurchaseReceiptView { DateOnly? ReversedOn; IReadOnlyList<PurchaseReceiptLineView> Lines }
PurchaseReceiptLineView { int LineNo; decimal UnitPrice; decimal Value; decimal NotInvoicedQuantity; decimal NotInvoicedValue; IReadOnlyList<string> Invoices }
```

Every list page reads O(page) states (`PagedReadProbe.Bound`), including `purchase.received-not-invoiced` with 400
receipts (OR198).

### Explain facts (`OrderLineFacts`, string constants; each fact needs a non-blank label)

`Receipt`, `ReceiptLine`, `Order`, `OrderLine`, `Invoice`, `Cleared`, `Difference`, `OnHand` (Q), `MatchedQuantity` (q),
`Share`, `Quantity`, `UnitPrice`. Values are invariant text (numbers parsed with `decimal.Parse`). On a matched invoice's
GRNI line: Receipt, ReceiptLine, Order, Cleared, Difference. On the price-difference inventory line: Invoice, Receipt,
ReceiptLine, OnHand, MatchedQuantity, Share. On a receipt's GRNI line: Receipt, Order, OrderLine, Quantity, UnitPrice.

### Error codes (tests use the literal codes)

order.account-allows-direct-posting (suggests `account.update`), order.account-locked, order.accounts-same,
order.setup-missing (arg `productGroup`, suggests `order.set-posting-setup`, field `lines[i].orderLineNo`),
order.unreferenced-balance (warning on the setup view; args `account`, `balance`), purchase.unit-price-required (args
`item`, `location`), purchase.order-no-lines, purchase.order-too-many-lines, purchase.order-quantity-invalid,
purchase.order-unit-price-invalid, purchase.order-version-conflict (arg `version`), purchase.order-line-locked,
purchase.order-quantity-below-received (arg `received`), purchase.order-line-has-receipts (arg `lineNo`),
purchase.order-vendor-locked, purchase.order-currency-locked, purchase.order-already-issued, purchase.order-cancelled,
purchase.order-has-receipts (suggests `purchase.close-order`), purchase.order-closed (suggests `purchase.reopen-order`),
purchase.order-not-found, purchase.order-not-issued (suggests `purchase.issue-order`), purchase.order-line-not-found,
purchase.over-receipt (args `ordered`, `received`, `requested`; suggests `purchase.change-order`),
purchase.receipt-not-found, purchase.receipt-line-not-found, purchase.receipt-reversed, purchase.receipt-vendor-mismatch
(arg `vendor`: the receipt's vendor id "D" or name), purchase.receipt-currency-mismatch (arg `currency`: the receipt's),
purchase.receipt-over-invoiced (args `notInvoiced`, `requested`; on `purchase.reverse-credit-memo` field `creditMemoNo`
with args `receipt`, `line`, `notInvoiced`, `requested`), purchase.receipt-invoiced (arg `invoices`, suggests
`purchase.post-credit-memo`), purchase.receipt-already-reversed, purchase.reverse-before-receipt. Reused: vendor.*,
item.*, location.*, bin.*, stock.*, currency.not-found, currency.no-rate (arg `currency`), period.closed,
account.in-use (args `use`, `owner`), kernel.reason-required.

## Purchasing (`NewDay.Modules.Purchasing`), change S2

```csharp
public sealed record PurchaseLine(string Description, decimal Quantity, decimal UnitPrice, string? Account,      // Account becomes optional
    string? TaxCategory = null, IReadOnlyList<DimensionValueRef>? Dimensions = null, string? ProductGroup = null,
    string? ReceiptNo = null, int? ReceiptLineNo = null);                                                         // new, last
public sealed record PostedPurchaseLine(..., PostedReceiptMatch? Receipt = null);                                 // new, last
public sealed record PostedReceiptMatch(string ReceiptNo, int LineNo, decimal Quantity, decimal Cleared, decimal Difference);
public static class PurchasingSlots { public static readonly ProviderSlot<…, …> ReceiptMatch; }                  // Name "purchase.receipt-match"
```

- Errors: `purchase.receipt-matching-unavailable` (no provider; `lines[i].receiptNo`), `purchase.receipt-line-account`
  (`lines[i].account` on a matched line), `purchase-invoice.account-required` (`lines[i].account` on an unmatched line).
- The existing `PurchaseContractTests.P53` now lists `receiptLineNo` and `receiptNo` among the line properties (OR201;
  edited by the test author with the spec change).
- `ScopeCatalog`: `purchase.*` maps to `purchase.post` today; the order commands need their own scopes (above).

## Inventory (`NewDay.Modules.Inventory`), changes I1–I5

```csharp
public enum StockMovementKind { ..., PurchaseReceipt, PriceDifference, ... }   // wire purchase-receipt, price-difference (O2/O3 add the rest)
public enum StockValuation { ..., Revalue }                                    // wire revalue
public sealed record StockMovementLine(..., PartyRef? Party = null, string? AdjustmentAccount = null);   // new, last
```

- A receipt line's `OffsetAccount` is the GRNI account and its `AdjustmentAccount` the inventory adjustment account
  (4000); `Party` is the vendor. A price-difference line has quantity 0, valuation `Revalue`, `Paired` = the receipt's
  movement line (`StockLineRef(item, location, version, line)`), party the vendor.
- Reversals of order documents use `StockMovementKind.Reversal` and keep the document number.
- `stock.reverse` of a receipt number is refused `stock.reverse-through-source`, suggesting `purchase.reverse-receipt`;
  `stock.document-list` does not list order documents.

## Localization.EE

- `EstonianSetup.Version` > 12. A company with the pack (and Orders installed) gets 2110 *Saabunud arveteta kaubad*
  (liability, no direct posting), 1510 *Lähetatud arveteta kaubad* (asset, no direct posting), and the order setup
  GOODS → 2110 / 1510 / 4000 / 4000. The pack applies without the Orders module installed (OR63).

## Test projects touched outside this one

- `tests/NewDay.Contracts.Tests/OrdersContractTests.cs` (new; OR200–OR205; compiles today, fails until built).
- `tests/NewDay.Contracts.Tests/PurchaseContractTests.cs` (P53 line list, see above).
- This project links `tests/NewDay.Architecture.Tests/Repo.cs` and `CountryTerms.cs` for OR206.

---

# O2 (order to cash): public surface the O2 tests assume

Written by the test author from `docs/specs/orders.md` (O2 rows OR100–OR139, OR185–OR187, OR193–OR195 and the O2 parts of
OR200–OR205), before any implementation. The O2 tests live in `O2/` and in `tests/NewDay.Contracts.Tests/OrdersO2ContractTests.cs`
(string-based, compiles today). Until these names exist, `O2/` is the only part of this project that does not compile.
Positional order matters only for the records the tests construct (commands, command lines, `SalesLine`); events, views and
rows are read by property name only. Everything else is the implementer's choice.

## Orders (`NewDay.Modules.Orders`)

```csharp
public enum SalesOrderStatus { Draft, Released, Cancelled, Closed }   // wire: draft, released, cancelled, closed (list filter `status=released`)
public enum OrderInvoiceStatus { None, Partial, Invoiced }            // wire: none, partial, invoiced; against ordered − closed (#194 O2 decision 5)
```

### Commands (positional, in this order)

```csharp
[ContractName("sales.create-order")]   CreateSalesOrder(Guid CommandId, Guid CustomerId, DateOnly OrderDate, string LocationCode, IReadOnlyList<SalesOrderLineInput> Lines, string? Currency = null, DateOnly? RequestedDate = null, string? CustomerReference = null)
SalesOrderLineInput(string ItemNo, decimal Quantity, decimal UnitPrice, string? LocationCode = null, string? Description = null, string? TaxCategory = null, IReadOnlyList<DimensionValueRef>? Dimensions = null, int? LineNo = null)
                                       // UnitPrice is required (not nullable): the schema refusal of OR101
[ContractName("sales.change-order")]   ChangeSalesOrder(Guid CommandId, string OrderNo, IReadOnlyList<SalesOrderLineInput> Lines, long? ExpectedVersion = null, Guid? CustomerId = null, string? Currency = null, DateOnly? OrderDate = null, string? LocationCode = null, DateOnly? RequestedDate = null, string? CustomerReference = null)
                                       // as purchase.change-order: header members left null stay; Lines is the whole new line list
[ContractName("sales.release-order")]  ReleaseSalesOrder(Guid CommandId, string OrderNo)
[ContractName("sales.cancel-order"), RequiresReason] CancelSalesOrder(Guid CommandId, string OrderNo)
[ContractName("sales.close-order"), RequiresReason]  CloseSalesOrder(Guid CommandId, string OrderNo)
[ContractName("sales.reopen-order")]   ReopenSalesOrder(Guid CommandId, string OrderNo)

[ContractName("sales.post-shipment")]  PostSalesShipment(Guid CommandId, string OrderNo, DateOnly PostingDate, IReadOnlyList<SalesShipmentLineInput> Lines)
SalesShipmentLineInput(int OrderLineNo, decimal Quantity, string? Bin = null, string? Lot = null, IReadOnlyList<string>? Serials = null)
[ContractName("sales.reverse-shipment"), RequiresReason] ReverseSalesShipment(Guid CommandId, string ShipmentNo, DateOnly PostingDate)
```

Tool schemas (`OrdersO2ContractTests`): `sales.create-order` properties exactly `commandId, currency, customerId,
customerReference, lines, locationCode, orderDate, requestedDate` (required `commandId, customerId, lines, locationCode,
orderDate`), lines exactly `description, dimensions, itemNo, lineNo, locationCode, quantity, taxCategory, unitPrice`
(required `itemNo, quantity, unitPrice`); `sales.post-shipment` properties exactly `commandId, lines, orderNo, postingDate`
(all required), lines exactly `bin, lot, orderLineNo, quantity, serials` (required `orderLineNo, quantity`);
`sales.reverse-shipment` required `commandId, postingDate, shipmentNo`; release, cancel, close, reopen required `commandId,
orderNo`; `sales.change-order` has `expectedVersion`, required `commandId, lines, orderNo`.

References: `orderNo` → `sales-order`; `shipmentNo` on `sales.reverse-shipment` → `sales-shipment`; `customerId` →
`customer`; `itemNo` → `item`; `locationCode` → `location`; `lines[].taxCategory` → `tax-category`; `bin` → `bin`; `lot` → `lot`.
`lines[].orderLineNo` on `sales.post-shipment` names a lookup with filter `orderNo`; `sales.post-invoice`
`lines[].shipmentNo` names a lookup with filter `customerId`, and `lines[].shipmentLineNo` has a reference.

Labels: `sales.create-order` "Create sales order" / "Loo müügitellimus", `sales.release-order` "Release sales order" /
"Kinnita müügitellimus", `sales.post-shipment` "Post shipment" / "Konteeri lähetus", `sales.reverse-shipment` "Reverse
shipment" / "Tühista lähetus"; en and et on every field.

Scopes: the six order commands → `sales.order`; `sales.post-shipment`, `sales.reverse-shipment` → `sales.ship`.

Number series `SO` and `SH`, prefixes `SO-` and `SH-`, no padding (SO-1, SH-1), on a company with the Estonian pack (a new
pack version, as `GR` was). The sales invoice and credit memo keep `SI` and `SC`. The order number is drawn at creation
(decision 12); reversals draw none.

### Events (contract names; properties the tests read)

```csharp
[ContractName("sales.order-created")]           SalesOrderCreated { string No; Guid CustomerId; DateOnly OrderDate; string Currency; IReadOnlyList<SalesOrderLine> Lines; decimal NetTotal }
SalesOrderLine { int LineNo; string ItemNo; string LocationCode; string Description; decimal Quantity; decimal UnitPrice; decimal Amount; string ProductGroup }
[ContractName("sales.order-changed")]           SalesOrderChanged { string OrderNo; Guid CustomerId; string Currency; IReadOnlyList<SalesOrderLine> Lines }   // header and whole line list after the change
[ContractName("sales.order-released")]          SalesOrderReleased { string OrderNo; long ReleasedVersion }
[ContractName("sales.order-cancelled")]         SalesOrderCancelled { string OrderNo }
[ContractName("sales.order-closed")]            SalesOrderClosed { string OrderNo }
[ContractName("sales.order-reopened")]          SalesOrderReopened { string OrderNo }
[ContractName("sales.order-shipped")]           SalesOrderShipped { string OrderNo; string ShipmentNo; IReadOnlyList<OrderLineQuantity> Lines }            // in the order stream
[ContractName("sales.order-shipment-reversed")] SalesOrderShipmentReversed { string OrderNo; string ShipmentNo; IReadOnlyList<OrderLineQuantity> Lines }   // quantity sign free (tests use |q|)
[ContractName("sales.shipment-posted")]         SalesShipmentPosted { string No; string OrderNo; Guid CustomerId; DateOnly PostingDate; IReadOnlyList<SalesShipmentPostedLine> Lines }
SalesShipmentPostedLine { int LineNo; int OrderLineNo; string ItemNo; string LocationCode; string? Bin; decimal Quantity; decimal Value }   // Value = the cost taken out, positive (the SNI debit)
[ContractName("sales.shipment-reversed")]       SalesShipmentReversed { string ShipmentNo; DateOnly PostingDate }
[ContractName("sales.shipment-invoiced")]       SalesShipmentInvoiced { string ShipmentNo; string InvoiceNo; DateOnly PostingDate; IReadOnlyList<ShipmentInvoicedLine> Lines }
[ContractName("sales.shipment-invoice-credited")] SalesShipmentInvoiceCredited { string ShipmentNo; string InvoiceNo; string CreditMemoNo; DateOnly PostingDate; IReadOnlyList<ShipmentInvoicedLine> Lines }
ShipmentInvoicedLine { int LineNo; decimal Quantity; decimal Value }   // Value = the SNI take = the COGS amount, positive
```

- Shipment lines are numbered 1, 2, … in the order of the command's lines.
- `SalesShipmentInvoiced.PostingDate` is the date SNI is taken (the invoice's posting date, or the credit memo reversal's
  date when the reversal matches the lines again, OR126, which emits `sales.shipment-invoiced` again with the invoice's
  number). Every take follows the partial-take rule on the line's uninvoiced (quantity, value) at that point.
- `SalesShipmentInvoiceCredited` gives back exactly what the credited invoice's takes hold (quantity and value), dated the
  credit memo's posting date.
- The order stream, the shipment stream and the stock streams each get their own events (OR103).

### Streams (`OrderStreams`; keys `"{company:D}:{no}"`)

```csharp
StreamId SalesOrder(CompanyId company, string no);      // sales-order/{company}:{no}; create = version 1, release = 2, each change +1
StreamId SalesShipment(CompanyId company, string no);   // sales-shipment/{company}:{no}
```

### Read names (`OrderReadNames`) and rows

| Constant | Value | Kind | Row / view | Filters |
| --- | --- | --- | --- | --- |
| `SalesOrder` | `sales-order` | record (+ lookup) | `SalesOrderView` below | |
| `SalesShipment` | `sales-shipment` | record (+ lookup) | `SalesShipmentView` below | |
| `SalesOrderList` | `sales.order-list` | query, newest first | `SalesOrderListRow { string No; Guid CustomerId; string Currency; decimal NetTotal; SalesOrderStatus Status; FulfilmentStatus ShipmentStatus; OrderInvoiceStatus InvoiceStatus; bool ChangedSinceRelease }` | `status`, `customerId`, `itemNo`, `from`, `to` (order date) |
| `SalesOpenOrderLines` | `sales.open-order-lines` | query, by requested date | `OpenSalesOrderLineRow { string OrderNo; int LineNo; string ItemNo; string LocationCode; decimal Outstanding; DateOnly? RequestedDate }` (released orders, outstanding > 0) | `customerId`, `itemNo`, `locationCode` |
| `ShippedNotInvoiced` | `sales.shipped-not-invoiced` | query | `ShippedNotInvoicedRow { Guid CustomerId; string ShipmentNo; int ShipmentLineNo; string OrderNo; string ItemNo; decimal Quantity; decimal Value; decimal UnitPrice; string Currency; DateOnly PostingDate }` (PostingDate = the shipment's) | `customerId`, `shipmentNo`, `orderNo` |
| `ShipmentList` | `sales.shipment-list` | query, newest first | `SalesShipmentListRow { string No; ... }` | |
| `Availability` | `item.availability` | query | `ItemAvailabilityRow { string ItemNo; string LocationCode; decimal OnHand; decimal OnSalesOrders; decimal OnPurchaseOrders; decimal Available; decimal Projected }`, one row per item and location | `itemNo`, `locationCode` |

```csharp
SalesOrderView { string No; Guid CustomerId; string Currency; SalesOrderStatus Status; long Version; long? ReleasedVersion; bool ChangedSinceRelease;
                 decimal NetTotal; FulfilmentStatus ShipmentStatus; OrderInvoiceStatus InvoiceStatus; IReadOnlyList<SalesOrderLineView> Lines;
                 IReadOnlyList<string> Shipments; IReadOnlyList<string> Invoices; IReadOnlyList<SalesOrderVersionView> Versions }
SalesOrderLineView { int LineNo; decimal Quantity; decimal UnitPrice; decimal Amount; IReadOnlyList<DimensionValueRef>? Dimensions;
                     decimal Shipped; decimal Returned; decimal Invoiced; decimal Outstanding; decimal ClosedQuantity }
SalesOrderVersionView { long Version; string Command /* contract name */; Actor Actor; decimal NetTotal }
SalesShipmentView { DateOnly? ReversedOn; IReadOnlyList<SalesShipmentLineView> Lines }
SalesShipmentLineView { int LineNo; decimal Quantity; decimal Value; decimal NotInvoicedQuantity; decimal NotInvoicedValue; IReadOnlyList<string> Invoices }
```

Availability: on sales orders = outstanding on released and draft orders; on purchase orders = outstanding on issued
orders; available = on hand − on sales orders (negative is a shortage); projected = available + on purchase orders.
Cancelled and closed orders count nothing. Every list page reads O(page) states, `sales.shipped-not-invoiced` included.

### Explain facts (`OrderLineFacts`)

New: `Shipment`, `ShipmentLine`. A COGS line of an invoice's contributor entry has `Invoice`, `Shipment`, `ShipmentLine`
(non-blank labels; values invariant text).

### Error codes (tests use the literal codes)

sales.order-no-lines (`lines`), sales.order-too-many-lines (`lines`), sales.order-quantity-invalid (`lines[i].quantity`),
sales.order-unit-price-invalid (`lines[i].unitPrice`), sales.order-version-conflict (`expectedVersion`, arg `version`),
sales.order-line-locked (`lines[i].itemNo` / `lines[i].locationCode`), sales.order-quantity-below-shipped (arg `shipped`),
sales.order-line-has-shipments (`lines`, arg `lineNo`), sales.order-customer-locked (`customerId`),
sales.order-currency-locked (`currency`), sales.order-already-released (`orderNo`), sales.order-cancelled (`orderNo`),
sales.order-has-shipments (`orderNo`, suggests `sales.close-order`), sales.order-closed (`orderNo`, suggests
`sales.reopen-order`), sales.order-not-closed (`orderNo`), sales.order-not-found (`orderNo`), sales.order-not-released
(`orderNo`; suggests `sales.release-order` on a shipment, `sales.cancel-order` on closing a draft),
sales.order-line-not-found (`lines[i].orderLineNo`), sales.over-shipment (`lines[i].quantity`, args `ordered`, `shipped`,
`requested`, `outstanding` (ordered − shipped; #194 O2 decision 4) — lines of one shipment add up, `requested` is cumulative; suggests `sales.change-order`),
sales.shipment-matching-unavailable (`lines[i].shipmentNo`, no provider), sales.shipment-not-found
(`lines[i].shipmentNo`; `shipmentNo` on the reversal), sales.shipment-line-not-found (`lines[i].shipmentLineNo`),
sales.shipment-reversed (`lines[i].shipmentNo`), sales.shipment-customer-mismatch (`lines[i].shipmentNo`),
sales.shipment-currency-mismatch (`lines[i].shipmentNo`), sales.shipment-product-group-mismatch
(`lines[i].productGroup`), sales.shipment-over-invoiced (`lines[i].quantity`, args `notInvoiced`, `requested`, lines of
one invoice add up; on `sales.reverse-credit-memo` field `creditMemoNo`, same args), sales.shipment-invoiced
(`shipmentNo`, arg `invoices`, suggests `sales.post-credit-memo`), sales.shipment-already-reversed (`shipmentNo`),
sales.reverse-before-shipment (`postingDate`). Reused: customer.not-found, customer.blocked (`customerId`), item.*,
location.*, bin.*, stock.* (`stock.insufficient` on `lines[i].quantity` with args `bin`, `available`, `requested`),
currency.not-found, period.closed, order.setup-missing (`lines[i].orderLineNo`), kernel.reason-required,
stock.reverse-through-source (suggests `sales.reverse-shipment` for a shipment number).

## Sales (`NewDay.Modules.Sales`), changes S1 and S2

```csharp
public sealed record SalesLine(string Description, decimal Quantity, decimal UnitPrice, string ProductGroup,
    string? TaxCategory = null, IReadOnlyList<DimensionValueRef>? Dimensions = null,
    string? ShipmentNo = null, int? ShipmentLineNo = null, DateOnly? SupplyDate = null);   // new, last; optional
```

- The tax engine uses a line's own `SupplyDate` ahead of the invoice's; a matched line's defaults to its shipment's
  posting date. `PostedSalesLine.TaxDate` and `PostedTaxLine.TaxDate` show it (tax lines are split per tax date, OR124).
- Slot `sales.shipment-match` (exclusive); without a provider a line with `ShipmentNo` is refused
  `sales.shipment-matching-unavailable` (OR128).
- The `sales.post-invoice` required lists are unchanged (OR202).
- A matched line's SNI credit carries the shipment line's dimensions; revenue and COGS carry the invoice line's (#194 O2
  decision 6).
- `sales.post-standalone-credit-memo` refuses a line with `ShipmentNo`/`ShipmentLineNo`:
  `sales.shipment-matching-unavailable` on `lines[i].shipmentNo` (#194 O2 decision 8).

## Inventory (`NewDay.Modules.Inventory`), change I2 and I4 on shipments

```csharp
public enum StockMovementKind { ..., Shipment }   // wire shipment, in the stock.ledger kind options
```

- A shipment line: kind `Shipment`, valuation `Outbound`, negative quantity and value, `OffsetAccount` = SNI,
  `OffsetDimensions` = the order line's, `AdjustmentAccount` = COGS, `Party` = the customer.
- A shipment reversal line: kind `Reversal`, document = the shipment number, valuation `Follows`, `Paired` = the shipment's
  movement line (`StockLineRef(item, location, version, line)`), positive at the shipment line's value.

## O2 review (PR #477, decisions on #194): refusals the tests expect

- `sales.reverse-credit-memo` of an invoice whose issued number another live invoice now holds:
  `sales.issued-no-duplicate` (`SalesErrors.IssuedNoDuplicate`) on `creditMemoNo`, arg `no` = the holder (M1).
- `purchase.reverse-credit-memo` of an invoice whose vendor invoice number the vendor's other live invoice now holds:
  `purchase-invoice.duplicate-vendor-invoice` (`PurchaseErrors.InvoiceDuplicateVendorInvoice`) on `creditMemoNo` (M1).
- `sales.reverse-credit-memo` / `purchase.reverse-credit-memo` of a credit memo marked as an internal correction:
  `credit-memo.marked-internal-correction` on `creditMemoNo`, suggestion `sales.unmark-internal-correction` /
  `purchase.unmark-internal-correction` (M2; new code, same on both sides).
- `sales.mark-internal-correction` / `purchase.mark-internal-correction` of a reversed credit memo:
  `internal-correction.memo-reversed` on `creditMemoNo` (M2; new code, same on both sides).
- A quote line (`sales.create-quote`, `sales.update-quote`) with `shipmentNo` or `shipmentLineNo`:
  `sales.shipment-matching-unavailable` on that line, with or without the Orders module.

## Costing part B (#141): `B/OrdersCostingTests.cs`

Uses the part B surface listed in `tests/NewDay.Modules.Inventory.Tests/PUBLIC_SURFACE.md` ("Part B") through the linked
`CostingHarness` and `CostingChecks`. Orders adds nothing new, except that FIFO items (`CostingMethod.Fifo`) are
received, shipped and invoiced from receipts (no `order.fifo-not-available`), the movement row of a shipment carries
the COGS `AdjustmentAccount`, the order line's dimensions and the customer as `Party`, and a matched invoice's price
difference is a `revalue` line (`StockValuation.Revalue`) that names the receipt line and carries the vendor as `Party`
and the price-difference account.

---

# O3 (returns, and FIFO for orders): public surface the O3 tests assume

Written by the test author from `docs/specs/orders.md` (§9 OR150–OR171, the "Returns (O3)" model section, decision 8, S3,
S4, I7/C3, OR188 and the O3 parts of OR200–OR205 and of the invariants), before any implementation. The O3 tests live in
`O3/`, `B/OrdersReturnCostingTests.cs`, the extended property generators (`OrdersPropertyTests`, `O2/SalesPropertyTests`
and their models) and `tests/NewDay.Contracts.Tests/OrdersO3ContractTests.cs` (string-based). Until these names exist,
this project does not compile. Positional order matters only for the records the tests construct (commands, command
lines, `PurchaseLine`, `SalesCreditMemoLine`); events, views and rows are read by property name only.

## Orders (`NewDay.Modules.Orders`)

### Commands (positional, in this order)

```csharp
[ContractName("purchase.post-return-shipment")]  PostPurchaseReturnShipment(Guid CommandId, Guid VendorId, DateOnly PostingDate, IReadOnlyList<PurchaseReturnShipmentLineInput> Lines)
PurchaseReturnShipmentLineInput(string ReceiptNo, int ReceiptLineNo, decimal Quantity, string? Bin = null, string? Lot = null, IReadOnlyList<string>? Serials = null)
[ContractName("purchase.reverse-return-shipment"), RequiresReason] ReversePurchaseReturnShipment(Guid CommandId, string ReturnShipmentNo, DateOnly PostingDate)

[ContractName("sales.post-return-receipt")]      PostSalesReturnReceipt(Guid CommandId, Guid CustomerId, DateOnly PostingDate, IReadOnlyList<SalesReturnReceiptLineInput> Lines)
SalesReturnReceiptLineInput(string ShipmentNo, int ShipmentLineNo, decimal Quantity, string? Bin = null, string? Lot = null, IReadOnlyList<string>? Serials = null)
[ContractName("sales.reverse-return-receipt"), RequiresReason] ReverseSalesReturnReceipt(Guid CommandId, string ReturnReceiptNo, DateOnly PostingDate)
```

Tool schemas (`OrdersO3ContractTests`): `purchase.post-return-shipment` properties exactly `commandId, lines, postingDate,
vendorId` (all required), lines exactly `bin, lot, quantity, receiptLineNo, receiptNo, serials` (required `quantity,
receiptLineNo, receiptNo`); `sales.post-return-receipt` properties exactly `commandId, customerId, lines, postingDate` (all
required), lines exactly `bin, lot, quantity, serials, shipmentLineNo, shipmentNo` (required `quantity, shipmentLineNo,
shipmentNo`); the reversals require `commandId, postingDate, returnShipmentNo` / `returnReceiptNo`. Labels:
`purchase.post-return-shipment` "Post return to vendor" / "Konteeri tagastus tarnijale", `sales.post-return-receipt` "Post
customer return" / "Konteeri kliendi tagastus"; en and et on every command and field. References: `vendorId` → `vendor`,
`customerId` → `customer`, `bin` → `bin`, `lot` → `lot`; `lines[].receiptNo`, `lines[].shipmentNo`, `returnShipmentNo`
and `returnReceiptNo` have a reference (lookup of the implementer's choice). Scopes: purchase returns `purchase.receive` or
`purchase.order`, sales returns `sales.ship` or `sales.order` (the spec names none; the tests accept either).

- Number series `PRT` and `SRT`, prefixes `PRT-` and `SRT-`, no padding, on a company with the Estonian pack. Reversals
  draw none. Return lines are numbered 1, 2, … in command order.
- A return goes to the receipt or shipment line's item and location (the line has no location member).

### Events (contract names; properties the tests read)

```csharp
[ContractName("purchase.return-shipment-posted")]   PurchaseReturnShipmentPosted { string No; Guid VendorId; DateOnly PostingDate; IReadOnlyList<PurchaseReturnShipmentPostedLine> Lines }   // in purchase-return/{company}:{no}
PurchaseReturnShipmentPostedLine { int LineNo; string ReceiptNo; int ReceiptLineNo; string ItemNo; string LocationCode; string? Bin;
                                   decimal Quantity; decimal Value /* the stock value out, positive */;
                                   decimal UninvoicedQuantity; decimal UninvoicedValue /* the receipt line's GRNI take for u */;
                                   decimal InvoicedQuantity; decimal InvoicedValue /* returned, not credited, at the invoiced cost */ }
[ContractName("purchase.return-shipment-reversed")] PurchaseReturnShipmentReversed { string ReturnShipmentNo; DateOnly PostingDate }
[ContractName("purchase.return-shipment-credited")] PurchaseReturnShipmentCredited { string ReturnShipmentNo; string CreditMemoNo; DateOnly PostingDate; IReadOnlyList<ReturnCreditedLine> Lines }        // in the return stream
[ContractName("purchase.return-shipment-credit-reversed")] PurchaseReturnShipmentCreditReversed { same members }   // purchase.reverse-credit-memo of a matched vendor credit
ReturnCreditedLine { int LineNo; decimal Quantity; decimal Cleared /* GRNI credited */; decimal Amount /* A, accounting currency */; decimal Difference /* A − Cleared */ }

[ContractName("sales.return-receipt-posted")]       SalesReturnReceiptPosted { string No; Guid CustomerId; DateOnly PostingDate; IReadOnlyList<SalesReturnReceiptPostedLine> Lines }   // in sales-return/{company}:{no}
SalesReturnReceiptPostedLine { int LineNo; string ShipmentNo; int ShipmentLineNo; string ItemNo; string LocationCode; string? Bin;
                               decimal Quantity; decimal Value /* the provisional value back in, positive */;
                               decimal UninvoicedQuantity; decimal UninvoicedValue /* the SNI take for u */;
                               decimal InvoicedQuantity; decimal InvoicedValue /* = Value − UninvoicedValue, credited to COGS */ }
[ContractName("sales.return-receipt-reversed")]     SalesReturnReceiptReversed { string ReturnReceiptNo; DateOnly PostingDate }
```

Rules the model oracles check (`OrdersModel`, `SalesOrdersModel`):
- u = min(q, the line's uninvoiced quantity); its value is the line's partial take round(V × u / Q, 2), the last take exact.
- A sales return's `Value` is the partial take of the shipment line's not-yet-returned (quantity, value) (I7); a reversal
  gives it back.
- A vendor credit's `Cleared` is the partial take of the return line's not-credited (quantity, value); the last take exact.
- A credit memo reversal (`…-credit-reversed`) gives back exactly what that credit memo took.
- `sales.shipment-invoice-credited` of a partial credit memo gives back round(v × q / Q, 2) of what the invoice holds
  (Q, v) on that shipment line, exactly v when q = Q.

### Streams (`OrderStreams`)

```csharp
public const string PurchaseReturnCategory = "purchase-return";
public const string SalesReturnCategory = "sales-return";
StreamId PurchaseReturn(CompanyId company, string no);   // purchase-return/{company}:{no}
StreamId SalesReturn(CompanyId company, string no);      // sales-return/{company}:{no}
```

No `cost.adjust` reads or writes them (OR188; `B/OrdersCostingTests.OrderCategories`).

### Reads

- `PurchaseOrderLineView` gains `decimal Returned`; `Outstanding` is not reopened by a return (decision 7, OR150).
- `PurchaseReceiptLineView` gains `decimal Returned`; `NotInvoicedQuantity` / `NotInvoicedValue` drop by a return's
  uninvoiced part.
- `SalesShipmentLineView` gains `decimal Returned`; `SalesOrderLineView.Returned` is filled.
- `purchase.received-not-invoiced` gains one row per return line not credited: `ReceiptNo` = the return number (PRT-n),
  `ReceiptLineNo` = the return line, `VendorId`, `Value` = −(not credited value), `Quantity` signed negative (the tests
  compare its magnitude). Totals per vendor and overall = −GRNI.

### Error codes

purchase.over-return (`lines[i].quantity`, args `received`, `returned`, `requested`; lines of one return add up),
purchase.return-serial-not-received (`lines[i].serials[j]`), purchase.return-over-credited (`lines[i].quantity`, arg
`notCredited`; lines of one credit memo add up), purchase.return-vendor-mismatch (`lines[i].returnShipmentNo`),
purchase.return-credited (`returnShipmentNo`, suggestion `purchase.reverse-credit-memo`), purchase.receipt-returned (on
`purchase.reverse-receipt`), sales.over-return (`lines[i].quantity`, args `shipped`, `returned`, `requested`),
sales.return-serial-not-shipped (`lines[i].serials[j]`), sales.return-customer-mismatch (`lines[i].shipmentNo`),
sales.shipment-returned (on `sales.reverse-shipment`), sales-credit-memo.over-credited (`lines[i].quantity`, arg
`notCredited`). Reused: stock.* (`stock.insufficient` arg `available`), period.closed, kernel.reason-required,
purchase.receipt-matching-unavailable (`lines[i].returnShipmentNo` on a standalone credit memo without the Orders module).

## Purchasing (`NewDay.Modules.Purchasing`), change S3

```csharp
public sealed record PurchaseLine(..., string? ReceiptNo = null, int? ReceiptLineNo = null,
    string? ReturnShipmentNo = null, int? ReturnLineNo = null);   // new, last; optional
```

- On `purchase.post-standalone-credit-memo` a line with `ReturnShipmentNo` leaves `Account` out; product group and tax
  category default as on a matched invoice line (vat-from-item). It matches through the `purchase.receipt-match` slot.
- On `purchase.post-invoice` a line naming a return line is refused on `lines[i].returnShipmentNo` (code of the
  implementer's choice).
- `PurchaseContractTests.P53` and `StandaloneCreditMemoContractTests.SCM61` list `returnLineNo` and `returnShipmentNo`.

## Sales (`NewDay.Modules.Sales`), change S4

```csharp
public sealed record PostSalesCreditMemo(..., string? IssuedNo = null, IReadOnlyList<SalesCreditMemoLine>? Lines = null);   // new, last
public sealed record SalesCreditMemoLine(int InvoiceLineNo, decimal Quantity, string? ReturnReceiptNo = null, int? ReturnLineNo = null);
```

- Without `Lines` (null or empty) the whole invoice is credited, as today. With them, the named quantities at the invoice
  line's price, tax rate, exchange rate and dimensions; `SalesCreditMemoPosted.InvoiceNo` names the invoice and its `Lines`
  are the credited lines.
- `StandaloneCreditMemoContractTests.SCM61`: `sales.post-credit-memo` has `lines` (not required); the purchase credit memo
  has none.

## Inventory (`NewDay.Modules.Inventory`), I2 and I7

```csharp
public enum StockMovementKind { ..., PurchaseReturn, SalesReturn }   // wire purchase-return, sales-return, in the stock.ledger kind options
```

- A purchase return line: kind `PurchaseReturn`, valuation `Fixed`, `Paired` = the receipt's movement line, party the
  vendor, negative. Its reversal: kind `Reversal`, document = the return number, valuation `Follows`, `Paired` = the
  return's movement line.
- A sales return line: kind `SalesReturn`, valuation `Follows` (partial), `Paired` = the shipment's movement line, party the
  customer, adjustment account COGS. Its reversal: kind `Reversal`, valuation `Fixed`, `Paired` = the return's line.
- Part B costs a partial `follows` as the take of the followed line's not-yet-followed (quantity, actual cost) (OR155).

## O3 review decisions (#194, "#139 orders O3 (PR #483): review decisions"): what the tests now assume

- **B1.** A `fixed` return of an average item is costed at min(provisional, pool value): OR160 with the worker leaves
  the adjustment 0 and the W/MAIN pool 9 / 112.50 (`B/OrdersReturnCostingTests`).
- **M1/M2.** An unnamed credit on a shipment-matched invoice line first credits the line's returned, invoiced units not
  yet credited, in return-number order (`sales.return-receipt-credited`, no SNI, no COGS). The rest of a partial memo
  (`lines` given) is a price allowance: no `sales.shipment-invoice-credited`, no SNI, no COGS, and the goods stay
  invoiced. The rest of a full memo goes back to SNI at what the invoice holds less the returned, invoiced units (m6).
  `sales.credit-returned-goods` is removed. The sales model also checks: not invoiced ≤ shipped − returned per line.
- **m1.** `purchase.receipt-returned` on `purchase.post-credit-memo` counts only returns the vendor has not credited.
- **m2.** `sales.return-credited` (field `returnReceiptNo`, suggestion `sales.reverse-credit-memo`) has arg
  `creditMemos` naming the memos.
- **m4.** `purchase.received-not-invoiced` return rows: `ReceiptNo` = the receipt returned against, `ReceiptLineNo` = its
  line, a new `string? ReturnShipmentNo` (null on receipt rows); the `receiptNo` filter returns them. The tests read the
  member by name (`ReturnsTestData.ReturnShipmentNoOf`) until it exists.
- **m5.** The memo that fully credits a line takes the accounting-currency rest: AR, revenue and VAT end at exactly 0.
