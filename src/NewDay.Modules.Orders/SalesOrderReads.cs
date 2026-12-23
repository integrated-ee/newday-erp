using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Orders;

/// <summary>One line of the sales order record.</summary>
/// <param name="LineNo">The line number.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Description">The description.</param>
/// <param name="Quantity">The quantity ordered.</param>
/// <param name="UnitPrice">The unit price in the order currency.</param>
/// <param name="Amount">The line amount.</param>
/// <param name="TaxCategory">The tax category the line names, or null.</param>
/// <param name="Dimensions">The dimension values.</param>
/// <param name="Shipped">The quantity shipped, net of reversed shipments.</param>
/// <param name="Returned">The quantity the customer returned (O3); a return does not reopen the line.</param>
/// <param name="Invoiced">The quantity invoiced, net of credit memos.</param>
/// <param name="Outstanding">The quantity still to ship.</param>
/// <param name="ClosedQuantity">The quantity no longer to ship because the order was closed.</param>
/// <param name="ShipmentStatus">How much is shipped.</param>
/// <param name="PriceRule">The bound price rule provider that priced the line, or null (docs/specs/price-rules.md decision 9).</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SalesOrderLineView(
    [Label("en", "Line"), Label("et", "Rida")] int LineNo,
    [Label("en", "Item no."), Label("et", "Kauba nr")] string ItemNo,
    [Label("en", "Location"), Label("et", "Ladu")] string LocationCode,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Unit price"), Label("et", "Ühiku hind"), Scale(6)] decimal UnitPrice,
    [Label("en", "Amount"), Label("et", "Summa"), Money] decimal Amount,
    [Label("en", "Tax category"), Label("et", "Maksukategooria")] string? TaxCategory,
    [Label("en", "Dimensions"), Label("et", "Dimensioonid")] IReadOnlyList<DimensionValueRef>? Dimensions,
    [Label("en", "Shipped"), Label("et", "Lähetatud"), Scale(6)] decimal Shipped,
    [Label("en", "Returned"), Label("et", "Tagastatud"), Scale(6)] decimal Returned,
    [Label("en", "Invoiced"), Label("et", "Arveldatud"), Scale(6)] decimal Invoiced,
    [Label("en", "Outstanding"), Label("et", "Lähetamata"), Scale(6)] decimal Outstanding,
    [Label("en", "Closed quantity"), Label("et", "Suletud kogus"), Scale(6)] decimal ClosedQuantity,
    [Label("en", "Shipment status"), Label("et", "Lähetuse olek")] FulfilmentStatus ShipmentStatus,
    [Label("en", "Price rule"), Label("et", "Hinnareegel"), Hidden] string? PriceRule = null);

/// <summary>One line of a sales order version.</summary>
/// <param name="LineNo">The line number.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="Quantity">The quantity.</param>
/// <param name="UnitPrice">The unit price.</param>
/// <param name="Amount">The amount.</param>
/// <param name="PriceRule">The bound price rule provider that priced the line, or null (docs/specs/price-rules.md decision 9).</param>
public sealed record SalesOrderVersionLineView(
    [Label("en", "Line"), Label("et", "Rida")] int LineNo,
    [Label("en", "Item no."), Label("et", "Kauba nr")] string ItemNo,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Unit price"), Label("et", "Ühiku hind"), Scale(6)] decimal UnitPrice,
    [Label("en", "Amount"), Label("et", "Summa"), Money] decimal Amount,
    [Label("en", "Price rule"), Label("et", "Hinnareegel"), Hidden] string? PriceRule = null);

/// <summary>One version of a sales order: the command that made it, who, the total and the lines.</summary>
/// <param name="Version">The version.</param>
/// <param name="Command">The command's contract name.</param>
/// <param name="Actor">Who ran it.</param>
/// <param name="NetTotal">The order total after it.</param>
/// <param name="Lines">The lines after it.</param>
public sealed record SalesOrderVersionView(
    [Label("en", "Version"), Label("et", "Versioon")] long Version,
    [Label("en", "Command"), Label("et", "Käsk")] string Command,
    [Label("en", "By"), Label("et", "Tegija")] Actor Actor,
    [Label("en", "Net total"), Label("et", "Netosumma"), Money] decimal NetTotal,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<SalesOrderVersionLineView> Lines);

/// <summary>The sales order record.</summary>
/// <param name="No">The number.</param>
/// <param name="CustomerId">The customer.</param>
/// <param name="OrderDate">The order date.</param>
/// <param name="Currency">The currency.</param>
/// <param name="LocationCode">The default location.</param>
/// <param name="RequestedDate">The requested date, or null.</param>
/// <param name="CustomerReference">The customer's reference, or null.</param>
/// <param name="Status">The status.</param>
/// <param name="Version">The order's version.</param>
/// <param name="ReleasedVersion">The version last released, or null.</param>
/// <param name="ChangedSinceRelease">True when changed after it was last released.</param>
/// <param name="NetTotal">The net total.</param>
/// <param name="ShipmentStatus">How much is shipped.</param>
/// <param name="InvoiceStatus">How much is invoiced, against the ordered quantity less the closed quantity.</param>
/// <param name="Lines">The lines.</param>
/// <param name="Shipments">The shipments posted for it.</param>
/// <param name="Invoices">The invoices that invoice its shipments and stand.</param>
/// <param name="Versions">Every version.</param>
/// <param name="Cancellable">True while <c>sales.cancel-order</c> is allowed: a draft, or a released order that never shipped.</param>
[Label("en", "Sales order"), Label("et", "Müügitellimus")]
public sealed record SalesOrderView(
    [Label("en", "No."), Label("et", "Nr")] string No,
    [Label("en", "Customer"), Label("et", "Klient"), Reference(SalesReadNames.Customer)] Guid CustomerId,
    [Label("en", "Order date"), Label("et", "Tellimuse kuupäev")] DateOnly OrderDate,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Location"), Label("et", "Ladu")] string LocationCode,
    [Label("en", "Requested date"), Label("et", "Soovitud kuupäev")] DateOnly? RequestedDate,
    [Label("en", "Customer reference"), Label("et", "Kliendi viide")] string? CustomerReference,
    [Label("en", "Status"), Label("et", "Olek")] SalesOrderStatus Status,
    [Label("en", "Version"), Label("et", "Versioon")] long Version,
    [Label("en", "Released version"), Label("et", "Kinnitatud versioon")] long? ReleasedVersion,
    [Label("en", "Changed since released"), Label("et", "Muudetud pärast kinnitamist")] bool ChangedSinceRelease,
    [Label("en", "Net total"), Label("et", "Netosumma"), Money] decimal NetTotal,
    [Label("en", "Shipment status"), Label("et", "Lähetuse olek")] FulfilmentStatus ShipmentStatus,
    [Label("en", "Invoice status"), Label("et", "Arvelduse olek")] OrderInvoiceStatus InvoiceStatus,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<SalesOrderLineView> Lines,
    [Label("en", "Shipments"), Label("et", "Lähetused")] IReadOnlyList<string> Shipments,
    [Label("en", "Invoices"), Label("et", "Arved")] IReadOnlyList<string> Invoices,
    [Label("en", "Versions"), Label("et", "Versioonid")] IReadOnlyList<SalesOrderVersionView> Versions,
    [Label("en", "Can be cancelled"), Label("et", "Saab tühistada")] bool Cancellable = false);

