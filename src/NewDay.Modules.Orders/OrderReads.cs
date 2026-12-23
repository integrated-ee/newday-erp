using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Purchasing;

namespace NewDay.Modules.Orders;

/// <summary>Names of the orders module's read surface (docs/specs/orders.md §11, "Read models").</summary>
public static class OrderReadNames
{
    /// <summary>The order posting setup record, id = product group; view <see cref="OrderPostingSetupView"/>.</summary>
    public const string PostingSetup = "order-posting-setup";

    /// <summary>The purchase order record and lookup: id = label = number.</summary>
    public const string PurchaseOrder = "purchase-order";

    /// <summary>The lookup of an order's lines still expected (filter <c>orderNo</c>): id = line number.</summary>
    public const string PurchaseOrderLine = "purchase-order-line";

    /// <summary>The purchase receipt record and lookup: id = label = number.</summary>
    public const string PurchaseReceipt = "purchase-receipt";

    /// <summary>
    /// Manufacturing's production order record, which a subcontract line references (M4). Orders does not reference
    /// Manufacturing, so it names the entity; it resolves when Manufacturing is installed.
    /// </summary>
    public const string ProductionOrder = "production-order";

    /// <summary>The purchase orders, newest first; rows <see cref="PurchaseOrderListRow"/>.</summary>
    public const string PurchaseOrderList = "purchase.order-list";

    /// <summary>The lines of issued orders still expected, by expected date; rows <see cref="OpenPurchaseOrderLineRow"/>.</summary>
    public const string OpenOrderLines = "purchase.open-order-lines";

    /// <summary>The receipt lines not yet invoiced: what GRNI holds; rows <see cref="ReceivedNotInvoicedRow"/>.</summary>
    public const string ReceivedNotInvoiced = "purchase.received-not-invoiced";

    /// <summary>The purchase receipts, newest first; rows <see cref="PurchaseReceiptListRow"/>.</summary>
    public const string ReceiptList = "purchase.receipt-list";

    /// <summary>The sales order record and lookup: id = label = number.</summary>
    public const string SalesOrder = "sales-order";

    /// <summary>The lookup of a sales order's lines still to ship (filter <c>orderNo</c>): id = line number.</summary>
    public const string SalesOrderLine = "sales-order-line";

    /// <summary>The sales shipment record and lookup: id = label = number.</summary>
    public const string SalesShipment = "sales-shipment";

    /// <summary>The sales orders, newest first; rows <see cref="SalesOrderListRow"/>.</summary>
    public const string SalesOrderList = "sales.order-list";

    /// <summary>The lines of released sales orders still to ship, by requested date; rows <see cref="OpenSalesOrderLineRow"/>.</summary>
    public const string SalesOpenOrderLines = "sales.open-order-lines";

    /// <summary>The shipment lines not yet invoiced: what SNI holds; rows <see cref="ShippedNotInvoicedRow"/>.</summary>
    public const string ShippedNotInvoiced = "sales.shipped-not-invoiced";

    /// <summary>The sales shipments, newest first; rows <see cref="SalesShipmentListRow"/>.</summary>
    public const string ShipmentList = "sales.shipment-list";

    /// <summary>On hand, on sales orders, on purchase orders, available and projected per item and location; rows <see cref="ItemAvailabilityRow"/>.</summary>
    public const string Availability = "item.availability";

    /// <summary>The return shipment to a vendor lookup (O3).</summary>
    public const string PurchaseReturn = "purchase-return";

    /// <summary>The return receipt from a customer lookup (O3).</summary>
    public const string SalesReturn = "sales-return";
}

/// <summary>The order posting setup record of a product group, with its warnings.</summary>
/// <param name="ProductGroup">The product posting group.</param>
/// <param name="GrniAccount">The goods received not invoiced account.</param>
/// <param name="ShippedNotInvoicedAccount">The shipped not invoiced account.</param>
/// <param name="CogsAccount">The cost of goods sold account.</param>
/// <param name="PriceDifferenceAccount">The price-difference account.</param>
/// <param name="Warnings">The setup's warnings, e.g. <c>order.unreferenced-balance</c>.</param>
[Label("en", "Order posting setup"), Label("et", "Tellimuste konteerimise seadistus")]
public sealed record OrderPostingSetupView(
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp")] string ProductGroup,
    [Label("en", "Goods received not invoiced"), Label("et", "Saabunud arveteta kaubad")] string GrniAccount,
    [Label("en", "Shipped not invoiced"), Label("et", "Lähetatud arveteta kaubad")] string ShippedNotInvoicedAccount,
    [Label("en", "Cost of goods sold"), Label("et", "Müüdud kaupade kulu")] string CogsAccount,
    [Label("en", "Price difference"), Label("et", "Hinnavahe")] string PriceDifferenceAccount,
    [Hidden, Warnings, Label("en", "Warnings"), Label("et", "Hoiatused")] IReadOnlyList<TypedError> Warnings);

/// <summary>One line of the purchase order record.</summary>
/// <param name="LineNo">The line number.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Description">The description.</param>
/// <param name="Quantity">The quantity ordered.</param>
/// <param name="UnitPrice">The unit price in the order currency.</param>
/// <param name="Amount">The line amount.</param>
/// <param name="ExpectedDate">The expected date, or null.</param>
/// <param name="Dimensions">The dimension values.</param>
/// <param name="Received">The quantity received.</param>
/// <param name="Returned">The quantity returned to the vendor (O3); a return does not reopen the line.</param>
/// <param name="Invoiced">The quantity invoiced.</param>
/// <param name="Outstanding">The quantity still expected.</param>
/// <param name="ClosedQuantity">The quantity no longer expected because the order was closed.</param>
/// <param name="ReceiptStatus">How much is received.</param>
/// <param name="PriceRule">The bound price rule provider that priced the line, or null (docs/specs/price-rules.md decision 9).</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record PurchaseOrderLineView(
    [Label("en", "Line"), Label("et", "Rida")] int LineNo,
    [Label("en", "Item no."), Label("et", "Kauba nr")] string ItemNo,
    [Label("en", "Location"), Label("et", "Ladu")] string LocationCode,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Unit price"), Label("et", "Ühiku hind"), Scale(6)] decimal UnitPrice,
    [Label("en", "Amount"), Label("et", "Summa"), Money] decimal Amount,
    [Label("en", "Expected date"), Label("et", "Oodatav kuupäev")] DateOnly? ExpectedDate,
    [Label("en", "Dimensions"), Label("et", "Dimensioonid")] IReadOnlyList<DimensionValueRef>? Dimensions,
    [Label("en", "Received"), Label("et", "Vastu võetud"), Scale(6)] decimal Received,
    [Label("en", "Returned"), Label("et", "Tagastatud"), Scale(6)] decimal Returned,
    [Label("en", "Invoiced"), Label("et", "Arveldatud"), Scale(6)] decimal Invoiced,
    [Label("en", "Outstanding"), Label("et", "Ootel"), Scale(6)] decimal Outstanding,
    [Label("en", "Closed quantity"), Label("et", "Suletud kogus"), Scale(6)] decimal ClosedQuantity,
    [Label("en", "Receipt status"), Label("et", "Vastuvõtu olek")] FulfilmentStatus ReceiptStatus,
    [Label("en", "Price rule"), Label("et", "Hinnareegel"), Hidden] string? PriceRule = null);

/// <summary>One line of an order version.</summary>
/// <param name="LineNo">The line number.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="Quantity">The quantity.</param>
/// <param name="UnitPrice">The unit price.</param>
/// <param name="Amount">The amount.</param>
/// <param name="PriceRule">The bound price rule provider that priced the line, or null (docs/specs/price-rules.md decision 9).</param>
public sealed record PurchaseOrderVersionLineView(
    [Label("en", "Line"), Label("et", "Rida")] int LineNo,
    [Label("en", "Item no."), Label("et", "Kauba nr")] string ItemNo,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Unit price"), Label("et", "Ühiku hind"), Scale(6)] decimal UnitPrice,
    [Label("en", "Amount"), Label("et", "Summa"), Money] decimal Amount,
    [Label("en", "Price rule"), Label("et", "Hinnareegel"), Hidden] string? PriceRule = null);

