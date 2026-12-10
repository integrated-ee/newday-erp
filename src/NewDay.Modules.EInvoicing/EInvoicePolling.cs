using NewDay.Kernel;

namespace NewDay.Modules.EInvoicing;

/// <summary>What <c>IEInvoicePollLeases.TryBeginAsync</c> decided.</summary>
public enum EInvoicePollDecision
{
    /// <summary>The poll may begin; the lease is held and the start recorded.</summary>
    Granted,

    /// <summary>The company's last poll began less than the minimum interval ago (on any instance).</summary>
    Throttled,

    /// <summary>Another unexpired lease exists: an instance is polling the company now.</summary>
    Leased,
}

/// <summary>
/// What a lease is for (spec N112–N119, open question 46, #307): each kind has its own lease and its own throttle per
/// tenant and company, so a delivery-status refresh neither blocks nor throttles an inbound poll of the same company.
/// </summary>
public enum EInvoiceLeaseKind
{
    /// <summary>Polling the channel for received e-invoices (<see cref="EInvoiceInboundWorker.PollAsync"/>).</summary>
    Inbound,

    /// <summary>Asking the channel about sent attempts (<see cref="EInvoiceOutboundWorker.RefreshStatusesAsync"/>).</summary>
    DeliveryStatus,
}

/// <summary>A held poll lease of one tenant's company (spec N89–N94, open question 36).</summary>
/// <param name="Tenant">The tenant.</param>
/// <param name="Company">The company.</param>
/// <param name="Holder">The instance holding it (for diagnostics).</param>
/// <param name="Token">Identifies this grant; only it releases the lease.</param>
/// <param name="Started">When the poll began (the throttle counts from here).</param>
/// <param name="Expires">When another instance may take the lease over.</param>
public sealed record EInvoicePollLease(TenantId Tenant, CompanyId Company, string Holder, Guid Token, DateTimeOffset Started, DateTimeOffset Expires)
{
    /// <summary>What the lease is for (spec N114, #307); <see cref="EInvoiceLeaseKind.Inbound"/> unless granted for another kind.</summary>
    public EInvoiceLeaseKind Kind { get; init; } = EInvoiceLeaseKind.Inbound;
}

/// <summary>The answer to a request to begin a poll.</summary>
/// <param name="Decision">Granted, throttled or leased.</param>
/// <param name="Lease">The lease when granted; null otherwise.</param>
public sealed record EInvoicePollGrant(EInvoicePollDecision Decision, EInvoicePollLease? Lease);

