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
    /// store's tables (schema <c>identity</c>) and the e-invoicing poll leases (schema <c>e_invoicing</c>,
    /// <see cref="EInvoicePollLeaseSchema"/>). With <paramref name="appRole"/>, also creates that login role when it
    /// is missing, sets its password, and grants it use of these schemas, SELECT/INSERT/UPDATE/DELETE on their tables
    /// and use of their sequences, now and for tables the owner creates later; it owns nothing and may create
    /// nothing. Safe to run repeatedly and concurrently.
    /// </summary>
    /// <param name="owner">The database as the role that owns (or will own) the tables.</param>
    /// <param name="appRole">The role the server runs as; null skips the role and grants.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="ArgumentException">The role name is not a plain lower-case identifier, or the password is empty.</exception>
    public static async Task MigrateAsync(NpgsqlDataSource owner, DatabaseAppRole? appRole = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(owner);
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

        await KernelSchema.MigrateAsync(owner, cancellationToken).ConfigureAwait(false);
        await MigrateIdentityAsync(owner, cancellationToken).ConfigureAwait(false);
        await EInvoicePollLeaseSchema.MigrateAsync(owner, cancellationToken).ConfigureAwait(false);
        if (appRole is not null)
        {
            await GrantAsync(owner, appRole, cancellationToken).ConfigureAwait(false);
        }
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

    private static async Task GrantAsync(NpgsqlDataSource owner, DatabaseAppRole role, CancellationToken cancellationToken)
    {
        await using var connection = await owner.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, "SELECT pg_advisory_xact_lock($1)", cancellationToken, RoleLock).ConfigureAwait(false);

        // The password goes over the wire only as a SCRAM verifier, never in clear text, so statement logs
        // cannot leak it. Statements with identifiers and literals are built by PostgreSQL's format().
        var exists = (bool)(await ScalarAsync(connection, transaction, "SELECT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = $1)", cancellationToken, role.Name).ConfigureAwait(false))!;
        var password = ScramVerifier(role.Password);
        var statements = new List<(string Template, object[] Arguments)>
        {
            (exists
                ? "ALTER ROLE %I WITH LOGIN PASSWORD %L"
                : "CREATE ROLE %I WITH LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS PASSWORD %L", [role.Name, password]),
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

        foreach (var (template, arguments) in statements)
        {
            var placeholders = string.Join(", ", arguments.Select((_, i) => $"${i + 2}"));
            var sql = (string)(await ScalarAsync(connection, transaction, $"SELECT format($1, {placeholders})", cancellationToken, [template, .. arguments]).ConfigureAwait(false))!;
            await ExecuteAsync(connection, transaction, sql, cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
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

    private static async Task ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, CancellationToken cancellationToken, params object[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        foreach (var parameter in parameters)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = parameter });
        }

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<object?> ScalarAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, CancellationToken cancellationToken, params object[] parameters)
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
