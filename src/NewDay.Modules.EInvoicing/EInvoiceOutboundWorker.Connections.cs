using NewDay.Kernel;

namespace NewDay.Modules.EInvoicing;

/// <content>
/// Connecting a company to its channel's operator and disconnecting it (spec e-invoice-channel-seams, decision 24): the only
/// place that calls <see cref="IEInvoiceOnboarding"/>. A request goes the way of a send request: a call outside any transaction,
/// the answer recorded by an internal command whose id comes from the request, a waiting row when the operator cannot be reached.
/// </content>
public sealed partial class EInvoiceOutboundWorker
{
    /// <summary>What an outcome and the log name instead of a document type.</summary>
    private const string ConnectionType = "connection";

    /// <summary>
    /// The end of a text about a connection request that ends without the operator's answer. Nothing says whether an earlier try
    /// reached it: the call leaves no trace of its own.
    /// </summary>
    private const string CarriedOutUnknown = ". It is not known whether the operator carried it out. Ask the operator before trying again.";

    /// <summary>
    /// Whether the event is a connection request that is about to be asked: pending, for a named number, made in its channel's
    /// environment, on a channel whose connection can do it. It gets its row before the call, so no call is made that a restart does not find.
    /// </summary>
    /// <param name="recorded">The event.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    internal async Task<bool> WillAskForConnectionAsync(RecordedEvent recorded, CancellationToken cancellationToken) =>
        ConnectionOf(recorded) is { Environment: { } environment, RegistrationNumber: not null } request
        && Channel(request.Channel) is IEInvoiceOnboarding and IEInvoiceChannel channel
        && channel.Environment == environment
        && await IsPendingConnectionAsync(recorded, cancellationToken).ConfigureAwait(false);

    /// <summary>Every connection request of the tenant that has no answer, as its stream and its version in it (decision 11a).</summary>
    private Task<IReadOnlyList<(StreamId Stream, long Number)>> PendingConnectionsAsync(CancellationToken cancellationToken) =>
        EInvoiceStates.KeepAsync<(StreamId Stream, long Number)>(
            _state,
            _tenant,
            EInvoicingStreams.ConnectionCategory,
            row => row.State is EInvoiceConnectionState { Pending: not null } ? (row.Stream, row.Version) : null,
            cancellationToken);

    /// <summary>The connection request an event is, or null.</summary>
    private static ConnectionRequest? ConnectionOf(RecordedEvent recorded) =>
        recorded.Stream.Category != EInvoicingStreams.ConnectionCategory ? null
        : recorded.Event switch
        {
            EInvoiceChannelConnectRequested connect => new ConnectionRequest(connect.Channel, EInvoiceConnectionOperation.Connect, connect.SendOnly, connect.Environment, connect.RegistrationNumber),
            EInvoiceChannelDisconnectRequested disconnect => new ConnectionRequest(disconnect.Channel, EInvoiceConnectionOperation.Disconnect, false, disconnect.Environment, disconnect.RegistrationNumber),
            _ => null,
        };

    /// <summary>
    /// Whether this very request has no answer. While one is pending it is the last event of its stream, because no other can be
    /// made and every answer ends it: an older request never answers a newer one (ES57).
    /// </summary>
    private async Task<bool> IsPendingConnectionAsync(RecordedEvent recorded, CancellationToken cancellationToken) =>
        await _state.GetStateAsync(_tenant, recorded.Stream, cancellationToken).ConfigureAwait(false) is { State: EInvoiceConnectionState { Pending: not null } } row
        && row.Version == recorded.Version;

