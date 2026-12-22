using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// #771: what the rows the period close finds pending cost adjustments by (<see cref="CostCloseRows"/>,
/// docs/adr/0064-cost-pending-close-rows.md) must say, worked out without them. The scan is what the close did before: the
/// costing work left of every item and location that ever moved, from the streams themselves (no directory, no close row,
/// not even an inbox's pending date). The event log says what the period closes have taken out. Linked into the
/// manufacturing tests, so it depends on nothing but the kernel and the inventory module.
/// </summary>
public static class CostCloseRowsKit
{
    /// <summary>The categories of the rows.</summary>
    public static readonly string[] Categories = [CostCloseRows.PostedCategory, CostCloseRows.ReachedCategory, CostCloseRows.NotifiedCategory];

    /// <summary>One item and location, by its streams.</summary>
    /// <param name="Pair"><c>item:location</c>.</param>
    /// <param name="Posted">Its last movement.</param>
    /// <param name="PostedOn">That movement's date.</param>
    /// <param name="Position">The last movement costed; 0 when none is.</param>
    /// <param name="CostedOn">That movement's date.</param>
    /// <param name="Next">The date of the movement after it.</param>
    /// <param name="Notices">The unapplied notices, in inbox order.</param>
    /// <param name="Pages">The forwarding pages left.</param>
    public sealed record StockFacts(
        string Pair,
        long Posted,
        DateOnly PostedOn,
        long Position,
        DateOnly? CostedOn,
        DateOnly? Next,
        IReadOnlyList<CostNoticeState> Notices,
        IReadOnlyList<CostForwarding> Pages)
    {
        /// <summary>
        /// The blocker of a period that ends on <paramref name="end"/>, or null: the earliest work's date, and what is
        /// waiting: of one date a movement comes before a notice, and a notice before a page.
        /// </summary>
        public string? Blocker(DateOnly end)
        {
            var first = new[] { Next, Notices.Min(n => (DateOnly?)n.Date), Pages.Min(p => (DateOnly?)p.Date) }.Min();
            if (first is not { } date || date > end)
            {
                return null;
            }

            return Next == date ? Text(Pair, date, "version", Position + 1)
                : Notices.FirstOrDefault(n => n.Date == date) is { } notice ? Text(Pair, date, "notice", notice.N)
                : Text(Pair, date, "page", 0L);
        }
    }

    private static string Text(string pair, DateOnly date, string waiting, long number) =>
        string.Create(CultureInfo.InvariantCulture, $"{pair} {date:yyyy-MM-dd} {waiting}") + (waiting == "page" ? "" : " " + number.ToString(CultureInfo.InvariantCulture));

    /// <summary>Every item and location of the company that ever moved, in order.</summary>
    public static StockFacts[] Scan(CompanyId company, IReadOnlyDictionary<StreamId, StreamSnapshot> streams)
    {
        var own = company.Value.ToString("D", CultureInfo.InvariantCulture) + ":";
        var states = streams.Where(s => s.Key.Key.StartsWith(own, StringComparison.Ordinal)).Select(s => s.Value.State).ToArray();
        var notices = states.OfType<CostNoticeState>().ToLookup(n => n.Target, StringComparer.Ordinal);
        T? State<T>(StreamId id)
            where T : class => streams.TryGetValue(id, out var s) ? s.State as T : null;

        return
        [
            .. states.OfType<StockMovementRow>().GroupBy(r => (r.ItemNo, r.LocationCode)).Select(rows =>
            {
                var (item, location) = rows.Key;
                var target = InventoryM2Streams.StockTarget(item, location);
                var cost = State<CostState>(InventoryStreams.Cost(company, item, location));
                var position = cost?.Position ?? 0L;
                var applied = State<CostInboxState>(InventoryM2Streams.CostInbox(company, target))?.Applied ?? 0L;
                var last = rows.MaxBy(r => r.Version)!;
                return new StockFacts(
                    item + ":" + location,
                    last.Version,
                    last.PostingDate,
                    position,
                    rows.FirstOrDefault(r => r.Version == position)?.PostingDate,
                    rows.FirstOrDefault(r => r.Version == position + 1)?.PostingDate,
                    [.. notices[target].Where(n => n.N > applied).OrderBy(n => n.N)],
                    cost?.Forwarding ?? []);
            }).OrderBy(f => f.Pair, StringComparer.Ordinal),
        ];
    }

