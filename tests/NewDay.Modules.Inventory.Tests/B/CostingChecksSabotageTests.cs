using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Inventory.Tests.B.CostingTestData;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// docs/specs/costing.md: "The spike's broken variants carry over as tests that must each fail a check." Each test takes a
/// correct run, breaks one thing the way a wrong implementation would, and shows the property checks catch it. The oracle
/// tests pin <see cref="CostOracle"/> to the spec's own numbers, so the oracle cannot drift with the implementation.
/// </summary>
public sealed class CostingChecksSabotageTests
{
    private static CostingHarness Cost10() => NewCosting([.. G10(), IssueF(Nov(4), 15m)]);

    private static (StreamId Stream, CostApplied Event)[] Events(InMemoryKernel kernel) =>
        [.. kernel.Log.Where(e => e.Event is CostApplied).Select(e => (e.Stream, (CostApplied)e.Event))];

    private static (StreamId Stream, CostApplied Event)[] Doctor(InMemoryKernel kernel, long version, Func<CostAppliedLine, CostAppliedLine> change) =>
        [.. Events(kernel).Select(e => (e.Stream, e.Event with { Lines = [.. e.Event.Lines.Select(l => l.Version == version ? change(l) : l)] }))];

    [Fact]
    public void The_correct_run_passes_every_check()
    {
        var costing = Cost10();
        var snapshot = CostingChecks.Snapshot(costing.Kernel, Company);

        CostingChecks.InventoryEqualsValueOnHandEqualsLayers(snapshot);
        CostingChecks.ValueNeverStranded(snapshot);
        CostingChecks.NothingPending(snapshot);
        CostOracle.AssertStoredCostsEqualRecosting(costing.Kernel, Company);
        CostOracle.AssertEventsRebuildCostState(costing.Kernel, Company, Events(costing.Kernel));
    }

    [Fact]
    public void An_adjustment_one_cent_off_fails()
    {
        var costing = Cost10();
        var snapshot = CostingChecks.Snapshot(costing.Kernel, Company);
        var offByOne = snapshot.Select(s => s.Item == F ? s with { JournalBalance = s.JournalBalance + 0.01m } : s).ToArray();

        Assert.Throws<ScenarioFailedException>(() => CostingChecks.InventoryEqualsValueOnHandEqualsLayers(offByOne));
        Assert.Throws<ScenarioFailedException>(() => CostOracle.AssertEventsRebuildCostState(
            costing.Kernel, Company, Doctor(costing.Kernel, 3, l => l with { Actual = l.Actual - 0.01m, Adjustment = l.Adjustment + 0.01m })));
    }

    [Fact]
    public void Consuming_the_newest_layer_first_fails()
    {
        var costing = Cost10();

        var newestFirst = Doctor(costing.Kernel, 3, l => l with { Takes = [new CostTake(2, 1, 10m, 30.00m), new CostTake(1, 1, 5m, 10.00m)], Actual = 40.00m, Adjustment = -2.50m });

        Assert.Throws<ScenarioFailedException>(() => CostOracle.AssertEventsRebuildCostState(costing.Kernel, Company, newestFirst));
    }

    [Fact]
    public void A_unit_cost_derived_per_batch_fails()
    {
        // 50.00 / 20 = 2.50 a unit for the whole batch instead of each layer's own cost.
        var costing = Cost10();

        var perBatch = Doctor(costing.Kernel, 3, l => l with { Takes = [new CostTake(1, 1, 10m, 25.00m), new CostTake(2, 1, 5m, 12.50m)], Actual = 37.50m, Adjustment = 0m });

        Assert.Throws<ScenarioFailedException>(() => CostOracle.AssertEventsRebuildCostState(costing.Kernel, Company, perBatch));
    }

    [Fact]
    public void An_event_without_its_takes_fails()
    {
        var costing = Cost10();

        var stripped = Doctor(costing.Kernel, 3, l => l with { Takes = [] });

        Assert.Throws<ScenarioFailedException>(() => CostOracle.AssertEventsRebuildCostState(costing.Kernel, Company, stripped));
    }

    [Fact]
    public void A_batch_without_the_version_guard_fails()
    {
        // The same batch applied twice, as a cost.adjust without the stale guard would.
        var costing = Cost10();
        var events = Events(costing.Kernel);

        Assert.Throws<ScenarioFailedException>(() => CostOracle.AssertEventsRebuildCostState(costing.Kernel, Company, [.. events, events[^1]]));
    }

    [Fact]
    public void A_worker_that_skips_an_item_fails()
    {
        var costing = NewCosting(G10());
        costing.Stop();
        costing.Run(IssueF(Nov(4), 15m));
        costing.Run(Receipt(Nov(4), Shop, RLine(W, 1m, 1.00m)));
        costing.Run(Adjust(W, Shop)); // W costed, FILTER skipped

        var snapshot = CostingChecks.Snapshot(costing.Kernel, Company);

        Assert.Throws<ScenarioFailedException>(() => CostingChecks.NothingPending(snapshot));
        CostingChecks.InventoryEqualsValueOnHandEqualsLayers(snapshot); // pending streams are left out, not misjudged
    }

    [Fact]
    public void A_cost_adjust_that_reads_a_stock_stream_fails_COST71()
    {
        var costing = Cost10();
        var record = costing.Kernel.Audit.Last(a => a.CommandName == "cost.adjust");
        var events = costing.Kernel.Log.Where(e => e.CommandId == record.CommandId).ToArray();
        var entries = costing.Kernel.Journal.Where(e => e.CommandId == record.CommandId).Select(e => e.Entry).ToArray();
        CostingChecks.CostAdjustStaysOffPostingLocks(record, events, entries, CostingChecks.PostingLockCategories);

        var readsStock = record with { Reads = [.. record.Reads, new AuditRead(AuditReadKind.Version, InventoryStreams.Stock(Company, F, Shop), 3)] };

        Assert.Throws<ScenarioFailedException>(() => CostingChecks.CostAdjustStaysOffPostingLocks(readsStock, events, entries, CostingChecks.PostingLockCategories));
    }

