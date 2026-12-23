using NewDay.Kernel;

namespace NewDay.Modules.Purchasing;

/// <summary>A matched line of a purchase invoice, as <see cref="PurchasingSlots.ReceiptMatch"/> is asked about it.</summary>
/// <param name="Index">The line's index in the command, from 0 (its errors name <c>lines[Index]</c>).</param>
/// <param name="ReceiptNo">The receipt named.</param>
/// <param name="ReceiptLineNo">The receipt line named; 0 when the line names none.</param>
/// <param name="Quantity">The quantity invoiced.</param>
/// <param name="AmountAccounting">The line's net amount A in the accounting currency, at the invoice's rate.</param>
/// <param name="ReturnShipmentNo">
/// Null for a receipt line; else the return to the vendor a standalone credit memo line credits (docs/specs/orders.md S3),
/// with <paramref name="ReceiptNo"/> empty: the match clears the return line's GRNI debit not yet credited.
/// </param>
/// <param name="ReturnLineNo">The return line, with <paramref name="ReturnShipmentNo"/>; 0 when the line names none.</param>
/// <param name="Charge">
/// True for a landed-cost charge on the receipt line (docs/specs/manufacturing.md MF123): it clears no GRNI; the match names
/// the account the whole amount posts to (the price-difference account, or a standard item's PPV) as both accounts.
/// </param>
public sealed record ReceiptMatchLine(int Index, string ReceiptNo, int ReceiptLineNo, decimal Quantity, decimal AmountAccounting, string? ReturnShipmentNo = null, int ReturnLineNo = 0, bool Charge = false);

/// <summary>A question to <see cref="PurchasingSlots.ReceiptMatch"/>: the matched lines of one invoice, in line order.</summary>
/// <param name="VendorId">The invoice's vendor.</param>
/// <param name="Currency">The invoice's currency code.</param>
/// <param name="Lines">The matched lines; lines of one invoice add up.</param>
/// <param name="Credit">True when the document is a credit memo (a landed-cost charge line then credits a charge, MF137).</param>
public sealed record ReceiptMatchRequest(Guid VendorId, string Currency, IReadOnlyList<ReceiptMatchLine> Lines, bool Credit = false);

/// <summary>How a matched line posts (docs/specs/orders.md, "Purchase invoices matched to receipts").</summary>
/// <param name="Index">The line's index in the command.</param>
/// <param name="ProductGroup">The item's product posting group (the tax category default).</param>
/// <param name="GrniAccount">The goods received not invoiced account to debit.</param>
/// <param name="PriceDifferenceAccount">The price-difference account the difference A − C posts to.</param>
/// <param name="Cleared">C: the receipt line's take for the quantity, in the accounting currency.</param>
/// <param name="GrniDimensions">The receipt line's dimensions (the GRNI line's).</param>
public sealed record ReceiptMatch(int Index, string ProductGroup, string GrniAccount, string PriceDifferenceAccount, decimal Cleared, Dimensions GrniDimensions);

/// <summary>The answer of <see cref="PurchasingSlots.ReceiptMatch"/>: one match per line, or the errors (each on its line's field).</summary>
/// <param name="Matches">The matches, in request order; empty when there are errors.</param>
/// <param name="Errors">The refusals.</param>
public sealed record ReceiptMatchAnswer(IReadOnlyList<ReceiptMatch> Matches, IReadOnlyList<TypedError> Errors);

/// <summary>The provider slots the purchasing module declares.</summary>
public static class PurchasingSlots
{
    /// <summary>
    /// Matches purchase invoice lines to receipt lines (docs/specs/orders.md, ADR 0033 item 3): the orders module provides
    /// it, checks each line (receipt, vendor, currency, quantity not yet invoiced) and says how it posts. Purchasing owns
    /// the slot and never depends on orders. Declared chained from null so that "no provider" is an answer:
    /// without one a line with a receipt reference is refused <c>purchase.receipt-matching-unavailable</c>. A later provider
    /// keeps every error: each refuses its line (spec period-close erratum #909).
    /// </summary>
    public static readonly ProviderSlot<ReceiptMatchRequest, ReceiptMatchAnswer?> ReceiptMatch =
        ProviderSlot.Chained<ReceiptMatchRequest, ReceiptMatchAnswer?>("purchase.receipt-match", _ => null, keeps: answer => KeptAnswer.OfErrors(answer!.Errors));
}
