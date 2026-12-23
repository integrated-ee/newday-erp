using NewDay.Kernel;

namespace NewDay.Modules.Inventory;

/// <summary>
/// The order in which an item and location's cost takes its movements and the cost notices sent to it
/// (docs/specs/costing.md, erratum of 22 Dec 2026, #889). One rule for all who need it: the costing worker's next batch
/// (<see cref="CostingWorker"/>), and <c>cost.adjust</c> with versions, with <c>sources</c> and with neither
/// (<see cref="CostAdjustment"/>), so the command accepts what the worker sends and what the close blocker suggests.
/// <para>
/// Notices are applied in the order they were sent, not by date. They go before the movements while any of them, not only
/// the next, is dated before the next movement; on the same date movements go first. The exception: a notice <b>waits</b>
/// while it names a movement that is not costed yet. While the next notice waits, none can be applied, so the movements go
/// first, up to and including the one it names.
/// </para>
/// Pure: the cost position, the inbox and the committed notices in, the next batch out.
/// </summary>
/// <param name="company">The company.</param>
/// <param name="target">The inbox's target: <c>stock:{item}:{location}</c>.</param>
/// <param name="position">The last movement costed; 0 before the first.</param>
/// <param name="inbox">The item and location's cost inbox, or null when it never had a notice.</param>
/// <param name="reads">Reads.</param>
internal sealed class ItemCostSequence(CompanyId company, string target, long position, CostInboxState? inbox, IReadContext reads)
{
    /// <summary>The notices of a run read ahead at a time; a run stops at its first change of date, so most are short.</summary>
    public const int PrefetchedNotices = 20;

    /// <summary>The date of the earliest notice not applied yet, or null when none is left.</summary>
    private DateOnly? Earliest => inbox is not null && inbox.Applied < inbox.Counter ? inbox.PendingMinDate : null;

    /// <summary>
    /// What goes before a movement dated <paramref name="next"/>, the first one not costed. <c>NoticesFrom</c>: the notices do,
    /// and this is the date of the earliest. <c>UpTo</c>: the movements do, but no further than this one, the last that the
    /// next notice names. Both null: the movements do, as far as a batch goes. It reads one notice at most, however many
    /// movements and notices are left.
    /// </summary>
    /// <param name="next">The posting date of the first movement not costed.</param>
    public (DateOnly? NoticesFrom, long? UpTo) Before(DateOnly next)
    {
        if (Earliest is not { } earliest || earliest >= next)
        {
            return (null, null);
        }

        return Notice(inbox!.Applied + 1) is { } notice && WaitsFor(notice) is { } named ? (null, named) : (earliest, null);
    }

    /// <summary>
    /// The run of notices of one date from the inbox's next, with at most <see cref="CostAdjustment.MaxBatchLines"/> lines (a notice of
    /// more, stored before #1005, is a run of its own) and none after <paramref name="last"/>; empty when none is left. Notices that
    /// wait are in it: a run given by hand is refused for them.
    /// </summary>
    /// <param name="last">The last notice the run may take.</param>
    public IReadOnlyList<CostNoticeState> Run(long last) => Read(last, untilOneWaits: false);

    /// <summary>
    /// The run as the worker and <c>cost.adjust</c> without <c>sources</c> take it: it ends before the first notice that waits,
    /// since a run is applied whole or not at all, and reads none after that one but those read ahead with it. The next notice
    /// is always in it: the caller asks when <see cref="Before"/> says the notices go first, or when no movement is left.
    /// </summary>
    public IReadOnlyList<CostNoticeState> NextRun() => Read(long.MaxValue, untilOneWaits: true);

    private List<CostNoticeState> Read(long last, bool untilOneWaits)
    {
        var run = new List<CostNoticeState>();
        if (inbox is null)
        {
            return run;
        }

        last = Math.Min(last, inbox.Counter);
        var lines = 0;
        for (var n = inbox.Applied + 1; n <= last && lines < CostAdjustment.MaxBatchLines; n++)
        {
            if (run.Count % PrefetchedNotices == 0 && n < last)
            {
                var from = n;
                reads.Prefetch([.. Enumerable.Range(0, (int)Math.Min(PrefetchedNotices, last - n + 1)).Select(i => InventoryM2Streams.CostNotice(company, target, from + i))]);
            }

            if (Notice(n) is not { } notice
                || (run.Count > 0 && (notice.Date != run[0].Date || (CountingReads.Mutant != 8 && lines + notice.Lines.Count > CostAdjustment.MaxBatchLines) || (untilOneWaits && WaitsFor(notice) is not null))))
            {
                break;
            }

            run.Add(notice);
            lines += CountingReads.Mutant == 8 ? 1 : notice.Lines.Count;
        }

        return run;
    }

    /// <summary>The last movement that <paramref name="notice"/> names and that is not costed yet, or null when the notice can be applied.</summary>
    /// <param name="notice">The notice.</param>
    public long? WaitsFor(CostNoticeState notice)
    {
        long? named = null;
        foreach (var line in notice.Lines)
        {
            if (line.Version > position && line.Version > (named ?? 0))
            {
                named = line.Version;
            }
        }

        return named;
    }

    private CostNoticeState? Notice(long n) => reads.Get<CostNoticeState>(InventoryM2Streams.CostNotice(company, target, n));
}
