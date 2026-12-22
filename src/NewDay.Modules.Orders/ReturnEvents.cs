using System.Text.Json.Serialization;
using NewDay.Kernel;

namespace NewDay.Modules.Orders;

/// <summary>One line of a return shipment to a vendor (docs/specs/orders.md §9, O3).</summary>
/// <param name="LineNo">The return line, 1, 2, … in the order of the command's lines.</param>
/// <param name="ReceiptNo">The receipt returned from.</param>
/// <param name="ReceiptLineNo">The receipt line.</param>
/// <param name="OrderNo">The receipt's order.</param>
/// <param name="OrderLineNo">The order line.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Bin">The bin, or null.</param>
/// <param name="Lot">The lot, or null.</param>
/// <param name="Serials">The serial numbers, or null.</param>
/// <param name="Quantity">The quantity returned.</param>
/// <param name="Value">The stock value out, positive (fixed to the receipt line, capped at what the stream held).</param>
/// <param name="UninvoicedQuantity">The part not yet invoiced: min(quantity, the receipt line's uninvoiced quantity).</param>
/// <param name="UninvoicedValue">The receipt line's GRNI take for it.</param>
/// <param name="InvoicedQuantity">The invoiced rest: returned, not credited until the vendor's credit memo.</param>
/// <param name="InvoicedValue">Its invoiced cost, the take of what the invoices hold of the receipt line.</param>
/// <param name="UnitPrice">The receipt line's unit price in the order currency.</param>
/// <param name="Currency">The order currency.</param>
/// <param name="GrniAccount">The GRNI account debited.</param>
/// <param name="GrniDimensions">The receipt line's dimensions.</param>
/// <param name="ProductGroup">The item's product posting group.</param>
/// <param name="AdjustmentAccount">The inventory adjustment account of the capped part.</param>
/// <param name="StockVersion">The stock stream version of the line's movement.</param>
/// <param name="StockLine">The line within that movement.</param>
/// <param name="PurchasePriceVarianceAccount">A standard item's purchase price variance account (manufacturing M1), else null.</param>
/// <param name="PurchasePriceVariance">A standard item's rule value minus the receipt value taken, posted on that account with the vendor; 0 for other items.</param>
public sealed record PurchaseReturnShipmentPostedLine(
    int LineNo,
    string ReceiptNo,
    int ReceiptLineNo,
    string OrderNo,
    int OrderLineNo,
    string ItemNo,
    string LocationCode,
    string? Bin,
    string? Lot,
    IReadOnlyList<string>? Serials,
    decimal Quantity,
    decimal Value,
    decimal UninvoicedQuantity,
    decimal UninvoicedValue,
    decimal InvoicedQuantity,
    decimal InvoicedValue,
    decimal UnitPrice,
    string Currency,
    string GrniAccount,
    Dimensions GrniDimensions,
    string ProductGroup,
    string AdjustmentAccount,
    long StockVersion,
    int StockLine,
    string? PurchasePriceVarianceAccount = null,
    decimal PurchasePriceVariance = 0m);

/// <summary>A return shipment to a vendor was posted (in <c>purchase-return/{company}:{no}</c>).</summary>
/// <param name="No">The return shipment number.</param>
/// <param name="VendorId">The vendor.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="Lines">The lines.</param>
[ContractName("purchase.return-shipment-posted")]
[Label("et", "Tagastus hankijale konteeritud")]
public sealed record PurchaseReturnShipmentPosted(string No, Guid VendorId, DateOnly PostingDate, IReadOnlyList<PurchaseReturnShipmentPostedLine> Lines) : Event;

/// <summary>A return shipment to a vendor was reversed.</summary>
/// <param name="ReturnShipmentNo">The return shipment.</param>
/// <param name="PostingDate">The reversal's date.</param>
[ContractName("purchase.return-shipment-reversed")]
[Label("et", "Tagastus hankijale tühistatud")]
public sealed record PurchaseReturnShipmentReversed(string ReturnShipmentNo, DateOnly PostingDate) : Event;

/// <summary>What a vendor credit memo took of one return line, or what its reversal gave back.</summary>
/// <param name="LineNo">The return line.</param>
/// <param name="Quantity">The quantity credited.</param>
/// <param name="Cleared">The GRNI credited: the take of the line's not-credited (quantity, value).</param>
/// <param name="Amount">The credit's amount A in the accounting currency.</param>
/// <param name="Difference">A − Cleared, on the price-difference account.</param>
public sealed record ReturnCreditedLine(int LineNo, decimal Quantity, decimal Cleared, decimal Amount, decimal Difference);

/// <summary>The vendor's standalone credit memo matched lines of the return (in the return stream, S3).</summary>
/// <param name="ReturnShipmentNo">The return shipment.</param>
/// <param name="CreditMemoNo">The credit memo.</param>
/// <param name="PostingDate">The credit memo's posting date.</param>
/// <param name="Lines">The lines credited.</param>
[ContractName("purchase.return-shipment-credited")]
[Label("et", "Tagastus hankijale krediteeritud")]
public sealed record PurchaseReturnShipmentCredited(string ReturnShipmentNo, string CreditMemoNo, DateOnly PostingDate, IReadOnlyList<ReturnCreditedLine> Lines) : Event;

