using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Purchasing;

namespace NewDay.Modules.Orders;

/// <summary>The status of a purchase order (docs/specs/orders.md, "Purchase orders").</summary>
public enum PurchaseOrderStatus
{
    /// <summary>Created, not yet issued to the vendor.</summary>
    Draft,

    /// <summary>Issued: receipts are allowed.</summary>
    Issued,

    /// <summary>Cancelled before anything was received; final.</summary>
    Cancelled,

    /// <summary>Closed: what is outstanding is no longer expected; reopening issues it again.</summary>
    Closed,
}

/// <summary>How much of a line or document is received, or invoiced.</summary>
public enum FulfilmentStatus
{
    /// <summary>Nothing.</summary>
    None,

    /// <summary>Some, not all.</summary>
    Partial,

    /// <summary>All of it.</summary>
    Full,
}

/// <summary>The number series of the orders module.</summary>
public static class OrderNumberSeries
{
    /// <summary>Purchase orders: PO-1, PO-2, … (not gapless).</summary>
    public const string PurchaseOrder = "PO";

    /// <summary>Purchase receipts (goods receipts): GR-1, GR-2, … Not PR, which is the received-payments series.</summary>
    public const string PurchaseReceipt = "GR";

    /// <summary>Sales orders: SO-1, SO-2, … (not gapless), drawn at creation.</summary>
    public const string SalesOrder = "SO";

    /// <summary>Sales shipments: SH-1, SH-2, …</summary>
    public const string Shipment = "SH";

    /// <summary>Return shipments to vendors: PRT-1, PRT-2, … (O3).</summary>
    public const string PurchaseReturn = "PRT";

    /// <summary>Return receipts from customers: SRT-1, SRT-2, … (O3).</summary>
    public const string SalesReturn = "SRT";

    /// <summary>The document kind of a purchase order in <c>numbering.series</c> (docs/specs/reservation-due-date-numbering-rules.md Model §3).</summary>
    public const string PurchaseOrderKind = "purchase.order";

    /// <summary>The document kind of a purchase receipt in <c>numbering.series</c>.</summary>
    public const string PurchaseReceiptKind = "purchase.receipt";

    /// <summary>The document kind of a sales order in <c>numbering.series</c>.</summary>
    public const string SalesOrderKind = "sales.order";

    /// <summary>The document kind of a sales shipment in <c>numbering.series</c>.</summary>
    public const string ShipmentKind = "sales.shipment";

    /// <summary>The document kind of a return shipment to a vendor in <c>numbering.series</c>.</summary>
    public const string PurchaseReturnKind = "purchase.return-shipment";

    /// <summary>The document kind of a return receipt from a customer in <c>numbering.series</c>.</summary>
    public const string SalesReturnKind = "sales.return-receipt";
}

/// <summary>
/// Sets the order posting setup of a product posting group (<c>order.set-posting-setup</c>, docs/specs/orders.md "Order
/// posting setup"): goods received not invoiced (GRNI) and shipped not invoiced (SNI), which allow no direct posting,
/// have no other use and never change once set, and the COGS and price-difference accounts, which may change.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ProductGroup">The product posting group.</param>
/// <param name="GrniAccount">Goods received not invoiced: credited by receipts, debited by matched invoices.</param>
/// <param name="ShippedNotInvoicedAccount">Shipped not invoiced (sales orders, O2).</param>
/// <param name="CogsAccount">The cost of goods sold (sales orders, O2).</param>
/// <param name="PriceDifferenceAccount">Where the difference between a matched invoice and the receipt's value goes.</param>
[ContractName("order.set-posting-setup")]
[Label("en", "Set order posting setup")]
[Label("et", "Määra tellimuste konteerimine")]
public sealed record SetOrderPostingSetup(
    Guid CommandId,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp"), Reference(FinanceReadNames.ProductGroup)] string ProductGroup,
    [Label("en", "Goods received not invoiced"), Label("et", "Saabunud arveteta kaubad"), Reference(FinanceReadNames.PostingAccount)] string GrniAccount,
    [Label("en", "Shipped not invoiced"), Label("et", "Lähetatud arveteta kaubad"), Reference(FinanceReadNames.PostingAccount)] string ShippedNotInvoicedAccount,
    [Label("en", "Cost of goods sold"), Label("et", "Müüdud kaupade kulu"), Reference(FinanceReadNames.PostingAccount)] string CogsAccount,
    [Label("en", "Price difference"), Label("et", "Hinnavahe"), Reference(FinanceReadNames.PostingAccount)] string PriceDifferenceAccount) : Command(CommandId);

