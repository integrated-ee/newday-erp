using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Inventory.Tests.B.CostCloseRowsKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.CloseFootprint;

/// <summary>
/// #771 for the costing work only production gives an item and location, without a movement of its own: cost notices (a late
/// cost of a finished item) and forwarding pages (a revalued layer with more takes than one batch follows). The inventory
/// tests (<c>CostPendingOpenSet*</c>, <c>CostCloseRows*</c>) have the movements and the batches. In the scenarios the
/// workers are stopped and every batch is sent by hand, so that each state in between is seen.
/// </summary>
public sealed class CostCloseRowsNoticeTests(ITestOutputHelper output)
{
    /// <summary>
    /// Two orders of 10 KIT at PLANT (FIFO, actual cost), each put out on 3 Nov, and 2 of the first one's sent to SHOP on
    /// 5 Nov; everything is costed and the workers are stopped.
    /// </summary>
    internal static (ManufacturingHarness H, string First, string Second) TwoOrders()
    {
        var h = NewHarness(KTolerances(100m, 100m));
        string Order()
        {
            var order = OrderNo(h.Run(CreateOrder(K, 10m, Nov(2))));
            h.Run(Release(order, Nov(2)));
            h.Run(Consume(order, Nov(2), Comp(1, 100m), Comp(2, 5m, lot: "L-R1")));
            h.Run(Output(order, Nov(3), 10m));
            return order;
        }

        var (first, second) = (Order(), Order());
        h.Run(new PostStockTransfer(Id(), Nov(5), Plant, Shop, [new StockTransferLine(K, 2m)]));
        AssertLeft(h);
        h.Stop();
        return (h, first, second);
    }

    /// <summary>More screws for the first order, costed up to KIT:PLANT's inbox.</summary>
    internal static void LateScrews(ManufacturingHarness h, string order, DateOnly date)
    {
        Step(h, Consume(order, date, Comp(1, 10m)));
        Step(h, new AdjustCost(Id(), Sw, Plant));
        Step(h, new AdjustProductionCost(Id(), order));
    }

    /// <summary>More resin for the second order, costed up to KIT:PLANT's inbox.</summary>
    internal static void LateResin(ManufacturingHarness h, string order, DateOnly date)
    {
        Step(h, Consume(order, date, Comp(2, 1m, lot: "L-R2")));
        Step(h, new AdjustCost(Id(), R, Plant));
        Step(h, new AdjustProductionCost(Id(), order));
    }

    /// <summary>
    /// Runs a command and checks which of the rows it wrote: a posting the last movements and none of the others, a batch any
    /// but those (ADR 0064: no row is written by both).
    /// </summary>
    internal static void Step(ManufacturingHarness h, Command command)
    {
        string Written(bool posted) => Json(h.Kernel.Streams()
            .Where(s => Categories.Contains(s.Key.Category) && s.Key.Category == CostCloseRows.PostedCategory == posted)
            .Select(s => $"{s.Key} {s.Value.Version}").Order(StringComparer.Ordinal).ToArray());
        var others = command is AdjustCost or AdjustProductionCost;
        var before = Written(others);
        h.Run(command);
        Assert.Equal(before, Written(others));
    }

    /// <summary>The rows and the blockers are the scan's, and the rows have this work left.</summary>
    private static void AssertLeft(ManufacturingHarness h, params string[] left)
    {
        var scan = AssertTheRowsAreTheScan(Company, h.Kernel.Streams(), h.Kernel.Log);
        Assert.Equal(left, Left(Company, h.Kernel.Streams()));
        foreach (var end in new[] { Nov(7), Nov(9), Nov(30), Dec(31), Jan(31) })
        {
            Assert.Equal(Blockers(scan, end), Close(h, end));
        }
    }

    /// <summary>The <c>cost.pending</c> blockers of a period from 1 Nov to <paramref name="end"/>.</summary>
    private static string[] Close(ManufacturingHarness h, DateOnly end) => BlockersAsync(h.Kernel, Company, Nov(1), end).GetAwaiter().GetResult();

    /// <summary>The number of the next notice an inbox of KIT applies.</summary>
    internal static long NextNotice(ManufacturingHarness h, string location) =>
        (h.Kernel.State<CostInboxState>(InventoryM2Streams.CostInbox(Company, InventoryM2Streams.StockTarget(K, location)))?.Applied ?? 0L) + 1;

