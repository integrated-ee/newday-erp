using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Server;
using Npgsql;

namespace NewDay.Host.Tests;

/// <summary>
/// #826: what <c>infra/live/release.sh</c> and the two jobs in <c>infra/live/apps.bicep</c> rely on besides the exit codes
/// that <see cref="ProjectionReleaseModesTests"/> covers: both modes work as the server's app role, which owns no table; the
/// check's last line is the one the script reads out of the job's log; that log shows neither a role nor a password; the
/// check needs no erasure log and the rebuild does; the rebuild refuses to delete what its version does not know, and warns
/// when a server still runs. The modes run in process here. Needs Docker.
/// </summary>
public sealed partial class ProjectionModesTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AppPassword = "test-only-app-pw-826a";

    private static readonly string DatabaseKey = $"ConnectionStrings:{NewDayHost.DatabaseName}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The marker line, as <c>projection_answer</c> in <c>infra/live/release.sh</c> reads it: change both together.</summary>
    [GeneratedRegex("^newday-check-new-projections run=(?<run>[a-z0-9-]+) exit=(?<exit>[0-9]+) count=(?<count>[0-9]+) names=(?<names>[a-z0-9.,-]*) end$", RegexOptions.CultureInvariant)]
    private static partial Regex Marker();

    [Fact]
    public async Task As_the_app_role_the_check_ends_with_its_answer_in_one_line_and_after_the_rebuild_there_is_nothing_left_to_build()
    {
        var (_, _, app) = await MigratedAsync();

        var before = await RunAsync(ProjectionModes.Check, (DatabaseKey, app), (ProjectionModes.RunKey, "release-20261222-1"));

        Assert.True(before.ExitCode == ProjectionModes.SomethingToBuild, before.ToString());
        var answer = before.Answer();
        Assert.Equal(("release-20261222-1", "3"), (answer.Groups["run"].Value, answer.Groups["exit"].Value));
        var names = answer.Groups["names"].Value.Split(',');
        Assert.Contains("sales.customer-number-index", names);
        Assert.Contains("sales.customer-list", names);
        Assert.Equal(names.Distinct().Order(StringComparer.Ordinal), names);
        Assert.Equal(answer.Groups["count"].Value, names.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        // On an empty database the line names everything the server keeps (about 5,000 characters in December 2026).
        Assert.True(answer.Length < 12_000, $"The marker line has {answer.Length} characters. A container log cuts a line at 16 KB, and a cut line is no answer: split it before it gets there.");

        // The rebuild starts the kernel, so it also does what the first start would.
        var rebuild = await RunAsync(ProjectionModes.Rebuild, (DatabaseKey, app));
        Assert.True(rebuild.ExitCode == 0, rebuild.ToString());

        var after = await RunAsync(ProjectionModes.Check, (DatabaseKey, app));
        Assert.True(after.ExitCode == ProjectionModes.NothingToBuild, after.ToString());
        Assert.Equal("newday-check-new-projections run=none exit=0 count=0 names= end", after.Answer().Value);
    }

    [Theory]
    [InlineData(ProjectionModes.Check)]
    [InlineData(ProjectionModes.Rebuild)]
    public async Task A_mode_that_cannot_sign_in_fails_without_showing_the_role_or_a_password(string mode)
    {
        var (db, role, _) = await MigratedAsync();
        const string wrong = "test-only-wrong-pw-826b";

        var run = await RunAsync(mode, (DatabaseKey, db.As(role, wrong)));

        Assert.True(run.ExitCode == ProjectionModes.Failed, run.ToString());
        Assert.Contains("cannot sign in", run.Errors, StringComparison.Ordinal);
        Assert.All(new[] { role, wrong, AppPassword }, secret => Assert.DoesNotContain(secret, run.Output + run.Errors, StringComparison.Ordinal));
        if (mode == ProjectionModes.Check)
        {
            Assert.Equal("newday-check-new-projections run=none exit=1 count=0 names= end", run.Answer().Value);
        }
    }

    [Theory]
    [InlineData(ProjectionModes.Check)]
    [InlineData(ProjectionModes.Rebuild)]
    public async Task A_malformed_connection_string_is_named_by_its_setting_and_never_quoted(string mode)
    {
        var run = await RunAsync(mode, (DatabaseKey, "Host=localhost;Database=x;Username=y;half-a-password=z"));

        Assert.True(run.ExitCode == ProjectionModes.Failed, run.ToString());
        Assert.Contains(DatabaseKey, run.Errors, StringComparison.Ordinal);
        Assert.DoesNotContain("half-a-password", run.Output + run.Errors, StringComparison.Ordinal);
    }

    [Fact]
    public async Task On_a_database_that_expects_its_erasure_log_the_check_answers_without_the_log_and_the_rebuild_refuses_without_it()
    {
        // The check's job mounts nothing. The rebuild starts the kernel, which finishes erasures (spec personal-data
        // decision 7), so its job mounts the server's erasure log.
        var database = await postgres.CreateDatabaseAsync();
        var directory = Directory.CreateTempSubdirectory("newday-826-erasure-log-");
        try
        {
            await CommitOnAServerAsync(database, $"--{NewDayHost.ErasureLogDirectoryKey}={directory.FullName}");
            Assert.Equal(1L, await RecordedErasureLogsAsync(database));

            var check = await RunAsync(ProjectionModes.Check, (DatabaseKey, database));
            Assert.True(check.ExitCode == ProjectionModes.NothingToBuild, check.ToString());

            var without = await RunAsync(ProjectionModes.Rebuild, (DatabaseKey, database));
            Assert.True(without.ExitCode == ProjectionModes.Failed, without.ToString());
            Assert.Contains("erasure log", without.Errors, StringComparison.Ordinal);

            var with = await RunAsync(ProjectionModes.Rebuild, (DatabaseKey, database), (NewDayHost.ErasureLogDirectoryKey, directory.FullName));
            Assert.True(with.ExitCode == 0, with.ToString());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task A_rebuild_with_an_empty_erasure_log_leaves_a_database_that_keeps_none_as_it_was()
    {
        // infra/README.md, live, "New projections" tries the job on dev, whose server keeps no erasure log, with an empty
        // share in its place. If the database recorded that log, no later start would do without it.
        var database = await postgres.CreateDatabaseAsync();
        var directory = Directory.CreateTempSubdirectory("newday-826-empty-erasure-log-");
        try
        {
            await CommitOnAServerAsync(database);

            var rebuild = await RunAsync(ProjectionModes.Rebuild, (DatabaseKey, database), (NewDayHost.ErasureLogDirectoryKey, directory.FullName));

            Assert.True(rebuild.ExitCode == 0, rebuild.ToString());
            Assert.Equal(0L, await RecordedErasureLogsAsync(database));
            Assert.Empty(directory.EnumerateFileSystemInfos());
            // The rebuild starts the kernel as the server does, so this shows that a start without the log still works.
            var without = await RunAsync(ProjectionModes.Rebuild, (DatabaseKey, database));
            Assert.True(without.ExitCode == 0, without.ToString());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task The_rebuild_refuses_to_delete_what_this_version_does_not_know_until_it_is_named()
    {
        // The database of a later version than this one, as after a rebuild started with the wrong image: it has recorded a
        // projection and a list index that these modules do not have.
        var (db, _, app) = await MigratedAsync();
        await using var owner = db.OwnerSource();
        await OwnedDatabase.ExecAsync(owner, """
            INSERT INTO sync_projection (category, built_at) VALUES ('later-version.rows', now());
            INSERT INTO list_index (name, category, version, built_at) VALUES ('later-version.list', 'later-version.rows', 1, now());
            """);
        const string recorded = "SELECT (SELECT count(*) FROM sync_projection WHERE category = 'later-version.rows') + (SELECT count(*) FROM list_index WHERE name = 'later-version.list')";
        const string built = "SELECT count(*) FROM sync_projection";

        var refused = await RunAsync(ProjectionModes.Rebuild, (DatabaseKey, app));

        Assert.True(refused.ExitCode == ProjectionModes.Failed, refused.ToString());
        Assert.Contains("RebuildProjections__Forget=later-version.list,later-version.rows", refused.Errors, StringComparison.Ordinal);
        Assert.Contains("Nothing was changed", refused.Errors, StringComparison.Ordinal);
        Assert.Equal((2L, 1L), (await OwnedDatabase.ScalarAsync(owner, recorded), await OwnedDatabase.ScalarAsync(owner, built)));

        var oneNamed = await RunAsync(ProjectionModes.Rebuild, (DatabaseKey, app), (ProjectionModes.ForgetKey, "later-version.rows"));
        Assert.True(oneNamed.ExitCode == ProjectionModes.Failed, oneNamed.ToString());
        Assert.Contains("RebuildProjections__Forget=later-version.list ", oneNamed.Errors, StringComparison.Ordinal);
        Assert.Equal((2L, 1L), (await OwnedDatabase.ScalarAsync(owner, recorded), await OwnedDatabase.ScalarAsync(owner, built)));

        var named = await RunAsync(ProjectionModes.Rebuild, (DatabaseKey, app), (ProjectionModes.ForgetKey, "later-version.list, later-version.rows"));
        Assert.True(named.ExitCode == 0, named.ToString());
        Assert.Equal(0L, await OwnedDatabase.ScalarAsync(owner, recorded));
        Assert.True(await OwnedDatabase.ScalarAsync(owner, built) is > 1L, "The rebuild must build what this version keeps.");
    }

    [Fact]
    public async Task The_rebuild_warns_when_the_servers_role_is_signed_in_elsewhere_and_goes_on()
    {
        var (_, _, app) = await MigratedAsync();
        await using var running = new NpgsqlConnection(app);
        await running.OpenAsync(Ct);

        var rebuild = await RunAsync(ProjectionModes.Rebuild, (DatabaseKey, app));

        Assert.True(rebuild.ExitCode == 0, rebuild.ToString());
        Assert.Contains("WARNING: a server seems to run", rebuild.Errors, StringComparison.Ordinal);
        Assert.Contains("(1)", rebuild.Errors, StringComparison.Ordinal);
        Assert.Contains("run rebuild-projections once more", rebuild.Errors, StringComparison.Ordinal);
        Assert.Contains("erasure log", rebuild.Errors, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_rebuild_does_not_warn_when_only_another_role_is_signed_in()
    {
        // The migration's role, or a person who looks at the database, saves nothing as a server does.
        var (db, _, app) = await MigratedAsync();
        await using var owner = db.OwnerSource();
        await using var other = await owner.OpenConnectionAsync(Ct);

        var rebuild = await RunAsync(ProjectionModes.Rebuild, (DatabaseKey, app));

        Assert.True(rebuild.ExitCode == 0, rebuild.ToString());
        Assert.Equal("", rebuild.Errors);
    }

    [Fact]
    public async Task The_check_has_written_its_whole_answer_before_it_waits_so_the_log_of_the_running_job_shows_it()
    {
        // Fails at once (no connection string); the answer, also this one, is out before the wait begins.
        using var output = new FlushedWriter();
        using var errors = new StringWriter();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var configuration = Configuration((ProjectionModes.HoldSecondsKey, "600"));

        var run = ProjectionModes.RunAsync(ProjectionModes.Check, configuration, Distribution.Modules(), output, errors, stop.Token);
        var flushed = await output.FirstFlush.WaitAsync(TimeSpan.FromMinutes(1), Ct);

        Assert.EndsWith("newday-check-new-projections run=none exit=1 count=0 names= end", flushed.TrimEnd(), StringComparison.Ordinal);
        Assert.False(run.IsCompleted, "The check must stay up for CheckNewProjections:HoldSeconds after its answer.");
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
    }

    /// <summary>Makes the demo company through a server on this database, so that the database has commits.</summary>
    private static async Task CommitOnAServerAsync(string database, params string[] settings)
    {
        var tenant = new TenantId(Guid.NewGuid());
        var company = new CompanyId(Guid.NewGuid());
        await using var app = ServerApp.Build(["--environment=Testing", $"--{DatabaseKey}={database}", "--ExchangeRates:UseFixed=true", .. settings]);
        var context = new CommandContext(tenant, company, new Actor("test-user", ActorKind.Person), Provenance: new Provenance("test"));
        var created = await app.Services.GetRequiredService<IKernel>().ExecuteAsync(context, EstonianDemoCompany.Plan(tenant, company.Value, 2026), Ct);
        Assert.True(created.Committed && created.Succeeded, "Test setup must commit; got " + KernelJson.Canonical(created.Errors));
    }

    /// <summary>How many erasure logs the database has recorded: 1 once a server with a log has committed, and every later start needs that log.</summary>
    private static async Task<long> RecordedErasureLogsAsync(string database)
    {
        await using var source = NpgsqlDataSource.Create(database);
        return Assert.IsType<long>(await OwnedDatabase.ScalarAsync(source, "SELECT count(*) FROM erasure_log_head"));
    }

    /// <summary>A database the migration job brought up to date for a new app role: the database, the role and its connection string.</summary>
    private async Task<(OwnedDatabase Database, string Role, string App)> MigratedAsync()
    {
        var db = await OwnedDatabase.CreateAsync(postgres);
        var role = OwnedDatabase.NewAppRoleName();
        await using var owner = db.OwnerSource();
        await NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, AppPassword), Ct);
        return (db, role, db.As(role, AppPassword));
    }

    private static IConfiguration Configuration(params (string Key, string Value)[] settings) =>
        new ConfigurationBuilder().AddInMemoryCollection(settings.Select(s => KeyValuePair.Create(s.Key, (string?)s.Value))).Build();

    private static async Task<ModeRun> RunAsync(string mode, params (string Key, string Value)[] settings)
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();
        var exitCode = await ProjectionModes.RunAsync(mode, Configuration(settings), Distribution.Modules(), output, errors, Ct);
        return new ModeRun(exitCode, output.ToString(), errors.ToString());
    }

    private sealed record ModeRun(int ExitCode, string Output, string Errors)
    {
        /// <summary>The last line of the output, which must be the marker.</summary>
        public Match Answer()
        {
            var last = Output.TrimEnd().Split('\n')[^1].TrimEnd('\r');
            var match = Marker().Match(last);
            Assert.True(match.Success, $"The last line must be the marker; got '{last}'.");
            return match;
        }
    }

    /// <summary>Completes <see cref="FirstFlush"/> with the text written up to the first flush.</summary>
    private sealed class FlushedWriter : StringWriter
    {
        private readonly TaskCompletionSource<string> _flushed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<string> FirstFlush => _flushed.Task;

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            _flushed.TrySetResult(ToString());
            return base.FlushAsync(cancellationToken);
        }
    }
}
