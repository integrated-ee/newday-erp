using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Spec docs/specs/kernel-ids-audit.md K5 and K6 (#254) with every module that derives ids on company setup (finance's
/// periods and pack steps, payments' pack step): two tenants with the same company GUID and even the same client
/// command ids both create the company and apply the pack, and every id the modules derived names its tenant. Each
/// tenant has its own database (PostgreSQL) or kernel (in memory), as in production (a database holds one tenant).
/// Needs Docker for the PostgreSQL half.
/// </summary>
public sealed class TenantDerivedIdTests(PaymentsPostgres postgres) : IClassFixture<PaymentsPostgres>
{
    private static readonly TenantId T1 = new(new Guid("00000000-0000-0000-0000-0000000000a1"));
    private static readonly TenantId T2 = new(new Guid("00000000-0000-0000-0000-0000000000a2"));

    // The same client ids in both tenants: a client may well reuse them, and only derived ids may differ.
    private static readonly Guid CreateCmd = new("7e2a0000-0000-4000-8000-000000000001");
    private static readonly Guid PackCmd = new("7e2a0000-0000-4000-8000-000000000002");

    private static CommandContext In(TenantId tenant) => TestContexts.Default with { Tenant = tenant };

    /// <summary>Creates the company and applies the Estonian pack; returns every committed command id, client ones included.</summary>
    private static async Task<IReadOnlyList<Guid>> SetUpAsync(IKernel kernel, TenantId tenant)
    {
        var ids = new List<Guid>();
        foreach (var command in new Command[] { NewCompany(CreateCmd), ApplyPack(PackCmd) })
        {
            var result = await kernel.ExecuteAsync(In(tenant), CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} in {tenant} must commit, but got {KernelJson.Canonical(result.Errors)}");
            ids.AddRange(result.Steps.Select(s => s.Command.CommandId));
        }

        return ids;
    }

    private static void AssertTenantScoped(IReadOnlyList<Guid> first, IReadOnlyList<Guid> second)
    {
        Guid[] client = [CreateCmd, PackCmd];
        var derived1 = first.Except(client).ToArray();
        var derived2 = second.Except(client).ToArray();

        // 12 periods plus the pack's steps (finance's records and payments' payment setup).
        Assert.True(derived1.Length > 12, $"Expected derived step ids, got {derived1.Length}.");
        Assert.Equal(derived1.Length, derived2.Length);
        Assert.All(derived1.Concat(derived2), id => Assert.Equal(8, id.Version));
        Assert.Empty(derived1.Intersect(derived2));

        // K5: the ids are the ones the module helpers give for each tenant.
        foreach (var (tenant, derived) in new[] { (T1, derived1), (T2, derived2) })
        {
            var months = Enumerable.Range(1, 12).Select(m => FiscalYears.OpenPeriodCommandId(tenant, Company, new DateOnly(2026, m, 1)));
            Assert.Superset(months.ToHashSet(), derived.ToHashSet());
            Assert.Contains(SetupPacks.StepCommandId(tenant, Company, EstonianLocalizationModule.PackCode, EstonianSetup.Version, "payment-setup"), derived);
        }
    }

    [Fact]
    public async Task K6_two_tenants_with_the_same_company_guid_both_set_up_the_company_in_memory()
    {
        // [SCENARIO] K5, K6 on the in-memory kernel.
        var first = await SetUpAsync(new InMemoryKernel(AllModules()), T1);
        var second = await SetUpAsync(new InMemoryKernel(AllModules()), T2);

        AssertTenantScoped(first, second);
    }

    [Fact]
    public async Task K6_two_tenants_with_the_same_company_guid_both_set_up_the_company_on_postgres()
    {
        // [SCENARIO] K5, K6 on PostgreSQL: one database per tenant; both kernels must derive the same ids.
        await using var pg1 = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions(), Ct);
        await using var pg2 = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions(), Ct);

        var first = await SetUpAsync(pg1, T1);
        var second = await SetUpAsync(pg2, T2);

        AssertTenantScoped(first, second);
        Assert.Equal(first, await SetUpAsyncInMemory(T1));

        // The audit of each tenant has the derived ids of that tenant only.
        var audited = await pg1.FindAuditAsync(T1, [.. first], Ct);
        Assert.Equal(first.Count, audited.Count);
        Assert.Empty(await pg1.FindAuditAsync(T1, [.. second.Except([CreateCmd, PackCmd])], Ct));
    }

    private static Task<IReadOnlyList<Guid>> SetUpAsyncInMemory(TenantId tenant) => SetUpAsync(new InMemoryKernel(AllModules()), tenant);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
}
