using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Inventory.Tests.B.CostingTestData;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// docs/specs/costing.md §1 Moving average (COST1, COST3; COST2 is a property in <see cref="CostingPropertyTests"/>):
/// the worker costs average items too, every adjustment is 0 in this increment, so no CA entry is ever posted.
/// </summary>
public sealed class AverageCostingTests
{
    [Fact]
    public void COST1_two_batches_by_date_the_issue_costs_its_provisional_value_and_no_entry_or_number_results()
    {
        // [SCENARIO] COST1. "The worker runs" after the givens: the three documents are posted, then the worker works them off.
        var costing = NewCosting();
        costing.Stop();
        costing.Run(Receipt(Nov(2), Shop, RLine(W, 10m, 12.50m)));
        costing.Run(Receipt(Nov(2), Shop, RLine(W, 5m, 13.10m)));
        costing.Run(Issue(Nov(5), Shop, ILine(W, 4m)));

        costing.Start();

        var kernel = costing.Kernel;
        Assert.Equal(new[] { (1L, 2L), (3L, 3L) }, Batches(kernel, W, Shop));
        Assert.Equal(
            new[] { WorkerBatch(W, Shop, 1, 3).CommandId, WorkerBatch(W, Shop, 3, 3).CommandId }, // sent 1–3 (the newest row), ended at 2 by date
            kernel.Audit.Where(a => a.CommandName == "cost.adjust").Select(a => a.CommandId));
        Assert.All(kernel.Audit.Where(a => a.CommandName == "cost.adjust"), a => Assert.Equal(WorkerActor, a.Actor));

        var batch2 = AppliedAt(kernel, W, Shop, 3);
        var line = LineOf(batch2, 3);
        Assert.Equal((StockValuation.Outbound, 50.80m, 50.80m, 0.00m), (line.Kind, line.Provisional, line.Actual, line.Adjustment));
        Assert.Equal(Nov(5), batch2.MovementDate);
        Assert.Null(batch2.DocumentNo);
        Assert.Empty(CaEntries(kernel));
        Assert.Equal(0, kernel.LastSequence(Company, CaSeries));

        var cost = costing.Cost(W, Shop)!;
        Assert.Equal((11m, 139.70m), (cost.PoolQuantity, cost.PoolValue));
        Assert.Equal((3L, (DateOnly?)Nov(5), 0.00m), (cost.Position, cost.PositionDate, cost.AdjustmentTotal));
        Assert.False(costing.Pending(W, Shop));
    }

    [Fact]
    public void COST1_the_first_batch_costs_both_receipts_at_their_stated_values()
    {
        // [SCENARIO] COST1, batch 1–2: stated lines are never adjusted.
        var costing = NewCosting();
        costing.Stop();
        costing.Run(Receipt(Nov(2), Shop, RLine(W, 10m, 12.50m)));
        costing.Run(Receipt(Nov(2), Shop, RLine(W, 5m, 13.10m)));
        costing.Start();

        var batch = Assert.Single(Applied(costing.Kernel, W, Shop));
        Assert.Equal((1L, 2L, Nov(2)), (batch.FromVersion, batch.ToVersion, batch.MovementDate));
        Assert.Equal(
            new[] { (StockValuation.Stated, 125.00m, 125.00m, 0m), (StockValuation.Stated, 65.50m, 65.50m, 0m) },
            batch.Lines.Select(l => (l.Kind, l.Provisional, l.Actual, l.Adjustment)));
        Assert.All(batch.Lines, l => Assert.Empty(l.Takes));
        Assert.Equal((15m, 190.50m), (costing.Cost(W, Shop)!.PoolQuantity, costing.Cost(W, Shop)!.PoolValue));
    }

    [Fact]
    public void COST3_the_capped_reversal_of_an_average_receipt_costs_its_provisional_value_and_leaves_no_value_at_quantity_two()
    {
        // [SCENARIO] COST3 on INV72: SHOP W 3 × 1.00 (4000), 1 × 100.00 (2900), issue 1 (25.75); reverse ST-2 (V = 77.25).
        var costing = NewCosting(
            Receipt(Nov(2), Shop, RLine(W, 3m, 1.00m)),
            Receipt(Nov(2), Shop, RLine(W, 1m, 100.00m, offset: OpeningBalances)),
            Issue(Nov(3), Shop, ILine(W, 1m)));
        var entries = costing.Kernel.Journal.Count;

        costing.Run(Reverse("ST-2", Nov(4)));

        var line = LineOf(AppliedAt(costing.Kernel, W, Shop, 4), 4);
        Assert.Equal((StockValuation.Fixed, 77.25m, 77.25m, 0.00m), (line.Kind, line.Provisional, line.Actual, line.Adjustment));
        var cost = costing.Cost(W, Shop)!;
        Assert.Equal((2m, 0.00m), (cost.PoolQuantity, cost.PoolValue));
        Assert.Equal(entries + 1, costing.Kernel.Journal.Count); // the reversal's own entry; no CA entry
        Assert.Empty(CaEntries(costing.Kernel));
        Assert.Equal(0.00m, costing.StockBalance(W, Shop));
    }

    [Fact]
    public void COST2_an_issue_reversal_of_an_average_item_follows_the_issue_and_costs_its_value()
    {
        // [SCENARIO] COST2 on INV73: the reversal of an outbound line follows it, at its actual cost, which equals its provisional value.
        var costing = NewCosting(Inv21(), Inv35());

        costing.Run(Reverse("ST-2", Nov(6)));

        var line = LineOf(AppliedAt(costing.Kernel, W, Main, 3), 3);
        Assert.Equal((StockValuation.Follows, 50.80m, 50.80m, 0.00m), (line.Kind, line.Provisional, line.Actual, line.Adjustment));
        Assert.Equal((15m, 190.50m), (costing.Cost(W, Main)!.PoolQuantity, costing.Cost(W, Main)!.PoolValue));
        Assert.Empty(CaEntries(costing.Kernel));
    }

    [Fact]
    public void COST2_simulating_a_persons_cost_adjust_of_an_average_item_equals_executing_it()
    {
        // Design rule 3 for cost.adjust on an average item: simulate and execute agree, and the simulation writes nothing.
        var costing = NewCosting();
        costing.Stop();
        costing.Run(Inv21());

        var result = costing.RunSimulated(Adjust(W, Main));

        var applied = Assert.Single(EmittedOf<CostApplied>(result));
        Assert.Equal((1L, 1L), (applied.FromVersion, applied.ToVersion));
        Assert.Empty(result.JournalEntries);
        Assert.Empty(result.Numbers);
    }

    private static T[] EmittedOf<T>(ExecutionResult result)
        where T : Event => Emitted<T>(result);
}
