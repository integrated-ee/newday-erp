using System.Net;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using Npgsql;

namespace NewDay.Host.Tests;

/// <summary>
/// A database owned by a non-superuser role with LOGIN CREATEROLE (and CREATEDB), as on Azure Database for PostgreSQL Flexible
/// Server, where the admin is not a superuser. Roles are cluster-wide, so every name is unique per test.
/// </summary>
internal sealed record OwnedDatabase(string Name, string Owner, string OwnerConnectionString)
{
    public const string OwnerPassword = "test-only-owner-pw-5d1e";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Creates the owner role and a database it owns, as the container's superuser.</summary>
    /// <param name="postgres">The container.</param>
    /// <param name="createDatabases">
    /// Whether the owner has <c>CREATEDB</c>, as the Azure admin does: the job creates the key database
    /// <c>{database}_keys</c> when it is missing (docs/specs/migration-off.md decision 7, #666). False for MO24c.
    /// </param>
    public static async Task<OwnedDatabase> CreateAsync(Postgres postgres, bool createDatabases = true)
    {
        ArgumentNullException.ThrowIfNull(postgres);
        var suffix = Guid.NewGuid().ToString("N")[..16];
        var owner = "nd_owner_" + suffix;
        var name = "nd_db_" + suffix;
        await using (var admin = NpgsqlDataSource.Create(postgres.ConnectionString))
        {
            await ExecAsync(admin, $"CREATE ROLE {owner} LOGIN CREATEROLE {(createDatabases ? "CREATEDB " : "")}PASSWORD '{OwnerPassword}'");
            await ExecAsync(admin, $"CREATE DATABASE {name} OWNER {owner}");
        }

        var builder = new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = name, Username = owner, Password = OwnerPassword };
        return new OwnedDatabase(name, owner, builder.ConnectionString);
    }

    /// <summary>A unique app role name: a plain lower-case identifier.</summary>
    public static string NewAppRoleName() => "nd_app_" + Guid.NewGuid().ToString("N")[..16];

    /// <summary>The connection string of this database as another role; pooling off so a password is checked on every open.</summary>
    public string As(string role, string password, bool pooling = false) =>
        new NpgsqlConnectionStringBuilder(OwnerConnectionString) { Username = role, Password = password, Pooling = pooling }.ConnectionString;

    public NpgsqlDataSource OwnerSource() => NpgsqlDataSource.Create(OwnerConnectionString);

    public static async Task ExecAsync(NpgsqlDataSource dataSource, string sql)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        await using var command = dataSource.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(Ct);
    }

    public static async Task<object?> ScalarAsync(NpgsqlDataSource dataSource, string sql, params object[] parameters)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        await using var command = dataSource.CreateCommand(sql);
        foreach (var parameter in parameters)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = parameter });
        }

        var value = await command.ExecuteScalarAsync(Ct);
        return value is DBNull ? null : value;
    }

    /// <summary>Opens and closes a connection with exactly this connection string.</summary>
    public static async Task ConnectAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
    }

    /// <summary>The tables in schemas public and identity whose owner is not <paramref name="role"/>, as "schema.table (owner)".</summary>
    public static async Task<List<string>> TablesNotOwnedByAsync(NpgsqlDataSource dataSource, string role)
    {
        await using var command = dataSource.CreateCommand(
            "SELECT schemaname || '.' || tablename || ' (' || tableowner || ')' FROM pg_tables WHERE schemaname IN ('public', 'identity') AND tableowner <> $1 ORDER BY 1");
        command.Parameters.Add(new NpgsqlParameter { Value = role });
        var tables = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            tables.Add(reader.GetString(0));
        }

        return tables;
    }

    /// <summary>The number of tables in schemas public and identity.</summary>
    public static async Task<long> TableCountAsync(NpgsqlDataSource dataSource) =>
        (long)(await ScalarAsync(dataSource, "SELECT count(*) FROM pg_tables WHERE schemaname IN ('public', 'identity')"))!;
}

