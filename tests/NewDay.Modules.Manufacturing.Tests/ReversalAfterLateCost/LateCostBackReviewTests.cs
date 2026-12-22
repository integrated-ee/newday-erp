using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReversalAfterLateCost.LateCostBackKit;

namespace NewDay.Modules.Manufacturing.Tests.ReversalAfterLateCost;

/// <summary>
/// Found in the review of #911 (docs/specs/costing.md, erratum of 22 Dec 2026, COST92 and COST94): goods taken while the item was
/// average come back after its costing method changed, and what the reads say about late costs. Only average to FIFO and
/// its reversal are allowed.
/// </summary>
public sealed class LateCostBackReviewTests
{
    private static readonly ChangeCostingMethod ToFifo = new(Id(), W, Nov(11), CostingMethod.Fifo);

    private static Command[] Changes(string change) => change == "to FIFO"
        ? [ToFifo with { CommandId = Id() }]
        : [ToFifo with { CommandId = Id() }, new ReverseCostingMethodChange(Id(), W, Nov(11))];

    public static TheoryData<string, string, string> ChangeCases
    {
        get
        {
            var cases = new TheoryData<string, string, string>();
            foreach (var path in new[] { "issue", "count", "transfer", "consumption", "purchase return", "shipment", "customer return" })
            {
                foreach (var change in new[] { "to FIFO", "to FIFO and back" })
                {
                    foreach (var freight in new[] { "none", "before the take", "before the change", "after the change", "after the reversal" })
                    {
                        cases.Add(path, change, freight);
                    }
                }
            }

            return cases;
        }
    }

    [Theory]
    [MemberData(nameof(ChangeCases))]
    public void COST92_goods_taken_before_a_method_change_come_back_once(string path, string change, string freight)
    {
        // [SCENARIO] COST92: 4 WIDGET taken on average, the method changed, the goods brought back. As if they had never left (the
        // customer's return: as if 3 had been shipped), with the same change.
        Command[] At(string when, DateOnly date) => freight == when ? [Freight(W, "F-1", date)] : [];
        var taken = Of(W, path);
        Command[] Books(Command[] take, Command[] back) =>
        [
            .. At("before the take", Nov(4)), .. take, .. At("before the change", Nov(10)), .. Changes(change), .. At("after the change", Nov(11)),
            .. back, .. At("after the reversal", Nov(14)),
        ];
        Command[] kept = path == "customer return"
            ? [
                new CreateSalesOrder(Id(), C1, Nov(5), Plant, [new SalesOrderLineInput(W, 3m, 100.00m)]), new ReleaseSalesOrder(Id(), "SO-1"),
                new PostSalesShipment(Id(), "SO-1", Nov(5), [new SalesShipmentLineInput(1, 3m)]),
            ]
            : [];

        var h = Company(BoughtGoods(), Books(taken.Take, [taken.Back]));

        if (freight == "none")
        {
            Assert.Equal(path == "customer return" ? 14.00m : 20.00m, StockBalance(h.Kernel, InventoryAccount, W, Plant));
        }

        Assert.Equal(Balances(JournalOf(Company(BoughtGoods(), Books(kept, [])))), Balances(JournalOf(h)));
        AssertSettled(h);
    }

    [Theory]
    [InlineData("to FIFO")]
    [InlineData("to FIFO and back")]
    public void COST92_a_return_reversed_after_a_method_change_lets_the_shipment_come_back_whole(string change)
    {
        // [SCENARIO] COST92: 4 shipped, 1 returned, freight 5.00 (2.00 for the four), the method changed, the return and then the
        // shipment reversed: nothing is out.
        var h = Company(
            BoughtGoods(),
            [
                .. Of(W, "shipment").Take, new PostSalesReturnReceipt(Id(), C1, Nov(8), [new SalesReturnReceiptLineInput("SH-1", 1, 1m)]), Freight(W, "F-1", Nov(10)),
                .. Changes(change), new ReverseSalesReturnReceipt(Id(), "SRT-1", Nov(12)), new ReverseSalesShipment(Id(), "SH-1", Nov(13)),
            ]);

        Assert.Equal((25.00m, 0m), (StockBalance(h.Kernel, InventoryAccount, W, Plant), Balance(h.Kernel, Cogs, Customer(C1))));
        AssertSettled(h);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task COST94_the_effect_of_a_method_change_at_a_past_date_counts_a_returned_goods_share_once(bool returnReversed)
    {
        // [SCENARIO] COST94: 4 shipped, 1 returned on 8 Nov, freight 5.00 on 10 Nov: 7 at 2.50. With the return reversed on 12 Nov: 6.
        // A later movement makes both dates past ones, whose amounts are summed from the lines.
        var h = Company(
            BoughtGoods(),
            [
                .. Of(W, "shipment").Take, new PostSalesReturnReceipt(Id(), C1, Nov(8), [new SalesReturnReceiptLineInput("SH-1", 1, 1m)]), Freight(W, "F-1", Nov(10)),
                .. returnReversed ? new Command[] { new ReverseSalesReturnReceipt(Id(), "SRT-1", Nov(12)) } : [], StockOut(Nov(14), Plant, ILine(W, 1m)),
            ]);

        Assert.Equal((7m, 17.50m), await CarryingAsync(h, "2026-11-10"));
        Assert.Equal(returnReversed ? (6m, 15.00m) : (7m, 17.50m), await CarryingAsync(h, "2026-11-12"));
        Assert.Equal(returnReversed ? (5m, 12.50m) : (6m, 15.00m), await CarryingAsync(h, "2026-11-14"));
    }

    [Fact]
    public async Task COST94_cost_layers_shows_the_later_costs_a_layer_still_holds()
    {
        // [SCENARIO] COST94: COST84's layer that came back: 0.80 and 0.20 of later costs. An average pool is one amount.
        var taken = KitsTaken("issue", Nov(29), Dec(5));
        var h = Company(Kits(), [.. taken.Take, LateScrew(Nov(30)), taken.Back]);

        var rows = await All<CostLayerRow>(h.Kernel, InventoryReadNames.CostLayers, F(("itemNo", K), ("locationCode", Plant)));

        Assert.Equal([(2m, 0.80m, 0.20m), (2m, 0.80m, 0.20m)], rows.Select(r => (r.QuantityLeft, r.ValueLeft, r.LaterCostsLeft!.Value)));
        var pool = Assert.Single(await All<CostLayerRow>(h.Kernel, InventoryReadNames.CostLayers, F(("itemNo", Sw), ("locationCode", Plant))));
        Assert.Null(pool.LaterCostsLeft);
    }

    private static async Task<(decimal Quantity, decimal Carrying)> CarryingAsync(ManufacturingHarness h, string date)
    {
        var row = Assert.Single(await All<CostingMethodChangeEffectRow>(h.Kernel, InventoryM2ReadNames.CostingMethodChangeEffect, F(("itemNo", W), ("date", date))), r => r.LocationCode == Plant);
        return (row.Quantity, row.Carrying);
    }
}
