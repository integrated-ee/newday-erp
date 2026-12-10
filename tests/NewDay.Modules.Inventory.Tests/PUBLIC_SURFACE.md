# Public surface the inventory A1 tests assume

Written by the test author from `docs/specs/inventory.md` (3e69681) and ADR 0032, before any implementation. Build
exactly these names; anything not listed is the implementer's choice. Member order of positional records matters only
where the tests construct the record (commands, lines, `StockRef`, `AccountUse`, `StockLineRef`).

## Kernel (`NewDay.Kernel`, Kernel.Abstractions)

```csharp
public sealed record StockRef(string Item, string Location);

// JournalLine gains a last optional positional member:
public sealed record JournalLine(..., PartyRef? Party = null, StockRef? Stock = null);

// JournalEntryBuilder: Debit/Credit gain an optional named parameter `StockRef? stock = null`.
//   .Debit("1500", 125m, stock: new StockRef("W", "MAIN"))

// BalanceTarget gains a last optional positional member:
public sealed record BalanceTarget(string? Account = null, PartyRef? Party = null, DateOnly? From = null, DateOnly? To = null, StockRef? Stock = null);

// IExplainService (and ExplainService, on both kernels):
Task<StockBalances> StockBalancesAsync(CommandContext context, string account, CancellationToken cancellationToken = default);
public sealed record StockBalances(string Account, IReadOnlyList<StockBalance> ByStock, decimal Unreferenced);
public sealed record StockBalance(StockRef Stock, decimal Amount);
```

- `KernelJson` round-trips `JournalLine.Stock`.
- PostgreSQL: `journal_line` gets exactly two new nullable columns whose names start with `stock` (e.g. `stock_item`,
  `stock_location`); `ReadJournalAsync` and explain return the reference.
- `JournalEntry.Reverse` keeps each line's `Stock` (it does today through `with`).

## Finance (`NewDay.Modules.Finance`)

```csharp
public static class FinanceSlots
{
    public static readonly ProviderSlot<CompanyId, IReadOnlyList<AccountUse>> AccountUses; // name "account.uses", chained, initial []
}
public sealed record AccountUse(string Account, string Use, string Owner, bool NoDirectPosting = false); // the owning module sets NoDirectPosting; inventory uses set it true
FinanceErrors.AccountInUse = "account.in-use";
```

- Finance's own uses, owner `FinanceModule.ModuleName` ("finance"): use `receivables` for customer posting groups
  (asserted exactly); payables, VAT (payable / deductible / reverse-charge) and the general setup's sales and purchase
  accounts are listed with owner finance (use names not asserted).
- `account.in-use` args: `account`, `use`, `owner`. Fields: `directPosting` (account.update), `receivablesAccount`,
  `payablesAccount`, `salesAccount`, `purchaseAccount`, `payableAccount`, `deductibleAccount`,
  `reverseChargePayableAccount` (customer/vendor group create and update, general setup, tax category create/update).
- `account.update` refuses direct posting on only for uses that require no direct posting (`inventory`; later `grni`,
  `shipped-not-invoiced`); a `write-off-losses` use does not block it.
- Finance's own accounts in several of its own setups stay allowed.

## Payments

- Fills `account.uses` from the payment setup, owner `PaymentsModule.ModuleName` ("payments"), uses
  `write-off-gains`, `write-off-losses`, `realised-exchange-gains`, `realised-exchange-losses`.

## Localization.EE

- `EstonianSetup.Version` increases; `EstonianSetup.Pack.Steps` contains keys
  `account-update:1500:no-direct-posting` (sends `UpdateAccount { No = "1500", DirectPosting = false }`) before
  `inventory-setup:GOODS` (sends `SetInventoryPostingSetup("GOODS", "1500", "4000")`), guarded as the spec says.
- A new company with the pack gets 1500 *Varud* with no direct posting, GOODS → 1500 / 4000, and series `ST` with
  prefix `ST-` and no padding (ST-1, ST-2, …). Where the series is defined is the implementer's choice.

## Contracts: explain on the wire (INV94, `tests/NewDay.Contracts.Tests/InventoryExplainWireTests.cs`)

JSON names as `ContractJson` writes them; the C# names are the implementer's choice where not given.