/// <summary>One version of a purchase order: the command that made it, who, the total and the lines.</summary>
/// <param name="Version">The version.</param>
/// <param name="Command">The command's contract name.</param>
/// <param name="Actor">Who ran it.</param>
/// <param name="NetTotal">The order total after it.</param>
/// <param name="Lines">The lines after it.</param>
public sealed record PurchaseOrderVersionView(
    [Label("en", "Version"), Label("et", "Versioon")] long Version,
    [Label("en", "Command"), Label("et", "Käsk")] string Command,
    [Label("en", "By"), Label("et", "Tegija")] Actor Actor,
    [Label("en", "Net total"), Label("et", "Netosumma"), Money] decimal NetTotal,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<PurchaseOrderVersionLineView> Lines);

/// <summary>The purchase order record.</summary>
/// <param name="No">The number.</param>
/// <param name="VendorId">The vendor.</param>
/// <param name="OrderDate">The order date.</param>
/// <param name="Currency">The currency.</param>
/// <param name="LocationCode">The default location.</param>
/// <param name="ExpectedDate">The expected date, or null.</param>
/// <param name="VendorReference">The vendor's reference, or null.</param>
/// <param name="Status">The status.</param>
/// <param name="Version">The order's version.</param>
/// <param name="IssuedVersion">The version last issued, or null.</param>
/// <param name="ChangedSinceIssue">True when changed after it was last issued.</param>
/// <param name="NetTotal">The net total.</param>
/// <param name="ReceiptStatus">How much is received.</param>
/// <param name="InvoiceStatus">How much is invoiced.</param>
/// <param name="Lines">The lines.</param>
/// <param name="Receipts">The receipts posted for it.</param>
/// <param name="Versions">Every version.</param>
/// <param name="SourceRef">Display text naming where the order came from, e.g. <c>PLN-1</c> (docs/specs/planning.md P3), or null.</param>
[Label("en", "Purchase order"), Label("et", "Ostutellimus")]
public sealed record PurchaseOrderView(
    [Label("en", "No."), Label("et", "Nr")] string No,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference(PurchaseReadNames.Vendor)] Guid VendorId,
    [Label("en", "Order date"), Label("et", "Tellimuse kuupäev")] DateOnly OrderDate,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Location"), Label("et", "Ladu")] string LocationCode,
    [Label("en", "Expected date"), Label("et", "Oodatav kuupäev")] DateOnly? ExpectedDate,
    [Label("en", "Vendor reference"), Label("et", "Hankija viide")] string? VendorReference,
    [Label("en", "Status"), Label("et", "Olek")] PurchaseOrderStatus Status,
    [Label("en", "Version"), Label("et", "Versioon")] long Version,
    [Label("en", "Issued version"), Label("et", "Saadetud versioon")] long? IssuedVersion,
    [Label("en", "Changed since issued"), Label("et", "Muudetud pärast saatmist")] bool ChangedSinceIssue,
    [Label("en", "Net total"), Label("et", "Netosumma"), Money] decimal NetTotal,
    [Label("en", "Receipt status"), Label("et", "Vastuvõtu olek")] FulfilmentStatus ReceiptStatus,
    [Label("en", "Invoice status"), Label("et", "Arvelduse olek")] FulfilmentStatus InvoiceStatus,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<PurchaseOrderLineView> Lines,
    [Label("en", "Receipts"), Label("et", "Vastuvõtud")] IReadOnlyList<string> Receipts,
    [Label("en", "Versions"), Label("et", "Versioonid")] IReadOnlyList<PurchaseOrderVersionView> Versions,
    [Label("en", "Source"), Label("et", "Allikas")] string? SourceRef = null);

/// <summary>One line of the purchase receipt record.</summary>
/// <param name="LineNo">The receipt line number.</param>
/// <param name="OrderLineNo">The order line.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Bin">The bin, or null.</param>
/// <param name="Lot">The lot, or null.</param>
/// <param name="Quantity">The quantity received.</param>
/// <param name="Returned">The quantity returned to the vendor by returns that stand (O3).</param>
/// <param name="UnitPrice">The unit price in the order currency.</param>
/// <param name="Value">The value in the accounting currency.</param>
/// <param name="NotInvoicedQuantity">The quantity not yet invoiced.</param>
/// <param name="NotInvoicedValue">The value not yet cleared from GRNI.</param>
/// <param name="Invoices">The invoices that took from the line and stand.</param>
public sealed record PurchaseReceiptLineView(
    [Label("en", "Line"), Label("et", "Rida")] int LineNo,
    [Label("en", "Order line"), Label("et", "Tellimuse rida")] int OrderLineNo,
    [Label("en", "Item no."), Label("et", "Kauba nr")] string ItemNo,
    [Label("en", "Location"), Label("et", "Ladu")] string LocationCode,
    [Label("en", "Bin"), Label("et", "Riiul")] string? Bin,
    [Label("en", "Lot"), Label("et", "Partii")] string? Lot,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Returned"), Label("et", "Tagastatud"), Scale(6)] decimal Returned,
    [Label("en", "Unit price"), Label("et", "Ühiku hind"), Scale(6)] decimal UnitPrice,
    [Label("en", "Value"), Label("et", "Väärtus"), Money] decimal Value,
    [Label("en", "Not invoiced"), Label("et", "Arveldamata"), Scale(6)] decimal NotInvoicedQuantity,
    [Label("en", "Value not invoiced"), Label("et", "Arveldamata väärtus"), Money] decimal NotInvoicedValue,
    [Label("en", "Invoices"), Label("et", "Arved")] IReadOnlyList<string> Invoices);

/// <summary>The purchase receipt record.</summary>
/// <param name="No">The number.</param>
/// <param name="OrderNo">The order.</param>
/// <param name="VendorId">The vendor.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="VendorDeliveryNote">The vendor's delivery note, or null.</param>
/// <param name="Opening">True for an opening receipt.</param>
/// <param name="Currency">The order currency.</param>
/// <param name="Status">posted or reversed.</param>
/// <param name="ReversedOn">The reversal's date, or null.</param>
/// <param name="Lines">The lines.</param>
/// <param name="CanInvoice">True while a line is not invoiced and the receipt stands (offers Invoice).</param>
/// <param name="InvoiceLines">The not-invoiced lines as purchase invoice lines (Invoice prefills them).</param>
[AgentVisible(TrustReasons.CompanyText)]
[Label("en", "Purchase receipt"), Label("et", "Kauba vastuvõtt")]
public sealed record PurchaseReceiptView(
    [Label("en", "No."), Label("et", "Nr")] string No,
    [Label("en", "Order no."), Label("et", "Tellimuse nr"), Reference(OrderReadNames.PurchaseOrder)] string OrderNo,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference(PurchaseReadNames.Vendor)] Guid VendorId,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Vendor delivery note"), Label("et", "Hankija saateleht")] string? VendorDeliveryNote,
    [Label("en", "Opening stock"), Label("et", "Algjääk")] bool Opening,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Status"), Label("et", "Olek"), Option("posted", "en", "Posted"), Option("posted", "et", "Konteeritud"), Option("reversed", "en", "Reversed"), Option("reversed", "et", "Tühistatud")] string Status,
    [Label("en", "Reversed on"), Label("et", "Tühistatud")] DateOnly? ReversedOn,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<PurchaseReceiptLineView> Lines,
    [Hidden] bool CanInvoice,
    [Hidden] IReadOnlyList<PurchaseLine> InvoiceLines);