/// <summary>The reversal of a vendor credit memo matched to the return gave back what it took (in the return stream).</summary>
/// <param name="ReturnShipmentNo">The return shipment.</param>
/// <param name="CreditMemoNo">The credit memo reversed.</param>
/// <param name="PostingDate">The reversal's date.</param>
/// <param name="Lines">The credits given back.</param>
[ContractName("purchase.return-shipment-credit-reversed")]
[Label("et", "Tagastuse kreediti tühistamine")]
public sealed record PurchaseReturnShipmentCreditReversed(string ReturnShipmentNo, string CreditMemoNo, DateOnly PostingDate, IReadOnlyList<ReturnCreditedLine> Lines) : Event;

/// <summary>What a return took of one receipt line, or what its reversal gave back.</summary>
/// <param name="LineNo">The receipt line.</param>
/// <param name="ReturnLineNo">The return line.</param>
/// <param name="Quantity">The quantity returned.</param>
/// <param name="UninvoicedQuantity">The uninvoiced part.</param>
/// <param name="UninvoicedValue">Its GRNI take.</param>
/// <param name="InvoicedQuantity">The invoiced part.</param>
/// <param name="InvoicedValue">Its invoiced cost.</param>
public sealed record ReceiptReturnedLine(int LineNo, int ReturnLineNo, decimal Quantity, decimal UninvoicedQuantity, decimal UninvoicedValue, decimal InvoicedQuantity, decimal InvoicedValue);

/// <summary>A return to the vendor took goods of the receipt's lines (in the receipt stream).</summary>
/// <param name="ReceiptNo">The receipt.</param>
/// <param name="ReturnShipmentNo">The return shipment.</param>
/// <param name="PostingDate">The return's posting date.</param>
/// <param name="Lines">The lines returned.</param>
[ContractName("purchase.receipt-return-posted")]
[Label("et", "Vastuvõtust tagastatud")]
public sealed record PurchaseReceiptReturnPosted(string ReceiptNo, string ReturnShipmentNo, DateOnly PostingDate, IReadOnlyList<ReceiptReturnedLine> Lines) : Event;

/// <summary>The reversal of a return to the vendor gave the receipt's lines back what the return took (in the receipt stream).</summary>
/// <param name="ReceiptNo">The receipt.</param>
/// <param name="ReturnShipmentNo">The return shipment reversed.</param>
/// <param name="PostingDate">The reversal's date.</param>
/// <param name="Lines">The lines given back.</param>
[ContractName("purchase.receipt-return-reversed")]
[Label("et", "Vastuvõtu tagastus tühistatud")]
public sealed record PurchaseReceiptReturnReversed(string ReceiptNo, string ReturnShipmentNo, DateOnly PostingDate, IReadOnlyList<ReceiptReturnedLine> Lines) : Event;

/// <summary>One line of a return receipt from a customer (docs/specs/orders.md §9, O3).</summary>
/// <param name="LineNo">The return line, 1, 2, … in the order of the command's lines.</param>
/// <param name="ShipmentNo">The shipment returned from.</param>
/// <param name="ShipmentLineNo">The shipment line.</param>
/// <param name="OrderNo">The shipment's order.</param>
/// <param name="OrderLineNo">The order line.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Bin">The bin, or null.</param>
/// <param name="Lot">The lot, or null.</param>
/// <param name="Serials">The serial numbers, or null.</param>
/// <param name="Quantity">The quantity returned.</param>
/// <param name="Value">The provisional value back in, positive: the take of the shipment line's not-yet-returned value (I7).</param>
/// <param name="UninvoicedQuantity">The part not yet invoiced: min(quantity, the shipment line's uninvoiced quantity).</param>
/// <param name="UninvoicedValue">Its SNI take, credited to SNI.</param>
/// <param name="InvoicedQuantity">The invoiced rest.</param>
/// <param name="InvoicedValue">Value − UninvoicedValue, credited to COGS.</param>
/// <param name="SniAccount">The shipment line's SNI account.</param>
/// <param name="CogsAccount">The shipment line's COGS account.</param>
/// <param name="Dimensions">The shipment line's dimensions (the SNI and COGS lines').</param>
/// <param name="StockVersion">The stock stream version of the line's movement.</param>
/// <param name="StockLine">The line within that movement.</param>
/// <param name="MovedValue">
/// A standard item's line: the value that went into stock, the standard's where <paramref name="Value"/> is what the shipment took
/// out. Null, and left out, for every other item (there it is <paramref name="Value"/>) and on lines posted before this member
/// came (#922).
/// </param>
public sealed record SalesReturnReceiptPostedLine(
    int LineNo,
    string ShipmentNo,
    int ShipmentLineNo,
    string OrderNo,
    int OrderLineNo,
    string ItemNo,
    string LocationCode,
    string? Bin,
    string? Lot,
    IReadOnlyList<string>? Serials,
    decimal Quantity,
    decimal Value,
    decimal UninvoicedQuantity,
    decimal UninvoicedValue,
    decimal InvoicedQuantity,
    decimal InvoicedValue,
    string SniAccount,
    string CogsAccount,
    Dimensions Dimensions,
    long StockVersion,
    int StockLine,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? MovedValue = null);

