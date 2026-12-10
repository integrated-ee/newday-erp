using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory.Tests.A2;
using static NewDay.Modules.Inventory.Tests.B.CostingTestData;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// docs/specs/costing.md §2 FIFO (COST10–COST19), and the part B item rules: <c>item.create</c> accepts <c>fifo</c>
/// (COST70) and the method is locked once the item has moved (INV4b).
/// </summary>
public sealed class FifoCostingTests
{
    /// <summary>COST10: G10 costed, then ST-3 4 Nov issue F 15 (provisional 37.50).</summary>
    private static CostingHarness Cost10() => NewCosting([.. G10(), IssueF(Nov(4), 15m)]);

    [Fact]
    public void INV4b_COST70_item_create_accepts_fifo_and_the_method_is_locked_once_the_item_has_moved()
    {
        // [SCENARIO] COST70 (item.create now accepts fifo) and INV4b.
        var costing = NewCosting();
        Assert.Equal(CostingMethod.Fifo, costing.Kernel.State<ItemState>(InventoryStreams.Item(Company, F))!.CostingMethod);
        costing.Run(Receipt(Nov(2), Main, RLine(W, 1m, 1m, A01)));

        var result = Refuse(costing.Kernel, new UpdateItem(Id(), W, CostingMethod: CostingMethod.Fifo));

        Error(result, "item.locked-after-movements", "costingMethod");
        Assert.DoesNotContain(result.Errors, e => e.Code == "item.costing-method-not-available");
    }

    [Fact]
    public void COST10_the_issue_takes_the_oldest_layers_and_CA_1_posts_the_difference_against_the_offset()
    {
        // [SCENARIO] COST10
        var costing = Cost10();
        var kernel = costing.Kernel;

        var applied = AppliedAt(kernel, F, Shop, 3);
        Assert.Equal((3L, 3L), (applied.FromVersion, applied.ToVersion));
        var line = LineOf(applied, 3);
        Assert.Equal((StockValuation.Outbound, 37.50m, 35.00m, 2.50m), (line.Kind, line.Provisional, line.Actual, line.Adjustment));
        Assert.Equal(new[] { (1L, 1, 10m, 20.00m), (2L, 1, 5m, 15.00m) }, Takes(line));
        Assert.Equal(("CA-1", Nov(4), (DateOnly?)Nov(4)), (applied.DocumentNo, applied.MovementDate, applied.EntryDate));

        var ca1 = Ca(kernel, "CA-1");
        Assert.Equal(Nov(4), ca1.PostingDate);
        AssertLines(ca1, L(InventoryAccount, 2.50m, F, Shop), L(Adjustment, -2.50m));
        Assert.Equal("CA-1 Filter", Assert.Single(ca1.Lines, l => l.Account == InventoryAccount).Description);
        Assert.StartsWith("CA-1 ", Assert.Single(ca1.Lines, l => l.Account == Adjustment).Description, StringComparison.Ordinal);

        Assert.Equal(new[] { (2L, 1, 5m, 15.00m) }, Layers(costing.Cost(F, Shop)));
        Assert.Equal((12.50m, 2.50m), (costing.Stock(F, Shop)!.Value, costing.Cost(F, Shop)!.AdjustmentTotal));
        Assert.Equal(15.00m, costing.ValueOnHand(F, Shop));
        Assert.Equal(15.00m, costing.StockBalance(F, Shop));
    }

    [Fact]
    public void COST10_the_receipts_open_layers_at_their_stated_values_with_no_adjustment()
    {
        var costing = NewCosting(G10());

        Assert.Equal(new[] { (1L, 1L), (2L, 2L) }, Batches(costing.Kernel, F, Shop));
        var opened = Applied(costing.Kernel, F, Shop).SelectMany(a => a.LayersOpened).ToArray();
        Assert.Equal(
            new[] { (1L, 1, Nov(2), "ST-1", 10m, 20.00m), (2L, 1, Nov(3), "ST-2", 10m, 30.00m) },
            opened.Select(l => (l.Version, l.Line, l.Date, l.DocumentNo, l.QuantityIn, l.ValueIn)));
        Assert.All(Applied(costing.Kernel, F, Shop), a => Assert.Null(a.DocumentNo));
        Assert.Empty(CaEntries(costing.Kernel));
    }

