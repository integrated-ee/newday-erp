using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Manufacturing.Tests.CloseFootprint.CloseKit;
using static NewDay.Modules.Manufacturing.Tests.FixedOverheadPassKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.NotCosted.NotCostedKit;

namespace NewDay.Modules.Manufacturing.Tests.LateNotice;

/// <summary>
/// Shared kit of #879. The state: the production costing worker is behind, the next notice of an order's inbox names a
/// posting the order has not costed yet, and a notice sent after it is dated before that posting. The earlier date says
/// "notices first" (erratum E14), but the next notice cannot be applied; the postings may not go first because of the earlier
/// date. The worker threw, and by hand no command committed. Decided: when the next notice names one of the order's own
/// postings, the postings go first, up to that one. Then every period gets what a worker never behind gives it (MF114).
/// </summary>
internal static class LateNoticeKit
{
    /// <summary>The one order of every history here.</summary>
    public const string Mo1 = "MO-1";

    /// <summary>One way into the state. Its commands are the same on both kernels, so the document numbers are too.</summary>
    /// <param name="Givens">Set up on top of G-STOCK.</param>
    /// <param name="Before">Posted while the worker runs: the order has costed all of it.</param>
    /// <param name="Behind">Posted while the worker is behind.</param>
    /// <param name="After">Posted once it has caught up.</param>
    /// <param name="Posting">The document no. of the posting the next notice names.</param>
    /// <param name="Next">The next notice's number.</param>
    /// <param name="PendingFrom">The date of the notice sent after it: from here on the order holds the periods open.</param>
    public sealed record History(Command[] Givens, Command[] Before, Command[] Behind, Command[] After, string Posting, long Next, DateOnly PendingFrom);

    /// <summary>The histories by name, for the theories.</summary>
    public static TheoryData<string> Histories => new()
    {
        "reversed output", "reversed output after another posting", "reversed output a month after another posting", "resin from another location into a table", "month end",
    };

