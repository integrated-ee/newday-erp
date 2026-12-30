using System.Collections.Concurrent;
using System.Data;
using Docker.DotNet.Models;
using NewDay.Kernel.Postgres;
using Npgsql;
using Testcontainers.PostgreSql;

namespace NewDay.Kernel.Testing;

/// <summary>
/// A throwaway PostgreSQL 17 server in Docker (Testcontainers); never a shared database. Give each test its own database
/// with <see cref="CreateDatabaseAsync"/>.
/// <para>
/// By default every fixture in a test process uses one server, started on first use and removed when the process ends
/// (Testcontainers' Ryuk, or the process-exit handler): one container per test assembly instead of one per class, so a
/// loaded laptop starts far fewer containers (#462). A fixture that needs a server of its own (its log, server-wide
/// statistics or settings) overrides <see cref="OwnServer"/>.
/// </para>
/// <para>
/// Disposing a fixture on the shared server drops the databases it created and their personal-data key databases
/// (<see cref="DropDatabasesAsync"/>), so the server holds only the databases of the fixtures still in use, not one per
/// finished test (#782). A database it cannot drop is reported (<see cref="ReportDropFailure"/>), not thrown.
/// </para>
/// <para>
/// Framework neutral. With xUnit v3, derive a fixture and add the interface:
/// <c>public sealed class Postgres : PostgresFixture, IAsyncLifetime;</c> then use
/// <c>IClassFixture&lt;Postgres&gt;</c>.
/// </para>
/// </summary>
public class PostgresFixture : IAsyncDisposable
{
    /// <summary>The image every test uses: the major version production runs.</summary>
    public const string Image = "postgres:17";

    /// <summary>
    /// With this environment variable set to <c>1</c> the container does not start and the fixture's tests are reported
    /// as skipped. Fast local CI sets it when a change touches no PostgreSQL code (<c>tools/local-ci.sh --fast</c>, #422).
    /// </summary>
    public const string SkipVariable = "NEWDAY_SKIP_POSTGRES_TESTS";

    /// <summary>
    /// Connection limit of the shared server: every test class of the process opens its pools on it, as many classes at
    /// once as the test runner runs in parallel (PostgreSQL's default is 100).
    /// </summary>
    public const int SharedMaxConnections = 1000;

    /// <summary>
    /// Size of the container's <c>/dev/shm</c>, where PostgreSQL keeps its dynamic shared memory (Docker's default is
    /// 64 MB). Since PostgreSQL 15 the cumulative statistics live there: an entry per table and index of every database,
    /// in an area that grows by segments of doubling size and never shrinks. When the shared server kept every test's
    /// database until the process ended, some 50 kB of statistics each, a test assembly of about 1,200 databases needed a
    /// 32 MB segment beyond the 62 MB it held, and connections failed with "could not resize shared memory segment ... No
    /// space left on device" (53100, #780). Now a fixture drops its databases and their key databases when it is
    /// disposed, and a dropped database's entries are reused by the next ones (#782), so the area is bounded by the
    /// databases of the fixtures in use at once; 1 GiB stays as headroom (for databases a test makes itself, and for
    /// drops that fail). tmpfs holds only the pages PostgreSQL writes, so the limit costs nothing until it is used.
    /// </summary>
    public const long SharedMemoryBytes = 1L << 30;

    /// <summary>The host address the container's port is published on, and the only one: see <see cref="StartServerAsync"/>.</summary>
    public const string HostAddress = "127.0.0.1";

    /// <summary>
    /// How long a container may take until it is ready, a first pull of the image included. Every fixture of the process waits for
    /// the shared server, and no test has begun by then, so without a limit a start that never ends says nothing at all (#980).
    /// </summary>
    public static readonly TimeSpan StartLimit = TimeSpan.FromMinutes(5);

    /// <summary>How long the removal of a container that failed its start may take, so that a Docker that does not answer does not hold up the failure (#980).</summary>
    private static readonly TimeSpan RemovalLimit = TimeSpan.FromSeconds(30);

    private const int StartAttempts = 3;

