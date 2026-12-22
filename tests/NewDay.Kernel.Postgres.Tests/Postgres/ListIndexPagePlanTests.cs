using System.Text.Json;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// A list index page reads its own rows, however many entries share the prefix (docs/specs/global-search.md GS80, GS81): with
/// 20 000 records in one three-character group, PostgreSQL used to read, join and sort all of them for every page of 250.
/// The plan is of the kernel's own statement (<see cref="PostgresKernel.ListIndexStatement"/>).
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class ListIndexPagePlanTests(PostgresServer server)
{
    private const int Page = 250;

    private static async Task<JsonElement> ExplainAsync(NpgsqlDataSource data, (string Sql, object?[] Arguments) statement)
    {
        await using var command = data.CreateCommand("EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON) " + statement.Sql);
        foreach (var argument in statement.Arguments)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = argument ?? DBNull.Value });
        }

        using var document = JsonDocument.Parse((string)(await command.ExecuteScalarAsync(Ct))!);
        return document.RootElement[0].GetProperty("Plan").Clone();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A_page_of_a_prefix_that_many_entries_share_reads_only_its_own_entries_and_streams(bool later, bool descending)
    {
        var database = await server.CreateDatabaseAsync();
        await using var data = NpgsqlDataSource.Create(database);
        await KernelSchema.MigrateAsync(data, Ct);
        await using (var seed = data.CreateCommand(
            """
            INSERT INTO stream (category, key, version, state)
            SELECT 'toy-customer', 'c:' || md5(i::text), 1, jsonb_build_object('name', repeat(md5(i::text), 10)) FROM generate_series(1, 40000) AS i;
            INSERT INTO list_index_entry (index_name, partition, sort_key, category, key)
            SELECT 'toy.big', 'all', CASE WHEN i <= 20000 THEN '900' ELSE upper(left(md5(i::text), 3)) END, 'toy-customer', 'c:' || md5(i::text) FROM generate_series(1, 40000) AS i;
            """))
        {
            await seed.ExecuteNonQueryAsync(Ct);
        }

        await using (var analyze = data.CreateCommand("VACUUM ANALYZE"))
        {
            await analyze.ExecuteNonQueryAsync(Ct);
        }

        var read = new ListIndexRead("toy.big", "all", Page) { Prefix = "900", After = later ? new ListIndexCursor("900", "c:7") : null, Descending = descending };

        var plan = await ExplainAsync(data, PostgresKernel.ListIndexStatement(read));

        var text = plan.GetRawText();
        Assert.Equal(Page, plan.GetProperty("Actual Rows").GetDouble()); // a full page: thousands of entries lie on both sides of the cursor
        var scans = EventIndexes.Nodes(plan).Where(n => n.TryGetProperty("Relation Name", out _)).ToArray();
        Assert.Equal(["list_index_entry", "stream"], scans.Select(s => s.GetProperty("Relation Name").GetString()).Order(StringComparer.Ordinal));
        Assert.All(scans, s => Assert.True(EventIndexes.EntriesRead(s) <= Page, $"A page of {Page} read {EventIndexes.EntriesRead(s)}: {text}"));
        Assert.DoesNotContain(EventIndexes.Nodes(plan), n => EventIndexes.Text(n, "Node Type") is "Sort" or "Incremental Sort");
    }
}
