using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Inventory.Tests.B.CostingTestData;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// docs/specs/costing.md §3 Adjustment dates and periods (COST20–COST24): a CA entry is dated the batch's movement date if
/// <c>cost.adjust</c> may post on it, otherwise the first day after on which it may; with none, <c>period.not-open</c>;
/// a batch without an entry commits in any period state.
/// </summary>
public sealed class AdjustmentDateTests
{
    private static SoftClosePeriod SoftCloseNovember(params string[] allowed) => new(Id(), Nov(1), allowed);

    /// <summary>
    /// G10 costed by the running worker; then the worker stops and ST-3 (issue F 15) is posted on 30 Nov, so only batch
    /// 3–3 is left and it has an entry. (With all three movements pending, a person's first batch would be 1–1, which has
    /// no entry and commits in any period: a spec question.)
    /// </summary>
    private static CostingHarness PendingIssueOn30November(Func<Command[], CostingHarness>? create = null)
    {
        var costing = (create ?? (more => NewCosting(more)))(G10());
        costing.Stop();
        costing.Run(IssueF(Nov(30), 15m));
        return costing;
    }

    [Fact]
    public void COST20_with_November_open_CA_1_is_dated_the_movement_date()
    {
        // [SCENARIO] COST20
        var costing = PendingIssueOn30November();

        costing.Start();

        var applied = AppliedAt(costing.Kernel, F, Shop, 3);
        Assert.Equal((Nov(30), (DateOnly?)Nov(30), "CA-1"), (applied.MovementDate, applied.EntryDate, applied.DocumentNo));
        Assert.Equal(Nov(30), Ca(costing.Kernel, "CA-1").PostingDate);
    }

    [Fact]
    public void COST20_the_worker_also_costs_the_whole_backlog_at_once_when_nothing_was_costed_before()
    {
        // [SCENARIO] COST20 as written: the worker was stopped for all three movements.
        var costing = NewCosting();
        costing.Stop();
        costing.Run(G10St1());
        costing.Run(G10St2());
        costing.Run(IssueF(Nov(30), 15m));

        costing.Start();

        Assert.Equal(new[] { (1L, 1L), (2L, 2L), (3L, 3L) }, Batches(costing.Kernel, F, Shop));
        Assert.Equal(Nov(30), Ca(costing.Kernel, "CA-1").PostingDate);
        Assert.Single(CaEntries(costing.Kernel));
    }

    [Fact]
    public void COST21_with_November_soft_closed_without_cost_adjust_CA_1_moves_to_1_December()
    {
        // [SCENARIO] COST21
        var costing = PendingIssueOn30November();
        costing.Run(SoftCloseNovember("revaluation.post"));

        costing.Start();

        var applied = AppliedAt(costing.Kernel, F, Shop, 3);
        Assert.Equal((Nov(30), (DateOnly?)December(1), "CA-1"), (applied.MovementDate, applied.EntryDate, applied.DocumentNo));
        var ca1 = Ca(costing.Kernel, "CA-1");
        Assert.Equal(December(1), ca1.PostingDate);
        AssertLines(ca1, L(InventoryAccount, 2.50m, F, Shop), L(Adjustment, -2.50m));
        Assert.False(costing.Pending(F, Shop));
    }

    [Fact]
    public void COST22_with_November_soft_closed_allowing_cost_adjust_CA_1_keeps_30_November()
    {
        // [SCENARIO] COST22
        var costing = PendingIssueOn30November();
        costing.Run(SoftCloseNovember("cost.adjust"));

        costing.Start();

        var applied = AppliedAt(costing.Kernel, F, Shop, 3);
        Assert.Equal((Nov(30), (DateOnly?)Nov(30)), (applied.MovementDate, applied.EntryDate));
        Assert.Equal(Nov(30), Ca(costing.Kernel, "CA-1").PostingDate);
    }

