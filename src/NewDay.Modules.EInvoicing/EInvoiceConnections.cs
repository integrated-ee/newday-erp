using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.EInvoicing;

// Connecting a company to an e-invoice operator (spec docs/specs/e-invoice-channel-seams.md, decision 24, ES50 to ES59).

/// <summary>
/// A channel whose operator needs an agreement with each company (decision 24). Only the outbound worker calls it, never a
/// handler. A transient failure throws <see cref="EInvoiceChannelUnavailableException"/>; a refusal is a result. The worker may
/// ask again when it does not know what became of a call.
/// </summary>
public interface IEInvoiceOnboarding
{
    /// <summary>Makes the agreement for the company.</summary>
    /// <param name="account">The company.</param>
    /// <param name="sendOnly">True when the company only sends through the channel; false when it receives through it as well.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<EInvoiceConnectionResult> ConnectAsync(EInvoiceChannelAccount account, bool sendOnly, CancellationToken cancellationToken = default);

    /// <summary>Ends the agreement of the company.</summary>
    /// <param name="account">The company.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<EInvoiceConnectionResult> DisconnectAsync(EInvoiceChannelAccount account, CancellationToken cancellationToken = default);
}

/// <summary>What an operator answered to a connect or a disconnect.</summary>
/// <param name="Accepted">True when accepted.</param>
/// <param name="Detail">What is left for the person to do outside New Day, in the operator's words, or null. Text from outside.</param>
/// <param name="Error">The refusal, when not accepted.</param>
/// <param name="ConfirmBy">The last day for what <paramref name="Detail"/> asks, or null.</param>
public sealed record EInvoiceConnectionResult(bool Accepted, string? Detail, EInvoiceProblem? Error, DateTimeOffset? ConfirmBy = null);

/// <summary>What a pending or failed connection request was about.</summary>
public enum EInvoiceConnectionOperation
{
    /// <summary>To connect.</summary>
    Connect,

    /// <summary>To disconnect.</summary>
    Disconnect,
}

/// <summary>
/// Asks the operator of the company's e-invoice channel for an agreement (decision 24). Only a person: it makes an agreement in
/// the company's name. The outbound worker calls the operator. Compensated by <see cref="DisconnectEInvoiceChannel"/>.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="SendOnly">True to send through the channel only; false to receive through it as well.</param>
/// <param name="Environment">The environment of the channel that the person means: <c>local</c>, <c>test</c> or <c>live</c>. It must be the one the channel has when the command runs; on a <c>live</c> channel it must be given.</param>
/// <param name="RegistrationNumber">The company's registration number that the person means (24i). It must be the one on the company card when the command runs; on a <c>live</c> channel it must be given.</param>
[ContractName("e-invoice.connect-channel")]
[RequiresReason]
[RequiresSignedInPerson(EInvoiceErrors.NeedsPerson, "connected-by-person")]
[Label("en", "Connect to the operator")]
[Label("et", "Ühenda operaatoriga")]
public sealed record ConnectEInvoiceChannel(
    Guid CommandId,
    [Label("en", "Send only"), Label("et", "Ainult saatmine")] bool SendOnly = false,
    [Label("en", "Environment"), Label("et", "Keskkond")] string? Environment = null,
    [NotPersonalData("the company's own registration number, from a public register")] [Label("en", "Registration number"), Label("et", "Registrikood")] string? RegistrationNumber = null) : Command(CommandId);

/// <summary>
/// Asks the operator of the company's e-invoice channel to end the agreement (decision 24), also when New Day does not know of
/// one. Only a person. Compensated by <see cref="ConnectEInvoiceChannel"/>.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Environment">The environment of the channel that the person means: <c>local</c>, <c>test</c> or <c>live</c>. It must be the one the channel has when the command runs; on a <c>live</c> channel it must be given.</param>
/// <param name="RegistrationNumber">The registration number the person means (24i): the one on the company card, or the one that is connected in the channel's environment; on a <c>live</c> channel it must be given.</param>
[ContractName("e-invoice.disconnect-channel")]
[RequiresReason]
[RequiresSignedInPerson(EInvoiceErrors.NeedsPerson, "connected-by-person")]
[Label("en", "Disconnect from the operator")]
[Label("et", "Lõpeta ühendus operaatoriga")]
public sealed record DisconnectEInvoiceChannel(
    Guid CommandId,
    [Label("en", "Environment"), Label("et", "Keskkond")] string? Environment = null,
    [NotPersonalData("the company's own registration number, from a public register")] [Label("en", "Registration number"), Label("et", "Registrikood")] string? RegistrationNumber = null) : Command(CommandId);

