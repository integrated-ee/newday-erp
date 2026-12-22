using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using NewDay.Host.EInvoicing;
using NewDay.Host.Identity;
using NewDay.Kernel.Postgres;
using Npgsql;

namespace NewDay.Host;

/// <summary>
/// The login role the server runs as in a deployment. It may read and write rows but owns no table, so it
/// cannot disable the kernel's append-only triggers or change the schema.
/// </summary>
/// <param name="Name">The role name: a lower-case PostgreSQL identifier (letters, digits, underscores; starts with a letter).</param>
/// <param name="Password">The role's password; set on every migration, so rotating it is a re-run.</param>
public sealed record DatabaseAppRole(string Name, string Password)
{
    /// <summary>Hides the password from logs and exception messages.</summary>
    public override string ToString() => $"DatabaseAppRole {{ Name = {Name} }}";
}

/// <summary>
/// Database setup for deployments, run as the owner role before the server starts (the server then runs as
/// <see cref="DatabaseAppRole"/> with <c>Database:MigrateOnStartup</c> off). Locally the server migrates on
/// startup instead.
/// </summary>
public static partial class NewDayDatabase
{
    /// <summary>Serialises role changes and grants of concurrent migrations ("nd-role" in ASCII).</summary>
    private const long RoleLock = 0x6E642D726F6C65;

    private const int ScramIterations = 4096;

    /// <summary>
    /// Creates or upgrades the kernel's tables (<see cref="KernelSchema"/>), the identity
    /// store's tables (schema <c>identity</c>), the e-invoicing poll leases (schema <c>e_invoicing</c>,
    /// <see cref="EInvoicePollLeaseSchema"/>) and the personal-data key store in the default key database
    /// <c>{owner database}_keys</c> on the owner's server (see <see cref="MigrateAsync(NpgsqlDataSource, DatabaseAppRole?, string?, CancellationToken)"/>).
    /// With <paramref name="appRole"/>, also creates that login role when it is missing, sets its password, and grants it
    /// use of these schemas, SELECT/INSERT/UPDATE/DELETE on their tables and use of their sequences, now and for tables
    /// the owner creates later; it owns nothing and may create nothing. Safe to run repeatedly and concurrently.
    /// </summary>
    /// <param name="owner">The database as the role that owns (or will own) the tables.</param>
    /// <param name="appRole">The role the server runs as; null skips the role and grants.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="ArgumentException">The role name is not a plain lower-case identifier, or the password is empty.</exception>
    public static Task MigrateAsync(NpgsqlDataSource owner, DatabaseAppRole? appRole = null, CancellationToken cancellationToken = default) =>
        MigrateAsync(owner, appRole, null, cancellationToken);

    /// <summary>
    /// As <see cref="MigrateAsync(NpgsqlDataSource, DatabaseAppRole?, CancellationToken)"/>, with the personal-data key
    /// store in the key database <paramref name="keysConnectionString"/> names (docs/specs/migration-off.md decision 7,
    /// #666): after the tenant database it creates the key database when it is missing and its table
    /// <c>personal_data_key</c>, owned by the owner. With an app role it creates or updates the role on the key server too
    /// and grants it only CONNECT on the key database, USAGE on its public schema and SELECT, INSERT, UPDATE on the table,
    /// taking over first what the app role owns there (the key database, its public schema, the table: the server created
    /// them itself before #666). With or without an app role it revokes CONNECT and TEMPORARY on the key database and
    /// CREATE on its public schema from PUBLIC where it may. The key database step runs while the tenant database's role
    /// lock is held, and takes the same lock in the key database.
    /// </summary>
    /// <param name="owner">The database as the role that owns (or will own) the tables.</param>
    /// <param name="appRole">The role the server runs as; null skips the role, the takeover and the grants.</param>
    /// <param name="keysConnectionString">The key database as the owner; null or empty for <c>{owner database}_keys</c> on the owner's server.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="ArgumentException">The role name is not a plain lower-case identifier, or the password is empty.</exception>
    /// <exception cref="InvalidOperationException">
    /// The owner may not create the missing key database (CREATEDB) or grant on it, or the server refused to give an
    /// object the app role owns in the key database to the owner.
    /// </exception>
    public static Task MigrateAsync(NpgsqlDataSource owner, DatabaseAppRole? appRole, string? keysConnectionString, CancellationToken cancellationToken = default) =>
        MigrateAsync(owner, appRole, keysConnectionString, KernelSchema.DefaultMaxTransactionCatchUp, cancellationToken);

