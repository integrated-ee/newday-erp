using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Orders;

/// <summary>
/// The streams and rows of the orders module (docs/specs/orders.md, "Streams"). Keys are <c>{company}:{no}</c>; document
/// numbers are escaped, so any number the series draws fits a key.
/// </summary>
public static class OrderStreams
{
    /// <summary>The order posting setup per product group: versioned records.</summary>
    public const string PostingSetupCategory = "order-posting-setup";

    /// <summary>The accounts any order posting setup has named as GRNI or SNI: one append-only row per company.</summary>
    public const string AccountUsesCategory = "order-account-uses";

    /// <summary>The purchase orders: one stream per order.</summary>
    public const string PurchaseOrderCategory = "purchase-order";

    /// <summary>
    /// The list index of open purchase item lines over <see cref="PurchaseOrderCategory"/> (docs/specs/planning.md,
    /// "Changes to other specs"): partition <see cref="OpenItemLinePartition"/>, by expected date, order no., line.
    /// </summary>
    public const string OpenItemLineIndex = "orders.purchase-open-item-lines";

    /// <summary>The partition of <see cref="OpenItemLineIndex"/>: <c>{company:D}|{item}|{location}</c>.</summary>
    /// <param name="company">The company partition (<c>{company:D}</c>).</param>
    /// <param name="itemNo">The item.</param>
    /// <param name="locationCode">The location.</param>
    public static string OpenItemLinePartition(string company, string itemNo, string locationCode) => company + "|" + itemNo + "|" + locationCode;

    /// <summary>
    /// The list index of open sales item lines over <see cref="SalesOrderCategory"/> (docs/specs/planning.md): one entry per
    /// line of a released order with quantity − shipped − closed &gt; 0, partition <see cref="OpenItemLinePartition"/> (the
    /// line's item and location), by requested date (else order date), order no., line. Planning reads its sales demand here.
    /// </summary>
    public const string SalesOpenItemLineIndex = "orders.sales-open-item-lines";

    /// <summary>The purchase receipts: one stream per receipt.</summary>
    public const string PurchaseReceiptCategory = "purchase-receipt";

    /// <summary>What was invoiced per purchase order line: one synchronous row per order, folded from the receipts' invoicing.</summary>
    public const string PurchaseOrderInvoicedCategory = "purchase-order-invoiced";

    /// <summary>The sales orders: one stream per order (O2).</summary>
    public const string SalesOrderCategory = "sales-order";

    /// <summary>The sales shipments: one stream per shipment (O2).</summary>
    public const string SalesShipmentCategory = "sales-shipment";

    /// <summary>What was invoiced per sales order line: one synchronous row per order, folded from the shipments' invoicing.</summary>
    public const string SalesOrderInvoicedCategory = "sales-order-invoiced";

    /// <summary>The return shipments to vendors: one stream per return (O3).</summary>
    public const string PurchaseReturnCategory = "purchase-return";

    /// <summary>The return receipts from customers: one stream per return (O3).</summary>
    public const string SalesReturnCategory = "sales-return";

    private static string Company(CompanyId company) => company.Value.ToString("D", CultureInfo.InvariantCulture);

    /// <summary>The order posting setup record <c>order-posting-setup/{company}:{productGroup}</c>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="productGroup">The product posting group.</param>
    public static StreamId PostingSetup(CompanyId company, string productGroup) => StreamId.For(PostingSetupCategory, Company(company) + ":" + productGroup);

    /// <summary>The company's row of GRNI and SNI accounts, append-only.</summary>
    /// <param name="company">The company.</param>
    public static StreamId AccountUses(CompanyId company) => StreamId.For(AccountUsesCategory, Company(company));

    /// <summary>The purchase order stream <c>purchase-order/{company}:{no}</c>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="no">The order number.</param>
    public static StreamId PurchaseOrder(CompanyId company, string no) => StreamId.For(PurchaseOrderCategory, Company(company) + ":" + Uri.EscapeDataString(no));

    /// <summary>The purchase receipt stream <c>purchase-receipt/{company}:{no}</c>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="no">The receipt number.</param>
    public static StreamId PurchaseReceipt(CompanyId company, string no) => StreamId.For(PurchaseReceiptCategory, Company(company) + ":" + Uri.EscapeDataString(no));

