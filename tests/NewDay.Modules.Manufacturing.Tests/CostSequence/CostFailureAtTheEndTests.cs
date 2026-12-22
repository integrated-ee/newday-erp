using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using Npgsql;
using static NewDay.Modules.Manufacturing.Tests.LateNotice.LateNoticeKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.CostSequence;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, erratum of 22 Dec 2026 "Every worker's lease" (#906), WL15: when an order fails just as the
/// hosted production costing has to end, the other orders of its event had no turn, and the event is not lost. The service runs in
/// a generic host on PostgreSQL, as in <see cref="CostFailurePostgresTests"/>. Needs Docker. Written with the code.
/// </summary>
public sealed class CostFailureAtTheEndTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private static readonly CommandContext Ctx = TestContexts.Default;

    private static readonly string[] Orders = [Mo1, "MO-2", "MO-3"];

    [Fact]
    public async Task WL15_an_order_that_fails_as_the_server_stops_leaves_its_event_to_the_next_server()
    {
        // [SCENARIO] WL15: the events of three orders were missed. November closes softly, which tries all three, and MO-1 fails on a
        // bug just as the server stops. A lost lease cancels the same token.
        var database = await postgres.CreateDatabaseAsync();
        var first = new HeldAt(Mo1);
        await using (var kernel = await PostgresKernel.CreateAsync(database, [.. TestModules(), first], new PostgresKernelOptions(), Ct))
        {
            await PendingAsync(kernel, database);
            using var host = Host(kernel, database);
            await host.StartAsync(Ct);
            await OkAsync(kernel, new SoftClosePeriod(Id(), Nov1, ["production.adjust-cost"]));
            await first.Reached.WaitAsync(TimeSpan.FromSeconds(60), Ct);

            // The call cancels the service's work before it returns, and its task ends with the service.
            var stopped = Assert.Single(host.Services.GetServices<IHostedService>()).StopAsync(Ct);
            first.LetGo();
            await stopped;
            var costed = await PositionsAsync(kernel);
            Assert.Equal([0L, 0L, 0L], costed);
            await host.StopAsync(Ct);
        }

        await using var next = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions(), Ct);
        using var other = Host(next, database);
        await other.StartAsync(Ct);
        try
        {
            for (var until = DateTimeOffset.UtcNow.AddSeconds(60); (await PositionsAsync(next)).Any(p => p == 0); await Task.Delay(50, Ct))
            {
                Assert.True(DateTimeOffset.UtcNow < until, $"The next server did not get the event within 60 s: {string.Join(", ", await PositionsAsync(next))}.");
            }
        }
        finally
        {
            await other.StopAsync(Ct);
        }
    }

    /// <summary>Three released orders with hours that are not costed; the production costing subscriber has passed all their events.</summary>
    private static async Task PendingAsync(PostgresKernel kernel, string database)
    {
        Command[] orders = [.. Orders.SelectMany(o => new Command[] { CreateOrder(T, 10m, Nov(2)), Release(o, Nov(2)), Time(o, Nov(4), Op(10, 3.5m)) })];
        foreach (var command in Givens().Concat(GStockM2()).Concat(orders))
        {
            await OkAsync(kernel, command);
        }

        await using var source = NpgsqlDataSource.Create(database);
        await using var passed = source.CreateCommand(
            """
            INSERT INTO subscriber_position (name, tx_id, position, updated_at)
            SELECT 'manufacturing.costing', tx_id, position, clock_timestamp() FROM event ORDER BY tx_id DESC, position DESC LIMIT 1
            """);
        Assert.Equal(1, await passed.ExecuteNonQueryAsync(Ct));
    }

    private static Task<long[]> PositionsAsync(PostgresKernel kernel) =>
        Task.WhenAll(Orders.Select(async o => ((await kernel.GetStateAsync(Ctx.Tenant, ProductionStreams.Cost(Company, o), Ct))?.State as ProductionCostState)?.Position ?? 0));

    private static async Task OkAsync(PostgresKernel kernel, Command command)
    {
        var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
    }

    /// <summary>A generic host with the production costing service as the server registers it, and no period-end pass.</summary>
    private static IHost Host(PostgresKernel kernel, string database)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Testing", DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [ManufacturingServer.PollIntervalKey] = "00:00:00.050",
            [ManufacturingServer.PeriodEndPassIntervalKey] = "00:00:00",
        });
        builder.Services.AddLogging();
        builder.Services.AddSingleton<IKernel>(kernel);
        builder.Services.AddSingleton(kernel.Catalog);
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(database));
        ManufacturingServer.AddServices(builder.Services, new HostedModuleContext(builder.Configuration, builder.Environment, TestModules(), HasDatabase: true));
        return builder.Build();
    }

    /// <summary>A module whose <c>production.adjust-cost</c> validator waits at <paramref name="order"/> until the test lets it go, and then throws.</summary>
    private sealed class HeldAt(string order) : IModule, ICommandValidator<AdjustProductionCost>
    {
        private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _go = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Name => "test-cost-held";

        /// <summary>Completes when a command of the order is being decided.</summary>
        public Task Reached => _reached.Task;

        public void LetGo() => _go.TrySetResult();

        public void Register(IModuleBuilder builder) => builder.Validate<AdjustProductionCost>(this);

        public IEnumerable<TypedError> Validate(AdjustProductionCost command, IReadContext reads)
        {
            if (command.OrderNo != order)
            {
                return [];
            }

            _reached.TrySetResult();
            _go.Task.Wait(TimeSpan.FromMinutes(1), Ct);
            throw new InvalidOperationException("injected");
        }
    }
}