/// <summary>
/// Issue #42: <see cref="NewDayDatabase.MigrateAsync"/> runs before the server in a deployment, as the owner role,
/// and sets up the login role the server runs as. That role reads and writes rows but owns nothing, so a bug
/// or an injected query in the server cannot switch off the ledger's append-only triggers or change the
/// schema. Needs Docker.
/// </summary>
public sealed class DatabaseRolesTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AppPassword = "test-only-app-pw-81c2";
    private const string InsufficientPrivilege = "42501";
    private const string RestrictViolation = "23001";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task ExpectSqlStateAsync(string sqlState, NpgsqlDataSource dataSource, string sql)
    {
        var refused = await Assert.ThrowsAsync<PostgresException>(() => OwnedDatabase.ExecAsync(dataSource, sql));
        Assert.Equal(sqlState, refused.SqlState);
    }

    [Fact]
    public async Task Migrating_as_the_owner_creates_the_kernel_and_identity_tables()
    {
        // [SCENARIO] The deployment job is the only thing that runs DDL: after it, the kernel's schema is current
        // and the identity store exists, so a server that does not migrate can start.
        var db = await OwnedDatabase.CreateAsync(postgres);
        await using var owner = db.OwnerSource();

        await NewDayDatabase.MigrateAsync(owner, null, Ct);

        Assert.Equal(KernelSchema.CurrentVersion, Convert.ToInt32(await OwnedDatabase.ScalarAsync(owner, "SELECT max(version) FROM kernel_schema_version"), System.Globalization.CultureInfo.InvariantCulture));
        Assert.NotNull(await OwnedDatabase.ScalarAsync(owner, "SELECT to_regclass('identity.tenants')::text"));
        Assert.Empty(await OwnedDatabase.TablesNotOwnedByAsync(owner, db.Owner));
    }

    [Fact]
    public async Task The_app_role_can_connect_but_owns_nothing_and_may_create_no_table()
    {
        // [SCENARIO] Owning a table is what allows ALTER and DROP on it; creating tables is what lets a server
        // change the schema behind the migrations. The server's role gets neither.
        var db = await OwnedDatabase.CreateAsync(postgres);
        var role = OwnedDatabase.NewAppRoleName();
        await using var owner = db.OwnerSource();

        await NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, AppPassword), Ct);

        await OwnedDatabase.ConnectAsync(db.As(role, AppPassword));
        Assert.Equal(0L, await OwnedDatabase.ScalarAsync(owner, "SELECT count(*) FROM pg_tables WHERE schemaname IN ('public', 'identity') AND tableowner = $1", role));
        Assert.Equal(0L, await OwnedDatabase.ScalarAsync(owner, "SELECT count(*) FROM pg_namespace n JOIN pg_roles r ON r.oid = n.nspowner WHERE r.rolname = $1", role));
        await using var app = NpgsqlDataSource.Create(db.As(role, AppPassword));
        await ExpectSqlStateAsync(InsufficientPrivilege, app, "CREATE TABLE public.app_made (id int)");
        await ExpectSqlStateAsync(InsufficientPrivilege, app, "CREATE TABLE identity.app_made (id int)");
    }

    [Fact]
    public async Task The_app_role_cannot_switch_off_or_drop_the_append_only_guard()
    {
        // [SCENARIO] Posted entries and events are immutable (design rule 4, invariant "no updates or deletes on
        // ledger tables"). As owner, the server could DISABLE TRIGGER and then rewrite history; as the app role
        // it cannot, and an UPDATE is still stopped by the trigger.
        var db = await OwnedDatabase.CreateAsync(postgres);
        var role = OwnedDatabase.NewAppRoleName();
        await using (var owner = db.OwnerSource())
        {
            await NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, AppPassword), Ct);
        }

        await using var app = NpgsqlDataSource.Create(db.As(role, AppPassword));

        await ExpectSqlStateAsync(InsufficientPrivilege, app, "ALTER TABLE event DISABLE TRIGGER ALL");
        await ExpectSqlStateAsync(InsufficientPrivilege, app, "DROP TABLE event");
        await ExpectSqlStateAsync(RestrictViolation, app, "UPDATE event SET actor_id = actor_id");
    }

    [Fact]
    public async Task The_app_role_may_create_no_temporary_table()
    {
        // [SCENARIO] Security review of #42: PostgreSQL grants TEMPORARY on every database to PUBLIC by default,
        // and pg_temp comes first in the search path. Unqualified table names in the kernel's trigger functions
        // would then resolve to a table the server made itself. The migration revokes TEMPORARY from PUBLIC and
        // does not grant it to the app role.
        var db = await OwnedDatabase.CreateAsync(postgres);
        var role = OwnedDatabase.NewAppRoleName();
        await using (var owner = db.OwnerSource())
        {
            await NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, AppPassword), Ct);
        }

        await using var app = NpgsqlDataSource.Create(db.As(role, AppPassword));

        await ExpectSqlStateAsync(InsufficientPrivilege, app, "CREATE TEMP TABLE x (a int)");
    }

    [Fact]
    public async Task The_app_role_cannot_shadow_the_journal_with_a_temporary_table()
    {
        // [SCENARIO] The attack itself: invariant "every journal entry sums to zero" is enforced by a deferred
        // trigger that reads journal_line unqualified. A temporary journal_line holding balanced lines would
        // shadow the real one for that session, so an unbalanced entry would pass the check. The app role must
        // not be able to create it.
        var db = await OwnedDatabase.CreateAsync(postgres);
        var role = OwnedDatabase.NewAppRoleName();
        await using (var owner = db.OwnerSource())
        {
            await NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, AppPassword), Ct);
        }

        await using var app = NpgsqlDataSource.Create(db.As(role, AppPassword));

        await ExpectSqlStateAsync(InsufficientPrivilege, app, "CREATE TEMP TABLE journal_line (LIKE public.journal_line)");
    }

    [Fact]
    public async Task The_kernel_executes_a_command_as_the_app_role_without_migrating()
    {
        // [SCENARIO] The grants are enough for the real work: the kernel writes events, streams and logs as the app
        // role, with MigrateOnFirstUse off because the role may not run DDL.
        var db = await OwnedDatabase.CreateAsync(postgres);
        var role = OwnedDatabase.NewAppRoleName();
        await using (var owner = db.OwnerSource())
        {
            await NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, AppPassword), Ct);
        }

        await using var app = NpgsqlDataSource.Create(db.As(role, AppPassword, pooling: true));
        await using var kernel = new PostgresKernel(app, ModuleCatalog.Build([]), new PostgresKernelOptions { MigrateOnFirstUse = false });
        var context = new CommandContext(new TenantId(Guid.NewGuid()), new CompanyId(Guid.NewGuid()), new Actor("deployment-test", ActorKind.System));

        var result = await kernel.ExecuteAsync(context, new DefineNumberSeries(Guid.NewGuid(), "TEST", "T-", 4), Ct);

        Assert.True(result.Committed && result.Succeeded, $"The kernel must commit a command as the app role; got {result}");
    }

    [Fact]
    public async Task Migrating_again_changes_nothing()
    {
        // [SCENARIO] Every deployment runs the migration job, usually with nothing to do; it must not fail on the
        // existing role or tables, nor hand the app role ownership on the second run.
        var db = await OwnedDatabase.CreateAsync(postgres);
        var role = OwnedDatabase.NewAppRoleName();
        await using var owner = db.OwnerSource();

        await NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, AppPassword), Ct);
        var tables = await OwnedDatabase.TableCountAsync(owner);
        await NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, AppPassword), Ct);

        Assert.Equal(tables, await OwnedDatabase.TableCountAsync(owner));
        Assert.Equal(KernelSchema.CurrentVersion, Convert.ToInt32(await OwnedDatabase.ScalarAsync(owner, "SELECT max(version) FROM kernel_schema_version"), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Empty(await OwnedDatabase.TablesNotOwnedByAsync(owner, db.Owner));
        await OwnedDatabase.ConnectAsync(db.As(role, AppPassword));
    }

    [Fact]
    public async Task Migrating_concurrently_is_safe()
    {
        // [SCENARIO] The contract says "safe to run concurrently": two deployments (or a retried job) may migrate
        // the same database at once, and both must succeed with one role and one set of tables.
        var db = await OwnedDatabase.CreateAsync(postgres);
        var role = OwnedDatabase.NewAppRoleName();
        await using var owner = db.OwnerSource();

        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, AppPassword), Ct)));

        Assert.Equal(KernelSchema.CurrentVersion, Convert.ToInt32(await OwnedDatabase.ScalarAsync(owner, "SELECT max(version) FROM kernel_schema_version"), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Empty(await OwnedDatabase.TablesNotOwnedByAsync(owner, db.Owner));
        await OwnedDatabase.ConnectAsync(db.As(role, AppPassword));
    }

    [Fact]
    public async Task Migrating_with_a_new_password_rotates_it()
    {
        // [SCENARIO] Rotating the app role's password is: new secret in Key Vault, re-run the job. After that the
        // old password must stop working, or a leaked one stays valid forever.
        var db = await OwnedDatabase.CreateAsync(postgres);
        var role = OwnedDatabase.NewAppRoleName();
        const string Rotated = "test-only-app-pw-rotated-4e07";
        await using var owner = db.OwnerSource();
        await NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, AppPassword), Ct);

        await NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, Rotated), Ct);

        await Assert.ThrowsAnyAsync<NpgsqlException>(() => OwnedDatabase.ConnectAsync(db.As(role, AppPassword)));
        await OwnedDatabase.ConnectAsync(db.As(role, Rotated));
    }

    [Theory]
    [InlineData("test-only-o'brien\\pw")]
    [InlineData("test-only-''\\\\'--pw")]
    [InlineData("test-only-$$'\\pw$x$")]
    public async Task A_password_with_quotes_and_backslashes_works(string password)
    {
        // [SCENARIO] Generated passwords contain any character; a password pasted into SQL unescaped would break
        // the migration or, worse, run part of the password as SQL.
        var db = await OwnedDatabase.CreateAsync(postgres);
        var role = OwnedDatabase.NewAppRoleName();
        await using var owner = db.OwnerSource();

        await NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, password), Ct);

        await OwnedDatabase.ConnectAsync(db.As(role, password));
    }

    [Theory]
    [InlineData("newday_app; drop table event")]
    [InlineData("Upper")]
    [InlineData("")]
    [InlineData("1app")]
    [InlineData("app-role")]
    [InlineData("app\"role")]
    public async Task An_invalid_role_name_is_refused_before_anything_is_created(string name)
    {
        // [SCENARIO] The role name ends up as an identifier in DDL; only a plain lower-case identifier is safe to
        // use unquoted and unambiguous ("Upper" would silently become "upper"). The check comes first, so a bad
        // configuration leaves the database untouched.
        var db = await OwnedDatabase.CreateAsync(postgres);
        await using var owner = db.OwnerSource();

        await Assert.ThrowsAnyAsync<ArgumentException>(() => NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(name, AppPassword), Ct));

        Assert.Null(await OwnedDatabase.ScalarAsync(owner, "SELECT to_regclass('kernel_schema_version')::text"));
        Assert.Null(await OwnedDatabase.ScalarAsync(owner, "SELECT to_regnamespace('identity')::text"));
        Assert.Equal(0L, await OwnedDatabase.ScalarAsync(owner, "SELECT count(*) FROM pg_roles WHERE rolname = $1 OR rolname = lower($1)", name));
    }

    [Fact]
    public async Task An_empty_password_is_refused_before_anything_is_created()
    {
        // [SCENARIO] An empty password means a missing Key Vault secret; creating a role without a usable password
        // would fail later at server start, far from the cause.
        var db = await OwnedDatabase.CreateAsync(postgres);
        var role = OwnedDatabase.NewAppRoleName();
        await using var owner = db.OwnerSource();

        await Assert.ThrowsAnyAsync<ArgumentException>(() => NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, ""), Ct));

        Assert.Null(await OwnedDatabase.ScalarAsync(owner, "SELECT to_regclass('kernel_schema_version')::text"));
        Assert.Equal(0L, await OwnedDatabase.ScalarAsync(owner, "SELECT count(*) FROM pg_roles WHERE rolname = $1", role));
    }

    [Theory]
    [InlineData("pässword")]
    [InlineData("test-only-pw-€uro")]
    [InlineData("test-only-pw-密码")]
    [InlineData("test-only-pw- nbsp")]
    public async Task A_non_ascii_password_is_refused_before_anything_is_created(string password)
    {
        // [SCENARIO] Security review of #42: the password reaches the database only as a SCRAM verifier computed
        // by us, and SCRAM normalises non-ASCII passwords (SASLprep) in ways client and server can disagree on,
        // so such a password could create a role nobody can sign in as. Refusing it up front, before any DDL,
        // keeps a bad Key Vault secret from leaving a half-migrated database.
        var db = await OwnedDatabase.CreateAsync(postgres);
        var role = OwnedDatabase.NewAppRoleName();
        await using var owner = db.OwnerSource();

        await Assert.ThrowsAnyAsync<ArgumentException>(() => NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, password), Ct));

        Assert.Null(await OwnedDatabase.ScalarAsync(owner, "SELECT to_regclass('kernel_schema_version')::text"));
        Assert.Null(await OwnedDatabase.ScalarAsync(owner, "SELECT to_regnamespace('identity')::text"));
        Assert.Equal(0L, await OwnedDatabase.ScalarAsync(owner, "SELECT count(*) FROM pg_roles WHERE rolname = $1", role));
    }
}

