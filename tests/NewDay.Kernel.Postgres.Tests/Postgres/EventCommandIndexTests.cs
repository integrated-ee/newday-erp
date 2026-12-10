using System.Globalization;
using System.Text.Json;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.EventCommandIndexModule;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>Reads of <c>event</c>'s indexes and of EXPLAIN plans, shared by the #378 tests.</summary>
internal static class EventIndexes
{
    /// <summary>The key columns #378 asks for.</summary>
    public static readonly string[] CommandPosition = ["command_id", "position"];

    public static async Task<object?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }

    public static async Task<int> SchemaVersionAsync(string connectionString) =>
        Convert.ToInt32(await ScalarAsync(connectionString, "SELECT max(version) FROM kernel_schema_version"), CultureInfo.InvariantCulture);

    /// <summary>
    /// Every plain (no predicate, no expression) index of <c>event</c> in the current schema: its name, its key columns in
    /// order (INCLUDE columns left out) and whether it is valid and ready.
    /// </summary>
    public static async Task<IReadOnlyList<(string Name, string[] Keys, bool Valid)>> EventIndexesAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            SELECT c.relname::text,
                   (SELECT array_agg(a.attname::text ORDER BY k.n)
                      FROM unnest(i.indkey::int2[]) WITH ORDINALITY AS k(attnum, n)
                      JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum
                     WHERE k.n <= i.indnkeyatts),
                   i.indisvalid AND i.indisready
              FROM pg_index i
              JOIN pg_class c ON c.oid = i.indexrelid
             WHERE i.indrelid = to_regclass('event') AND i.indpred IS NULL AND i.indexprs IS NULL
             ORDER BY c.relname
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var result = new List<(string, string[], bool)>();
        while (await reader.ReadAsync(Ct))
        {
            result.Add((reader.GetString(0), reader.IsDBNull(1) ? [] : reader.GetFieldValue<string[]>(1), reader.GetBoolean(2)));
        }

        return result;
    }

    /// <summary>The name of the valid index of <c>event</c> whose key columns are exactly (command_id, position), or null.</summary>
    public static async Task<string?> CommandPositionIndexAsync(string connectionString) =>
        (await EventIndexesAsync(connectionString)).Where(i => i.Valid && i.Keys.SequenceEqual(CommandPosition)).Select(i => i.Name).FirstOrDefault();

    public static string Describe(IEnumerable<(string Name, string[] Keys, bool Valid)> indexes) =>
        string.Join("; ", indexes.Select(i => $"{i.Name} ({string.Join(", ", i.Keys)}){(i.Valid ? "" : " invalid")}"));

    /// <summary>Runs <c>EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON)</c> of <paramref name="sql"/>; the plan's root object (with "Plan").</summary>
    public static async Task<JsonElement> ExplainAsync(string connectionString, string sql)
    {
        var json = (string)(await ScalarAsync(connectionString, "EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON) " + sql))!;
        using var document = JsonDocument.Parse(json);
        return document.RootElement[0].Clone();
    }

    /// <summary>Every node of a plan, depth first.</summary>
    public static IEnumerable<JsonElement> Nodes(JsonElement node)
    {
        yield return node;
        if (node.TryGetProperty("Plans", out var children))
        {
            foreach (var child in children.EnumerateArray())
            {
                foreach (var descendant in Nodes(child))
                {
                    yield return descendant;
                }
            }
        }
    }

    public static string Text(JsonElement node, string property) =>
        node.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";

    public static double Number(JsonElement node, string property) =>
        node.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : 0;

    /// <summary>The index entries a scan node read over all its loops: rows returned plus rows removed by its filter.</summary>
    public static double EntriesRead(JsonElement scan) =>
        (Number(scan, "Actual Rows") + Number(scan, "Rows Removed by Filter")) * Math.Max(1, Number(scan, "Actual Loops"));

    public static string Uuid(Guid id) => "'" + id.ToString("D") + "'::uuid";

    public static string Categories(IEnumerable<string> categories) =>
        "ARRAY[" + string.Join(", ", categories.Select(c => "'" + c + "'")) + "]::text[]";
}

