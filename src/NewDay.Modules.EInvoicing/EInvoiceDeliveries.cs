using System.Collections.Concurrent;
using NewDay.Host;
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
/// The short waits of the waiting sends whose PDF is not there yet (spec e-invoice-channel-seams, decision 14a as changed on 23
/// Dec 2026), kept in memory by the server and timed by the time that really passes: 2 seconds after the first try that found
/// no PDF, twice as long after each further one, at most a minute. Such a row is due at once by its own rule, so every round
/// tries it; these waits only make a round run earlier for it, and that round tries only the rows whose wait is over. A restart
/// loses them and nothing else: the rows stay due, and the rounds once a minute try them.
/// </summary>
/// <param name="time">The time that really passes, never a clock a test stops: a PDF a few seconds late is sent a few seconds late.</param>
public sealed class EInvoicePdfWaits(TimeProvider time)
{
    private readonly ConcurrentDictionary<(TenantId Tenant, StreamId Stream, long Version), DateTimeOffset> _until = new();

    /// <summary>The wait after a number of tries that found no PDF: 2 seconds, twice as long after each further try, at most a minute.</summary>
    /// <param name="tries">The tries that found no PDF, from 1.</param>
    public static TimeSpan After(int tries) => TimeSpan.FromSeconds(Math.Min(60, 1 << Math.Clamp(tries, 1, 6)));

    /// <summary>Whether the wait of a row is over: the server runs a round for such rows now.</summary>
    public bool AnyOver()
    {
        var now = time.GetUtcNow();
        return _until.Values.Any(until => until <= now);
    }

    /// <summary>The tenants that have a row whose wait is over.</summary>
    public IReadOnlyList<TenantId> TenantsOver()
    {
        var now = time.GetUtcNow();
        return [.. _until.Where(w => w.Value <= now).Select(w => w.Key.Tenant).Distinct()];
    }

    /// <summary>A try of the row found no PDF: it is tried again after <see cref="After"/> its tries.</summary>
    internal void Start(TenantId tenant, StreamId stream, long version, int tries) => _until[(tenant, stream, version)] = time.GetUtcNow() + After(tries);

    /// <summary>The row no longer waits for its PDF: it was sent or ended, or it waits for something else now.</summary>
    internal void Stop(TenantId tenant, StreamId stream, long version) => _until.TryRemove((tenant, stream, version), out _);

    /// <summary>Takes the rows of the tenant whose wait is over. A try that finds no PDF again starts the next wait.</summary>
    internal HashSet<(StreamId Stream, long Version)> TakeOver(TenantId tenant)
    {
        var now = time.GetUtcNow();
        var taken = new HashSet<(StreamId, long)>();
        foreach (var wait in _until)
        {
            if (wait.Key.Tenant == tenant && wait.Value <= now && _until.TryRemove(wait))
            {
                taken.Add((wait.Key.Stream, wait.Key.Version));
            }
        }

        return taken;
    }
}

/// <summary>What a recovery at the start of the send loop did (spec e-invoice-channel-seams, decision 11a).</summary>
/// <param name="Outcomes">One per pending request that got a row or failed.</param>
/// <param name="Complete">
/// False when a request could not be looked at, for any reason but the two that never pass by themselves (its stream has no send
/// request, or holds an event of a module that is not installed): the server runs the recovery again after a wait that grows.
/// Those two do not make it incomplete.
/// </param>
public sealed record EInvoiceRecovery(IReadOnlyList<EInvoiceOutcome> Outcomes, bool Complete);

/// <summary>
/// The send subscriber's deliveries and the rounds through what waits (spec e-invoice-channel-seams, decisions 10 to 14a):
/// an event that cannot be sent now, because its channel cannot be reached, its receiver list was never read or its document's
/// PDF is not there, gets a row and the log moves on. A round tries the rows that are due again. A row that has waited
/// <see cref="GiveUpAfter"/> is given up on the document at its next failure, so nothing is dropped without a trace. Two rows
/// stay longer: one whose channel has answered (<see cref="EInvoiceWaiting.Answered"/>) is tried until the answer is recorded, because
/// the document may have arrived; and a failure of the moment that is ours (<see cref="EInvoiceRetries.IsOfTheMoment"/>) ends nothing.
/// Such a row is an error in the log each hour.
/// </summary>
/// <param name="worker">The worker that sends.</param>
/// <param name="log">The log the waiting events are read from.</param>
/// <param name="tenant">The tenant.</param>
/// <param name="waiting">The waiting sends.</param>
/// <param name="retries">Counts the failures that are not "not now". One per tenant: it knows an event by its stream and version.</param>
/// <param name="time">The clock.</param>
public sealed class EInvoiceDeliveries(EInvoiceOutboundWorker worker, IStreamLog log, TenantId tenant, IEInvoiceWaitStore waiting, EInvoiceRetries retries, TimeProvider time)
{
    /// <summary>How long an event waits after its first failure before it is given up.</summary>
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromHours(24);

