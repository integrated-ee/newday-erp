using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using Npgsql;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReversedOutput.ReversedOutputKit;

namespace NewDay.Modules.Manufacturing.Tests.ReversedOutput;

/// <summary>
/// #910 on PostgreSQL 17: both cost workers as the hosted services the server runs (MF365), and two databases that the code before
/// the fix wrote (MF363, MF370). Every test makes its own database. Needs Docker.
/// </summary>
public sealed class ReversedOutputPostgresTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private static readonly CommandContext Ctx = TestContexts.Default;

    /// <summary>The cost workers may add this many events to the histories below; example A alone passed it in seconds.</summary>
    private const int EventBound = 300;

    private static async Task<ExecutionResult> OkAsync(PostgresKernel pg, Command command)
    {
        var result = await pg.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        return result;
    }

    // --- MF365 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task MF365_the_hosted_workers_come_to_rest_after_examples_A_and_the_two_orders()
    {
        // [SCENARIO] MF365: InventoryModule and ManufacturingModule register their services as the server does. MF355's two orders
        // at PLANT and example A at SHOP, whose stock is another stream, are posted while both run.
        var database = await postgres.CreateDatabaseAsync();
        await using var pg = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions { Time = new FixedClock(ClockNow) }, Ct);
        foreach (var command in Givens().Concat(KitGivens()))
        {
            await OkAsync(pg, command);
        }

        using var host = HostOf(pg, database);
        await host.StartAsync(Ct);
        try
        {
            var orders = new List<string>();
            async Task<string> OrderAsync(decimal screws, string location)
            {
                var no = OrderNo(await OkAsync(pg, CreateOrder(K, 2m, Nov(2), location: location)));
                await OkAsync(pg, Release(no, Nov(2)));
                await OkAsync(pg, Consume(no, Nov(2), new ProductionConsumptionLine(screws, ComponentLineNo: 1, LocationCode: Plant)));
                orders.Add(no);
                return no;
            }

            async Task<string> OutAsync(string no, int day) => PostingNo(await OkAsync(pg, Output(no, Nov(day), 1m)));

            var (mo1, mo2, a) = (await OrderAsync(100m, Plant), await OrderAsync(160m, Plant), await OrderAsync(100m, Shop));
            var (first1, first2, firstA) = (await OutAsync(mo1, 3), await OutAsync(mo2, 3), await OutAsync(a, 3));
            await OkAsync(pg, IssueKits(Nov(4), 2m));
            await OkAsync(pg, IssueKits(Nov(4), 1m, Shop));
            await OutAsync(mo2, 5);
            await OutAsync(a, 5);
            await OkAsync(pg, ReversePosting(first1, Nov(6)));
            await OkAsync(pg, ReversePosting(firstA, Nov(6)));
            await OutAsync(mo1, 7);
            await OkAsync(pg, ReversePosting(first2, Nov(8)));
            await RestAsync(pg);
            foreach (var no in orders)
            {
                await OkAsync(pg, CloseOrder(no, Nov(10)));
            }

            await RestAsync(pg);
        }
        finally
        {
            await host.StopAsync(Ct);
        }

        var entries = (await pg.ReadJournalAsync(Ct)).Select(e => e.Entry).ToArray();
        Assert.Equal(new Balances(-36.00m, 0.00m, 0.00m, 18.00m, 18.00m), Of(entries));
        Assert.Equal([("MO-1", 11.00m), ("MO-2", 2.00m), ("MO-3", 5.00m)], DifferencesOf(entries));
        Assert.All(entries, e => Assert.Equal(0m, e.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount)));
        Assert.Equal(Canon(await pg.ReplayAsync(Ct)), Canon(await pg.StreamsAsync(Ct)));
    }

    private static (string Order, decimal Amount)[] DifferencesOf(IEnumerable<JournalEntry> entries) =>
    [
        .. entries.SelectMany(e => e.Lines).Where(l => l.Ledger is null && l.Account == CostDifference)
            .GroupBy(l => l.CostObject!.Id, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => (g.Key, g.Sum(l => l.Amount.Amount))),
    ];

    private static string Canon(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) =>
        Json(streams.OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => new { stream = s.Key.ToString(), s.Value.Version, s.Value.State }).ToArray());

    /// <summary>Both workers as the server registers them, polling every 50 ms, without their period-end passes.</summary>
    private static IHost HostOf(PostgresKernel pg, string database)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Testing", DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [InventoryServer.PollIntervalKey] = "00:00:00.050",
            [InventoryServer.CyclePassIntervalKey] = "00:00:00",
            [ManufacturingServer.PollIntervalKey] = "00:00:00.050",
            [ManufacturingServer.PeriodEndPassIntervalKey] = "00:00:00",
        });
        builder.Services.AddLogging();
        builder.Services.AddSingleton<IKernel>(pg);
        builder.Services.AddSingleton(pg.Catalog);
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(database));
        var context = new HostedModuleContext(builder.Configuration, builder.Environment, TestModules(), HasDatabase: true);
        new InventoryModule().AddServices(builder.Services, context);
        new ManufacturingModule().AddServices(builder.Services, context);
        return builder.Build();
    }

    /// <summary>
    /// Waits until every item and order has costed its postings and applied its notices, and nothing is added for a second.
    /// Fails as soon as the workers have added more than <see cref="EventBound"/> events.
    /// </summary>
    private static async Task RestAsync(PostgresKernel pg)
    {
        var start = (await pg.ReadLogAsync(Ct)).Count;
        var (last, since) = (start, DateTimeOffset.UtcNow);
        for (var until = since.AddSeconds(60); ; await Task.Delay(100, Ct))
        {
            var count = (await pg.ReadLogAsync(Ct)).Count;
            Assert.True(count - start <= EventBound, $"The hosted workers do not come to rest (#910): they added {count - start} events.");
            if (count != last)
            {
                (last, since) = (count, DateTimeOffset.UtcNow);
            }

            var streams = await pg.StreamsAsync(Ct);
            var pending = new CloseFootprint.CloseKit.Scan(streams).Orders.Any(o => o.PendingDate is not null)
                || streams.Values.Select(s => s.State).OfType<CostInboxState>().Any(i => i.Applied < i.Counter)
                || new[] { (ScrewF, Plant), (K, Plant), (K, Shop) }.Any(s => Behind(streams, s.Item1, s.Item2));
            if (!pending && DateTimeOffset.UtcNow - since > TimeSpan.FromSeconds(1))
            {
                return;
            }

            Assert.True(DateTimeOffset.UtcNow < until, "The hosted workers were not at rest within 60 s.");
        }
    }

    /// <summary>A stock movement of the item has no cost line yet.</summary>
    private static bool Behind(IReadOnlyDictionary<StreamId, StreamSnapshot> streams, string item, string location)
    {
        var costed = streams.Values.Select(s => s.State).OfType<CostLineState>().Where(c => c.Stream == InventoryM2Streams.StockTarget(item, location)).Select(c => c.Version).ToHashSet();
        return streams.Values.Select(s => s.State).OfType<StockMovementRow>().Any(m => m.ItemNo == item && m.LocationCode == location && !costed.Contains(m.Version));
    }

    // --- MF363 --------------------------------------------------------------------------------------------------------------

    private const string Fixture = "before-910-looping-and-settled.json.gz";

    [Fact]
    public async Task MF363_an_order_that_loops_and_one_settled_the_old_way_get_the_new_values_with_their_next_batch()
    {
        // [SCENARIO] MF363. The fixture is every kernel table of a database that 620307c3 (schema 21, before the fix) wrote with both
        // workers running: MO-1 is example C at PLANT, closed and at rest with 14.00 in stock; MO-2 is example A at SHOP, closed and
        // stopped in the middle of the loop with a notice waiting.
        var database = await RestoreAsync();
        await using var pg = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions { Time = new FixedClock(ClockNow) }, Ct);
        var before = (await pg.ReadJournalAsync(Ct)).Select(e => e.Entry).ToArray();
        Assert.Equal((14.00m, 0m), (Kits(before, Plant), Of(before).CostDifference4059));
        Assert.Contains((await pg.StreamsAsync(Ct)).Values.Select(s => s.State).OfType<CostInboxState>(), i => i.Applied < i.Counter);

        await DrainAsync(pg);

        var rested = (await pg.ReadJournalAsync(Ct)).Select(e => e.Entry).ToArray();
        Assert.Equal((0.00m, 0.00m, 5.00m), (Kits(rested, Shop), WipOf(rested, "MO-2"), DifferencesOf(rested).Single(d => d.Order == "MO-2").Amount));

        // The next cost of the screws, 3.00 for each order, is the next batch of MO-1.
        await OkAsync(pg, LateCost(Dec(5), 3.00m));
        await DrainAsync(pg);

        var after = (await pg.ReadJournalAsync(Ct)).Select(e => e.Entry).ToArray();
        Assert.Equal((13.00m, 0.00m, 0.00m, 0.00m), (Kits(after, Plant), Kits(after, Shop), WipOf(after, "MO-1"), WipOf(after, "MO-2")));
        Assert.Equal([("MO-1", 4.00m), ("MO-2", 8.00m)], DifferencesOf(after));
        Assert.All(after, e => Assert.Equal(0m, e.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount)));
        var count = (await pg.ReadLogAsync(Ct)).Count;
        await DrainAsync(pg);
        Assert.Equal(count, (await pg.ReadLogAsync(Ct)).Count);
        Assert.Equal(Canon(await pg.ReplayAsync(Ct)), Canon(await pg.StreamsAsync(Ct)));
    }

    // --- MF370 --------------------------------------------------------------------------------------------------------------

    private const string TwoOutputsFixture = "before-910-two-outputs-and-an-open-order.json.gz";

    [Fact]
    public async Task MF370_an_open_order_and_a_reversed_posting_of_two_outputs_costed_the_old_way()
    {
        // [SCENARIO] MF370. The fixture is every kernel table of a database that the code before the fix (schema 21) wrote with both
        // workers caught up. MO-1 at PLANT is MF368's order, closed on 10 Nov: the 10.80 that its reversal's kits and dust cost more
        // is in the value of its new kits, 15.80 instead of 5.00. MO-2 at SHOP is example C with its 10 kits out, open: they
        // stand at 14.00.
        const string dust = "DUST";
        var database = await RestoreAsync(TwoOutputsFixture);
        await using var pg = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions { Time = new FixedClock(ClockNow) }, Ct);
        async Task AssertAsync(decimal kits, decimal shop, (string Order, decimal Amount)[] booked, (string Item, decimal Difference)[] shown)
        {
            var entries = (await pg.ReadJournalAsync(Ct)).Select(e => e.Entry).ToArray();
            Assert.Equal((kits, 5.00m, shop), (Kits(entries, Plant), Stock(entries, dust), Kits(entries, Shop)));
            Assert.Equal((0.00m, 0.00m), (WipOf(entries, "MO-1"), WipOf(entries, "MO-2")));
            Assert.Equal(booked, DifferencesOf(entries));
            var states = (await pg.StreamsAsync(Ct)).Values.Select(s => s.State).OfType<ProductionCostState>().OrderBy(c => c.OrderNo, StringComparer.Ordinal);
            Assert.Equal(shown, states.SelectMany(c => c.Outputs).Where(o => o.Reversed).Select(o => (o.ItemNo, o.ReversalDifference)));
        }

        // Nothing is touched, and no difference is shown, until an order's next batch.
        await DrainAsync(pg);
        await AssertAsync(15.80m, 14.00m, [], [(K, 0m), (dust, 0m), (K, 0m)]);

        // The open order's next batch is its close.
        await OkAsync(pg, CloseOrder("MO-2", Nov(12)));
        await DrainAsync(pg);
        await AssertAsync(15.80m, 10.00m, [("MO-2", 4.00m)], [(K, 0m), (dust, 0m), (K, 4.00m)]);

        // The closed order's is the next cost of its screws. The old code posted what a reversal cost more as one amount, so it is the
        // first output's here (MF368: 8.80 and 2.00); the order's 10.80 is exact.
        await OkAsync(pg, LateCost(Dec(5), 3.00m));
        await DrainAsync(pg);
        await AssertAsync(8.00m, 13.00m, [("MO-1", 10.80m), ("MO-2", 4.00m)], [(K, 10.80m), (dust, 0m), (K, 4.00m)]);

        var count = (await pg.ReadLogAsync(Ct)).Count;
        await DrainAsync(pg);
        Assert.Equal(count, (await pg.ReadLogAsync(Ct)).Count);
        Assert.Equal(Canon(await pg.ReplayAsync(Ct)), Canon(await pg.StreamsAsync(Ct)));
    }

    private static decimal Stock(IEnumerable<JournalEntry> entries, string item) =>
        entries.SelectMany(e => e.Lines).Where(l => l.Ledger is null && l.Stock?.Item == item).Sum(l => l.Amount.Amount);

    private static decimal Kits(IEnumerable<JournalEntry> entries, string location) =>
        entries.SelectMany(e => e.Lines).Where(l => l.Ledger is null && l.Account == FinishedGoods && l.Stock == new StockRef(K, location)).Sum(l => l.Amount.Amount);

    private static decimal WipOf(IEnumerable<JournalEntry> entries, string order) =>
        entries.SelectMany(e => e.Lines).Where(l => l.Ledger is null && l.Account == Wip && l.CostObject == ProductionRef(order)).Sum(l => l.Amount.Amount);

    /// <summary>The whole log to two new workers, then what they add; fails past <see cref="EventBound"/>.</summary>
    private static async Task DrainAsync(PostgresKernel pg)
    {
        var (costing, production) = (new CostingWorker(pg, pg, Ctx.Tenant), new ProductionCostingWorker(pg, pg, Ctx.Tenant) { Explain = new ExplainService(pg.Catalog, pg) });
        var log = await pg.ReadLogAsync(Ct);
        var start = log.Count;
        for (var delivered = 0; delivered < log.Count; log = await pg.ReadLogAsync(Ct))
        {
            Assert.True(log.Count - start <= EventBound, $"The workers do not come to rest (#910): they added {log.Count - start} events.");
            for (; delivered < log.Count; delivered++)
            {
                await costing.HandleAsync(log[delivered], Ct);
                await production.HandleAsync(log[delivered], Ct);
            }
        }
    }

    /// <summary>A database holding exactly the fixture, as Perf515.CostRowUpgradePostgresTests restores its own.</summary>
    private async Task<string> RestoreAsync(string fixture = Fixture)
    {
        await using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "ReversedOutput", "Fixtures", fixture));
        await using var gzip = new GZipStream(file, CompressionMode.Decompress);
        var dump = (await JsonSerializer.DeserializeAsync<Dictionary<string, string>>(gzip, cancellationToken: Ct))!;
        var database = await postgres.CreateDatabaseAsync();
        await using var source = NpgsqlDataSource.Create(database);
        await KernelSchema.MigrateToAsync(source, int.Parse(dump["$schema"], CultureInfo.InvariantCulture), Ct);

        await using var connection = await source.OpenConnectionAsync(Ct);
        async Task RunAsync(string sql, string? rows = null)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            if (rows is not null)
            {
                command.Parameters.AddWithValue("rows", rows);
            }

            await command.ExecuteNonQueryAsync(Ct);
        }

        await RunAsync("SET session_replication_role = replica");
        foreach (var (table, rows) in dump.Where(t => !t.Key.StartsWith('$') && t.Key != "kernel_schema_version"))
        {
            await RunAsync($"DELETE FROM \"{table}\"");
            await RunAsync($"INSERT INTO \"{table}\" OVERRIDING SYSTEM VALUE SELECT * FROM json_populate_recordset(null::\"{table}\", @rows::json)", rows);
        }

        await RunAsync(
            """
            DO $$
            DECLARE c record;
            BEGIN
              FOR c IN SELECT table_name, column_name FROM information_schema.columns
                        WHERE table_schema = 'public' AND (column_default LIKE 'nextval%' OR is_identity = 'YES') LOOP
                EXECUTE format('SELECT setval(pg_get_serial_sequence(%L, %L), coalesce((SELECT max(%I) FROM %I), 0) + 1, false)',
                               c.table_name, c.column_name, c.column_name, c.table_name);
              END LOOP;
            END $$;
            SET session_replication_role = origin;
            """);

        await PostgresPersonalDataKeyStore.CreateAsync(PostgresPersonalDataKeyStore.DefaultConnectionString(database), Ct);
        await using var keys = NpgsqlDataSource.Create(PostgresPersonalDataKeyStore.DefaultConnectionString(database));
        await using var insert = keys.CreateCommand("INSERT INTO personal_data_key SELECT * FROM json_populate_recordset(null::personal_data_key, @rows::json)");
        insert.Parameters.AddWithValue("rows", dump["$keys"]);
        await insert.ExecuteNonQueryAsync(Ct);
        return database;
    }
}