    [Fact]
    public void COST11_a_partial_take_of_the_second_layer_costs_more_than_its_provisional_value()
    {
        // [SCENARIO] COST11
        var costing = Cost10();

        costing.Run(IssueF(Nov(6), 2m));

        var line = LineOf(AppliedAt(costing.Kernel, F, Shop, 4), 4);
        Assert.Equal((5.00m, 6.00m, -1.00m), (line.Provisional, line.Actual, line.Adjustment));
        var ca2 = Ca(costing.Kernel, "CA-2");
        Assert.Equal(Nov(6), ca2.PostingDate);
        AssertLines(ca2, L(Adjustment, 1.00m), L(InventoryAccount, -1.00m, F, Shop));
        Assert.Equal((7.50m, 1.50m), (costing.Stock(F, Shop)!.Value, costing.Cost(F, Shop)!.AdjustmentTotal));
        Assert.Equal(new[] { (2L, 1, 3m, 9.00m) }, Layers(costing.Cost(F, Shop)));
    }

    [Fact]
    public void COST12_the_last_issue_empties_the_layer_and_4000_carries_the_actual_cost_of_everything_issued()
    {
        // [SCENARIO] COST12
        var costing = Cost10();
        costing.Run(IssueF(Nov(6), 2m));

        costing.Run(IssueF(Nov(7), 3m));

        var line = LineOf(AppliedAt(costing.Kernel, F, Shop, 5), 5);
        Assert.Equal((7.50m, 9.00m, -1.50m), (line.Provisional, line.Actual, line.Adjustment));
        Assert.Equal(new[] { (2L, 1, 3m, 9.00m) }, Takes(line));
        AssertLines(Ca(costing.Kernel, "CA-3"), L(Adjustment, 1.50m), L(InventoryAccount, -1.50m, F, Shop));
        var cost = costing.Cost(F, Shop)!;
        Assert.Equal((0m, 0.00m, 0.00m), (costing.Stock(F, Shop)!.Quantity, costing.Stock(F, Shop)!.Value, cost.AdjustmentTotal));
        Assert.Empty(cost.Layers);
        Assert.Equal(50.00m, NetOf(costing.Kernel, Adjustment, "ST-3", "ST-4", "ST-5", "CA-1", "CA-2", "CA-3"));
        Assert.Equal(0.00m, costing.StockBalance(F, Shop));
    }

    [Fact]
    public void COST13_partial_takes_of_one_layer_use_its_remaining_value_and_the_last_takes_what_is_left()
    {
        // [SCENARIO] COST13: F 3 × 3.333333 (10.00); three issues of 1.
        var costing = NewCosting(Receipt(Nov(2), Shop, RLine(F, 3m, 3.333333m)), IssueF(Nov(3), 1m), IssueF(Nov(4), 1m), IssueF(Nov(5), 1m));

        var actuals = new[] { 2L, 3L, 4L }.Select(v => LineOf(AppliedAt(costing.Kernel, F, Shop, v), v)).ToArray();
        Assert.Equal(new[] { 3.33m, 3.34m, 3.33m }, actuals.Select(l => l.Actual));
        Assert.Equal(new[] { 3.33m, 3.34m, 3.33m }, actuals.Select(l => l.Provisional));
        Assert.All(actuals, l => Assert.Equal(0.00m, l.Adjustment));
        Assert.Empty(CaEntries(costing.Kernel));
        Assert.Empty(costing.Cost(F, Shop)!.Layers);
    }

