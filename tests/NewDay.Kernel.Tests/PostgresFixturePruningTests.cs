using System.Diagnostics;
using Npgsql;

namespace NewDay.Kernel.Tests;

/// <summary>
/// Guard for #395: a test database's pooled connections must close soon after the test stops
/// using them. Without pruning, finished tests held idle server connections for minutes and the
/// suite under load hit PostgreSQL's <c>53300 too many clients</c>.
/// </summary>
public sealed class PostgresFixturePruningTests(Postgres postgres) : IClassFixture<Postgres>
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task A_test_database_connection_string_keeps_pooling_with_a_short_idle_lifetime()
    {
        var connectionString = await postgres.CreateDatabaseAsync();

        var builder = new NpgsqlConnectionStringBuilder(connectionString);

        Assert.True(builder.Pooling, "Test databases should keep pooling; only idle connections are pruned.");
        Assert.InRange(builder.ConnectionIdleLifetime, 1, 10);
        Assert.InRange(builder.ConnectionPruningInterval, 1, builder.ConnectionIdleLifetime);
    }

    [Fact]
    public async Task Idle_pooled_connections_to_a_test_database_are_closed_on_the_server()
    {
        var ct = TestContext.Current.CancellationToken;
        var connectionString = await postgres.CreateDatabaseAsync();
        var database = new NpgsqlConnectionStringBuilder(connectionString).Database;
        Assert.False(string.IsNullOrEmpty(database));

        // Open several physical connections at once, use them, and return them to the pool.
        var connections = new List<NpgsqlConnection>();
        try
        {
            for (var i = 0; i < 3; i++)
            {
                var connection = new NpgsqlConnection(connectionString);
                connections.Add(connection);
                await connection.OpenAsync(ct);
                await using var command = new NpgsqlCommand("SELECT 1", connection);
                Assert.Equal(1, await command.ExecuteScalarAsync(ct));
            }
        }
        finally
        {
            foreach (var connection in connections)
                await connection.DisposeAsync();
        }

        // The pool keeps them open right after the test is done with them: the check below is not vacuous.
        Assert.True(await ServerConnectionsToAsync(database!, ct) >= 1,
            "Expected the pool to hold idle server connections right after they were closed.");

        // Then the pruner closes them; the server sees no connections to the database within the deadline.
        var clock = Stopwatch.StartNew();
        long remaining;
        while ((remaining = await ServerConnectionsToAsync(database!, ct)) > 0 && clock.Elapsed < Deadline)
            await Task.Delay(TimeSpan.FromMilliseconds(250), ct);

        Assert.True(remaining == 0,
            $"{remaining} connection(s) to '{database}' were still open on the server after {Deadline.TotalSeconds:0} s; idle pooled connections are not being pruned.");
    }

    private async Task<long> ServerConnectionsToAsync(string database, CancellationToken ct)
    {
        // Observe through an unpooled connection to the server's default database, so the observer itself is never counted.
        var builder = new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Pooling = false };
        Assert.NotEqual(database, builder.Database);

        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("SELECT count(*) FROM pg_stat_activity WHERE datname = @db", connection);
        command.Parameters.AddWithValue("db", database);
        return (long)(await command.ExecuteScalarAsync(ct))!;
    }
}
