using NewDay.Kernel;
using NewDay.Modules.Inventory;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Orders;

/// <summary>One line of a return shipment to a vendor (O3).</summary>
/// <param name="ReceiptNo">The receipt the goods came in on.</param>
/// <param name="ReceiptLineNo">The receipt line.</param>
/// <param name="Quantity">Above 0; with the return's other lines of the receipt line, at most what was received and not returned.</param>
/// <param name="Bin">The bin the goods leave from, at a location that requires bins.</param>
/// <param name="Lot">The lot of a lot item.</param>
/// <param name="Serials">The serial numbers of a serial item, one per unit: ones the receipt line received.</param>
public sealed record PurchaseReturnShipmentLineInput(
    [Label("en", "Receipt no."), Label("et", "Vastuvõtu nr"), Reference(OrderReadNames.PurchaseReceipt)] string ReceiptNo,
    [Label("en", "Receipt line no."), Label("et", "Vastuvõtu rea nr")] int ReceiptLineNo,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Bin"), Label("et", "Riiul"), Reference(InventoryReadNames.Bin)] string? Bin = null,
    [Label("en", "Lot"), Label("et", "Partii"), Reference(InventoryReadNames.Lot)] string? Lot = null,
    [Label("en", "Serial numbers"), Label("et", "Seerianumbrid")] IReadOnlyList<string>? Serials = null);

/// <summary>
/// Posts a return shipment to a vendor (<c>purchase.post-return-shipment</c>, docs/specs/orders.md OR160–OR166): draws a
/// number from series <see cref="OrderNumberSeries.PurchaseReturn"/> and takes the goods out of stock fixed to the receipt
/// line's value (capped at what the stream holds). The uninvoiced part debits GRNI by the receipt line's take; the
/// invoiced part debits GRNI by its invoiced cost, returned and not credited until the vendor's credit memo matches it.
/// A return does not reopen the order.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="VendorId">The vendor: the receipts' vendor.</param>
/// <param name="PostingDate">In an open period, never before a stock stream's latest movement.</param>
/// <param name="Lines">The lines.</param>
[ContractName("purchase.post-return-shipment")]
[Keywords("en", "return to vendor", "purchase return")]
[Keywords("et", "tagastus hankijale", "ostutagastus")]
[Label("en", "Post return to vendor")]
[Label("et", "Konteeri tagastus hankijale")]
public sealed record PostPurchaseReturnShipment(
    Guid CommandId,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference(PurchaseReadNames.Vendor)] Guid VendorId,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<PurchaseReturnShipmentLineInput> Lines) : Command(CommandId);

/// <summary>
/// Reverses a whole return shipment to a vendor (<c>purchase.reverse-return-shipment</c>), its compensating command: the
/// goods come back at the return's value and GRNI is given back. Refused while a vendor credit memo is matched to it.
/// Draws no number. Needs a reason.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ReturnShipmentNo">The return shipment.</param>
/// <param name="PostingDate">Not before the return, nor a stock stream's latest movement.</param>
[ContractName("purchase.reverse-return-shipment")]
[RequiresReason]
[Label("en", "Reverse return to vendor")]
[Label("et", "Tühista tagastus hankijale")]
public sealed record ReversePurchaseReturnShipment(
    Guid CommandId,
    [Label("en", "Return no."), Label("et", "Tagastuse nr"), Reference(OrderReadNames.PurchaseReturn)] string ReturnShipmentNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate) : Command(CommandId);

/// <summary>One line of a return receipt from a customer (O3).</summary>
/// <param name="ShipmentNo">The shipment the goods left on.</param>
/// <param name="ShipmentLineNo">The shipment line.</param>
/// <param name="Quantity">Above 0; with the return's other lines of the shipment line, at most what was shipped and not returned.</param>
/// <param name="Bin">The bin the goods come back into, at a location that requires bins.</param>
/// <param name="Lot">The lot of a lot item.</param>
/// <param name="Serials">The serial numbers of a serial item, one per unit: ones the shipment line shipped.</param>
public sealed record SalesReturnReceiptLineInput(
    [Label("en", "Shipment no."), Label("et", "Lähetuse nr"), Reference(OrderReadNames.SalesShipment)] string ShipmentNo,
    [Label("en", "Shipment line no."), Label("et", "Lähetuse rea nr")] int ShipmentLineNo,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Bin"), Label("et", "Riiul"), Reference(InventoryReadNames.Bin)] string? Bin = null,
    [Label("en", "Lot"), Label("et", "Partii"), Reference(InventoryReadNames.Lot)] string? Lot = null,
    [Label("en", "Serial numbers"), Label("et", "Seerianumbrid")] IReadOnlyList<string>? Serials = null);

/// <summary>
/// Posts a return receipt from a customer (<c>sales.post-return-receipt</c>, docs/specs/orders.md OR150–OR155): draws a
/// number from series <see cref="OrderNumberSeries.SalesReturn"/> and brings the goods back at their share of the shipment
/// line's value (valuation follows). The uninvoiced part credits SNI, the invoiced rest the cost of goods sold, both with
/// the customer as party. The customer's money comes back by a credit memo. A return does not reopen the order.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="CustomerId">The customer: the shipments' customer.</param>
/// <param name="PostingDate">In an open period, never before a stock stream's latest movement.</param>
/// <param name="Lines">The lines.</param>
[ContractName("sales.post-return-receipt")]
[Keywords("en", "customer return", "sales return", "RMA")]
[Keywords("et", "kliendi tagastus", "müügitagastus")]
[Label("en", "Post customer return")]
[Label("et", "Konteeri kliendi tagastus")]
public sealed record PostSalesReturnReceipt(
    Guid CommandId,
    [Label("en", "Customer"), Label("et", "Klient"), Reference(SalesReadNames.Customer)] Guid CustomerId,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<SalesReturnReceiptLineInput> Lines) : Command(CommandId);

/// <summary>
/// Reverses a whole return receipt from a customer (<c>sales.reverse-return-receipt</c>), its compensating command: the
/// goods leave again at the return's value, and SNI and COGS are given back. Refused while a credit memo names it. Draws
/// no number. Needs a reason.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ReturnReceiptNo">The return receipt.</param>
/// <param name="PostingDate">Not before the return, nor a stock stream's latest movement.</param>
[ContractName("sales.reverse-return-receipt")]
[RequiresReason]
[Label("en", "Reverse customer return")]
[Label("et", "Tühista kliendi tagastus")]
public sealed record ReverseSalesReturnReceipt(
    Guid CommandId,
    [Label("en", "Return no."), Label("et", "Tagastuse nr"), Reference(OrderReadNames.SalesReturn)] string ReturnReceiptNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate) : Command(CommandId);
