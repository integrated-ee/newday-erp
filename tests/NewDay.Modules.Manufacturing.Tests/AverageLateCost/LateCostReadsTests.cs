using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.AverageLateCost.AverageLateCostKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.AverageLateCost;

/// <summary>#943: a late cost on goods still in stock reads what left since the receipt, not every movement in between.</summary>
public sealed class LateCostReadsTests
{
    private const string Long = "LONG";

    private static ManufacturingHarness Received(CostingMethod method) => NewHarness(
        CreateV4(), LateCostRule(2, Nov(1)), Item(Long, "Long", "PCS", Goods, method), Po(V1, Nov(2), Plant, PoLine(Long, 1000m, 1.00m)), IssuePo("PO-4"), Receive("PO-4", Nov(2), RcLine(1, 1000m)));

    private static int NamesOfFreight(ManufacturingHarness h)
    {
        h.StopCosting();
        h.Run(ChargeInvoice(V4, "F-1", Nov(4), Receipt, 1, 10.00m));
        return PageKit.Names(h.Run(new AdjustCost(Id(), Long, Plant))).Count;
    }

    [Theory]
    [InlineData(CostingMethod.Average, 10)]
    [InlineData(CostingMethod.Average, 110)]
    [InlineData(CostingMethod.Fifo, 10)]
    [InlineData(CostingMethod.Fifo, 110)]
    public void Late_cost_on_goods_still_in_stock_reads_no_more_after_a_long_history(CostingMethod method, int movements)
    {
        var h = Received(method);
        for (var i = 0; i < movements; i++)
        {
            h.Run(StockIn(Nov(3), Plant, RLine(Long, 1m, 1.00m)));
        }

        Assert.InRange(NamesOfFreight(h), 1, 60);
    }

    [Fact]
    public async Task What_left_since_the_receipt_gets_its_share_whatever_came_in_between()
    {
        // Five issues of 10 with 25 receipts of 1 before each, and the third issue brought back: 40 are out, 0.01 a piece.
        var h = Received(CostingMethod.Average);
        var issues = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            for (var j = 0; j < 25; j++)
            {
                h.Run(StockIn(Nov(3), Plant, RLine(Long, 1m, 1.00m)));
            }

            issues.Add(No(h.Run(Issue(Nov(3), 10m, Plant, Long)), "ST"));
        }

        h.Run(Undo(issues[2], Nov(3)));
        var adjustment = Balance(h.Kernel, Adjustment);

        Assert.InRange(NamesOfFreight(h), 1, 100);
        h.StartCosting();
        Assert.Equal(0.40m, Balance(h.Kernel, Adjustment) - adjustment);
        await AssertSettledAsync(h, (Long, Plant));
    }

    [Fact]
    public async Task When_more_has_left_than_was_received_only_the_oldest_takings_get_a_share()
    {
        // 1,000 and then 500 more in stock; 900 and 300 leave. The receipt's goods are the 900 and the first 100 of the 300.
        var h = Received(CostingMethod.Average);
        h.Run(StockIn(Nov(3), Plant, RLine(Long, 500m, 1.00m)));
        h.Run(Issue(Nov(3), 900m, Plant, Long));
        h.Run(Issue(Nov(3), 300m, Plant, Long));
        var adjustment = Balance(h.Kernel, Adjustment);

        h.Run(ChargeInvoice(V4, "F-1", Nov(4), Receipt, 1, 10.00m));

        Assert.Equal((10.00m, 300.00m), (Balance(h.Kernel, Adjustment) - adjustment, StockBalance(h.Kernel, InventoryAccount, Long, Plant)));
        await AssertSettledAsync(h, (Long, Plant));
    }
}
