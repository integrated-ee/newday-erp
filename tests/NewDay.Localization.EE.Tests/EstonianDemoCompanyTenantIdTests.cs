using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// Spec docs/specs/kernel-ids-audit.md K7, K8 and K11 (#254): the demo seed's plan and command ids are reserved UUID
/// version 8 ids that name the tenant, and a dev database seeded with the tenant-less ids before #254 sees the new
/// plans as duplicates (through <see cref="CommandPlan.LegacyId"/>), so a restart writes nothing.
/// </summary>
public sealed class EstonianDemoCompanyTenantIdTests
{
    private static readonly TenantId T1 = TestContexts.Default.Tenant;
    private static readonly TenantId T2 = new(new Guid("00000000-0000-0000-0000-0000000000a2"));
    private static readonly Guid Company = TestContexts.Default.Company.Value;
    private static readonly Guid OtherCompany = new("00000000-0000-0000-0000-0000000000c2");

    private static string Json(object? value) => KernelJson.Canonical(value);

    private static InMemoryKernel NewKernel() =>
        new(new FinanceModule(), new SalesModule(), new EuLocalizationModule(), new EstonianLocalizationModule());

    /// <summary>Every demo plan of a tenant and company, by name, with its tenant-less (pre-#254) form.</summary>
    private static (string Name, CommandPlan Plan, CommandPlan Legacy)[] Plans(TenantId tenant, Guid company) =>
    [
        ("Plan", EstonianDemoCompany.Plan(tenant, company, 2026), EstonianDemoCompany.Plan(company, 2026)),
        ("OpenYearPlan", EstonianDemoCompany.OpenYearPlan(tenant, company, 2027), EstonianDemoCompany.OpenYearPlan(company, 2027)),
        ("DemoDataPlan", EstonianDemoCompany.DemoDataPlan(tenant, company), EstonianDemoCompany.DemoDataPlan(company)),
        ("EuPackPlan", EstonianDemoCompany.EuPackPlan(tenant, company), EstonianDemoCompany.EuPackPlan(company)),
        ("DemoVendorsPlan", EstonianDemoCompany.DemoVendorsPlan(tenant, company), EstonianDemoCompany.DemoVendorsPlan(company)),
        ("CurrentPackPlan", EstonianDemoCompany.CurrentPackPlan(tenant, company), EstonianDemoCompany.CurrentPackPlan(company)),
        .. EstonianDemoCompany.DemoTreatmentsPlans(tenant, company).Select((plan, i) =>
            ($"DemoTreatmentsPlans[{i}]", plan, EstonianDemoCompany.DemoTreatmentsPlans(company)[i])),
    ];

    private static Guid[] Ids(CommandPlan plan) => [plan.PlanId, .. plan.Commands.Select(c => c.CommandId)];

    [Fact]
    public void K7_every_demo_plan_and_command_id_is_a_deterministic_version_8_id()
    {
        // [SCENARIO] K7: deterministic (a restart builds the same plan), version 8 (reserved: no client can claim it).
        var first = Plans(T1, Company);
        var again = Plans(T1, Company);

        for (var i = 0; i < first.Length; i++)
        {
            Assert.Equal(Ids(first[i].Plan), Ids(again[i].Plan));
            Assert.Equal(Json(first[i].Plan.Commands.ToArray()), Json(again[i].Plan.Commands.ToArray()));
            Assert.All(Ids(first[i].Plan), id => Assert.True(id.Version == 8, $"{first[i].Name}: {id} is version {id.Version}."));
        }
    }

    [Fact]
    public void K7_the_ids_differ_between_tenants_companies_and_plans()
    {
        // [SCENARIO] K7 / #254: two tenants seeding the same company GUID get disjoint ids, so neither can block the
        // other with kernel.command-id-reused. Every id of every plan is distinct across tenants and companies.
        var all = new[] { (T1, Company), (T2, Company), (T1, OtherCompany) }
            .SelectMany(x => Plans(x.Item1, x.Item2))
            .SelectMany(p => p.Plan.Commands.Select(c => c.CommandId).Prepend(p.Plan.PlanId).Distinct())
            .ToArray();

        Assert.Equal(all.Length, all.Distinct().Count());
    }