    // A drop waits for a checkpoint; on a loaded machine that can take longer than Npgsql's default 30 s command timeout.
    private const int DropTimeoutSeconds = 120;

    // A failed start of the shared server is given to the next fixtures for this long instead of being retried by each.
    private static readonly TimeSpan FailedStartMemory = TimeSpan.FromSeconds(30);

    private static readonly SemaphoreSlim SharedGate = new(1, 1);
    private static PostgreSqlContainer? s_shared;
    private static (Exception Error, DateTimeOffset At)? s_sharedFailure;

    // The databases CreateDatabaseAsync made, dropped by DropDatabasesAsync (tests of a class may create them in parallel).
    private readonly ConcurrentQueue<string> _databases = new();

    private PostgreSqlContainer? _container;

    /// <summary>
    /// True for a fixture that needs a PostgreSQL server of its own instead of the process's shared one, e.g. to read
    /// the server log (<see cref="ServerLogAsync"/>). Costs a container per fixture instance.
    /// </summary>
    protected virtual bool OwnServer => false;

    /// <summary>
    /// Changes this fixture's own server before it starts (with <see cref="OwnServer"/> only), e.g. server settings with
    /// <c>WithCommand("-c", "autovacuum=off")</c>. The shared server is the same for every fixture of the process.
    /// </summary>
    /// <param name="builder">The container as <see cref="StartServerAsync"/> builds it.</param>
    protected virtual PostgreSqlBuilder ConfigureOwnServer(PostgreSqlBuilder builder) => builder;

    /// <summary>Connection string of the server's default database; available after <see cref="InitializeAsync"/>.</summary>
    public string ConnectionString => _container?.GetConnectionString() ?? throw Unavailable();

    /// <summary>True when <see cref="SkipVariable"/> asks to skip the PostgreSQL tests; a fixture then starts nothing.</summary>
    public static bool SkipRequested => Environment.GetEnvironmentVariable(SkipVariable) == "1";

    /// <summary>
    /// What a fixture that has no server throws: with <see cref="SkipVariable"/> set, the dynamic-skip token xUnit
    /// recognises (the test is reported as skipped); otherwise "not started".
    /// </summary>
    public static InvalidOperationException Unavailable() => SkipRequested
        ? new("$XunitDynamicSkip$PostgreSQL tests are skipped (" + SkipVariable + "=1).")
        : new("Call InitializeAsync first.");

