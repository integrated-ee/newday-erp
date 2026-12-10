using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Orders;

/// <summary>The status of a sales order (docs/specs/orders.md, "Sales orders (O2)").</summary>
public enum SalesOrderStatus
{
    /// <summary>Created, not yet released.</summary>
    Draft,

    /// <summary>Released (confirmed to the customer): shipments are allowed.</summary>
    Released,

    /// <summary>Cancelled before anything was shipped; final.</summary>
    Cancelled,

    /// <summary>Closed: what is outstanding is no longer to be shipped; reopening releases it again.</summary>
    Closed,
}

/// <summary>How much of a sales order is invoiced, against the ordered quantity less the closed quantity (#194 O2 decision 5).</summary>
public enum OrderInvoiceStatus
{
    /// <summary>Nothing.</summary>
    None,

    /// <summary>Some, not all.</summary>
    Partial,

    /// <summary>All of it.</summary>
    Invoiced,
}

/// <summary>One line of a sales order as a command gives it.</summary>
/// <param name="ItemNo">The item: exists, not blocked.</param>
/// <param name="Quantity">Above 0, at most 6 decimals; whole for serial items.</param>
/// <param name="UnitPrice">
/// Net of VAT in the order currency, at least 0, at most 6 decimals. Left out, the company's <c>sales.price</c> rule sets
/// it (docs/specs/price-rules.md); without a price the line is refused <c>sales.order-unit-price-required</c>.
/// </param>
/// <param name="LocationCode">The location; left out, the order's.</param>
/// <param name="Description">The text; left out, the item's description.</param>
/// <param name="TaxCategory">The tax category of the invoice line; left out, the product posting group's default.</param>
/// <param name="Dimensions">Dimension values of the line (the SNI line of its shipments, and the invoice line).</param>
/// <param name="LineNo">On a change, the existing line this one replaces; null for a new line.</param>
/// <param name="PriceRule">Set by the system: the price rule that priced the line; a value sent is overwritten (price-rules decision 9).</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SalesOrderLineInput(
    [Label("en", "Item no."), Label("et", "Kauba nr"), Reference(InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Unit price"), Label("et", "Ühiku hind"), Scale(6), Hint("en", SalesPriceHint.En), Hint("et", SalesPriceHint.Et)] decimal? UnitPrice = null,
    [Label("en", "Location"), Label("et", "Ladu"), Reference(InventoryReadNames.Location)] string? LocationCode = null,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string? Description = null,
    [Label("en", "Tax category"), Label("et", "Maksukategooria"), Reference(FinanceReadNames.TaxCategory)] string? TaxCategory = null,
    [Label("en", "Dimensions"), Label("et", "Dimensioonid")] IReadOnlyList<DimensionValueRef>? Dimensions = null,
    [Label("en", "Line no."), Label("et", "Rea nr")] int? LineNo = null,
    [Label("en", "Price rule"), Label("et", "Hinnareegel"), Hidden] string? PriceRule = null);

/// <summary>The hint of a sales order line's unit price (docs/specs/price-rules.md, <i>Labels</i>).</summary>
internal static class SalesPriceHint
{
    public const string En = "Left empty, the company's price rule sets it; without a rule the price is required.";
    public const string Et = "Tühjaks jättes määrab selle ettevõtte hinnareegel; reegli puudumisel on hind kohustuslik.";
}

/// <summary>
/// Creates a sales order (<c>sales.create-order</c>): draws a number from series <see cref="OrderNumberSeries.SalesOrder"/>
/// and writes version 1, status draft. Posts nothing.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="CustomerId">The customer: exists, not blocked.</param>
/// <param name="OrderDate">The order date.</param>
/// <param name="LocationCode">The default location of the lines.</param>
/// <param name="Lines">1–500 lines.</param>
/// <param name="Currency">The order currency; left out, the base currency.</param>
/// <param name="RequestedDate">When the customer wants the goods.</param>
/// <param name="CustomerReference">The customer's reference (e.g. their purchase order number), at most 50 characters.</param>
[ContractName("sales.create-order")]
[Hint("en", "Creates a sales order as a draft. Leave `unitPrice` out to let the company's price rule set it; an explicit price always wins.")]
[Hint("et", "Loob müügitellimuse mustandina. Jäta `unitPrice` välja, et selle määraks ettevõtte hinnareegel; sisestatud hind kehtib alati.")]
[Keywords("en", "sales order", "SO", "order")]
[Keywords("et", "müügitellimus", "tellimus")]
[Label("en", "Create sales order")]
[Label("et", "Loo müügitellimus")]
public sealed record CreateSalesOrder(
    Guid CommandId,
    [Label("en", "Customer"), Label("et", "Klient"), Reference(SalesReadNames.Customer)] Guid CustomerId,
    [Label("en", "Order date"), Label("et", "Tellimuse kuupäev")] DateOnly OrderDate,
    [Label("en", "Location"), Label("et", "Ladu"), Reference(InventoryReadNames.Location)] string LocationCode,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<SalesOrderLineInput> Lines,
    [Label("en", "Currency"), Label("et", "Valuuta"), Reference(FinanceReadNames.Currency)] string? Currency = null,
    [Label("en", "Requested date"), Label("et", "Soovitud kuupäev")] DateOnly? RequestedDate = null,
    [Label("en", "Customer reference"), Label("et", "Kliendi viide")] string? CustomerReference = null) : Command(CommandId);

/// <summary>
/// Changes a sales order (<c>sales.change-order</c>): header members left out stay as they are; <paramref name="Lines"/> is
/// the whole new line list (a line with an existing number replaces it, a line without one is new, a line left out is
/// removed). What was shipped locks the line's item and location, its quantity's minimum, and the customer and currency.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="OrderNo">The order.</param>
/// <param name="Lines">The whole new line list.</param>
/// <param name="ExpectedVersion">When given and stale, the change is refused.</param>
/// <param name="CustomerId">A new customer, or null.</param>
/// <param name="Currency">A new currency, or null.</param>
/// <param name="OrderDate">A new order date, or null.</param>
/// <param name="LocationCode">A new default location, or null.</param>
/// <param name="RequestedDate">A new requested date, or null.</param>
/// <param name="CustomerReference">A new customer reference, or null.</param>
[ContractName("sales.change-order")]
[Hint("en", "Changes a sales order; lines left out are removed. Leave `unitPrice` out to let the company's price rule set it; an explicit price always wins.")]
[Hint("et", "Muudab müügitellimust; välja jäetud read eemaldatakse. Jäta `unitPrice` välja, et selle määraks ettevõtte hinnareegel; sisestatud hind kehtib alati.")]
[Label("en", "Change sales order")]
[Label("et", "Muuda müügitellimust")]
public sealed record ChangeSalesOrder(
    Guid CommandId,
    [Label("en", "Order no."), Label("et", "Tellimuse nr"), Reference(OrderReadNames.SalesOrder)] string OrderNo,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<SalesOrderLineInput> Lines,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long? ExpectedVersion = null,
    [Label("en", "Customer"), Label("et", "Klient"), Reference(SalesReadNames.Customer)] Guid? CustomerId = null,
    [Label("en", "Currency"), Label("et", "Valuuta"), Reference(FinanceReadNames.Currency)] string? Currency = null,
    [Label("en", "Order date"), Label("et", "Tellimuse kuupäev")] DateOnly? OrderDate = null,
    [Label("en", "Location"), Label("et", "Ladu"), Reference(InventoryReadNames.Location)] string? LocationCode = null,
    [Label("en", "Requested date"), Label("et", "Soovitud kuupäev")] DateOnly? RequestedDate = null,
    [Label("en", "Customer reference"), Label("et", "Kliendi viide")] string? CustomerReference = null) : Command(CommandId);

/// <summary>Releases a sales order (<c>sales.release-order</c>): confirmed to the customer, shipments allowed; records the released version.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="OrderNo">The order.</param>
[ContractName("sales.release-order")]
[Label("en", "Release sales order")]
[Label("et", "Kinnita müügitellimus")]
public sealed record ReleaseSalesOrder(
    Guid CommandId,
    [Label("en", "Order no."), Label("et", "Tellimuse nr"), Reference(OrderReadNames.SalesOrder)] string OrderNo) : Command(CommandId);

/// <summary>Cancels a sales order nothing was ever shipped on (<c>sales.cancel-order</c>); final. Needs a reason.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="OrderNo">The order.</param>
[ContractName("sales.cancel-order")]
[RequiresReason]
[Label("en", "Cancel sales order")]
[Label("et", "Tühista müügitellimus")]
public sealed record CancelSalesOrder(
    Guid CommandId,
    [Label("en", "Order no."), Label("et", "Tellimuse nr"), Reference(OrderReadNames.SalesOrder)] string OrderNo) : Command(CommandId);

/// <summary>
/// Closes a sales order (<c>sales.close-order</c>): what is outstanding is no longer to be shipped; shipments are refused,
/// invoicing and reversals continue. Needs a reason. Reopening is its compensating command.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="OrderNo">The order.</param>
[ContractName("sales.close-order")]
[RequiresReason]
[Label("en", "Close sales order")]
[Label("et", "Sulge müügitellimus")]
public sealed record CloseSalesOrder(
    Guid CommandId,
    [Label("en", "Order no."), Label("et", "Tellimuse nr"), Reference(OrderReadNames.SalesOrder)] string OrderNo) : Command(CommandId);

/// <summary>Takes a closed sales order back to released (<c>sales.reopen-order</c>), the compensating command of close.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="OrderNo">The order.</param>
[ContractName("sales.reopen-order")]
[Label("en", "Reopen sales order")]
[Label("et", "Ava müügitellimus uuesti")]
public sealed record ReopenSalesOrder(
    Guid CommandId,
    [Label("en", "Order no."), Label("et", "Tellimuse nr"), Reference(OrderReadNames.SalesOrder)] string OrderNo) : Command(CommandId);

/// <summary>One line of a sales shipment.</summary>
/// <param name="OrderLineNo">The order line shipped.</param>
/// <param name="Quantity">Above 0; with the shipment's other lines of the order line, at most what is outstanding.</param>
/// <param name="Bin">The bin, at a location that requires bins.</param>
/// <param name="Lot">The lot of a lot item.</param>
/// <param name="Serials">The serial numbers of a serial item, one per unit.</param>
public sealed record SalesShipmentLineInput(
    [Label("en", "Order line no."), Label("et", "Tellimuse rea nr"), Reference(OrderReadNames.SalesOrderLine)] int OrderLineNo,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Bin"), Label("et", "Riiul"), Reference(InventoryReadNames.Bin)] string? Bin = null,
    [Label("en", "Lot"), Label("et", "Partii"), Reference(InventoryReadNames.Lot)] string? Lot = null,
    [Label("en", "Serial numbers"), Label("et", "Seerianumbrid")] IReadOnlyList<string>? Serials = null);

/// <summary>
/// Posts a sales shipment (<c>sales.post-shipment</c>): draws a number from series <see cref="OrderNumberSeries.Shipment"/>,
/// takes the goods out of stock at the average cost (the provisional value) and debits shipped not invoiced (SNI), with
/// the customer as party and the order line's dimensions; the cost of goods sold is the movement's cost-adjustment offset.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="OrderNo">The order: released.</param>
/// <param name="PostingDate">In an open period, never before a stock stream's latest movement.</param>
/// <param name="Lines">The lines.</param>
[ContractName("sales.post-shipment")]
[Keywords("en", "shipment", "ship", "delivery")]
[Keywords("et", "lähetus", "saatmine", "tarne")]
[Label("en", "Post shipment")]
[Label("et", "Konteeri lähetus")]
public sealed record PostSalesShipment(
    Guid CommandId,
    [Label("en", "Order no."), Label("et", "Tellimuse nr"), Reference(OrderReadNames.SalesOrder)] string OrderNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<SalesShipmentLineInput> Lines) : Command(CommandId);

/// <summary>
/// Reverses a whole sales shipment (<c>sales.reverse-shipment</c>), its compensating command: each line comes back into
/// stock at its own value (valuation follows the shipment line) and SNI is credited the full line value, under the
/// shipment's number. Refused while any line is invoiced. Draws no number. Needs a reason.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ShipmentNo">The shipment.</param>
/// <param name="PostingDate">Not before the shipment, nor a stock stream's latest movement.</param>
[ContractName("sales.reverse-shipment")]
[RequiresReason]
[Label("en", "Reverse shipment")]
[Label("et", "Tühista lähetus")]
public sealed record ReverseSalesShipment(
    Guid CommandId,
    [Label("en", "Shipment no."), Label("et", "Lähetuse nr"), Reference(OrderReadNames.SalesShipment)] string ShipmentNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate) : Command(CommandId);
