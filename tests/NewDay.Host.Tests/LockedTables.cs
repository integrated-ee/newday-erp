using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// Tables of a test's own database, locked by a session of the test. A statement of the server under test that needs one of
/// them stays there until <see cref="ReleaseAsync"/>, so a read is in progress for as long as the test needs, and
/// PostgreSQL's own list of waiting locks says how many are. The server is told from every other one on that database by the
/// application name of its connections (<see cref="NamedAs"/>); without its background services
/// (<see cref="WithoutBackgroundServices"/>), each statement is one of a read the test asked for.
/// </summary>
internal sealed class LockedTables : IAsyncDisposable
{
    /// <summary>The journal: its entries, its lines and its balances.</summary>
    public static readonly string[] Journal =
        ["journal_entry", "journal_line", "journal_line_by_account", "account_period_balance", "account_cost_object_balance"];

    /// <summary>The state of every record, documents and filed returns among them.</summary>
    public static readonly string[] States = ["stream"];

    /// <summary>How long a test waits for what must happen. Only a test that fails waits this long.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private const string WaitingStatements = """
        SELECT DISTINCT l.pid FROM pg_locks l JOIN pg_stat_activity a ON a.pid = l.pid
        WHERE NOT l.granted AND a.application_name = $1 AND a.query_start >= $2 AND l.relation = ANY ($3::regclass[]::oid[])
          AND l.database = (SELECT oid FROM pg_database WHERE datname = current_database())
        """;

    private readonly NpgsqlDataSource _database;
    private readonly NpgsqlConnection _session;
    private readonly NpgsqlTransaction _lock;
    private readonly string _server;
    private readonly string[] _tables;
    private bool _released;

    private LockedTables(NpgsqlDataSource database, NpgsqlConnection session, NpgsqlTransaction @lock, string server, string[] tables) =>
        (_database, _session, _lock, _server, _tables) = (database, session, @lock, server, tables);

    /// <summary>
    /// The connection string of a server whose statements are to be told from others'. They may wait longer than any test
    /// does: with the usual 30 seconds, a read held on a slow machine would end by itself.
    /// </summary>
    public static string NamedAs(string database, string server) =>
        new NpgsqlConnectionStringBuilder(database) { ApplicationName = server, CommandTimeout = 5 * (int)Patience.TotalSeconds }.ConnectionString;

    /// <summary>Takes the product's background services out of a server, but the one that prepares the identity tables.</summary>
    public static void WithoutBackgroundServices(IServiceCollection services)
    {
        foreach (var service in services.Where(s => s.ServiceType == typeof(IHostedService)
            && s.ImplementationType is { } type && type.FullName!.StartsWith("NewDay.", StringComparison.Ordinal) && type.Name != "IdentityStartup").ToArray())
        {
            services.Remove(service);
        }
    }

    /// <summary>Locks <paramref name="tables"/>, to see the statements of <paramref name="server"/> that need them.</summary>
    public static async Task<LockedTables> LockAsync(string database, string server, string[] tables)
    {
        var source = NpgsqlDataSource.Create(database);
        var session = await source.OpenConnectionAsync(Ct);
        var transaction = await session.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand($"LOCK TABLE {string.Join(", ", tables)} IN ACCESS EXCLUSIVE MODE", session, transaction);
        await command.ExecuteNonQueryAsync(Ct);
        return new LockedTables(source, session, transaction, server, tables);
    }

    /// <summary>The database's clock, to tell statements by when they started.</summary>
    public async Task<DateTimeOffset> NowAsync()
    {
        await using var command = _database.CreateCommand("SELECT clock_timestamp()");
        return new DateTimeOffset((DateTime)(await command.ExecuteScalarAsync(Ct))!);
    }

    /// <summary>The server's statements that wait at the tables, as their PostgreSQL process ids.</summary>
    /// <param name="since">Only those that started at this moment or later.</param>
    public async Task<int[]> StatementsAsync(DateTimeOffset? since = null)
    {
        await using var command = _database.CreateCommand(WaitingStatements);
        command.Parameters.Add(new NpgsqlParameter { Value = _server });
        command.Parameters.Add(new NpgsqlParameter { Value = (since ?? DateTimeOffset.UnixEpoch).UtcDateTime });
        command.Parameters.Add(new NpgsqlParameter { Value = _tables });
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var statements = new List<int>();
        while (await reader.ReadAsync(Ct))
        {
            statements.Add(reader.GetInt32(0));
        }

        return [.. statements];
    }

    /// <summary>Waits until <paramref name="count"/> statements of the server are at the tables.</summary>
    /// <param name="reads">The reads that get there: one that has been answered instead fails the test with its answer.</param>
    /// <param name="since">Only statements that started at this moment or later count.</param>
    public async Task ReachedByAsync(int count, IEnumerable<Task> reads, DateTimeOffset? since = null)
    {
        var asked = reads.ToArray();
        var deadline = DateTime.UtcNow + Patience;
        while (true)
        {
            var now = (await StatementsAsync(since)).Length;
            if (now == count)
            {
                return;
            }

            foreach (var read in asked.Where(r => r.IsCompleted))
            {
                Assert.Fail($"A read must be at the locked {_tables[0]} and has been answered: {await OutcomeAsync(read)}");
            }

            Assert.True(DateTime.UtcNow < deadline, $"{count} reads must be at the locked {_tables[0]}; {now} are after {Patience.TotalSeconds} s.");
            await Task.Delay(20, Ct);
        }
    }

    /// <summary>Asserts that <paramref name="count"/> statements of the server are at the tables, and that no other comes in a second.</summary>
    public async Task StaysAtAsync(int count)
    {
        for (var until = DateTime.UtcNow + TimeSpan.FromSeconds(1); DateTime.UtcNow < until; await Task.Delay(50, Ct))
        {
            Assert.Equal(count, (await StatementsAsync()).Length);
        }
    }

    /// <summary>Waits until <paramref name="read"/> has been answered, or is at the tables with the <paramref name="before"/> statements that were there.</summary>
    public async Task AnsweredOrReachedByAsync(Task read, int before)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (!read.IsCompleted && (await StatementsAsync()).Length <= before)
        {
            Assert.True(DateTime.UtcNow < deadline, $"The read was neither answered nor at the locked {_tables[0]} after {Patience.TotalSeconds} s.");
            await Task.Delay(20, Ct);
        }
    }

    /// <summary>Makes a waiting statement fail, as an error of the database.</summary>
    public async Task FailAsync(int statement)
    {
        await using var command = _database.CreateCommand("SELECT pg_cancel_backend($1)");
        command.Parameters.Add(new NpgsqlParameter { Value = statement });
        Assert.True((bool)(await command.ExecuteScalarAsync(Ct))!, "The waiting statement must still be there to fail.");
    }

    /// <summary>Gives the tables up: every read at them goes on.</summary>
    public async Task ReleaseAsync()
    {
        if (!_released)
        {
            _released = true;
            await _lock.RollbackAsync(CancellationToken.None);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await ReleaseAsync();
        await _lock.DisposeAsync();
        await _session.DisposeAsync();
        await _database.DisposeAsync();
    }

    private static async Task<string> OutcomeAsync(Task read)
    {
        try
        {
            await read;
            return read.GetType().GetProperty(nameof(Task<int>.Result))?.GetValue(read)?.ToString() ?? "without a result";
        }
        catch (Exception e)
        {
            return e.ToString();
        }
    }
}