    [Fact]
    public void COST23_with_no_period_after_November_cost_adjust_is_refused_and_opening_December_wakes_the_worker()
    {
        // [SCENARIO] COST23. The company's fiscal year starts 1 Dec 2025, so no period follows November 2026.
        var costing = PendingIssueOn30November(more => NewCostingWithoutDecember(more));
        costing.Run(SoftCloseNovember("revaluation.post"));

        var result = RefuseCost(costing, Adjust(F, Shop));

        var error = Error(result, PeriodErrorCodes.NotOpen, "itemNo");
        Assert.Equal("2026-11-30", Arg(error, "date"));
        Assert.Equal("period.open", error.Suggestion?.Command);
        Assert.True(costing.Pending(F, Shop));
        Assert.Equal(2L, costing.Position(F, Shop));

        // The worker meets the same refusal on its backlog and stops; it stays pending.
        var attempts = costing.Start();
        Assert.Contains(attempts, a => a.ItemNo == F && a.LocationCode == Shop && a.Outcome == CostBatchOutcome.PeriodNotOpen);
        Assert.DoesNotContain(attempts, a => a.Outcome == CostBatchOutcome.Committed);
        Assert.True(costing.Pending(F, Shop));
        Assert.Empty(CaEntries(costing.Kernel));

        // period.opened wakes it: nothing else is delivered in between.
        costing.Run(new OpenPeriod(Id(), December(1), December(31)));

        var applied = AppliedAt(costing.Kernel, F, Shop, 3);
        Assert.Equal((Nov(30), (DateOnly?)December(1), "CA-1"), (applied.MovementDate, applied.EntryDate, applied.DocumentNo));
        Assert.Equal(December(1), Ca(costing.Kernel, "CA-1").PostingDate);
        Assert.False(costing.Pending(F, Shop));
    }

    [Fact]
    public void COST23_reopening_November_also_wakes_the_worker_and_the_entry_keeps_its_date()
    {
        // [SCENARIO] COST23 with M7's other wake-up: period.reopened.
        var costing = PendingIssueOn30November(more => NewCostingWithoutDecember(more));
        costing.Run(SoftCloseNovember("revaluation.post"));
        costing.Start();
        Assert.True(costing.Pending(F, Shop));

        costing.Run(new ReopenPeriod(Id(), Nov(1)));

        Assert.Equal(Nov(30), Ca(costing.Kernel, "CA-1").PostingDate);
        Assert.False(costing.Pending(F, Shop));
    }

    [Fact]
    public void COST24_an_average_batch_without_an_entry_commits_in_a_soft_closed_period_with_none_after()
    {
        // [SCENARIO] COST24
        var costing = NewCostingWithoutDecember();
        costing.Stop();
        costing.Run(Receipt(Nov(30), Shop, RLine(W, 2m, 5.00m)));
        costing.Run(SoftCloseNovember("revaluation.post"));

        var attempts = costing.Start();

        Assert.Equal(new[] { (1L, 1L) }, Batches(costing.Kernel, W, Shop));
        Assert.Contains(attempts, a => a.ItemNo == W && a.Outcome == CostBatchOutcome.Committed);
        Assert.Null(AppliedAt(costing.Kernel, W, Shop, 1).EntryDate);
        Assert.False(costing.Pending(W, Shop));
        Assert.Empty(CaEntries(costing.Kernel));
    }

    [Fact]
    public void COST24_a_FIFO_batch_whose_adjustments_are_all_zero_also_commits_without_a_period()
    {
        // [SCENARIO] COST24, the same rule for a FIFO issue that costs exactly its provisional value.
        var costing = NewCostingWithoutDecember(G10St1());
        costing.Stop();
        costing.Run(IssueF(Nov(30), 4m));
        costing.Run(SoftCloseNovember("revaluation.post"));

        costing.Start();

        Assert.Equal(0.00m, LineOf(AppliedAt(costing.Kernel, F, Shop, 2), 2).Adjustment);
        Assert.False(costing.Pending(F, Shop));
    }
}
