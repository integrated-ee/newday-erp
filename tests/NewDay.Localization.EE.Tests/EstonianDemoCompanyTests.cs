using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// The local-development demo company: one plan that creates "Demo OÜ", opens its first fiscal year
/// and applies the Estonian pack. It is seeded on every start, so it must be complete, fit in one plan,
/// and be safe to run again.
/// </summary>
public sealed class EstonianDemoCompanyTests
{
    private static readonly CompanyId Company = TestContexts.Default.Company;

    private static InMemoryKernel NewKernel() =>
        new(new FinanceModule(), new EuLocalizationModule(), new EstonianLocalizationModule());

    private static string Json(object? value) => KernelJson.Canonical(value);

    [Fact]
    public void The_demo_plan_sets_up_a_complete_company_in_one_plan()
    {
        var plan = EstonianDemoCompany.Plan(Company.Value, 2026);

        var result = Scenario.For(new FinanceModule(), new EuLocalizationModule(), new EstonianLocalizationModule())
            .As(TestContexts.Default)
            .When(plan);

        // The kernel refuses plans over CommandPlan.DefaultMaxSteps (250) steps, reactor follow-ups included.
        Assert.True(result.Executed.Committed);
        Assert.InRange(result.Simulated.Steps.Count, 1, CommandPlan.DefaultMaxSteps);

        var company = result.Kernel.State<CompanyState>(FinanceStreams.Company(Company));
        Assert.NotNull(company);
        Assert.Equal(EstonianDemoCompany.Name, company.Name);
        Assert.Equal("Demo OÜ", company.Name);
        Assert.Equal("EE", company.Country);
        Assert.Equal(new DateOnly(2026, 1, 1), company.FiscalYearStart);

        // Run in the company's own context, so the fiscal year's twelve months are open in the kernel.
        AccountingPeriod[] months =
        [
            .. Enumerable.Range(1, 12).Select(m => new AccountingPeriod(
                new DateOnly(2026, m, 1),
                new DateOnly(2026, m, DateTime.DaysInMonth(2026, m)),
                PeriodStatus.Open,
                [])),
        ];
        Assert.Equal(Json(new PeriodCalendar(months)), Json(result.Kernel.State<PeriodCalendar>(Periods.Calendar(Company))));

        result.ThenState(FinanceStreams.SetupPack(Company, EstonianLocalizationModule.PackCode), new AppliedSetupPackState(EstonianLocalizationModule.PackCode, EstonianSetup.Version));
        Assert.NotNull(result.Kernel.State<NumberSeriesState>(NumberSeries.Definition(Company, EstonianNumberSeries.SalesInvoice)));
    }

    [Fact]
    public void The_demo_plan_is_the_same_for_the_same_company_and_year()
    {
        // Derived ids make a second seed in the same year a recognised duplicate instead of a second company.
        var first = EstonianDemoCompany.Plan(Company.Value, 2026);
        var again = EstonianDemoCompany.Plan(Company.Value, 2026);

        Assert.Equal(first.PlanId, again.PlanId);
        Assert.Equal(first.Commands.Select(c => c.CommandId), again.Commands.Select(c => c.CommandId));
        Assert.Equal(Json(first.Commands.ToArray()), Json(again.Commands.ToArray()));
    }

    [Fact]
    public void Another_year_or_company_gets_other_ids()
    {
        var plan2026 = EstonianDemoCompany.Plan(Company.Value, 2026);
        var plan2027 = EstonianDemoCompany.Plan(Company.Value, 2027);
        var otherCompany = EstonianDemoCompany.Plan(new Guid("00000000-0000-0000-0000-0000000000c2"), 2026);
        var ids2026 = plan2026.Commands.Select(c => c.CommandId).ToHashSet();

        Assert.NotEqual(plan2026.PlanId, plan2027.PlanId);
        Assert.NotEqual(plan2026.PlanId, otherCompany.PlanId);
        Assert.DoesNotContain(plan2027.Commands, c => ids2026.Contains(c.CommandId));
        Assert.DoesNotContain(otherCompany.Commands, c => ids2026.Contains(c.CommandId));
    }

