using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Ledger;
using static NewDay.Modules.Inventory.Tests.B.CostingTestData;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// docs/specs/year-end-close.md YE23 and YE34 (#71, increment B), decision 11 item 5 and decision 19: the year-end close
/// asks <c>PeriodSlots.CloseBlockers</c> for the year's last period as <c>period.close</c> does, so an uncosted movement
/// dated in December (<c>cost.pending</c>, costing COST50) blocks it, collected after the year-end preconditions. On the
/// costing givens (Estonian pack, F at SHOP; the spec's W is any FIFO-costed item), with 2990 as the result account.
/// </summary>
public sealed class YearEndCostBlockerTests
{
    private static readonly DateOnly Y2026 = new(2026, 1, 1);

    private static Command[] CloseMonths(params int[] months) => [.. months.Select(m => (Command)new ClosePeriod(Id(), new DateOnly(2026, m, 1)))];

    /// <summary>G10 costed; January–September and November closed (October is closed by the givens); 2990 the result account.</summary>
    private static CostingHarness ReadyToClose(bool closeNovember = true)
    {
        var costing = NewCosting(G10());
        foreach (var command in CloseMonths([.. Enumerable.Range(1, 9), .. (closeNovember ? new[] { 11 } : Array.Empty<int>())]))
        {
            costing.Run(command);
        }

        costing.Run(new SetLedgerSetup(Id(), YearEndResultAccount: "2990"));
        return costing;
    }

    private static void AssertYearOpen(CostingHarness costing)
    {
        Assert.Equal(YearEndStatus.Open, costing.Kernel.State<YearEndState>(LedgerStreams.YearEnd(Company, Y2026))?.Status ?? YearEndStatus.Open);
        Assert.DoesNotContain(costing.Kernel.Journal, e => e.Entry.Closing);
        Assert.NotEqual(PeriodStatus.Closed, Assert.Single(costing.Kernel.State<PeriodCalendar>(Periods.Calendar(Company))!.Periods, p => p.Start == December(1)).Status);
    }

    [Fact]
    public void YE23_an_uncosted_issue_dated_28_December_blocks_the_year_end_close_with_cost_pending()
    {
        // [SCENARIO] YE23
        var costing = ReadyToClose();
        costing.Stop();
        costing.Run(IssueF(December(28), 15m));

        var simulated = costing.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(new CloseFiscalYear(Id(), Y2026)));
        var result = RefuseCost(costing, new CloseFiscalYear(Id(), Y2026));

        Assert.Equal(Json(simulated.Errors), Json(result.Errors));
        var blocked = result.Errors[0];
        Assert.Equal((YearEndErrors.CloseBlocked, "start", "cost-adjusted", "cost.adjust"), (blocked.Code, blocked.Field, blocked.Rule, blocked.Suggestion?.Command));
        Assert.Equal(("2026-01-01", "2026-12-31", "1", "cost.pending"), (Arg(blocked, "from"), Arg(blocked, "to"), Arg(blocked, "count"), Arg(blocked, "blockers")));
        var pending = Assert.Single(result.Errors.Skip(1));
        Assert.Equal(("cost.pending", "start", "cost-adjusted", "cost.adjust"), (pending.Code, pending.Field, pending.Rule, pending.Suggestion?.Command));
        Assert.Equal((F, Shop, "2026-12-28"), (Arg(pending, "item"), Arg(pending, "location"), Arg(pending, "date")));
        AssertYearOpen(costing);
    }

    [Fact]
    public void YE23_once_the_worker_costs_it_the_year_closes()
    {
        var costing = ReadyToClose();
        costing.Stop();
        costing.Run(IssueF(December(28), 15m));
        costing.Start();

        var result = costing.RunSimulated(new CloseFiscalYear(Id(), Y2026));

        Assert.Single(result.Events.Select(e => e.Event).OfType<YearClosed>());
        Assert.Equal(December(1), Assert.Single(result.Events.Select(e => e.Event).OfType<PeriodClosed>()).Start);
    }

    [Fact]
    public void YE34_one_refusal_lists_every_open_item_in_the_fixed_order()
    {
        // [SCENARIO] YE34: fiscal year 2025 open; November 2026 open; no yearEndResultAccount; the 28 Dec issue uncosted.
        var costing = ReadyToClose(closeNovember: false);
        costing.Run(new OpenFiscalYear(Id(), new DateOnly(2025, 1, 1)));
        costing.Run(new SetLedgerSetup(Id(), YearEndResultAccount: ""));
        costing.Stop();
        costing.Run(IssueF(December(28), 15m));

        var result = RefuseCost(costing, new CloseFiscalYear(Id(), Y2026));

        var blocked = result.Errors[0];
        Assert.Equal((YearEndErrors.CloseBlocked, "start", "previous-year-closed", "year-end.close"), (blocked.Code, blocked.Field, blocked.Rule, blocked.Suggestion?.Command));
        Assert.Equal("4", Arg(blocked, "count"));
        Assert.Equal("year-end.previous-year-open,year-end.periods-not-closed,year-end.no-result-account,cost.pending", Arg(blocked, "blockers"));
        Assert.Equal(
            new[] { YearEndErrors.PreviousYearOpen, YearEndErrors.PeriodsNotClosed, YearEndErrors.NoResultAccount, "cost.pending" },
            result.Errors.Skip(1).Select(e => e.Code).ToArray());
        Assert.Equal("2025-01-01", Arg(result.Errors[1], "previous"));
        Assert.Equal(("1", "2026-11-01"), (Arg(result.Errors[2], "count"), Arg(result.Errors[2], "first")));
        AssertYearOpen(costing);
    }
}
