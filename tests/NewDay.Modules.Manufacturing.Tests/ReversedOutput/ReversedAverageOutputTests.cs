using NewDay.Kernel;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.CycData;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReversedOutput.ReversedOutputKit;

namespace NewDay.Modules.Manufacturing.Tests.ReversedOutput;

/// <summary>
/// #910, MF360 and MF361 (rule 10): reversed average outputs, whose units come back at the pool's value, and a co-product of
/// a cycle order, whose pool the cycle settlement and the production costing worker must agree on.
/// </summary>
public sealed class ReversedAverageOutputTests
{
    private const string Dust = "DUST";
    private const string Thinner = "THINNER";

    [Fact]
    public void MF360_an_average_returned_output_posts_its_difference_at_the_close_and_not_to_the_new_outputs()
    {
        // [SCENARIO] MF360, E63's history closed: SPENT 80 was posted at 160.00 and came back at 123.33. The order's 350.00 are
        // then shared by the new outputs as if nothing had been reversed: SPENT 160.00, COATING 190.00.
        var h = CycHarness(new CycGivens(WithSolventBom: false, SpentTracked: false));
        Cyc(h, new CycRun(ThroughStep: 1));
        var order = OrderNo(h.Run(CoOrder(Coating, 10m, Dec(1))));
        h.Run(Release(order, Dec(1)));
        h.Run(Consume(order, Dec(2), Comp(1, 100m, lot: "S-1")));
        h.Run(Time(order, Dec(2), Op(10, 5m)));
        var output = PostingNo(h.Run(OutputLines(order, Dec(3), OutLine(1, 10m), OutLine(2, 80m))));
        h.Run(StockIn(Dec(4), Plant, RLine(Spent, 40m, 1.00m)));
        h.Run(StockOut(Dec(5), Plant, ILine(Spent, 100m)));
        h.Run(StockIn(Dec(6), Plant, RLine(Spent, 60m, 1.50m)));
        h.Run(ReversePosting(output, Dec(7)));
        Assert.Equal(313.33m, WipOf(h.Kernel, order));

        h.Run(OutputLines(order, Dec(8), OutLine(1, 10m), OutLine(2, 80m)));

        Assert.Equal((160.00m, 190.00m, -36.67m), (Inv(h.Kernel, Spent), Inv(h.Kernel, Coating), WipOf(h.Kernel, order)));

        h.Run(CloseOrder(order, Dec(10)));

        Assert.Equal((160.00m, 190.00m, 0.00m), (Inv(h.Kernel, Spent), Inv(h.Kernel, Coating), WipOf(h.Kernel, order)));
        Assert.Equal(-36.67m, ByOrder(h.Kernel, CostDifference, order));
        EveryEntryBalances(h.Kernel);
        AssertASecondRunPostsNothing(h);
    }

