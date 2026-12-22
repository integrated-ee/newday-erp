using NewDay.Kernel;

namespace NewDay.Modules.Inventory;

/// <summary>
/// The close blocker <c>cost.pending</c> (docs/specs/costing.md, "Cost pending and the close block"), through
/// <see cref="PeriodSlots.CloseBlockers"/>: an item and location blocks the close while the movement row after its cost
/// position exists and is dated on or before the period's end. It reads the directory and every cost stream with
/// <c>Get</c>, and that one movement row by value, so a batch, a new stream or a new pending row reruns the close, and an
/// ordinary posting to an already pending stream does not. It never reads a stock stream.
/// </summary>
internal sealed class CostCloseBlockers : IChainedProvider<CloseBlockersRequest, IReadOnlyList<CloseBlocker>>
{
    /// <summary>The items and locations whose cost streams and inboxes are read ahead together.</summary>
    private const int PrefetchedEntries = 200;

    public IReadOnlyList<CloseBlocker> Provide(CloseBlockersRequest request, IReadOnlyList<CloseBlocker> previous, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(reads);
        var blockers = previous.ToList();
        foreach (var (entry, version, notice, date) in Pending(request.Company, request.End, reads))
        {
            var day = InventoryRules.Day(date);
            var args = new List<(string, string)> { ("item", entry.ItemNo), ("location", entry.LocationCode), ("date", day) };
            if (version is { } v)
            {
                args.Add(("version", v.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }

            if (notice is { } n)
            {
                args.Add(("notice", n.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }

            blockers.Add(new CloseBlocker(
                CloseBlockerSeverity.Hard,
                entry.ItemNo + ":" + entry.LocationCode,
                new TypedError(
                    InventoryErrors.CostPending,
                    $"Cost is pending for {entry.ItemNo} at {entry.LocationCode} from {day}.",
                    "start",
                    "cost-adjusted",
                    CostAdjustment.Suggest(entry.ItemNo, entry.LocationCode),
                    ErrorArgs.Of([.. args]))));
        }

        return blockers;
    }

    /// <summary>
    /// Every item and location of the company with costing work dated on or before <paramref name="end"/> (all when null):
    /// the movement after its cost position, an unapplied notice in its inbox (part C, MF109) or a pending forwarding
    /// page; the earliest date wins, with the movement version or the notice number that holds it.
    /// </summary>
    internal static IEnumerable<(StockDirectoryEntry Entry, long? Version, long? Notice, DateOnly Date)> Pending(CompanyId company, DateOnly? end, IReadContext reads)
    {
        var directory = reads.Get<StockDirectoryRow>(InventoryStreams.Directory(company));
        var entries = directory?.Entries ?? [];
        for (var i = 0; i < entries.Count; i++)
        {
            if (i % PrefetchedEntries == 0)
            {
                // Two streams an entry, a page at a time (ADR 0047); the movement row's version is known only from the cost stream.
                reads.Prefetch([.. entries.Skip(i).Take(PrefetchedEntries).SelectMany(e => new[]
                {
                    InventoryStreams.Cost(company, e.ItemNo, e.LocationCode),
                    InventoryM2Streams.CostInbox(company, InventoryM2Streams.StockTarget(e.ItemNo, e.LocationCode)),
                })]);
            }

            var entry = entries[i];
            var state = reads.Get<CostState>(InventoryStreams.Cost(company, entry.ItemNo, entry.LocationCode));
            var next = (state?.Position ?? 0) + 1;
            var rowDate = reads.Use<StockMovementRow, DateOnly?>(InventoryStreams.Movement(company, entry.ItemNo, entry.LocationCode, next), r => r?.PostingDate);
            var target = InventoryM2Streams.StockTarget(entry.ItemNo, entry.LocationCode);
            var inbox = reads.Get<CostInboxState>(InventoryM2Streams.CostInbox(company, target));
            var noticeDate = inbox is { PendingMinDate: { } d } && inbox.Applied < inbox.Counter ? d : (DateOnly?)null;
            DateOnly? forwardDate = state?.Forwarding is { Count: > 0 } forwarding ? forwarding.Min(f => f.Date) : null;
            var date = new[] { rowDate, noticeDate, forwardDate }.Where(x => x is not null).Min();
            if (date is not { } pending || (end is not null && pending > end))
            {
                continue;
            }

            if (rowDate == pending)
            {
                yield return (entry, next, null, pending);
            }
            else if (noticeDate == pending)
            {
                yield return (entry, null, FirstNotice(company, target, inbox!, pending, reads), pending);
            }
            else
            {
                yield return (entry, null, null, pending);
            }
        }
    }

    /// <summary>The number of the first unapplied notice dated <paramref name="date"/>.</summary>
    internal static long? FirstNotice(CompanyId company, string target, CostInboxState inbox, DateOnly date, IReadContext reads)
    {
        for (var n = inbox.Applied + 1; n <= inbox.Counter; n++)
        {
            if (reads.Get<CostNoticeState>(InventoryM2Streams.CostNotice(company, target, n))?.Date == date)
            {
                return n;
            }
        }

        return null;
    }
}
