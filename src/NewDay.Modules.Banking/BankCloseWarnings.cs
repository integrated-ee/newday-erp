using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Banking;

/// <summary>
/// The bank module's period-close warning (spec docs/specs/bank-web.md §7, BW70–BW73), reported through
/// <see cref="PeriodSlots.CloseBlockers"/>: per bank account, the entries booked in the period that are neither matched
/// nor posted (<see cref="BankErrors.EntryNotCleared"/>), with their count and first booking date. Duplicate and void
/// entries do not count. A warning, not a blocker: the close records it. Pure; reads through the close's context.
/// </summary>
/// <remarks>
/// It reads the company's one row of the open set (<see cref="BankOpenEntries"/>, #773), which holds how many open
/// entries each bank account has on each booking date (#867), and nothing else: no entry stream, so a cleared entry of
/// the period costs the close nothing. Per bank account it adds up the counts of the period's dates and takes the first
/// of them. The row is in the close's read set, so an entry that enters or leaves the open set while the close is
/// decided makes it rerun.
/// </remarks>
internal sealed class BankCloseWarnings : IChainedProvider<CloseBlockersRequest, IReadOnlyList<CloseBlocker>>
{
    public IReadOnlyList<CloseBlocker> Provide(CloseBlockersRequest request, IReadOnlyList<CloseBlocker> previous, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(reads);
        var open = new SortedDictionary<string, (int Count, DateOnly First)>(StringComparer.Ordinal);
        foreach (var counted in reads.Get<BankOpenCountsRow>(BankOpenEntries.Row(request.Company))?.Counts ?? [])
        {
            if (counted.BookingDate < request.Start || counted.BookingDate > request.End)
            {
                continue;
            }

            open[counted.BankAccount] = open.TryGetValue(counted.BankAccount, out var found)
                ? (found.Count + counted.Count, counted.BookingDate < found.First ? counted.BookingDate : found.First)
                : (counted.Count, counted.BookingDate);
        }

        var blockers = new List<CloseBlocker>(previous);
        foreach (var (account, (count, first)) in open)
        {
            var date = ErrorArgs.Date(first);
            var counted = count.ToString(CultureInfo.InvariantCulture);
            blockers.Add(new CloseBlocker(CloseBlockerSeverity.Warning, account, new TypedError(
                BankErrors.EntryNotCleared,
                $"Bank account {account} has {counted} entries in the period that are neither matched nor posted, the first on {date}.",
                "start",
                "bank-entries-cleared",
                new SuggestedCommand(BankRules.Name<PostBankEntryToAccount>(), "Match each entry to its payment, or post it to an account."),
                ErrorArgs.Of(("bankAccount", account), ("count", counted), ("firstDate", date)))));
        }

        return blockers;
    }
}
