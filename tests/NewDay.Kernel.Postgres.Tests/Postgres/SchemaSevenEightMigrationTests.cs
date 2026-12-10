using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Integration of #368 and #303: both brought a kernel schema migration 7. #368's activity log indexes are 7 and #303's
/// balance projection is 8. A database at 6 (before both) and one at 7 (#368 only) both reach 8 with every table and
/// index of both. Later migrations (9, #378, on) are covered by their own tests; this one stops at 8.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class SchemaSevenEightMigrationTests(PostgresServer server)
{
    private static readonly string[] ActivityIndexes =
        ["audit_record_company", "audit_record_actor", "audit_record_on_behalf_of", "audit_record_command_name", "audit_record_committed_at"];

    private static readonly string[] BalanceIndexes = ["account_period_balance_period", "journal_entry_committed", "journal_entry_company_id"];

    private static readonly string[] BalanceTables = ["account_period_balance", "journal_line_by_account"];

    private static async Task<long> CountAsync(string connectionString, string sql, string[] names)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue(names);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static Task<long> IndexesAsync(string db, string[] names) =>
        CountAsync(db, "SELECT count(*) FROM pg_indexes WHERE schemaname = current_schema() AND indexname = ANY($1)", names);

    private static Task<long> TablesAsync(string db, string[] names) =>
        CountAsync(db, "SELECT count(*) FROM pg_tables WHERE schemaname = current_schema() AND tablename = ANY($1)", names);

    private static async Task<int> VersionAsync(string db)
    {
        await using var connection = new NpgsqlConnection(db);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT max(version) FROM kernel_schema_version", connection);
        return Convert.ToInt32(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    [Theory]
    [InlineData(6)]
    [InlineData(7)]
    public async Task A_database_at_6_or_7_migrates_to_8_with_the_activity_log_indexes_and_the_balance_projection(int from)
    {
        Assert.True(KernelSchema.CurrentVersion >= 8);
        var db = await server.CreateDatabaseAsync();
        await using var dataSource = NpgsqlDataSource.Create(db);
        await KernelSchema.MigrateToAsync(dataSource, from, Ct);

        Assert.Equal(from, await VersionAsync(db));
        Assert.Equal(from >= 7 ? ActivityIndexes.Length : 0, await IndexesAsync(db, ActivityIndexes));
        Assert.Equal(0, await TablesAsync(db, BalanceTables));

        await KernelSchema.MigrateToAsync(dataSource, 8, Ct);

        Assert.Equal(8, await VersionAsync(db));
        Assert.Equal(ActivityIndexes.Length, await IndexesAsync(db, ActivityIndexes));
        Assert.Equal(BalanceTables.Length, await TablesAsync(db, BalanceTables));
        Assert.Equal(BalanceIndexes.Length, await IndexesAsync(db, BalanceIndexes));
    }
}
