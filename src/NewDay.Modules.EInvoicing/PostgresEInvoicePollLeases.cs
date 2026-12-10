using NewDay.Host.EInvoicing;
using NewDay.Kernel;
using Npgsql;
using NpgsqlTypes;

namespace NewDay.Modules.EInvoicing;

/// <summary>
/// The e-invoicing poll leases in PostgreSQL (spec N93–N94, N98–N101, N114, N118, #290, #307, open questions 36–37, 46):
/// one row per tenant, company and lease kind in <see cref="EInvoicePollLeaseSchema.Table"/>, a table of the host's own schema created by
/// <c>NewDayDatabase.MigrateAsync</c> (no kernel migration). Every server instance uses its own data source over the
/// same database, so one instance polls a company at a time and the 2-minute limit holds across instances. Every time
/// is the database's (<c>clock_timestamp()</c>), never an instance's, so skewed instance clocks can neither overlap
/// leases nor poll within the interval. Lives with the hosted worker in the e-invoicing module, which references the
/// host (#287).
/// </summary>
public sealed class PostgresEInvoicePollLeases : IEInvoicePollLeases
{
    // "Now" is the database's clock; the test seam passes a time in $now instead (null in production).
    private const string Now = "COALESCE(@now, clock_timestamp())";

    // One statement takes the lease: a new row, or the existing one when no unexpired lease holds it and its last poll
    // began at least the minimum interval ago. ON CONFLICT waits for a concurrent insert or update of the same row, so
    // of instances asking at once exactly one gets a row back.
    private const string Begin = $"""
        INSERT INTO {EInvoicePollLeaseSchema.Table} AS l (tenant, company, kind, holder, token, started, expires)
        SELECT @tenant, @company, @kind, @holder, @token, t.now, t.now + @lease FROM (SELECT {Now} AS now) AS t
        ON CONFLICT (tenant, company, kind) DO UPDATE
            SET holder = EXCLUDED.holder, token = EXCLUDED.token, started = EXCLUDED.started, expires = EXCLUDED.expires
            WHERE (l.token IS NULL OR l.expires <= EXCLUDED.started) AND l.started <= EXCLUDED.started - @interval
        RETURNING token, started, expires
        """;

    private const string Current = $"SELECT token IS NOT NULL AND expires > {Now} FROM {EInvoicePollLeaseSchema.Table} WHERE tenant = @tenant AND company = @company AND kind = @kind";

    private const string Renew = $"""
        UPDATE {EInvoicePollLeaseSchema.Table} SET expires = {Now} + @lease
        WHERE tenant = @tenant AND company = @company AND kind = @kind AND token = @token
        RETURNING started, expires
        """;

    private const string End = $"UPDATE {EInvoicePollLeaseSchema.Table} SET token = NULL, expires = NULL WHERE tenant = @tenant AND company = @company AND kind = @kind AND token = @token";

    private readonly NpgsqlDataSource _dataSource;
    private readonly TimeProvider? _databaseClock;

    /// <summary>Creates the store; leases and the throttle use the database's clock.</summary>
    /// <param name="dataSource">The tenant database; the table must exist (<c>NewDayDatabase.MigrateAsync</c>).</param>
    public PostgresEInvoicePollLeases(NpgsqlDataSource dataSource)
    {
        _dataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
    }

    /// <summary>
    /// Test seam (spec N98, open question 36): a store whose "database clock" is <paramref name="databaseClock"/> instead
    /// of the database's <c>now()</c>, so tests can move it. Production uses <see cref="PostgresEInvoicePollLeases(NpgsqlDataSource)"/>.
    /// Either way the caller's <c>now</c> is ignored: leases and the throttle never depend on an instance's clock.
    /// </summary>
    /// <param name="dataSource">The tenant database.</param>
    /// <param name="databaseClock">Stands in for the database's clock.</param>
    public PostgresEInvoicePollLeases(NpgsqlDataSource dataSource, TimeProvider databaseClock)
        : this(dataSource)
    {
        _databaseClock = databaseClock ?? throw new ArgumentNullException(nameof(databaseClock));
    }