/// <summary>One line of a purchase order as a command gives it.</summary>
/// <param name="ItemNo">The item of an <c>item</c> line (required there): exists, not blocked, its product group set up in inventory. A <c>subcontract</c> line names none.</param>
/// <param name="Quantity">Above 0, at most 6 decimals; whole for serial items.</param>
/// <param name="UnitPrice">Net of VAT in the order currency, at least 0, at most 6 decimals; left out, the location's unit cost (a defaulter fills it).</param>
/// <param name="LocationCode">The location; left out, the order's.</param>
/// <param name="Description">The text; left out, the item's description. At most 100 characters.</param>
/// <param name="ExpectedDate">When the goods are expected; left out, the order's.</param>
/// <param name="Dimensions">Dimension values of the line (the GRNI line of its receipts).</param>
/// <param name="LineNo">On a change, the existing line this one replaces; null for a new line.</param>
/// <param name="Kind">
/// <c>item</c> (the default) or <c>subcontract</c>: work on an operation of a production order (docs/specs/manufacturing.md
/// M4), with <paramref name="ProductionOrderNo"/> and <paramref name="OperationNo"/>, quantity in units of the order's
/// output, and no item or location.
/// </param>
/// <param name="ProductionOrderNo">The production order of a subcontract line: exists and is released.</param>
/// <param name="OperationNo">The operation of a subcontract line: at a subcontract work center of the order's vendor.</param>
/// <param name="PriceRule">Set by the system: the price rule that priced the line; a value sent is overwritten (price-rules decision 9).</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record PurchaseOrderLineInput(
    [Label("en", "Item no."), Label("et", "Kauba nr"), Reference(InventoryReadNames.Item), OptionalInContract] string? ItemNo,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Unit price"), Label("et", "Ühiku hind"), Scale(6), Hint("en", PurchasePriceHint.En), Hint("et", PurchasePriceHint.Et)] decimal? UnitPrice = null,
    [Label("en", "Location"), Label("et", "Ladu"), Reference(InventoryReadNames.Location)] string? LocationCode = null,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string? Description = null,
    [Label("en", "Expected date"), Label("et", "Oodatav kuupäev")] DateOnly? ExpectedDate = null,
    [Label("en", "Dimensions"), Label("et", "Dimensioonid")] IReadOnlyList<DimensionValueRef>? Dimensions = null,
    [Label("en", "Line no."), Label("et", "Rea nr")] int? LineNo = null,
    [Label("en", "Kind"), Label("et", "Liik"), Option("item", "en", "Item"), Option("item", "et", "Kaup"), Option("subcontract", "en", "Subcontract"), Option("subcontract", "et", "Allhange")] PurchaseOrderLineKind Kind = PurchaseOrderLineKind.Item,
    [Label("en", "Production order"), Label("et", "Tootmistellimus"), Reference(OrderReadNames.ProductionOrder)] string? ProductionOrderNo = null,
    [Label("en", "Operation no."), Label("et", "Operatsiooni nr")] int? OperationNo = null,
    [Label("en", "Price rule"), Label("et", "Hinnareegel"), Hidden] string? PriceRule = null);

/// <summary>The hint of a purchase order line's unit price (docs/specs/price-rules.md, <i>Labels</i>).</summary>
internal static class PurchasePriceHint
{
    public const string En = "Left empty, the company's price rule sets it; by default the unit cost on hand at the location.";
    public const string Et = "Tühjaks jättes määrab selle ettevõtte hinnareegel; vaikimisi lao keskmine ühikukulu.";
}

/// <summary>
/// Creates a purchase order (<c>purchase.create-order</c>): draws a number from series <see cref="OrderNumberSeries.PurchaseOrder"/>
/// and writes version 1, status draft. Posts nothing.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="VendorId">The vendor: exists, not blocked.</param>
/// <param name="OrderDate">The order date; its exchange rate converts a defaulted price.</param>
/// <param name="LocationCode">The default location of the lines.</param>
/// <param name="Lines">1–500 lines.</param>
/// <param name="Currency">The order currency; left out, the base currency.</param>
/// <param name="ExpectedDate">When the goods are expected.</param>
/// <param name="VendorReference">The vendor's reference, at most 50 characters.</param>
/// <param name="SourceRef">Display text naming where the order came from, e.g. <c>PLN-1</c> (at most 50 characters; docs/specs/planning.md P3); no read trusts it.</param>
[ContractName("purchase.create-order")]
[Hint("en", "Creates a purchase order as a draft. Leave `unitPrice` out to let the company's price rule set it; an explicit price always wins.")]
[Hint("et", "Loob ostutellimuse mustandina. Jäta `unitPrice` välja, et selle määraks ettevõtte hinnareegel; sisestatud hind kehtib alati.")]
[Keywords("en", "purchase order", "PO")]
[Keywords("et", "ostutellimus", "tellimus")]
[Label("en", "Create purchase order")]
[Label("et", "Loo ostutellimus")]
public sealed record CreatePurchaseOrder(
    Guid CommandId,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference(PurchaseReadNames.Vendor)] Guid VendorId,
    [Label("en", "Order date"), Label("et", "Tellimuse kuupäev")] DateOnly OrderDate,
    [Label("en", "Location"), Label("et", "Ladu"), Reference(InventoryReadNames.Location)] string LocationCode,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<PurchaseOrderLineInput> Lines,
    [Label("en", "Currency"), Label("et", "Valuuta"), Reference(FinanceReadNames.Currency)] string? Currency = null,
    [Label("en", "Expected date"), Label("et", "Oodatav kuupäev")] DateOnly? ExpectedDate = null,
    [Label("en", "Vendor reference"), Label("et", "Hankija viide")] string? VendorReference = null,
    [Label("en", "Source"), Label("et", "Allikas"), MaxTextLength(50)] string? SourceRef = null) : Command(CommandId);

