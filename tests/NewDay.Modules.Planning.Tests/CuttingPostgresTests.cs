using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.CuttingKit;
using static NewDay.Modules.Planning.Tests.PlanningKit;

namespace NewDay.Modules.Planning.Tests;

/// <summary>
/// MRP61 on PostgreSQL: the same cutting world gives the same plan, cuts, classes and basis on the PostgreSQL kernel as
/// in memory, and keeps the cut properties there. Needs Docker (Testcontainers; every test makes its own database).
/// </summary>
public sealed class CuttingPostgresTests(PlanningPostgres postgres) : IClassFixture<PlanningPostgres>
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

    [Theory]
    [InlineData(7)]
    [InlineData(61)]
    [InlineData(492)]
    public async Task MRP61_a_cutting_world_plans_the_same_on_PostgreSQL_as_in_memory(int seed)
    {
        // [SCENARIO] MRP61: "The replayed and PostgreSQL kernels give the same plan".
        var memoryWorld = CuttingWorld.Generate(seed);
        var memory = CuttingPropertyTests.WorldKernel(memoryWorld);

        await using var pg = await KernelAsync();
        foreach (var command in Givens().Concat(PlanningBase()))
        {
            var result = await pg.ExecuteAsync(Ctx, CommandPlan.Of(command), PlanningKit.Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        }

        var pgWorld = CuttingWorld.Generate(seed);
        await pgWorld.RunAsync(c => pg.ExecuteAsync(Ctx, CommandPlan.Of(c), PlanningKit.Ct));

        var inMemory = await CutPlanAsync(memory, string.Join(',', CuttingPropertyTests.Read));
        var onPostgres = await CutPlanInAsync(ScopeOf(pg), new PlanRequest(Plant, CuttingPropertyTests.Read, AsOf));

        Assert.Equal(inMemory.Basis, onPostgres.Basis);
        Assert.Equal(inMemory.CutWhole(), onPostgres.CutWhole());
        pgWorld.AssertCuts(onPostgres);
    }
}
