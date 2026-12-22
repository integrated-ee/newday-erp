using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.CloseFootprint.CloseKit;
using static NewDay.Modules.Manufacturing.Tests.FixedOverheadPassKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.ItemNotice;

/// <summary>
/// Shared kit of #889 (docs/specs/costing.md, erratum of 22 Dec 2026). The state: item costing is behind, the next cost notice
/// of an item and location names a movement that is not costed yet, and an unapplied notice is dated before the next
/// movement. The movement waits for the notices ("notices first") and the next notice waits for the movement, so nothing is
/// thrown, nothing commits and <c>cost.pending</c> blocks the close for good. Decided: the movements up to and including
/// the named one are costed first, then the notice.
/// </summary>
internal static class ItemNoticeKit
{
    public const string Mo1 = "MO-1";
    public const string Mo2 = "MO-2";

    /// <summary>One way into the state. Its commands are the same on both kernels, so the document numbers are too.</summary>
    /// <param name="Item">The item that gets stuck.</param>
    /// <param name="Location">Its location.</param>
    /// <param name="Givens">Set up on top of G-STOCK.</param>
    /// <param name="Before">Posted while item costing runs: everything is costed.</param>
    /// <param name="Behind">Posted while item costing is behind; production costing runs.</param>
    /// <param name="Batches">
    /// What costs <paramref name="Item"/> from the state on, in this order: <c>2-3</c> for movements, <c>n1-1</c> for notices.
    /// </param>
    /// <param name="Waiting">The number of the notice that waits when the item is stuck.</param>
    /// <param name="Named">The movement it names.</param>
    /// <param name="Person">What a person costs by hand meanwhile, one <c>cost.adjust</c> each: part of the way into the state.</param>
    public sealed record History(string Item, string Location, Command[] Givens, Command[] Before, Command[] Behind, string[] Batches, long Waiting, long Named, params (string Item, string Location)[] Person);

    public static readonly string[] Names = ["issue", "movements after the named one", "two notices that wait", "a run with a notice that waits", "month end", "transfers from two locations"];

    public static TheoryData<string> Histories => [.. Names];