/// <summary>One line of the sales shipment record.</summary>
/// <param name="LineNo">The shipment line number.</param>
/// <param name="OrderLineNo">The order line.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Bin">The bin, or null.</param>
/// <param name="Lot">The lot, or null.</param>
/// <param name="Quantity">The quantity shipped.</param>
/// <param name="Returned">The quantity the customer returned by returns that stand (O3).</param>
/// <param name="UnitPrice">The order line's unit price in the order currency.</param>
/// <param name="Value">The cost taken out of stock, in the accounting currency.</param>
/// <param name="NotInvoicedQuantity">The quantity not yet invoiced.</param>
/// <param name="NotInvoicedValue">The value not yet moved from SNI to COGS.</param>
/// <param name="Invoices">The invoices that took from the line and stand.</param>
public sealed record SalesShipmentLineView(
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

/// <summary>The sales shipment record.</summary>
/// <param name="No">The number.</param>
/// <param name="OrderNo">The order.</param>
/// <param name="CustomerId">The customer.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="Currency">The order currency.</param>
/// <param name="Status">posted or reversed.</param>
/// <param name="ReversedOn">The reversal's date, or null.</param>
/// <param name="Lines">The lines.</param>
/// <param name="CanInvoice">True while a line is not invoiced and the shipment stands (offers Invoice).</param>
/// <param name="InvoiceLines">The not-invoiced lines as sales invoice lines (Invoice prefills them).</param>
[Label("en", "Shipment"), Label("et", "Lähetus")]
public sealed record SalesShipmentView(
    [Label("en", "No."), Label("et", "Nr")] string No,
    [Label("en", "Order no."), Label("et", "Tellimuse nr"), Reference(OrderReadNames.SalesOrder)] string OrderNo,
    [Label("en", "Customer"), Label("et", "Klient"), Reference(SalesReadNames.Customer)] Guid CustomerId,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Status"), Label("et", "Olek"), Option("posted", "en", "Posted"), Option("posted", "et", "Konteeritud"), Option("reversed", "en", "Reversed"), Option("reversed", "et", "Tühistatud")] string Status,
    [Label("en", "Reversed on"), Label("et", "Tühistatud")] DateOnly? ReversedOn,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<SalesShipmentLineView> Lines,
    [Hidden] bool CanInvoice,
    [Hidden] IReadOnlyList<SalesLine> InvoiceLines);

/// <summary>One sales order of the order list.</summary>
/// <param name="Id">The number.</param>
/// <param name="No">The number.</param>
/// <param name="OrderDate">The order date.</param>
/// <param name="CustomerId">The customer.</param>
/// <param name="Currency">The currency.</param>
/// <param name="NetTotal">The net total.</param>
/// <param name="Status">The status.</param>
/// <param name="ShipmentStatus">How much is shipped.</param>
/// <param name="InvoiceStatus">How much is invoiced.</param>
/// <param name="ChangedSinceRelease">True when changed after it was last released.</param>
/// <param name="ItemNo">Filter only: an item on the order.</param>
/// <param name="CustomerName">The customer's name, read when the page is read.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SalesOrderListRow(
    [Hidden] string Id,
    [Label("en", "No."), Label("et", "Nr"), RecordLink, Searchable] string No,
    [Label("en", "Order date"), Label("et", "Tellimuse kuupäev"), Sortable(SortOrder.Descending), RangeFilter] DateOnly OrderDate,
    [Label("en", "Customer"), Label("et", "Klient"), Searchable] string CustomerName,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Net total"), Label("et", "Netosumma"), Money] decimal NetTotal,
    [Label("en", "Status"), Label("et", "Olek"), Filter, Option("draft", "en", "Draft"), Option("draft", "et", "Mustand"), Option("released", "en", "Released"), Option("released", "et", "Kinnitatud"), Option("cancelled", "en", "Cancelled"), Option("cancelled", "et", "Tühistatud"), Option("closed", "en", "Closed"), Option("closed", "et", "Suletud")] SalesOrderStatus Status,
    [Label("en", "Shipped"), Label("et", "Lähetatud"), Option("none", "en", "None"), Option("none", "et", "Puudub"), Option("partial", "en", "Partial"), Option("partial", "et", "Osaliselt"), Option("full", "en", "Full"), Option("full", "et", "Täielikult")] FulfilmentStatus ShipmentStatus,
    [Label("en", "Invoiced"), Label("et", "Arveldatud"), Option("none", "en", "None"), Option("none", "et", "Puudub"), Option("partial", "en", "Partial"), Option("partial", "et", "Osaliselt"), Option("invoiced", "en", "Invoiced"), Option("invoiced", "et", "Arveldatud")] OrderInvoiceStatus InvoiceStatus,
    [Label("en", "Changed since released"), Label("et", "Muudetud pärast kinnitamist")] bool ChangedSinceRelease,
    [Hidden, Label("en", "Customer"), Label("et", "Klient"), Filter(Lookup = SalesReadNames.Customer)] Guid CustomerId,
    [Hidden, Label("en", "Item"), Label("et", "Kaup"), Filter(Lookup = InventoryReadNames.Item)] string? ItemNo = null);

