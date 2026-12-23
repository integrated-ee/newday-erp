using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Npgsql;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.Perf515;

/// <summary>
/// #515 review blocker, erratum E91: a database written before #515, whose production cost rows are versioned records,
/// keeps working after the upgrade. The fixture <c>Fixtures/main-986b4399-k-order.json.gz</c> is every kernel table of a
/// PostgreSQL database that main at 986b4399 (schema 13) wrote, with both cost workers running: the M2 givens, G-STOCK
/// with CTRL, then MO-1 (K 10, PLANT) created and released on 2 Nov and SW 50 consumed twice on 2 Nov. Its
/// <c>manufacturing.production-cost</c> row for MO-1 is a record at version 3 (one version per batch), with the
/// <c>production.cost-applied</c> events and audits of those batches. (Made by a throwaway test on a main worktree: run
/// the commands through <c>PostgresKernel</c> with a fixed clock at 31 Oct 2026 and both workers drained after each, then
/// <c>json_agg</c> of every public table, and of the key database's <c>personal_data_key</c> as <c>$keys</c>.)
/// <para>
/// The test loads it into an empty database migrated to 13, starts the kernel with the current modules (migrating to 14),
/// costs MO-1 again (outputs of 4 and 6), rebuilds the projections, and checks that replay equals the stored state, that
/// the rebuild changed no stored state, that a later batch still commits, and that the ledger equals an in-memory run of
/// the same commands on the current code from the start (so the old record was taken as the order's baseline exactly).
/// Needs Docker.
/// </para>
/// </summary>
public sealed class CostRowUpgradePostgresTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private const string Order = "MO-1";
    private const int FixtureSchema = 13;

    private static readonly CommandContext Ctx = TestContexts.Default;

    private static string FixturePath => Path.Combine(AppContext.BaseDirectory, "Perf515", "Fixtures", "main-986b4399-k-order.json.gz");

    private static Dictionary<string, string> ReadFixture()
    {
        using var file = File.OpenRead(FixturePath);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Dictionary<string, string>>(gzip)!;
    }

    /// <summary>A database holding exactly what main wrote: schema 13, every table's rows, the sequences past their rows.</summary>
    private async Task<string> MainDatabaseAsync()
    {
        var dump = ReadFixture();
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
            await using var clear = new NpgsqlCommand($"DELETE FROM \"{table}\"", connection);
            await clear.ExecuteNonQueryAsync(Ct);
            await using var insert = new NpgsqlCommand($"INSERT INTO \"{table}\" SELECT * FROM json_populate_recordset(null::\"{table}\", @rows::json)", connection);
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

        // The subjects' data keys live in their own database next to the tenant's (the kernel's default key store).
        await PostgresPersonalDataKeyStore.CreateAsync(PostgresPersonalDataKeyStore.DefaultConnectionString(database), Ct);
        await using (var keys = NpgsqlDataSource.Create(PostgresPersonalDataKeyStore.DefaultConnectionString(database)))
        await using (var insert = keys.CreateCommand("INSERT INTO personal_data_key SELECT * FROM json_populate_recordset(null::personal_data_key, @rows::json)"))
        {
            insert.Parameters.AddWithValue("rows", dump["$keys"]);
            await insert.ExecuteNonQueryAsync(Ct);
        }

        return database;
    }

    private static async Task<List<ProductionCostBatchAttempt>> DrainAsync(PostgresKernel pg, CostingWorker costing, ProductionCostingWorker production, int from = 0)
    {
        var attempts = new List<ProductionCostBatchAttempt>();
        var delivered = from;
        for (var round = 1; ; round = NextRound(round))
        {
            var log = await pg.ReadLogAsync(Ct);
            if (delivered >= log.Count)
            {
                return attempts;
            }

            for (; delivered < log.Count; delivered++)
            {
                await costing.HandleAsync(log[delivered], Ct);
                attempts.AddRange(await production.HandleAsync(log[delivered], Ct));
            }
        }
    }

    private static async Task RunAsync(PostgresKernel pg, Command command)
    {
        var result = await pg.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
    }

    private static string Canon(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) =>
        Json(streams.OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => new { Stream = s.Key.ToString(), s.Value.Version, s.Value.State }));

    /// <summary>The ledger by account, cost object and stock reference, for comparing two kernels' postings.</summary>
    private static string Ledger(IEnumerable<JournalEntry> entries) => Json(entries
        .SelectMany(e => e.Lines)
        .Where(l => l.Ledger is null)
        .GroupBy(l => string.Create(CultureInfo.InvariantCulture, $"{l.Account}|{l.CostObject}|{l.Stock}"))
        .Select(g => new { g.Key, Amount = g.Sum(l => l.Amount.Amount) })
        .Where(x => x.Amount != 0m)
        .OrderBy(x => x.Key, StringComparer.Ordinal)
        .ToArray());

    private static Command[] After() => [Output(Order, Nov(3), 4m), Output(Order, Nov(4), 6m)];

    private static Command Later() => Consume(Order, Nov(5), Comp(1, 10m));

    [Fact]
    public async Task E91_a_cost_row_saved_as_a_record_before_515_is_the_baseline_of_further_costing_and_replay_equals_state()
    {
        // [SCENARIO] E91: main's database (MO-1's cost row a record at version 3); the current modules cost MO-1 again.
        var database = await MainDatabaseAsync();
        await using (var check = NpgsqlDataSource.Create(database))
        await using (var versions = check.CreateCommand("SELECT count(*) FROM record_version WHERE category = 'manufacturing.production-cost'"))
        {
            // The fixture must hold the legacy record (the comparison below must not be vacuous).
            Assert.Equal(3L, (long)(await versions.ExecuteScalarAsync(Ct))!);
        }

        await using var pg = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions { Time = new FixedClock(ClockNow) }, Ct);
        var costing = new CostingWorker(pg, pg, Ctx.Tenant);
        var production = new ProductionCostingWorker(pg, pg, Ctx.Tenant) { Explain = new ExplainService(pg.Catalog, pg) };

        // Fresh workers see the whole log again (as after a restart), then the two outputs.
        await DrainAsync(pg, costing, production);
        var attempts = new List<ProductionCostBatchAttempt>();
        foreach (var command in After())
        {
            await RunAsync(pg, command);
            attempts.AddRange(await DrainAsync(pg, costing, production));
        }

        Assert.Contains(attempts, a => a.OrderNo == Order && a.Outcome == CostBatchOutcome.Committed);
        Assert.DoesNotContain(attempts, a => a.Outcome != CostBatchOutcome.Committed && a.Error is { } e && !e.Code.EndsWith("up-to-date", StringComparison.Ordinal) && e.Code != "cost.stale-batch");

        var before = Canon(await pg.StreamsAsync(Ct));
        await pg.RebuildProjectionsAsync(Ct);
        Assert.Equal(before, Canon(await pg.StreamsAsync(Ct)));
        Assert.Equal(Canon(await pg.ReplayAsync(Ct)), Canon(await pg.StreamsAsync(Ct)));

        // A further batch after the rebuild commits (no clash with what is stored).
        await RunAsync(pg, Later());
        var later = await DrainAsync(pg, costing, production);
        Assert.Contains(later, a => a.OrderNo == Order && a.Outcome == CostBatchOutcome.Committed);
        Assert.Equal(Canon(await pg.ReplayAsync(Ct)), Canon(await pg.StreamsAsync(Ct)));

        // The same commands on the current code from the start, in memory: the same postings.
        var h = NewHarness();
        Assert.Equal(Order, OrderNo(h.Run(CreateOrder(K, 10m, Nov(2)))));
        h.Run(Release(Order, Nov(2)));
        h.Run(Consume(Order, Nov(2), Comp(1, 50m)));
        h.Run(Consume(Order, Nov(2), Comp(1, 50m)));
        foreach (var command in After())
        {
            h.Run(command);
        }

        h.Run(Later());
        Assert.Equal(Ledger(h.Kernel.Journal.Select(e => e.Entry)), Ledger((await pg.ReadJournalAsync(Ct)).Select(e => e.Entry)));
    }
}