    /// <summary>The blockers the scan gives for a period that ends on <paramref name="end"/>, in subject order.</summary>
    public static string[] Blockers(IEnumerable<StockFacts> scan, DateOnly end) => [.. scan.Select(f => f.Blocker(end)).OfType<string>()];

    /// <summary>The <c>cost.pending</c> blockers the close slot gives for [start, end], in subject order.</summary>
    public static async Task<string[]> BlockersAsync(ICommittedReads kernel, CompanyId company, DateOnly start, DateOnly end)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        var blockers = await kernel.ReadCommittedAsync(
            TestContexts.Default with { Company = company },
            r => r.Provide(PeriodSlots.CloseBlockers, new CloseBlockersRequest(company, start, end)),
            TestContext.Current.CancellationToken);
        return
        [
            .. blockers.Where(b => b.Error.Code == InventoryErrors.CostPending).OrderBy(b => b.Subject, StringComparer.Ordinal).Select(b =>
            {
                var args = b.Error.Args!;
                Assert.Equal((CloseBlockerSeverity.Hard, args["item"] + ":" + args["location"]), (b.Severity, b.Subject));
                var waiting = args.ContainsKey("version") ? "version" : args.ContainsKey("notice") ? "notice" : "page";
                Assert.Equal(waiting == "page" ? 3 : 4, args.Count);
                return Text(
                    b.Subject,
                    DateOnly.ParseExact(args["date"], "yyyy-MM-dd", CultureInfo.InvariantCulture),
                    waiting,
                    waiting == "page" ? 0L : long.Parse(args[waiting], CultureInfo.InvariantCulture));
            }),
        ];
    }

    /// <summary>The entries of a category's rows, in order, after checking that every row holds its own bucket's items and locations only, in order.</summary>
    private static CostVersion[] Entries<TRow>(IReadOnlyDictionary<StreamId, StreamSnapshot> streams, int buckets, Func<int, StreamId> row, Func<TRow, IReadOnlyList<CostVersion>> of)
        where TRow : class
    {
        var entries = new List<CostVersion>();
        foreach (var bucket in Enumerable.Range(0, buckets).Where(bucket => streams.ContainsKey(row(bucket))))
        {
            var pairs = of(Assert.IsType<TRow>(streams[row(bucket)].State));
            Assert.All(pairs, p => Assert.Equal(bucket, CostCloseRows.Bucket(p.Pair, buckets)));
            Assert.Equal(pairs.Select(p => p.Pair).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal), pairs.Select(p => p.Pair));
            entries.AddRange(pairs);
        }

        return [.. entries.OrderBy(p => p.Pair, StringComparer.Ordinal)];
    }

    private static (CostVersion[] Posted, CostVersion[] Reached, string[] Paged, IReadOnlyList<string> Notified) Read(CompanyId company, IReadOnlyDictionary<StreamId, StreamSnapshot> streams) =>
    (
        Entries<CostPostedRow>(streams, CostCloseRows.PostedBuckets, b => CostCloseRows.PostedRow(company, b), r => r.Pairs),
        Entries<CostReachedRow>(streams, CostCloseRows.ReachedBuckets, b => CostCloseRows.ReachedRow(company, b), r => r.Pairs),
        [
            .. Enumerable.Range(0, CostCloseRows.ReachedBuckets)
                .SelectMany(b => streams.TryGetValue(CostCloseRows.ReachedRow(company, b), out var row) ? ((CostReachedRow)row.State!).Paged : [])
                .Order(StringComparer.Ordinal),
        ],
        streams.TryGetValue(CostCloseRows.NotifiedRow(company), out var notified) ? ((CostNotifiedRow)notified.State!).Pairs : []);

    /// <summary>
    /// What the rows hold, one text per item and location: <c>FILTER:SHOP 2/3</c> is costed through its 2nd movement and moved
    /// last by its 3rd (0 when the row does not have it); <c>page</c> and <c>notice</c> follow when one is left.
    /// </summary>
    public static string[] Rows(CompanyId company, IReadOnlyDictionary<StreamId, StreamSnapshot> streams)
    {
        var (posted, reached, paged, notified) = Read(company, streams);
        static long Of(CostVersion[] entries, string pair) => entries.FirstOrDefault(e => e.Pair == pair)?.Version ?? 0L;
        return
        [
            .. posted.Concat(reached).Select(e => e.Pair).Concat(paged).Concat(notified).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                .Select(pair => string.Create(CultureInfo.InvariantCulture, $"{pair} {Of(reached, pair)}/{Of(posted, pair)}")
                    + (paged.Contains(pair) ? " page" : "") + (notified.Contains(pair) ? " notice" : "")),
        ];
    }

    /// <summary>The texts of <see cref="Rows"/> with work left: not costed through the last movement, or a page or a notice.</summary>
    public static string[] Left(CompanyId company, IReadOnlyDictionary<StreamId, StreamSnapshot> streams) =>
        [.. Rows(company, streams).Where(r => r.Split(' ', '/') is var words && (words[1] != words[2] || words.Length > 3))];

    /// <summary>
    /// The items and locations whose last event of a kind no period close has passed: none committed after it that closed a
    /// period starting after its date.
    /// </summary>
    private static string[] NotPassed(CompanyId company, IReadOnlyList<RecordedEvent> log, Func<Event, (string Pair, DateOnly Date)?> of)
    {
        var own = company.Value.ToString("D", CultureInfo.InvariantCulture) + ":";
        var last = new Dictionary<string, (int At, DateOnly Date)>(StringComparer.Ordinal);
        var closes = new List<(int At, DateOnly Start)>();
        for (var at = 0; at < log.Count; at++)
        {
            if (log[at].Event is PeriodClosed closed && log[at].Stream == Periods.Calendar(company))
            {
                closes.Add((at, closed.Start));
            }
            else if (of(log[at].Event) is { } found && log[at].Stream.Key.StartsWith(own, StringComparison.Ordinal))
            {
                last[found.Pair] = (at, found.Date);
            }
        }

        return [.. last.Where(l => !closes.Any(c => c.At > l.Value.At && c.Start > l.Value.Date)).Select(l => l.Key).Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// The rows say of every item and location what is so, together they give exactly the work the scan finds, and they have
    /// lost exactly what the period closes have passed. Returns the scan.
    /// </summary>
    public static StockFacts[] AssertTheRowsAreTheScan(CompanyId company, IReadOnlyDictionary<StreamId, StreamSnapshot> streams, IReadOnlyList<RecordedEvent> log)
    {
        var scan = Scan(company, streams);
        var facts = scan.ToDictionary(f => f.Pair, StringComparer.Ordinal);
        var (posted, reached, paged, notified) = Read(company, streams);
        Assert.All(posted, p => Assert.Equal((facts[p.Pair].Posted, facts[p.Pair].PostedOn), (p.Version, p.Date)));
        Assert.All(reached, p => Assert.Equal((facts[p.Pair].Position, facts[p.Pair].CostedOn), (p.Version, p.Date)));

        var costed = reached.ToDictionary(p => p.Pair, p => p.Version, StringComparer.Ordinal);
        Assert.Equal(scan.Where(f => f.Next is not null).Select(f => f.Pair), posted.Where(p => p.Version > costed.GetValueOrDefault(p.Pair)).Select(p => p.Pair));
        Assert.Equal(scan.Where(f => f.Pages.Count > 0).Select(f => f.Pair), paged);
        Assert.Equal(scan.Where(f => f.Notices.Count > 0).Select(f => f.Pair), notified);

        Assert.Equal(
            NotPassed(company, log, e => e is StockMovementPosted m ? (m.ItemNo + ":" + m.LocationCode, m.PostingDate) : null),
            posted.Select(p => p.Pair));
        Assert.Equal(
            NotPassed(company, log, e => e is CostApplied a && a.ToVersion >= a.FromVersion ? (a.ItemNo + ":" + a.LocationCode, a.MovementDate) : null),
            reached.Select(p => p.Pair));
        return scan;
    }

    /// <summary>The rows with their versions, as text: what two kernels, or a rebuild and the commits, must agree on.</summary>
    public static string Text(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) => KernelJson.Canonical(streams
        .Where(s => Categories.Contains(s.Key.Category))
        .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
        .Select(s => new { Row = s.Key.ToString(), s.Value.Version, s.Value.State })
        .ToArray());
}
