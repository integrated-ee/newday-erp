using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Inventory.Tests.B.CostingTestData;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// docs/specs/costing.md §4 Batches, idempotency, simulate (COST30–COST36; COST37 and COST38 are PostgreSQL tests in
/// <see cref="CostingPostgresTests"/>).
/// </summary>
public sealed class BatchTests
{
    private static CostingHarness Cost10() => NewCosting([.. G10(), IssueF(Nov(4), 15m)]);

    [Fact]
    public void COST30_the_worker_batch_sent_again_under_its_derived_id_is_a_duplicate()
    {
        // [SCENARIO] COST30
        var costing = Cost10();
        var before = costing.Fingerprint();

        var result = costing.Kernel.Execute(WorkerContext, CommandPlan.Of(WorkerBatch(F, Shop, 3, 3)));

        Assert.True(result.Duplicate);
        Assert.Equal(before, costing.Fingerprint());
        Assert.Single(CaEntries(costing.Kernel));
        Assert.Single(Applied(costing.Kernel, F, Shop), a => a.FromVersion == 3);
        Assert.Equal(1, costing.Kernel.LastSequence(Company, CaSeries));
    }

    [Theory]
    [InlineData(3L)]
    [InlineData(2L)]
    public void COST31_a_from_version_that_is_not_position_plus_one_is_a_stale_batch(long fromVersion)
    {
        // [SCENARIO] COST31
        var costing = Cost10();

        var result = RefuseCost(costing, Adjust(F, Shop, fromVersion));

        var error = Error(result, "cost.stale-batch", "fromVersion");
        Assert.Equal("3", Arg(error, "position"));
    }

    [Fact]
    public void COST31_a_from_version_ahead_of_the_position_is_stale_too()
    {
        // The guard is "not position + 1", in both directions.
        var costing = NewCosting(G10());
        costing.Stop();
        costing.Run(IssueF(Nov(4), 15m));
        costing.Run(IssueF(Nov(5), 1m));

        var result = RefuseCost(costing, Adjust(F, Shop, 4, 4));

        Assert.Equal("2", Arg(Error(result, "cost.stale-batch", "fromVersion"), "position"));
    }

    [Fact]
    public void COST32_nothing_to_cost_is_up_to_date_and_an_unknown_item_is_not_found()
    {
        // [SCENARIO] COST32
        var costing = Cost10();

        Error(RefuseCost(costing, Adjust(F, Shop)), "cost.up-to-date", "itemNo");
        Error(RefuseCost(costing, Adjust(W, Shop)), "cost.up-to-date", "itemNo");
        Error(RefuseCost(costing, Adjust("NOPE", Shop)), "item.not-found", "itemNo");
        Error(RefuseCost(costing, Adjust(F, "NOWHERE")), "location.not-found", "locationCode");
    }

    [Fact]
    public void COST33_a_persons_batch_of_one_version_then_the_worker_continues_and_every_cent_equals_COST10()
    {
        // [SCENARIO] COST33
        var costing = NewCosting();
        costing.Stop();
        costing.Run(G10St1());
        costing.Run(G10St2());
        costing.Run(IssueF(Nov(4), 15m));

        costing.Run(Adjust(F, Shop, toVersion: 1));
        Assert.Equal(new[] { (1L, 1L) }, Batches(costing.Kernel, F, Shop));

        var attempts = costing.Start();

        Assert.Equal(new[] { (1L, 1L), (2L, 2L), (3L, 3L) }, Batches(costing.Kernel, F, Shop));
        var committed = attempts.Where(a => a.Outcome == CostBatchOutcome.Committed).ToArray();
        Assert.Equal(new[] { 2L, 3L }, committed.Select(a => a.FromVersion));
        Assert.DoesNotContain(attempts, a => a.FromVersion == 1); // the worker skips what the person costed

        var reference = Cost10();
        Assert.Equal(Json(Applied(reference.Kernel, F, Shop)), Json(Applied(costing.Kernel, F, Shop)));
        Assert.Equal(Json(reference.Cost(F, Shop)), Json(costing.Cost(F, Shop)));
        Assert.Equal(Json(Ca(reference.Kernel, "CA-1")), Json(Ca(costing.Kernel, "CA-1")));
        Assert.Equal(Json(reference.CostRow(F, Shop, 3)), Json(costing.CostRow(F, Shop, 3)));
    }