/// <summary>
/// Poll leases shared by every server instance (#290): one poll of a company at a time, and never two starts within
/// the minimum interval, whichever instance polls. The in-memory store serves one process and tests; the server uses
/// a PostgreSQL table.
/// </summary>
public interface IEInvoicePollLeases
{
    /// <summary>
    /// Takes the company's poll lease when no other unexpired lease exists (else <see cref="EInvoicePollDecision.Leased"/>)
    /// and the last poll began at least <paramref name="minimumInterval"/> before <paramref name="now"/> (else
    /// <see cref="EInvoicePollDecision.Throttled"/>); then records <paramref name="now"/> as the last start. Atomic
    /// across instances.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="holder">The instance asking.</param>
    /// <param name="now">The time now, from the caller's clock.</param>
    /// <param name="minimumInterval">The shortest time between two poll starts.</param>
    /// <param name="leaseDuration">How long the lease lasts unless ended.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<EInvoicePollGrant> TryBeginAsync(
        TenantId tenant,
        CompanyId company,
        string holder,
        DateTimeOffset now,
        TimeSpan minimumInterval,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Like <see cref="TryBeginAsync(TenantId, CompanyId, string, DateTimeOffset, TimeSpan, TimeSpan, CancellationToken)"/>
    /// for a lease of <paramref name="kind"/> (spec N114, #307): each kind of a tenant's company has its own lease and its
    /// own last start, so holding, ending or renewing one leaves the others untouched. The overload without a kind is
    /// <see cref="EInvoiceLeaseKind.Inbound"/>. The granted lease carries <paramref name="kind"/>, and
    /// <see cref="EndAsync"/> and <see cref="RenewAsync"/> act on that kind only.
    /// </summary>
    /// <param name="kind">What the lease is for.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="holder">The instance asking.</param>
    /// <param name="now">The time now, from the caller's clock; the PostgreSQL store uses the database's clock instead.</param>
    /// <param name="minimumInterval">The shortest time between two starts of this kind.</param>
    /// <param name="leaseDuration">How long the lease lasts unless ended or renewed.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<EInvoicePollGrant> TryBeginAsync(
        EInvoiceLeaseKind kind,
        TenantId tenant,
        CompanyId company,
        string holder,
        DateTimeOffset now,
        TimeSpan minimumInterval,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken = default);

    /// <summary>Releases the lease if it is still this grant's (same token); the last start is kept.</summary>
    /// <param name="lease">The lease granted.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task EndAsync(EInvoicePollLease lease, CancellationToken cancellationToken = default);

    /// <summary>
    /// Keeps a long poll's lease (spec N100–N101, open question 36): while the lease is still this grant's (same token,
    /// not ended and not taken over), its expiry becomes <paramref name="now"/> plus <paramref name="leaseDuration"/>.
    /// The inbound worker renews before recording each message.
    /// </summary>
    /// <param name="lease">The lease granted (or last renewed).</param>
    /// <param name="now">The time now, from the caller's clock; the PostgreSQL store uses the database's clock instead.</param>
    /// <param name="leaseDuration">How long the renewed lease lasts.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The renewed lease, or null when the lease was lost; the poll then stops.</returns>
    Task<EInvoicePollLease?> RenewAsync(EInvoicePollLease lease, DateTimeOffset now, TimeSpan leaseDuration, CancellationToken cancellationToken = default);
}

/// <summary>Poll leases in memory: shared by the workers of one process (and by tests that model several instances).</summary>
public sealed class InMemoryEInvoicePollLeases : IEInvoicePollLeases
{
    private readonly Lock _gate = new();
    private readonly Dictionary<(TenantId Tenant, CompanyId Company, EInvoiceLeaseKind Kind), Row> _rows = [];

    /// <inheritdoc/>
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
    public Task<EInvoicePollGrant> TryBeginAsync(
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
        var key = (tenant, company, kind);
        lock (_gate)
        {
            if (_rows.TryGetValue(key, out var row))
            {
                if (row.Lease is { } held && held.Expires > now)
                {
                    return Task.FromResult(new EInvoicePollGrant(EInvoicePollDecision.Leased, null));
                }

                if (now - row.Started < minimumInterval)
                {
                    return Task.FromResult(new EInvoicePollGrant(EInvoicePollDecision.Throttled, null));
                }
            }

            var lease = new EInvoicePollLease(tenant, company, holder, Guid.NewGuid(), now, now + leaseDuration) { Kind = kind };
            _rows[key] = new Row(now, lease);
            return Task.FromResult(new EInvoicePollGrant(EInvoicePollDecision.Granted, lease));
        }
    }

    /// <inheritdoc/>
    public Task EndAsync(EInvoicePollLease lease, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lease);
        var key = (lease.Tenant, lease.Company, lease.Kind);
        lock (_gate)
        {
            if (_rows.TryGetValue(key, out var row) && row.Lease?.Token == lease.Token)
            {
                _rows[key] = row with { Lease = null };
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task<EInvoicePollLease?> RenewAsync(EInvoicePollLease lease, DateTimeOffset now, TimeSpan leaseDuration, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lease);
        var key = (lease.Tenant, lease.Company, lease.Kind);
        lock (_gate)
        {
            if (!_rows.TryGetValue(key, out var row) || row.Lease?.Token != lease.Token)
            {
                return Task.FromResult<EInvoicePollLease?>(null);
            }

            var renewed = row.Lease with { Expires = now + leaseDuration };
            _rows[key] = row with { Lease = renewed };
            return Task.FromResult<EInvoicePollLease?>(renewed);
        }
    }

    /// <summary>A company's last start of one kind and its lease while that runs.</summary>
    private sealed record Row(DateTimeOffset Started, EInvoicePollLease? Lease);
}
