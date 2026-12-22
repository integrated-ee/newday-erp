using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Ledger;
using static NewDay.Modules.Manufacturing.Tests.CloseFootprint.CloseKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.CloseFootprint;

/// <summary>
/// A company with January to November 2026 closed, three open caught-up orders, and first 50, then more than a thousand
/// finished orders in December (closed, fully costed, variances settled; every tenth an actual-cost order, every tenth a
/// released order that was cancelled). Built once: <c>period.close</c> of December and <c>year-end.close</c> of 2026 are
/// simulated at both sizes.
/// </summary>
public sealed class FinishedOrdersCompany
{
    public const int Few = 50;
    public const int Many = 1_100;

    private static readonly DateOnly Y2026 = new(2026, 1, 1);

    public FinishedOrdersCompany()
    {
        var h = NewHarness();
        foreach (var month in Enumerable.Range(1, 9).Append(11))
        {
            h.Run(new ClosePeriod(Id(), new DateOnly(2026, month, 1)));
        }

        h.Run(new SetLedgerSetup(Id(), YearEndResultAccount: "2990"));
        for (var i = 0; i < 3; i++)
        {
            var open = OrderNo(h.Run(CreateOrder(K, 10m, Dec(2))));
            h.Run(Release(open, Dec(2)));
            h.Run(Consume(open, Dec(3), Comp(1, 10m)));
            Open.Add(open);
        }

        Grow(h, Few);
        (SmallPeriod, SmallYear) = Closes(h);
        Grow(h, Many);
        (LargePeriod, LargeYear) = Closes(h);
        Harness = h;
    }

    public ManufacturingHarness Harness { get; }

    public List<string> Open { get; } = [];

    public ExecutionResult SmallPeriod { get; }

    public ExecutionResult SmallYear { get; }

    public ExecutionResult LargePeriod { get; }

    public ExecutionResult LargeYear { get; }

    public static ClosePeriod December => new(Id(), Dec1);

    public static CloseFiscalYear Year => new(Id(), Y2026);

    private static (ExecutionResult Period, ExecutionResult Year) Closes(ManufacturingHarness h) =>
        (h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(December)), h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(Year)));

    private int _finished;

    private void Grow(ManufacturingHarness h, int to)
    {
        for (; _finished < to; _finished++)
        {
            var item = _finished % 10 == 3 ? K : T;
            var order = OrderNo(h.Run(CreateOrder(item, 1m, Dec(5))));
            h.Run(Release(order, Dec(5)));
            if (_finished % 10 == 7)
            {
                h.Run(new CancelProductionOrder(Id(), order));
                continue;
            }

            h.Run(item == K ? Consume(order, Dec(5), Comp(1, 1m)) : Time(order, Dec(5), Op(20, 0.1m)));
            h.Run(Output(order, Dec(5), 1m, lot: item == K ? null : "T-1"));
            h.Run(CloseOrder(order, Dec(5)));
        }
    }
}

/// <summary>#809 F1: the close's footprint does not depend on how many finished production orders a company has.</summary>
public sealed class CloseFootprintTests(FinishedOrdersCompany company) : IClassFixture<FinishedOrdersCompany>
{
    /// <summary>The givens are what F1 says: at least a thousand finished orders, of which nothing is left to cost or settle.</summary>
    [Fact]
    public void F1_givens_the_finished_orders_are_closed_costed_and_settled()
    {
        var orders = new Scan(company.Harness.Kernel.Streams()).Orders;

        var finished = orders.Where(o => !company.Open.Contains(o.Order.No)).ToArray();
        Assert.Equal(FinishedOrdersCompany.Many, finished.Length);
        Assert.All(finished, o => Assert.Contains(o.Order.Status, new[] { ProductionOrderStatus.Closed, ProductionOrderStatus.Cancelled }));
        Assert.All(finished, o => Assert.Equal(((DateOnly?)null, (DateOnly?)null), (o.PendingDate, o.UnsettledMonth(Dec1))));
        // The settlements are real ones: every closed standard order has a December settlement.
        var standard = finished.Where(o => o.Order.ItemNo == T && o.Order.Status == ProductionOrderStatus.Closed).ToArray();
        Assert.Equal(FinishedOrdersCompany.Many * 8 / 10, standard.Length);
        Assert.All(standard, o => Assert.Contains(o.Settlements, s => s.Period == Dec1));
        Assert.All(company.Open, no => Assert.Equal(ProductionOrderStatus.Released, Order(company.Harness.Kernel, no)!.Status));
    }

    private static void AssertSameFootprint(ExecutionResult small, ExecutionResult large)
    {
        Assert.True(small.Succeeded, $"{FinishedOrdersCompany.Few} finished orders: {Json(small.Errors)}");
        Assert.True(large.Succeeded, $"{FinishedOrdersCompany.Many} finished orders: {Json(large.Errors)}");
        Assert.Equal(PageKit.PerCategory(PageKit.Names(small)), PageKit.PerCategory(PageKit.Names(large)));
        Assert.Equal(Comparable(PageKit.Names(small)), Comparable(PageKit.Names(large)));
    }

