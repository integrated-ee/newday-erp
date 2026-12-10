using NewDay.Kernel.Tests.Toy;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.ToyBalancesModule;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// #208: the high-water mark (<c>pg_snapshot_xmin</c>) covers the whole server, so any transaction
/// holding an xid anywhere on it (another tenant's command, an autovacuum ANALYZE) holds delivery
/// back. A poll then returns 0 although events committed, which made two tests flaky on 2-core CI.
/// These tests hold the mark on purpose with an open transaction, so the race is reproduced every
/// time: a poll returning 0 is not "caught up", and CatchUpAsync waits until the blocker ends.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class HighWaterMarkTests(PostgresServer server)
{
    private static readonly TimeSpan NegativeCheck = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan Generous = TimeSpan.FromSeconds(30);

    private static Guid Id() => Guid.NewGuid();

    private static Func<RecordedEvent, CancellationToken, Task> Into(List<RecordedEvent> sink) => (e, _) =>
    {
        lock (sink)
        {
            sink.Add(e);
        }

        return Task.CompletedTask;
    };

    private static RecordedEvent[] Snapshot(List<RecordedEvent> sink)
    {
        lock (sink)
        {
            return [.. sink];
        }
    }

    /// <summary>A transaction holding an xid: open until disposed or committed.</summary>
    private sealed class Blocker : IAsyncDisposable
    {
        private readonly NpgsqlConnection _connection;
        private readonly NpgsqlTransaction _transaction;

        private Blocker(NpgsqlConnection connection, NpgsqlTransaction transaction)
        {
            _connection = connection;
            _transaction = transaction;
        }

        /// <summary>Opens <c>BEGIN; SELECT pg_current_xact_id();</c> on the given database and keeps it open.</summary>
        public static async Task<Blocker> OpenAsync(string connectionString)
        {
            var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(Ct);
            var transaction = await connection.BeginTransactionAsync(Ct);
            await using (var assign = new NpgsqlCommand("SELECT pg_current_xact_id()", connection, transaction))
            {
                Assert.NotNull(await assign.ExecuteScalarAsync(Ct));
            }

            return new Blocker(connection, transaction);
        }

        public Task CommitAsync() => _transaction.CommitAsync(Ct);

        public async ValueTask DisposeAsync()
        {
            await _transaction.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    /// <summary>Where the blocking transaction runs: the tenant's own database or another one on the same server.</summary>
    private async Task<Blocker> BlockAsync(bool anotherDatabase, string tenantConnectionString) =>
        await Blocker.OpenAsync(anotherDatabase ? await server.CreateDatabaseAsync() : tenantConnectionString);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_subscriber_is_held_back_by_any_open_transaction_and_CatchUpAsync_waits_for_it_then_delivers_everything_once(bool anotherDatabase)
    {
        // [SCENARIO] #208 reproduction: a transaction that took an xid before the plan committed (here
        // in another database of the same server, or in the tenant's own) holds the mark, so PollAsync
        // returns 0 although events committed. CatchUpAsync must not return while held: it would report
        // caught up with events missing (174 of 177 on CI). Once the blocker commits, CatchUpAsync
        // completes, and every committed event is delivered exactly once, as in ReadLogAsync.
        var connectionString = await server.CreateDatabaseAsync();
        await using var kernel = await PostgresKernel.CreateAsync(connectionString, [new ToyModule()], null, Ct);
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await using var blocker = await BlockAsync(anotherDatabase, connectionString);
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"), new Deposit(Id(), "A", 1m), new Deposit(Id(), "A", 2m));
        var subscriber = new EventSubscriber(dataSource, kernel.Catalog, "catch-up");
        var seen = new List<RecordedEvent>();

        Assert.Equal(0, await subscriber.PollAsync(Into(seen), 500, Ct));

        var catchUp = subscriber.CatchUpAsync(Into(seen), TimeSpan.FromMilliseconds(5), Ct);
        Assert.Equal(0, await new EventSubscriber(dataSource, kernel.Catalog, "probe").PollAsync((_, _) => Task.CompletedTask, 500, Ct));
        Assert.NotSame(catchUp, await Task.WhenAny(catchUp, Task.Delay(NegativeCheck, Ct)));
        Assert.Empty(Snapshot(seen));

        await blocker.CommitAsync();
        var delivered = await catchUp.WaitAsync(Generous, Ct);

        var log = await kernel.ReadLogAsync(Ct);
        var all = Snapshot(seen);
        Assert.Equal(3, log.Count);
        Assert.Equal(log.Count, delivered);
        Assert.Equal(Canon.Log(log), Canon.Log(all));
        Assert.Equal(all.Length, all.Select(e => e.Position).Distinct().Count());
        Assert.Equal(0, await new EventSubscriber(dataSource, kernel.Catalog, "catch-up").PollAsync(Into(seen), 500, Ct));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_read_model_catch_up_waits_for_a_transaction_holding_the_mark_then_reflects_every_committed_event(bool anotherDatabase)
    {
        // [SCENARIO] #208 reproduction for read models: ReadModelProjector.CatchUpAsync used to return
        // early while the mark was held, leaving rows that missed committed events (a partial row in
        // CI). Now it waits: while the blocker is open no row or position moves; after it commits the
        // rows equal the fold of the whole log and the status position is the last log position.
        await using var kernel = (PostgresUnderTest)await new PostgresKernelFactory(server).StartAsync(new ToyModule(), new ToyBalancesModule());
        var store = kernel.Inner.ReadModels;
        await using var dataSource = NpgsqlDataSource.Create(kernel.ConnectionString);
        await using var blocker = await BlockAsync(anotherDatabase, kernel.ConnectionString);
        await kernel.GivenAsync(
            new OpenAccount(Id(), "A", "A"),
            new OpenAccount(Id(), "B", "B"),
            new Deposit(Id(), "A", 10m),
            new Deposit(Id(), "B", 20m),
            new Transfer(Id(), "B", "A", 5m));

        var catchUp = store.CatchUpAsync(Ct);
        Assert.Equal(0, await new EventSubscriber(dataSource, kernel.Catalog, "probe").PollAsync((_, _) => Task.CompletedTask, 500, Ct));
        Assert.NotSame(catchUp, await Task.WhenAny(catchUp, Task.Delay(NegativeCheck, Ct)));
        Assert.Equal(0, (await store.StatusAsync(Model, Ct)).Position);
        Assert.Null(await store.GetAsync<ToyBalanceRow>(Model, "A", Ct));

        await blocker.CommitAsync();
        var applied = await catchUp.WaitAsync(Generous, Ct);

        var log = await kernel.LogAsync();
        Assert.Equal(log.Count, applied);
        Assert.Equal(new ToyBalanceRow(15m, 2), await store.GetAsync<ToyBalanceRow>(Model, "A", Ct));
        Assert.Equal(
            PartTwoCanon.Rows(KernelRebuild.ReadModel(kernel.Catalog, Model, log)),
            PartTwoCanon.Rows(await store.AllRowsAsync<ToyBalanceRow>(Model)));
        Assert.Equal(log.Max(e => e.Position), (await store.StatusAsync(Model, Ct)).Position);
    }
}
