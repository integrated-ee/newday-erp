using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.CycData;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReversedOutput.ReversedOutputCostingTests;
using static NewDay.Modules.Manufacturing.Tests.ReversedOutput.ReversedOutputKit;

namespace NewDay.Modules.Manufacturing.Tests.ReversedOutput;

/// <summary>
/// MF372 (#910): the rows the code before #910 wrote, where the databases of MF363 and MF370 have none. A reversal's movement row
/// does not say what each output's units took, and an order's cost lines do not say which output they took back: what the units
/// cost beyond the posted values is one line of its own.
/// </summary>
public sealed class ReversedOutputOldRowsTests
{
    // --- a reversal posted before and costed after ----------------------------------------------------------------------------

    [Fact]
    public async Task MF372_a_reversal_posted_before_and_costed_after_shows_its_difference_on_the_postings_first_output()
    {
        // [SCENARIO] MF372: MF368 (a), and the workers were behind when the new version started. The order has the same 6.80 and the
        // same 4.00 of freight on the kits as in MF368, all of it on KIT; its other outputs and the close are the same.
        var (h, order, both) = KitsAndDust();
        ReverseTheOldWay(h, order, both, Nov(6), took: [8.00m, 4.00m]);

        AssertDifferences(kits: 6.80m, wip: 16.80m);

        h.Run(ChargeInvoice(V4, "V4-1", Nov(6), KitReceipt, 1, 4.00m));

        AssertDifferences(kits: 10.80m, wip: 20.80m);

        h.Run(OutputLines(order, Nov(7), OutLine(1, 10m), OutLine(2, 10m)));
        h.Run(CloseOrder(order, Nov(10)));

        AssertDifferences(kits: 10.80m, wip: 0.00m);
        Assert.Equal(10.80m, ByOrder(h.Kernel, CostDifference, order));
        Assert.Equal((5.00m, 5.00m), (StockBalance(h.Kernel, FinishedGoods, K, Plant), Inv(h.Kernel, Dust)));
        await AssertCaughtUpAsync(h);
        AssertASecondRunPostsNothing(h);

        void AssertDifferences(decimal kits, decimal wip)
        {
            var cost = CostOf(h.Kernel, order)!;
            Assert.Equal((kits, 0.00m, wip), (Reversed(cost, K).ReversalDifference, Reversed(cost, Dust).ReversalDifference, WipOf(h.Kernel, order)));
        }
    }

    [Fact]
    public async Task MF372_a_cycle_output_is_never_the_one_an_old_reversals_difference_is_shown_on()
    {
        // [SCENARIO] MF372: MF368 (b), costed after. SOLVENT, the posting's first output, is a cycle output and has no difference of
        // this kind. The row does not say how much of the 210.00 its units took, so all of it is THINNER's.
        var (h, order) = Recovery();
        var both = PostingNo(h.Run(OutputLines(order, Dec(5), OutLine(1, 40m, "S-2"), OutLine(2, 40m))));
        h.Run(StockOut(Dec(6), Plant, ILine(Solvent, 40m, "S-2"), ILine(Thinner, 40m)));
        h.Run(StockIn(Dec(7), Plant, RLine(Solvent, 40m, 5.00m, "S-2"), RLine(Thinner, 40m, 5.00m)));

        ReverseTheOldWay(h, order, both, Dec(8), took: [200.00m, 200.00m]);

        var cost = CostOf(h.Kernel, order)!;
        Assert.Equal((0.00m, 210.00m), (Reversed(cost, Solvent).ReversalDifference, Reversed(cost, Thinner).ReversalDifference));
        Assert.Equal((190.00m + 80.00m, 190.00m + 210.00m), (cost.SharedPool.Total, WipOf(h.Kernel, order)));
        await AssertCaughtUpAsync(h);
    }

    /// <summary>
    /// Reverses the posting while both workers wait, and takes from its movement row what the code before #910 did not write: the
    /// value each stock line took (<paramref name="took"/>). Then the workers run.
    /// </summary>
    private static void ReverseTheOldWay(ManufacturingHarness h, string order, string posting, DateOnly date, decimal[] took)
    {
        h.Stop();
        h.Run(ReversePosting(posting, date));
        var next = CostOf(h.Kernel, order)!.Position + 1;
        var stream = ProductionStreams.Movement(Company, order, next);
        var row = h.Kernel.State<ProductionMovementRow>(stream)!;
        Assert.Equal((ProductionMovementKind.Reversal, (ProductionPostingKind?)ProductionPostingKind.Output), (row.Kind, row.ReversedKind));
        Assert.Equal(took, row.StockValues);
        h.Kernel.SeedRecord(stream, row with { StockValues = [] });
        h.Start();
    }

