using System.Collections.Immutable;
using NewDay.Kernel;

namespace NewDay.Modules.Banking;

/// <summary>
/// The open set the period-close warning <c>bank-entry.not-cleared</c> reads (#773, spec bank-web BW70–BW73), held as
/// counts (#867): how many of the company's bank entries that are open now (neither matched, posted, duplicate nor
/// void) each bank account has on each booking date. The warning needs only the count and the first booking date per
/// bank account in the period, and both come from the counts. A synchronous projection, one row per company,
/// <c>bank.open-entry-counts/{company}</c> (<see cref="BankOpenCountsRow"/>), so the row grows with the booking dates
/// that have open entries, not with the entries.
/// </summary>
/// <remarks>
/// <para>
/// Pure folds, no reads and no clock. The fold sees the entry stream's state before and after the event (ADR 0017): one
/// off the count of the bank account and booking date the entry had when it was open before, one on the count of those
/// it has when it is open after. A count that reaches zero leaves the row, so no count in it is below one. An event that
/// cannot move an entry gives no key, so it writes no row and takes no lock on one: a proposal saved or rejected (not
/// registered), and a duplicate imported (an import lands only on a new entry or on one its statement's void made void,
/// so a duplicate was never open and is not open after). Of the registered events, only the void of a duplicate entry
/// keys the row and leaves it as it was: the void event does not say the entry was never open, so the row's version
/// moves by one and no count changes.
/// </para>
/// <para>
/// An entry the row never counted can still be cleared: an app server of the previous release, still running beside
/// this one during a rolling deploy, imports a statement without writing the counts (ADR 0023 item 7; the release order
/// is #826). Clearing such an entry commits and leaves the row no further off than it was. If its bank account has no
/// count for its date, nothing changes. If it has one, of entries the row did count, the fold takes one off it, since
/// counts do not tell entries apart, and that count stays one short of the open entries, as it was while the entry was
/// open. No count goes below one and no other count changes. The warning undercounts that bank account until
/// <c>RebuildProjectionsAsync</c> folds the row again from the log, as for every projection.
/// </para>
/// <para>
/// One row, not buckets (period-close decision 19 buckets a row only where one company row would be a hot spot):
/// every bank-entry command already writes the company's one <see cref="BankAccountFigures.UnclearedCategory"/> row,
/// so this row adds no lock a bank-entry command does not already take. Buckets would add up to 16 names to every plan
/// of many entries, and the line cap of docs/specs/slice-3/bank.md (decision 28) is measured against those plans: a
/// 500-line import is 1,010 names with this row against B110's limit of 1,020, and the inbox's 500-line confirmation is
/// held to 1,030 (B124). Within a plan a fold is O(log n) in the row's counts (<see cref="Add"/>, <see cref="Remove"/>).
/// </para>
/// <para>
/// The category name is its own, not the <c>bank.open-entries</c> of the row of entries it replaces (#773): a database
/// of that release lists <c>bank.open-entries</c> as folded, so under that name the counts would never be folded from
/// the log. Under a new name the kernel folds the counts on first use and forgets the old category and its rows, which
/// no module registers any more. No migration and no manual step.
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
    public const string Category = "bank.open-entry-counts";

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

    /// <summary>
    /// The fold of a row: one off the count of the bank account and booking date the entry had when open before the event,
    /// one on the count of those it has when open after. The row as it was when neither changes, and when the only change
    /// is one off a count the row does not have (an entry the row never counted); null for no row when nothing is counted.
    /// </summary>
    internal static BankOpenCountsRow? Fold(BankOpenCountsRow? row, SyncFoldInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var (before, after) = (Open(input.Before), Open(input.After));
        if (before == after)
        {
            return row;
        }

        var counts = row?.Counts as ImmutableList<BankOpenCount> ?? (row is null ? [] : ImmutableList.CreateRange(row.Counts));
        var folded = counts;
        if (before is { } off)
        {
            folded = Remove(folded, off.BankAccount, off.BookingDate);
        }

        if (after is { } on)
        {
            folded = Add(folded, on.BankAccount, on.BookingDate);
        }

        return ReferenceEquals(folded, counts) ? row : new BankOpenCountsRow(folded);
    }

    /// <summary>The bank account and booking date of an entry that is open; null when it is not.</summary>
    private static (string BankAccount, DateOnly BookingDate)? Open(object? state) =>
        state is BankEntryState { Status: BankEntryStatus.Open } open ? (open.Entry.BankAccount, open.Entry.BookingDate) : null;

    /// <summary>The counts with one more on the bank account and date: a count of one put in its place when it has none.</summary>
    private static ImmutableList<BankOpenCount> Add(ImmutableList<BankOpenCount> counts, string bankAccount, DateOnly bookingDate)
    {
        var at = counts.BinarySearch(new BankOpenCount(bankAccount, bookingDate, 0), ByAccountAndDate.Instance);
        return at >= 0 ? counts.SetItem(at, counts[at] with { Count = counts[at].Count + 1 }) : counts.Insert(~at, new BankOpenCount(bankAccount, bookingDate, 1));
    }

    /// <summary>
    /// The counts with one less on the bank account and date, which leave the row at zero; the counts as they are when
    /// they have none for it (an entry the row never counted), so no count goes below one and no other count changes.
    /// </summary>
    private static ImmutableList<BankOpenCount> Remove(ImmutableList<BankOpenCount> counts, string bankAccount, DateOnly bookingDate)
    {
        var at = counts.BinarySearch(new BankOpenCount(bankAccount, bookingDate, 0), ByAccountAndDate.Instance);
        if (at < 0)
        {
            return counts;
        }

        return counts[at].Count > 1 ? counts.SetItem(at, counts[at] with { Count = counts[at].Count - 1 }) : counts.RemoveAt(at);
    }

    /// <summary>The row's order: by bank account (ordinal), then booking date; the count is not part of it.</summary>
    private sealed class ByAccountAndDate : IComparer<BankOpenCount>
    {
        public static readonly ByAccountAndDate Instance = new();

        public int Compare(BankOpenCount? x, BankOpenCount? y)
        {
            if (x is null || y is null)
            {
                return x is null ? (y is null ? 0 : -1) : 1;
            }

            var byAccount = string.CompareOrdinal(x.BankAccount, y.BankAccount);
            return byAccount != 0 ? byAccount : x.BookingDate.CompareTo(y.BookingDate);
        }
    }
}