    [Fact]
    public void Seeding_again_in_the_same_year_is_a_duplicate_of_the_first_seed()
    {
        var kernel = NewKernel();
        Assert.True(kernel.Execute(TestContexts.Default, EstonianDemoCompany.Plan(Company.Value, 2026)).Committed);
        var logLength = kernel.Log.Count;

        var again = kernel.Execute(TestContexts.Default, EstonianDemoCompany.Plan(Company.Value, 2026));

        Assert.True(again.Duplicate);
        Assert.Equal(logLength, kernel.Log.Count);
    }

    [Fact]
    public void Seeding_in_a_later_year_is_refused_because_the_company_exists()
    {
        var kernel = NewKernel();
        Assert.True(kernel.Execute(TestContexts.Default, EstonianDemoCompany.Plan(Company.Value, 2026)).Committed);
        var logLength = kernel.Log.Count;

        var later = kernel.Execute(TestContexts.Default, EstonianDemoCompany.Plan(Company.Value, 2027));

        Assert.False(later.Committed);
        Assert.Contains(later.Errors, e => e.Code == "company.exists");
        Assert.Equal(logLength, kernel.Log.Count);
    }

    // --- OpenYearPlan: a dev database that outlives the year it was seeded in ------------------

    private static InMemoryKernel SeededIn2026()
    {
        var kernel = NewKernel();
        Assert.True(kernel.Execute(TestContexts.Default, EstonianDemoCompany.Plan(Company.Value, 2026)).Committed);
        return kernel;
    }

    private static AccountingPeriod[] OpenMonths(params int[] years) =>
    [
        .. years.SelectMany(y => Enumerable.Range(1, 12).Select(m => new AccountingPeriod(
            new DateOnly(y, m, 1),
            new DateOnly(y, m, DateTime.DaysInMonth(y, m)),
            PeriodStatus.Open,
            []))),
    ];

    [Fact]
    public void The_open_year_plan_id_is_derived_from_company_and_year()
    {
        var first = EstonianDemoCompany.OpenYearPlan(Company.Value, 2027);
        var again = EstonianDemoCompany.OpenYearPlan(Company.Value, 2027);

        Assert.Equal(first.PlanId, again.PlanId);
        Assert.Equal(first.Commands.Select(c => c.CommandId), again.Commands.Select(c => c.CommandId));
        Assert.NotEqual(first.PlanId, EstonianDemoCompany.OpenYearPlan(Company.Value, 2028).PlanId);
        Assert.NotEqual(first.PlanId, EstonianDemoCompany.OpenYearPlan(new Guid("00000000-0000-0000-0000-0000000000c2"), 2027).PlanId);
        Assert.NotEqual(first.PlanId, EstonianDemoCompany.Plan(Company.Value, 2027).PlanId);
    }

    [Fact]
    public void Opening_the_next_year_of_the_demo_company_opens_its_twelve_months()
    {
        var kernel = SeededIn2026();
        var plan = EstonianDemoCompany.OpenYearPlan(Company.Value, 2027);

        var simulated = kernel.Simulate(TestContexts.Default, plan);
        var executed = kernel.Execute(TestContexts.Default, plan);

        Assert.True(simulated.Succeeded);
        Assert.True(executed.Committed);
        Assert.Equal(Json(simulated.Steps.Select(s => s.Command).ToArray()), Json(executed.Steps.Select(s => s.Command).ToArray()));
        Assert.Equal(Json(new PeriodCalendar(OpenMonths(2026, 2027))), Json(kernel.State<PeriodCalendar>(Periods.Calendar(Company))));
    }

    [Fact]
    public void Skipping_a_year_is_refused_as_a_gap()
    {
        var kernel = SeededIn2026();
        var logLength = kernel.Log.Count;

        var result = kernel.Execute(TestContexts.Default, EstonianDemoCompany.OpenYearPlan(Company.Value, 2028));

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == "company.fiscal-year-gap");
        Assert.Equal(logLength, kernel.Log.Count);
    }

    [Fact]
    public void Opening_the_seeded_year_again_is_refused_as_an_overlap()
    {
        var kernel = SeededIn2026();
        var logLength = kernel.Log.Count;

        var result = kernel.Execute(TestContexts.Default, EstonianDemoCompany.OpenYearPlan(Company.Value, 2026));

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == "company.fiscal-year-overlaps");
        Assert.Equal(logLength, kernel.Log.Count);
    }
}
