using NewDay.Kernel;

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
[ContractName("e-invoice.connect-channel")]
[RequiresReason]
[Label("en", "Connect to the operator")]
[Label("et", "Ühenda operaatoriga")]
public sealed record ConnectEInvoiceChannel(
    Guid CommandId,
    [Label("en", "Send only"), Label("et", "Ainult saatmine")] bool SendOnly = false) : Command(CommandId);

/// <summary>
/// Asks the operator of the company's e-invoice channel to end the agreement (decision 24), also when New Day does not know of
/// one. Only a person. Compensated by <see cref="ConnectEInvoiceChannel"/>.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
[ContractName("e-invoice.disconnect-channel")]
[RequiresReason]
[Label("en", "Disconnect from the operator")]
[Label("et", "Lõpeta ühendus operaatoriga")]
public sealed record DisconnectEInvoiceChannel(Guid CommandId) : Command(CommandId);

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
[ContractName("e-invoice.channel-connect-requested")]
[Label("en", "Connection to the operator requested")]
[Label("et", "Operaatoriga ühendamist taotletud")]
public sealed record EInvoiceChannelConnectRequested(
    [Label("en", "Channel"), Label("et", "Kanal")] string Channel,
    [Label("en", "Send only"), Label("et", "Ainult saatmine")] bool SendOnly) : Event;

/// <summary>A person asked to disconnect the company.</summary>
/// <param name="Channel">The channel.</param>
[ContractName("e-invoice.channel-disconnect-requested")]
[Label("en", "Disconnection from the operator requested")]
[Label("et", "Operaatoriga ühenduse lõpetamist taotletud")]
public sealed record EInvoiceChannelDisconnectRequested(
    [Label("en", "Channel"), Label("et", "Kanal")] string Channel) : Event;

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
/// <param name="Error">Why the last request failed, or null.</param>
public sealed record EInvoiceConnectionState(
    string Channel,
    bool Connected,
    bool SendOnly,
    string? Environment,
    EInvoiceConnectionOperation? Pending,
    [UntrustedText("a remote mail server's or e-invoice operator's response")] string? Detail,
    DateTimeOffset? ConfirmBy,
    EInvoiceProblem? Error);

/// <summary>The connection of a channel, as <see cref="EInvoiceChannelStatusRow"/> shows it.</summary>
/// <param name="Connected">Whether the company is connected.</param>
/// <param name="SendOnly">Whether it only sends.</param>
/// <param name="Pending"><c>connect</c> or <c>disconnect</c> while a request has no answer, else null.</param>
/// <param name="Detail">The operator's text on the last acceptance, or null.</param>
/// <param name="ConfirmBy">The last day for what it asks, or null.</param>
/// <param name="Error">Why the last request failed, or null.</param>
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
    [UntrustedText("a remote mail server's or e-invoice operator's response")] [Label("en", "Error"), Label("et", "Viga")] string? Error);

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
    [UntrustedText("a remote mail server's or e-invoice operator's response")] [Label("en", "Waiting because"), Label("et", "Ootamise põhjus")] string? WaitingError);

/// <summary>The handlers, the fold and the read of a company's connection to a channel (decision 24). Not built yet (#84).</summary>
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

    private static Decision Connect(ConnectEInvoiceChannel c, IReadContext reads) => throw new NotImplementedException();

    private static Decision Disconnect(DisconnectEInvoiceChannel c, IReadContext reads) => throw new NotImplementedException();

    private static Decision RecordResult(RecordEInvoiceConnectionResult c, IReadContext reads) => throw new NotImplementedException();

    private static EInvoiceConnectionState? Fold(EInvoiceConnectionState? state, Event @event) => throw new NotImplementedException();

    private static Task<QueryPage> StatusAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken) => throw new NotImplementedException();
}