/// <summary>One purchase order of the order list.</summary>
/// <param name="Id">The number.</param>
/// <param name="No">The number.</param>
/// <param name="OrderDate">The order date.</param>
/// <param name="VendorId">The vendor.</param>
/// <param name="Currency">The currency.</param>
/// <param name="NetTotal">The net total.</param>
/// <param name="Status">The status.</param>
/// <param name="ReceiptStatus">How much is received.</param>
/// <param name="InvoiceStatus">How much is invoiced.</param>
/// <param name="ChangedSinceIssue">True when changed after it was last issued.</param>
/// <param name="ItemNo">Filter only: an item on the order.</param>
/// <param name="VendorName">The vendor's name, read when the page is read.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record PurchaseOrderListRow(
    [Hidden] string Id,
    [Label("en", "No."), Label("et", "Nr"), RecordLink, Searchable] string No,
    [Label("en", "Order date"), Label("et", "Tellimuse kuupäev"), Sortable(SortOrder.Descending), RangeFilter] DateOnly OrderDate,
    [Label("en", "Vendor"), Label("et", "Hankija"), Searchable] string VendorName,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Net total"), Label("et", "Netosumma"), Money] decimal NetTotal,
    [Label("en", "Status"), Label("et", "Olek"), Filter, Option("draft", "en", "Draft"), Option("draft", "et", "Mustand"), Option("issued", "en", "Issued"), Option("issued", "et", "Saadetud"), Option("cancelled", "en", "Cancelled"), Option("cancelled", "et", "Tühistatud"), Option("closed", "en", "Closed"), Option("closed", "et", "Suletud")] PurchaseOrderStatus Status,
    [Label("en", "Received"), Label("et", "Vastu võetud"), Option("none", "en", "None"), Option("none", "et", "Puudub"), Option("partial", "en", "Partial"), Option("partial", "et", "Osaliselt"), Option("full", "en", "Full"), Option("full", "et", "Täielikult")] FulfilmentStatus ReceiptStatus,
    [Label("en", "Invoiced"), Label("et", "Arveldatud"), Option("none", "en", "None"), Option("none", "et", "Puudub"), Option("partial", "en", "Partial"), Option("partial", "et", "Osaliselt"), Option("full", "en", "Full"), Option("full", "et", "Täielikult")] FulfilmentStatus InvoiceStatus,
    [Label("en", "Changed since issued"), Label("et", "Muudetud pärast saatmist")] bool ChangedSinceIssue,
    [Hidden, Label("en", "Vendor"), Label("et", "Hankija"), Filter(Lookup = PurchaseReadNames.Vendor)] Guid VendorId,
    [Hidden, Label("en", "Item"), Label("et", "Kaup"), Filter(Lookup = InventoryReadNames.Item)] string? ItemNo = null);

/// <summary>One line of an issued order still expected.</summary>
/// <param name="Id">The order and line.</param>
/// <param name="OrderNo">The order.</param>
/// <param name="LineNo">The order line.</param>
/// <param name="VendorId">The vendor.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="Description">The description.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="ExpectedDate">The expected date: the line's, else the order's, else the order date.</param>
/// <param name="Quantity">The quantity ordered.</param>
/// <param name="Received">The quantity received.</param>
/// <param name="Outstanding">The quantity still expected.</param>
/// <param name="ExpectedTo">Filter only: the latest expected date (yyyy-MM-dd).</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record OpenPurchaseOrderLineRow(
    [Hidden] string Id,
    [Label("en", "Order no."), Label("et", "Tellimuse nr"), Reference(OrderReadNames.PurchaseOrder)] string OrderNo,
    [Label("en", "Line"), Label("et", "Rida")] int LineNo,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference(PurchaseReadNames.Vendor)] Guid VendorId,
    [Label("en", "Item no."), Label("et", "Kauba nr"), Filter] string ItemNo,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Location"), Label("et", "Ladu"), Filter] string LocationCode,
    [Label("en", "Expected date"), Label("et", "Oodatav kuupäev")] DateOnly ExpectedDate,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Received"), Label("et", "Vastu võetud"), Scale(6)] decimal Received,
    [Label("en", "Outstanding"), Label("et", "Ootel"), Scale(6)] decimal Outstanding,
    [Hidden, Label("en", "Expected by"), Label("et", "Oodatav hiljemalt"), Filter] string? ExpectedTo = null);

/// <summary>One receipt line not yet invoiced: what GRNI holds for it.</summary>
/// <param name="Id">The receipt and line.</param>
/// <param name="VendorId">The vendor.</param>
/// <param name="ReceiptNo">The receipt.</param>
/// <param name="ReceiptLineNo">The receipt line.</param>
/// <param name="OrderNo">The order.</param>
/// <param name="PostingDate">The receipt's posting date.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Quantity">The quantity not yet invoiced.</param>
/// <param name="Value">The value not yet cleared from GRNI, in the accounting currency.</param>
/// <param name="UnitPrice">The receipt's unit price in the order currency.</param>
/// <param name="Currency">The order currency.</param>
/// <param name="ReturnShipmentNo">On a row of goods returned and not yet credited (O3, negative): the return shipment; then
/// <paramref name="ReceiptNo"/> and <paramref name="ReceiptLineNo"/> are the receipt line returned against. Null on a receipt row.</param>
/// <param name="ProductionOrderNo">On a subcontract line (M4, erratum E52): its production order; then <paramref name="ItemNo"/> is the order's output item and <paramref name="LocationCode"/> empty. Null on item lines.</param>
/// <param name="OperationNo">On a subcontract line: its operation. Null on item lines.</param>
public sealed record ReceivedNotInvoicedRow(
    [Hidden] string Id,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference(PurchaseReadNames.Vendor)] Guid VendorId,
    [Label("en", "Receipt no."), Label("et", "Vastuvõtu nr"), Filter, Reference(OrderReadNames.PurchaseReceipt)] string ReceiptNo,
    [Label("en", "Line"), Label("et", "Rida")] int ReceiptLineNo,
    [Label("en", "Order no."), Label("et", "Tellimuse nr"), Filter, Reference(OrderReadNames.PurchaseOrder)] string OrderNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Item no."), Label("et", "Kauba nr")] string ItemNo,
    [Label("en", "Location"), Label("et", "Ladu")] string LocationCode,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Value"), Label("et", "Väärtus"), Money] decimal Value,
    [Label("en", "Unit price"), Label("et", "Ühiku hind"), Scale(6)] decimal UnitPrice,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Return no."), Label("et", "Tagastuse nr"), Reference(OrderReadNames.PurchaseReturn)] string? ReturnShipmentNo = null,
    [Label("en", "Production order"), Label("et", "Tootmistellimus"), Reference(OrderReadNames.ProductionOrder)] string? ProductionOrderNo = null,
    [Label("en", "Operation no."), Label("et", "Operatsiooni nr")] int? OperationNo = null);

/// <summary>One purchase receipt of the receipt list.</summary>
/// <param name="Id">The number.</param>
/// <param name="No">The number.</param>
/// <param name="OrderNo">The order.</param>
/// <param name="VendorId">The vendor.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="Opening">True for an opening receipt.</param>
/// <param name="Reversed">True when reversed.</param>
/// <param name="VendorName">The vendor's name, read when the page is read.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record PurchaseReceiptListRow(
    [Hidden] string Id,
    [Label("en", "No."), Label("et", "Nr"), RecordLink, Searchable] string No,
    [Label("en", "Purchase order"), Label("et", "Ostutellimus"), Filter(Lookup = OrderReadNames.PurchaseOrder), Searchable] string OrderNo,
    [Label("en", "Vendor"), Label("et", "Hankija"), Searchable] string VendorName,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev"), Sortable(SortOrder.Descending), RangeFilter] DateOnly PostingDate,
    [Label("en", "Opening stock"), Label("et", "Algjääk")] bool Opening,
    [Label("en", "Reversed"), Label("et", "Tühistatud"), Filter] bool Reversed,
    [Hidden, Label("en", "Vendor"), Label("et", "Hankija"), Filter(Lookup = PurchaseReadNames.Vendor)] Guid VendorId);

/// <summary>The orders module's read surface: records, lists and lookups.</summary>
internal static class OrderReads
{
    private const string OrderIndex = "orders.purchase-order-list";
    private const string OrderLookupIndex = "orders.purchase-order-lookup";

    /// <summary>Version 2 (list-usability-2 section 7, #327): word keys folded (marks off), so a search without accents is a prefix read.</summary>
    private const int OrderLookupVersion = 2;
    private const string OpenLineIndex = "orders.open-order-lines";

    /// <summary>
    /// The open purchase item lines per item and location (docs/specs/planning.md, "Changes to other specs", orders.md P1):
    /// partition <c>{company}|{item}|{location}</c>, one entry per line of kind item of a draft or issued order with
    /// quantity − received &gt; 0, by expected date, order no., line. Planning reads its scheduled receipts here.
    /// </summary>
    private const string OpenItemLineIndex = OrderStreams.OpenItemLineIndex;
    private const string ReceiptIndex = "orders.purchase-receipt-list";
    private const string ReceiptLookupIndex = "orders.purchase-receipt-lookup";

    /// <summary>Version 2 (list-usability-2 section 7, #327): word keys folded (marks off), so a search without accents is a prefix read.</summary>
    private const int ReceiptLookupVersion = 2;
    private const string NotInvoicedIndex = "orders.received-not-invoiced";
    private const string ToInvoiceLookupIndex = "orders.receipt-to-invoice";

