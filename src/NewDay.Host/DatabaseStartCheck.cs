using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NewDay.Host.EInvoicing;
using NewDay.Host.Identity;
using NewDay.Kernel.Postgres;
using Npgsql;

namespace NewDay.Host;

/// <summary>
/// The database a server with <c>Database:MigrateOnStartup</c> off runs on is not migrated (docs/specs/migration-off.md
/// decision 5, #666): <see cref="Missing"/> lists what is missing, and the message is the spec's error text. It never
/// holds a connection string, user or password.
/// </summary>
public sealed class DatabaseNotMigratedException : InvalidOperationException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="missing">The missing items (English), in the spec's order.</param>
    /// <param name="innerException">Why a database could not be reached or signed in to, when that is an item.</param>
    public DatabaseNotMigratedException(IReadOnlyList<string> missing, Exception? innerException = null)
        : base(Text(missing ?? throw new ArgumentNullException(nameof(missing))), innerException)
    {
        Missing = [.. missing];
    }

    /// <summary>The missing items (the error text's <c>{missing}</c>), English.</summary>
    public IReadOnlyList<string> Missing { get; }

    /// <summary>The error text of the spec.</summary>
    private static string Text(IReadOnlyList<string> missing) =>
        "The database is not migrated for this server: " + string.Join("; ", missing)
        + ". Database:MigrateOnStartup is off, so the server creates no tables or databases itself. Run the migration first (NewDay.Server migrate), then start the server again.";
}

/// <summary>The start check's verdict: what is missing, whether waiting may help, and the error behind an item.</summary>
/// <param name="Missing">The items, in the spec's order.</param>
/// <param name="Unreachable">Whether an item is an unreachable database (retried while the start waits).</param>
/// <param name="Cause">The first connection error behind an item, for the log.</param>
internal sealed record DatabaseMigrationCheck(IReadOnlyList<string> Missing, bool Unreachable, Exception? Cause);

public static partial class NewDayDatabase
{
    /// <summary>The items of the error text, in their order (docs/specs/migration-off.md, "Error text").</summary>
    private enum MissingItem
    {
        Unreachable,
        DatabaseMissing,
        KernelMissing,
        KernelOld,
        KernelNewer,
        Identity,
        EInvoicing,
        KeyDatabase,
        SignIn,
        Connect,
        KeyTable,
        KeyTableOwner,
        KeyTableRights,
    }

    /// <summary>
    /// Checks, reading only catalogs and version rows, that the database a server with migration off runs on is
    /// migrated: the kernel schema is current, the identity tables and the e-invoicing tables exist, and the
    /// personal-data key database and its table exist, the table is not owned by the server's role and the server's role
    /// may read and write it. Creates, alters or grants nothing (docs/specs/migration-off.md decision 5).
    /// </summary>
    /// <param name="database">The tenant database as the server's role.</param>
    /// <param name="keysConnectionString">The personal-data key database as the server's role.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="DatabaseNotMigratedException">Something is missing; it lists every missing item.</exception>
    public static async Task EnsureMigratedAsync(NpgsqlDataSource database, string keysConnectionString, CancellationToken cancellationToken = default)
    {
        var check = await CheckMigratedAsync(database, keysConnectionString, cancellationToken).ConfigureAwait(false);
        if (check.Missing.Count > 0)
        {
            throw new DatabaseNotMigratedException(check.Missing, check.Cause);
        }
    }