```csharp
// ExplainedLineOutcome gains the line's stock reference; null (or absent) on a line without one:
public sealed record ExplainedLineOutcome(..., string? AccountName = null, StockRef? Stock = null);   // wire: "stock": { "item", "location" }

// POST /explain accepts the kernel's BalanceTarget with Stock (already works); the response's target echoes it:
//   { "target": { "kind": "balance", "account": "1500", "stock": { "item": "WIDGET", "location": "SHOP" } } }

// ExplanationResponse gains the account's by-stock summary for a balance target:
public sealed record ExplanationResponse(..., StockBalancesOutcome? StockBalances = null);           // wire: "stockBalances"
public sealed record StockBalancesOutcome(string Account, IReadOnlyList<StockBalanceOutcome> ByStock, decimal Unreferenced);
public sealed record StockBalanceOutcome(StockRef Stock, decimal Amount);                            // wire: { "stock": { "item", "location" }, "amount" }
```

- `stockBalances` is present on a balance target without a stock filter whose account has stock-referenced lines (the
  tests read it for 1500 only); it equals `IExplainService.StockBalancesAsync` for the account, so
  `unreferenced + Σ byStock.amount = amount`.
- Inventory lines keep their `InventoryLineFacts` facts on the wire.

## Server

- `NewDay.Server.Distribution.Modules()` includes `InventoryModule`.

## Inventory (`NewDay.Modules.Inventory`)

### Module, enums

```csharp
public sealed class InventoryModule : IModule { public const string ModuleName = "inventory"; }

public enum ItemTracking { None, Lot, Serial, LotAndSerial }        // wire: none, lot, serial, lot-and-serial
public enum CostingMethod { Average, Fifo, Standard, Specific }     // wire: average, fifo, standard, specific
public enum StockDocumentKind { Receipt, Issue, Transfer, BinMove, Count }
public enum StockMovementKind { Receipt, Issue, TransferOut, TransferIn, BinMoveOut, BinMoveIn, CountSurplus, CountShortage, Reversal }
public enum StockValuation { Stated, Outbound, Fixed, Follows, None }
```

The `kind` filter of `stock.document-list` takes the kebab-case value (`receipt`). The explain fact
`InventoryLineFacts.Kind` has the kebab-case movement kind (`receipt`). Error arg `method` is the kebab-case method
(`standard`, `specific`, `fifo`).

### Commands (positional, in this order)

```csharp
[ContractName("item.create")]     CreateItem(Guid CommandId, string No, string Description, string Unit, string ProductGroup, ItemTracking Tracking = ItemTracking.None, CostingMethod CostingMethod = CostingMethod.Average, bool Blocked = false)
[ContractName("item.update")]     UpdateItem(Guid CommandId, string No, string? Description = null, string? Unit = null, string? ProductGroup = null, ItemTracking? Tracking = null, CostingMethod? CostingMethod = null, bool? Blocked = null)
[ContractName("location.create")] CreateLocation(Guid CommandId, string Code, string Name, bool BinsRequired = false, IReadOnlyList<string>? Bins = null)
[ContractName("location.update")] UpdateLocation(Guid CommandId, string Code, string? Name = null, IReadOnlyList<string>? AddBins = null, IReadOnlyList<string>? BlockBins = null, IReadOnlyList<string>? UnblockBins = null, bool? Blocked = null)
[ContractName("inventory.set-posting-setup")] SetInventoryPostingSetup(Guid CommandId, string ProductGroup, string InventoryAccount, string AdjustmentAccount)
[ContractName("stock.post-receipt")] PostStockReceipt(Guid CommandId, DateOnly PostingDate, string LocationCode, IReadOnlyList<StockReceiptLine> Lines, bool Opening = false)
StockReceiptLine(string ItemNo, decimal Quantity, decimal? UnitCost, string? Bin = null, string? Lot = null, DateOnly? LotExpiry = null, IReadOnlyList<string>? Serials = null, string? OffsetAccount = null, IReadOnlyList<DimensionValueRef>? Dimensions = null)
[ContractName("stock.post-issue")] PostStockIssue(Guid CommandId, DateOnly PostingDate, string LocationCode, IReadOnlyList<StockIssueLine> Lines)
StockIssueLine(string ItemNo, decimal Quantity, string? Bin = null, string? Lot = null, IReadOnlyList<string>? Serials = null, string? OffsetAccount = null, IReadOnlyList<DimensionValueRef>? Dimensions = null)
[ContractName("stock.reverse"), RequiresReason] ReverseStockDocument(Guid CommandId, string DocumentNo, DateOnly PostingDate)
```

