using System.Net;
using System.Net.Sockets;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using Npgsql;

namespace NewDay.Kernel.Tests;

/// <summary>A fixture with a PostgreSQL server of its own (#462).</summary>
public sealed class OwnPostgres : PostgresFixture, IAsyncLifetime
{
    protected override bool OwnServer => true;
}

/// <summary>A fixture on the shared server that keeps what its dispose reports (#782) instead of writing it.</summary>
public sealed class ReportingPostgres : PostgresFixture
{
    private readonly List<AggregateException> _reports = [];

    /// <summary>What <see cref="PostgresFixture.DisposeAsync"/> reported, one entry per dispose that left databases.</summary>
    public IReadOnlyList<AggregateException> Reports => _reports;

    protected override void ReportDropFailure(AggregateException failure) => _reports.Add(failure);
}

/// <summary>
/// Guard for #462: the fixtures of a test process share one PostgreSQL server (one container per assembly, not per
/// class), a fixture can still have a server of its own, and a container whose host port leads to another process is
/// recognised instead of handed out. Needs Docker, except the probe tests.
/// </summary>
public sealed class PostgresSharedServerTests(Postgres postgres, OwnPostgres own) : IClassFixture<Postgres>, IClassFixture<OwnPostgres>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Fixtures_of_one_process_share_one_server()
    {
        await using var other = new Postgres();
        await other.InitializeAsync();

        Assert.Equal(postgres.ConnectionString, other.ConnectionString);
        Assert.Equal(PostgresFixture.SharedMaxConnections.ToString(System.Globalization.CultureInfo.InvariantCulture), await ScalarAsync(postgres.ConnectionString, "SHOW max_connections"));
    }

    [Fact]
    public async Task Disposing_a_fixture_leaves_the_shared_server_running()
    {
        var other = new Postgres();
        await other.InitializeAsync();
        await other.DisposeAsync();

        var database = await postgres.CreateDatabaseAsync();
        Assert.Equal("1", await ScalarAsync(database, "SELECT 1"));
    }

    [Fact]
    public async Task Disposing_a_fixture_drops_the_databases_it_created_and_ends_their_connections_but_leaves_others()
    {
        // #782: a fixture on the shared server drops its own databases when it is disposed (the end of its class or
        // collection), forced, as a finished test's pool may still be connected. What that does to the server's
        // statistics area (#780) is PostgresSharedMemoryTests'.
        var neighbour = Name(await postgres.CreateDatabaseAsync());
        var other = new ReportingPostgres();
        await other.InitializeAsync();
        string[] created = [await other.CreateDatabaseAsync(), await other.CreateDatabaseAsync(), await other.CreateDatabaseAsync()];
        string[] names = [.. created.Select(Name)];
        foreach (var database in created)
        {
            await ScalarAsync(database, "CREATE TABLE t (id int); INSERT INTO t VALUES (1); SELECT count(*) FROM t");
        }

        // A name that is taken (another fixture's database, the server's own "postgres") is not the fixture's: creating
        // it fails and leaves the fixture nothing to drop.
        foreach (var taken in new[] { neighbour, "postgres" })
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => other.CreateDatabaseAsync(taken));
            Assert.Equal(PostgresErrorCodes.DuplicateDatabase, refused.SqlState);
        }

        await using (var pooled = new NpgsqlConnection(created[0]))
        {
            await pooled.OpenAsync(Ct); // back to the pool on dispose, still connected on the server
        }

        await using var open = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(created[1]) { Pooling = false }.ConnectionString);
        await open.OpenAsync(Ct);
        string[] all = [.. names.Append(neighbour).Order(StringComparer.Ordinal)];
        Assert.Equal(all, await ExistingAsync(all));
        Assert.NotEqual("0", await ScalarAsync(postgres.ConnectionString, Among("SELECT count(*) FROM pg_stat_activity WHERE datname", names)));

        await other.DisposeAsync();

        Assert.Equal(new[] { neighbour }, await ExistingAsync(all));
        Assert.Equal("0", await ScalarAsync(postgres.ConnectionString, Among("SELECT count(*) FROM pg_stat_activity WHERE datname", names)));
        await Assert.ThrowsAnyAsync<NpgsqlException>(async () =>
        {
            await using var command = new NpgsqlCommand("SELECT 1", open);
            await command.ExecuteScalarAsync(Ct);
        });
        Assert.Equal("1", await ScalarAsync(new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = neighbour }.ConnectionString, "SELECT 1"));
        Assert.Equal(new[] { "postgres" }, await ExistingAsync(["postgres"]));
        Assert.Empty(other.Reports); // Nothing failed: it did not even try "postgres", the database it drops from.
    }

    [Fact]
    public async Task Disposing_a_fixture_drops_the_key_databases_of_its_databases_but_not_a_neighbour_s()
    {
        // #782: a kernel or host on a test database keeps its subjects' keys in a database of their own on the same
        // server, created on first use: {database}_keys by the kernel's rule (PostgresPersonalDataKeyStore.
        // DefaultConnectionString). The fixture drops it with the database.
        var neighbour = await postgres.CreateDatabaseAsync();
        var other = new ReportingPostgres();
        await other.InitializeAsync();
        var database = await other.CreateDatabaseAsync();
        foreach (var tenant in new[] { neighbour, database })
        {
            _ = await PostgresPersonalDataKeyStore.CreateAsync(PostgresPersonalDataKeyStore.DefaultConnectionString(tenant), Ct);
        }

        string[] all = [.. new[] { Name(database), KeysName(database), Name(neighbour), KeysName(neighbour) }.Order(StringComparer.Ordinal)];
        Assert.Equal(all, await ExistingAsync(all));

        await other.DisposeAsync();

        Assert.Equal(new[] { Name(neighbour), KeysName(neighbour) }.Order(StringComparer.Ordinal).ToArray(), await ExistingAsync(all));
        Assert.Empty(other.Reports);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_database_that_cannot_be_dropped_is_reported_by_dispose_or_thrown_by_DropDatabasesAsync_after_every_other_is_dropped(bool dispose)
    {
        // #782: a database left behind is a hiccup of the test machinery, not a failure of the class that used it, so
        // a fixture's dispose reports it (ReportDropFailure) and the run goes on; DropDatabasesAsync, called directly,
        // throws it. Either way the databases after it are still dropped. PostgreSQL refuses to drop a template
        // database, even WITH (FORCE).
        var other = new ReportingPostgres();
        await other.InitializeAsync();
        string[] names = [Name(await other.CreateDatabaseAsync()), Name(await other.CreateDatabaseAsync()), Name(await other.CreateDatabaseAsync())];
        var stuck = names[0];
        await ScalarAsync(postgres.ConnectionString, $"ALTER DATABASE \"{stuck}\" IS_TEMPLATE true");
        try
        {
            AggregateException failure;
            if (dispose)
            {
                await other.DisposeAsync();
                failure = Assert.Single(other.Reports);
            }
            else
            {
                failure = await Assert.ThrowsAsync<AggregateException>(other.DropDatabasesAsync);
                Assert.Empty(other.Reports);
            }

            Assert.Contains($"'{stuck}'", Assert.Single(failure.InnerExceptions).Message, StringComparison.Ordinal);
            Assert.Equal(new[] { stuck }, await ExistingAsync([.. names.Order(StringComparer.Ordinal)]));
        }
        finally
        {
            await ScalarAsync(postgres.ConnectionString, $"ALTER DATABASE \"{stuck}\" IS_TEMPLATE false");
            await ScalarAsync(postgres.ConnectionString, $"DROP DATABASE IF EXISTS \"{stuck}\"");
            await other.DisposeAsync();
        }

        Assert.Empty(await ExistingAsync(names));
    }

    private static string Name(string connectionString) => new NpgsqlConnectionStringBuilder(connectionString).Database!;

    private static string KeysName(string database) => Name(PostgresPersonalDataKeyStore.DefaultConnectionString(database));

    // The names are the fixture's own GUID names, so they can be written into the statement.
    private static string Among(string select, IEnumerable<string> names) => $"{select} IN ({string.Join(", ", names.Select(n => $"'{n}'"))})";

    private async Task<string[]> ExistingAsync(string[] names)
    {
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Pooling = false }.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(Among("SELECT datname FROM pg_database WHERE datname", names) + " ORDER BY datname COLLATE \"C\"", connection);
        var existing = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            existing.Add(reader.GetString(0));
        }

        return [.. existing];
    }

    [Fact]
    public async Task An_own_server_fixture_has_a_server_and_log_of_its_own()
    {
        Assert.NotEqual(new NpgsqlConnectionStringBuilder(postgres.ConnectionString).Port, new NpgsqlConnectionStringBuilder(own.ConnectionString).Port);
        Assert.Equal("100", await ScalarAsync(own.ConnectionString, "SHOW max_connections"));
        Assert.Contains("database system is ready to accept connections", await own.ServerLogAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_shared_server_log_is_refused()
    {
        _ = postgres.ConnectionString; // Skips the test with NEWDAY_SKIP_POSTGRES_TESTS=1.

        await Assert.ThrowsAsync<InvalidOperationException>(postgres.ServerLogAsync);
    }

    [Fact]
    public void The_server_port_is_published_on_127_0_0_1_so_no_host_listener_can_take_it()
    {
        // #462: published on every address, Docker Desktop on macOS let a host listener on 127.0.0.1 hold the same port,
        // and connections to 127.0.0.1 reached that listener. Published on 127.0.0.1 itself, the bind is refused.
        var server = new NpgsqlConnectionStringBuilder(postgres.ConnectionString);
        Assert.Equal(PostgresFixture.HostAddress, server.Host);

        AssertBindRefused(server.Port, reuseAddress: false);
        if (OperatingSystem.IsMacOS())
        {
            AssertBindRefused(server.Port, reuseAddress: true); // Windows' SO_REUSEADDR means something else.
        }
    }

    private static void AssertBindRefused(int port, bool reuseAddress)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        if (reuseAddress)
        {
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        }

        var refused = Assert.Throws<SocketException>(() => socket.Bind(new IPEndPoint(IPAddress.Loopback, port)));
        Assert.Equal(SocketError.AddressAlreadyInUse, refused.SocketErrorCode);
    }

    [Fact]
    public async Task A_server_that_never_gets_ready_fails_at_the_limit_with_a_message_of_its_own()
    {
        _ = postgres.ConnectionString; // Skips the test with NEWDAY_SKIP_POSTGRES_TESTS=1.

        // #980: the container runs, but there is no PostgreSQL in it. Without a limit every fixture of the process waits for it.
        var error = await Assert.ThrowsAsync<TimeoutException>(() => PostgresFixture.StartServerAsync(b => b.WithEntrypoint("sh", "-c", "sleep 600"), TimeSpan.FromSeconds(5)));

        Assert.Equal("The PostgreSQL container was not ready within 5 seconds (#980).", error.Message);
    }

    [Fact]
    public async Task The_probe_accepts_a_PostgreSQL_server()
    {
        Assert.Null(await PostgresFixture.ProbeAsync(postgres.ConnectionString));
    }

    [Fact]
    public async Task The_probe_recognises_an_HTTP_listener_on_the_port_as_not_PostgreSQL()
    {
        // As in #462: a process on the host listens on 127.0.0.1 at the port Docker mapped to the container and answers
        // HTTP; Npgsql then reads "H" in reply to its SSLRequest.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var answering = AnswerHttpAsync(listener);

        var problem = await PostgresFixture.ProbeAsync(ConnectionTo(listener), attempts: 3, timeoutSeconds: 2);

        Assert.NotNull(problem);
        Assert.Contains("unknown response", problem, StringComparison.OrdinalIgnoreCase);
        listener.Stop();
        await answering;
    }

    [Fact]
    public async Task The_probe_reports_a_listener_that_never_answers()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        var problem = await PostgresFixture.ProbeAsync(ConnectionTo(listener), attempts: 1, timeoutSeconds: 1);

        Assert.NotNull(problem);
    }

    private static string ConnectionTo(TcpListener listener) => new NpgsqlConnectionStringBuilder
    {
        Host = "127.0.0.1", Port = ((IPEndPoint)listener.LocalEndpoint).Port, Username = "postgres", Password = "postgres", Database = "postgres",
    }.ConnectionString;

    private static async Task AnswerHttpAsync(TcpListener listener)
    {
        try
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(Ct);
                await client.GetStream().WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), Ct);
            }
        }
        catch (Exception e) when (e is ObjectDisposedException or SocketException or IOException or InvalidOperationException or OperationCanceledException)
        {
            // Stopped.
        }
    }

    private static async Task<string?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToString(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
    }
}