    [Fact]
    public void COST14_two_lines_of_one_issue_adjust_their_own_dimension_sets_and_the_inventory_line_nets()
    {
        // [SCENARIO] COST14
        var costing = NewCosting(G10());

        costing.Run(Issue(Nov(4), Shop, ILine(F, 8m, dimensions: DeptOf("SALES")), ILine(F, 7m, dimensions: DeptOf("OPS"))));

        var applied = AppliedAt(costing.Kernel, F, Shop, 3);
        var (first, second) = (LineOf(applied, 3, 1), LineOf(applied, 3, 2));
        Assert.Equal((20.00m, 16.00m, 4.00m), (first.Provisional, first.Actual, first.Adjustment));
        Assert.Equal((17.50m, 19.00m, -1.50m), (second.Provisional, second.Actual, second.Adjustment));
        Assert.Equal(new[] { (1L, 1, 8m, 16.00m) }, Takes(first));
        Assert.Equal(new[] { (1L, 1, 2m, 4.00m), (2L, 1, 5m, 15.00m) }, Takes(second));

        var ca1 = Ca(costing.Kernel, "CA-1");
        Assert.Equal(3, ca1.Lines.Count);
        Assert.Equal(2.50m, Assert.Single(ca1.Lines, l => l.Account == InventoryAccount && l.Stock == new StockRef(F, Shop)).Amount.Amount);
        Assert.Equal(-4.00m, OffsetLine(ca1, Adjustment, DeptOf("SALES")).Amount.Amount);
        Assert.Equal(1.50m, OffsetLine(ca1, Adjustment, DeptOf("OPS")).Amount.Amount);
    }

    [Fact]
    public void COST15_a_receipt_and_an_issue_on_one_date_are_one_batch_and_the_issue_takes_the_new_layer()
    {
        // [SCENARIO] COST15
        var costing = NewCosting();
        costing.Stop();
        costing.Run(Receipt(Nov(2), Shop, RLine(F, 10m, 2.00m)));
        costing.Run(IssueF(Nov(2), 4m));

        costing.Start();

        Assert.Equal(new[] { (1L, 2L) }, Batches(costing.Kernel, F, Shop));
        var line = LineOf(AppliedAt(costing.Kernel, F, Shop, 2), 2);
        Assert.Equal((8.00m, 8.00m, 0.00m), (line.Provisional, line.Actual, line.Adjustment));
        Assert.Equal(new[] { (1L, 1, 4m, 8.00m) }, Takes(line));
        Assert.Empty(CaEntries(costing.Kernel));
    }

    [Fact]
    public void COST16_a_serial_issue_takes_the_oldest_layer_not_the_serials_own_cost()
    {
        // [SCENARIO] COST16
        var costing = NewCosting(
            Receipt(Nov(2), Main, RLine(S, 1m, 350.00m, A02, serials: ["SN-1"])),
            Receipt(Nov(3), Main, RLine(S, 1m, 380.00m, A02, serials: ["SN-2"])));

        costing.Run(Issue(Nov(4), Main, ILine(S, 1m, A02, serials: ["SN-2"])));

        var line = LineOf(AppliedAt(costing.Kernel, S, Main, 3), 3);
        Assert.Equal((365.00m, 350.00m, 15.00m), (line.Provisional, line.Actual, line.Adjustment));
        Assert.Equal(new[] { (1L, 1, 1m, 350.00m) }, Takes(line));
        AssertLines(Ca(costing.Kernel, "CA-1"), L(InventoryAccount, 15.00m, S, Main), L(Adjustment, -15.00m));
        Assert.Equal(new[] { (2L, 1, 1m, 380.00m) }, Layers(costing.Cost(S, Main)));
    }

    [Fact]
    public void COST17_FIFO_runs_over_the_item_and_location_not_the_lot()
    {
        // [SCENARIO] COST17
        var costing = NewCosting(
            Receipt(Nov(2), Shop, RLine(P, 10m, 4.00m, lot: "L-1")),
            Receipt(Nov(3), Shop, RLine(P, 10m, 5.00m, lot: "L-2")));

        costing.Run(Issue(Nov(4), Shop, ILine(P, 5m, lot: "L-2")));

        var line = LineOf(AppliedAt(costing.Kernel, P, Shop, 3), 3);
        Assert.Equal((22.50m, 20.00m, 2.50m), (line.Provisional, line.Actual, line.Adjustment));
        Assert.Equal(new[] { (1L, 1, 5m, 20.00m) }, Takes(line));
    }