    private async Task<EInvoiceOutcome> ConnectionAsync(CompanyId company, RecordedEvent recorded, ConnectionRequest request, bool mayCall, CancellationToken cancellationToken)
    {
        if (!await IsPendingConnectionAsync(recorded, cancellationToken).ConfigureAwait(false))
        {
            return request.Ends(EInvoiceOutcomeKind.AlreadyRecorded);
        }

        Task<EInvoiceOutcome> Fail(string text) =>
            FailConnectionAsync(company, recorded, request, new EInvoiceProblem(EInvoiceErrors.ChannelUnavailable, text), cancellationToken);

        if (Channel(request.Channel) is not { } channel)
        {
            return await Fail("No connection to the channel is configured on this server" + CarriedOutUnknown).ConfigureAwait(false);
        }

        // Never in another environment than the one it was made in: an agreement asked for at a test service must not be made at
        // the live one (decision 24).
        if (request.Environment is not { } environment)
        {
            return await Fail("The request does not say for which environment of the channel it was made, so the operator was not asked.").ConfigureAwait(false);
        }

        if (environment != channel.Environment)
        {
            return await Fail($"The request was made for the {environment} environment of the channel, and this server now uses the {channel.Environment} one" + CarriedOutUnknown).ConfigureAwait(false);
        }

        if (request.RegistrationNumber is not { } number)
        {
            return await Fail("The request does not say for which registration number it was made, so the operator was not asked.").ConfigureAwait(false);
        }

        if (channel is not IEInvoiceOnboarding onboarding)
        {
            // Its module says that a company can be connected, and its connection cannot do it. Another try would find the same.
            return await Fail($"The connection to the channel {channel.Code} on this server cannot connect or disconnect companies, so the operator was not asked.").ConfigureAwait(false);
        }

        // For exactly the number the person saw (24i). A connect for a number that was corrected since would make an agreement
        // nobody wants; a disconnect ends the agreement of its own number, whatever the card says now.
        var card = await EInvoiceStates.AccountAsync(_state, _tenant, company, cancellationToken).ConfigureAwait(false);
        if (request.Operation == EInvoiceConnectionOperation.Connect && card.RegistrationNumber != number)
        {
            return await Fail("The company's registration number was changed after the request was made" + CarriedOutUnknown).ConfigureAwait(false);
        }

        // The card's VAT number belongs to the card's registration number, not to another one.
        var account = card.RegistrationNumber == number ? card : card with { RegistrationNumber = number, VatNumber = null };
        var result = await CallAsync(
            channel,
            mayCall,
            token => request.Operation == EInvoiceConnectionOperation.Connect ? onboarding.ConnectAsync(account, request.SendOnly, token) : onboarding.DisconnectAsync(account, token),
            cancellationToken).ConfigureAwait(false);

        // What the operator says is text from outside: cleaned before it is kept (decision 12).
        var refusal = result.Accepted ? null : EInvoiceCause.Clean(result.Error ?? new EInvoiceProblem(EInvoiceErrors.ChannelRejected, $"{channel.Code} refused without a reason."));
        var answer = new RecordEInvoiceConnectionResult(
            RecordCommandId(_tenant, recorded),
            request.Channel,
            channel.Environment,
            result.Accepted,
            result.Accepted ? EInvoiceCause.Part(result.Detail) : null,
            result.Accepted ? result.ConfirmBy?.ToUniversalTime() : null,
            refusal?.Code,
            refusal?.Message);
        try
        {
            var kind = !result.Accepted ? EInvoiceOutcomeKind.Failed
                : request.Operation == EInvoiceConnectionOperation.Connect ? EInvoiceOutcomeKind.Connected
                : EInvoiceOutcomeKind.Disconnected;
            return await RecordConnectionAsync(company, recorded, request, answer, kind, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // The operator has answered: the request waits and the operator is asked again, never "could not be reached".
            if (_options.Logger is { } logger)
            {
                EInvoiceWorkerLog.ConnectionAnswerNotRecorded(logger, channel.Code, channel.Environment, result.Accepted ? "accepted" : "refused", request.Operation == EInvoiceConnectionOperation.Connect ? "connect" : "disconnect", EInvoiceCause.ForLog(e));
            }

            throw new EInvoiceAnswerNotRecordedException(result.Accepted, e, "request");
        }
    }

    /// <summary>Ends a connection request that is given up; <see cref="EInvoiceOutcomeKind.AlreadyRecorded"/> when it has its answer.</summary>
    /// <param name="recorded">The request.</param>
    /// <param name="request">What it asks.</param>
    /// <param name="code">The error's code.</param>
    /// <param name="what">What happened, without a full stop.</param>
    /// <param name="cause">The last cause (<see cref="EInvoiceCause"/>), or null.</param>
    /// <param name="cancellationToken">Cancels the step.</param>
    private async Task<EInvoiceOutcome> GiveUpConnectionAsync(RecordedEvent recorded, ConnectionRequest request, string code, string what, string? cause, CancellationToken cancellationToken)
    {
        if (EInvoicingStreams.CompanyOf(recorded.Stream.Key) is not { } company)
        {
            return new EInvoiceOutcome(EInvoiceOutcomeKind.Ignored);
        }

        var problem = new EInvoiceProblem(code, what + CarriedOutUnknown + (cause is null ? "" : $" Last error: {cause}"));
        return await IsPendingConnectionAsync(recorded, cancellationToken).ConfigureAwait(false)
            ? await FailConnectionAsync(company, recorded, request, problem, cancellationToken).ConfigureAwait(false)
            : request.Ends(EInvoiceOutcomeKind.AlreadyRecorded);
    }

    private Task<EInvoiceOutcome> FailConnectionAsync(CompanyId company, RecordedEvent recorded, ConnectionRequest request, EInvoiceProblem problem, CancellationToken cancellationToken) =>
        RecordConnectionAsync(
            company,
            recorded,
            request,
            new RecordEInvoiceConnectionResult(RecordCommandId(_tenant, recorded), request.Channel, Channel(request.Channel)?.Environment ?? EInvoiceEnvironments.Local, false, null, null, problem.Code, problem.Message),
            EInvoiceOutcomeKind.Failed,
            cancellationToken);

    /// <summary>
    /// Records what became of a request. Its command id is the request's own, whatever is recorded, so of two answers to one
    /// request the first counts, and a late one never ends the next request.
    /// </summary>
    private async Task<EInvoiceOutcome> RecordConnectionAsync(CompanyId company, RecordedEvent recorded, ConnectionRequest request, RecordEInvoiceConnectionResult command, EInvoiceOutcomeKind kind, CancellationToken cancellationToken)
    {
        var context = Context(company, $"Record what the operator of {request.Channel} answered to the connection request", Source(recorded));
        var result = await _kernel.ExecuteAsync(context, command, cancellationToken).ConfigureAwait(false);
        if (result.Duplicate || (!result.Succeeded && result.Errors.Any(e => e.Code is EInvoiceErrors.ConnectionNotPending or KernelErrorCodes.CommandIdReused)))
        {
            return request.Ends(EInvoiceOutcomeKind.AlreadyRecorded);
        }

        return result.Succeeded ? request.Ends(kind) : throw new EInvoiceNotRecordedException("Recording the operator's answer to the connection request", result.Errors);
    }

    /// <summary>What a person asked the operator for.</summary>
    /// <param name="Channel">The channel.</param>
    /// <param name="Operation">Connect or disconnect.</param>
    /// <param name="SendOnly">For a connect: to send only.</param>
    /// <param name="Environment">The environment it was made in, the only one it is carried out in; null when the event does not say.</param>
    /// <param name="RegistrationNumber">The number it is for, the only one the operator is asked with; null when the event does not say.</param>
    private sealed record ConnectionRequest(string Channel, EInvoiceConnectionOperation Operation, bool SendOnly, string? Environment, string? RegistrationNumber)
    {
        public EInvoiceOutcome Ends(EInvoiceOutcomeKind kind) => new(kind, ConnectionType, Channel);
    }
}
