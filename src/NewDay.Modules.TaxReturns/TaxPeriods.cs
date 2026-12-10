using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.TaxReturns;

/// <summary>The state of a tax period (design doc: open, filed, amended).</summary>
public enum TaxPeriodStatus
{
    /// <summary>No counting filing.</summary>
    Open,

    /// <summary>The original filing counts and no amendment does.</summary>
    Filed,

    /// <summary>An amendment counts.</summary>
    Amended,
}

/// <summary>Whether a filing is the period's first declaration or a new one replacing it.</summary>
public enum TaxFilingKind
{
    /// <summary>The first counting declaration of the period.</summary>
    Original,

    /// <summary>A new declaration for a filed period (by difference).</summary>
    Amendment,
}

/// <summary>Where a filing stands. Pending, filed by hand and accepted count; rejected and failed are void.</summary>
public enum TaxFilingStatus
{
    /// <summary>Submitted through an electronic channel; no answer yet. Counts.</summary>
    Pending,

    /// <summary>Filed by a person through the manual channel. Counts.</summary>
    FiledByHand,

    /// <summary>The authority accepted it. Counts.</summary>
    Accepted,

    /// <summary>The authority rejected it. Void.</summary>
    Rejected,

    /// <summary>It could not be delivered. Void.</summary>
    Failed,
}

/// <summary>An electronic channel's answer, as the filing worker records it.</summary>
public enum TaxFilingOutcome
{
    /// <summary>Accepted.</summary>
    Accepted,

    /// <summary>Rejected by the authority.</summary>
    Rejected,

    /// <summary>Not delivered (no channel, an error).</summary>
    Failed,
}

/// <summary>One filing of a period, as filed (never edited; only its status and reference change).</summary>
/// <param name="FilingNo">The number in the period, from 1.</param>
/// <param name="Kind">Original or amendment.</param>
/// <param name="Channel">The channel code.</param>
/// <param name="Status">Where it stands.</param>
/// <param name="Reference">The authority's reference, or null.</param>
/// <param name="Problems">The problem codes of a rejection or failure; empty otherwise.</param>
/// <param name="Return">The return as filed.</param>
/// <param name="File">The exact file filed.</param>
/// <param name="Difference">An amendment's difference against the filing it amends; null for an original.</param>
/// <param name="CoveredLateDocuments">The late documents an amendment covers; empty for an original.</param>
public sealed record TaxReturnFiling(
    int FilingNo,
    TaxFilingKind Kind,
    string Channel,
    TaxFilingStatus Status,
    string? Reference,
    IReadOnlyList<string> Problems,
    TaxReturn Return,
    TaxReturnFile File,
    TaxReturnDifference? Difference,
    IReadOnlyList<TaxDocumentRef> CoveredLateDocuments);

/// <summary>The state of a tax period (stream <see cref="TaxReturnStreams.Period"/>).</summary>
/// <param name="ReturnCode">The return code.</param>
/// <param name="Start">The first day.</param>
/// <param name="End">The last day.</param>
/// <param name="Status">Open, filed or amended (from the counting filings).</param>
/// <param name="Filings">Every filing, in order.</param>
/// <param name="LateDocuments">Documents posted into the period after its last counting filing (each raised <c>vat.amendment-due</c>), in order.</param>
/// <param name="Settlements">The settlement entries the period's filings posted (spec slice-4/vat-settlement), in order; null for none.</param>
public sealed record TaxPeriodState(
    string ReturnCode,
    DateOnly Start,
    DateOnly End,
    TaxPeriodStatus Status,
    IReadOnlyList<TaxReturnFiling> Filings,
    IReadOnlyList<TaxDocumentRef> LateDocuments,
    IReadOnlyList<TaxPeriodSettlement>? Settlements = null);

/// <summary>One settlement entry a filing of the period posted, and whether a void filing reversed it.</summary>
/// <param name="FilingNo">The filing whose result it posted.</param>
/// <param name="PostingDate">The entry's posting date.</param>
/// <param name="DocumentNo">The entry's document number.</param>
/// <param name="Payable">What the entry added to the authority account's side (negative: refundable).</param>
/// <param name="Lines">The entry's lines, in order.</param>
/// <param name="Reversed">True once <c>vat.settlement-reversed</c> reversed it.</param>
/// <param name="ReversalPending">True while its filing is void but the reversal waits for an open period (<c>vat.settlement-reversal-pending</c>, spec durable-filing-answer DF1).</param>
public sealed record TaxPeriodSettlement(int FilingNo, DateOnly PostingDate, string DocumentNo, decimal Payable, IReadOnlyList<TaxSettlementLine> Lines, bool Reversed, bool ReversalPending = false);