    [Fact]
    public void A_late_cost_lists_every_item_and_location_it_reaches_until_its_last_notice_is_applied()
    {
        // [SCENARIO] A late cost of 10 Nov, then one of 8 Nov, reach KIT:PLANT as its notices n and n + 1; its batches pass the
        // first on to KIT:SHOP, where 2 of the kits went. No kit moves: only the notices make them pending.
        var (h, first, second) = TwoOrders();
        var (n, atShop) = (NextNotice(h, Plant), NextNotice(h, Shop));
        var screws = StockVersion(h.Kernel, Sw, Plant);

        Step(h, Consume(first, Nov(10), Comp(1, 10m)));
        AssertLeft(h, $"SCREW:PLANT {screws}/{screws + 1}");
        Step(h, new AdjustCost(Id(), Sw, Plant));
        AssertLeft(h);
        Step(h, new AdjustProductionCost(Id(), first));
        AssertLeft(h, "KIT:PLANT 3/3 notice");
        Assert.Equal([$"KIT:PLANT 2026-11-10 notice {n}"], Close(h, Nov(30)));
        Assert.Empty(Close(h, Nov(9)));

        // The second notice is dated before the first: the close names the earliest. The row, which lists the pair already, is
        // not written again.
        var version = h.Kernel.Load(CostCloseRows.NotifiedRow(Company)).Version;
        LateResin(h, second, Nov(8));
        AssertLeft(h, "KIT:PLANT 3/3 notice");
        Assert.Equal([$"KIT:PLANT 2026-11-08 notice {n + 1}"], Close(h, Nov(30)));
        Assert.Equal([$"KIT:PLANT 2026-11-08 notice {n + 1}"], Close(h, Nov(9)));
        Assert.Empty(Close(h, Nov(7)));
        Assert.Equal(version, h.Kernel.Load(CostCloseRows.NotifiedRow(Company)).Version);

        // One of the two applied: still listed, and KIT:SHOP has the first's share.
        Step(h, new AdjustCost(Id(), K, Plant, Sources: new CostNoticeRun(n, n)));
        AssertLeft(h, "KIT:PLANT 3/3 notice", "KIT:SHOP 1/1 notice");
        Assert.Equal([$"KIT:PLANT 2026-11-08 notice {n + 1}", $"KIT:SHOP 2026-11-10 notice {atShop}"], Close(h, Nov(30)));

        // An issue of a kit while its notice waits: a movement and a notice, and each goes on its own.
        Step(h, StockOut(Nov(12), Plant, ILine(K, 1m)));
        AssertLeft(h, "KIT:PLANT 3/4 notice", "KIT:SHOP 1/1 notice");
        Step(h, new AdjustCost(Id(), K, Plant, Sources: new CostNoticeRun(n + 1, n + 1)));
        AssertLeft(h, "KIT:PLANT 3/4", "KIT:SHOP 1/1 notice");
        Step(h, new AdjustCost(Id(), K, Plant));
        AssertLeft(h, "KIT:SHOP 1/1 notice");

        var refused = h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(new ClosePeriod(Id(), Nov(1))));
        Assert.Contains(refused.Errors, e => e.Code == InventoryErrors.CostPending && e.Args!["item"] == K && e.Args["location"] == Shop);

