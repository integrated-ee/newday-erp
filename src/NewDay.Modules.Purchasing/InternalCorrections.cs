using NewDay.Kernel;

namespace NewDay.Modules.Purchasing;

/// <summary>
/// Marks a posted purchase credit memo of an invoice, and so the pair, as an internal correction: the company corrected
/// its own entry and the vendor issued no credit note (spec annex-internal-pairs decisions 1–3). An annotation,
/// reversible and versioned; posts nothing.
/// Emits <see cref="PurchaseInternalCorrectionMarked"/> in the credit memo's stream; nothing when it is marked already.
/// Refused <c>purchase-credit-memo.not-found</c>, <c>purchase-credit-memo.internal-correction-standalone</c> and
/// <c>purchase-credit-memo.internal-correction-vendor-credit-memo</c>.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="CreditMemoNo">The credit memo, e.g. <c>PC-1</c>.</param>
[ContractName("purchase.mark-internal-correction")]
[RequiresReason]
[Label("en", "Mark as internal correction")]
[Label("et", "Märgi sisemiseks parandukseks")]
public sealed record MarkPurchaseInternalCorrection(
    Guid CommandId,
    [Label("en", "Credit memo no."), Label("et", "Kreeditarve nr"), Reference(PurchaseReadNames.CreditMemo)] string CreditMemoNo) : Command(CommandId);

/// <summary>
/// Takes the internal-correction mark off a credit memo (spec annex-internal-pairs AP19). Emits
/// <see cref="PurchaseInternalCorrectionUnmarked"/>; nothing when it is not marked. Refused <c>purchase-credit-memo.not-found</c>.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="CreditMemoNo">The credit memo.</param>
[ContractName("purchase.unmark-internal-correction")]
[RequiresReason]
[Label("en", "Unmark internal correction")]
[Label("et", "Eemalda sisemise paranduse märge")]
public sealed record UnmarkPurchaseInternalCorrection(
    Guid CommandId,
    [Label("en", "Credit memo no."), Label("et", "Kreeditarve nr"), Reference(PurchaseReadNames.CreditMemo)] string CreditMemoNo) : Command(CommandId);

/// <summary>The credit memo and its invoice were marked an internal correction (stream: the credit memo's).</summary>
/// <param name="CreditMemoNo">The credit memo.</param>
/// <param name="InvoiceNo">The invoice it credits.</param>
/// <param name="Version">The mark's version: 1 for the first mark, then +1 per mark or unmark.</param>
[ContractName("purchase.internal-correction-marked")]
[Label("et", "Märgitud sisemiseks parandukseks")]
public sealed record PurchaseInternalCorrectionMarked(
    [Label("en", "Credit memo no."), Label("et", "Kreeditarve nr")] string CreditMemoNo,
    [Label("en", "Invoice no."), Label("et", "Arve nr")] string InvoiceNo,
    [Label("en", "Version"), Label("et", "Versioon")] long Version) : Event;

/// <summary>The internal-correction mark was taken off (stream: the credit memo's).</summary>
/// <param name="CreditMemoNo">The credit memo.</param>
/// <param name="InvoiceNo">The invoice it credits.</param>
/// <param name="Version">The mark's version.</param>
[ContractName("purchase.internal-correction-unmarked")]
[Label("et", "Sisemise paranduse märge eemaldatud")]
public sealed record PurchaseInternalCorrectionUnmarked(
    [Label("en", "Credit memo no."), Label("et", "Kreeditarve nr")] string CreditMemoNo,
    [Label("en", "Invoice no."), Label("et", "Arve nr")] string InvoiceNo,
    [Label("en", "Version"), Label("et", "Versioon")] long Version) : Event;