    /// <summary>How long a channel is not called after an unreachable answer.</summary>
    public static readonly TimeSpan CallPause = TimeSpan.FromMinutes(1);

    /// <summary>The cause a row that was given back to a pending request starts with (decision 11a).</summary>
    private const string NoRow = "The request was pending without a waiting row when the send loop started.";

    /// <summary>The cause of the row a connection request gets before the operator is asked.</summary>
    private const string NoAnswerYet = "The operator has not answered yet.";

    private static readonly int[] PauseMinutes = [1, 2, 4, 8, 15];

    /// <summary>A next try further ahead than this is from before the clock was set back: no wait is longer than half of it.</summary>
    private static readonly TimeSpan FarAhead = TimeSpan.FromMinutes(30);

    /// <summary>
    /// The pending requests that cannot be looked at until the server starts again, by stream and attempt (a connection
    /// request: its version): each was logged once, and the recoveries leave it out (decision 11a as changed on 23 Dec 2026).
    /// </summary>
    private readonly ConcurrentDictionary<(StreamId Stream, long Attempt), bool> _leftOut = new();

    /// <summary>
    /// The pending requests whose last look failed for another reason, by stream and attempt: the first failure was logged, and the
    /// next ones are not, until the request has been looked at.
    /// </summary>
    private readonly ConcurrentDictionary<(StreamId Stream, long Attempt), bool> _notRecovered = new();

    /// <summary>The rows that are past their 24 hours and still there, with the hours that the log told last.</summary>
    private readonly ConcurrentDictionary<(StreamId Stream, long Version), int> _told = new();

    /// <summary>
    /// Taken for one event from the log or one waiting row at a time, so the two never run side by side and a round through
    /// many rows does not hold up the log. The server shares one between its tenants; null when nothing runs side by side.
    /// </summary>
    internal SemaphoreSlim? Turn { get; init; }

    /// <summary>
    /// The short waits of the rows whose PDF is not there yet, which the server shares between its tenants
    /// (<see cref="RetryPdfWaitsAsync"/>); null when only the rounds try such rows.
    /// </summary>
    public EInvoicePdfWaits? PdfWaits { get; init; }

    /// <summary>The pause after a number of failures: 1, 2, 4, 8 and then 15 minutes.</summary>
    /// <param name="failures">How many tries failed, from 1.</param>
    public static TimeSpan Pause(int failures) => TimeSpan.FromMinutes(PauseMinutes[Math.Clamp(failures, 1, PauseMinutes.Length) - 1]);

