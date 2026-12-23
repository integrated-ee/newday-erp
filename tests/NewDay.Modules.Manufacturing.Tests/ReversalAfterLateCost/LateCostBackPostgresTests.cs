using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using Npgsql;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReversalAfterLateCost.LateCostBackKit;

namespace NewDay.Modules.Manufacturing.Tests.ReversalAfterLateCost;

/// <summary>
/// #911 on PostgreSQL 17: the workers over the committed log, and books that the code before the fix wrote. Every test makes its own
/// database. Needs Docker.
/// </summary>
public sealed class LateCostBackPostgresTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private const int FixtureSchema = 21;

    private static readonly CommandContext Ctx = TestContexts.Default;

    /// <summary>An app server with new workers, each with its own place in the log.</summary>
    internal sealed class Server(PostgresKernel kernel) : IAsyncDisposable
    {
        private readonly CostingWorker _costing = new(kernel, kernel, Ctx.Tenant);
        private readonly ProductionCostingWorker _production = new(kernel, kernel, Ctx.Tenant);
        private int _delivered;

        public PostgresKernel Kernel => kernel;

        public static async Task<Server> StartAsync(string database) =>
            new(await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions { Time = new FixedClock(ClockNow) }, Ct));

        public async Task PostAsync(Command command)
        {
            var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        }

        public async Task RunAsync(params IEnumerable<Command> commands)
        {
            foreach (var command in commands)
            {
                await PostAsync(command);
                await CostAsync();
            }
        }

        public async Task CostAsync()
        {
            for (var (log, round) = (await kernel.ReadLogAsync(Ct), 1); _delivered < log.Count; (log, round) = (await kernel.ReadLogAsync(Ct), NextRound(round)))
            {
                for (; _delivered < log.Count; _delivered++)
                {
                    await _costing.HandleAsync(log[_delivered], Ct);
                    await _production.HandleAsync(log[_delivered], Ct);
                }
            }
        }

        public async Task<JournalEntry[]> JournalAsync() => [.. (await kernel.ReadJournalAsync(Ct)).Select(e => e.Entry)];

        public async Task<decimal> BalanceAsync(string account, StockRef? stock = null) =>
            (await JournalAsync()).SelectMany(e => e.Lines).Where(l => l.Ledger is null && l.Account == account && (stock is null || l.Stock == stock)).Sum(l => l.Amount.Amount);

        public ValueTask DisposeAsync() => kernel.DisposeAsync();
    }

    private static string Canon(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) =>
        Json(streams.OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => new { stream = s.Key.ToString(), s.Value.Version, s.Value.State }).ToArray());

    private static async Task<string> EverythingAsync(PostgresKernel pg) =>
        Json(new { log = (await pg.ReadLogAsync(Ct)).Count, journal = (await pg.ReadJournalAsync(Ct)).Count, streams = Canon(await pg.StreamsAsync(Ct)) });

    /// <summary>Every entry sums to zero, a replay rebuilds the state, and every event again to a new server changes nothing.</summary>
    internal static async Task AssertSettledAsync(Server server, string database)
    {
        Assert.All(await server.JournalAsync(), e => Assert.Equal(0m, e.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount)));
        Assert.Equal(Canon(await server.Kernel.ReplayAsync(Ct)), Canon(await server.Kernel.StreamsAsync(Ct)));
        var settled = await EverythingAsync(server.Kernel);
        await using var other = await Server.StartAsync(database);
        await other.CostAsync();
        Assert.Equal(settled, await EverythingAsync(other.Kernel));
    }

    [Theory]
    [InlineData(Paste, "issue")]
    [InlineData(Paste, "consumption")]
    [InlineData(W, "shipment")]
    [InlineData(W, "transfer")]
    [InlineData(Ctrl, "purchase return")]
    public async Task On_PostgreSQL_the_balances_are_as_if_the_goods_had_never_left(string item, string path)
    {
        // [SCENARIO] COST83 and COST87 on PostgreSQL, freight before and after the reversal.
        var taken = Of(item, path);
        var (first, last) = (Freight(item, "F-1", Nov(10)), Freight(item, "F-2", Nov(14)));
        var database = await postgres.CreateDatabaseAsync();
        await using var server = await Server.StartAsync(database);
        await server.RunAsync([.. Givens(), .. GStockM2(), .. BoughtGoods(), .. taken.Take, first, taken.Back, last]);

        Assert.Equal(Balances(JournalOf(Company(BoughtGoods(), first, last))), Balances(await server.JournalAsync()));
        await AssertSettledAsync(server, database);
    }

    [Fact]
    public async Task On_PostgreSQL_two_servers_bring_the_share_back_once()
    {
        // [SCENARIO] #911, concurrency: two app servers cost the late cost and the reversal at the same time.
        var taken = KitsTaken("consumption", Nov(29), Dec(5));
        var database = await postgres.CreateDatabaseAsync();
        await using var one = await Server.StartAsync(database);
        await one.RunAsync([.. Givens(), .. GStockM2(), .. Kits(), .. taken.Take]);
        await one.PostAsync(LateScrew(Nov(30)));
        await one.PostAsync(taken.Back);
        await using var two = await Server.StartAsync(database);

        await Task.WhenAll(Task.Run(one.CostAsync, Ct), Task.Run(two.CostAsync, Ct));

        // What one of them left because the other was ahead comes with the events the other committed.
        await one.CostAsync();
        await two.CostAsync();
        Assert.Equal(Balances(JournalOf(Company(Kits(), LateScrew(Nov(30))))), Balances(await one.JournalAsync()));
        await AssertSettledAsync(one, database);
    }

    // --- books of before the fix (COST91) ---------------------------------------------------------------------------------------

    /// <summary>
    /// A database exactly as the code before #911 left it: <c>Fixtures/main-fa155d6e-shares-left.json.gz</c> holds every kernel
    /// table after <see cref="BooksOfBefore"/> and <see cref="NotCostedBefore"/> ran on main at fa155d6e (schema 21). Made and
    /// loaded as Perf515's fixture (<c>CostRowUpgradePostgresTests</c>).
    /// </summary>
    private Task<string> DatabaseOfBeforeAsync() => LoadAsync(postgres, Path.Combine("ReversalAfterLateCost", "Fixtures", "main-fa155d6e-shares-left.json.gz"));

    /// <summary>A new database with the tables of a fixture file (schema 21).</summary>
    internal static async Task<string> LoadAsync(ManufacturingPostgres postgres, string fixture)
    {
        await using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, fixture));
        await using var gzip = new GZipStream(file, CompressionMode.Decompress);
        var dump = (await JsonSerializer.DeserializeAsync<Dictionary<string, string>>(gzip, cancellationToken: Ct))!;
        Assert.Equal(FixtureSchema.ToString(CultureInfo.InvariantCulture), dump["$schema"]);
        var database = await postgres.CreateDatabaseAsync();
        await using var source = NpgsqlDataSource.Create(database);
        await KernelSchema.MigrateToAsync(source, FixtureSchema, Ct);
        await using var connection = await source.OpenConnectionAsync(Ct);
        await using (var replica = new NpgsqlCommand("SET session_replication_role = replica", connection))
        {
            await replica.ExecuteNonQueryAsync(Ct);
        }

        foreach (var (table, rows) in dump.Where(t => !t.Key.StartsWith('$') && t.Key != "kernel_schema_version"))
        {
            await using var insert = new NpgsqlCommand($"DELETE FROM \"{table}\"; INSERT INTO \"{table}\" SELECT * FROM json_populate_recordset(null::\"{table}\", @rows::json)", connection);
            insert.Parameters.AddWithValue("rows", rows);
            await insert.ExecuteNonQueryAsync(Ct);
        }

        await using (var sequences = new NpgsqlCommand(
            """
            DO $$
            DECLARE c record;
            BEGIN
              FOR c IN SELECT table_name, column_name FROM information_schema.columns
                        WHERE table_schema = 'public' AND column_default LIKE 'nextval%' LOOP
                EXECUTE format('SELECT setval(pg_get_serial_sequence(%L, %L), coalesce((SELECT max(%I) FROM %I), 0) + 1, false)',
                               c.table_name, c.column_name, c.column_name, c.table_name);
              END LOOP;
            END $$;
            SET session_replication_role = origin;
            """, connection))
        {
            await sequences.ExecuteNonQueryAsync(Ct);
        }

        var keyStore = PostgresPersonalDataKeyStore.DefaultConnectionString(database);
        await PostgresPersonalDataKeyStore.CreateAsync(keyStore, Ct);
        await using var keys = NpgsqlDataSource.Create(keyStore);
        await using var key = keys.CreateCommand("INSERT INTO personal_data_key SELECT * FROM json_populate_recordset(null::personal_data_key, @rows::json)");
        key.Parameters.AddWithValue("rows", dump["$keys"]);
        await key.ExecuteNonQueryAsync(Ct);
        return database;
    }

    [Fact]
    public async Task COST91_shares_left_behind_before_the_fix_stay_until_a_person_moves_them_and_later_costs_bring_only_their_own()
    {
        // [SCENARIO] COST91. The books hold 2.00 on 4000 (PASTE), 2.00 on 4010 (WIDGET) and 1.00 in MO-1's WIP, for goods that came
        // back before the fix. S-1's reversal was not costed yet.
        var database = await DatabaseOfBeforeAsync();
        await using var server = await Server.StartAsync(database);
        var (paste, widget, controller) = (new StockRef(Paste, Plant), new StockRef(W, Plant), new StockRef(Ctrl, Plant));
        var issues = await server.BalanceAsync(Adjustment);
        async Task<decimal[]> BooksAsync() =>
        [
            await server.BalanceAsync(InventoryAccount, paste), await server.BalanceAsync(InventoryAccount, widget), await server.BalanceAsync(InventoryAccount, controller),
            await server.BalanceAsync(Adjustment) - issues, await server.BalanceAsync(Cogs), await server.BalanceAsync(Wip),
        ];
        // C-1 to C-5 cost 1,150.00. S-1 and S-2 cost 4.00 and 5.00 of freight; 2.50 of it is still on 4000.
        Assert.Equal([22.00m, 23.00m, 1156.50m, 0m, 2.00m, 1.00m], await BooksAsync());

        // New workers get every event again: only S-1's reversal is costed, by the new rule.
        await server.CostAsync();
        Assert.Equal([22.00m, 23.00m, 1159.00m, -2.50m, 2.00m, 1.00m], await BooksAsync());

        // Later freight on the same receipts is all in stock: it neither adds to the old rests nor takes them back.
        await server.RunAsync(Freight(Paste, "F-4", Nov(14)), Freight(W, "F-5", Nov(14)), Freight(Ctrl, "F-6", Nov(14)));
        Assert.Equal([27.00m, 28.00m, 1164.00m, -2.50m, 2.00m, 1.00m], await BooksAsync());
        await AssertSettledAsync(server, database);

        // A person moves a rest into stock: the units out and in again at what they cost plus the rest, both against its account.
        await MoveAsync(Paste, paste, Adjustment, 2.00m);
        await MoveAsync(W, widget, Cogs, 2.00m);
        Assert.Equal([29.00m, 30.00m, 1164.00m, -4.50m, 0m, 1.00m], await BooksAsync());

        // MO-1 put nothing out: closing it posts what is left in its WIP as abnormal loss (E1).
        await server.RunAsync(CloseOrder(Mo1, Nov(20)));
        Assert.Equal([29.00m, 30.00m, 1164.00m, -4.50m, 0m, 0m], await BooksAsync());
        Assert.Equal(1.00m, await server.BalanceAsync(AbnormalLoss));
        await AssertSettledAsync(server, database);

        async Task MoveAsync(string item, StockRef stock, string account, decimal rest)
        {
            var before = await server.BalanceAsync(InventoryAccount, stock);
            await server.RunAsync(StockOut(Nov(16), Plant, new StockIssueLine(item, 4m, OffsetAccount: account)));
            var cost = before - await server.BalanceAsync(InventoryAccount, stock);
            await server.RunAsync(StockIn(Nov(16), Plant, RLine(item, 4m, (cost + rest) / 4m, offset: account)));
        }
    }
}
