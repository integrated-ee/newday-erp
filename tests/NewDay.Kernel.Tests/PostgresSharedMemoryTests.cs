using NewDay.Kernel.Testing;
using Npgsql;

namespace NewDay.Kernel.Tests;

/// <summary>#780: the test server's /dev/shm has room for the cumulative statistics of every test database. Needs Docker.</summary>
public sealed class PostgresSharedMemoryTests(Postgres postgres) : IClassFixture<Postgres>
{
    [Fact]
    public async Task The_server_has_room_for_the_statistics_of_every_test_database()
    {
        // Docker's default 64 MB /dev/shm filled with the cumulative statistics of ~1,200 test databases.
        await using var connection = new NpgsqlConnection(postgres.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand("SELECT pg_read_file('/proc/self/mounts')", connection);
        var mounts = (string)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;

        var shm = mounts.Split('\n').Single(line => line.Split(' ') is [_, "/dev/shm", ..]);
        var size = shm.Split(' ')[3].Split(',').Single(option => option.StartsWith("size=", StringComparison.Ordinal));

        Assert.Equal($"size={PostgresFixture.SharedMemoryBytes / 1024}k", size);
    }
}