/// <summary>
/// The handlers of <c>purchase.mark-internal-correction</c> and <c>purchase.unmark-internal-correction</c> (spec
/// annex-internal-pairs decisions 1, 2 and 4). Pure: an annotation on the credit memo's stream; no entry, no number, no
/// period check.
/// </summary>
internal static class PurchaseInternalCorrectionHandlers
{
    public static Decision Mark(MarkPurchaseInternalCorrection c, IReadContext reads)
    {
        if (!PurchaseRules.CompanyExists(reads))
        {
            return Decision.Refuse(PurchaseRules.CompanyNotFound());
        }

        if (Find(c.CreditMemoNo, reads) is not { } state)
        {
            return Decision.Refuse(NotFound(c.CreditMemoNo));
        }

        var memo = state.CreditMemo;
        if (memo.InvoiceNo is not { } invoiceNo)
        {
            return Decision.Refuse(new TypedError(
                PurchaseErrors.InternalCorrectionStandalone,
                $"{memo.No} credits a vendor invoice that is not in New Day, so it cannot be marked an internal correction.",
                "creditMemoNo",
                "internal-correction-of-invoice",
                args: ErrorArgs.Of(("no", memo.No))));
        }

        // A reversed credit memo left its invoice live: the pair is no correction (#194, O2 review M2).
        if (state.ReversedOn is not null)
        {
            return Decision.Refuse(new TypedError(
                PurchaseErrors.InternalCorrectionMemoReversed,
                $"{memo.No} was reversed, so it cannot be marked an internal correction.",
                "creditMemoNo",
                "internal-correction-not-reversed",
                args: ErrorArgs.Of(("no", memo.No))));
        }

        // The vendor issued a credit note: the pair is real (decision 4).
        if (!string.IsNullOrWhiteSpace(memo.VendorCreditMemoNo))
        {
            return Decision.Refuse(new TypedError(
                PurchaseErrors.InternalCorrectionVendorCreditMemo,
                $"{memo.No} is the vendor's credit memo {memo.VendorCreditMemoNo}, so it cannot be marked an internal correction.",
                "creditMemoNo",
                "internal-correction-no-vendor-credit-memo",
                args: ErrorArgs.Of(("no", memo.No), ("vendorCreditMemoNo", memo.VendorCreditMemoNo))));
        }

        if (state.InternalCorrection)
        {
            return Decision.None;
        }

        return Decision.Emit(
            PurchaseStreams.CreditMemo(reads.Context.Company, memo.No),
            new PurchaseInternalCorrectionMarked(memo.No, invoiceNo, state.InternalCorrectionVersion + 1));
    }

    public static Decision Unmark(UnmarkPurchaseInternalCorrection c, IReadContext reads)
    {
        if (!PurchaseRules.CompanyExists(reads))
        {
            return Decision.Refuse(PurchaseRules.CompanyNotFound());
        }

        if (Find(c.CreditMemoNo, reads) is not { } state)
        {
            return Decision.Refuse(NotFound(c.CreditMemoNo));
        }

        if (!state.InternalCorrection || state.CreditMemo.InvoiceNo is not { } invoiceNo)
        {
            return Decision.None;
        }

        return Decision.Emit(
            PurchaseStreams.CreditMemo(reads.Context.Company, state.CreditMemo.No),
            new PurchaseInternalCorrectionUnmarked(state.CreditMemo.No, invoiceNo, state.InternalCorrectionVersion + 1));
    }

    private static PurchaseCreditMemoState? Find(string? creditMemoNo, IReadContext reads) =>
        string.IsNullOrWhiteSpace(creditMemoNo) ? null : reads.Get<PurchaseCreditMemoState>(PurchaseStreams.CreditMemo(reads.Context.Company, creditMemoNo));

    private static TypedError NotFound(string? creditMemoNo) => new(
        PurchaseErrors.CreditMemoNotFound,
        $"No posted purchase credit memo has the number '{creditMemoNo}'.",
        "creditMemoNo",
        "credit-memo-exists",
        args: ErrorArgs.Of(("no", creditMemoNo ?? string.Empty)));
}