    /// <summary>The row of what was invoiced per line of a purchase order.</summary>
    /// <param name="company">The company.</param>
    /// <param name="orderNo">The order number.</param>
    public static StreamId PurchaseOrderInvoiced(CompanyId company, string orderNo) => StreamId.For(PurchaseOrderInvoicedCategory, InvoicedKey(Company(company), orderNo));

    /// <summary>The sales order stream <c>sales-order/{company}:{no}</c>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="no">The order number.</param>
    public static StreamId SalesOrder(CompanyId company, string no) => StreamId.For(SalesOrderCategory, Company(company) + ":" + Uri.EscapeDataString(no));

    /// <summary>The sales shipment stream <c>sales-shipment/{company}:{no}</c>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="no">The shipment number.</param>
    public static StreamId SalesShipment(CompanyId company, string no) => StreamId.For(SalesShipmentCategory, Company(company) + ":" + Uri.EscapeDataString(no));

    /// <summary>The row of what was invoiced per line of a sales order.</summary>
    /// <param name="company">The company.</param>
    /// <param name="orderNo">The order number.</param>
    public static StreamId SalesOrderInvoiced(CompanyId company, string orderNo) => StreamId.For(SalesOrderInvoicedCategory, InvoicedKey(Company(company), orderNo));

    /// <summary>The purchase return stream <c>purchase-return/{company}:{no}</c> (O3).</summary>
    /// <param name="company">The company.</param>
    /// <param name="no">The return shipment number.</param>
    public static StreamId PurchaseReturn(CompanyId company, string no) => StreamId.For(PurchaseReturnCategory, Company(company) + ":" + Uri.EscapeDataString(no));

    /// <summary>The sales return stream <c>sales-return/{company}:{no}</c> (O3).</summary>
    /// <param name="company">The company.</param>
    /// <param name="no">The return receipt number.</param>
    public static StreamId SalesReturn(CompanyId company, string no) => StreamId.For(SalesReturnCategory, Company(company) + ":" + Uri.EscapeDataString(no));

    /// <summary>The key of an order's invoiced row.</summary>
    internal static string InvoicedKey(string company, string orderNo) => company + ":" + Uri.EscapeDataString(orderNo);

    /// <summary>The company part of a key.</summary>
    internal static string CompanyOf(StreamId stream)
    {
        var colon = stream.Key.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 ? stream.Key[..colon] : stream.Key;
    }
}

/// <summary>The order posting setup of a product group (record <c>order-posting-setup</c>).</summary>
/// <param name="ProductGroup">The product posting group.</param>
/// <param name="GrniAccount">Goods received not invoiced; fixed once set.</param>
/// <param name="ShippedNotInvoicedAccount">Shipped not invoiced; fixed once set.</param>
/// <param name="CogsAccount">Cost of goods sold.</param>
/// <param name="PriceDifferenceAccount">Price difference.</param>
public sealed record OrderPostingSetupState(string ProductGroup, string GrniAccount, string ShippedNotInvoicedAccount, string CogsAccount, string PriceDifferenceAccount);

/// <summary>Every account an order posting setup of the company has named, by role; append-only.</summary>
/// <param name="Grni">The GRNI accounts, in the order first named.</param>
/// <param name="ShippedNotInvoiced">The SNI accounts, in the order first named.</param>
public sealed record OrderAccountUsesRow(IReadOnlyList<string> Grni, IReadOnlyList<string> ShippedNotInvoiced);

/// <summary>A line of a purchase order with what was received against it.</summary>
/// <param name="Line">The line as ordered.</param>
/// <param name="Received">The quantity received, net of reversed receipts.</param>
/// <param name="ClosedQuantity">What closing the order took off the outstanding quantity.</param>
public sealed record PurchaseOrderLineState(PurchaseOrderLine Line, decimal Received, decimal ClosedQuantity);

/// <summary>One version of a purchase order, for its record.</summary>
/// <param name="Version">The order version.</param>
/// <param name="Command">The contract name of the command that made it.</param>
/// <param name="Actor">Who issued the command.</param>
/// <param name="NetTotal">The net total after it.</param>
/// <param name="Lines">The lines after it.</param>
public sealed record PurchaseOrderVersion(long Version, string Command, Actor Actor, decimal NetTotal, IReadOnlyList<PurchaseOrderLine> Lines);

