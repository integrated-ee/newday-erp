// stub for tests (#84): the records and constants are complete, no behaviour is.
#pragma warning disable CA1822, CS9113 // the stubs use neither their instance nor their parameters
using NewDay.Kernel;

namespace NewDay.Modules.EInvoicing;

/// <summary>An event of the send subscriber that waits for its next try (spec e-invoice-channel-seams, decision 11).</summary>
/// <param name="Tenant">The tenant.</param>
/// <param name="Stream">The event's stream.</param>
/// <param name="Version">The event's version in its stream.</param>
/// <param name="FirstFailureAt">When it failed first; the 24 hours count from here.</param>
/// <param name="NextAt">When it is due again.</param>
/// <param name="Failures">How many tries failed.</param>
/// <param name="LastError">Why the last try failed.</param>
public sealed record EInvoiceWaiting(TenantId Tenant, StreamId Stream, long Version, DateTimeOffset FirstFailureAt, DateTimeOffset NextAt, int Failures, string LastError);

/// <summary>The waiting sends (table <c>e_invoicing.send_wait</c>).</summary>
public interface IEInvoiceWaitStore
{
    /// <summary>The tenant's waiting events, the earliest <see cref="EInvoiceWaiting.NextAt"/> first.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<IReadOnlyList<EInvoiceWaiting>> ListAsync(TenantId tenant, CancellationToken cancellationToken = default);

    /// <summary>Adds or changes a row; an existing row keeps its <see cref="EInvoiceWaiting.FirstFailureAt"/>.</summary>
    /// <param name="row">The row.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    Task SaveAsync(EInvoiceWaiting row, CancellationToken cancellationToken = default);

    /// <summary>Removes a row, if it is there.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="stream">The event's stream.</param>
    /// <param name="version">The event's version.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    Task RemoveAsync(TenantId tenant, StreamId stream, long version, CancellationToken cancellationToken = default);
}

/// <summary>The waiting sends in memory.</summary>
public sealed class InMemoryEInvoiceWaitStore : IEInvoiceWaitStore
{
    /// <inheritdoc />
    public Task<IReadOnlyList<EInvoiceWaiting>> ListAsync(TenantId tenant, CancellationToken cancellationToken = default) => throw new NotImplementedException(); // stub for tests (#84)

    /// <inheritdoc />
    public Task SaveAsync(EInvoiceWaiting row, CancellationToken cancellationToken = default) => throw new NotImplementedException(); // stub for tests (#84)

    /// <inheritdoc />
    public Task RemoveAsync(TenantId tenant, StreamId stream, long version, CancellationToken cancellationToken = default) => throw new NotImplementedException(); // stub for tests (#84)
}

/// <summary>The pause after an unreachable answer, per channel code, in memory, shared by the workers of one server process.</summary>
/// <param name="time">The clock.</param>
public sealed class EInvoiceCallPause(TimeProvider time)
{
    /// <summary>Starts a pause of <see cref="EInvoiceDeliveries.CallPause"/> for the channel, from now.</summary>
    /// <param name="channel">The channel's code.</param>
    public void Start(string channel) => throw new NotImplementedException(); // stub for tests (#84)

    /// <summary>Whether the channel must not be called now.</summary>
    /// <param name="channel">The channel's code.</param>
    public bool IsOn(string channel) => throw new NotImplementedException(); // stub for tests (#84)
}

/// <summary>
/// The send subscriber's deliveries and the rounds through what waits (spec e-invoice-channel-seams, decisions 10 to 13):
/// an event that cannot be sent now gets a row and the log moves on.
/// </summary>
/// <param name="worker">The worker that sends.</param>
/// <param name="log">The log the waiting events are read from.</param>
/// <param name="tenant">The tenant.</param>
/// <param name="waiting">The waiting sends.</param>
/// <param name="retries">Counts the failures that are not "unreachable".</param>
/// <param name="time">The clock.</param>
public sealed class EInvoiceDeliveries(EInvoiceOutboundWorker worker, IStreamLog log, TenantId tenant, IEInvoiceWaitStore waiting, EInvoiceRetries retries, TimeProvider time)
{
    /// <summary>How long an event waits after its first failure before it is given up.</summary>
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromHours(24);

    /// <summary>How long a channel is not called after an unreachable answer.</summary>
    public static readonly TimeSpan CallPause = TimeSpan.FromMinutes(1);

    /// <summary>The pause after a number of failures: 1, 2, 4, 8 and then 15 minutes.</summary>
    /// <param name="failures">How many tries failed, from 1.</param>
    public static TimeSpan Pause(int failures) => throw new NotImplementedException(); // stub for tests (#84)

    /// <summary>Handles an event from the log. A failure that is not "unreachable" is thrown on, as <see cref="EInvoiceRetries"/> does.</summary>
    /// <param name="recorded">The event.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    public Task<EInvoiceOutcome> HandleAsync(RecordedEvent recorded, CancellationToken cancellationToken = default) => throw new NotImplementedException(); // stub for tests (#84)

    /// <summary>One round through the rows that are due, the longest due first.</summary>
    /// <param name="cancellationToken">Cancels the work.</param>
    public Task<IReadOnlyList<EInvoiceOutcome>> RetryDueAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException(); // stub for tests (#84)
}