    /// <summary>As <see cref="EnsureMigratedAsync"/>, returning the verdict instead of throwing.</summary>
    internal static async Task<DatabaseMigrationCheck> CheckMigratedAsync(NpgsqlDataSource database, string keysConnectionString, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentException.ThrowIfNullOrWhiteSpace(keysConnectionString);
        var items = new List<(MissingItem Item, string Text)>();
        var unreachable = false;
        Exception? cause = null;

        void Refused(Exception e, string name, bool keyDatabase)
        {
            var (item, retry) = Classify(e, keyDatabase);

            // PostgreSQL's sign-in and connect errors name the user: they are never kept (decision 8).
            if (item is not (MissingItem.SignIn or MissingItem.Connect))
            {
                cause ??= e;
            }

            unreachable |= retry;
            items.Add((item, item switch
            {
                MissingItem.DatabaseMissing => $"the database {name} does not exist",
                MissingItem.KeyDatabase => $"the personal-data key database {name} does not exist",
                MissingItem.SignIn => $"the server's role cannot sign in to {name}",
                MissingItem.Connect => $"the server's role may not connect to {name}",
                _ => $"the database {name} cannot be reached",
            }));
        }

        // The tenant database.
        var tenantName = NameOf(database.ConnectionString);
        NpgsqlConnection? tenant = null;
        try
        {
            tenant = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (IsConnectionError(e))
        {
            Refused(e, tenantName, keyDatabase: false);
        }

        if (tenant is not null)
        {
            await using (tenant.ConfigureAwait(false))
            {
                // A permission error while reading is the item it hides, never a raw database error (decision 8).
                int? installed;
                try
                {
                    installed = await KernelSchema.InstalledVersionAsync(tenant, cancellationToken).ConfigureAwait(false);
                }
                catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.InsufficientPrivilege)
                {
                    installed = null;
                }

                if (installed is not { } version)
                {
                    items.Add((MissingItem.KernelMissing, "the kernel schema does not exist"));
                }
                else if (version < KernelSchema.CurrentVersion)
                {
                    items.Add((MissingItem.KernelOld, $"the kernel schema is version {version}, this server needs {KernelSchema.CurrentVersion}"));
                }
                else if (version > KernelSchema.CurrentVersion)
                {
                    items.Add((MissingItem.KernelNewer, $"the kernel schema is version {version}, newer than this server ({KernelSchema.CurrentVersion})"));
                }

                if (!await ExistsAsync(tenant, $"{IdentityDbContext.Schema}.tenants", cancellationToken).ConfigureAwait(false))
                {
                    items.Add((MissingItem.Identity, "the identity tables do not exist"));
                }

                if (!await ExistsAsync(tenant, EInvoicePollLeaseSchema.Table, cancellationToken).ConfigureAwait(false))
                {
                    // One migration creates every e-invoicing table, so without the oldest this one item says it all.
                    items.Add((MissingItem.EInvoicing, "the e-invoicing poll lease table does not exist"));
                }
                else
                {
                    foreach (var table in new[] { EInvoicePollLeaseSchema.ReceiverTable, EInvoicePollLeaseSchema.ReceiverSyncTable, EInvoicePollLeaseSchema.SendWaitTable })
                    {
                        if (!await ExistsAsync(tenant, table, cancellationToken).ConfigureAwait(false))
                        {
                            items.Add((MissingItem.EInvoicing, $"the table {table} does not exist"));
                        }
                    }
                }
            }
        }

        // The personal-data key database.
        var keysName = NameOf(keysConnectionString);
        NpgsqlConnection? keys = null;
        try
        {
            keys = new NpgsqlConnection(keysConnectionString);
            await keys.OpenAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (IsConnectionError(e))
        {
            if (keys is not null)
            {
                await keys.DisposeAsync().ConfigureAwait(false);
                keys = null;
            }

            Refused(e, keysName, keyDatabase: true);
        }

        if (keys is not null)
        {
            await using (keys.ConfigureAwait(false))
            {
                await using var command = new NpgsqlCommand(
                    """
                    SELECT c.oid IS NOT NULL,
                           coalesce(c.relowner = r.oid OR (NOT r.rolsuper AND pg_has_role(r.oid, c.relowner, 'USAGE')), false),
                           coalesce(has_table_privilege(c.oid, 'SELECT') AND has_table_privilege(c.oid, 'INSERT') AND has_table_privilege(c.oid, 'UPDATE'), false)
                    FROM pg_roles r LEFT JOIN pg_class c ON c.oid = to_regclass('personal_data_key')
                    WHERE r.rolname = current_user
                    """,
                    keys);
                bool exists, owned, rights;
                try
                {
                    await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                    await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                    (exists, owned, rights) = (reader.GetBoolean(0), reader.GetBoolean(1), reader.GetBoolean(2));
                }
                catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.InsufficientPrivilege)
                {
                    (exists, owned, rights) = (true, false, false);
                }

                if (!exists)
                {
                    items.Add((MissingItem.KeyTable, "the personal-data key table does not exist"));
                }
                else
                {
                    if (owned)
                    {
                        items.Add((MissingItem.KeyTableOwner, "the personal-data key table is owned by the server's role"));
                    }

                    if (!rights)
                    {
                        items.Add((MissingItem.KeyTableRights, "the server's role cannot read and write the personal-data key table"));
                    }
                }
            }
        }

        return new DatabaseMigrationCheck([.. items.OrderBy(i => i.Item).Select(i => i.Text)], unreachable, cause);
    }

    /// <summary>The item of a failed connect, and whether waiting may help (docs/specs/migration-off.md decision 5).</summary>
    private static (MissingItem Item, bool Retry) Classify(Exception e, bool keyDatabase) => e switch
    {
        PostgresException { SqlState: PostgresErrorCodes.CannotConnectNow or PostgresErrorCodes.TooManyConnections } => (MissingItem.Unreachable, true),
        PostgresException { SqlState: PostgresErrorCodes.InvalidCatalogName } => (keyDatabase ? MissingItem.KeyDatabase : MissingItem.DatabaseMissing, false),
        PostgresException { SqlState: PostgresErrorCodes.InvalidPassword or PostgresErrorCodes.InvalidAuthorizationSpecification } => (MissingItem.SignIn, false),
        PostgresException { SqlState: PostgresErrorCodes.InsufficientPrivilege } => (MissingItem.Connect, false),
        PostgresException => (MissingItem.Unreachable, false),
        NpgsqlException { InnerException: SocketException or TimeoutException or IOException } => (MissingItem.Unreachable, true),
        NpgsqlException { IsTransient: true } => (MissingItem.Unreachable, true),
        SocketException or TimeoutException => (MissingItem.Unreachable, true),
        _ => (MissingItem.Unreachable, false),
    };

