using System.Collections.Concurrent;
using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using Npgsql;
using static NewDay.Modules.Manufacturing.Tests.FixedOverheadPassKit;
using static NewDay.Modules.Manufacturing.Tests.LateNotice.LateNoticeKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.CostSequence;

/// <summary>
/// One order that fails, on PostgreSQL 17 (#879, MF346): a timeout as the database's client really throws it, and what the
/// hosted service logs of the orders that did not fail. <see cref="CostFailureIsolationTests"/> has the rest in memory. Every
/// test makes its own database. Needs Docker.
/// </summary>
public sealed class CostFailurePostgresTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private static readonly CommandContext Ctx = TestContexts.Default;

    private static async Task OkAsync(PostgresKernel pg, Command command)
    {
        var result = await pg.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
    }

    /// <summary>
    /// MO-1, MO-2 and MO-3 of T with 3.5 CNC hours and one output each in November, OH-CNC fixed and 70.00 of fixed overhead:
    /// all of it costed, November's overhead not settled.
    /// </summary>
    private static async Task<PostgresKernel> ThreeOrdersAsync(string database, params IModule[] more)
    {
        var pg = await PostgresKernel.CreateAsync(database, [.. TestModules(), .. more], new PostgresKernelOptions(), Ct);
        foreach (var command in Givens().Concat(GStockM2()).Concat([FixedOhCnc(), Expense(Nov(15), 70.00m)]))
        {
            await OkAsync(pg, command);
        }

        foreach (var order in new[] { Mo1, "MO-2", "MO-3" })
        {
            Command[] steps = [CreateOrder(T, 10m, Nov(2)), Release(order, Nov(2)), Time(order, Nov(4), Op(10, 3.5m)), Output(order, Nov(5), 1m, lot: "T-1")];
            foreach (var command in steps)
            {
                await OkAsync(pg, command);
            }
        }

        var (costing, production) = (new CostingWorker(pg, pg, Ctx.Tenant), new ProductionCostingWorker(pg, pg, Ctx.Tenant));
        var delivered = 0;
        for (var (log, round) = (await pg.ReadLogAsync(Ct), 1); delivered < log.Count; (log, round) = (await pg.ReadLogAsync(Ct), NextRound(round)))
        {
            for (; delivered < log.Count; delivered++)
            {
                await costing.HandleAsync(log[delivered], Ct);
                await production.HandleAsync(log[delivered], Ct);
            }
        }

        return pg;
    }

    [Theory]
    [InlineData("Command Timeout", "3")]
    [InlineData("Options", "-c lock_timeout=1000")]
    public async Task A_command_or_lock_timeout_is_that_orders_own_failure_and_the_next_pass_tries_it_again(string setting, string value)
    {
        // [SCENARIO] MF349 on PostgreSQL: another transaction holds the row of MO-1's cost, so MO-1's batch waits until the client or
        // the server gives up. Npgsql calls both transient, as it calls a lost connection, but the database answers: MO-2 and MO-3
        // are costed and settled in the same pass. Once the row is free the next pass does the same for MO-1.
        var database = await postgres.CreateDatabaseAsync();
        await using var pg = await ThreeOrdersAsync(database);
        await using var other = new NpgsqlConnection(database);
        await other.OpenAsync(Ct);
        await using var transaction = await other.BeginTransactionAsync(Ct);
        await using (var hold = new NpgsqlCommand("SELECT 1 FROM stream WHERE category = $1 AND key = $2 FOR UPDATE", other, transaction)
        {
            Parameters = { new() { Value = ProductionStreams.CostCategory }, new() { Value = ProductionStreams.Cost(Company, Mo1).Key } },
        })
        {
            Assert.Equal(1, await hold.ExecuteScalarAsync(Ct));
        }

        await using var impatient = await PostgresKernel.CreateAsync(new NpgsqlConnectionStringBuilder(database) { [setting] = value }.ConnectionString, TestModules(), new PostgresKernelOptions(), Ct);
        var worker = new ProductionCostingWorker(impatient, impatient, Ctx.Tenant) { Explain = new ExplainService(impatient.Catalog, impatient) };
        var attempts = new List<ProductionCostBatchAttempt>();
        var noon = new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => worker.SettleEndedPeriodsAsync(noon, [Company], attempts, Ct));

        Assert.StartsWith($"Production costing of {Mo1} failed", failure.Message, StringComparison.Ordinal);
        Assert.True(Assert.IsAssignableFrom<DbException>(failure.InnerException).IsTransient);
        Assert.Equal([OhCnc, "MO-2", "MO-3", "MO-2", "MO-3"], attempts.Select(a => a.OrderNo));
        Assert.All(attempts, a => Assert.Equal(CostBatchOutcome.Committed, a.Outcome));

        await transaction.RollbackAsync(Ct);
        attempts.Clear();
        await worker.SettleEndedPeriodsAsync(noon, [Company], attempts, Ct);
        Assert.Equal([(Mo1, CostBatchOutcome.Committed), (Mo1, CostBatchOutcome.Committed)], attempts.Select(a => (a.OrderNo, a.Outcome)));
        await OkAsync(pg, new ClosePeriod(Id(), Nov1));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_host_logs_what_the_other_orders_got_when_one_throws(bool transient)
    {
        // [SCENARIO] MF346 in the host: a person settles November's overhead, whose event reaches the three orders. MO-1 throws, MO-2
        // is refused and MO-3 is costed. A failure that cannot pass skips the event at once; one that may is delivered three
        // times. Each time the log says what the others got: nothing else tells that MO-2 was refused.
        var database = await postgres.CreateDatabaseAsync();
        var trouble = new Trouble(() => transient ? new NpgsqlException("injected") : new InvalidOperationException("injected"));
        await using var pg = await ThreeOrdersAsync(database, trouble);
        var logs = new Logs();
        using var host = Host(pg, database, logs);
        await host.StartAsync(Ct);
        try
        {
            // The service takes the log from its start, in order: once it has costed MO-4's release, it has had all before it.
            await OkAsync(pg, CreateOrder(T, 1m, Nov(6)));
            await OkAsync(pg, Release("MO-4", Nov(6)));
            await UntilAsync(() => logs.Entries.Any(e => e.Id == Outcome && e.Message.Contains("MO-4", StringComparison.Ordinal)), "MO-4 was not costed", logs);
            trouble.Arm();
            logs.Entries.Clear();

            await OkAsync(pg, FixedOverheadPassKit.Settle(Nov1, 70.00m));
            await UntilAsync(() => logs.Entries.Any(e => e.Id == Skipped) && logs.Entries.Last().Id != Skipped, "The event was not skipped", logs);
        }
        finally
        {
            await host.StopAsync(Ct);
        }

        // MO-3 is costed by the first delivery and has nothing left for the others.
        (int, string)[] expected = transient
            ? [(Refused, "MO-2"), (Outcome, "MO-3"), (Failed, ""), (Refused, "MO-2"), (Failed, ""), (Skipped, ""), (Refused, "MO-2")]
            : [(Skipped, ""), (Refused, "MO-2"), (Outcome, "MO-3")];
        Assert.Equal(expected, logs.Entries.Select(e => (e.Id, new[] { "MO-2", "MO-3" }.FirstOrDefault(o => e.Message.Contains(o, StringComparison.Ordinal)) ?? "")));
        Assert.Contains("test.refused", logs.Entries.First(e => e.Id == Refused).Message, StringComparison.Ordinal);
        Assert.Contains("Committed", logs.Entries.Single(e => e.Id == Outcome).Message, StringComparison.Ordinal);
        Assert.Contains(Mo1, logs.Entries.Single(e => e.Id == Skipped).Failure, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("a time limit", 3)]
    [InlineData("a value that the database refuses", 3)]
    [InlineData("a pattern that takes too long", 1)]
    public async Task WL33_the_host_delivers_an_event_again_for_a_time_limit_and_for_any_error_of_the_database(string kind, int attempts)
    {
        // [SCENARIO] WL33 (docs/specs/e-invoice-channel-seams.md): no pass finds a skipped order again, so an error of the database that
        // may come each time has its three attempts too. A pattern takes as long for the same text each time.
        var database = await postgres.CreateDatabaseAsync();
        var trouble = new Trouble(() => kind switch
        {
            "a time limit" => new TimeoutException("injected"),
            "a pattern that takes too long" => new RegexMatchTimeoutException("text", "pattern", TimeSpan.FromSeconds(1)),
            _ => new PostgresException("injected", "ERROR", "ERROR", PostgresErrorCodes.StringDataRightTruncation),
        });
        await using var pg = await ThreeOrdersAsync(database, trouble);
        var logs = new Logs();
        using var host = Host(pg, database, logs);
        await host.StartAsync(Ct);
        try
        {
            // The service has had everything before MO-4's release once that is costed.
            await OkAsync(pg, CreateOrder(T, 1m, Nov(6)));
            await OkAsync(pg, Release("MO-4", Nov(6)));
            await UntilAsync(() => logs.Entries.Any(e => e.Id == Outcome && e.Message.Contains("MO-4", StringComparison.Ordinal)), "MO-4 was not costed", logs);
            trouble.Arm();
            logs.Entries.Clear();

            await OkAsync(pg, FixedOverheadPassKit.Settle(Nov1, 70.00m));
            await UntilAsync(() => logs.Entries.Any(e => e.Id == Skipped), "The event was not skipped", logs);
        }
        finally
        {
            await host.StopAsync(Ct);
        }

        Assert.Equal(attempts - 1, logs.Entries.Count(e => e.Id == Failed));
        Assert.Contains($"({attempts} attempt(s))", Assert.Single(logs.Entries, e => e.Id == Skipped).Message, StringComparison.Ordinal);
    }

    // The event ids of ProductionCostingService's log lines.
    private const int Outcome = 5401;
    private const int Refused = 5402;
    private const int Failed = 5403;
    private const int Skipped = 5405;

    private static async Task UntilAsync(Func<bool> done, string otherwise, Logs logs)
    {
        for (var until = DateTimeOffset.UtcNow.AddSeconds(30); !done(); await Task.Delay(50, Ct))
        {
            Assert.True(DateTimeOffset.UtcNow < until, $"{otherwise} within 30 s: {string.Join(Environment.NewLine, logs.Entries)}");
        }
    }

    /// <summary>A generic host with the production costing service as the server registers it, and no period-end pass.</summary>
    private static IHost Host(PostgresKernel pg, string database, Logs logs)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Testing", DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [ManufacturingServer.PollIntervalKey] = "00:00:00.050",
            [ManufacturingServer.PeriodEndPassIntervalKey] = "00:00:00",
        });
        builder.Services.AddLogging(l => l.SetMinimumLevel(LogLevel.Debug).AddProvider(logs));
        builder.Services.AddSingleton<IKernel>(pg);
        builder.Services.AddSingleton(pg.Catalog);
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(database));
        ManufacturingServer.AddServices(builder.Services, new HostedModuleContext(builder.Configuration, builder.Environment, TestModules(), HasDatabase: true));
        return builder.Build();
    }

    /// <summary>Once armed, a cost batch of MO-1 throws and one of MO-2 is refused.</summary>
    private sealed class Trouble(Func<Exception> failure) : IModule, ICommandValidator<AdjustProductionCost>
    {
        private volatile bool _armed;

        public string Name => "test-cost-trouble";

        public void Arm() => _armed = true;

        public void Register(IModuleBuilder builder) => builder.Validate<AdjustProductionCost>(this);

        public IEnumerable<TypedError> Validate(AdjustProductionCost command, IReadContext reads) => (_armed, command.OrderNo) switch
        {
            (true, Mo1) => throw failure(),
            (true, "MO-2") => [new TypedError("test.refused", "MO-2 takes no cost today.")],
            _ => [],
        };
    }

    /// <summary>What the production costing service logged, in order.</summary>
    private sealed class Logs : ILoggerProvider
    {
        public ConcurrentQueue<(int Id, string Message, string Failure)> Entries { get; } = new();

        public ILogger CreateLogger(string categoryName) => new Logger(categoryName.EndsWith(nameof(ProductionCostingService), StringComparison.Ordinal) ? Entries : null);

        public void Dispose()
        {
        }

        private sealed class Logger(ConcurrentQueue<(int Id, string Message, string Failure)>? entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => entries is not null;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                entries?.Enqueue((eventId.Id, formatter(state, exception), exception?.ToString() ?? ""));
        }
    }
}
