using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using Npgsql;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, erratum of 22 Dec 2026 "Every worker's lease" (#906), WL12: the hosted period-end pass of
/// production costing (#597) settles nothing while another server holds the lease, and each order once when it has the lease
/// again. The service runs in a generic host on PostgreSQL, as in <c>PeriodEndPassPostgresTests</c> (MF286). Needs Docker. Written
/// with the code.
/// </summary>
public sealed class PeriodEndPassLeaseTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private static readonly CommandContext Ctx = TestContexts.Default;

    /// <summary>What the pass gets to do wrong: 25 times its interval.</summary>
    private static readonly TimeSpan Chance = TimeSpan.FromSeconds(5);

    /// <summary>A clock the test moves; timers run in real time.</summary>
    private sealed class MovableTime(DateTimeOffset now) : TimeProvider
    {
        private long _ticks = now.UtcTicks;

        public DateTimeOffset Now
        {
            get => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
            set => Interlocked.Exchange(ref _ticks, value.UtcTicks);
        }

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task WL12_the_period_end_pass_settles_nothing_without_the_lease_and_the_order_once_after()
    {
        // [SCENARIO] WL12: November ends in the company's time zone while this test holds the lease, as another server would.
        var database = await postgres.CreateDatabaseAsync();
        await using var kernel = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions(), Ct);
        await using var source = NpgsqlDataSource.Create(database);
        var order = await OrderAsync(kernel);
        var clock = new MovableTime(new DateTimeOffset(2026, 11, 30, 21, 30, 0, TimeSpan.Zero)); // 23:30 in Tallinn
        using var host = Host(kernel, database, clock);
        await host.StartAsync(Ct);
        try
        {
            // The service has read the log to its end, and knows the tenant and the company, when it has costed this one.
            var december = Assert.Single(Emitted<ProductionPosted>(await OkAsync(kernel, Time(order, Dec(3), Op(20, 1m)))));
            await UntilAsync(async () => (await LogAsync<ProductionCostApplied>(kernel)).Any(a => a.ToVersion >= december.MovementVersion), "the posting of December costed");

            await using (await TakeLeaseAsync(source))
            {
                clock.Now += TimeSpan.FromHours(1);
                await Task.Delay(Chance, Ct);
                Assert.Empty(await LogAsync<ProductionVariancesSettled>(kernel));
            }

            await UntilAsync(async () => (await LogAsync<ProductionVariancesSettled>(kernel)).Length > 0, "November settled under the new lease");
            await Task.Delay(TimeSpan.FromSeconds(1), Ct);
            var settled = Assert.Single(await LogAsync<ProductionVariancesSettled>(kernel));
            Assert.Equal((order, Nov1), (settled.OrderNo, settled.Period));
        }
        finally
        {
            await host.StopAsync(Ct);
        }
    }

    /// <summary>The company in Europe/Tallinn with G-STOCK and G-MO1, everything costed, November not settled.</summary>
    private static async Task<string> OrderAsync(PostgresKernel kernel)
    {
        foreach (var command in Givens().Select(c => c is CreateCompany company ? company with { TimeZone = "Europe/Tallinn" } : c).Concat(GStockM2()))
        {
            await OkAsync(kernel, command);
        }

        var order = No(await OkAsync(kernel, CreateOrder(T, 10m, Nov(2))), MoSeries);
        await OkAsync(kernel, Release(order, Nov(2)));
        await OkAsync(kernel, Consume(order, Nov(3), Comp(1, 42m), Comp(2, 160m), Comp(3, 5m, lot: "L-R1")));
        await OkAsync(kernel, Time(order, Nov(4), Op(10, 3.5m), Op(20, 5.5m)));
        await OkAsync(kernel, Output(order, Nov(5), 10m, lot: "T-1"));
        var costing = new CostingWorker(kernel, kernel, Ctx.Tenant);
        var production = new ProductionCostingWorker(kernel, kernel, Ctx.Tenant);
        for (var (delivered, round) = (0, 1); ; round = NextRound(round))
        {
            var log = await kernel.ReadLogAsync(Ct);
            if (delivered == log.Count)
            {
                return order;
            }

            for (; delivered < log.Count; delivered++)
            {
                await costing.HandleAsync(log[delivered], Ct);
                await production.HandleAsync(log[delivered], Ct);
            }
        }
    }

    /// <summary>The production costing service as the server registers it, with a pass every 200 ms.</summary>
    private static IHost Host(PostgresKernel kernel, string database, TimeProvider time)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Testing", DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [ManufacturingServer.PollIntervalKey] = "00:00:00.050",
            [ManufacturingServer.PeriodEndPassIntervalKey] = "00:00:00.200",
        });
        builder.Services.AddLogging();
        builder.Services.AddSingleton<IKernel>(kernel);
        builder.Services.AddSingleton(kernel.Catalog);
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(database));
        builder.Services.AddSingleton(time);
        ManufacturingServer.AddServices(builder.Services, new HostedModuleContext(builder.Configuration, builder.Environment, TestModules(), HasDatabase: true));
        return builder.Build();
    }

    /// <summary>
    /// Ends the session that holds the lease, as a failover does, and takes the lease until disposed. The test waits for the lock
    /// before the session ends, so the service cannot be quicker.
    /// </summary>
    private static async Task<IAsyncDisposable> TakeLeaseAsync(NpgsqlDataSource source)
    {
        const string Locks = "FROM pg_locks WHERE locktype = 'advisory' AND objsubid = 1 AND ((classid::bigint << 32) | objid::bigint) = $1";
        await UntilAsync(async () => await AskAsync<long>("SELECT count(*) " + Locks + " AND granted") == 1, "the service holding its lease");
        var connection = await source.OpenConnectionAsync(Ct);
        await using var take = Command(connection, "SELECT pg_advisory_lock($1)");
        var taken = take.ExecuteNonQueryAsync(Ct);
        await UntilAsync(async () => await AskAsync<long>("SELECT count(*) " + Locks + " AND NOT granted") == 1, "this test waiting for the lease");
        Assert.True(await AskAsync<bool>("SELECT pg_terminate_backend(pid) " + Locks + " AND granted"));
        await taken;
        return new Taken(connection);

        async Task<T> AskAsync<T>(string sql)
        {
            await using var other = await source.OpenConnectionAsync(Ct);
            await using var command = Command(other, sql);
            return (T)(await command.ExecuteScalarAsync(Ct))!;
        }
    }

    private static NpgsqlCommand Command(NpgsqlConnection connection, string sql) =>
        new(sql, connection) { Parameters = { new() { Value = SubscriberLease.KeyOf(ProductionCostingService.SubscriberName) } }, CommandTimeout = 60 };

    private sealed class Taken(NpgsqlConnection connection) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await using (var free = Command(connection, "SELECT pg_advisory_unlock($1)"))
            {
                await free.ExecuteNonQueryAsync(CancellationToken.None);
            }

            await connection.DisposeAsync();
        }
    }

    private static async Task<ExecutionResult> OkAsync(PostgresKernel kernel, Command command)
    {
        var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        return result;
    }

    private static async Task<T[]> LogAsync<T>(PostgresKernel kernel)
        where T : Event => [.. (await kernel.ReadLogAsync(Ct)).Select(e => e.Event).OfType<T>()];

    /// <summary>Waits for something that must happen. The limit is only for a test that fails.</summary>
    private static async Task UntilAsync(Func<Task<bool>> condition, string what)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(60);
        while (!await condition())
        {
            Assert.True(DateTimeOffset.UtcNow < until, $"Not within 60 s: {what}.");
            await Task.Delay(50, Ct);
        }
    }
}
