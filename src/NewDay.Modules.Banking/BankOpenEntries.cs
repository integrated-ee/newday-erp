using System.Collections.Immutable;
using NewDay.Kernel;

namespace NewDay.Modules.Banking;

/// <summary>
/// The open set the period-close warning <c>bank-entry.not-cleared</c> reads (#773, spec bank-web BW70–BW73): the
/// company's bank entries that are open now (neither matched, posted, duplicate nor void), and only those, with what the
/// warning needs of each (bank account, booking date). A synchronous projection, one row per company,
/// <c>bank.open-entries/{company}</c>, holding the entries in ordinal order of the id's "D" text.
/// </summary>
/// <remarks>
/// <para>
/// Pure folds, no reads and no clock. The fold sees the entry stream's state before and after the event (ADR 0017) and
/// moves the entry in or out of the row. An event that cannot move an entry gives no key, so it writes no row and takes
/// no lock on one (ADR 0045, no key without a change): a proposal saved or rejected (not registered), and a duplicate
/// imported (an import lands only on a new entry or on one its statement's void made void, so a duplicate was never
/// open and is not open after). Of the registered events, only the void of a duplicate entry keys the row and leaves it
/// as it was (its version moves).
/// </para>
/// <para>
/// One row, not buckets (period-close decision 19 buckets a row only where one company row would be a hot spot):
/// every bank-entry command already writes the company's one <see cref="BankAccountFigures.UnclearedCategory"/> row,
/// so this row adds no lock a bank-entry command does not already take. Buckets would add up to 16 names to every plan
/// of many entries, and the line cap of docs/specs/slice-3/bank.md (decision 28) is measured against those plans: a
/// 500-line import was 1,009 names against B110's limit of 1,020, and the inbox's 500-line confirmation is held to 1,030
/// (B124). One row adds one name (1,010). The cost is the row's size: every plan that moves an entry reads and rewrites
/// the company's open entries (98 bytes each in JSON), about 4 ms more per 1,000 open entries on the PostgreSQL kernel;
/// shrinking the row is #867. Within a plan the fold itself is O(log n) (<see cref="Put"/>).
/// </para>
/// <para>
/// The key is not state-aware (the <see cref="SyncFoldInput"/> keys of <c>IModuleBuilder.SyncProjectionByKeys</c>,
/// ADR 0045): a bank-entry event is also routed by its stream and the event alone
/// (<c>ModuleCatalog.SyncProjectionRowsOf(stream, event)</c>, as the home key figures' guard test routes it to
/// <c>bank.account-uncleared</c>), and that routing refuses a state-aware registration.
/// </para>
/// </remarks>
public static class BankOpenEntries
{
    /// <summary>The category of the open-set rows.</summary>
    public const string Category = "bank.open-entries";

    /// <summary>The events that can move an entry into or out of the open set: those that set its status or import it again.</summary>
    internal static IReadOnlyCollection<Type> Events { get; } =
    [
        typeof(BankEntryImported), typeof(BankEntryMatched), typeof(BankEntryUnmatched), typeof(BankEntryVoided),
        typeof(BankEntryPostedToAccount), typeof(BankEntryPostingReversed),
    ];

    /// <summary>The row of a company.</summary>
    /// <param name="company">The company.</param>
    public static StreamId Row(CompanyId company) => StreamId.For(Category, company.Value.ToString("D"));

    /// <summary>The row key, the company of the entry the event is appended to; null when the event cannot move the entry in or out of the open set.</summary>
    internal static string? Key(StreamId stream, Event @event)
    {
        if (stream.Category != BankStreams.EntryCategory)
        {
            return null;
        }

        var moves = @event switch
        {
            // A duplicate is not open, and the entry it lands on was new or void: nothing moves.
            BankEntryImported imported => imported.DuplicateOf is null,
            BankEntryMatched or BankEntryUnmatched or BankEntryVoided or BankEntryPostedToAccount or BankEntryPostingReversed => true,
            _ => false,
        };
        return moves ? BankStreams.CompanyOf(stream) : null;
    }

    /// <summary>The fold of a row: the entry taken out as it was before the event and put in as it is after, when open.</summary>
    internal static BankOpenEntriesRow? Fold(BankOpenEntriesRow? row, SyncFoldInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var after = Open(input.After);
        if (Open(input.Before) == after || (input.After ?? input.Before) is not BankEntryState entry)
        {
            return row;
        }

        return new BankOpenEntriesRow(Put(row?.Entries, entry.Entry.EntryId, after));
    }

    /// <summary>The entry as the open set holds it; null when it is not open.</summary>
    private static BankOpenEntry? Open(object? state) =>
        state is BankEntryState { Status: BankEntryStatus.Open } open
            ? new BankOpenEntry(open.Entry.EntryId, open.Entry.BankAccount, open.Entry.BookingDate)
            : null;

    /// <summary>
    /// The entries with entry <paramref name="id"/> taken out and <paramref name="entry"/> put in its place (when not null),
    /// in ordinal order of the id's "D" text. The row holds an immutable list: built once from a row read from storage,
    /// then handed from fold to fold within the plan, so a fold is a binary search and one insert, removal or replacement,
    /// O(log n), not a copy of the row. It serializes as the list it holds (the member is an <see cref="IReadOnlyList{T}"/>).
    /// </summary>
    private static ImmutableList<BankOpenEntry> Put(IReadOnlyList<BankOpenEntry>? entries, Guid id, BankOpenEntry? entry)
    {
        var list = entries as ImmutableList<BankOpenEntry> ?? (entries is null ? ImmutableList<BankOpenEntry>.Empty : ImmutableList.CreateRange(entries));
        var at = list.BinarySearch(entry ?? new BankOpenEntry(id, string.Empty, default), ByEntryId.Instance);
        if (at >= 0)
        {
            return entry is null ? list.RemoveAt(at) : list.SetItem(at, entry);
        }

        return entry is null ? list : list.Insert(~at, entry);
    }

    /// <summary>The row's order: the ordinal order of the entry id's "D" text, compared without allocating.</summary>
    private sealed class ByEntryId : IComparer<BankOpenEntry>
    {
        public static readonly ByEntryId Instance = new();

        public int Compare(BankOpenEntry? x, BankOpenEntry? y)
        {
            if (x is null || y is null)
            {
                return x is null ? (y is null ? 0 : -1) : 1;
            }

            Span<char> left = stackalloc char[36];
            Span<char> right = stackalloc char[36];
            x.EntryId.TryFormat(left, out _, "D");
            y.EntryId.TryFormat(right, out _, "D");
            return left.SequenceCompareTo(right);
        }
    }
}

/// <summary>A row of <see cref="BankOpenEntries.Category"/>: the company's open entries.</summary>
/// <param name="Entries">The open entries, in ordinal order of the id's "D" text; an entry is listed once.</param>
public sealed record BankOpenEntriesRow(IReadOnlyList<BankOpenEntry> Entries);

/// <summary>An open bank entry in the open set.</summary>
/// <param name="EntryId">The entry.</param>
/// <param name="BankAccount">Its bank account's code.</param>
/// <param name="BookingDate">Its booking date (the date the warning's period and first date go by).</param>
public sealed record BankOpenEntry(Guid EntryId, string BankAccount, DateOnly BookingDate);