/// <summary>A purchase order (stream <c>purchase-order</c>).</summary>
/// <param name="No">The number.</param>
/// <param name="VendorId">The vendor.</param>
/// <param name="OrderDate">The order date.</param>
/// <param name="Currency">The currency.</param>
/// <param name="LocationCode">The default location.</param>
/// <param name="ExpectedDate">When the goods are expected, or null.</param>
/// <param name="VendorReference">The vendor's reference, or null.</param>
/// <param name="Status">The status.</param>
/// <param name="Version">The order version: the number of order commands (create, change, issue, cancel, close, reopen).</param>
/// <param name="IssuedVersion">The version last issued, or null.</param>
/// <param name="ChangedSinceIssue">True when changed after it was last issued.</param>
/// <param name="EverReceived">True once any receipt was posted, even if reversed since.</param>
/// <param name="NextLineNo">The next new line's number; numbers are never reused.</param>
/// <param name="NetTotal">The sum of the line amounts.</param>
/// <param name="Lines">The lines.</param>
/// <param name="Receipts">The receipts posted for the order, in order.</param>
/// <param name="Versions">Every version.</param>
public sealed record PurchaseOrderState(
    string No,
    Guid VendorId,
    DateOnly OrderDate,
    string Currency,
    string LocationCode,
    DateOnly? ExpectedDate,
    string? VendorReference,
    PurchaseOrderStatus Status,
    long Version,
    long? IssuedVersion,
    bool ChangedSinceIssue,
    bool EverReceived,
    int NextLineNo,
    decimal NetTotal,
    IReadOnlyList<PurchaseOrderLineState> Lines,
    IReadOnlyList<string> Receipts,
    IReadOnlyList<PurchaseOrderVersion> Versions)
{
    /// <summary>The line with a number, or null.</summary>
    /// <param name="lineNo">The line number.</param>
    public PurchaseOrderLineState? Line(int lineNo) => Lines.FirstOrDefault(l => l.Line.LineNo == lineNo);

    /// <summary>What is still expected of a line: nothing once the order is closed or cancelled.</summary>
    /// <param name="line">The line.</param>
    public decimal Outstanding(PurchaseOrderLineState line) =>
        Status is PurchaseOrderStatus.Closed or PurchaseOrderStatus.Cancelled ? 0m : Math.Max(0m, line.Line.Quantity - line.Received);

    /// <summary>Display text naming where the order came from, e.g. <c>PLN-1</c> (docs/specs/planning.md P3); no read looks orders up by it.</summary>
    public string? SourceRef { get; init; }
}

/// <summary>
/// What a credit memo of a matched invoice gave back to a receipt line, one per memo line in the memo's order (review MJ1):
/// its reversal takes exactly this again.
/// </summary>
/// <param name="CreditMemoNo">The credit memo.</param>
/// <param name="LineNo">The receipt line.</param>
/// <param name="Quantity">The quantity given back to GRNI.</param>
/// <param name="Amount">The invoiced cost (A) the memo line credited.</param>
/// <param name="Share">The share of the difference the give-back moved out of stock (signed).</param>
/// <param name="ReturnedQuantity">The returned, invoiced quantity the give-back left out.</param>
/// <param name="ReturnedValue">The invoiced cost (A) of <paramref name="ReturnedQuantity"/>.</param>
/// <param name="Rule">The late-cost rule the give-back followed (the invoice's); its reversal follows it too (erratum E36).</param>
/// <param name="ReturnedCleared">The GRNI value (C) of <paramref name="ReturnedQuantity"/>: its reversal's take keeps it (#605).</param>
public sealed record ReceiptCreditBack(string CreditMemoNo, int LineNo, decimal Quantity, decimal Amount, decimal Share = 0m, decimal ReturnedQuantity = 0m, decimal ReturnedValue = 0m, int? Rule = null, decimal ReturnedCleared = 0m);

