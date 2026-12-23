using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using Npgsql;
using static NewDay.Modules.Inventory.Tests.B.CostingTestData;
using static NewDay.Modules.Inventory.Tests.B.PendingRetryKit;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// docs/specs/costing.md, "Pending items are tried again" (#924, #927) on PostgreSQL 17 with the costing service as the server hosts
/// it. A server whose costing fails has skipped the events; the next one gets no event for them. Every test makes its own
/// database. Needs Docker.
/// </summary>
public sealed class PendingRetryPostgresTests(InventoryPostgres postgres) : IClassFixture<InventoryPostgres>
{
    private static readonly CommandContext Ctx = A2.InventoryA2TestData.AnnaPosts;
    private static readonly TimeSpan Off = TimeSpan.Zero;
    private static readonly TimeSpan Often = TimeSpan.FromMilliseconds(200);

    /// <summary>Only the pass at the start: the next is an hour away.</summary>
    private static readonly TimeSpan AtStart = TimeSpan.FromHours(1);

    private static async Task OkAsync(IKernel kernel, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        }
    }

    [Fact]
    public async Task COST118_what_an_earlier_server_left_is_costed_when_the_next_one_starts()
    {
        // [SCENARIO] COST118. Control first: a server without the pass gets no event for the three and leaves them.
        var database = await LeftBehindAsync();
        await using (var without = await Server.StartAsync(database, Off))
        {
            await without.PassedSentinelAsync(Nov(6));
            Assert.Empty(await without.AdjustmentsAsync());
        }

        await using var server = await Server.StartAsync(database, AtStart);

        await server.CostedAsync(Main, Shop, Store);
        Assert.Equal([(Main, Nov(4), 2.50m), (Shop, Nov(4), 2.50m), (Store, Nov(4), 2.50m)], await server.AdjustmentsAsync());
        await OkAsync(server.Kernel, new ClosePeriod(Id(), Nov(1)));
        Assert.Empty(server.Trouble);
    }

    [Fact]
    public async Task COST118_the_regular_pass_costs_what_failed_at_the_start_and_logs_the_failures()
    {
        // [SCENARIO] COST118 and COST113 in the host: MAIN fails at first, so the start costs SHOP and STORE and the log names MAIN.
        // Later the cause is gone: a regular pass costs MAIN, though no event comes for it.
        var database = await LeftBehindAsync();
        await using var server = await Server.StartAsync(database, Often, c => c.LocationCode == Main ? new InvalidOperationException("injected") : null);

        await server.CostedAsync(Shop, Store);
        await server.UntilAsync(() => Task.FromResult(server.Trouble.Any(t => t.Contains(F, StringComparison.Ordinal) && t.Contains(Main, StringComparison.Ordinal))), "MAIN's failure was not logged");
        Assert.DoesNotContain(server.Trouble, t => t.Contains(Shop, StringComparison.Ordinal) || t.Contains(Store, StringComparison.Ordinal));
        Assert.Equal(0L, await server.PositionAsync(F, Main));

        server.Failure = null;
        await server.CostedAsync(Main);
        Assert.Equal([(Main, Nov(4), 2.50m), (Shop, Nov(4), 2.50m), (Store, Nov(4), 2.50m)], await server.AdjustmentsAsync());
    }

    [Fact]
    public async Task COST114_an_item_that_waits_for_a_period_is_not_logged_by_the_pass()
    {
        // [SCENARIO] COST114 in the host: some ten passes over an item that no open period takes.
        var database = await BooksAsync(december: false, [.. Stock(Shop), Take(Shop, Nov(30)), new SoftClosePeriod(Id(), Nov(1), ["revaluation.post"])]);
        await using var server = await Server.StartAsync(database, Often);
        await server.UntilAsync(async () => await server.PositionAsync(F, Shop) == 2, "The receipts were not costed");

        await Task.Delay(TimeSpan.FromSeconds(2), Ct);

        Assert.Equal(2L, await server.PositionAsync(F, Shop));
        Assert.Empty(server.Trouble);
    }

    [Theory]
    [InlineData(Main, Store)]
    [InlineData(Store, Main)]
    public async Task COST119_an_event_is_delivered_again_when_any_of_its_failures_may_pass(string bug, string conflict)
    {
        // [SCENARIO] COST119, the retry rule: of an event's items one fails on a bug, one meets a lost connection twice. The event is
        // delivered three times, whichever failed first, and the third costs the second item. No pass runs.
        var database = await LeftBehindAsync();
        var lost = 0;
        await using var server = await Server.StartAsync(database, Off, c =>
            c.LocationCode == bug ? new InvalidOperationException("injected")
            : c.LocationCode == conflict && Interlocked.Increment(ref lost) <= 2 ? new NpgsqlException("injected", new IOException())
            : null);

        await OkAsync(server.Kernel, new SoftClosePeriod(Id(), Nov(1), ["cost.adjust"]));

        await server.CostedAsync(Shop, conflict);
        Assert.Equal(0L, await server.PositionAsync(F, bug));
    }

    [Fact]
    public async Task WL32_an_event_whose_costing_ran_into_a_time_limit_is_delivered_again()
    {
        // [SCENARIO] WL32 (docs/specs/e-invoice-channel-seams.md): one item of the event fails on a bug, the other runs into a time
        // limit twice, not wrapped in an error of the database. The third delivery costs it. No pass runs.
        var database = await LeftBehindAsync();
        var late = 0;
        await using var server = await Server.StartAsync(database, Off, c =>
            c.LocationCode == Main ? new InvalidOperationException("injected")
            : c.LocationCode == Store && Interlocked.Increment(ref late) <= 2 ? new TimeoutException("injected")
            : null);

        await OkAsync(server.Kernel, new SoftClosePeriod(Id(), Nov(1), ["cost.adjust"]));

        await server.CostedAsync(Shop, Store);
        Assert.Equal(0L, await server.PositionAsync(F, Main));
    }

    [Theory]
    [InlineData("a pattern that takes too long", 1)]
    [InlineData("a value that the database refuses", 3)]
    public async Task WL32_an_event_that_fails_each_time_is_skipped_after_its_attempts(string trouble, int attempts)
    {
        // [SCENARIO] WL32: the item stays pending for the next pass, and the log says how many attempts there were.
        var database = await LeftBehindAsync();
        await using var server = await Server.StartAsync(database, Off, c => c.LocationCode != Main ? null : trouble switch
        {
            "a pattern that takes too long" => new RegexMatchTimeoutException("text", "pattern", TimeSpan.FromSeconds(1)),
            _ => new PostgresException("injected", "ERROR", "ERROR", PostgresErrorCodes.StringDataRightTruncation),
        });

        await OkAsync(server.Kernel, new SoftClosePeriod(Id(), Nov(1), ["cost.adjust"]));

        await server.UntilAsync(() => Task.FromResult(server.Trouble.Any(t => t.Contains(" 5305 ", StringComparison.Ordinal))), "No event was skipped");
        Assert.All(server.Trouble.Where(t => t.Contains(" 5305 ", StringComparison.Ordinal)), t => Assert.Contains($"({attempts} attempt(s))", t, StringComparison.Ordinal));
        Assert.Equal(0L, await server.PositionAsync(F, Main));
    }

    [Fact]
    public async Task COST120_of_two_servers_only_the_one_with_the_lease_runs_the_pass_and_the_other_takes_over()
    {
        // [SCENARIO] COST120. The first cannot cost anything; the second could, but does not get the lease. When the first stops, the
        // second's pass at its start costs the three.
        var database = await LeftBehindAsync();
        var first = await Server.StartAsync(database, Often, _ => new InvalidOperationException("injected"));
        try
        {
            await first.UntilAsync(() => Task.FromResult(!first.Trouble.IsEmpty), "The first server ran no pass");
            await using var second = await Server.StartAsync(database, AtStart);
            await Task.Delay(TimeSpan.FromSeconds(1.5), Ct);
            Assert.Equal(0, second.Asked);

            await first.DisposeAsync();
            first = null;
            await second.CostedAsync(Main, Shop, Store);
            Assert.Equal([(Main, Nov(4), 2.50m), (Shop, Nov(4), 2.50m), (Store, Nov(4), 2.50m)], await second.AdjustmentsAsync());
        }
        finally
        {
            if (first is not null)
            {
                await first.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task COST120_two_passes_at_the_same_time_cost_every_movement_once()
    {
        // [SCENARIO] COST120, as when a server has lost its lease without noticing (#906): two servers run the pass over the same 40
        // items and locations, transfers among them. Neither throws; every movement is costed once.
        var database = await BooksAsync();
        await using var one = await PostgresKernel.CreateAsync(database, CostingModules(), new PostgresKernelOptions(), Ct);
        await using var two = await PostgresKernel.CreateAsync(database, CostingModules(), new PostgresKernelOptions(), Ct);
        Command[] documents =
        [
            .. Locations.SelectMany(Stock),
            Receipt(Nov(3), Store, [.. Enumerable.Range(10, 37).Select(i => RLine($"PART-{i}", 3m, 1.25m))]),
            .. Enumerable.Range(4, 5).SelectMany(d => (Command[])[TransferF(Nov(d), 2m), Issue(Nov(d), Shop, ILine(F, 3m)), Take1(Nov(d))]),
        ];
        await OkAsync(one, [.. Enumerable.Range(10, 37).Select(i => FifoItem($"PART-{i}", "Part", "PCS")), .. documents]);
        CostingWorker[] workers = [new(one, one, TestContexts.Default.Tenant), new(two, two, TestContexts.Default.Tenant)];

        for (var pass = 0; pass < 3; pass++)
        {
            await Task.WhenAll(workers.Select(w => Task.Run(() => w.CostPendingAsync([Company], [], Ct), Ct)));
        }

        var log = (await one.ReadLogAsync(Ct)).Select(e => e.Event).ToArray();
        var costed = log.OfType<CostApplied>().SelectMany(a => a.Lines.Select(l => (a.ItemNo, a.LocationCode, l.Version, l.Line))).ToArray();
        Assert.Equal(costed.Length, costed.Distinct().Count());
        Assert.Equal(log.OfType<StockMovementPosted>().Sum(m => m.Lines.Count), costed.Length);
        var reference = await CompanyAsync(before: [.. Enumerable.Range(10, 37).Select(i => FifoItem($"PART-{i}", "Part", "PCS")), .. documents]);
        Assert.Equal(reference.Costs(), CostingRun.CostsOf(await one.StreamsAsync(Ct), (await one.ReadJournalAsync(Ct)).Select(e => e.Entry)));

        static PostStockIssue Take1(DateOnly date) => Issue(date, Main, ILine(F, 1m, A01));
    }

    // --- the books ----------------------------------------------------------------------------------------------------------

    private async Task<string> BooksAsync(bool december = true, params Command[] more)
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var pg = await PostgresKernel.CreateAsync(database, CostingModules(), new PostgresKernelOptions(), Ct);
        await OkAsync(pg, [.. CostingGivens(december ? null : new DateOnly(2025, 12, 1)), StoreLocation(), .. more]);
        return database;
    }

    /// <summary>Books whose three locations wait to be costed, after a server whose costing of FILTER failed skipped every event of them.</summary>
    private async Task<string> LeftBehindAsync()
    {
        var database = await BooksAsync();
        await using var server = await Server.StartAsync(database, Off, c => c.ItemNo == F ? new InvalidOperationException("injected") : null);
        await OkAsync(server.Kernel, [.. Locations.SelectMany(l => (Command[])[.. Stock(l), Take(l, Nov(4))])]);
        await server.PassedSentinelAsync(Nov(5));
        return database;
    }

    /// <summary>
    /// One server: its kernel, whose <c>cost.adjust</c> throws what <see cref="Failure"/> says, and the costing service as
    /// <see cref="InventoryModule"/> registers it. Disposing stops it.
    /// </summary>
    private sealed class Server : IModule, ICommandValidator<AdjustCost>, ILoggerProvider, ILogger, IAsyncDisposable
    {
        private IHost? _host;
        private int _asked;
        private volatile Func<AdjustCost, Exception?>? _failure;

        public PostgresKernel Kernel { get; private set; } = null!;

        public Func<AdjustCost, Exception?>? Failure
        {
            set => _failure = value;
        }

        /// <summary>How often this server's kernel was asked to decide a <c>cost.adjust</c>.</summary>
        public int Asked => Volatile.Read(ref _asked);

        /// <summary>Every warning and error of the costing service, with its exception.</summary>
        public ConcurrentQueue<string> Trouble { get; } = new();

        public static async Task<Server> StartAsync(string database, TimeSpan pass, Func<AdjustCost, Exception?>? failure = null)
        {
            var server = new Server { Failure = failure };
            server.Kernel = await PostgresKernel.CreateAsync(database, [.. CostingModules(), server], new PostgresKernelOptions(), Ct);
            var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Testing", DisableDefaults = true });
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [InventoryServer.PollIntervalKey] = "00:00:00.050",
                [InventoryServer.CyclePassIntervalKey] = "00:00:00",
                [InventoryServer.PendingPassIntervalKey] = pass.ToString("c"),
            });
            builder.Services.AddLogging(l => l.AddProvider(server));
            builder.Services.AddSingleton<IKernel>(server.Kernel);
            builder.Services.AddSingleton(server.Kernel.Catalog);
            builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(database));
            new InventoryModule().AddServices(builder.Services, new HostedModuleContext(builder.Configuration, builder.Environment, CostingModules(), HasDatabase: true));
            server._host = builder.Build();
            await server._host.StartAsync(Ct);
            return server;
        }

        public async Task<long> PositionAsync(string item, string location) =>
            ((await Kernel.GetStateAsync(Ctx.Tenant, InventoryStreams.Cost(Company, item, location), Ct))?.State as CostState)?.Position ?? 0;

        public async Task<(string, DateOnly, decimal)[]> AdjustmentsAsync() => Adjustments((await Kernel.ReadJournalAsync(Ct)).Select(e => e.Entry));

        /// <summary>Waits until FILTER's three movements at each location are costed.</summary>
        public Task CostedAsync(params string[] locations) => UntilAsync(
            async () =>
            {
                foreach (var location in locations)
                {
                    if (await PositionAsync(F, location) < 3)
                    {
                        return false;
                    }
                }

                return true;
            },
            $"FILTER was not costed at {string.Join(", ", locations)}");

        /// <summary>
        /// Receives a WIDGET and waits until the service's stored position has passed it: the service has then had every event
        /// before it. That WIDGET is costed does not say so: a period event of the setup costs whatever is pending by then.
        /// </summary>
        public async Task PassedSentinelAsync(DateOnly date)
        {
            await OkAsync(Kernel, Receipt(date, Shop, RLine(W, 1m, 1.00m)));
            var sentinel = (await Kernel.ReadLogAsync(Ct)).Last(e => e.Event is StockMovementPosted { ItemNo: W }).Position;
            await UntilAsync(
                async () =>
                {
                    await using var passed = _host!.Services.GetRequiredService<NpgsqlDataSource>().CreateCommand(
                        """
                        SELECT count(*) FROM subscriber_position s
                        JOIN event e ON (s.tx_id, s.position) >= (e.tx_id, e.position)
                        WHERE s.name = 'inventory.costing' AND e.position = $1
                        """);
                    passed.Parameters.Add(new NpgsqlParameter { Value = sentinel });
                    return (long)(await passed.ExecuteScalarAsync(Ct))! == 1;
                },
                "WIDGET's event was not handled");
        }

        public async Task UntilAsync(Func<Task<bool>> done, string otherwise)
        {
            for (var until = DateTimeOffset.UtcNow.AddSeconds(30); !await done(); await Task.Delay(50, Ct))
            {
                Assert.True(DateTimeOffset.UtcNow < until, $"{otherwise} within 30 s. Logged: {string.Join(Environment.NewLine, Trouble)}");
            }
        }

        string IModule.Name => "test-cost-trouble";

        void IModule.Register(IModuleBuilder builder) => builder.Validate<AdjustCost>(this);

        IEnumerable<TypedError> ICommandValidator<AdjustCost>.Validate(AdjustCost command, IReadContext reads)
        {
            Interlocked.Increment(ref _asked);
            return _failure?.Invoke(command) is { } e ? throw e : [];
        }

        ILogger ILoggerProvider.CreateLogger(string categoryName) => this;

        IDisposable? ILogger.BeginScope<TState>(TState state) => null;

        bool ILogger.IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Warning)
            {
                Trouble.Enqueue($"{logLevel} {eventId.Id} {formatter(state, exception)} {exception?.Message}");
            }
        }

        void IDisposable.Dispose()
        {
        }

        public async ValueTask DisposeAsync()
        {
            if (_host is { } host)
            {
                _host = null;
                await host.StopAsync(CancellationToken.None);
                host.Dispose();
                await Kernel.DisposeAsync();
            }
        }
    }
}
