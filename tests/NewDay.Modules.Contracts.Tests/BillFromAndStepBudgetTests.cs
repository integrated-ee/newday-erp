using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Contracts.Tests.ContractTestData;

namespace NewDay.Modules.Contracts.Tests;

/// <summary>
/// Spec contracts §8 (review, 2 Dec), C41–C47: the bill-from date and the open-period check against backdated or
/// mistyped contracts, and the plan step budget (one <c>contract.run-billing</c> per schedule; a 52-step occurrence).
/// </summary>
public sealed class BillFromAndStepBudgetTests
{
    private static CreateContract Monthly(string code, DateOnly start, DateOnly? billFrom = null) =>
        new(Id(), code, CustomerC, "Onboarded hosting", start, BillingInterval.Monthly, BillingTiming.InAdvance, [Line("Hosting", 1m, 49.90m)], BillFrom: billFrom);

    // --- C41 bill-from ------------------------------------------------------------------------------------------------

    [Fact]
    public void C41_a_contract_onboarded_with_bill_from_bills_only_from_that_period()
    {
        // [SCENARIO] C41: started 1 Jan 2026 elsewhere; billed here from November. Without bill-from the first run would
        // post January to November (eleven invoices).
        var kernel = NewKernel();

        Assert.True(Try(kernel, Monthly("CT-H", D(2026, 1, 1), Nov(1))).Committed);
        Assert.Equal(Nov(1), Contract(kernel, "CT-H")!.BillFrom);

        var run = Try(kernel, Run(Nov(1)));

        Assert.Equal(["SI-1"], run.Numbers.Select(n => n.Value).ToArray());
        Assert.Equal([Nov(1)], EventsOf<ContractPeriodInvoiced>(run).Select(e => e.PeriodStart).ToArray());
        Refused(Try(kernel, BillPeriod("CT-H", Oct(1), Nov(2))), ContractErrors.PeriodBeforeBillFrom, "periodStart");
        Refused(Try(kernel, BillPeriod("CT-H", D(2026, 1, 1), Nov(2))), ContractErrors.PeriodBeforeBillFrom, "periodStart");

        var december = Try(kernel, Run(Dec(1)));
        Assert.Equal([Dec(1)], EventsOf<ContractPeriodInvoiced>(december).Select(e => e.PeriodStart).ToArray());
        Assert.Equal(2L, LastInvoiceNo(kernel));
    }

    [Fact]
    public void C41_without_bill_from_the_state_keeps_it_null_and_billing_starts_with_the_first_period()
    {
        var kernel = NewKernel(Ct3Contract());

        Assert.Null(Contract(kernel, Ct3)!.BillFrom);
        Assert.Equal([Sep(1), Oct(1), Nov(1)], EventsOf<ContractPeriodInvoiced>(Try(kernel, Run(Nov(1)))).Select(e => e.PeriodStart).ToArray());
    }

    // --- C42–C43 the open-period check on create ------------------------------------------------------------------------

    [Fact]
    public void C42_a_mistyped_year_is_refused_on_the_start_date() =>
        WithCustomers().When(Monthly("CT-T", D(2006, 1, 1))).ThenRefused(ContractErrors.FirstPeriodNotOpen, "startDate");

    [Fact]
    public void C42_a_start_before_the_first_open_period_without_bill_from_is_refused_on_the_start_date() =>
        WithCustomers().When(Monthly("CT-T", D(2025, 12, 1))).ThenRefused(ContractErrors.FirstPeriodNotOpen, "startDate");

    [Fact]
    public void C42_a_bill_from_before_the_first_open_period_is_refused_on_bill_from() =>
        WithCustomers().When(Monthly("CT-T", D(2025, 12, 1), D(2025, 12, 1))).ThenRefused(ContractErrors.FirstPeriodNotOpen, "billFrom");

    [Fact]
    public void C42_a_bill_from_that_is_not_a_period_start_is_refused()
    {
        WithCustomers().When(Ct1Contract() with { BillFrom = Nov(15) }).ThenRefused(ContractErrors.BillFromNotPeriodStart, "billFrom");
        WithCustomers().When(Monthly("CT-T", D(2025, 12, 1), D(2025, 10, 1))).ThenRefused(ContractErrors.BillFromNotPeriodStart, "billFrom");
    }

    [Fact]
    public void C42_a_backdated_start_with_bill_from_in_the_open_year_is_accepted()
    {
        var result = WithCustomers().When(Monthly("CT-T", D(2025, 12, 1), D(2026, 1, 1)));

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        Assert.Equal(D(2026, 1, 1), Contract(result.Kernel, "CT-T")!.BillFrom);
    }

