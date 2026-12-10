using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>Per-unit attribution of actual cost (section 8): MF73–MF81.</summary>
public sealed class AttributionTests
{
    private sealed record KRun(ManufacturingHarness H, GKDocs Docs, long Mp5Version, long Mp6Version);

    /// <summary>G-K step by step, keeping the stock versions of the two outputs (the layers' keys).</summary>
    private static KRun RunGK(bool stopped, params Command[] more)
    {
        var h = NewHarness(more);
        if (stopped)
        {
            h.Stop();
        }

        var order = OrderNo(h.Run(CreateOrder(K, 10m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        var consumption = PostingNo(h.Run(Consume(order, Nov(2), Comp(1, 100m), Comp(2, 5m, lot: "L-R1"))));
        var mp5 = PostingNo(h.Run(Output(order, Nov(3), 4m)));
        var v5 = StockVersion(h.Kernel, K, Plant);
        var mp6 = PostingNo(h.Run(Output(order, Nov(4), 6m)));
        var v6 = StockVersion(h.Kernel, K, Plant);
        return new KRun(h, new GKDocs(order, consumption, mp5, mp6), v5, v6);
    }

    [Fact]
    public void MF73_outputs_post_provisionally_from_posted_values_the_last_planned_unit_takes_the_rest()
    {
        // [SCENARIO] MF73
        var run = RunGK(stopped: true);
        var kernel = run.H.Kernel;

        AssertNet(kernel, run.Docs.Output4, L(FinishedGoods, 21.00m, K, Plant), L(Wip, -21.00m));
        AssertNet(kernel, run.Docs.Output6!, L(FinishedGoods, 31.50m, K, Plant), L(Wip, -31.50m));
        Assert.Equal(0m, WipOf(kernel, run.Docs.Order));
        Assert.Equal((10m, 52.50m), Position(kernel, K, Plant));
        Assert.Empty(CaEntries(kernel));
    }

    [Fact]
    public void MF74_the_workers_cost_the_resin_attribute_the_actual_and_revalue_the_output_layers()
    {
        // [SCENARIO] MF74
        var run = RunGK(stopped: true);
        var h = run.H;
        var after = LastSequence(h.Kernel);

        h.Start();

        Assert.Equal(
            Sorted([L(InventoryAccount, 2.50m, R, Plant), L(FinishedGoods, -2.50m, K, Plant)]),
            CaNetSince(h.Kernel, after, InventoryAccount, FinishedGoods));
        Assert.Equal(0m, CaNetSince(h.Kernel, after, Wip).Sum(l => l.Amount));
        var cost = CostOf(h.Kernel, run.Docs.Order)!;
        Assert.Equal(50.00m, cost.Charged);
        Assert.Equal(new[] { 20.00m, 30.00m }, cost.Outputs.Select(o => o.Attributed.Total).ToArray());
        Assert.Equal(new[] { 20.00m, 30.00m }, cost.Outputs.Select(o => o.Attributed.Material).ToArray());

        var mp5 = Layer(h.Kernel, K, Plant, run.Mp5Version)!;
        Assert.Equal((4m, 21.00m, -1.00m), (mp5.QuantityIn, mp5.BaseIn, mp5.Revaluation));
        var mp6 = Layer(h.Kernel, K, Plant, run.Mp6Version)!;
        Assert.Equal((6m, 31.50m, -1.50m), (mp6.QuantityIn, mp6.BaseIn, mp6.Revaluation));
        Assert.Equal(50.00m, StockBalance(h.Kernel, FinishedGoods, K, Plant));
        Assert.Equal(0m, WipOf(h.Kernel, run.Docs.Order));
        var inbox = h.Kernel.State<CostInboxState>(InventoryM2Streams.CostInbox(Company, InventoryM2Streams.StockTarget(K, Plant)))!;
        Assert.True(inbox.Counter >= 1);
        Assert.Equal(inbox.Counter, inbox.Applied);
        Assert.Null(inbox.PendingMinDate);
    }

    [Fact]
    public void MF75_an_issue_takes_base_plus_its_share_of_R()
    {
        // [SCENARIO] MF75
        var run = RunGK(stopped: false);
        var h = run.H;
        var after = LastSequence(h.Kernel);

        var issue = h.Run(StockOut(Nov(5), Plant, ILine(K, 3m)));

        // Provisional from the stock stream's posted value: round(52.50 × 3 / 10) = 15.75.
        Assert.Equal(Sorted([L(FinishedGoods, -15.75m, K, Plant), L(Adjustment, 15.75m)]), NetOf(issue));
        // Actual: base take round(21.00 × 3 / 4) = 15.75 plus R share round(−1.00 × 3 / 4) = −0.75.
        Assert.Equal(Sorted([L(FinishedGoods, 0.75m, K, Plant), L(Adjustment, -0.75m)]), CaNetSince(h.Kernel, after, FinishedGoods, Adjustment));
        var layer = Layer(h.Kernel, K, Plant, run.Mp5Version)!;
        Assert.Equal((1m, 5.25m, -0.25m), (layer.QuantityLeft, layer.BaseLeft, layer.RevaluationLeft));
        Assert.Equal(7m, Position(h.Kernel, K, Plant).Quantity);
        Assert.Equal(35.00m, StockBalance(h.Kernel, FinishedGoods, K, Plant));
    }

    [Fact]
    public void MF76_the_take_gets_the_same_cents_whether_the_revaluation_came_before_or_after_it()
    {
        // [SCENARIO] MF76
        var early = RunGK(stopped: false);
        early.H.Run(StockOut(Nov(5), Plant, ILine(K, 3m)));

        var late = RunGK(stopped: true);
        late.H.Run(StockOut(Nov(5), Plant, ILine(K, 3m)));
        late.H.Start();

        Assert.Equal(early.H.Values(), late.H.Values());
        var layer = Layer(late.H.Kernel, K, Plant, late.Mp5Version)!;
        Assert.Equal((1m, 5.25m, -0.25m), (layer.QuantityLeft, layer.BaseLeft, layer.RevaluationLeft));
        Assert.Equal(35.00m, StockBalance(late.H.Kernel, FinishedGoods, K, Plant));
    }

    [Fact]
    public void MF77_a_shipment_before_the_workers_gets_the_units_actual_cost_through_the_forwarded_share()
    {
        // [SCENARIO] MF77
        var run = RunGK(stopped: true);
        var h = run.H;
        SellUntracked(h, K, 4m, Nov(4));
        var after = LastSequence(h.Kernel);

        h.Start();

        Assert.Equal(20.00m, Cogs1(h.Kernel));
        var cogsShare = CaNetSince(h.Kernel, after, Cogs);
        Assert.Equal(Sorted([L(Cogs, -1.00m, party: Customer(C1))]), cogsShare);
        Assert.Equal(30.00m, StockBalance(h.Kernel, FinishedGoods, K, Plant));
        var mp5 = Layer(h.Kernel, K, Plant, run.Mp5Version)!;
        Assert.Equal((0m, 0m, -1.00m, 0m), (mp5.QuantityLeft, mp5.BaseLeft, mp5.Revaluation, mp5.RevaluationLeft));
    }

    [Fact]
    public void MF78_a_unit_of_an_untracked_output_is_refused()
    {
        // [SCENARIO] MF78
        var run = RunGK(stopped: false);

        var error = Error(run.H.Refuse(Consume(run.Docs.Order, Nov(5), Comp(1, 1m, forUnit: new ProductionUnit(K, Lot: "X")))), "production.unit-invalid");

        Assert.Equal("lines[0].forUnit", error.Field);
    }

    private sealed record MRun(ManufacturingHarness H, string Order);

    /// <summary>MF79's order: MO-3 M 2, STEEL 4 shared, CTRL C-1 for SN-1 and C-2 for SN-2, FIT 10 h shared.</summary>
    private static MRun Mf79(ProductionSharing sharing = ProductionSharing.Planned, bool outputs = true, decimal? progressBeforeFirst = null)
    {
        var h = NewHarness(MTolerances());
        var order = OrderNo(h.Run(CreateOrder(M, 2m, Nov(2), sharing)));
        h.Run(Release(order, Nov(2)));
        h.Run(Consume(order, Nov(3), Comp(1, 4m), Comp(2, 1m, serial: "C-1", forUnit: Unit(M, "SN-1")), Comp(2, 1m, serial: "C-2", forUnit: Unit(M, "SN-2"))));
        h.Run(Time(order, Nov(4), Op(10, 10m)));
        if (progressBeforeFirst is { } p)
        {
            h.Run(Progress(order, Nov(4), p));
        }

        if (outputs)
        {
            h.Run(OutputSerial(order, Nov(5), "SN-1"));
            h.Run(OutputSerial(order, Nov(6), "SN-2"));
        }

        return new MRun(h, order);
    }

    [Fact]
    public void MF79_each_unit_gets_its_direct_cost_plus_its_share_of_the_shared_pool()
    {
        // [SCENARIO] MF79
        var run = Mf79();
        var kernel = run.H.Kernel;

        var sn1 = OutputLine(kernel, run.Order, "SN-1");
        var sn2 = OutputLine(kernel, run.Order, "SN-2");
        Assert.Equal((200.00m, 350.00m, 550.00m), (sn1.Direct.Total, sn1.Shared.Total, sn1.Attributed.Total));
        Assert.Equal((250.00m, 350.00m, 600.00m), (sn2.Direct.Total, sn2.Shared.Total, sn2.Attributed.Total));
        // Shared by element: STEEL round(10,000.10 × 4 / 100) = 400.00 and FIT 300.00, split half each; CTRL is material too.
        Assert.Equal((400.00m, 450.00m), (sn1.Attributed.Material, sn2.Attributed.Material));
        Assert.Equal((150.00m, 150.00m), (sn1.Attributed.Labour, sn2.Attributed.Labour));
        Assert.Equal(1150.00m, CostOf(kernel, run.Order)!.Charged);
        Assert.Equal(1150.00m, StockBalance(kernel, FinishedGoods, M, Plant));
        Assert.Equal(0m, WipOf(kernel, run.Order));
    }

    [Fact]
    public void MF80_equivalent_units_share_by_progress_until_the_order_is_complete()
    {
        // [SCENARIO] MF80
        var run = Mf79(ProductionSharing.EquivalentUnits, outputs: false, progressBeforeFirst: 0.5m);
        var h = run.H;

        h.Run(OutputSerial(run.Order, Nov(5), "SN-1"));

        var sn1 = OutputLine(h.Kernel, run.Order, "SN-1");
        Assert.Equal((466.67m, 666.67m), (sn1.Shared.Total, sn1.Attributed.Total));
        // WIP keeps 700.00 − 466.67 = 233.33 of the shared pool and SN-2's own 250.00.
        Assert.Equal(483.33m, WipOf(h.Kernel, run.Order));
        Assert.Equal(666.67m, StockBalance(h.Kernel, FinishedGoods, M, Plant));

        var after = LastSequence(h.Kernel);
        h.Run(OutputSerial(run.Order, Nov(6), "SN-2"));

        Assert.Equal(550.00m, OutputLine(h.Kernel, run.Order, "SN-1").Attributed.Total);
        Assert.Equal(600.00m, OutputLine(h.Kernel, run.Order, "SN-2").Attributed.Total);
        // SN-2's provisional output was capped at the posted WIP (483.33), so the CA takes 116.67 back from SN-1 and gives
        // it to SN-2 on the same stock, M/PLANT: the two lines net to 0, so assert them one by one (erratum E7).
        var fg = CaEntries(h.Kernel).Where(e => e.Sequence > after)
            .SelectMany(e => e.Entry.Lines.Where(l => l.Ledger is null && l.Account == FinishedGoods && l.Stock == new StockRef(M, Plant))
                .Select(l => (e.Entry.PostingDate, l.Amount.Amount)))
            .Where(x => x.Amount != 0m)
            .OrderBy(x => x.Amount)
            .ToArray();
        Assert.Equal(new[] { (Nov(6), -116.67m), (Nov(6), 116.67m) }, fg);
        Assert.Equal(1150.00m, StockBalance(h.Kernel, FinishedGoods, M, Plant));
        Assert.Equal(0m, WipOf(h.Kernel, run.Order));
    }

    [Fact]
    public void MF81_at_close_the_pool_of_a_unit_never_output_moves_to_the_shared_pool()
    {
        // [SCENARIO] MF81
        var run = Mf79();
        var h = run.H;
        h.Run(Consume(run.Order, Nov(7), Comp(2, 1m, serial: "C-3", forUnit: Unit(M, "SN-3"))));
        Assert.Equal(200.00m, WipOf(h.Kernel, run.Order));

        h.Run(CloseOrder(run.Order, Nov(8)));

        var cost = CostOf(h.Kernel, run.Order)!;
        Assert.Equal(900.00m, cost.SharedPool.Total);
        Assert.Equal(650.00m, OutputLine(h.Kernel, run.Order, "SN-1").Attributed.Total);
        Assert.Equal(700.00m, OutputLine(h.Kernel, run.Order, "SN-2").Attributed.Total);
        Assert.Equal(0m, cost.AbnormalLoss);
        Assert.Equal(0m, WipOf(h.Kernel, run.Order));
        Assert.Equal(1350.00m, StockBalance(h.Kernel, FinishedGoods, M, Plant));
    }
}
