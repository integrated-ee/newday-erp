// stub for tests (#84)
#pragma warning disable CA1822, CS9113 // the stubs use neither their instance nor their parameters
using NewDay.Kernel;
using Npgsql;

namespace NewDay.Modules.EInvoicing;

/// <summary>The waiting sends in PostgreSQL (table <c>e_invoicing.send_wait</c>).</summary>
/// <param name="dataSource">The server's database.</param>
public sealed class PostgresEInvoiceWaitStore(NpgsqlDataSource dataSource) : IEInvoiceWaitStore
{
    /// <inheritdoc />
    public Task<IReadOnlyList<EInvoiceWaiting>> ListAsync(TenantId tenant, CancellationToken cancellationToken = default) => throw new NotImplementedException(); // stub for tests (#84)

    /// <inheritdoc />
    public Task SaveAsync(EInvoiceWaiting row, CancellationToken cancellationToken = default) => throw new NotImplementedException(); // stub for tests (#84)

    /// <inheritdoc />
    public Task RemoveAsync(TenantId tenant, StreamId stream, long version, CancellationToken cancellationToken = default) => throw new NotImplementedException(); // stub for tests (#84)
}

/// <summary>The register copies in PostgreSQL (tables <c>e_invoicing.receiver</c> and <c>e_invoicing.receiver_sync</c>).</summary>
/// <param name="dataSource">The server's database.</param>
public sealed class PostgresEInvoiceReceiverStore(NpgsqlDataSource dataSource) : IEInvoiceReceiverStore
{
    /// <inheritdoc />
    public Task<bool> ContainsAsync(string channel, string environment, string registrationNumber, CancellationToken cancellationToken = default) => throw new NotImplementedException(); // stub for tests (#84)

    /// <inheritdoc />
    public Task<EInvoiceRegisterStatus> StatusAsync(string channel, string environment, CancellationToken cancellationToken = default) => throw new NotImplementedException(); // stub for tests (#84)

    /// <inheritdoc />
    public Task ReplaceAsync(string channel, string environment, IReadOnlyCollection<string> registrationNumbers, DateTimeOffset at, CancellationToken cancellationToken = default) => throw new NotImplementedException(); // stub for tests (#84)

    /// <inheritdoc />
    public Task RecordFailureAsync(string channel, string environment, EInvoiceProblem error, DateTimeOffset at, CancellationToken cancellationToken = default) => throw new NotImplementedException(); // stub for tests (#84)

    /// <inheritdoc />
    public Task<IAsyncDisposable?> TryLockAsync(string channel, string environment, CancellationToken cancellationToken = default) => throw new NotImplementedException(); // stub for tests (#84)
}
