using System.Globalization;
using System.Text;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using Npgsql;
using Testcontainers.PostgreSql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.ToyBalancesModule;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// #430: subscriber and read-model cursors store raw transaction ids (<c>xid8</c>), and delivery orders by
/// <c>(tx_id, position)</c>. After <c>pg_restore</c> into a fresh cluster whose transaction counter is behind the
/// dump's highest stored id, new events got lower ids than the restored cursors, sorted before them and were never
/// delivered. The fix (orchestrator decision on #430): the kernel's migration, which <c>NewDay.Server migrate</c> and
/// migrate-on-first-use both run, moves the counter past the highest <c>tx_id</c> stored in any kernel table
/// (<c>event</c>, <c>journal_entry</c>, <c>subscriber_position</c>, <c>read_model</c>) with empty transactions, before
/// anything else writes; up to a limit (default <see cref="KernelSchema.DefaultMaxTransactionCatchUp"/>), beyond which
/// it refuses with <see cref="TransactionCounterBehindException"/> and changes nothing. When the counter is already
/// ahead it burns nothing, and a second run burns nothing.
/// <para>
/// Every server here is a container of its own with autovacuum off, so nothing but the test moves the transaction
/// counter and "burns nothing" can be measured. The counter is read with <c>pg_snapshot_xmax(pg_current_snapshot())</c>
/// (the next id to be assigned), which assigns none.
/// </para>
/// </summary>
public sealed class RestoreTransactionCounterTests(RestoreTransactionCounterTests.Books books)
    : IClassFixture<RestoreTransactionCounterTests.Books>
{
    /// <summary>What a migration may consume itself (e.g. one id for its own check) and still count as burning nothing.</summary>
    private const ulong SmallBound = 2;

    /// <summary>The counter container A is moved to before it commits anything: far ahead of a fresh cluster's.</summary>
    private const ulong AheadTarget = 200_000;

    private static readonly TimeSpan Generous = TimeSpan.FromSeconds(60);

    private static Guid Id() => Guid.NewGuid();

    private static IModule[] Modules() => [new ToyModule(), new ToyBalancesModule()];

    private static Func<RecordedEvent, CancellationToken, Task> Into(List<RecordedEvent> sink) => (e, _) =>
    {
        lock (sink)
        {
            sink.Add(e);
        }

        return Task.CompletedTask;
    };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task After_a_restore_onto_a_server_whose_counter_is_behind_new_events_reach_subscribers_and_read_models_once_in_commit_order(bool explicitMigration)
    {
        // [SCENARIO] #430 reproduction and fix. Given the books of server A (counter moved to 200k, events committed,
        // subscriber "billing" and the read model caught up) restored with pg_restore into a fresh server B whose
        // counter is behind them; when the kernel's migration runs (explicitly, as `NewDay.Server migrate` does, or on
        // the kernel's first use) and new commands commit; then the new events get transaction ids above every restored
        // cursor, "billing" receives exactly the new events once in commit order, a new subscriber receives the whole
        // log in commit order, and the read model applies each new event once.
        await using var b = await books.RestoreAsync();
        Assert.True(
            await NextTxIdAsync(b.DataSource) < books.HighestStoredTxId,
            "Precondition: the fresh server's counter must be behind the restored transaction ids.");

        var options = explicitMigration ? new PostgresKernelOptions { MigrateOnFirstUse = false } : null;
        if (explicitMigration)
        {
            await KernelSchema.MigrateAsync(b.DataSource, Ct);
        }

        await using var kernel = await PostgresKernel.CreateAsync(b.ConnectionString, Modules(), options, Ct);
        var restoredLog = await kernel.ReadLogAsync(Ct);
        Assert.Equal(books.Log, Canon.Log(restoredLog));
        var lastRestored = restoredLog.Max(e => e.Position);

        await kernel.GivenAsync(new Deposit(Id(), "A", 5m), new OpenAccount(Id(), "C", "Carol"), new Deposit(Id(), "C", 7m), new Deposit(Id(), "B", 3m));
        var log = await kernel.ReadLogAsync(Ct);
        var fresh = log.Where(e => e.Position > lastRestored).ToArray();
        Assert.Equal<Event>(
            [new Deposited("A", 5m), new AccountOpened("C", "Carol"), new Deposited("C", 7m), new Deposited("B", 3m)],
            fresh.Select(e => e.Event));

        // Without the fix this is where it fails: the restored cursors are ahead of the new events' transaction ids,
        // so (tx_id, position) puts the new events before the cursors and they are never delivered.
        var lowestNewTxId = await ScalarAsync(b.DataSource, $"SELECT min(tx_id::text::bigint) FROM event WHERE position > {lastRestored}");
        foreach (var (cursor, txId) in await CursorsAsync(b.DataSource))
        {
            Assert.True(
                lowestNewTxId > txId,
                $"#430: cursor {cursor} is at transaction {txId}, ahead of the new events (lowest transaction {lowestNewTxId}); they would never be delivered.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(Generous);
        var billing = new EventSubscriber(b.DataSource, kernel.Catalog, "billing", migrateOnFirstUse: !explicitMigration);
        var seen = new List<RecordedEvent>();
        Assert.Equal(fresh.Length, await billing.CatchUpAsync(Into(seen), cancellationToken: timeout.Token));
        Assert.Equal(Canon.Log(fresh), Canon.Log(seen));
        Assert.Equal(fresh.Select(e => e.Position), seen.Select(e => e.Position));
        Assert.Equal(0, await billing.PollAsync(Into(seen), 500, Ct));
        Assert.Equal(fresh.Length, seen.Count);

        // A subscriber that starts now gets the whole log, restored events first: delivery order is commit order.
        var audit = new List<RecordedEvent>();
        await new EventSubscriber(b.DataSource, kernel.Catalog, "audit", migrateOnFirstUse: !explicitMigration)
            .CatchUpAsync(Into(audit), cancellationToken: timeout.Token);
        Assert.Equal(Canon.Log(log), Canon.Log(audit));
        Assert.Equal(log.Select(e => e.Position), audit.Select(e => e.Position));

        var store = kernel.ReadModels;
        Assert.Equal(fresh.Length, await store.CatchUpAsync(timeout.Token));
        Assert.Equal(0, await store.CatchUpAsync(Ct));
        Assert.Equal(new ToyBalanceRow(35m, 3), await store.GetAsync<ToyBalanceRow>(Model, "A", Ct));
        Assert.Equal(new ToyBalanceRow(3m, 1), await store.GetAsync<ToyBalanceRow>(Model, "B", Ct));
        Assert.Equal(new ToyBalanceRow(7m, 1), await store.GetAsync<ToyBalanceRow>(Model, "C", Ct));
        Assert.Equal(new ToyBalanceRow(0m, log.Count), await store.GetAsync<ToyBalanceRow>(Model, CounterKey, Ct));
        Assert.Equal(new ReadModelStatus(Model, 1, log.Max(e => e.Position)), await store.StatusAsync(Model, Ct));
    }

    [Fact]
    public async Task Migration_moves_the_counter_just_past_the_restored_ids_and_a_second_migration_burns_nothing()
    {
        // [SCENARIO] #430 idempotence. Given restored books on a server whose counter is behind; when migration runs,
        // then the counter is past the highest stored transaction id and stops there (it does not burn the whole
        // limit); when migration runs again, then it burns no transaction and writes no row.
        await using var b = await books.RestoreAsync();
        var highest = await HighestStoredTxIdAsync(b.DataSource);
        Assert.Equal(books.HighestStoredTxId, highest);

        await KernelSchema.MigrateAsync(b.DataSource, Ct);

        var afterFirst = await NextTxIdAsync(b.DataSource);
        Assert.True(afterFirst > highest, $"#430: after migration the next transaction id {afterFirst} must be past the highest stored {highest}.");
        Assert.True(afterFirst <= highest + 1 + SmallBound, $"Migration should stop just past {highest}, but the next transaction id is {afterFirst}.");
        var tables = await TablesAsync(b.DataSource);

        await KernelSchema.MigrateAsync(b.DataSource, Ct);

        Assert.InRange(await NextTxIdAsync(b.DataSource) - afterFirst, 0UL, SmallBound);
        Assert.Equal(tables, await TablesAsync(b.DataSource));
    }

    [Fact]
    public async Task Two_servers_migrating_restored_books_at_once_both_succeed_and_a_third_migration_burns_nothing()
    {
        // [EDGE] #430 concurrency: two app servers start on the restored database at the same time (migrate on first
        // use). Both migrations succeed, the counter ends past the highest stored id without running far beyond it,
        // and a later migration burns nothing.
        await using var b = await books.RestoreAsync();
        await using var other = NpgsqlDataSource.Create(b.ConnectionString);

        await Task.WhenAll(KernelSchema.MigrateAsync(b.DataSource, Ct), KernelSchema.MigrateAsync(other, Ct));

        var after = await NextTxIdAsync(b.DataSource);
        Assert.True(after > books.HighestStoredTxId, $"#430: the next transaction id {after} must be past the highest stored {books.HighestStoredTxId}.");
        Assert.True(after <= books.HighestStoredTxId + 10, $"Two migrations together should stop just past {books.HighestStoredTxId}, but the next id is {after}.");

        await KernelSchema.MigrateAsync(b.DataSource, Ct);
        Assert.InRange(await NextTxIdAsync(b.DataSource) - after, 0UL, SmallBound);
    }

    [Fact]
    public async Task A_gap_over_the_limit_is_refused_with_a_typed_exception_that_names_it_and_nothing_changes()
    {
        // [SCENARIO] #430 limit. Given restored books on a server whose counter is about 200k behind; when migration
        // runs with a limit of 1000 transactions, then it refuses with TransactionCounterBehindException naming the
        // highest stored id, the next id, the gap and the limit, and neither the tables nor the counter change (apart
        // from what the check itself consumes).
        await using var b = await books.RestoreAsync();
        var highest = await HighestStoredTxIdAsync(b.DataSource);
        var tables = await TablesAsync(b.DataSource);
        var nextBefore = await NextTxIdAsync(b.DataSource);

        var refused = await Assert.ThrowsAsync<TransactionCounterBehindException>(() => KernelSchema.MigrateAsync(b.DataSource, 1_000, Ct));

        Assert.Equal(highest, refused.HighestStoredTxId);
        Assert.InRange(refused.NextTxId, nextBefore, nextBefore + SmallBound);
        Assert.Equal((long)(refused.HighestStoredTxId - refused.NextTxId + 1), refused.Gap);
        Assert.True(refused.Gap > 1_000, $"The gap {refused.Gap} must be over the limit.");
        Assert.Equal(1_000L, refused.MaxTransactionCatchUp);
        Assert.Contains(refused.Gap.ToString(CultureInfo.InvariantCulture), refused.Message, StringComparison.Ordinal);
        Assert.Contains(highest.ToString(CultureInfo.InvariantCulture), refused.Message, StringComparison.Ordinal);
        Assert.Equal(tables, await TablesAsync(b.DataSource));
        Assert.InRange(await NextTxIdAsync(b.DataSource) - nextBefore, 0UL, SmallBound);

        // [EDGE] The limit counts the gap, not the stored id: a limit just under the gap refuses, one just over it moves
        // the counter (a limit compared with the id itself, 200k, would refuse both).
        var gap = (long)(highest - await NextTxIdAsync(b.DataSource) + 1);
        await Assert.ThrowsAsync<TransactionCounterBehindException>(() => KernelSchema.MigrateAsync(b.DataSource, gap - 5, Ct));
        Assert.Equal(tables, await TablesAsync(b.DataSource));

        await KernelSchema.MigrateAsync(b.DataSource, gap + 5, Ct);
        Assert.True(await NextTxIdAsync(b.DataSource) > highest, "#430: a limit over the gap must move the counter past the stored ids.");
    }

    [Fact]
    public async Task On_a_server_whose_counter_is_already_ahead_migration_burns_no_transaction_even_with_a_limit_of_zero()
    {
        // [SCENARIO] #430 the normal case. Given books written on this server (the counter is ahead of every stored
        // id); when migration runs, with the default limit and then with a limit of 0, then it burns no transaction,
        // writes no row and does not refuse.
        var connectionString = await books.CreateDatabaseAsync();
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await WriteBooksAsync(connectionString, dataSource);
        var tables = await TablesAsync(dataSource);
        var before = await NextTxIdAsync(dataSource);
        Assert.True(before > await HighestStoredTxIdAsync(dataSource));

        await KernelSchema.MigrateAsync(dataSource, Ct);
        Assert.InRange(await NextTxIdAsync(dataSource) - before, 0UL, SmallBound);

        await KernelSchema.MigrateAsync(dataSource, 0, Ct);
        Assert.InRange(await NextTxIdAsync(dataSource) - before, 0UL, SmallBound);
        Assert.Equal(tables, await TablesAsync(dataSource));
    }

    [Theory]
    [InlineData("event")]
    [InlineData("journal_entry")]
    [InlineData("subscriber_position")]
    [InlineData("read_model")]
    public async Task Each_stored_transaction_id_column_alone_moves_the_counter(string table)
    {
        // [EDGE] #430: "the highest tx_id stored in any kernel table" means every one of them, cursors included. Given
        // books where only this table holds an id 20k ahead of the counter (as a restore would leave it; set directly as
        // the superuser with triggers off, the only way to put a counter behind a stored id without a second server);
        // when migration runs, then the counter passes that id.
        var connectionString = await books.CreateDatabaseAsync();
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await WriteBooksAsync(connectionString, dataSource);
        var target = await NextTxIdAsync(dataSource) + 20_000;
        await using (var connection = await dataSource.OpenConnectionAsync(Ct))
        {
            await ExecuteAsync(connection, "SET session_replication_role = replica");
            await ExecuteAsync(connection, $"""
                UPDATE {table} SET tx_id = '{target}'::xid8
                WHERE ctid = (SELECT ctid FROM {table} ORDER BY tx_id DESC LIMIT 1)
                """);
            await ExecuteAsync(connection, "RESET session_replication_role");
        }

        Assert.Equal(target, await HighestStoredTxIdAsync(dataSource));

        await KernelSchema.MigrateAsync(dataSource, Ct);

        var after = await NextTxIdAsync(dataSource);
        Assert.True(after > target, $"#430: {table}.tx_id {target} must move the counter past it, but the next id is {after}.");
    }

    /// <summary>Opens two accounts, deposits, and lets subscriber "billing" and the read model catch up.</summary>
    private static async Task WriteBooksAsync(string connectionString, NpgsqlDataSource dataSource)
    {
        await using var kernel = await PostgresKernel.CreateAsync(connectionString, Modules(), null, Ct);
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"), new Deposit(Id(), "A", 10m), new OpenAccount(Id(), "B", "Bob"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(Generous);
        await new EventSubscriber(dataSource, kernel.Catalog, "billing").CatchUpAsync((_, _) => Task.CompletedTask, cancellationToken: timeout.Token);
        await kernel.ReadModels.CatchUpAsync(timeout.Token);
    }

    // ---- SQL helpers ------------------------------------------------------------------------------------

    /// <summary>The next transaction id the server will assign; reading it assigns none.</summary>
    internal static async Task<ulong> NextTxIdAsync(NpgsqlDataSource dataSource) =>
        (ulong)await ScalarAsync(dataSource, "SELECT pg_snapshot_xmax(pg_current_snapshot())::text::bigint");

    /// <summary>The highest transaction id in any kernel table that stores one, cursors included.</summary>
    internal static async Task<ulong> HighestStoredTxIdAsync(NpgsqlDataSource dataSource) =>
        (ulong)await ScalarAsync(dataSource, """
            SELECT GREATEST(
                (SELECT max(tx_id::text::bigint) FROM event),
                (SELECT max(tx_id::text::bigint) FROM journal_entry),
                (SELECT max(tx_id::text::bigint) FROM subscriber_position),
                (SELECT max(tx_id::text::bigint) FROM read_model))
            """);

    /// <summary>Every subscriber and read-model cursor with its transaction id.</summary>
    internal static async Task<IReadOnlyList<(string Cursor, long TxId)>> CursorsAsync(NpgsqlDataSource dataSource)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT 'subscriber ' || name, tx_id::text::bigint FROM subscriber_position
            UNION ALL
            SELECT 'read model ' || name, tx_id::text::bigint FROM read_model
            ORDER BY 1
            """);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var cursors = new List<(string, long)>();
        while (await reader.ReadAsync(Ct))
        {
            cursors.Add((reader.GetString(0), reader.GetInt64(1)));
        }

        return cursors;
    }

    /// <summary>Row count and checksum of every table in the public schema: equal before and after means nothing was written.</summary>
    internal static async Task<string> TablesAsync(NpgsqlDataSource dataSource)
    {
        var names = new List<string>();
        await using (var list = dataSource.CreateCommand("SELECT tablename FROM pg_tables WHERE schemaname = 'public' ORDER BY tablename"))
        await using (var reader = await list.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
            {
                names.Add(reader.GetString(0));
            }
        }

        var text = new StringBuilder();
        foreach (var name in names)
        {
            await using var command = dataSource.CreateCommand(
                $"SELECT count(*)::text || ' ' || coalesce(md5(string_agg(t::text, E'\\n' ORDER BY t::text)), '-') FROM \"{name}\" t");
            text.Append(name).Append(": ").Append(await command.ExecuteScalarAsync(Ct)).Append('\n');
        }

        return text.ToString();
    }

    internal static async Task<long> ScalarAsync(NpgsqlDataSource dataSource, string sql)
    {
        await using var command = dataSource.CreateCommand(sql);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), CultureInfo.InvariantCulture);
    }

    internal static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 600 };
        await command.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>
    /// Server A's books as a <c>pg_dump -Fc</c>, built once for the class: A's counter is moved to 200k before it
    /// commits anything, so every stored transaction id is far ahead of a fresh server's counter. Also a server of
    /// the class's own (autovacuum off) for the tests that need no restore.
    /// </summary>
    public sealed class Books : IAsyncLifetime
    {
        private const string Database = "books";
        private const string DumpPath = "/tmp/books.dump";

        private PostgreSqlContainer? _server;
        private byte[]? _dump;
        private string? _log;
        private ulong _highest;

        /// <summary>The highest transaction id stored in A's kernel tables at the dump.</summary>
        public ulong HighestStoredTxId => _dump is null ? throw PostgresFixture.Unavailable() : _highest;

        /// <summary>A's event log at the dump (<see cref="Canon.Log"/>).</summary>
        public string Log => _log ?? throw PostgresFixture.Unavailable();

        private static CancellationToken Token => TestContext.Current.CancellationToken;

        /// <summary>Starts a server with autovacuum off, so nothing but the test assigns transaction ids on it.</summary>
        private static Task<PostgreSqlContainer> StartQuietServerAsync() =>
            PostgresFixture.StartServerAsync(b => b.WithCommand("-c", "autovacuum=off"));

        public async ValueTask InitializeAsync()
        {
            if (PostgresFixture.SkipRequested)
            {
                return;
            }

            _server = await StartQuietServerAsync();
            var a = await StartQuietServerAsync();
            try
            {
                var connectionString = await CreateDatabaseAsync(a, Database);
                await using var dataSource = NpgsqlDataSource.Create(connectionString);
                await using (var kernel = await PostgresKernel.CreateAsync(connectionString, Modules(), null, Token))
                {
                    await using (var connection = await dataSource.OpenConnectionAsync(Token))
                    {
                        // One empty transaction per id, as the live restore did by hand (#430 comment, 10 Dec 2026).
                        await ExecuteAsync(connection, "SET synchronous_commit = off");
                        await ExecuteAsync(connection, $"DO $$ BEGIN WHILE pg_current_xact_id() < '{AheadTarget}'::xid8 LOOP COMMIT; END LOOP; END $$");
                    }

                    await kernel.GivenAsync(
                        new OpenAccount(Id(), "A", "Alice"),
                        new Deposit(Id(), "A", 10m),
                        new Deposit(Id(), "A", 20m),
                        new OpenAccount(Id(), "B", "Bob"));
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
                    timeout.CancelAfter(Generous);
                    var delivered = new List<RecordedEvent>();
                    await new EventSubscriber(dataSource, kernel.Catalog, "billing").CatchUpAsync(Into(delivered), cancellationToken: timeout.Token);
                    var log = await kernel.ReadLogAsync(Token);
                    Assert.Equal(Canon.Log(log), Canon.Log(delivered));
                    Assert.Equal(log.Count, await kernel.ReadModels.CatchUpAsync(timeout.Token));
                    _log = Canon.Log(log);
                }

                _highest = await HighestStoredTxIdAsync(dataSource);
                var cursors = await CursorsAsync(dataSource);
                Assert.Equal(["read model " + Model, "subscriber billing"], cursors.Select(c => c.Cursor));
                Assert.All(cursors, c => Assert.True((ulong)c.TxId > AheadTarget, $"{c.Cursor} must be past {AheadTarget}."));

                var username = new NpgsqlConnectionStringBuilder(connectionString).Username!;
                await RunAsync(a, ["pg_dump", "-U", username, "-Fc", "-f", DumpPath, Database]);
                _dump = await a.ReadFileAsync(DumpPath, Token);
            }
            finally
            {
                await a.DisposeAsync();
            }
        }

        /// <summary>An empty database on the class's own server (autovacuum off).</summary>
        public Task<string> CreateDatabaseAsync() =>
            CreateDatabaseAsync(_server ?? throw PostgresFixture.Unavailable(), "t_" + Guid.NewGuid().ToString("N"));

        /// <summary>A fresh server B (autovacuum off) with A's dump restored into it, as the restore runbook does.</summary>
        public async Task<RestoredServer> RestoreAsync()
        {
            var dump = _dump ?? throw PostgresFixture.Unavailable();
            var b = await StartQuietServerAsync();
            try
            {
                var connectionString = await CreateDatabaseAsync(b, Database);
                await b.CopyAsync(dump, DumpPath, ct: Token);
                var username = new NpgsqlConnectionStringBuilder(connectionString).Username!;
                await RunAsync(b, ["pg_restore", "-U", username, "-d", Database, "--exit-on-error", DumpPath]);
                return new RestoredServer(b, connectionString);
            }
            catch
            {
                await b.DisposeAsync();
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_server is not null)
            {
                await _server.DisposeAsync();
            }
        }

        private static async Task<string> CreateDatabaseAsync(PostgreSqlContainer container, string name)
        {
            await using (var connection = new NpgsqlConnection(container.GetConnectionString()))
            {
                await connection.OpenAsync(Token);
                await ExecuteAsync(connection, $"CREATE DATABASE \"{name}\"");
            }

            return new NpgsqlConnectionStringBuilder(container.GetConnectionString())
            {
                Database = name,
                ConnectionIdleLifetime = 2,
                ConnectionPruningInterval = 1,
            }.ConnectionString;
        }

        private static async Task RunAsync(PostgreSqlContainer container, string[] command)
        {
            var result = await container.ExecAsync(command, Token);
            Assert.True(result.ExitCode == 0, $"{string.Join(' ', command)} failed ({result.ExitCode}): {result.Stderr}");
        }
    }

    /// <summary>A restored server B; disposing removes the container.</summary>
    public sealed class RestoredServer(PostgreSqlContainer container, string connectionString) : IAsyncDisposable
    {
        public string ConnectionString { get; } = connectionString;

        public NpgsqlDataSource DataSource { get; } = NpgsqlDataSource.Create(connectionString);

        public async ValueTask DisposeAsync()
        {
            await DataSource.DisposeAsync();
            await container.DisposeAsync();
        }
    }
}