    [Fact]
    public void C43_a_first_period_ending_before_the_first_open_period_is_refused_when_january_is_closed()
    {
        // [SCENARIO] C43: with January closed the first open period starts 1 Feb; 1–31 Jan ends before it, 15 Jan–14 Feb does not.
        WithCustomers()
            .GivenExecuted(new ClosePeriod(Id(), D(2026, 1, 1)))
            .When(Monthly("CT-J", D(2026, 1, 1)))
            .ThenRefused(ContractErrors.FirstPeriodNotOpen, "startDate");

        var accepted = WithCustomers().GivenExecuted(new ClosePeriod(Id(), D(2026, 1, 1))).When(Monthly("CT-J", D(2026, 1, 15)));
        Assert.True(accepted.Executed.Committed, Json(accepted.Executed.Errors));
    }

    // --- C44 bill-from on update ----------------------------------------------------------------------------------------

    [Fact]
    public void C44_update_sets_bill_from_and_the_run_then_skips_the_earlier_periods()
    {
        var kernel = NewKernel(Ct1Contract());

        var updated = Try(kernel, new UpdateContract(Id(), Ct1, BillFrom: Optional.Of((DateOnly?)Dec(1))));

        Assert.True(updated.Committed, Json(updated.Errors));
        Assert.Equal((2L, (DateOnly?)Dec(1)), (Contract(kernel, Ct1)!.Version, Contract(kernel, Ct1)!.BillFrom));
        var run = Try(kernel, Run(Dec(1)));
        Assert.Equal([Dec(1)], EventsOf<ContractPeriodInvoiced>(run).Select(e => e.PeriodStart).ToArray());
        Assert.Equal(1L, LastInvoiceNo(kernel));
    }

    [Fact]
    public void C44_update_checks_a_given_bill_from_like_create()
    {
        var kernel = NewKernel(Ct1Contract(), Monthly("CT-T", D(2025, 12, 1), D(2026, 1, 1)));

        Refused(Try(kernel, new UpdateContract(Id(), Ct1, BillFrom: Optional.Of((DateOnly?)D(2006, 1, 1)))), ContractErrors.BillFromNotPeriodStart, "billFrom");
        Refused(Try(kernel, new UpdateContract(Id(), Ct1, BillFrom: Optional.Of((DateOnly?)Nov(15)))), ContractErrors.BillFromNotPeriodStart, "billFrom");
        Refused(Try(kernel, new UpdateContract(Id(), "CT-T", BillFrom: Optional.Of((DateOnly?)D(2025, 12, 1)))), ContractErrors.FirstPeriodNotOpen, "billFrom");
        // Clearing bill-from makes the start (1 Dec 2025) the first period to bill: also before the first open period.
        Refused(Try(kernel, new UpdateContract(Id(), "CT-T", BillFrom: Optional.Of((DateOnly?)null))), ContractErrors.FirstPeriodNotOpen, "billFrom");
        Assert.Equal(1L, Contract(kernel, Ct1)!.Version);
        Assert.Equal(D(2026, 1, 1), Contract(kernel, "CT-T")!.BillFrom);
    }

    [Fact]
    public void C44_closing_a_period_never_blocks_other_changes_of_a_contract()
    {
        var kernel = NewKernel(Monthly("CT-Y", D(2026, 1, 1)), new ClosePeriod(Id(), D(2026, 1, 1)));

        var changed = Try(kernel, new UpdateContract(Id(), "CT-Y", Description: "Renamed"));

        Assert.True(changed.Committed, Json(changed.Errors));
        Assert.Equal("Renamed", Contract(kernel, "CT-Y")!.Description);
    }

    // --- C45–C47 the step budget ----------------------------------------------------------------------------------------

    private const string Code = "contract-billing";

    private static readonly DateTimeOffset Created = new(2026, 10, 31, 10, 0, 0, TimeSpan.Zero);

    private static readonly Recurrence Daily = new("0 6 * * *", "Europe/Tallinn");

    private static ScheduledStep RunStep() => new("contract.run-billing", JsonElement.Parse("{}"));

    private static ScheduledStep IndexStep() => new("contract.index-prices", JsonElement.Parse("""{"code":"CT-1","percent":1,"effectiveFrom":"2026-12-01"}"""));

