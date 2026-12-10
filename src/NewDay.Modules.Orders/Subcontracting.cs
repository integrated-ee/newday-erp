using NewDay.Kernel;

namespace NewDay.Modules.Orders;

/// <summary>The kind of a purchase order line (docs/specs/manufacturing.md MF192, M4). Wire values: <c>item</c> (the default, every line before M4), <c>subcontract</c>.</summary>
public enum PurchaseOrderLineKind
{
    /// <summary>Goods: an item into stock at a location.</summary>
    Item,

    /// <summary>Work on an operation of a production order: no item, no location, no stock movement.</summary>
    Subcontract,
}

/// <summary>
/// The unit a subcontract receipt line's cost goes to (<c>forUnit</c>, docs/specs/manufacturing.md erratum E43): an output
/// item of the production order with a lot or a serial. Orders cannot name Manufacturing's <c>ProductionUnit</c>, so it has
/// its own record of the same shape; the <see cref="OrderSlots.SubcontractLink"/> provider checks it.
/// </summary>
/// <param name="ItemNo">The output item.</param>
/// <param name="Lot">The lot, for a lot-tracked output.</param>
/// <param name="Serial">The serial, for a serial-tracked output.</param>
public sealed record SubcontractUnit(
    [Label("en", "Item no."), Label("et", "Kauba nr")] string ItemNo,
    [Label("en", "Lot"), Label("et", "Partii")] string? Lot = null,
    [Label("en", "Serial number"), Label("et", "Seerianumber")] string? Serial = null);

/// <summary>What a question to <see cref="OrderSlots.SubcontractLink"/> is about.</summary>
public enum SubcontractLinkPurpose
{
    /// <summary>The subcontract lines of <c>purchase.create-order</c> or <c>purchase.change-order</c>: the production order exists and is released, the operation is at a subcontract work center of the vendor.</summary>
    OrderLines,

    /// <summary>The subcontract lines of <c>purchase.post-receipt</c>: the production order is not closed, the date not before its last row, the unit an output.</summary>
    Receipt,

    /// <summary>The subcontract lines of <c>purchase.reverse-receipt</c>: the production order is not closed and the date not before its last row.</summary>
    ReceiptReversal,
}

/// <summary>One subcontract line of a question to <see cref="OrderSlots.SubcontractLink"/>.</summary>
/// <param name="Index">The line's index in the command, from 0 (its errors name <c>lines[Index]</c>).</param>
/// <param name="ProductionOrderNo">The production order.</param>
/// <param name="OperationNo">The operation.</param>
/// <param name="ForUnit">The unit a receipt line names, or null.</param>
/// <param name="VendorOnly">On a change, a line neither added nor changed: only the vendor is checked (erratum E44).</param>
public sealed record SubcontractLinkLine(int Index, string ProductionOrderNo, int OperationNo, SubcontractUnit? ForUnit = null, bool VendorOnly = false);

/// <summary>A question to <see cref="OrderSlots.SubcontractLink"/>.</summary>
/// <param name="VendorId">The purchase order's vendor.</param>
/// <param name="Purpose">What the lines are checked for.</param>
/// <param name="Date">The receipt's or reversal's posting date (unused for order lines).</param>
/// <param name="Lines">The subcontract lines.</param>
/// <param name="Field">For a reversal, the field its errors name (<c>receiptNo</c>).</param>
public sealed record SubcontractLinkRequest(Guid VendorId, SubcontractLinkPurpose Purpose, DateOnly Date, IReadOnlyList<SubcontractLinkLine> Lines, string? Field = null);

/// <summary>How a subcontract line is linked: the production order's output item and its product posting group.</summary>
/// <param name="Index">The line's index.</param>
/// <param name="OutputItemNo">The order's (primary) output item.</param>
/// <param name="ProductGroup">The output item's product posting group: its order posting setup gives GRNI and the price-difference account.</param>
public sealed record SubcontractLink(int Index, string OutputItemNo, string ProductGroup);

/// <summary>The answer of <see cref="OrderSlots.SubcontractLink"/>: one link per line, or the errors.</summary>
/// <param name="Links">The links, in request order; empty when there are errors.</param>
/// <param name="Errors">The refusals, each on its line's field.</param>
public sealed record SubcontractLinkAnswer(IReadOnlyList<SubcontractLink> Links, IReadOnlyList<TypedError> Errors);

/// <summary>The currency rules of purchase documents, for the modules that post with them (Manufacturing's subcontract contributor).</summary>
public static class OrderCurrencies
{
    /// <summary>
    /// The decimals of a document currency as Orders posts it: the accounting currency's, else the company's currency
    /// record's; null for a code that is not a currency of the company.
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="code">The currency code.</param>
    /// <param name="accounting">The accounting currency.</param>
    /// <param name="reads">The read context.</param>
    public static int? Decimals(CompanyId company, string code, Currency accounting, IReadContext reads) => OrderRules.CurrencyDecimals(company, code, accounting, reads);
}
