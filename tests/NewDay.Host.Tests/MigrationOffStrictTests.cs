using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Modules.Finance;
using Npgsql;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/migration-off.md, amendment "strict migration off" (#666), MO9-MO18 and MO23-MO28: with
/// <c>Database:MigrateOnStartup=false</c> a host outside Development and Testing refuses to start unless the database is
/// migrated (kernel schema current, identity tables, the e-invoicing poll lease table, and the personal-data key store,
/// not owned by the server's role and readable and writable by it); in Development and Testing it warns once and starts.
/// The key store is the migration job's (<c>NewDayDatabase.MigrateAsync</c>).
/// Each test has its own databases and roles. Needs Docker.
/// </summary>
/// <remarks>
/// PUBLIC_SURFACE assumed (#666): <c>NewDay.Host.DatabaseNotMigratedException</c> (an <see cref="InvalidOperationException"/>
/// with <c>IReadOnlyList&lt;string&gt; Missing</c>), <c>NewDayDatabase.MigrateAsync(owner, appRole, keysConnectionString, ct)</c>,
/// <c>NewDayDatabase.EnsureMigratedAsync(database, keysConnectionString, ct)</c>, <c>NewDayHost.StartWaitSecondsKey</c>,
/// <c>PostgresPersonalDataKeyStore.Open(cs, createOnFirstUse)</c>, and the job's key <c>Migrate:KeysConnectionString</c>.
/// </remarks>
public sealed class MigrationOffStrictTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AppPassword = "test-only-app-pw-66601";

    private const string RunTheMigration = "NewDay.Server migrate";

    private const string MigrationOff = "--Database:MigrateOnStartup=false";

    private const string KeyTableName = "personal_data_key";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- the error text (spec "Error text"), built from the table, never from the implementation ------------------------

    private const string KernelMissing = "the kernel schema does not exist";

    private const string IdentityMissing = "the identity tables do not exist";

    private const string EInvoicingMissing = "the e-invoicing poll lease table does not exist";

    private const string KeyTableMissing = "the personal-data key table does not exist";

    private const string KeyTableOwnedByServer = "the personal-data key table is owned by the server's role";

    private const string KeyTableRights = "the server's role cannot read and write the personal-data key table";

    private const string TextStart = "The database is not migrated for this server: ";

    private static string Unreachable(string name) => $"the database {name} cannot be reached";

    private static string DatabaseMissing(string name) => $"the database {name} does not exist";

    private static string KernelOld(int installed) => $"the kernel schema is version {installed}, this server needs {KernelSchema.CurrentVersion}";

    private static string KernelNewer(int installed) => $"the kernel schema is version {installed}, newer than this server ({KernelSchema.CurrentVersion})";

    private static string KeyDatabaseMissing(string name) => $"the personal-data key database {name} does not exist";

    private static string SignIn(string name) => $"the server's role cannot sign in to {name}";

    private static string Connect(string name) => $"the server's role may not connect to {name}";

    private static string ErrorText(params string[] missing) =>
        TextStart + string.Join("; ", missing)
        + ". Database:MigrateOnStartup is off, so the server creates no tables or databases itself. Run the migration first (NewDay.Server migrate), then start the server again.";

    /// <summary>MO9's items: everything on an empty database whose default key database is missing.</summary>
    private static string[] EverythingMissing(string keysName) => [KernelMissing, IdentityMissing, EInvoicingMissing, KeyDatabaseMissing(keysName)];

    // ---- hosts --------------------------------------------------------------------------------------------------------

    /// <summary>Development and Testing, compared as ASP.NET Core compares environment names.</summary>
    private static bool IsDevelopmentLike(string? environment) =>
        string.Equals(environment, "Development", StringComparison.OrdinalIgnoreCase) || string.Equals(environment, "Testing", StringComparison.OrdinalIgnoreCase);

    private static bool IsStaging(string? environment) => string.Equals(environment, "Staging", StringComparison.OrdinalIgnoreCase);

    /// <summary>Captures every log line with its level, category, event id, text (with the exception) and exception.</summary>
    private sealed class StartLogs : ILoggerProvider
    {
        private readonly ConcurrentQueue<LogLine> _lines = new();

        public IReadOnlyCollection<LogLine> Lines => [.. _lines];

        public ILogger CreateLogger(string categoryName) => new Logger(_lines, categoryName);

        public void Dispose()
        {
        }

        private sealed class Logger(ConcurrentQueue<LogLine> lines, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                lines.Enqueue(new LogLine(logLevel, category, eventId.Id, formatter(state, exception), exception));
        }
    }

    private sealed record LogLine(LogLevel Level, string Category, int EventId, string Message, Exception? Exception)
    {
        /// <summary>The message with the whole exception (inner exceptions included), as a log sink writes it.</summary>
        public string Full => Message + " " + Exception;
    }

    /// <summary>A hosted service that records whether the host got as far as starting hosted services.</summary>
    private sealed class StartProbe : IHostedService
    {
        private int _starts;

        public int Starts => Volatile.Read(ref _starts);

        public Task StartAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _starts);
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>A built host, its logs, its start probe and its fake Entra ID (when the environment needs one).</summary>
    private sealed class Run(WebApplication app, StartLogs logs, StartProbe probe, FakeEntra? entra) : IAsyncDisposable
    {
        public WebApplication App { get; } = app;

        public StartLogs Logs { get; } = logs;

        public StartProbe Probe { get; } = probe;

        public async Task<HttpStatusCode> HealthAsync()
        {
            using var client = App.GetTestClient();
            using var response = await client.GetAsync("/health", Ct);
            return response.StatusCode;
        }

        public async ValueTask DisposeAsync()
        {
            await App.DisposeAsync();
            entra?.Dispose();
        }
    }

    private sealed record Refusal(DatabaseNotMigratedException Error, StartLogs Logs, StartProbe Probe, TimeSpan Took);

    /// <summary>
    /// Builds and maps a host: <paramref name="environment"/> (null passes no <c>--environment</c>), the database (null passes
    /// none), the settings, token keys outside Development and Testing, and Entra ID outside Development, Testing and Staging
    /// (the host refuses those without it before start).
    /// </summary>
    private static Run Build(string? environment, string? connectionString, IEnumerable<string>? settings = null, IReadOnlyList<IModule>? modules = null)
    {
        var args = new List<string>();
        if (environment is not null)
        {
            args.Add($"--environment={environment}");
        }

        if (connectionString is not null)
        {
            args.Add($"--ConnectionStrings:{NewDayHost.DatabaseName}={connectionString}");
        }

        FakeEntra? entra = null;
        if (!IsDevelopmentLike(environment))
        {
            args.AddRange(TestKeys.A.ToArgs());
            if (!IsStaging(environment))
            {
                entra = new FakeEntra();
                args.AddRange(EntraHost.EntraArgs(entra));
                args.Add("--Identity:WebRedirectUris:0=https://app.example.test/signin-callback");
            }
        }

        args.AddRange(settings ?? []);
        var logs = new StartLogs();
        var probe = new StartProbe();
        try
        {
            var builder = NewDayHost.CreateBuilder([.. args], modules ?? [new FinanceModule()]);
            builder.WebHost.UseTestServer();
            builder.Logging.AddProvider(logs);
            builder.Logging.AddFilter<StartLogs>(null, LogLevel.Trace);
            if (entra is not null)
            {
                builder.Services.AddHttpClient(NewDayIdentity.EntraHttpClientName).ConfigurePrimaryHttpMessageHandler(entra.CreateHandler);
            }

            builder.Services.AddSingleton<IHostedService>(probe);
            var app = builder.Build();
            app.MapNewDay();
            return new Run(app, logs, probe, entra);
        }
        catch
        {
            entra?.Dispose();
            throw;
        }
    }

    private static async Task<Run> StartAsync(string? environment, string? connectionString, IEnumerable<string>? settings = null, IReadOnlyList<IModule>? modules = null)
    {
        var run = Build(environment, connectionString, settings, modules);
        try
        {
            await run.App.StartAsync(Ct);
            return run;
        }
        catch
        {
            await run.DisposeAsync();
            throw;
        }
    }

    /// <summary>Starts the host and expects <c>StartAsync</c> to throw <see cref="DatabaseNotMigratedException"/>.</summary>
    private static async Task<Refusal> RefusedAsync(
        string? environment,
        string? connectionString,
        IEnumerable<string>? settings = null,
        IReadOnlyList<IModule>? modules = null,
        Action<WebApplication>? beforeStart = null)
    {
        var run = Build(environment, connectionString, settings, modules);
        try
        {
            beforeStart?.Invoke(run.App);
            var watch = Stopwatch.StartNew();
            var refused = await Assert.ThrowsAsync<DatabaseNotMigratedException>(() => run.App.StartAsync(Ct));
            return new Refusal(refused, run.Logs, run.Probe, watch.Elapsed);
        }
        finally
        {
            await run.DisposeAsync();
        }
    }

    /// <summary>The settings of a host with migration off and a short start wait.</summary>
    private static string[] Off(int startWaitSeconds = 2, params string[] more) =>
        [MigrationOff, $"--{NewDayHost.StartWaitSecondsKey}={startWaitSeconds}", .. more];

    /// <summary>Asserts the refusal lists exactly these items, the message is the error text, and it was logged at Critical.</summary>
    private static void AssertRefused(Refusal refusal, params string[] missing)
    {
        Assert.True(typeof(InvalidOperationException).IsAssignableFrom(refusal.Error.GetType()), "DatabaseNotMigratedException is an InvalidOperationException.");
        Assert.Equal(missing, refusal.Error.Missing);
        Assert.Equal(ErrorText(missing), refusal.Error.Message);
        Assert.Contains(RunTheMigration, refusal.Error.Message, StringComparison.Ordinal);
        Assert.True(
            refusal.Logs.Lines.Any(l => l.Level == LogLevel.Critical && l.Message.Contains(ErrorText(missing), StringComparison.Ordinal)),
            "The error text must be logged at Critical; logged at Warning or above: "
            + string.Join(" | ", refusal.Logs.Lines.Where(l => l.Level >= LogLevel.Warning).Select(l => $"[{l.Level} {l.Category}] {l.Message}")));
        Assert.True(refusal.Probe.Starts == 0, "No hosted service may start: the check runs before every StartAsync (the web server's and the workers' included).");
    }

    // ---- databases ----------------------------------------------------------------------------------------------------

    private static string DatabaseOf(string connectionString) => new NpgsqlConnectionStringBuilder(connectionString).Database!;

    private string Superuser(string database) =>
        new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = database, Pooling = false }.ConnectionString;

    private static string OnDatabase(string connectionString, string database) =>
        new NpgsqlConnectionStringBuilder(connectionString) { Database = database }.ConnectionString;

    private async Task AsSuperuserAsync(string database, string sql)
    {
        await using var connection = new NpgsqlConnection(Superuser(database));
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task ExecAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<object?> ScalarAsync(string connectionString, string sql, params object[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var parameter in parameters)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = parameter });
        }

        var value = await command.ExecuteScalarAsync(Ct);
        return value is DBNull ? null : value;
    }

    private static async Task<List<string>> ListAsync(string connectionString, string sql, params object[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var parameter in parameters)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = parameter });
        }

        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(reader.IsDBNull(0) ? "<null>" : reader.GetValue(0).ToString()!);
        }

        return rows;
    }

    private async Task<bool> DatabaseExistsAsync(string name) =>
        (long)(await ScalarAsync(Superuser("postgres"), "SELECT count(*) FROM pg_database WHERE datname = $1", name))! == 1L;

    private async Task<bool> RoleExistsAsync(string name) =>
        (long)(await ScalarAsync(Superuser("postgres"), "SELECT count(*) FROM pg_roles WHERE rolname = $1", name))! == 1L;

    private async Task<string?> KeyTableOwnerAsync(string keysName) =>
        (string?)await ScalarAsync(Superuser(keysName), "SELECT tableowner::text FROM pg_tables WHERE schemaname = 'public' AND tablename = $1", KeyTableName);

    /// <summary>Asserts no relation outside the system schemas, no schema besides public and the system ones, and no key database.</summary>
    private async Task AssertNothingCreatedAsync(string database, string keysName)
    {
        var check = Superuser(DatabaseOf(database));
        Assert.Empty(await ListAsync(
            check,
            "SELECT n.nspname || '.' || c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace "
            + "WHERE n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'pg\\_%' ORDER BY 1"));
        Assert.Empty(await ListAsync(
            check,
            "SELECT nspname::text FROM pg_namespace WHERE nspname NOT IN ('public', 'pg_catalog', 'information_schema') AND nspname NOT LIKE 'pg\\_%' ORDER BY 1"));
        Assert.False(await DatabaseExistsAsync(keysName), $"The key database {keysName} must not be created with migration off.");
    }

    /// <summary>Every table (any schema but the system ones) not owned by <paramref name="owner"/>, as "schema.table (owner)".</summary>
    private static Task<List<string>> TablesNotOwnedByAsync(string connectionString, string owner) =>
        ListAsync(
            connectionString,
            "SELECT schemaname || '.' || tablename || ' (' || tableowner || ')' FROM pg_tables WHERE schemaname NOT IN ('pg_catalog', 'information_schema') "
            + "AND schemaname NOT LIKE 'pg\\_%' AND tableowner <> $1 ORDER BY 1",
            owner);

    /// <summary>A database owned by a non-superuser owner, migrated by the job with an app role (key store included).</summary>
    private async Task<(OwnedDatabase Db, string Role, string KeysName)> MigratedAsync()
    {
        var db = await OwnedDatabase.CreateAsync(postgres);
        var role = OwnedDatabase.NewAppRoleName();
        await using (var owner = db.OwnerSource())
        {
            await NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, AppPassword), Ct);
        }

        return (db, role, db.Name + "_keys");
    }

    /// <summary>
    /// Asserts MO23's rights of <paramref name="role"/> on the key database: exactly CONNECT on the database, USAGE on its
    /// public schema, SELECT, INSERT, UPDATE on personal_data_key; no CREATE on public, no TEMPORARY, no DELETE or TRUNCATE.
    /// </summary>
    /// <param name="keysName">The key database.</param>
    /// <param name="role">The app role.</param>
    /// <param name="publicMayStillHaveDatabaseDefaults">
    /// True when the key database belongs to another role (MO24c): PUBLIC's default database privileges are its owner's to
    /// revoke, so only the role's own grants on the database are checked there.
    /// </param>
    private async Task AssertAppRoleRightsAsync(string keysName, string role, bool publicMayStillHaveDatabaseDefaults = false)
    {
        var keys = Superuser(keysName);
        async Task<bool> Has(string sql) => (bool)(await ScalarAsync(keys, sql, role))!;

        Assert.True(await Has("SELECT has_database_privilege($1, current_database(), 'CONNECT')"), $"{role} must have CONNECT on {keysName}.");
        Assert.True(await Has("SELECT has_schema_privilege($1, 'public', 'USAGE')"), $"{role} must have USAGE on {keysName}'s public schema.");
        Assert.False(await Has("SELECT has_schema_privilege($1, 'public', 'CREATE')"), $"{role} must not have CREATE on {keysName}'s public schema.");
        foreach (var privilege in new[] { "SELECT", "INSERT", "UPDATE" })
        {
            Assert.True(await Has($"SELECT has_table_privilege($1, 'public.{KeyTableName}', '{privilege}')"), $"{role} must have {privilege} on {KeyTableName}.");
        }

        foreach (var privilege in new[] { "DELETE", "TRUNCATE", "REFERENCES", "TRIGGER" })
        {
            Assert.False(await Has($"SELECT has_table_privilege($1, 'public.{KeyTableName}', '{privilege}')"), $"{role} must not have {privilege} on {KeyTableName} (the store never deletes).");
        }

        // The role's own grants: exactly these, nothing more.
        Assert.Equal(
            ["INSERT", "SELECT", "UPDATE"],
            await ListAsync(keys, $"SELECT a.privilege_type FROM pg_class c, aclexplode(c.relacl) a WHERE c.oid = 'public.{KeyTableName}'::regclass AND a.grantee = $1::regrole ORDER BY 1", role));
        Assert.Equal(
            ["CONNECT"],
            await ListAsync(keys, "SELECT a.privilege_type FROM pg_database d, aclexplode(d.datacl) a WHERE d.datname = current_database() AND a.grantee = $1::regrole ORDER BY 1", role));

        if (!publicMayStillHaveDatabaseDefaults)
        {
            Assert.False(await Has("SELECT has_database_privilege($1, current_database(), 'TEMPORARY')"), $"{role} must not have TEMPORARY on {keysName}.");
            Assert.False(await Has("SELECT has_database_privilege($1, current_database(), 'CREATE')"), $"{role} must not have CREATE on {keysName}.");
            Assert.Equal(
                0L,
                await ScalarAsync(
                    keys,
                    "SELECT count(*) FROM pg_database d, aclexplode(coalesce(d.datacl, acldefault('d', d.datdba))) a WHERE d.datname = current_database() AND a.grantee = 0 AND a.privilege_type IN ('CONNECT', 'TEMPORARY')"));
        }
    }

    /// <summary>The owner and access lists of the key database, its public schema and its table: a snapshot to compare.</summary>
    private async Task<string> KeyDatabaseGrantsAsync(string keysName)
    {
        var keys = Superuser(keysName);
        var database = await ScalarAsync(keys, "SELECT pg_get_userbyid(datdba) || ' ' || coalesce(datacl::text, '-') FROM pg_database WHERE datname = current_database()");
        var schema = await ScalarAsync(keys, "SELECT pg_get_userbyid(nspowner) || ' ' || coalesce(nspacl::text, '-') FROM pg_namespace WHERE nspname = 'public'");
        var table = await ScalarAsync(keys, $"SELECT pg_get_userbyid(relowner) || ' ' || coalesce(relacl::text, '-') FROM pg_class WHERE oid = to_regclass('public.{KeyTableName}')");
        return $"database: {database}; public: {schema}; table: {table}";
    }

    /// <summary>A port on the loopback interface with nothing listening.</summary>
    private static int ClosedPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    // ---- MO9-MO11: deployed environments fail at start ----------------------------------------------------------------

    [Fact]
    public async Task MO9_production_on_an_empty_database_fails_to_start_at_once_listing_what_is_missing_and_creates_nothing()
    {
        // [SCENARIO] MO9: the role is a superuser, so it could create every table and database: only the setting stops it.
        // The check runs before any hosted service starts (the probe never started, so the web server served nothing).
        // The database is reachable but not migrated: that fails at once, not after Database:StartWaitSeconds (60 here).
        var database = await postgres.CreateDatabaseAsync();
        var keysName = DatabaseOf(database) + "_keys";

        var refusal = await RefusedAsync("Production", database, Off(startWaitSeconds: 60));

        AssertRefused(refusal, EverythingMissing(keysName));
        Assert.True(refusal.Took < TimeSpan.FromSeconds(30), $"A reachable database that is not migrated fails at once; took {refusal.Took}.");
        await AssertNothingCreatedAsync(database, keysName);
    }

    [Theory]
    [InlineData("Staging")]
    [InlineData("production")]
    [InlineData("Prod-EU")]
    public async Task MO10_every_environment_but_Development_and_Testing_fails_to_start_as_MO9(string environment)
    {
        // [SCENARIO] MO10: decided by the environment name only; Staging, another casing of Production and a made-up
        // name fail too (stricter, for Villem).
        var database = await postgres.CreateDatabaseAsync();
        var keysName = DatabaseOf(database) + "_keys";

        var refusal = await RefusedAsync(environment, database, Off());

        AssertRefused(refusal, EverythingMissing(keysName));
        await AssertNothingCreatedAsync(database, keysName);
    }

    [Fact]
    public async Task MO10_an_unset_environment_is_Production_and_fails_to_start_as_MO9()
    {
        // [SCENARIO] MO10 (unset): no --environment, no ASPNETCORE_ENVIRONMENT or DOTNET_ENVIRONMENT; ASP.NET Core's
        // default is Production.
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"))
            || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT")))
        {
            Assert.Skip("The test process sets ASPNETCORE_ENVIRONMENT or DOTNET_ENVIRONMENT, so the environment is not unset.");
        }

        var database = await postgres.CreateDatabaseAsync();
        var keysName = DatabaseOf(database) + "_keys";

        var refusal = await RefusedAsync(
            null,
            database,
            Off(),
            beforeStart: app => Assert.Equal(Environments.Production, app.Environment.EnvironmentName));

        AssertRefused(refusal, EverythingMissing(keysName));
        await AssertNothingCreatedAsync(database, keysName);
    }

    /// <summary>The log categories of every event-following worker (as MO1 lists them).</summary>
    private static readonly string[] WorkerCategories =
    [
        "NewDay.Modules.Inventory.CostingService",
        "NewDay.Modules.Manufacturing.ProductionCostingService",
        "NewDay.Modules.Documents.DocumentsWorker",
        "NewDay.Modules.Documents.EmailWorkerService",
        "NewDay.Modules.Documents.Inbox.InboxHandOnService",
        "NewDay.Modules.EInvoicing.EInvoicingWorker",
        "NewDay.Modules.TaxReturns.TaxFilingService",
        "NewDay.Modules.Finance.NumberSeriesIndexService",
    ];

    [Fact]
    public async Task MO11_starting_services_concurrently_with_every_module_cannot_skip_the_check()
    {
        // [SCENARIO] MO11: with HostOptions.ServicesStartConcurrently a check in a hosted service's StartAsync would race
        // the workers; in StartingAsync it completes before any StartAsync begins. SMTP and the PDF renderer are
        // configured so the email and documents workers are registered too (as MO1).
        var database = await postgres.CreateDatabaseAsync();
        var keysName = DatabaseOf(database) + "_keys";

        var refusal = await RefusedAsync(
            "Production",
            database,
            Off(2, "--servicesStartConcurrently=true", "--Email:Smtp:Host=localhost", "--Email:From=mo11@example.com", "--Gotenberg:Url=http://localhost:9/"),
            [.. global::NewDay.Server.Distribution.Modules()],
            beforeStart: app => Assert.True(
                app.Services.GetRequiredService<IOptions<HostOptions>>().Value.ServicesStartConcurrently,
                "Test setup: the host must start its services concurrently."));

        AssertRefused(refusal, EverythingMissing(keysName));
        var workerLines = refusal.Logs.Lines.Where(l => WorkerCategories.Contains(l.Category)).Select(l => $"[{l.Level} {l.Category} {l.EventId}] {l.Message}").ToList();
        Assert.True(workerLines.Count == 0, "No worker may poll (or log anything) when the start check fails: " + string.Join(" | ", workerLines));
        await AssertNothingCreatedAsync(database, keysName);
    }

    // ---- MO12: one missing piece, exactly that item -----------------------------------------------------------------

    [Theory]
    [InlineData("identity schema dropped")]
    [InlineData("poll lease table dropped")]
    [InlineData("key table dropped")]
    [InlineData("key database dropped")]
    [InlineData("kernel schema older")]
    [InlineData("kernel schema newer")]
    [InlineData("key table owned by the app role")]
    [InlineData("app role's rights on the key table revoked")]
    [InlineData("app role's UPDATE on the key table revoked")]
    [InlineData("app role's CONNECT on the key database revoked")]
    public async Task MO12_a_migrated_database_missing_one_piece_fails_with_exactly_that_item_and_nothing_is_changed(string piece)
    {
        // [SCENARIO] MO12: the job migrated everything; then one piece is removed. A Production host as the app role
        // fails with exactly that item, and the check repairs nothing (it creates, alters or grants nothing).
        // ("kernel schema newer" and "UPDATE revoked" are edge cases of the same table: the newer-version item, and
        // "read and write" meaning all of SELECT, INSERT and UPDATE.)
        var (db, role, keysName) = await MigratedAsync();
        var ownerKeys = OnDatabase(db.OwnerConnectionString, keysName);
        var old = KernelSchema.CurrentVersion - 1;
        var newer = KernelSchema.CurrentVersion + 1;
        string item;
        Func<Task> stillMissing;
        switch (piece)
        {
            case "identity schema dropped":
                await ExecAsync(db.OwnerConnectionString, "DROP SCHEMA identity CASCADE");
                item = IdentityMissing;
                stillMissing = async () => Assert.Null(await ScalarAsync(db.OwnerConnectionString, "SELECT to_regnamespace('identity')::text"));
                break;
            case "poll lease table dropped":
                await ExecAsync(db.OwnerConnectionString, "DROP TABLE e_invoicing.poll_lease");
                item = EInvoicingMissing;
                stillMissing = async () => Assert.Null(await ScalarAsync(db.OwnerConnectionString, "SELECT to_regclass('e_invoicing.poll_lease')::text"));
                break;
            case "key table dropped":
                await ExecAsync(ownerKeys, $"DROP TABLE {KeyTableName}");
                item = KeyTableMissing;
                stillMissing = async () => Assert.Null(await KeyTableOwnerAsync(keysName));
                break;
            case "key database dropped":
                await AsSuperuserAsync("postgres", $"DROP DATABASE {keysName} WITH (FORCE)");
                item = KeyDatabaseMissing(keysName);
                stillMissing = async () => Assert.False(await DatabaseExistsAsync(keysName));
                break;
            case "kernel schema older":
                await AsSuperuserAsync(db.Name, $"SET session_replication_role = replica; UPDATE kernel_schema_version SET version = {old}");
                item = KernelOld(old);
                stillMissing = async () => Assert.Equal(old, Convert.ToInt32(await ScalarAsync(db.OwnerConnectionString, "SELECT max(version) FROM kernel_schema_version"), System.Globalization.CultureInfo.InvariantCulture));
                break;
            case "kernel schema newer":
                await AsSuperuserAsync(db.Name, $"SET session_replication_role = replica; UPDATE kernel_schema_version SET version = {newer}");
                item = KernelNewer(newer);
                stillMissing = async () => Assert.Equal(newer, Convert.ToInt32(await ScalarAsync(db.OwnerConnectionString, "SELECT max(version) FROM kernel_schema_version"), System.Globalization.CultureInfo.InvariantCulture));
                break;
            case "key table owned by the app role":
                await AsSuperuserAsync(keysName, $"ALTER TABLE {KeyTableName} OWNER TO {role}");
                item = KeyTableOwnedByServer;
                stillMissing = async () => Assert.Equal(role, await KeyTableOwnerAsync(keysName));
                break;
            case "app role's rights on the key table revoked":
                await AsSuperuserAsync(keysName, $"REVOKE ALL ON {KeyTableName} FROM {role}");
                item = KeyTableRights;
                stillMissing = async () => Assert.False((bool)(await ScalarAsync(Superuser(keysName), $"SELECT has_table_privilege($1, '{KeyTableName}', 'SELECT')", role))!);
                break;
            case "app role's UPDATE on the key table revoked":
                await AsSuperuserAsync(keysName, $"REVOKE UPDATE ON {KeyTableName} FROM {role}");
                item = KeyTableRights;
                stillMissing = async () => Assert.False((bool)(await ScalarAsync(Superuser(keysName), $"SELECT has_table_privilege($1, '{KeyTableName}', 'UPDATE')", role))!);
                break;
            case "app role's CONNECT on the key database revoked":
                await AsSuperuserAsync(keysName, $"REVOKE CONNECT ON DATABASE {keysName} FROM {role}; REVOKE CONNECT ON DATABASE {keysName} FROM PUBLIC");
                item = Connect(keysName);
                stillMissing = async () => Assert.False((bool)(await ScalarAsync(Superuser(keysName), "SELECT has_database_privilege($1, current_database(), 'CONNECT')", role))!);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(piece), piece, "Unknown piece.");
        }

        var versionBefore = await ScalarAsync(Superuser(db.Name), "SELECT max(version) FROM kernel_schema_version");

        var refusal = await RefusedAsync("Production", db.As(role, AppPassword, pooling: true), Off());

        AssertRefused(refusal, item);
        await stillMissing();
        Assert.Equal(versionBefore, await ScalarAsync(Superuser(db.Name), "SELECT max(version) FROM kernel_schema_version"));
        Assert.Empty(await TablesNotOwnedByAsync(Superuser(db.Name), db.Owner));
    }

    [Fact]
    public async Task MO12b_without_usage_on_the_identity_schema_the_start_fails_with_the_identity_item_not_a_raw_database_error()
    {
        // [SCENARIO] MO12b: a permission error while the check reads is reported as the matching item (decision 8):
        // StartAsync throws DatabaseNotMigratedException (RefusedAsync expects exactly that type), not a PostgresException.
        var (db, role, _) = await MigratedAsync();
        await AsSuperuserAsync(db.Name, $"REVOKE USAGE ON SCHEMA identity FROM {role}");

        var refusal = await RefusedAsync("Production", db.As(role, AppPassword, pooling: true), Off());

        Assert.Contains(IdentityMissing, refusal.Error.Missing);
        Assert.Contains(IdentityMissing, refusal.Error.Message, StringComparison.Ordinal);
        Assert.StartsWith(TextStart, refusal.Error.Message, StringComparison.Ordinal);
        Assert.Equal(0, refusal.Probe.Starts);
        Assert.NotNull(await ScalarAsync(db.OwnerConnectionString, "SELECT to_regclass('identity.tenants')::text"));
    }

    [Fact]
    public async Task Decision_5_EnsureMigratedAsync_lists_every_missing_item_creates_nothing_and_passes_after_the_job()
    {
        // [SCENARIO] Decision 5 / MO9 through the public check itself: on an empty database it throws listing every item
        // in the table's order and creates nothing; after the job it passes as the app role.
        var database = await postgres.CreateDatabaseAsync();
        var keysName = DatabaseOf(database) + "_keys";
        await using (var source = NpgsqlDataSource.Create(database))
        {
            var refused = await Assert.ThrowsAsync<DatabaseNotMigratedException>(
                () => NewDayDatabase.EnsureMigratedAsync(source, PostgresPersonalDataKeyStore.DefaultConnectionString(database), Ct));
            Assert.Equal(EverythingMissing(keysName), refused.Missing);
            Assert.Equal(ErrorText(EverythingMissing(keysName)), refused.Message);
        }

        await AssertNothingCreatedAsync(database, keysName);

        var (db, role, _) = await MigratedAsync();
        var app = db.As(role, AppPassword);
        await using var appSource = NpgsqlDataSource.Create(app);
        await NewDayDatabase.EnsureMigratedAsync(appSource, PostgresPersonalDataKeyStore.DefaultConnectionString(app), Ct);
    }

    // ---- MO13, MO26, MO27: unreachable and refused connections --------------------------------------------------------

    [Fact]
    public async Task MO13_an_unreachable_tenant_database_fails_the_start_within_seconds_naming_it_and_leaking_no_secret()
    {
        // [SCENARIO] MO13: nothing listens on the port. After Database:StartWaitSeconds (1) the start fails with the
        // unreachable item naming the database only; neither the message nor the logs carry the password or the
        // connection string, and the message names no user either.
        var name = "nd_unreachable_" + Guid.NewGuid().ToString("N")[..12];
        const string User = "nd_mo13_secret_user";
        const string Password = "test-only-mo13-secret-pw-7f3a";
        var connectionString = $"Host=127.0.0.1;Port={ClosedPort()};Database={name};Username={User};Password={Password};Timeout=3";

        var refusal = await RefusedAsync("Production", connectionString, Off(startWaitSeconds: 1));

        Assert.True(refusal.Took < TimeSpan.FromSeconds(20), $"An unreachable database with Database:StartWaitSeconds=1 must fail within a few seconds; took {refusal.Took}.");
        Assert.Equal(Unreachable(name), refusal.Error.Missing[0]);
        Assert.StartsWith(TextStart + Unreachable(name), refusal.Error.Message, StringComparison.Ordinal);
        Assert.Contains(RunTheMigration, refusal.Error.Message, StringComparison.Ordinal);
        Assert.Equal(0, refusal.Probe.Starts);
        foreach (var secret in new[] { Password, "Password=", connectionString, User })
        {
            Assert.DoesNotContain(secret, refusal.Error.Message, StringComparison.OrdinalIgnoreCase);
        }

        foreach (var secret in new[] { Password, connectionString })
        {
            Assert.DoesNotContain(refusal.Logs.Lines, l => l.Full.Contains(secret, StringComparison.Ordinal));
        }

        Assert.Contains(refusal.Logs.Lines, l => l.Level == LogLevel.Critical && l.Message.Contains(Unreachable(name), StringComparison.Ordinal));
    }

    [Fact]
    public async Task MO26_an_unreachable_key_database_fails_the_start_naming_the_key_database()
    {
        // [SCENARIO] MO26: the tenant database is migrated and reachable; the key store's connection points at a closed
        // port. The key database is the unreachable one, by name.
        var (db, role, _) = await MigratedAsync();
        var keysName = "nd_keys_unreachable_" + Guid.NewGuid().ToString("N")[..12];
        var keys = $"Host=127.0.0.1;Port={ClosedPort()};Database={keysName};Username={role};Password={AppPassword};Timeout=3";

        var refusal = await RefusedAsync(
            "Production",
            db.As(role, AppPassword, pooling: true),
            Off(1, $"--{NewDayHost.KeysConnectionStringKey}={keys}"));

        Assert.True(refusal.Took < TimeSpan.FromSeconds(20), $"Took {refusal.Took}.");
        AssertRefused(refusal, Unreachable(keysName));
        Assert.DoesNotContain(AppPassword, refusal.Error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(refusal.Logs.Lines, l => l.Full.Contains(AppPassword, StringComparison.Ordinal));
    }

    [Fact]
    public async Task MO27_a_wrong_password_fails_the_start_at_once_with_the_sign_in_item_without_waiting()
    {
        // [SCENARIO] MO27: a failed sign-in (28P01) is not "unreachable": it fails at once, well under the 60 s wait.
        var (db, role, _) = await MigratedAsync();
        const string Wrong = "test-only-wrong-pw-27b9";

        var refusal = await RefusedAsync("Production", db.As(role, Wrong, pooling: true), Off(startWaitSeconds: 60));

        Assert.True(refusal.Took < TimeSpan.FromSeconds(30), $"A failed sign-in must not be retried for Database:StartWaitSeconds; took {refusal.Took}.");
        Assert.Equal(SignIn(db.Name), refusal.Error.Missing[0]);
        Assert.StartsWith(TextStart + SignIn(db.Name), refusal.Error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Wrong, refusal.Error.Message, StringComparison.Ordinal);
        Assert.Null(refusal.Error.InnerException); // Decision 8: PostgreSQL's sign-in error names the user.
        Assert.DoesNotContain(refusal.Logs.Lines, l => l.Full.Contains(Wrong, StringComparison.Ordinal));
        Assert.Equal(0, refusal.Probe.Starts);
    }

    [Fact]
    public async Task A_missing_tenant_database_fails_the_start_at_once_with_its_does_not_exist_item()
    {
        // [SCENARIO] Decision 5 (3D000 is the "does not exist" item, not unreachable): the server is up, the database is
        // not; the start fails at once, well under the 60 s wait, and creates neither database.
        var name = "nd_missing_" + Guid.NewGuid().ToString("N")[..12];
        var connectionString = new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = name }.ConnectionString;

        var refusal = await RefusedAsync("Production", connectionString, Off(startWaitSeconds: 60));

        Assert.True(refusal.Took < TimeSpan.FromSeconds(30), $"A missing database must not be retried; took {refusal.Took}.");
        Assert.Equal(DatabaseMissing(name), refusal.Error.Missing[0]);
        Assert.StartsWith(TextStart + DatabaseMissing(name), refusal.Error.Message, StringComparison.Ordinal);
        Assert.Equal(0, refusal.Probe.Starts);
        Assert.False(await DatabaseExistsAsync(name));
        Assert.False(await DatabaseExistsAsync(name + "_keys"));
    }

    // ---- MO14, MO28: what starts ------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task MO14_a_host_as_the_app_role_on_a_database_the_job_migrated_starts_answers_health_and_owns_nothing(string environment)
    {
        // [SCENARIO] MO14: the deployed shape passes the check; every table in the tenant and key databases is still the
        // owner's after start, health and stop.
        var (db, role, keysName) = await MigratedAsync();

        await using (var run = await StartAsync(environment, db.As(role, AppPassword, pooling: true), Off()))
        {
            Assert.Equal(HttpStatusCode.OK, await run.HealthAsync());
            Assert.Equal(1, run.Probe.Starts);
            Assert.DoesNotContain(run.Logs.Lines, l => l.Message.Contains(TextStart, StringComparison.Ordinal));
        }

        Assert.NotEmpty(await ListAsync(Superuser(db.Name), "SELECT tablename::text FROM pg_tables WHERE schemaname = 'public'"));
        Assert.Empty(await TablesNotOwnedByAsync(Superuser(db.Name), db.Owner));
        Assert.Equal(db.Owner, await KeyTableOwnerAsync(keysName));
        Assert.Empty(await TablesNotOwnedByAsync(Superuser(keysName), db.Owner));
    }

    [Fact]
    public async Task MO28_production_without_a_database_starts_as_today()
    {
        // [SCENARIO] MO28: without ConnectionStrings:newday there is no database and no check.
        await using var run = await StartAsync("Production", null, [MigrationOff]);

        Assert.Equal(HttpStatusCode.OK, await run.HealthAsync());
        Assert.Equal(1, run.Probe.Starts);
        Assert.DoesNotContain(run.Logs.Lines, l => l.Message.Contains(TextStart, StringComparison.Ordinal));
    }

    // ---- MO15, MO16: Development and Testing ------------------------------------------------------------------------

    /// <summary>The number series index worker (Finance) and the event id of its subscriber loop's failed poll (as MO1).</summary>
    private const string NumberSeriesIndex = "NewDay.Modules.Finance.NumberSeriesIndexService";

    private const int NumberSeriesIndexPollFailed = 2623;

    private static bool NamesTheMigration(Exception? exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e.Message.Contains(RunTheMigration, StringComparison.Ordinal))
            {
                return true;
            }

            if (e is AggregateException aggregate && aggregate.InnerExceptions.Any(NamesTheMigration))
            {
                return true;
            }
        }

        return false;
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    [InlineData("testing")]
    public async Task MO15_development_and_testing_warn_once_start_and_create_nothing(string environment)
    {
        // [SCENARIO] MO15: the same check runs once, never waits, logs one Warning with the error text, and the host
        // starts; the workers retry as today (their refused poll is seen before stopping). Nothing is created.
        var database = await postgres.CreateDatabaseAsync();
        var keysName = DatabaseOf(database) + "_keys";

        await using (var run = await StartAsync(environment, database, Off(60, "--Identity:SeedDevTenant=false")))
        {
            var status = await run.HealthAsync();
            Assert.True(status is HttpStatusCode.OK or HttpStatusCode.ServiceUnavailable, $"/health must answer; got {status}.");

            var deadline = DateTimeOffset.UtcNow.AddSeconds(60);
            while (!run.Logs.Lines.Any(l => l.Category == NumberSeriesIndex && l.EventId == NumberSeriesIndexPollFailed && NamesTheMigration(l.Exception))
                && DateTimeOffset.UtcNow < deadline)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250), Ct);
            }

            Assert.True(
                run.Logs.Lines.Any(l => l.Category == NumberSeriesIndex && l.EventId == NumberSeriesIndexPollFailed && NamesTheMigration(l.Exception)),
                "The number series index worker must keep polling (and be refused) in " + environment + ".");

            var checkLines = run.Logs.Lines.Where(l => l.Message.Contains(TextStart, StringComparison.Ordinal)).ToList();
            var warning = Assert.Single(checkLines);
            Assert.Equal(LogLevel.Warning, warning.Level);
            Assert.Contains(ErrorText(EverythingMissing(keysName)), warning.Message, StringComparison.Ordinal);
            Assert.Equal(1, run.Probe.Starts);
        }

        await AssertNothingCreatedAsync(database, keysName);
    }

    /// <summary>Commits company.create through the host's own kernel (as MO2 does).</summary>
    private static async Task CommitACompanyAsync(WebApplication app)
    {
        var kernel = app.Services.GetRequiredService<IKernel>();
        var context = new CommandContext(new TenantId(Guid.NewGuid()), new CompanyId(Guid.NewGuid()), new Actor("person-1", ActorKind.Person));
        var result = await kernel.ExecuteAsync(
            context,
            CommandPlan.Of(new global::NewDay.Modules.Finance.CreateCompany(Guid.NewGuid(), context.Company.Value, "MO16 Test OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1))),
            Ct);
        Assert.True(result.Committed, "company.create must commit: " + string.Join("; ", result.Errors.Select(e => e.Code)));
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    public async Task MO16_with_migration_on_the_host_still_migrates_itself_and_logs_no_start_check(string environment)
    {
        // [SCENARIO] MO16: migration on (the default) is unchanged: the server creates the kernel schema and the identity
        // tables itself (the key store on first personal-data use, as today; not asserted here); the start check does not run.
        var database = await postgres.CreateDatabaseAsync();

        await using (var run = await StartAsync(environment, database))
        {
            await CommitACompanyAsync(run.App);
            Assert.DoesNotContain(run.Logs.Lines, l => l.Message.Contains(TextStart, StringComparison.Ordinal));
        }

        var check = Superuser(DatabaseOf(database));
        Assert.Equal(KernelSchema.CurrentVersion, Convert.ToInt32(await ScalarAsync(check, "SELECT max(version) FROM kernel_schema_version"), System.Globalization.CultureInfo.InvariantCulture));
        Assert.NotNull(await ScalarAsync(check, "SELECT to_regclass('identity.tenants')::text"));
    }

    // ---- MO17, MO18: personal data through the host -------------------------------------------------------------------

    /// <summary>The demo company of the dev tenant, created through the host's kernel with the Estonian pack.</summary>
    private static async Task GivenTheDemoCompanyAsync(WebApplication app)
    {
        var kernel = Assert.IsType<PostgresKernel>(app.Services.GetRequiredService<IKernel>());
        await ReadSurface.GivenAsync(kernel, ReadSurface.Demo, ReadSurface.CompanyPlan(ReadSurface.Demo, "MO Demo OÜ", "12345678"));
    }

    /// <summary>A natural-person customer (no registration or VAT number): its name and e-mail are sealed personal data.</summary>
    private static JsonObject NaturalPersonCustomer(Guid customer, string name) => new()
    {
        ["commandId"] = Guid.NewGuid(),
        ["customerId"] = customer,
        ["name"] = name,
        ["postingGroup"] = "DOMESTIC",
        ["vatTreatment"] = "domestic",
        ["email"] = "mari.mo17@example.com",
    };

    private static async Task<(HttpStatusCode Status, string Body)> SendAsync(WebApplication app, HttpMethod method, string path, string token, JsonObject? body = null)
    {
        using var client = app.GetTestClient();
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
        }

        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, ReadSurface.DemoId);
        using var response = await client.SendAsync(request, Ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private static async Task<string> SignInAdminAsync(WebApplication app)
    {
        using var client = app.GetTestClient();
        var request = IdentityTestHost.WebRequest(ReadSurface.AccountantScopes);
        var outcome = await OAuthFlow.AuthorizeAsync(new TestBrowser(client), request, DevTenant.Admin, consent: null);
        var code = outcome.Code ?? throw new InvalidOperationException($"The dev admin must get an authorization code; got {outcome}");
        return (await OAuthFlow.RedeemCodeAsync(client, request, code)).RequireAccessToken();
    }

    private static async Task ExpectRefusedAsync(string connectionString, string sql)
    {
        var refused = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(connectionString, sql));
        Assert.Equal("42501", refused.SqlState);
    }

    [Fact]
    public async Task MO17_sealing_personal_data_as_the_app_role_uses_the_jobs_key_store_and_the_role_owns_and_may_delete_nothing()
    {
        // [SCENARIO] MO17: Testing, the app role, migration off, a database the job migrated (key store included). A
        // natural-person customer is created over REST as the dev admin (its name and e-mail are sealed with the
        // subject's key) and read back. The key row exists; every table in both databases is still the owner's; the app
        // role may not delete keys, create tables in the key database or create temporary tables there.
        var (db, role, keysName) = await MigratedAsync();
        var customer = Guid.NewGuid();
        const string Name = "Mari Maasikas";

        await using (var run = await StartAsync("Testing", db.As(role, AppPassword, pooling: true), Off(), ReadSurface.SalesModules()))
        {
            await GivenTheDemoCompanyAsync(run.App);
            var token = await SignInAdminAsync(run.App);

            var (status, body) = await SendAsync(run.App, HttpMethod.Post, "/commands/customer.create", token, NaturalPersonCustomer(customer, Name));
            Assert.True(status == HttpStatusCode.OK, $"customer.create must execute as the app role; got {status}: {body}");
            Assert.True(JsonNode.Parse(body)?["committed"]?.GetValue<bool>() == true, "customer.create must commit: " + body);

            var (readStatus, record) = await SendAsync(run.App, HttpMethod.Get, "/records/customer/" + customer.ToString("D"), token);
            Assert.True(readStatus == HttpStatusCode.OK, $"The customer must read back; got {readStatus}: {record}");
            Assert.Equal(Name, JsonNode.Parse(record)?["values"]?["name"]?.GetValue<string>());
        }

        var ownerKeys = OnDatabase(db.OwnerConnectionString, keysName);
        Assert.True(
            (long)(await ScalarAsync(ownerKeys, $"SELECT count(*) FROM {KeyTableName} k WHERE row_to_json(k)::text LIKE $1", "%" + customer.ToString("D") + "%"))! >= 1L,
            "A personal_data_key row must exist for the customer.");
        Assert.Empty(await TablesNotOwnedByAsync(Superuser(db.Name), db.Owner));
        Assert.Empty(await TablesNotOwnedByAsync(Superuser(keysName), db.Owner));

        var appKeys = new NpgsqlConnectionStringBuilder(db.As(role, AppPassword)) { Database = keysName }.ConnectionString;
        await ExpectRefusedAsync(appKeys, $"DELETE FROM {KeyTableName}");
        await ExpectRefusedAsync(appKeys, "CREATE TABLE public.app_made (id int)");
        await ExpectRefusedAsync(appKeys, "CREATE TEMP TABLE app_temp (id int)");
    }

    [Fact]
    public async Task MO18_testing_with_the_key_database_missing_starts_with_a_warning_and_a_personal_data_command_fails_naming_the_migration()
    {
        // [SCENARIO] MO18: decision 6 lets the host start in Testing; the Warning names the key database; a command that
        // seals personal data fails naming the migration; the key database is still missing afterwards.
        var (db, role, keysName) = await MigratedAsync();
        await AsSuperuserAsync("postgres", $"DROP DATABASE {keysName} WITH (FORCE)");

        await using (var run = await StartAsync("Testing", db.As(role, AppPassword, pooling: true), Off(), ReadSurface.SalesModules()))
        {
            var warning = Assert.Single(run.Logs.Lines, l => l.Message.Contains(TextStart, StringComparison.Ordinal));
            Assert.Equal(LogLevel.Warning, warning.Level);
            Assert.Contains(ErrorText(KeyDatabaseMissing(keysName)), warning.Message, StringComparison.Ordinal);

            await GivenTheDemoCompanyAsync(run.App);
            var kernel = run.App.Services.GetRequiredService<IKernel>();
            var create = new global::NewDay.Modules.Sales.CreateCustomer(
                Guid.NewGuid(), Guid.NewGuid(), "Mari Maasikas", "DOMESTIC", Email: "mari.mo18@example.com", VatTreatment: PartyVatTreatment.Domestic);
            ExecutionResult? result = null;
            Exception? thrown = null;
            try
            {
                result = await kernel.ExecuteAsync(ReadSurface.Seed(ReadSurface.Demo), CommandPlan.Of(create), Ct);
            }
            catch (Exception e)
            {
                thrown = e;
            }

            if (thrown is not null)
            {
                Assert.True(NamesTheMigration(thrown), "The command must fail naming the migration; got " + thrown);
            }
            else
            {
                Assert.False(result!.Committed, "A command that seals personal data must not commit without the key store.");
                Assert.Contains(result.Errors, e => e.Message.Contains(RunTheMigration, StringComparison.Ordinal));
            }
        }

        Assert.False(await DatabaseExistsAsync(keysName), $"The key database {keysName} must not be created with migration off.");
    }

    // ---- MO23-MO25: the job migrates the key store -------------------------------------------------------------------

    [Fact]
    public async Task MO23_the_job_twice_creates_the_default_key_database_owned_by_the_owner_with_exactly_the_app_roles_rights()
    {
        // [SCENARIO] MO23 (default key database, run twice): {db}_keys and personal_data_key exist, owned by the owner;
        // the app role has exactly CONNECT, USAGE, and SELECT/INSERT/UPDATE; PUBLIC may not connect. The app role's
        // store then works without creating anything.
        var db = await OwnedDatabase.CreateAsync(postgres);
        var role = OwnedDatabase.NewAppRoleName();
        var keysName = db.Name + "_keys";
        await using var owner = db.OwnerSource();

        await NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, AppPassword), Ct);
        await NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, AppPassword), Ct);

        Assert.True(await DatabaseExistsAsync(keysName));
        Assert.Equal(db.Owner, await ScalarAsync(Superuser(keysName), "SELECT pg_get_userbyid(datdba)::text FROM pg_database WHERE datname = current_database()"));
        Assert.Equal(db.Owner, await KeyTableOwnerAsync(keysName));
        await AssertAppRoleRightsAsync(keysName, role);

        var appKeys = new NpgsqlConnectionStringBuilder(db.As(role, AppPassword)) { Database = keysName }.ConnectionString;
        var store = PostgresPersonalDataKeyStore.Open(appKeys, createOnFirstUse: false);
        var tenant = new TenantId(Guid.NewGuid());
        var subject = new PersonalDataSubject("customer", Guid.NewGuid());
        var key = await store.GetOrCreateAsync(tenant, subject, PersonalDataKeyKind.Master, Ct);
        Assert.NotNull(key);
        Assert.Equal(key.Material.ToArray(), (await store.FindAsync(tenant, subject, PersonalDataKeyKind.Master, Ct))!.Material.ToArray());
    }

    [Fact]
    public async Task MO23_the_job_run_concurrently_creates_one_key_store_with_the_same_rights()
    {
        // [SCENARIO] MO23 (concurrently): two jobs at once must not fail on "database already exists" or on the role row
        // (one role lock, decision 7), and end with the same store and rights.
        var db = await OwnedDatabase.CreateAsync(postgres);
        var role = OwnedDatabase.NewAppRoleName();
        var keysName = db.Name + "_keys";
        await using var owner = db.OwnerSource();

        await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, AppPassword), Ct)));

        Assert.Equal(db.Owner, await KeyTableOwnerAsync(keysName));
        await AssertAppRoleRightsAsync(keysName, role);
    }

    [Fact]
    public async Task MO23_the_overload_with_a_key_connection_string_migrates_that_database_and_creates_no_default_one()
    {
        // [SCENARIO] MO23 (another key database): the overload's key connection string names the key database; the default
        // {db}_keys is not created.
        var db = await OwnedDatabase.CreateAsync(postgres);
        var role = OwnedDatabase.NewAppRoleName();
        var otherName = "nd_keys_other_" + Guid.NewGuid().ToString("N")[..12];
        var otherKeys = OnDatabase(db.OwnerConnectionString, otherName);
        await using var owner = db.OwnerSource();

        await NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, AppPassword), otherKeys, Ct);
        await NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, AppPassword), otherKeys, Ct);

        Assert.True(await DatabaseExistsAsync(otherName));
        Assert.Equal(db.Owner, await KeyTableOwnerAsync(otherName));
        await AssertAppRoleRightsAsync(otherName, role);
        Assert.False(await DatabaseExistsAsync(db.Name + "_keys"), "The default key database must not be created when another one is named.");
    }

    /// <summary>
    /// The key store as the server made it before #666: the owner created the app role and the key database and granted
    /// the role CREATE on its public schema; the server (as the app role) created personal_data_key on first use and a
    /// key in it. Returns the key's material.
    /// </summary>
    private async Task<byte[]> GivenAnAppCreatedKeyStoreAsync(OwnedDatabase db, string role, string keysName, TenantId tenant, PersonalDataSubject subject)
    {
        await ExecAsync(db.OwnerConnectionString, $"CREATE ROLE {role} LOGIN PASSWORD '{AppPassword}'");

        await ExecAsync(db.OwnerConnectionString, $"CREATE DATABASE {keysName}");
        await ExecAsync(OnDatabase(db.OwnerConnectionString, keysName), $"GRANT CREATE ON SCHEMA public TO {role}");
        var appKeys = new NpgsqlConnectionStringBuilder(db.As(role, AppPassword)) { Database = keysName }.ConnectionString;
        var key = await PostgresPersonalDataKeyStore.Open(appKeys).GetOrCreateAsync(tenant, subject, PersonalDataKeyKind.Master, Ct);
        Assert.Equal(role, await KeyTableOwnerAsync(keysName));
        return key!.Material.ToArray();
    }

    [Fact]
    public async Task MO24_the_job_takes_over_a_key_table_the_app_role_created_and_revokes_its_extra_rights()
    {
        // [SCENARIO] MO24: an installation from before this change. The owner (not a superuser, it created the app role)
        // takes ownership of personal_data_key, revokes CREATE on public, leaves no membership in the app role behind, and
        // the stored keys survive. A Staging host as the app role then starts (MO14).
        var db = await OwnedDatabase.CreateAsync(postgres);
        var role = OwnedDatabase.NewAppRoleName();
        var keysName = db.Name + "_keys";
        var tenant = new TenantId(Guid.NewGuid());
        var subject = new PersonalDataSubject("customer", Guid.NewGuid());
        var material = await GivenAnAppCreatedKeyStoreAsync(db, role, keysName, tenant, subject);
        await using var owner = db.OwnerSource();

        await NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, AppPassword), Ct);

        Assert.Equal(db.Owner, await KeyTableOwnerAsync(keysName));
        await AssertAppRoleRightsAsync(keysName, role);
        Assert.Equal(
            0L,
            await ScalarAsync(
                Superuser("postgres"),
                "SELECT count(*) FROM pg_auth_members WHERE roleid = $1::regrole AND member = $2::regrole AND (inherit_option OR set_option)",
                role,
                db.Owner));
        var appKeys = new NpgsqlConnectionStringBuilder(db.As(role, AppPassword)) { Database = keysName }.ConnectionString;
        Assert.Equal(material, (await PostgresPersonalDataKeyStore.Open(appKeys, createOnFirstUse: false).FindAsync(tenant, subject, PersonalDataKeyKind.Master, Ct))!.Material.ToArray());

        await using var run = await StartAsync("Staging", db.As(role, AppPassword, pooling: true), Off());
        Assert.Equal(HttpStatusCode.OK, await run.HealthAsync());
    }

    [Fact]
    public async Task MO24b_the_job_stops_naming_the_key_table_and_its_owner_when_the_server_refuses_the_takeover()
    {
        // [SCENARIO] MO24b: the owner created the app role (so it can update it and is its member, PostgreSQL 16+), but
        // the owner is NOINHERIT, so even with the membership ALTER TABLE ... OWNER is refused. The job
        // stops with an error naming personal_data_key and its owner; nothing on the key database is granted or revoked.
        var db = await OwnedDatabase.CreateAsync(postgres);
        var role = OwnedDatabase.NewAppRoleName();
        var keysName = db.Name + "_keys";
        await GivenAnAppCreatedKeyStoreAsync(db, role, keysName, new TenantId(Guid.NewGuid()), new PersonalDataSubject("customer", Guid.NewGuid()));
        await AsSuperuserAsync("postgres", $"ALTER ROLE {db.Owner} NOINHERIT");
        var before = await KeyDatabaseGrantsAsync(keysName);
        await using var owner = db.OwnerSource();

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, AppPassword), Ct));

        Assert.Contains(KeyTableName, refused.Message, StringComparison.Ordinal);
        Assert.Contains(role, refused.Message, StringComparison.Ordinal);
        Assert.Equal(before, await KeyDatabaseGrantsAsync(keysName));
        Assert.Equal(role, await KeyTableOwnerAsync(keysName));
    }

    [Fact]
    public async Task MO24c_a_managed_server_key_database_owned_by_another_role_is_accepted_without_CREATEDB()
    {
        // [SCENARIO] MO24c (Azure-like): the owner has no CREATEDB; the key database exists, owned by a platform role
        // that granted the owner CREATE on its public schema and the grant option on the database. The job creates the
        // table (the owner's) and grants as MO23. PUBLIC's defaults on a database the owner does not own are the
        // platform's to revoke, so only the app role's own database grants are checked (see the report).
        var db = await OwnedDatabase.CreateAsync(postgres, createDatabases: false);
        var role = OwnedDatabase.NewAppRoleName();
        var keysName = db.Name + "_keys";
        var platform = "nd_platform_" + Guid.NewGuid().ToString("N")[..12];
        await AsSuperuserAsync("postgres", $"CREATE ROLE {platform} NOLOGIN");
        await AsSuperuserAsync("postgres", $"CREATE DATABASE {keysName} OWNER {platform}");
        await AsSuperuserAsync(keysName, $"SET ROLE {platform}; GRANT CREATE ON SCHEMA public TO {db.Owner}; GRANT ALL ON DATABASE {keysName} TO {db.Owner} WITH GRANT OPTION");
        await using var owner = db.OwnerSource();

        await NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, AppPassword), Ct);

        Assert.Equal(platform, await ScalarAsync(Superuser(keysName), "SELECT pg_get_userbyid(datdba)::text FROM pg_database WHERE datname = current_database()"));
        Assert.Equal(db.Owner, await KeyTableOwnerAsync(keysName));
        await AssertAppRoleRightsAsync(keysName, role, publicMayStillHaveDatabaseDefaults: true);
    }

    [Fact]
    public async Task MO24c_without_CREATEDB_and_without_the_key_database_the_job_fails_naming_the_database_and_CREATEDB()
    {
        // [SCENARIO] MO24c (key database missing): the owner may not create it; the error names the database and the
        // privilege, never a connection string or password.
        var db = await OwnedDatabase.CreateAsync(postgres, createDatabases: false);
        var role = OwnedDatabase.NewAppRoleName();
        var keysName = db.Name + "_keys";
        await using var owner = db.OwnerSource();

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, AppPassword), Ct));

        Assert.Contains(keysName, refused.Message, StringComparison.Ordinal);
        Assert.Contains("CREATEDB", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(OwnedDatabase.OwnerPassword, refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(AppPassword, refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Password=", refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(await DatabaseExistsAsync(keysName));
    }

    [Fact]
    public async Task MO24e_the_job_takes_over_a_key_database_the_app_role_owns_and_creates_the_table_as_the_owner()
    {
        // [SCENARIO] MO24e: the app role owns the key database (so its public schema too, as pg_database_owner) and the
        // table does not exist yet. The takeover runs before the table is created: the owner ends up owning the database
        // and the table, and the app role has exactly MO23's rights (no CREATE on public, which it held as owner).
        var db = await OwnedDatabase.CreateAsync(postgres);
        var role = OwnedDatabase.NewAppRoleName();
        var keysName = db.Name + "_keys";
        await ExecAsync(db.OwnerConnectionString, $"CREATE ROLE {role} LOGIN PASSWORD '{AppPassword}'");
        await AsSuperuserAsync("postgres", $"CREATE DATABASE {keysName} OWNER {role}");
        Assert.Null(await KeyTableOwnerAsync(keysName));
        await using var owner = db.OwnerSource();

        await NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, AppPassword), Ct);

        Assert.Equal(db.Owner, await ScalarAsync(Superuser(keysName), "SELECT pg_get_userbyid(datdba)::text FROM pg_database WHERE datname = current_database()"));
        Assert.Equal(db.Owner, await KeyTableOwnerAsync(keysName));
        await AssertAppRoleRightsAsync(keysName, role);
    }

    [Fact]
    public async Task MO24f_a_create_right_on_public_granted_by_the_platform_role_stops_the_job_naming_the_right_and_the_key_database()
    {
        // [SCENARIO] MO24f: the platform role owns the key database and granted the app role CREATE on public itself; the
        // job's REVOKE (as the owner) cannot remove another grantor's grant. The job's effective-rights check stops it
        // with an error naming the CREATE right on public and the key database; the grant is still there.
        var db = await OwnedDatabase.CreateAsync(postgres, createDatabases: false);
        var role = OwnedDatabase.NewAppRoleName();
        var keysName = db.Name + "_keys";
        var platform = "nd_platform_" + Guid.NewGuid().ToString("N")[..12];
        await ExecAsync(db.OwnerConnectionString, $"CREATE ROLE {role} LOGIN PASSWORD '{AppPassword}'");
        await AsSuperuserAsync("postgres", $"CREATE ROLE {platform} NOLOGIN");
        await AsSuperuserAsync("postgres", $"CREATE DATABASE {keysName} OWNER {platform}");
        await AsSuperuserAsync(
            keysName,
            $"SET ROLE {platform}; GRANT CREATE ON SCHEMA public TO {db.Owner}; GRANT ALL ON DATABASE {keysName} TO {db.Owner} WITH GRANT OPTION; GRANT CREATE ON SCHEMA public TO {role}");
        await using var owner = db.OwnerSource();

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, AppPassword), Ct));

        Assert.Contains("CREATE", refused.Message, StringComparison.Ordinal);
        Assert.Contains("public", refused.Message, StringComparison.Ordinal);
        Assert.Contains(keysName, refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(AppPassword, refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(OwnedDatabase.OwnerPassword, refused.Message, StringComparison.Ordinal);
        Assert.True((bool)(await ScalarAsync(Superuser(keysName), "SELECT has_schema_privilege($1, 'public', 'CREATE')", role))!, "The platform's grant is not the job's to remove.");
    }

    [Fact]
    public async Task MO24g_a_temporary_right_on_the_key_database_granted_by_the_platform_role_stops_the_job_naming_TEMPORARY_and_the_key_database()
    {
        // [SCENARIO] MO24g: as MO24f, but the platform role grants the app role TEMPORARY on the key database directly
        // (PUBLIC keeps its default TEMPORARY too). The job's REVOKE cannot remove another grantor's grant, so its
        // effective-rights check stops it with an error naming TEMPORARY and the key database; the grant stays.
        var db = await OwnedDatabase.CreateAsync(postgres, createDatabases: false);
        var role = OwnedDatabase.NewAppRoleName();
        var keysName = db.Name + "_keys";
        var platform = "nd_platform_" + Guid.NewGuid().ToString("N")[..12];
        await ExecAsync(db.OwnerConnectionString, $"CREATE ROLE {role} LOGIN PASSWORD '{AppPassword}'");
        await AsSuperuserAsync("postgres", $"CREATE ROLE {platform} NOLOGIN");
        await AsSuperuserAsync("postgres", $"CREATE DATABASE {keysName} OWNER {platform}");
        await AsSuperuserAsync(
            keysName,
            $"SET ROLE {platform}; GRANT CREATE ON SCHEMA public TO {db.Owner}; GRANT ALL ON DATABASE {keysName} TO {db.Owner} WITH GRANT OPTION; GRANT TEMPORARY ON DATABASE {keysName} TO {role}");
        await using var owner = db.OwnerSource();

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, AppPassword), Ct));

        Assert.Contains("TEMPORARY", refused.Message, StringComparison.Ordinal);
        Assert.Contains(keysName, refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(AppPassword, refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(OwnedDatabase.OwnerPassword, refused.Message, StringComparison.Ordinal);
        Assert.True((bool)(await ScalarAsync(Superuser(keysName), "SELECT has_database_privilege($1, current_database(), 'TEMPORARY')", role))!, "The platform's grant is not the job's to remove.");
    }

    [Fact]
    public async Task MO24d_a_job_without_an_app_role_grants_nothing_on_the_key_store_so_a_separately_made_app_role_cannot_start()
    {
        // [SCENARIO] MO24d: the job ran as the owner only, so no role has rights on the key store. A Staging host as a
        // role made separately with only tenant-database grants fails with exactly the connect item:
        // The revokes from PUBLIC on the key database are made with or without an app role (decision 7, "Always").
        var db = await OwnedDatabase.CreateAsync(postgres);
        var keysName = db.Name + "_keys";
        await using (var owner = db.OwnerSource())
        {
            await NewDayDatabase.MigrateAsync(owner, null, Ct);
        }

        Assert.True(await DatabaseExistsAsync(keysName), "The job without an app role still migrates the key store.");
        Assert.Equal(db.Owner, await KeyTableOwnerAsync(keysName));
        Assert.Equal(
            0L,
            await ScalarAsync(
                Superuser(keysName),
                "SELECT count(*) FROM pg_database d, aclexplode(coalesce(d.datacl, acldefault('d', d.datdba))) a WHERE d.datname = current_database() AND a.grantee = 0 AND a.privilege_type IN ('CONNECT', 'TEMPORARY')"));
        Assert.False((bool)(await ScalarAsync(Superuser(keysName), "SELECT has_schema_privilege('public', 'public', 'CREATE')"))!, "PUBLIC must not have CREATE on the key database's public schema.");
        var role = OwnedDatabase.NewAppRoleName();
        await AsSuperuserAsync("postgres", $"CREATE ROLE {role} LOGIN PASSWORD '{AppPassword}'");
        var grants = new List<string> { $"GRANT CONNECT ON DATABASE {db.Name} TO {role}" };
        foreach (var schema in await ListAsync(db.OwnerConnectionString, "SELECT nspname::text FROM pg_namespace WHERE nspname NOT IN ('pg_catalog', 'information_schema') AND nspname NOT LIKE 'pg\\_%' ORDER BY 1"))
        {
            grants.Add($"GRANT USAGE ON SCHEMA {schema} TO {role}");
            grants.Add($"GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA {schema} TO {role}");
            grants.Add($"GRANT USAGE, SELECT, UPDATE ON ALL SEQUENCES IN SCHEMA {schema} TO {role}");
        }

        await ExecAsync(db.OwnerConnectionString, string.Join("; ", grants));

        var refusal = await RefusedAsync("Staging", db.As(role, AppPassword, pooling: true), Off());

        AssertRefused(refusal, Connect(keysName));
    }

    /// <summary>Runs <c>NewDay.Server</c> with these arguments in-process (its entry point, as <c>dotnet NewDay.Server.dll</c> does).</summary>
    private static async Task RunServerAsync(params string[] args)
    {
        var entry = typeof(global::NewDay.Server.ServerApp).Assembly.EntryPoint
            ?? throw new InvalidOperationException("NewDay.Server has no entry point.");
        try
        {
            var result = await Task.Run(() => entry.Invoke(null, entry.GetParameters().Length == 0 ? null : new object?[] { args }), Ct);
            if (result is Task task)
            {
                await task;
            }
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(e.InnerException).Throw();
        }
    }

    [Fact]
    public async Task MO25_the_migrate_command_uses_its_own_key_connection_setting_and_creates_no_default_key_database()
    {
        // [SCENARIO] MO25: `NewDay.Server migrate` with Migrate:KeysConnectionString (the owner on another database):
        // that database gets the store and the grants; {db}_keys is not created.
        var db = await OwnedDatabase.CreateAsync(postgres);
        var role = OwnedDatabase.NewAppRoleName();
        var otherName = "nd_keys_cli_" + Guid.NewGuid().ToString("N")[..12];

        await RunServerAsync(
            "migrate",
            $"--ConnectionStrings:{NewDayHost.DatabaseName}={db.OwnerConnectionString}",
            $"--Database:AppRole={role}",
            $"--Secrets:db-app-password={AppPassword}",
            $"--Migrate:KeysConnectionString={OnDatabase(db.OwnerConnectionString, otherName)}");

        Assert.True(await DatabaseExistsAsync(otherName));
        Assert.Equal(db.Owner, await KeyTableOwnerAsync(otherName));
        await AssertAppRoleRightsAsync(otherName, role);
        Assert.False(await DatabaseExistsAsync(db.Name + "_keys"), "The default key database must not be created when Migrate:KeysConnectionString names another.");
    }

    [Fact]
    public async Task MO25_the_migrate_command_refuses_a_key_connection_whose_user_is_the_app_role_before_changing_anything()
    {
        // [SCENARIO] MO25 (refusal): Migrate:KeysConnectionString signed in as Database:AppRole (e.g. the server's
        // PersonalData:KeysConnectionString pasted by mistake). The job refuses before it changes anything: no kernel
        // schema, no app role, no key database.
        var db = await OwnedDatabase.CreateAsync(postgres);
        var role = OwnedDatabase.NewAppRoleName();
        var otherName = "nd_keys_cli_" + Guid.NewGuid().ToString("N")[..12];
        var asTheAppRole = new NpgsqlConnectionStringBuilder(db.OwnerConnectionString) { Database = otherName, Username = role, Password = AppPassword }.ConnectionString;

        await Assert.ThrowsAnyAsync<Exception>(() => RunServerAsync(
            "migrate",
            $"--ConnectionStrings:{NewDayHost.DatabaseName}={db.OwnerConnectionString}",
            $"--Database:AppRole={role}",
            $"--Secrets:db-app-password={AppPassword}",
            $"--Migrate:KeysConnectionString={asTheAppRole}"));

        Assert.Null(await ScalarAsync(db.OwnerConnectionString, "SELECT to_regclass('kernel_schema_version')::text"));
        Assert.Null(await ScalarAsync(db.OwnerConnectionString, "SELECT to_regnamespace('identity')::text"));
        Assert.False(await RoleExistsAsync(role), "The app role must not be created when the job refuses.");
        Assert.False(await DatabaseExistsAsync(otherName));
        Assert.False(await DatabaseExistsAsync(db.Name + "_keys"));
    }
}