    private static InMemoryKernel ScheduledKernel(ManualClock clock, params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(ScheduledModules()), clock);
        Given(kernel, TestContexts.Default, [NewCompany(), ApplyPack(), CustomerCCommand(), CustomerDCommand(), Ct1Contract(), .. more]);
        return kernel;
    }

    [Fact]
    public void C45_a_schedule_with_two_billing_runs_is_refused_on_create_and_on_update()
    {
        // [SCENARIO] C45, open question 16: two runs could take 1 + 50 + 1 + 50 + 1 steps, over the plan's 100.
        var kernel = ScheduledKernel(new ManualClock(Created));

        Refused(Try(kernel, new CreateSchedule(Id(), Code, "Contract billing", [RunStep(), RunStep()], Daily)), ContractErrors.RunBillingOncePerSchedule, "steps[1].command");

        Assert.True(Try(kernel, new CreateSchedule(Id(), Code, "Contract billing", [RunStep()], Daily)).Committed);
        Refused(Try(kernel, new UpdateSchedule(Id(), Code, "Contract billing", [RunStep(), RunStep()], Daily)), ContractErrors.RunBillingOncePerSchedule, "steps[1].command");
        Refused(Try(kernel, new UpdateSchedule(Id(), Code, "Contract billing", [IndexStep(), RunStep(), RunStep()], Daily)), ContractErrors.RunBillingOncePerSchedule, "steps[2].command");

        Assert.Single(kernel.State<ScheduleState>(Schedules.Record(Company, Code))!.Steps);
    }

    [Fact]
    public void C45_one_billing_run_with_another_step_is_saved()
    {
        var kernel = ScheduledKernel(new ManualClock(Created));

        var saved = Try(kernel, new CreateSchedule(Id(), Code, "Contract billing", [IndexStep(), RunStep()], Daily));

        Assert.True(saved.Committed, Json(saved.Errors));
        Assert.Equal(2, kernel.State<ScheduleState>(Schedules.Record(Company, Code))!.Steps.Count);
    }

    [Fact]
    public async Task C46_a_scheduled_occurrence_with_51_due_periods_takes_52_steps_and_the_next_day_bills_the_rest()
    {
        // [SCENARIO] C46: 50 contracts plus CT-1, all due 1 Nov: the run, SI-1…SI-50 and schedule.record-run in one plan; the 51st period on 2 Nov.
        var clock = new ManualClock(Created);
        var contracts = Enumerable.Range(1, 50).Select(n => (Command)MonthlyContract(FormattableString.Invariant($"CT-{n:D2}"), Nov(1), Line("Seat", 1m, 10.00m)));
        var kernel = ScheduledKernel(clock, [.. contracts, new CreateSchedule(Id(), Code, "Contract billing", [RunStep()], Daily)]);
        var catalog = kernel.Catalog;
        var runner = new ScheduleRunner(kernel, catalog, kernel, kernel, new AllowingPrincipals(), clock, [new ContractBillingInput()]);

        clock.Now = new DateTimeOffset(2026, 11, 1, 4, 0, 30, TimeSpan.Zero);
        var first = Assert.Single(await runner.RunDueAsync(Tenant, Ct));

        Assert.Equal(ScheduleRunOutcome.Succeeded, first.Outcome);
        var plan = Schedules.PlanId(Tenant, Company, Code, new DateTimeOffset(2026, 11, 1, 4, 0, 0, TimeSpan.Zero));
        Assert.Equal(52, kernel.Audit.Count(a => a.PlanId == plan));
        Assert.Equal(50, kernel.Audit.Count(a => a.PlanId == plan && a.CommandName == "sales.post-invoice"));
        Assert.Equal(50L, LastInvoiceNo(kernel));
        JsonEqual(new ContractBillingRunCompleted(Nov(1), null, 50, 1), Assert.Single(LoggedEvents<ContractBillingRunCompleted>(kernel)));

        clock.Now = new DateTimeOffset(2026, 11, 2, 4, 0, 30, TimeSpan.Zero);
        var second = Assert.Single(await runner.RunDueAsync(Tenant, Ct));

        Assert.Equal(ScheduleRunOutcome.Succeeded, second.Outcome);
        Assert.Equal(51L, LastInvoiceNo(kernel));
        Assert.Equal(Nov(2), Invoice(kernel, "SI-51").PostingDate);
        Assert.Equal(51, LoggedEvents<ContractPeriodInvoiced>(kernel).Length);
    }

    [Fact]
    public void C47_a_plan_of_runs_over_the_step_budget_is_refused_as_a_whole()
    {
        // [SCENARIO] C47: a run takes 1 + 50 steps. With the plan limit of CommandPlan.DefaultMaxSteps (250 since ADR
        // 0032; two runs fitted the earlier 100 only just), five runs over 251 due periods would take steps 1 to 255.
        var runs = CommandPlan.DefaultMaxSteps / 51 + 1;
        var contracts = Enumerable.Range(1, runs * 50 + 1).Select(n => (Command)MonthlyContract(FormattableString.Invariant($"CT-{n:D3}"), Nov(1), Line("Seat", 1m, 10.00m))).ToArray();
        var kernel = NewKernel(contracts);
        var log = kernel.Log.Count;

        var result = kernel.Execute(TestContexts.Default, new CommandPlan(Guid.NewGuid(), [.. Enumerable.Range(0, runs).Select(_ => (Command)Run(Nov(1)))]));

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == KernelErrorCodes.InvalidPlan);
        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(0L, LastInvoiceNo(kernel));
        Assert.Empty(kernel.Journal);
    }
}
