using System.Globalization;
using System.Text;
using NewDay.Kernel;

namespace NewDay.Modules.Sales;

/// <summary>
/// A document of the row of an issued number (<see cref="SalesStreams.IssuedNoCategory"/>).
/// </summary>
/// <param name="Kind"><see cref="IssuedNumbers.InvoiceKind"/> or <see cref="IssuedNumbers.CreditMemoKind"/>.</param>
/// <param name="No">Our number of the document, e.g. <c>SI-1</c>.</param>
public sealed record IssuedNoDocument(string Kind, string No);

/// <summary>
/// The row of an issued number of a company: every invoice and credit memo posted with it, oldest first. Whether one of
/// them still holds the number is read from the document's own state (a credited invoice frees it).
/// </summary>
/// <param name="Documents">The documents posted with the issued number.</param>
public sealed record IssuedNoDocuments(IReadOnlyList<IssuedNoDocument> Documents);

/// <summary>
/// The rules of the issued number of a sales invoice or credit memo (spec issued-numbers-and-annex-warnings decisions
/// 2–4): trimmed, empty means none, at most 50 characters, never a number the company's own invoice or credit memo series
/// can draw, and unique per company among the invoices that are not credited and the credit memos (trimmed,
/// case-insensitive).
/// </summary>
internal static class IssuedNumbers
{
    /// <summary>The longest issued number, in characters after trimming.</summary>
    public const int MaxLength = 50;

    /// <summary>The kind of an invoice in <see cref="IssuedNoDocument.Kind"/>.</summary>
    public const string InvoiceKind = "invoice";

    /// <summary>The kind of a credit memo in <see cref="IssuedNoDocument.Kind"/>.</summary>
    public const string CreditMemoKind = "credit-memo";

    /// <summary>The series an issued number may not be a number of, in the order they are checked.</summary>
    private static readonly string[] OwnSeries = [SalesNumberSeries.Invoice, SalesNumberSeries.CreditMemo];

    /// <summary>An issued number as compared for duplicates: normalized (<see cref="Normalize"/>) and in upper case (invariant).</summary>
    public static string Key(string issuedNo) => (Normalize(issuedNo) ?? string.Empty).ToUpperInvariant();

    /// <summary>
    /// The issued number as stored and compared: in Unicode normalization form C, without format characters (category
    /// Cf, e.g. a zero-width space or a byte order mark pasted with the number), trimmed; null when nothing is left. So
    /// two numbers that look the same are the same number (review of #409, m4).
    /// </summary>
    public static string? Normalize(string? issuedNo)
    {
        if (issuedNo is null)
        {
            return null;
        }

        string composed;
        try
        {
            composed = issuedNo.IsNormalized(NormalizationForm.FormC) ? issuedNo : issuedNo.Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            // Not valid Unicode (e.g. a lone surrogate): kept as entered; it still compares with itself.
            composed = issuedNo;
        }

        var builder = new StringBuilder(composed.Length);
        foreach (var c in composed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.Format)
            {
                builder.Append(c);
            }
        }