/// <summary>A landed-cost charge, credit or charge again on a receipt line (MF123, MF137).</summary>
/// <param name="DocumentNo">The invoice, credit memo or credit memo reversal.</param>
/// <param name="Amount">The signed amount in the accounting currency.</param>
/// <param name="Rule">The late-cost rule it followed (null: rule 1).</param>
public sealed record ReceiptCharge(string DocumentNo, decimal Amount, int? Rule);

/// <summary>What one invoice took of a receipt line and has not given back.</summary>
/// <param name="InvoiceNo">The invoice.</param>
/// <param name="Quantity">q.</param>
/// <param name="Cleared">C.</param>
/// <param name="Amount">A.</param>
/// <param name="Difference">D = A − C.</param>
/// <param name="Share">The share of D the take moved into stock (signed; 0 when none): a credit memo moves at most this back out (review M1).</param>
/// <param name="Rule">The late-cost rule the take's difference followed (erratum E36).</param>
/// <param name="ReturnedQuantity">
/// The returned, invoiced quantity the take already leaves out: a credit memo's reversal takes back only the kept units of a
/// give-back that left returned units out (review MJ1), so its take holds q of the kept units and this many returned units
/// stay counted in the line's <see cref="PurchaseReceiptLineState.ReturnedInvoicedQuantity"/> (#593); 0 for an invoice's take.
/// </param>
/// <param name="ReturnedValue">The invoiced cost (A) of <paramref name="ReturnedQuantity"/>, which <paramref name="Amount"/> leaves out.</param>
/// <param name="ReturnedCleared">
/// The GRNI value (C) of <paramref name="ReturnedQuantity"/>, which <paramref name="Cleared"/> leaves out (#605). A later credit
/// memo treats the take as whole (q + returned quantity at C + this) and leaves out only what is still returned and invoiced,
/// so reversing the return after the memo's reversal gives every unit back at its full C.
/// </param>
public sealed record ReceiptTake(string InvoiceNo, decimal Quantity, decimal Cleared, decimal Amount, decimal Difference, decimal Share = 0m, int? Rule = null, decimal ReturnedQuantity = 0m, decimal ReturnedValue = 0m, decimal ReturnedCleared = 0m);

/// <summary>A receipt line with what is not yet invoiced.</summary>
/// <param name="Line">The line as posted.</param>
/// <param name="NotInvoicedQuantity">The quantity not yet invoiced.</param>
/// <param name="NotInvoicedValue">The receipt value not yet cleared from GRNI.</param>
/// <param name="Takes">The invoices' takes that stand, in order.</param>
/// <param name="Returned">The quantity returned to the vendor by returns that stand (O3).</param>
/// <param name="ReturnedInvoicedQuantity">Of that, the invoiced quantity the returns took.</param>
/// <param name="ReturnedInvoicedValue">The invoiced cost the returns took of the invoices' takes.</param>
/// <param name="Charges">The landed-cost charges, credits and charges again on the line, in order (MF137).</param>
public sealed record PurchaseReceiptLineState(
    PurchaseReceiptPostedLine Line,
    decimal NotInvoicedQuantity,
    decimal NotInvoicedValue,
    IReadOnlyList<ReceiptTake> Takes,
    decimal Returned = 0m,
    decimal ReturnedInvoicedQuantity = 0m,
    decimal ReturnedInvoicedValue = 0m,
    IReadOnlyList<ReceiptCharge>? Charges = null)
{
    /// <summary>The landed-cost charges on the line not yet credited, in the accounting currency (MF137).</summary>
    public decimal Charged => Charges?.Sum(c => c.Amount) ?? 0m;

    /// <summary>The invoiced quantity still with the company: what the invoices hold less what returns took.</summary>
    public decimal InvoicedQuantity => Takes.Sum(t => t.Quantity + t.ReturnedQuantity) - ReturnedInvoicedQuantity;

    /// <summary>The invoiced cost (the invoices' amounts A) still with the company.</summary>
    public decimal InvoicedValue => Takes.Sum(t => t.Amount + t.ReturnedValue) - ReturnedInvoicedValue;
}

