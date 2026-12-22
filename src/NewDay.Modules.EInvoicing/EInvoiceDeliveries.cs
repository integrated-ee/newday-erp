using System.Collections.Concurrent;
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
/// <param name="Environment">The environment of the channel the row was made for (<see cref="EInvoiceEnvironments"/>).</param>
public sealed record EInvoiceWaiting(TenantId Tenant, StreamId Stream, long Version, DateTimeOffset FirstFailureAt, DateTimeOffset NextAt, int Failures, string LastError, string Environment = EInvoiceEnvironments.Local);

/// <summary>The waiting sends (table <c>e_invoicing.send_wait</c>).</summary>
public interface IEInvoiceWaitStore
{
    /// <summary>The tenant's waiting events, the earliest <see cref="EInvoiceWaiting.NextAt"/> first.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<IReadOnlyList<EInvoiceWaiting>> ListAsync(TenantId tenant, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds a row for an event that has none. A row that is there stays as it is, its failures and its next try included: the
    /// log delivered the event again, which is no try of its own (a crash between the row and the log's cursor).
    /// </summary>
    /// <param name="row">The row.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    Task AddAsync(EInvoiceWaiting row, CancellationToken cancellationToken = default);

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
    private readonly ConcurrentDictionary<(TenantId Tenant, StreamId Stream, long Version), EInvoiceWaiting> _rows = new();

