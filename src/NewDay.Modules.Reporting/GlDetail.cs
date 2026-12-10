using NewDay.Kernel;

namespace NewDay.Modules.Reporting;

/// <summary>A request for the G/L detail: every journal line per account within a period, with opening and closing balances.</summary>
/// <param name="From">The first posting date.</param>
/// <param name="To">The last posting date.</param>
/// <param name="Accounts">An account selector (as in a report row); null for every account.</param>
/// <param name="KnownAt">The as-known-at instant, or null for everything committed so far.</param>
/// <param name="Dimensions">Global dimension filters; null or empty for none.</param>
/// <param name="Limit">The most lines on one page, 1 to 5000.</param>
/// <param name="After">The <see cref="GlDetailPage.Next"/> cursor of the previous page; null for the first page.</param>
public sealed record GlDetailRequest(
    DateOnly From,
    DateOnly To,
    string? Accounts = null,
    DateTimeOffset? KnownAt = null,
    IReadOnlyList<DimensionFilter>? Dimensions = null,
    int Limit = 500,
    string? After = null);

/// <summary>A journal line in the G/L detail.</summary>
/// <param name="Sequence">The entry's sequence.</param>
/// <param name="Index">The line's index in the entry, from 0.</param>
/// <param name="PostingDate">The entry's posting date.</param>
/// <param name="DocumentNo">The entry's document number, or null.</param>
/// <param name="Description">The line's text, or the entry's when the line has none.</param>
/// <param name="Amount">The line's amount, debit positive.</param>
/// <param name="Balance">The account's running balance after this line (opening balance plus every line up to and including it).</param>
/// <param name="Party">The line's party, or null.</param>
/// <param name="Closing">True when the line's entry is a closing entry (docs/specs/year-end-close.md).</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record GlDetailLine(long Sequence, int Index, DateOnly PostingDate, string? DocumentNo, string? Description, decimal Amount, decimal Balance, PartyRef? Party, bool Closing = false);

/// <summary>One account in the G/L detail. The totals always cover the whole period, also on a page that lists only part of the lines.</summary>
/// <param name="Account">The account number.</param>
/// <param name="Name">Its name, or null.</param>
/// <param name="Opening">The balance before the period.</param>
/// <param name="Debit">The sum of its debit lines in the period.</param>
/// <param name="Credit">The sum of its credit lines in the period, as a positive number.</param>
/// <param name="Closing">The balance at the period end.</param>
/// <param name="Lines">Its lines on this page, by posting date, then sequence, then index.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record GlDetailAccount(string Account, string? Name, decimal Opening, decimal Debit, decimal Credit, decimal Closing, IReadOnlyList<GlDetailLine> Lines);

/// <summary>A page of the G/L detail.</summary>
/// <param name="From">The first posting date.</param>
/// <param name="To">The last posting date.</param>
/// <param name="Accounts">The accounts with lines on this page, or with a non-zero opening or closing balance and no lines in the period, in ordinal order.</param>
/// <param name="Next">The cursor of the next page, or null on the last page.</param>
/// <param name="JournalPosition">The journal position the page reflects (as <see cref="ReportResult.JournalPosition"/>).</param>
public sealed record GlDetailPage(DateOnly From, DateOnly To, IReadOnlyList<GlDetailAccount> Accounts, string? Next, long JournalPosition);
