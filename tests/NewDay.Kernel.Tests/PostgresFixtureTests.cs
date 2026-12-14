using NewDay.Kernel.Testing;
using Npgsql;

namespace NewDay.Kernel.Tests;

public sealed class Postgres : PostgresFixture, IAsyncLifetime;

/// <summary>The Testcontainers fixture gives a real PostgreSQL 17 and an isolated database per test. Needs Docker.</summary>
public sealed class PostgresFixtureTests(Postgres postgres) : IClassFixture<Postgres>
{
    [Fact]
    public async Task The_fixture_runs_PostgreSQL_17()
    {
        await using var connection = new NpgsqlConnection(postgres.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        Assert.StartsWith("17.", connection.PostgreSqlVersion.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Each_test_can_get_its_own_empty_database()
    {
        var first = await postgres.CreateDatabaseAsync();
        var second = await postgres.CreateDatabaseAsync();

        await using var connection = new NpgsqlConnection(first);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand("SELECT count(*) FROM information_schema.tables WHERE table_schema = 'public'", connection);

        Assert.NotEqual(first, second);
        Assert.Equal(0L, await command.ExecuteScalarAsync(TestContext.Current.CancellationToken));
    }
}
