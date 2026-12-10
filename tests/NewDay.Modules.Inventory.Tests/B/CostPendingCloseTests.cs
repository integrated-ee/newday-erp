using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Inventory.Tests.B.CostingTestData;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// docs/specs/costing.md §6 Cost pending and the close (COST50–COST57; COST56 is in <see cref="CostingPostgresTests"/>):
/// the hard close blocker <c>cost.pending</c>, its read set, and the <c>cost.pending</c> list.
/// </summary>
public sealed class CostPendingCloseTests
{
    private static ClosePeriod CloseNovember() => new(Id(), Nov(1));

    /// <summary>COST50: G10 costed (versions 1–2), then the worker stops and ST-3 is posted on 28 Nov (version 3).</summary>
    private static CostingHarness Cost50()
    {
        var costing = NewCosting(G10());
        costing.Stop();
        costing.Run(IssueF(Nov(28), 15m));
        return costing;
    }

    private static TypedError[] AssertBlocked(ExecutionResult result, int count)
    {
        Assert.False(result.Committed);
        var errors = result.Errors;
        var blocked = errors[0];
        Assert.Equal((PeriodErrorCodes.CloseBlocked, "start", "cost-adjusted", "cost.adjust"), (blocked.Code, blocked.Field, blocked.Rule, blocked.Suggestion?.Command));
        Assert.Equal(("2026-11-01", "2026-11-30"), (Arg(blocked, "from"), Arg(blocked, "to")));
        Assert.Equal(count.ToString(System.Globalization.CultureInfo.InvariantCulture), Arg(blocked, "count"));
        Assert.Equal("cost.pending", string.Join(",", Arg(blocked, "blockers").Split(',').Distinct()));
        var blockers = errors.Skip(1).ToArray();
        Assert.Equal(count, blockers.Length);
        Assert.All(blockers, e => Assert.Equal(("cost.pending", "start", "cost-adjusted", "cost.adjust"), (e.Code, e.Field, e.Rule, e.Suggestion?.Command)));
        return blockers;
    }

    [Fact]
    public void COST50_a_pending_movement_in_November_blocks_the_close_and_the_close_reads_no_stock_key()
    {
        // [SCENARIO] COST50
        var costing = Cost50();

        var result = RefuseCost(costing, CloseNovember());

        var blocker = Assert.Single(AssertBlocked(result, 1));
        Assert.Equal((F, Shop, "2026-11-28", "3"), (Arg(blocker, "item"), Arg(blocker, "location"), Arg(blocker, "date"), Arg(blocker, "version")));
        var reads = result.Steps.SelectMany(s => s.Reads).Select(r => r.Stream).ToArray();
        CostingChecks.CloseReadsNoPostingLock(reads);
        Assert.Contains(InventoryStreams.Directory(Company), reads);
        Assert.Contains(InventoryStreams.Cost(Company, F, Shop), reads);
        Assert.Contains(InventoryStreams.Movement(Company, F, Shop, 3), reads);
    }

    [Fact]
    public void COST50_a_later_posting_to_the_already_pending_stream_is_not_in_the_close_read_set()
    {
        // [SCENARIO] COST50 / "Concurrency": the close reads row p + 1 only, so an ordinary posting that writes p + 2 does
        // not make it rerun.
        var costing = Cost50();
        costing.Run(IssueF(Nov(29), 1m));

        var result = RefuseCost(costing, CloseNovember());

        var reads = result.Steps.SelectMany(s => s.Reads).Select(r => r.Stream).ToArray();
        Assert.Contains(InventoryStreams.Movement(Company, F, Shop, 3), reads);
        Assert.DoesNotContain(InventoryStreams.Movement(Company, F, Shop, 4), reads);
        Assert.Equal("3", Arg(Assert.Single(AssertBlocked(result, 1)), "version"));
    }

    [Fact]
    public void COST51_once_the_worker_runs_the_close_commits_without_warnings()
    {
        // [SCENARIO] COST51, the worker.
        var costing = Cost50();
        costing.Start();

        var result = costing.Run(CloseNovember());

        var closed = Assert.Single(Emitted<PeriodClosed>(result));
        Assert.Equal(Nov(1), closed.Start);
        Assert.Null(closed.Warnings);
    }

