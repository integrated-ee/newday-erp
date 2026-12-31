using NewDay.Kernel;
using NewDay.Server;
using Npgsql;
using static NewDay.Host.Tests.AdditionalModules.AdditionalModulesKit;

namespace NewDay.Host.Tests.AdditionalModules;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, amendment of 22 Dec 2026, decision 36: "<c>RunAsync</c> is everything the server's
/// program does". ES104 and ES105 for <c>migrate</c>, and the two projection modes with a hoster's module. Needs Docker.
/// </summary>
[Collection(ExitCodeCollection)]
public sealed class AdditionalModulesMigrateTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AppPassword = "test-only-app-pw-84c5";

    /// <summary>A migration is done in seconds; a program that started the server instead never ends.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(3);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Database(string connectionString) => $"--ConnectionStrings:{NewDayHost.DatabaseName}={connectionString}";

    // ---- migrate ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ES104_migrate_does_not_ask_an_additional_module_for_its_services_and_starts_no_server()
    {
        // [SCENARIO] ES104: no Toy:Key. That the server itself does not start without it is in AdditionalModulesBuildTests.
        var toy = new ToyChannelModule();
        var db = await OwnedDatabase.CreateAsync(postgres);
        var role = OwnedDatabase.NewAppRoleName();

        await RunAsync([toy], "migrate", Database(db.OwnerConnectionString), $"--Database:AppRole={role}", $"--Secrets:db-app-password={AppPassword}");

        Assert.Equal(0, toy.ServiceCalls);
        await AssertMigratedAsTodayAsync(db, role);
    }

    [Fact]
    public async Task ES105_migrate_without_additional_modules_makes_the_same_database_as_today()
    {
        // [SCENARIO] ES105, all settings right.
        var db = await OwnedDatabase.CreateAsync(postgres);
        var role = OwnedDatabase.NewAppRoleName();

        await RunAsync(null, "migrate", Database(db.OwnerConnectionString), $"--Database:AppRole={role}", $"--Secrets:db-app-password={AppPassword}");

        await AssertMigratedAsTodayAsync(db, role);
        await OwnedDatabase.ConnectAsync(db.As(role, AppPassword));
    }

    // ---- check-new-projections, rebuild-projections ------------------------------------------------------------------------

    [Fact]
    public async Task The_projection_modes_know_the_additional_modules()
    {
        // [SCENARIO] Decision 36. Otherwise a release would ask about the shipped modules only, and the rebuild would refuse a
        // database that a hoster's server had used, or leave the module's projections out.
        var database = await postgres.CreateDatabaseAsync();
        await RunAsync(null, "migrate", Database(database));
        Assert.Equal(0, await ExitCodeAsync(null, ProjectionModes.Rebuild, database));
        Assert.Equal(ProjectionModes.NothingToBuild, await ExitCodeAsync(null, ProjectionModes.Check, database));
        Assert.False(await RecordedAsync(database));

        // Only the module's own projection is missing now.
        Assert.Equal(ProjectionModes.SomethingToBuild, await ExitCodeAsync([new ToyNotesModule()], ProjectionModes.Check, database));
        Assert.False(await RecordedAsync(database));

        Assert.Equal(0, await ExitCodeAsync([new ToyNotesModule()], ProjectionModes.Rebuild, database));
        Assert.True(await RecordedAsync(database), $"The rebuild must build {ToyNotesModule.CountCategory}.");
        Assert.Equal(ProjectionModes.NothingToBuild, await ExitCodeAsync([new ToyNotesModule()], ProjectionModes.Check, database));
    }

    private static async Task<bool> RecordedAsync(string database)
    {
        await using var source = NpgsqlDataSource.Create(database);
        return await OwnedDatabase.ScalarAsync(source, "SELECT count(*) FROM sync_projection WHERE category = $1", ToyNotesModule.CountCategory) is 1L;
    }

    private static Task<int> ExitCodeAsync(IReadOnlyList<IModule>? additional, string mode, string database) =>
        AdditionalModulesKit.ExitCodeAsync(additional, mode, Database(database));

    // ---- What a migration leaves -------------------------------------------------------------------------------------------

    private static Task RunAsync(IReadOnlyList<IModule>? additional, params string[] args) => ServerApp.RunAsync(args, additional).WaitAsync(Limit, Ct);

    /// <summary>Compares the database and its key database with ones the job's own step made, which is what <c>migrate</c> does today.</summary>
    private async Task AssertMigratedAsTodayAsync(OwnedDatabase db, string role)
    {
        var twin = await OwnedDatabase.CreateAsync(postgres);
        var twinRole = OwnedDatabase.NewAppRoleName();
        await using (var owner = twin.OwnerSource())
        {
            await NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(twinRole, AppPassword), Ct);
        }

        foreach (var suffix in new[] { "", "_keys" })
        {
            var expected = await FingerprintAsync(twin, suffix, twinRole);
            Assert.Contains(expected, line => line.Contains("app=", StringComparison.Ordinal)); // the role's rights are in it
            Assert.Equal(expected, await FingerprintAsync(db, suffix, role));
        }

        // The comparison says something about each kind only when there is one.
        var main = await FingerprintAsync(twin, "", twinRole);
        Assert.All(new[] { "relation ", "constraint ", "index ", "trigger " }, kind => Assert.Contains(main, line => line.StartsWith(kind, StringComparison.Ordinal)));

        // A server builds its projections and seeds its people when it starts; a migration does neither.
        await using var source = db.OwnerSource();
        Assert.Equal(0L, await OwnedDatabase.ScalarAsync(source, "SELECT count(*) FROM sync_projection"));
    }

    /// <summary>Every table, view, index and sequence with its columns and rights, and every constraint, index and trigger as PostgreSQL defines it; the two roles go by "owner" and "app".</summary>
    private static async Task<string[]> FingerprintAsync(OwnedDatabase db, string suffix, string role)
    {
        var name = new NpgsqlConnectionStringBuilder(db.OwnerConnectionString) { Database = db.Name + suffix }.ConnectionString;
        await using var source = NpgsqlDataSource.Create(name);
        await using var command = source.CreateCommand("""
            WITH relation AS (
                SELECT c.*, n.nspname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'pg\_%')
            SELECT concat_ws(' ', 'relation', c.nspname || '.' || c.relname, c.relkind, coalesce(c.relacl::text, '-'),
                (SELECT string_agg(a.attname || ':' || format_type(a.atttypid, a.atttypmod) || ':' || a.attnotnull, ',' ORDER BY a.attnum)
                 FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped))
            FROM relation c
            UNION ALL
            SELECT concat_ws(' ', 'constraint', c.nspname || '.' || c.relname, k.conname, pg_get_constraintdef(k.oid))
            FROM pg_constraint k JOIN relation c ON c.oid = k.conrelid
            UNION ALL
            SELECT concat_ws(' ', 'index', pg_get_indexdef(i.indexrelid), i.indisvalid)
            FROM pg_index i JOIN relation c ON c.oid = i.indrelid
            UNION ALL
            SELECT concat_ws(' ', 'trigger', pg_get_triggerdef(t.oid), t.tgenabled)
            FROM pg_trigger t JOIN relation c ON c.oid = t.tgrelid WHERE NOT t.tgisinternal
            ORDER BY 1
            """);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var lines = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            lines.Add(reader.GetString(0).Replace(role, "app", StringComparison.Ordinal).Replace(db.Owner, "owner", StringComparison.Ordinal));
        }

        return [.. lines];
    }
}

