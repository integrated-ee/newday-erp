using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Orders;

/// <summary>One line of a sales order as it stands after a create or a change.</summary>
/// <param name="LineNo">The line number, given by the order and never reused.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Description">The text.</param>
/// <param name="Quantity">The ordered quantity.</param>
/// <param name="UnitPrice">The unit price in the order currency, net of VAT.</param>
/// <param name="Amount">round(quantity × unit price) in the order currency.</param>
/// <param name="ProductGroup">The item's product posting group (revenue and COGS come from it).</param>
/// <param name="TaxCategory">The tax category the line names, or null for the product group's default.</param>
/// <param name="DimensionValues">The dimension values as given; empty for none.</param>
/// <param name="Dimensions">The resolved dimensions (the SNI line's).</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SalesOrderLine(
    int LineNo,
    string ItemNo,
    string LocationCode,
    string Description,
    decimal Quantity,
    decimal UnitPrice,
    decimal Amount,
    string ProductGroup,
    string? TaxCategory,
    IReadOnlyList<DimensionValueRef> DimensionValues,
    Dimensions Dimensions)
{
    /// <summary>The bound price rule provider that priced the line, or null (docs/specs/price-rules.md decision 9).</summary>
    public string? PriceRule { get; init; }
}

/// <summary>A sales order was created, version 1, status draft.</summary>
/// <param name="No">The order number.</param>
/// <param name="CustomerId">The customer.</param>
/// <param name="OrderDate">The order date.</param>
/// <param name="Currency">The order currency.</param>
/// <param name="LocationCode">The default location.</param>
/// <param name="RequestedDate">When the customer wants the goods, or null.</param>
/// <param name="CustomerReference">The customer's reference, or null.</param>
/// <param name="Lines">The lines.</param>
/// <param name="NetTotal">The sum of the line amounts.</param>
/// <param name="Actor">Who created it.</param>
[ContractName("sales.order-created")]
[Label("et", "Müügitellimus loodud")]
public sealed record SalesOrderCreated(
    string No,
    Guid CustomerId,
    DateOnly OrderDate,
    string Currency,
    string LocationCode,
    DateOnly? RequestedDate,
    string? CustomerReference,
    IReadOnlyList<SalesOrderLine> Lines,
    decimal NetTotal,
    Actor Actor) : Event;

/// <summary>A sales order was changed: the header and the whole line list after the change.</summary>
/// <param name="OrderNo">The order.</param>
/// <param name="CustomerId">The customer.</param>
/// <param name="OrderDate">The order date.</param>
/// <param name="Currency">The currency.</param>
/// <param name="LocationCode">The default location.</param>
/// <param name="RequestedDate">When the customer wants the goods, or null.</param>
/// <param name="CustomerReference">The customer's reference, or null.</param>
/// <param name="Lines">The lines after the change.</param>
/// <param name="NetTotal">The sum of the line amounts.</param>
/// <param name="Actor">Who changed it.</param>
[ContractName("sales.order-changed")]
[Label("et", "Müügitellimus muudetud")]
public sealed record SalesOrderChanged(
    string OrderNo,
    Guid CustomerId,
    DateOnly OrderDate,
    string Currency,
    string LocationCode,
    DateOnly? RequestedDate,
    string? CustomerReference,
    IReadOnlyList<SalesOrderLine> Lines,
    decimal NetTotal,
    Actor Actor) : Event;

/// <summary>A sales order was released (confirmed to the customer); the order confirmation is rendered from this event.</summary>
/// <param name="OrderNo">The order.</param>
/// <param name="ReleasedVersion">The order version released (this event's version).</param>
/// <param name="Actor">Who released it.</param>
[ContractName("sales.order-released")]
[Label("et", "Müügitellimus kinnitatud")]
public sealed record SalesOrderReleased(string OrderNo, long ReleasedVersion, Actor Actor) : Event;

/// <summary>A sales order was cancelled; final.</summary>
/// <param name="OrderNo">The order.</param>
/// <param name="Actor">Who cancelled it.</param>
[ContractName("sales.order-cancelled")]
[Label("et", "Müügitellimus tühistatud")]
public sealed record SalesOrderCancelled(string OrderNo, Actor Actor) : Event;

/// <summary>A sales order was closed: what was outstanding is no longer to be shipped.</summary>
/// <param name="OrderNo">The order.</param>
/// <param name="Actor">Who closed it.</param>
[ContractName("sales.order-closed")]
[Label("et", "Müügitellimus suletud")]
public sealed record SalesOrderClosed(string OrderNo, Actor Actor) : Event;

/// <summary>A closed sales order was reopened: released again.</summary>
/// <param name="OrderNo">The order.</param>
/// <param name="Actor">Who reopened it.</param>
[ContractName("sales.order-reopened")]
[Label("et", "Müügitellimus uuesti avatud")]
public sealed record SalesOrderReopened(string OrderNo, Actor Actor) : Event;

/// <summary>A shipment of the order was posted (in the order stream).</summary>
/// <param name="OrderNo">The order.</param>
/// <param name="ShipmentNo">The shipment.</param>
/// <param name="Lines">The quantities shipped per order line.</param>
[ContractName("sales.order-shipped")]
[Label("et", "Müügitellimuse kaup lähetatud")]
public sealed record SalesOrderShipped(string OrderNo, string ShipmentNo, IReadOnlyList<OrderLineQuantity> Lines) : Event;

