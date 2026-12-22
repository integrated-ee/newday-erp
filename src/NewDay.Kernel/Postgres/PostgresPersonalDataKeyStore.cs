using System.Collections.Concurrent;
using System.Security.Cryptography;
using Npgsql;

namespace NewDay.Kernel.Postgres;

/// <summary>
/// The local key store (spec personal-data decision 4): a PostgreSQL database of its own, never the tenant database, with
/// one row per tenant, subject and key kind holding the 256-bit key until erasure and a tombstone after it. Its backups
/// are kept for a short period of their own (the bound on how long erased data survives in backups; ADR 0024). Safe for
/// concurrent callers: two first uses of a key get the same key.
/// </summary>
public sealed class PostgresPersonalDataKeyStore : IPersonalDataKeyStore, IPersonalDataKeyStoreSync
{
    /// <summary>Serialises the creation of the key table (an advisory lock key of the key database).</summary>
    private const long CreateLock = 0x4E44_4B45_5953_5442; // "NDKEYSTB"

    private const string Table = """
        CREATE TABLE IF NOT EXISTS personal_data_key (
            tenant uuid NOT NULL,
            subject_kind text NOT NULL,
            subject_id uuid NOT NULL,
            key_kind text NOT NULL,
            material bytea,
            erased boolean NOT NULL DEFAULT false,
            created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            erased_at timestamptz,
            PRIMARY KEY (tenant, subject_kind, subject_id, key_kind),
            CHECK (erased = (material IS NULL)))
        """;

    private static readonly ConcurrentDictionary<string, bool> Ready = new(StringComparer.Ordinal);

    /// <summary>The job that creates the key store when the server may not (docs/specs/migration-off.md decision 7).</summary>
    private const string RunTheMigration = "run the migration first (NewDay.Server migrate)";

    private readonly string _connectionString;
    private readonly bool _createOnFirstUse;

    private PostgresPersonalDataKeyStore(string connectionString, bool createOnFirstUse)
    {
        _connectionString = connectionString;
        _createOnFirstUse = createOnFirstUse;
    }