    /// <inheritdoc/>
    /// <remarks>The caller's <paramref name="now"/> is ignored: the database's clock decides.</remarks>
    public Task<EInvoicePollGrant> TryBeginAsync(
        TenantId tenant,
        CompanyId company,
        string holder,
        DateTimeOffset now,
        TimeSpan minimumInterval,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken = default) =>
        TryBeginAsync(EInvoiceLeaseKind.Inbound, tenant, company, holder, now, minimumInterval, leaseDuration, cancellationToken);

    /// <inheritdoc/>
    /// <remarks>The caller's <paramref name="now"/> is ignored: the database's clock decides.</remarks>
    public async Task<EInvoicePollGrant> TryBeginAsync(
        EInvoiceLeaseKind kind,
        TenantId tenant,
        CompanyId company,
        string holder,
        DateTimeOffset now,
        TimeSpan minimumInterval,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(holder);
        var token = Guid.NewGuid();
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (var begin = Command(Begin, connection, tenant, company, kind))
        {
            begin.Parameters.AddWithValue("holder", holder);
            begin.Parameters.AddWithValue("token", token);
            begin.Parameters.AddWithValue("lease", leaseDuration);
            begin.Parameters.AddWithValue("interval", minimumInterval);
            await using var granted = await begin.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await granted.ReadAsync(cancellationToken).ConfigureAwait(false) && granted.GetGuid(0) == token)
            {
                var lease = new EInvoicePollLease(tenant, company, holder, token, granted.GetFieldValue<DateTimeOffset>(1), granted.GetFieldValue<DateTimeOffset>(2)) { Kind = kind };
                return new EInvoicePollGrant(EInvoicePollDecision.Granted, lease);
            }
        }

        // Refused: say why. This second read is not atomic with the refusal above: between them the holder may end its
        // lease (we then answer Throttled, which is still true: its poll began less than the interval ago) or another
        // instance may be granted (we answer Leased). Either answer refuses, and only the grant itself must be atomic.
        await using var current = Command(Current, connection, tenant, company, kind);
        var leased = await current.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is true;
        return new EInvoicePollGrant(leased ? EInvoicePollDecision.Leased : EInvoicePollDecision.Throttled, null);
    }

    /// <inheritdoc/>
    /// <remarks>The caller's <paramref name="now"/> is ignored: the lease runs from the database's time.</remarks>
    public async Task<EInvoicePollLease?> RenewAsync(EInvoicePollLease lease, DateTimeOffset now, TimeSpan leaseDuration, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lease);
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var renew = Command(Renew, connection, lease.Tenant, lease.Company, lease.Kind);
        renew.Parameters.AddWithValue("token", lease.Token);
        renew.Parameters.AddWithValue("lease", leaseDuration);
        await using var reader = await renew.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? lease with { Started = reader.GetFieldValue<DateTimeOffset>(0), Expires = reader.GetFieldValue<DateTimeOffset>(1) }
            : null;
    }

    /// <inheritdoc/>
    public async Task EndAsync(EInvoicePollLease lease, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lease);
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var end = Command(End, connection, lease.Tenant, lease.Company, lease.Kind);
        end.Parameters.AddWithValue("token", lease.Token);
        await end.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A command with the tenant, the company, the lease kind and the clock (null for the database's own).</summary>
    private NpgsqlCommand Command(string sql, NpgsqlConnection connection, TenantId tenant, CompanyId company, EInvoiceLeaseKind kind)
    {
        var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("tenant", tenant.Value);
        command.Parameters.AddWithValue("company", company.Value);
        command.Parameters.AddWithValue("kind", KindCode(kind));
        command.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz)
        {
            Value = _databaseClock is { } clock ? clock.GetUtcNow().ToUniversalTime() : DBNull.Value,
        });
        return command;
    }

    /// <summary>The kind as stored in the table's <c>kind</c> column (rows from before #307 are <see cref="EInvoicePollLeaseSchema.InboundKind"/>).</summary>
    private static string KindCode(EInvoiceLeaseKind kind) => kind switch
    {
        EInvoiceLeaseKind.Inbound => EInvoicePollLeaseSchema.InboundKind,
        EInvoiceLeaseKind.DeliveryStatus => EInvoicePollLeaseSchema.DeliveryStatusKind,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown e-invoice lease kind."),
    };
}