        Step(h, new AdjustCost(Id(), K, Shop));
        AssertLeft(h);
        ReplayAssert.RebuildsIdenticalState(h.Kernel);
    }

    /// <summary>
    /// 1,200 kits put out as one layer and issued on 1,200 lines in November, then, with the workers stopped, a late cost of
    /// 10 January, which waits as the notice returned. The batch that applies it follows 1,000 of the layer's takes and leaves
    /// the rest as a page.
    /// </summary>
    private static (ManufacturingHarness H, long Notice) LateCostOfManyIssues()
    {
        var h = NewHarness([.. KTolerances(100m), StockIn(Nov(1), Plant, RLine(Sw, 20000m, 0.10m))]);
        var order = OrderNo(h.Run(CreateOrder(K, 1200m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        h.Run(Consume(order, Nov(2), Comp(1, 12000m)));
        h.Run(Output(order, Nov(3), 1200m));
        for (var i = 0; i < 3; i++)
        {
            h.Run(StockOut(Nov(5), Plant, [.. Enumerable.Range(0, 400).Select(_ => ILine(K, 1m))]));
        }

        AssertLeft(h);
        h.Stop();
        var n = NextNotice(h, Plant);
        LateScrews(h, order, Jan(10));
        AssertLeft(h, "KIT:PLANT 4/4 notice");
        return (h, n);
    }

    [Fact]
    public void A_notice_and_a_page_stay_when_a_period_close_has_taken_out_the_movements_of_their_item()
    {
        // [SCENARIO] A late cost of 10 January. With its notice waiting, November and December close: the kits moved last before
        // December, so the rows forget how far they are costed, but not the notice, nor the page the batch leaves. Each blocks
        // January alone, from the late cost's date.
        var (h, n) = LateCostOfManyIssues();
        h.Run(new ClosePeriod(Id(), Nov(1)));
        AssertLeft(h, "KIT:PLANT 4/4 notice");
        h.Run(new ClosePeriod(Id(), Dec(1)));
        AssertLeft(h, "KIT:PLANT 0/0 notice");
        Assert.Equal([$"KIT:PLANT 2027-01-10 notice {n}"], Close(h, Jan(31)));

        Step(h, new AdjustCost(Id(), K, Plant));
        Assert.Single(h.Kernel.State<CostState>(InventoryStreams.Cost(Company, K, Plant))!.Forwarding);
        AssertLeft(h, "KIT:PLANT 0/0 page");
        Assert.Equal(["KIT:PLANT 2027-01-10 page"], Close(h, Jan(31)));

        // A close that finds nothing to take out of the row leaves the page in it too.
        h.Run(new ReopenPeriod(Id(), Dec(1)));
        h.Run(new ClosePeriod(Id(), Dec(1)));
        AssertLeft(h, "KIT:PLANT 0/0 page");

        Step(h, new AdjustCost(Id(), K, Plant));
        AssertLeft(h);
        ReplayAssert.RebuildsIdenticalState(h.Kernel);
    }

    [Fact]
    public void A_notice_and_a_page_block_their_period_when_the_item_itself_moved_only_after_it()
    {
        // [SCENARIO] A late cost of 10 January, and a kit received on 5 February that is not costed. The close of January does not
        // stop at the movement, which is dated after the period: it finds the notice, and once that is applied the page, both of
        // 10 January.
        var (h, n) = LateCostOfManyIssues();
        Step(h, StockIn(Jan(31).AddDays(5), Plant, RLine(K, 1m, 5.00m)));
        AssertLeft(h, "KIT:PLANT 4/5 notice");
        Assert.Equal([$"KIT:PLANT 2027-01-10 notice {n}"], Close(h, Jan(31)));

        Step(h, new AdjustCost(Id(), K, Plant, Sources: new CostNoticeRun(n, n)));
        AssertLeft(h, "KIT:PLANT 4/5 page");
        Assert.Equal(["KIT:PLANT 2027-01-10 page"], Close(h, Jan(31)));
    }

    [Fact]
    public void After_every_step_of_a_random_history_the_rows_and_the_blockers_are_the_scans()
    {
        // [PROPERTY] #771 on the production histories of #809 (orders, reversals, late charges and invoice differences, both
        // workers stopped and started, months closed): after every step the rows say what the scan of every item and location
        // that ever moved finds, they have lost exactly what the closes have passed, and the cost.pending blockers of every
        // month are the scan's; at the end a replay rebuilds identical state.
        var seen = new SortedDictionary<string, int>(StringComparer.Ordinal)
        {
            ["a movement"] = 0,
            ["a movement after a costed one"] = 0,
            ["a notice"] = 0,
            ["a notice and a movement"] = 0,
            ["a period closed"] = 0,
            ["an item and location a close has taken out"] = 0,
            ["nothing left"] = 0,
        };

        CloseHistory.Steps.Sample(
            steps =>
            {
                var history = CloseHistory.Begin();
                foreach (var step in steps)
                {
                    seen["a period closed"] += history.Apply(step) is { Result.Committed: true } ? 1 : 0;
                    var streams = history.H.Kernel.Streams();
                    var scan = AssertTheRowsAreTheScan(Company, streams, history.H.Kernel.Log);
                    foreach (var month in CloseKit.Months)
                    {
                        Assert.Equal(Blockers(scan, CloseKit.EndOf(month)), BlockersAsync(history.H.Kernel, Company, month, CloseKit.EndOf(month)).GetAwaiter().GetResult());
                    }

                    seen["a movement"] += scan.Count(f => f.Next is not null);
                    seen["a movement after a costed one"] += scan.Count(f => f.Next is not null && f.Position > 0);
                    seen["a notice"] += scan.Count(f => f.Notices.Count > 0);
                    seen["a notice and a movement"] += scan.Count(f => f.Notices.Count > 0 && f.Next is not null);
                    seen["an item and location a close has taken out"] += scan.Length - Rows(Company, streams).Count(r => !r.Contains("/0", StringComparison.Ordinal));
                    seen["nothing left"] += scan.Count(f => f.Next is null && f.Notices.Count == 0);
                }

                ReplayAssert.RebuildsIdenticalState(history.H.Kernel);
            },
            iter: 60,
            threads: 1,
            print: steps => string.Join("\n", steps.Select(s => s.ToString())));

        foreach (var (what, times) in seen)
        {
            output.WriteLine($"{what}: {times}");
        }

        // Not vacuous. A stock item's notice waits only while the costing worker is stopped and production's is not, so a run
        // may miss them; they are only printed, and the scenarios above always have them.
        Assert.All(seen.Where(s => !s.Key.StartsWith("a notice", StringComparison.Ordinal)), s => Assert.True(s.Value > 0, $"No history reached: {s.Key}."));
    }
}