/// <summary>A purchase receipt (stream <c>purchase-receipt</c>).</summary>
/// <param name="No">The number.</param>
/// <param name="OrderNo">The order.</param>
/// <param name="VendorId">The vendor.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="VendorDeliveryNote">The vendor's delivery note, or null.</param>
/// <param name="Opening">True for an opening receipt.</param>
/// <param name="Currency">The order currency.</param>
/// <param name="ReversedOn">The reversal's date, or null.</param>
/// <param name="Lines">The lines.</param>
/// <param name="Returns">The returns that took from the lines and stand (O3); null when none ever did.</param>
/// <param name="CreditBacks">What credit memos of matched invoices gave back per line (review MJ1); null when none did.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record PurchaseReceiptState(
    string No,
    string OrderNo,
    Guid VendorId,
    DateOnly PostingDate,
    string? VendorDeliveryNote,
    bool Opening,
    string Currency,
    DateOnly? ReversedOn,
    IReadOnlyList<PurchaseReceiptLineState> Lines,
    IReadOnlyList<string>? Returns = null,
    IReadOnlyList<ReceiptCreditBack>? CreditBacks = null)
{
    /// <summary>The line with a number, or null.</summary>
    /// <param name="lineNo">The receipt line number.</param>
    public PurchaseReceiptLineState? Line(int lineNo) => Lines.FirstOrDefault(l => l.Line.LineNo == lineNo);
}

/// <summary>What was invoiced per line of a purchase order (row <c>purchase-order-invoiced</c>).</summary>
/// <param name="OrderNo">The order.</param>
/// <param name="Lines">The invoiced quantity per order line, by line number.</param>
public sealed record PurchaseOrderInvoicedRow(string OrderNo, IReadOnlyList<OrderLineQuantity> Lines)
{
    /// <summary>The quantity invoiced of a line.</summary>
    /// <param name="lineNo">The order line.</param>
    public decimal Of(int lineNo) => Lines.Where(l => l.LineNo == lineNo).Sum(l => l.Quantity);
}

/// <summary>A line of a sales order with what was shipped against it.</summary>
/// <param name="Line">The line as ordered.</param>
/// <param name="Shipped">The quantity shipped, net of reversed shipments.</param>
/// <param name="ClosedQuantity">What closing the order took off the outstanding quantity.</param>
public sealed record SalesOrderLineState(SalesOrderLine Line, decimal Shipped, decimal ClosedQuantity);

/// <summary>One version of a sales order, for its record.</summary>
/// <param name="Version">The order version.</param>
/// <param name="Command">The contract name of the command that made it.</param>
/// <param name="Actor">Who issued the command.</param>
/// <param name="NetTotal">The net total after it.</param>
/// <param name="Lines">The lines after it.</param>
public sealed record SalesOrderVersion(long Version, string Command, Actor Actor, decimal NetTotal, IReadOnlyList<SalesOrderLine> Lines);

/// <summary>A sales order (stream <c>sales-order</c>).</summary>
/// <param name="No">The number.</param>
/// <param name="CustomerId">The customer.</param>
/// <param name="OrderDate">The order date.</param>
/// <param name="Currency">The currency.</param>
/// <param name="LocationCode">The default location.</param>
/// <param name="RequestedDate">When the customer wants the goods, or null.</param>
/// <param name="CustomerReference">The customer's reference, or null.</param>
/// <param name="Status">The status.</param>
/// <param name="Version">The order version: the number of order commands (create, change, release, cancel, close, reopen).</param>
/// <param name="ReleasedVersion">The version last released, or null.</param>
/// <param name="ChangedSinceRelease">True when changed after it was last released.</param>
/// <param name="EverShipped">True once any shipment was posted, even if reversed since.</param>
/// <param name="NextLineNo">The next new line's number; numbers are never reused.</param>
/// <param name="NetTotal">The sum of the line amounts.</param>
/// <param name="Lines">The lines.</param>
/// <param name="Shipments">The shipments posted for the order, in order.</param>
/// <param name="Versions">Every version.</param>
public sealed record SalesOrderState(
    string No,
    Guid CustomerId,
    DateOnly OrderDate,
    string Currency,
    string LocationCode,
    DateOnly? RequestedDate,
    string? CustomerReference,
    SalesOrderStatus Status,
    long Version,
    long? ReleasedVersion,
    bool ChangedSinceRelease,
    bool EverShipped,
    int NextLineNo,
    decimal NetTotal,
    IReadOnlyList<SalesOrderLineState> Lines,
    IReadOnlyList<string> Shipments,
    IReadOnlyList<SalesOrderVersion> Versions)
{
    /// <summary>The line with a number, or null.</summary>
    /// <param name="lineNo">The line number.</param>
    public SalesOrderLineState? Line(int lineNo) => Lines.FirstOrDefault(l => l.Line.LineNo == lineNo);

    /// <summary>What is still to ship of a line: nothing once the order is closed or cancelled.</summary>
    /// <param name="line">The line.</param>
    public decimal Outstanding(SalesOrderLineState line) =>
        Status is SalesOrderStatus.Closed or SalesOrderStatus.Cancelled ? 0m : Math.Max(0m, line.Line.Quantity - line.Shipped);
}