/// <summary>Records what the operator answered to the pending connection request, or that it was given up. Only the outbound worker runs it.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Channel">The channel.</param>
/// <param name="Environment">The channel's environment.</param>
/// <param name="Accepted">True when the operator accepted.</param>
/// <param name="Detail">The operator's text on an acceptance, or null.</param>
/// <param name="ConfirmBy">The last day for what is left to do, or null.</param>
/// <param name="Code">The error's code, when not accepted.</param>
/// <param name="Message">The error's text, when not accepted.</param>
[ContractName("e-invoice.record-connection-result")]
[InternalCommand]
[Label("en", "Record connection result")]
[Label("et", "Salvesta ühendamise tulemus")]
public sealed record RecordEInvoiceConnectionResult(
    Guid CommandId,
    [Label("en", "Channel"), Label("et", "Kanal")] string Channel,
    [Label("en", "Environment"), Label("et", "Keskkond")] string Environment,
    [Label("en", "Accepted"), Label("et", "Vastu võetud")] bool Accepted,
    [UntrustedText("a remote mail server's or e-invoice operator's response")] [Label("en", "Detail"), Label("et", "Täpsustus")] string? Detail,
    [Label("en", "Confirm by"), Label("et", "Kinnitamise tähtaeg")] DateTimeOffset? ConfirmBy,
    [Label("en", "Code"), Label("et", "Kood")] string? Code,
    [UntrustedText("a remote mail server's or e-invoice operator's response")] [Label("en", "Message"), Label("et", "Teade")] string? Message) : Command(CommandId);

/// <summary>A person asked to connect the company (stream <see cref="EInvoicingStreams.Connection"/>).</summary>
/// <param name="Channel">The channel.</param>
/// <param name="SendOnly">True to send only.</param>
/// <param name="Environment">The environment the channel was described in when it was asked, the only one it is carried out in.</param>
/// <param name="RegistrationNumber">The company's registration number the request is for, the only one it is carried out with (24i).</param>
[ContractName("e-invoice.channel-connect-requested")]
[Label("en", "Connection to the operator requested")]
[Label("et", "Operaatoriga ühendamist taotletud")]
public sealed record EInvoiceChannelConnectRequested(
    [Label("en", "Channel"), Label("et", "Kanal")] string Channel,
    [Label("en", "Send only"), Label("et", "Ainult saatmine")] bool SendOnly,
    [Label("en", "Environment"), Label("et", "Keskkond")] string? Environment = null,
    [NotPersonalData("the company's own registration number, from a public register")] [Label("en", "Registration number"), Label("et", "Registrikood")] string? RegistrationNumber = null) : Event;

/// <summary>A person asked to disconnect the company.</summary>
/// <param name="Channel">The channel.</param>
/// <param name="Environment">The environment the channel was described in when it was asked, the only one it is carried out in.</param>
/// <param name="RegistrationNumber">The registration number whose agreement is to end (24i).</param>
[ContractName("e-invoice.channel-disconnect-requested")]
[Label("en", "Disconnection from the operator requested")]
[Label("et", "Operaatoriga ühenduse lõpetamist taotletud")]
public sealed record EInvoiceChannelDisconnectRequested(
    [Label("en", "Channel"), Label("et", "Kanal")] string Channel,
    [Label("en", "Environment"), Label("et", "Keskkond")] string? Environment = null,
    [NotPersonalData("the company's own registration number, from a public register")] [Label("en", "Registration number"), Label("et", "Registrikood")] string? RegistrationNumber = null) : Event;

/// <summary>The operator accepted the connection.</summary>
/// <param name="Channel">The channel.</param>
/// <param name="Environment">The environment it was made in.</param>
/// <param name="SendOnly">True when the company only sends.</param>
/// <param name="Detail">The operator's text, or null.</param>
/// <param name="ConfirmBy">The last day for what is left to do, or null.</param>
[ContractName("e-invoice.channel-connected")]
[Label("en", "Connected to the operator")]
[Label("et", "Operaatoriga ühendatud")]
public sealed record EInvoiceChannelConnected(
    [Label("en", "Channel"), Label("et", "Kanal")] string Channel,
    [Label("en", "Environment"), Label("et", "Keskkond")] string Environment,
    [Label("en", "Send only"), Label("et", "Ainult saatmine")] bool SendOnly,
    [UntrustedText("a remote mail server's or e-invoice operator's response")] [Label("en", "Detail"), Label("et", "Täpsustus")] string? Detail,
    [Label("en", "Confirm by"), Label("et", "Kinnitamise tähtaeg")] DateTimeOffset? ConfirmBy) : Event;