    /// <summary>
    /// The key database the kernel uses for a tenant database when <see cref="PostgresKernelOptions.PersonalDataKeys"/>
    /// is null (development and tests): the database <c>{tenant database}_keys</c> on the same server. Production
    /// configures a store on a separate server with its own backup retention.
    /// </summary>
    /// <param name="tenantConnectionString">The tenant database.</param>
    public static string DefaultConnectionString(string tenantConnectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantConnectionString);
        var builder = new NpgsqlConnectionStringBuilder(tenantConnectionString);
        builder.Database = (builder.Database ?? builder.Username ?? "postgres") + "_keys";
        return builder.ConnectionString;
    }

    /// <summary>
    /// <see cref="DefaultConnectionString(string)"/> of a data source, with its password: a data source's own connection
    /// string leaves the password out, so it is taken from a connection the data source makes (never opened here).
    /// </summary>
    /// <param name="dataSource">The tenant database.</param>
    internal static string DefaultConnectionStringOf(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        using var tenant = dataSource.CreateConnection();
        var keys = DefaultConnectionString(dataSource.ConnectionString);
        using var clone = tenant.CloneWith(keys);
        return clone.ConnectionString;
    }

    /// <summary>Opens the store over its own database, creating the database's table on first use.</summary>
    /// <param name="connectionString">The key database (never the tenant database).</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public static async Task<PostgresPersonalDataKeyStore> CreateAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        var store = Open(connectionString);
        await store.EnsureAsync(cancellationToken).ConfigureAwait(false);
        return store;
    }

    /// <summary>Opens the store without touching the database; the database and its table are created on first use.</summary>
    /// <param name="connectionString">The key database (never the tenant database).</param>
    public static PostgresPersonalDataKeyStore Open(string connectionString) => Open(connectionString, createOnFirstUse: true);

    /// <summary>
    /// Opens the store without touching the database. With <paramref name="createOnFirstUse"/> the database and its table
    /// are created on first use (migration on); without it the first use only checks that both exist
    /// (<see cref="EnsureCurrentAsync"/>) and throws, creating nothing, until the migration job
    /// (<see cref="MigrateAsync(string, CancellationToken)"/>) has run; then the same instance works (docs/specs/migration-off.md decision 7, #666).
    /// </summary>
    /// <param name="connectionString">The key database (never the tenant database).</param>
    /// <param name="createOnFirstUse">Whether the first use may create the key database and its table.</param>
    public static PostgresPersonalDataKeyStore Open(string connectionString, bool createOnFirstUse)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        return new PostgresPersonalDataKeyStore(connectionString, createOnFirstUse);
    }

    /// <summary>
    /// Creates the key database when it is missing (connecting to the server's <c>postgres</c> database, which needs
    /// <c>CREATEDB</c>) and its table <c>personal_data_key</c>; the migration job runs it as the owner role. Safe to run
    /// repeatedly and concurrently; keeps the keys already stored.
    /// </summary>
    /// <param name="ownerConnectionString">The key database as the role that owns (or will own) the table.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="InvalidOperationException">The key database is missing and the role may not create it.</exception>
    public static async Task MigrateAsync(string ownerConnectionString, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerConnectionString);
        await CreateStoreAsync(ownerConnectionString, explainMissingPrivilege: true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Creates the table <c>personal_data_key</c> when it is missing, on an open connection to an existing key database
    /// and inside the caller's transaction: the migration job's table step, run after it has taken over what the server's
    /// role owned there (docs/specs/migration-off.md decision 7, "Order and verification"). Safe to run repeatedly and
    /// concurrently.
    /// </summary>
    /// <param name="connection">The key database as the role that owns (or will own) the table.</param>
    /// <param name="transaction">The caller's transaction; the table is created when it commits.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public static async Task MigrateAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        await using (var lockCommand = new NpgsqlCommand("SELECT pg_advisory_xact_lock($1)", connection, transaction))
        {
            lockCommand.Parameters.Add(new NpgsqlParameter { Value = CreateLock });
            await lockCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using var create = new NpgsqlCommand(Table, connection, transaction);
        await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Checks, without creating or changing anything, that the key database and its table exist: what a store that may
    /// not create (<see cref="Open(string, bool)"/>) runs before its first use.
    /// </summary>
    /// <param name="connectionString">The key database.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="InvalidOperationException">The key database or its table does not exist; the message names the migration.</exception>
    public static async Task EnsureCurrentAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        var name = DatabaseName(connectionString);
        try
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = new NpgsqlCommand("SELECT to_regclass('personal_data_key') IS NOT NULL", connection);
            if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not true)
            {
                throw new InvalidOperationException(
                    $"The personal-data key table does not exist in the key database {name}, and this server does not create it; {RunTheMigration}.");
            }
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.InvalidCatalogName)
        {
            throw new InvalidOperationException(
                $"The personal-data key database {name} does not exist, and this server does not create it; {RunTheMigration}.", e);
        }
    }

    /// <inheritdoc />
    public async Task<PersonalDataKey?> GetOrCreateAsync(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind, CancellationToken cancellationToken = default)
    {
        await EnsureAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var batch = GetOrCreateCommand(connection, tenant, subject, kind);
        await using var reader = await batch.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        do
        {
            if (reader.FieldCount > 0 && await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return Key(subject, kind, reader.IsDBNull(0) ? null : reader.GetValue(0));
            }
        }
        while (await reader.NextResultAsync(cancellationToken).ConfigureAwait(false));

        return null;
    }

    /// <inheritdoc />
    public async Task<PersonalDataKey?> FindAsync(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind, CancellationToken cancellationToken = default)
    {
        await EnsureAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Select(connection, "SELECT material FROM personal_data_key", tenant, subject, kind);
        return Key(subject, kind, await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <inheritdoc />
    public async Task<PersonalDataKeyStatus> StatusAsync(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind, CancellationToken cancellationToken = default)
    {
        await EnsureAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Select(connection, "SELECT erased FROM personal_data_key", tenant, subject, kind);
        return StatusOf(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <inheritdoc />
    public async Task<bool> EraseAsync(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind, CancellationToken cancellationToken = default)
    {
        await EnsureAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO personal_data_key AS k (tenant, subject_kind, subject_id, key_kind, material, erased, erased_at)
            VALUES ($1, $2, $3, $4, NULL, true, clock_timestamp())
            ON CONFLICT (tenant, subject_kind, subject_id, key_kind)
            DO UPDATE SET material = NULL, erased = true, erased_at = clock_timestamp() WHERE NOT k.erased
            """,
            connection);
        AddKey(command, tenant, subject, kind);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc />
    /// <remarks>One statement, whatever the number of keys.</remarks>
    public async Task<IReadOnlyDictionary<(PersonalDataSubject Subject, PersonalDataKeyKind Kind), PersonalDataKeyLookup>> FindManyAsync(
        TenantId tenant, IReadOnlyCollection<(PersonalDataSubject Subject, PersonalDataKeyKind Kind)> keys, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var wanted = keys.Distinct().ToArray();
        var found = wanted.ToDictionary(k => k, _ => new PersonalDataKeyLookup(PersonalDataKeyStatus.None, null));
        if (wanted.Length == 0)
        {
            return found;
        }

        await EnsureAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(FindManyQuery, connection);
        AddKeys(command.Parameters, tenant, wanted);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            ReadFound(reader, found);
        }

        return found;
    }

    /// <summary>The keys of <see cref="FindManyAsync"/>: one statement, whatever the number of keys.</summary>
    private const string FindManyQuery = """
        SELECT k.subject_kind, k.subject_id, k.key_kind, k.material, k.erased
        FROM personal_data_key k
        JOIN unnest($2::text[], $3::uuid[], $4::text[]) AS x(s, i, kk) ON k.subject_kind = x.s AND k.subject_id = x.i AND k.key_kind = x.kk
        WHERE k.tenant = $1
        """;

    private static void ReadFound(NpgsqlDataReader reader, Dictionary<(PersonalDataSubject Subject, PersonalDataKeyKind Kind), PersonalDataKeyLookup> found)
    {
        var (subject, kind) = KeyOf(reader);
        found[(subject, kind)] = reader.GetBoolean(4)
            ? new PersonalDataKeyLookup(PersonalDataKeyStatus.Erased, null)
            : new PersonalDataKeyLookup(PersonalDataKeyStatus.Active, Key(subject, kind, reader.GetValue(3)));
    }

    /// <inheritdoc cref="IPersonalDataKeyStoreSync.LookupMany"/>
    /// <remarks>One statement, whatever the number of keys (spec provenance-shared-key decision 13).</remarks>
    IReadOnlyDictionary<(PersonalDataSubject Subject, PersonalDataKeyKind Kind), PersonalDataKeyLookup> IPersonalDataKeyStoreSync.LookupMany(
        TenantId tenant, IReadOnlyCollection<(PersonalDataSubject Subject, PersonalDataKeyKind Kind)> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var wanted = keys.Distinct().ToArray();
        var found = wanted.ToDictionary(k => k, _ => new PersonalDataKeyLookup(PersonalDataKeyStatus.None, null));
        if (wanted.Length == 0)
        {
            return found;
        }

        Ensure();
        using var connection = new NpgsqlConnection(_connectionString);
        connection.Open();
        using var command = new NpgsqlCommand(FindManyQuery, connection);
        AddKeys(command.Parameters, tenant, wanted);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            ReadFound(reader, found);
        }

        return found;
    }

    /// <inheritdoc />
    /// <remarks>
    /// One batch, whatever the number of keys: insert fresh keys where no row (a key or a tombstone) exists, in key order
    /// (so two concurrent first uses of the same keys wait for each other instead of deadlocking), then read what is there
    /// in a second statement (its own snapshot sees keys a concurrent first use committed while the insert waited).
    /// </remarks>
    public async Task<IReadOnlyDictionary<(PersonalDataSubject Subject, PersonalDataKeyKind Kind), PersonalDataKey?>> GetOrCreateManyAsync(
        TenantId tenant, IReadOnlyCollection<(PersonalDataSubject Subject, PersonalDataKeyKind Kind)> keys, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var wanted = keys.Distinct()
            .OrderBy(k => k.Subject.Kind, StringComparer.Ordinal)
            .ThenBy(k => k.Subject.Id)
            .ThenBy(k => PersonalDataErasureChain.KeyText(k.Kind), StringComparer.Ordinal)
            .ToArray();
        var found = wanted.ToDictionary(k => k, _ => (PersonalDataKey?)null);
        if (wanted.Length == 0)
        {
            return found;
        }

        await EnsureAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var batch = new NpgsqlBatch(connection);
        var insert = new NpgsqlBatchCommand(
            """
            INSERT INTO personal_data_key (tenant, subject_kind, subject_id, key_kind, material)
            SELECT $1, x.s, x.i, x.kk, x.m FROM unnest($2::text[], $3::uuid[], $4::text[], $5::bytea[]) WITH ORDINALITY AS x(s, i, kk, m, o)
            ORDER BY x.o
            ON CONFLICT (tenant, subject_kind, subject_id, key_kind) DO NOTHING
            """);
        AddKeys(insert.Parameters, tenant, wanted);
        insert.Parameters.Add(new NpgsqlParameter { Value = wanted.Select(_ => RandomNumberGenerator.GetBytes(PersonalDataKey.Size)).ToArray() });
        var select = new NpgsqlBatchCommand(
            """
            SELECT k.subject_kind, k.subject_id, k.key_kind, k.material
            FROM personal_data_key k
            JOIN unnest($2::text[], $3::uuid[], $4::text[]) AS x(s, i, kk) ON k.subject_kind = x.s AND k.subject_id = x.i AND k.key_kind = x.kk
            WHERE k.tenant = $1
            """);
        AddKeys(select.Parameters, tenant, wanted);
        batch.BatchCommands.Add(insert);
        batch.BatchCommands.Add(select);
        await using var reader = await batch.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        do
        {
            while (reader.FieldCount > 0 && await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var (subject, kind) = KeyOf(reader);
                found[(subject, kind)] = Key(subject, kind, reader.IsDBNull(3) ? null : reader.GetValue(3));
            }
        }
        while (await reader.NextResultAsync(cancellationToken).ConfigureAwait(false));

        return found;
    }

    (PersonalDataKeyStatus Status, PersonalDataKey? Key) IPersonalDataKeyStoreSync.Lookup(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind)
    {
        Ensure();
        using var connection = new NpgsqlConnection(_connectionString);
        connection.Open();
        using var command = Select(connection, "SELECT material, erased FROM personal_data_key", tenant, subject, kind);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return (PersonalDataKeyStatus.None, null);
        }

        return reader.GetBoolean(1) ? (PersonalDataKeyStatus.Erased, null) : (PersonalDataKeyStatus.Active, Key(subject, kind, reader.GetValue(0)));
    }

    PersonalDataKey? IPersonalDataKeyStoreSync.GetOrCreate(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind)
    {
        Ensure();
        using var connection = new NpgsqlConnection(_connectionString);
        connection.Open();
        using var batch = GetOrCreateCommand(connection, tenant, subject, kind);
        using var reader = batch.ExecuteReader();
        do
        {
            if (reader.FieldCount > 0 && reader.Read())
            {
                return Key(subject, kind, reader.IsDBNull(0) ? null : reader.GetValue(0));
            }
        }
        while (reader.NextResult());

        return null;
    }

    private static NpgsqlBatch GetOrCreateCommand(NpgsqlConnection connection, TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind)
    {
        // Insert a fresh key unless a row (a key or a tombstone) exists, then read what is there in a second statement
        // (its own snapshot, so it sees a key a concurrent first use committed while the insert waited for it).
        var batch = new NpgsqlBatch(connection);
        var insert = new NpgsqlBatchCommand(
            """
            INSERT INTO personal_data_key (tenant, subject_kind, subject_id, key_kind, material)
            VALUES ($1, $2, $3, $4, $5)
            ON CONFLICT (tenant, subject_kind, subject_id, key_kind) DO NOTHING
            """);
        AddKey(insert.Parameters, tenant, subject, kind);
        insert.Parameters.Add(new NpgsqlParameter { Value = RandomNumberGenerator.GetBytes(PersonalDataKey.Size) });
        var select = new NpgsqlBatchCommand("SELECT material FROM personal_data_key WHERE tenant = $1 AND subject_kind = $2 AND subject_id = $3 AND key_kind = $4");
        AddKey(select.Parameters, tenant, subject, kind);
        batch.BatchCommands.Add(insert);
        batch.BatchCommands.Add(select);
        return batch;
    }

    private static NpgsqlCommand Select(NpgsqlConnection connection, string select, TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind)
    {
        var command = new NpgsqlCommand(select + " WHERE tenant = $1 AND subject_kind = $2 AND subject_id = $3 AND key_kind = $4", connection);
        AddKey(command, tenant, subject, kind);
        return command;
    }

    private static void AddKey(NpgsqlCommand command, TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind) =>
        AddKey(command.Parameters, tenant, subject, kind);

    private static void AddKey(NpgsqlParameterCollection parameters, TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind)
    {
        parameters.Add(new NpgsqlParameter { Value = tenant.Value });
        parameters.Add(new NpgsqlParameter { Value = subject.Kind });
        parameters.Add(new NpgsqlParameter { Value = subject.Id });
        parameters.Add(new NpgsqlParameter { Value = PersonalDataErasureChain.KeyText(kind) });
    }

    private static void AddKeys(NpgsqlParameterCollection parameters, TenantId tenant, IReadOnlyList<(PersonalDataSubject Subject, PersonalDataKeyKind Kind)> keys)
    {
        parameters.Add(new NpgsqlParameter { Value = tenant.Value });
        parameters.Add(new NpgsqlParameter { Value = keys.Select(k => k.Subject.Kind).ToArray() });
        parameters.Add(new NpgsqlParameter { Value = keys.Select(k => k.Subject.Id).ToArray() });
        parameters.Add(new NpgsqlParameter { Value = keys.Select(k => PersonalDataErasureChain.KeyText(k.Kind)).ToArray() });
    }

    private static (PersonalDataSubject Subject, PersonalDataKeyKind Kind) KeyOf(NpgsqlDataReader reader) =>
        (new PersonalDataSubject(reader.GetString(0), reader.GetGuid(1)),
            PersonalDataErasureChain.ParseKey(reader.GetString(2)) ?? throw new InvalidOperationException($"The key store holds a key of unknown kind '{reader.GetString(2)}'."));

    private static PersonalDataKey? Key(PersonalDataSubject subject, PersonalDataKeyKind kind, object? material) =>
        material is byte[] bytes ? new PersonalDataKey(subject, kind, bytes) : null;

    private static PersonalDataKeyStatus StatusOf(object? erased) => erased switch
    {
        true => PersonalDataKeyStatus.Erased,
        false => PersonalDataKeyStatus.Active,
        _ => PersonalDataKeyStatus.None,
    };

    private void Ensure()
    {
        if (!Ready.ContainsKey(_connectionString))
        {
            EnsureAsync(CancellationToken.None).GetAwaiter().GetResult();
        }
    }

    /// <summary>
    /// Creates the key database (on the same server, when it is missing) and its table, or with create on first use off
    /// only checks that they exist; once per process and connection string after it succeeded.
    /// </summary>
    private async Task EnsureAsync(CancellationToken cancellationToken)
    {
        if (Ready.ContainsKey(_connectionString))
        {
            return;
        }

        if (_createOnFirstUse)
        {
            await CreateStoreAsync(_connectionString, explainMissingPrivilege: false, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await EnsureCurrentAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        }

        Ready[_connectionString] = true;
    }

    /// <summary>Creates the key database (on the same server, when it is missing) and its table.</summary>
    private static async Task CreateStoreAsync(string connectionString, bool explainMissingPrivilege, CancellationToken cancellationToken)
    {
        try
        {
            await CreateTableAsync(connectionString, cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.InvalidCatalogName)
        {
            var name = DatabaseName(connectionString);
            var server = new NpgsqlConnectionStringBuilder(connectionString) { Database = "postgres", Pooling = false };
            await using (var connection = new NpgsqlConnection(server.ConnectionString))
            {
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                await using var create = new NpgsqlCommand($"CREATE DATABASE \"{name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"", connection);
                try
                {
                    await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (PostgresException exists) when (exists.SqlState is PostgresErrorCodes.DuplicateDatabase or PostgresErrorCodes.UniqueViolation)
                {
                    // Created by a concurrent first use.
                }
                catch (PostgresException denied) when (explainMissingPrivilege && denied.SqlState == PostgresErrorCodes.InsufficientPrivilege)
                {
                    throw new InvalidOperationException(
                        $"The personal-data key database {name} does not exist and the migration's role may not create it: it needs the CREATEDB privilege, or create the database first and grant the role CREATE on its public schema.",
                        denied);
                }
            }

            await CreateTableAsync(connectionString, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>The database a connection string names.</summary>
    private static string DatabaseName(string connectionString) =>
        new NpgsqlConnectionStringBuilder(connectionString).Database
            ?? throw new InvalidOperationException("The key store's connection string names no database.");

    private static async Task CreateTableAsync(string connectionString, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await MigrateAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }
}