    /// <summary>Version 2 (list-usability-2 section 7, #327): word keys folded (marks off), so a search without accents is a prefix read.</summary>
    private const int ToInvoiceLookupVersion = 2;
    private const string ReturnNotCreditedIndex = "orders.returned-not-credited";
    private const string ReturnLookupIndex = "orders.purchase-return-lookup";

    /// <summary>Version 2 (list-usability-2 section 7, #327): word keys folded (marks off), so a search without accents is a prefix read.</summary>
    private const int ReturnLookupVersion = 2;
    private const string ReturnToCreditLookupIndex = "orders.return-to-credit";

    /// <summary>Version 2 (list-usability-2 section 7, #327): word keys folded (marks off), so a search without accents is a prefix read.</summary>
    private const int ReturnToCreditLookupVersion = 2;

    /// <summary>The cursor prefix of the second part of <c>purchase.received-not-invoiced</c>: the return lines not credited.</summary>
    private const string ReturnCursor = "r~";

    internal static Dictionary<string, string> Labels(string en, string et) => new(StringComparer.Ordinal) { ["en"] = en, ["et"] = et };

    internal static IModuleBuilder Register(IModuleBuilder builder) => builder
        .ListIndex<PurchaseOrderState>(OrderIndex, OrderStreams.PurchaseOrderCategory, OrderEntries)
        .ListIndex<PurchaseOrderState>(OrderLookupIndex, OrderLookupVersion, OrderStreams.PurchaseOrderCategory, (s, o) => ListKeys.Lookup(ListKeys.Company(s), ListKeys.Number(o.No), OrderOption(o)))
        .ListIndex<PurchaseOrderState>(OpenLineIndex, OrderStreams.PurchaseOrderCategory, OpenLineEntries)
        .ListIndex<PurchaseOrderState>(OpenItemLineIndex, OrderStreams.PurchaseOrderCategory, OpenItemLineEntries)
        .ListIndex<PurchaseReceiptState>(ReceiptIndex, OrderStreams.PurchaseReceiptCategory, ReceiptEntries)
        .ListIndex<PurchaseReceiptState>(ReceiptLookupIndex, ReceiptLookupVersion, OrderStreams.PurchaseReceiptCategory, (s, r) => ListKeys.Lookup(ListKeys.Company(s), ListKeys.Number(r.No), ReceiptOption(r)))
        .ListIndex<PurchaseReceiptState>(NotInvoicedIndex, OrderStreams.PurchaseReceiptCategory, NotInvoicedEntries)
        .ListIndex<PurchaseReceiptState>(ToInvoiceLookupIndex, ToInvoiceLookupVersion, OrderStreams.PurchaseReceiptCategory, ToInvoiceEntries)
        .ListIndex<PurchaseReturnState>(ReturnNotCreditedIndex, OrderStreams.PurchaseReturnCategory, ReturnNotCreditedEntries)
        .ListIndex<PurchaseReturnState>(ReturnLookupIndex, ReturnLookupVersion, OrderStreams.PurchaseReturnCategory, (s, r) => ListKeys.Lookup(ListKeys.Company(s), ListKeys.Number(r.No), ReturnOption(r)))
        .ListIndex<PurchaseReturnState>(ReturnToCreditLookupIndex, ReturnToCreditLookupVersion, OrderStreams.PurchaseReturnCategory, ReturnToCreditEntries)
        .RecordRead(RecordReadDefinition.For<OrderPostingSetupView>(OrderReadNames.PostingSetup, OrderStreams.PostingSetupCategory, ReadSetupAsync) with { TitleField = "productGroup" })
        .RecordRead(RecordReadDefinition.For<PurchaseOrderView>(OrderReadNames.PurchaseOrder, OrderStreams.PurchaseOrderCategory, ReadOrderAsync) with
        {
            TitleField = "no",
            NumberField = "no",
            StatusField = "status",
            Related =
            [
                new RelatedList("receipts", OrderReadNames.ReceiptList, "orderNo", Labels("Receipts", "Vastuvõtud")),
                new RelatedList("not-invoiced", OrderReadNames.ReceivedNotInvoiced, "orderNo", Labels("Received not invoiced", "Saabunud arveteta")),
            ],
            Actions =
            [
                new RecordAction(OrderRules.Name<IssuePurchaseOrder>(), new Dictionary<string, string> { ["orderNo"] = "$self" }, Labels("Issue", "Saada"), WhenField: "status", WhenEquals: "draft"),
                new RecordAction(OrderRules.Name<PostPurchaseReceipt>(), new Dictionary<string, string> { ["orderNo"] = "$self", ["postingDate"] = "$today" }, Labels("Receive", "Võta vastu"), WhenField: "status", WhenEquals: "issued"),
                new RecordAction(OrderRules.Name<ClosePurchaseOrder>(), new Dictionary<string, string> { ["orderNo"] = "$self" }, Labels("Close", "Sulge"), WhenField: "status", WhenEquals: "issued"),
                new RecordAction(OrderRules.Name<ReopenPurchaseOrder>(), new Dictionary<string, string> { ["orderNo"] = "$self" }, Labels("Reopen", "Ava uuesti"), WhenField: "status", WhenEquals: "closed"),
                new RecordAction(OrderRules.Name<CancelPurchaseOrder>(), new Dictionary<string, string> { ["orderNo"] = "$self" }, Labels("Cancel", "Tühista"), WhenField: "status", WhenEquals: "draft"),
            ],
        })
        .RecordRead(RecordReadDefinition.For<PurchaseReceiptView>(OrderReadNames.PurchaseReceipt, OrderStreams.PurchaseReceiptCategory, ReadReceiptAsync) with
        {
            TitleField = "no",
            NumberField = "no",
            StatusField = "status",
            Journal = true,
            Actions =
            [
                new RecordAction(
                    OrderRules.Name<ReversePurchaseReceipt>(),
                    new Dictionary<string, string> { ["receiptNo"] = "$self", ["postingDate"] = "$today" },
                    Labels("Reverse", "Tühista"),
                    WhenField: "status",
                    WhenEquals: "posted"),
            ],
        })
        .Query(QueryDefinition.For<PurchaseOrderListRow>(OrderReadNames.PurchaseOrderList, OrderReadNames.PurchaseOrder, OrderListAsync))
        .Query(QueryDefinition.For<OpenPurchaseOrderLineRow>(OrderReadNames.OpenOrderLines, OrderReadNames.PurchaseOrder, OpenLinesAsync))
        .Query(QueryDefinition.For<ReceivedNotInvoicedRow>(OrderReadNames.ReceivedNotInvoiced, OrderReadNames.PurchaseReceipt, NotInvoicedAsync))
        .Query(QueryDefinition.For<PurchaseReceiptListRow>(OrderReadNames.ReceiptList, OrderReadNames.PurchaseReceipt, ReceiptListAsync))
        .Lookup(new LookupDefinition(OrderReadNames.PurchaseOrder, (scope, text, limit, ct) => scope.LookupAsync(OrderLookupIndex, text, limit, r => OrderOption((PurchaseOrderState)r.State), r => ListKeys.Number(((PurchaseOrderState)r.State).No), ct)))
        .Lookup(new LookupDefinition(OrderReadNames.PurchaseReceipt, (scope, text, limit, ct) => scope.LookupAsync(ReceiptLookupIndex, text, limit, r => ReceiptOption((PurchaseReceiptState)r.State), r => ListKeys.Number(((PurchaseReceiptState)r.State).No), ct)))
        .Lookup(new LookupDefinition(OrderReadNames.PurchaseOrderLine, (_, _, _, _) => Task.FromResult<IReadOnlyList<LookupOption>>([])) { Filters = ["orderNo"], FilteredSearch = OrderLinesAsync })
        .Lookup(new LookupDefinition(PurchaseReadNames.ReceiptToInvoice, (scope, text, limit, ct) => ToInvoiceAsync(scope, ListKeys.Company(scope.Company), text, limit, ct)) { Filters = ["vendorId"], FilteredSearch = ToInvoiceOfVendorAsync })
        .Lookup(new LookupDefinition(PurchaseReadNames.ReceiptLineToInvoice, (_, _, _, _) => Task.FromResult<IReadOnlyList<LookupOption>>([])) { Filters = ["receiptNo"], FilteredSearch = ReceiptLinesAsync })
        .Lookup(new LookupDefinition(OrderReadNames.PurchaseReturn, (scope, text, limit, ct) => scope.LookupAsync(ReturnLookupIndex, text, limit, r => ReturnOption((PurchaseReturnState)r.State), r => ListKeys.Number(((PurchaseReturnState)r.State).No), ct)))
        .Lookup(new LookupDefinition(PurchaseReadNames.ReturnToCredit, (scope, text, limit, ct) => ToCreditAsync(scope, ListKeys.Company(scope.Company), text, limit, ct)) { Filters = ["vendorId"], FilteredSearch = ToCreditOfVendorAsync })
        .Lookup(new LookupDefinition(PurchaseReadNames.ReturnLineToCredit, (_, _, _, _) => Task.FromResult<IReadOnlyList<LookupOption>>([])) { Filters = ["returnShipmentNo"], FilteredSearch = ReturnLinesAsync });