/// <summary>The operator ended the connection.</summary>
/// <param name="Channel">The channel.</param>
/// <param name="Environment">The environment.</param>
/// <param name="Detail">The operator's text, or null.</param>
[ContractName("e-invoice.channel-disconnected")]
[Label("en", "Disconnected from the operator")]
[Label("et", "Operaatoriga ühendus lõpetatud")]
public sealed record EInvoiceChannelDisconnected(
    [Label("en", "Channel"), Label("et", "Kanal")] string Channel,
    [Label("en", "Environment"), Label("et", "Keskkond")] string Environment,
    [UntrustedText("a remote mail server's or e-invoice operator's response")] [Label("en", "Detail"), Label("et", "Täpsustus")] string? Detail) : Event;

/// <summary>The operator refused a connection request, or it was given up. The company's connection stays as it was.</summary>
/// <param name="Channel">The channel.</param>
/// <param name="Operation">What was asked.</param>
/// <param name="Code">The error's code.</param>
/// <param name="Message">The error's text.</param>
[ContractName("e-invoice.channel-connection-failed")]
[Label("en", "Connection request to the operator failed")]
[Label("et", "Taotlus operaatorile ebaõnnestus")]
public sealed record EInvoiceChannelConnectionFailed(
    [Label("en", "Channel"), Label("et", "Kanal")] string Channel,
    [Label("en", "Operation"), Label("et", "Toiming")] EInvoiceConnectionOperation Operation,
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [UntrustedText("a remote mail server's or e-invoice operator's response")] [Label("en", "Message"), Label("et", "Teade")] string Message) : Event;

/// <summary>A company's connection to a channel's operator, as New Day knows it. It gates nothing: sending and receiving do not ask for it.</summary>
/// <param name="Channel">The channel.</param>
/// <param name="Connected">Whether the operator accepted a connection that was not ended since.</param>
/// <param name="SendOnly">Whether that connection is for sending only.</param>
/// <param name="Environment">The environment of the last answer, or null.</param>
/// <param name="Pending">The request that has no answer yet, or null.</param>
/// <param name="Detail">The operator's text on the last acceptance, or null.</param>
/// <param name="ConfirmBy">The last day for what it asks, or null.</param>
/// <param name="Error">Why the last request failed, or null; it stays until one succeeds.</param>
/// <param name="PendingSendOnly">What a pending connect asks for: to send only, or to receive as well; null when none is pending.</param>
/// <param name="RegistrationNumber">The registration number of the last accepted request, or null.</param>
/// <param name="PendingRegistrationNumber">The registration number of the pending request; null when none is pending.</param>
public sealed record EInvoiceConnectionState(
    string Channel,
    bool Connected,
    bool SendOnly,
    string? Environment,
    EInvoiceConnectionOperation? Pending,
    [UntrustedText("a remote mail server's or e-invoice operator's response")] string? Detail,
    DateTimeOffset? ConfirmBy,
    EInvoiceProblem? Error,
    bool? PendingSendOnly = null,
    [NotPersonalData("the company's own registration number, from a public register")] string? RegistrationNumber = null,
    [NotPersonalData("the company's own registration number, from a public register")] string? PendingRegistrationNumber = null);