    private static bool IsConnectionError(Exception e) => e is NpgsqlException or SocketException or TimeoutException;

    /// <summary>The database a connection string names (the name only, never the rest, never the user).</summary>
    private static string NameOf(string connectionString) =>
        new NpgsqlConnectionStringBuilder(connectionString).Database is { Length: > 0 } name ? name : "(default)";

    /// <summary>Whether the table exists and the server's role may see it (no USAGE on its schema counts as missing).</summary>
    private static async Task<bool> ExistsAsync(NpgsqlConnection connection, string table, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("SELECT to_regclass($1) IS NOT NULL", connection);
        command.Parameters.Add(new NpgsqlParameter { Value = table });
        try
        {
            return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is true;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        {
            return false;
        }
    }
}

/// <summary>
/// The start check of a server with <c>Database:MigrateOnStartup</c> off (docs/specs/migration-off.md decisions 5 and 6,
/// #666). It runs in the hosts' starting phase, which completes before any hosted service starts (the web server and
/// every worker included, also with <c>servicesStartConcurrently</c>). Outside Development and Testing a database that is
/// not migrated fails the start with <see cref="DatabaseNotMigratedException"/>, logged at Critical; an unreachable one is
/// retried for up to <see cref="NewDayHost.StartWaitSecondsKey"/> first. In Development and Testing it checks once, logs
/// one Warning and lets the host start. It creates, alters or grants nothing.
/// </summary>
internal sealed partial class DatabaseStartCheck(
    NpgsqlDataSource database,
    string keysConnectionString,
    IHostEnvironment environment,
    IConfiguration configuration,
    ILogger<DatabaseStartCheck> logger) : IHostedLifecycleService
{
    /// <summary>The wall clock of the wait (never a test's or the kernel's clock: the database's start is real time).</summary>
    private static readonly TimeProvider Time = TimeProvider.System;

    /// <summary>The wait between two checks of an unreachable database.</summary>
    private static readonly TimeSpan RetryEvery = TimeSpan.FromSeconds(2);

    /// <inheritdoc />
    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        if (OneTenantPerDatabase.IsDevelopmentLike(environment.EnvironmentName))
        {
            DatabaseMigrationCheck once;
            try
            {
                once = await NewDayDatabase.CheckMigratedAsync(database, keysConnectionString, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                LogCheckFailed(logger, e);
                return;
            }

            if (once.Missing.Count > 0)
            {
                LogNotMigratedWarning(logger, new DatabaseNotMigratedException(once.Missing).Message, once.Cause);
            }

            return;
        }

        var wait = TimeSpan.FromSeconds(Math.Max(0, configuration.GetValue(NewDayHost.StartWaitSecondsKey, NewDayHost.DefaultStartWaitSeconds)));
        var deadline = Time.GetUtcNow() + wait;
        while (true)
        {
            var check = await NewDayDatabase.CheckMigratedAsync(database, keysConnectionString, cancellationToken).ConfigureAwait(false);
            if (check.Missing.Count == 0)
            {
                return;
            }

            var left = deadline - Time.GetUtcNow();
            if (check.Unreachable && left > TimeSpan.Zero)
            {
                LogWaiting(logger, string.Join("; ", check.Missing), (int)Math.Ceiling(left.TotalSeconds));
                await Task.Delay(left < RetryEvery ? left : RetryEvery, Time, cancellationToken).ConfigureAwait(false);
                continue;
            }

            var error = new DatabaseNotMigratedException(check.Missing, check.Cause);
            LogNotMigrated(logger, error.Message, check.Cause);
            throw error;
        }
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(EventId = 6660, Level = LogLevel.Critical, Message = "{Text}")]
    private static partial void LogNotMigrated(ILogger logger, string text, Exception? cause);

    [LoggerMessage(EventId = 6661, Level = LogLevel.Warning, Message = "{Text}")]
    private static partial void LogNotMigratedWarning(ILogger logger, string text, Exception? cause);

    [LoggerMessage(EventId = 6662, Level = LogLevel.Warning, Message = "Waiting for the database before the server starts ({Missing}); {Seconds} s left.")]
    private static partial void LogWaiting(ILogger logger, string missing, int seconds);

    [LoggerMessage(EventId = 6663, Level = LogLevel.Warning, Message = "The database start check could not run; the server starts and its workers retry.")]
    private static partial void LogCheckFailed(ILogger logger, Exception exception);
}