    /// <summary>Handles an event from the log. A failure that is not "not now" is thrown on, as <see cref="EInvoiceRetries"/> does.</summary>
    /// <param name="recorded">The event.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    public Task<EInvoiceOutcome> HandleAsync(RecordedEvent recorded, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        return InTurnAsync(() => DeliverAsync(recorded, cancellationToken), cancellationToken);
    }

    /// <summary>The outcomes of <see cref="RecoverAllAsync"/>.</summary>
    /// <param name="cancellationToken">Cancels the work.</param>
    public async Task<IReadOnlyList<EInvoiceOutcome>> RecoverAsync(CancellationToken cancellationToken = default) =>
        (await RecoverAllAsync(cancellationToken).ConfigureAwait(false)).Outcomes;

    /// <summary>
    /// Run when the send loop starts: a pending send request without a waiting row gets one again, due at once, with the
    /// environment it was asked in. A request from before that was recorded is not sent; it is recorded as failed, so a person can
    /// send it again (spec e-invoice-channel-seams, decision 11a). So is one that was asked for more than <see cref="GiveUpAfter"/>
    /// ago and whose file may have reached the channel, for the channel may no longer know its key; one that never reached it
    /// gets its row at any age.
    /// <para>
    /// The row is as after a first failure now, under the request's own key, so the operator can tell a repeat from a second
    /// invoice. When a try may have reached the channel, its 24 hours count from the request instead: no try of it comes later
    /// than one of a row that was never lost. A row that is there stays as it is, so starting again does not start the 24 hours
    /// again.
    /// </para>
    /// <para>
    /// Only two requests are left out until the server starts again, each logged once: one whose stream has no send request, and
    /// one whose stream holds an event of a module that is not installed. Any other failure to look at a request, also one nobody
    /// foresaw, makes the recovery incomplete, so the server looks again after a wait that grows; it is logged the first time
    /// only. The others go on. A failure to list the requests is thrown.
    /// </para>
    /// </summary>
    /// <param name="cancellationToken">Cancels the work.</param>
    public async Task<EInvoiceRecovery> RecoverAllAsync(CancellationToken cancellationToken = default)
    {
        var outcomes = new List<EInvoiceOutcome>();
        var complete = true;
        foreach (var (stream, attempt) in await worker.PendingRequestsAsync(cancellationToken).ConfigureAwait(false))
        {
            if (_leftOut.ContainsKey((stream, attempt)))
            {
                continue;
            }

            try
            {
                var request = (await log.ReadStreamAsync(tenant, stream, cancellationToken).ConfigureAwait(false))
                    .LastOrDefault(e => EInvoiceOutboundWorker.IsRequest(e, attempt));
                if (request is null)
                {
                    LeaveOut(stream, attempt, "Its request is not in the event log.");
                }
                else if (await InTurnAsync(() => RecoverAsync(request, cancellationToken), cancellationToken).ConfigureAwait(false) is { } outcome)
                {
                    outcomes.Add(outcome);
                }

                _notRecovered.TryRemove((stream, attempt), out _);
            }
            catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                if (IsOfAModuleNotInstalled(e))
                {
                    LeaveOut(stream, attempt, EInvoiceCause.ForLog(e));
                }
                else
                {
                    complete = false;
                    if (_notRecovered.TryAdd((stream, attempt), true))
                    {
                        worker.LogNotRecovered(stream, EInvoiceCause.ForLog(e));
                    }
                }
            }
        }

        return new EInvoiceRecovery(outcomes, complete);
    }

    /// <summary>
    /// One round through the rows that are due, the longest due first. An unreachable answer, or a channel that is paused, ends
    /// the round for the rows of that channel, except those that have waited <see cref="GiveUpAfter"/>: they are given up
    /// without a call. One outcome per row that was tried; a row the round did not get to has none.
    /// </summary>
    /// <param name="cancellationToken">Cancels the work.</param>
    public Task<IReadOnlyList<EInvoiceOutcome>> RetryDueAsync(CancellationToken cancellationToken = default) => RoundAsync(null, cancellationToken);

    /// <summary>
    /// A round, as <see cref="RetryDueAsync"/>, through only those due rows whose short wait for their PDF is over
    /// (<see cref="PdfWaits"/>, decision 14a as changed on 23 Dec 2026). Without short waits it tries nothing.
    /// </summary>
    /// <param name="cancellationToken">Cancels the work.</param>
    public Task<IReadOnlyList<EInvoiceOutcome>> RetryPdfWaitsAsync(CancellationToken cancellationToken = default) =>
        PdfWaits?.TakeOver(tenant) is { Count: > 0 } over
            ? RoundAsync(over, cancellationToken)
            : Task.FromResult<IReadOnlyList<EInvoiceOutcome>>([]);

    private async Task<IReadOnlyList<EInvoiceOutcome>> RoundAsync(HashSet<(StreamId Stream, long Version)>? only, CancellationToken cancellationToken)
    {
        var start = time.GetUtcNow();
        var outcomes = new List<EInvoiceOutcome>();

        // The channels this round is over for, each with why it could not be reached, or null when it was only paused.
        var over = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var row in (await waiting.ListAsync(tenant, cancellationToken).ConfigureAwait(false))
            .Where(r => (r.NextAt <= start || r.NextAt - start > FarAhead) && only?.Contains((r.Stream, r.Version)) != false))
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
        if (row is { Answered: true } || (row is not null && time.GetUtcNow() - row.FirstFailureAt >= GiveUpAfter))
        {
            // Tried by the rounds until the answer is recorded. Here its failures would hold up the log, for they have no limit.
            // A row that has waited its 24 hours has one try left, and the rounds make it (#1061).
            return Waits(recorded);
        }

        // Without a row nothing else keeps the 24 hours of a request that comes again (#1061).
        var calledBefore = row is null && await MayHaveBeenCalledBeforeAsync(recorded, cancellationToken).ConfigureAwait(false);
        EInvoiceOutcome outcome;
        if (calledBefore && IsKeyForgotten(recorded, time.GetUtcNow()))
        {
            outcome = await worker.GiveUpLostRowAsync(recorded, cancellationToken).ConfigureAwait(false);
            retries.Forget(recorded);
            return outcome;
        }

        // A connection request gets its row before the operator is asked, for a call leaves no other trace: its 24 hours count
        // from the first one, also when the server dies in it (decision 24).
        var askedNow = row is null && await worker.WillAskForConnectionAsync(recorded, cancellationToken).ConfigureAwait(false);
        if (askedNow)
        {
            var now = time.GetUtcNow();
            row = new EInvoiceWaiting(tenant, recorded.Stream, recorded.Version, FirstFailure(calledBefore, recorded, now), now + Pause(1), 1, NoAnswerYet, EInvoiceOutboundWorker.MadeIn(recorded)!);
            await waiting.AddAsync(row, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            outcome = await retries.HandleAsync(worker, recorded, row?.Environment, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (MustWait(e))
        {
            var now = time.GetUtcNow();
            if (askedNow)
            {
                await waiting.SaveAsync(row! with { NextAt = now + Wait(e, 1), LastError = EInvoiceCause.Of(e), Answered = e is EInvoiceAnswerNotRecordedException }, cancellationToken).ConfigureAwait(false);
                return Waits(recorded);
            }

            var environment = await worker.EnvironmentOfAsync(recorded, cancellationToken).ConfigureAwait(false);
            await waiting.AddAsync(
                new EInvoiceWaiting(
                    tenant, recorded.Stream, recorded.Version, FirstFailure(calledBefore, recorded, now), now + Wait(e, 1), 1, EInvoiceCause.Of(e), environment, e is EInvoiceAnswerNotRecordedException),
                cancellationToken).ConfigureAwait(false);
            Note(recorded.Stream, recorded.Version, e, row?.Failures ?? 1);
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
                return await MoveAsync(row, null, Missing, Missing, null, cancellationToken).ConfigureAwait(false);
            }

            if (waitedLong && EInvoiceOutboundWorker.IsConnectionRequest(recorded))
            {
                // It blocks the next request, so it ends, also when the operator has answered (24b, ES56a, ES56d). The operator is
                // not asked again: it has no key to know a repeat by. When the end cannot be recorded, only that is tried again.
                var ended = await worker.GiveUpWaitingAsync(recorded, row.LastError, cancellationToken, row.Answered).ConfigureAwait(false);
                retries.Forget(recorded);
                await RemoveAsync(row, cancellationToken).ConfigureAwait(false);
                return ended;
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

            if (waitedLong)
            {
                await EnsureWritableAsync(row, cancellationToken).ConfigureAwait(false);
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
            return await MoveAsync(row, recorded, cause, MustWait(e) ? null : EInvoiceCause.ForLog(e), e, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The try of a row that has waited <see cref="GiveUpAfter"/>: it works, or it is given up on the document. When the round
    /// is over for the channel the checks before the call are still made, so what is finished already is not given up. An
    /// answer that cannot be recorded is thrown on: it is no failure to send. So is a failure of the moment that is ours
    /// (<see cref="EInvoiceRetries.IsOfTheMoment"/>): the channel did not fail, and this try comes later (#1061).
    /// </summary>
    private async Task<EInvoiceOutcome> LastTryAsync(EInvoiceWaiting row, RecordedEvent recorded, string? channel, bool isOver, Dictionary<string, string?> over, CancellationToken cancellationToken)
    {
        if (!isOver)
        {
            await EnsureWritableAsync(row, cancellationToken).ConfigureAwait(false);
        }

        EInvoiceOutcome outcome;
        try
        {
            // The try that gives up asks for no PDF (decision 14a): one made after it would be on a document that says not sent.
            outcome = await worker.HandleAsync(recorded, mayCall: !isOver, row.Environment, mayAskForPdf: false, cancellationToken).ConfigureAwait(false);
        }
        catch (EInvoicePdfNotReadyException e)
        {
            // Nothing was called now (decision 14a). A PDF that was asked for and is not made yet still fails for the reason the
            // row kept; one that never came, with only that it was not made (ES29v10).
            var cause = e switch
            {
                EInvoicePdfMissingException { Asked: true } => row.LastError,
                EInvoicePdfMissingException => EInvoiceCause.Of(e),
                _ => EInvoiceOutboundWorker.PdfNotMade(recorded),
            };
            outcome = await worker.GiveUpWithoutPdfAsync(recorded, cause, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not EInvoiceAnswerNotRecordedException && !EInvoiceRetries.IsOfTheMoment(e) && (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested))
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
    /// One pending request found when the send loop starts, in turn with the log and the rounds: a row for it, or its failure
    /// when it is an older request, or one asked for more than <see cref="GiveUpAfter"/> ago whose file may have reached the
    /// channel. Null when it has a row, or is no longer pending.
    /// </summary>
    private async Task<EInvoiceOutcome?> RecoverAsync(RecordedEvent recorded, CancellationToken cancellationToken)
    {
        if (await waiting.FindAsync(tenant, recorded.Stream, recorded.Version, cancellationToken).ConfigureAwait(false) is not null
            || !await worker.IsPendingAsync(recorded, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        if (EInvoiceOutboundWorker.MadeIn(recorded) is not { } environment)
        {
            // It does not say where it was made: the worker records it as failed without a call, as when the log delivers it
            // (decisions 11a and 24).
            var outcome = await worker.HandleAsync(recorded, mayCall: false, madeFor: null, mayAskForPdf: false, cancellationToken).ConfigureAwait(false);
            return outcome.Kind == EInvoiceOutcomeKind.AlreadyRecorded ? null : outcome;
        }

        var now = time.GetUtcNow();
        var mayHaveBeenCalled = await worker.MayHaveBeenCalledAsync(recorded, cancellationToken).ConfigureAwait(false);
        if (mayHaveBeenCalled && IsKeyForgotten(recorded, now))
        {
            // Its file may have reached the channel more than a day ago, for the pin that holds it is never older than the request
            // and keeps no time of its own (decision 11a as changed on 23 Dec 2026). The channel may no longer know the key.
            var failed = await worker.GiveUpLostRowAsync(recorded, cancellationToken).ConfigureAwait(false);
            return failed.Kind == EInvoiceOutcomeKind.AlreadyRecorded ? null : failed;
        }

        await waiting.AddAsync(new EInvoiceWaiting(tenant, recorded.Stream, recorded.Version, FirstFailure(mayHaveBeenCalled, recorded, now), now, 1, NoRow, environment), cancellationToken).ConfigureAwait(false);
        return Waits(recorded);
    }

    /// <summary>
    /// Fails when the database takes no row now. The channel need not know the key after 24 hours and one more try, so a call then is
    /// only made when what comes of it can be stored; else each round would call it anew (#1061).
    /// </summary>
    private Task EnsureWritableAsync(EInvoiceWaiting row, CancellationToken cancellationToken) => waiting.SaveAsync(row, cancellationToken);

    /// <summary>
    /// Whether an earlier try of a request may have reached the channel. When the content store, which knows, fails in a way that does
    /// not pass, nobody can say, and that counts as yes. For a request whose key may be forgotten that is the end, so there the store
    /// gets the attempts of any other failure first.
    /// </summary>
    private async Task<bool> MayHaveBeenCalledBeforeAsync(RecordedEvent recorded, CancellationToken cancellationToken)
    {
        if (recorded.Event is not (EInvoiceSendRequested or EInvoiceChannelConnectRequested or EInvoiceChannelDisconnectRequested))
        {
            return false;
        }

        try
        {
            return await worker.MayHaveBeenCalledAsync(recorded, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (!SubscriberFailures.Passes(e) && (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested))
        {
            if (IsKeyForgotten(recorded, time.GetUtcNow()) && !retries.UsesUpTheLast(recorded))
            {
                throw;
            }

            return true;
        }
    }

    /// <summary>
    /// Whether the channel may no longer know the key of a request that a try may have reached it with, so that it would take the same
    /// file as a second e-invoice: the request was made <see cref="GiveUpAfter"/> ago or longer (decision 11a).
    /// </summary>
    private static bool IsKeyForgotten(RecordedEvent request, DateTimeOffset now) => now - request.CommittedAt >= GiveUpAfter;

    /// <summary>
    /// When the 24 hours of a new row began. A try that may have reached the channel before came after the request, so they count from
    /// the request: the channel knows a key for 24 hours after the first failure and until the next try, and this row ends no later
    /// than one that was there all the time. Without such a try they count from now.
    /// </summary>
    private static DateTimeOffset FirstFailure(bool calledBefore, RecordedEvent recorded, DateTimeOffset now) =>
        calledBefore && recorded.CommittedAt < now ? recorded.CommittedAt : now;

    /// <summary>A request the recoveries leave out until the server starts again: it is logged once.</summary>
    private void LeaveOut(StreamId stream, long attempt, string cause)
    {
        if (_leftOut.TryAdd((stream, attempt), true))
        {
            worker.LogLeftOut(stream, cause);
        }
    }

    /// <summary>The row waits for its next try after a longer pause; one whose PDF is not there yet is due again at once (decision 14a).</summary>
    private async Task<EInvoiceOutcome> MoveAsync(EInvoiceWaiting row, RecordedEvent? recorded, string cause, string? logged, Exception? failure, CancellationToken cancellationToken)
    {
        var failures = row.Failures + 1;
        var now = time.GetUtcNow();
        var hours = (int)(now - row.FirstFailureAt).TotalHours;
        if (now - row.FirstFailureAt >= GiveUpAfter && (!_told.TryGetValue((row.Stream, row.Version), out var told) || hours > told))
        {
            // Not given up, so no document shows it (#1061).
            _told[(row.Stream, row.Version)] = hours;
            worker.LogWaitsTooLong(row.Stream, row.Version, hours, failure is null ? cause : EInvoiceCause.ForLog(failure));
        }

        var next = now + (failure is null ? Pause(failures) : Wait(failure, failures));
        await waiting.SaveAsync(row with { Failures = failures, NextAt = next, LastError = cause, Answered = row.Answered || failure is EInvoiceAnswerNotRecordedException }, cancellationToken).ConfigureAwait(false);
        Note(row.Stream, row.Version, failure, failures);
        if (logged is not null)
        {
            worker.LogStillWaiting(row.Stream, row.Version, next, logged);
        }

        return Waits(recorded);
    }

    private Task RemoveAsync(EInvoiceWaiting row, CancellationToken cancellationToken)
    {
        PdfWaits?.Stop(tenant, row.Stream, row.Version);
        _told.TryRemove((row.Stream, row.Version), out _);
        return waiting.RemoveAsync(tenant, row.Stream, row.Version, cancellationToken);
    }

    /// <summary>A row whose PDF is not there yet gets its short wait; any other row waits by its own pause only.</summary>
    private void Note(StreamId stream, long version, Exception? failure, int failures)
    {
        if (PdfWaits is not { } waits)
        {
            return;
        }

        if (IsPdfNotThereYet(failure))
        {
            waits.Start(tenant, stream, version, failures);
        }
        else
        {
            waits.Stop(tenant, stream, version);
        }
    }

    /// <summary>
    /// The wait before a row's next try after a failure that says "not now": none for a PDF that is not there yet, whose short
    /// waits are kept by <see cref="PdfWaits"/> (decision 14a as changed on 23 Dec 2026), else <see cref="Pause"/>.
    /// </summary>
    private static TimeSpan Wait(Exception failure, int failures) => IsPdfNotThereYet(failure) ? TimeSpan.Zero : Pause(failures);

    /// <summary>A PDF that was never made or is not in the content store, as opposed to one that could not be made.</summary>
    private static bool IsPdfNotThereYet(Exception? failure) => failure is EInvoicePdfNotReadyException and not EInvoicePdfMissingException;

    /// <summary>
    /// The failures that say "not now": the channel cannot be reached or is paused, its receiver list was never read, its answer
    /// could not be recorded, or the document's PDF is not there or could not be made (decisions 11 and 14a).
    /// </summary>
    internal static bool MustWait(Exception failure) =>
        failure is EInvoiceChannelUnavailableException or EInvoiceCallPausedException or EInvoiceReceiversUnknownException or EInvoiceAnswerNotRecordedException
            or EInvoicePdfNotReadyException;

    /// <summary>
    /// The failure to read a stream that holds an event of a type no installed module registers, also when wrapped, or when each
    /// of several is that. It does not pass until the server starts with the module. The kernel's event store says it in these
    /// words; any other failure may pass.
    /// </summary>
    internal static bool IsOfAModuleNotInstalled(Exception failure) => failure switch
    {
        InvalidOperationException { Message: { } message }
            when message.StartsWith("Stored event type '", StringComparison.Ordinal)
                && message.EndsWith("' is not registered by any installed module.", StringComparison.Ordinal) => true,
        AggregateException several => several.InnerExceptions.Count > 0 && several.InnerExceptions.All(IsOfAModuleNotInstalled),
        { InnerException: { } inner } when !ReferenceEquals(inner, failure) => IsOfAModuleNotInstalled(inner),
        _ => false,
    };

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