/// <summary>One void filing whose settlement reversal waits for an open period (spec durable-filing-answer DF1).</summary>
/// <param name="ReturnCode">The return code.</param>
/// <param name="PeriodStart">The tax period's first day.</param>
/// <param name="FilingNo">The void filing.</param>
public sealed record TaxPendingReversal(string ReturnCode, DateOnly PeriodStart, int FilingNo);

/// <summary>
/// A company's pending settlement reversals, in the order they became pending (row of
/// <see cref="TaxReturnStreams.PendingReversalsCategory"/>, a synchronous projection of
/// <c>vat.settlement-reversal-pending</c> and <c>vat.settlement-reversed</c>): what the reactor on opened and reopened
/// accounting periods posts.
/// </summary>
/// <param name="Reversals">The pending reversals.</param>
public sealed record TaxPendingReversals(IReadOnlyList<TaxPendingReversal> Reversals);

/// <summary>The streams of the tax returns module.</summary>
public static partial class TaxReturnStreams
{
    /// <summary>The category of the rows of pending settlement reversals, one per company (<see cref="TaxPendingReversals"/>).</summary>
    public const string PendingReversalsCategory = "tax-returns.pending-reversals";

    /// <summary>The row of a company's pending settlement reversals.</summary>
    /// <param name="company">The company.</param>
    public static StreamId PendingReversals(CompanyId company) =>
        StreamId.For(PendingReversalsCategory, company.Value.ToString("D", CultureInfo.InvariantCulture));

    /// <summary>The category of tax period streams.</summary>
    public const string PeriodCategory = "tax-returns.period";

    /// <summary>The stream of one period: <c>{company}:{return code}:{period start yyyy-MM-dd}</c>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="returnCode">The return code.</param>
    /// <param name="periodStart">The period's first day.</param>
    public static StreamId Period(CompanyId company, string returnCode, DateOnly periodStart) =>
        StreamId.For(PeriodCategory, string.Create(CultureInfo.InvariantCulture, $"{company.Value:D}:{returnCode}:{periodStart:yyyy-MM-dd}"));

    /// <summary>The company of a period stream.</summary>
    /// <param name="period">A stream of <see cref="PeriodCategory"/>.</param>
    public static CompanyId CompanyOf(StreamId period) =>
        CompanyOfKey(period.Key) ?? throw new ArgumentException($"Stream {period} is not keyed by a company.", nameof(period));

    /// <summary>The tax-line rows of posted sales credit memos (an entry of <see cref="LineCategories"/>).</summary>
    public const string SalesCreditMemoLinesCategory = "tax-returns.sales-credit-memo-lines";

    /// <summary>The tax-line rows of posted purchase credit memos (an entry of <see cref="LineCategories"/>).</summary>
    public const string PurchaseCreditMemoLinesCategory = "tax-returns.purchase-credit-memo-lines";

    /// <summary>The categories of the tax line rows, one per document kind (ADR 0018): every tax line of a company's month.</summary>
    public static IReadOnlyList<string> LineCategories { get; } =
    [
        "tax-returns.sales-invoice-lines",
        SalesCreditMemoLinesCategory,
        "tax-returns.purchase-invoice-lines",
        PurchaseCreditMemoLinesCategory,
        "tax-returns.bank-posting-lines",
        "tax-returns.bank-posting-reversal-lines",
        "tax-returns.sales-credit-memo-reversal-lines",
        "tax-returns.purchase-credit-memo-reversal-lines",
    ];

    /// <summary>The key of a company's tax month: <c>{company}:{yyyy-MM}</c>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="month">Any day of the month.</param>
    public static string MonthKey(CompanyId company, DateOnly month) =>
        string.Create(CultureInfo.InvariantCulture, $"{company.Value:D}:{month:yyyy-MM}");

    /// <summary>The company of a stream key that starts with <c>{company}:</c>, or null.</summary>
    /// <param name="key">A stream key.</param>
    public static CompanyId? CompanyOfKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var colon = key.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 && Guid.TryParseExact(key[..colon], "D", out var id) ? new CompanyId(id) : null;
    }
}