    /// <inheritdoc />
    public Task<IReadOnlyList<EInvoiceWaiting>> ListAsync(TenantId tenant, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<EInvoiceWaiting>>(
        [
            .. _rows.Values.Where(r => r.Tenant == tenant)
                .OrderBy(r => r.NextAt)
                .ThenBy(r => r.FirstFailureAt)
                .ThenBy(r => r.Stream.ToString(), StringComparer.Ordinal)
                .ThenBy(r => r.Version),
        ]);

    /// <inheritdoc />
    public Task AddAsync(EInvoiceWaiting row, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        _rows.TryAdd((row.Tenant, row.Stream, row.Version), row);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task SaveAsync(EInvoiceWaiting row, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        _rows.AddOrUpdate((row.Tenant, row.Stream, row.Version), row, (_, old) => row with { FirstFailureAt = old.FirstFailureAt });
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task RemoveAsync(TenantId tenant, StreamId stream, long version, CancellationToken cancellationToken = default)
    {
        _rows.TryRemove((tenant, stream, version), out _);
        return Task.CompletedTask;
    }
}

/// <summary>The pause after an unreachable answer, per channel code, in memory, shared by the workers of one server process.</summary>
/// <param name="time">The clock.</param>
public sealed class EInvoiceCallPause(TimeProvider time)
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _started = new(StringComparer.Ordinal);

    /// <summary>Starts a pause of <see cref="EInvoiceDeliveries.CallPause"/> for the channel, from now.</summary>
    /// <param name="channel">The channel's code.</param>
    public void Start(string channel) => _started[channel] = time.GetUtcNow();

    /// <summary>Whether the channel must not be called now. A clock that was set back ends the pause instead of making it longer.</summary>
    /// <param name="channel">The channel's code.</param>
    public bool IsOn(string channel) =>
        _started.TryGetValue(channel, out var started) && (time.GetUtcNow() - started).Duration() < EInvoiceDeliveries.CallPause;
}

/// <summary>
/// The send subscriber's deliveries and the rounds through what waits (spec e-invoice-channel-seams, decisions 10 to 13):
/// an event that cannot be sent now, because its channel cannot be reached or its receiver list was never read, gets a row and
/// the log moves on. A round tries the rows that are due again. A row that has waited <see cref="GiveUpAfter"/> is given up on
/// the document at its next failure, whatever that is, so nothing waits for ever and nothing is dropped without a trace.
/// </summary>
/// <param name="worker">The worker that sends.</param>
/// <param name="log">The log the waiting events are read from.</param>
/// <param name="tenant">The tenant.</param>
/// <param name="waiting">The waiting sends.</param>
/// <param name="retries">Counts the failures that are not "unreachable". One per tenant: it knows an event by its stream and version.</param>
/// <param name="time">The clock.</param>
public sealed class EInvoiceDeliveries(EInvoiceOutboundWorker worker, IStreamLog log, TenantId tenant, IEInvoiceWaitStore waiting, EInvoiceRetries retries, TimeProvider time)
{
    /// <summary>How long an event waits after its first failure before it is given up.</summary>
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromHours(24);

    /// <summary>How long a channel is not called after an unreachable answer.</summary>
    public static readonly TimeSpan CallPause = TimeSpan.FromMinutes(1);

    private static readonly int[] PauseMinutes = [1, 2, 4, 8, 15];

    /// <summary>
    /// Taken for one event from the log or one waiting row at a time, so the two never run side by side and a round through
    /// many rows does not hold up the log. The server shares one between its tenants; null when nothing runs side by side.
    /// </summary>
    internal SemaphoreSlim? Turn { get; init; }

    /// <summary>The pause after a number of failures: 1, 2, 4, 8 and then 15 minutes.</summary>
    /// <param name="failures">How many tries failed, from 1.</param>
    public static TimeSpan Pause(int failures) => TimeSpan.FromMinutes(PauseMinutes[Math.Clamp(failures, 1, PauseMinutes.Length) - 1]);

    /// <summary>Handles an event from the log. A failure that is not "unreachable" is thrown on, as <see cref="EInvoiceRetries"/> does.</summary>
    /// <param name="recorded">The event.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    public Task<EInvoiceOutcome> HandleAsync(RecordedEvent recorded, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        return InTurnAsync(() => DeliverAsync(recorded, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// One round through the rows that are due, the longest due first. An unreachable answer, or a channel that is paused, ends
    /// the round for the rows of that channel, except those that have waited <see cref="GiveUpAfter"/>: they are given up
    /// without a call. One outcome per row that was tried; a row the round did not get to has none.
    /// </summary>
    /// <param name="cancellationToken">Cancels the work.</param>
    public async Task<IReadOnlyList<EInvoiceOutcome>> RetryDueAsync(CancellationToken cancellationToken = default)
    {
        var start = time.GetUtcNow();
        var outcomes = new List<EInvoiceOutcome>();

        // The channels this round is over for, each with why it could not be reached, or null when it was only paused.
        var over = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var row in (await waiting.ListAsync(tenant, cancellationToken).ConfigureAwait(false)).Where(r => r.NextAt <= start))
        {
            if (await InTurnAsync(() => TryAgainAsync(row, over, cancellationToken), cancellationToken).ConfigureAwait(false) is { } outcome)
            {
                outcomes.Add(outcome);
            }
        }

        return outcomes;
    }

    private async Task<EInvoiceOutcome> DeliverAsync(RecordedEvent recorded, CancellationToken cancellationToken)
    {
        EInvoiceOutcome outcome;
        try
        {
            outcome = await retries.HandleAsync(worker, recorded, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (MustWait(e))
        {
            var now = time.GetUtcNow();
            await waiting.AddAsync(new EInvoiceWaiting(tenant, recorded.Stream, recorded.Version, now, now + Pause(1), 1, EInvoiceCause.Of(e)), cancellationToken).ConfigureAwait(false);
            return Waits(recorded);
        }

        // An event that was delivered again may have a row from before. One that does not concern e-invoicing never had one,
        // and most events are of that kind.
        if (outcome.Kind != EInvoiceOutcomeKind.Ignored)
        {
            await waiting.RemoveAsync(tenant, recorded.Stream, recorded.Version, cancellationToken).ConfigureAwait(false);
        }

        return outcome;
    }

    /// <summary>One row's try; null when the round is over for its channel and the row stays as it is.</summary>
    private async Task<EInvoiceOutcome?> TryAgainAsync(EInvoiceWaiting row, Dictionary<string, string?> over, CancellationToken cancellationToken)
    {
        RecordedEvent? recorded = null;
        string? channel = null;
        try
        {
            recorded = (await log.ReadStreamAsync(tenant, row.Stream, cancellationToken).ConfigureAwait(false)).FirstOrDefault(e => e.Version == row.Version)
                ?? throw new InvalidOperationException($"The event {row.Stream}@{row.Version} that waits to be sent is not in the log.");
            channel = await worker.ChannelOfAsync(recorded, cancellationToken).ConfigureAwait(false);
            var isOver = channel is not null && over.ContainsKey(channel);
            if (time.GetUtcNow() - row.FirstFailureAt >= GiveUpAfter)
            {
                return await LastTryAsync(row, recorded, channel, isOver, over, cancellationToken).ConfigureAwait(false);
            }

            if (isOver)
            {
                return null;
            }

            var outcome = await retries.HandleAsync(worker, recorded, cancellationToken).ConfigureAwait(false);
            await RemoveAsync(row, cancellationToken).ConfigureAwait(false);
            return outcome;
        }
        catch (EInvoiceCallPausedException) when (channel is not null)
        {
            // Nothing was called: the row was not tried.
            over.TryAdd(channel, null);
            return null;
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            if (e is EInvoiceChannelUnavailableException && channel is not null)
            {
                over[channel] = EInvoiceCause.Of(e);
            }

            return await MoveAsync(row, recorded, e, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The try of a row that has waited <see cref="GiveUpAfter"/>: it works, or it is given up on the document. When the round
    /// is over for the channel the checks before the call are still made, so what is finished already is not given up.
    /// </summary>
    private async Task<EInvoiceOutcome> LastTryAsync(EInvoiceWaiting row, RecordedEvent recorded, string? channel, bool isOver, Dictionary<string, string?> over, CancellationToken cancellationToken)
    {
        EInvoiceOutcome outcome;
        try
        {
            outcome = await worker.HandleAsync(recorded, mayCall: !isOver, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            var cause = EInvoiceCause.Of(e);
            if (channel is not null && e is EInvoiceChannelUnavailableException)
            {
                over[channel] = cause;
            }
            else if (channel is not null && e is EInvoiceCallPausedException)
            {
                // Not called says nothing: this round's answer does, else what the row knows from its own last try.
                over.TryAdd(channel, null);
                cause = over[channel] ?? row.LastError;
            }

            outcome = await worker.GiveUpWaitingAsync(recorded, cause, cancellationToken).ConfigureAwait(false);
        }

        retries.Forget(recorded);
        await RemoveAsync(row, cancellationToken).ConfigureAwait(false);
        return outcome;
    }

    /// <summary>The row waits for its next pause; the failure is logged, for nobody else sees it.</summary>
    private async Task<EInvoiceOutcome> MoveAsync(EInvoiceWaiting row, RecordedEvent? recorded, Exception failure, CancellationToken cancellationToken)
    {
        var failures = row.Failures + 1;
        var next = time.GetUtcNow() + Pause(failures);
        await waiting.SaveAsync(row with { Failures = failures, NextAt = next, LastError = EInvoiceCause.Of(failure) }, cancellationToken).ConfigureAwait(false);
        if (!MustWait(failure))
        {
            worker.LogStillWaiting(row.Stream, row.Version, next, failure);
        }

        return Waits(recorded);
    }

    private Task RemoveAsync(EInvoiceWaiting row, CancellationToken cancellationToken) => waiting.RemoveAsync(tenant, row.Stream, row.Version, cancellationToken);

    /// <summary>The failures that say "not now": the channel cannot be reached, is paused, or its receiver list was never read.</summary>
    internal static bool MustWait(Exception failure) => failure is EInvoiceChannelUnavailableException or EInvoiceCallPausedException or EInvoiceReceiversUnknownException;

    private static EInvoiceOutcome Waits(RecordedEvent? recorded)
    {
        var (type, number) = recorded is null ? default : EInvoiceOutboundWorker.DocumentOf(recorded);
        return new EInvoiceOutcome(EInvoiceOutcomeKind.Waiting, type, number);
    }

    private async Task<T> InTurnAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken)
    {
        if (Turn is not { } turn)
        {
            return await work().ConfigureAwait(false);
        }

        await turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await work().ConfigureAwait(false);
        }
        finally
        {
            turn.Release();
        }
    }
}