/// <summary>One line of a released sales order still to ship.</summary>
/// <param name="Id">The order and line.</param>
/// <param name="OrderNo">The order.</param>
/// <param name="LineNo">The order line.</param>
/// <param name="CustomerId">The customer.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="Description">The description.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="RequestedDate">The requested date, or null.</param>
/// <param name="Quantity">The quantity ordered.</param>
/// <param name="Shipped">The quantity shipped.</param>
/// <param name="Outstanding">The quantity still to ship.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record OpenSalesOrderLineRow(
    [Hidden] string Id,
    [Label("en", "Order no."), Label("et", "Tellimuse nr"), Reference(OrderReadNames.SalesOrder)] string OrderNo,
    [Label("en", "Line"), Label("et", "Rida")] int LineNo,
    [Label("en", "Customer"), Label("et", "Klient"), Filter, Reference(SalesReadNames.Customer)] Guid CustomerId,
    [Label("en", "Item no."), Label("et", "Kauba nr"), Filter] string ItemNo,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Location"), Label("et", "Ladu"), Filter] string LocationCode,
    [Label("en", "Requested date"), Label("et", "Soovitud kuupäev")] DateOnly? RequestedDate,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Shipped"), Label("et", "Lähetatud"), Scale(6)] decimal Shipped,
    [Label("en", "Outstanding"), Label("et", "Lähetamata"), Scale(6)] decimal Outstanding);

/// <summary>One shipment line not yet invoiced: what SNI holds for it.</summary>
/// <param name="Id">The shipment and line.</param>
/// <param name="CustomerId">The customer.</param>
/// <param name="ShipmentNo">The shipment.</param>
/// <param name="ShipmentLineNo">The shipment line.</param>
/// <param name="OrderNo">The order.</param>
/// <param name="PostingDate">The shipment's posting date.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Quantity">The quantity not yet invoiced.</param>
/// <param name="Value">The value not yet moved from SNI, in the accounting currency.</param>
/// <param name="UnitPrice">The order line's unit price in the order currency.</param>
/// <param name="Currency">The order currency.</param>
public sealed record ShippedNotInvoicedRow(
    [Hidden] string Id,
    [Label("en", "Customer"), Label("et", "Klient"), Filter, Reference(SalesReadNames.Customer)] Guid CustomerId,
    [Label("en", "Shipment no."), Label("et", "Lähetuse nr"), Filter, Reference(OrderReadNames.SalesShipment)] string ShipmentNo,
    [Label("en", "Line"), Label("et", "Rida")] int ShipmentLineNo,
    [Label("en", "Order no."), Label("et", "Tellimuse nr"), Filter, Reference(OrderReadNames.SalesOrder)] string OrderNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Item no."), Label("et", "Kauba nr")] string ItemNo,
    [Label("en", "Location"), Label("et", "Ladu")] string LocationCode,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Value"), Label("et", "Väärtus"), Money] decimal Value,
    [Label("en", "Unit price"), Label("et", "Ühiku hind"), Scale(6)] decimal UnitPrice,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency);

/// <summary>One sales shipment of the shipment list.</summary>
/// <param name="Id">The number.</param>
/// <param name="No">The number.</param>
/// <param name="OrderNo">The order.</param>
/// <param name="CustomerId">The customer.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="Reversed">True when reversed.</param>
/// <param name="CustomerName">The customer's name, read when the page is read.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SalesShipmentListRow(
    [Hidden] string Id,
    [Label("en", "No."), Label("et", "Nr"), RecordLink, Searchable] string No,
    [Label("en", "Sales order"), Label("et", "Müügitellimus"), Filter(Lookup = OrderReadNames.SalesOrder), Searchable] string OrderNo,
    [Label("en", "Customer"), Label("et", "Klient"), Searchable] string CustomerName,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev"), Sortable(SortOrder.Descending), RangeFilter] DateOnly PostingDate,
    [Label("en", "Reversed"), Label("et", "Tühistatud"), Filter] bool Reversed,
    [Hidden, Label("en", "Customer"), Label("et", "Klient"), Filter(Lookup = SalesReadNames.Customer)] Guid CustomerId);