/// <summary>ES105: what <c>migrate</c> refuses, before it contacts the database (there is none here). No Docker.</summary>
public sealed class MigrateRefusalTests
{
    private const string Secret = "--Secrets:db-app-password=test-only-app-pw-84c5";

    private const string Role = "--Database:AppRole=nd_app";

    private static readonly string Owner = $"--ConnectionStrings:{NewDayHost.DatabaseName}={NoDatabase}";

    public static TheoryData<string, string[]> Refused => new()
    {
        { "migrate needs ConnectionStrings:newday (the owner role).", [Role, Secret] },
        { "migrate needs Secrets:db-app-password for Database:AppRole.", [Owner, Role] },
        {
            "migrate refuses: Migrate:KeysConnectionString names no user; name the owner role explicitly.",
            [Owner, Role, Secret, "--Migrate:KeysConnectionString=Host=127.0.0.1;Port=1;Database=keys"]
        },
        {
            "migrate refuses: Migrate:KeysConnectionString signs in as Database:AppRole. It must be the owner's connection to the key database (the server's PersonalData:KeysConnectionString is the app role's).",
            [Owner, Role, Secret, "--Migrate:KeysConnectionString=Host=127.0.0.1;Port=1;Database=keys;Username=ND_APP;Password=y"]
        },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task ES105_migrate_refuses_a_missing_or_wrong_setting_with_todays_error(string message, string[] settings)
    {
        // [SCENARIO] ES105. The last user is the app role in capitals: a role's name does not depend on them.
        Assert.SkipWhen(Environment.GetEnvironmentVariable($"ConnectionStrings__{NewDayHost.DatabaseName}") is not null, "migrate reads the environment too.");

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(
            () => ServerApp.RunAsync(["migrate", .. settings]).WaitAsync(TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken));

        Assert.Equal(message, refused.Message);
    }
}

/// <summary>Decision 36: a projection mode tells its caller by the exit code, also when it could not look. No Docker.</summary>
[Collection(ExitCodeCollection)]
public sealed class ProjectionModeExitCodeTests
{
    [Fact]
    public async Task Check_without_a_connection_string_exits_1_so_a_release_stops()
    {
        Assert.SkipWhen(Environment.GetEnvironmentVariable($"ConnectionStrings__{NewDayHost.DatabaseName}") is not null, "The mode reads the environment too.");

        Assert.Equal(1, await ExitCodeAsync(null, ProjectionModes.Check));
    }
}