/// <summary>What one invoice took of a shipment line and has not given back.</summary>
/// <param name="InvoiceNo">The invoice.</param>
/// <param name="Quantity">The quantity.</param>
/// <param name="Value">The SNI take (the COGS posted).</param>
/// <param name="CogsAccount">The cost of goods sold account posted.</param>
/// <param name="Dimensions">The dimensions of the COGS line.</param>
public sealed record ShipmentTake(string InvoiceNo, decimal Quantity, decimal Value, string CogsAccount, Dimensions Dimensions);

/// <summary>A shipment line with what is not yet invoiced.</summary>
/// <param name="Line">The line as posted.</param>
/// <param name="NotInvoicedQuantity">The quantity not yet invoiced.</param>
/// <param name="NotInvoicedValue">The shipment value not yet taken from SNI.</param>
/// <param name="Takes">The invoices' takes that stand, in order.</param>
/// <param name="Returned">The quantity the customer returned by returns that stand (O3).</param>
/// <param name="ReturnedValue">The value those returns brought back.</param>
public sealed record SalesShipmentLineState(
    SalesShipmentPostedLine Line,
    decimal NotInvoicedQuantity,
    decimal NotInvoicedValue,
    IReadOnlyList<ShipmentTake> Takes,
    decimal Returned = 0m,
    decimal ReturnedValue = 0m);

/// <summary>A sales shipment (stream <c>sales-shipment</c>).</summary>
/// <param name="No">The number.</param>
/// <param name="OrderNo">The order.</param>
/// <param name="CustomerId">The customer.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="Currency">The order currency.</param>
/// <param name="ReversedOn">The reversal's date, or null.</param>
/// <param name="Lines">The lines.</param>
/// <param name="Returns">The returns that took from the lines and stand (O3); null when none ever did.</param>
/// <param name="CreditBacks">What credit memos gave back to SNI per line (O3, review M1/M2), so a memo's reversal takes
/// exactly that again; null until a credit memo gives something back.</param>
public sealed record SalesShipmentState(
    string No,
    string OrderNo,
    Guid CustomerId,
    DateOnly PostingDate,
    string Currency,
    DateOnly? ReversedOn,
    IReadOnlyList<SalesShipmentLineState> Lines,
    IReadOnlyList<string>? Returns = null,
    IReadOnlyList<ShipmentCreditBack>? CreditBacks = null)
{
    /// <summary>The line with a number, or null.</summary>
    /// <param name="lineNo">The shipment line number.</param>
    public SalesShipmentLineState? Line(int lineNo) => Lines.FirstOrDefault(l => l.Line.LineNo == lineNo);
}

/// <summary>The quantity of an order an invoice holds.</summary>
/// <param name="InvoiceNo">The invoice.</param>
/// <param name="Quantity">The quantity it invoiced and that is not credited.</param>
public sealed record OrderInvoiceQuantity(string InvoiceNo, decimal Quantity);

/// <summary>What was invoiced per line of a sales order (row <c>sales-order-invoiced</c>).</summary>
/// <param name="OrderNo">The order.</param>
/// <param name="Lines">The invoiced quantity per order line, by line number.</param>
/// <param name="Invoices">The invoices of the order, in the order first matched, with the quantity each holds.</param>
public sealed record SalesOrderInvoicedRow(string OrderNo, IReadOnlyList<OrderLineQuantity> Lines, IReadOnlyList<OrderInvoiceQuantity> Invoices)
{
    /// <summary>The quantity invoiced of a line.</summary>
    /// <param name="lineNo">The order line.</param>
    public decimal Of(int lineNo) => Lines.Where(l => l.LineNo == lineNo).Sum(l => l.Quantity);
}

