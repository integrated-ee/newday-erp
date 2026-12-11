using Npgsql;

namespace NewDay.Kernel.Postgres;

/// <summary>
/// Seals and opens the personal data of one tenant database (spec personal-data decisions 3 and 4) with the keys of its
/// key store. A database holds one tenant: the tenant is the one its erasure log head or its first plan names, learned
/// once; a database without either holds no sealed data.
/// </summary>
internal sealed class PersonalDataProtector
{
    private const string TenantQuery = """
        SELECT tenant FROM (
            SELECT tenant, 0 AS o FROM erasure_log_head
            UNION ALL
            (SELECT tenant, 1 AS o FROM plan_log ORDER BY committed_at LIMIT 1)) t
        ORDER BY o LIMIT 1
        """;

    private readonly NpgsqlDataSource _db;
    private TenantId? _tenant;

    public PersonalDataProtector(NpgsqlDataSource db, IPersonalDataKeyStore keys)
    {
        _db = db;
        Keys = keys;
    }

    /// <summary>The key store.</summary>
    public IPersonalDataKeyStore Keys { get; }

    /// <summary>Records the tenant (from a commit's context).</summary>
    public void Know(TenantId tenant) => _tenant ??= tenant;

    /// <summary>A keyring for one operation; the tenant is resolved when the first key is needed.</summary>
    /// <param name="tenant">The tenant when the caller knows it.</param>
    public PersonalDataKeyring Keyring(TenantId? tenant = null)
    {
        if (tenant is { } known)
        {
            Know(known);
            return new PersonalDataKeyring(Keys, () => known, _ => ValueTask.FromResult(known));
        }

        return new PersonalDataKeyring(Keys, Tenant, TenantAsync);
    }

    /// <summary>The database's tenant.</summary>
    /// <exception cref="InvalidOperationException">The database has sealed data but names no tenant.</exception>
    public TenantId Tenant()
    {
        if (_tenant is { } tenant)
        {
            return tenant;
        }

        using var connection = _db.OpenConnection();
        using var command = new NpgsqlCommand(TenantQuery, connection);
        var found = command.ExecuteScalar() as Guid?
            ?? throw new InvalidOperationException("The database holds sealed personal data but no plan names its tenant.");
        _tenant = new TenantId(found);
        return _tenant.Value;
    }

    /// <summary>The database's tenant, read without blocking.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="InvalidOperationException">The database has sealed data but names no tenant.</exception>
    public async ValueTask<TenantId> TenantAsync(CancellationToken cancellationToken)
    {
        if (_tenant is { } tenant)
        {
            return tenant;
        }

        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(TenantQuery, connection);
        var found = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as Guid?
            ?? throw new InvalidOperationException("The database holds sealed personal data but no plan names its tenant.");
        _tenant = new TenantId(found);
        return _tenant.Value;
    }

    /// <summary>
    /// The default key store of a data source: the database <c>{tenant database}_keys</c>, signed in as the data source
    /// is. It follows the migration setting of whoever opens it (docs/specs/migration-off.md decision 7, #666): with
    /// <paramref name="createOnFirstUse"/> off it only checks that the key database and its table exist.
    /// </summary>
    /// <param name="dataSource">The tenant database.</param>
    /// <param name="createOnFirstUse">Whether the first use may create the key database and its table.</param>
    public static IPersonalDataKeyStore DefaultKeys(NpgsqlDataSource dataSource, bool createOnFirstUse) =>
        PostgresPersonalDataKeyStore.Open(PostgresPersonalDataKeyStore.DefaultConnectionStringOf(dataSource), createOnFirstUse);
}
