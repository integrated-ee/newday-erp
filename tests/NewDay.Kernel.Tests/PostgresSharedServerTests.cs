using System.Net;
using System.Net.Sockets;
using NewDay.Kernel.Testing;
using Npgsql;

namespace NewDay.Kernel.Tests;

/// <summary>A fixture with a PostgreSQL server of its own (#462).</summary>
public sealed class OwnPostgres : PostgresFixture, IAsyncLifetime
{
    protected override bool OwnServer => true;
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
