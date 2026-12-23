using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.AverageLateCost.AverageLateCostKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.AverageLateCost;

/// <summary>#923, written with the implementation: what may happen while a pass over more than 500 lines is not done.</summary>
public sealed class LateCostPassTests
{
    [Fact]
    public async Task Movements_and_notices_given_by_hand_while_a_pass_is_not_done_change_no_amount()
    {
        // 1,200 WIDGET at 8.00 to SHOP, 600 issued on two documents, freight 12.00 (0.01 a piece). After the first 500 lines the pass
        // waits. Then by hand: an issue of 300 that was posted meanwhile, and a second freight of 24.00; then the rest.
        var h = NewHarness(
            CreateV4(), LateCostRule(2, Nov(1)), Po(V1, Nov(2), Plant, PoLine(W, 1200m, 8.00m)), IssuePo("PO-4"), Receive("PO-4", Nov(2), RcLine(1, 1200m)),
            Move(Plant, Shop, Nov(28), 1200m));
        var adjustment = Balance(h.Kernel, Adjustment);
        foreach (var lines in new[] { 300, 300 })
        {
            h.Run(StockOut(Dec(5), Shop, [.. Enumerable.Repeat(ILine(W, 1m), lines)]));
        }

        h.StopCosting();
        h.Run(Freight(Nov(30), amount: 12.00m));
        h.Run(new AdjustCost(Id(), W, Plant));
        h.Run(new AdjustCost(Id(), W, Shop));
        Assert.NotEmpty(h.Kernel.State<CostState>(InventoryStreams.Cost(Company, W, Shop))!.Forwarding);

        h.Run(Issue(Dec(6), 300m));
        h.Run(new AdjustCost(Id(), W, Shop, 4, 4));
        h.Run(Freight(Nov(30), "F-2", 24.00m));
        h.Run(new AdjustCost(Id(), W, Plant));
        h.Run(new AdjustCost(Id(), W, Shop, Sources: new CostNoticeRun(2, 2)));
        h.StartCosting();

        // 900 of the 1,200 are gone, at 8.03.
        Assert.Equal((300m, 2409.00m), await PoolAsync(h.Kernel, W, Shop));
        Assert.Equal(900m * 8.03m, Balance(h.Kernel, Adjustment) - adjustment);
        await AssertSettledAsync(h, (W, Shop), (W, Plant));
    }
}