    [Fact]
    public void COST34_batches_end_at_500_lines_without_splitting_a_movement()
    {
        // [SCENARIO] COST34: 1 receipt and 2,500 one-line issues on one date (500-line batches: manufacturing.md
        // decision 101, MF340 (a)).
        var costing = NewCosting();
        costing.Stop();
        costing.Run(Receipt(Nov(10), Shop, RLine(F, 3000m, 2.00m)));
        for (var i = 0; i < 2500; i++)
        {
            costing.Run(IssueF(Nov(10), 1m));
        }

        costing.Start();

        Assert.Equal(new[] { (1L, 500L), (501L, 1000L), (1001L, 1500L), (1501L, 2000L), (2001L, 2500L), (2501L, 2501L) }, Batches(costing.Kernel, F, Shop));
        Assert.All(Applied(costing.Kernel, F, Shop).SelectMany(a => a.Lines), l => Assert.Equal(0.00m, l.Adjustment));
        Assert.Empty(CaEntries(costing.Kernel));
        Assert.Equal(2501L, costing.Position(F, Shop));
        Assert.Equal(new[] { (1L, 1, 500m, 1000.00m) }, Layers(costing.Cost(F, Shop)));
    }

    [Fact]
    public void COST34_a_movement_that_would_take_the_batch_past_500_lines_starts_the_next_batch()
    {
        // [SCENARIO] COST34, "no movement is split" (MF340 (b)): 1 + 500 lines would make 501, so each document is a
        // batch of its own.
        var costing = NewCosting();
        costing.Stop();
        costing.Run(Receipt(Nov(10), Shop, RLine(F, 1000m, 2.00m)));
        costing.Run(Issue(Nov(10), Shop, [.. Enumerable.Range(0, 500).Select(_ => ILine(F, 1m))]));
        costing.Run(Issue(Nov(10), Shop, [.. Enumerable.Range(0, 500).Select(_ => ILine(F, 1m))]));

        costing.Start();

        Assert.Equal(new[] { (1L, 1L), (2L, 2L), (3L, 3L) }, Batches(costing.Kernel, F, Shop));
        Assert.Equal(500, AppliedAt(costing.Kernel, F, Shop, 3).Lines.Count);
    }

    [Fact]
    public void COST35_a_to_version_past_the_newest_row_or_before_the_from_version_is_invalid()
    {
        // [SCENARIO] COST35: version 5, position 3.
        var costing = NewCosting([.. G10(), IssueF(Nov(4), 15m)]);
        costing.Stop();
        costing.Run(IssueF(Nov(5), 1m));
        costing.Run(IssueF(Nov(6), 1m));
        Assert.Equal((5L, 3L), (costing.Version(F, Shop), costing.Position(F, Shop)));

        var past = Error(RefuseCost(costing, Adjust(F, Shop, toVersion: 9)), "cost.version-invalid", "toVersion");
        Assert.Equal("6", Arg(past, "version"));

        Error(RefuseCost(costing, Adjust(F, Shop, 4, 3)), "cost.version-invalid", "toVersion");
        Assert.True(costing.Pending(F, Shop));
    }

    [Fact]
    public void COST36_a_simulated_plan_of_three_batches_returns_three_cost_applied_and_the_CA_1_preview_and_writes_nothing()
    {
        // [SCENARIO] COST36
        var costing = NewCosting();
        costing.Stop();
        costing.Run(G10St1());
        costing.Run(G10St2());
        costing.Run(IssueF(Nov(4), 15m));
        var before = costing.Fingerprint();

        var plan = new CommandPlan(Id(), [Adjust(F, Shop, 1, 1), Adjust(F, Shop, 2, 2), Adjust(F, Shop, 3, 3)]);
        var result = costing.Kernel.Simulate(TestContexts.Default, plan);

        Assert.True(result.Succeeded);
        Assert.False(result.Committed);
        Assert.Equal(3, result.Steps.Count);
        Assert.All(result.Steps, s => Assert.IsType<CostApplied>(Assert.Single(s.Events).Event));
        Assert.Empty(result.Steps[0].Numbers);
        Assert.Empty(result.Steps[1].Numbers);
        Assert.Equal("CA-1", Assert.Single(result.Steps[2].Numbers).Value);
        var entry = Assert.Single(result.Steps[2].JournalEntries);
        Assert.Equal("CA-1", entry.DocumentNo);
        AssertLines(entry, L(InventoryAccount, 2.50m, F, Shop), L(Adjustment, -2.50m));

        Assert.Equal(before, costing.Fingerprint());
        Assert.Equal(0L, costing.Position(F, Shop));
        Assert.True(costing.Pending(F, Shop));
        Assert.Equal(0, costing.Kernel.LastSequence(Company, CaSeries));
    }

    [Fact]
    public void COST36_a_simulated_stock_posting_does_not_run_the_worker()
    {
        // costing.md "Simulate": the worker sees only committed events, so a simulated issue shows the provisional value.
        var costing = NewCosting(G10());
        var log = costing.Kernel.Log.Count;

        var result = costing.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(IssueF(Nov(4), 15m)));
        costing.Quiesce();

        Assert.True(result.Succeeded);
        Assert.Equal(log, costing.Kernel.Log.Count);
        Assert.Empty(CaEntries(costing.Kernel));
        Assert.Equal(2L, costing.Position(F, Shop));
    }
}
