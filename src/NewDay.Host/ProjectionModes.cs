using System.Globalization;
using Microsoft.Extensions.Configuration;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using Npgsql;

namespace NewDay.Host;

/// <summary>
/// Two modes of the server's executable about the projections and list indexes the kernel keeps in its commits (#826, ADR
/// 0022 "Rolling deploys", ADR 0023 item 7, ADR 0015 item 4). Like <c>migrate</c>, a mode runs instead of the server: no
/// web host, no worker, no token service certificates.
/// <list type="bullet">
/// <item><see cref="Check"/>: what a release asks the new version before it starts it: would its first start build a
/// projection or a list index on this database? Then a server of the version before must stop first, because what it
/// commits after the build is missing from the new rows. It only reads.</item>
/// <item><see cref="Rebuild"/>: what an operator runs by hand to repair such rows, once the last old server has
/// stopped.</item>
/// </list>
/// Both sign in as the server's own role (<c>ConnectionStrings:newday</c>) and never migrate.
/// </summary>
public static class ProjectionModes
{
    /// <summary>
    /// <c>check-new-projections</c>. Exit code <see cref="NothingToBuild"/>, <see cref="SomethingToBuild"/> or, when it
    /// could not tell, <see cref="Failed"/>.
    /// </summary>
    public const string Check = "check-new-projections";

    /// <summary>
    /// <c>rebuild-projections</c>. Exit code 0 when every row is rebuilt, otherwise <see cref="Failed"/>. It refuses to
    /// delete what this version does not know (<see cref="ForgetKey"/>), so an image older than the version that runs does
    /// no harm, and it warns when a server still runs.
    /// </summary>
    public const string Rebuild = "rebuild-projections";

    /// <summary><see cref="Check"/>: starting this version builds nothing; the old server may keep running beside it.</summary>
    public const int NothingToBuild = 0;

    /// <summary><see cref="Check"/>: starting this version builds the named projections; the old server must stop first.</summary>
    public const int SomethingToBuild = 3;

    /// <summary>The mode failed. For <see cref="Check"/>: it cannot tell, which is never "nothing to build".</summary>
    public const int Failed = 1;

    /// <summary>
    /// Configuration key of a text <see cref="Check"/> repeats in its marker line, so that a release can tell the answer it
    /// asked for from an earlier one. Default <c>none</c>.
    /// </summary>
    public const string RunKey = "CheckNewProjections:Run";

    /// <summary>
    /// Configuration key of how many seconds <see cref="Check"/> stays alive after its answer (default 0). For a platform
    /// that shows a job's log only while the job runs (infra/README.md, live, "New projections").
    /// </summary>
    public const string HoldSecondsKey = "CheckNewProjections:HoldSeconds";

    /// <summary>
    /// Configuration key of the projection categories and list indexes, separated by commas, that <see cref="Rebuild"/> may
    /// delete although the database keeps them and this version does not know them. Default none. For the first run of a
    /// version that no longer has them, before its server has started; named one by one, so a setting that is left behind
    /// allows nothing else later.
    /// </summary>
    public const string ForgetKey = "RebuildProjections:Forget";

    /// <summary>Runs one mode and returns the process's exit code.</summary>
    /// <param name="mode"><see cref="Check"/> or <see cref="Rebuild"/>.</param>
    /// <param name="configuration">The settings: <c>ConnectionStrings:newday</c> and those of the server they name.</param>
    /// <param name="modules">The modules this version of the server ships, in hook order.</param>
    /// <param name="output">Where the answer goes.</param>
    /// <param name="errors">Where a failure goes; never with a password or a connection string.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="mode"/> is neither mode.</exception>
    public static Task<int> RunAsync(
        string mode, IConfiguration configuration, IEnumerable<IModule> modules, TextWriter output, TextWriter errors, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(errors);
        return mode switch
        {
            Check => CheckAsync(configuration, modules, output, errors, cancellationToken),
            Rebuild => RebuildAsync(configuration, modules, output, errors, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, $"Neither {Check} nor {Rebuild}."),
        };
    }