/// <summary>
/// Changes a purchase order (<c>purchase.change-order</c>): header members left out stay as they are; <paramref name="Lines"/>
/// is the whole new line list (a line with an existing number replaces it, a line without one is new, a line left out is
/// removed). What was received locks the line's item and location, its quantity's minimum, and the vendor and currency.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="OrderNo">The order.</param>
/// <param name="Lines">The whole new line list.</param>
/// <param name="ExpectedVersion">When given and stale, the change is refused.</param>
/// <param name="VendorId">A new vendor, or null.</param>
/// <param name="Currency">A new currency, or null.</param>
/// <param name="OrderDate">A new order date, or null.</param>
/// <param name="LocationCode">A new default location, or null.</param>
/// <param name="ExpectedDate">A new expected date, or null.</param>
/// <param name="VendorReference">A new vendor reference, or null.</param>
[ContractName("purchase.change-order")]
[Hint("en", "Changes a purchase order; lines left out are removed. Leave `unitPrice` out to let the company's price rule set it; an explicit price always wins.")]
[Hint("et", "Muudab ostutellimust; välja jäetud read eemaldatakse. Jäta `unitPrice` välja, et selle määraks ettevõtte hinnareegel; sisestatud hind kehtib alati.")]
[Label("en", "Change purchase order")]
[Label("et", "Muuda ostutellimust")]
public sealed record ChangePurchaseOrder(
    Guid CommandId,
    [Label("en", "Order no."), Label("et", "Tellimuse nr"), Reference(OrderReadNames.PurchaseOrder)] string OrderNo,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<PurchaseOrderLineInput> Lines,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long? ExpectedVersion = null,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference(PurchaseReadNames.Vendor)] Guid? VendorId = null,
    [Label("en", "Currency"), Label("et", "Valuuta"), Reference(FinanceReadNames.Currency)] string? Currency = null,
    [Label("en", "Order date"), Label("et", "Tellimuse kuupäev")] DateOnly? OrderDate = null,
    [Label("en", "Location"), Label("et", "Ladu"), Reference(InventoryReadNames.Location)] string? LocationCode = null,
    [Label("en", "Expected date"), Label("et", "Oodatav kuupäev")] DateOnly? ExpectedDate = null,
    [Label("en", "Vendor reference"), Label("et", "Hankija viide")] string? VendorReference = null) : Command(CommandId);

/// <summary>Issues a purchase order to the vendor (<c>purchase.issue-order</c>), recording the issued version.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="OrderNo">The order.</param>
[ContractName("purchase.issue-order")]
[Label("en", "Issue purchase order")]
[Label("et", "Saada ostutellimus")]
public sealed record IssuePurchaseOrder(
    Guid CommandId,
    [Label("en", "Order no."), Label("et", "Tellimuse nr"), Reference(OrderReadNames.PurchaseOrder)] string OrderNo) : Command(CommandId);

/// <summary>Cancels a purchase order nothing was ever received on (<c>purchase.cancel-order</c>); final. Needs a reason.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="OrderNo">The order.</param>
[ContractName("purchase.cancel-order")]
[RequiresReason]
[Label("en", "Cancel purchase order")]
[Label("et", "Tühista ostutellimus")]
public sealed record CancelPurchaseOrder(
    Guid CommandId,
    [Label("en", "Order no."), Label("et", "Tellimuse nr"), Reference(OrderReadNames.PurchaseOrder)] string OrderNo) : Command(CommandId);

/// <summary>
/// Closes a purchase order (<c>purchase.close-order</c>): what is outstanding is no longer expected; receipts are refused,
/// invoicing and reversals continue. Needs a reason. Reopening is its compensating command.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="OrderNo">The order.</param>
[ContractName("purchase.close-order")]
[RequiresReason]
[Label("en", "Close purchase order")]
[Label("et", "Sulge ostutellimus")]
public sealed record ClosePurchaseOrder(
    Guid CommandId,
    [Label("en", "Order no."), Label("et", "Tellimuse nr"), Reference(OrderReadNames.PurchaseOrder)] string OrderNo) : Command(CommandId);

