using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.CycData;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// #979 (I-M6): <c>item.change-costing-method</c> is refused for a member of a production cycle, as <c>item.update</c> is (MF222). Where an
/// earlier version let the change through, its reversal puts the books right.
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

    [Fact]
    public void A_change_simulated_before_the_item_was_in_a_cycle_is_refused_when_it_is_executed_after()
    {
        // What a change that is scheduled or approved later comes down to: the same plan, executed when the books have moved on.
        var h = CycHarness(new CycGivens(WithSolventBom: false));
        var plan = CommandPlan.Of(ToFifo(Spent));
        Assert.True(h.Kernel.Simulate(TestContexts.Default, plan).Succeeded);

        foreach (var command in SolventBom(new CycGivens()))
        {
            h.Run(command);
        }

        var result = h.Kernel.Execute(TestContexts.Default, plan);
        Assert.False(result.Committed);
        Assert.Equal("item.cycle-method", Assert.Single(result.Errors).Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Books_where_a_member_was_changed_before_the_refusal_are_right_again_when_the_change_is_reversed(bool settledFirst)
    {
        // The state is made by hiding SPENT's cycle from the change, as if the refusal were not there.
        var never = CycHarness();
        Cyc(never);
        never.Run(Settle(Solvent, Dec26));

        var h = CycHarness();
        Cyc(h);
        var row = GraphRow(h.Kernel, Spent)!;
        h.Kernel.SeedRecord(ManufacturingStreams.GraphItem(Company, Spent), row with { Cycle = null });
        h.Run(ToFifo(Spent));
        h.Kernel.SeedRecord(ManufacturingStreams.GraphItem(Company, Spent), row);

        var reversal = new ReverseCostingMethodChange(Id(), Spent, new DateOnly(2027, 1, 2));
        foreach (var command in settledFirst ? (Command[])[Settle(Solvent, Dec26), reversal] : [reversal, Settle(Solvent, Dec26)])
        {
            h.Run(command);
        }

        var pool = Assert.Single(await All<CostLayerRow>(h.Kernel, InventoryReadNames.CostLayers, F(("itemNo", Spent), ("locationCode", Plant))));
        Assert.Equal((64m, Inv(h.Kernel, Spent)), (pool.QuantityLeft, pool.ValueLeft + (pool.LaterCostsLeft ?? 0m)));
        Assert.Equal((Inv(never.Kernel, Spent), Inv(never.Kernel, Solvent)), (Inv(h.Kernel, Spent), Inv(h.Kernel, Solvent)));
    }
}
