using NewDay.Kernel;

namespace NewDay.Modules.Inventory;

/// <summary>
/// Cost notices (docs/specs/manufacturing.md, "Costing part C"): a change of actual cost sent from one cost stream to
/// another, numbered per target inbox. A notice is written once and applied once, by inbox number.
/// </summary>
public static class CostNotices
{
    /// <summary>
    /// Adds one notice to a target's inbox, however many lines it has: the notice row and the inbox's counter and pending date. Only for an
    /// order, which reads nothing for a line. An item's change goes through <see cref="SendAll"/>.
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="target">The target (<c>production:{order}</c>).</param>
    /// <param name="source">The sender.</param>
    /// <param name="date">The notice's date.</param>
    /// <param name="lines">The deltas per line.</param>
    /// <param name="decision">The decision to add to.</param>
    /// <param name="reads">Reads.</param>
    /// <returns>The decision with the notice.</returns>
    public static Decision Send(CompanyId company, string target, string source, DateOnly date, IReadOnlyList<CostNoticeLine> lines, Decision decision, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(decision);
        ArgumentNullException.ThrowIfNull(reads);
        var inboxStream = InventoryM2Streams.CostInbox(company, target);
        var inbox = reads.Get<CostInboxState>(inboxStream) ?? new CostInboxState(target, 0, 0, null);
        var n = inbox.Counter + 1;
        var pending = inbox.PendingMinDate is { } known && known <= date ? known : date;
        return decision
            .AndSave(InventoryM2Streams.CostNotice(company, target, n), new CostNoticeState(target, n, source, date, lines))
            .AndSave(inboxStream, inbox with { Counter = n, PendingMinDate = pending });
    }

    /// <summary>
    /// Adds several notices to one target's inbox in one command (one per date, oldest first): numbered on from the
    /// inbox's counter, with its pending date lowered to the earliest. A date with more than
    /// <see cref="CostAdjustment.MaxBatchLines"/> lines gets several: a notice is applied whole, in one batch (#1005).
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="target">The target.</param>
    /// <param name="source">The sender.</param>
    /// <param name="runs">The notices: a date and its lines.</param>
    /// <param name="decision">The decision to add to.</param>
    /// <param name="reads">Reads.</param>
    /// <returns>The decision with the notices.</returns>
    public static Decision SendAll(CompanyId company, string target, string source, IEnumerable<(DateOnly Date, IReadOnlyList<CostNoticeLine> Lines)> runs, Decision decision, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(decision);
        ArgumentNullException.ThrowIfNull(reads);
        var inboxStream = InventoryM2Streams.CostInbox(company, target);
        var inbox = reads.Get<CostInboxState>(inboxStream) ?? new CostInboxState(target, 0, 0, null);
        foreach (var (date, lines) in runs.OrderBy(r => r.Date).SelectMany(r => r.Lines.Chunk(CountingReads.Mutant == 7 ? int.MaxValue : CostAdjustment.MaxBatchLines), (r, part) => (r.Date, part)))
        {
            var n = inbox.Counter + 1;
            decision = decision.AndSave(InventoryM2Streams.CostNotice(company, target, n), new CostNoticeState(target, n, source, date, lines));
            inbox = inbox with { Counter = n, PendingMinDate = inbox.PendingMinDate is { } known && known <= date ? known : date };
        }

        return decision.AndSave(inboxStream, inbox);
    }

    /// <summary>The run of unapplied notices of one date, from the inbox's next (at most <paramref name="max"/>).</summary>
    /// <param name="company">The company.</param>
    /// <param name="target">The target.</param>
    /// <param name="reads">Reads.</param>
    /// <param name="max">The most notices.</param>
    /// <returns>The inbox and the notices; empty when none is unapplied.</returns>
    public static (CostInboxState? Inbox, IReadOnlyList<CostNoticeState> Notices) Unapplied(CompanyId company, string target, IReadContext reads, int max = 1000)
    {
        ArgumentNullException.ThrowIfNull(reads);
        var inbox = reads.Get<CostInboxState>(InventoryM2Streams.CostInbox(company, target));
        if (inbox is null || inbox.Applied >= inbox.Counter)
        {
            return (inbox, []);
        }

        var notices = new List<CostNoticeState>();
        for (var n = inbox.Applied + 1; n <= inbox.Counter && notices.Count < max; n++)
        {
            var notice = reads.Get<CostNoticeState>(InventoryM2Streams.CostNotice(company, target, n));
            if (notice is null || (notices.Count > 0 && notice.Date != notices[0].Date))
            {
                break;
            }

            notices.Add(notice);
        }

        return (inbox, notices);
    }

    /// <summary>The inbox after a run is applied: applied up to <paramref name="to"/>, pending date from the next notice.</summary>
    /// <param name="company">The company.</param>
    /// <param name="inbox">The inbox.</param>
    /// <param name="to">The last notice applied.</param>
    /// <param name="reads">Reads.</param>
    /// <returns>The new inbox state.</returns>
    public static CostInboxState Applied(CompanyId company, CostInboxState inbox, long to, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(inbox);
        ArgumentNullException.ThrowIfNull(reads);
        DateOnly? pending = null;
        for (var n = to + 1; n <= inbox.Counter && n <= to + 1000; n++)
        {
            var notice = reads.Get<CostNoticeState>(InventoryM2Streams.CostNotice(company, inbox.Target, n));
            if (notice is not null && (pending is null || notice.Date < pending))
            {
                pending = notice.Date;
            }
        }

        if (inbox.Counter > to + 1000 && inbox.PendingMinDate is { } lower && (pending is null || lower < pending))
        {
            pending = lower;
        }

        return inbox with { Applied = to, PendingMinDate = pending, AppliedLines = null };
    }
}
