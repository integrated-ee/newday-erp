using NewDay.Kernel;

namespace NewDay.Modules.Sales;

/// <summary>
/// Marks a posted credit memo of an invoice, and so the pair, as an internal correction: neither document was issued to
/// the customer (spec annex-internal-pairs decisions 1–3). An annotation, reversible and versioned; posts nothing.
/// Emits <see cref="SalesInternalCorrectionMarked"/> in the credit memo's stream; nothing when it is marked already.
/// Refused <c>credit-memo.not-found</c>, <c>credit-memo.internal-correction-standalone</c>,
/// <c>credit-memo.internal-correction-issued-elsewhere</c> and (the e-invoicing module's validator)
/// <c>e-invoice.internal-correction-e-invoiced</c>.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="CreditMemoNo">The credit memo, e.g. <c>SC-1</c>.</param>
[ContractName("sales.mark-internal-correction")]
[RequiresReason]
[Label("en", "Mark as internal correction")]
[Label("et", "Märgi sisemiseks parandukseks")]
public sealed record MarkSalesInternalCorrection(
    Guid CommandId,
    [Label("en", "Credit memo no."), Label("et", "Kreeditarve nr"), Reference(SalesReadNames.CreditMemo)] string CreditMemoNo) : Command(CommandId);

/// <summary>
/// Takes the internal-correction mark off a credit memo (spec annex-internal-pairs AP19). Emits
/// <see cref="SalesInternalCorrectionUnmarked"/>; nothing when it is not marked. Refused <c>credit-memo.not-found</c>.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="CreditMemoNo">The credit memo.</param>
[ContractName("sales.unmark-internal-correction")]
[RequiresReason]
[Label("en", "Unmark internal correction")]
[Label("et", "Eemalda sisemise paranduse märge")]
public sealed record UnmarkSalesInternalCorrection(
    Guid CommandId,
    [Label("en", "Credit memo no."), Label("et", "Kreeditarve nr"), Reference(SalesReadNames.CreditMemo)] string CreditMemoNo) : Command(CommandId);

/// <summary>The credit memo and its invoice were marked an internal correction (stream: the credit memo's).</summary>
/// <param name="CreditMemoNo">The credit memo.</param>
/// <param name="InvoiceNo">The invoice it credits.</param>
/// <param name="Version">The mark's version: 1 for the first mark, then +1 per mark or unmark.</param>
[ContractName("sales.internal-correction-marked")]
[Label("et", "Märgitud sisemiseks parandukseks")]
public sealed record SalesInternalCorrectionMarked(
    [Label("en", "Credit memo no."), Label("et", "Kreeditarve nr")] string CreditMemoNo,
    [Label("en", "Invoice no."), Label("et", "Arve nr")] string InvoiceNo,
    [Label("en", "Version"), Label("et", "Versioon")] long Version) : Event;

/// <summary>The internal-correction mark was taken off (stream: the credit memo's).</summary>
/// <param name="CreditMemoNo">The credit memo.</param>
/// <param name="InvoiceNo">The invoice it credits.</param>
/// <param name="Version">The mark's version.</param>
[ContractName("sales.internal-correction-unmarked")]
[Label("et", "Sisemise paranduse märge eemaldatud")]
public sealed record SalesInternalCorrectionUnmarked(
    [Label("en", "Credit memo no."), Label("et", "Kreeditarve nr")] string CreditMemoNo,
    [Label("en", "Invoice no."), Label("et", "Arve nr")] string InvoiceNo,
    [Label("en", "Version"), Label("et", "Versioon")] long Version) : Event;

/// <summary>
/// The handlers of <c>sales.mark-internal-correction</c> and <c>sales.unmark-internal-correction</c> (spec
/// annex-internal-pairs decisions 1–3). Pure: an annotation on the credit memo's stream; no entry, no number, no period
/// check. Whether either document was e-invoiced is checked by the e-invoicing module's validator.
/// </summary>
internal static class InternalCorrectionHandlers
{
    public static Decision Mark(MarkSalesInternalCorrection c, IReadContext reads)
    {
        if (!SalesRules.CompanyExists(reads))
        {
            return Decision.Refuse(SalesRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        if (Find(c.CreditMemoNo, reads) is not { } state)
        {
            return Decision.Refuse(NotFound(c.CreditMemoNo));
        }

        var memo = state.CreditMemo;
        if (memo.InvoiceNo is not { } invoiceNo)
        {
            return Decision.Refuse(new TypedError(
                SalesErrors.InternalCorrectionStandalone,
                $"{memo.No} credits an invoice that is not in New Day, so it cannot be marked an internal correction.",
                "creditMemoNo",
                "internal-correction-of-invoice",
                args: ErrorArgs.Of(("no", memo.No))));
        }

        // A reversed credit memo left its invoice live: the pair is no correction (#194, O2 review M2).
        if (state.ReversedOn is not null)
        {
            return Decision.Refuse(new TypedError(
                SalesErrors.InternalCorrectionMemoReversed,
                $"{memo.No} was reversed, so it cannot be marked an internal correction.",
                "creditMemoNo",
                "internal-correction-not-reversed",
                args: ErrorArgs.Of(("no", memo.No))));
        }

        // New Day's own records prove the party received a document issued under another number: invoice first.
        var invoice = reads.Get<SalesInvoiceState>(SalesStreams.Invoice(company, invoiceNo))?.Invoice;
        var issued = invoice is { IssuedNo: { } invoiceIssued } ? (Document: invoice.No, IssuedNo: invoiceIssued)
            : memo.IssuedNo is { } memoIssued ? (Document: memo.No, IssuedNo: memoIssued)
            : default;
        if (issued.IssuedNo is not null)
        {
            return Decision.Refuse(new TypedError(
                SalesErrors.InternalCorrectionIssuedElsewhere,
                $"{issued.Document} was issued as {issued.IssuedNo}, so the pair cannot be marked an internal correction.",
                "creditMemoNo",
                "internal-correction-not-issued",
                args: ErrorArgs.Of(("document", issued.Document), ("issuedNo", issued.IssuedNo))));
        }

        if (state.InternalCorrection)
        {
            return Decision.None;
        }

        return Decision.Emit(
            SalesStreams.CreditMemo(company, memo.No),
            new SalesInternalCorrectionMarked(memo.No, invoiceNo, state.InternalCorrectionVersion + 1));
    }

    public static Decision Unmark(UnmarkSalesInternalCorrection c, IReadContext reads)
    {
        if (!SalesRules.CompanyExists(reads))
        {
            return Decision.Refuse(SalesRules.CompanyNotFound());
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
            SalesStreams.CreditMemo(reads.Context.Company, state.CreditMemo.No),
            new SalesInternalCorrectionUnmarked(state.CreditMemo.No, invoiceNo, state.InternalCorrectionVersion + 1));
    }

    private static SalesCreditMemoState? Find(string? creditMemoNo, IReadContext reads) =>
        string.IsNullOrWhiteSpace(creditMemoNo) ? null : reads.Get<SalesCreditMemoState>(SalesStreams.CreditMemo(reads.Context.Company, creditMemoNo));

    private static TypedError NotFound(string? creditMemoNo) => new(
        SalesErrors.CreditMemoNotFound,
        $"No posted credit memo has the number '{creditMemoNo}'.",
        "creditMemoNo",
        "credit-memo-exists",
        args: ErrorArgs.Of(("no", creditMemoNo ?? string.Empty)));
}