/// <summary>The connection of a channel, as <see cref="EInvoiceChannelStatusRow"/> shows it.</summary>
/// <param name="Connected">Whether the company is connected.</param>
/// <param name="SendOnly">Whether it only sends.</param>
/// <param name="Pending"><c>connect</c> or <c>disconnect</c> while a request has no answer, else null.</param>
/// <param name="Detail">The operator's text on the last acceptance, or null.</param>
/// <param name="ConfirmBy">The last day for what it asks, or null.</param>
/// <param name="Error">Why the last request failed, or null.</param>
/// <param name="ConnectedElsewhere">Whether the company was connected in another environment than the channel has now; the other members then say nothing of that connection.</param>
/// <param name="RegistrationNumber">The registration number that is connected in the channel's environment, or null.</param>
/// <param name="ConnectedForAnotherNumber">Whether that number is not the one on the company card now; the company then shows as not connected.</param>
[Label("en", "Connection")]
[Label("et", "Ühendus")]
public sealed record EInvoiceConnectionView(
    [Label("en", "Connected"), Label("et", "Ühendatud")] bool Connected,
    [Label("en", "Send only"), Label("et", "Ainult saatmine")] bool SendOnly,
    [Label("en", "Pending request"), Label("et", "Pooleliolev taotlus"),
     Option("connect", "en", "Connect"), Option("connect", "et", "Ühendamine"),
     Option("disconnect", "en", "Disconnect"), Option("disconnect", "et", "Ühenduse lõpetamine")] string? Pending,
    [UntrustedText("a remote mail server's or e-invoice operator's response")] [Label("en", "Detail"), Label("et", "Täpsustus")] string? Detail,
    [Label("en", "Confirm by"), Label("et", "Kinnitamise tähtaeg")] DateTimeOffset? ConfirmBy,
    [UntrustedText("a remote mail server's or e-invoice operator's response")] [Label("en", "Error"), Label("et", "Viga")] string? Error,
    [Label("en", "Connected at another service"), Label("et", "Ühendatud teises teenuses")] bool ConnectedElsewhere = false,
    [NotPersonalData("the company's own registration number, from a public register")] [Label("en", "Registration number"), Label("et", "Registrikood")] string? RegistrationNumber = null,
    [Label("en", "Connected for another registration number"), Label("et", "Ühendatud teise registrikoodiga")] bool ConnectedForAnotherNumber = false);

/// <summary>
/// The one row of <see cref="EInvoicingReadNames.ChannelStatus"/> (ES91): the channel of the company's setup. No row when the
/// company has no setup; a member that does not apply to the channel is null (ES93). The read finds the server's
/// <see cref="IEInvoiceChannel"/>s, <see cref="IEInvoiceReceiverStore"/> and <see cref="IEInvoiceWaitStore"/> in
/// <see cref="ReadScope.Services"/>.
/// </summary>
/// <param name="Id">The channel's code.</param>
/// <param name="Channel">The channel's code.</param>
/// <param name="Environment">Its environment.</param>
/// <param name="Connection">The company's connection; null for a channel that needs none.</param>
/// <param name="ConfirmationMissing">Whether the last day to confirm is over and the company, which is to receive, is still not in a register read after it.</param>
/// <param name="ReportsStatus">Whether the channel reports deliveries; null when this server has no connection to it.</param>
/// <param name="LastReceiveAt">When the mailbox was last read; null without one.</param>
/// <param name="LastReceiveError">Why the last reading failed, or null.</param>
/// <param name="RegisterSyncedAt">When the receiver register was last read; null without one.</param>
/// <param name="RegisterCount">How many receivers it has; null without one.</param>
/// <param name="RegisterError">Why its last reading failed, or null.</param>
/// <param name="OwnCompanyListed">Whether the company itself is in it; null without one.</param>
/// <param name="WaitingCount">How many documents of the company wait to be sent.</param>
/// <param name="WaitingSince">Since when the one that waits longest does, or null.</param>
/// <param name="WaitingError">Why that one waits, or null.</param>
/// <param name="Receives">Whether e-invoices can be received through the channel, by its description; null without one.</param>
/// <param name="RegistrationNumber">The registration number on the company card now, or null.</param>
[Label("en", "E-invoice channel")]
[Label("et", "Elektrooniliste arvete kanal")]
public sealed record EInvoiceChannelStatusRow(
    [Hidden] string Id,
    [Label("en", "Channel"), Label("et", "Kanal")] string Channel,
    [Label("en", "Environment"), Label("et", "Keskkond")] string Environment,
    [Label("en", "Connection"), Label("et", "Ühendus")] EInvoiceConnectionView? Connection,
    [Label("en", "Confirmation missing"), Label("et", "Kinnitus puudub")] bool? ConfirmationMissing,
    [Label("en", "Reports deliveries"), Label("et", "Teatab kohaletoimetamisest")] bool? ReportsStatus,
    [Label("en", "Last received"), Label("et", "Viimati vastu võetud")] DateTimeOffset? LastReceiveAt,
    [UntrustedText("a remote mail server's or e-invoice operator's response")] [Label("en", "Receiving error"), Label("et", "Vastuvõtu viga")] string? LastReceiveError,
    [Label("en", "Receiver list read"), Label("et", "Vastuvõtjate nimekiri loetud")] DateTimeOffset? RegisterSyncedAt,
    [Label("en", "Receivers"), Label("et", "Vastuvõtjaid")] int? RegisterCount,
    [UntrustedText("a remote mail server's or e-invoice operator's response")] [Label("en", "Receiver list error"), Label("et", "Vastuvõtjate nimekirja viga")] string? RegisterError,
    [Label("en", "Company is in the receiver list"), Label("et", "Ettevõte on vastuvõtjate nimekirjas")] bool? OwnCompanyListed,
    [Label("en", "Waiting documents"), Label("et", "Ootel dokumente")] int WaitingCount,
    [Label("en", "Waiting since"), Label("et", "Ootel alates")] DateTimeOffset? WaitingSince,
    [UntrustedText("a remote mail server's or e-invoice operator's response")] [Label("en", "Waiting because"), Label("et", "Ootamise põhjus")] string? WaitingError,
    [Label("en", "Can receive"), Label("et", "Saab vastu võtta")] bool? Receives = null,
    [NotPersonalData("the company's own registration number, from a public register")] [Label("en", "Registration number"), Label("et", "Registrikood")] string? RegistrationNumber = null);