    /// <summary>Starts this fixture's own server, or the process's shared one if it is not running yet.</summary>
    public async ValueTask InitializeAsync()
    {
        if (SkipRequested)
        {
            return; // Every use of the server (ConnectionString, CreateDatabaseAsync) skips the test instead.
        }

        _container = OwnServer ? await StartServerAsync(ConfigureOwnServer).ConfigureAwait(false) : await SharedServerAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Starts a PostgreSQL 17 container with its port published on <see cref="HostAddress"/> only, and returns it once a
    /// connection through that port is proven to reach it (#462).
    /// <para>
    /// Published on every address (Testcontainers' default), Docker Desktop on macOS gave a container a host port that a
    /// process on the Mac already listened on at 127.0.0.1 (an HTTP listener of another test process, another tool);
    /// Npgsql connecting to 127.0.0.1 then reached that process ("Received unknown response H for SSLRequest", or a
    /// connect timeout). Published on 127.0.0.1 itself, the operating system refuses that collision in both directions:
    /// Docker picks another port, and a later listener cannot bind the container's. The probe stays as a check; a
    /// container that fails it is removed and a new one started, up to three times.
    /// </para>
    /// </summary>
    /// <param name="configure">Changes the container, e.g. server settings with <c>WithCommand("-c", ...)</c>.</param>
    /// <param name="limit">How long the container may take until it is ready; <see cref="StartLimit"/> when null.</param>
    /// <exception cref="TimeoutException">The container was not ready within the limit. It is removed, and no other is tried.</exception>
    public static async Task<PostgreSqlContainer> StartServerAsync(Func<PostgreSqlBuilder, PostgreSqlBuilder>? configure = null, TimeSpan? limit = null)
    {
        var wait = limit ?? StartLimit;
        var failures = new List<string>();
        for (var attempt = 1; attempt <= StartAttempts; attempt++)
        {
            var builder = new PostgreSqlBuilder(Image);
            var container = (configure is null ? builder : configure(builder))
                .WithCreateParameterModifier(PublishOnHostAddressOnly)
                .WithCreateParameterModifier(GiveSharedMemory)
                .Build();
            string? problem;
            using var timeout = new CancellationTokenSource(wait);
            try
            {
                await container.StartAsync(timeout.Token).ConfigureAwait(false);
                problem = await ProbeAsync(container.GetConnectionString()).ConfigureAwait(false);
                if (problem is null)
                {
                    return container;
                }

                problem = $"attempt {attempt}, host port {container.GetMappedPublicPort(PostgreSqlBuilder.PostgreSqlPort)}: {problem}";
            }
            catch (Exception e)
            {
                await DisposeQuietlyAsync(container).ConfigureAwait(false); // Never masks the start's own error.
                if (timeout.IsCancellationRequested)
                {
                    throw new TimeoutException($"The PostgreSQL container was not ready within {wait.TotalSeconds:0} seconds (#980).", e);
                }

                throw;
            }

            failures.Add(problem);
            await DisposeQuietlyAsync(container).ConfigureAwait(false);
        }

        throw new InvalidOperationException(
            "The PostgreSQL container could not be reached through its mapped host port (#462): " + string.Join("; ", failures));
    }

    private static void PublishOnHostAddressOnly(CreateContainerParameters parameters)
    {
        if (parameters.HostConfig?.PortBindings is not { } bindings)
        {
            return;
        }

        foreach (var binding in bindings.Values.SelectMany(b => b))
        {
            binding.HostIP = HostAddress;
        }
    }

    private static void GiveSharedMemory(CreateContainerParameters parameters)
    {
        parameters.HostConfig ??= new HostConfig();
        parameters.HostConfig.ShmSize = SharedMemoryBytes;
    }

    private static async Task DisposeQuietlyAsync(PostgreSqlContainer container)
    {
        try
        {
            await container.DisposeAsync().AsTask().WaitAsync(RemovalLimit).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Cleanup after a failure: the failure is what the caller must see; Ryuk removes the rest.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    /// <summary>
    /// Null when a PostgreSQL server answers at <paramref name="connectionString"/>; otherwise what answered instead
    /// (e.g. another process's HTTP listener on that port) or why nothing did. Tries a few times, as the port forwarding
    /// of a container that has just started may lag behind the server inside it.
    /// </summary>
    public static async Task<string?> ProbeAsync(string connectionString, int attempts = 3, int timeoutSeconds = 5)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false, Timeout = timeoutSeconds, CommandTimeout = timeoutSeconds };
        string? problem = null;
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                await using var connection = new NpgsqlConnection(builder.ConnectionString);
                await connection.OpenAsync().ConfigureAwait(false);
                await using var command = new NpgsqlCommand("SELECT 1", connection);
                await command.ExecuteScalarAsync().ConfigureAwait(false);
                return null;
            }
#pragma warning disable CA1031 // Whatever went wrong is the answer: the caller replaces the container or reports it.
            catch (Exception e) when (e is not OutOfMemoryException)
#pragma warning restore CA1031
            {
                problem = e.GetType().Name + ": " + e.Message;
                // Npgsql's wording when the first byte of the reply is not PostgreSQL's (checked with Npgsql 10; another
                // version may word it differently, and then the probe only retries before reporting it).
                if (e.Message.Contains("unknown response", StringComparison.OrdinalIgnoreCase))
                {
                    return problem; // Something that is not PostgreSQL holds the port; retrying cannot help.
                }
            }

            if (attempt < attempts)
            {
                await Task.Delay(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            }
        }

        return problem;
    }