/// <summary>A return receipt from a customer was posted (in <c>sales-return/{company}:{no}</c>).</summary>
/// <param name="No">The return receipt number.</param>
/// <param name="CustomerId">The customer.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="Lines">The lines.</param>
[ContractName("sales.return-receipt-posted")]
[Label("et", "Kliendi tagastus konteeritud")]
public sealed record SalesReturnReceiptPosted(string No, Guid CustomerId, DateOnly PostingDate, IReadOnlyList<SalesReturnReceiptPostedLine> Lines) : Event;

/// <summary>A return receipt from a customer was reversed.</summary>
/// <param name="ReturnReceiptNo">The return receipt.</param>
/// <param name="PostingDate">The reversal's date.</param>
[ContractName("sales.return-receipt-reversed")]
[Label("et", "Kliendi tagastus tühistatud")]
public sealed record SalesReturnReceiptReversed(string ReturnReceiptNo, DateOnly PostingDate) : Event;

/// <summary>A quantity of a return line a credit memo named.</summary>
/// <param name="LineNo">The return line.</param>
/// <param name="Quantity">The quantity.</param>
public sealed record ReturnLineQuantity(int LineNo, decimal Quantity);

/// <summary>A credit memo naming lines of the return credited them (in the return stream, S4).</summary>
/// <param name="ReturnReceiptNo">The return receipt.</param>
/// <param name="CreditMemoNo">The credit memo.</param>
/// <param name="PostingDate">The credit memo's posting date.</param>
/// <param name="Lines">The quantities credited.</param>
[ContractName("sales.return-receipt-credited")]
[Label("et", "Kliendi tagastus krediteeritud")]
public sealed record SalesReturnReceiptCredited(string ReturnReceiptNo, string CreditMemoNo, DateOnly PostingDate, IReadOnlyList<ReturnLineQuantity> Lines) : Event;

/// <summary>The reversal of a credit memo naming lines of the return gave the quantities back (in the return stream).</summary>
/// <param name="ReturnReceiptNo">The return receipt.</param>
/// <param name="CreditMemoNo">The credit memo reversed.</param>
/// <param name="PostingDate">The reversal's date.</param>
/// <param name="Lines">The quantities given back.</param>
[ContractName("sales.return-receipt-credit-reversed")]
[Label("et", "Kliendi tagastuse kreediti tühistamine")]
public sealed record SalesReturnReceiptCreditReversed(string ReturnReceiptNo, string CreditMemoNo, DateOnly PostingDate, IReadOnlyList<ReturnLineQuantity> Lines) : Event;

/// <summary>What a customer return took of one shipment line, or what its reversal gave back.</summary>
/// <param name="LineNo">The shipment line.</param>
/// <param name="ReturnLineNo">The return line.</param>
/// <param name="Quantity">The quantity returned.</param>
/// <param name="Value">The value brought back.</param>
/// <param name="UninvoicedQuantity">The uninvoiced part.</param>
/// <param name="UninvoicedValue">Its SNI take.</param>
public sealed record ShipmentReturnedLine(int LineNo, int ReturnLineNo, decimal Quantity, decimal Value, decimal UninvoicedQuantity, decimal UninvoicedValue);

/// <summary>A customer return brought back goods of the shipment's lines (in the shipment stream).</summary>
/// <param name="ShipmentNo">The shipment.</param>
/// <param name="ReturnReceiptNo">The return receipt.</param>
/// <param name="PostingDate">The return's posting date.</param>
/// <param name="Lines">The lines returned.</param>
[ContractName("sales.shipment-return-posted")]
[Label("et", "Lähetusest tagastatud")]
public sealed record SalesShipmentReturnPosted(string ShipmentNo, string ReturnReceiptNo, DateOnly PostingDate, IReadOnlyList<ShipmentReturnedLine> Lines) : Event;

/// <summary>The reversal of a customer return gave the shipment's lines back what the return took (in the shipment stream).</summary>
/// <param name="ShipmentNo">The shipment.</param>
/// <param name="ReturnReceiptNo">The return receipt reversed.</param>
/// <param name="PostingDate">The reversal's date.</param>
/// <param name="Lines">The lines given back.</param>
[ContractName("sales.shipment-return-reversed")]
[Label("et", "Lähetuse tagastus tühistatud")]
public sealed record SalesShipmentReturnReversed(string ShipmentNo, string ReturnReceiptNo, DateOnly PostingDate, IReadOnlyList<ShipmentReturnedLine> Lines) : Event;