    public static History Of(string name) => name switch
    {
        // The issue's steps. n1 (10 Dec) names v3, MO-2's output; n2 (30 Nov) names v1, MO-1's; v2 is the issue of 5 Dec.
        "issue" => new(K, Plant, TwoOrders(), FirstOutput(), [IssueKit(Dec(5)), .. SecondOutput(Dec(10)), Late()], ["2-2", "3-3", "n1-1", "n2-2"], 1, 3),

        // v4 has the date of the named v3 and v5 a later one: only up to v3 goes first, then the notices, then the rest.
        "movements after the named one" => new(
            K, Plant, TwoOrders(), FirstOutput(),
            [IssueKit(Dec(5)), .. SecondOutput(Dec(10)), IssueKit(Dec(10)), IssueKit(Dec(12)), Late()],
            ["2-2", "3-3", "n1-1", "n2-2", "4-4", "5-5"], 1, 3),

        // n1 names v2 and n2 names v4, both not costed; n3 is dated before all. n1 goes between the movements.
        "two notices that wait" => new(
            K, Plant, TwoOrders(), FirstOutput(),
            [.. SecondOutput(Dec(5)), IssueKit(Dec(8)), .. SecondOutput(Jan(10)), Late()],
            ["2-2", "n1-1", "3-3", "4-4", "n2-2", "n3-3"], 1, 2),

        // An output is reversed and another follows. n3, n4 and n5 have the same date, 12 Jan: n3 takes back what the reversed v2 was
        // sent and can be applied; n4 names v5, not costed. n6 is dated 30 Nov. The run of one date must end before n4.
        "a run with a notice that waits" => new(
            K, Plant, TwoOrders(), [.. FirstOutput(), .. SecondOutput(Dec(10))],
            [IssueKit(Dec(12)), ReversePosting("MP-3", Jan(12)), Output(Mo2, Jan(12), 2m), Consume(Mo2, Jan(12), Comp(2, 0.5m, lot: "L-R1")), Late()],
            ["n3-3", "3-3", "4-5", "n4-5", "n6-6"], 4, 5),

        // An ordinary month end: MO-2's output of 3 Dec and its hours wait when November's fixed overhead, dated 30 Nov, is settled.
        "month end" => new(
            K, Plant, [.. KWithCnc(), FixedOhCnc(), .. TwoOrders()],
            [Time(Mo1, Nov(28), Op(10, 3.5m)), Output(Mo1, Nov(28), 4m)],
            [IssueKit(Dec(2)), Output(Mo2, Dec(3), 4m), Time(Mo2, Dec(3), Op(10, 2m)), Expense(Nov(15), 35.00m), Settle(Nov1, 35.00m)],
            ["2-2", "3-3", "n1-1", "n2-2"], 1, 3),

        // No production: freight on goods that came to SHOP from PLANT (10 Dec) and from SUB-V3 (28 Nov). A person costs PLANT
        // and SUB-V3 by hand while SHOP's transfer of 10 Dec is not costed.
        "transfers from two locations" => new(
            R, Shop,
            [
                CreateV4(), LateCostRule(2, Nov(1)),
                Po(V1, Nov(1), SubV3, PoLine(R, 10m, 8.00m)), IssuePo("PO-4"), Receive("PO-4", Nov(1), RcLine(1, 10m, "L-R3")),
            ],
            [Move(SubV3, Nov(28), "L-R3")],
            [
                StockOut(Dec(5), Shop, ILine(R, 1m, "L-R3")), Move(Plant, Dec(10), "L-R1"),
                ChargeInvoice(V4, "V4-1", Dec(10), "GR-2", 1, 3.00m), ChargeInvoice(V4, "V4-2", Nov(30), "GR-5", 1, 4.00m),
            ],
            ["2-2", "3-3", "n1-1", "n2-2"], 1, 3, (R, Plant), (R, SubV3)),

        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    /// <summary>Two released KIT orders of 10, both at actual cost.</summary>
    private static Command[] TwoOrders() => [CreateOrder(K, 10m, Nov(20)), Release(Mo1, Nov(20)), CreateOrder(K, 10m, Nov(20)), Release(Mo2, Nov(20))];

    /// <summary>MO-1 takes SCREW 40 (4.00) and puts out KIT 4 on 28 Nov: 4 of 10, 1.60.</summary>
    private static Command[] FirstOutput() => [Consume(Mo1, Nov(28), Comp(1, 40m)), Output(Mo1, Nov(28), 4m)];

    /// <summary>MO-2 puts out KIT 4, then takes RESIN 1 kg of lot L-R1: the output's cost changes, in a notice that names it.</summary>
    private static Command[] SecondOutput(DateOnly date) => [Output(Mo2, date, 4m), Consume(Mo2, date, Comp(2, 1m, lot: "L-R1"))];

    /// <summary>MO-1 takes SCREW 10 (1.00) more on 30 Nov: +0.40 for its output of 28 Nov, in a notice of that date.</summary>
    private static PostProductionConsumption Late() => Consume(Mo1, Nov(30), Comp(1, 10m));

    private static PostStockIssue IssueKit(DateOnly date) => StockOut(date, Plant, ILine(K, 1m));

    private static PostStockTransfer Move(string from, DateOnly date, string lot) => new(Id(), date, from, Shop, [new StockTransferLine(R, 2m, Lot: lot)]);

    // --- running a history --------------------------------------------------------------------------------------------------

    public static void Post(ManufacturingHarness h, params Command[] commands)
    {
        foreach (var command in commands)
        {
            h.Run(command);
        }
    }

    /// <summary>The history with item costing that is never behind: every notice arrives after its movement is costed.</summary>
    public static ManufacturingHarness NeverBehind(History x)
    {
        var h = NewHarness(x.Givens);
        Post(h, x.Before);
        Post(h, x.Behind);
        AssertCaughtUp(h);
        return h;
    }

    /// <summary>The history with item costing stopped after <c>Before</c>.</summary>
    public static ManufacturingHarness Behind(History x)
    {
        var h = NewHarness(x.Givens);
        Post(h, x.Before);
        AssertCaughtUp(h);
        h.StopCosting();
        Post(h, x.Behind);
        Post(h, [.. x.Person.Select(p => Next(p.Item, p.Location))]);
        AssertReached(x, h.Kernel.Streams());
        return h;
    }

    /// <summary>The history is in the state, in the way it says.</summary>
    public static void AssertReached(History x, IReadOnlyDictionary<StreamId, StreamSnapshot> streams)
    {
        var facts = FactsOf(streams, x.Item, x.Location);
        Assert.True(facts.IsStuck, "The next run of notices must name a movement that is not costed, and a notice must be dated before the next movement.");
        Assert.Equal((x.Waiting, x.Named), (facts.Waiting!.N, facts.WaitsFor(facts.Waiting)[^1]));
    }

    // --- the oracle -----------------------------------------------------------------------------------------------------------

    /// <summary>What the streams say of one item and location: its movements not costed and its notices not applied.</summary>
    public sealed record StreamFacts(string Item, string Location, IReadOnlyList<(long Version, StockMovementRow Row)> Rows, IReadOnlyList<CostNoticeState> Notices)
    {
        /// <summary>The movements not costed yet that the notice names, oldest first; none when the notice can be applied.</summary>
        public long[] WaitsFor(CostNoticeState notice) => [.. notice.Lines.Select(l => l.Version).Where(v => Rows.Any(r => r.Version == v)).Distinct().Order()];

        /// <summary>
        /// The first notice that waits among the next run: the notices from the next one on that have its date, which
        /// <c>cost.adjust</c> applies together.
        /// </summary>
        public CostNoticeState? Waiting => Notices.TakeWhile(n => n.Date == Notices[0].Date).FirstOrDefault(n => WaitsFor(n).Length > 0);

        /// <summary>The state of #889: the next run waits for a movement, and the movements for a notice dated before them.</summary>
        public bool IsStuck => Waiting is not null && Notices.Any(n => n.Date < Rows[0].Row.PostingDate);
    }

    public static StreamFacts FactsOf(IReadOnlyDictionary<StreamId, StreamSnapshot> streams, string item, string location)
    {
        T? State<T>(StreamId id)
            where T : class => streams.TryGetValue(id, out var s) ? s.State as T : null;

        var target = $"stock:{item}:{location}";
        var rows = new List<(long, StockMovementRow)>();
        for (var v = (State<CostState>(InventoryStreams.Cost(Company, item, location))?.Position ?? 0L) + 1; State<StockMovementRow>(InventoryStreams.Movement(Company, item, location, v)) is { } row; v++)
        {
            rows.Add((v, row));
        }

        var inbox = State<CostInboxState>(InventoryM2Streams.CostInbox(Company, target));
        var notices = new List<CostNoticeState>();
        for (var n = (inbox?.Applied ?? 0L) + 1; n <= (inbox?.Counter ?? 0L); n++)
        {
            notices.Add(State<CostNoticeState>(InventoryM2Streams.CostNotice(Company, target, n))!);
        }

        return new StreamFacts(item, location, rows, notices);
    }

    /// <summary>Every item and location that has moved.</summary>
    public static StreamFacts[] AllFacts(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) =>
    [
        .. streams.Where(s => s.Key.Category == InventoryStreams.StockCategory && s.Value.State is StockState).Select(s => s.Key.Key.Split(':'))
            .Select(key => FactsOf(streams, key[^2], key[^1])),
    ];

    /// <summary>The batches that cost an item and location after the event at <paramref name="after"/>, as <see cref="History.Batches"/> writes them.</summary>
    public static string[] BatchesOf(IEnumerable<RecordedEvent> log, string item, string location) =>
    [
        .. log.Where(e => e.Stream == InventoryStreams.Cost(Company, item, location)).Select(e => e.Event).OfType<CostApplied>()
            .Select(a => a.FromNotice is { } n
                ? string.Create(CultureInfo.InvariantCulture, $"n{n}-{a.ToNotice}")
                : string.Create(CultureInfo.InvariantCulture, $"{a.FromVersion}-{a.ToVersion}")),
    ];

    /// <summary>
    /// Whether an outbound movement was reversed: its goods came back to the same item and location. Then even the balances depend on
    /// when costing ran (costing.md, erratum of 22 Dec 2026, open).
    /// </summary>
    public static bool BroughtBack(InMemoryKernel kernel) => Lines(kernel).Any(x =>
        x.Line.Valuation == StockValuation.Follows && x.Line.Paired is { } source && x.Stream == source.ItemNo + ":" + source.LocationCode);

    /// <summary>Whether an inbound movement was reversed, as an output is (#894: months can differ).</summary>
    public static bool InboundReversed(InMemoryKernel kernel) => Lines(kernel).Any(x => x.Line.Valuation == StockValuation.Fixed);

    /// <summary>Every line of every movement with its item and location.</summary>
    private static IEnumerable<(string Stream, StockMovementLine Line)> Lines(InMemoryKernel kernel) =>
        kernel.Streams().Where(s => s.Value.State is StockMovementRow)
            .SelectMany(s => ((StockMovementRow)s.Value.State!).Lines.Select(l => (string.Join(':', s.Key.Key.Split(':')[^3..^1]), l)));

    /// <summary>
    /// Whether a notice was applied while a movement dated before it waited, because a notice sent later is dated before both. The
    /// movement then takes its share of the notice at its own, earlier date.
    /// </summary>
    public static bool Overtaken(InMemoryKernel kernel)
    {
        var posted = new Dictionary<StreamId, long>();
        var costed = new Dictionary<StreamId, long>();
        foreach (var e in kernel.Log)
        {
            if (e.Event is StockMovementPosted)
            {
                posted[e.Stream] = posted.GetValueOrDefault(e.Stream) + 1;
            }
            else if (e.Event is CostApplied a)
            {
                var stock = InventoryStreams.Stock(Company, a.ItemNo, a.LocationCode);
                if (a.FromNotice is null)
                {
                    costed[stock] = a.ToVersion;
                }
                else if (costed.GetValueOrDefault(stock) + 1 is var next && next <= posted.GetValueOrDefault(stock) && Movement(kernel, a.ItemNo, a.LocationCode, next)!.PostingDate < a.MovementDate)
                {
                    return true;
                }
            }
        }

        return false;
    }

    // --- what must be true at the end -----------------------------------------------------------------------------------------

    /// <summary>No movement, notice or forwarding page waits, of any item or order.</summary>
    public static void AssertCaughtUp(IReadOnlyDictionary<StreamId, StreamSnapshot> streams)
    {
        Assert.All(AllFacts(streams), f => Assert.True(
            f.Rows.Count == 0 && f.Notices.Count == 0,
            $"{f.Item}/{f.Location} waits: movements {string.Join(", ", f.Rows.Select(r => $"{r.Version} of {r.Row.PostingDate:yyyy-MM-dd}"))}; notices {string.Join(", ", f.Notices.Select(n => $"{n.N} of {n.Date:yyyy-MM-dd} for {string.Join("+", n.Lines.Select(l => l.Version))}"))}."));
        Assert.All(streams.Values.Select(s => s.State).OfType<CostState>(), c => Assert.Empty(c.Forwarding));
        Assert.All(new Scan(streams).Orders, o => Assert.Null(o.PendingDate));
    }

    public static void AssertCaughtUp(ManufacturingHarness h) => AssertCaughtUp(h.Kernel.Streams());

    /// <summary>
    /// What the entries of each month post to the primary accounts, other than 0: work in progress and variances by production
    /// order, stock value by item and location, the rest by party.
    /// </summary>
    public static string[] Amounts(IEnumerable<JournalEntry> journal) => Texts(ByKey(journal, Month));

    /// <summary>The same over all months together.</summary>
    public static string[] Balances(IEnumerable<JournalEntry> journal) => Texts(ByKey(journal, _ => ""));

    private static string Month(DateOnly date) => date.ToString("yyyy-MM ", CultureInfo.InvariantCulture);

    private static string[] Texts(Dictionary<string, decimal> sums) =>
        [.. sums.Where(x => x.Value != 0m).Select(x => string.Create(CultureInfo.InvariantCulture, $"{x.Key} {x.Value:0.00}")).Order(StringComparer.Ordinal)];

    private static Dictionary<string, decimal> ByKey(IEnumerable<JournalEntry> journal, Func<DateOnly, string> period) =>
        journal.SelectMany(e => e.Lines.Where(l => l.Ledger is null).Select(l => (e.PostingDate, Line: l)))
            .GroupBy(x => string.Create(CultureInfo.InvariantCulture, $"{period(x.PostingDate)}{x.Line.Account} {x.Line.CostObject?.Id} {(x.Line.Stock is { } s ? s.Item + "/" + s.Location : "")} {x.Line.Party}"))
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Line.Amount.Amount));

    public static IEnumerable<JournalEntry> JournalOf(ManufacturingHarness h) => h.Kernel.Journal.Select(e => e.Entry);

    /// <summary>The largest difference between the two companies in one month and account.</summary>
    public static decimal LargestMonthDifference(ManufacturingHarness never, ManufacturingHarness h) => LargestDifference(never, h, Month);

    /// <summary>The largest difference between the two companies in one account over all months.</summary>
    public static decimal LargestBalanceDifference(ManufacturingHarness never, ManufacturingHarness h) => LargestDifference(never, h, _ => "");

    private static decimal LargestDifference(ManufacturingHarness never, ManufacturingHarness h, Func<DateOnly, string> period)
    {
        var (expected, actual) = (ByKey(JournalOf(never), period), ByKey(JournalOf(h), period));
        return expected.Keys.Union(actual.Keys).Select(k => Math.Abs(expected.GetValueOrDefault(k) - actual.GetValueOrDefault(k))).DefaultIfEmpty(0m).Max();
    }

    /// <summary>The same balances to the cent, every entry sums to zero, and a replay rebuilds the same state.</summary>
    public static void AssertSameBalances(ManufacturingHarness never, ManufacturingHarness h)
    {
        Assert.Equal(Balances(JournalOf(never)), Balances(JournalOf(h)));
        Assert.Equal(never.Values(), h.Values());
        EveryEntryBalances(h.Kernel);
        ReplayAssert.RebuildsIdenticalState(h.Kernel);
    }

    /// <summary>All of that, and the same amounts to the cent in every month.</summary>
    public static void AssertSameAmounts(ManufacturingHarness never, ManufacturingHarness h)
    {
        Assert.Equal(Amounts(JournalOf(never)), Amounts(JournalOf(h)));
        AssertSameBalances(never, h);
    }

    /// <summary>What the entries of one month post to an account, all orders and items together.</summary>
    public static decimal PostedIn(ManufacturingHarness h, DateOnly month, string account) =>
        JournalOf(h).Where(e => (e.PostingDate.Year, e.PostingDate.Month) == (month.Year, month.Month))
            .SelectMany(e => e.Lines).Where(l => l.Ledger is null && l.Account == account).Sum(l => l.Amount.Amount);

    /// <summary>The log, the journal, the numbers and every stream's state and version.</summary>
    public static string Everything(InMemoryKernel kernel) => Json(new
    {
        footprint = Footprint(kernel),
        streams = kernel.Streams().Select(s => new { stream = s.Key.ToString(), s.Value.Version, s.Value.State }).ToArray(),
    });

    // --- the refusals ---------------------------------------------------------------------------------------------------------

    /// <summary><c>cost.adjust</c> as the close blocker suggests it: the item and location, nothing else.</summary>
    public static AdjustCost Next(string item, string location) => new(Id(), item, location);

    public static AdjustCost Movements(string item, string location, long from, long? to = null) => new(Id(), item, location, from, to);

    public static AdjustCost Notices(string item, string location, long from, long to) => new(Id(), item, location, Sources: new CostNoticeRun(from, to));

    /// <summary>
    /// A notice given too early: the error names a movement to cost first, one of <paramref name="versions"/> that the notice
    /// names, and the command that does it.
    /// </summary>
    public static void AssertNoticeTooEarly(TypedError error, string item, string location, params long[] versions)
    {
        AssertTooEarly(error, "source-costed", item, location);
        Assert.Contains(Arg(error, "version"), versions.Select(v => v.ToString(CultureInfo.InvariantCulture)));
        Assert.Contains($"movement {Arg(error, "version")} ", error.Message, StringComparison.Ordinal);
    }

    /// <summary>A movement given too early: the error names the date of the notice to apply first.</summary>
    public static void AssertMovementTooEarly(TypedError error, string item, string location, DateOnly notice)
    {
        AssertTooEarly(error, "notices-first", item, location);
        Assert.Equal(notice.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Arg(error, "date"));
        Assert.Contains(Arg(error, "date"), error.Message, StringComparison.Ordinal);
    }

    private static void AssertTooEarly(TypedError error, string rule, string item, string location)
    {
        Assert.Equal(("cost.source-pending", "itemNo", rule), (error.Code, error.Field, error.Rule));
        Assert.Equal((item, location), (Arg(error, "item"), Arg(error, "location")));
        Assert.Equal("cost.adjust", error.Suggestion?.Command);
        Assert.Contains($"itemNo {item}, locationCode {location}", error.Suggestion!.Reason, StringComparison.Ordinal);
    }

    /// <summary>Simulates, then executes: both are refused with the same one error and write nothing.</summary>
    public static TypedError AssertRefused(ManufacturingHarness h, AdjustCost command)
    {
        var before = Everything(h.Kernel);
        var simulated = h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
        Assert.Equal(before, Everything(h.Kernel));
        var executed = h.Kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
        Assert.Equal(before, Everything(h.Kernel));
        Assert.False(executed.Committed);
        Assert.Equal(Describe(simulated), Describe(executed));
        return Assert.Single(executed.Errors);
    }
}