    // --- statuses ----------------------------------------------------------------------------------------------------

    /// <summary>The wire name of an enum value: its name in lower case.</summary>
    internal static string Wire<TEnum>(TEnum value)
        where TEnum : struct, Enum => value.ToString().ToLowerInvariant();

    internal static FulfilmentStatus Status(decimal done, decimal of) => done <= 0m ? FulfilmentStatus.None : done >= of ? FulfilmentStatus.Full : FulfilmentStatus.Partial;

    /// <summary>Received: none when nothing is, full when every line is (or the rest is closed).</summary>
    private static FulfilmentStatus ReceiptStatus(PurchaseOrderState o) =>
        o.Lines.All(l => l.Received <= 0m) ? FulfilmentStatus.None
        : o.Lines.All(l => l.Received + l.ClosedQuantity >= l.Line.Quantity) ? FulfilmentStatus.Full
        : FulfilmentStatus.Partial;

    /// <summary>Invoiced: none when nothing is, full when every line's quantity is.</summary>
    private static FulfilmentStatus InvoiceStatus(PurchaseOrderState o, PurchaseOrderInvoicedRow? invoiced) =>
        invoiced is null || o.Lines.All(l => invoiced.Of(l.Line.LineNo) <= 0m) ? FulfilmentStatus.None
        : o.Lines.All(l => invoiced.Of(l.Line.LineNo) >= l.Line.Quantity - l.ClosedQuantity) ? FulfilmentStatus.Full
        : FulfilmentStatus.Partial;

    // --- options and entries -----------------------------------------------------------------------------------------

    private static LookupOption OrderOption(PurchaseOrderState o) => new(o.No, o.No, $"{Wire(o.Status)} {o.OrderDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");

    private static LookupOption ReceiptOption(PurchaseReceiptState r) => new(r.No, r.No, $"{r.OrderNo} {r.PostingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");

    private static string VendorPartition(string company, Guid vendor) => ListKeys.Filter(company, "vendor", vendor.ToString("D"));

    internal static string Line(int lineNo) => lineNo.ToString("D6", CultureInfo.InvariantCulture);

    private static IReadOnlyList<ListIndexEntry> OrderEntries(StreamId stream, PurchaseOrderState o)
    {
        var company = ListKeys.Company(stream);
        var key = ListKeys.Join(ListKeys.Date(o.OrderDate), ListKeys.Number(o.No));
        return
        [
            new(company, key),
            new(ListKeys.Filter(company, "status", Wire(o.Status)), key),
            new(VendorPartition(company, o.VendorId), key),
            .. o.Lines.Where(l => l.Line.Kind == PurchaseOrderLineKind.Item).Select(l => l.Line.ItemNo).Distinct(StringComparer.Ordinal).Select(i => new ListIndexEntry(ListKeys.Filter(company, "item", i), key)),
        ];
    }

    private static DateOnly Expected(PurchaseOrderState o, PurchaseOrderLineState l) => l.Line.ExpectedDate ?? o.ExpectedDate ?? o.OrderDate;

    private static IReadOnlyList<ListIndexEntry> OpenItemLineEntries(StreamId stream, PurchaseOrderState o)
    {
        if (o.Status is not (PurchaseOrderStatus.Draft or PurchaseOrderStatus.Issued))
        {
            return [];
        }

        var company = ListKeys.Company(stream);
        return
        [
            .. o.Lines
                .Where(l => l.Line.Kind == PurchaseOrderLineKind.Item && o.Outstanding(l) > 0m)
                .Select(l => new ListIndexEntry(
                    OrderStreams.OpenItemLinePartition(company, l.Line.ItemNo, l.Line.LocationCode),
                    ListKeys.Join(ListKeys.Date(Expected(o, l)), ListKeys.Number(o.No), Line(l.Line.LineNo)))),
        ];
    }

    private static IReadOnlyList<ListIndexEntry> OpenLineEntries(StreamId stream, PurchaseOrderState o)
    {
        if (o.Status != PurchaseOrderStatus.Issued)
        {
            return [];
        }

        var company = ListKeys.Company(stream);
        return
        [
            .. o.Lines.Where(l => o.Outstanding(l) > 0m).SelectMany(l =>
            {
                var key = ListKeys.Join(ListKeys.Date(Expected(o, l)), ListKeys.Number(o.No), Line(l.Line.LineNo));
                // A subcontract line (M4) has no item or location to filter by.
                return l.Line.Kind == PurchaseOrderLineKind.Subcontract
                    ? new ListIndexEntry[] { new(company, key), new(VendorPartition(company, o.VendorId), key) }
                    : new ListIndexEntry[]
                    {
                        new(company, key),
                        new(VendorPartition(company, o.VendorId), key),
                        new(ListKeys.Filter(company, "item", l.Line.ItemNo), key),
                        new(ListKeys.Filter(company, "location", l.Line.LocationCode), key),
                    };
            }),
        ];
    }

    private static IReadOnlyList<ListIndexEntry> ReceiptEntries(StreamId stream, PurchaseReceiptState r)
    {
        var company = ListKeys.Company(stream);
        var key = ListKeys.Join(ListKeys.Date(r.PostingDate), ListKeys.Number(r.No));
        return [new(company, key), new(VendorPartition(company, r.VendorId), key), new(ListKeys.Filter(company, "order", r.OrderNo), key)];
    }

    private static IEnumerable<PurchaseReceiptLineState> NotInvoiced(PurchaseReceiptState r) =>
        r.ReversedOn is null ? r.Lines.Where(l => l.NotInvoicedQuantity > 0m) : [];

    private static IReadOnlyList<ListIndexEntry> NotInvoicedEntries(StreamId stream, PurchaseReceiptState r)
    {
        var company = ListKeys.Company(stream);
        return
        [
            .. NotInvoiced(r).SelectMany(l =>
            {
                var key = ListKeys.Join(ListKeys.Number(r.No), Line(l.Line.LineNo));
                return new ListIndexEntry[]
                {
                    new(company, key),
                    new(VendorPartition(company, r.VendorId), key),
                    new(ListKeys.Filter(company, "receipt", r.No), key),
                    new(ListKeys.Filter(company, "order", r.OrderNo), key),
                };
            }),
        ];
    }

    private static LookupOption ReturnOption(PurchaseReturnState r) => new(r.No, r.No, $"{r.PostingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}{(r.ReversedOn is null ? "" : " reversed")}");

    private static IEnumerable<PurchaseReturnLineState> NotCredited(PurchaseReturnState r) =>
        r.ReversedOn is null ? r.Lines.Where(l => l.NotCreditedQuantity > 0m) : [];

    private static IReadOnlyList<ListIndexEntry> ReturnNotCreditedEntries(StreamId stream, PurchaseReturnState r)
    {
        var company = ListKeys.Company(stream);
        return
        [
            .. NotCredited(r).SelectMany(l =>
            {
                var key = ListKeys.Join(ListKeys.Number(r.No), Line(l.Line.LineNo));
                return new ListIndexEntry[]
                {
                    new(company, key),
                    new(VendorPartition(company, r.VendorId), key),
                    new(ListKeys.Filter(company, "receipt", l.Line.ReceiptNo), key),
                    new(ListKeys.Filter(company, "order", l.Line.OrderNo), key),
                };
            }).DistinctBy(e => (e.Partition, e.SortKey)),
        ];
    }

