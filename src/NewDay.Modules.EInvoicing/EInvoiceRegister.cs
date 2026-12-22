// stub for tests (#84): the records are complete, no behaviour is.
#pragma warning disable CA1822, CS9113 // the stubs use neither their instance nor their parameters
namespace NewDay.Modules.EInvoicing;

/// <summary>Where a channel's register copy stands.</summary>
/// <param name="LastSuccessAt">When a sync last succeeded; null when none ever did.</param>
/// <param name="LastAttemptAt">When a sync last ended, well or not.</param>
/// <param name="Count">How many numbers the copy holds.</param>
/// <param name="ErrorCode">The last sync's error code; null when it succeeded.</param>
/// <param name="ErrorMessage">The last sync's error text; null when it succeeded.</param>
public sealed record EInvoiceRegisterStatus(DateTimeOffset? LastSuccessAt, DateTimeOffset? LastAttemptAt, int Count, string? ErrorCode, string? ErrorMessage);

/// <summary>The copies of the channels' receiver registers (tables <c>e_invoicing.receiver</c> and <c>receiver_sync</c>), once per server, without a tenant.</summary>
public interface IEInvoiceReceiverStore
{
    /// <summary>Whether the copy holds the number.</summary>
    /// <param name="channel">The channel's code.</param>
    /// <param name="environment">The channel's environment.</param>
    /// <param name="registrationNumber">The number.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<bool> ContainsAsync(string channel, string environment, string registrationNumber, CancellationToken cancellationToken = default);

    /// <summary>Where the copy stands.</summary>
    /// <param name="channel">The channel's code.</param>
    /// <param name="environment">The channel's environment.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<EInvoiceRegisterStatus> StatusAsync(string channel, string environment, CancellationToken cancellationToken = default);

    /// <summary>Replaces the copy in one transaction and records the success.</summary>
    /// <param name="channel">The channel's code.</param>
    /// <param name="environment">The channel's environment.</param>
    /// <param name="registrationNumbers">The whole new list.</param>
    /// <param name="at">When.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    Task ReplaceAsync(string channel, string environment, IReadOnlyCollection<string> registrationNumbers, DateTimeOffset at, CancellationToken cancellationToken = default);

    /// <summary>Records a failed sync; the copy and the last success stay.</summary>
    /// <param name="channel">The channel's code.</param>
    /// <param name="environment">The channel's environment.</param>
    /// <param name="error">Why it failed.</param>
    /// <param name="at">When.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    Task RecordFailureAsync(string channel, string environment, EInvoiceProblem error, DateTimeOffset at, CancellationToken cancellationToken = default);

    /// <summary>Takes the right to sync this register, or null when another instance holds it. Disposing gives it back.</summary>
    /// <param name="channel">The channel's code.</param>
    /// <param name="environment">The channel's environment.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<IAsyncDisposable?> TryLockAsync(string channel, string environment, CancellationToken cancellationToken = default);
}

/// <summary>The register copies in memory.</summary>
public sealed class InMemoryEInvoiceReceiverStore : IEInvoiceReceiverStore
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

/// <summary>How a sync ended.</summary>
public enum EInvoiceRegisterSyncKind
{
    /// <summary>The copy is the channel's list.</summary>
    Completed,

    /// <summary>The copy is unchanged; the error says why.</summary>
    Failed,

    /// <summary>Another instance is syncing; nothing was done.</summary>
    AlreadyRunning,
}

/// <summary>The result of a sync.</summary>
/// <param name="Kind">How it ended.</param>
/// <param name="Count">How many numbers the copy holds now.</param>
/// <param name="Error">Why it failed, or null.</param>
public sealed record EInvoiceRegisterSyncOutcome(EInvoiceRegisterSyncKind Kind, int Count, EInvoiceProblem? Error);

/// <summary>Fetches a channel's receiver list and replaces the copy with it, all or nothing (spec e-invoice-channel-seams, decisions 6 to 8).</summary>
/// <param name="store">The copies.</param>
/// <param name="time">The clock.</param>
/// <param name="smallestRegister">The value of <see cref="SmallestRegisterKey"/>: a list of at least this many numbers is accepted whatever the old size was.</param>
public sealed class EInvoiceRegisterSync(IEInvoiceReceiverStore store, TimeProvider time, int? smallestRegister = null)
{
    /// <summary>The server setting that accepts a list that really halved.</summary>
    public const string SmallestRegisterKey = "EInvoicing:SmallestRegister";

    /// <summary>Syncs one channel's register.</summary>
    /// <param name="channel">A channel that is also an <see cref="IEInvoiceReceiverRegister"/>.</param>
    /// <param name="cancellationToken">Cancels the sync.</param>
    public Task<EInvoiceRegisterSyncOutcome> RunAsync(IEInvoiceChannel channel, CancellationToken cancellationToken = default) => throw new NotImplementedException(); // stub for tests (#84)

    /// <summary>Whether a sync is due in this poll cycle.</summary>
    /// <param name="status">Where the copy stands.</param>
    /// <param name="now">The time of the cycle.</param>
    /// <param name="syncAt">The daily time, in UTC (<c>EInvoicing:RegisterSyncAt</c>).</param>
    public static bool IsDue(EInvoiceRegisterStatus status, DateTimeOffset now, TimeOnly syncAt) => throw new NotImplementedException(); // stub for tests (#84)
}
