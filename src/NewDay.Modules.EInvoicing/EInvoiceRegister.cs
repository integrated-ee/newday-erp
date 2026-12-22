using System.Globalization;
using Microsoft.Extensions.Logging;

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
    private static readonly EInvoiceRegisterStatus NeverSynced = new(null, null, 0, null, null);

    private readonly Lock _gate = new();
    private readonly Dictionary<(string Channel, string Environment), (HashSet<string> Numbers, EInvoiceRegisterStatus Status)> _copies = [];
    private readonly HashSet<(string Channel, string Environment)> _syncing = [];

    /// <inheritdoc />
    public Task<bool> ContainsAsync(string channel, string environment, string registrationNumber, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult(_copies.TryGetValue((channel, environment), out var copy) && copy.Numbers.Contains(registrationNumber));
        }
    }

    /// <inheritdoc />
    public Task<EInvoiceRegisterStatus> StatusAsync(string channel, string environment, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult(_copies.TryGetValue((channel, environment), out var copy) ? copy.Status : NeverSynced);
        }
    }

    /// <inheritdoc />
    public Task ReplaceAsync(string channel, string environment, IReadOnlyCollection<string> registrationNumbers, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        var numbers = new HashSet<string>(registrationNumbers, StringComparer.Ordinal);
        lock (_gate)
        {
            _copies[(channel, environment)] = (numbers, new EInvoiceRegisterStatus(at, at, numbers.Count, null, null));
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task RecordFailureAsync(string channel, string environment, EInvoiceProblem error, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(error);
        lock (_gate)
        {
            var (numbers, status) = _copies.TryGetValue((channel, environment), out var copy) ? copy : ([], NeverSynced);
            _copies[(channel, environment)] = (numbers, status with { LastAttemptAt = at, ErrorCode = error.Code, ErrorMessage = error.Message });
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<IAsyncDisposable?> TryLockAsync(string channel, string environment, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult<IAsyncDisposable?>(_syncing.Add((channel, environment)) ? new Held(this, (channel, environment)) : null);
        }
    }

    /// <summary>The right to sync one register, given back once.</summary>
    private sealed class Held(InMemoryEInvoiceReceiverStore store, (string Channel, string Environment) key) : IAsyncDisposable
    {
        private bool _released;

        public ValueTask DisposeAsync()
        {
            lock (store._gate)
            {
                if (!_released)
                {
                    _released = true;
                    store._syncing.Remove(key);
                }
            }

            return ValueTask.CompletedTask;
        }
    }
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

/// <summary>
/// Fetches a channel's receiver list and replaces the copy with it, all or nothing (spec e-invoice-channel-seams, decisions 6
/// to 8). Whatever goes wrong while listing is recorded as a failed sync and leaves the copy as it was; a failure of our own
/// database is thrown on.
/// </summary>
/// <param name="store">The copies.</param>
/// <param name="time">The clock.</param>
/// <param name="smallestRegister">The value of <see cref="SmallestRegisterKey"/>: a list of at least this many numbers is accepted whatever the old size was. An empty list never is.</param>
public sealed class EInvoiceRegisterSync(IEInvoiceReceiverStore store, TimeProvider time, int? smallestRegister = null)
{
    /// <summary>The server setting that accepts a list that really halved.</summary>
    public const string SmallestRegisterKey = "EInvoicing:SmallestRegister";

    /// <summary>From how many numbers on a copy is not replaced by less than half of it.</summary>
    private const int LargeCopy = 1_000;

    /// <summary>How long after a failed sync the next one is due, once one succeeded.</summary>
    private static readonly TimeSpan RetryAfter = TimeSpan.FromHours(1);

    /// <summary>Where an unexpected failure is logged with all it says; the status keeps only its type.</summary>
    internal ILogger? Logger { get; init; }

    /// <summary>Syncs one channel's register.</summary>
    /// <param name="channel">A channel that is also an <see cref="IEInvoiceReceiverRegister"/>.</param>
    /// <param name="cancellationToken">Cancels the sync.</param>
    public async Task<EInvoiceRegisterSyncOutcome> RunAsync(IEInvoiceChannel channel, CancellationToken cancellationToken = default) =>
        (await RunAsync(channel, null, cancellationToken).ConfigureAwait(false))!;

    /// <summary>
    /// Syncs one channel's register if that is due; null when it is not. It is asked again once the right to sync is held, so
    /// an instance whose cycle comes just after another one's sync does not fetch the list a second time.
    /// </summary>
    /// <param name="channel">A channel that is also an <see cref="IEInvoiceReceiverRegister"/>.</param>
    /// <param name="syncAt">The daily time, in UTC.</param>
    /// <param name="cancellationToken">Cancels the sync.</param>
    internal async Task<EInvoiceRegisterSyncOutcome?> RunIfDueAsync(IEInvoiceChannel channel, TimeOnly syncAt, CancellationToken cancellationToken) =>
        IsDue(await store.StatusAsync(channel.Code, channel.Environment, cancellationToken).ConfigureAwait(false), time.GetUtcNow(), syncAt)
            ? await RunAsync(channel, syncAt, cancellationToken).ConfigureAwait(false)
            : null;

    /// <summary>Whether a sync is due in this poll cycle.</summary>
    /// <param name="status">Where the copy stands.</param>
    /// <param name="now">The time of the cycle.</param>
    /// <param name="syncAt">The daily time, in UTC (<c>EInvoicing:RegisterSyncAt</c>).</param>
    public static bool IsDue(EInvoiceRegisterStatus status, DateTimeOffset now, TimeOnly syncAt)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (status.LastSuccessAt is not { } success)
        {
            return true;
        }

        var utc = now.ToUniversalTime();
        var daily = new DateTimeOffset(DateOnly.FromDateTime(utc.DateTime).ToDateTime(syncAt), TimeSpan.Zero);
        if (daily > utc)
        {
            daily = daily.AddDays(-1);
        }

        return success < daily && (status.ErrorCode is null || status.LastAttemptAt is not { } failed || utc - failed >= RetryAfter);
    }

    /// <summary>A registration number as the copy holds it: without spaces, invisible characters and anything a database could not store.</summary>
    /// <param name="number">The number as the channel gives it.</param>
    internal static string Number(string? number) =>
        number is null ? "" : number.Any(IsBlank) ? string.Concat(number.Where(c => !IsBlank(c))) : number;

    private static bool IsBlank(char c) => char.IsWhiteSpace(c) || char.IsControl(c) || char.IsSurrogate(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format;

    private async Task<EInvoiceRegisterSyncOutcome?> RunAsync(IEInvoiceChannel channel, TimeOnly? onlyIfDueAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(channel);
        if (channel is not IEInvoiceReceiverRegister register)
        {
            throw new ArgumentException($"The e-invoice channel '{channel.Code}' has no receiver register.", nameof(channel));
        }

        var (code, environment) = (channel.Code, channel.Environment);
        if (await store.TryLockAsync(code, environment, cancellationToken).ConfigureAwait(false) is not { } held)
        {
            var kept = await store.StatusAsync(code, environment, cancellationToken).ConfigureAwait(false);
            return new EInvoiceRegisterSyncOutcome(EInvoiceRegisterSyncKind.AlreadyRunning, kept.Count, null);
        }

        await using (held.ConfigureAwait(false))
        {
            var copy = await store.StatusAsync(code, environment, cancellationToken).ConfigureAwait(false);
            if (onlyIfDueAt is { } syncAt && !IsDue(copy, time.GetUtcNow(), syncAt))
            {
                return null;
            }

            var (numbers, problem) = await ListAsync(channel, register, copy.Count, cancellationToken).ConfigureAwait(false);
            if (problem is not null)
            {
                await store.RecordFailureAsync(code, environment, problem, time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
                return new EInvoiceRegisterSyncOutcome(EInvoiceRegisterSyncKind.Failed, copy.Count, problem);
            }

            await store.ReplaceAsync(code, environment, numbers, time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            return new EInvoiceRegisterSyncOutcome(EInvoiceRegisterSyncKind.Completed, numbers.Count, null);
        }
    }

    /// <summary>The channel's list, each number once, or why it is not to be believed.</summary>
    private async Task<(IReadOnlyCollection<string> Numbers, EInvoiceProblem? Problem)> ListAsync(IEInvoiceChannel channel, IEInvoiceReceiverRegister register, int copy, CancellationToken cancellationToken)
    {
        HashSet<string> numbers;
        try
        {
            var listed = await register.ListReceiversAsync(cancellationToken).ConfigureAwait(false);
            numbers = listed.Select(Number).Where(n => n.Length > 0).ToHashSet(StringComparer.Ordinal);
        }
        catch (EInvoiceChannelUnavailableException e)
        {
            return ([], new EInvoiceProblem(EInvoiceErrors.ChannelUnavailable, EInvoiceCause.Of(e)));
        }
        catch (EInvoiceChannelRefusedException e)
        {
            return ([], new EInvoiceProblem(e.Problem.Code, EInvoiceCause.Of(e)));
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            if (Logger is { } logger)
            {
                EInvoiceWorkerLog.RegisterUnreadable(logger, channel.Code, channel.Environment, e);
            }

            return ([], new EInvoiceProblem(EInvoiceErrors.ChannelRejected, $"The receiver list could not be read ({EInvoiceCause.Of(e)})."));
        }

        if (numbers.Count == 0)
        {
            return ([], new EInvoiceProblem(EInvoiceErrors.RegisterEmpty, EInvoiceTexts.RegisterEmpty));
        }

        var halved = copy >= LargeCopy && numbers.Count * 2 < copy;
        var accepted = smallestRegister is { } smallest && numbers.Count >= smallest;
        return halved && !accepted
            ? ([], new EInvoiceProblem(EInvoiceErrors.RegisterIncomplete, EInvoiceTexts.RegisterIncomplete))
            : (numbers, null);
    }
}