        var text = builder.ToString().Trim();
        return text.Length == 0 ? null : text;
    }

    /// <summary>
    /// The refusals of an issued number's form (too long, or a number of the company's own series or a member of their
    /// families), added to <paramref name="errors"/>. Reads the definitions of the company's invoice and credit memo series
    /// and its number series prefixes record.
    /// </summary>
    public static void CheckForm(string? issuedNo, IReadContext reads, List<TypedError> errors)
    {
        if (issuedNo is null)
        {
            return;
        }

        if (issuedNo.Length > MaxLength)
        {
            errors.Add(new TypedError(
                SalesErrors.IssuedNoTooLong,
                FormattableString.Invariant($"The issued number can be at most {MaxLength} characters long; it has {issuedNo.Length}."),
                "issuedNo",
                "max-length",
                args: ErrorArgs.Of(("max", FormattableString.Invariant($"{MaxLength}")))));
            return;
        }

        foreach (var code in OwnSeries)
        {
            if (reads.Get<NumberSeriesState>(NumberSeries.Definition(reads.Context.Company, code)) is { } series && IsSeriesNumber(issuedNo, series.Prefix))
            {
                errors.Add(new TypedError(
                    SalesErrors.IssuedNoSeriesNumber,
                    $"{issuedNo} is a number of the company's own series {code}, so it cannot be an issued number.",
                    "issuedNo",
                    "issued-no-not-series",
                    args: ErrorArgs.Of(("issuedNo", issuedNo), ("series", code))));
                return;
            }
        }

        // Decision 25 of docs/specs/reservation-due-date-numbering-rules.md: every member of the SI and SC families the
        // company's prefixes record lists can draw numbers too. Read only when an issued number is given.
        var families = reads.Get<NumberSeriesPrefixesState>(Numbering.Prefixes(reads.Context.Company))?.Series ?? [];
        foreach (var member in families.Where(s => s.Kind != NumberSeriesKind.Base && OwnSeries.Any(o => s.Code.StartsWith(o + ".", StringComparison.Ordinal))))
        {
            if (IsSeriesNumber(issuedNo, member.Prefix))
            {
                errors.Add(new TypedError(
                    SalesErrors.IssuedNoSeriesNumber,
                    $"{issuedNo} is a number of the company's own series {member.Code}, so it cannot be an issued number.",
                    "issuedNo",
                    "issued-no-not-series",
                    args: ErrorArgs.Of(("issuedNo", issuedNo), ("series", member.Code))));
                return;
            }
        }
    }

    /// <summary>
    /// The refusal when the issued number is held by another document of the company, or null. Reads the number's row
    /// (so a concurrent posting of the same number reruns this command) and each document it lists (so a concurrent
    /// credit memo of a listed invoice does too).
    /// </summary>
    /// <param name="issuedNo">The issued number, normalized.</param>
    /// <param name="reads">The read context.</param>
    public static TypedError? Duplicate(string? issuedNo, IReadContext reads)
    {
        if (issuedNo is null || Holder(issuedNo, reads) is not { } holder)
        {
            return null;
        }

        // Only an invoice holder can be freed (by crediting it). A credit memo, with or without an invoice, holds its
        // number for good: it cannot be credited and a reversal does not free it (S3), so there is no next step.
        var suggestion = holder.Kind == InvoiceKind
            ? new SuggestedCommand(SalesRules.Name<PostSalesCreditMemo>(), $"If {holder.No} is wrong, credit it first; otherwise this document is already entered.")
            : null;
        return new TypedError(
            SalesErrors.IssuedNoDuplicate,
            $"The issued number {issuedNo} is already used, by {holder.No}.",
            "issuedNo",
            "issued-no-unique",
            suggestion,
            ErrorArgs.Of(("issuedNo", issuedNo), ("no", holder.No)));
    }

    /// <summary>The company's document that holds the issued number, or null.</summary>
    public static IssuedNoDocument? Holder(string issuedNo, IReadContext reads)
    {
        var company = reads.Context.Company;
        var key = Key(issuedNo);
        var row = reads.Get<IssuedNoDocuments>(SalesStreams.IssuedNo(company, issuedNo));
        foreach (var document in row?.Documents.Distinct() ?? [])
        {
            if (document.Kind == InvoiceKind)
            {
                if (reads.Get<SalesInvoiceState>(SalesStreams.Invoice(company, document.No)) is { CreditMemoNo: null } invoice
                    && invoice.Invoice.IssuedNo is { } held
                    && Key(held) == key)
                {
                    return document;
                }
            }
            else if (reads.Get<SalesCreditMemoState>(SalesStreams.CreditMemo(company, document.No))?.CreditMemo is { IssuedNo: { } held }
                && Key(held) == key)
            {
                return document;
            }
        }

        return null;
    }

    /// <summary>
    /// True when <paramref name="issuedNo"/> is <paramref name="prefix"/> (case-insensitive) followed by one or more
    /// ASCII digits only: a number the series can draw now or later.
    /// </summary>
    private static bool IsSeriesNumber(string issuedNo, string prefix)
    {
        if (!issuedNo.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || issuedNo.Length == prefix.Length)
        {
            return false;
        }

        foreach (var c in issuedNo.AsSpan(prefix.Length))
        {
            if (!char.IsAsciiDigit(c))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The issued number events touch: their row key, or null when the document has none.</summary>
    public static string? RowKey(StreamId stream, Event e) => e switch
    {
        SalesInvoicePosted { IssuedNo: { } no } => SalesStreams.IssuedNoKey(SalesStreams.CompanyOf(stream), no),
        SalesCreditMemoPosted { IssuedNo: { } no } => SalesStreams.IssuedNoKey(SalesStreams.CompanyOf(stream), no),
        _ => null,
    };

    /// <summary>Adds a posted document to the row of its issued number.</summary>
    public static IssuedNoDocuments? Apply(IssuedNoDocuments? row, SyncFoldInput input) => input.Event switch
    {
        SalesInvoicePosted i => new([.. row?.Documents ?? [], new IssuedNoDocument(InvoiceKind, i.No)]),
        SalesCreditMemoPosted m => new([.. row?.Documents ?? [], new IssuedNoDocument(CreditMemoKind, m.No)]),
        _ => row,
    };
}
