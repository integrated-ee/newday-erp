namespace NewDay.Modules.Ledger;

/// <summary>
/// An invoice or credit memo (role <c>Invoice</c> or <c>CreditMemo</c>, sales or purchases) as the ledger's open-item and
/// item-activity rows list it (spec month-end §6, decision 21). No party and no name.
/// </summary>
/// <param name="DocumentNo">The item's document number, e.g. <c>SI-1</c>.</param>
/// <param name="Currency">The item's currency code (the base currency too, decision 23).</param>
/// <param name="PostingDate">The item's posting date.</param>
public sealed record LedgerItemEntry(string DocumentNo, string Currency, DateOnly PostingDate);

/// <summary>
/// A month in which an invoice or credit memo of a bucket in a currency had an event (by the event's date), with the
/// earliest posting date among those items; it only ever goes down (spec month-end §6, decision 21).
/// </summary>
/// <param name="Currency">The currency code.</param>
/// <param name="Month">The first day of the month.</param>
/// <param name="EarliestPosting">The earliest posting date among the bucket's items of that currency with an event in the month.</param>
public sealed record LedgerItemMonth(string Currency, DateOnly Month, DateOnly EarliestPosting);

/// <summary>
/// The row <c>ledger.open-items/{company}:{bucket}</c> (spec month-end §6, decision 21): the bucket's invoices and credit
/// memos open now (not reversed, remaining in their own currency not 0), by document number (ordinal), and its months,
/// by currency then month.
/// </summary>
/// <param name="Entries">The items open now, by document number.</param>
/// <param name="Months">The bucket's months, by currency then month.</param>
public sealed record LedgerOpenItems(IReadOnlyList<LedgerItemEntry> Entries, IReadOnlyList<LedgerItemMonth> Months);

/// <summary>
/// The row <c>ledger.item-activity/{company}:{bucket}:{yyyy-MM}</c> (spec month-end §6, decision 21): the bucket's
/// invoices and credit memos with an event dated in that month, each once, by document number (ordinal).
/// </summary>
/// <param name="Entries">The items, by document number.</param>
public sealed record LedgerItemActivity(IReadOnlyList<LedgerItemEntry> Entries);

/// <summary>The open-item and item-activity rows of the ledger module and the bucket of a document number (spec month-end §6, decisions 21–22).</summary>
public static class LedgerItemRows
{
    /// <summary>Category of the open-item rows: <c>ledger.open-items/{company}:{bucket}</c>.</summary>
    public const string OpenItemsCategory = "ledger.open-items";

    /// <summary>Category of the item-activity rows: <c>ledger.item-activity/{company}:{bucket}:{yyyy-MM}</c>.</summary>
    public const string ItemActivityCategory = "ledger.item-activity";

    /// <summary>The number of buckets.</summary>
    public const int Buckets = 16;

    /// <summary>
    /// The bucket (0–15) of a document number (decision 22): FNV-1a 32 bit over the raw number's UTF-8 bytes, then
    /// <c>(h XOR (h &gt;&gt; 16)) AND 15</c>. Written as two digits in row keys.
    /// </summary>
    /// <param name="documentNo">The document number as in the item's stream key (not trimmed, not case-folded).</param>
    public static int Bucket(string documentNo) => throw new NotImplementedException("#301");

    /// <summary>The open-item row of a bucket.</summary>
    /// <param name="company">The company.</param>
    /// <param name="bucket">The bucket, 0–15.</param>
    public static Kernel.StreamId OpenItems(Kernel.CompanyId company, int bucket) => throw new NotImplementedException("#301");

    /// <summary>The item-activity row of a bucket and month.</summary>
    /// <param name="company">The company.</param>
    /// <param name="bucket">The bucket, 0–15.</param>
    /// <param name="month">Any day of the month (its first day by convention).</param>
    public static Kernel.StreamId ItemActivity(Kernel.CompanyId company, int bucket, DateOnly month) => throw new NotImplementedException("#301");
}
