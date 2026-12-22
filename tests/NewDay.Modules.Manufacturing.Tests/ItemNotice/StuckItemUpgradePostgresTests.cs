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
using static NewDay.Modules.Manufacturing.Tests.ItemNotice.ItemNoticeKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.ItemNotice;

/// <summary>
/// #924, COST121 (docs/specs/costing.md, "Pending items are tried again"): books that a version before #889 left stuck finish by
/// themselves once this version starts. The fixture is every kernel table of a PostgreSQL database that main at 88155e7
/// (schema 21, before #889 and before the close rows of #771) wrote: COST76's history, then both cost services of that version
/// until each had read the whole log. KIT at PLANT has two movements and three notices left, and no event waits for anyone.
/// (Made by a throwaway test on a main worktree: <c>json_agg</c> of every public table, and of the key database's
/// <c>personal_data_key</c> as <c>$keys</c>.) Every test makes its own database. Needs Docker.
/// </summary>
public sealed class StuckItemUpgradePostgresTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private const string Fixture = "main-88155e7-stuck-item.json.gz";

    private static readonly CommandContext Ctx = TestContexts.Default;

    [Fact]
    public async Task COST121_books_left_stuck_by_an_earlier_version_finish_after_the_start()
    {
        // [SCENARIO] COST121: the server starts with both cost services and nobody sends or posts anything.
        var (database, pg) = await StuckAsync();
        await using var kernel = pg;
        using var host = HostOf(pg, database);
        await host.StartAsync(Ct);
        try
        {
            for (var until = DateTimeOffset.UtcNow.AddSeconds(30); AllFacts(await pg.StreamsAsync(Ct)).Any(f => f.Rows.Count + f.Notices.Count > 0); await Task.Delay(100, Ct))
            {
                Assert.True(DateTimeOffset.UtcNow < until, "KIT at PLANT was still pending 30 s after the start.");
            }
        }
        finally
        {
            await host.StopAsync(Ct);
        }

        await AssertFinishedAsync(pg);
    }

    [Fact]
    public async Task COST121_one_pass_finishes_them()
    {
        // [SCENARIO] COST121 without the host: one pass sends COST76's batches in their order, and the next has nothing to do.
        var (_, pg) = await StuckAsync();
        await using var kernel = pg;
        var before = BatchesOf(await pg.ReadLogAsync(Ct), K, Plant).Length;
        var worker = new CostingWorker(pg, pg, Ctx.Tenant);
        var attempts = new List<CostBatchAttempt>();

        await worker.CostPendingAsync([Company], attempts, Ct);

        Assert.All(attempts, a => Assert.Equal((K, Plant, CostBatchOutcome.Committed), (a.ItemNo, a.LocationCode, a.Outcome)));
        Assert.Equal(["2-2", "3-3", "n1-1"], BatchesOf(await pg.ReadLogAsync(Ct), K, Plant).Skip(before).Take(3));
        await AssertFinishedAsync(pg);
        attempts.Clear();
        await worker.CostPendingAsync([Company], attempts, Ct);
        Assert.Empty(attempts);
    }

    private async Task<(string Database, PostgresKernel Kernel)> StuckAsync()
    {
        var database = await RestoreAsync();
        var pg = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions { Time = new FixedClock(ClockNow) }, Ct);
        var left = Assert.Single(AllFacts(await pg.StreamsAsync(Ct)), f => f.Rows.Count + f.Notices.Count > 0);
        Assert.Equal((K, Plant, 2, 3), (left.Item, left.Location, left.Rows.Count, left.Notices.Count));
        Assert.True(left.IsStuck);
        return (database, pg);
    }

    /// <summary>Nothing is pending, each month has the amounts of COST76, a replay gives the same state and both months close.</summary>
    private static async Task AssertFinishedAsync(PostgresKernel pg)
    {
        var streams = await pg.StreamsAsync(Ct);
        AssertCaughtUp(streams);
        var journal = (await pg.ReadJournalAsync(Ct)).Select(e => e.Entry).ToArray();
        Assert.Equal(Amounts(JournalOf(NeverBehind(Of("issue")))), Amounts(journal));
        Assert.All(journal, e => Assert.Equal(0m, e.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount)));
        Assert.Equal(Canon(await pg.ReplayAsync(Ct)), Canon(streams));
        foreach (var month in new[] { Nov1, Dec1 })
        {
            var closed = await pg.ExecuteAsync(Ctx, CommandPlan.Of(new ClosePeriod(Id(), month)), Ct);
            Assert.True(closed.Committed, Json(closed.Errors));
        }
    }

    private static string Canon(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) =>
        Json(streams.OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => new { stream = s.Key.ToString(), s.Value.Version, s.Value.State }).ToArray());

    /// <summary>Both cost services as the server registers them. Of their passes only the one over pending items runs, at the start.</summary>
    private static IHost HostOf(PostgresKernel pg, string database)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Testing", DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [InventoryServer.PollIntervalKey] = "00:00:00.050",
            [InventoryServer.CyclePassIntervalKey] = "00:00:00",
            [InventoryServer.PendingPassIntervalKey] = "01:00:00",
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

    /// <summary>A database holding exactly the fixture, as Perf515.CostRowUpgradePostgresTests restores its own.</summary>
    private async Task<string> RestoreAsync()
    {
        await using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "ItemNotice", "Fixtures", Fixture));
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
