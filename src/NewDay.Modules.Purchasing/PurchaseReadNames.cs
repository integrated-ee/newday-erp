namespace NewDay.Modules.Purchasing;

/// <summary>Names of the purchasing module's read surface: record entities, queries and lookups.</summary>
public static class PurchaseReadNames
{
    /// <summary>The vendor record (<c>/records/vendor/{vendorId}</c>) and lookup.</summary>
    public const string Vendor = "vendor";

    /// <summary>The posted purchase invoice record (<c>/records/purchase-invoice/{number}</c>) and lookup.</summary>
    public const string Invoice = "purchase-invoice";

    /// <summary>The posted purchase credit memo record (<c>/records/purchase-credit-memo/{number}</c>).</summary>
    public const string CreditMemo = "purchase-credit-memo";

    /// <summary>The vendors of the company, by name.</summary>
    public const string VendorList = "vendor.list";

    /// <summary>The posted purchase invoices of the company, newest first (posting date, then number, descending); filter <c>vendorId</c>.</summary>
    public const string InvoiceList = "purchase.invoice-list";

    /// <summary>The posted purchase credit memos of the company, newest first (posting date, then number, descending); filters <c>vendorId</c>, <c>invoiceNo</c>.</summary>
    public const string CreditMemoList = "purchase.credit-memo-list";

    /// <summary>Lookup of vendor posting groups (finance setup): id = label = code, detail = description.</summary>
    public const string VendorPostingGroup = "vendor-posting-group";

    /// <summary>
    /// The lookup of receipts with lines not yet invoiced (filter <c>vendorId</c>), which a purchase invoice line names
    /// in <c>receiptNo</c>; the orders module provides it (docs/specs/orders.md, "Contracts and web").
    /// </summary>
    public const string ReceiptToInvoice = "purchase-receipt-to-invoice";

    /// <summary>The lookup of a receipt's lines not yet invoiced (filter <c>receiptNo</c>); the orders module provides it.</summary>
    public const string ReceiptLineToInvoice = "purchase-receipt-line-to-invoice";

    /// <summary>
    /// The lookup of returns to vendors with lines not yet credited (filter <c>vendorId</c>), which a standalone credit memo
    /// line names in <c>returnShipmentNo</c>; the orders module provides it (docs/specs/orders.md S3).
    /// </summary>
    public const string ReturnToCredit = "purchase-return-to-credit";

    /// <summary>The lookup of a return's lines not yet credited (filter <c>returnShipmentNo</c>); the orders module provides it.</summary>
    public const string ReturnLineToCredit = "purchase-return-line-to-credit";
}