    public static History Of(string name) => name switch
    {
        // CsCheck seed e16796-38oO6 of F2's property on PostgreSQL, cut down to its one order. GR-2 brought 10 kg of RESIN
        // lot L-R1. The reversal's notice comes from KIT; the freight's from RESIN, dated 7 Dec as the consumption.
        "reversed output" => new(
            LateCosts(),
            KitOrder(),
            [ReversePosting("MP-2", Jan(12)), Freight()],
            [],
            "MP-2", 2, Dec(7)),

        // The posting the notice names is the second of two that wait, on another date: costing one batch is not enough.
        "reversed output after another posting" => new(
            LateCosts(),
            KitOrder(),
            [Consume(Mo1, Jan(10), Comp(1, 5m)), ReversePosting("MP-2", Jan(12)), Freight()],
            [],
            "MP-2", 2, Dec(7)),

        // Two postings wait and each has a notice of its own. The first notice goes between them: were the reversal costed
        // before it, the output would be reversed at another value than December gave it.
        "reversed output a month after another posting" => new(
            [.. LateCosts(), ShopStock()],
            KitOrder(),
            [Consume(Mo1, Dec(20), new ProductionConsumptionLine(0.5m, ComponentLineNo: 2, LocationCode: Shop, Lot: "L-R1")), ReversePosting("MP-2", Jan(12)), Freight()],
            [],
            "MP-3", 2, Dec(7)),

        // A standard order, so what the notices change ends in variances. The two notices are of one item at two locations.
        "resin from another location into a table" => new(
            [.. LateCosts(), ShopStock()],
            [
                CreateOrder(T, 2m, Dec(7)), Release(Mo1, Dec(7)),
                Consume(Mo1, Dec(7), Comp(3, 0.5m, lot: "L-R1")), Output(Mo1, Dec(8), 1m, lot: "T-1"),
            ],
            [Consume(Mo1, Jan(12), new ProductionConsumptionLine(0.5m, ComponentLineNo: 3, LocationCode: Shop, Lot: "L-R1")), Freight()],
            [CloseOrder(Mo1, Jan(15))],
            "MP-3", 2, Dec(7)),

        // An ordinary month end: the resin taken on 3 Dec waits when November's fixed overhead is settled, dated 30 Nov.
        "month end" => new(
            [.. KWithCnc(), FixedOhCnc()],
            [CreateOrder(K, 10m, Nov(4)), Release(Mo1, Nov(4)), Time(Mo1, Nov(4), Op(10, 3.5m))],
            [Consume(Mo1, Dec(3), Comp(2, 5m, lot: "L-R1")), Expense(Nov(15), 35.00m), FixedOverheadPassKit.Settle(Nov1, 35.00m)],
            [],
            "MP-2", 1, Nov(30)),

        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    /// <summary>The carrier, and rule 2: a late cost follows the goods into the orders that used them.</summary>
    private static Command[] LateCosts() => [CreateV4(), LateCostRule(2, Nov(1))];

    /// <summary>2 of the 10 kg of lot L-R1 stand in the shop.</summary>
    private static PostStockTransfer ShopStock() => new(Id(), Nov(2), Plant, Shop, [new StockTransferLine(R, 2m, Lot: "L-R1")]);

    /// <summary>A KIT order of 2 takes RESIN 0.5 kg on 7 Dec (MP-1) and puts out 1 on 8 Dec (MP-2).</summary>
    private static Command[] KitOrder() =>
    [
        CreateOrder(K, 2m, Dec(7)), Release(Mo1, Dec(7)),
        Consume(Mo1, Dec(7), Comp(2, 0.5m, lot: "L-R1")), Output(Mo1, Dec(8), 1m),
    ];

    /// <summary>The late invoice: 3.00 of freight for the 10 kg of RESIN, 0.30 a kg, dated in November.</summary>
    private static PostPurchaseInvoice Freight() => ChargeInvoice(V4, "V4-1", Nov(30), "GR-2", 1, 3.00m);

    // --- running a history --------------------------------------------------------------------------------------------------

    public static void Post(ManufacturingHarness h, params Command[] commands)
    {
        foreach (var command in commands)
        {
            h.Run(command);
        }
    }

    /// <summary>The history with a worker that is never behind: every notice arrives after its posting is costed.</summary>
    public static ManufacturingHarness NeverBehind(History x)
    {
        var h = NewHarness(x.Givens);
        Post(h, x.Before);
        Post(h, x.Behind);
        return h;
    }

    /// <summary>The history up to the state, the worker still stopped.</summary>
    public static ManufacturingHarness Behind(History x)
    {
        var h = NewHarness(x.Givens);
        Post(h, x.Before);
        h.StopProduction();
        Post(h, x.Behind);
        AssertIsTheState(x, FactsOf(h));
        return h;
    }

    /// <summary>The order is in the state, and in the way the history says: the history reaches it on either kernel.</summary>
    public static void AssertIsTheState(History x, OrderFacts order)
    {
        Assert.True(IsTheState(order), "The next notice must name a posting that waits, and a later one must be dated before it.");
        var next = order.Notices.MinBy(n => n.N)!;
        Assert.Equal((x.Next, x.Posting), (next.N, Assert.Single(NotCostedOf(order, next)).DocumentNo));
        Assert.Equal(x.PendingFrom, order.PendingDate);
    }

    /// <summary>The worker starts and works off its backlog, one delivery of each event, until no event is left.</summary>
    public static void CatchUp(ManufacturingHarness h) => h.StartProduction();

    public static OrderFacts FactsOf(ManufacturingHarness h, string order = Mo1) =>
        new Scan(h.Kernel.Streams()).Orders.Single(o => o.Order.No == order);

    /// <summary>The state of #879, from the movement rows and the notices alone.</summary>
    public static bool IsTheState(OrderFacts order) =>
        order.Notices.MinBy(n => n.N) is { } next && NotCostedOf(order, next).Length > 0 && order.Notices.Any(n => n.Date < order.Rows[0].PostingDate);

    // --- what must be true at the end -----------------------------------------------------------------------------------------

    /// <summary>
    /// What the entries of each month post to the primary accounts, other than 0: work in progress and variances by production
    /// order, stock value by item and location, the rest by party.
    /// </summary>
    public static string[] Amounts(IEnumerable<JournalEntry> journal) => Sums(journal, Month);

    private static string Month(DateOnly date) => date.ToString("yyyy-MM ", CultureInfo.InvariantCulture);

    private static string[] Sums(IEnumerable<JournalEntry> journal, Func<DateOnly, string> period) =>
        [.. ByKey(journal, period).Where(x => x.Value != 0m).Select(x => string.Create(CultureInfo.InvariantCulture, $"{x.Key} {x.Value:0.00}")).Order(StringComparer.Ordinal)];

    private static Dictionary<string, decimal> ByKey(IEnumerable<JournalEntry> journal, Func<DateOnly, string> period) =>
        journal.SelectMany(e => e.Lines.Where(l => l.Ledger is null).Select(l => (e.PostingDate, Line: l)))
            .GroupBy(x => string.Create(CultureInfo.InvariantCulture, $"{period(x.PostingDate)}{x.Line.Account} {x.Line.CostObject?.Id} {(x.Line.Stock is { } s ? s.Item + "/" + s.Location : "")} {x.Line.Party}"))
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Line.Amount.Amount));

    public static string[] Amounts(ManufacturingHarness h) => Amounts(h.Kernel.Journal.Select(e => e.Entry));

    /// <summary>What the entries of one month post to an account, all orders and items together.</summary>
    public static decimal PostedIn(ManufacturingHarness h, DateOnly month, string account) =>
        h.Kernel.Journal.Select(e => e.Entry).Where(e => (e.PostingDate.Year, e.PostingDate.Month) == (month.Year, month.Month))
            .SelectMany(e => e.Lines).Where(l => l.Ledger is null && l.Account == account).Sum(l => l.Amount.Amount);

    /// <summary>The order has costed every posting, and every inbox has applied every notice.</summary>
    public static void AssertCaughtUp(ManufacturingHarness h)
    {
        Assert.Equal(FactsOf(h).Order.Movements, CostOf(h.Kernel, Mo1)!.Position);
        Assert.Null(FactsOf(h).PendingDate);
        EveryInboxIsCaughtUp(h.Kernel);
    }

    /// <summary>The same amounts, to the cent, as <paramref name="never"/> in every period and account (MF114), and all of the next.</summary>
    public static void AssertSameAmounts(ManufacturingHarness never, ManufacturingHarness h)
    {
        Assert.Equal(Amounts(never), Amounts(h));
        AssertSameBalances(never, h);
    }

    /// <summary>In every period and account the amount of <paramref name="never"/>, give or take <paramref name="bound"/>.</summary>
    public static void AssertSamePeriods(ManufacturingHarness never, ManufacturingHarness h, decimal bound)
    {
        var (expected, actual) = (ByKey(never.Kernel.Journal.Select(e => e.Entry), Month), ByKey(h.Kernel.Journal.Select(e => e.Entry), Month));
        Assert.All(expected.Keys.Union(actual.Keys), key =>
        {
            var (was, now) = (expected.GetValueOrDefault(key), actual.GetValueOrDefault(key));
            Assert.True(Math.Abs(was - now) <= bound, string.Create(CultureInfo.InvariantCulture, $"{key}: {now}, but {was} with a worker that was never behind; the bound is {bound}."));
        });
    }

    /// <summary>The same balances, to the cent, as <paramref name="never"/>; balanced entries; a replay rebuilds the same state.</summary>
    public static void AssertSameBalances(ManufacturingHarness never, ManufacturingHarness h)
    {
        static string[] Balances(ManufacturingHarness company) => Sums(company.Kernel.Journal.Select(e => e.Entry), _ => "");

        Assert.Equal(Balances(never), Balances(h));
        Assert.Equal(never.Values(), h.Values());
        EveryEntryBalances(h.Kernel);
        ReplayAssert.RebuildsIdenticalState(h.Kernel);
    }
}