/// <summary>What one vendor credit memo took of a return line and has not given back (O3).</summary>
/// <param name="CreditMemoNo">The credit memo.</param>
/// <param name="Quantity">The quantity credited.</param>
/// <param name="Cleared">The GRNI cleared.</param>
/// <param name="Amount">The credited amount A in the accounting currency.</param>
/// <param name="Difference">A − Cleared.</param>
public sealed record ReturnCredit(string CreditMemoNo, decimal Quantity, decimal Cleared, decimal Amount, decimal Difference);

/// <summary>A return line with what is not yet credited by the vendor (O3).</summary>
/// <param name="Line">The posted line.</param>
/// <param name="NotCreditedQuantity">The invoiced quantity returned and not credited.</param>
/// <param name="NotCreditedValue">Its GRNI debit not yet cleared.</param>
/// <param name="Credits">The vendor credits that took from the line and stand.</param>
public sealed record PurchaseReturnLineState(PurchaseReturnShipmentPostedLine Line, decimal NotCreditedQuantity, decimal NotCreditedValue, IReadOnlyList<ReturnCredit> Credits);

/// <summary>A return shipment to a vendor (stream <c>purchase-return</c>, O3).</summary>
/// <param name="No">The number.</param>
/// <param name="VendorId">The vendor.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="ReversedOn">The reversal's date, or null.</param>
/// <param name="Lines">The lines.</param>
public sealed record PurchaseReturnState(string No, Guid VendorId, DateOnly PostingDate, DateOnly? ReversedOn, IReadOnlyList<PurchaseReturnLineState> Lines)
{
    /// <summary>The line with a number, or null.</summary>
    /// <param name="lineNo">The return line number.</param>
    public PurchaseReturnLineState? Line(int lineNo) => Lines.FirstOrDefault(l => l.Line.LineNo == lineNo);
}

/// <summary>A return line from a customer with what credit memos credited against it (O3).</summary>
/// <param name="Line">The posted line.</param>
/// <param name="Credited">The quantity credit memos credited against the line and that still stand.</param>
/// <param name="Credits">Those credits per credit memo (review m2); null when none ever did.</param>
public sealed record SalesReturnLineState(SalesReturnReceiptPostedLine Line, decimal Credited, IReadOnlyList<ReturnLineCredit>? Credits = null);

/// <summary>What a credit memo gave back to SNI of a shipment line (O3).</summary>
/// <param name="CreditMemoNo">The credit memo.</param>
/// <param name="LineNo">The shipment line.</param>
/// <param name="Quantity">The quantity given back.</param>
/// <param name="CogsAccount">The COGS account the give-back credited (review m-c); null on rows stored before it was kept.</param>
/// <param name="Dimensions">The dimensions of that COGS line; null on rows stored before they were kept.</param>
public sealed record ShipmentCreditBack(string CreditMemoNo, int LineNo, decimal Quantity, string? CogsAccount = null, Dimensions? Dimensions = null);

/// <summary>What one credit memo credited of a customer return line (O3).</summary>
/// <param name="CreditMemoNo">The credit memo.</param>
/// <param name="Quantity">The quantity.</param>
public sealed record ReturnLineCredit(string CreditMemoNo, decimal Quantity);

/// <summary>A return receipt from a customer (stream <c>sales-return</c>, O3).</summary>
/// <param name="No">The number.</param>
/// <param name="CustomerId">The customer.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="ReversedOn">The reversal's date, or null.</param>
/// <param name="Lines">The lines.</param>
public sealed record SalesReturnState(string No, Guid CustomerId, DateOnly PostingDate, DateOnly? ReversedOn, IReadOnlyList<SalesReturnLineState> Lines)
{
    /// <summary>The line with a number, or null.</summary>
    /// <param name="lineNo">The return line number.</param>
    public SalesReturnLineState? Line(int lineNo) => Lines.FirstOrDefault(l => l.Line.LineNo == lineNo);
}