    [Fact]
    public void COST18_the_offset_and_its_dimensions_are_copied_from_the_movement_row_even_when_blocked_since()
    {
        // [SCENARIO] COST18. There is no command that blocks a dimension value (Finance has none), so only the account is
        // blocked here; a spec question.
        var costing = NewCosting(G10());
        costing.Stop();
        costing.Run(IssueF(Nov(4), 15m, OtherExpense, DeptOf("SALES")));
        costing.Run(new NewDay.Modules.Finance.UpdateAccount(Id(), OtherExpense, Blocked: true));

        costing.Start();

        var ca1 = Ca(costing.Kernel, "CA-1");
        Assert.Equal(2.50m, Assert.Single(ca1.Lines, l => l.Account == InventoryAccount).Amount.Amount);
        Assert.Equal(-2.50m, OffsetLine(ca1, OtherExpense, DeptOf("SALES")).Amount.Amount);
        Assert.DoesNotContain(ca1.Lines, l => l.Account == Adjustment);
    }

    [Fact]
    public void COST19_the_take_rounds_half_away_from_zero_and_the_last_take_gets_what_is_left()
    {
        // [SCENARIO] COST19: banker's rounding would give 0.12 first.
        var costing = NewCosting(Receipt(Nov(2), Shop, RLine(F, 2m, 0.125m)), IssueF(Nov(3), 1m));

        var first = LineOf(AppliedAt(costing.Kernel, F, Shop, 2), 2);
        Assert.Equal((0.13m, 0.13m), (first.Actual, first.Provisional));
        Assert.Equal(new[] { (1L, 1, 1m, 0.12m) }, Layers(costing.Cost(F, Shop)));

        costing.Run(IssueF(Nov(4), 1m));

        Assert.Equal(0.12m, LineOf(AppliedAt(costing.Kernel, F, Shop, 3), 3).Actual);
        Assert.Empty(CaEntries(costing.Kernel));
    }

    [Fact]
    public void COST10_the_worker_sends_every_batch_as_the_system_actor_under_its_derived_id()
    {
        var costing = Cost10();

        var adjusts = costing.Kernel.Audit.Where(a => a.CommandName == "cost.adjust").ToArray();
        Assert.Equal(
            new[] { WorkerBatch(F, Shop, 1, 1).CommandId, WorkerBatch(F, Shop, 2, 2).CommandId, WorkerBatch(F, Shop, 3, 3).CommandId },
            adjusts.Select(a => a.CommandId));
        Assert.All(adjusts, a => Assert.Equal(new Actor("inventory.costing", ActorKind.System), a.Actor));
        Assert.True(costing.CheckedCostCommits >= 3);
    }

    [Fact]
    public void COST47_a_count_shortage_costs_from_the_oldest_layer_and_a_later_surplus_opens_a_layer()
    {
        // [SCENARIO] COST47
        var costing = NewCosting(G10());

        costing.Run(InventoryA2TestData.Count(Nov(4), Shop, InventoryA2TestData.CLine(F, 17m)), InventoryA2TestData.AnnaPosts);

        var shortage = LineOf(AppliedAt(costing.Kernel, F, Shop, 3), 3);
        Assert.Equal((StockValuation.Outbound, 7.50m, 6.00m, 1.50m), (shortage.Kind, shortage.Provisional, shortage.Actual, shortage.Adjustment));
        AssertLines(Ca(costing.Kernel, "CA-1"), L(InventoryAccount, 1.50m, F, Shop), L(Adjustment, -1.50m));

        costing.Run(InventoryA2TestData.Count(Nov(5), Shop, InventoryA2TestData.CLine(F, 19m, unitCost: 2.50m)), InventoryA2TestData.AnnaPosts);

        var surplus = LineOf(AppliedAt(costing.Kernel, F, Shop, 4), 4);
        Assert.Equal((StockValuation.Stated, 5.00m, 5.00m, 0.00m), (surplus.Kind, surplus.Provisional, surplus.Actual, surplus.Adjustment));
        Assert.Equal((4L, 1, 2m, 5.00m), Layers(costing.Cost(F, Shop))[^1]);
        Assert.Single(CaEntries(costing.Kernel));
    }
}