/// <summary>The handlers, the fold and the read of a company's connection to a channel (decision 24).</summary>
internal static class EInvoiceConnections
{
    internal static IModuleBuilder Register(IModuleBuilder builder) => builder
        .Event<EInvoiceChannelConnectRequested>()
        .Event<EInvoiceChannelDisconnectRequested>()
        .Event<EInvoiceChannelConnected>()
        .Event<EInvoiceChannelDisconnected>()
        .Event<EInvoiceChannelConnectionFailed>()
        .Projection<EInvoiceConnectionState>(EInvoicingStreams.ConnectionCategory, Fold)
        .Handle<ConnectEInvoiceChannel>(Connect)
        .Handle<DisconnectEInvoiceChannel>(Disconnect)
        .Handle<RecordEInvoiceConnectionResult>(RecordResult)
        .Query(QueryDefinition.For<EInvoiceChannelStatusRow>(EInvoicingReadNames.ChannelStatus, EInvoicingReadNames.Channel, StatusAsync));

    private static Decision Connect(ConnectEInvoiceChannel c, IReadContext reads) =>
        Request(
            reads,
            c.Environment,
            c.RegistrationNumber,
            mayNameConnected: false,
            channel => channel.Receives || c.SendOnly
                ? null
                : new TypedError(
                    EInvoiceErrors.ReceivingNotSupported,
                    $"E-invoices cannot be received through the channel {channel.Code}, so the company can be connected for sending only.",
                    "sendOnly",
                    "channel-receives",
                    new SuggestedCommand(EInvoicingHandlers.Name<ConnectEInvoiceChannel>(), "Connect for sending only: sendOnly true.")),
            (channel, number) => new EInvoiceChannelConnectRequested(channel.Code, c.SendOnly, channel.Environment, number));

    private static Decision Disconnect(DisconnectEInvoiceChannel c, IReadContext reads) =>
        Request(
            reads,
            c.Environment,
            c.RegistrationNumber,
            mayNameConnected: true,
            _ => null,
            (channel, number) => new EInvoiceChannelDisconnectRequested(channel.Code, channel.Environment, number));

