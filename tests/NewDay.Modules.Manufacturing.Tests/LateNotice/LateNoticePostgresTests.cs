using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.CloseFootprint.CloseKit;
using static NewDay.Modules.Manufacturing.Tests.LateNotice.LateNoticeKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.NotCosted.NotCostedKit;

namespace NewDay.Modules.Manufacturing.Tests.LateNotice;

/// <summary>
/// #879 on PostgreSQL 17: the same histories, the workers over the committed log. In every period the amounts are those of
/// the company in memory whose worker was never behind (MF114). Every test makes its own database. Needs Docker.
/// </summary>
public sealed class LateNoticePostgresTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private static readonly CommandContext Ctx = TestContexts.Default;

    public static TheoryData<string> Histories => LateNoticeKit.Histories;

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
        /// As the harness in memory: the workers run after each command, the production worker unless it is behind. So the
        /// notices come in the same order, which is part of the state.
        /// </summary>
        public async Task RunAsync(IEnumerable<Command> commands, bool production = true)
        {
            foreach (var command in commands)
            {
                await PostAsync([command]);
                await QuiesceAsync(production);
            }
        }

        /// <summary>Gives the items' worker, and the production worker unless it is behind, every event they have not had, until none is left.</summary>
        public async Task QuiesceAsync(bool production = true)
        {
            for (var (log, round) = (await kernel.ReadLogAsync(Ct), 1); _costed < log.Count || (production && _produced < log.Count); (log, round) = (await kernel.ReadLogAsync(Ct), NextRound(round)))
            {
                for (; _costed < log.Count; _costed++)
                {
                    await _costing.HandleAsync(log[_costed], Ct);
                }

                for (; production && _produced < log.Count; _produced++)
                {
                    await _production.HandleAsync(log[_produced], Ct);
                }
            }
        }

        public async Task<T> StateAsync<T>(StreamId stream)
            where T : class => Assert.IsType<T>((await kernel.GetStateAsync(Ctx.Tenant, stream, Ct))?.State);

        public ValueTask DisposeAsync() => kernel.DisposeAsync();
    }

    private static string Canon(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) =>
        Json(streams.OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => new { stream = s.Key.ToString(), s.Value.Version, s.Value.State }).ToArray());

    /// <summary>Every stream, and how many events and journal entries there are.</summary>
    private static async Task<string> EverythingAsync(PostgresKernel pg) =>
        Json(new { log = (await pg.ReadLogAsync(Ct)).Count, journal = (await pg.ReadJournalAsync(Ct)).Count, streams = Canon(await pg.StreamsAsync(Ct)) });

    /// <summary>A server on a new database that has run the history up to the state, its production worker behind.</summary>
    private static async Task<Server> BehindAsync(string database, History x)
    {
        var server = await Server.StartAsync(database);
        await server.PostAsync([.. Givens(), .. GStockM2(), .. x.Givens]);
        await server.QuiesceAsync();
        await server.RunAsync(x.Before);
        await server.RunAsync(x.Behind, production: false);
        AssertIsTheState(x, new Scan(await server.Kernel.StreamsAsync(Ct)).Orders.Single(o => o.Order.No == Mo1));
        return server;
    }

    private static async Task AssertSettledAsync(Server server, History x)
    {
        var target = InventoryM2Streams.ProductionTarget(Mo1);
        var inbox = await server.StateAsync<CostInboxState>(InventoryM2Streams.CostInbox(Company, target));
        Assert.Equal(inbox.Counter, inbox.Applied);
        Assert.Null(new Scan(await server.Kernel.StreamsAsync(Ct)).Orders.Single(o => o.Order.No == Mo1).PendingDate);

        Assert.Equal(Amounts(NeverBehind(x)), Amounts((await server.Kernel.ReadJournalAsync(Ct)).Select(e => e.Entry)));
        Assert.Equal(Canon(await server.Kernel.ReplayAsync(Ct)), Canon(await server.Kernel.StreamsAsync(Ct)));
    }

    [Theory]
    [MemberData(nameof(Histories))]
    public async Task On_PostgreSQL_the_worker_catches_up_with_the_amounts_in_memory_and_a_second_run_changes_nothing(string history)
    {
        // [SCENARIO] MF343, MF344 on PostgreSQL. By hand the state gives #814's refusal, in simulate and commit, writing nothing;
        // the worker does not throw; every period has the amounts in memory; every event again to a new server changes nothing.
        var x = Of(history);
        var database = await postgres.CreateDatabaseAsync();
        await using var server = await BehindAsync(database, x);
        var before = await EverythingAsync(server.Kernel);
        var byHand = CommandPlan.Of(Notices(Mo1, x.Next, x.Next));
        var simulated = await server.Kernel.SimulateAsync(Ctx, byHand, Ct);
        var executed = await server.Kernel.ExecuteAsync(Ctx, byHand, Ct);
        Assert.Equal(Describe(simulated), Describe(executed));
        AssertNotCosted(Assert.Single(executed.Errors), Mo1, x.Next, x.Posting);
        Assert.Equal(before, await EverythingAsync(server.Kernel));

        await server.QuiesceAsync();

        await AssertSettledAsync(server, Of(history));
        var settled = await EverythingAsync(server.Kernel);
        await using var other = await Server.StartAsync(database);
        await other.QuiesceAsync();
        Assert.Equal(settled, await EverythingAsync(other.Kernel));
    }

    [Fact]
    public async Task On_PostgreSQL_the_periods_close_once_the_worker_has_caught_up()
    {
        // [SCENARIO] #879 on PostgreSQL, the seed's order of things: November closes while the worker is behind, December does
        // not; after the worker has run December and January close.
        var x = Of("reversed output");
        await using var server = await BehindAsync(await postgres.CreateDatabaseAsync(), x);
        await server.PostAsync([new ClosePeriod(Id(), Nov1)]);
        var blocked = await server.Kernel.ExecuteAsync(Ctx, CommandPlan.Of(new ClosePeriod(Id(), Dec1)), Ct);
        Assert.False(blocked.Committed);
        Assert.Equal([Cost(Mo1, Dec(7))], Texts(blocked));

        await server.QuiesceAsync();

        await server.PostAsync([new ClosePeriod(Id(), Dec1), new ClosePeriod(Id(), Jan(1))]);
        await AssertSettledAsync(server, Of("reversed output"));
    }

    [Fact]
    public async Task On_PostgreSQL_two_servers_that_catch_up_at_the_same_time_apply_every_notice_once()
    {
        // [SCENARIO] #879, concurrency: two app servers work off the same backlog. Whichever is first, neither throws and the
        // amounts of every period are those of one worker that was never behind.
        var x = Of("reversed output after another posting");
        var database = await postgres.CreateDatabaseAsync();
        await using var one = await BehindAsync(database, x);
        await using var two = await Server.StartAsync(database);

        await Task.WhenAll(Task.Run(() => one.QuiesceAsync(), Ct), Task.Run(() => two.QuiesceAsync(), Ct));

        // What one of them left because the other was ahead comes with the events the other committed.
        await one.QuiesceAsync();
        await two.QuiesceAsync();
        await AssertSettledAsync(one, Of("reversed output after another posting"));
    }
}
