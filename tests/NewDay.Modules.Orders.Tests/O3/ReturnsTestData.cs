using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.SalesOrdersTestData;

namespace NewDay.Modules.Orders.Tests;

/// <summary>
/// The O3 commands and reads of docs/specs/orders.md §9 Returns (#139): purchase return shipments (<c>PRT</c>) and the
/// vendor's standalone credit memo matched to a return line (S3), sales return receipts (<c>SRT</c>), and the partial
/// credit memo of a New Day invoice (decision 8, S4). Everything here names the O3 public surface (PUBLIC_SURFACE.md, O3).
/// </summary>
public static class ReturnsTestData
{
    public const string PurchaseReturnSeries = "PRT";
    public const string SalesReturnSeries = "SRT";

    // --- purchase returns -----------------------------------------------------------------------------------------------

    public static PurchaseReturnShipmentLineInput PrtLine(string receiptNo, int receiptLineNo, decimal quantity, string? bin = null, string? lot = null, IReadOnlyList<string>? serials = null) =>
        new(receiptNo, receiptLineNo, quantity, bin, lot, serials);

    public static PostPurchaseReturnShipment ReturnToVendor(Guid vendor, DateOnly date, params PurchaseReturnShipmentLineInput[] lines) =>
        new(Id(), vendor, date, lines);

    public static ReversePurchaseReturnShipment ReverseReturnToVendor(string returnShipmentNo, DateOnly date) => new(Id(), returnShipmentNo, date);

    /// <summary>A vendor credit memo line matched to a return line (S3): no account, the return line named.</summary>
    public static PurchaseLine ForReturn(string returnShipmentNo, int returnLineNo, decimal quantity, decimal unitPrice, string description = "Widget") =>
        new(description, quantity, unitPrice, Account: null, ReturnShipmentNo: returnShipmentNo, ReturnLineNo: returnLineNo);

    /// <summary><c>purchase.post-standalone-credit-memo</c>: the vendor's own credit memo, dated <paramref name="date"/>.</summary>
    public static PostStandalonePurchaseCreditMemo VendorCredit(Guid vendor, string vendorCreditMemoNo, DateOnly date, params PurchaseLine[] lines) =>
        new(Id(), vendor, vendorCreditMemoNo, date, date, lines);

    public static PostStandalonePurchaseCreditMemo VendorCreditIn(string currency, Guid vendor, string vendorCreditMemoNo, DateOnly date, params PurchaseLine[] lines) =>
        new(Id(), vendor, vendorCreditMemoNo, date, date, lines, Currency: currency);

    // --- sales returns ----------------------------------------------------------------------------------------------------

    public static SalesReturnReceiptLineInput SrtLine(string shipmentNo, int shipmentLineNo, decimal quantity, string? bin = null, string? lot = null, IReadOnlyList<string>? serials = null) =>
        new(shipmentNo, shipmentLineNo, quantity, bin, lot, serials);

    public static PostSalesReturnReceipt ReturnFromCustomer(Guid customer, DateOnly date, params SalesReturnReceiptLineInput[] lines) =>
        new(Id(), customer, date, lines);

    public static ReverseSalesReturnReceipt ReverseReturnFromCustomer(string returnReceiptNo, DateOnly date) => new(Id(), returnReceiptNo, date);

    // --- the partial credit memo (S4) ---------------------------------------------------------------------------------

    public static SalesCreditMemoLine CmLine(int invoiceLineNo, decimal quantity, string? returnReceiptNo = null, int? returnLineNo = null) =>
        new(invoiceLineNo, quantity, returnReceiptNo, returnLineNo);

    public static PostSalesCreditMemo PartialCreditMemo(string invoiceNo, DateOnly date, params SalesCreditMemoLine[] lines) =>
        new(Id(), invoiceNo, date, Lines: lines);

    // --- the spec's O3 givens ---------------------------------------------------------------------------------------------

    /// <summary>OR150: 7 Nov, C1, SH-1 line 1, W 2 into A-01. Gives SRT-1 (given OR103).</summary>
    public static PostSalesReturnReceipt Or150() => ReturnFromCustomer(C1, Nov(7), SrtLine("SH-1", 1, 2m, A01));

    /// <summary>OR160: 6 Nov, V1, GR-2 line 1, W 1 from A-02. Gives PRT-1 (given G-PR).</summary>
    public static PostPurchaseReturnShipment Or160() => ReturnToVendor(V1, Nov(6), PrtLine("GR-2", 1, 1m, A02));

    /// <summary>OR161: GR-1 line 1 (invoiced by OR50) W 2 from A-01, dated 6 Nov.</summary>
    public static PostPurchaseReturnShipment Or161() => ReturnToVendor(V1, Nov(6), PrtLine("GR-1", 1, 2m, A01));

    // --- reading ------------------------------------------------------------------------------------------------------------

    public static StreamId Prt(string no) => OrderStreams.PurchaseReturn(Company, no);

    public static StreamId Srt(string no) => OrderStreams.SalesReturn(Company, no);

    /// <summary>Every entry line (primary ledger) of a document as (account, amount, party).</summary>
    public static JournalLine[] DocumentLines(InMemoryKernel kernel, string documentNo) =>
        [.. Entries(kernel, documentNo).SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null)];
}
