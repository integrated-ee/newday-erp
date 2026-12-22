using NewDay.Kernel.Testing;
using Npgsql;
using Testcontainers.PostgreSql;

namespace NewDay.Kernel.Tests;

/// <summary>
/// A fixture with a server of its own with autovacuum off (<see cref="PostgresFixture.ConfigureOwnServer"/>), so nothing
/// but the test touches its databases' statistics.
/// </summary>
public sealed class QuietOwnPostgres : PostgresFixture, IAsyncLifetime
{
    protected override bool OwnServer => true;

    protected override PostgreSqlBuilder ConfigureOwnServer(PostgreSqlBuilder builder) => builder.WithCommand("-c", "autovacuum=off");
}

/// <summary>
/// #780: the test server's /dev/shm has room for the cumulative statistics of every test database, on the shared server
/// and on a server of a fixture's own; #782: databases dropped as their fixture ends free their statistics for the next
/// ones, so the area stops growing with the number of finished tests. Needs Docker.
/// </summary>
public sealed class PostgresSharedMemoryTests(Postgres postgres, QuietOwnPostgres own) : IClassFixture<Postgres>, IClassFixture<QuietOwnPostgres>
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
        // at most three rounds grow it, so the bound is not vacuous. On a server of its own with autovacuum off, so no
        // other test's databases count and no autovacuum worker moves the statistics between the measurements.
        // Measured on PostgreSQL 17 (22 Dec 2026): the area grew from 1 MB to 3 MB at about 40 such databases and
        // to 5 MB between 90 and 120 kept ones, so two kept rounds would be too close to that step to rely on.
        const int PerRound = 60;
        Assert.Equal("off", await ScalarAsync(own.ConnectionString, "SHOW autovacuum"));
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

        // The area never shrinks while databases are only added, so stopping at the first growth proves what three full
        // rounds would, with fewer databases.
        const int Step = PerRound / 3;
        var kept = first;
        var count = 0;
        while (kept <= first && count < 3 * PerRound)
        {
            await CreateDatabasesWithTablesAsync(Step);
            count += Step;
            kept = await SharedMemoryInUseAsync();
        }

        await own.DropDatabasesAsync();
        Assert.True(kept > first, $"{count} databases kept use {kept} bytes of /dev/shm, no more than one round of {PerRound} ({first}).");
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

    private static async Task<string?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToString(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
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