/// <summary>A shipment of the order was reversed (in the order stream): its quantities are outstanding again.</summary>
/// <param name="OrderNo">The order.</param>
/// <param name="ShipmentNo">The shipment.</param>
/// <param name="Lines">The quantities taken back per order line, negative.</param>
[ContractName("sales.order-shipment-reversed")]
[Label("et", "Müügitellimuse lähetus tühistatud")]
public sealed record SalesOrderShipmentReversed(string OrderNo, string ShipmentNo, IReadOnlyList<OrderLineQuantity> Lines) : Event;

/// <summary>One line of a posted sales shipment.</summary>
/// <param name="LineNo">The shipment line, 1, 2, … in the order of the command's lines.</param>
/// <param name="OrderLineNo">The order line.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Bin">The bin, or null.</param>
/// <param name="Lot">The lot, or null.</param>
/// <param name="Serials">The serial numbers, or null.</param>
/// <param name="Quantity">The quantity shipped.</param>
/// <param name="Value">The cost taken out of stock (the provisional average), positive: the SNI debit.</param>
/// <param name="UnitPrice">The order line's unit price in the order currency.</param>
/// <param name="ProductGroup">The item's product posting group.</param>
/// <param name="SniAccount">The shipped not invoiced account debited.</param>
/// <param name="SniDimensions">The dimensions of the SNI line (the order line's).</param>
/// <param name="CogsAccount">The cost of goods sold account: the movement line's cost-adjustment offset.</param>
/// <param name="StockVersion">The stock stream version of the line's movement.</param>
/// <param name="StockLine">The line within that movement.</param>
public sealed record SalesShipmentPostedLine(
    int LineNo,
    int OrderLineNo,
    string ItemNo,
    string LocationCode,
    string? Bin,
    string? Lot,
    IReadOnlyList<string>? Serials,
    decimal Quantity,
    decimal Value,
    decimal UnitPrice,
    string ProductGroup,
    string SniAccount,
    Dimensions SniDimensions,
    string CogsAccount,
    long StockVersion,
    int StockLine);

/// <summary>A sales shipment was posted (in <c>sales-shipment/{company}:{no}</c>).</summary>
/// <param name="No">The shipment number.</param>
/// <param name="OrderNo">The order.</param>
/// <param name="CustomerId">The customer.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="Currency">The order currency.</param>
/// <param name="Lines">The lines.</param>
[ContractName("sales.shipment-posted")]
[Label("et", "Lähetus konteeritud")]
public sealed record SalesShipmentPosted(string No, string OrderNo, Guid CustomerId, DateOnly PostingDate, string Currency, IReadOnlyList<SalesShipmentPostedLine> Lines) : Event;

/// <summary>A sales shipment was reversed.</summary>
/// <param name="ShipmentNo">The shipment.</param>
/// <param name="PostingDate">The reversal's date.</param>
[ContractName("sales.shipment-reversed")]
[Label("et", "Lähetus tühistatud")]
public sealed record SalesShipmentReversed(string ShipmentNo, DateOnly PostingDate) : Event;

/// <summary>
/// What an invoice (or the reversal of its credit memo) took of one shipment line, or what a credit memo gave back
/// (docs/specs/orders.md, "Invoicing from shipments").
/// </summary>
/// <param name="LineNo">The shipment line.</param>
/// <param name="OrderLineNo">The order line.</param>
/// <param name="Quantity">The quantity, positive.</param>
/// <param name="Value">The SNI take, positive: the cost of goods sold of the quantity.</param>
/// <param name="CogsAccount">The cost of goods sold account posted.</param>
/// <param name="Dimensions">The dimensions of the COGS line (the invoice line's).</param>
public sealed record ShipmentInvoicedLine(int LineNo, int OrderLineNo, decimal Quantity, decimal Value, string CogsAccount, Dimensions Dimensions);

/// <summary>
/// An invoice matched lines of the shipment (in the shipment stream): posted by the invoice, or again by the reversal of
/// its credit memo, dated the day SNI is taken.
/// </summary>
/// <param name="ShipmentNo">The shipment.</param>
/// <param name="OrderNo">The shipment's order.</param>
/// <param name="InvoiceNo">The invoice.</param>
/// <param name="PostingDate">The day SNI is taken: the invoice's posting date, or the credit memo reversal's.</param>
/// <param name="Lines">The lines matched.</param>
[ContractName("sales.shipment-invoiced")]
[Label("et", "Lähetus arveldatud")]
public sealed record SalesShipmentInvoiced(string ShipmentNo, string OrderNo, string InvoiceNo, DateOnly PostingDate, IReadOnlyList<ShipmentInvoicedLine> Lines) : Event;

/// <summary>A credit memo of a matched invoice gave the shipment lines back what the invoice took (in the shipment stream).</summary>
/// <param name="ShipmentNo">The shipment.</param>
/// <param name="OrderNo">The shipment's order.</param>
/// <param name="InvoiceNo">The invoice credited.</param>
/// <param name="CreditMemoNo">The credit memo.</param>
/// <param name="PostingDate">The credit memo's posting date.</param>
/// <param name="Lines">The takes given back.</param>
[ContractName("sales.shipment-invoice-credited")]
[Label("et", "Lähetuse arve krediteeritud")]
public sealed record SalesShipmentInvoiceCredited(
    string ShipmentNo,
    string OrderNo,
    string InvoiceNo,
    string CreditMemoNo,
    DateOnly PostingDate,
    IReadOnlyList<ShipmentInvoicedLine> Lines) : Event;
