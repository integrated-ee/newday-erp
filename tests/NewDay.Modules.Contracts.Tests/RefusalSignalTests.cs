using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Contracts.Tests.ContractTestData;
using static NewDay.Modules.Contracts.Tests.RefusalData;

namespace NewDay.Modules.Contracts.Tests;

/// <summary>
/// Spec contracts §9.5 and decision 7, C64 and C68–C70 in the module (#304): the open refusal on the billing ledger and
/// on the contract record (<c>BillingProblem</c>), when it opens, updates and closes. The queue items are host-level
/// (tests/NewDay.Contracts.Tests, ContractBillingRefusalHostTests).
/// </summary>
public sealed class RefusalSignalTests
{
    /// <summary>C50 done: CT-1 billed, CT-8 refused on 1 Nov by the scheduled run.</summary>
    private static async Task<RefusalKit> C50DoneAsync()
    {
        var kit = RefusalKit.Start(Ct1Contract(), Ct8Contract(), Block(CustomerE));
        Assert.Equal(ScheduleRunOutcome.Succeeded, (await kit.TickAsync(Nov(1))).Outcome);
        Assert.Single(Refusals(kit.Kernel));
        return kit;
    }

    [Fact]
    public async Task C64_a_description_change_keeps_the_refusal_open_and_a_bill_from_change_clears_it()
    {
        // [SCENARIO] C64
        var kit = await C50DoneAsync();

        var described = Try(kit.Kernel, new UpdateContract(Id(), Ct8, Description: "Support plus"));

        Assert.True(described.Committed, Json(described.Errors));
        Assert.Empty(EventsOf<ContractBillingRefusalCleared>(described));
        Assert.NotNull(Billing(kit.Kernel, Ct8)!.Refusal);
        Assert.NotNull((await RecordAsync(kit.Kernel, Ct8)).BillingProblem);

        var moved = Try(kit.Kernel, new UpdateContract(Id(), Ct8, BillFrom: Optional.Of((DateOnly?)Dec(1))));

        Assert.True(moved.Committed, Json(moved.Errors));
        Assert.Equal(3L, Contract(kit.Kernel, Ct8)!.Version);
        JsonEqual(new ContractBillingRefusalCleared(Ct8, Nov(1)), Assert.Single(EventsOf<ContractBillingRefusalCleared>(moved)));
        Assert.IsType<ContractBillingRefusalCleared>(BillingStream(kit.Kernel, Ct8)[^1]);
        Assert.Null(Billing(kit.Kernel, Ct8)!.Refusal);
        Assert.Null((await RecordAsync(kit.Kernel, Ct8)).BillingProblem);

        // While E stays blocked, the 1 Dec run refuses December: a new open refusal.
        var december = await kit.TickAsync(Dec(1));

        Assert.Equal(ScheduleRunOutcome.Succeeded, december.Outcome);
        var refusal = Billing(kit.Kernel, Ct8)!.Refusal;
        Assert.NotNull(refusal);
        Assert.Equal((Dec(1), Dec(31), Dec(1), Dec(1)), (refusal.PeriodStart, refusal.PeriodEnd, refusal.FirstBillingDate, refusal.LatestBillingDate));
        Assert.Equal([Nov(1), Dec(1)], Refusals(kit.Kernel).Select(r => r.PeriodStart).ToArray());
        Assert.Equal((Ct1, Dec(1)), (Invoiced(kit.Kernel)[^1].Code, Invoiced(kit.Kernel)[^1].Start));
    }

