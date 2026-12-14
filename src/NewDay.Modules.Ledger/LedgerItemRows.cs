using System.Globalization;
using System.Text;
using NewDay.Kernel;
using NewDay.Modules.Payments;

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

    /// <summary>The item events both rows fold (decision 21); a write-off is a settlement.</summary>
    internal static readonly Type[] ItemEvents = [typeof(OpenItemOpened), typeof(OpenItemSettled), typeof(OpenItemUnsettled), typeof(OpenItemReversed)];

    /// <summary>
    /// The bucket (0–15) of a document number (decision 22): FNV-1a 32 bit over the raw number's UTF-8 bytes, then
    /// <c>(h XOR (h &gt;&gt; 16)) AND 15</c>. Written as two digits in row keys.
    /// </summary>
    /// <param name="documentNo">The document number as in the item's stream key (not trimmed, not case-folded).</param>
    public static int Bucket(string documentNo)
    {
        ArgumentNullException.ThrowIfNull(documentNo);
        var h = 2166136261u;
        foreach (var b in Encoding.UTF8.GetBytes(documentNo))
        {
            h ^= b;
            h = unchecked(h * 16777619u);
        }

        return (int)((h ^ (h >> 16)) & 15u);
    }

    /// <summary>The open-item row of a bucket.</summary>
    /// <param name="company">The company.</param>
    /// <param name="bucket">The bucket, 0–15.</param>
    public static StreamId OpenItems(CompanyId company, int bucket) =>
        StreamId.For(OpenItemsCategory, OpenKey(company.Value.ToString("D"), bucket));

    /// <summary>The item-activity row of a bucket and month.</summary>
    /// <param name="company">The company.</param>
    /// <param name="bucket">The bucket, 0–15.</param>
    /// <param name="month">Any day of the month (its first day by convention).</param>
    public static StreamId ItemActivity(CompanyId company, int bucket, DateOnly month) =>
        StreamId.For(ItemActivityCategory, ActivityKey(company.Value.ToString("D"), bucket, month));

    /// <summary>
    /// Registers both rows as multi-event synchronous projections of the item events (decision 21). The key sees only the
    /// item's stream (for the company) and the event (for its document number and date), so every event of an item reaches
    /// its bucket's rows; the folds see the item before and after the event.
    /// </summary>
    internal static IModuleBuilder Register(IModuleBuilder builder) =>
        builder
            .SyncProjection<LedgerOpenItems>(
                OpenItemsCategory,
                ItemEvents,
                (stream, e) => CompanyOf(stream) is { } company && Dated(e) is { } dated ? OpenKey(company, Bucket(dated.DocumentNo)) : null,
                FoldOpen)
            .SyncProjection<LedgerItemActivity>(
                ItemActivityCategory,
                ItemEvents,
                (stream, e) => CompanyOf(stream) is { } company && Dated(e) is { } dated ? ActivityKey(company, Bucket(dated.DocumentNo), dated.Date) : null,
                FoldActivity);

    /// <summary>
    /// The open row after an item event: the item taken out as it was, put back as it is after the event when it is open
    /// (not reversed, remaining not 0), and the event's month added to the months of its currency with the item's posting
    /// date (the earliest is kept). Payment items are never listed: their events leave the row as it is.
    /// </summary>
    internal static LedgerOpenItems? FoldOpen(LedgerOpenItems? row, SyncFoldInput input)
    {
        if (Listed(input) is not { } item || Dated(input.Event) is not { } dated)
        {
            return row;
        }

        var entries = (row?.Entries ?? []).Where(e => !string.Equals(e.DocumentNo, item.Item.DocumentNo, StringComparison.Ordinal)).ToList();
        if (item.ReversedOn is null && item.Remaining != 0m)
        {
            entries.Add(Entry(item));
            entries.Sort((a, b) => string.CompareOrdinal(a.DocumentNo, b.DocumentNo));
        }

        var month = FirstOfMonth(dated.Date);
        var months = (row?.Months ?? []).ToList();
        var at = months.FindIndex(m => string.Equals(m.Currency, item.Item.Currency, StringComparison.Ordinal) && m.Month == month);
        if (at < 0)
        {
            months.Add(new LedgerItemMonth(item.Item.Currency, month, item.Item.PostingDate));
            months.Sort((a, b) => string.CompareOrdinal(a.Currency, b.Currency) is var byCurrency and not 0 ? byCurrency : a.Month.CompareTo(b.Month));
        }
        else if (item.Item.PostingDate < months[at].EarliestPosting)
        {
            months[at] = months[at] with { EarliestPosting = item.Item.PostingDate };
        }

        return new LedgerOpenItems(entries, months);
    }

    /// <summary>The activity row of the event's month after an item event: the item listed once. Payment items are never listed.</summary>
    internal static LedgerItemActivity? FoldActivity(LedgerItemActivity? row, SyncFoldInput input)
    {
        if (Listed(input) is not { } item)
        {
            return row;
        }

        var entries = row?.Entries ?? [];
        if (entries.Any(e => string.Equals(e.DocumentNo, item.Item.DocumentNo, StringComparison.Ordinal)))
        {
            return row;
        }

        var listed = entries.Append(Entry(item)).ToList();
        listed.Sort((a, b) => string.CompareOrdinal(a.DocumentNo, b.DocumentNo));
        return new LedgerItemActivity(listed);
    }

    /// <summary>The first day of a date's month.</summary>
    internal static DateOnly FirstOfMonth(DateOnly date) => new(date.Year, date.Month, 1);

    /// <summary>The item after the event when it is an invoice or credit memo; null for a payment, which is never listed.</summary>
    private static OpenItemState? Listed(SyncFoldInput input) =>
        (input.After ?? input.Before) is OpenItemState { Item.Role: not OpenItemRole.Payment } item ? item : null;

    private static LedgerItemEntry Entry(OpenItemState item) => new(item.Item.DocumentNo, item.Item.Currency, item.Item.PostingDate);

    /// <summary>The document number and date of an item event.</summary>
    private static (string DocumentNo, DateOnly Date)? Dated(Event e) => e switch
    {
        OpenItemOpened opened => (opened.DocumentNo, opened.PostingDate),
        OpenItemSettled settled => (settled.DocumentNo, settled.PostingDate),
        OpenItemUnsettled unsettled => (unsettled.DocumentNo, unsettled.PostingDate),
        OpenItemReversed reversed => (reversed.DocumentNo, reversed.PostingDate),
        _ => null,
    };

    /// <summary>The company part of a <c>{company}:{…}</c> stream key, or null.</summary>
    private static string? CompanyOf(StreamId stream)
    {
        var colon = stream.Key.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 ? stream.Key[..colon] : null;
    }

    private static string OpenKey(string company, int bucket) => company + ":" + bucket.ToString("D2", CultureInfo.InvariantCulture);

    private static string ActivityKey(string company, int bucket, DateOnly month) =>
        OpenKey(company, bucket) + ":" + month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
}
