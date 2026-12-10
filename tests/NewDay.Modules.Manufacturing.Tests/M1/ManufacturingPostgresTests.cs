using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>One PostgreSQL 17 container for the manufacturing tests; every test makes its own database.</summary>
public sealed class ManufacturingPostgres : PostgresFixture, IAsyncLifetime;

/// <summary>
/// The M1 flow on PostgreSQL (Testcontainers): the givens (books, master data, STD-2026 rolled and activated), G-STOCK and a
/// standard revaluation (MF36), with replay rebuilding the same state; and two concurrent activations of one version, of
/// which exactly one commits and the other is refused with the typed <c>standard-cost.already-active</c>, drawing no
/// number (gapless SV). The concurrency rows of §16 (MF160–MF165) need production orders and are M2. Needs Docker.
/// </summary>
public sealed class ManufacturingPostgresTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private static readonly CommandContext Ctx = TestContexts.Default;

    private async Task<PostgresKernel> KernelAsync(params Command[] more)
    {
        var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), TestModules(), new PostgresKernelOptions(), Ct);
        foreach (var command in Givens().Concat(more))
        {
            await OkAsync(pg, command);
        }

        return pg;
    }

    private static async Task<ExecutionResult> OkAsync(PostgresKernel pg, Command command)
    {
        var result = await pg.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        return result;
    }

    private static string Canonical(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) =>
        Json(streams.OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => new { stream = s.Key.ToString(), snapshot = s.Value }));

    private static async Task<T?> StateAsync<T>(PostgresKernel pg, StreamId stream)
        where T : class => (await pg.GetStateAsync(Ctx.Tenant, stream, Ct))?.State as T;

    [Fact]
    public async Task The_M1_flow_commits_on_PostgreSQL_and_replay_rebuilds_the_same_state()
    {
        await using var pg = await KernelAsync([.. GStock(), .. GMo1StandIn(), CostVersion(Std2027, Dec(1)), Set(Std2027, B, 4.20m)]);

        var table = (await StateAsync<StandardCostState>(pg, StandardCostStreams.StandardCost(Company, T)))!;
        Assert.Equal(Std2026, table.ActiveVersion);
        Assert.Equal(67.470000m, Assert.Single(table.Entries, e => e.VersionCode == Std2026).Elements.Total);

        var result = await OkAsync(pg, Activate(B, Std2027, Dec(1)));

        Assert.Equal("SV-1", Assert.Single(result.Numbers, n => n.Series == SvSeries).Value);
        var stock = (await StateAsync<StockState>(pg, InventoryStreams.Stock(Company, B, Plant)))!;
        Assert.Equal((58m, 243.60m), (stock.Quantity, stock.Value));
        var lines = (await pg.ReadJournalAsync(Ct)).Where(e => e.Entry.DocumentNo == "SV-1").SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null).ToArray();
        Assert.Equal(11.60m, lines.Where(l => l.Account == InventoryAccount).Sum(l => l.Amount.Amount));
        Assert.Equal(-11.60m, lines.Where(l => l.Account == Revaluation).Sum(l => l.Amount.Amount));

        Assert.Equal(Canonical(await pg.StreamsAsync(Ct)), Canonical(await pg.ReplayAsync(Ct)));
    }

    [Fact]
    public async Task Two_concurrent_activations_of_one_version_exactly_one_commits_and_the_other_gets_a_typed_refusal()
    {
        await using var pg = await KernelAsync([.. GStock(), CostVersion(Std2027, Dec(1)), Set(Std2027, B, 4.20m)]);

        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(() => pg.ExecuteAsync(Ctx, CommandPlan.Of(Activate(B, Std2027, Dec(1))), Ct), Ct)));

        var winner = Assert.Single(results, r => r.Committed);
        var loser = Assert.Single(results, r => !r.Committed);
        Assert.Equal("SV-1", Assert.Single(winner.Numbers).Value);
        Assert.Contains(loser.Errors, e => e.Code == "standard-cost.already-active");
        Assert.All(loser.Errors, e => Assert.False(e.Code.StartsWith("kernel.", StringComparison.Ordinal), $"A loser must get a typed refusal, not {e.Code}."));
        Assert.Empty(loser.Numbers);
        Assert.Equal(1L, await pg.LastSequenceAsync(Company, SvSeries, Ct));
        var stock = (await StateAsync<StockState>(pg, InventoryStreams.Stock(Company, B, Plant)))!;
        Assert.Equal((100m, 420.00m), (stock.Quantity, stock.Value));
    }
}