    /// <summary>
    /// A request to the operator of the channel in the company's setup. Whether the company is connected does not matter: an
    /// agreement may exist from before New Day, and the operator refuses by itself. That a person asks is the kernel's to check.
    /// </summary>
    private static Decision Request(
        IReadContext reads,
        string? environment,
        string? named,
        bool mayNameConnected,
        Func<EInvoiceChannelInfo, TypedError?> refusal,
        Func<EInvoiceChannelInfo, string, Event> request)
    {
        var company = reads.Context.Company;
        if (reads.Get<EInvoicingSetup>(EInvoicingStreams.Setup(company)) is not { } setup)
        {
            return Decision.Refuse(EInvoicingHandlers.NotSetUp());
        }

        if (reads.Provide(EInvoiceProviders.Slot, EInvoiceProvidersRequest.All).Channel(setup.Channel) is not { } channel)
        {
            return Decision.Refuse(new TypedError(
                EInvoiceErrors.ChannelUnknown,
                $"The company's e-invoicing setup names the channel {setup.Channel}, which is not installed.",
                "channel",
                "channel-installed"));
        }

        if (!channel.Onboards)
        {
            return Decision.Refuse(new TypedError(
                EInvoiceErrors.ConnectionNotNeeded, $"The channel {channel.Code} needs no connection: e-invoices are sent and received through it as it is.", "channel", "channel-onboards"));
        }

        // The person decided about one service of the operator. The channel may have another now, for example when an approval runs
        // the command later. And nothing is agreed with the live service by default.
        if (environment is null ? channel.Environment == EInvoiceEnvironments.Live : environment != channel.Environment)
        {
            return Decision.Refuse(new TypedError(
                EInvoiceErrors.EnvironmentNotConfirmed,
                environment is null
                    ? $"The channel {channel.Code} is connected to the operator's live service; the request must say environment \"live\"."
                    : $"The request is for another environment of the channel {channel.Code} than the one it has now, {channel.Environment}.",
                "environment",
                "environment-as-described"));
        }

        var stream = EInvoicingStreams.Connection(company, channel.Code);
        var state = reads.Get<EInvoiceConnectionState>(stream);
        var (number, unconfirmed) = NumberFor(reads, channel, named?.Trim(), mayNameConnected ? state : null);
        if (number is null)
        {
            return Decision.Refuse(unconfirmed!);
        }

        if (refusal(channel) is { } refused)
        {
            return Decision.Refuse(refused);
        }

        if (state?.Pending is { } pending)
        {
            return Decision.Refuse(new TypedError(
                EInvoiceErrors.ConnectionPending,
                $"The operator of {channel.Code} has not answered the last request to {Text(pending)} yet; wait for its answer.",
                "channel",
                "one-request-at-a-time"));
        }

        return Decision.Emit(stream, request(channel, number));
    }

    /// <summary>
    /// The registration number a request is for (24i): the company card's, which the person must have named on a live channel; for a
    /// disconnect also the one that is connected in the channel's environment, so that an agreement can be ended after the card was
    /// corrected. Else the refusal, whose text gives no number.
    /// </summary>
    /// <param name="reads">The reads.</param>
    /// <param name="channel">The channel.</param>
    /// <param name="named">The number the person named, without spaces around it, or null.</param>
    /// <param name="connected">The connection whose number may be named as well, or null.</param>
    private static (string? Number, TypedError? Refusal) NumberFor(IReadContext reads, EInvoiceChannelInfo channel, string? named, EInvoiceConnectionState? connected)
    {
        if (named is not null && connected is { Connected: true } && connected.Environment == channel.Environment && connected.RegistrationNumber == named)
        {
            return (named, null);
        }

        var company = reads.Context.Company;
        var card = EInvoiceStates.RegistrationNumber(reads.Get<CompanyDetails>(FinanceStreams.CompanyDetails(company)), reads.Get<CompanyState>(FinanceStreams.Company(company)));
        if (card is null)
        {
            return (null, new TypedError(
                EInvoiceErrors.RegistrationNumberMissing,
                "The company has no registration number, and the operator knows a company by it.",
                "registrationNumber",
                "registration-number-required",
                new SuggestedCommand(EInvoicingHandlers.Name<SetCompanyDetails>(), "Enter the company's registration number.")));
        }

        return named == card || (named is null && channel.Environment != EInvoiceEnvironments.Live)
            ? (card, null)
            : (null, new TypedError(
                EInvoiceErrors.RegistrationNumberNotConfirmed,
                named is null
                    ? $"The channel {channel.Code} is connected to the operator's live service; the request must name the company's registration number."
                    : "The request names another registration number than the company has now.",
                "registrationNumber",
                "registration-number-as-on-card"));
    }

