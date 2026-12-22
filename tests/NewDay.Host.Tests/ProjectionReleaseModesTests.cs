using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using NewDay.Server;
using Npgsql;

namespace NewDay.Host.Tests;

/// <summary>
/// #826: the two modes of <c>NewDay.Server</c> the release and the operator use, run as the release job runs them: the
/// published server started as a process of its own (<c>dotnet exec NewDay.Server.dll &lt;mode&gt; ...</c>) in the Staging
/// environment with nothing but the connection string, its exit code and its output read as a script reads them.
/// <list type="bullet">
/// <item><c>check-new-projections</c>: without starting the server, migrating or writing anything, says whether starting
/// this version on the database would build a projection (<see cref="PostgresKernel.PendingProjectionBuildsAsync"/> with
/// the shipped modules). Exit 0: nothing, and no name is printed. Exit 3: something; each name is printed. Any other exit
/// code: it could not tell (no connection string, a database that is not migrated, ...), and the release stops.</item>
/// <item><c>rebuild-projections</c>: <see cref="PostgresKernel.RebuildProjectionsAsync"/> with the shipped modules, for an
/// operator after the last old server has stopped; exit 0 when done.</item>
/// </list>
/// Like <c>migrate</c>, both take their settings from the environment and the command line after the mode. Each test has
/// its own databases; needs Docker.
/// </summary>
public sealed class ProjectionReleaseModesTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Check = "check-new-projections";

    private const string Rebuild = "rebuild-projections";

    /// <summary>A record projection of the sales module (ADR 0023 item 6), so of the shipped server.</summary>
    private const string CustomerNumberIndex = "sales.customer-number-index";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Database(string connectionString) => $"--ConnectionStrings:{NewDayHost.DatabaseName}={connectionString}";

    // ---- check-new-projections -----------------------------------------------------------------------------------------

    [Fact]
    public async Task Check_on_a_database_the_job_migrated_and_no_server_started_names_every_category_the_server_builds_exits_3_and_writes_nothing()
    {
        // [SCENARIO] #826: what the shipped server's first start records on a twin database is what the check names
        // beforehand, and the check leaves the database exactly as the migration job left it.
        var twin = await postgres.CreateDatabaseAsync();
        await MigrateLikeTheJobAsync(twin);
        await StartShippedServerAsync(twin);
        var serverBuilds = await ColumnAsync(twin, "SELECT category FROM sync_projection ORDER BY 1");
        Assert.Contains(CustomerNumberIndex, serverBuilds);

        var database = await postgres.CreateDatabaseAsync();
        await MigrateLikeTheJobAsync(database);
        var before = await FingerprintAsync(database);

        var run = await RunServerAsync(Check, Database(database));

        Assert.True(run.ExitCode == 3, run.Describe("exit code 3"));
        Assert.All(serverBuilds, category => Assert.True(Names(run.Output, category), run.Describe($"{category} named on the standard output")));
        Assert.Equal(before, await FingerprintAsync(database));
    }

    [Fact]
    public async Task Check_after_the_server_has_started_on_the_database_exits_0_names_nothing_and_writes_nothing()
    {
        // [SCENARIO] #826 "A release without new categories keeps running without interruption".
        var database = await postgres.CreateDatabaseAsync();
        await MigrateLikeTheJobAsync(database);
        await StartShippedServerAsync(database);
        var built = await ColumnAsync(database, "SELECT category FROM sync_projection ORDER BY 1");
        var before = await FingerprintAsync(database);

        var run = await RunServerAsync(Check, Database(database));

        Assert.True(run.ExitCode == 0, run.Describe("exit code 0"));
        Assert.All(built, category => Assert.False(Names(run.Output, category), run.Describe($"{category} not named")));
        Assert.Equal(before, await FingerprintAsync(database));
    }

    [Fact]
    public async Task Check_names_only_the_category_the_database_has_not_built_and_the_next_start_builds_it()
    {
        // [SCENARIO] #826: the database of a version without the customer number index (its bookkeeping row removed, as a
        // database from before #248 lacks it). The check names that category and no other, writes nothing, and agrees with
        // the start: once the server has started on it, the check exits 0.
        var database = await postgres.CreateDatabaseAsync();
        await MigrateLikeTheJobAsync(database);
        await StartShippedServerAsync(database);
        var built = await ColumnAsync(database, "SELECT category FROM sync_projection ORDER BY 1");
        Assert.Contains(CustomerNumberIndex, built);
        await ExecuteAsync(database, "DELETE FROM sync_projection WHERE category = $1", CustomerNumberIndex);
        var before = await FingerprintAsync(database);

        var run = await RunServerAsync(Check, Database(database));

        Assert.True(run.ExitCode == 3, run.Describe("exit code 3"));
        Assert.True(Names(run.Output, CustomerNumberIndex), run.Describe($"{CustomerNumberIndex} named"));
        Assert.All(built.Where(c => c != CustomerNumberIndex), category => Assert.False(Names(run.Output, category), run.Describe($"{category} not named")));
        Assert.Equal(before, await FingerprintAsync(database));

        await StartShippedServerAsync(database);
        Assert.Equal([CustomerNumberIndex], await ColumnAsync(database, "SELECT category FROM sync_projection WHERE category = $1", CustomerNumberIndex));
        var again = await RunServerAsync(Check, Database(database));
        Assert.True(again.ExitCode == 0, again.Describe("exit code 0 once the server has built it"));
    }

    [Fact]
    public async Task Check_on_a_database_that_is_not_migrated_cannot_tell_says_so_and_creates_nothing()
    {
        // [SCENARIO] #826: neither 0 nor 3 (the release must not go on either way); the output says the database needs
        // the migration, and the check migrated nothing and created no key database.
        var database = await postgres.CreateDatabaseAsync();
        var before = await FingerprintAsync(database);

        var run = await RunServerAsync(Check, Database(database));

        Assert.True(run.ExitCode is not 0 and not 3, run.Describe("an exit code other than 0 and 3"));
        Assert.True((run.Output + run.Errors).Contains("migrat", StringComparison.OrdinalIgnoreCase), run.Describe("output that says the database needs the migration"));
        Assert.Equal(before, await FingerprintAsync(database));
    }

    [Fact]
    public async Task Check_without_a_connection_string_cannot_tell_and_names_the_setting()
    {
        var run = await RunServerAsync(Check);

        Assert.True(run.ExitCode is not 0 and not 3, run.Describe("an exit code other than 0 and 3"));
        Assert.Contains($"ConnectionStrings:{NewDayHost.DatabaseName}", run.Output + run.Errors, StringComparison.Ordinal);
    }

    // ---- rebuild-projections -------------------------------------------------------------------------------------------

    [Fact]
    public async Task Rebuild_after_the_last_old_server_stopped_puts_back_a_row_the_old_server_left_out_and_a_second_run_changes_nothing()
    {
        // [SCENARIO] #826: the shipped server wrote a company and a customer; one row of a synchronous projection is
        // missing, as when an old server committed after the new one built the category (OldServerGapTests). With every
        // server stopped, the operator runs the rebuild: the row is back and the stored rows equal a replay. Run again,
        // it changes nothing.
        var database = await postgres.CreateDatabaseAsync();
        await MigrateLikeTheJobAsync(database);
        var tenant = new TenantId(Guid.NewGuid());
        var company = new CompanyId(Guid.NewGuid());
        var person = new CommandContext(tenant, company, new Actor("test-user", ActorKind.Person), Provenance: new Provenance("test"));
        (string Category, string Key) removed;
        await using (var app = ShippedServer(database))
        {
            var kernel = KernelOf(app);
            await GivenAsync(kernel, person, EstonianDemoCompany.Plan(tenant, company.Value, 2026));
            await GivenAsync(kernel, person, CommandPlan.Of(new CreateCustomer(
                Guid.NewGuid(), Guid.NewGuid(), "Window OÜ", EstonianPostingGroups.Domestic, 14, "10000001", VatTreatment: PartyVatTreatment.Domestic)));
            var rows = await RowsAsync(database, "SELECT s.category, s.key FROM stream s JOIN sync_projection p ON p.category = s.category ORDER BY 1, 2 LIMIT 1");
            Assert.True(rows.Count == 1, "The setup must give a synchronous projection row.");
            removed = rows[0];
            await ExecuteAsync(database, "DELETE FROM stream WHERE category = $1 AND key = $2", removed.Category, removed.Key);
            Assert.NotEqual(Streams(await kernel.ReplayAsync(Ct)), Streams(await kernel.StreamsAsync(Ct)));
        }

        var first = await RunServerAsync(Rebuild, Database(database));

        Assert.True(first.ExitCode == 0, first.Describe("exit code 0"));
        Assert.Single(await RowsAsync(database, "SELECT category, key FROM stream WHERE category = $1 AND key = $2", removed.Category, removed.Key));
        string rebuilt;
        await using (var app = ShippedServer(database))
        {
            var kernel = KernelOf(app);
            rebuilt = Streams(await kernel.StreamsAsync(Ct));
            Assert.Equal(Streams(await kernel.ReplayAsync(Ct)), rebuilt);
        }

        var second = await RunServerAsync(Rebuild, Database(database));

        Assert.True(second.ExitCode == 0, second.Describe("exit code 0"));
        await using (var app = ShippedServer(database))
        {
            Assert.Equal(rebuilt, Streams(await KernelOf(app).StreamsAsync(Ct)));
        }
    }

    [Fact]
    public async Task Rebuild_without_a_connection_string_fails_and_names_the_setting()
    {
        var run = await RunServerAsync(Rebuild);

        Assert.True(run.ExitCode != 0, run.Describe("a non-zero exit code"));
        Assert.Contains($"ConnectionStrings:{NewDayHost.DatabaseName}", run.Output + run.Errors, StringComparison.Ordinal);
    }

    // ---- the server as a process ---------------------------------------------------------------------------------------

    /// <summary>What a run of <c>NewDay.Server</c> gave: its exit code, standard output and standard error.</summary>
    private sealed record ServerRun(string Arguments, int ExitCode, string Output, string Errors)
    {
        public string Describe(string expected) =>
            $"NewDay.Server {Arguments}: expected {expected}; exit code {ExitCode}.\n--- stdout\n{Tail(Output)}\n--- stderr\n{Tail(Errors)}";

        private static string Tail(string text) => text.Length <= 4000 ? text : "..." + text[^4000..];
    }

    /// <summary>
    /// Runs the published server in a process of its own, as the release job runs the image: <c>dotnet exec
    /// NewDay.Server.dll</c> with these arguments, environment Staging, no connection string from the environment. Fails
    /// the test when it has not exited after two minutes (it would be serving: the mode is missing).
    /// </summary>
    private static async Task<ServerRun> RunServerAsync(params string[] args)
    {
        var server = typeof(ServerApp).Assembly.Location;
        var start = new ProcessStartInfo(DotnetHost())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(server)!,
        };
        start.ArgumentList.Add("exec");
        start.ArgumentList.Add(server);
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        foreach (var name in new[] { "DOTNET_ENVIRONMENT", "ConnectionStrings__newday", "ConnectionStrings:newday" })
        {
            start.Environment.Remove(name);
        }

        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Staging";
        var shown = string.Join(' ', args.Select(a => a.StartsWith("--ConnectionStrings", StringComparison.Ordinal) ? "--ConnectionStrings:newday=..." : a));
        using var process = Process.Start(start) ?? throw new InvalidOperationException("dotnet did not start.");
        var output = process.StandardOutput.ReadToEndAsync(Ct);
        var errors = process.StandardError.ReadToEndAsync(Ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!Ct.IsCancellationRequested)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(Ct);
            Assert.Fail(new ServerRun(shown, -1, await output, await errors).Describe("an exit within two minutes (did it start the server instead of the mode?)"));
        }

        return new ServerRun(shown, process.ExitCode, await output, await errors);
    }

    /// <summary>The dotnet host of the runtime this test runs on (<c>DOTNET_HOST_PATH</c> when set).</summary>
    private static string DotnetHost()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host && File.Exists(host))
        {
            return host;
        }

        // The runtime directory is {dotnet root}/shared/Microsoft.NETCore.App/{version}/.
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "..", "..", ".."));
        var dotnet = Path.Combine(root, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        return File.Exists(dotnet) ? dotnet : "dotnet";
    }

    /// <summary>
    /// True when <paramref name="name"/> stands in <paramref name="text"/> as a name of its own: not inside a longer name
    /// (letters, digits, <c>-</c>, <c>_</c> and inner dots), so a full stop after it is allowed.
    /// </summary>
    private static bool Names(string text, string name)
    {
        for (var at = text.IndexOf(name, StringComparison.Ordinal); at >= 0; at = text.IndexOf(name, at + 1, StringComparison.Ordinal))
        {
            var end = at + name.Length;
            var joinedBefore = at > 0 && (char.IsAsciiLetterOrDigit(text[at - 1]) || text[at - 1] is '-' or '_' or '.');
            var joinedAfter = end < text.Length
                && (char.IsAsciiLetterOrDigit(text[end]) || text[end] is '-' or '_' || (text[end] == '.' && end + 1 < text.Length && char.IsAsciiLetterOrDigit(text[end + 1])));
            if (!joinedBefore && !joinedAfter)
            {
                return true;
            }
        }

        return false;
    }

    // ---- the shipped server, in process --------------------------------------------------------------------------------

    /// <summary>The shipped server on the database, built as in a deployment's Testing environment and not started (no worker writes).</summary>
    private static WebApplication ShippedServer(string connectionString) => ServerApp.Build(
        ["--environment=Testing", $"--ConnectionStrings:{NewDayHost.DatabaseName}={connectionString}", "--ExchangeRates:UseFixed=true"]);

    private static PostgresKernel KernelOf(WebApplication app) => Assert.IsType<PostgresKernel>(app.Services.GetRequiredService<IKernel>());

    /// <summary>The shipped server's kernel starts on the database (its first use: the start check and the first-use build) and stops.</summary>
    private static async Task StartShippedServerAsync(string connectionString)
    {
        await using var app = ShippedServer(connectionString);
        _ = await KernelOf(app).LoadAsync(StreamId.For("release-check", "first-use"), Ct);
    }

    /// <summary>What the release's migration job does before the server: <c>NewDayDatabase.MigrateAsync</c> as the owner.</summary>
    private static async Task MigrateLikeTheJobAsync(string connectionString)
    {
        await using var owner = NpgsqlDataSource.Create(connectionString);
        await NewDayDatabase.MigrateAsync(owner, null, Ct);
    }

    private static async Task GivenAsync(PostgresKernel kernel, CommandContext context, CommandPlan plan)
    {
        var result = await kernel.ExecuteAsync(context, plan, Ct);
        Assert.True(result.Committed && result.Succeeded, "Test setup must commit; got " + KernelJson.Canonical(result.Errors));
    }

    private static string Streams(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) => KernelJson.Canonical(streams
        .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
        .Select(s => new { Stream = s.Key.ToString(), s.Value.Version, s.Value.State })
        .ToArray());

    // ---- SQL -----------------------------------------------------------------------------------------------------------

    private static NpgsqlCommand Command(string sql, NpgsqlConnection connection, object[] values)
    {
        var command = new NpgsqlCommand(sql, connection);
        foreach (var value in values)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = value });
        }

        return command;
    }

    private static async Task ExecuteAsync(string connectionString, string sql, params object[] values)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = Command(sql, connection, values);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<List<string>> ColumnAsync(string connectionString, string sql, params object[] values) =>
        [.. (await RowsAsync(connectionString, sql, values)).Select(r => r.First)];

    private static async Task<List<(string First, string Second)>> RowsAsync(string connectionString, string sql, params object[] values)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = Command(sql, connection, values);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<(string, string)>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add((reader.GetString(0), reader.FieldCount > 1 ? reader.GetString(1) : ""));
        }

        return rows;
    }

    /// <summary>
    /// Everything the database holds: each table of every schema with its rows (count and an MD5 of the rows as text, in
    /// text order), each sequence's position, and the databases whose names start with this one's (its key database).
    /// Equal before and after means nothing was written, migrated or created.
    /// </summary>
    private static async Task<string> FingerprintAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        var lines = new List<string>();
        foreach (var (schema, table) in await RowsAsync(connectionString, "SELECT table_schema, table_name FROM information_schema.tables WHERE table_type = 'BASE TABLE' AND table_schema NOT IN ('pg_catalog', 'information_schema') ORDER BY 1, 2"))
        {
            await using var rows = new NpgsqlCommand($"SELECT count(*)::text || ' ' || coalesce(md5(string_agg(t::text, E'\\n' ORDER BY t::text)), '') FROM \"{schema}\".\"{table}\" t", connection);
            lines.Add($"table {schema}.{table}: {await rows.ExecuteScalarAsync(Ct)}");
        }

        foreach (var (schema, sequence) in await RowsAsync(connectionString, "SELECT sequence_schema, sequence_name FROM information_schema.sequences ORDER BY 1, 2"))
        {
            await using var position = new NpgsqlCommand($"SELECT last_value::text || ' ' || is_called::text FROM \"{schema}\".\"{sequence}\"", connection);
            lines.Add($"sequence {schema}.{sequence}: {await position.ExecuteScalarAsync(Ct)}");
        }

        await using var databases = new NpgsqlCommand("SELECT string_agg(datname, ' ' ORDER BY datname) FROM pg_database WHERE starts_with(datname, $1)", connection)
        {
            Parameters = { new NpgsqlParameter { Value = connection.Database } },
        };
        lines.Add($"databases: {await databases.ExecuteScalarAsync(Ct)}");
        return string.Join("\n", lines);
    }
}
