using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.ItemNotice.ItemNoticeKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.ItemNotice;

/// <summary>
/// #889 on PostgreSQL 17: the same histories, the workers over the committed log. In every month the amounts are those of the
/// company in memory whose item costing was never behind. Every test makes its own database. Needs Docker.
/// </summary>
public sealed class ItemNoticePostgresTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private static readonly CommandContext Ctx = TestContexts.Default;

    public static TheoryData<string> Histories => ItemNoticeKit.Histories;

    /// <summary>One app server: its kernel and its two workers, each with its own place in the log.</summary>
    private sealed class Server(PostgresKernel kernel) : IAsyncDisposable
    {
        private readonly CostingWorker _costing = new(kernel, kernel, Ctx.Tenant);
        private readonly ProductionCostingWorker _production = new(kernel, kernel, Ctx.Tenant);
        private int _costed;
        private int _produced;

        public PostgresKernel Kernel => kernel;

        public static async Task<Server> StartAsync(string database) =>
            new(await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions { Time = new FixedClock(ClockNow) }, Ct));

        public async Task PostAsync(IEnumerable<Command> commands)
        {
            foreach (var command in commands)
            {
                var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
                Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
            }
        }

        /// <summary>
        /// As the harness in memory: the workers run after each command, item costing unless it is behind. So the notices come
        /// in the same order, which is part of the state.
        /// </summary>
        public async Task RunAsync(IEnumerable<Command> commands, bool costing = true)
        {
            foreach (var command in commands)
            {
                await PostAsync([command]);
                await QuiesceAsync(costing);
            }
        }

        /// <summary>Gives production costing, and item costing unless it is behind, every event they have not had, until none is left.</summary>
        public async Task QuiesceAsync(bool costing = true)
        {
            for (var (log, round) = (await kernel.ReadLogAsync(Ct), 1); _produced < log.Count || (costing && _costed < log.Count); (log, round) = (await kernel.ReadLogAsync(Ct), NextRound(round)))
            {
                for (; costing && _costed < log.Count; _costed++)
                {
                    await _costing.HandleAsync(log[_costed], Ct);
                }

                for (; _produced < log.Count; _produced++)
                {
                    await _production.HandleAsync(log[_produced], Ct);
                }
            }
        }

        public ValueTask DisposeAsync() => kernel.DisposeAsync();
    }

    private static string Canon(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) =>
        Json(streams.OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => new { stream = s.Key.ToString(), s.Value.Version, s.Value.State }).ToArray());

    /// <summary>Every stream, and how many events and journal entries there are.</summary>
    private static async Task<string> EverythingAsync(PostgresKernel pg) =>
        Json(new { log = (await pg.ReadLogAsync(Ct)).Count, journal = (await pg.ReadJournalAsync(Ct)).Count, streams = Canon(await pg.StreamsAsync(Ct)) });

    /// <summary>A server on a new database that has run the history up to the state, its item costing behind.</summary>
    private static async Task<Server> BehindAsync(string database, History x)
    {
        var server = await Server.StartAsync(database);
        await server.PostAsync([.. Givens(), .. GStockM2(), .. x.Givens]);
        await server.QuiesceAsync();
        await server.RunAsync(x.Before);
        await server.RunAsync(x.Behind, costing: false);
        await server.RunAsync(x.Person.Select(p => Next(p.Item, p.Location)), costing: false);
        AssertReached(x, await server.Kernel.StreamsAsync(Ct));
        return server;
    }

    /// <summary>Nothing waits; the months are those in memory; every entry sums to zero; a replay rebuilds the state.</summary>
    private static async Task AssertSettledAsync(Server server, History x)
    {
        var streams = await server.Kernel.StreamsAsync(Ct);
        AssertCaughtUp(streams);
        var journal = (await server.Kernel.ReadJournalAsync(Ct)).Select(e => e.Entry).ToArray();
        Assert.Equal(Amounts(JournalOf(NeverBehind(x))), Amounts(journal));
        Assert.All(journal, e => Assert.Equal(0m, e.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount)));
        Assert.Equal(Canon(await server.Kernel.ReplayAsync(Ct)), Canon(streams));
    }

    [Theory]
    [MemberData(nameof(Histories))]
    public async Task On_PostgreSQL_the_item_is_costed_with_the_amounts_in_memory_and_a_second_run_changes_nothing(string history)
    {
        // [SCENARIO] COST76, COST78 to COST82 on PostgreSQL. By hand the waiting notice is refused, in simulate and commit, writing
        // nothing; the worker costs the movements first; every month has the amounts in memory; every event again to a new
        // server changes nothing.
        var x = Of(history);
        var database = await postgres.CreateDatabaseAsync();
        await using var server = await BehindAsync(database, x);
        var before = await EverythingAsync(server.Kernel);
        var next = FactsOf(await server.Kernel.StreamsAsync(Ct), x.Item, x.Location).Notices[0].N;
        var byHand = CommandPlan.Of(Notices(x.Item, x.Location, next, x.Waiting));
        var simulated = await server.Kernel.SimulateAsync(Ctx, byHand, Ct);
        var executed = await server.Kernel.ExecuteAsync(Ctx, byHand, Ct);
        Assert.Equal(Describe(simulated), Describe(executed));
        AssertNoticeTooEarly(Assert.Single(executed.Errors), x.Item, x.Location, x.Named);
        Assert.Equal(before, await EverythingAsync(server.Kernel));
        var costed = BatchesOf(await server.Kernel.ReadLogAsync(Ct), x.Item, x.Location).Length;

        await server.QuiesceAsync();

        Assert.Equal(x.Batches, BatchesOf(await server.Kernel.ReadLogAsync(Ct), x.Item, x.Location).Skip(costed).Take(x.Batches.Length));
        await AssertSettledAsync(server, Of(history));
        var settled = await EverythingAsync(server.Kernel);
        await using var other = await Server.StartAsync(database);
        await other.QuiesceAsync();
        Assert.Equal(settled, await EverythingAsync(other.Kernel));
    }

    [Fact]
    public async Task On_PostgreSQL_the_periods_close_once_the_item_is_costed()
    {
        // [SCENARIO] COST76 on PostgreSQL: cost.pending blocks November while item costing is behind; afterwards both months close.
        var x = Of("issue");
        await using var server = await BehindAsync(await postgres.CreateDatabaseAsync(), x);
        var blocked = await server.Kernel.ExecuteAsync(Ctx, CommandPlan.Of(new ClosePeriod(Id(), Nov1)), Ct);
        Assert.False(blocked.Committed);
        Assert.Contains(blocked.Errors, e => e.Code == "cost.pending" && (Arg(e, "item"), Arg(e, "location"), Arg(e, "date")) == (K, Plant, "2026-11-30"));

        await server.QuiesceAsync();

        await server.PostAsync([new ClosePeriod(Id(), Nov1), new ClosePeriod(Id(), Dec1)]);
        await AssertSettledAsync(server, Of("issue"));
    }

    [Fact]
    public async Task On_PostgreSQL_two_servers_that_catch_up_at_the_same_time_apply_every_notice_once()
    {
        // [SCENARIO] #889, concurrency: two app servers work off the same backlog. Neither throws, and every month has the amounts
        // of one worker that was never behind.
        var x = Of("movements after the named one");
        var database = await postgres.CreateDatabaseAsync();
        await using var one = await BehindAsync(database, x);
        await using var two = await Server.StartAsync(database);

        await Task.WhenAll(Task.Run(() => one.QuiesceAsync(), Ct), Task.Run(() => two.QuiesceAsync(), Ct));

        // What one of them left because the other was ahead comes with the events the other committed.
        await one.QuiesceAsync();
        await two.QuiesceAsync();
        await AssertSettledAsync(one, Of("movements after the named one"));
    }
}