    [Fact]
    public async Task C64_an_end_date_or_bill_from_that_keeps_the_refused_period_first_does_not_clear_it()
    {
        // Decision 7: only a change that makes the refused period no longer the first period to bill clears it.
        var kit = await C50DoneAsync();

        var same = Try(kit.Kernel, new UpdateContract(Id(), Ct8, BillFrom: Optional.Of((DateOnly?)Nov(1))));
        var ending = Try(kit.Kernel, new UpdateContract(Id(), Ct8, EndDate: Optional.Of((DateOnly?)D(2027, 1, 31))));

        Assert.True(same.Committed && ending.Committed, Json(same.Errors) + Json(ending.Errors));
        Assert.Empty(LoggedEvents<ContractBillingRefusalCleared>(kit.Kernel));
        Assert.Equal(Nov(1), Billing(kit.Kernel, Ct8)!.Refusal!.PeriodStart);
    }

    [Fact]
    public async Task C64_an_end_date_that_ends_the_contract_before_the_refused_period_clears_it()
    {
        // Decision 7, review minor 6 of PR #747: CT-8 billed for November, refused for December while E is blocked; an end
        // date of 30 Nov leaves no period to bill, so December is no longer the first period to bill and the refusal closes.
        var kit = RefusalKit.Start(Ct8Contract());
        Assert.Equal(ScheduleRunOutcome.Succeeded, (await kit.TickAsync(Nov(1))).Outcome);
        kit.Do(Block(CustomerE));
        Assert.Equal(ScheduleRunOutcome.Succeeded, (await kit.TickAsync(Dec(1))).Outcome);
        Assert.Equal(Dec(1), Billing(kit.Kernel, Ct8)!.Refusal!.PeriodStart);

        var ended = Try(kit.Kernel, new UpdateContract(Id(), Ct8, EndDate: Optional.Of((DateOnly?)Nov(30))));

        Assert.True(ended.Committed, Json(ended.Errors));
        JsonEqual(new ContractBillingRefusalCleared(Ct8, Dec(1)), Assert.Single(EventsOf<ContractBillingRefusalCleared>(ended)));
        Assert.Null(Billing(kit.Kernel, Ct8)!.Refusal);
        Assert.Null((await RecordAsync(kit.Kernel, Ct8)).BillingProblem);
    }

    [Fact]
    public async Task C68_the_record_shows_the_billing_problem_with_its_period_dates_and_error()
    {
        // [SCENARIO] C68, the record (the queue item is host-level).
        var kit = await C50DoneAsync();

        var problem = (await RecordAsync(kit.Kernel, Ct8)).BillingProblem;

        Assert.NotNull(problem);
        Assert.Equal((Nov(1), Nov(30), Nov(1), Nov(1)), (problem.PeriodStart, problem.PeriodEnd, problem.FirstBillingDate, problem.LatestBillingDate));
        var error = Assert.Single(problem.Errors);
        AssertError(CustomerBlocked, new BillingError(error.Code, error.Field, error.Rule, error.Args, error.SuggestedCommand));
        Assert.Null((await RecordAsync(kit.Kernel, Ct1)).BillingProblem);
    }

    [Fact]
    public async Task C69_billing_the_refused_period_with_bill_period_closes_the_refusal_with_no_other_command()
    {
        // [SCENARIO] C69
        var kit = await C50DoneAsync();
        kit.Do(Unblock(CustomerE));

        var billed = Try(kit.Kernel, BillPeriod(Ct8, Nov(1), Nov(1)));

        Assert.True(billed.Committed, Json(billed.Errors));
        Assert.Equal(["SI-2"], billed.Numbers.Select(n => n.Value).ToArray());
        Assert.Empty(EventsOf<ContractBillingRefusalCleared>(billed));
        var ledger = Billing(kit.Kernel, Ct8)!;
        Assert.Null(ledger.Refusal);
        Assert.Equal("SI-2", Assert.Single(ledger.Periods).InvoiceNo);
        Assert.Null((await RecordAsync(kit.Kernel, Ct8)).BillingProblem);
    }

