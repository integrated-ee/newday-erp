using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>A throwaway PostgreSQL 17 server for this class (Testcontainers; needs Docker).</summary>
public sealed class CountryPackPostgres : PostgresFixture, IAsyncLifetime;

/// <summary>
/// The review of PR #457 (ADR 0032 consequences, plan limit 250): <see cref="CountryPackApplyTests"/>' maximum-size pack,
/// on the PostgreSQL kernel with its default options. A pack of <see cref="SetupPacks.MaxSteps"/> (249) steps plus the
/// apply command is exactly one plan of <see cref="CommandPlan.DefaultMaxSteps"/> and commits; one more step is refused.
/// </summary>
public sealed class CountryPackPostgresSizeTests(CountryPackPostgres postgres) : IClassFixture<CountryPackPostgres>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<PostgresKernel> KernelAsync(int packSteps)
    {
        var kernel = await PostgresKernel.CreateAsync(
            await postgres.CreateDatabaseAsync(), [new FinanceModule(), new MadeUpCountries(), new TestPackModule(TestPacks.Accounts(packSteps))], new PostgresKernelOptions(), Ct);
        var company = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(NewCompany()), Ct);
        Assert.True(company.Committed, Json(company.Errors));
        return kernel;
    }

    [Fact]
    public async Task A_249_step_pack_applies_on_postgres_in_one_plan_of_250_steps()
    {
        Assert.Equal(249, SetupPacks.MaxSteps);
        await using var kernel = await KernelAsync(SetupPacks.MaxSteps);

        var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(new ApplyCountryPack(Id(), TestPacks.LargeCode)), Ct);

        Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        Assert.Equal(CommandPlan.DefaultMaxSteps, result.Steps.Count);
        foreach (var no in new[] { "1000", "1124", "1248" })
        {
            var account = (await kernel.GetStateAsync(TestContexts.Default.Tenant, FinanceStreams.Account(Company, no), Ct))?.State as AccountState;
            Assert.NotNull(account);
        }

        Assert.Null(await kernel.GetStateAsync(TestContexts.Default.Tenant, FinanceStreams.Account(Company, "1249"), Ct));
    }

    [Fact]
    public async Task A_250_step_pack_is_refused_on_postgres_and_writes_nothing()
    {
        await using var kernel = await KernelAsync(SetupPacks.MaxSteps + 1);
        var before = (await kernel.ReadLogAsync(Ct)).Count;

        var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(new ApplyCountryPack(Id(), TestPacks.LargeCode)), Ct);

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => (e.Code, e.Field) == ("countrypack.too-large", "packCode"));
        Assert.Equal(before, (await kernel.ReadLogAsync(Ct)).Count);
    }
}
