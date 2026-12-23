using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Orders;

/// <summary>The order posting setup of a product group was set (in <c>order-posting-setup/{company}:{group}</c>).</summary>
/// <param name="ProductGroup">The product posting group.</param>
/// <param name="GrniAccount">Goods received not invoiced.</param>
/// <param name="ShippedNotInvoicedAccount">Shipped not invoiced.</param>
/// <param name="CogsAccount">Cost of goods sold.</param>
/// <param name="PriceDifferenceAccount">Price difference.</param>
[ContractName("order.posting-setup-set")]
[Label("et", "Tellimuste konteerimine määratud")]
public sealed record OrderPostingSetupSet(string ProductGroup, string GrniAccount, string ShippedNotInvoicedAccount, string CogsAccount, string PriceDifferenceAccount) : Event;

/// <summary>One line of a purchase order as it stands after a create or a change.</summary>
/// <param name="LineNo">The line number, given by the order and never reused.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Description">The text.</param>
/// <param name="Quantity">The ordered quantity.</param>
/// <param name="UnitPrice">The unit price in the order currency.</param>
/// <param name="Amount">round(quantity × unit price) in the order currency.</param>
/// <param name="ExpectedDate">When the goods are expected, or null.</param>
/// <param name="DimensionValues">The dimension values as given; empty for none.</param>
/// <param name="Dimensions">The resolved dimensions (the GRNI line's).</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record PurchaseOrderLine(
    int LineNo,
    string ItemNo,
    string LocationCode,
    string Description,
    decimal Quantity,
    decimal UnitPrice,
    decimal Amount,
    DateOnly? ExpectedDate,
    IReadOnlyList<DimensionValueRef> DimensionValues,
    Dimensions Dimensions)
{
    /// <summary>The line's kind (M4): <c>subcontract</c> lines have an empty item and location.</summary>
    public PurchaseOrderLineKind Kind { get; init; }

    /// <summary>The production order of a subcontract line, or null.</summary>
    public string? ProductionOrderNo { get; init; }

    /// <summary>The operation of a subcontract line, or null.</summary>
    public int? OperationNo { get; init; }

    /// <summary>The bound price rule provider that priced the line, or null (docs/specs/price-rules.md decision 9).</summary>
    public string? PriceRule { get; init; }
}

/// <summary>A purchase order was created, version 1, status draft.</summary>
/// <param name="No">The order number.</param>
/// <param name="VendorId">The vendor.</param>
/// <param name="OrderDate">The order date.</param>
/// <param name="Currency">The order currency.</param>
/// <param name="LocationCode">The default location.</param>
/// <param name="ExpectedDate">When the goods are expected, or null.</param>
/// <param name="VendorReference">The vendor's reference, or null.</param>
/// <param name="Lines">The lines.</param>
/// <param name="NetTotal">The sum of the line amounts.</param>
/// <param name="Actor">Who created it (the order record lists it per version).</param>
[ContractName("purchase.order-created")]
[Label("et", "Ostutellimus loodud")]
public sealed record PurchaseOrderCreated(
    string No,
    Guid VendorId,
    DateOnly OrderDate,
    string Currency,
    string LocationCode,
    DateOnly? ExpectedDate,
    string? VendorReference,
    IReadOnlyList<PurchaseOrderLine> Lines,
    decimal NetTotal,
    Actor Actor) : Event
{
    /// <summary>Display text naming where the order came from (docs/specs/planning.md P3), or null.</summary>
    public string? SourceRef { get; init; }
}

/// <summary>A purchase order was changed: the header and the whole line list after the change.</summary>
/// <param name="OrderNo">The order.</param>
/// <param name="VendorId">The vendor.</param>
/// <param name="OrderDate">The order date.</param>
/// <param name="Currency">The currency.</param>
/// <param name="LocationCode">The default location.</param>
/// <param name="ExpectedDate">When the goods are expected, or null.</param>
/// <param name="VendorReference">The vendor's reference, or null.</param>
/// <param name="Lines">The lines after the change.</param>
/// <param name="NetTotal">The sum of the line amounts.</param>
/// <param name="Actor">Who changed it.</param>
[ContractName("purchase.order-changed")]
[Label("et", "Ostutellimus muudetud")]
public sealed record PurchaseOrderChanged(
    string OrderNo,
    Guid VendorId,
    DateOnly OrderDate,
    string Currency,
    string LocationCode,
    DateOnly? ExpectedDate,
    string? VendorReference,
    IReadOnlyList<PurchaseOrderLine> Lines,
    decimal NetTotal,
    Actor Actor) : Event;

