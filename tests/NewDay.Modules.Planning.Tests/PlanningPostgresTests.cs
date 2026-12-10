using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.Expected;
using static NewDay.Modules.Planning.Tests.PlanningHistory;
using static NewDay.Modules.Planning.Tests.PlanningKit;

namespace NewDay.Modules.Planning.Tests;

/// <summary>A PostgreSQL 17 container for the planning tests (Testcontainers; every test makes its own database).</summary>
public sealed class PlanningPostgres : PostgresFixture, IAsyncLifetime;

/// <summary>
/// MRP42 on PostgreSQL: the same history gives the same plan, proposals and basis on the PostgreSQL kernel as in memory
/// and on its replay; and MRP10 itself. Needs Docker.
/// </summary>
public sealed class PlanningPostgresTests(PlanningPostgres postgres) : IClassFixture<PlanningPostgres>
{
    private static readonly CommandContext Ctx = TestContexts.Default;

    private async Task<PostgresKernel> KernelAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        return await PostgresKernel.CreateAsync(database, PlanningKit.Modules(), new PostgresKernelOptions { Time = new FixedClock(ClockNow) }, PlanningKit.Ct);
    }

    private static ReadScope ScopeOf(PostgresKernel pg) =>
        new(Ctx.Tenant, Ctx.Company, pg, pg.ReadModels, new ExplainService(pg.Catalog, pg))
        {
            Committed = pg,
            Today = AsOf,
        };

    private static async Task<ExecutionResult> OkAsync(PostgresKernel pg, Command command)
    {
        var result = await pg.ExecuteAsync(Ctx, CommandPlan.Of(command), PlanningKit.Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        return result;
    }

    [Theory]
    [InlineData(11)]
    [InlineData(2027)]
    [InlineData(492)]
    public async Task MRP42_a_history_plans_the_same_on_PostgreSQL_as_in_memory(int seed)
    {
        // [SCENARIO] MRP42: live, replayed and PostgreSQL kernels give identical rows, proposals and basis.
        var memory = PlanningPropertyTests.HistoryKernel(seed, out var model);
        await using var pg = await KernelAsync();
        foreach (var command in Givens().Concat(PlanningBase()).Concat(HistoryMasterData()))
        {
            await OkAsync(pg, command);
        }

        var pgModel = await RunAsync(seed, c => pg.ExecuteAsync(Ctx, CommandPlan.Of(c), PlanningKit.Ct));
        Assert.Equal((model.Committed, model.Refused), (pgModel.Committed, pgModel.Refused));

        foreach (var items in PlanningPropertyTests.Reads)
        {
            var inMemory = await PlanAsync(memory, string.Join(',', items));
            var onPostgres = await PlanInAsync(ScopeOf(pg), new PlanRequest(Plant, items, AsOf));
            Assert.Equal(inMemory.Basis, onPostgres.Basis);
            Assert.Equal(inMemory.Whole(), onPostgres.Whole());
            PlanningPropertyTests.AssertWithinSupply(onPostgres, pgModel);
        }
    }
}