    private static Decision RecordResult(RecordEInvoiceConnectionResult c, IReadContext reads)
    {
        var stream = EInvoicingStreams.Connection(reads.Context.Company, c.Channel);
        if (reads.Get<EInvoiceConnectionState>(stream) is not { Pending: { } pending } state)
        {
            return Decision.Refuse(new TypedError(
                EInvoiceErrors.ConnectionNotPending, $"No request to the operator of {c.Channel} waits for an answer.", "channel", "request-pending"));
        }

        var detail = string.IsNullOrWhiteSpace(c.Detail) ? null : c.Detail;
        return Decision.Emit(stream, (c.Accepted, pending) switch
        {
            (false, _) => new EInvoiceChannelConnectionFailed(c.Channel, pending, c.Code ?? EInvoiceErrors.ChannelRejected, c.Message ?? "no reason given"),
            (true, EInvoiceConnectionOperation.Connect) => new EInvoiceChannelConnected(c.Channel, c.Environment, state.PendingSendOnly ?? false, detail, c.ConfirmBy),
            _ => new EInvoiceChannelDisconnected(c.Channel, c.Environment, detail),
        });
    }

    /// <summary>A failure changes only the error: the company stays connected, or not, as it was, with what the operator said then.</summary>
    private static EInvoiceConnectionState? Fold(EInvoiceConnectionState? state, Event @event) => @event switch
    {
        EInvoiceChannelConnectRequested e => (state ?? None(e.Channel)) with { Pending = EInvoiceConnectionOperation.Connect, PendingSendOnly = e.SendOnly, PendingRegistrationNumber = e.RegistrationNumber },
        EInvoiceChannelDisconnectRequested e => (state ?? None(e.Channel)) with { Pending = EInvoiceConnectionOperation.Disconnect, PendingSendOnly = null, PendingRegistrationNumber = e.RegistrationNumber },
        EInvoiceChannelConnected e => new EInvoiceConnectionState(e.Channel, true, e.SendOnly, e.Environment, null, e.Detail, e.ConfirmBy, null, RegistrationNumber: state?.PendingRegistrationNumber),

        // An agreement of another number that was ended says nothing about the one that is connected: that one still runs (24i).
        EInvoiceChannelDisconnected e when state is { Connected: true } && state.Environment == e.Environment && state.RegistrationNumber != state.PendingRegistrationNumber =>
            state with { Pending = null, PendingRegistrationNumber = null, Error = null },
        EInvoiceChannelDisconnected e => new EInvoiceConnectionState(e.Channel, false, false, e.Environment, null, e.Detail, null, null, RegistrationNumber: state?.PendingRegistrationNumber),
        EInvoiceChannelConnectionFailed e => (state ?? None(e.Channel)) with { Pending = null, PendingSendOnly = null, PendingRegistrationNumber = null, Error = new EInvoiceProblem(e.Code, e.Message) },
        _ => state,
    };

    private static EInvoiceConnectionState None(string channel) => new(channel, false, false, null, null, null, null, null);

    private static string Text(EInvoiceConnectionOperation operation) => operation == EInvoiceConnectionOperation.Connect ? "connect" : "disconnect";

    private static async Task<QueryPage> StatusAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        if (await EInvoiceStates.GetAsync<EInvoicingSetup>(scope.State, scope.Tenant, EInvoicingStreams.Setup(scope.Company), cancellationToken).ConfigureAwait(false) is not { } setup)
        {
            return new QueryPage([], null);
        }

        var info = Service<InstalledEInvoiceProviders>(scope)?.Providers.Channel(setup.Channel);
        var channel = Service<IEnumerable<IEInvoiceChannel>>(scope)?.FirstOrDefault(c => c.Code == setup.Channel);
        var environment = info?.Environment ?? channel?.Environment ?? EInvoiceEnvironments.Local;
        var state = info?.Onboards == true
            ? await EInvoiceStates.GetAsync<EInvoiceConnectionState>(scope.State, scope.Tenant, EInvoicingStreams.Connection(scope.Company, setup.Channel), cancellationToken).ConfigureAwait(false) ?? None(setup.Channel)
            : null;