/// <summary>A purchase order was issued to the vendor.</summary>
/// <param name="OrderNo">The order.</param>
/// <param name="IssuedVersion">The order version issued (this event's version).</param>
/// <param name="Actor">Who issued it.</param>
[ContractName("purchase.order-issued")]
[Label("et", "Ostutellimus saadetud")]
public sealed record PurchaseOrderIssued(string OrderNo, long IssuedVersion, Actor Actor) : Event;

/// <summary>A purchase order was cancelled; final.</summary>
/// <param name="OrderNo">The order.</param>
/// <param name="Actor">Who cancelled it.</param>
[ContractName("purchase.order-cancelled")]
[Label("et", "Ostutellimus tühistatud")]
public sealed record PurchaseOrderCancelled(string OrderNo, Actor Actor) : Event;

/// <summary>A purchase order was closed: what was outstanding is no longer expected.</summary>
/// <param name="OrderNo">The order.</param>
/// <param name="Actor">Who closed it.</param>
[ContractName("purchase.order-closed")]
[Label("et", "Ostutellimus suletud")]
public sealed record PurchaseOrderClosed(string OrderNo, Actor Actor) : Event;

/// <summary>A closed purchase order was reopened: issued again.</summary>
/// <param name="OrderNo">The order.</param>
/// <param name="Actor">Who reopened it.</param>
[ContractName("purchase.order-reopened")]
[Label("et", "Ostutellimus uuesti avatud")]
public sealed record PurchaseOrderReopened(string OrderNo, Actor Actor) : Event;

/// <summary>A quantity of an order line.</summary>
/// <param name="LineNo">The order line.</param>
/// <param name="Quantity">The quantity (negative when taken back).</param>
public sealed record OrderLineQuantity(int LineNo, decimal Quantity);

/// <summary>A receipt of the order was posted (in the order stream).</summary>
/// <param name="OrderNo">The order.</param>
/// <param name="ReceiptNo">The receipt.</param>
/// <param name="Lines">The quantities received per order line.</param>
[ContractName("purchase.order-received")]
[Label("et", "Ostutellimuse kaup vastu võetud")]
public sealed record PurchaseOrderReceived(string OrderNo, string ReceiptNo, IReadOnlyList<OrderLineQuantity> Lines) : Event;

/// <summary>A receipt of the order was reversed (in the order stream): its quantities are outstanding again.</summary>
/// <param name="OrderNo">The order.</param>
/// <param name="ReceiptNo">The receipt.</param>
/// <param name="Lines">The quantities taken back per order line, negative.</param>
[ContractName("purchase.order-receipt-reversed")]
[Label("et", "Ostutellimuse vastuvõtt tühistatud")]
public sealed record PurchaseOrderReceiptReversed(string OrderNo, string ReceiptNo, IReadOnlyList<OrderLineQuantity> Lines) : Event;