    [Fact]
    public void K7_the_new_ids_are_not_the_legacy_ids_and_each_plan_names_its_legacy_plan()
    {
        // [SCENARIO] K7 + the compatibility rule: each tenant plan's LegacyId is the PlanId the same plan had before
        // #254 (the tenant-less builder), and none of its own ids is a legacy id.
        foreach (var (name, plan, legacy) in Plans(T1, Company))
        {
            Assert.True(plan.LegacyId == legacy.PlanId, $"{name}: LegacyId {plan.LegacyId} should be {legacy.PlanId}.");
            Assert.Empty(Ids(plan).Intersect(Ids(legacy)));
        }
    }

    [Fact]
    public void K7_demo_record_ids_do_not_change()
    {
        // Open question 3: the demo customers' ids key streams inside the tenant's own database; changing them would
        // seed a second set of customers into every existing dev database. The tenant plan creates the same records.
        var tenantPlan = EstonianDemoCompany.DemoDataPlan(T2, Company);
        var created = tenantPlan.Commands.OfType<CreateCustomer>().Select(c => c.CustomerId).ToArray();

        Assert.Equal(EstonianDemoCompany.Customers(Company).Select(c => c.Id).ToArray(), created);
    }

    [Fact]
    public void K8_the_tenant_demo_plan_commits_under_its_own_id_and_a_second_run_is_a_duplicate()
    {
        // [SCENARIO] K8: a fresh tenant database.
        var kernel = NewKernel();
        var plan = EstonianDemoCompany.Plan(T1, Company, 2026);

        var first = kernel.Execute(TestContexts.Default, plan);
        Assert.True(first.Committed && first.Succeeded, Json(first.Errors));
        Assert.Equal(plan.PlanId, first.PlanId);
        Assert.All(kernel.Audit, a => Assert.Equal(plan.PlanId, a.PlanId));
        var logLength = kernel.Log.Count;

        var again = kernel.Execute(TestContexts.Default, EstonianDemoCompany.Plan(T1, Company, 2026));

        Assert.True(again.Duplicate);
        Assert.Equal(logLength, kernel.Log.Count);
    }

    [Fact]
    public void K11_a_dev_database_seeded_before_254_sees_the_tenant_plans_as_duplicates()
    {
        // [SCENARIO] K11: the company and demo data were seeded with the tenant-less ids. On the next start the seed
        // submits the tenant plans; they must be duplicates (not "company.exists" refusals, and no second customers).
        var kernel = NewKernel();
        var oldCompany = kernel.Execute(TestContexts.Default, EstonianDemoCompany.Plan(Company, 2026));
        var oldData = kernel.Execute(TestContexts.Default, EstonianDemoCompany.DemoDataPlan(Company));
        Assert.True(oldCompany.Committed && oldData.Committed, "Test setup: the pre-#254 seed must commit.");
        var logLength = kernel.Log.Count;
        var auditLength = kernel.Audit.Count;

        var company = kernel.Execute(TestContexts.Default, EstonianDemoCompany.Plan(T1, Company, 2026));
        var data = kernel.Execute(TestContexts.Default, EstonianDemoCompany.DemoDataPlan(T1, Company));

        foreach (var (result, old) in new[] { (company, oldCompany), (data, oldData) })
        {
            Assert.True(result.Committed && result.Duplicate, Json(result.Errors));
            Assert.Equal(old.PlanId, result.PlanId);
            Assert.Equal(old.Steps.Select(s => s.Command.CommandId), result.Steps.Select(s => s.Command.CommandId));
        }

        Assert.Equal(logLength, kernel.Log.Count);
        Assert.Equal(auditLength, kernel.Audit.Count);
    }
}