    /// <summary>
    /// Answers, then prints the marker line: the last line, in one piece, so a log that shows it to its closing
    /// <c>end</c> shows the whole answer, and one that does not shows none.
    /// </summary>
    private static async Task<int> CheckAsync(
        IConfiguration configuration, IEnumerable<IModule> modules, TextWriter output, TextWriter errors, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> names = [];
        int exitCode;
        var hold = TimeSpan.Zero;
        try
        {
            hold = TimeSpan.FromSeconds(Math.Max(0, configuration.GetValue(HoldSecondsKey, 0)));
            names = await WithKernelAsync(
                Check, configuration, modules, output, (_, kernel) => kernel.PendingProjectionBuildsAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
            exitCode = names.Count == 0 ? NothingToBuild : SomethingToBuild;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            exitCode = Failed;
            await errors.WriteLineAsync($"{Check} cannot tell: {Reason(e)}").ConfigureAwait(false);
        }

        if (exitCode == NothingToBuild)
        {
            await output.WriteLineAsync("Starting this version on the database builds nothing new.").ConfigureAwait(false);
        }
        else if (exitCode == SomethingToBuild)
        {
            await output.WriteLineAsync("Starting this version on the database builds, so the old server must stop first:").ConfigureAwait(false);
            foreach (var name in names)
            {
                await output.WriteLineAsync("  " + name).ConfigureAwait(false);
            }
        }

        var run = configuration[RunKey] is { Length: > 0 } text ? text : "none";
        await output.WriteLineAsync(string.Create(
            CultureInfo.InvariantCulture, $"newday-{Check} run={run} exit={exitCode} count={names.Count} names={string.Join(',', names)} end")).ConfigureAwait(false);
        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        await Task.Delay(hold, cancellationToken).ConfigureAwait(false);
        return exitCode;
    }

    /// <summary>Starts the kernel (its first use builds what is new) and rebuilds every row in one transaction.</summary>
    private static async Task<int> RebuildAsync(
        IConfiguration configuration, IEnumerable<IModule> modules, TextWriter output, TextWriter errors, CancellationToken cancellationToken)
    {
        try
        {
            var rows = await WithKernelAsync(
                Rebuild,
                configuration,
                modules,
                output,
                async (database, kernel) =>
                {
                    await WarnOfOtherSessionsAsync(database, errors, cancellationToken).ConfigureAwait(false);
                    return await kernel.RebuildProjectionsAsync(cancellationToken).ConfigureAwait(false);
                },
                cancellationToken).ConfigureAwait(false);
            await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Rebuilt every projection and list index: {rows} rows.")).ConfigureAwait(false);
            return 0;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            await errors.WriteLineAsync($"{Rebuild} failed: {Reason(e)}").ConfigureAwait(false);
            return Failed;
        }
    }

    /// <summary>
    /// Warns when somebody else is signed in as the server's role: a server still runs, and the rebuild is made for a
    /// database without one. Not a refusal: a session that a stopped server left behind counts too until PostgreSQL ends it.
    /// </summary>
    private static async Task WarnOfOtherSessionsAsync(NpgsqlDataSource database, TextWriter errors, CancellationToken cancellationToken)
    {
        // This run's own sessions have the run's name (WithKernelAsync).
        var command = database.CreateCommand(
            """
            SELECT count(*) FROM pg_stat_activity
            WHERE datname = current_database() AND usename = current_user AND backend_type = 'client backend'
              AND application_name IS DISTINCT FROM current_setting('application_name')
            """);
        await using (command.ConfigureAwait(false))
        {
            if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is long others and > 0)
            {
                await errors.WriteLineAsync(string.Create(
                    CultureInfo.InvariantCulture,
                    $"""
                    WARNING: a server seems to run: other sessions of its role are connected to this database ({others}). The rebuild goes on.
                      - What an older version saves after it is missing from the rebuilt rows again. Then stop that server and run {Rebuild} once more.
                      - A running server and this run may both write the erasure log, which expects one writer. A log that no longer fits its database stops every start.
                      - Every request of the server waits until the rebuild is done.
                    """)).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Runs <paramref name="use"/> on a kernel like the server's (its modules, key store, erasure log and record sink) and
    /// its database, once that is reachable, and closes every connection before it returns.
    /// </summary>
    private static async Task<T> WithKernelAsync<T>(
        string mode, IConfiguration configuration, IEnumerable<IModule> modules, TextWriter output, Func<NpgsqlDataSource, PostgresKernel, Task<T>> use, CancellationToken cancellationToken)
    {
        if (configuration.GetConnectionString(NewDayHost.DatabaseName) is not { Length: > 0 } connectionString)
        {
            throw new InvalidOperationException($"{mode} needs ConnectionStrings:{NewDayHost.DatabaseName} (the role the server runs as).");
        }

        EnsureReadable(connectionString, $"ConnectionStrings:{NewDayHost.DatabaseName}");
        var keys = NewDayHost.KeysConnectionString(configuration, connectionString);
        EnsureReadable(keys, NewDayHost.KeysConnectionStringKey);

        // The demo source kind is no projection, so it does not matter here whether this server would take demo data.
        var catalog = ModuleCatalog.Build(NewDayHost.InstalledModules(modules, withDatabase: true, demoData: false));
        await using var database = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(connectionString) { ApplicationName = $"newday-{mode}-{Guid.NewGuid():N}"[..40] });
        await NewDayDatabase.WaitUntilReachableAsync(database, output, cancellationToken).ConfigureAwait(false);
        await using var kernel = new PostgresKernel(database, catalog, new PostgresKernelOptions
        {
            // The migration job's work, whatever the server's own setting is.
            MigrateOnFirstUse = false,
            PersonalDataKeys = PostgresPersonalDataKeyStore.Open(keys, createOnFirstUse: false),
            // A start finishes erasures: it needs the server's erasure log and the identity tables' projection.
            ErasureLog = NewDayHost.ErasureLog(configuration),
            RecordSinks = [new IdentityRecordProjection()],
            // By hand, an image of the wrong version is easily started.
            ForgettableProjections = (configuration[ForgetKey] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        });
        return await use(database, kernel).ConfigureAwait(false);
    }

    /// <summary>Refuses a malformed connection string by the setting's name: the parser's own error may quote a piece of it.</summary>
    private static void EnsureReadable(string connectionString, string setting)
    {
        try
        {
            _ = new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (ArgumentException)
        {
            throw new InvalidOperationException($"{setting} is not a connection string.");
        }
    }

    /// <summary>
    /// Why a mode failed, for a log others may read: PostgreSQL's sign-in errors name the role, so they are not repeated
    /// (docs/specs/migration-off.md decision 8).
    /// </summary>
    private static string Reason(Exception e) => e switch
    {
        PostgresException p when p.SqlState.StartsWith("28", StringComparison.Ordinal) => $"the server's role cannot sign in to the database (SQLSTATE {p.SqlState}).",
        PostgresException p => $"{p.MessageText} (SQLSTATE {p.SqlState}).",
        UnknownProjectionsException { Names: var names } =>
            $"the database keeps projections or list indexes that this version does not know, and the rebuild would delete them: {string.Join(", ", names)}. Nothing was changed. "
            + "Run it with the image of the version that runs. Only if this version is the newer one and no longer has them, name them in "
            + $"{ForgetKey.Replace(":", "__", StringComparison.Ordinal)}={string.Join(',', names)} and run it again.",
        InvalidOperationException or NpgsqlException or PersonalDataErasureLogException => e.Message,
        _ => e.ToString(),
    };
}
