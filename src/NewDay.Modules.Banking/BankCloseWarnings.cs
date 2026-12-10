using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Banking;

/// <summary>
/// The bank module's period-close warning (spec docs/specs/bank-web.md §7, BW70–BW73), reported through
/// <see cref="PeriodSlots.CloseBlockers"/>: per bank account, the entries booked in the period that are neither matched
/// nor posted (<see cref="BankErrors.EntryNotCleared"/>), with their count and first booking date. Duplicate and void
/// entries do not count. A warning, not a blocker: the close records it. Pure; reads through the close's context.
/// </summary>
internal sealed class BankCloseWarnings : IChainedProvider<CloseBlockersRequest, IReadOnlyList<CloseBlocker>>
{
    public IReadOnlyList<CloseBlocker> Provide(CloseBlockersRequest request, IReadOnlyList<CloseBlocker> previous, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(reads);
        var open = new SortedDictionary<string, (int Count, DateOnly First)>(StringComparer.Ordinal);
        for (var month = new DateOnly(request.Start.Year, request.Start.Month, 1); month <= request.End; month = month.AddMonths(1))
        {
            foreach (var id in reads.Get<BankEntryMonthIndex>(BankStreams.EntryMonth(request.Company, month))?.EntryIds ?? [])
            {
                if (reads.Get<BankEntryState>(BankStreams.Entry(request.Company, id)) is not { Status: BankEntryStatus.Open } state
                    || state.Entry.BookingDate < request.Start
                    || state.Entry.BookingDate > request.End)
                {
                    continue;
                }

                var account = state.Entry.BankAccount;
                open[account] = open.TryGetValue(account, out var found)
                    ? (found.Count + 1, state.Entry.BookingDate < found.First ? state.Entry.BookingDate : found.First)
                    : (1, state.Entry.BookingDate);
            }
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