    [Fact]
    public void COST51_once_a_person_sends_cost_adjust_the_close_commits()
    {
        // [SCENARIO] COST51, a person: the suggested next command clears the blocker.
        var costing = Cost50();
        costing.Run(Adjust(F, Shop));

        var result = costing.Run(CloseNovember());

        Assert.Null(Assert.Single(Emitted<PeriodClosed>(result)).Warnings);
        Assert.Equal(Nov(28), Ca(costing.Kernel, "CA-1").PostingDate);
    }

    [Fact]
    public void COST52_pending_cost_dated_after_the_period_does_not_block_its_close()
    {
        // [SCENARIO] COST52
        var costing = NewCosting([.. G10(), IssueF(Nov(4), 15m)]);
        costing.Stop();
        costing.Run(IssueF(December(2), 1m));
        Assert.True(costing.Pending(F, Shop));

        var result = costing.Run(CloseNovember());

        Assert.Single(Emitted<PeriodClosed>(result));
        Assert.True(costing.Pending(F, Shop));
    }

    [Fact]
    public void COST53_two_pending_streams_are_two_blockers_in_subject_order()
    {
        // [SCENARIO] COST53
        var costing = NewCosting();
        costing.Stop();
        foreach (var command in (Command[])[.. G40Main(), TransferF(Nov(29))])
        {
            costing.Run(command);
        }

        var blockers = AssertBlocked(RefuseCost(costing, CloseNovember()), 2);

        Assert.Equal(
            new[] { (F, Main, "2026-11-02", "1"), (F, Shop, "2026-11-29", "1") },
            blockers.Select(b => (Arg(b, "item"), Arg(b, "location"), Arg(b, "date"), Arg(b, "version"))));
    }

    [Fact]
    public void COST54_simulating_the_close_gives_the_same_refusal_and_writes_nothing()
    {
        // [SCENARIO] COST54
        var costing = Cost50();
        var before = costing.Fingerprint();

        var simulated = costing.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(CloseNovember()));

        Assert.Equal(before, costing.Fingerprint());
        var executed = RefuseCost(costing, CloseNovember());
        Assert.Equal(Json(executed.Errors), Json(simulated.Errors));
        Assert.Single(AssertBlocked(simulated, 1));
    }

    [Fact]
    public void COST55_in_the_month_end_workflow_CA_1_keeps_its_November_date_and_then_the_close_commits()
    {
        // [SCENARIO] COST55
        var costing = Cost50();
        costing.Run(new SoftClosePeriod(Id(), Nov(1), ["cost.adjust"]));

        costing.Start();

        Assert.Equal(Nov(28), Ca(costing.Kernel, "CA-1").PostingDate);
        Assert.Single(Emitted<PeriodClosed>(costing.Run(CloseNovember())));
    }

    [Fact]
    public async Task COST57_the_cost_pending_list_shows_the_first_pending_version_and_empties_once_costed()
    {
        // [SCENARIO] COST57
        var costing = Cost50();

        var pending = await All<CostPendingRow>(costing.Kernel, InventoryReadNames.CostPending);

        var row = Assert.Single(pending);
        Assert.Equal((F, Shop, 3L, Nov(28)), (row.ItemNo, row.LocationCode, row.Version, row.Date));

        costing.Start();

        Assert.Empty(await All<CostPendingRow>(costing.Kernel, InventoryReadNames.CostPending));
    }

    [Fact]
    public async Task COST57_the_list_and_the_close_agree_on_two_pending_streams()
    {
        var costing = NewCosting();
        costing.Stop();
        foreach (var command in (Command[])[.. G40Main(), TransferF(Nov(29))])
        {
            costing.Run(command);
        }

        var rows = await All<CostPendingRow>(costing.Kernel, InventoryReadNames.CostPending);

        Assert.Equal(new[] { (F, Main, 1L, Nov(2)), (F, Shop, 1L, Nov(29)) }, rows.Select(r => (r.ItemNo, r.LocationCode, r.Version, r.Date)).OrderBy(r => r.LocationCode, StringComparer.Ordinal));
    }
}