    private static IReadOnlyList<ListIndexEntry> ReturnToCreditEntries(StreamId stream, PurchaseReturnState r)
    {
        if (!NotCredited(r).Any())
        {
            return [];
        }

        var company = ListKeys.Company(stream);
        var option = ReturnOption(r);
        return [.. ListKeys.Lookup(company, ListKeys.Number(r.No), option), .. ListKeys.Lookup(VendorPartition(company, r.VendorId), ListKeys.Number(r.No), option)];
    }

    private static IReadOnlyList<ListIndexEntry> ToInvoiceEntries(StreamId stream, PurchaseReceiptState r)
    {
        if (!NotInvoiced(r).Any())
        {
            return [];
        }

        var company = ListKeys.Company(stream);
        var option = ReceiptOption(r);
        return [.. ListKeys.Lookup(company, ListKeys.Number(r.No), option), .. ListKeys.Lookup(VendorPartition(company, r.VendorId), ListKeys.Number(r.No), option)];
    }

    // --- records -----------------------------------------------------------------------------------------------------

    internal static async Task<StateRow?> RowAsync(ReadScope scope, StreamId stream, CancellationToken ct) =>
        await scope.State.GetStateAsync(scope.Tenant, stream, ct).ConfigureAwait(false);

    internal static string? Id(string id)
    {
        var text = Uri.UnescapeDataString(id ?? "");
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static CommandContext ReadContext(ReadScope scope) => new(scope.Tenant, scope.Company, new Actor("orders.read", ActorKind.System));

    private static async Task<RecordSnapshot?> ReadSetupAsync(ReadScope scope, string id, CancellationToken ct)
    {
        if (Id(id) is not { } group || !FinanceCodes.IsValid(group) || await RowAsync(scope, OrderStreams.PostingSetup(scope.Company, group), ct).ConfigureAwait(false) is not { State: OrderPostingSetupState s } row)
        {
            return null;
        }

        // A GRNI balance no receipt posted: the lines of the account that name no party (receipt lines name the vendor).
        var unreferenced = 0m;
        long? next = null;
        while (true)
        {
            var page = await scope.Explain.ExplainAsync(ReadContext(scope), new ExplainRequest(new BalanceTarget(s.GrniAccount), ExplainRequest.MaxEntriesLimit, next) { NameAccounts = false }, ct).ConfigureAwait(false);
            if (page is null)
            {
                break;
            }

            unreferenced += page.Entries.SelectMany(e => e.Lines).Where(l => l.Line.Party is null).Sum(l => l.Line.Amount.Amount);
            if (!page.Truncated || page.Entries.Count == 0)
            {
                break;
            }

            next = page.Entries[^1].Sequence;
        }

        IReadOnlyList<TypedError> warnings = unreferenced == 0m
            ? []
            :
            [
                new TypedError(
                    OrderErrors.UnreferencedBalance,
                    FormattableString.Invariant($"Account {s.GrniAccount} has {unreferenced} that no receipt posted."),
                    "grniAccount",
                    "grni-account-holds-receipts",
                    new SuggestedCommand(OrderRules.Name<PostPurchaseReceipt>(), "Bring the goods in with an opening receipt of their order."),
                    ErrorArgs.Of(("account", s.GrniAccount), ("balance", OrderRules.Number(unreferenced)))),
            ];
        return new RecordSnapshot(row.Stream, row.Version, new OrderPostingSetupView(s.ProductGroup, s.GrniAccount, s.ShippedNotInvoicedAccount, s.CogsAccount, s.PriceDifferenceAccount, warnings));
    }

    private static async Task<PurchaseOrderInvoicedRow?> InvoicedAsync(ReadScope scope, string orderNo, CancellationToken ct) =>
        (await RowAsync(scope, OrderStreams.PurchaseOrderInvoiced(scope.Company, orderNo), ct).ConfigureAwait(false))?.State as PurchaseOrderInvoicedRow;

    /// <summary>What returns that stand took per order line, from the order's receipts (O3).</summary>
    private static async Task<Dictionary<int, decimal>> ReturnedAsync(ReadScope scope, IReadOnlyList<string> receipts, CancellationToken ct)
    {
        var returned = new Dictionary<int, decimal>();
        foreach (var no in receipts.Distinct(StringComparer.Ordinal))
        {
            if ((await RowAsync(scope, OrderStreams.PurchaseReceipt(scope.Company, no), ct).ConfigureAwait(false))?.State is PurchaseReceiptState { ReversedOn: null } r)
            {
                foreach (var line in r.Lines.Where(l => l.Returned != 0m))
                {
                    returned[line.Line.OrderLineNo] = returned.GetValueOrDefault(line.Line.OrderLineNo) + line.Returned;
                }
            }
        }

        return returned;
    }

    private static async Task<RecordSnapshot?> ReadOrderAsync(ReadScope scope, string id, CancellationToken ct)
    {
        if (Id(id) is not { } no || await RowAsync(scope, OrderStreams.PurchaseOrder(scope.Company, no), ct).ConfigureAwait(false) is not { State: PurchaseOrderState o } row)
        {
            return null;
        }

        var invoiced = await InvoicedAsync(scope, o.No, ct).ConfigureAwait(false);
        var returned = await ReturnedAsync(scope, o.Receipts, ct).ConfigureAwait(false);
        var lines = o.Lines.Select(l => new PurchaseOrderLineView(
            l.Line.LineNo,
            l.Line.ItemNo,
            l.Line.LocationCode,
            l.Line.Description,
            l.Line.Quantity,
            l.Line.UnitPrice,
            l.Line.Amount,
            l.Line.ExpectedDate,
            l.Line.DimensionValues,
            l.Received,
            returned.GetValueOrDefault(l.Line.LineNo),
            invoiced?.Of(l.Line.LineNo) ?? 0m,
            o.Outstanding(l),
            l.ClosedQuantity,
            Status(l.Received, l.Line.Quantity - l.ClosedQuantity),
            l.Line.PriceRule)).ToArray();
        var versions = o.Versions.Select(v => new PurchaseOrderVersionView(
            v.Version,
            v.Command,
            v.Actor,
            v.NetTotal,
            [.. v.Lines.Select(l => new PurchaseOrderVersionLineView(l.LineNo, l.ItemNo, l.Quantity, l.UnitPrice, l.Amount, l.PriceRule))])).ToArray();
        return new RecordSnapshot(row.Stream, row.Version, new PurchaseOrderView(
            o.No,
            o.VendorId,
            o.OrderDate,
            o.Currency,
            o.LocationCode,
            o.ExpectedDate,
            o.VendorReference,
            o.Status,
            o.Version,
            o.IssuedVersion,
            o.ChangedSinceIssue,
            o.NetTotal,
            ReceiptStatus(o),
            InvoiceStatus(o, invoiced),
            lines,
            o.Receipts,
            versions,
            o.SourceRef));
    }

    private static async Task<RecordSnapshot?> ReadReceiptAsync(ReadScope scope, string id, CancellationToken ct)
    {
        if (Id(id) is not { } no || await RowAsync(scope, OrderStreams.PurchaseReceipt(scope.Company, no), ct).ConfigureAwait(false) is not { State: PurchaseReceiptState r } row)
        {
            return null;
        }

        var invoiceLines = await OrderOperationsReads.ReceiptInvoiceLinesAsync(scope, r, ct).ConfigureAwait(false);
        return new RecordSnapshot(row.Stream, row.Version, new PurchaseReceiptView(
            r.No,
            r.OrderNo,
            r.VendorId,
            r.PostingDate,
            r.VendorDeliveryNote,
            r.Opening,
            r.Currency,
            r.ReversedOn is null ? "posted" : "reversed",
            r.ReversedOn,
            [.. r.Lines.Select(l => new PurchaseReceiptLineView(
                l.Line.LineNo,
                l.Line.OrderLineNo,
                l.Line.ItemNo,
                l.Line.LocationCode,
                l.Line.Bin,
                l.Line.Lot,
                l.Line.Quantity,
                l.Returned,
                l.Line.UnitPrice,
                l.Line.Value,
                l.NotInvoicedQuantity,
                l.NotInvoicedValue,
                [.. l.Takes.Select(t => t.InvoiceNo).Distinct(StringComparer.Ordinal)]))],
            invoiceLines.Count > 0,
            invoiceLines));
    }

    // --- lists -------------------------------------------------------------------------------------------------------

    internal static DateOnly? Date(string? text) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private static Guid? Vendor(string? text) => Guid.TryParse(text, out var id) ? id : null;

    private static async Task<QueryPage> OrderListAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var status = request.Filters.GetValueOrDefault("status");
        var vendorText = request.Filters.GetValueOrDefault("vendorId");
        var vendor = Vendor(vendorText);
        var item = request.Filters.GetValueOrDefault("itemNo");
        if (vendorText is not null && vendor is null)
        {
            return new QueryPage([], null);
        }

        var names = PartyNames.Vendors(scope);
        var page = await PartyNames.PageAsync<PurchaseOrderState>(
            scope,
            request,
            OrderIndex,
            "orderDate",
            names,
            o => o.VendorId,
            o => [o.No],
            o => (vendor is null || o.VendorId == vendor) && (status is null || Wire(o.Status) == status) && (item is null || o.Lines.Any(l => l.Line.ItemNo == item)),
            false,
            ct,
            ("item", item),
            ("vendor", vendor?.ToString("D")),
            ("status", status)).ConfigureAwait(false);
        var invoiced = new Dictionary<string, PurchaseOrderInvoicedRow?>(StringComparer.Ordinal);
        foreach (var o in page.Rows.Select(r => (PurchaseOrderState)r.State))
        {
            invoiced[o.No] = await InvoicedAsync(scope, o.No, ct).ConfigureAwait(false);
        }

        return page.ToQueryPage(r =>
        {
            var o = (PurchaseOrderState)r.State;
            return new PurchaseOrderListRow(o.No, o.No, o.OrderDate, names.Name(o.VendorId), o.Currency, o.NetTotal, o.Status, ReceiptStatus(o), InvoiceStatus(o, invoiced[o.No]), o.ChangedSinceIssue, o.VendorId, item);
        });
    }