    // --- a cycle order's cost lines ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task MF372_the_cycle_settlement_keeps_the_difference_out_of_the_pool_of_an_order_costed_before()
    {
        // [SCENARIO] MF372: MF361, with the order's cost lines as the code before #910 wrote them when December is settled. SOLVENT and
        // THINNER cost the same, and 4059 keeps its 105.00. One settlement is enough: it reads the old lines as the worker does, so the
        // order's next batch, which writes them anew, gives it nothing to correct.
        var (h, order) = RecoveryWithThinnerReversed();
        h.Run(OutputLines(order, Dec(9), OutLine(1, 40m, "S-2"), OutLine(2, 40m)));
        h.Run(CloseOrder(order, Dec(10)));
        var k = h.Kernel;
        var cost = CostOf(k, order)!;
        k.Seed(ProductionStreams.Cost(Company, order), ProductionCostRowChanged.Between(cost, cost with { Lines = LinesBefore910(cost) }));
        Assert.DoesNotContain(CostOf(k, order)!.Lines, l => l.Reverses is not null);

        h.Today = Jan(1);
        h.Quiesce();

        Assert.Equal(CostBatchOutcome.Committed, Assert.Single(h.CycleAttempts).Outcome);
        Assert.Contains(CostOf(k, order)!.Lines, l => l.Reverses is not null);
        Assert.Equal((0.00m, 105.00m), (WipOf(k, order), ByOrder(k, CostDifference, order)));
        var (solvent, thinner) = (OutputValue(k, order, Solvent), Inv(k, Thinner));
        Assert.True(Math.Abs(solvent - thinner) <= 0.01m && solvent > 0m, $"SOLVENT {solvent}, THINNER {thinner}.");
        Assert.Equal(ConsumedValue(k, order, Spent) + 30.00m, solvent + thinner);
        await AssertCaughtUpAsync(h);
    }

    /// <summary>The cost lines as the code before #910 wrote them: the reversal's taking at the posted value, and one more line for the rest.</summary>
    private static ProductionCostLine[] LinesBefore910(ProductionCostState cost) =>
        [.. cost.Lines.SelectMany(line =>
        {
            if (line.Reverses is not { } reversed)
            {
                return new[] { line };
            }

            var posted = cost.Outputs.Single(o => $"{o.Version}:{o.Line}" == reversed).Attributed;
            var row = line.Key.Split(':')[0];
            return [line with { Actual = posted, Reverses = null }, Difference($"{row}:99", line.Actual.Total - posted.Total, line.Date)];
        })];

    // --- which output a line took back ------------------------------------------------------------------------------------------

    [Fact]
    public void MF372_an_old_line_belongs_to_the_reversed_output_of_its_item_line_date_and_value()
    {
        // Postings 1 to 5 of one order, all reversed on 6 Nov. 1 is already named by a line of the new code. 3 and 4 have the same
        // item, line, date and value, so their lines are linked in order. 5 puts out SOLVENT, a cycle output, and THINNER.
        ProductionOutputCost[] outputs =
        [
            Out(1, 1, K, 6.00m),
            Out(2, 1, K, 4.00m),
            Out(3, 1, K, 6.00m),
            Out(4, 1, K, 6.00m), Out(4, 2, Dust, 1.00m),
            Out(5, 1, Solvent, 80.00m) with { Cycle = true }, Out(5, 2, Thinner, 95.00m),
            Out(6, 1, K, 6.00m) with { Reversed = false, Frozen = false, ReversedOn = null },
        ];
        var later = new DatedDelta(Nov(20), new CostElements(Material: 2.00m));
        (ProductionCostLine Line, string? Output)[] lines =
        [
            (Difference("7:9", 25.00m, Nov(6)) with { ItemNo = ScrewF, Kind = ProductionPostingKind.Consumption, Quantity = 100m, ComponentLineNo = 1 }, null),
            (Take("8:1", K, 7.00m) with { Reverses = "1:1" }, "1:1"),
            (Take("9:1", K, 8.00m) with { Deltas = [later] }, "3:1"),
            (Take("10:1", K, 4.00m), "2:1"),
            (Take("11:1", K, 6.00m), "4:1"), (Take("11:2", Dust, 1.00m), "4:2"), (Difference("11:3", 0.50m, Nov(6)), "4:1"),
            (Take("12:1", Solvent, 80.00m), "5:1"), (Take("12:2", Thinner, 95.00m), "5:2"), (Difference("12:3", 210.00m, Nov(6)), "5:2"),
            (Take("13:1", K, 6.00m) with { Date = Nov(7) }, null),
        ];

        var linked = OutputReversals.Link([.. lines.Select(l => l.Line)], outputs);

        Assert.Equal(lines.Select(l => (l.Line.Key, l.Output)), linked.Select(l => (l.Key, l.Reverses)));
        Assert.Equal(lines.Select(l => l.Line.Actual), linked.Select(l => l.Actual));
        Assert.Equal(linked.Select(l => l.Reverses), OutputReversals.Link(linked, outputs).Select(l => l.Reverses));

        ProductionOutputCost Out(long version, int line, string item, decimal posted) =>
            new(version, line, item, 1m, null, null, Elements.Zero, Elements.Zero, new CostElements(Material: posted), 0m, null, [], Frozen: true, Reversed: true) { ReversedOn = Nov(6) };

        ProductionCostLine Take(string key, string item, decimal actual) =>
            new(key, ProductionPostingKind.Consumption, null, new CostElements(Material: actual), Nov(6), item, null, null, 0m, 0m, 0m, null);
    }

    /// <summary>The line of what a posting's takings were posted at beyond the reversed values (erratum E18).</summary>
    private static ProductionCostLine Difference(string key, decimal amount, DateOnly date) =>
        new(key, ProductionPostingKind.Output, null, new CostElements(Material: amount), date, null, null, null, 0m, 0m, 0m, null);

    private static async Task AssertCaughtUpAsync(ManufacturingHarness h)
    {
        EveryEntryBalances(h.Kernel);
        EveryInboxIsCaughtUp(h.Kernel);
        Assert.All(await All<WipReconciliationRow>(h.Kernel, ProductionReadNames.WipReconciliation), r => Assert.Equal(0m, r.Difference));
    }
}
