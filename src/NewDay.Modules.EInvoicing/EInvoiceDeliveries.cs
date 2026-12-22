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
/// <param name="Answered">
/// The channel took or refused the document at an earlier try and that could not be recorded: the event is tried until it is,
/// and never given up.
/// </param>
public sealed record EInvoiceWaiting(
    TenantId Tenant,
    StreamId Stream,
    long Version,
    DateTimeOffset FirstFailureAt,
    DateTimeOffset NextAt,
    int Failures,
    string LastError,
    string Environment = EInvoiceEnvironments.Local,
    bool Answered = false);

/// <summary>The waiting sends (table <c>e_invoicing.send_wait</c>).</summary>
public interface IEInvoiceWaitStore
{
    /// <summary>The tenant's waiting events, the earliest <see cref="EInvoiceWaiting.NextAt"/> first.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<IReadOnlyList<EInvoiceWaiting>> ListAsync(TenantId tenant, CancellationToken cancellationToken = default);

    /// <summary>The row of one event, or null when it does not wait.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="stream">The event's stream.</param>
    /// <param name="version">The event's version.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<EInvoiceWaiting?> FindAsync(TenantId tenant, StreamId stream, long version, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds a row for an event that has none. A row that is there stays as it is, its failures and its next try included: the
    /// log delivered the event again, which is no try of its own (a crash between the row and the log's cursor). Only that the
    /// channel answered (<see cref="EInvoiceWaiting.Answered"/>) is added to it.
    /// </summary>
    /// <param name="row">The row.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    Task AddAsync(EInvoiceWaiting row, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds or changes a row. An existing row keeps its <see cref="EInvoiceWaiting.Environment"/>, stays
    /// <see cref="EInvoiceWaiting.Answered"/> once it was, and keeps its <see cref="EInvoiceWaiting.FirstFailureAt"/> unless the
    /// given one is earlier: that only ever moves back, when the clock did.
    /// </summary>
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
    public Task<EInvoiceWaiting?> FindAsync(TenantId tenant, StreamId stream, long version, CancellationToken cancellationToken = default) =>
        Task.FromResult(_rows.GetValueOrDefault((tenant, stream, version)));

