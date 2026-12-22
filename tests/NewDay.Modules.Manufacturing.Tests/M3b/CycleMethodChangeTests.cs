using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.CycData;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// #979 (I-M6): <c>item.change-costing-method</c> is refused for a member of a production cycle, as <c>item.update</c> is (MF222). An item
/// that an earlier version let through keeps a stock value equal to its account.
/// </summary>
public sealed class CycleMethodChangeTests
{
    private static ChangeCostingMethod ToFifo(string item) => new(Id(), item, new DateOnly(2027, 1, 1), CostingMethod.Fifo);

    [Theory]
    [InlineData(Solvent)]
    [InlineData(Spent)]
    public void A_member_of_a_cycle_cannot_change_to_FIFO(string item)
    {
        var h = CycHarness();
        Cyc(h);
        var before = Footprint(h.Kernel);

        foreach (var result in new[] { h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(ToFifo(item))), h.Kernel.Execute(TestContexts.Default, CommandPlan.Of(ToFifo(item))) })
        {
            var error = Assert.Single(result.Errors);
            Assert.Equal(("item.cycle-method", "to", item, Solvent), (error.Code, error.Field, Arg(error, "item"), Arg(error, "cycle")));
        }

        Assert.Equal(before, Footprint(h.Kernel));
        Assert.Equal(CostingMethod.Average, h.Kernel.State<ItemState>(InventoryStreams.Item(Company, item))!.CostingMethod);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_item_that_was_changed_before_the_refusal_keeps_its_stock_value_equal_to_its_account(bool issued)
    {
        // The state is made by hiding SPENT's cycle from the change, as if the guard were not there. Then December is settled.
        var h = CycHarness();
        Cyc(h);
        var row = GraphRow(h.Kernel, Spent)!;
        h.Kernel.SeedRecord(ManufacturingStreams.GraphItem(Company, Spent), row with { Cycle = null });
        h.Run(ToFifo(Spent));
        h.Kernel.SeedRecord(ManufacturingStreams.GraphItem(Company, Spent), row);
        if (issued)
        {
            h.Run(StockOut(new DateOnly(2027, 1, 2), Plant, new StockIssueLine(Spent, 24m, Lot: "SP-2")));
        }

        h.Run(Settle(Solvent, Dec26));

        var layers = await All<CostLayerRow>(h.Kernel, InventoryReadNames.CostLayers, F(("itemNo", Spent), ("locationCode", Plant)));
        Assert.Equal(
            (issued ? 40m : 64m, Inv(h.Kernel, Spent)),
            (layers.Sum(l => l.QuantityLeft), layers.Sum(l => l.ValueLeft + (l.LaterCostsLeft ?? 0m))));
    }
}