/// <summary>One line of a posted purchase receipt.</summary>
/// <param name="LineNo">The receipt line, 1, 2, … in the order of the command's lines.</param>
/// <param name="OrderLineNo">The order line.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Bin">The bin, or null.</param>
/// <param name="Lot">The lot, or null.</param>
/// <param name="LotExpiry">The lot's expiry, or null.</param>
/// <param name="Serials">The serial numbers, or null.</param>
/// <param name="Quantity">The quantity received.</param>
/// <param name="UnitPrice">The order line's unit price, in the order currency.</param>
/// <param name="Currency">The order currency.</param>
/// <param name="Rate">The posting date's exchange rate (1 for the base currency).</param>
/// <param name="SourceValue">round(quantity × unit price) in the order currency.</param>
/// <param name="Value">round(source value × rate) in the accounting currency: the stock value and the GRNI credited.</param>
/// <param name="ProductGroup">The item's product posting group.</param>
/// <param name="GrniAccount">The GRNI account credited.</param>
/// <param name="GrniDimensions">The dimensions of the GRNI line (the order line's).</param>
/// <param name="AdjustmentAccount">The inventory adjustment account (a reversal's costing difference).</param>
/// <param name="StockVersion">The stock stream version of the line's movement.</param>
/// <param name="StockLine">The line within that movement.</param>
/// <param name="StandardCost">A standard item's value standard s when it was received (manufacturing M1), else null.</param>
/// <param name="PurchasePriceVarianceAccount">A standard item's purchase price variance account, else null.</param>
/// <param name="PurchasePriceVariance">Value − the standard value the line added to stock, posted on that account with the vendor; 0 for other items.</param>
public sealed record PurchaseReceiptPostedLine(
    int LineNo,
    int OrderLineNo,
    string ItemNo,
    string LocationCode,
    string? Bin,
    string? Lot,
    DateOnly? LotExpiry,
    IReadOnlyList<string>? Serials,
    decimal Quantity,
    decimal UnitPrice,
    string Currency,
    [Label("en", "Rate"), Label("et", "Kurss")] decimal Rate,
    decimal SourceValue,
    decimal Value,
    string ProductGroup,
    string GrniAccount,
    Dimensions GrniDimensions,
    string AdjustmentAccount,
    long StockVersion,
    int StockLine,
    decimal? StandardCost = null,
    string? PurchasePriceVarianceAccount = null,
    decimal PurchasePriceVariance = 0m)
{
    /// <summary>
    /// The order line's kind (M4). A <c>subcontract</c> line moved no stock: its item is the production order's output, its
    /// location empty, its stock version 0; Manufacturing's contributor posted its WIP and GRNI.
    /// </summary>
    public PurchaseOrderLineKind Kind { get; init; }

    /// <summary>The production order of a subcontract line, or null.</summary>
    public string? ProductionOrderNo { get; init; }

    /// <summary>The operation of a subcontract line, or null.</summary>
    public int? OperationNo { get; init; }

    /// <summary>The unit a subcontract line's cost went to, or null.</summary>
    public SubcontractUnit? ForUnit { get; init; }
}

