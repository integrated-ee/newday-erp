using NewDay.Kernel;

namespace NewDay.Modules.Reporting;

/// <summary>Which open items an aged report lists.</summary>
public enum AgedKind
{
    /// <summary>Open items of parties of kind <c>customer</c>.</summary>
    Receivables,

    /// <summary>Open items of every other party kind (vendors).</summary>
    Payables,
}

/// <summary>A request for an aged receivables or payables report.</summary>
/// <param name="Kind">Receivables or payables.</param>
/// <param name="AsOf">The date the items are aged at: items posted after it are left out, settlements after it are not applied yet.</param>
/// <param name="Buckets">The upper bounds in days overdue of the overdue buckets, ascending and above zero, at most 10; null for 30, 60, 90.</param>
public sealed record AgedRequest(AgedKind Kind, DateOnly AsOf, IReadOnlyList<int>? Buckets = null);

/// <summary>A bucket (column) of an aged report.</summary>
/// <param name="Code">Its code: <c>not-due</c>, <c>{from}-{to}</c> (e.g. <c>1-30</c>) or <c>over-{n}</c>.</param>
/// <param name="Label">Its caption (English): "Not due", "1–30", "Over 90".</param>
/// <param name="FromDays">The fewest days overdue it holds; null for "not due".</param>
/// <param name="ToDays">The most days overdue it holds; null for "not due" and the last bucket.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record AgedBucket(string Code, string Label, int? FromDays, int? ToDays);

/// <summary>An open item in an aged report.</summary>
/// <param name="DocumentNo">The document number.</param>
/// <param name="Kind">The open item's kind, e.g. <c>sales-invoice</c>.</param>
/// <param name="Account">Its control account.</param>
/// <param name="PostingDate">Its posting date.</param>
/// <param name="DueDate">Its due date.</param>
/// <param name="DaysOverdue">The days from the due date to the as-of date; 0 when not yet due.</param>
/// <param name="Bucket">The index of its bucket in <see cref="AgedReport.Buckets"/> (0 = not due).</param>
/// <param name="Currency">The item's currency.</param>
/// <param name="Remaining">What was open of it at the as-of date, in its currency, owed positive.</param>
/// <param name="RemainingAccounting">The same in the base currency, owed positive.</param>
public sealed record AgedItem(
    string DocumentNo,
    string Kind,
    string Account,
    DateOnly PostingDate,
    DateOnly DueDate,
    int DaysOverdue,
    int Bucket,
    string Currency,
    decimal Remaining,
    decimal RemainingAccounting);

/// <summary>A party in an aged report.</summary>
/// <param name="Party">The customer or vendor.</param>
/// <param name="Name">The party's name as on its newest open item.</param>
/// <param name="Amounts">The base-currency amount per bucket, owed positive, in bucket order.</param>
/// <param name="Total">The sum of <paramref name="Amounts"/>.</param>
/// <param name="Items">Its items open at the as-of date, by due date, then document number.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record AgedParty(PartyRef Party, string Name, IReadOnlyList<decimal> Amounts, decimal Total, IReadOnlyList<AgedItem> Items);

/// <summary>The reconciliation of one control account: the ledger against the aged items.</summary>
/// <param name="Account">The control account.</param>
/// <param name="Ledger">Its primary-ledger balance at the as-of date, owed positive (a payables balance is negated).</param>
/// <param name="Aged">The sum of the listed items on it, owed positive.</param>
/// <param name="Difference"><paramref name="Ledger"/> − <paramref name="Aged"/>; 0 when they reconcile.</param>
public sealed record ControlAccountCheck(string Account, decimal Ledger, decimal Aged, decimal Difference);

/// <summary>An aged receivables or payables report.</summary>
/// <param name="Kind">Receivables or payables.</param>
/// <param name="AsOf">The as-of date.</param>
/// <param name="Currency">The base currency of every base amount.</param>
/// <param name="Buckets">The buckets: "not due" first, then the overdue ones.</param>
/// <param name="Parties">The parties with items open at the as-of date, by name, then party.</param>
/// <param name="Totals">The base-currency total per bucket over every party.</param>
/// <param name="Total">The sum of <paramref name="Totals"/>.</param>
/// <param name="ControlAccounts">Every control account of the kind's items posted on or before the as-of date (open or not), in ordinal order.</param>
public sealed record AgedReport(
    AgedKind Kind,
    DateOnly AsOf,
    string Currency,
    IReadOnlyList<AgedBucket> Buckets,
    IReadOnlyList<AgedParty> Parties,
    IReadOnlyList<decimal> Totals,
    decimal Total,
    IReadOnlyList<ControlAccountCheck> ControlAccounts);