    [Fact]
    public async Task C69_billing_another_period_early_does_not_close_the_refusal_of_the_refused_one()
    {
        // Decision 7: only the refused period's invoice closes it; bill-period of December leaves November refused.
        var kit = await C50DoneAsync();
        kit.Do(Unblock(CustomerE));

        Assert.True(Try(kit.Kernel, BillPeriod(Ct8, Dec(1), Nov(2))).Committed);

        Assert.Equal(Nov(1), Billing(kit.Kernel, Ct8)!.Refusal!.PeriodStart);
    }

    [Fact]
    public async Task C70_three_daily_refusals_of_the_same_period_stay_one_open_refusal_with_the_latest_date()
    {
        // [SCENARIO] C70: CT-8 alone (one checked contract is never systemic).
        var kit = RefusalKit.Start(Ct8Contract(), Block(CustomerE));

        foreach (var day in new[] { 1, 2, 3 })
        {
            Assert.Equal(ScheduleRunOutcome.Succeeded, (await kit.TickAsync(Nov(day))).Outcome);
        }

        var refusals = Refusals(kit.Kernel);
        Assert.Equal([Nov(1), Nov(2), Nov(3)], refusals.Select(r => r.BillingDate).ToArray());
        Assert.All(refusals, r => Assert.Equal((Ct8, Nov(1), Nov(30)), (r.Code, r.PeriodStart, r.PeriodEnd)));
        var open = Billing(kit.Kernel, Ct8)!.Refusal;
        Assert.NotNull(open);
        Assert.Equal((Nov(1), Nov(30), Nov(1), Nov(3)), (open.PeriodStart, open.PeriodEnd, open.FirstBillingDate, open.LatestBillingDate));
        AssertGapless(kit.Kernel, 0);
    }

    [Fact]
    public async Task C70_the_latest_billing_date_is_the_largest_not_the_last_recorded()
    {
        // Decision 7, "the largest billing date of its refusals": a run for 2 Nov after the 3 Nov one leaves 3 Nov.
        var kit = RefusalKit.Start(Ct8Contract(), Block(CustomerE));
        await kit.TickAsync(Nov(1));
        await kit.TickAsync(Nov(3));

        var late = Try(kit.Kernel, SchedulerRun(Nov(2), [Refusal(Ct8, CustomerBlocked)]));

        Assert.True(late.Committed, Json(late.Errors));
        Assert.Equal(Nov(2), Assert.Single(EventsOf<ContractBillingRefused>(late)).BillingDate);
        var open = Billing(kit.Kernel, Ct8)!.Refusal!;
        Assert.Equal((Nov(1), Nov(3)), (open.FirstBillingDate, open.LatestBillingDate));
    }

    [Fact]
    public async Task C70_a_later_refusal_of_the_same_period_updates_the_errors()
    {
        // Decision 7, "later refusals": no USD rate at all, so the error's date arg follows the billing date.
        var kit = RefusalKit.Start(new CreateCurrency(Id(), Usd, "US dollar", 2), ContractFor("CT-U", CustomerC, Nov(1), currency: Usd));

        await kit.TickAsync(Nov(1));
        await kit.TickAsync(Nov(2));

        var open = Billing(kit.Kernel, "CT-U")!.Refusal!;
        Assert.Equal((Nov(1), Nov(1), Nov(2)), (open.PeriodStart, open.FirstBillingDate, open.LatestBillingDate));
        var error = Assert.Single(open.Errors);
        Assert.Equal(FinanceErrors.CurrencyNoRate, error.Code);
        Assert.Equal(["currency=USD", "date=2026-11-02"], ArgsOf(error.Args));
    }

    [Fact]
    public async Task C70_the_refusal_survives_replay_as_the_same_state()
    {
        // Replay rebuilds identical state, with the refusal and its dates (invariant "replay equals state").
        var kit = RefusalKit.Start(Ct8Contract(), Block(CustomerE));
        await kit.TickAsync(Nov(1));
        await kit.TickAsync(Nov(2));

        ReplayAssert.RebuildsIdenticalState(kit.Kernel);
        Assert.NotNull(Billing(kit.Kernel, Ct8)!.Refusal);
    }
}