    /// <summary>
    /// Every name as text, sorted, one entry per name. Only the version at the end of an <c>inventory.movement</c> key is
    /// masked: it grows with every stock posting and says nothing about finished orders. Since #771 the close reads no
    /// movement row of an item and location whose cost is adjusted, only of a pending one. The item, the location and how many
    /// such rows are read still count.
    /// </summary>
    private static string[] Comparable(IEnumerable<StreamId> names) =>
    [
        .. names.Select(n => n.Category == "inventory.movement" ? $"{n.Category}/{n.Key[..n.Key.LastIndexOf(':')]}:*" : n.ToString())
            .Order(StringComparer.Ordinal),
    ];

    [Fact]
    public void F1_the_footprint_comparison_still_catches_one_more_finished_order()
    {
        // Guards the mask above: a name of a finished order, added or read instead of an open order's, a first movement row, one
        // more of an item already read and one of another item all make two footprints differ; only the version does not. The
        // movement rows are named here, because the close reads none when every cost is adjusted (#771).
        var names = PageKit.Names(company.LargePeriod);
        var finished = new Scan(company.Harness.Kernel.Streams()).Orders.Last(o => !company.Open.Contains(o.Order.No)).Order.No;
        var added = ProductionStreams.Cost(Company, finished);
        var opens = names.First(n => n.Key.Split(':').Contains(company.Open[0]));
        var swapped = new StreamId(opens.Category, string.Join(':', opens.Key.Split(':').Select(k => k == company.Open[0] ? finished : k)));
        var movement = Inventory.InventoryStreams.Movement(Company, R, Plant, 2);
        var another = Inventory.InventoryStreams.Movement(Company, R, Plant, 1);
        var otherItem = Inventory.InventoryStreams.Movement(Company, K, Plant, 2);

        Assert.DoesNotContain(names, n => n == added || n == swapped || n == movement || n == another || n == otherItem);
        Assert.NotEqual(Comparable(names), Comparable(names.Append(added)));
        Assert.NotEqual(Comparable(names), Comparable(names.Where(n => n != opens).Append(swapped)));
        Assert.NotEqual(Comparable(names), Comparable(names.Append(movement)));
        Assert.NotEqual(Comparable(names.Append(movement)), Comparable(names.Append(movement).Append(another)));
        Assert.NotEqual(Comparable(names.Append(movement)), Comparable(names.Append(otherItem)));
        Assert.Equal(Comparable(names.Append(movement)), Comparable(names.Append(another)));
    }

    [Fact]
    public void F1_the_footprint_of_period_close_is_the_same_with_50_and_with_1100_finished_orders()
    {
        // [SCENARIO] F1 (#809)
        TestContext.Current.TestOutputHelper?.WriteLine($"period.close: {PageKit.Names(company.SmallPeriod).Count} names with {FinishedOrdersCompany.Few} orders: {Json(PageKit.PerCategory(PageKit.Names(company.SmallPeriod)))}");
        AssertSameFootprint(company.SmallPeriod, company.LargePeriod);
    }

    [Fact]
    public void F1_the_footprint_of_year_end_close_is_the_same_with_50_and_with_1100_finished_orders()
    {
        // [SCENARIO] F1 (#809)
        AssertSameFootprint(company.SmallYear, company.LargeYear);
    }

    [Fact]
    public void F1_period_close_commits_under_the_default_limit()
    {
        // [SCENARIO] F1: executed on a replay of the company, so the other tests keep December open.
        var kernel = company.Harness.Kernel.Replay();
        Assert.Equal(5_000, kernel.MaxPlanFootprint);

        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(FinishedOrdersCompany.December));

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Equal(Dec1, Assert.Single(Emitted<PeriodClosed>(result)).Start);
    }

    [Fact]
    public void F1_year_end_close_commits_under_the_default_limit_and_closes_December()
    {
        // [SCENARIO] F1
        var kernel = company.Harness.Kernel.Replay();
        Assert.Equal(5_000, kernel.MaxPlanFootprint);

        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(FinishedOrdersCompany.Year));

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Single(Emitted<YearClosed>(result));
        Assert.Equal(Dec1, Assert.Single(Emitted<PeriodClosed>(result)).Start);
    }

    [Fact]
    public void F1_an_uncosted_order_among_1100_finished_ones_still_blocks_both_closes_and_only_it()
    {
        // [SCENARIO] F1 with F2: reading less must not lose the one order that is not costed.
        var kernel = company.Harness.Kernel.Replay();
        var order = company.Open[1];
        Run(kernel, Consume(order, Dec(20), Comp(1, 1m)));
        Run(kernel, new Inventory.AdjustCost(Id(), Sw, Plant));

        foreach (var close in new Command[] { FinishedOrdersCompany.December, FinishedOrdersCompany.Year })
        {
            var refused = kernel.Simulate(TestContexts.Default, CommandPlan.Of(close));

            Assert.False(refused.Succeeded);
            Assert.Equal(new[] { Cost(order, Dec(20)) }, Texts(refused));
        }
    }
}
