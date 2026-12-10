using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Tests.Toy.ToyModule;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec kernel-ids-audit K9 (#254 review M1): a legacy id names a plan of the submitting tenant and company only. A plan
/// committed under the same id by another tenant or company is not a predecessor, so the new plan runs. Both kernels.
/// </summary>
public abstract class LegacyIdScopeScenarios(IKernelFactory factory)
{
    private static Guid Id() => Guid.NewGuid();

    [Theory]
    [InlineData("tenant")]
    [InlineData("company")]
    public async Task A_legacy_id_committed_in_another_tenant_or_company_is_not_a_duplicate(string other)
    {
        await using var kernel = await factory.StartAsync(new ToyModule());
        var legacyId = Id();
        var p = new CommandPlan(legacyId, [new OpenAccount(Id(), "A", "Alice")]);
        var first = await kernel.Kernel.ExecuteAsync(Ctx, p, Ct);
        Assert.True(first.Committed, "Test setup: the legacy plan commits in the default tenant and company.");
        var elsewhere = other == "tenant"
            ? Ctx with { Tenant = new TenantId(Guid.NewGuid()) }
            : Ctx with { Company = new CompanyId(Guid.NewGuid()) };
        var q = new CommandPlan(Id(), [new OpenAccount(Id(), "B", "Bob")]) { LegacyId = legacyId };

        var result = await kernel.Kernel.ExecuteAsync(elsewhere, q, Ct);

        Assert.True(result.Committed && !result.Duplicate, KernelJson.Canonical(result.Errors));
        Assert.Equal(q.PlanId, result.PlanId);
        Assert.Equal(q.Commands[0].CommandId, Assert.Single(result.Steps).Command.CommandId);
    }

    [Fact]
    public async Task A_legacy_id_committed_in_the_same_tenant_and_company_is_a_duplicate()
    {
        await using var kernel = await factory.StartAsync(new ToyModule());
        var legacyId = Id();
        await kernel.Kernel.ExecuteAsync(Ctx, new CommandPlan(legacyId, [new OpenAccount(Id(), "A", "Alice")]), Ct);
        var q = new CommandPlan(Id(), [new OpenAccount(Id(), "A", "Alice")]) { LegacyId = legacyId };

        var result = await kernel.Kernel.ExecuteAsync(Ctx, q, Ct);

        Assert.True(result.Committed && result.Duplicate, KernelJson.Canonical(result.Errors));
        Assert.Equal(legacyId, result.PlanId);
        Assert.NotNull(await kernel.StateAsync<ToyAccount>(Account("A")));
    }
}

public sealed class InMemoryLegacyIdScopeScenarios() : LegacyIdScopeScenarios(new InMemoryKernelFactory());

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresLegacyIdScopeScenarios(PostgresServer server) : LegacyIdScopeScenarios(new PostgresKernelFactory(server));