/// <summary>Takes a closed purchase order back to issued (<c>purchase.reopen-order</c>), the compensating command of close.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="OrderNo">The order.</param>
[ContractName("purchase.reopen-order")]
[Label("en", "Reopen purchase order")]
[Label("et", "Ava ostutellimus uuesti")]
public sealed record ReopenPurchaseOrder(
    Guid CommandId,
    [Label("en", "Order no."), Label("et", "Tellimuse nr"), Reference(OrderReadNames.PurchaseOrder)] string OrderNo) : Command(CommandId);

/// <summary>One line of a purchase receipt.</summary>
/// <param name="OrderLineNo">The order line received.</param>
/// <param name="Quantity">Above 0; with the receipt's other lines of the order line, at most what is outstanding.</param>
/// <param name="Bin">The bin, at a location that requires bins.</param>
/// <param name="Lot">The lot of a lot item.</param>
/// <param name="LotExpiry">The lot's expiry.</param>
/// <param name="Serials">The serial numbers of a serial item, one per unit.</param>
/// <param name="LotAttributes">The lot's measured attributes, for an item that declares them (docs/specs/manufacturing.md I-M7).</param>
/// <param name="ForUnit">On a subcontract line, the output unit its cost goes to (docs/specs/manufacturing.md erratum E43); null for the shared pool.</param>
public sealed record PurchaseReceiptLineInput(
    [Label("en", "Order line no."), Label("et", "Tellimuse rea nr"), Reference(OrderReadNames.PurchaseOrderLine)] int OrderLineNo,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Bin"), Label("et", "Riiul"), Reference(InventoryReadNames.Bin)] string? Bin = null,
    [Label("en", "Lot"), Label("et", "Partii"), Reference(InventoryReadNames.Lot)] string? Lot = null,
    [Label("en", "Lot expiry"), Label("et", "Partii aegumine")] DateOnly? LotExpiry = null,
    [Label("en", "Serial numbers"), Label("et", "Seerianumbrid")] IReadOnlyList<string>? Serials = null,
    [Label("en", "Lot attributes"), Label("et", "Partii tunnused")] LotAttributes? LotAttributes = null,
    [Label("en", "For unit"), Label("et", "Ühikule")] SubcontractUnit? ForUnit = null);

/// <summary>
/// Posts a purchase receipt (<c>purchase.post-receipt</c>): draws a number from series <see cref="OrderNumberSeries.PurchaseReceipt"/>,
/// brings the goods into stock at the order's price (the expected cost, at the posting date's rate) and credits goods
/// received not invoiced, with the vendor as party. An opening receipt also turns the legacy balances of the inventory
/// and GRNI accounts into referenced ones.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="OrderNo">The order: issued.</param>
/// <param name="PostingDate">In an open period, never before a stock stream's latest movement.</param>
/// <param name="Lines">The lines.</param>
/// <param name="VendorDeliveryNote">The vendor's delivery note, at most 50 characters.</param>
/// <param name="Opening">True for the opening receipt of a receipt not invoiced at cutover.</param>
[ContractName("purchase.post-receipt")]
[Keywords("en", "goods receipt", "receive")]
[Keywords("et", "kauba vastuvõtt", "vastuvõtt")]
[Label("en", "Post purchase receipt")]
[Label("et", "Konteeri kauba vastuvõtt")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record PostPurchaseReceipt(
    Guid CommandId,
    [Label("en", "Order no."), Label("et", "Tellimuse nr"), Reference(OrderReadNames.PurchaseOrder)] string OrderNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<PurchaseReceiptLineInput> Lines,
    [Label("en", "Vendor delivery note"), Label("et", "Hankija saateleht")] string? VendorDeliveryNote = null,
    [Label("en", "Opening receipt"), Label("et", "Algjäägi vastuvõtt")] bool Opening = false) : Command(CommandId);

/// <summary>
/// Reverses a whole purchase receipt (<c>purchase.reverse-receipt</c>), its compensating command: the goods leave stock at
/// the receipt's value (capped at what the stream holds), GRNI is debited the full receipt value and any difference goes to
/// the inventory adjustment account. Refused while any line is invoiced. Draws no number. Needs a reason.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ReceiptNo">The receipt.</param>
/// <param name="PostingDate">Not before the receipt, nor a stock stream's latest movement.</param>
[ContractName("purchase.reverse-receipt")]
[RequiresReason]
[Label("en", "Reverse purchase receipt")]
[Label("et", "Tühista kauba vastuvõtt")]
public sealed record ReversePurchaseReceipt(
    Guid CommandId,
    [Label("en", "Receipt no."), Label("et", "Vastuvõtu nr"), Reference(OrderReadNames.PurchaseReceipt)] string ReceiptNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate) : Command(CommandId);
