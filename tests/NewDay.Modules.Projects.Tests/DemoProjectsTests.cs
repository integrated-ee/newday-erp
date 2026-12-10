using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// Spec services J68: on dev the demo company gets a calendar, two resources, the WIP accounts and posting setup and a
/// time-and-materials project, so a developer can record time and bill at once. Seeded on every start, so its ids are
/// derived from the tenant and the company: a restart is a duplicate that writes nothing.
/// </summary>
public sealed class DemoProjectsTests
{
    private static readonly CommandContext Context = TestContexts.Default;

    private static readonly Guid DemoCompany = Context.Company.Value;

    private static InMemoryKernel Seeded()
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        foreach (var plan in new[] { EstonianDemoCompany.Plan(Context.Tenant, DemoCompany, 2026), EstonianDemoCompany.DemoDataPlan(Context.Tenant, DemoCompany) })
        {
            var result = kernel.Execute(Context, plan);
            Assert.True(result.Committed && result.Succeeded, "Test setup: " + Json(result.Errors));
        }

        return kernel;
    }

    private static T[] States<T>(InMemoryKernel kernel, string category)
        where T : class =>
        [.. kernel.Streams().Where(s => s.Key.Category == category).Select(s => Assert.IsType<T>(s.Value.State))];

    [Fact]
    public void J68_the_demo_projects_plan_sets_up_a_service_company_ready_to_record_time()
    {
        var kernel = Seeded();

        var result = kernel.Execute(Context, EstonianDemoCompany.DemoProjectsPlan(Context.Tenant, DemoCompany));

        Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        var calendar = Calendar(kernel, "STANDARD");
        Assert.NotNull(calendar);
        Assert.Equal((EstonianHolidays.SetCode, 8m), (calendar.HolidaySet, calendar.HoursPerDay));
        Assert.Equal(["Jaan Tamm", "Mari Maasikas"], States<ResourceState>(kernel, ProjectStreams.ResourceCategory).Select(r => r.Name).Order(StringComparer.Ordinal).ToArray());
        var project = Assert.Single(States<ProjectState>(kernel, ProjectStreams.ProjectCategory));
        Assert.Equal((BillingMethod.TimeAndMaterials, EstonianDemoCompany.Customers(DemoCompany)[0].Id), (project.BillingMethod, project.CustomerId));
        var setup = kernel.State<ProjectPostingSetupState>(ProjectStreams.Setup(Context.Company));
        Assert.Equal(("1250", "3050"), (setup?.WipAccount, setup?.WipRevenueAccount));
        Assert.NotNull(kernel.State<AccountState>(FinanceStreams.Account(Context.Company, "1250")));
        Assert.NotNull(kernel.State<AccountState>(FinanceStreams.Account(Context.Company, "3050")));
    }

    [Fact]
    public void J68_running_the_plan_again_is_a_duplicate_that_writes_nothing()
    {
        var kernel = Seeded();
        Assert.True(kernel.Execute(Context, EstonianDemoCompany.DemoProjectsPlan(Context.Tenant, DemoCompany)).Committed);
        var log = kernel.Log.Count;
        var versions = kernel.RecordVersions.Count;

        var again = kernel.Execute(Context, EstonianDemoCompany.DemoProjectsPlan(Context.Tenant, DemoCompany));

        Assert.True(again.Duplicate);
        Assert.Equal((log, versions), (kernel.Log.Count, kernel.RecordVersions.Count));
    }

    [Fact]
    public void J68_the_plans_ids_are_reserved_derived_ids_of_the_tenant()
    {
        var plan = EstonianDemoCompany.DemoProjectsPlan(Context.Tenant, DemoCompany);
        var otherTenant = EstonianDemoCompany.DemoProjectsPlan(new TenantId(Guid.NewGuid()), DemoCompany);

        Assert.True(DerivedIds.IsReserved(plan.PlanId));
        Assert.All(plan.Commands, c => Assert.True(DerivedIds.IsReserved(c.CommandId)));
        Assert.NotEqual(plan.PlanId, otherTenant.PlanId);
        Assert.Equal(plan.PlanId, EstonianDemoCompany.DemoProjectsPlan(Context.Tenant, DemoCompany).PlanId);
    }
}
