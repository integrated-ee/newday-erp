using NewDay.Kernel.Testing;
using Npgsql;

namespace NewDay.Kernel.Tests;

/// <summary>
/// #780: the test server's /dev/shm has room for the cumulative statistics of every test database, on the shared server
/// and on a server of a fixture's own; #782: databases dropped as their fixture ends free their statistics for the next
/// ones, so the area stops growing with the number of finished tests. Needs Docker.
/// </summary>
public sealed class PostgresSharedMemoryTests(Postgres postgres, OwnPostgres own) : IClassFixture<Postgres>, IClassFixture<OwnPostgres>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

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

    [Fact]
    public async Task A_server_of_a_fixture_s_own_has_the_same_room()
    {
        // Every container StartServerAsync starts gets it, not only the shared one (#782): a fixture with a server of its
        // own keeps its tests' databases until it ends, too.
        Assert.NotEqual(new NpgsqlConnectionStringBuilder(postgres.ConnectionString).Port, new NpgsqlConnectionStringBuilder(own.ConnectionString).Port);
        Assert.Equal($"size={PostgresFixture.SharedMemoryBytes / 1024}k", await SharedMemoryMountSizeAsync(own.ConnectionString));
    }

    [Fact]
    public async Task Databases_dropped_as_their_fixture_ends_leave_the_statistics_area_no_larger()
    {
        // Rounds of databases with tables, each round dropped (DropDatabasesAsync, what a fixture's dispose does on the
        // shared server) before the next: the statistics area the first round grew is reused, not grown. Kept instead,
        // three rounds grow it, so the bound is not vacuous. On a server of its own, so no other test's databases count.
        const int PerRound = 60;
        var start = await SharedMemoryInUseAsync();
        long first = 0;
        for (var round = 1; round <= 3; round++)
        {
            await CreateDatabasesWithTablesAsync(PerRound);
            var used = await SharedMemoryInUseAsync();
            first = round == 1 ? used : first;
            Assert.True(used <= first, $"Round {round}: {PerRound} databases, after the earlier rounds were dropped, use {used} bytes of /dev/shm; the first round used {first}.");
            await own.DropDatabasesAsync();
        }

        Assert.True(first > start, $"The first round's statistics did not show in /dev/shm ({start} bytes before it, {first} after).");
        for (var round = 1; round <= 3; round++)
        {
            await CreateDatabasesWithTablesAsync(PerRound);
        }

        var kept = await SharedMemoryInUseAsync();
        await own.DropDatabasesAsync();
        Assert.True(kept > first, $"{3 * PerRound} databases kept use {kept} bytes of /dev/shm, no more than one round of {PerRound} ({first}).");
    }

    private async Task CreateDatabasesWithTablesAsync(int count)
    {
        // 20 tables each, written and read once: statistics entries for the database, its tables and their indexes.
        var tables = string.Concat(Enumerable.Range(0, 20).Select(i => $"CREATE TABLE t{i} (id int PRIMARY KEY, v text); INSERT INTO t{i} VALUES (1, 'x'); SELECT * FROM t{i};"));
        for (var i = 0; i < count; i++)
        {
            var database = new NpgsqlConnectionStringBuilder(await own.CreateDatabaseAsync()) { Pooling = false }.ConnectionString;
            await using var connection = new NpgsqlConnection(database);
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(tables, connection);
            await command.ExecuteNonQueryAsync(Ct);
        }
    }

    /// <summary>The bytes of the dynamic shared memory segments in the own server's /dev/shm.</summary>
    private async Task<long> SharedMemoryInUseAsync()
    {
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(own.ConnectionString) { Pooling = false }.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT coalesce(sum((pg_stat_file('/dev/shm/' || f)).size), 0)::bigint FROM pg_ls_dir('/dev/shm') f", connection);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static async Task<string> SharedMemoryMountSizeAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT pg_read_file('/proc/self/mounts')", connection);
        var mounts = (string)(await command.ExecuteScalarAsync(Ct))!;
        var shm = mounts.Split('\n').Single(line => line.Split(' ') is [_, "/dev/shm", ..]);
        return shm.Split(' ')[3].Split(',').Single(option => option.StartsWith("size=", StringComparison.Ordinal));
    }
}