/// <summary>
/// docs/specs/kernel-event-command-index.md EC1–EC3 (#378): kernel schema migration 9 indexes <c>event</c> by
/// (command_id, position) and drops <c>event_command (command_id)</c>; databases at 8 and at 7 reach it.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class EventCommandIndexMigrationTests(PostgresServer server)
{
    private static readonly string[] ActivityIndexes =
        ["audit_record_company", "audit_record_actor", "audit_record_on_behalf_of", "audit_record_command_name", "audit_record_committed_at"];

    private static readonly string[] BalanceIndexes = ["account_period_balance_period", "journal_entry_committed", "journal_entry_company_id"];

    private static readonly string[] BalanceTables = ["account_period_balance", "journal_line_by_account"];

    private static async Task<long> CountAsync(string db, string sql, string[] names)
    {
        await using var connection = new NpgsqlConnection(db);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue(names);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static Task<long> IndexesAsync(string db, string[] names) =>
        CountAsync(db, "SELECT count(*) FROM pg_indexes WHERE schemaname = current_schema() AND indexname = ANY($1)", names);

    private static Task<long> TablesAsync(string db, string[] names) =>
        CountAsync(db, "SELECT count(*) FROM pg_tables WHERE schemaname = current_schema() AND tablename = ANY($1)", names);

    /// <summary>Events as the release at schema 8 wrote them: three commands, two of them with several events.</summary>
    private static async Task InsertEventsAsync(string db, IReadOnlyList<(Guid Command, string Category, string Key, long Version)> events)
    {
        await using var connection = new NpgsqlConnection(db);
        await connection.OpenAsync(Ct);
        foreach (var (commandId, category, key, version) in events)
        {
            await using var command = new NpgsqlCommand(
                """
                INSERT INTO event (category, key, version, contract_name, data, command_id, company, actor_id, actor_kind, committed_at)
                VALUES ($1, $2, $3, 'ec-test.appended', '{"key":"x","note":"y"}'::jsonb, $4, $5, 'person-1', 'person', now())
                """,
                connection);
            command.Parameters.AddWithValue(category);
            command.Parameters.AddWithValue(key);
            command.Parameters.AddWithValue(version);
            command.Parameters.AddWithValue(commandId);
            command.Parameters.AddWithValue(Ctx.Company.Value);
            await command.ExecuteNonQueryAsync(Ct);
        }
    }

    [Fact]
    public async Task EC1_a_database_at_8_with_events_migrates_to_9_with_the_command_position_index()
    {
        // [SCENARIO] EC1: a database at kernel schema 8 holding events of three commands; MigrateToAsync(9) gives version 9,
        // a valid (command_id, position) index on event, the activity log indexes and balance projection tables of 7 and 8
        // still there, and the events still there.
        var db = await server.CreateDatabaseAsync();
        await using var dataSource = NpgsqlDataSource.Create(db);
        await KernelSchema.MigrateToAsync(dataSource, 8, Ct);
        Assert.Equal(8, await EventIndexes.SchemaVersionAsync(db));
        Assert.Null(await EventIndexes.CommandPositionIndexAsync(db));

        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid();
        await InsertEventsAsync(db, [
            (a, Line, "L-1", 1), (a, Invoice, "INV-1", 1), (b, Memo, "MEMO-1", 1),
            (a, Line, "L-1", 2), (c, Line, "L-2", 1), (b, Invoice, "INV-1", 2)]);

        await KernelSchema.MigrateToAsync(dataSource, 9, Ct);

        Assert.Equal(9, await EventIndexes.SchemaVersionAsync(db));
        var indexes = await EventIndexes.EventIndexesAsync(db);
        Assert.True(
            indexes.Any(i => i.Valid && i.Keys.SequenceEqual(EventIndexes.CommandPosition)),
            "Schema 9 must index event by (command_id, position); event has: " + EventIndexes.Describe(indexes));
        Assert.Equal(ActivityIndexes.Length, await IndexesAsync(db, ActivityIndexes));
        Assert.Equal(BalanceTables.Length, await TablesAsync(db, BalanceTables));
        Assert.Equal(6L, (long)(await EventIndexes.ScalarAsync(db, "SELECT count(*) FROM event"))!);
        Assert.Equal(3L, (long)(await EventIndexes.ScalarAsync(db, $"SELECT count(*) FROM event WHERE command_id = {EventIndexes.Uuid(a)}"))!);
    }

    [Fact]
    public async Task EC2_a_database_at_7_migrates_to_the_current_schema_with_the_index_the_activity_indexes_and_the_balance_projection()
    {
        // [SCENARIO] EC2: a database at 7 (#368 only); MigrateAsync brings it to CurrentVersion (at least 9) with the
        // (command_id, position) index and everything 7 and 8 brought.
        Assert.True(KernelSchema.CurrentVersion >= 9, $"#378 brings kernel schema migration 9; CurrentVersion is {KernelSchema.CurrentVersion}.");
        var db = await server.CreateDatabaseAsync();
        await using var dataSource = NpgsqlDataSource.Create(db);
        await KernelSchema.MigrateToAsync(dataSource, 7, Ct);
        Assert.Null(await EventIndexes.CommandPositionIndexAsync(db));

        await KernelSchema.MigrateAsync(dataSource, Ct);

        Assert.Equal(KernelSchema.CurrentVersion, await EventIndexes.SchemaVersionAsync(db));
        Assert.NotNull(await EventIndexes.CommandPositionIndexAsync(db));
        Assert.Equal(ActivityIndexes.Length, await IndexesAsync(db, ActivityIndexes));
        Assert.Equal(BalanceTables.Length, await TablesAsync(db, BalanceTables));
        Assert.Equal(BalanceIndexes.Length, await IndexesAsync(db, BalanceIndexes));
    }

    [Fact]
    public async Task EC3_schema_9_has_no_index_on_command_id_alone_and_keeps_the_other_event_indexes()
    {
        // [SCENARIO] EC3: event_command (command_id) is dropped (decision 1); the primary key (position), the unique
        // (category, key, version) and event_delivery (tx_id, position) stay.
        var db = await server.CreateDatabaseAsync();
        await using var dataSource = NpgsqlDataSource.Create(db);
        await KernelSchema.MigrateToAsync(dataSource, 9, Ct);

        var indexes = await EventIndexes.EventIndexesAsync(db);
        var described = EventIndexes.Describe(indexes);
        Assert.DoesNotContain(indexes, i => i.Keys.SequenceEqual(["command_id"]));
        Assert.Contains(indexes, i => i.Valid && i.Keys.SequenceEqual(EventIndexes.CommandPosition));
        Assert.True(indexes.Any(i => i.Keys.SequenceEqual(["position"])), "The primary key (position) must stay: " + described);
        Assert.True(indexes.Any(i => i.Keys.SequenceEqual(["category", "key", "version"])), "UNIQUE (category, key, version) must stay: " + described);
        Assert.True(indexes.Any(i => i.Keys.SequenceEqual(["tx_id", "position"])), "event_delivery (tx_id, position) must stay: " + described);
    }
}

/// <summary>
/// The revaluation books of docs/specs/kernel-event-command-index.md (EC4–EC6), on a PostgreSQL server of their own with
/// <c>pg_stat_statements</c>: S (50 events), then 300 background commands of 50 events, then the revaluation R (5 000
/// events). In S and R every tenth event from the third on is a record-type event (invoice, memo alternating), the rest
/// are lines; so their first record-type event is their third, invoice INV-0. Built once; the tests only read.
/// </summary>
public sealed class RevaluationBooks : IAsyncLifetime
{
    public const int BackgroundCommands = 300;

    public const int EventsPerSmallCommand = 50;

    public const int RevaluationEvents = 5000;

    private readonly StatementStatsPostgres _server = new();

    private PostgresKernel? _kernel;

    public string ConnectionString { get; private set; } = "";

    public PostgresKernel Kernel => _kernel ?? throw new InvalidOperationException("Not started.");

    /// <summary>The small command, first in the log.</summary>
    public Guid S { get; } = Guid.NewGuid();

    /// <summary>The revaluation, last in the log.</summary>
    public Guid R { get; } = Guid.NewGuid();

    /// <summary>The background commands, in log order; each one's first event is invoice BG-{index}.</summary>
    public IReadOnlyList<Guid> Background { get; } = Enumerable.Range(0, BackgroundCommands).Select(_ => Guid.NewGuid()).ToArray();

    /// <summary>S's and R's shape: lines, but every tenth event from the third on alternates invoice INV-k / memo MEMO-k.</summary>
    public static EcTarget[] Shape(int events) =>
    [
        .. Enumerable.Range(0, events).Select(i =>
            i >= 2 && (i - 2) % 10 == 0
                ? ((i - 2) / 10 % 2 == 0 ? I(FormattableString.Invariant($"INV-{(i - 2) / 20}")) : M(FormattableString.Invariant($"MEMO-{(i - 2) / 20}")))
                : L(FormattableString.Invariant($"L-{i % 100}"))),
    ];

    public async ValueTask InitializeAsync()
    {
        await _server.InitializeAsync();
        ConnectionString = await _server.CreateDatabaseAsync();
        _kernel = await PostgresKernel.CreateAsync(ConnectionString, [new EventCommandIndexModule()], null, TestContext.Current.CancellationToken);
        await CommitAsync(new AppendEcEvents(S, Shape(EventsPerSmallCommand)));
        foreach (var chunk in Background.Select((id, index) => (id, index)).Chunk(30))
        {
            await CommitAsync([.. chunk.Select(b => new AppendEcEvents(
                b.id,
                [I(FormattableString.Invariant($"BG-{b.index}")), .. Enumerable.Range(1, EventsPerSmallCommand - 1).Select(n => L(FormattableString.Invariant($"B-{b.index % 50}-{n % 5}")))]))]);
        }

        await CommitAsync(new AppendEcEvents(R, Shape(RevaluationEvents)));

        // The books as autovacuum leaves an insert-only table: statistics fresh and every page all-visible (the planner costs
        // an index-only scan by that). The writing kernel stops first and the tests read through a new one; autovacuum's own
        // analyze of the fresh rows can hold the vacuum horizon back for a moment, so vacuum until every page is all-visible.
        await _kernel.DisposeAsync();
        _kernel = null;
        for (var attempt = 0; ; attempt++)
        {
            await EventIndexes.ScalarAsync(ConnectionString, "VACUUM ANALYZE");
            var visible = (bool)(await EventIndexes.ScalarAsync(ConnectionString, "SELECT relallvisible >= relpages FROM pg_class WHERE oid = to_regclass('event')"))!;
            if (visible)
            {
                break;
            }

            Assert.True(attempt < 50, "event never became all-visible after VACUUM.");
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }

        _kernel = await PostgresKernel.CreateAsync(ConnectionString, [new EventCommandIndexModule()], null, TestContext.Current.CancellationToken);
    }

    private async Task CommitAsync(params Command[] commands)
    {
        var result = await Kernel.ExecuteAsync(Ctx, CommandPlan.Of(commands), TestContext.Current.CancellationToken);
        Assert.True(result.Committed, Canon.Json(result.Errors));
    }

    public async ValueTask DisposeAsync()
    {
        if (_kernel is not null)
        {
            await _kernel.DisposeAsync();
        }

        await _server.DisposeAsync();
    }
}

/// <summary>
/// docs/specs/kernel-event-command-index.md EC4–EC6 (#378): on the revaluation books the source lookup of the 5 000-event
/// command reads one index row in position order instead of sorting the command's events.
/// </summary>
public sealed class EventCommandIndexPlanTests(RevaluationBooks books) : IClassFixture<RevaluationBooks>
{
    private static string Lookup(string command) => $"""
        SELECT e.category, e.key FROM event e
        WHERE e.command_id = {command} AND e.category = ANY({EventIndexes.Categories(RecordCategories)})
        ORDER BY e.position LIMIT 1
        """;

    private static void AssertNoSort(JsonElement plan)
    {
        var sorts = EventIndexes.Nodes(plan.GetProperty("Plan")).Where(n => EventIndexes.Text(n, "Node Type") is "Sort" or "Incremental Sort").ToArray();
        Assert.True(sorts.Length == 0, "The source lookup must not sort; plan: " + plan.GetRawText());
    }

    private static JsonElement[] EventScans(JsonElement plan) =>
        [.. EventIndexes.Nodes(plan.GetProperty("Plan")).Where(n => EventIndexes.Text(n, "Relation Name") == "event")];

    [Fact]
    public async Task EC4_the_source_lookup_of_a_5000_event_command_scans_the_command_position_index_reads_three_entries_and_does_not_sort()
    {
        // [SCENARIO] EC4: EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON) of the lookup for R: no Sort, an index scan of the
        // (command_id, position) index, at most 3 entries read (INV-0 after two lines), at most 12 shared buffers.
        var index = await EventIndexes.CommandPositionIndexAsync(books.ConnectionString);
        Assert.True(index is not null, "event has no (command_id, position) index: " + EventIndexes.Describe(await EventIndexes.EventIndexesAsync(books.ConnectionString)));

        var plan = await EventIndexes.ExplainAsync(books.ConnectionString, Lookup(EventIndexes.Uuid(books.R)));
        var text = plan.GetRawText();

        AssertNoSort(plan);
        var scans = EventScans(plan);
        Assert.True(scans.Length > 0, "No scan of event in: " + text);
        foreach (var scan in scans)
        {
            Assert.True(EventIndexes.Text(scan, "Node Type") is "Index Scan" or "Index Only Scan", "event must be read through an index scan: " + text);
            Assert.True(EventIndexes.Text(scan, "Index Name") == index, $"event must be read through {index}: " + text);
            Assert.True(EventIndexes.EntriesRead(scan) <= 3, $"The lookup must stop at R's third event (INV-0); it read {EventIndexes.EntriesRead(scan)} entries: " + text);
        }

        var root = plan.GetProperty("Plan");
        var buffers = EventIndexes.Number(root, "Shared Hit Blocks") + EventIndexes.Number(root, "Shared Read Blocks");
        Assert.True(buffers <= 12, $"The lookup touched {buffers} shared buffers; one index descent and one heap page take at most 12: " + text);
    }

    [Fact]
    public async Task EC5_the_page_form_looks_up_three_commands_with_three_index_probes_and_no_sort()
    {
        // [SCENARIO] EC5: unnest of R, S and a background command, LATERAL the lookup: no Sort; the event scan uses the
        // (command_id, position) index, 3 loops, at most 3 entries per loop; rows R → INV-0, S → INV-0, background → BG-150.
        var index = await EventIndexes.CommandPositionIndexAsync(books.ConnectionString);
        Assert.True(index is not null, "event has no (command_id, position) index: " + EventIndexes.Describe(await EventIndexes.EventIndexesAsync(books.ConnectionString)));
        var background = books.Background[150];
        var commands = $"ARRAY[{EventIndexes.Uuid(books.R)}, {EventIndexes.Uuid(books.S)}, {EventIndexes.Uuid(background)}]";
        var sql = $"""
            SELECT w.command_id, f.category, f.key
            FROM unnest({commands}) AS w(command_id)
            CROSS JOIN LATERAL (
                SELECT e.category, e.key FROM event e
                WHERE e.command_id = w.command_id AND e.category = ANY({EventIndexes.Categories(RecordCategories)})
                ORDER BY e.position LIMIT 1) f
            """;

        var plan = await EventIndexes.ExplainAsync(books.ConnectionString, sql);
        var text = plan.GetRawText();

        AssertNoSort(plan);
        var scans = EventScans(plan);
        Assert.True(scans.Length == 1, "One scan of event (inside the lateral) expected: " + text);
        var scan = scans[0];
        Assert.True(EventIndexes.Text(scan, "Node Type") is "Index Scan" or "Index Only Scan", "event must be read through an index scan: " + text);
        Assert.True(EventIndexes.Text(scan, "Index Name") == index, $"event must be read through {index}: " + text);
        Assert.Equal(3d, EventIndexes.Number(scan, "Actual Loops"));
        Assert.True(EventIndexes.EntriesRead(scan) <= 9, $"Three probes of at most 3 entries; read {EventIndexes.EntriesRead(scan)}: " + text);

        // The rows themselves (the plan changed, not the answer).
        await using var connection = new NpgsqlConnection(books.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new Dictionary<Guid, (string, string)>();
        while (await reader.ReadAsync(Ct))
        {
            rows[reader.GetGuid(0)] = (reader.GetString(1), reader.GetString(2));
        }

        Assert.Equal((Invoice, "INV-0"), rows[books.R]);
        Assert.Equal((Invoice, "INV-0"), rows[books.S]);
        Assert.Equal((Invoice, "BG-150"), rows[background]);
    }

    /// <summary>The buffers every statement of <paramref name="read"/> touched, after one warm-up run (pg_stat_statements).</summary>
    private async Task<long> BuffersAsync(Func<Task> read)
    {
        await read();
        await EventIndexes.ScalarAsync(books.ConnectionString, "SELECT pg_stat_statements_reset()");
        await read();
        var buffers = await EventIndexes.ScalarAsync(books.ConnectionString, """
            SELECT coalesce(sum(shared_blks_hit + shared_blks_read + local_blks_hit + local_blks_read + temp_blks_read + temp_blks_written), 0)::bigint
            FROM pg_stat_statements
            WHERE dbid = (SELECT oid FROM pg_database WHERE datname = current_database()) AND query NOT ILIKE '%pg_stat_statements%'
            """);
        return (long)buffers!;
    }

    [Fact]
    public async Task EC6_finding_the_record_stream_of_the_5000_event_command_costs_what_it_costs_for_a_50_event_command()
    {
        // [SCENARIO] EC6: FindRecordStreamsAsync for R alone and for S alone (no preferred key, the record categories): both
        // find invoice INV-0, and R's read touches at most S's buffers + 16, whatever SQL the kernel runs.
        IKernelHistory history = books.Kernel;
        var r = new RecordStreamQuery(books.R, null);
        var s = new RecordStreamQuery(books.S, null);

        var foundR = await history.FindRecordStreamsAsync(Ctx.Tenant, [r], RecordCategories, Ct);
        var foundS = await history.FindRecordStreamsAsync(Ctx.Tenant, [s], RecordCategories, Ct);
        Assert.Equal(StreamId.For(Invoice, "INV-0"), Assert.Single(foundR, kv => kv.Key == r).Value);
        Assert.Equal(StreamId.For(Invoice, "INV-0"), Assert.Single(foundS, kv => kv.Key == s).Value);

        var small = await BuffersAsync(() => history.FindRecordStreamsAsync(Ctx.Tenant, [s], RecordCategories, Ct));
        var large = await BuffersAsync(() => history.FindRecordStreamsAsync(Ctx.Tenant, [r], RecordCategories, Ct));

        Assert.True(
            large <= small + 16,
            $"The source lookup of a 5000-event command touched {large} buffers, of a 50-event command {small}: it must stop at the first record-type event, not read the whole command.");
    }
}

/// <summary>
/// docs/specs/kernel-event-command-index.md EC7 and EC8 (#378): the index changes the plan, never the answer. The same
/// commands on the in-memory and the PostgreSQL kernel answer <see cref="IKernelHistory.FindRecordStreamsAsync"/> as the
/// spec's table says and as <see cref="RecordStreamQuery.Choose"/> over each kernel's own log.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class EventCommandIndexParityTests(PostgresServer server)
{
    private static readonly Guid A = new("0e000000-0000-4000-8000-00000000000a");
    private static readonly Guid B = new("0e000000-0000-4000-8000-00000000000b");
    private static readonly Guid C = new("0e000000-0000-4000-8000-00000000000c");
    private static readonly Guid Unknown = new("0e000000-0000-4000-8000-0000000000ff");
    private static readonly Guid Late = new("0e000000-0000-4000-8000-000000000001");

    private IEnumerable<IKernelFactory> Factories() => [new InMemoryKernelFactory(), new PostgresKernelFactory(server)];

    private static async Task CommitAsync(IKernelUnderTest kernel, Guid id, params EcTarget[] targets)
    {
        var result = await kernel.ExecuteAsync(new AppendEcEvents(id, targets));
        Assert.True(result.Committed, Canon.Json(result.Errors));
    }

    private static async Task<IReadOnlyDictionary<RecordStreamQuery, StreamId>> ChooseFromLogAsync(
        IKernelUnderTest kernel, IReadOnlyCollection<RecordStreamQuery> queries, IReadOnlyCollection<string> categories) =>
        RecordStreamQuery.Choose(queries, categories, (await kernel.LogAsync()).Select(e => (e.CommandId, e.Position, e.Stream)));

    private static void AssertSame(IReadOnlyDictionary<RecordStreamQuery, StreamId> expected, IReadOnlyDictionary<RecordStreamQuery, StreamId> actual, string what)
    {
        string Show(IReadOnlyDictionary<RecordStreamQuery, StreamId> d) =>
            string.Join(", ", d.OrderBy(kv => kv.Key.CommandId).ThenBy(kv => kv.Key.PreferredKey, StringComparer.Ordinal).Select(kv => $"({kv.Key.CommandId}, {kv.Key.PreferredKey ?? "-"}) → {kv.Value}"));
        Assert.True(
            expected.Count == actual.Count && expected.All(kv => actual.TryGetValue(kv.Key, out var v) && v == kv.Value),
            $"{what}: expected [{Show(expected)}] but got [{Show(actual)}].");
    }

    [Fact]
    public async Task EC7_both_kernels_find_the_first_record_type_event_by_position_or_the_preferred_key_as_the_spec_says()
    {
        // [SCENARIO] EC7: A appends L-1, X-1, MEMO-1, INV-1, L-2, INV-2, MEMO-2; B lines only; C (after A) INV-1 again, then
        // MEMO-3. Expected per query as in the spec's table, on both kernels, alone and in one batch, and equal to Choose
        // over the kernel's log.
        var cases = new Dictionary<RecordStreamQuery, StreamId?>
        {
            [new(A, null)] = StreamId.For(Memo, "MEMO-1"),
            [new(A, "INV-2")] = StreamId.For(Invoice, "INV-2"),
            [new(A, "INV-9")] = StreamId.For(Memo, "MEMO-1"),
            [new(A, "X-1")] = StreamId.For(Memo, "MEMO-1"),
            [new(B, null)] = null,
            [new(C, null)] = StreamId.For(Invoice, "INV-1"),
            [new(C, "MEMO-3")] = StreamId.For(Memo, "MEMO-3"),
            [new(Unknown, null)] = null,
        };
        var expected = cases.Where(kv => kv.Value is not null).ToDictionary(kv => kv.Key, kv => kv.Value!.Value);

        foreach (var factory in Factories())
        {
            await using var kernel = await factory.StartAsync(new EventCommandIndexModule());
            var name = kernel.GetType().Name;
            await CommitAsync(kernel, A, L("L-1"), L("X-1"), M("MEMO-1"), I("INV-1"), L("L-2"), I("INV-2"), M("MEMO-2"));
            await CommitAsync(kernel, B, L("L-1"), L("L-3"), L("L-1"));
            await CommitAsync(kernel, C, I("INV-1"), M("MEMO-3"));

            var batch = await kernel.History.FindRecordStreamsAsync(Ctx.Tenant, cases.Keys, RecordCategories, Ct);
            AssertSame(expected, batch, name + " batch");
            AssertSame(await ChooseFromLogAsync(kernel, cases.Keys, RecordCategories), batch, name + " batch against Choose over the log");

            foreach (var (query, stream) in cases)
            {
                var alone = await kernel.History.FindRecordStreamsAsync(Ctx.Tenant, [query], RecordCategories, Ct);
                AssertSame(stream is { } s ? new Dictionary<RecordStreamQuery, StreamId> { [query] = s } : [], alone, $"{name} ({query.CommandId}, {query.PreferredKey ?? "-"}) alone");
            }

            var invoiceOnly = await kernel.History.FindRecordStreamsAsync(Ctx.Tenant, [new(A, null)], [Invoice], Ct);
            AssertSame(new Dictionary<RecordStreamQuery, StreamId> { [new(A, null)] = StreamId.For(Invoice, "INV-1") }, invoiceOnly, name + " invoice only");

            var journalOnly = await kernel.History.FindRecordStreamsAsync(Ctx.Tenant, [new(A, null)], [Journal], Ct);
            AssertSame(new Dictionary<RecordStreamQuery, StreamId>(), journalOnly, name + " journal only");
        }
    }

    [Fact]
    public async Task EC8_both_kernels_find_a_record_type_event_that_comes_after_3000_lines()
    {
        // [SCENARIO] EC8: the command's first record-type event (INV-LATE) is its 3 001st, after 3 000 lines; then 20 events
        // interleaving memos, invoices and lines. Both kernels answer invoice/INV-LATE.
        EcTarget[] targets =
        [
            .. Enumerable.Range(0, 3000).Select(i => L(FormattableString.Invariant($"L-{i % 40}"))),
            I("INV-LATE"),
            .. Enumerable.Range(0, 20).Select(i => (i % 3) switch
            {
                0 => M(FormattableString.Invariant($"MEMO-{i}")),
                1 => I(FormattableString.Invariant($"INV-{i}")),
                _ => L(FormattableString.Invariant($"L-{i}")),
            }),
        ];

        foreach (var factory in Factories())
        {
            await using var kernel = await factory.StartAsync(new EventCommandIndexModule());
            var name = kernel.GetType().Name;
            await CommitAsync(kernel, A, I("INV-EARLIER"), M("MEMO-EARLIER"));
            await CommitAsync(kernel, Late, targets);
            await CommitAsync(kernel, B, M("MEMO-AFTER"));

            var query = new RecordStreamQuery(Late, null);
            var found = await kernel.History.FindRecordStreamsAsync(Ctx.Tenant, [query], RecordCategories, Ct);
            AssertSame(new Dictionary<RecordStreamQuery, StreamId> { [query] = StreamId.For(Invoice, "INV-LATE") }, found, name);

            var memoOnly = await kernel.History.FindRecordStreamsAsync(Ctx.Tenant, [query], [Memo], Ct);
            AssertSame(new Dictionary<RecordStreamQuery, StreamId> { [query] = StreamId.For(Memo, "MEMO-0") }, memoOnly, name + " memo only");
        }
    }
}