        // What was agreed at the operator's test service is nothing at the live one, nor the other way round (24f).
        var elsewhere = state is not null && state.Environment != environment;
        var number = (await EInvoiceStates.AccountAsync(scope.State, scope.Tenant, scope.Company, cancellationToken).ConfigureAwait(false)).RegistrationNumber;
        var another = state is not null && state.RegistrationNumber != number;
        var register = await RegisterAsync(scope, channel, environment, cancellationToken).ConfigureAwait(false);
        var waiting = await WaitingAsync(scope, cancellationToken).ConfigureAwait(false);
        return new QueryPage(
            [
                new EInvoiceChannelStatusRow(
                    setup.Channel,
                    setup.Channel,
                    environment,
                    state is null ? null : View(state, elsewhere, another),
                    state is null || register is null ? null : !elsewhere && !another && IsConfirmationMissing(state, register),
                    channel?.ReportsStatus,

                    // The mailbox is not built yet (#84).
                    LastReceiveAt: null,
                    LastReceiveError: null,
                    register?.Status.LastSuccessAt,
                    register?.Status.LastSuccessAt is null ? null : register.Status.Count,
                    register?.Status.ErrorMessage,
                    register?.Listed,
                    waiting.Count,
                    waiting.Count == 0 ? null : waiting[0].FirstFailureAt,
                    waiting.Count == 0 ? null : waiting[0].LastError,
                    info?.Receives,
                    number),
            ],
            null);
    }

    /// <param name="state">The connection.</param>
    /// <param name="elsewhere">Whether it was made in another environment than the channel has now.</param>
    /// <param name="another">Whether it was made for another registration number than the card has now.</param>
    private static EInvoiceConnectionView View(EInvoiceConnectionState state, bool elsewhere, bool another)
    {
        var pending = state.Pending is { } operation ? Text(operation) : null;
        var number = state.Connected && !elsewhere ? state.RegistrationNumber : null;
        return elsewhere || another
            ? new EInvoiceConnectionView(false, false, pending, null, null, state.Error?.Message, ConnectedElsewhere: elsewhere && state.Connected, number, ConnectedForAnotherNumber: number is not null)
            : new EInvoiceConnectionView(state.Connected, state.SendOnly, pending, state.Detail, state.ConfirmBy, state.Error?.Message, RegistrationNumber: number);
    }

    /// <summary>
    /// Whether the last day to confirm passed without effect: the receiver list was read after it and does not have a company
    /// that is to receive. A list read before that day says nothing, however late it is now.
    /// </summary>
    private static bool IsConfirmationMissing(EInvoiceConnectionState state, ReceiverCopy register) =>
        state is { Connected: true, SendOnly: false, ConfirmBy: { } confirmBy } && register.Status.LastSuccessAt > confirmBy && register.Listed == false;

    /// <summary>The copy of the channel's receiver list and whether the company is in it (null before the first list); null for a channel without one.</summary>
    private static async Task<ReceiverCopy?> RegisterAsync(ReadScope scope, IEInvoiceChannel? channel, string environment, CancellationToken cancellationToken)
    {
        if (channel is not IEInvoiceReceiverRegister numbers || Service<IEInvoiceReceiverStore>(scope) is not { } store)
        {
            return null;
        }

        var status = await store.StatusAsync(channel.Code, environment, cancellationToken).ConfigureAwait(false);
        if (status.LastSuccessAt is null)
        {
            return new ReceiverCopy(status, null);
        }

        // Under the number the channel's list would have the company with, as for any buyer (decision 9).
        var account = await EInvoiceStates.AccountAsync(scope.State, scope.Tenant, scope.Company, cancellationToken).ConfigureAwait(false);
        var company = await EInvoiceStates.GetAsync<CompanyState>(scope.State, scope.Tenant, FinanceStreams.Company(scope.Company), cancellationToken).ConfigureAwait(false);
        var address = company?.Country is { } country ? new EInvoiceAddress(null, null, null, country) : null;
        var number = EInvoiceRegisterSync.Number(numbers.NumberOf(new EInvoiceParty(company?.Name ?? "", account.RegistrationNumber, account.VatNumber, address, null)));
        return new ReceiverCopy(status, number.Length > 0 && await store.ContainsAsync(channel.Code, environment, number, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>The company's documents that wait, the longest first. A connection request that waits is no document.</summary>
    private static async Task<IReadOnlyList<EInvoiceWaiting>> WaitingAsync(ReadScope scope, CancellationToken cancellationToken) =>
        Service<IEInvoiceWaitStore>(scope) is { } store
            ?
            [
                .. (await store.ListAsync(scope.Tenant, cancellationToken).ConfigureAwait(false))
                    .Where(r => r.Stream.Category != EInvoicingStreams.ConnectionCategory && EInvoicingStreams.CompanyOf(r.Stream.Key) == scope.Company)
                    .OrderBy(r => r.FirstFailureAt),
            ]
            : [];

    private static T? Service<T>(ReadScope scope)
        where T : class => scope.Services?.GetService(typeof(T)) as T;

    private sealed record ReceiverCopy(EInvoiceRegisterStatus Status, bool? Listed);
}
