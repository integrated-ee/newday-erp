using System.Globalization;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// Spec docs/specs/kernel-ids-audit.md K4 and K5 (#254): the fiscal-year <c>period.open</c> ids and the pack step ids
/// are reserved UUID version 8 ids that name the tenant the company is created in.
/// </summary>
public sealed class FiscalYearPeriodIdTests
{
    private static readonly TenantId T1 = new(new Guid("00000000-0000-0000-0000-0000000000a1"));
    private static readonly TenantId T2 = new(new Guid("00000000-0000-0000-0000-0000000000a2"));

    [Fact]
    public void K4_the_period_id_is_the_shared_derived_id_of_tenant_company_and_start()
    {
        // [SCENARIO] K4.
        var start = new DateOnly(2026, 11, 1);

        Assert.Equal(
            DerivedIds.For(T1, "fiscal-year-period", Company.Value.ToString("D"), "2026-11-01"),
            FiscalYears.OpenPeriodCommandId(T1, Company, start));
        Assert.Equal(8, FiscalYears.OpenPeriodCommandId(T1, Company, start).Version);
    }

    [Fact]
    public void K4_period_ids_are_injective_over_tenant_company_and_start()
    {
        // Invariant "derived ids are injective": two (tenant, company, start) triples share an id only when equal.
        var triple = Gen.Select(Gen.OneOf(Gen.Const(T1), Gen.Const(T2)), Gen.OneOf(Gen.Const(Company.Value), Gen.Guid), Gen.Int[0, 400]);
        Gen.Select(triple, triple).Sample(p =>
        {
            var (a, b) = p;
            var idA = FiscalYears.OpenPeriodCommandId(a.Item1, new CompanyId(a.Item2), new DateOnly(2026, 1, 1).AddMonths(a.Item3));
            var idB = FiscalYears.OpenPeriodCommandId(b.Item1, new CompanyId(b.Item2), new DateOnly(2026, 1, 1).AddMonths(b.Item3));
            Assert.Equal(a == b, idA == idB);
        });
    }

    [Theory]
    [InlineData("00000000-0000-0000-0000-0000000000a1")]
    [InlineData("00000000-0000-0000-0000-0000000000a2")]
    public void K5_creating_a_company_opens_its_months_under_ids_of_the_creating_tenant(string tenant)
    {
        // [SCENARIO] K5: company.create in the company's own context opens twelve months in the same plan; each
        // period.open step is committed (and audited) under OpenPeriodCommandId(tenant, company, month start). A
        // handler that ignored the context's tenant would give both tenants the same ids.
        var tenantId = new TenantId(Guid.Parse(tenant, CultureInfo.InvariantCulture));
        var context = TestContexts.Default with { Tenant = tenantId };
        var kernel = new InMemoryKernel(new FinanceModule(), new MadeUpCountries());

        var result = kernel.Execute(context, CommandPlan.Of(NewCompany()));

        Assert.True(result.Committed, KernelJson.Canonical(result.Errors));
        var expected = Enumerable.Range(1, 12).Select(m => FiscalYears.OpenPeriodCommandId(tenantId, Company, new DateOnly(2026, m, 1))).ToArray();
        var opened = kernel.Audit.Where(a => a.CommandName == "period.open").Select(a => a.CommandId).ToArray();
        Assert.Equal(expected, opened);
        Assert.All(kernel.Audit.Where(a => a.CommandName == "period.open"), a => Assert.Equal(tenantId, a.Tenant));
    }
}
