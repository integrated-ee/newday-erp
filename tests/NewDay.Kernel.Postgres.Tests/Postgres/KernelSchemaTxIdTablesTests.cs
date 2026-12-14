using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// #430: migration moves the transaction counter past the ids stored in <see cref="KernelSchema.TxIdTables"/>, an
/// explicit list. These tests keep the list complete (a new kernel table with an <c>xid8</c> <c>tx_id</c> fails here
/// until it is added) and check the limit's bounds.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class KernelSchemaTxIdTablesTests(PostgresServer server)
{
    [Fact]
    public async Task The_list_names_every_kernel_table_with_an_xid8_tx_id()
    {
        var connectionString = await server.CreateDatabaseAsync();
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await KernelSchema.MigrateAsync(dataSource, Ct);

        await using var command = dataSource.CreateCommand("""
            SELECT c.relname::text
            FROM pg_attribute a
            JOIN pg_class c ON c.oid = a.attrelid
            WHERE a.attname = 'tx_id' AND a.atttypid = 'xid8'::regtype AND NOT a.attisdropped
              AND c.relkind IN ('r', 'p') AND pg_table_is_visible(c.oid)
            ORDER BY 1
            """);
        var found = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
            {
                found.Add(reader.GetString(0));
            }
        }

        Assert.Equal(found, KernelSchema.TxIdTables.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(-1L)]
    [InlineData(KernelSchema.MaxTransactionCatchUpCeiling + 1)]
    [InlineData(long.MaxValue)]
    public async Task A_limit_below_zero_or_over_the_ceiling_is_refused_before_the_database_is_touched(long limit)
    {
        // Nothing listens here: the refusal must come before any connection is opened.
        await using var dataSource = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Username=nobody;Database=none;Timeout=1");
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => KernelSchema.MigrateAsync(dataSource, limit, Ct));
    }

    [Fact]
    public void The_ceiling_is_one_billion_and_the_default_is_under_it()
    {
        Assert.Equal(1_000_000_000L, KernelSchema.MaxTransactionCatchUpCeiling);
        Assert.InRange(KernelSchema.DefaultMaxTransactionCatchUp, 0L, KernelSchema.MaxTransactionCatchUpCeiling);
    }
}