    private static async Task<PostgreSqlContainer> SharedServerAsync()
    {
        await SharedGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (s_shared is not null)
            {
                return s_shared;
            }

            if (s_sharedFailure is { } failure && DateTimeOffset.UtcNow - failure.At < FailedStartMemory)
            {
                throw new InvalidOperationException("The shared PostgreSQL server failed to start a moment ago (#462).", failure.Error);
            }

            try
            {
                s_shared = await StartServerAsync(b => b.WithCommand("-c", $"max_connections={SharedMaxConnections}")).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                s_sharedFailure = (e, DateTimeOffset.UtcNow); // After FailedStartMemory the next fixture tries again.
                throw;
            }

            AppDomain.CurrentDomain.ProcessExit += (_, _) => RemoveShared();
            return s_shared;
        }
        finally
        {
            SharedGate.Release();
        }
    }

    // Best effort at process exit; Ryuk removes the container anyway once the test process is gone.
    private static void RemoveShared()
    {
        try
        {
            s_shared?.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(10));
        }
        catch (AggregateException)
        {
            // Left to Ryuk.
        }
    }

    /// <summary>Creates an empty database and returns its connection string.</summary>
    /// <param name="name">The database name; a random one when null.</param>
    public async Task<string> CreateDatabaseAsync(string? name = null)
    {
        name ??= "t_" + Guid.NewGuid().ToString("N");
        var builder = new NpgsqlConnectionStringBuilder(ConnectionString);
        await using (var connection = new NpgsqlConnection(builder.ConnectionString))
        {
            try
            {
                await connection.OpenAsync().ConfigureAwait(false);
            }
            catch (NpgsqlException e)
            {
                // Say so when the port no longer leads to this PostgreSQL server (#462), instead of a bare timeout.
                if (await ProbeAsync(builder.ConnectionString, attempts: 1).ConfigureAwait(false) is { } problem)
                {
                    throw new InvalidOperationException(
                        $"PostgreSQL at {builder.Host}:{builder.Port} does not answer (#462): {problem}", e);
                }

                throw;
            }

            // From template0, which nobody can connect to: the default template1 refuses a copy while anything, such as
            // an autovacuum worker, is connected to it ("being accessed by other users", seen in main's full CI on a loaded machine).
            await using var command = new NpgsqlCommand($"CREATE DATABASE {QuotedName(name)} TEMPLATE template0", connection);
            await command.ExecuteNonQueryAsync().ConfigureAwait(false);
            _databases.Enqueue(name);
        }

        builder.Database = name;
        // A finished test leaves its pool's connections idle; close them after a moment instead of after Npgsql's
        // default five minutes, so finished tests do not hold the server's connections (#395).
        builder.ConnectionIdleLifetime = 2;
        builder.ConnectionPruningInterval = 1;
        return builder.ConnectionString;
    }

    /// <summary>
    /// The server's log so far (standard output and error of the container), e.g. to check that no personal data reached
    /// it (spec personal-data PD8, PD32). Only for a fixture with <see cref="OwnServer"/>: the shared server's log holds
    /// every test class's statements.
    /// </summary>
    public async Task<string> ServerLogAsync()
    {
        var container = _container ?? throw Unavailable();
        if (!OwnServer)
        {
            throw new InvalidOperationException(
                "The shared PostgreSQL server's log holds every test class's statements; override OwnServer to read a log of your own.");
        }

        var (stdout, stderr) = await container.GetLogsAsync().ConfigureAwait(false);
        return stdout + Environment.NewLine + stderr;
    }

    /// <summary>
    /// Drops every database this fixture has created so far, and with each the personal-data key database that a kernel
    /// or host on it creates on the same server on first use (<c>{database}_keys</c>, by the kernel's own rule:
    /// <see cref="PostgresPersonalDataKeyStore.DefaultConnectionString"/>), with <c>WITH (FORCE)</c>: the server ends the
    /// connections still open to them, such as the idle ones of a finished test's pool. Other fixtures' databases stay,
    /// and so does a database this fixture failed to create because its name was taken. A dropped database's cumulative
    /// statistics are freed for the next databases to reuse, so the server's statistics area stops growing with the
    /// number of finished tests (#780, #782).
    /// <para>
    /// Every database is tried: one that cannot be dropped does not stop the others, and when its failure broke the
    /// connection the next database gets a new one. Only when no connection to the server can be opened are the databases
    /// left named instead of tried. The failures are thrown together; the databases are forgotten either way.
    /// </para>
    /// </summary>
    /// <exception cref="AggregateException">A database could not be dropped; one inner exception per failure.</exception>
    public async Task DropDatabasesAsync()
    {
        if (_container is null || _databases.IsEmpty)
        {
            return;
        }

        var server = new NpgsqlConnectionStringBuilder(ConnectionString) { Pooling = false, CommandTimeout = DropTimeoutSeconds };
        var pending = new List<string>();
        while (_databases.TryDequeue(out var name))
        {
            pending.Add(name);
            pending.Add(KeyDatabaseOf(server, name));
        }

        var failures = new List<Exception>();
        NpgsqlConnection? connection = null;
        try
        {
            for (var i = 0; i < pending.Count; i++)
            {
                if (connection is not { State: ConnectionState.Open })
                {
                    if (connection is not null)
                    {
                        await connection.DisposeAsync().ConfigureAwait(false);
                    }

                    connection = new NpgsqlConnection(server.ConnectionString);
                    try
                    {
                        await connection.OpenAsync().ConfigureAwait(false);
                    }
#pragma warning disable CA1031 // Whatever the cause, nothing more can be dropped: the caller gets it with the names left.
                    catch (Exception e) when (e is not OutOfMemoryException)
#pragma warning restore CA1031
                    {
                        failures.Add(new InvalidOperationException(
                            $"The test databases {string.Join(", ", pending.Skip(i).Select(n => $"'{n}'"))} could not be dropped: no connection to the server could be opened (#782): {e.Message}", e));
                        break;
                    }
                }

                try
                {
                    await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {QuotedName(pending[i])} WITH (FORCE)", connection);
                    await drop.ExecuteNonQueryAsync().ConfigureAwait(false);
                }
#pragma warning disable CA1031 // Whatever the cause, the next databases are still tried; the caller gets every failure.
                catch (Exception e) when (e is not OutOfMemoryException)
#pragma warning restore CA1031
                {
                    failures.Add(new InvalidOperationException($"The test database '{pending[i]}' could not be dropped (#782): {e.Message}", e));
                }
            }
        }
        finally
        {
            if (connection is not null)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }
        }

        if (failures.Count > 0)
        {
            throw new AggregateException(failures);
        }
    }

    // The key database of a test database, named by the kernel's own rule, so a renamed rule cannot leave them behind.
    private static string KeyDatabaseOf(NpgsqlConnectionStringBuilder server, string database) =>
        new NpgsqlConnectionStringBuilder(PostgresPersonalDataKeyStore.DefaultConnectionString(
            new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = database }.ConnectionString)).Database!;

    private static string QuotedName(string name) => "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    /// <summary>
    /// Reports the databases <see cref="DisposeAsync"/> could not drop. By default on standard error: a database left
    /// behind is a hiccup of the test machinery, not a failure of the tests that used it, so the run goes on and the
    /// cause can still be read. A derived fixture can send it to its test framework's diagnostics instead.
    /// </summary>
    /// <param name="failure">What <see cref="DropDatabasesAsync"/> threw: one inner exception per failure.</param>
    protected virtual void ReportDropFailure(AggregateException failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        Console.Error.WriteLine(
            $"{nameof(PostgresFixture)}: test databases left on the server (#782):{Environment.NewLine}"
            + string.Join(Environment.NewLine, failure.InnerExceptions.Select(e => "  " + e.Message)));
    }

    /// <summary>
    /// Stops and removes this fixture's own server (its databases go with it). On the shared server, which stays for the
    /// process's other fixtures, drops the databases this fixture created and their key databases
    /// (<see cref="DropDatabasesAsync"/>); what it cannot drop it reports (<see cref="ReportDropFailure"/>) instead of
    /// throwing.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            if (OwnServer)
            {
                await _container.DisposeAsync().ConfigureAwait(false);
            }
            else
            {
                try
                {
                    await DropDatabasesAsync().ConfigureAwait(false);
                }
                catch (AggregateException failure)
                {
                    ReportDropFailure(failure);
                }
            }
        }

        GC.SuppressFinalize(this);
    }
}