    [Fact]
    public void A_close_that_reads_a_stock_stream_fails_COST71()
    {
        Assert.Throws<ScenarioFailedException>(() => CostingChecks.CloseReadsNoPostingLock([InventoryStreams.Directory(Company), InventoryStreams.Stock(Company, F, Shop)]));
        CostingChecks.CloseReadsNoPostingLock([InventoryStreams.Directory(Company), InventoryStreams.Cost(Company, F, Shop), InventoryStreams.Movement(Company, F, Shop, 3)]);
    }

    [Fact]
    public void Stranded_value_fails()
    {
        var costing = Cost10();
        var snapshot = CostingChecks.Snapshot(costing.Kernel, Company);
        var stranded = snapshot.Select(s => s.Item == F
            ? s with { Cost = s.Cost! with { Layers = [.. s.Cost.Layers, new CostLayer(9, 1, Nov(9), "ST-9", 1m, 1.00m, 0m, 0.01m)] } }
            : s).ToArray();

        Assert.Throws<ScenarioFailedException>(() => CostingChecks.ValueNeverStranded(stranded));
    }

    // --- the oracle against the spec's numbers (no costing code involved: it reads only the movement rows) -------------

    [Fact]
    public void The_oracle_reproduces_COST10_and_COST11()
    {
        var kernel = NewCostingStopped([.. G10(), IssueF(Nov(4), 15m), IssueF(Nov(6), 2m)]);

        var (lines, streams) = CostOracle.Recost(kernel, Company);

        Assert.Equal((35.00m, 2.50m), (lines[(F, Shop, 3, 1)].Actual, lines[(F, Shop, 3, 1)].Adjustment));
        Assert.Equal(new[] { (1L, 1, 10m, 20.00m), (2L, 1, 5m, 15.00m) }, lines[(F, Shop, 3, 1)].Takes);
        Assert.Equal((6.00m, -1.00m), (lines[(F, Shop, 4, 1)].Actual, lines[(F, Shop, 4, 1)].Adjustment));
        Assert.Equal(new[] { (2L, 1, 3m, 9.00m) }, streams[(F, Shop)].Layers.Select(l => (l.Version, l.Line, l.QuantityLeft, l.ValueLeft)));
    }

    [Fact]
    public void The_oracle_reproduces_COST13_COST19_and_COST44()
    {
        var thirds = CostOracle.Recost(NewCostingStopped(Receipt(Nov(2), Shop, RLine(F, 3m, 3.333333m)), IssueF(Nov(3), 1m), IssueF(Nov(4), 1m), IssueF(Nov(5), 1m)), Company).Lines;
        Assert.Equal(new[] { 3.33m, 3.34m, 3.33m }, new[] { 2L, 3L, 4L }.Select(v => thirds[(F, Shop, v, 1)].Actual));

        var halves = CostOracle.Recost(NewCostingStopped(Receipt(Nov(2), Shop, RLine(F, 2m, 0.125m)), IssueF(Nov(3), 1m), IssueF(Nov(4), 1m)), Company).Lines;
        Assert.Equal((0.13m, 0.12m), (halves[(F, Shop, 2, 1)].Actual, halves[(F, Shop, 3, 1)].Actual));

        var reversal = CostOracle.Recost(NewCostingStopped([.. G10(), IssueF(Nov(4), 5m), Reverse("ST-1", Nov(5))]), Company).Lines[(F, Shop, 4, 1)];
        Assert.Equal((25.00m, -5.00m), (reversal.Actual, reversal.Adjustment));
        Assert.Equal(new[] { (1L, 1, 5m, 10.00m), (2L, 1, 5m, 15.00m) }, reversal.Takes);
    }

    [Fact]
    public void The_oracle_reproduces_COST40_and_COST49()
    {
        var (lines, streams) = CostOracle.Recost(NewCostingStopped([.. G40Main(), TransferF(Nov(4)), Reverse("ST-3", Nov(5))]), Company);

        Assert.Equal((35.00m, 2.50m), (lines[(F, Main, 3, 1)].Actual, lines[(F, Main, 3, 1)].Adjustment));
        Assert.Equal((35.00m, -2.50m), (lines[(F, Shop, 1, 1)].Actual, lines[(F, Shop, 1, 1)].Adjustment));
        Assert.Equal((35.00m, 2.50m), (lines[(F, Shop, 2, 1)].Actual, lines[(F, Shop, 2, 1)].Adjustment));
        Assert.Equal((35.00m, -2.50m), (lines[(F, Main, 4, 1)].Actual, lines[(F, Main, 4, 1)].Adjustment));
        Assert.Equal(new[] { (2L, 1, 5m, 15.00m), (4L, 1, 15m, 35.00m) }, streams[(F, Main)].Layers.Select(l => (l.Version, l.Line, l.QuantityLeft, l.ValueLeft)));
    }

    /// <summary>A kernel with the postings only: the worker never runs, so only the movement rows exist.</summary>
    private static InMemoryKernel NewCostingStopped(params Command[] postings)
    {
        var costing = NewCosting();
        costing.Stop();
        foreach (var posting in postings)
        {
            costing.Run(posting);
        }

        return costing.Kernel;
    }
}