/// <summary>A purchase receipt was posted (in <c>purchase-receipt/{company}:{no}</c>).</summary>
/// <param name="No">The receipt number.</param>
/// <param name="OrderNo">The order.</param>
/// <param name="VendorId">The vendor.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="VendorDeliveryNote">The vendor's delivery note, or null.</param>
/// <param name="Opening">True for an opening receipt.</param>
/// <param name="Lines">The lines.</param>
[ContractName("purchase.receipt-posted")]
[Label("et", "Kauba vastuvõtt konteeritud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record PurchaseReceiptPosted(
    string No,
    string OrderNo,
    Guid VendorId,
    DateOnly PostingDate,
    string? VendorDeliveryNote,
    bool Opening,
    IReadOnlyList<PurchaseReceiptPostedLine> Lines) : Event;

/// <summary>A purchase receipt was reversed.</summary>
/// <param name="ReceiptNo">The receipt.</param>
/// <param name="PostingDate">The reversal's date.</param>
[ContractName("purchase.receipt-reversed")]
[Label("et", "Kauba vastuvõtt tühistatud")]
public sealed record PurchaseReceiptReversed(string ReceiptNo, DateOnly PostingDate) : Event;

/// <summary>
/// What an invoice (or the reversal of a credit memo) took of one receipt line, or what a credit memo gave back
/// (docs/specs/orders.md, "Purchase invoices matched to receipts").
/// </summary>
/// <param name="LineNo">The receipt line.</param>
/// <param name="OrderLineNo">The order line.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Quantity">q: the quantity matched, positive.</param>
/// <param name="Cleared">C: the GRNI cleared (the receipt line's take), positive.</param>
/// <param name="Amount">A: the invoice line's net amount in the accounting currency.</param>
/// <param name="Difference">D = A − C: the price difference.</param>
/// <param name="Share">The signed value of the price-difference movement; 0 when nothing moved.</param>
/// <param name="OnHand">Q: the quantity on hand at the item and location when the share was taken.</param>
/// <param name="ReturnedQuantity">
/// On a credit memo: the returned, invoiced quantity of the invoice's take the memo leaves out, because the return took it
/// and the vendor's credit memo for the return credited it (review MJ1); 0 otherwise.
/// </param>
/// <param name="ReturnedValue">On a credit memo: the invoiced cost (A) of <paramref name="ReturnedQuantity"/>; 0 otherwise.</param>
/// <param name="Rule">The late-cost rule the take's price difference followed (null: no rule record, rule 1); its credit memo and that memo's reversal follow it (erratum E36).</param>
/// <param name="ReturnedCleared">
/// The GRNI value (C) of <paramref name="ReturnedQuantity"/> that <paramref name="Cleared"/> leaves out: on a credit memo the C
/// of the returned units it left out, and on that memo's reversal the same C again, so the take keeps it and a later credit
/// memo gives it back once the return is reversed (#605); 0 otherwise.
/// </param>
public sealed record ReceiptInvoicedLine(
    int LineNo,
    int OrderLineNo,
    string ItemNo,
    string LocationCode,
    decimal Quantity,
    decimal Cleared,
    decimal Amount,
    decimal Difference,
    decimal Share,
    decimal OnHand,
    decimal ReturnedQuantity = 0m,
    decimal ReturnedValue = 0m,
    int? Rule = null,
    decimal ReturnedCleared = 0m);

/// <summary>
/// An invoice matched lines of the receipt (in the receipt stream): posted by the invoice, or again by the reversal of its
/// credit memo, dated the day GRNI is cleared.
/// </summary>
/// <param name="ReceiptNo">The receipt.</param>
/// <param name="OrderNo">The receipt's order.</param>
/// <param name="InvoiceNo">The invoice.</param>
/// <param name="PostingDate">The day GRNI is cleared: the invoice's posting date, or the credit memo reversal's.</param>
/// <param name="Lines">The lines matched.</param>
[ContractName("purchase.receipt-invoiced")]
[Label("et", "Kauba vastuvõtt arveldatud")]
public sealed record PurchaseReceiptInvoiced(string ReceiptNo, string OrderNo, string InvoiceNo, DateOnly PostingDate, IReadOnlyList<ReceiptInvoicedLine> Lines) : Event;

/// <summary>
/// A landed-cost charge on a receipt line was posted (positive), credited (negative) or posted again by a credit memo's
/// reversal, in the receipt stream (docs/specs/manufacturing.md MF123, MF137).
/// </summary>
/// <param name="ReceiptNo">The receipt.</param>
/// <param name="OrderNo">The receipt's order.</param>
/// <param name="DocumentNo">The purchase invoice, credit memo or credit memo reversal.</param>
/// <param name="PostingDate">The document's posting date.</param>
/// <param name="LineNo">The receipt line.</param>
/// <param name="Amount">The signed charge in the accounting currency.</param>
/// <param name="Rule">The late-cost rule the charge followed (null: no rule record, rule 1); a credit memo of the invoice and a credit memo's reversal follow it (erratum E36).</param>
[ContractName("purchase.receipt-charged")]
[Label("et", "Kauba vastuvõtule lisakulu")]
public sealed record PurchaseReceiptCharged(string ReceiptNo, string OrderNo, string DocumentNo, DateOnly PostingDate, int LineNo, decimal Amount, int? Rule = null) : Event;

/// <summary>A credit memo of a matched invoice gave the receipt lines back what the invoice took (in the receipt stream).</summary>
/// <param name="ReceiptNo">The receipt.</param>
/// <param name="OrderNo">The receipt's order.</param>
/// <param name="InvoiceNo">The invoice credited.</param>
/// <param name="CreditMemoNo">The credit memo.</param>
/// <param name="PostingDate">The credit memo's posting date.</param>
/// <param name="Lines">The takes given back: quantity, cleared and amount as invoiced, the invoice's difference, and the reversing share.</param>
[ContractName("purchase.receipt-invoice-credited")]
[Label("et", "Kauba vastuvõtu arve krediteeritud")]
public sealed record PurchaseReceiptInvoiceCredited(
    string ReceiptNo,
    string OrderNo,
    string InvoiceNo,
    string CreditMemoNo,
    DateOnly PostingDate,
    IReadOnlyList<ReceiptInvoicedLine> Lines) : Event;
