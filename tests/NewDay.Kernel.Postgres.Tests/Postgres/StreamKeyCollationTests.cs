using System.Globalization;
using System.Text.Json;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// #426: <c>stream.key</c> is <c>COLLATE "C"</c> (kernel schema 19), as <c>read_model_row.key</c> and
/// <c>list_index_entry.key</c> already are. The paged category scan (<see cref="IStateStore.ListStatesAsync"/>) filters
/// and orders by <c>key COLLATE "C"</c>; with the column in the database's default collation PostgreSQL could not use the
/// primary key (category, key) for that range or order and sorted the whole category on every page. A list index page
/// joins its entries' "C" keys to <c>stream</c>, which could not probe the primary key either. Each test has its own
/// database; the SQL below is the kernel's (PostgresKernel.ListStatesAsync and ListIndexAsync) with the parameters
/// written in.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class StreamKeyCollationTests(PostgresServer server)
{
    /// <summary>The schema version that makes <c>stream.key</c> "C".</summary>
    private const int CollationVersion = 19;

    /// <summary>The paged scan's category, with <see cref="CategorySize"/> streams.</summary>
    private const string Category = ToyCustomerModule.Category;

    private const int CategorySize = 3000;

    private const int PageSize = 100;

    /// <summary>Other categories of the same size, so the scanned category is a third of the table.</summary>
    private static readonly string[] OtherCategories = ["toy-account", "toy-invoice"];

    private static string Company => Ctx.Company.Value.ToString("D");

    private static string Key(int i) => Company + ":" + i.ToString("D5", CultureInfo.InvariantCulture);

    private static string Literal(string text) => "'" + text.Replace("'", "''", StringComparison.Ordinal) + "'";

    /// <summary>PostgresKernel.ListStatesAsync's statement.</summary>
    private static string PagedScan(string category, string prefix, string after, int limit) => $"""
        SELECT key, version, state::text FROM stream
        WHERE category = {Literal(category)} AND starts_with(key, {Literal(prefix)}) AND key COLLATE "C" > {Literal(after)} AND state IS NOT NULL AND state <> 'null'::jsonb
        ORDER BY key COLLATE "C"
        LIMIT {limit.ToString(CultureInfo.InvariantCulture)}
        """;

    /// <summary>PostgresKernel.ListIndexAsync's statement for an ascending page after a cursor.</summary>
    private static string ListIndexPage(string index, string partition, string afterSortKey, string afterKey, int limit) => $"""
        SELECT e.sort_key, e.key, s.version, s.state::text
        FROM list_index_entry e JOIN stream s ON s.category = e.category AND s.key = e.key
        WHERE e.index_name = {Literal(index)} AND e.partition = {Literal(partition)}
          AND (e.sort_key, e.key) > ({Literal(afterSortKey)}::text COLLATE "C", {Literal(afterKey)}::text COLLATE "C")
        ORDER BY e.sort_key ASC, e.key ASC
        LIMIT {limit.ToString(CultureInfo.InvariantCulture)}
        """;

    private static async Task ExecuteAsync(string db, string sql, params object[] arguments)
    {
        await using var connection = new NpgsqlConnection(db);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var argument in arguments)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = argument });
        }

        await command.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>Stream rows as a kernel writes them: the category, the keys, version 1 and the given state.</summary>
    private static Task InsertStreamsAsync(string db, string category, IReadOnlyList<string> keys, string? state) => ExecuteAsync(
        db,
        "INSERT INTO stream (category, key, version, state) SELECT $1, k, 1, $3::jsonb FROM unnest($2::text[]) AS k",
        category,
        keys.ToArray(),
        state is null ? DBNull.Value : state);

    /// <summary>A database at the current schema with <see cref="CategorySize"/> streams in each category, analyzed.</summary>
    private async Task<string> CategoryBooksAsync()
    {
        var db = await server.CreateDatabaseAsync();
        await using (var dataSource = NpgsqlDataSource.Create(db))
        {
            await KernelSchema.MigrateAsync(dataSource, Ct);
        }

        var keys = Enumerable.Range(1, CategorySize).Select(Key).ToArray();
        var state = KernelJson.Serialize(new ToyCustomer("Customer", null, 14));
        foreach (var category in OtherCategories.Prepend(Category))
        {
            await InsertStreamsAsync(db, category, keys, state);
        }

        await EventIndexes.ScalarAsync(db, "VACUUM ANALYZE stream");
        return db;
    }

    private static JsonElement[] StreamScans(JsonElement plan) =>
        [.. EventIndexes.Nodes(plan.GetProperty("Plan")).Where(n => EventIndexes.Text(n, "Relation Name") == "stream")];

    private static void AssertNoSort(JsonElement plan, string what)
    {
        var sorts = EventIndexes.Nodes(plan.GetProperty("Plan")).Where(n => EventIndexes.Text(n, "Node Type") is "Sort" or "Incremental Sort").ToArray();
        Assert.True(sorts.Length == 0, what + " must not sort; plan: " + plan.GetRawText());
    }

    /// <summary>Every scan of <c>stream</c> in the plan is an index scan of its primary key reading at most <paramref name="entries"/> entries.</summary>
    private static void AssertPrimaryKeyRange(JsonElement plan, string what, double entries)
    {
        var text = plan.GetRawText();
        var scans = StreamScans(plan);
        Assert.True(scans.Length > 0, "No scan of stream in: " + text);
        foreach (var scan in scans)
        {
            Assert.True(EventIndexes.Text(scan, "Node Type") == "Index Scan", what + " must read stream through an index scan: " + text);
            Assert.True(EventIndexes.Text(scan, "Index Name") == "stream_pkey", what + " must read stream through its primary key: " + text);
            Assert.True(
                EventIndexes.Text(scan, "Index Cond").Contains("key", StringComparison.Ordinal),
                what + " must bound the key in the index condition, not filter it: " + text);
            Assert.True(EventIndexes.EntriesRead(scan) <= entries, $"{what} must read at most {entries} entries of stream; it read {EventIndexes.EntriesRead(scan)}: " + text);
        }
    }

    private static async Task<string?> CollationAsync(string db, string sql) => (string?)await EventIndexes.ScalarAsync(db, sql);

    /// <summary>The collation of <c>stream.key</c>.</summary>
    private static Task<string?> ColumnCollationAsync(string db) => CollationAsync(db, """
        SELECT c.collname::text FROM pg_attribute a JOIN pg_collation c ON c.oid = a.attcollation
        WHERE a.attrelid = to_regclass('stream') AND a.attname = 'key'
        """);

    /// <summary>The collation of the key column (the second) of <c>stream</c>'s primary key.</summary>
    private static Task<string?> PrimaryKeyCollationAsync(string db) => CollationAsync(db, """
        SELECT c.collname::text FROM pg_index i JOIN pg_collation c ON c.oid = i.indcollation[1]
        WHERE i.indexrelid = to_regclass('stream_pkey')
        """);

    /// <summary>Every row of <c>stream</c>, one line each, in "C" order of category and key.</summary>
    private static async Task<string[]> RowsAsync(string db)
    {
        await using var connection = new NpgsqlConnection(db);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            """SELECT category, key, version, coalesce(state::text, '<null>') FROM stream ORDER BY category COLLATE "C", key COLLATE "C" """, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add($"{reader.GetString(0)}|{reader.GetString(1)}|{reader.GetInt64(2)}|{reader.GetString(3)}");
        }

        return [.. rows];
    }

    /// <summary>The keys of a paged scan of the category, walked a page of <paramref name="limit"/> at a time through SQL.</summary>
    private static async Task<string[]> SqlPagesAsync(string db, string category, string prefix, int limit)
    {
        var keys = new List<string>();
        var after = "";
        while (true)
        {
            await using var connection = new NpgsqlConnection(db);
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(PagedScan(category, prefix, after, limit), connection);
            await using var reader = await command.ExecuteReaderAsync(Ct);
            var page = new List<string>();
            while (await reader.ReadAsync(Ct))
            {
                page.Add(reader.GetString(0));
            }

            keys.AddRange(page);
            if (page.Count < limit)
            {
                return [.. keys];
            }

            after = page[^1];
        }
    }

    // ---- the plans ----------------------------------------------------------------------------------

    [Fact]
    public async Task S1_a_new_database_has_stream_key_in_the_C_collation_with_its_primary_key()
    {
        // [SCENARIO] #426: a database created by this kernel has stream.key COLLATE "C", and the primary key's key column
        // in "C", so a range of keys in code point order is a range of the index.
        var db = await server.CreateDatabaseAsync();
        await using (var dataSource = NpgsqlDataSource.Create(db))
        {
            await KernelSchema.MigrateAsync(dataSource, Ct);
        }

        Assert.True(KernelSchema.CurrentVersion >= CollationVersion, $"#426 brings kernel schema migration {CollationVersion}; CurrentVersion is {KernelSchema.CurrentVersion}.");
        Assert.Equal("C", await ColumnCollationAsync(db));
        Assert.Equal("C", await PrimaryKeyCollationAsync(db));
    }

    [Fact]
    public async Task S2_the_first_page_of_a_category_reads_the_primary_key_in_order_without_sorting_the_category()
    {
        // [SCENARIO] #426 "Done when": on a category of 3 000 streams (of 9 000), analyzed, EXPLAIN ANALYZE of the first
        // page (no prefix, no cursor, 100 rows) shows no Sort node and an index scan of stream_pkey bounded by category and
        // key that reads about one page of entries, not the category.
        var db = await CategoryBooksAsync();

        var plan = await EventIndexes.ExplainAsync(db, PagedScan(Category, "", "", PageSize));

        AssertNoSort(plan, "The first page");
        AssertPrimaryKeyRange(plan, "The first page", PageSize);
    }

    [Fact]
    public async Task S3_a_later_page_of_a_company_continues_in_the_primary_key_after_the_cursor_without_sorting()
    {
        // [SCENARIO] #426: a page in the middle of the category, with the company prefix every list read passes
        // ("{company}:") and the cursor of the page before, also reads the primary key from the cursor on, without a Sort.
        var db = await CategoryBooksAsync();

        var plan = await EventIndexes.ExplainAsync(db, PagedScan(Category, Company + ":", Key(1500), PageSize));

        AssertNoSort(plan, "A page after a cursor");
        AssertPrimaryKeyRange(plan, "A page after a cursor", PageSize);
    }

    [Fact]
    public async Task S4_a_list_index_page_probes_stream_by_category_and_key_for_each_entry()
    {
        // [SCENARIO] #426: a list index page joins its entries (key "C") to stream on (category, key). With both keys in "C"
        // the join probes stream's primary key once per entry of the page: no scan of the whole stream table, no Sort.
        var db = await CategoryBooksAsync();
        await ExecuteAsync(
            db,
            """
            INSERT INTO list_index_entry (index_name, partition, sort_key, category, key)
            SELECT 'toy.customers-by-name', 'all', 'name-' || lpad(i::text, 5, '0'), $1, $2 || lpad(i::text, 5, '0')
            FROM generate_series(1, $3) AS i
            """,
            Category,
            Company + ":",
            CategorySize);
        await EventIndexes.ScalarAsync(db, "VACUUM ANALYZE list_index_entry");

        var plan = await EventIndexes.ExplainAsync(db, ListIndexPage("toy.customers-by-name", "all", "name-01500", Key(1500), 50));

        AssertNoSort(plan, "A list index page");
        AssertPrimaryKeyRange(plan, "A list index page", 50);
    }

    // ---- the migration -------------------------------------------------------------------------------

    [Fact]
    public async Task S5_a_database_at_18_with_streams_migrates_to_19_keeping_every_row_and_the_order_of_every_page()
    {
        // [SCENARIO] #426 "Done when": a database at schema 18 whose stream.key is in the default collation, holding streams
        // whose keys sort differently in "C" and in the database's language order (case, punctuation, digits, accents,
        // a character above U+FFFF), in two categories, some with a null state. Migrating to 19 makes the column and the
        // primary key "C", keeps every row as it was (category, key, version, state), and the paged scan returns the same
        // keys in the same order, through SQL and through the kernel's ListStatesAsync.
        var db = await server.CreateDatabaseAsync();
        await using (var dataSource = NpgsqlDataSource.Create(db))
        {
            await KernelSchema.MigrateToAsync(dataSource, CollationVersion - 1, Ct);
        }

        Assert.Equal(CollationVersion - 1, await EventIndexes.SchemaVersionAsync(db));
        Assert.NotEqual("C", await ColumnCollationAsync(db));

        string[] suffixes = ["a", "B", "b", "Z", "_x", "-y", "a-1", "a1", "a10", "a2", "10", "9", "ä", "é", "e", "z", "\U0001F600", "�", "a b", "A"];
        var keys = suffixes.Select(s => Company + ":" + s).ToArray();
        await InsertStreamsAsync(db, Category, keys, KernelJson.Serialize(new ToyCustomer("Customer", null, 14)));
        await InsertStreamsAsync(db, Category, [Company + ":gone-1", Company + ":Gone-2"], null);
        await InsertStreamsAsync(db, "toy-account", keys, """{"note":"another category"}""");
        await ExecuteAsync(db, "UPDATE stream SET version = 3 WHERE category = $1 AND key = $2", Category, Company + ":B");

        var rowsBefore = await RowsAsync(db);
        var pagesBefore = await SqlPagesAsync(db, Category, Company + ":", 3);
        Assert.Equal(42, rowsBefore.Length);

        // The scan was already "C" (code point) order at 18, rows with a null state left out.
        string[] codePointOrder = [.. keys.OrderBy(k => k, Comparer<string>.Create((x, y) => CodePoints(x).AsSpan().SequenceCompareTo(CodePoints(y))))];
        Assert.Equal(codePointOrder, pagesBefore);

        await using (var dataSource = NpgsqlDataSource.Create(db))
        {
            await KernelSchema.MigrateToAsync(dataSource, CollationVersion, Ct);
        }

        Assert.Equal(CollationVersion, await EventIndexes.SchemaVersionAsync(db));
        Assert.Equal("C", await ColumnCollationAsync(db));
        Assert.Equal("C", await PrimaryKeyCollationAsync(db));
        Assert.Equal(rowsBefore, await RowsAsync(db));
        Assert.Equal(pagesBefore, await SqlPagesAsync(db, Category, Company + ":", 3));

        await using var kernel = await PostgresKernel.CreateAsync(db, [new ToyCustomerModule()], cancellationToken: Ct);
        IStateStore store = kernel;
        var listed = new List<string>();
        string? after = null;
        while (true)
        {
            var page = await store.ListStatesAsync(Ctx.Tenant, Category, Company + ":", after, 3, Ct);
            listed.AddRange(page.Select(r => r.Stream.Key));
            if (page.Count < 3)
            {
                break;
            }

            after = page[^1].Stream.Key;
        }

        Assert.Equal(pagesBefore, listed);
        Assert.Equal(new StateRow(ToyCustomerModule.Customer(Company + ":B"), 3, new ToyCustomer("Customer", null, 14)), await store.GetStateAsync(Ctx.Tenant, ToyCustomerModule.Customer(Company + ":B"), Ct));
    }

    [Fact]
    public async Task S6_the_migration_rebuilds_the_primary_key_without_rewriting_the_table()
    {
        // [SCENARIO] #426 cost: changing the collation of a text column needs no new heap (the bytes are the same), only
        // the indexes on it. stream keeps its relfilenode; stream_pkey gets a new one. So the upgrade holds stream's lock
        // for the time of one index build.
        var db = await server.CreateDatabaseAsync();
        await using (var dataSource = NpgsqlDataSource.Create(db))
        {
            await KernelSchema.MigrateToAsync(dataSource, CollationVersion - 1, Ct);
        }

        await InsertStreamsAsync(db, Category, [.. Enumerable.Range(1, 500).Select(Key)], KernelJson.Serialize(new ToyCustomer("Customer", null, 14)));
        var heapBefore = await EventIndexes.ScalarAsync(db, "SELECT relfilenode FROM pg_class WHERE oid = to_regclass('stream')");
        var indexBefore = await EventIndexes.ScalarAsync(db, "SELECT relfilenode FROM pg_class WHERE oid = to_regclass('stream_pkey')");

        await using (var dataSource = NpgsqlDataSource.Create(db))
        {
            await KernelSchema.MigrateToAsync(dataSource, CollationVersion, Ct);
        }

        Assert.Equal(heapBefore, await EventIndexes.ScalarAsync(db, "SELECT relfilenode FROM pg_class WHERE oid = to_regclass('stream')"));
        Assert.NotEqual(indexBefore, await EventIndexes.ScalarAsync(db, "SELECT relfilenode FROM pg_class WHERE oid = to_regclass('stream_pkey')"));
        Assert.Equal(500L, (long)(await EventIndexes.ScalarAsync(db, "SELECT count(*) FROM stream"))!);
    }

    private static int[] CodePoints(string text)
    {
        var points = new List<int>();
        for (var i = 0; i < text.Length; i += char.IsSurrogatePair(text, i) ? 2 : 1)
        {
            points.Add(char.ConvertToUtf32(text, i));
        }

        return [.. points];
    }
}
