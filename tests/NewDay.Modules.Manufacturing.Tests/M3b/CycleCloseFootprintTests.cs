using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.CycData;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.PageKit;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// The #788 amendment, C1 (decision 98) in the close blocker: <c>period.close</c> builds the cycle system reading only the
/// values that are inputs, so its footprint no longer grows with the lines of the period (MF333).
/// </summary>
public sealed class CycleCloseFootprintTests
{
    private static readonly CycGivens Tolerant = new(CoatTolerance: 50m);

    /// <summary>Simulates the December close, then executes it; both give the same outcome and footprint. Returns the execution.</summary>
    private static ExecutionResult CloseDecember(ManufacturingHarness h, bool commits)
    {
        var close = new ClosePeriod(Id(), Dec(1));
        var simulated = h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(close));
        var executed = commits ? h.Run(close) : h.Refuse(close);
        Assert.Equal(commits, simulated.Succeeded);
        Assert.Equal(Json(simulated.Errors), Json(executed.Errors));
        Assert.Equal(Sorted(Names(simulated)), Sorted(Names(executed)));
        return executed;
    }

    /// <summary>
    /// At most 150 names, not counting the rows with the last movement of each item and location
    /// (<c>inventory.cost-posted</c>), and exactly 256 of those (#771).
    /// </summary>
    private static void AssertFootprint(ExecutionResult close)
    {
        var posted = Names(close).Count(n => n.Category == CostCloseRows.PostedCategory);
        var others = Names(close).Count - posted;
        Assert.True(others <= 150, $"The close touched {others} names beside {posted} {CostCloseRows.PostedCategory} rows.");
        Assert.Equal(256, CostCloseRows.PostedBuckets);
        Assert.Equal(CostCloseRows.PostedBuckets, posted);
    }

    [Fact]
    public void MF333_the_close_reads_GR_50s_value_only_and_its_footprint_stays_under_150_beside_the_256_posted_rows_and_grows_with_documents_not_lines()
    {
        // [SCENARIO] MF333: after MF331's run 1 the close is refused cost.cycle-unsettled (reason posting); after run 3 it
        // commits. Each simulated first: the same outcome and footprint. The footprint is at most 150 (5,098 before #788), not
        // counting the inventory.cost-posted rows, and exactly 256 of those: so many that postings of different items rarely
        // wait for each other (#771). Of the cost-movement and cost-cycle-line rows it reads GR-50's only. With GR-50 of
        // 10,100 l and twenty issue documents (10,000 lines, c = 2023/1010), the close's footprint exceeds the 2,500-line
        // close's by the 15 more movement rows only.
        var h = PagedHarness(SpecBudget, Tolerant);
        Mf264History(h);
        var (_, gr50) = Mf264Lines(h.Kernel);
        h.Run(Settle(Solvent, Dec26));

        var refused = CloseDecember(h, commits: false);
        Assert.Equal("posting", Arg(CycleBlocker(refused), "reason"));
        AssertFootprint(refused);
        Assert.Equal(Keys([gr50]), LineRowReads(refused));

        h.Run(Settle(Solvent, Dec26));
        h.Run(Settle(Solvent, Dec26));
        Assert.Null(CycleOf(h.Kernel, Solvent, Dec26)!.Cursor);
        var closed = CloseDecember(h, commits: true);
        var small = Names(closed);
        AssertFootprint(closed);
        Assert.Equal(Keys([gr50]), LineRowReads(closed));

        var large = PagedHarness(null, Tolerant);
        Mf264History(large, new Mf264Shape(Receipt: 10_100m, IssueDocuments: 20));
        var (_, largeGr50) = Mf264Lines(large.Kernel);
        SettleAll(large, Solvent, Dec26, simulate: false);
        Assert.Equal("2023/1010", CycleStreamOf(large.Kernel, Solvent, Plant, Dec26)!.UnitCostFraction);
        var largeClose = CloseDecember(large, commits: true);
        var big = Names(largeClose);
        Assert.Equal(Keys([largeGr50]), LineRowReads(largeClose));

        Assert.Equal(small.Count + 15, big.Count);
        var expected = PerCategory(small);
        expected[InventoryStreams.MovementCategory] += 15;
        Assert.Equal(expected, PerCategory(big));
    }
}