    /// <summary>
    /// As <see cref="MigrateAsync(NpgsqlDataSource, DatabaseAppRole?, string?, CancellationToken)"/>, with the most empty
    /// transactions the kernel's migration may run to move the server's transaction counter past the transaction ids
    /// stored in its tables, as after a restore onto another server (<see cref="KernelSchema.MigrateAsync(NpgsqlDataSource, long, CancellationToken)"/>,
    /// #430; the setting <see cref="NewDayHost.MaxTransactionCatchUpKey"/>).
    /// </summary>
    /// <param name="owner">The database as the role that owns (or will own) the tables.</param>
    /// <param name="appRole">The role the server runs as; null skips the role, the takeover and the grants.</param>
    /// <param name="keysConnectionString">The key database as the owner; null or empty for <c>{owner database}_keys</c> on the owner's server.</param>
    /// <param name="maxTransactionCatchUp">The most empty transactions to run, 0 to <see cref="KernelSchema.MaxTransactionCatchUpCeiling"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxTransactionCatchUp"/> is negative or over <see cref="KernelSchema.MaxTransactionCatchUpCeiling"/>.</exception>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="TransactionCounterBehindException">The counter is further behind than <paramref name="maxTransactionCatchUp"/>; nothing was changed.</exception>
    public static async Task MigrateAsync(
        NpgsqlDataSource owner, DatabaseAppRole? appRole, string? keysConnectionString, long maxTransactionCatchUp, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentOutOfRangeException.ThrowIfNegative(maxTransactionCatchUp);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxTransactionCatchUp, KernelSchema.MaxTransactionCatchUpCeiling);
        if (appRole is not null)
        {
            if (appRole.Name is null || !RoleName().IsMatch(appRole.Name))
            {
                throw new ArgumentException("The app role name must be a lower-case identifier: a letter, then letters, digits or underscores (at most 63).", nameof(appRole));
            }

            if (string.IsNullOrEmpty(appRole.Password))
            {
                throw new ArgumentException("The app role needs a password.", nameof(appRole));
            }

            // ASCII only: the password is sent as a SCRAM verifier, which matches PostgreSQL's (SASLprep) hash
            // only for ASCII, and the clear text never goes over the wire.
            if (!Ascii.IsValid(appRole.Password))
            {
                throw new ArgumentException("The app role password must be ASCII.", nameof(appRole));
            }
        }

        if (keysConnectionString is { Length: > 0 })
        {
            EnsureSeparateKeyConnection(owner, keysConnectionString);
        }