/// <summary>
/// The availability of an item at a location (docs/specs/orders.md, "Availability (O2, read only)"): nothing is
/// reserved; the first shipment takes the stock.
/// </summary>
/// <param name="Id">The item and location.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="OnHand">The quantity on hand.</param>
/// <param name="OnSalesOrders">Outstanding on draft and released sales orders.</param>
/// <param name="OnPurchaseOrders">Outstanding on issued purchase orders.</param>
/// <param name="Available">On hand less on sales orders; negative is a shortage.</param>
/// <param name="Projected">Available plus on purchase orders.</param>
/// <param name="ReservedForProduction">On hand reserved for production orders (docs/specs/manufacturing.md O-M4).</param>
public sealed record ItemAvailabilityRow(
    [Hidden] string Id,
    [Label("en", "Item no."), Label("et", "Kauba nr"), Filter, Reference(InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Location"), Label("et", "Ladu"), Filter, Reference(InventoryReadNames.Location)] string LocationCode,
    [Label("en", "On hand"), Label("et", "Laos"), Scale(6)] decimal OnHand,
    [Label("en", "On sales orders"), Label("et", "Müügitellimustel"), Scale(6)] decimal OnSalesOrders,
    [Label("en", "On purchase orders"), Label("et", "Ostutellimustel"), Scale(6)] decimal OnPurchaseOrders,
    [Label("en", "Available"), Label("et", "Saadaval"), Scale(6)] decimal Available,
    [Label("en", "Projected"), Label("et", "Prognoos"), Scale(6)] decimal Projected,
    [Label("en", "Reserved for production"), Label("et", "Tootmiseks reserveeritud"), Scale(6)] decimal ReservedForProduction = 0m);

/// <summary>The sales side of the orders module's read surface: records, lists, lookups and availability.</summary>
internal static class SalesOrderReads
{
    private const string OrderIndex = "orders.sales-order-list";
    private const string OrderLookupIndex = "orders.sales-order-lookup";

    /// <summary>Version 2 (list-usability-2 section 7, #327): word keys folded (marks off), so a search without accents is a prefix read.</summary>
    private const int OrderLookupVersion = 2;
    private const string OpenLineIndex = "orders.sales-open-order-lines";
    private const string ShipmentIndex = "orders.sales-shipment-list";
    private const string ShipmentLookupIndex = "orders.sales-shipment-lookup";

    /// <summary>Version 2 (list-usability-2 section 7, #327): word keys folded (marks off), so a search without accents is a prefix read.</summary>
    private const int ShipmentLookupVersion = 2;
    private const string NotInvoicedIndex = "orders.shipped-not-invoiced";
    private const string ToInvoiceLookupIndex = "orders.shipment-to-invoice";

    /// <summary>Version 2 (list-usability-2 section 7, #327): word keys folded (marks off), so a search without accents is a prefix read.</summary>
    private const int ToInvoiceLookupVersion = 2;
    private const string StockIndex = "orders.availability-stock";
    private const string SalesLineIndex = "orders.availability-sales";
    private const string PurchaseLineIndex = "orders.availability-purchase";

    internal static IModuleBuilder Register(IModuleBuilder builder) => builder
        .ListIndex<SalesOrderState>(OrderIndex, OrderStreams.SalesOrderCategory, OrderEntries)
        .ListIndex<SalesOrderState>(OrderLookupIndex, OrderLookupVersion, OrderStreams.SalesOrderCategory, (s, o) => ListKeys.Lookup(ListKeys.Company(s), ListKeys.Number(o.No), OrderOption(o)))
        .ListIndex<SalesOrderState>(OpenLineIndex, OrderStreams.SalesOrderCategory, OpenLineEntries)
        .ListIndex<SalesOrderState>(OrderStreams.SalesOpenItemLineIndex, OrderStreams.SalesOrderCategory, OpenItemLineEntries)
        .ListIndex<SalesShipmentState>(ShipmentIndex, OrderStreams.SalesShipmentCategory, ShipmentEntries)
        .ListIndex<SalesShipmentState>(ShipmentLookupIndex, ShipmentLookupVersion, OrderStreams.SalesShipmentCategory, (s, r) => ListKeys.Lookup(ListKeys.Company(s), ListKeys.Number(r.No), ShipmentOption(r)))
        .ListIndex<SalesShipmentState>(NotInvoicedIndex, OrderStreams.SalesShipmentCategory, NotInvoicedEntries)
        .ListIndex<SalesShipmentState>(ToInvoiceLookupIndex, ToInvoiceLookupVersion, OrderStreams.SalesShipmentCategory, ToInvoiceEntries)
        .ListIndex<StockState>(StockIndex, InventoryStreams.StockCategory, StockEntries)
        .ListIndex<SalesOrderState>(SalesLineIndex, OrderStreams.SalesOrderCategory, SalesLineEntries)
        .ListIndex<PurchaseOrderState>(PurchaseLineIndex, OrderStreams.PurchaseOrderCategory, PurchaseLineEntries)
        .RecordRead(RecordReadDefinition.For<SalesOrderView>(OrderReadNames.SalesOrder, OrderStreams.SalesOrderCategory, ReadOrderAsync) with
        {
            TitleField = "no",
            NumberField = "no",
            StatusField = "status",
            Related =
            [
                new RelatedList("shipments", OrderReadNames.ShipmentList, "orderNo", OrderReads.Labels("Shipments", "Lähetused")),
                new RelatedList("not-invoiced", OrderReadNames.ShippedNotInvoiced, "orderNo", OrderReads.Labels("Shipped not invoiced", "Lähetatud arveteta")),
            ],
            Actions =
            [
                new RecordAction(OrderRules.Name<ReleaseSalesOrder>(), new Dictionary<string, string> { ["orderNo"] = "$self" }, OrderReads.Labels("Release", "Kinnita"), WhenField: "status", WhenEquals: "draft"),
                new RecordAction(OrderRules.Name<PostSalesShipment>(), new Dictionary<string, string> { ["orderNo"] = "$self", ["postingDate"] = "$today" }, OrderReads.Labels("Ship", "Läheta"), WhenField: "status", WhenEquals: "released"),
                new RecordAction(OrderRules.Name<CloseSalesOrder>(), new Dictionary<string, string> { ["orderNo"] = "$self" }, OrderReads.Labels("Close", "Sulge"), WhenField: "status", WhenEquals: "released"),
                new RecordAction(OrderRules.Name<ReopenSalesOrder>(), new Dictionary<string, string> { ["orderNo"] = "$self" }, OrderReads.Labels("Reopen", "Ava uuesti"), WhenField: "status", WhenEquals: "closed"),
                new RecordAction(OrderRules.Name<CancelSalesOrder>(), new Dictionary<string, string> { ["orderNo"] = "$self" }, OrderReads.Labels("Cancel", "Tühista"), WhenField: "cancellable", WhenEquals: "true"),
            ],
        })
        .RecordRead(RecordReadDefinition.For<SalesShipmentView>(OrderReadNames.SalesShipment, OrderStreams.SalesShipmentCategory, ReadShipmentAsync) with
        {
            TitleField = "no",
            NumberField = "no",
            StatusField = "status",
            Journal = true,
            Actions =
            [
                new RecordAction(
                    OrderRules.Name<ReverseSalesShipment>(),
                    new Dictionary<string, string> { ["shipmentNo"] = "$self", ["postingDate"] = "$today" },
                    OrderReads.Labels("Reverse", "Tühista"),
                    WhenField: "status",
                    WhenEquals: "posted"),
            ],
        })
        .Query(QueryDefinition.For<SalesOrderListRow>(OrderReadNames.SalesOrderList, OrderReadNames.SalesOrder, OrderListAsync))
        .Query(QueryDefinition.For<OpenSalesOrderLineRow>(OrderReadNames.SalesOpenOrderLines, OrderReadNames.SalesOrder, OpenLinesAsync))
        .Query(QueryDefinition.For<ShippedNotInvoicedRow>(OrderReadNames.ShippedNotInvoiced, OrderReadNames.SalesShipment, NotInvoicedAsync))
        .Query(QueryDefinition.For<SalesShipmentListRow>(OrderReadNames.ShipmentList, OrderReadNames.SalesShipment, ShipmentListAsync))
        .Query(QueryDefinition.For<ItemAvailabilityRow>(OrderReadNames.Availability, InventoryReadNames.Item, AvailabilityAsync))
        .Lookup(new LookupDefinition(OrderReadNames.SalesOrder, (scope, text, limit, ct) => scope.LookupAsync(OrderLookupIndex, text, limit, r => OrderOption((SalesOrderState)r.State), r => ListKeys.Number(((SalesOrderState)r.State).No), ct)))
        .Lookup(new LookupDefinition(OrderReadNames.SalesShipment, (scope, text, limit, ct) => scope.LookupAsync(ShipmentLookupIndex, text, limit, r => ShipmentOption((SalesShipmentState)r.State), r => ListKeys.Number(((SalesShipmentState)r.State).No), ct)))
        .Lookup(new LookupDefinition(OrderReadNames.SalesOrderLine, (_, _, _, _) => Task.FromResult<IReadOnlyList<LookupOption>>([])) { Filters = ["orderNo"], FilteredSearch = OrderLinesAsync })
        .Lookup(new LookupDefinition(SalesReadNames.ShipmentToInvoice, (scope, text, limit, ct) => ToInvoiceAsync(scope, ListKeys.Company(scope.Company), text, limit, ct)) { Filters = ["customerId"], FilteredSearch = ToInvoiceOfCustomerAsync })
        .Lookup(new LookupDefinition(SalesReadNames.ShipmentLineToInvoice, (_, _, _, _) => Task.FromResult<IReadOnlyList<LookupOption>>([])) { Filters = ["shipmentNo"], FilteredSearch = ShipmentLinesAsync });

    // --- statuses ----------------------------------------------------------------------------------------------------

    /// <summary>Shipped: none when nothing is, full when every line is (or the rest is closed).</summary>
    private static FulfilmentStatus ShipmentStatus(SalesOrderState o) =>
        o.Lines.All(l => l.Shipped <= 0m) ? FulfilmentStatus.None
        : o.Lines.All(l => l.Shipped + l.ClosedQuantity >= l.Line.Quantity) ? FulfilmentStatus.Full
        : FulfilmentStatus.Partial;

    /// <summary>Invoiced: none when nothing is, invoiced when every line's ordered less closed quantity is (#194 O2 decision 5).</summary>
    private static OrderInvoiceStatus InvoiceStatus(SalesOrderState o, SalesOrderInvoicedRow? invoiced) =>
        invoiced is null || o.Lines.All(l => invoiced.Of(l.Line.LineNo) <= 0m) ? OrderInvoiceStatus.None
        : o.Lines.All(l => invoiced.Of(l.Line.LineNo) >= l.Line.Quantity - l.ClosedQuantity) ? OrderInvoiceStatus.Invoiced
        : OrderInvoiceStatus.Partial;

    // --- options and entries -----------------------------------------------------------------------------------------

    private static LookupOption OrderOption(SalesOrderState o) => new(o.No, o.No, $"{OrderReads.Wire(o.Status)} {o.OrderDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");

    private static LookupOption ShipmentOption(SalesShipmentState s) => new(s.No, s.No, $"{s.OrderNo} {s.PostingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");

    private static string CustomerPartition(string company, Guid customer) => ListKeys.Filter(company, "customer", customer.ToString("D"));

    private static Guid? Customer(string? text) => Guid.TryParse(text, out var id) ? id : null;

    private static IReadOnlyList<ListIndexEntry> OrderEntries(StreamId stream, SalesOrderState o)
    {
        var company = ListKeys.Company(stream);
        var key = ListKeys.Join(ListKeys.Date(o.OrderDate), ListKeys.Number(o.No));
        return
        [
            new(company, key),
            new(ListKeys.Filter(company, "status", OrderReads.Wire(o.Status)), key),
            new(CustomerPartition(company, o.CustomerId), key),
            .. o.Lines.Select(l => l.Line.ItemNo).Distinct(StringComparer.Ordinal).Select(i => new ListIndexEntry(ListKeys.Filter(company, "item", i), key)),
        ];
    }

    private static DateOnly Requested(SalesOrderState o) => o.RequestedDate ?? o.OrderDate;

    private static IReadOnlyList<ListIndexEntry> OpenLineEntries(StreamId stream, SalesOrderState o)
    {
        // #194 O2 decision 7: released orders only.
        if (o.Status != SalesOrderStatus.Released)
        {
            return [];
        }

        var company = ListKeys.Company(stream);
        return
        [
            .. o.Lines.Where(l => o.Outstanding(l) > 0m).SelectMany(l =>
            {
                var key = ListKeys.Join(ListKeys.Date(Requested(o)), ListKeys.Number(o.No), OrderReads.Line(l.Line.LineNo));
                return new ListIndexEntry[]
                {
                    new(company, key),
                    new(CustomerPartition(company, o.CustomerId), key),
                    new(ListKeys.Filter(company, "item", l.Line.ItemNo), key),
                    new(ListKeys.Filter(company, "location", l.Line.LocationCode), key),
                };
            }),
        ];
    }

    /// <summary>The entries of <see cref="OrderStreams.SalesOpenItemLineIndex"/>: per open line of a released order, by item and location.</summary>
    private static IReadOnlyList<ListIndexEntry> OpenItemLineEntries(StreamId stream, SalesOrderState o)
    {
        if (o.Status != SalesOrderStatus.Released)
        {
            return [];
        }

        var company = ListKeys.Company(stream);
        return
        [
            .. o.Lines.Where(l => o.Outstanding(l) > 0m).Select(l => new ListIndexEntry(
                OrderStreams.OpenItemLinePartition(company, l.Line.ItemNo, l.Line.LocationCode),
                ListKeys.Join(ListKeys.Date(Requested(o)), ListKeys.Number(o.No), OrderReads.Line(l.Line.LineNo)))),
        ];
    }

    private static IReadOnlyList<ListIndexEntry> ShipmentEntries(StreamId stream, SalesShipmentState s)
    {
        var company = ListKeys.Company(stream);
        var key = ListKeys.Join(ListKeys.Date(s.PostingDate), ListKeys.Number(s.No));
        return [new(company, key), new(CustomerPartition(company, s.CustomerId), key), new(ListKeys.Filter(company, "order", s.OrderNo), key)];
    }

    private static IEnumerable<SalesShipmentLineState> NotInvoiced(SalesShipmentState s) =>
        s.ReversedOn is null ? s.Lines.Where(l => l.NotInvoicedQuantity > 0m) : [];

    private static IReadOnlyList<ListIndexEntry> NotInvoicedEntries(StreamId stream, SalesShipmentState s)
    {
        var company = ListKeys.Company(stream);
        return
        [
            .. NotInvoiced(s).SelectMany(l =>
            {
                var key = ListKeys.Join(ListKeys.Number(s.No), OrderReads.Line(l.Line.LineNo));
                return new ListIndexEntry[]
                {
                    new(company, key),
                    new(CustomerPartition(company, s.CustomerId), key),
                    new(ListKeys.Filter(company, "shipment", s.No), key),
                    new(ListKeys.Filter(company, "order", s.OrderNo), key),
                };
            }),
        ];
    }

    private static IReadOnlyList<ListIndexEntry> ToInvoiceEntries(StreamId stream, SalesShipmentState s)
    {
        if (!NotInvoiced(s).Any())
        {
            return [];
        }

        var company = ListKeys.Company(stream);
        var option = ShipmentOption(s);
        return [.. ListKeys.Lookup(company, ListKeys.Number(s.No), option), .. ListKeys.Lookup(CustomerPartition(company, s.CustomerId), ListKeys.Number(s.No), option)];
    }

    // --- availability entries: one partition per company, item, location and item at location --------------------

    private static string Pair(string item, string location) => ListKeys.Join(item, location);

    private static ListIndexEntry[] AvailabilityEntries(string company, string item, string location, string key) =>
    [
        new(company, key),
        new(ListKeys.Filter(company, "item", item), key),
        new(ListKeys.Filter(company, "location", location), key),
        new(ListKeys.Filter(company, "pair", Pair(item, location)), key),
    ];

    private static IReadOnlyList<ListIndexEntry> StockEntries(StreamId stream, StockState s) =>
        s.Quantity == 0m ? [] : AvailabilityEntries(ListKeys.Company(stream), s.ItemNo, s.LocationCode, Pair(s.ItemNo, s.LocationCode));

    private static IReadOnlyList<ListIndexEntry> SalesLineEntries(StreamId stream, SalesOrderState o)
    {
        if (o.Status is not (SalesOrderStatus.Draft or SalesOrderStatus.Released))
        {
            return [];
        }

        var company = ListKeys.Company(stream);
        return
        [
            .. o.Lines.Where(l => o.Outstanding(l) > 0m).SelectMany(l => AvailabilityEntries(
                company,
                l.Line.ItemNo,
                l.Line.LocationCode,
                ListKeys.Join(l.Line.ItemNo, l.Line.LocationCode, ListKeys.Number(o.No), OrderReads.Line(l.Line.LineNo)))),
        ];
    }

    private static IReadOnlyList<ListIndexEntry> PurchaseLineEntries(StreamId stream, PurchaseOrderState o)
    {
        if (o.Status != PurchaseOrderStatus.Issued)
        {
            return [];
        }

        // A subcontract line (M4) brings no item into stock.
        var company = ListKeys.Company(stream);
        return
        [
            .. o.Lines.Where(l => o.Outstanding(l) > 0m && l.Line.Kind == PurchaseOrderLineKind.Item).SelectMany(l => AvailabilityEntries(
                company,
                l.Line.ItemNo,
                l.Line.LocationCode,
                ListKeys.Join(l.Line.ItemNo, l.Line.LocationCode, ListKeys.Number(o.No), OrderReads.Line(l.Line.LineNo)))),
        ];
    }

    // --- records -----------------------------------------------------------------------------------------------------

    private static async Task<SalesOrderInvoicedRow?> InvoicedAsync(ReadScope scope, string orderNo, CancellationToken ct) =>
        (await OrderReads.RowAsync(scope, OrderStreams.SalesOrderInvoiced(scope.Company, orderNo), ct).ConfigureAwait(false))?.State as SalesOrderInvoicedRow;

    private static async Task<RecordSnapshot?> ReadOrderAsync(ReadScope scope, string id, CancellationToken ct)
    {
        if (OrderReads.Id(id) is not { } no || await OrderReads.RowAsync(scope, OrderStreams.SalesOrder(scope.Company, no), ct).ConfigureAwait(false) is not { State: SalesOrderState o } row)
        {
            return null;
        }

        var invoiced = await InvoicedAsync(scope, o.No, ct).ConfigureAwait(false);
        var returned = await ReturnedAsync(scope, o.Shipments, ct).ConfigureAwait(false);
        var lines = o.Lines.Select(l => new SalesOrderLineView(
            l.Line.LineNo,
            l.Line.ItemNo,
            l.Line.LocationCode,
            l.Line.Description,
            l.Line.Quantity,
            l.Line.UnitPrice,
            l.Line.Amount,
            l.Line.TaxCategory,
            l.Line.DimensionValues,
            l.Shipped,
            returned.GetValueOrDefault(l.Line.LineNo),
            invoiced?.Of(l.Line.LineNo) ?? 0m,
            o.Outstanding(l),
            l.ClosedQuantity,
            OrderReads.Status(l.Shipped, l.Line.Quantity - l.ClosedQuantity),
            l.Line.PriceRule)).ToArray();
        var versions = o.Versions.Select(v => new SalesOrderVersionView(
            v.Version,
            v.Command,
            v.Actor,
            v.NetTotal,
            [.. v.Lines.Select(l => new SalesOrderVersionLineView(l.LineNo, l.ItemNo, l.Quantity, l.UnitPrice, l.Amount, l.PriceRule))])).ToArray();
        return new RecordSnapshot(row.Stream, row.Version, new SalesOrderView(
            o.No,
            o.CustomerId,
            o.OrderDate,
            o.Currency,
            o.LocationCode,
            o.RequestedDate,
            o.CustomerReference,
            o.Status,
            o.Version,
            o.ReleasedVersion,
            o.ChangedSinceRelease,
            o.NetTotal,
            ShipmentStatus(o),
            InvoiceStatus(o, invoiced),
            lines,
            o.Shipments,
            [.. (invoiced?.Invoices ?? []).Where(i => i.Quantity > 0m).Select(i => i.InvoiceNo)],
            versions,
            Cancellable: o.Status is SalesOrderStatus.Draft or SalesOrderStatus.Released && !o.EverShipped));
    }

    /// <summary>What customer returns that stand brought back per order line, from the order's shipments (O3).</summary>
    private static async Task<Dictionary<int, decimal>> ReturnedAsync(ReadScope scope, IReadOnlyList<string> shipments, CancellationToken ct)
    {
        var returned = new Dictionary<int, decimal>();
        foreach (var no in shipments.Distinct(StringComparer.Ordinal))
        {
            if ((await OrderReads.RowAsync(scope, OrderStreams.SalesShipment(scope.Company, no), ct).ConfigureAwait(false))?.State is SalesShipmentState { ReversedOn: null } s)
            {
                foreach (var line in s.Lines.Where(l => l.Returned != 0m))
                {
                    returned[line.Line.OrderLineNo] = returned.GetValueOrDefault(line.Line.OrderLineNo) + line.Returned;
                }
            }
        }

        return returned;
    }

    private static async Task<RecordSnapshot?> ReadShipmentAsync(ReadScope scope, string id, CancellationToken ct)
    {
        if (OrderReads.Id(id) is not { } no || await OrderReads.RowAsync(scope, OrderStreams.SalesShipment(scope.Company, no), ct).ConfigureAwait(false) is not { State: SalesShipmentState s } row)
        {
            return null;
        }

        var invoiceLines = await OrderOperationsReads.ShipmentInvoiceLinesAsync(scope, s, ct).ConfigureAwait(false);
        return new RecordSnapshot(row.Stream, row.Version, new SalesShipmentView(
            s.No,
            s.OrderNo,
            s.CustomerId,
            s.PostingDate,
            s.Currency,
            s.ReversedOn is null ? "posted" : "reversed",
            s.ReversedOn,
            [.. s.Lines.Select(l => new SalesShipmentLineView(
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

    private static async Task<QueryPage> OrderListAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var status = request.Filters.GetValueOrDefault("status");
        var customerText = request.Filters.GetValueOrDefault("customerId");
        var customer = Customer(customerText);
        var item = request.Filters.GetValueOrDefault("itemNo");
        if (customerText is not null && customer is null)
        {
            return new QueryPage([], null);
        }

        var names = PartyNames.Customers(scope);
        var page = await PartyNames.PageAsync<SalesOrderState>(
            scope,
            request,
            OrderIndex,
            "orderDate",
            names,
            o => o.CustomerId,
            o => [o.No],
            o => (customer is null || o.CustomerId == customer) && (status is null || OrderReads.Wire(o.Status) == status) && (item is null || o.Lines.Any(l => l.Line.ItemNo == item)),
            false,
            ct,
            ("item", item),
            ("customer", customer?.ToString("D")),
            ("status", status)).ConfigureAwait(false);
        var invoiced = new Dictionary<string, SalesOrderInvoicedRow?>(StringComparer.Ordinal);
        foreach (var o in page.Rows.Select(r => (SalesOrderState)r.State))
        {
            invoiced[o.No] = await InvoicedAsync(scope, o.No, ct).ConfigureAwait(false);
        }

        return page.ToQueryPage(r =>
        {
            var o = (SalesOrderState)r.State;
            return new SalesOrderListRow(o.No, o.No, o.OrderDate, names.Name(o.CustomerId), o.Currency, o.NetTotal, o.Status, ShipmentStatus(o), InvoiceStatus(o, invoiced[o.No]), o.ChangedSinceRelease, o.CustomerId, item);
        });
    }

    private static async Task<QueryPage> ShipmentListAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var customerText = request.Filters.GetValueOrDefault("customerId");
        var customer = Customer(customerText);
        var order = request.Filters.GetValueOrDefault("orderNo");
        var reversed = request.Filters.GetValueOrDefault("reversed");
        if (customerText is not null && customer is null)
        {
            return new QueryPage([], null);
        }

        var names = PartyNames.Customers(scope);
        var page = await PartyNames.PageAsync<SalesShipmentState>(
            scope,
            request,
            ShipmentIndex,
            "postingDate",
            names,
            s => s.CustomerId,
            s => [s.No, s.OrderNo],
            s => (customer is null || s.CustomerId == customer) && (order is null || s.OrderNo == order) && (reversed is null || ListPaging.FilterText(s.ReversedOn is not null) == reversed),
            reversed is not null,
            ct,
            ("order", order),
            ("customer", customer?.ToString("D"))).ConfigureAwait(false);
        return page.ToQueryPage(r =>
        {
            var s = (SalesShipmentState)r.State;
            return new SalesShipmentListRow(s.No, s.No, s.OrderNo, names.Name(s.CustomerId), s.PostingDate, s.ReversedOn is not null, s.CustomerId);
        });
    }

    private static Task<QueryPage> OpenLinesAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var company = ListKeys.Company(scope.Company);
        var customerText = request.Filters.GetValueOrDefault("customerId");
        var customer = Customer(customerText);
        var item = request.Filters.GetValueOrDefault("itemNo");
        var location = request.Filters.GetValueOrDefault("locationCode");
        if (customerText is not null && customer is null)
        {
            return Task.FromResult(new QueryPage([], null));
        }

        var partition = item is not null ? ListKeys.Filter(company, "item", item)
            : location is not null ? ListKeys.Filter(company, "location", location)
            : customer is { } c ? CustomerPartition(company, c)
            : company;
        var filters = (item is null ? 0 : 1) + (location is null ? 0 : 1) + (customer is null ? 0 : 1);
        Func<StateRow, int, bool>? keep = filters > 1
            ? (r, n) => r.State is SalesOrderState o && o.Line(n) is { } l
                && (customer is null || o.CustomerId == customer)
                && (item is null || l.Line.ItemNo == item)
                && (location is null || l.Line.LocationCode == location)
            : null;
        return OrderReads.LinePageAsync(scope, request, OpenLineIndex, partition, null, keep, (r, n) =>
        {
            var o = (SalesOrderState)r.State;
            var l = o.Line(n)!;
            return new OpenSalesOrderLineRow(
                o.No + ":" + n.ToString(CultureInfo.InvariantCulture),
                o.No,
                n,
                o.CustomerId,
                l.Line.ItemNo,
                l.Line.Description,
                l.Line.LocationCode,
                o.RequestedDate,
                l.Line.Quantity,
                l.Shipped,
                o.Outstanding(l));
        }, ct);
    }

    private static Task<QueryPage> NotInvoicedAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var company = ListKeys.Company(scope.Company);
        var customerText = request.Filters.GetValueOrDefault("customerId");
        var customer = Customer(customerText);
        var shipment = request.Filters.GetValueOrDefault("shipmentNo");
        var order = request.Filters.GetValueOrDefault("orderNo");
        if (customerText is not null && customer is null)
        {
            return Task.FromResult(new QueryPage([], null));
        }

        var partition = shipment is not null ? ListKeys.Filter(company, "shipment", shipment)
            : order is not null ? ListKeys.Filter(company, "order", order)
            : customer is { } c ? CustomerPartition(company, c)
            : company;
        var filters = (shipment is null ? 0 : 1) + (order is null ? 0 : 1) + (customer is null ? 0 : 1);
        Func<StateRow, int, bool>? keep = filters > 1
            ? (r, _) => r.State is SalesShipmentState s && (customer is null || s.CustomerId == customer) && (order is null || s.OrderNo == order)
            : null;
        return OrderReads.LinePageAsync(scope, request, NotInvoicedIndex, partition, null, keep, (r, n) =>
        {
            var s = (SalesShipmentState)r.State;
            var l = s.Line(n)!;
            return new ShippedNotInvoicedRow(
                s.No + ":" + n.ToString(CultureInfo.InvariantCulture),
                s.CustomerId,
                s.No,
                n,
                s.OrderNo,
                s.PostingDate,
                l.Line.ItemNo,
                l.Line.LocationCode,
                l.NotInvoicedQuantity,
                l.NotInvoicedValue,
                l.Line.UnitPrice,
                s.Currency);
        }, ct);
    }

    // --- availability ------------------------------------------------------------------------------------------------

    /// <summary>
    /// A page of item and location pairs in (item, location) order, from the stock on hand and the open order lines. Each
    /// index gives its next distinct pairs after the cursor (one read per pair, skipping the pair's other lines), the page
    /// takes the least of them, and each pair's totals read its stock stream and its own partitions: O(page) reads.
    /// </summary>
    private static async Task<QueryPage> AvailabilityAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var company = ListKeys.Company(scope.Company);
        var item = request.Filters.GetValueOrDefault("itemNo");
        var location = request.Filters.GetValueOrDefault("locationCode");
        var partition = item is not null && location is not null ? ListKeys.Filter(company, "pair", Pair(item, location))
            : item is not null ? ListKeys.Filter(company, "item", item)
            : location is not null ? ListKeys.Filter(company, "location", location)
            : company;
        var after = request.After is not null ? ListIndexCursor.Decode(request.After).SortKey : null;

        var pairs = new SortedSet<string>(ListIndexOrder.Comparer);
        foreach (var index in new[] { StockIndex, SalesLineIndex, PurchaseLineIndex })
        {
            var from = after;
            var found = 0;
            while (found <= request.Limit)
            {
                var read = new ListIndexRead(index, partition, 1) { After = from is null ? null : new ListIndexCursor(ListKeys.RangeEnd(from), string.Empty) };
                var rows = await scope.State.ListIndexAsync(scope.Tenant, read, ct).ConfigureAwait(false);
                if (rows.Count == 0)
                {
                    break;
                }

                var parts = rows[0].SortKey.Split(ListKeys.Separator);
                var pair = Pair(parts[0], parts[1]);
                from = pair;
                found++;
                pairs.Add(pair);
            }
        }

        var page = pairs.Take(request.Limit + 1).ToArray();
        var rowsOut = new List<object>();
        foreach (var pair in page.Take(request.Limit))
        {
            var parts = pair.Split(ListKeys.Separator);
            var (itemNo, locationCode) = (parts[0], parts[1]);
            var stock = (await OrderReads.RowAsync(scope, InventoryStreams.Stock(scope.Company, itemNo, locationCode), ct).ConfigureAwait(false))?.State as StockState;
            var onHand = stock?.Quantity ?? 0m;
            var pairPartition = ListKeys.Filter(company, "pair", pair);
            var onSales = 0m;
            await foreach (var row in AllAsync(scope, SalesLineIndex, pairPartition, ct).ConfigureAwait(false))
            {
                if (row.Row.State is SalesOrderState o && o.Line(LineOf(row.SortKey)) is { } l)
                {
                    onSales += o.Outstanding(l);
                }
            }

            var onPurchase = 0m;
            await foreach (var row in AllAsync(scope, PurchaseLineIndex, pairPartition, ct).ConfigureAwait(false))
            {
                if (row.Row.State is PurchaseOrderState o && o.Line(LineOf(row.SortKey)) is { } l)
                {
                    onPurchase += o.Outstanding(l);
                }
            }

            // Available = on hand − reserved for production − on sales orders (manufacturing I-M8).
            var reserved = stock?.Reserved ?? 0m;
            var available = onHand - reserved - onSales;
            rowsOut.Add(new ItemAvailabilityRow(itemNo + ":" + locationCode, itemNo, locationCode, onHand, onSales, onPurchase, available, available + onPurchase, reserved));
        }

        var next = page.Length > request.Limit ? new ListIndexCursor(page[request.Limit - 1], string.Empty).Encode() : null;
        return new QueryPage(rowsOut, next);
    }

    private static int LineOf(string sortKey) => int.Parse(sortKey.Split(ListKeys.Separator)[^1], CultureInfo.InvariantCulture);

    /// <summary>Every row of a list index partition, in batches.</summary>
    private static async IAsyncEnumerable<ListIndexRow> AllAsync(ReadScope scope, string index, string partition, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        ListIndexCursor? after = null;
        while (true)
        {
            var rows = await scope.State.ListIndexAsync(scope.Tenant, new ListIndexRead(index, partition, ListIndexReads.ScanBatch) { After = after }, ct).ConfigureAwait(false);
            foreach (var row in rows)
            {
                yield return row;
            }

            if (rows.Count < ListIndexReads.ScanBatch)
            {
                yield break;
            }

            after = rows[^1].Cursor;
        }
    }

    // --- lookups -----------------------------------------------------------------------------------------------------

    private static async Task<IReadOnlyList<LookupOption>> OrderLinesAsync(ReadScope scope, LookupRequest request, CancellationToken ct)
    {
        var no = request.Filters.GetValueOrDefault("orderNo");
        if (string.IsNullOrWhiteSpace(no) || await OrderReads.RowAsync(scope, OrderStreams.SalesOrder(scope.Company, no), ct).ConfigureAwait(false) is not { State: SalesOrderState o })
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

    private static Task<IReadOnlyList<LookupOption>> ToInvoiceOfCustomerAsync(ReadScope scope, LookupRequest request, CancellationToken ct)
    {
        var company = ListKeys.Company(scope.Company);
        var customer = Customer(request.Filters.GetValueOrDefault("customerId"));
        return customer is { } c
            ? ToInvoiceAsync(scope, CustomerPartition(company, c), request.Text, request.Limit, ct)
            : Task.FromResult<IReadOnlyList<LookupOption>>([]);
    }

    private static async Task<IReadOnlyList<LookupOption>> ToInvoiceAsync(ReadScope scope, string partition, string text, int limit, CancellationToken ct) =>
        [.. (await scope.LookupRowsAsync(
                ToInvoiceLookupIndex,
                partition,
                text,
                limit,
                r => ShipmentOption((SalesShipmentState)r.State),
                r => ListKeys.Number(((SalesShipmentState)r.State).No),
                ct).ConfigureAwait(false))
            .Select(r => r.Option)];

    private static async Task<IReadOnlyList<LookupOption>> ShipmentLinesAsync(ReadScope scope, LookupRequest request, CancellationToken ct)
    {
        var no = request.Filters.GetValueOrDefault("shipmentNo");
        if (string.IsNullOrWhiteSpace(no) || await OrderReads.RowAsync(scope, OrderStreams.SalesShipment(scope.Company, no), ct).ConfigureAwait(false) is not { State: SalesShipmentState s })
        {
            return [];
        }

        return LookupDefinition.Match(
            NotInvoiced(s).Select(l => new LookupOption(
                l.Line.LineNo.ToString(CultureInfo.InvariantCulture),
                $"{l.Line.ItemNo} {OrderRules.Number(l.NotInvoicedQuantity)}",
                $"{OrderRules.Number(l.Line.UnitPrice)} {s.Currency}")),
            request.Text,
            request.Limit);
    }
}