`UnitCost` has no default, so the schema requires it (INV101) while a null still reaches the handler as
`stock.unit-cost-required`. Labels: en and et on every command and field (spec *Labels* table is asserted for the
names it lists). References: see INV102 in `tests/NewDay.Contracts.Tests/InventoryContractTests.cs`
(`item`, `location`, `bin` with lookup filter `locationCode`, `lot` with filter `itemNo`, `posting-account`,
`product-posting-group`, `stock-document`).

### Events (contract names; properties the tests read)

```csharp
[ContractName("stock.receipt-posted")]    StockReceiptPosted { string No; DateOnly PostingDate; string LocationCode; bool Opening; IReadOnlyList<StockReceiptPostedLine> Lines }
StockReceiptPostedLine { string ItemNo; decimal Quantity; decimal UnitCost; decimal Value; string? Bin; string? Lot; string OffsetAccount }
[ContractName("stock.issue-posted")]      StockIssuePosted { string No; DateOnly PostingDate; string LocationCode; IReadOnlyList<StockIssuePostedLine> Lines }
StockIssuePostedLine { string ItemNo; decimal Quantity; decimal Value; string? Bin; string? Lot; string OffsetAccount }
[ContractName("stock.document-reversed")] StockDocumentReversed { string No; DateOnly PostingDate }   // in the document's stream
[ContractName("stock.movement-posted")]   StockMovementPosted { string ItemNo; string LocationCode; string DocumentNo; StockMovementKind Kind; DateOnly PostingDate; long Version; bool FirstOfStream; bool FirstOfItem; ... }
```