        var keys = keysConnectionString is { Length: > 0 } ? keysConnectionString : DefaultKeysConnectionString(owner);
        await KernelSchema.MigrateAsync(owner, maxTransactionCatchUp, cancellationToken).ConfigureAwait(false);
        await MigrateIdentityAsync(owner, cancellationToken).ConfigureAwait(false);
        await EInvoicePollLeaseSchema.MigrateAsync(owner, cancellationToken).ConfigureAwait(false);
        await GrantAsync(owner, appRole, keys, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Waits up to about three minutes for the database, which may have just been started (an office-hours schedule): the
    /// executable's modes that run before a server (<c>migrate</c>, <see cref="ProjectionModes"/>) start with it.
    /// </summary>
    /// <param name="database">The database.</param>
    /// <param name="output">Where each failed attempt is noted.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <exception cref="NpgsqlException">The database is still not reachable, or it answered with a refusal (at once).</exception>
    public static async Task WaitUntilReachableAsync(NpgsqlDataSource database, TextWriter output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(output);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var probe = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
                return;
            }
            // Unreachable, or reachable but still starting up or recovering (57P03).
            catch (NpgsqlException e) when (attempt < 36 && e is not PostgresException { SqlState: not PostgresErrorCodes.CannotConnectNow })
            {
                await output.WriteLineAsync($"Database not reachable yet ({e.Message}); retrying.").ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Refuses, before anything is changed, a key connection that names no user (it would sign in as whoever runs the
    /// job) or names the tenant database itself (docs/specs/migration-off.md decision 8).
    /// </summary>
    private static void EnsureSeparateKeyConnection(NpgsqlDataSource owner, string keysConnectionString)
    {
        var keys = new NpgsqlConnectionStringBuilder(keysConnectionString);
        if (string.IsNullOrEmpty(keys.Username))
        {
            throw new ArgumentException(
                "The key database's connection names no user; name the owner role explicitly (Migrate:KeysConnectionString).", nameof(keysConnectionString));
        }

        var tenant = new NpgsqlConnectionStringBuilder(owner.ConnectionString);
        if (string.Equals(keys.Host, tenant.Host, StringComparison.OrdinalIgnoreCase)
            && keys.Port == tenant.Port
            && string.Equals(keys.Database ?? keys.Username, tenant.Database ?? tenant.Username, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "The key database's connection names the tenant database itself; the personal-data keys need a database of their own (Migrate:KeysConnectionString).", nameof(keysConnectionString));
        }
    }

    /// <summary>
    /// The default key database <c>{database}_keys</c> of a data source, signed in as the data source is (a data source's
    /// own connection string leaves the password out; a connection it makes, never opened here, keeps it).
    /// </summary>
    internal static string DefaultKeysConnectionString(NpgsqlDataSource database)
    {
        using var tenant = database.CreateConnection();
        using var keys = tenant.CloneWith(PostgresPersonalDataKeyStore.DefaultConnectionString(database.ConnectionString));
        return keys.ConnectionString;
    }

    private static async Task MigrateIdentityAsync(NpgsqlDataSource owner, CancellationToken cancellationToken)
    {
        var options = new DbContextOptionsBuilder<IdentityDbContext>().UseNpgsql(owner).Options;
        var db = new IdentityDbContext(options);
        await using (db.ConfigureAwait(false))
        {
            await db.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                // The same lock as the server's own startup, so neither creates the tables twice.
                await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_lock({IdentityStartup.SchemaLock})", cancellationToken).ConfigureAwait(false);
                try
                {
                    await IdentityStartup.EnsureSchemaAsync(db, create: true, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_unlock({IdentityStartup.SchemaLock})", CancellationToken.None).ConfigureAwait(false);
                }
            }
            finally
            {
                await db.Database.CloseConnectionAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// The role and its grants on the tenant database, then the key database's (<see cref="GrantKeyStoreAsync"/>), all
    /// under the tenant database's role lock (a session lock, so it is still held while the key database is changed).
    /// </summary>
    private static async Task GrantAsync(NpgsqlDataSource owner, DatabaseAppRole? role, string keys, CancellationToken cancellationToken)
    {
        await using var connection = await owner.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(connection, null, "SELECT pg_advisory_lock($1)", cancellationToken, RoleLock).ConfigureAwait(false);
        try
        {
            if (role is not null)
            {
                await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                var statements = new List<(string Template, object[] Arguments)>
                {
                    await RoleStatementAsync(connection, transaction, role, cancellationToken).ConfigureAwait(false),
                    ("GRANT CONNECT ON DATABASE %I TO %I", [connection.Database, role.Name]),
                    // No temporary tables: unqualified names in the kernel's trigger functions resolve to pg_temp first,
                    // so a temp table could shadow journal_line in the balance check. PUBLIC has TEMPORARY by default.
                    ("REVOKE TEMPORARY ON DATABASE %I FROM PUBLIC", [connection.Database]),
                    ("REVOKE TEMPORARY ON DATABASE %I FROM %I", [connection.Database, role.Name]),
                };
                foreach (var schema in new[] { "public", IdentityDbContext.Schema, EInvoicePollLeaseSchema.Schema })
                {
                    statements.Add(("GRANT USAGE ON SCHEMA %I TO %I", [schema, role.Name]));
                    statements.Add(("REVOKE CREATE ON SCHEMA %I FROM %I", [schema, role.Name]));
                    statements.Add(("GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA %I TO %I", [schema, role.Name]));
                    statements.Add(("GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA %I TO %I", [schema, role.Name]));
                    statements.Add(("ALTER DEFAULT PRIVILEGES IN SCHEMA %I GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO %I", [schema, role.Name]));
                    statements.Add(("ALTER DEFAULT PRIVILEGES IN SCHEMA %I GRANT USAGE, SELECT ON SEQUENCES TO %I", [schema, role.Name]));
                }

                await ExecuteFormattedAsync(connection, transaction, statements, cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }

            try
            {
                await GrantKeyStoreAsync(keys, role, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (role is not null && e is InvalidOperationException or PostgresException)
            {
                throw new InvalidOperationException(
                    e.Message + " The tenant database's grants of this run stay in place; running the migration again is safe.", e);
            }
        }
        finally
        {
            await ExecuteAsync(connection, null, "SELECT pg_advisory_unlock($1)", CancellationToken.None, RoleLock).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The key database's part of the migration (docs/specs/migration-off.md decision 7): creates the key database when it
    /// is missing; then in one transaction under the role lock of the key database, the app role on the key server, the
    /// takeover of what it owns there, the table (after the takeover: creating it needs CREATE on a public schema the app
    /// role may own), PUBLIC's rights revoked where the owner may, the app role's rights, and a check of its effective
    /// rights that stops the job on a leftover one.
    /// </summary>
    private static async Task GrantKeyStoreAsync(string keys, DatabaseAppRole? role, CancellationToken cancellationToken)
    {
        await using var connection = await OpenOrCreateKeyDatabaseAsync(keys, cancellationToken).ConfigureAwait(false);
        var database = connection.Database;
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        // A guard: nothing else should hold these locks for long.
        await ExecuteAsync(connection, transaction, "SET LOCAL lock_timeout = '60s'", cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, "SELECT pg_advisory_xact_lock($1)", cancellationToken, RoleLock).ConfigureAwait(false);
        if (role is not null)
        {
            // The same statement as on the tenant server, so a key database on a server of its own works too.
            await ExecuteFormattedAsync(connection, transaction, [await RoleStatementAsync(connection, transaction, role, cancellationToken).ConfigureAwait(false)], cancellationToken).ConfigureAwait(false);
            await TakeOverAsync(connection, transaction, database, role.Name, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            await PostgresPersonalDataKeyStore.MigrateAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        {
            throw new InvalidOperationException(
                $"The migration's role may not create personal_data_key in the personal-data key database {database}: it needs CREATE on its public schema.", e);
        }

        if (role is not null
            && await ScalarAsync(connection, transaction, "SELECT has_database_privilege(current_database(), 'CONNECT WITH GRANT OPTION')", cancellationToken).ConfigureAwait(false) is not true)
        {
            throw new InvalidOperationException(
                $"The migration's role may not grant CONNECT on the personal-data key database {database}: it needs to own the database or hold CONNECT on it WITH GRANT OPTION.");
        }

        // PUBLIC's rights on the key database (ours alone), where the owner may revoke them: on a managed server the
        // platform may own the database, and only its owner can revoke PUBLIC's defaults.
        var statements = new List<(string Template, object[] Arguments)>();
        var ownsDatabase = await ScalarAsync(connection, transaction, "SELECT pg_has_role(current_user, datdba, 'USAGE') FROM pg_database WHERE datname = current_database()", cancellationToken).ConfigureAwait(false) is true;
        if (ownsDatabase)
        {
            statements.Add(("REVOKE CONNECT, TEMPORARY ON DATABASE %I FROM PUBLIC", [database]));
        }

        if (await ScalarAsync(connection, transaction, "SELECT pg_has_role(current_user, nspowner, 'USAGE') FROM pg_namespace WHERE nspname = 'public'", cancellationToken).ConfigureAwait(false) is true)
        {
            statements.Add(("REVOKE CREATE ON SCHEMA public FROM PUBLIC", []));
        }

        if (role is not null)
        {
            statements.Add(("GRANT CONNECT ON DATABASE %I TO %I", [database, role.Name]));
            statements.Add(("REVOKE CREATE, TEMPORARY ON DATABASE %I FROM %I", [database, role.Name]));
            statements.Add(("GRANT USAGE ON SCHEMA public TO %I", [role.Name]));
            statements.Add(("REVOKE CREATE ON SCHEMA public FROM %I", [role.Name]));
            // No DELETE, no TRUNCATE: the store never deletes, erasure writes a tombstone.
            statements.Add(("REVOKE ALL ON TABLE public.personal_data_key FROM %I", [role.Name]));
            statements.Add(("GRANT SELECT, INSERT, UPDATE ON TABLE public.personal_data_key TO %I", [role.Name]));
        }

        await ExecuteFormattedAsync(connection, transaction, statements, cancellationToken).ConfigureAwait(false);
        if (role is not null)
        {
            await VerifyKeyStoreRightsAsync(connection, transaction, database, role.Name, ownsDatabase, cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Opens the key database as the owner, creating it (and its table) first when it is missing, which needs CREATEDB.
    /// </summary>
    private static async Task<NpgsqlConnection> OpenOrCreateKeyDatabaseAsync(string keys, CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(keys);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.InvalidCatalogName)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        // A database the owner creates is the owner's: nothing to take over there.
        await PostgresPersonalDataKeyStore.MigrateAsync(keys, cancellationToken).ConfigureAwait(false);
        var created = new NpgsqlConnection(keys);
        try
        {
            await created.OpenAsync(cancellationToken).ConfigureAwait(false);
            return created;
        }
        catch
        {
            await created.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Checks the app role's effective rights on the key store after the grants and revokes (decision 7, "Order and
    /// verification"): a right another role granted, which the job's REVOKE cannot remove, stops the job naming the right
    /// and the database. PUBLIC's default TEMPORARY on a key database the job does not own is not the job's to revoke
    /// (MO24c) and is let through, unless TEMPORARY is also granted to the app role or a role whose rights it has (MO24g).
    /// </summary>
    private static async Task VerifyKeyStoreRightsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string database, string role, bool ownsDatabase, CancellationToken cancellationToken)
    {
        async Task<bool> Has(string sql) => await ScalarAsync(connection, transaction, sql, cancellationToken, role).ConfigureAwait(false) is true;

        var leftover = new List<string>();
        if (await Has("SELECT has_schema_privilege($1, 'public', 'CREATE')").ConfigureAwait(false))
        {
            leftover.Add("CREATE on the schema public");
        }

        if (await Has("SELECT has_database_privilege($1, current_database(), 'CREATE')").ConfigureAwait(false))
        {
            leftover.Add($"CREATE on the database {database}");
        }

        if (await Has("SELECT has_database_privilege($1, current_database(), 'TEMPORARY')").ConfigureAwait(false)
            && (ownsDatabase
                || await ScalarAsync(
                    connection,
                    transaction,
                    "SELECT EXISTS (SELECT 1 FROM pg_database d, aclexplode(coalesce(d.datacl, acldefault('d', d.datdba))) a WHERE d.datname = current_database() AND a.grantee = 0 AND a.privilege_type = 'TEMPORARY')",
                    cancellationToken).ConfigureAwait(false) is not true
                // A grant to the app role itself or to a role whose rights it has is a leftover even where PUBLIC holds it too.
                || await Has(
                    "SELECT EXISTS (SELECT 1 FROM pg_database d, aclexplode(coalesce(d.datacl, acldefault('d', d.datdba))) a WHERE d.datname = current_database() AND a.grantee <> 0 AND a.privilege_type = 'TEMPORARY' AND pg_has_role($1, a.grantee, 'USAGE'))").ConfigureAwait(false)))
        {
            leftover.Add($"TEMPORARY on the database {database}");
        }

        foreach (var privilege in new[] { "DELETE", "TRUNCATE" })
        {
            if (await Has($"SELECT has_table_privilege($1, 'public.personal_data_key', '{privilege}')").ConfigureAwait(false))
            {
                leftover.Add($"{privilege} on personal_data_key");
            }
        }

        var missing = new List<string>();
        foreach (var privilege in new[] { "SELECT", "INSERT", "UPDATE" })
        {
            if (!await Has($"SELECT has_table_privilege($1, 'public.personal_data_key', '{privilege}')").ConfigureAwait(false))
            {
                missing.Add(privilege);
            }
        }

        if (leftover.Count > 0)
        {
            throw new InvalidOperationException(
                $"The app role {role} still has {string.Join(", ", leftover)} in the personal-data key database {database} after the migration's revokes: another role granted it, and only that role can revoke it. Revoke it there, then run the migration again.");
        }

        if (missing.Count > 0)
        {
            throw new InvalidOperationException(
                $"The app role {role} lacks {string.Join(", ", missing)} on personal_data_key in the personal-data key database {database} after the migration's grants.");
        }
    }

    /// <summary>
    /// Gives the owner (the current user) what the app role owns in the key database: the database, its public schema
    /// and personal_data_key, as the server created them itself before #666. The owner created the app role, so it may
    /// become a member of it for the change and leave again. If the server refuses, the whole key database step stops,
    /// naming the objects and their owner.
    /// </summary>
    private static async Task TakeOverAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string database, string role, CancellationToken cancellationToken)
    {
        var owned = new List<(string Name, string Template, object[] Arguments)>();
        if (await ScalarAsync(connection, transaction, "SELECT datdba = to_regrole($1) FROM pg_database WHERE datname = current_database()", cancellationToken, role).ConfigureAwait(false) is true)
        {
            owned.Add(($"the database {database}", "ALTER DATABASE %I OWNER TO CURRENT_USER", [database]));
        }

        if (await ScalarAsync(connection, transaction, "SELECT nspowner = to_regrole($1) FROM pg_namespace WHERE nspname = 'public'", cancellationToken, role).ConfigureAwait(false) is true)
        {
            owned.Add(("the schema public", "ALTER SCHEMA public OWNER TO CURRENT_USER", []));
        }

        if (await ScalarAsync(connection, transaction, "SELECT relowner = to_regrole($1) FROM pg_class WHERE oid = to_regclass('public.personal_data_key')", cancellationToken, role).ConfigureAwait(false) is true)
        {
            owned.Add(("personal_data_key", "ALTER TABLE public.personal_data_key OWNER TO CURRENT_USER", []));
        }

        if (owned.Count == 0)
        {
            return;
        }

        try
        {
            await ExecuteFormattedAsync(
                connection,
                transaction,
                [("GRANT %I TO CURRENT_USER", [role]), .. owned.Select(o => (o.Template, o.Arguments)), ("REVOKE %I FROM CURRENT_USER", [role])],
                cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException e)
        {
            var createDb = owned.Any(o => o.Name.StartsWith("the database ", StringComparison.Ordinal))
                ? " Changing a database's owner also needs the CREATEDB privilege."
                : "";
            throw new InvalidOperationException(
                $"The migration cannot take over {string.Join(", ", owned.Select(o => o.Name))} in the personal-data key database {database}, owned by the app role {role}: the server refused ({e.SqlState}: {e.MessageText}).{createDb} Give it to the migration's role, then run the migration again.",
                e);
        }
    }

    /// <summary>Creates the app role or sets its password (as a SCRAM verifier); the same statement on every server.</summary>
    private static async Task<(string Template, object[] Arguments)> RoleStatementAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, DatabaseAppRole role, CancellationToken cancellationToken)
    {
        // The password goes over the wire only as a SCRAM verifier, never in clear text, so statement logs
        // cannot leak it. Statements with identifiers and literals are built by PostgreSQL's format().
        var exists = (bool)(await ScalarAsync(connection, transaction, "SELECT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = $1)", cancellationToken, role.Name).ConfigureAwait(false))!;
        return (exists
            ? "ALTER ROLE %I WITH LOGIN PASSWORD %L"
            : "CREATE ROLE %I WITH LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS PASSWORD %L", [role.Name, ScramVerifier(role.Password)]);
    }

    /// <summary>Runs each statement after PostgreSQL's format() has quoted its identifiers and literals.</summary>
    private static async Task ExecuteFormattedAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, IEnumerable<(string Template, object[] Arguments)> statements, CancellationToken cancellationToken)
    {
        foreach (var (template, arguments) in statements)
        {
            var placeholders = string.Concat(arguments.Select((_, i) => $", ${i + 2}"));
            var sql = (string)(await ScalarAsync(connection, transaction, $"SELECT format($1{placeholders})", cancellationToken, [template, .. arguments]).ConfigureAwait(false))!;
            await ExecuteAsync(connection, transaction, sql, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The PostgreSQL SCRAM-SHA-256 verifier of a password (RFC 5802/7677, as <c>pg_authid.rolpassword</c> stores it).
    /// PostgreSQL normalises passwords with SASLprep, which leaves ASCII unchanged (MigrateAsync accepts only ASCII).
    /// </summary>
    private static string ScramVerifier(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var salted = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, ScramIterations, HashAlgorithmName.SHA256, 32);
        var clientKey = HMACSHA256.HashData(salted, "Client Key"u8);
        var storedKey = SHA256.HashData(clientKey);
        var serverKey = HMACSHA256.HashData(salted, "Server Key"u8);
        return $"SCRAM-SHA-256${ScramIterations}:{Convert.ToBase64String(salt)}${Convert.ToBase64String(storedKey)}:{Convert.ToBase64String(serverKey)}";
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql, CancellationToken cancellationToken, params object[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        foreach (var parameter in parameters)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = parameter });
        }

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<object?> ScalarAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql, CancellationToken cancellationToken, params object[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        foreach (var parameter in parameters)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = parameter });
        }

        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
    }

    [GeneratedRegex("^[a-z][a-z0-9_]{0,62}$", RegexOptions.CultureInvariant)]
    private static partial Regex RoleName();
}
