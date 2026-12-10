using NewDay.Kernel;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Payments;

/// <summary>Which side of the books an open item is on: what customers owe, or what the company owes everyone else.</summary>
public enum OpenItemSide
{
    /// <summary>Customers' items (as the aged receivables report divides them).</summary>
    Receivables,

    /// <summary>Every other party kind's items (vendors, ...).</summary>
    Payables,
}

/// <summary>
/// The open items of one side due on one day, owed positive (spec docs/specs/home-key-figures.md, "Read cost"): how
/// many are owed, the base remaining of those, and the base remaining of the others (credits: unapplied payments, credit
/// memos), which is zero or negative.
/// </summary>
/// <param name="Side">Receivables or payables.</param>
/// <param name="DueDate">The due date.</param>
/// <param name="OwedCount">The items whose base remaining, owed positive, is above zero.</param>
/// <param name="Owed">Their base remaining, owed positive.</param>
/// <param name="Credits">The base remaining of the other open items of the day, owed positive (zero or less).</param>
public sealed record OpenAmountsDue(OpenItemSide Side, DateOnly DueDate, int OwedCount, decimal Owed, decimal Credits);

/// <summary>
/// The open amounts of a company per side and due date (synchronous projection <see cref="OpenAmounts.Category"/>, one
/// row per company): the items open now, kept in the commit of every change to an item, so the home page's
/// receivables and payables read one row bounded by the distinct due dates, never the items.
/// </summary>
/// <param name="Dates">Per side and due date, in side then date order; a day with nothing open is left out.</param>
public sealed record OpenAmountsState(IReadOnlyList<OpenAmountsDue> Dates);

/// <summary>An open item posted after a day, as <see cref="OpenAmounts.PostedAfterAsync"/> lists it.</summary>
/// <param name="Side">Receivables or payables.</param>
/// <param name="DueDate">The due date.</param>
/// <param name="Amount">Its base remaining now, owed positive.</param>
public sealed record OpenAmountItem(OpenItemSide Side, DateOnly DueDate, decimal Amount);

/// <summary>
/// The open amounts read model (spec docs/specs/home-key-figures.md, "Read cost"): a synchronous projection of the
/// open item events folded from the item's state before and after each event, so a replay rebuilds identical rows and
/// a kernel that did not have it builds it from the log when it starts. Pure.
/// </summary>
public static class OpenAmounts
{
    /// <summary>The projection's category: one row per company, <c>payments.open-amounts/{company}</c>.</summary>
    public const string Category = "payments.open-amounts";

    /// <summary>The events that change an open item.</summary>
    internal static IReadOnlyCollection<Type> Events { get; } = [typeof(OpenItemOpened), typeof(OpenItemSettled), typeof(OpenItemUnsettled), typeof(OpenItemReversed)];

    /// <summary>The row of a company.</summary>
    /// <param name="company">The company.</param>
    public static StreamId Row(CompanyId company) => StreamId.For(Category, company.Value.ToString("D"));

    /// <summary>The side of an item: customers' items are receivables, every other party kind's payables.</summary>
    /// <param name="item">The item.</param>
    public static OpenItemSide SideOf(OpenItemState item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return string.Equals(item.Item.Party.Kind, SalesStreams.CustomerPartyKind, StringComparison.Ordinal) ? OpenItemSide.Receivables : OpenItemSide.Payables;
    }

    /// <summary>An item's base remaining, owed positive: as is for a receivable, negated for a payable.</summary>
    /// <param name="item">The item.</param>
    public static decimal OwedOf(OpenItemState item) => SideOf(item) == OpenItemSide.Receivables ? item.RemainingAccounting : -item.RemainingAccounting;

    /// <summary>The row key: the company part of the item's stream key; null for an event on another category.</summary>
    internal static string? Key(StreamId stream, Event e)
    {
        if (stream.Category != PaymentStreams.OpenItemCategory)
        {
            return null;
        }

        var colon = stream.Key.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 ? stream.Key[..colon] : null;
    }

    /// <summary>The fold: takes the item out as it was before the event and puts it in as it is after.</summary>
    internal static OpenAmountsState? Apply(OpenAmountsState? row, SyncFoldInput input)
    {
        var before = input.Before as OpenItemState;
        var after = input.After as OpenItemState;
        if (before is null && after is null)
        {
            return row;
        }

        var dates = (row?.Dates ?? []).ToDictionary(d => (d.Side, d.DueDate));
        Add(dates, before, -1);
        Add(dates, after, 1);
        return new OpenAmountsState([.. dates.Values
            .Where(d => d.OwedCount != 0 || d.Owed != 0m || d.Credits != 0m)
            .OrderBy(d => d.Side)
            .ThenBy(d => d.DueDate)]);
    }

    private static void Add(Dictionary<(OpenItemSide, DateOnly), OpenAmountsDue> dates, OpenItemState? item, int sign)
    {
        if (item is null || !Settlements.IsOpen(item))
        {
            return;
        }

        var side = SideOf(item);
        var owed = OwedOf(item);
        var key = (side, item.Item.DueDate);
        var due = dates.GetValueOrDefault(key) ?? new OpenAmountsDue(side, item.Item.DueDate, 0, 0m, 0m);
        dates[key] = owed > 0m
            ? due with { OwedCount = due.OwedCount + sign, Owed = due.Owed + (sign * owed) }
            : due with { Credits = due.Credits + (sign * owed) };
    }

    /// <summary>
    /// The items open now that were posted after <paramref name="asOf"/>, oldest posting first (normally none for today):
    /// what a read as of an earlier day takes out of <see cref="OpenAmountsState"/>. Reads the open items' posting-date
    /// partition of the open item list from the day after <paramref name="asOf"/> on, so it reads those items only.
    /// </summary>
    /// <param name="scope">The company's read scope.</param>
    /// <param name="asOf">The day.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static async Task<IReadOnlyList<OpenAmountItem>> PostedAfterAsync(ReadScope scope, DateOnly asOf, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        const int page = 100;
        var partition = ListKeys.Sort(ListKeys.Filter(ListKeys.Company(scope.Company), "status", OpenItemStatus.Open), "postingDate");
        var items = new List<OpenAmountItem>();
        if (asOf == DateOnly.MaxValue)
        {
            return items;
        }

        // Sort keys are "{postingDate}{separator}{number}": every key of a later day sorts after the next day alone.
        var after = new ListIndexCursor(ListKeys.Date(asOf.AddDays(1)), string.Empty);
        while (true)
        {
            var rows = await scope.State.ListIndexAsync(scope.Tenant, new ListIndexRead(PaymentReads.OpenItemIndex, partition, page) { After = after }, cancellationToken).ConfigureAwait(false);
            foreach (var row in rows)
            {
                if (row.Row.State is OpenItemState item && item.Item.PostingDate > asOf && Settlements.IsOpen(item))
                {
                    items.Add(new OpenAmountItem(SideOf(item), item.Item.DueDate, OwedOf(item)));
                }
            }

            if (rows.Count < page)
            {
                return items;
            }

            after = rows[^1].Cursor;
        }
    }
}