    /// <inheritdoc />
    public Task AddAsync(EInvoiceWaiting row, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        _rows.AddOrUpdate((row.Tenant, row.Stream, row.Version), row, (_, old) => old with { Answered = old.Answered || row.Answered });
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task SaveAsync(EInvoiceWaiting row, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        _rows.AddOrUpdate(
            (row.Tenant, row.Stream, row.Version),
            row,
            (_, old) => row with
            {
                FirstFailureAt = old.FirstFailureAt < row.FirstFailureAt ? old.FirstFailureAt : row.FirstFailureAt,
                Environment = old.Environment,
                Answered = old.Answered || row.Answered,
            });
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

    /// <summary>Whether the channel must not be called now. After the clock was set back the pause counts from now, so it is never longer than a minute.</summary>
    /// <param name="channel">The channel's code.</param>
    public bool IsOn(string channel)
    {
        if (!_started.TryGetValue(channel, out var started))
        {
            return false;
        }

        var now = time.GetUtcNow();
        if (started > now)
        {
            _started.TryUpdate(channel, now, started);
            return true;
        }

        return now - started < EInvoiceDeliveries.CallPause;
    }
}

/// <summary>
/// The send subscriber's deliveries and the rounds through what waits (spec e-invoice-channel-seams, decisions 10 to 13):
/// an event that cannot be sent now, because its channel cannot be reached or its receiver list was never read, gets a row and
/// the log moves on. A round tries the rows that are due again. A row that has waited <see cref="GiveUpAfter"/> is given up on
/// the document at its next failure, whatever that is, so nothing waits for ever and nothing is dropped without a trace. The
/// exception is a row whose channel has answered (<see cref="EInvoiceWaiting.Answered"/>): it is tried until the answer is
/// recorded, because the document may have arrived.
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

    /// <summary>The cause a row that was given back to a pending request starts with (decision 11a).</summary>
    private const string NoRow = "The request was pending without a waiting row when the send loop started.";

    private static readonly int[] PauseMinutes = [1, 2, 4, 8, 15];

    /// <summary>A next try further ahead than this is from before the clock was set back: no wait is longer than half of it.</summary>
    private static readonly TimeSpan FarAhead = TimeSpan.FromMinutes(30);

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
    /// Run when the send loop starts: a pending send request without a waiting row gets one again, due at once, with the
    /// environment it was asked in. A request from before that was recorded is not sent; it is recorded as failed, so a person can
    /// send it again (spec e-invoice-channel-seams, decision 11a). One outcome per request that got a row or failed.
    /// <para>
    /// The row is as after a first failure now, under the request's own key, so the operator can tell a repeat from a second
    /// invoice. A row that is there stays as it is, so starting again does not start the 24 hours again. A request whose events
    /// cannot be read, or that cannot be given its row, is logged and left for the next start; the others go on. A failure to
    /// list the requests is thrown.
    /// </para>
    /// </summary>
    /// <param name="cancellationToken">Cancels the work.</param>
    public async Task<IReadOnlyList<EInvoiceOutcome>> RecoverAsync(CancellationToken cancellationToken = default)
    {
        var outcomes = new List<EInvoiceOutcome>();
        foreach (var (stream, attempt) in await worker.PendingRequestsAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                var request = (await log.ReadStreamAsync(tenant, stream, cancellationToken).ConfigureAwait(false))
                    .LastOrDefault(e => e.Event is EInvoiceSendRequested r && r.Attempt == attempt);
                if (request is not null && await InTurnAsync(() => RecoverAsync(request, cancellationToken), cancellationToken).ConfigureAwait(false) is { } outcome)
                {
                    outcomes.Add(outcome);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                worker.LogNotRecovered(stream, EInvoiceCause.ForLog(e));
            }
        }

        return outcomes;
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
        foreach (var row in (await waiting.ListAsync(tenant, cancellationToken).ConfigureAwait(false)).Where(r => r.NextAt <= start || r.NextAt - start > FarAhead))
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
        // An event that is delivered again may have a row from before. One that does not concern e-invoicing never has.
        var row = EInvoiceOutboundWorker.DocumentOf(recorded).No is null ? null : await waiting.FindAsync(tenant, recorded.Stream, recorded.Version, cancellationToken).ConfigureAwait(false);
        if (row is { Answered: true })
        {
            // Tried by the rounds until the answer is recorded. Here its failures would hold up the log, for they have no limit.
            return Waits(recorded);
        }

        EInvoiceOutcome outcome;
        try
        {
            outcome = await retries.HandleAsync(worker, recorded, row?.Environment, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (MustWait(e))
        {
            var now = time.GetUtcNow();
            var environment = await worker.EnvironmentOfAsync(recorded, cancellationToken).ConfigureAwait(false);
            await waiting.AddAsync(
                new EInvoiceWaiting(tenant, recorded.Stream, recorded.Version, now, now + Pause(1), 1, EInvoiceCause.Of(e), environment, e is EInvoiceAnswerNotRecordedException),
                cancellationToken).ConfigureAwait(false);
            return Waits(recorded);
        }

        if (row is not null)
        {
            await RemoveAsync(row, cancellationToken).ConfigureAwait(false);
        }

        return outcome;
    }

    /// <summary>One row's try; null when the round is over for its channel and the row stays as it is, and when it ended without a document.</summary>
    private async Task<EInvoiceOutcome?> TryAgainAsync(EInvoiceWaiting row, Dictionary<string, string?> over, CancellationToken cancellationToken)
    {
        RecordedEvent? recorded = null;
        string? channel = null;
        try
        {
            var now = time.GetUtcNow();
            if (row.FirstFailureAt > now)
            {
                // The clock was set back: the 24 hours count from now. Kept at once, for this may not be a try.
                row = row with { FirstFailureAt = now };
                await waiting.SaveAsync(row, cancellationToken).ConfigureAwait(false);
            }

            var waitedLong = now - row.FirstFailureAt >= GiveUpAfter;
            recorded = (await log.ReadStreamAsync(tenant, row.Stream, cancellationToken).ConfigureAwait(false)).FirstOrDefault(e => e.Version == row.Version);
            if (recorded is null && waitedLong)
            {
                // The database was restored to a moment before the event, for example. There is no document to show it on.
                await RemoveAsync(row, cancellationToken).ConfigureAwait(false);
                worker.LogEventMissing(row.Stream, row.Version);
                return null;
            }

            if (recorded is null)
            {
                const string Missing = "The event is not in the log.";
                return await MoveAsync(row, null, Missing, Missing, answered: false, cancellationToken).ConfigureAwait(false);
            }

            channel = await worker.ChannelOfAsync(recorded, cancellationToken).ConfigureAwait(false);
            var isOver = channel is not null && over.ContainsKey(channel);
            if (waitedLong && !row.Answered)
            {
                return await LastTryAsync(row, recorded, channel, isOver, over, cancellationToken).ConfigureAwait(false);
            }

            if (isOver)
            {
                return null;
            }

            // Once the channel has answered, failures are not counted: they are no failures to send.
            var outcome = row.Answered
                ? await worker.HandleAsync(recorded, mayCall: true, row.Environment, mayAskForPdf: true, cancellationToken).ConfigureAwait(false)
                : await retries.HandleAsync(worker, recorded, row.Environment, cancellationToken).ConfigureAwait(false);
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

            // Nobody else sees the failure of a waiting event, so it is logged; what says "not now" is logged where it happens. A
            // PDF that was asked for again and is not made yet keeps the reason it failed with (decision 14a).
            var cause = e is EInvoicePdfMissingException { Asked: true } ? row.LastError : EInvoiceCause.Of(e);
            return await MoveAsync(row, recorded, cause, MustWait(e) ? null : EInvoiceCause.ForLog(e), e is EInvoiceAnswerNotRecordedException, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The try of a row that has waited <see cref="GiveUpAfter"/>: it works, or it is given up on the document. When the round
    /// is over for the channel the checks before the call are still made, so what is finished already is not given up. An
    /// answer that cannot be recorded is thrown on: it is no failure to send.
    /// </summary>
    private async Task<EInvoiceOutcome> LastTryAsync(EInvoiceWaiting row, RecordedEvent recorded, string? channel, bool isOver, Dictionary<string, string?> over, CancellationToken cancellationToken)
    {
        EInvoiceOutcome outcome;
        try
        {
            // The try that gives up asks for no PDF (decision 14a): one made after it would be on a document that says not sent.
            outcome = await worker.HandleAsync(recorded, mayCall: !isOver, row.Environment, mayAskForPdf: false, cancellationToken).ConfigureAwait(false);
        }
        catch (EInvoicePdfNotReadyException e)
        {
            // Nothing was called: the e-invoice was not sent, because of its PDF (decision 14a). A PDF that was asked for and is
            // not made yet still fails for the reason the row kept; one that never came, with only that it was not made (ES29v10).
            var cause = e switch
            {
                EInvoicePdfMissingException { Asked: true } => row.LastError,
                EInvoicePdfMissingException => EInvoiceCause.Of(e),
                _ => EInvoiceOutboundWorker.PdfNotMade(recorded),
            };
            outcome = await worker.GiveUpWithoutPdfAsync(recorded, cause, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not EInvoiceAnswerNotRecordedException && (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested))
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

    /// <summary>
    /// One pending request found when the send loop starts, in turn with the log and the rounds: a row for it, or for an older
    /// request its failure. Null when it has a row, or is no longer pending.
    /// </summary>
    private async Task<EInvoiceOutcome?> RecoverAsync(RecordedEvent recorded, CancellationToken cancellationToken)
    {
        if (await waiting.FindAsync(tenant, recorded.Stream, recorded.Version, cancellationToken).ConfigureAwait(false) is not null
            || !await worker.IsPendingAsync(recorded, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        if (((EInvoiceSendRequested)recorded.Event).Environment is not { } environment)
        {
            // An older request: the worker records it as failed without a call, as when the log delivers it (decision 11a).
            var outcome = await worker.HandleAsync(recorded, mayCall: false, madeFor: null, mayAskForPdf: false, cancellationToken).ConfigureAwait(false);
            return outcome.Kind == EInvoiceOutcomeKind.AlreadyRecorded ? null : outcome;
        }

        var now = time.GetUtcNow();
        await waiting.AddAsync(new EInvoiceWaiting(tenant, recorded.Stream, recorded.Version, now, now, 1, NoRow, environment), cancellationToken).ConfigureAwait(false);
        return Waits(recorded);
    }

    /// <summary>The row waits for its next try after a longer pause.</summary>
    private async Task<EInvoiceOutcome> MoveAsync(EInvoiceWaiting row, RecordedEvent? recorded, string cause, string? logged, bool answered, CancellationToken cancellationToken)
    {
        var failures = row.Failures + 1;
        var next = time.GetUtcNow() + Pause(failures);
        await waiting.SaveAsync(row with { Failures = failures, NextAt = next, LastError = cause, Answered = row.Answered || answered }, cancellationToken).ConfigureAwait(false);
        if (logged is not null)
        {
            worker.LogStillWaiting(row.Stream, row.Version, next, logged);
        }

        return Waits(recorded);
    }

    private Task RemoveAsync(EInvoiceWaiting row, CancellationToken cancellationToken) => waiting.RemoveAsync(tenant, row.Stream, row.Version, cancellationToken);

    /// <summary>
    /// The failures that say "not now": the channel cannot be reached or is paused, its receiver list was never read, its answer
    /// could not be recorded, or the document's PDF could not be made (decision 14a).
    /// </summary>
    internal static bool MustWait(Exception failure) =>
        failure is EInvoiceChannelUnavailableException or EInvoiceCallPausedException or EInvoiceReceiversUnknownException or EInvoiceAnswerNotRecordedException
            or EInvoicePdfMissingException;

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