    private static async Task<QueryPage> ReceiptListAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var vendorText = request.Filters.GetValueOrDefault("vendorId");
        var vendor = Vendor(vendorText);
        var order = request.Filters.GetValueOrDefault("orderNo");
        var reversed = request.Filters.GetValueOrDefault("reversed");
        if (vendorText is not null && vendor is null)
        {
            return new QueryPage([], null);
        }

        var names = PartyNames.Vendors(scope);
        var page = await PartyNames.PageAsync<PurchaseReceiptState>(
            scope,
            request,
            ReceiptIndex,
            "postingDate",
            names,
            s => s.VendorId,
            s => [s.No, s.OrderNo],
            s => (vendor is null || s.VendorId == vendor) && (order is null || s.OrderNo == order) && (reversed is null || ListPaging.FilterText(s.ReversedOn is not null) == reversed),
            reversed is not null,
            ct,
            ("order", order),
            ("vendor", vendor?.ToString("D"))).ConfigureAwait(false);
        return page.ToQueryPage(r =>
        {
            var s = (PurchaseReceiptState)r.State;
            return new PurchaseReceiptListRow(s.No, s.No, s.OrderNo, names.Name(s.VendorId), s.PostingDate, s.Opening, s.ReversedOn is not null, s.VendorId);
        });
    }

    /// <summary>
    /// A page of a per-line list: the index holds one entry per line of a state, so the line is read back from the sort
    /// key (its last part). Reads the partition in batches until the page is full, the range ends or the scan budget is
    /// spent; the cursor is the list index cursor of the last row read.
    /// </summary>
    internal static async Task<QueryPage> LinePageAsync(
        ReadScope scope, QueryRequest request, string index, string partition, string? high, Func<StateRow, int, bool>? keep, Func<StateRow, int, object> row, CancellationToken ct)
    {
        var after = request.After is not null ? ListIndexCursor.Decode(request.After) : null;
        var batch = keep is null ? request.Limit + 1 : Math.Max(ListIndexReads.ScanBatch, request.Limit + 1);
        var kept = new List<(ListIndexRow Row, int Line)>();
        var ended = false;
        var read = 0;
        while (!ended && kept.Count <= request.Limit && read < ListIndexReads.ScanBudget)
        {
            var page = await scope.State.ListIndexAsync(scope.Tenant, new ListIndexRead(index, partition, batch) { After = after }, ct).ConfigureAwait(false);
            read += page.Count;
            ended = page.Count < batch;
            foreach (var entry in page)
            {
                if (high is not null && ListIndexOrder.Compare(entry.SortKey, high) >= 0)
                {
                    ended = true;
                    break;
                }

                after = entry.Cursor;
                var line = int.Parse(entry.SortKey.Split(ListKeys.Separator)[^1], CultureInfo.InvariantCulture);
                if (keep is null || keep(entry.Row, line))
                {
                    kept.Add((entry, line));
                    if (kept.Count > request.Limit)
                    {
                        break;
                    }
                }
            }
        }

        var rows = kept.Take(request.Limit).ToArray();
        var next = kept.Count > request.Limit ? rows[^1].Row.Cursor.Encode() : !ended && after is not null ? after.Encode() : null;
        return new QueryPage([.. rows.Select(r => row(r.Row.Row, r.Line))], next);
    }

    private static Task<QueryPage> OpenLinesAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var company = ListKeys.Company(scope.Company);
        var vendorText = request.Filters.GetValueOrDefault("vendorId");
        var vendor = Vendor(vendorText);
        var item = request.Filters.GetValueOrDefault("itemNo");
        var location = request.Filters.GetValueOrDefault("locationCode");
        var expectedTo = Date(request.Filters.GetValueOrDefault("expectedTo"));
        if (vendorText is not null && vendor is null)
        {
            return Task.FromResult(new QueryPage([], null));
        }

        var partition = item is not null ? ListKeys.Filter(company, "item", item)
            : location is not null ? ListKeys.Filter(company, "location", location)
            : vendor is { } v ? VendorPartition(company, v)
            : company;
        var filters = (item is null ? 0 : 1) + (location is null ? 0 : 1) + (vendor is null ? 0 : 1);
        Func<StateRow, int, bool>? keep = filters > 1
            ? (r, n) => r.State is PurchaseOrderState o && o.Line(n) is { } l
                && (vendor is null || o.VendorId == vendor)
                && (item is null || l.Line.ItemNo == item)
                && (location is null || l.Line.LocationCode == location)
            : null;
        var high = expectedTo is { } t ? ListKeys.RangeEnd(ListKeys.Date(t)) : null;
        return LinePageAsync(scope, request, OpenLineIndex, partition, high, keep, (r, n) =>
        {
            var o = (PurchaseOrderState)r.State;
            var l = o.Line(n)!;
            return new OpenPurchaseOrderLineRow(
                o.No + ":" + n.ToString(CultureInfo.InvariantCulture),
                o.No,
                n,
                o.VendorId,
                l.Line.ItemNo,
                l.Line.Description,
                l.Line.LocationCode,
                Expected(o, l),
                l.Line.Quantity,
                l.Received,
                o.Outstanding(l));
        }, ct);
    }

    /// <summary>
    /// <c>purchase.received-not-invoiced</c>: the receipt lines not invoiced, then the return lines not credited (O3), signed
    /// negative, so the rows sum to −GRNI per vendor and in total. The cursor of the second part carries a prefix.
    /// </summary>
    private static async Task<QueryPage> NotInvoicedAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        if (request.After is { } after && after.StartsWith(ReturnCursor, StringComparison.Ordinal))
        {
            return Returns(await ReturnsNotCreditedAsync(scope, request with { After = after.Length == ReturnCursor.Length ? null : after[ReturnCursor.Length..] }, ct).ConfigureAwait(false));
        }

        var receipts = await ReceiptsNotInvoicedAsync(scope, request, ct).ConfigureAwait(false);
        if (receipts.Next is not null)
        {
            return receipts;
        }

        var room = request.Limit - receipts.Rows.Count;
        if (room <= 0)
        {
            return receipts with { Next = ReturnCursor };
        }

        var returns = Returns(await ReturnsNotCreditedAsync(scope, request with { After = null, Limit = room }, ct).ConfigureAwait(false));
        return new QueryPage([.. receipts.Rows, .. returns.Rows], returns.Next);

        static QueryPage Returns(QueryPage page) => page with { Next = page.Next is null ? null : ReturnCursor + page.Next };
    }

    private static Task<QueryPage> ReturnsNotCreditedAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var company = ListKeys.Company(scope.Company);
        var vendorText = request.Filters.GetValueOrDefault("vendorId");
        var vendor = Vendor(vendorText);
        var receipt = request.Filters.GetValueOrDefault("receiptNo");
        var order = request.Filters.GetValueOrDefault("orderNo");
        if (vendorText is not null && vendor is null)
        {
            return Task.FromResult(new QueryPage([], null));
        }

        var partition = receipt is not null ? ListKeys.Filter(company, "receipt", receipt)
            : order is not null ? ListKeys.Filter(company, "order", order)
            : vendor is { } v ? VendorPartition(company, v)
            : company;
        var filters = (receipt is null ? 0 : 1) + (order is null ? 0 : 1) + (vendor is null ? 0 : 1);
        Func<StateRow, int, bool>? keep = filters > 1 || order is not null || receipt is not null
            ? (r, n) => r.State is PurchaseReturnState s && s.Line(n) is { } l && (vendor is null || s.VendorId == vendor) && (order is null || l.Line.OrderNo == order)
                && (receipt is null || l.Line.ReceiptNo == receipt)
            : null;
        return LinePageAsync(scope, request, ReturnNotCreditedIndex, partition, null, keep, (r, n) =>
        {
            var s = (PurchaseReturnState)r.State;
            var l = s.Line(n)!;
            return new ReceivedNotInvoicedRow(
                s.No + ":" + n.ToString(CultureInfo.InvariantCulture),
                s.VendorId,
                l.Line.ReceiptNo,
                l.Line.ReceiptLineNo,
                l.Line.OrderNo,
                s.PostingDate,
                l.Line.ItemNo,
                l.Line.LocationCode,
                -l.NotCreditedQuantity,
                -l.NotCreditedValue,
                l.Line.UnitPrice,
                l.Line.Currency,
                s.No);
        }, ct);
    }

    private static Task<QueryPage> ReceiptsNotInvoicedAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var company = ListKeys.Company(scope.Company);
        var vendorText = request.Filters.GetValueOrDefault("vendorId");
        var vendor = Vendor(vendorText);
        var receipt = request.Filters.GetValueOrDefault("receiptNo");
        var order = request.Filters.GetValueOrDefault("orderNo");
        if (vendorText is not null && vendor is null)
        {
            return Task.FromResult(new QueryPage([], null));
        }

        var partition = receipt is not null ? ListKeys.Filter(company, "receipt", receipt)
            : order is not null ? ListKeys.Filter(company, "order", order)
            : vendor is { } v ? VendorPartition(company, v)
            : company;
        var filters = (receipt is null ? 0 : 1) + (order is null ? 0 : 1) + (vendor is null ? 0 : 1);
        Func<StateRow, int, bool>? keep = filters > 1
            ? (r, _) => r.State is PurchaseReceiptState s && (vendor is null || s.VendorId == vendor) && (order is null || s.OrderNo == order)
            : null;
        return LinePageAsync(scope, request, NotInvoicedIndex, partition, null, keep, (r, n) =>
        {
            var s = (PurchaseReceiptState)r.State;
            var l = s.Line(n)!;
            return new ReceivedNotInvoicedRow(
                s.No + ":" + n.ToString(CultureInfo.InvariantCulture),
                s.VendorId,
                s.No,
                n,
                s.OrderNo,
                s.PostingDate,
                l.Line.ItemNo,
                l.Line.LocationCode,
                l.NotInvoicedQuantity,
                l.NotInvoicedValue,
                l.Line.UnitPrice,
                l.Line.Currency,
                ProductionOrderNo: l.Line.ProductionOrderNo,
                OperationNo: l.Line.OperationNo);
        }, ct);
    }

    // --- lookups -----------------------------------------------------------------------------------------------------

    private static async Task<IReadOnlyList<LookupOption>> OrderLinesAsync(ReadScope scope, LookupRequest request, CancellationToken ct)
    {
        var no = request.Filters.GetValueOrDefault("orderNo");
        if (string.IsNullOrWhiteSpace(no) || await RowAsync(scope, OrderStreams.PurchaseOrder(scope.Company, no), ct).ConfigureAwait(false) is not { State: PurchaseOrderState o })
        {
            return [];
        }

        return LookupDefinition.Match(
            o.Lines.Where(l => o.Outstanding(l) > 0m).Select(l => new LookupOption(
                l.Line.LineNo.ToString(CultureInfo.InvariantCulture),
                $"{l.Line.ItemNo} {l.Line.Description}",
                $"{OrderRules.Number(o.Outstanding(l))} {l.Line.LocationCode}")),
            request.Text,
            request.Limit);
    }

    private static Task<IReadOnlyList<LookupOption>> ToInvoiceOfVendorAsync(ReadScope scope, LookupRequest request, CancellationToken ct)
    {
        var company = ListKeys.Company(scope.Company);
        var vendor = Vendor(request.Filters.GetValueOrDefault("vendorId"));
        return vendor is { } v
            ? ToInvoiceAsync(scope, VendorPartition(company, v), request.Text, request.Limit, ct)
            : Task.FromResult<IReadOnlyList<LookupOption>>([]);
    }

    private static async Task<IReadOnlyList<LookupOption>> ToInvoiceAsync(ReadScope scope, string partition, string text, int limit, CancellationToken ct) =>
        [.. (await scope.LookupRowsAsync(
                ToInvoiceLookupIndex,
                partition,
                text,
                limit,
                r => ReceiptOption((PurchaseReceiptState)r.State),
                r => ListKeys.Number(((PurchaseReceiptState)r.State).No),
                ct).ConfigureAwait(false))
            .Select(r => r.Option)];

    private static Task<IReadOnlyList<LookupOption>> ToCreditOfVendorAsync(ReadScope scope, LookupRequest request, CancellationToken ct)
    {
        var company = ListKeys.Company(scope.Company);
        var vendor = Vendor(request.Filters.GetValueOrDefault("vendorId"));
        return vendor is { } v
            ? ToCreditAsync(scope, VendorPartition(company, v), request.Text, request.Limit, ct)
            : Task.FromResult<IReadOnlyList<LookupOption>>([]);
    }

    private static async Task<IReadOnlyList<LookupOption>> ToCreditAsync(ReadScope scope, string partition, string text, int limit, CancellationToken ct) =>
        [.. (await scope.LookupRowsAsync(
                ReturnToCreditLookupIndex,
                partition,
                text,
                limit,
                r => ReturnOption((PurchaseReturnState)r.State),
                r => ListKeys.Number(((PurchaseReturnState)r.State).No),
                ct).ConfigureAwait(false))
            .Select(r => r.Option)];

    private static async Task<IReadOnlyList<LookupOption>> ReturnLinesAsync(ReadScope scope, LookupRequest request, CancellationToken ct)
    {
        var no = request.Filters.GetValueOrDefault("returnShipmentNo");
        if (string.IsNullOrWhiteSpace(no) || await RowAsync(scope, OrderStreams.PurchaseReturn(scope.Company, no), ct).ConfigureAwait(false) is not { State: PurchaseReturnState r })
        {
            return [];
        }

        return LookupDefinition.Match(
            NotCredited(r).Select(l => new LookupOption(
                l.Line.LineNo.ToString(CultureInfo.InvariantCulture),
                $"{l.Line.ItemNo} {OrderRules.Number(l.NotCreditedQuantity)}",
                $"{OrderRules.Number(l.Line.UnitPrice)} {l.Line.Currency}")),
            request.Text,
            request.Limit);
    }

    private static async Task<IReadOnlyList<LookupOption>> ReceiptLinesAsync(ReadScope scope, LookupRequest request, CancellationToken ct)
    {
        var no = request.Filters.GetValueOrDefault("receiptNo");
        if (string.IsNullOrWhiteSpace(no) || await RowAsync(scope, OrderStreams.PurchaseReceipt(scope.Company, no), ct).ConfigureAwait(false) is not { State: PurchaseReceiptState r })
        {
            return [];
        }

        return LookupDefinition.Match(
            NotInvoiced(r).Select(l => new LookupOption(
                l.Line.LineNo.ToString(CultureInfo.InvariantCulture),
                $"{l.Line.ItemNo} {OrderRules.Number(l.NotInvoicedQuantity)}",
                $"{OrderRules.Number(l.Line.UnitPrice)} {l.Line.Currency}")),
            request.Text,
            request.Limit);
    }
}
