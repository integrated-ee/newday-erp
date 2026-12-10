using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// Spec currencies X66 (decision 24): the dev seed gives the demo company the EU pack, and with it the daily
/// <c>ecb-rates</c> schedule, through its own plan with a fixed id, separate from the demo company plan, so dev
/// databases seeded before the EU pack existed get the schedule once and a later start is a duplicate.
/// </summary>
public sealed class EstonianDemoEuPackTests
{
    private static readonly CompanyId Company = TestContexts.Default.Company;

    private static readonly StreamId EcbSchedule = Schedules.Record(Company, EuLocalizationModule.EcbScheduleCode);

    private static InMemoryKernel SeededDemoCompany()
    {
        var kernel = new InMemoryKernel(new FinanceModule(), new SalesModule(), new EuLocalizationModule(), new EstonianLocalizationModule());
        var seeded = kernel.Execute(TestContexts.Default, EstonianDemoCompany.Plan(Company.Value, 2026));
        Assert.True(seeded.Committed, "Test setup: the demo company must seed; got " + KernelJson.Canonical(seeded.Errors));
        Assert.Null(kernel.State<ScheduleState>(EcbSchedule));
        return kernel;
    }

    [Fact]
    public void X66_the_eu_pack_plan_gives_a_seeded_demo_company_the_ecb_schedule()
    {
        // [SCENARIO] X66: a dev database seeded with the Estonian pack only. On server start the seed runs the EU pack
        // plan: the EU pack is applied and the ecb-rates schedule exists, running as whoever applied it.
        var kernel = SeededDemoCompany();

        var result = kernel.Execute(TestContexts.Default, EstonianDemoCompany.EuPackPlan(Company.Value));

        Assert.True(result.Committed, KernelJson.Canonical(result.Errors));
        Assert.Equal(new AppliedSetupPackState(EuLocalizationModule.PackCode, EuLocalizationModule.PackVersion), kernel.State<AppliedSetupPackState>(FinanceStreams.SetupPack(Company, EuLocalizationModule.PackCode)));
        var schedule = kernel.State<ScheduleState>(EcbSchedule);
        Assert.NotNull(schedule);
        Assert.True(schedule.Enabled);
        Assert.Equal(EuLocalizationModule.EcbRecurrence, schedule.Recurrence);
        var step = Assert.Single(schedule.Steps);
        Assert.Equal("currency.import-rates", step.Command);
        Assert.Equal("ECB", step.Arguments.GetProperty("source").GetString());
        Assert.Equal(TestContexts.Default.Actor, schedule.RunAs);
    }

    [Fact]
    public void X66_running_the_eu_pack_plan_again_on_a_later_start_is_a_duplicate_that_writes_nothing()
    {
        var kernel = SeededDemoCompany();
        Assert.True(kernel.Execute(TestContexts.Default, EstonianDemoCompany.EuPackPlan(Company.Value)).Committed, "Test setup: the EU pack plan must commit.");
        var log = kernel.Log.Count;

        var again = kernel.Execute(TestContexts.Default, EstonianDemoCompany.EuPackPlan(Company.Value));

        Assert.True(again.Duplicate, "A restart must not apply the EU pack a second time.");
        Assert.Equal(log, kernel.Log.Count);
    }

    [Fact]
    public void X66_a_demo_company_that_already_has_the_eu_pack_refuses_the_plan_as_already_applied_and_nothing_changes()
    {
        // [SCENARIO] Someone applied the EU pack by hand: the seed's plan is refused countrypack.already-applied, which the
        // seed takes as up to date; the existing schedule is untouched.
        var kernel = SeededDemoCompany();
        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(new ApplyCountryPack(Guid.NewGuid(), EuLocalizationModule.PackCode))).Committed, "Test setup: the EU pack must apply.");
        var log = kernel.Log.Count;

        var result = kernel.Execute(TestContexts.AgentForUser, EstonianDemoCompany.EuPackPlan(Company.Value));

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == FinanceErrors.SetupPackAlreadyApplied);
        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(TestContexts.Default.Actor, kernel.State<ScheduleState>(EcbSchedule)?.RunAs);
    }

    [Fact]
    public void X66_the_eu_pack_plan_id_is_fixed_per_company_and_separate_from_the_seed_plans()
    {
        var plan = EstonianDemoCompany.EuPackPlan(Company.Value);
        var other = EstonianDemoCompany.EuPackPlan(new Guid("00000000-0000-0000-0000-0000000000c2"));

        Assert.Equal(plan.PlanId, EstonianDemoCompany.EuPackPlan(Company.Value).PlanId);
        Assert.NotEqual(plan.PlanId, other.PlanId);
        Assert.NotEqual(plan.PlanId, EstonianDemoCompany.Plan(Company.Value, 2026).PlanId);
        Assert.NotEqual(plan.PlanId, EstonianDemoCompany.DemoDataPlan(Company.Value).PlanId);
        var apply = Assert.IsType<ApplyCountryPack>(Assert.Single(plan.Commands));
        Assert.Equal(EuLocalizationModule.PackCode, apply.PackCode);
        Assert.NotEqual(plan.PlanId, apply.CommandId);
        Assert.Equal(apply.CommandId, EstonianDemoCompany.EuPackPlan(Company.Value).Commands[0].CommandId);
        // Decision 15: a derived id is a UUID version 8, which no client can send.
        Assert.Equal(8, plan.PlanId.Version);
    }
}