/// <summary>
/// Issue #42: in a deployment the server starts with <c>Database:MigrateOnStartup=false</c> as the app role, after the
/// migration job. Needs Docker.
/// </summary>
public sealed class MigrateOnStartupTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AppPassword = "test-only-app-pw-93fa";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_host_running_as_the_app_role_starts_seeds_and_signs_in_without_any_ddl()
    {
        // [SCENARIO] The deployed shape end to end: the job migrates as owner, the server runs as the app role and
        // still does everything it needs (health, dev seed, sign-in, tokens), and every table is still the owner's
        // afterwards, so the server ran no DDL.
        var db = await OwnedDatabase.CreateAsync(postgres);
        var role = OwnedDatabase.NewAppRoleName();
        await using var owner = db.OwnerSource();
        await NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, AppPassword), Ct);

        await using (var host = await ConfiguredHost.StartAsync(
            ["--environment=Testing", $"--ConnectionStrings:{NewDayHost.DatabaseName}={db.As(role, AppPassword, pooling: true)}", "--Database:MigrateOnStartup=false"]))
        {
            using (var health = await host.GetAsync("/health"))
            {
                Assert.Equal(HttpStatusCode.OK, health.StatusCode);
            }

            var token = await host.SignInWebWithoutPasswordAsync(DevTenant.Admin, "openid customer.write");
            Assert.Equal(DevTenant.AdminPersonId.ToString("D"), (await host.MeAsync(token.RequireAccessToken())).Subject);
        }

        Assert.NotEqual(0L, await OwnedDatabase.TableCountAsync(owner));
        Assert.Empty(await OwnedDatabase.TablesNotOwnedByAsync(owner, db.Owner));
    }

    [Fact]
    public async Task A_host_with_migration_off_creates_no_tables()
    {
        // [SCENARIO] With migration off the server must not create the schema itself, even when its role could
        // (here a superuser): otherwise the app role would end up owning tables wherever the job had not run yet.
        var database = await postgres.CreateDatabaseAsync();

        await using (var host = await ConfiguredHost.StartAsync(
            ["--environment=Testing", $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}", "--Database:MigrateOnStartup=false", "--Identity:SeedDevTenant=false"]))
        {
            using var health = await host.GetAsync("/health");
        }

        await using var check = NpgsqlDataSource.Create(database);
        Assert.Null(await OwnedDatabase.ScalarAsync(check, "SELECT to_regclass('kernel_schema_version')::text"));
        Assert.Null(await OwnedDatabase.ScalarAsync(check, "SELECT to_regclass('identity.tenants')::text"));
    }

    // ---- docs/specs/migration-off.md (#643): every shipped module, so every event-following worker runs ----------

    /// <summary>The inventory costing worker's subscriber name; the worker runs whenever the host has a database.</summary>
    private const string InventoryCosting = "inventory.costing";

    /// <summary>Long enough for every worker's first poll (MO1: at least 5 s).</summary>
    private static readonly TimeSpan EveryWorkerPolls = TimeSpan.FromSeconds(5);

    /// <summary>Every shipped module, as the server installs them.</summary>
    private static IReadOnlyList<IModule> EveryModule() => [.. global::NewDay.Server.Distribution.Modules()];

    /// <summary>Every table outside the system schemas, as "schema.table (owner)".</summary>
    private static async Task<List<string>> TablesAsync(NpgsqlDataSource dataSource, string schemaFilter)
    {
        await using var command = dataSource.CreateCommand(
            "SELECT schemaname || '.' || tablename || ' (' || tableowner || ')' FROM pg_tables WHERE schemaname NOT IN ('pg_catalog', 'information_schema') AND schemaname NOT LIKE 'pg\\_%' AND " + schemaFilter + " ORDER BY 1");
        var tables = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            tables.Add(reader.GetString(0));
        }

        return tables;
    }

    /// <summary>Commits company.create through the host's own kernel (as the host's database role): an event for every worker.</summary>
    private static async Task CommitACompanyAsync(ConfiguredHost host)
    {
        var kernel = host.App.Services.GetRequiredService<IKernel>();
        var context = new CommandContext(new TenantId(Guid.NewGuid()), new CompanyId(Guid.NewGuid()), new Actor("person-1", ActorKind.Person));
        var result = await kernel.ExecuteAsync(
            context,
            CommandPlan.Of(new NewDay.Modules.Finance.CreateCompany(Guid.NewGuid(), context.Company.Value, "MO Test OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1))),
            Ct);
        Assert.True(result.Committed, "company.create must commit: " + string.Join("; ", result.Errors.Select(e => e.Code)));
    }

    /// <summary>Waits (up to 60 s) until the subscriber has stored a position, i.e. has delivered; false if it never does.</summary>
    private static async Task<bool> SubscriberHasDeliveredAsync(NpgsqlDataSource dataSource, string subscriber)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(60);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (await OwnedDatabase.ScalarAsync(dataSource, "SELECT to_regclass('subscriber_position')::text") is not null
                && await OwnedDatabase.ScalarAsync(dataSource, "SELECT name FROM subscriber_position WHERE name = $1", subscriber) is not null)
            {
                return true;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(200), Ct);
        }

        return false;
    }

    /// <summary>What the kernel's start check says when the schema is missing or old and migration is off.</summary>
    private const string RunTheMigration = "NewDay.Server migrate";

    /// <summary>
    /// Every worker that follows events, as (log category, the event id its subscriber loop logs a failed poll with,
    /// the subscriber name in that log line or null). The id is the loop's own, not a start-up pass's: seeing it proves
    /// the worker's subscriber polled. The e-invoicing and bank inbox hand-ons share one category and differ by Name.
    /// </summary>
    private static readonly (string Category, int EventId, string? Name)[] EventFollowingWorkers =
    [
        ("NewDay.Modules.Inventory.CostingService", 5303, null),
        ("NewDay.Modules.Manufacturing.ProductionCostingService", 5403, null),
        ("NewDay.Modules.Documents.DocumentsWorker", 4802, null),
        ("NewDay.Modules.Documents.EmailWorkerService", 4812, null),
        ("NewDay.Modules.Documents.Inbox.InboxHandOnService", 4952, "e-invoicing.inbox"),
        ("NewDay.Modules.Documents.Inbox.InboxHandOnService", 4952, "bank.inbox"),
        ("NewDay.Modules.EInvoicing.EInvoicingWorker", 4902, null),
        ("NewDay.Modules.TaxReturns.TaxFilingService", 4902, null),
        ("NewDay.Modules.Finance.NumberSeriesIndexService", 2623, null),
    ];

    /// <summary>Every relation (table, view, sequence, ...) outside the system schemas, as "schema.name (relkind)".</summary>
    private static async Task<List<string>> RelationsAsync(NpgsqlDataSource dataSource)
    {
        await using var command = dataSource.CreateCommand(
            "SELECT n.nspname || '.' || c.relname || ' (' || c.relkind::text || ')' FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace "
            + "WHERE n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'pg\\_%' ORDER BY 1");
        var relations = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            relations.Add(reader.GetString(0));
        }

        return relations;
    }

    /// <summary>Every schema but the ones a new database has (public and the system schemas).</summary>
    private static async Task<List<string>> NonDefaultSchemasAsync(NpgsqlDataSource dataSource)
    {
        await using var command = dataSource.CreateCommand(
            "SELECT nspname FROM pg_namespace WHERE nspname NOT IN ('public', 'pg_catalog', 'information_schema') AND nspname NOT LIKE 'pg\\_%' ORDER BY 1");
        var schemas = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            schemas.Add(reader.GetString(0));
        }

        return schemas;
    }

    /// <summary>True when the exception or one it wraps names the migration job.</summary>
    private static bool NamesTheMigration(Exception? exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e is InvalidOperationException && e.Message.Contains(RunTheMigration, StringComparison.Ordinal))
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

    /// <summary>The workers whose subscriber loop has not yet logged the kernel's "run the migration first" error.</summary>
    private static List<string> WorkersNotYetRefused(WorkerLogs logs) =>
        [.. EventFollowingWorkers
            .Where(w => !logs.Entries.Any(e =>
                e.Category == w.Category
                && e.EventId == w.EventId
                && (w.Name is null || e.Name == w.Name)
                && NamesTheMigration(e.Exception)))
            .Select(w => w.Name is null ? w.Category : $"{w.Category} ({w.Name})")];

    [Fact]
    public async Task MO1_a_host_with_every_module_and_migration_off_creates_no_table_even_after_every_worker_has_polled()
    {
        // [SCENARIO] MO1 (#643): before the fix every module worker that follows events started an EventSubscriber that
        // migrated the kernel schema on its first poll whatever Database:MigrateOnStartup said. The role here is a
        // superuser, so it COULD create tables (and schemas): only the setting stops it. The host runs until every
        // worker's subscriber loop has logged a failed poll with the kernel's "run the migration first" error (no sleep
        // guess), then stops; nothing may exist in any schema, and no schema may have been created.
        // Email's worker runs only with an SMTP host configured and the documents worker only with a PDF renderer
        // (Gotenberg:Url), so both are set; neither is ever reached, since nothing is sent or rendered.
        var database = await postgres.CreateDatabaseAsync();
        var logs = new WorkerLogs();

        await using (var host = await ConfiguredHost.StartAsync(
            [
                "--environment=Testing", $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}", "--Database:MigrateOnStartup=false", "--Identity:SeedDevTenant=false",
                "--Email:Smtp:Host=localhost", "--Email:From=mo1@example.com", "--Gotenberg:Url=http://localhost:9/",
            ],
            modules: EveryModule(),
            logs: logs))
        {
            using (await host.GetAsync("/health"))
            {
            }

            var deadline = DateTimeOffset.UtcNow.AddSeconds(90);
            var waiting = WorkersNotYetRefused(logs);
            while (waiting.Count > 0 && DateTimeOffset.UtcNow < deadline)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250), Ct);
                waiting = WorkersNotYetRefused(logs);
            }

            Assert.True(
                waiting.Count == 0,
                "Every event-following worker's subscriber must poll with migration off and be refused by the kernel's start check "
                + $"('{RunTheMigration}'); not seen within 90 s: {string.Join(", ", waiting)}.");

            // Still answering after the workers' polls failed: the host does not fail because of them (decision 4).
            using var health = await host.GetAsync("/health");
            Assert.NotEqual(HttpStatusCode.InternalServerError, health.StatusCode);
        }

        await using var check = NpgsqlDataSource.Create(database);
        Assert.Null(await OwnedDatabase.ScalarAsync(check, "SELECT to_regclass('kernel_schema_version')::text"));
        Assert.Null(await OwnedDatabase.ScalarAsync(check, "SELECT to_regclass('identity.tenants')::text"));
        Assert.Empty(await TablesAsync(check, "true"));
        Assert.Empty(await RelationsAsync(check));
        Assert.Null(await OwnedDatabase.ScalarAsync(check, "SELECT nspname::text FROM pg_namespace WHERE nspname = 'identity'"));
        Assert.Null(await OwnedDatabase.ScalarAsync(check, "SELECT nspname::text FROM pg_namespace WHERE nspname = 'e_invoicing'"));
        Assert.Empty(await NonDefaultSchemasAsync(check));
    }

    /// <summary>Captures every log line with its category, event id, the {Name} it carries (if any) and its exception.</summary>
    private sealed class WorkerLogs : Microsoft.Extensions.Logging.ILoggerProvider
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<WorkerLogEntry> _entries = new();

        public IReadOnlyCollection<WorkerLogEntry> Entries => [.. _entries];

        public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoryName) => new Logger(_entries, categoryName);

        public void Dispose()
        {
        }

        private sealed class Logger(System.Collections.Concurrent.ConcurrentQueue<WorkerLogEntry> entries, string category) : Microsoft.Extensions.Logging.ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

            public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                var name = state is IEnumerable<KeyValuePair<string, object?>> values
                    ? values.FirstOrDefault(v => v.Key == "Name").Value?.ToString()
                    : null;
                entries.Enqueue(new WorkerLogEntry(category, eventId.Id, name, formatter(state, exception), exception));
            }
        }
    }

    private sealed record WorkerLogEntry(string Category, int EventId, string? Name, string Message, Exception? Exception);

    [Fact]
    public async Task MO2_a_host_with_every_module_and_migration_on_still_creates_the_schema_and_its_workers_deliver()
    {
        // [SCENARIO] MO2 (#643): no change with migration on. A company.create commits (through the host's kernel: the
        // dev seed in Testing seeds identity only and commits no kernel event); the inventory costing worker (it runs
        // whenever the host has a database) delivers it and stores its position, as before.
        var database = await postgres.CreateDatabaseAsync();
        await using var check = NpgsqlDataSource.Create(database);

        await using (var host = await ConfiguredHost.StartAsync(
            ["--environment=Testing", $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}"],
            modules: EveryModule()))
        {
            using (var health = await host.GetAsync("/health"))
            {
                Assert.Equal(HttpStatusCode.OK, health.StatusCode);
            }

            await CommitACompanyAsync(host);
            Assert.True(
                await SubscriberHasDeliveredAsync(check, InventoryCosting),
                $"The worker subscriber '{InventoryCosting}' must deliver the event of the test's own company.create with migration on.");
        }

        Assert.NotNull(await OwnedDatabase.ScalarAsync(check, "SELECT to_regclass('kernel_schema_version')::text"));
        Assert.Equal(KernelSchema.CurrentVersion, Convert.ToInt32(await OwnedDatabase.ScalarAsync(check, "SELECT max(version) FROM kernel_schema_version"), System.Globalization.CultureInfo.InvariantCulture));
        Assert.NotNull(await OwnedDatabase.ScalarAsync(check, "SELECT to_regclass('identity.tenants')::text"));
    }

    [Fact]
    public async Task MO8_a_host_with_every_module_running_as_the_app_role_starts_signs_in_and_its_workers_deliver_without_any_ddl()
    {
        // [SCENARIO] MO8 (#643): the deployed shape of A_host_running_as_the_app_role_… with every shipped module, so
        // every worker runs as the app role. They deliver (they write rows, which the app role may) and every table,
        // in every schema, is still the owner's afterwards.
        var db = await OwnedDatabase.CreateAsync(postgres);
        var role = OwnedDatabase.NewAppRoleName();
        await using var owner = db.OwnerSource();
        await NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, AppPassword), Ct);
        var tablesBefore = await TablesAsync(owner, "true");

        await using (var host = await ConfiguredHost.StartAsync(
            ["--environment=Testing", $"--ConnectionStrings:{NewDayHost.DatabaseName}={db.As(role, AppPassword, pooling: true)}", "--Database:MigrateOnStartup=false"],
            modules: EveryModule()))
        {
            using (var health = await host.GetAsync("/health"))
            {
                Assert.Equal(HttpStatusCode.OK, health.StatusCode);
            }

            var token = await host.SignInWebWithoutPasswordAsync(DevTenant.Admin, "openid customer.write");
            Assert.Equal(DevTenant.AdminPersonId.ToString("D"), (await host.MeAsync(token.RequireAccessToken())).Subject);

            await CommitACompanyAsync(host);
            Assert.True(
                await SubscriberHasDeliveredAsync(owner, InventoryCosting),
                $"The worker subscriber '{InventoryCosting}' must deliver as the app role on a migrated database.");
            await Task.Delay(EveryWorkerPolls, Ct);
        }

        Assert.NotEqual(0L, await OwnedDatabase.TableCountAsync(owner));
        Assert.Empty(await OwnedDatabase.TablesNotOwnedByAsync(owner, db.Owner));
        Assert.DoesNotContain(await TablesAsync(owner, "true"), t => !t.EndsWith($"({db.Owner})", StringComparison.Ordinal));
        Assert.Equal(tablesBefore, await TablesAsync(owner, "true"));
    }
}