    [Fact]
    public async Task MF360_an_average_by_product_posts_its_difference_at_the_close()
    {
        // [SCENARIO] MF360: 10 kits for 10.00 give 1 DUST each at a fixed 0.50. 4 kits (3.20) and 4 DUST (2.00) out; the DUST is
        // issued and 4 are bought at 1.00; the output is reversed: DUST comes back at 4.00.
        var h = Harness(
            Item(Dust, "Dust", "PCS", Goods, CostingMethod.Average),
            CoBom(K, "V3", Nov(2), [Line(ScrewF, 10m).WithAbnormalTolerance(10000m)], [new BomOutput(K, 1m), new BomOutput(Dust, 1m, BomOutputRole.ByProduct, FixedValue: 0.50m)], new BomAllocation(AllocationMethod.Physical)),
            Certify(K, "V3"));
        var order = OrderNo(h.Run(CoOrder(K, 10m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        h.Run(Consume(order, Nov(2), Comp(1, 100m)));
        var output = PostingNo(h.Run(OutputLines(order, Nov(3), OutLine(1, 4m), OutLine(2, 4m))));
        Assert.Equal((3.20m, 2.00m), (StockBalance(h.Kernel, FinishedGoods, K, Plant), Inv(h.Kernel, Dust)));
        h.Run(StockOut(Nov(4), Plant, ILine(Dust, 4m)));
        h.Run(StockIn(Nov(5), Plant, RLine(Dust, 4m, 1.00m)));

        h.Run(ReversePosting(output, Nov(6)));

        Assert.Equal((0.00m, 0.00m, 12.00m), (StockBalance(h.Kernel, FinishedGoods, K, Plant), Inv(h.Kernel, Dust), WipOf(h.Kernel, order)));

        h.Run(OutputLines(order, Nov(7), OutLine(1, 10m), OutLine(2, 10m)));
        h.Run(CloseOrder(order, Nov(10)));

        Assert.Equal((5.00m, 5.00m, 0.00m), (StockBalance(h.Kernel, FinishedGoods, K, Plant), Inv(h.Kernel, Dust), WipOf(h.Kernel, order)));
        Assert.Equal(2.00m, ByOrder(h.Kernel, CostDifference, order));
        EveryEntryBalances(h.Kernel);
        Assert.All(await All<WipReconciliationRow>(h.Kernel, ProductionReadNames.WipReconciliation), r => Assert.Equal(0m, r.Difference));
        AssertASecondRunPostsNothing(h);
    }

    [Fact]
    public async Task MF361_the_cycle_settlement_and_the_worker_share_the_same_pool_when_a_co_product_was_reversed()
    {
        // [SCENARIO] MF361: G-CYC's recovery order MO-51 makes SOLVENT 40 (a cycle output) and THINNER 40 (FIFO, no member), half
        // of the cost each. Its first THINNER 40 is issued, 40 are bought for 200.00, and the output is reversed from those. The
        // difference is in neither half: SOLVENT and THINNER cost the same, and the close posts it.
        var h = CycHarness(
            new CycGivens(WithSolventBom: false),
            Item(Thinner, "Thinner", "L", Goods, CostingMethod.Fifo),
            CoBom(Solvent, V1Code, Oct(1), [Line(Spent, 80m)], [new BomOutput(Solvent, 40m).WithProvisionalUnitCost(2.00m), new BomOutput(Thinner, 40m)], new BomAllocation(AllocationMethod.Physical)),
            Certify(Solvent, V1Code),
            Routing(Solvent, V1Code, Oct(1), 1m, new RoutingOperation(10, Rec, "Recovery", RunHours: 1m)),
            CertifyRouting(Solvent, V1Code));
        Cyc(h, new CycRun(ThroughStep: 2));
        var order = OrderNo(h.Run(CoOrder(Solvent, 1m, Dec(3))));
        h.Run(Release(order, Dec(3)));
        h.Run(Consume(order, Dec(4), Comp(1, 80m, lot: "SP-1")));
        h.Run(Time(order, Dec(4), Op(10, 1m)));
        var posted = h.Run(OutputLines(order, Dec(5), OutLine(2, 40m)));
        var x = -NetOf(posted, Wip).Sum(l => l.Amount);
        h.Run(StockOut(Dec(6), Plant, ILine(Thinner, 40m)));
        h.Run(StockIn(Dec(7), Plant, RLine(Thinner, 40m, 5.00m)));
        h.Run(ReversePosting(PostingNo(posted), Dec(8)));
        h.Run(OutputLines(order, Dec(9), OutLine(1, 40m, "S-2"), OutLine(2, 40m)));
        h.Run(CloseOrder(order, Dec(10)));

        h.Today = Jan(1);
        h.Quiesce();

        var k = h.Kernel;
        Assert.Null(CycleOf(k, Solvent, Dec26)!.Cursor);
        Assert.Equal(0.00m, WipOf(k, order));
        Assert.Equal(200.00m - x, ByOrder(k, CostDifference, order));
        var (solvent, thinner) = (OutputValue(k, order, Solvent), Inv(k, Thinner));
        Assert.True(Math.Abs(solvent - thinner) <= 0.01m && solvent > 0m, $"SOLVENT {solvent}, THINNER {thinner}.");
        Assert.Equal(ConsumedValue(k, order, Spent) + 30.00m, solvent + thinner);
        EveryEntryBalances(k);
        EveryInboxIsCaughtUp(k);
        Assert.All(await All<WipReconciliationRow>(k, ProductionReadNames.WipReconciliation), r => Assert.Equal(0m, r.Difference));
    }
}