`OffsetAccount` on posted lines is the resolved account (the setup's adjustment account when the line named none).
The movement event's schema has the properties `itemNo`, `locationCode`, `version`, `firstOfStream`, `firstOfItem`.

### Streams and rows (`InventoryStreams`, keys exactly as the spec)

```csharp
public static class InventoryStreams
{
    StreamId Item(CompanyId, string no);                       // record, key "{company:D}:{no}"
    StreamId Location(CompanyId, string code);                 // record
    StreamId PostingSetup(CompanyId, string productGroup);     // record or stream with versions
    StreamId AccountUses(CompanyId);                           // row "inventory-account-uses/{company}"
    StreamId Stock(CompanyId, string item, string location);   // key "{company:D}:{item}:{location}"
    StreamId Serial(CompanyId, string item, string serial);
    StreamId Lot(CompanyId, string item, string lot);
    StreamId Document(CompanyId, string no);                   // key "{company:D}:{no}"
    StreamId Movement(CompanyId, string item, string location, long version); // key "{company:D}:{item}:{location}:{version}"
    StreamId Directory(CompanyId);
    StreamId ItemMoved(CompanyId, string item);
}
```

Categories are the implementer's (module-prefixed like the other modules, e.g. `inventory.stock`).

State and row types (readable with `kernel.State<T>(stream)`; properties the tests read):

```csharp
ItemState { string No; string Description; string Unit; string ProductGroup; ItemTracking Tracking; CostingMethod CostingMethod; bool Blocked }
LocationState { string Code; string Name; bool BinsRequired; IReadOnlyList<BinState> Bins; bool Blocked }   // bins in creation order
BinState { string Code; bool Blocked }
InventoryPostingSetupState { string ProductGroup; string InventoryAccount; string AdjustmentAccount }
InventoryAccountUsesRow                      // any shape; non-null once an inventory account was named
StockState { IReadOnlyList<StockBucket> Buckets; decimal Quantity; decimal Value; ... }   // no serials in it
StockBucket { string? Bin; string? Lot; decimal Quantity }
StockSerialState { bool InStock; string? LocationCode; string? Bin; ... }
StockLotState { DateOnly? Expiry; ... }
StockMovementRow { DateOnly PostingDate; string DocumentNo; StockMovementKind Kind; IReadOnlyList<StockMovementLine> Lines }
StockMovementLine { string? Bin; string? Lot; decimal Quantity; decimal Value; StockValuation Valuation; string? OffsetAccount; StockLineRef? Paired; ... } // signed
public sealed record StockLineRef(string ItemNo, string LocationCode, long Version, int Line);  // line from 1
ItemMovedRow                                 // any shape; non-null once the item moved
StockDirectoryRow { IReadOnlyList<StockDirectoryEntry> Entries }
StockDirectoryEntry { string ItemNo; string LocationCode }
```

A reversal line's `Paired` names the reversed line (`fixed` for an inbound original, `follows` for an outbound one).

### Read names (`InventoryReadNames`) and rows

| Constant | Value | Kind | Row / view | Filters |
| --- | --- | --- | --- | --- |
| `Item` | `item` | lookup (+ record) | — | |
| `ItemList` | `item-list` | query | `ItemListRow { string No; ... }` | |
| `Location` | `location` | lookup (+ record) | — | |
| `LocationList` | `location-list` | query | `LocationListRow { string Code; ... }` | |
| `Bin` | `bin` | lookup | option id = bin code, not blocked | `locationCode` |
| `Lot` | `lot` | lookup | option id = lot, on hand only | `itemNo` |
| `StockDocument` | `stock-document` | record + lookup | `StockDocumentView { string No; StockDocumentKind Kind; DateOnly PostingDate; string? LocationCode; IReadOnlyList<StockDocumentViewLine> Lines; DateOnly? ReversedOn }`, `StockDocumentViewLine { string ItemNo; decimal Quantity; decimal Value }` | |
| `StockDocumentList` | `stock.document-list` | query, newest first | `StockDocumentListRow { string No; bool Reversed; ... }` | `kind`, `locationCode`, `itemNo` |
| `OnHand` | `stock.on-hand` | query | `StockOnHandRow { string ItemNo; string Description; string Unit; string LocationCode; string? Bin; string? Lot; DateOnly? LotExpiry; string? Serial; decimal Quantity }` | `itemNo`, `locationCode`, `bin`, `lot`, `serial` |
| `Position` | `stock.position` | query | `StockPositionRow { string ItemNo; string LocationCode; decimal Quantity; decimal Value; decimal? UnitCost }` | `itemNo`, `locationCode` |
| `Ledger` | `stock.ledger` | query | `StockLedgerRow { DateOnly PostingDate; string DocumentNo; StockMovementKind Kind; string ItemNo; string LocationCode; string? Bin; string? Lot; string? Serial; decimal Quantity; decimal Value; long Version; ... }` | `itemNo`, `locationCode`, `documentNo`, `from`, `to` (yyyy-MM-dd) |
| `PostingSetup` | `inventory-posting-setup` | record, id = product group | `InventoryPostingSetupView { decimal UnreferencedBalance; IReadOnlyList<TypedError> Warnings; ... }` | |
| `SetupWarnings` | `inventory.setup-warnings` | query (the setup page's warnings) | `InventorySetupWarningRow { string Code; IReadOnlyDictionary<string, string> Args }` | |

Every list page reads O(page) states (`PagedReadProbe.Bound`).

### Explain facts (`InventoryLineFacts`)

`Item = "stock.item"`, `Location = "stock.location"`, `Document = "stock.document"`, `Kind = "stock.kind"` (suggested
values; tests use the constants), each with a non-blank label, on every inventory line.

### Error codes (`InventoryErrors`, public constants; tests use the literal codes)

item.no-invalid, item.no-taken, item.description-required, item.unit-invalid, item.costing-method-not-available (arg
`method`), item.tracking-not-available, item.locked-after-movements, item.blocked, item.not-found (suggests
`item.create`), location.code-invalid, location.code-taken, location.name-required, location.bins-not-used,
location.bin-duplicate, location.not-found (suggests `location.create`), location.blocked, bin.code-invalid,
bin.not-found (args `location`, `bin`), bin.blocked, inventory.account-allows-direct-posting (suggests
`account.update`), inventory.adjustment-is-inventory, inventory.account-locked, inventory.setup-missing (arg
`productGroup`, suggests `inventory.set-posting-setup`), inventory.unreferenced-balance (warning, arg `balance`),
inventory.setup-not-applied (args `productGroup`, `account`), stock.no-lines, stock.too-many-lines,
stock.quantity-invalid, stock.unit-cost-invalid, stock.unit-cost-required, stock.bin-required, stock.bin-not-used,
stock.offset-is-inventory, stock.opening-offset, stock.lot-required, stock.lot-not-used, stock.lot-expiry-conflict
(arg `expiry`), stock.serial-in-stock (args `serial`, `location`, `bin`), stock.serial-not-in-stock (args `serial`, and
`location`, `bin` when it is elsewhere), stock.serial-count-mismatch (args `quantity`, `serials`), stock.serial-duplicate,
stock.serials-not-used, stock.insufficient (args `item`, `location`, `bin`, `lot`, `serial`, `available`, `requested`;
field `lines[i].quantity`, or `documentNo` on a reversal), stock.backdated (args `item`, `location`, `lastDate`),
stock.already-reversed, stock.document-not-found, stock.reverse-before-document.

Decimal args are invariant text the tests parse as numbers; dates are `yyyy-MM-dd`.

## Test projects touched outside Inventory

- `tests/NewDay.Architecture.Tests/NewDay.Architecture.Tests.csproj` references the Inventory project. The existing
  `CountryNeutralityTests.The_core_project_list_covers_the_kernel_host_and_modules` will fail until
  `NewDay.Modules.Inventory` is added to its `CoreAssemblies` list: that edit of an existing test file is expected and
  needs the approved-tests label.

# Part A2: transfers, bin moves, counts (tests under `A2/`)

Written by the test author from `docs/specs/inventory.md` (A2 rows) before any implementation. Every A2-only reference
is in `tests/NewDay.Modules.Inventory.Tests/A2/`; `tests/NewDay.Contracts.Tests/InventoryA2ContractTests.cs` uses
contract names only. Positional order matters where the tests construct the record (commands, lines, the membership
request and result); for events, views and rows the tests read properties by name.

## Kernel (`NewDay.Kernel`, Kernel.Abstractions)

```csharp
public sealed record CompanyMemberRequest(CompanyId Company, string PersonId);
public enum MembershipStatus { Active, Revoked }
public sealed record CompanyMembership(string PersonId, MembershipStatus Status);
public static class KernelSlots
{
    // chained, name "company.member", initial null (not a member)
    public static readonly ProviderSlot<CompanyMemberRequest, CompanyMembership?> CompanyMember;
}
```

The tests register their own chained provider over a fixed list (`A2/InventoryA2TestData.cs`, `TestCompanyMembers`):
ANNA, JAAN and `test-user` active, FORMER revoked; anyone else falls through to `previous`. Person ids are actor ids
(`Actor.Id`); `approvedBy` is the actor's id when it is a person, else `OnBehalfOf.Id`.

## Commands (positional, in this order)

```csharp
[ContractName("stock.post-transfer")] PostStockTransfer(Guid CommandId, DateOnly PostingDate, string FromLocationCode, string ToLocationCode, IReadOnlyList<StockTransferLine> Lines)
StockTransferLine(string ItemNo, decimal Quantity, string? FromBin = null, string? ToBin = null, string? Lot = null, IReadOnlyList<string>? Serials = null)
[ContractName("stock.move-bins")] MoveStockBins(Guid CommandId, DateOnly PostingDate, string LocationCode, IReadOnlyList<StockBinMoveLine> Lines)
StockBinMoveLine(string ItemNo, decimal Quantity, string FromBin, string ToBin, string? Lot = null, IReadOnlyList<string>? Serials = null)   // FromBin/ToBin may be nullable instead
[ContractName("stock.post-count")] PostStockCount(Guid CommandId, DateOnly PostingDate, string LocationCode, DateOnly CountDate, IReadOnlyList<string> CountedBy, string Reason, IReadOnlyList<StockCountLine> Lines)
StockCountLine(string ItemNo, decimal CountedQuantity, string? Bin = null, string? Lot = null, string? Serial = null, decimal? ExpectedQuantity = null, decimal? UnitCost = null, IReadOnlyList<DimensionValueRef>? Dimensions = null)
```

None is `[RequiresReason]`; `PostStockCount.Reason` is a document field. Schemas (INV101): transfer properties
`commandId, fromLocationCode, lines, postingDate, toLocationCode` (all required), lines `fromBin, itemNo, lot, quantity,
serials, toBin`; move-bins `commandId, lines, locationCode, postingDate`, same line fields; count as INV101 with line
fields `bin, countedQuantity, dimensions, expectedQuantity, itemNo, lot, serial, unitCost`, required `countedQuantity,
itemNo`. Labels per the spec's Labels table; `countedBy` references the `person` picker (a lookup named `person`).

## Events (contract names; properties the tests read)

```csharp
[ContractName("stock.transfer-posted")] StockTransferPosted { string No; DateOnly PostingDate; string FromLocationCode; string ToLocationCode; IReadOnlyList<…> Lines }
    line { string ItemNo; decimal Quantity; decimal Value; string? FromBin; string? ToBin }
[ContractName("stock.bins-moved")] StockBinsMoved { string No; DateOnly PostingDate; string LocationCode; IReadOnlyList<…> Lines }
    line { string ItemNo; decimal Quantity; string FromBin; string ToBin }
[ContractName("stock.count-posted")] StockCountPosted { string No; DateOnly PostingDate; DateOnly CountDate; string LocationCode; IReadOnlyList<string> CountedBy; string ApprovedBy; string Reason; IReadOnlyList<…> Lines }
    line { string? Bin; decimal BookQuantity; decimal CountedQuantity; decimal Difference; decimal Value }   // Difference and Value signed
```

All three are emitted in `stock-document/{company}:{no}`. Movement kinds (event and row `Kind`): a transfer's movements
are `TransferOut` and `TransferIn`; a bin move is one movement of the new kind `StockMovementKind.BinMove` (wire
`bin-move`) and a count one movement of the new kind `StockMovementKind.Count` (wire `count`), decided on #194. The
stock ledger rows stay per line `BinMoveOut`/`BinMoveIn` and `CountShortage`/`CountSurplus`. Bin-move lines have value 0 and
valuation `None`. A reversal's movements are `Reversal`.

`StockLineRef` pairing (asserted): transfer-out line → `(item, to, inVersion, line)`; transfer-in line → `(item, from,
outVersion, line)`; transfer reversal: destination line → its transfer-in line (`Fixed`), source line → the destination's
reversal line (`Follows`); count reversal lines → the count's lines.

## Views

`StockDocumentView` gains `string? ToLocationCode` (a transfer's destination; `LocationCode` is its source),
`DateOnly? CountDate`, `IReadOnlyList<string>? CountedBy`, `string? ApprovedBy`, `string? Reason` and
`IReadOnlyList<TypedError>? Warnings` (holds `count.approver-is-counter`, field `countedBy[i]`). `stock.document-list`
`kind` filter takes `transfer`, `bin-move`, `count`.

## Error codes (tests use the literals)

stock.same-location (`toLocationCode`), stock.same-bin (`lines[i].toBin`), count.book-changed
(`lines[i].expectedQuantity`, args `book`, `expected`), count.unit-cost-required (`lines[i].unitCost`),
count.serial-quantity (`lines[i].countedQuantity`), count.duplicate-line (`lines[i]`), count.counted-by-required
(`countedBy`), count.person-not-member (`countedBy[i]`, arg `person`), count.reason-required (`reason`),
count.date-after-posting (`countDate`; the only count-date rule: a `countDate` in a closed period posts when the posting
date is open, #194), count.needs-person, count.approver-is-counter (warning, `countedBy[i]`).
Transfer fields: `fromLocationCode`/`toLocationCode` for location errors, `lines[i].fromBin`/`lines[i].toBin` for bin
errors; a bin move at a location without bins is `stock.bin-not-used` on `locationCode`.

## Review of PR #472 (#194): what the added tests assume

- **M1.** A serial on two lines of one count, whatever the bin: `stock.serial-duplicate` on `lines[i].serial` (the
  second line). In the same bin, `count.duplicate-line` on `lines[i]` is accepted as well.
- **m1.** `countedBy` ids are stored canonical: a GUID sent in upper case is stored in lower-case `D` form (event,
  document view), the member slot is asked with the canonical id, and `count.approver-is-counter` compares canonical ids.
  A repeated counter (also two spellings of one GUID) is `count.counter-duplicate` on `countedBy[i]`.
- **M2 (web).** An adapted field from metadata `kind: "array"` with `reference` is
  `{ type: 'reference', reference: { entity }, multiple: true }` (`FieldMeta.multiple?: boolean`); a single reference
  has no `multiple` (or false). `serializeCommand` sends a multi-reference as an array of ids, taking `id` from picked
  lookup options. Tests: `web/src/api/adapt.multiReference.test.ts`, `web/src/api/realContracts.inventory.test.ts`.
- **M3 (host).** `tests/NewDay.Host.Tests/Identity/CompanyMemberProviderTests.cs` tests the `company.member` slot and
  the `person` lookup through an in-memory kernel with `IdentityModule`, and the count's audit read set.

# Part B: costing (average and FIFO, cost layers, the worker, `cost.adjust`, cost pending), #141 (tests under `B/`)

Spec: `docs/specs/costing.md` (every COST row, "Movements from orders", "Invariants"), `docs/specs/orders.md` C1–C2,
OR170, OR171, OR188. Everything below is what the part B tests compile against; nothing outside `B/`,
`tests/NewDay.Modules.Orders.Tests/B/`, `tests/NewDay.Contracts.Tests/CostingContractTests.cs` and
`tests/NewDay.Host.Tests/CostingHostTests.cs` refers to it. Namespace `NewDay.Modules.Inventory` unless said otherwise.

## Command

```csharp
[ContractName("cost.adjust")] [Label("en", "Adjust cost")] [Label("et", "Korrigeeri kulu")]
public sealed record AdjustCost(Guid CommandId, string ItemNo, string LocationCode, long? FromVersion = null, long? ToVersion = null) : Command(CommandId);
```

Scope `cost.adjust` (`ScopeCatalog.Default.ScopeFor("cost.adjust") == "cost.adjust"`). MCP tool `cost_adjust`; tool
schema properties exactly `commandId, fromVersion, itemNo, locationCode, toVersion` (plus `provenance`), required
`commandId, itemNo, locationCode`. `item.create` / `item.update` accept `CostingMethod.Fifo` (schema enum has `fifo`);
`item.update` of the method after a movement stays `item.locked-after-movements` (`costingMethod`).

## Event and its parts

```csharp
[ContractName("cost.applied")] // labels en "Cost applied", et "Kulu arvestatud"
public sealed record CostApplied(
    string ItemNo, string LocationCode, long FromVersion, long ToVersion,
    DateOnly MovementDate,          // the batch's posting date
    DateOnly? EntryDate,            // the CA entry's date; null without an entry
    string? DocumentNo,             // "CA-n"; null without an entry
    IReadOnlyList<CostAppliedLine> Lines,       // one per movement line of the batch, bin-move lines included
    IReadOnlyList<CostLayer> LayersOpened,      // as opened: QuantityLeft == QuantityIn, ValueLeft == ValueIn
    IReadOnlyList<StockStreamRef> Dependants) : Event;   // the paired streams to wake (transfer-out, transfer reversal)

public sealed record CostAppliedLine(
    long Version, int Line,
    StockValuation Kind,            // the movement line's valuation: Stated, Outbound, Fixed, Follows, None, Revalue
    decimal Quantity,               // signed, as on the movement row
    decimal Provisional,            // magnitude of the movement line's value (revalue: the posted share, signed)
    decimal Actual,                 // magnitude of the actual cost (revalue: the actual share)
    decimal Adjustment,             // change to the value on hand: outbound/fixed provisional − actual, follows actual − provisional, stated 0
    IReadOnlyList<CostTake> Takes); // outbound and fixed lines: the layers taken, in take order

public sealed record CostTake(long LayerVersion, int LayerLine, decimal Quantity, decimal Value);
public sealed record CostLayer(long Version, int Line, DateOnly Date, string DocumentNo, decimal QuantityIn, decimal ValueIn, decimal QuantityLeft, decimal ValueLeft);
public sealed record StockStreamRef(string ItemNo, string LocationCode);
```

## Streams and states

- `InventoryStreams.CostCategory = "inventory.cost"`, `InventoryStreams.Cost(CompanyId, string item, string location)`;
  state `CostState(string ItemNo, string LocationCode, long Position, DateOnly? PositionDate, decimal PoolQuantity,
  decimal PoolValue, IReadOnlyList<CostLayer> Layers /* open layers only, oldest first; FIFO */, decimal AdjustmentTotal)`.
  Average items keep `Layers` empty and use the pool; FIFO items keep the pool at 0.
- `InventoryStreams.CostMovementCategory = "inventory.cost-movement"`,
  `InventoryStreams.CostMovement(CompanyId, item, location, long version, int line)`; row `CostMovementRow(string ItemNo,
  string LocationCode, long Version, int Line, StockValuation Kind, decimal Quantity, decimal Provisional, decimal Actual,
  decimal Adjustment, IReadOnlyList<CostTake> Takes, long BatchFromVersion, long BatchToVersion, string? DocumentNo)`,
  written by a synchronous projection of `cost.applied`, one per costed line (bin-move lines too).
- Cost pending is derived: the movement row at position + 1 exists. Nothing writes a pending flag.

## The worker

```csharp
public sealed class CostingWorker
{
    public CostingWorker(IKernel kernel, ICommittedReads reads, TenantId tenant);
    public static Actor Actor { get; }   // new Actor("inventory.costing", ActorKind.System)
    public static Guid BatchCommandId(TenantId tenant, CompanyId company, string itemNo, string locationCode, long fromVersion, long toVersion);
    // Handles one committed event (stock.movement-posted, cost.applied incl. dependants, period.opened/soft-closed/reopened);
    // returns every cost.adjust it sent for it, in order. Never sends from > to; skips events at or below the position.
    public Task<IReadOnlyList<CostBatchAttempt>> HandleAsync(RecordedEvent recorded, CancellationToken cancellationToken = default);
}
public enum CostBatchOutcome { Committed, Duplicate, Stale, UpToDate, SourcePending, PeriodNotOpen, Refused }
public sealed record CostBatchAttempt(CompanyId Company, string ItemNo, string LocationCode, long FromVersion, long ToVersion,
    Guid CommandId, CostBatchOutcome Outcome, TypedError? Error = null);   // FromVersion/ToVersion as sent; Error on refusals
```

The worker sends `toVersion` = the newest movement row in committed state when it forms the batch, under
`BatchCommandId(..., from, to-as-sent)`, as `CostingWorker.Actor`, in the event's company. Hosting: the inventory module
(as an `IHostedModule`, or `NewDay.Server`'s inventory wiring) registers `CostingService` when the PostgreSQL kernel runs:
an `EventSubscriber` and `SubscriberLease` named `inventory.costing` (lease key as `SubscriberLease` computes it from
`newday.subscriber:inventory.costing`), polling interval configuration `Costing:PollInterval` (default 100 ms).

## Reads, explain, close

- `InventoryReadNames.CostLayers = "cost.layers"` (filters `itemNo`, `locationCode`, both required; label en "Cost
  layers", et "Kulukihid"), rows `CostLayerRow(string Id, string ItemNo, string LocationCode, string? DocumentNo,
  DateOnly? Date, decimal QuantityIn, decimal ValueIn, decimal QuantityLeft, decimal ValueLeft, decimal? UnitCost)`,
  oldest first, paged; average: one pool row (`QuantityLeft`/`ValueLeft` = pool, `UnitCost` = value / quantity, 6 dp).
- `InventoryReadNames.CostPending = "cost.pending"`, rows `CostPendingRow(string Id, string ItemNo, string LocationCode,
  long Version, DateOnly Date)`: the first pending version and its date.
- `StockPositionRow` gains `bool CostPending` (column `costPending`, en "Cost pending", et "Kulu arvestamata"); its
  `Value` is provisional + adjustment total, `UnitCost` from it.
- `StockLedgerRow` gains `decimal? Cost` (signed actual, null while pending) and `CostStatus CostStatus`
  (`enum CostStatus { Pending, Costed }`, wire `pending` / `costed`).
- `CostLineFacts.Batch = "cost.batch"` (value names item, location and the version range) and
  `CostLineFacts.Movement = "cost.movement"` (value names the document no., provisional, actual and each take's value,
  amounts formatted `0.00`), on every line of a CA entry; the explained command is the `cost.adjust` with its actor.
- Close blocker `cost.pending` through `PeriodSlots.CloseBlockers`: field `start`, rule `cost-adjusted`, suggestion
  `cost.adjust`, args `item`, `location`, `date` (ISO), `version`; in subject order `{item}:{location}`. It reads the
  directory, `inventory.cost` and the movement row p + 1 only.

## Numbers, errors

- Series `CA` (`InventoryNumberSeries.CostAdjustment = "CA"`), in the EE pack, prefix `CA-`, no padding: `CA-1`.
- `cost.stale-batch` (`fromVersion`, arg `position`), `cost.up-to-date` (`itemNo`), `cost.source-pending` (`itemNo`, args
  `item`, `location`, `version`; suggestion `cost.adjust`), `cost.version-invalid` (`toVersion`, arg `version` = the first
  missing row when the range runs past the newest row), `cost.pending` (as above), `period.not-open` (`itemNo`, arg
  `date`, suggestion `period.open`) when no date on or after the movement date accepts `cost.adjust`; `item.not-found`
  (`itemNo`), `location.not-found` (`locationCode`). Each with en and et messages (the spec's labels) and next steps.

## Test projects touched outside Inventory

- `tests/NewDay.Modules.Orders.Tests/B/OrdersCostingTests.cs` (links `B/CostingHarness.cs` and `B/CostingChecks.cs`).
- `tests/NewDay.Contracts.Tests/CostingContractTests.cs` (COST70; contract names only).
- `tests/NewDay.Host.Tests/CostingHostTests.cs` (COST75).
