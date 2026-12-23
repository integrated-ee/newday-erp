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

    [Fact]
    public void A_change_approved_after_the_item_came_into_a_cycle_is_refused()
    {
        var h = CycHarness(new CycGivens(WithSolventBom: false));
        var ann = TestContexts.Default with { Actor = new Actor("ann", ActorKind.Person), OnBehalfOf = null, SignedInAt = ClockNow };
        var policy = h.Kernel.Execute(ann, CommandPlan.Of(new UpdatePolicy(Id(), [new PolicyRule("methods", ActorKind.Agent, "item.change-costing-method", AutonomyLevel.ApprovalRequired)])));
        Assert.True(policy.Committed, Json(policy.Errors));
        var proposed = h.Kernel.Execute(ann with { Actor = new Actor("agent-1", ActorKind.Agent), OnBehalfOf = ann.Actor }, CommandPlan.Of(ToFifo(Spent)));
        Assert.Equal((false, AutonomyLevel.ApprovalRequired), (proposed.Committed, proposed.Policy?.Level));

        foreach (var command in SolventBom(new CycGivens()))
        {
            h.Run(command);
        }

        var approved = h.Kernel.Execute(ann with { Actor = new Actor("ben", ActorKind.Person) }, CommandPlan.Of(new ApproveApproval(Id(), proposed.Policy!.ApprovalId!.Value)));

        Assert.False(approved.Committed);
        Assert.Contains(approved.Errors, e => e.Code == "item.cycle-method");
        Assert.Equal(CostingMethod.Average, h.Kernel.State<ItemState>(InventoryStreams.Item(Company, Spent))!.CostingMethod);
    }

    [Theory]
    [InlineData(true, "item.cycle-method")]
    [InlineData(false, "bom.cycle-method")]
    public void One_plan_cannot_close_the_loop_and_change_a_member(bool certifyFirst, string code)
    {
        var h = CycHarness(new CycGivens(WithSolventBom: false));
        h.Run(SolventBom(new CycGivens())[0]);
        var before = Footprint(h.Kernel);
        var certify = Certify(Solvent, V1Code);

        var result = h.Kernel.Execute(TestContexts.Default, certifyFirst ? CommandPlan.Of(certify, ToFifo(Spent)) : CommandPlan.Of(ToFifo(Spent), certify));

        Assert.False(result.Committed);
        Assert.Equal(code, Assert.Single(result.Errors).Code);
        Assert.Equal(before, Footprint(h.Kernel));
    }

    [Fact]
    public void An_average_item_in_a_BOM_but_in_no_cycle_can_change()
    {
        var h = CycHarness(new CycGivens(WithSolventBom: false));
        h.RunSimulated(ToFifo(Solvent));
        Assert.Equal(CostingMethod.Fifo, h.Kernel.State<ItemState>(InventoryStreams.Item(Company, Solvent))!.CostingMethod);
    }

    [Fact]
    public void A_member_whose_BOM_version_was_closed_is_still_refused()
    {
        // Edges are never taken away (review ruling R2), so the cycle stays.
        var h = CycHarness();
        h.Run(new CloseBomVersion(Id(), Solvent, V1Code));
        Error(h.Refuse(ToFifo(Spent)), "item.cycle-method", "to");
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

    [Theory]
    [InlineData(false, 19.20)]
    [InlineData(true, 0)]
    public async Task The_read_finds_a_member_that_was_changed_before_the_refusal(bool issued, double difference)
    {
        // #983. With 24 of the 64 l issued since the change the two values agree, because the issue got all of the 19.20.
        var h = CycHarness();
        Cyc(h);
        Assert.Empty(await All<CycleChangedMemberRow>(h.Kernel, InventoryM3bReadNames.CycleChangedMembers));
        var row = GraphRow(h.Kernel, Spent)!;
        h.Kernel.SeedRecord(ManufacturingStreams.GraphItem(Company, Spent), row with { Cycle = null });
        h.Run(ToFifo(Spent));
        h.Kernel.SeedRecord(ManufacturingStreams.GraphItem(Company, Spent), row);
        if (issued)
        {
            h.Run(StockOut(new DateOnly(2027, 1, 2), Plant, ILine(Spent, 24m, "SP-2")));
        }

        h.Run(Settle(Solvent, Dec26));

        var found = Assert.Single(await All<CycleChangedMemberRow>(h.Kernel, InventoryM3bReadNames.CycleChangedMembers));
        Assert.Equal((Spent, Plant, Solvent, new DateOnly(2027, 1, 1)), (found.ItemNo, found.LocationCode, found.CycleKey, found.ChangedOn));
        Assert.Equal((Inv(h.Kernel, Spent), (decimal?)(decimal)difference), (found.AccountValue, found.Difference));
        Assert.Equal(found.AccountValue - found.LayerValue, found.Difference);
    }

    /// <summary>G-CYC with SPENT changed to FIFO on 1 January, as an earlier version let through.</summary>
    private static ManufacturingHarness Changed(params Command[] before)
    {
        var h = CycHarness();
        foreach (var command in before)
        {
            h.Run(command);
        }

        Cyc(h);
        var row = GraphRow(h.Kernel, Spent)!;
        h.Kernel.SeedRecord(ManufacturingStreams.GraphItem(Company, Spent), row with { Cycle = null });
        h.Run(ToFifo(Spent));
        h.Kernel.SeedRecord(ManufacturingStreams.GraphItem(Company, Spent), row);
        return h;
    }

    [Fact]
    public async Task While_cost_is_pending_the_read_gives_no_difference_and_says_so()
    {
        // #983: the account has the issue at once, the layers only when it is costed.
        var h = Changed();
        h.Run(Settle(Solvent, Dec26));
        Assert.False(Assert.Single(await All<CycleChangedMemberRow>(h.Kernel, InventoryM3bReadNames.CycleChangedMembers)).CostPending);

        h.StopCosting();
        h.Run(StockOut(new DateOnly(2027, 1, 2), Plant, ILine(Spent, 24m, "SP-2")));
        var pending = Assert.Single(await All<CycleChangedMemberRow>(h.Kernel, InventoryM3bReadNames.CycleChangedMembers));
        Assert.Equal((true, (decimal?)null, Inv(h.Kernel, Spent)), (pending.CostPending, pending.Difference, pending.AccountValue));

        h.StartCosting();
        var costed = Assert.Single(await All<CycleChangedMemberRow>(h.Kernel, InventoryM3bReadNames.CycleChangedMembers));
        Assert.Equal((false, costed.AccountValue - costed.LayerValue, Inv(h.Kernel, Spent)), (costed.CostPending, costed.Difference, costed.AccountValue));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_member_is_gone_from_the_read_when_the_change_is_reversed(bool settledFirst)
    {
        var h = Changed();
        if (settledFirst)
        {
            h.Run(Settle(Solvent, Dec26));
        }

        Assert.Single(await All<CycleChangedMemberRow>(h.Kernel, InventoryM3bReadNames.CycleChangedMembers));
        h.Run(new ReverseCostingMethodChange(Id(), Spent, new DateOnly(2027, 1, 2)));

        Assert.Empty(await All<CycleChangedMemberRow>(h.Kernel, InventoryM3bReadNames.CycleChangedMembers));
    }

    [Fact]
    public async Task The_read_lists_each_location_of_a_member_also_one_without_stock()
    {
        // 5 l came to SHOP on 1 December and left the next day.
        var h = Changed(
            StockIn(new DateOnly(2026, 12, 1), Shop, new StockReceiptLine(Spent, 5m, 2.00m, Lot: "SP-SHOP")),
            StockOut(new DateOnly(2026, 12, 2), Shop, ILine(Spent, 5m, "SP-SHOP")));
        h.Run(Settle(Solvent, Dec26));

        var rows = await All<CycleChangedMemberRow>(h.Kernel, InventoryM3bReadNames.CycleChangedMembers);

        Assert.Equal([Plant, Shop], rows.Select(r => r.LocationCode));
        Assert.Equal((Inv(h.Kernel, Spent), (decimal?)19.20m, false), (rows[0].AccountValue, rows[0].Difference, rows[0].CostPending));
        Assert.Equal((0m, 0m, (decimal?)0m, false), (rows[1].AccountValue, rows[1].LayerValue, rows[1].Difference, rows[1].CostPending));
    }
}
