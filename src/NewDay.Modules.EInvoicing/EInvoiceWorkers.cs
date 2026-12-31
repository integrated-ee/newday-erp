using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Modules.Documents;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Modules.EInvoicing;

/// <summary>What a worker did with one event or one call.</summary>
public enum EInvoiceOutcomeKind
{
    /// <summary>The event does not concern e-invoicing (or e-invoicing is off for it).</summary>
    Ignored,

    /// <summary>Auto-send: <c>e-invoice.send</c> was committed.</summary>
    Requested,

    /// <summary>Auto-send: the channel does not reach the buyer; nothing recorded.</summary>
    NotAReceiver,

    /// <summary>Auto-send: the rules refused it; the refusal was recorded.</summary>
    AutoSendRefused,

    /// <summary>The channel accepted the attempt; recorded.</summary>
    Sent,

    /// <summary>The attempt failed for good; recorded.</summary>
    Failed,

    /// <summary>The attempt was recorded before; nothing done.</summary>
    AlreadyRecorded,

    /// <summary>A delivery status was recorded.</summary>
    StatusRecorded,

    /// <summary>A received e-invoice was recorded as received.</summary>
    Received,

    /// <summary>A received e-invoice was recorded, with EN 16931 problems.</summary>
    NeedsAttention,

    /// <summary>A received file was recorded as unreadable.</summary>
    Unreadable,

    /// <summary>The message was recorded before (a channel without "mark as read" lists it again).</summary>
    AlreadyReceived,

    /// <summary>The same file came under another message id; refused.</summary>
    DuplicateFile,

    /// <summary>The seller's invoice number was received before; refused.</summary>
    DuplicateNumber,

    /// <summary>The company was polled less than <see cref="EInvoiceInboundWorker.MinimumPollInterval"/> ago; the channel was not called.</summary>
    Throttled,

    /// <summary>The message could not be recorded now (a conflict, the database, a refusal); it is read again on the next poll.</summary>
    Retry,

    /// <summary>Another instance is polling the company right now (it holds the poll lease); the channel was not called.</summary>
    PollInProgress,

    /// <summary>It cannot be sent now; the event waits for its next try (<see cref="EInvoiceDeliveries"/>).</summary>
    Waiting,

    /// <summary>
    /// A sent attempt had no delivery report <see cref="EInvoiceWorkerOptions.SentWindow"/> after its sending and was marked
    /// unconfirmed (spec e-invoice-channel-seams, decision 53).
    /// </summary>
    DeliveryUnconfirmed,

    /// <summary>The operator accepted that the company is connected; recorded (spec e-invoice-channel-seams, decision 24).</summary>
    Connected,

    /// <summary>The operator ended the company's connection; recorded.</summary>
    Disconnected,
}

/// <summary>The result of one worker step.</summary>
/// <param name="Kind">What happened.</param>
/// <param name="DocumentType">The document type, for outbound steps; <c>connection</c> for a connection request.</param>
/// <param name="DocumentNo">The document number, for outbound steps; the channel for a connection request.</param>
/// <param name="MessageId">The channel's message id, for inbound steps.</param>
/// <param name="InboundId">The inbound e-invoice, for inbound steps.</param>
/// <param name="Errors">The refusal's errors, when refused.</param>
public sealed record EInvoiceOutcome(
    EInvoiceOutcomeKind Kind,
    string? DocumentType = null,
    string? DocumentNo = null,
    string? MessageId = null,
    Guid? InboundId = null,
    IReadOnlyList<TypedError>? Errors = null);

/// <summary>Settings of the outbound worker.</summary>
/// <param name="AttachPdf">Wait for and attach the document's rendered PDF (when the documents module is installed); default true.</param>
/// <param name="MaxAttempts">
/// Tries of one event that fail unexpectedly before it is given up (<see cref="EInvoiceRetries"/>); default 5. An unreachable
/// channel does not count here: the event waits up to 24 hours for it (<see cref="EInvoiceDeliveries"/>).
/// </param>
/// <param name="StatusWindow">
/// How long after the last delivery status change the channel is still asked (open question 29, spec e-invoice-channel-seams,
/// decision 54); null for <see cref="DefaultStatusWindow"/>.
/// </param>
/// <param name="Time">The clock for <paramref name="StatusWindow"/> and <paramref name="SentWindow"/>; null for the system clock.</param>
/// <param name="StatusRefreshInterval">
/// The shortest time between two delivery-status refreshes of a company across every instance that shares the leases
/// (spec N112, open question 46); null for <see cref="DefaultStatusRefreshInterval"/>. Applies only to a worker built
/// with a lease store. The hosted worker passes <see cref="EInvoicingServer.StatusRefreshInterval"/> of its poll interval.
/// </param>
/// <param name="Logger">
/// Where a refresh logs what is not a failure of the refresh (spec N122): a lease lost to another instance, a lease that
/// could not be ended. A failure that becomes a waiting send is logged there too, because nobody sees its exception. Null for
/// none.
/// </param>
/// <param name="CallTimeout">
/// How long a send, a receiver check or a question about a delivery may take before the channel counts as unreachable; null for
/// <see cref="DefaultCallTimeout"/>.
/// </param>
/// <param name="SentWindow">
/// How long after its sending an attempt without a delivery report is asked about; then it is marked unconfirmed (spec
/// e-invoice-channel-seams, decision 53). Null for <see cref="DefaultSentWindow"/>.
/// </param>
/// <param name="IndexReadTimeout">
/// How long the delivery status refresh waits, in real time, to read the open deliveries of a company (spec
/// e-invoice-channel-seams, decision 51); null for <see cref="DefaultIndexReadTimeout"/>.
/// </param>
public sealed record EInvoiceWorkerOptions(bool AttachPdf = true, int MaxAttempts = 5, TimeSpan? StatusWindow = null, TimeProvider? Time = null, TimeSpan? StatusRefreshInterval = null, Microsoft.Extensions.Logging.ILogger? Logger = null, TimeSpan? CallTimeout = null, TimeSpan? SentWindow = null, TimeSpan? IndexReadTimeout = null)
{
    /// <summary>The status window when none is given: 30 days.</summary>
    public static TimeSpan DefaultStatusWindow { get; } = TimeSpan.FromDays(30);

    /// <summary>The status refresh interval when none is given: 2 minutes (spec N112).</summary>
    public static TimeSpan DefaultStatusRefreshInterval { get; } = TimeSpan.FromMinutes(2);

    /// <summary>The time limit of a call when none is given: 3 minutes (spec e-invoice-channel-seams, decision 11).</summary>
    public static TimeSpan DefaultCallTimeout { get; } = TimeSpan.FromMinutes(3);

    /// <summary>The sent window when none is given: 7 days (spec e-invoice-channel-seams, decision 53).</summary>
    public static TimeSpan DefaultSentWindow { get; } = TimeSpan.FromDays(7);

    /// <summary>The time limit of reading the open deliveries when none is given: 30 seconds (spec e-invoice-channel-seams, decision 51).</summary>
    public static TimeSpan DefaultIndexReadTimeout { get; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// Sends e-invoices (spec §4, §5, §5a): reacts to <c>e-invoice.send-requested</c> (serialize, store, attach the PDF, call
/// the channel, record), to <c>sales.invoice-posted</c> and <c>sales.credit-memo-posted</c> that carry the auto-send
/// marker <c>e-invoice.auto-send-requested</c> (auto-send; the marker event itself is not a trigger), and polls delivery
/// status. It also connects a company to its channel's operator and disconnects it, when a person asked (decision 24 of spec
/// e-invoice-channel-seams). Runs as the system actor <see cref="Actor"/>; every command it issues has an id derived from its trigger, so
/// a redelivery is a retry. A marked posting ends as a send request, as "not a receiver" or as a refusal on the document. On a
/// channel with a receiver register the register's copy decides, never a call (spec e-invoice-channel-seams, decision 9).
/// </summary>
public sealed partial class EInvoiceOutboundWorker
{
    private readonly IKernel _kernel;
    private readonly IStateStore _state;
    private readonly ContentStore _content;
    private readonly EInvoiceProviderSet _providers;
    private readonly IReadOnlyList<IEInvoiceChannel> _channels;
    private readonly TenantId _tenant;
    private readonly EInvoiceWorkerOptions _options;
    private readonly IEInvoiceReceiverStore _receivers;
    private readonly EInvoiceCallPause? _pause;
    private readonly IEInvoicePollLeases? _leases;
    private readonly string? _holder;

    /// <summary>
    /// When this worker last finished a refresh of each company: the time it started (spec e-invoice-channel-seams, decision 52).
    /// None before its first, so a server that has just started asks about every open delivery once.
    /// </summary>
    private readonly ConcurrentDictionary<CompanyId, DateTimeOffset> _refreshed = new();

    /// <summary>Where the refresh reads the open deliveries; found on first use (<see cref="OpenDeliveryStore"/>).</summary>
    private IReadModelStore? _openDeliveries;

    /// <summary>
    /// When this worker last logged that open deliveries of a company went through a channel it has no connection for
    /// (spec e-invoice-channel-seams, decision 53, ES166a): at most once a day.
    /// </summary>
    private readonly ConcurrentDictionary<(CompanyId Company, string Channel), DateTimeOffset> _unconnectedLogged = new();

    /// <summary>The end of a text about a send that is given up although the channel may have the document (spec e-invoice-channel-seams, decision 12).</summary>
    private const string ArrivalUnknown = ". It is not known whether the e-invoice arrived.";

    /// <summary>The end of a text about a posting that is not sent automatically.</summary>
    private const string NotSentAutomatically = ", so the invoice was not sent automatically.";

    /// <summary>
    /// Why a send request from before #925 is not sent by itself (spec e-invoice-channel-seams, decision 11a): it does not say
    /// which environment it was asked in, and an earlier version may have sent it.
    /// </summary>
    private const string EnvironmentNotRecorded =
        "The request does not say which environment of the channel it was made in, because an earlier version did not record it, so it was not sent by itself"
        + ArrivalUnknown + " Ask the operator or the buyer before sending it again.";

    /// <summary>
    /// Why a pending request without a waiting row is not sent again a day or more after it was asked for (spec
    /// e-invoice-channel-seams, decision 11a as changed on 23 Dec 2026).
    /// </summary>
    private const string LostRow =
        "The request was made more than 24 hours ago and could not be completed. A try of it may have reached the channel, so it was not sent again by itself"
        + ArrivalUnknown + " Ask the operator or the buyer before sending it again.";

    /// <summary>Creates the worker.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <param name="state">The state store.</param>
    /// <param name="content">The content store (XML out, PDF in).</param>
    /// <param name="providers">The installed formats and channel descriptions (<see cref="EInvoiceProviders.Of"/>).</param>
    /// <param name="channels">The channels' I/O implementations.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="options">Settings; null for the defaults.</param>
    /// <param name="receivers">The copies of the channels' receiver registers; null for one in memory.</param>
    /// <param name="pause">The pause after an unreachable answer, shared by the process's workers; null for never paused.</param>
    public EInvoiceOutboundWorker(
        IKernel kernel,
        IStateStore state,
        ContentStore content,
        EInvoiceProviderSet providers,
        IReadOnlyList<IEInvoiceChannel> channels,
        TenantId tenant,
        EInvoiceWorkerOptions? options = null,
        IEInvoiceReceiverStore? receivers = null,
        EInvoiceCallPause? pause = null)
    {
        _kernel = kernel ?? throw new ArgumentNullException(nameof(kernel));
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _content = content ?? throw new ArgumentNullException(nameof(content));
        _providers = providers ?? throw new ArgumentNullException(nameof(providers));
        _channels = channels ?? throw new ArgumentNullException(nameof(channels));
        _tenant = tenant;
        _options = options ?? new EInvoiceWorkerOptions();
        _receivers = receivers ?? new InMemoryEInvoiceReceiverStore();
        _pause = pause;
    }

    /// <summary>
    /// Creates a worker whose delivery-status refreshes share a lease and throttle with other instances (spec N112–N119,
    /// #307): a refresh asks the channel only with a <see cref="EInvoiceLeaseKind.DeliveryStatus"/> lease from
    /// <paramref name="leases"/>; while another instance refreshes the company it answers
    /// <see cref="EInvoiceOutcomeKind.PollInProgress"/>, and within <see cref="EInvoiceWorkerOptions.StatusRefreshInterval"/>
    /// of the company's last refresh on any instance <see cref="EInvoiceOutcomeKind.Throttled"/>, without calling the
    /// channel. A long refresh renews its lease before asking about each attempt and stops when the lease is lost; the
    /// lease is ended when the refresh ends, also when the channel fails. A company with nothing to ask about takes no
    /// lease. Workers built without a lease store are not throttled (N31).
    /// </summary>
    /// <param name="kernel">The kernel.</param>
    /// <param name="state">The state store.</param>
    /// <param name="content">The content store (XML out, PDF in).</param>
    /// <param name="providers">The installed formats and channel descriptions (<see cref="EInvoiceProviders.Of"/>).</param>
    /// <param name="channels">The channels' I/O implementations.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="options">Settings; null for the defaults. <see cref="EInvoiceWorkerOptions.Time"/> is the leases' clock.</param>
    /// <param name="leases">The leases shared by every instance.</param>
    /// <param name="holder">This instance's name in the lease (for diagnostics).</param>
    /// <param name="receivers">The copies of the channels' receiver registers; null for one in memory.</param>
    /// <param name="pause">The pause after an unreachable answer, shared by the process's workers; null for never paused.</param>
    public EInvoiceOutboundWorker(
        IKernel kernel,
        IStateStore state,
        ContentStore content,
        EInvoiceProviderSet providers,
        IReadOnlyList<IEInvoiceChannel> channels,
        TenantId tenant,
        EInvoiceWorkerOptions? options,
        IEInvoicePollLeases leases,
        string holder,
        IEInvoiceReceiverStore? receivers = null,
        EInvoiceCallPause? pause = null)
        : this(kernel, state, content, providers, channels, tenant, options, receivers, pause)
    {
        ArgumentNullException.ThrowIfNull(leases);
        ArgumentException.ThrowIfNullOrWhiteSpace(holder);
        _leases = leases;
        _holder = holder;
    }

    /// <summary>The system actor the worker commits as.</summary>
    public static Actor Actor { get; } = new("e-invoicing.send", ActorKind.System);

    /// <summary>
    /// Awaited right before a send or a receiver check. The server asks here whether it still holds the lease that lets one
    /// instance send at a time; when it throws, nothing is called. Null for no question.
    /// </summary>
    internal Func<CancellationToken, Task>? BeforeCall { get; init; }

    /// <summary>The id of the <c>e-invoice.send</c> an auto-send of a posting runs, derived from the tenant and the posting event (<c>DerivedIds.For</c>).</summary>
    /// <param name="tenant">The tenant the posting belongs to.</param>
    /// <param name="posting">The posting event.</param>
    public static Guid AutoSendCommandId(TenantId tenant, RecordedEvent posting) => EInvoiceIds.Derive(tenant, posting, "auto-send");

    /// <summary>The id of the command that records a send request's result, also the channel's message key, derived from the tenant and the request event (<c>DerivedIds.For</c>).</summary>
    /// <param name="tenant">The tenant the request belongs to.</param>
    /// <param name="sendRequested">The <c>e-invoice.send-requested</c> event.</param>
    public static Guid RecordCommandId(TenantId tenant, RecordedEvent sendRequested) => EInvoiceIds.Derive(tenant, sendRequested, "record");

    /// <summary>The file id given to the format: at most 20 characters, derived from the tenant and the request event.</summary>
    /// <param name="tenant">The tenant the request belongs to.</param>
    /// <param name="sendRequested">The <c>e-invoice.send-requested</c> event.</param>
    public static string FileId(TenantId tenant, RecordedEvent sendRequested) => FileIdOf(RecordCommandId(tenant, sendRequested));

    /// <summary>
    /// A file id of a message key: 20 lowercase hex characters of its SHA-256 (80 bits), the same on every retry, so a
    /// channel that wants a short unique file id per message can use the one the format wrote.
    /// </summary>
    /// <param name="messageKey">The message key.</param>
    public static string FileIdOf(Guid messageKey) => Convert.ToHexStringLower(SHA256.HashData(messageKey.ToByteArray()))[..20];

    /// <summary>Handles one committed event.</summary>
    /// <param name="recorded">The event.</param>
    /// <param name="cancellationToken">Cancels the step.</param>
    /// <exception cref="EInvoiceChannelUnavailableException">The channel is unreachable; nothing was recorded, and its pause started.</exception>
    /// <exception cref="EInvoiceCallPausedException">The channel is paused: it was not called and nothing was recorded.</exception>
    /// <exception cref="EInvoiceReceiversUnknownException">The channel's receiver register was never read, so an automatic send cannot be decided; nothing was recorded.</exception>
    /// <exception cref="EInvoicePdfNotReadyException">The PDF is not rendered yet; nothing was sent.</exception>
    /// <exception cref="EInvoicePdfMissingException">The PDF could not be made, or was asked for again and is not made yet; nothing was sent, and the channel was not called.</exception>
    public Task<EInvoiceOutcome> HandleAsync(RecordedEvent recorded, CancellationToken cancellationToken = default) =>
        HandleAsync(recorded, mayCall: true, madeFor: null, mayAskForPdf: true, cancellationToken);

    /// <summary>Handles one committed event, which may have waited.</summary>
    /// <param name="recorded">The event.</param>
    /// <param name="mayCall">False to do everything but a call to a channel; where one is needed, <see cref="EInvoiceCallPausedException"/> is thrown as in a pause.</param>
    /// <param name="madeFor">
    /// The environment the event waited for (<see cref="EInvoiceWaiting.Environment"/>): when the channel has another one now, the
    /// event ends without a call. Null for an event that did not wait: a send request then goes by the environment it was asked in
    /// (<see cref="EInvoiceSendRequested.Environment"/>), and one that does not say it fails (decision 11a).
    /// </param>
    /// <param name="mayAskForPdf">False on the try that gives up: a PDF that could not be made is not asked for again (decision 14a).</param>
    /// <param name="cancellationToken">Cancels the step.</param>
    internal async Task<EInvoiceOutcome> HandleAsync(RecordedEvent recorded, bool mayCall, string? madeFor, bool mayAskForPdf, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        if (EInvoicingStreams.CompanyOf(recorded.Stream.Key) is not { } company)
        {
            return new EInvoiceOutcome(EInvoiceOutcomeKind.Ignored);
        }

        if (ConnectionOf(recorded) is { } connection)
        {
            return await ConnectionAsync(company, recorded, connection, mayCall, cancellationToken).ConfigureAwait(false);
        }

        if (RequestOf(recorded) is { } request)
        {
            return await SendAsync(company, recorded, request, mayCall, madeFor, mayAskForPdf, cancellationToken).ConfigureAwait(false);
        }

        return PostingOf(recorded) is { } posting
            ? await AutoSendAsync(company, recorded, posting, mayCall, madeFor, cancellationToken).ConfigureAwait(false)
            : new EInvoiceOutcome(EInvoiceOutcomeKind.Ignored);
    }

    /// <summary>
    /// Records an event the subscriber gave up on after its last try (<see cref="EInvoiceRetries"/>): a send request as failed,
    /// a posting with the auto-send marker as a refused automatic send. A posting without the marker is never recorded.
    /// </summary>
    /// <param name="recorded">The event.</param>
    /// <param name="reason">The last exception.</param>
    /// <param name="cancellationToken">Cancels the step.</param>
    public async Task<EInvoiceOutcome> GiveUpAsync(RecordedEvent recorded, Exception reason, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        ArgumentNullException.ThrowIfNull(reason);

        // An unreachable channel is channel-unavailable, and an answer that never came does not say whether the e-invoice
        // did. Anything else that kept failing (the file could not be made) is channel-rejected, so a person sees it and can
        // send again. A PDF that is not there never comes here: it waits (decision 14a).
        var unreachable = reason is EInvoiceChannelUnavailableException;
        var code = unreachable ? EInvoiceErrors.ChannelUnavailable : EInvoiceErrors.ChannelRejected;
        if (ConnectionOf(recorded) is { } connection)
        {
            return await GiveUpConnectionAsync(recorded, connection, code, unreachable ? "The channel could not be reached" : "Asking the operator failed", EInvoiceCause.Of(reason), cancellationToken).ConfigureAwait(false);
        }

        var what = unreachable ? "The channel could not be reached" : $"Sending the e-invoice failed ({EInvoiceCause.Of(reason)})";
        var arrival = unreachable ? ArrivalUnknown : await ArrivalAsync(recorded, cancellationToken).ConfigureAwait(false);
        var last = unreachable ? $" Last error: {EInvoiceCause.Of(reason)}" : "";
        return await GiveUpAsync(recorded, new EInvoiceProblem(code, what + arrival + last), new EInvoiceProblem(code, what + NotSentAutomatically + last), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Records an event that waited <see cref="EInvoiceDeliveries.GiveUpAfter"/> and cannot be sent now either (spec
    /// e-invoice-channel-seams, decision 12). The document shows the last cause, whatever it was.
    /// </summary>
    /// <param name="recorded">The event.</param>
    /// <param name="cause">Why the last try failed (<see cref="EInvoiceCause"/>).</param>
    /// <param name="cancellationToken">Cancels the step.</param>
    /// <param name="answered">For a connection request: whether the operator had answered, and that could not be recorded.</param>
    internal Task<EInvoiceOutcome> GiveUpWaitingAsync(RecordedEvent recorded, string cause, CancellationToken cancellationToken, bool answered = false) => ConnectionOf(recorded) is { } connection
        ? GiveUpConnectionAsync(
            recorded,
            connection,
            EInvoiceErrors.ChannelUnavailable,
            answered
                ? "The operator answered, but the answer could not be stored within 24 hours, so the request was given up"
                : "The request could not be completed within 24 hours, so it was given up",
            cause,
            cancellationToken)
        : GiveUpAsync(
        recorded,
        new EInvoiceProblem(EInvoiceErrors.ChannelUnavailable, $"The channel did not confirm the e-invoice within 24 hours, so sending was given up{ArrivalUnknown} Last error: {cause}"),
        new EInvoiceProblem(EInvoiceErrors.ReceiverCheckUnavailable, $"{EInvoiceTexts.ReceiverCheckUnavailable} Last error: {cause}"),
        cancellationToken);

    /// <summary>
    /// Records a send request that waited <see cref="EInvoiceDeliveries.GiveUpAfter"/> for its PDF, which still cannot be
    /// made (spec e-invoice-channel-seams, decision 14a): failed with <see cref="EInvoiceErrors.PdfRequired"/>, saying why, and
    /// that it was not sent when no try of its attempt ever came as far as the channel. One may have: an earlier try that had
    /// the PDF, which is gone from the store since, or one of a version that sent without a PDF. Then it says that it is not
    /// known whether the e-invoice arrived, as after a channel failure (decision 12). Any other event ends as
    /// <see cref="GiveUpWaitingAsync"/> ends it.
    /// </summary>
    /// <param name="recorded">The event.</param>
    /// <param name="cause">Why the PDF could not be made (<see cref="EInvoiceCause"/>).</param>
    /// <param name="cancellationToken">Cancels the step.</param>
    internal async Task<EInvoiceOutcome> GiveUpWithoutPdfAsync(RecordedEvent recorded, string cause, CancellationToken cancellationToken)
    {
        if (RequestOf(recorded) is null)
        {
            return await GiveUpWaitingAsync(recorded, cause, cancellationToken).ConfigureAwait(false);
        }

        var arrival = await ArrivalAsync(recorded, cancellationToken).ConfigureAwait(false);
        var problem = new EInvoiceProblem(EInvoiceErrors.PdfRequired, $"The PDF could not be made within 24 hours{arrival} Last error: {cause}");
        return await GiveUpAsync(recorded, problem, problem, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Records a pending send request that has no waiting row and is found when it was asked for
    /// <see cref="EInvoiceDeliveries.GiveUpAfter"/> ago or longer, while a try of its attempt may have reached the channel
    /// (<see cref="MayHaveBeenCalledAsync"/>): failed with <see cref="EInvoiceErrors.ChannelUnavailable"/>, without a call (spec
    /// e-invoice-channel-seams, decision 11a as changed on 23 Dec 2026). The channel may no longer know its key and would take
    /// the same file as a second e-invoice.
    /// </summary>
    /// <param name="recorded">The request.</param>
    /// <param name="cancellationToken">Cancels the step.</param>
    internal Task<EInvoiceOutcome> GiveUpLostRowAsync(RecordedEvent recorded, CancellationToken cancellationToken)
    {
        if (ConnectionOf(recorded) is { } connection)
        {
            return GiveUpConnectionAsync(recorded, connection, EInvoiceErrors.ChannelUnavailable, "The request was made more than 24 hours ago and could not be completed, so it was given up", null, cancellationToken);
        }

        var problem = new EInvoiceProblem(EInvoiceErrors.ChannelUnavailable, LostRow);
        return GiveUpAsync(recorded, problem, problem, cancellationToken);
    }

    /// <summary>
    /// Whether a try of a send request's attempt may have reached the channel: the bytes of the attempt are pinned right before
    /// its first call (<see cref="PinOf"/>), so without the pin it has not. Thrown when the content store cannot say. A connection
    /// request leaves no pin, so nobody can say that it has not.
    /// </summary>
    /// <param name="recorded">The request.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    internal async Task<bool> MayHaveBeenCalledAsync(RecordedEvent recorded, CancellationToken cancellationToken) =>
        ConnectionOf(recorded) is not null
        || (EInvoicingStreams.CompanyOf(recorded.Stream.Key) is { } company
        && await _content.PinnedAsync(_tenant, company, PinOf(RecordCommandId(_tenant, recorded)), cancellationToken).ConfigureAwait(false) is not null);

    private async Task<EInvoiceOutcome> GiveUpAsync(RecordedEvent recorded, EInvoiceProblem failure, EInvoiceProblem refusal, CancellationToken cancellationToken)
    {
        if (EInvoicingStreams.CompanyOf(recorded.Stream.Key) is not { } company)
        {
            return new EInvoiceOutcome(EInvoiceOutcomeKind.Ignored);
        }

        if (RequestOf(recorded) is { } request)
        {
            return await IsPendingAsync(company, request, cancellationToken).ConfigureAwait(false)
                ? await FailAsync(company, recorded, request, failure, cancellationToken).ConfigureAwait(false)
                : new EInvoiceOutcome(EInvoiceOutcomeKind.AlreadyRecorded, request.DocumentType, request.DocumentNo);
        }

        if (PostingOf(recorded) is not { } posting || !await IsMarkedAsync(company, posting, cancellationToken).ConfigureAwait(false))
        {
            return new EInvoiceOutcome(EInvoiceOutcomeKind.Ignored);
        }

        return await IsDecidedAsync(company, posting, cancellationToken).ConfigureAwait(false)
            ? posting.Ends(EInvoiceOutcomeKind.AlreadyRecorded)
            : await RefuseAsync(company, recorded, posting, [refusal], cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The channel an event's document goes through: the request's, or for a posting the one the company uses now; null when there is none.</summary>
    /// <param name="recorded">The event.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    internal async Task<string?> ChannelOfAsync(RecordedEvent recorded, CancellationToken cancellationToken) =>
        ConnectionOf(recorded)?.Channel is { } connected ? connected
        : RequestOf(recorded) is { } request ? request.Channel
        : EInvoicingStreams.CompanyOf(recorded.Stream.Key) is { } company
            ? (await EInvoiceStates.GetAsync<EInvoicingSetup>(_state, _tenant, EInvoicingStreams.Setup(company), cancellationToken).ConfigureAwait(false))?.Channel
        : null;

    /// <summary>
    /// The environment an event that has to wait is kept for: the one a send request or a connection request was made in
    /// (decisions 11 and 24, #925), else the one its channel has now.
    /// </summary>
    /// <param name="recorded">The event.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    internal async Task<string> EnvironmentOfAsync(RecordedEvent recorded, CancellationToken cancellationToken) =>
        MadeIn(recorded)
        ?? (await ChannelOfAsync(recorded, cancellationToken).ConfigureAwait(false) is { } code && Channel(code) is { } channel ? channel.Environment : EInvoiceEnvironments.Local);

    /// <summary>
    /// Every send request of the tenant that is still pending, as its stream and its attempt, page by page to the end (spec
    /// e-invoice-channel-seams, decision 11a), and every connection request, as its stream and its version.
    /// </summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    internal async Task<IReadOnlyList<(StreamId Stream, long Number)>> PendingRequestsAsync(CancellationToken cancellationToken) =>
        [.. await PendingSendsAsync(cancellationToken).ConfigureAwait(false), .. await PendingConnectionsAsync(cancellationToken).ConfigureAwait(false)];

    /// <summary>Whether an event is the pending request that <see cref="PendingRequestsAsync"/> named by its number.</summary>
    /// <param name="recorded">An event of the request's stream.</param>
    /// <param name="number">The number.</param>
    internal static bool IsRequest(RecordedEvent recorded, long number) =>
        ConnectionOf(recorded) is not null ? recorded.Version == number : RequestOf(recorded) is { } request && request.Attempt == number;

    /// <summary>The environment a pending request says it was made in, or null when it does not (decision 11a).</summary>
    /// <param name="recorded">The request.</param>
    internal static string? MadeIn(RecordedEvent recorded) => ConnectionOf(recorded)?.Environment ?? RequestOf(recorded)?.Environment;

    private Task<IReadOnlyList<(StreamId Stream, long Number)>> PendingSendsAsync(CancellationToken cancellationToken) =>
        EInvoiceStates.KeepAsync<(StreamId Stream, long Number)>(
            _state,
            _tenant,
            EInvoicingStreams.OutboundCategory,
            row => row.State is OutboundEInvoiceState { Status: OutboundEInvoiceStatus.Requested } state
                && state.Attempts.LastOrDefault(a => a.Status == OutboundEInvoiceStatus.Requested) is { } attempt
                    ? (row.Stream, attempt.Attempt)
                    : null,
            cancellationToken);

    /// <summary>Whether the event is a connection request (decision 24).</summary>
    /// <param name="recorded">The event.</param>
    internal static bool IsConnectionRequest(RecordedEvent recorded) => ConnectionOf(recorded) is not null;

    /// <summary>Whether a send request's attempt or a connection request is still pending; false for any other event.</summary>
    /// <param name="recorded">The event.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    internal async Task<bool> IsPendingAsync(RecordedEvent recorded, CancellationToken cancellationToken) =>
        ConnectionOf(recorded) is not null
            ? await IsPendingConnectionAsync(recorded, cancellationToken).ConfigureAwait(false)
            : RequestOf(recorded) is { } request
                && EInvoicingStreams.CompanyOf(recorded.Stream.Key) is { } company
                && await IsPendingAsync(company, request, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Logs a pending send request that could not get its waiting row now, for a reason that may pass: once, at the first such
    /// failure, not at each look after it.
    /// </summary>
    /// <param name="stream">The request's stream.</param>
    /// <param name="cause">Why (<see cref="EInvoiceCause.ForLog"/>).</param>
    internal void LogNotRecovered(StreamId stream, string cause)
    {
        if (_options.Logger is { } logger)
        {
            EInvoiceWorkerLog.NotRecovered(logger, RequestIn(stream), stream, cause);
        }
    }

    /// <summary>
    /// Logs, once, a pending send request that cannot be looked at until the server starts again (its stream has no send request,
    /// or holds an event of a module that is not installed), so the recoveries leave it out.
    /// </summary>
    /// <param name="stream">The request's stream.</param>
    /// <param name="cause">Why (<see cref="EInvoiceCause.ForLog"/>).</param>
    internal void LogLeftOut(StreamId stream, string cause)
    {
        if (_options.Logger is { } logger)
        {
            EInvoiceWorkerLog.LeftOut(logger, RequestIn(stream), stream, cause);
        }
    }

    /// <summary>What a stream's pending request is called in the log.</summary>
    private static string RequestIn(StreamId stream) => stream.Category == EInvoicingStreams.ConnectionCategory ? "connection request" : "send request";

    /// <summary>The document an event is about, or the channel of a connection request; nulls when the worker has nothing to do with it.</summary>
    /// <param name="recorded">The event.</param>
    internal static (string? Type, string? No) DocumentOf(RecordedEvent recorded) =>
        ConnectionOf(recorded) is { } connection ? (ConnectionType, connection.Channel)
        : RequestOf(recorded) is { } request ? (request.DocumentType, request.DocumentNo)
        : PostingOf(recorded) is { } posting ? (posting.DocumentType, posting.DocumentNo)
        : default;

    /// <summary>
    /// Why a send waits, or was not sent, when its PDF never came and nothing says why: only that it was not made (spec
    /// e-invoice-channel-seams, decision 14a, ES29v9 and ES29v10).
    /// </summary>
    /// <param name="recorded">The event.</param>
    internal static string PdfNotMade(RecordedEvent recorded) => $"The PDF of {DocumentOf(recorded).No ?? "the document"} was not made.";

    /// <summary>Logs a try of a waiting event that failed for another reason than an unreachable channel; its row keeps only the cause.</summary>
    /// <param name="stream">The event's stream.</param>
    /// <param name="version">The event's version.</param>
    /// <param name="next">When it is tried again.</param>
    /// <param name="cause">The failure, as it may be logged.</param>
    internal void LogStillWaiting(StreamId stream, long version, DateTimeOffset next, string cause)
    {
        if (_options.Logger is { } logger)
        {
            EInvoiceWorkerLog.StillWaiting(logger, stream, version, stream.Category == EInvoicingStreams.ConnectionCategory ? "completed" : "sent", next, cause);
        }
    }

    /// <summary>Logs that a waiting event is still there after its 24 hours, which no document shows: a person should look.</summary>
    /// <param name="stream">The event's stream.</param>
    /// <param name="version">The event's version.</param>
    /// <param name="hours">How long it has waited.</param>
    /// <param name="cause">Why (<see cref="EInvoiceCause.ForLog"/>).</param>
    internal void LogWaitsTooLong(StreamId stream, long version, int hours, string cause)
    {
        if (_options.Logger is { } logger)
        {
            EInvoiceWorkerLog.WaitsTooLong(logger, stream, version, hours, cause);
        }
    }

    /// <summary>Logs that a waiting event was given up because the log does not have it: no document can show that.</summary>
    /// <param name="stream">The event's stream.</param>
    /// <param name="version">The event's version.</param>
    internal void LogEventMissing(StreamId stream, long version)
    {
        if (_options.Logger is { } logger)
        {
            EInvoiceWorkerLog.EventMissing(logger, stream, version);
        }
    }

    /// <summary>
    /// Asks the channel about the company's open deliveries that are due and records what changed (spec N31; spec
    /// e-invoice-channel-seams, decisions 50 to 56). It reads only the open deliveries (<see cref="EInvoicingReadNames.OpenDeliveries"/>),
    /// and of them only the states of those that are due: under an hour old at every refresh, then at the first refresh after
    /// each full hour of their age, from a day on after each full day, counted from their last change. A sent attempt without a
    /// report is asked about once more <see cref="EInvoiceWorkerOptions.SentWindow"/> after its sending and, when the channel
    /// still knows nothing, marked unconfirmed; one sent to another environment is marked then, without a call, and one through
    /// a channel this server has no connection for is not asked about or marked, and is logged once a day. A channel that does
    /// not answer is asked nothing more in the refresh; the others are, and then its failure is raised. The open deliveries are
    /// read within <see cref="EInvoiceWorkerOptions.IndexReadTimeout"/>: when they cannot be, the refresh logs a warning and
    /// returns without asking or failing. With a lease store (spec N112–N119, #307), the channel is asked only under the
    /// company's <see cref="EInvoiceLeaseKind.DeliveryStatus"/> lease: one <see cref="EInvoiceOutcomeKind.PollInProgress"/> while
    /// another instance refreshes it, one <see cref="EInvoiceOutcomeKind.Throttled"/> within
    /// <see cref="EInvoiceWorkerOptions.StatusRefreshInterval"/> of its last refresh; nothing to ask about takes no lease. A
    /// refresh that is throttled, loses its lease, cannot read the open deliveries or gets no answer from a channel has not
    /// finished: what was due in it stays due.
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="cancellationToken">Cancels the step.</param>
    /// <exception cref="EInvoiceChannelUnavailableException">
    /// A channel is unreachable (the first failure, when more than one did not answer); the other channels were asked, what was
    /// recorded stays, and what was due stays due.
    /// </exception>
    public async Task<IReadOnlyList<EInvoiceOutcome>> RefreshStatusesAsync(CompanyId company, CancellationToken cancellationToken = default)
    {
        var now = Now();

        // Reading our own state costs the operator nothing: decide what to ask before taking a lease (N117).
        var (questions, marked) = await QuestionsAsync(company, now, cancellationToken).ConfigureAwait(false);
        if (questions is null)
        {
            // The open deliveries could not be read (logged): nothing was asked or marked, and the refresh has not finished.
            return marked;
        }

        if (questions.Count == 0)
        {
            Refreshed(company, now);
            return marked;
        }

        if (_leases is null || _holder is null)
        {
            var (asked, finished) = await AskAsync(company, questions, null, cancellationToken).ConfigureAwait(false);
            return Ended(company, now, finished, marked, asked);
        }

        // One refresh of a company at a time on any instance, and at most one per interval, also when the last one
        // failed: a refresh counts from the moment it is granted (N112, N113, N116). What was due stays due.
        var grant = await _leases.TryBeginAsync(
            EInvoiceLeaseKind.DeliveryStatus,
            _tenant,
            company,
            _holder,
            Now(),
            _options.StatusRefreshInterval ?? EInvoiceWorkerOptions.DefaultStatusRefreshInterval,
            EInvoiceInboundWorker.PollLeaseDuration,
            cancellationToken).ConfigureAwait(false);
        switch (grant.Decision)
        {
            case EInvoicePollDecision.Throttled:
                return [.. marked, new EInvoiceOutcome(EInvoiceOutcomeKind.Throttled)];
            case EInvoicePollDecision.Leased:
                return [.. marked, new EInvoiceOutcome(EInvoiceOutcomeKind.PollInProgress)];
        }

        var lease = new HeldLease(_leases, grant.Lease ?? throw new InvalidOperationException("A granted status lease must come with the lease."));
        (IReadOnlyList<EInvoiceOutcome> Outcomes, bool Finished) answered;
        try
        {
            answered = await AskAsync(company, questions, lease, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // The lease is released also when the channel fails; the start still counts towards the interval (N116). The
            // caller sees the refresh's failure, not a failure to end the lease (N122).
            await EndQuietlyAsync(company, lease).ConfigureAwait(false);
            throw;
        }

        // The statuses were asked and recorded: a lease that cannot be ended now expires on its own and does not make
        // the refresh fail (N122).
        await EndQuietlyAsync(company, lease).ConfigureAwait(false);
        return Ended(company, now, answered.Finished, marked, answered.Outcomes);
    }

    /// <summary>
    /// The open deliveries of the company that are due at <paramref name="now"/> (decisions 51 and 52) and that the channel can be
    /// asked about, with the channel to ask; and the outcomes of marking, without a call, the due ones sent to another environment
    /// once <see cref="EInvoiceWorkerOptions.SentWindow"/> has passed (decision 53). Null questions when the open deliveries could
    /// not be read (logged).
    /// </summary>
    private async Task<(List<StatusQuestion>? Questions, List<EInvoiceOutcome> Marked)> QuestionsAsync(CompanyId company, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var sentWindow = _options.SentWindow ?? EInvoiceWorkerOptions.DefaultSentWindow;
        var since = _refreshed.TryGetValue(company, out var finished) ? finished : (DateTimeOffset?)null;
        var marked = new List<EInvoiceOutcome>();
        if (await OpenDeliveriesAsync(company, now, cancellationToken).ConfigureAwait(false) is not { } open)
        {
            return (null, marked);
        }

        var questions = new List<StatusQuestion>();
        var unconnected = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var row in open.Where(r => IsDue(r, now, since, sentWindow)))
        {
            // The row says what is due; the state says what is asked: the latest attempt that reached the channel, while it is
            // open. A status may change again (delivered, then rejected by the buyer, then delivered after all), and each change
            // is recorded. An e-invoice sent again or marked since the row was written is skipped.
            var stream = EInvoicingStreams.Outbound(company, row.DocumentType, row.DocumentNo);
            if (await _state.GetStateAsync(_tenant, stream, cancellationToken).ConfigureAwait(false) is not { State: OutboundEInvoiceState { Attempts: [.., var attempt] } state } read
                || attempt.Attempt != row.Attempt
                || attempt.Status is not (OutboundEInvoiceStatus.Sent or OutboundEInvoiceStatus.Delivered or OutboundEInvoiceStatus.ReceiverRejected))
            {
                continue;
            }

            // A sending without a report is asked about once more when its sent window has passed (decision 53).
            var lastQuestion = attempt.Status == OutboundEInvoiceStatus.Sent && row.Status == OutboundEInvoiceStatus.Sent && now - row.At >= sentWindow;

            // No connection for its channel: it may be missing only its settings, so the attempt is neither asked about nor
            // marked, and stays due until the connection is back (decision 53, ES166a).
            var channel = Channel(attempt.Channel);
            if (attempt.MessageId is { Length: > 0 } && channel is null)
            {
                unconnected[attempt.Channel] = unconnected.GetValueOrDefault(attempt.Channel) + 1;
                continue;
            }

            // Only in the environment it was sent to: a message id means nothing in another one, or another document (spec
            // e-invoice-channel-seams, decision 2).
            if (attempt.MessageId is { Length: > 0 } && channel is not null && (attempt.Environment ?? EInvoiceEnvironments.Local) == channel.Environment)
            {
                questions.Add(new StatusQuestion(stream, read.Version, state, attempt, channel, lastQuestion));
            }
            else if (lastQuestion && await UnconfirmAsync(company, stream, state, attempt, cancellationToken).ConfigureAwait(false) is { } unconfirmed)
            {
                // No report can come through this server: marked at the same point, without a call and without a lease.
                marked.Add(unconfirmed);
            }
        }

        foreach (var (code, count) in unconnected)
        {
            LogUnconnected(company, code, count, now);
        }

        return (questions, marked);
    }

    /// <summary>
    /// The open deliveries of the company (decision 51), read within <see cref="EInvoiceWorkerOptions.IndexReadTimeout"/> of real
    /// time; null, with a warning, when they could not be read in that time (a catch-up waits while a transaction elsewhere on the
    /// server holds the log back) or at all (an event of a module no longer installed stops it).
    /// </summary>
    private async Task<IReadOnlyList<EInvoiceOpenDelivery>?> OpenDeliveriesAsync(CompanyId company, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var limit = _options.IndexReadTimeout ?? EInvoiceWorkerOptions.DefaultIndexReadTimeout;
        var from = now - (_options.StatusWindow ?? EInvoiceWorkerOptions.DefaultStatusWindow);
        using var limited = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limited.CancelAfter(limit);

        // On another thread, for a store may block before it awaits anything; a read given up on is not waited for, but its
        // failure is looked at.
        var reading = Task.Run(() => OpenDeliveries.ListAsync(OpenDeliveryStore(), company, from, limited.Token), CancellationToken.None);
        _ = reading.ContinueWith(static r => r.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        try
        {
            return await reading.WaitAsync(limited.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            if (_options.Logger is { } logger)
            {
                var cause = limited.IsCancellationRequested
                    ? string.Create(CultureInfo.InvariantCulture, $"not read within {limit.TotalSeconds} s; a transaction elsewhere on the server may hold the read model back")
                    : EInvoiceCause.ForLog(e);
                EInvoiceWorkerLog.OpenDeliveriesNotRead(logger, company, cause);
            }

            return null;
        }
    }

    /// <summary>Logs, at most once a day per company and channel, the due open deliveries that went through a channel without a connection.</summary>
    private void LogUnconnected(CompanyId company, string channel, int count, DateTimeOffset now)
    {
        if (_options.Logger is not { } logger)
        {
            return;
        }

        var key = (company, channel);
        if (_unconnectedLogged.TryGetValue(key, out var last) && now - last < TimeSpan.FromDays(1))
        {
            return;
        }

        _unconnectedLogged[key] = now;
        EInvoiceWorkerLog.NoConnection(logger, count, company, channel);
    }

    /// <summary>
    /// Whether an open delivery is asked about at <paramref name="now"/> (decision 52): at a worker's first refresh of the company;
    /// under an hour old at every refresh; from then on when a full hour of its age, from a day on a full day, has come since this
    /// worker last finished a refresh of the company (<paramref name="since"/>); and at every refresh once a sending without a
    /// report is <paramref name="sentWindow"/> old (decision 53).
    /// </summary>
    private static bool IsDue(EInvoiceOpenDelivery row, DateTimeOffset now, DateTimeOffset? since, TimeSpan sentWindow)
    {
        var age = now - row.At;
        if (since is not { } last || age < TimeSpan.FromHours(1) || (row.Status == OutboundEInvoiceStatus.Sent && age >= sentWindow))
        {
            return true;
        }

        var unit = age < TimeSpan.FromDays(1) ? TimeSpan.TicksPerHour : TimeSpan.TicksPerDay;
        return row.At + TimeSpan.FromTicks(age.Ticks / unit * unit) > last;
    }

    /// <summary>A refresh's outcomes; one that asked about everything due has finished, and counts from its start (decision 52).</summary>
    private IReadOnlyList<EInvoiceOutcome> Ended(CompanyId company, DateTimeOffset now, bool finished, List<EInvoiceOutcome> marked, IReadOnlyList<EInvoiceOutcome> asked)
    {
        if (finished)
        {
            Refreshed(company, now);
        }

        return [.. marked, .. asked];
    }

    /// <summary>Notes a finished refresh of the company that started at <paramref name="now"/>; an older one that ends later changes nothing.</summary>
    private void Refreshed(CompanyId company, DateTimeOffset now) => _refreshed.AddOrUpdate(company, now, (_, last) => last > now ? last : now);

    /// <summary>
    /// The read models the refresh reads the open deliveries from: the state store's or the kernel's. A PostgreSQL kernel's are
    /// caught up to the last commit before each read, so the refresh sees every sending and report committed before it.
    /// </summary>
    /// <exception cref="InvalidOperationException">Neither the state store nor the kernel has read models.</exception>
    private IReadModelStore OpenDeliveryStore() =>
        _openDeliveries ??= _state as IReadModelStore
            ?? _kernel as IReadModelStore
            ?? ((_state as global::NewDay.Kernel.Postgres.PostgresKernel ?? _kernel as global::NewDay.Kernel.Postgres.PostgresKernel) is { } postgres ? new global::NewDay.Kernel.Postgres.CatchUpReadModelStore(postgres.ReadModels) : null)
            ?? throw new InvalidOperationException($"The delivery status refresh reads the read model {EInvoicingReadNames.OpenDeliveries}, and neither the state store nor the kernel has read models.");

    /// <summary>
    /// Marks a sent attempt without a report unconfirmed (decision 53): the outcome, or null when nothing was recorded (marked
    /// before, here or on another instance, or no longer sent). One command id per attempt, so marking it again is a retry.
    /// </summary>
    private async Task<EInvoiceOutcome?> UnconfirmAsync(CompanyId company, StreamId stream, OutboundEInvoiceState state, OutboundEInvoiceAttempt attempt, CancellationToken cancellationToken)
    {
        var days = SentWindowDays();
        var command = new RecordEInvoiceDeliveryUnconfirmed(
            DerivedIds.For(_tenant, "e-invoicing.delivery-unconfirmed", stream.ToString(), attempt.Attempt.ToString(CultureInfo.InvariantCulture)),
            state.DocumentType,
            state.DocumentNo,
            attempt.Attempt,
            days);
        var reason = string.Create(CultureInfo.InvariantCulture, $"Mark the delivery unconfirmed: no report within {days} days of sending");
        var result = await _kernel.ExecuteAsync(Context(company, reason, new SourceReference("event", stream.ToString())), command, cancellationToken).ConfigureAwait(false);
        return result.Committed && !result.Duplicate && result.Events.Count > 0
            ? new EInvoiceOutcome(EInvoiceOutcomeKind.DeliveryUnconfirmed, state.DocumentType, state.DocumentNo)
            : null;
    }

    /// <summary>
    /// Asks the channel about each attempt and records what changed; an attempt asked about for the last time is marked
    /// unconfirmed when the channel still knows nothing (decision 53). Under a lease, renews it before each question (one
    /// question is one call of the operator, N115) and again after each answer before recording it (N123), and stops when
    /// the lease was lost to another instance: that refresh has not finished. A channel that does not answer is asked nothing
    /// more; its attempts asked about for the last time are marked with a warning, the other channels are asked, and then the
    /// first failure is raised (decision 53, ES168c).
    /// </summary>
    private async Task<(IReadOnlyList<EInvoiceOutcome> Outcomes, bool Finished)> AskAsync(CompanyId company, List<StatusQuestion> questions, HeldLease? lease, CancellationToken cancellationToken)
    {
        var outcomes = new List<EInvoiceOutcome>();
        EInvoiceChannelAccount? account = null;

        // The channels that did not answer in this refresh, and the first failure, which the refresh raises at its end (N116).
        var silent = new HashSet<string>(StringComparer.Ordinal);
        ExceptionDispatchInfo? failure = null;
        (IReadOnlyList<EInvoiceOutcome>, bool) Unfinished()
        {
            failure?.Throw();
            return (outcomes, false);
        }

        foreach (var (stream, version, state, attempt, channel, lastQuestion) in questions)
        {
            if (silent.Contains(channel.Code))
            {
                if (lastQuestion && !await MarkUnansweredAsync(company, lease, stream, state, attempt, channel, outcomes, cancellationToken).ConfigureAwait(false))
                {
                    return Unfinished();
                }

                continue;
            }

            if (!await StillHeldAsync(company, lease, cancellationToken).ConfigureAwait(false))
            {
                return Unfinished();
            }

            account ??= await EInvoiceStates.AccountAsync(_state, _tenant, company, cancellationToken).ConfigureAwait(false);
            var asked = account;
            EInvoiceDeliveryReport? report;
            try
            {
                report = await WithinTheLimitAsync(token => channel.GetStatusAsync(asked, attempt.MessageId!, token), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                // One silent operator does not keep the others from being asked, nor its own sends from being marked.
                silent.Add(channel.Code);
                failure ??= ExceptionDispatchInfo.Capture(e);
                if (_options.Logger is { } logger)
                {
                    EInvoiceWorkerLog.StatusNotAnswered(logger, channel.Code, channel.Environment, company, EInvoiceCause.ForLog(e));
                }

                if (lastQuestion && !await MarkUnansweredAsync(company, lease, stream, state, attempt, channel, outcomes, cancellationToken).ConfigureAwait(false))
                {
                    return Unfinished();
                }

                continue;
            }

            if (report is null && !lastQuestion)
            {
                continue;
            }

            // The answer may arrive after a stall past the lease: if another instance took the company over meanwhile, it
            // may already have recorded a newer answer, and recording this one would flip the status back (N123). The
            // answer is dropped and asked again in a later refresh. A lease that expired but was not taken renews.
            if (!await StillHeldAsync(company, lease, cancellationToken).ConfigureAwait(false))
            {
                return Unfinished();
            }

            if (report is null)
            {
                // Asked for the last time, and the channel still knows nothing.
                if (await UnconfirmAsync(company, stream, state, attempt, cancellationToken).ConfigureAwait(false) is { } unconfirmed)
                {
                    outcomes.Add(unconfirmed);
                }

                continue;
            }

            // One id per report and per stream version: the same report again is a retry, a later change is new. The detail is
            // compared as it is kept, or the same answer would be a new one at every refresh.
            var detail = EInvoiceCause.Part(report.Detail);
            var command = new RecordEInvoiceDeliveryStatus(
                DerivedIds.For(
                    _tenant,
                    "e-invoicing.delivery-status",
                    stream.ToString(),
                    version.ToString(CultureInfo.InvariantCulture),
                    attempt.Attempt.ToString(CultureInfo.InvariantCulture),
                    report.Status.ToString(),
                    EInvoiceIds.Text(detail ?? "")),
                state.DocumentType,
                state.DocumentNo,
                attempt.Attempt,
                report.Status,
                detail);
            var context = Context(company, $"Record the delivery status {channel.Code} reported", new SourceReference("event", stream.ToString()));
            var result = await _kernel.ExecuteAsync(context, command, cancellationToken).ConfigureAwait(false);
            if (result.Committed && !result.Duplicate && result.Events.Count > 0)
            {
                outcomes.Add(new EInvoiceOutcome(EInvoiceOutcomeKind.StatusRecorded, state.DocumentType, state.DocumentNo));
            }
        }

        failure?.Throw();
        return (outcomes, true);
    }

    /// <summary>
    /// Marks unconfirmed an attempt whose sent window has passed and whose channel did not answer in this refresh, with a warning
    /// that says so (decision 53, ES168c); false when the lease was lost first.
    /// </summary>
    private async Task<bool> MarkUnansweredAsync(
        CompanyId company, HeldLease? lease, StreamId stream, OutboundEInvoiceState state, OutboundEInvoiceAttempt attempt, IEInvoiceChannel channel, List<EInvoiceOutcome> outcomes, CancellationToken cancellationToken)
    {
        if (!await StillHeldAsync(company, lease, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        if (await UnconfirmAsync(company, stream, state, attempt, cancellationToken).ConfigureAwait(false) is { } unconfirmed)
        {
            outcomes.Add(unconfirmed);
            if (_options.Logger is { } logger)
            {
                EInvoiceWorkerLog.MarkedWithoutAnswer(logger, state.DocumentType, state.DocumentNo, SentWindowDays(), channel.Code, channel.Environment);
            }
        }

        return true;
    }

    /// <summary>The sent window in whole days, as the marking records it (at least one).</summary>
    private int SentWindowDays() => Math.Max(1, (int)Math.Ceiling((_options.SentWindow ?? EInvoiceWorkerOptions.DefaultSentWindow).TotalDays));

    /// <summary>
    /// Renews the status lease (true without one); false when it was lost to another instance, logged as one warning
    /// naming the company (N122). The caller stops the refresh on false, so a refresh logs a lost lease at most once.
    /// </summary>
    private async Task<bool> StillHeldAsync(CompanyId company, HeldLease? lease, CancellationToken cancellationToken)
    {
        if (lease is null || await lease.RenewAsync(Now(), cancellationToken).ConfigureAwait(false))
        {
            return true;
        }

        // Handled (the company's new holder asks the rest), but an instance that keeps overrunning its lease must be
        // visible (N122).
        if (_options.Logger is { } logger)
        {
            EInvoiceWorkerLog.StatusLeaseLost(logger, company);
        }

        return false;
    }

    private DateTimeOffset Now() => (_options.Time ?? TimeProvider.System).GetUtcNow();

    private async Task<EInvoiceOutcome> SendAsync(CompanyId company, RecordedEvent recorded, EInvoiceSendRequested request, bool mayCall, string? madeFor, bool mayAskForPdf, CancellationToken cancellationToken)
    {
        if (!await IsPendingAsync(company, request, cancellationToken).ConfigureAwait(false))
        {
            return new EInvoiceOutcome(EInvoiceOutcomeKind.AlreadyRecorded, request.DocumentType, request.DocumentNo);
        }

        var format = _providers.Format(request.Format);
        if (Channel(request.Channel) is not { } channel || format is null)
        {
            // No connection to the channel (or the format is gone): recorded as failed, never left pending. A request that
            // waited may have been sent while there was a connection.
            var gone = format is null ? "The e-invoice format is not installed" : "No connection to the channel is configured on this server";
            var arrival = await ArrivalAsync(recorded, cancellationToken).ConfigureAwait(false);
            return await FailAsync(company, recorded, request, new EInvoiceProblem(EInvoiceErrors.ChannelUnavailable, gone + arrival), cancellationToken).ConfigureAwait(false);
        }

        // A request goes by the environment it was asked in, from its first try on (decision 11, #925). One from before that
        // was recorded goes by its row's, if it waited; else it is not sent by itself: nothing says where it was meant to go
        // (decision 11a).
        if ((request.Environment ?? madeFor) is not { } environment)
        {
            return await FailAsync(company, recorded, request, new EInvoiceProblem(EInvoiceErrors.ChannelUnavailable, EnvironmentNotRecorded), cancellationToken).ConfigureAwait(false);
        }

        if (IsForAnother(channel, environment, out var moved))
        {
            return await FailAsync(company, recorded, request, new EInvoiceProblem(EInvoiceErrors.ChannelUnavailable, moved + ArrivalUnknown), cancellationToken).ConfigureAwait(false);
        }

        // The same request always serializes to the same bytes under the same key (spec N25): a retry after a crash
        // sends exactly what the channel may already have.
        var key = RecordCommandId(_tenant, recorded);
        var fileId = FileIdOf(key);
        var attempt = await PinnedAttemptAsync(company, key, cancellationToken).ConfigureAwait(false);
        var pdf = attempt is { Bytes: null } ? null : await PdfAsync(company, recorded, request.DocumentType, request.DocumentNo, mayAskForPdf, cancellationToken).ConfigureAwait(false);
        var account = await EInvoiceStates.AccountAsync(_state, _tenant, company, cancellationToken).ConfigureAwait(false);
        attempt ??= await PinAttemptAsync(account, channel, key, fileId, format, recorded, request, cancellationToken).ConfigureAwait(false);
        if (attempt.Bytes is not { } bytes)
        {
            // The attempt's pinned bytes are gone from the content store. Rebuilding them could send something other than
            // what the channel may already hold under this key (after an erasure, without the name), and throwing would
            // redeliver forever. Recorded as failed with a typed error instead: the next attempt has a new key and builds
            // its own bytes (#508 ILE3).
            var missing = new EInvoiceProblem(
                EInvoiceErrors.AttemptContentMissing,
                "The stored file of this sending attempt is missing from the content store, so it was not sent again" + ArrivalUnknown);
            return await FailAsync(company, recorded, request, missing, cancellationToken).ConfigureAwait(false);
        }

        var fileName = FileName(request.DocumentNo) + format.FileExtension;
        var message = new EInvoiceOutboundMessage(
            account,
            key,
            fileId,
            request.DocumentNo,
            request.Invoice.Kind,
            format.Code,
            bytes,
            fileName,
            pdf is null ? (ReadOnlyMemory<byte>?)null : pdf,
            pdf is null ? null : FileName(request.DocumentNo) + ".pdf",
            request.Invoice.Buyer);
        var result = await CallAsync(channel, mayCall, token => channel.SendAsync(message, token), cancellationToken).ConfigureAwait(false);

        // What the channel answers is text from outside: it is cleaned before it is kept, the message id only of what cannot be
        // stored (decision 12). The environment stands beside the id, so an e-invoice a test service accepted never looks like
        // one the buyer got (decision 2).
        Command answer = result.Accepted
            ? new RecordEInvoiceSent(key, request.DocumentType, request.DocumentNo, request.Attempt, attempt.Stored.Sha256, attempt.Stored.Length, fileName, EInvoiceCause.MessageId(result.MessageId), result.AlreadySent, channel.Environment, EInvoiceCause.Part(result.Detail))
            : Failure(recorded, request, EInvoiceCause.Clean(result.Error ?? new EInvoiceProblem(EInvoiceErrors.ChannelRejected, $"{channel.Code} refused the e-invoice without a reason.")));
        try
        {
            return await RecordAsync(company, recorded, request, answer, result.Accepted ? EInvoiceOutcomeKind.Sent : EInvoiceOutcomeKind.Failed, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // The channel has answered, so this never becomes "could not be sent": the event waits, and the next try asks again
            // under the same key (decision 12).
            if (_options.Logger is { } logger)
            {
                EInvoiceWorkerLog.AnswerNotRecorded(logger, channel.Code, channel.Environment, result.Accepted ? "accepted" : "refused", request.DocumentType, request.DocumentNo, EInvoiceCause.ForLog(e));
            }

            throw new EInvoiceAnswerNotRecordedException(result.Accepted, e);
        }
    }

    private IEInvoiceChannel? Channel(string code) => _channels.FirstOrDefault(c => c.Code == code);

    /// <summary>
    /// Whether an event waited for, or a send request was asked in, another environment than the channel has now (spec
    /// e-invoice-channel-seams, decision 11): the server was given another connection under the same code. A test invoice must not
    /// go to a buyer, and a real one must not vanish into a test service.
    /// </summary>
    private static bool IsForAnother(IEInvoiceChannel channel, string? madeFor, out string moved)
    {
        moved = $"It was to go through the {madeFor} environment of the channel, and this server now uses the {channel.Environment} one";
        return madeFor is not null && madeFor != channel.Environment;
    }

    /// <summary>
    /// Calls the channel, unless it is paused (spec e-invoice-channel-seams, decision 11). This is the last check before the
    /// call, so an event that needs none ends during an outage as well. An unreachable answer, or none within the time limit,
    /// starts the pause.
    /// </summary>
    private async Task<T> CallAsync<T>(IEInvoiceChannel channel, bool mayCall, Func<CancellationToken, Task<T>> call, CancellationToken cancellationToken)
    {
        if (!mayCall || _pause?.IsOn(channel.Code) == true)
        {
            throw new EInvoiceCallPausedException();
        }

        if (BeforeCall is { } before)
        {
            await before(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            return await WithinTheLimitAsync(call, cancellationToken).ConfigureAwait(false);
        }
        catch (EInvoiceChannelUnavailableException e)
        {
            _pause?.Start(channel.Code);
            if (_options.Logger is { } logger)
            {
                EInvoiceWorkerLog.ChannelUnreachable(logger, channel.Code, channel.Environment, EInvoiceCause.ForLog(e));
            }

            throw;
        }
        catch (Exception e) when (SubscriberFailures.Passes(e) && !cancellationToken.IsCancellationRequested)
        {
            // It looks like a failure of our database, which is waited for without a limit. This is the channel's own.
            throw new EInvoiceCallFailedException(channel.Code, e);
        }
    }

    private Task<T> WithinTheLimitAsync<T>(Func<CancellationToken, Task<T>> call, CancellationToken cancellationToken) =>
        EInvoiceCalls.WithinAsync(_options.CallTimeout ?? EInvoiceWorkerOptions.DefaultCallTimeout, call, cancellationToken);

    /// <summary>
    /// The pin that holds the bytes of a send attempt. It is made right before the attempt's first call, so an attempt that has
    /// one may have reached the channel, and one that has none has not.
    /// </summary>
    private static string PinOf(Guid key) => "e-invoice-attempt-" + key.ToString("N");

    /// <summary>
    /// How a text about a send request that ends here goes on: once the channel may have been called, nobody can say that the
    /// document did not arrive (spec e-invoice-channel-seams, decision 12).
    /// </summary>
    private async Task<string> ArrivalAsync(RecordedEvent recorded, CancellationToken cancellationToken)
    {
        try
        {
            return EInvoicingStreams.CompanyOf(recorded.Stream.Key) is { } company
                && await _content.PinnedAsync(_tenant, company, PinOf(RecordCommandId(_tenant, recorded)), cancellationToken).ConfigureAwait(false) is null
                ? ", so the e-invoice was not sent."
                : ArrivalUnknown;
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return ArrivalUnknown; // the store cannot say
        }
    }

    /// <summary>The bytes an earlier delivery of a send attempt pinned, or null when none did.</summary>
    private async Task<AttemptContent?> PinnedAttemptAsync(CompanyId company, Guid key, CancellationToken cancellationToken) =>
        await _content.PinnedAsync(_tenant, company, PinOf(key), cancellationToken).ConfigureAwait(false) is { } pinned
            ? new AttemptContent(pinned, await _content.ReadAsync(_tenant, company, pinned.Sha256, cancellationToken).ConfigureAwait(false))
            : null;

    /// <summary>
    /// The bytes of a send attempt (#508 ILE2, ILE3). The first delivery that can send serializes the request with each line's
    /// item name (BT-153) as it reads on the invoice: the line's sealed person text unless erased, else the plain description;
    /// the format never sees the sealed value. The bytes are stored and pinned under the attempt's key before sending, so
    /// a redelivery of the same attempt sends exactly those bytes again, even after the subject's erasure. The channel's id of the
    /// document and the test mark are in them, so the channel is asked for an id only here (spec e-invoice-channel-seams,
    /// decisions 27 and 28).
    /// </summary>
    private async Task<AttemptContent> PinAttemptAsync(EInvoiceChannelAccount account, IEInvoiceChannel channel, Guid key, string fileId, IEInvoiceFormat format, RecordedEvent recorded, EInvoiceSendRequested request, CancellationToken cancellationToken)
    {
        var company = account.Company;
        var invoice = request.Invoice with
        {
            Lines = [.. request.Invoice.Lines.Select(l => l.PersonItemName is null ? l : l with { ItemName = SalesLineText.Display(l.ItemName, l.PersonItemName), PersonItemName = null })],
        };
        var documentId = DocumentIdOf(channel, new EInvoiceDocumentIdRequest(account, request.Invoice.Kind, request.DocumentType, request.DocumentNo, request.Attempt));
        var bytes = format.Serialize(invoice, new EInvoiceSerializeContext(fileId, FileDateOf(recorded, request), documentId, TestMark(channel.Environment)));
        var stored = await _content.PutAsync(_tenant, company, bytes, cancellationToken).ConfigureAwait(false);
        var winner = await _content.PinAsync(_tenant, company, PinOf(key), stored, cancellationToken).ConfigureAwait(false);
        return winner.Sha256 == stored.Sha256
            ? new AttemptContent(stored, bytes)

            // Another delivery of the same attempt pinned first: send what it pinned.
            : new AttemptContent(winner, await _content.ReadAsync(_tenant, company, winner.Sha256, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// The id the channel gives the document, or null for none; a blank one is none. What it throws is the channel's, so it counts
    /// as a try and never holds up the log as a failure of our own database would (<see cref="EInvoiceCallFailedException"/>). One
    /// that says "not now" (<see cref="EInvoiceDeliveries.MustWait"/>) stays what it is, also with a time limit inside it.
    /// </summary>
    private static string? DocumentIdOf(IEInvoiceChannel channel, EInvoiceDocumentIdRequest request)
    {
        try
        {
            return channel.DocumentId(request) is { } id && !string.IsNullOrWhiteSpace(id) ? id : null;
        }
        catch (Exception e) when (!EInvoiceDeliveries.MustWait(e) && SubscriberFailures.Passes(e))
        {
            throw new EInvoiceCallFailedException(channel.Code, e);
        }
    }

    /// <summary>Whether a file for this environment is a test; null, so that the file does not say, for a stand-in that delivers nothing.</summary>
    private static bool? TestMark(string environment) => environment switch
    {
        EInvoiceEnvironments.Test => true,
        EInvoiceEnvironments.Live => false,
        _ => null,
    };

    /// <summary>Records the attempt of a send request as failed for good.</summary>
    private Task<EInvoiceOutcome> FailAsync(CompanyId company, RecordedEvent recorded, EInvoiceSendRequested request, EInvoiceProblem problem, CancellationToken cancellationToken) =>
        RecordAsync(company, recorded, request, Failure(recorded, request, problem), EInvoiceOutcomeKind.Failed, cancellationToken);

    private RecordEInvoiceSendFailure Failure(RecordedEvent recorded, EInvoiceSendRequested request, EInvoiceProblem problem) =>
        new(RecordCommandId(_tenant, recorded), request.DocumentType, request.DocumentNo, request.Attempt, problem.Code, problem.Message, problem.Field, problem.Rule);

    private async Task<EInvoiceOutcome> RecordAsync(CompanyId company, RecordedEvent recorded, EInvoiceSendRequested request, Command command, EInvoiceOutcomeKind kind, CancellationToken cancellationToken)
    {
        var context = Context(company, $"Record the result of sending {request.DocumentNo} as an e-invoice", Source(recorded));
        var result = await _kernel.ExecuteAsync(context, command, cancellationToken).ConfigureAwait(false);
        if (result.Duplicate || (!result.Succeeded && result.Errors.Any(e => e.Code is EInvoiceErrors.AttemptNotPending or KernelErrorCodes.CommandIdReused)))
        {
            return new EInvoiceOutcome(EInvoiceOutcomeKind.AlreadyRecorded, request.DocumentType, request.DocumentNo);
        }

        return result.Succeeded
            ? new EInvoiceOutcome(kind, request.DocumentType, request.DocumentNo)
            : throw new EInvoiceNotRecordedException($"Recording the result of sending {request.DocumentNo}", result.Errors);
    }

    private async Task<EInvoiceOutcome> AutoSendAsync(CompanyId company, RecordedEvent recorded, Posting posting, bool mayCall, string? madeFor, CancellationToken cancellationToken)
    {
        if (!await IsMarkedAsync(company, posting, cancellationToken).ConfigureAwait(false))
        {
            return posting.Ends(EInvoiceOutcomeKind.Ignored);
        }

        if (await IsDecidedAsync(company, posting, cancellationToken).ConfigureAwait(false))
        {
            return posting.Ends(EInvoiceOutcomeKind.AlreadyRecorded);
        }

        var setup = await EInvoiceStates.GetAsync<EInvoicingSetup>(_state, _tenant, EInvoicingStreams.Setup(company), cancellationToken).ConfigureAwait(false);
        if (setup is null || Channel(setup.Channel) is not { } channel)
        {
            // Never dropped: the document shows why it was not sent (spec e-invoice-channel-seams, decision 13).
            var missing = new EInvoiceProblem(EInvoiceErrors.ChannelUnavailable, "No connection to the channel is configured on this server" + NotSentAutomatically);
            return await RefuseAsync(company, recorded, posting, [missing], cancellationToken).ConfigureAwait(false);
        }

        if (IsForAnother(channel, madeFor, out var moved))
        {
            return await RefuseAsync(company, recorded, posting, [new EInvoiceProblem(EInvoiceErrors.ChannelUnavailable, moved + NotSentAutomatically)], cancellationToken).ConfigureAwait(false);
        }

        var country = EInvoiceBuilder.KnownBuyerCountry(posting.Buyer?.CountryCode, posting.Buyer?.VatNumber);
        if (channel is IEInvoiceReceiverRegister register)
        {
            // The copy decides, never a call (decision 9). A buyer whose country nobody knows is looked for in the company's
            // own, and is not sent to: the number may be another company's. A private person has none and is no receiver.
            var buyer = posting.AsParty(country ?? (await EInvoiceStates.GetAsync<CompanyState>(_state, _tenant, FinanceStreams.Company(company), cancellationToken).ConfigureAwait(false))?.Country);
            if (!await IsListedAsync(channel, register, buyer, cancellationToken).ConfigureAwait(false))
            {
                return posting.Ends(EInvoiceOutcomeKind.NotAReceiver);
            }

            if (country is null)
            {
                return await RefuseAsync(company, recorded, posting, [new EInvoiceProblem(EInvoiceErrors.BuyerCountryMissing, EInvoiceTexts.BuyerCountryMissing)], cancellationToken).ConfigureAwait(false);
            }
        }
        else
        {
            var account = await EInvoiceStates.AccountAsync(_state, _tenant, company, cancellationToken).ConfigureAwait(false);
            if (!await CallAsync(channel, mayCall, token => channel.IsReceiverAsync(account, posting.AsParty(country), token), cancellationToken).ConfigureAwait(false))
            {
                return posting.Ends(EInvoiceOutcomeKind.NotAReceiver);
            }
        }

        var context = Context(company, $"Send {posting.DocumentNo} as an e-invoice: the buyer receives them through {channel.Code}", Source(recorded));
        var result = await _kernel.ExecuteAsync(context, new SendEInvoice(AutoSendCommandId(_tenant, recorded), posting.DocumentType, posting.DocumentNo), cancellationToken).ConfigureAwait(false);

        // kernel.locks-exhausted is of the moment (period-close decision 18): nothing is recorded, the posting is delivered again.
        TransientResultException.ThrowIfTransient(result);
        if (result.Duplicate)
        {
            return posting.Ends(EInvoiceOutcomeKind.AlreadyRecorded);
        }

        if (result.Succeeded)
        {
            return posting.Ends(EInvoiceOutcomeKind.Requested);
        }

        // A person sent it meanwhile, or the pair was marked an internal correction since the posting (spec
        // annex-internal-pairs decision 5): nothing to record, and nothing to retry. Whatever else refuses it, a rule of ours
        // or another module's, the invoice did not go out and the document shows why (decision 13).
        return result.Errors.Any(e => e.Code is EInvoiceErrors.SendPending or EInvoiceErrors.ReasonRequired or EInvoiceErrors.InternalCorrectionMarked)
            ? posting.Ends(EInvoiceOutcomeKind.AlreadyRecorded, result.Errors)
            : await RefuseAsync(company, recorded, posting, EInvoiceRules.AsProblems(result.Errors), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The posting decided (spec §5a, N104–N108): only a posting that carries the auto-send marker in its own commit is sent,
    /// whatever the setup says now and whenever the posting is delivered; commit times decide nothing.
    /// </summary>
    private async Task<bool> IsMarkedAsync(CompanyId company, Posting posting, CancellationToken cancellationToken) =>
        await EInvoiceStates.GetAsync<EInvoiceAutoSendRequested>(_state, _tenant, EInvoicingStreams.AutoSend(company, posting.DocumentType, posting.DocumentNo), cancellationToken).ConfigureAwait(false) is not null;

    /// <summary>Whether the document has an attempt or a refusal already: a person sent it, or an earlier delivery decided.</summary>
    private async Task<bool> IsDecidedAsync(CompanyId company, Posting posting, CancellationToken cancellationToken) =>
        await EInvoiceStates.GetAsync<OutboundEInvoiceState>(_state, _tenant, EInvoicingStreams.Outbound(company, posting.DocumentType, posting.DocumentNo), cancellationToken).ConfigureAwait(false) is not null;

    /// <summary>
    /// Whether the copy of the channel's receiver register holds the buyer (spec e-invoice-channel-seams, decision 9). The
    /// channel says under which number; none means that it cannot reach the buyer at all, whatever the list says.
    /// </summary>
    /// <exception cref="EInvoiceReceiversUnknownException">The list was never read, so nobody can say.</exception>
    private async Task<bool> IsListedAsync(IEInvoiceChannel channel, IEInvoiceReceiverRegister register, EInvoiceParty buyer, CancellationToken cancellationToken)
    {
        var number = EInvoiceRegisterSync.Number(register.NumberOf(buyer));
        if (number.Length == 0)
        {
            return false;
        }

        var copy = await _receivers.StatusAsync(channel.Code, channel.Environment, cancellationToken).ConfigureAwait(false);
        return copy.LastSuccessAt is null
            ? throw new EInvoiceReceiversUnknownException(copy.ErrorMessage is { } error ? $"The channel's receiver list was never read ({error})" : "The channel's receiver list was never read.")
            : await _receivers.ContainsAsync(channel.Code, channel.Environment, number, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Records that a marked posting was not sent automatically, and why; the document is then <em>Refused</em> and a person can send it.</summary>
    private async Task<EInvoiceOutcome> RefuseAsync(CompanyId company, RecordedEvent recorded, Posting posting, IReadOnlyList<EInvoiceProblem> problems, CancellationToken cancellationToken)
    {
        var id = DerivedIds.For(_tenant, "e-invoicing.auto-send-refusal", recorded.Stream.ToString(), recorded.Version.ToString(CultureInfo.InvariantCulture));
        var context = Context(company, $"Record why {posting.DocumentNo} was not sent automatically as an e-invoice", Source(recorded));
        var result = await _kernel.ExecuteAsync(context, new RecordEInvoiceAutoSendRefusal(id, posting.DocumentType, posting.DocumentNo, problems), cancellationToken).ConfigureAwait(false);
        TransientResultException.ThrowIfTransient(result);
        if (!result.Succeeded && !result.Errors.Any(e => e.Code is EInvoiceErrors.SendPending or KernelErrorCodes.CommandIdReused))
        {
            // Neither sent meanwhile nor refused before: it is not recorded, so it is not done.
            throw new EInvoiceNotRecordedException($"Recording that {posting.DocumentNo} was not sent automatically", result.Errors);
        }

        return posting.Ends(
            result.Succeeded && !result.Duplicate ? EInvoiceOutcomeKind.AutoSendRefused : EInvoiceOutcomeKind.AlreadyRecorded,
            [.. problems.Select(p => new TypedError(p.Code, p.Message, p.Field, p.Rule))]);
    }

    /// <summary>
    /// The e-invoice file's date (spec company-time-zone Z30–Z33, Z40): the send request's commit instant read in the
    /// zone the request recorded (<see cref="CompanyTime.Today"/>), never the worker's clock or the company's zone now, so
    /// a retry sends the same bytes. A request recorded before #316 has no zone and keeps the UTC date.
    /// </summary>
    private static DateOnly FileDateOf(RecordedEvent recorded, EInvoiceSendRequested request) =>
        CompanyTime.Today(recorded.CommittedAt, request.TimeZone);

    /// <summary>
    /// The PDF of the document's latest rendered version, also when making a newer version failed; null when the worker sends
    /// without one (<see cref="EInvoiceWorkerOptions.AttachPdf"/> off). Otherwise no e-invoice goes without its PDF (spec
    /// e-invoice-channel-seams, decision 14a, #907, which changed N28):
    /// <list type="bullet">
    /// <item>When its rendering failed, the PDF is asked for again, unless a request for it is open or
    /// <paramref name="mayAsk"/> is false, and <see cref="EInvoicePdfMissingException"/> says why it failed.</item>
    /// <item>While a request is open and nothing is made yet, the same exception says that it was asked for
    /// (<see cref="EInvoicePdfMissingException.Asked"/>).</item>
    /// <item>A PDF that was never rendered nor asked for is not there yet: <see cref="EInvoicePdfNotReadyException"/>
    /// (spec N28).</item>
    /// </list>
    /// </summary>
    private async Task<byte[]?> PdfAsync(CompanyId company, RecordedEvent recorded, string documentType, string documentNo, bool mayAsk, CancellationToken cancellationToken)
    {
        if (!_options.AttachPdf)
        {
            return null;
        }

        var stream = DocumentStreams.Document(company, documentType, documentNo);
        var row = await _state.GetStateAsync(_tenant, stream, cancellationToken).ConfigureAwait(false);
        var render = row?.State as DocumentRenderState;
        if (render?.Rendered is { } rendered)
        {
            return await _content.ReadAsync(_tenant, company, rendered.Sha256, cancellationToken).ConfigureAwait(false)
                ?? throw new EInvoicePdfNotReadyException($"The PDF of {documentNo} ({rendered.Sha256}) is not in the content store yet.");
        }

        if (render?.LastFailure is { } failure)
        {
            if (mayAsk && render.PendingRequest is null)
            {
                await AskForPdfAsync(company, recorded, stream, row!.Version, documentType, documentNo, cancellationToken).ConfigureAwait(false);
            }

            throw new EInvoicePdfMissingException(failure.Message);
        }

        if (render?.PendingRequest is not null)
        {
            throw new EInvoicePdfMissingException($"The PDF of {documentNo} was asked for and is not made yet.") { Asked = true };
        }

        throw new EInvoicePdfNotReadyException($"The PDF of {documentNo} is not rendered yet.");
    }

    /// <summary>
    /// Asks for the document's PDF again (<c>documents.request-render</c>) as the worker, because the e-invoice is not sent
    /// without it (decision 14a). The id is derived from the version of the document's render state, so two servers that
    /// find the same failure ask once. A refusal does not fail the send: it waits, and its next try looks again. A request
    /// that is open already is what was wanted.
    /// </summary>
    private async Task AskForPdfAsync(CompanyId company, RecordedEvent recorded, StreamId stream, long version, string documentType, string documentNo, CancellationToken cancellationToken)
    {
        var id = DerivedIds.For(_tenant, "e-invoicing.pdf-request", stream.ToString(), version.ToString(CultureInfo.InvariantCulture));
        var context = Context(company, $"Ask again for the PDF of {documentNo}: its e-invoice is not sent without it", Source(recorded));
        var command = new RequestDocumentRender(id, documentType, documentNo, "The e-invoice is not sent without its PDF.");
        var result = await _kernel.ExecuteAsync(context, command, cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded && !result.Errors.Any(e => e.Code == DocumentErrors.RenderPending) && _options.Logger is { } logger)
        {
            EInvoiceWorkerLog.PdfNotAskedFor(logger, documentType, documentNo, result.Errors.Count > 0 ? result.Errors[0].Code : "?");
        }
    }

    private async Task<bool> IsPendingAsync(CompanyId company, EInvoiceSendRequested request, CancellationToken cancellationToken) =>
        (await EInvoiceStates.GetAsync<OutboundEInvoiceState>(_state, _tenant, EInvoicingStreams.Outbound(company, request.DocumentType, request.DocumentNo), cancellationToken).ConfigureAwait(false))
            ?.Attempts.FirstOrDefault(a => a.Attempt == request.Attempt)?.Status == OutboundEInvoiceStatus.Requested;

    /// <summary>The send request an event is, or null.</summary>
    private static EInvoiceSendRequested? RequestOf(RecordedEvent recorded) =>
        recorded.Stream.Category == EInvoicingStreams.OutboundCategory ? recorded.Event as EInvoiceSendRequested : null;

    /// <summary>The posting an automatic send could follow, or null when the event is none.</summary>
    private static Posting? PostingOf(RecordedEvent recorded) => recorded.Event switch
    {
        SalesInvoicePosted invoice when recorded.Stream.Category == SalesStreams.InvoiceCategory =>
            new Posting(EInvoiceDocumentTypes.SalesInvoice, invoice.No, invoice.CustomerName, invoice.Customer),

        // A standalone credit memo is not issued yet (docs/specs/standalone-credit-memos.md SCM45, open question 8).
        SalesCreditMemoPosted { InvoiceNo: not null } memo when recorded.Stream.Category == SalesStreams.CreditMemoCategory =>
            new Posting(EInvoiceDocumentTypes.SalesCreditMemo, memo.No, memo.CustomerName, memo.Customer),
        _ => null,
    };

    /// <summary>A file name from a document number: characters a file name cannot hold become '-'.</summary>
    private static string FileName(string documentNo) =>
        new([.. documentNo.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-')]);

    private CommandContext Context(CompanyId company, string reason, SourceReference source) =>
        new(_tenant, company, Actor, Provenance: new Provenance(reason, [source]) { Vouched = true });

    private static SourceReference Source(RecordedEvent recorded) =>
        new("event", string.Create(CultureInfo.InvariantCulture, $"{recorded.Stream}@{recorded.Version}"));

    /// <summary>A posted document with its buyer as the posting kept it (null when it was posted before that was kept).</summary>
    private sealed record Posting(string DocumentType, string DocumentNo, string CustomerName, PartySnapshot? Buyer)
    {
        /// <summary>The buyer as a channel is asked about it: name, numbers and, when known, the country; no more of the address than that.</summary>
        public EInvoiceParty AsParty(string? country) => new(
            Buyer?.Name ?? CustomerName,
            Buyer?.RegistrationNumber,
            Buyer?.VatNumber,
            country is null ? null : new EInvoiceAddress(null, null, null, country),
            null);

        public EInvoiceOutcome Ends(EInvoiceOutcomeKind kind, IReadOnlyList<TypedError>? errors = null) => new(kind, DocumentType, DocumentNo, Errors: errors);
    }

    /// <summary>What a send attempt sends: the content as it is stored, and its bytes, or null when the content store no longer has them.</summary>
    private sealed record AttemptContent(ContentRef Stored, byte[]? Bytes);

    /// <summary>A sent attempt to ask the channel about: its stream at the version read, and the channel to ask.</summary>
    /// <param name="Stream">The e-invoice's stream.</param>
    /// <param name="Version">The stream's version read.</param>
    /// <param name="State">The e-invoice as read.</param>
    /// <param name="Attempt">Its latest attempt.</param>
    /// <param name="Channel">The channel to ask.</param>
    /// <param name="Last">
    /// Asked for the last time: a sending without a report whose sent window has passed, marked unconfirmed when the channel still
    /// knows nothing (spec e-invoice-channel-seams, decision 53).
    /// </param>
    private sealed record StatusQuestion(StreamId Stream, long Version, OutboundEInvoiceState State, OutboundEInvoiceAttempt Attempt, IEInvoiceChannel Channel, bool Last);

    /// <summary>The status lease while a refresh runs: renewed before each question, ended when the refresh ends.</summary>
    private sealed class HeldLease(IEInvoicePollLeases leases, EInvoicePollLease lease)
    {
        /// <summary>The lease as last granted or renewed.</summary>
        public EInvoicePollLease Current { get; private set; } = lease;

        /// <summary>Renews the lease (spec N115); false when it was ended or taken over, so the refresh stops.</summary>
        public async Task<bool> RenewAsync(DateTimeOffset now, CancellationToken cancellationToken)
        {
            if (await leases.RenewAsync(Current, now, EInvoiceInboundWorker.PollLeaseDuration, cancellationToken).ConfigureAwait(false) is not { } renewed)
            {
                return false;
            }

            Current = renewed;
            return true;
        }

        /// <summary>Ends the lease.</summary>
        public Task EndAsync() => leases.EndAsync(Current, CancellationToken.None);
    }

    /// <summary>
    /// Ends the status lease; a failure to end it is logged as a warning and left to the lease's expiry (spec N122), so
    /// it neither fails a refresh that worked nor hides the failure of one that did not.
    /// </summary>
    private async Task EndQuietlyAsync(CompanyId company, HeldLease lease)
    {
        try
        {
            await lease.EndAsync().ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (_options.Logger is { } logger)
            {
                EInvoiceWorkerLog.StatusLeaseNotEnded(logger, company, EInvoiceCause.ForLog(e));
            }
        }
    }
}

/// <summary>
/// What the e-invoice workers log that is not a failure of their step (spec N122). None takes an exception, only what
/// <see cref="EInvoiceCause.ForLog"/> says of it.
/// </summary>
internal static partial class EInvoiceWorkerLog
{
    [LoggerMessage(EventId = 4907, Level = LogLevel.Warning, Message = "E-invoicing: the delivery-status lease of {Company} was lost to another instance; this refresh stopped and the new holder asks the rest")]
    public static partial void StatusLeaseLost(ILogger logger, CompanyId company);

    [LoggerMessage(EventId = 4930, Level = LogLevel.Warning, Message = "E-invoicing: the open deliveries of {Company} could not be read, so no delivery status of it is asked about or marked now; what is due stays due for the next refresh: {Cause}")]
    public static partial void OpenDeliveriesNotRead(ILogger logger, CompanyId company, string cause);

    [LoggerMessage(EventId = 4931, Level = LogLevel.Warning, Message = "E-invoicing: the channel {Channel} ({Environment}) did not answer about a delivery of {Company}; it is asked nothing more in this refresh, and its e-invoices are asked about again in the next: {Cause}")]
    public static partial void StatusNotAnswered(ILogger logger, string channel, string environment, CompanyId company, string cause);

    [LoggerMessage(EventId = 4932, Level = LogLevel.Warning, Message = "E-invoicing: {DocumentType} {DocumentNo} had no delivery report {Days} days after its sending, and the channel {Channel} ({Environment}) did not answer in the refresh that was to ask about it a last time; it is marked unconfirmed")]
    public static partial void MarkedWithoutAnswer(ILogger logger, string documentType, string documentNo, int days, string channel, string environment);

    [LoggerMessage(EventId = 4933, Level = LogLevel.Warning, Message = "E-invoicing: {Count} open deliveries of {Company} that are due went through the channel {Channel}, which this server has no connection for; they are not asked about or marked unconfirmed until it has one (logged once a day)")]
    public static partial void NoConnection(ILogger logger, int count, CompanyId company, string channel);

    [LoggerMessage(EventId = 4908, Level = LogLevel.Warning, Message = "E-invoicing: the delivery-status lease of {Company} could not be ended; it expires on its own: {Cause}")]
    public static partial void StatusLeaseNotEnded(ILogger logger, CompanyId company, string cause);

    [LoggerMessage(EventId = 4909, Level = LogLevel.Warning, Message = "E-invoicing: the channel {Channel} ({Environment}) could not be reached; it is not called for a minute, and what was to be sent waits: {Cause}")]
    public static partial void ChannelUnreachable(ILogger logger, string channel, string environment, string cause);

    [LoggerMessage(EventId = 4910, Level = LogLevel.Warning, Message = "E-invoicing: {Stream}@{Version} waits and could not be {Done} now; it is tried again at {NextAt}: {Cause}")]
    public static partial void StillWaiting(ILogger logger, StreamId stream, long version, string done, DateTimeOffset nextAt, string cause);

    [LoggerMessage(EventId = 4926, Level = LogLevel.Error, Message = "E-invoicing: {Stream}@{Version} has waited {Hours} h and has not ended, on the document or otherwise: {Cause}")]
    public static partial void WaitsTooLong(ILogger logger, StreamId stream, long version, int hours, string cause);

    [LoggerMessage(EventId = 4920, Level = LogLevel.Warning, Message = "E-invoicing: the PDF of {DocumentType} {DocumentNo} could not be asked for again ({Code}); its e-invoice waits, and its next try asks again")]
    public static partial void PdfNotAskedFor(ILogger logger, string documentType, string documentNo, string code);

    [LoggerMessage(EventId = 4911, Level = LogLevel.Error, Message = "E-invoicing: the receiver list of {Channel} ({Environment}) could not be read or stored; the earlier list is kept: {Cause}")]
    public static partial void RegisterNotTaken(ILogger logger, string channel, string environment, string cause);

    [LoggerMessage(EventId = 4916, Level = LogLevel.Error, Message = "E-invoicing: the channel {Channel} ({Environment}) {Answered} {DocumentType} {DocumentNo} and that could not be recorded; it is asked again under the same key: {Cause}")]
    public static partial void AnswerNotRecorded(ILogger logger, string channel, string environment, string answered, string documentType, string documentNo, string cause);

    [LoggerMessage(EventId = 4934, Level = LogLevel.Error, Message = "E-invoicing: the operator of {Channel} ({Environment}) {Answered} the connection request to {Operation} and that could not be recorded; it is asked again until 24 hours after the first try, and then the request ends: {Cause}")]
    public static partial void ConnectionAnswerNotRecorded(ILogger logger, string channel, string environment, string answered, string operation, string cause);

    [LoggerMessage(EventId = 4917, Level = LogLevel.Error, Message = "E-invoicing: {Stream}@{Version} waited 24 hours and is not in the event log; nothing is sent, and no document shows it")]
    public static partial void EventMissing(ILogger logger, StreamId stream, long version);

    [LoggerMessage(EventId = 4921, Level = LogLevel.Error, Message = "E-invoicing: the pending {Request} in {Stream} has no waiting row and could not be given one now; it is looked for again after 1, 2, 4 and 8 minutes and then every 15, and this is not logged again until it has been looked at: {Cause}")]
    public static partial void NotRecovered(ILogger logger, string request, StreamId stream, string cause);

    [LoggerMessage(EventId = 4924, Level = LogLevel.Error, Message = "E-invoicing: the pending {Request} in {Stream} has no waiting row and cannot be looked at until the server starts again; it is left out until then: {Cause}")]
    public static partial void LeftOut(ILogger logger, string request, StreamId stream, string cause);
}

/// <summary>The kernel refused to record what became of a document. Only the codes are named: another module may have written the texts.</summary>
/// <param name="what">What was to be recorded.</param>
/// <param name="errors">Why it was refused.</param>
internal sealed class EInvoiceNotRecordedException(string what, IReadOnlyList<TypedError> errors)
    : Exception($"{what} was refused: {string.Join(", ", errors.Select(e => e.Code))}");

/// <summary>
/// The channel answered and that could not be recorded. It may have taken the document, so this is never counted as a failed try
/// and never given up (spec e-invoice-channel-seams, decision 12).
/// </summary>
/// <param name="accepted">Whether it took the document.</param>
/// <param name="cause">Why its answer could not be recorded.</param>
/// <param name="what">What it answered to: an e-invoice, or a connection request.</param>
internal sealed class EInvoiceAnswerNotRecordedException(bool accepted, Exception cause, string what = "e-invoice")
    : Exception($"The channel {(accepted ? "accepted" : "refused")} the {what}, but that could not be recorded: {EInvoiceCause.Of(cause)}", cause);

/// <summary>
/// A channel's call failed with something that would pass if our own database had said it, such as a time limit that ran out. It is
/// the channel's, so it counts as a try: waited for without a limit, one operator could hold up the sends of every tenant (spec
/// e-invoice-channel-seams, decision 13, #1061).
/// </summary>
/// <param name="channel">The channel's code.</param>
/// <param name="cause">What the call failed with.</param>
internal sealed class EInvoiceCallFailedException(string channel, Exception cause)
    : Exception($"The call to the channel {channel} failed: {cause.GetType().Name}", cause);

/// <summary>Calls to a channel that do not wait for ever (spec e-invoice-channel-seams, decision 11).</summary>
internal static class EInvoiceCalls
{
    /// <summary>
    /// The answer to a call, or <see cref="EInvoiceChannelUnavailableException"/> when there is none within the limit, whether or
    /// not the connector heeds the cancellation. What it answers later is lost.
    /// </summary>
    /// <param name="limit">How long the call may take.</param>
    /// <param name="call">The call.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    public static async Task<T> WithinAsync<T>(TimeSpan limit, Func<CancellationToken, Task<T>> call, CancellationToken cancellationToken)
    {
        using var limited = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limited.CancelAfter(limit);

        // On another thread, for a connector may block before it awaits anything; and its failure is looked at, though nobody
        // waits for it any more.
        var calling = Task.Run(() => call(limited.Token), CancellationToken.None);
        _ = calling.ContinueWith(static c => c.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        try
        {
            return await calling.WaitAsync(limited.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (limited.IsCancellationRequested && !cancellationToken.IsCancellationRequested && e is not (EInvoiceChannelUnavailableException or EInvoiceChannelRefusedException))
        {
            throw new EInvoiceChannelUnavailableException(string.Create(CultureInfo.InvariantCulture, $"no answer within {limit.TotalSeconds} s"), new TimeoutException());
        }
    }
}

/// <summary>
/// Receives e-invoices (spec §6): polls a company's channel, stores each file and PDF by SHA-256, detects the format,
/// parses into fields, matches a vendor by identifiers, and records with <c>e-invoice.receive</c> as the system actor
/// <see cref="Actor"/>. Never polls one company more than once per <see cref="MinimumPollInterval"/>, and one poll of a
/// company at a time, across every instance that shares the poll leases (<see cref="IEInvoicePollLeases"/>, #290). A
/// file that repeats a held seller number is recorded as a duplicate (<c>e-invoice.record-duplicate</c>, #289).
/// </summary>
public sealed class EInvoiceInboundWorker
{
    private readonly IKernel _kernel;
    private readonly IStateStore _state;
    private readonly ContentStore _content;
    private readonly EInvoiceProviderSet _providers;
    private readonly IReadOnlyList<IEInvoiceChannel> _channels;
    private readonly TenantId _tenant;
    private readonly TimeProvider _time;
    private readonly IEInvoicePollLeases _leases;
    private readonly string _holder;

    /// <summary>Creates the worker.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <param name="state">The state store (setup, company, vendors).</param>
    /// <param name="content">The content store.</param>
    /// <param name="providers">The installed formats and channel descriptions.</param>
    /// <param name="channels">The channels' I/O implementations.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="time">The clock for the poll interval; null for the system clock.</param>
    public EInvoiceInboundWorker(
        IKernel kernel,
        IStateStore state,
        ContentStore content,
        EInvoiceProviderSet providers,
        IReadOnlyList<IEInvoiceChannel> channels,
        TenantId tenant,
        TimeProvider? time = null)
    {
        _kernel = kernel ?? throw new ArgumentNullException(nameof(kernel));
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _content = content ?? throw new ArgumentNullException(nameof(content));
        _providers = providers ?? throw new ArgumentNullException(nameof(providers));
        _channels = channels ?? throw new ArgumentNullException(nameof(channels));
        _tenant = tenant;
        _time = time ?? TimeProvider.System;

        // One process: the worker keeps its own leases, so it throttles itself as before (open question 36).
        _leases = new InMemoryEInvoicePollLeases();
        _holder = "process-" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Creates a worker that shares its poll lease and throttle with other instances (spec N89–N94, #290): a poll
    /// begins only with a lease from <paramref name="leases"/>, refused while another instance polls the company
    /// (<see cref="EInvoiceOutcomeKind.PollInProgress"/>) or its last poll, on any instance, began less than
    /// <see cref="MinimumPollInterval"/> ago (<see cref="EInvoiceOutcomeKind.Throttled"/>). The lease is ended when the
    /// poll ends, also when the channel fails.
    /// </summary>
    /// <param name="kernel">The kernel.</param>
    /// <param name="state">The state store (setup, company, vendors).</param>
    /// <param name="content">The content store.</param>
    /// <param name="providers">The installed formats and channel descriptions.</param>
    /// <param name="channels">The channels' I/O implementations.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="time">The clock for the poll interval and leases; null for the system clock.</param>
    /// <param name="leases">The poll leases shared by every instance.</param>
    /// <param name="holder">This instance's name in the lease (for diagnostics).</param>
    public EInvoiceInboundWorker(
        IKernel kernel,
        IStateStore state,
        ContentStore content,
        EInvoiceProviderSet providers,
        IReadOnlyList<IEInvoiceChannel> channels,
        TenantId tenant,
        TimeProvider? time,
        IEInvoicePollLeases leases,
        string holder)
        : this(kernel, state, content, providers, channels, tenant, time)
    {
        ArgumentNullException.ThrowIfNull(leases);
        ArgumentException.ThrowIfNullOrWhiteSpace(holder);
        _leases = leases;
        _holder = holder;
    }

    /// <summary>How long a poll lease lasts before another instance may take it over: 5 minutes (spec N91).</summary>
    public static TimeSpan PollLeaseDuration { get; } = TimeSpan.FromMinutes(5);

    /// <summary>The id of the <c>e-invoice.record-duplicate</c> command of a channel's message (spec N80), derived from the tenant, company, channel and message id.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="channel">The channel's code.</param>
    /// <param name="messageId">The channel's message id.</param>
    public static Guid DuplicateCommandId(TenantId tenant, CompanyId company, string channel, string messageId) =>
        DerivedIds.For(tenant, "e-invoicing.record-duplicate", company.ToString(), channel, EInvoiceIds.Text(messageId));

    /// <summary>
    /// Every company of the tenant whose e-invoicing setup receives, each once, reading the setup records page by page
    /// to the end (spec N95, #290). The hosted worker polls these.
    /// </summary>
    /// <param name="state">The state store.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public static async Task<IReadOnlyList<CompanyId>> CompaniesToPollAsync(IStateStore state, TenantId tenant, CancellationToken cancellationToken = default) =>
        [.. (await EInvoiceStates.SetupsAsync(state, tenant, cancellationToken).ConfigureAwait(false)).Where(s => s.Setup.Receive).Select(s => s.Company)];

    /// <summary>
    /// Every company of the tenant with an e-invoicing setup and whether it receives, reading the setup records page by
    /// page to the end (spec N95). The hosted worker refreshes the delivery statuses of all and polls those that receive.
    /// </summary>
    /// <param name="state">The state store.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public static async Task<IReadOnlyList<(CompanyId Company, bool Receive)>> SetupsAsync(IStateStore state, TenantId tenant, CancellationToken cancellationToken = default) =>
        [.. (await EInvoiceStates.SetupsAsync(state, tenant, cancellationToken).ConfigureAwait(false)).Select(s => (s.Company, s.Setup.Receive))];

    /// <summary>The system actor the worker commits as.</summary>
    public static Actor Actor { get; } = new("e-invoicing.receive", ActorKind.System);

    /// <summary>The shortest time between two polls of one company: 2 minutes (no operator we know of allows more often).</summary>
    public static TimeSpan MinimumPollInterval { get; } = TimeSpan.FromMinutes(2);

    /// <summary>The id of the inbound e-invoice a channel's message becomes (derived, so a message listed again is the same).</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="channel">The channel's code.</param>
    /// <param name="messageId">The channel's message id.</param>
    public static Guid InboundId(TenantId tenant, CompanyId company, string channel, string messageId) =>
        DerivedIds.For(tenant, "e-invoicing.inbound", company.ToString(), channel, EInvoiceIds.Text(messageId));

    /// <summary>The id of the <c>e-invoice.receive</c> command of a channel's message.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="channel">The channel's code.</param>
    /// <param name="messageId">The channel's message id.</param>
    public static Guid ReceiveCommandId(TenantId tenant, CompanyId company, string channel, string messageId) =>
        DerivedIds.For(tenant, "e-invoicing.receive", company.ToString(), channel, EInvoiceIds.Text(messageId));

    /// <summary>
    /// A channel's message id as it is stored and as every id here is derived from: <c>test:{id}</c> from a test service, else as
    /// the channel gives it. So a test message never hides a live one with the same id (spec e-invoice-channel-seams, decision 2).
    /// </summary>
    private static string StoredMessageId(string environment, string messageId) =>
        environment == EInvoiceEnvironments.Test ? EInvoiceEnvironments.Test + ":" + messageId : messageId;

    /// <summary>Fetches and records what the company's channel holds; one outcome per message, or one <see cref="EInvoiceOutcomeKind.Throttled"/>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="cancellationToken">Cancels the step.</param>
    /// <exception cref="EInvoiceChannelUnavailableException">The channel is unreachable; nothing was recorded.</exception>
    public async Task<IReadOnlyList<EInvoiceOutcome>> PollAsync(CompanyId company, CancellationToken cancellationToken = default)
    {
        var setup = await EInvoiceStates.GetAsync<EInvoicingSetup>(_state, _tenant, EInvoicingStreams.Setup(company), cancellationToken).ConfigureAwait(false);
        if (setup is not { Receive: true } || _channels.FirstOrDefault(c => c.Code == setup.Channel) is not { } channel)
        {
            return [];
        }

        // One poll of a company at a time on any instance, and never more often than the operator allows, also when the
        // last call failed: a poll counts from the moment it is granted.
        var grant = await _leases.TryBeginAsync(_tenant, company, _holder, _time.GetUtcNow(), MinimumPollInterval, PollLeaseDuration, cancellationToken).ConfigureAwait(false);
        switch (grant.Decision)
        {
            case EInvoicePollDecision.Throttled:
                return [new EInvoiceOutcome(EInvoiceOutcomeKind.Throttled)];
            case EInvoicePollDecision.Leased:
                return [new EInvoiceOutcome(EInvoiceOutcomeKind.PollInProgress)];
        }

        var lease = grant.Lease ?? throw new InvalidOperationException("A granted poll lease must come with the lease.");
        IReadOnlyList<EInvoiceOutcome> polled;
        try
        {
            (polled, lease) = await FetchAndRecordAsync(company, channel, lease, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // The lease is released also when the channel fails; the start still counts towards the limit (N92).
            await EndQuietlyAsync(lease).ConfigureAwait(false);
            throw;
        }

        await _leases.EndAsync(lease, CancellationToken.None).ConfigureAwait(false);
        return polled;
    }

    /// <summary>Ends a lease while a failure propagates; a failure to end it is left to the lease's expiry.</summary>
    private async Task EndQuietlyAsync(EInvoicePollLease lease)
    {
        try
        {
            await _leases.EndAsync(lease, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // The lease expires after PollLeaseDuration; the original failure is what the caller needs to see.
        }
    }

    /// <summary>
    /// Fetches and records the company's messages, renewing the lease before each one (spec N100): a poll whose lease
    /// was ended or taken over stops, leaving the rest to the lease's holder or the next poll. Returns the last lease.
    /// </summary>
    private async Task<(IReadOnlyList<EInvoiceOutcome> Outcomes, EInvoicePollLease Lease)> FetchAndRecordAsync(
        CompanyId company, IEInvoiceChannel channel, EInvoicePollLease lease, CancellationToken cancellationToken)
    {
        var account = await EInvoiceStates.AccountAsync(_state, _tenant, company, cancellationToken).ConfigureAwait(false);
        var messages = await channel.FetchAsync(account, cancellationToken).ConfigureAwait(false);
        var outcomes = new List<EInvoiceOutcome>();
        foreach (var message in messages.Select(m => m with { MessageId = StoredMessageId(channel.Environment, m.MessageId) }))
        {
            if (await _leases.RenewAsync(lease, _time.GetUtcNow(), PollLeaseDuration, cancellationToken).ConfigureAwait(false) is not { } renewed)
            {
                break;
            }

            lease = renewed;
            try
            {
                outcomes.Add(await ReceiveAsync(company, channel.Code, message, cancellationToken).ConfigureAwait(false));
            }
            catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // The message could not be recorded now (a conflict, the database, a refusal): it is listed again on the
                // next poll, and its outcome carries the cause for the log; the others go on.
                outcomes.Add(new EInvoiceOutcome(
                    EInvoiceOutcomeKind.Retry,
                    MessageId: message.MessageId,
                    Errors: [new TypedError(EInvoiceErrors.ChannelRejected, "The message could not be recorded now (" + e.GetType().Name + "); it is read again on the next poll.", null, "receive-records")]));
            }
        }

        return (outcomes, lease);
    }

    private async Task<EInvoiceOutcome> ReceiveAsync(CompanyId company, string channel, EInvoiceInboundMessage message, CancellationToken cancellationToken)
    {
        var inboundId = InboundId(_tenant, company, channel, message.MessageId);
        if (await EInvoiceStates.GetAsync<InboundEInvoiceState>(_state, _tenant, EInvoicingStreams.Inbound(company, inboundId), cancellationToken).ConfigureAwait(false) is not null)
        {
            return new EInvoiceOutcome(EInvoiceOutcomeKind.AlreadyReceived, MessageId: message.MessageId, InboundId: inboundId);
        }

        // Nothing received is dropped: the file (and its PDF) are evidence, stored before anything is read from them.
        var stored = await _content.PutAsync(_tenant, company, message.Content, cancellationToken).ConfigureAwait(false);
        var pdf = message.Pdf is { Length: > 0 } bytes ? await _content.PutAsync(_tenant, company, bytes, cancellationToken).ConfigureAwait(false) : null;
        var context = new CommandContext(
            _tenant,
            company,
            Actor,
            Provenance: new Provenance($"Record an e-invoice received through {channel}", [new SourceReference("file", stored.Sha256, "sha256:" + stored.Sha256)]) { Vouched = true });
        var unreadable = new ReceiveEInvoice(
            ReceiveCommandId(_tenant, company, channel, message.MessageId), inboundId, channel, message.MessageId, stored.Sha256, stored.Length, null, null, [], pdf?.Sha256);
        var command = Parse(unreadable, message.Content, _providers, cancellationToken);

        // Matching and recording are not about the file: a failure there (a conflict, the database, a refusal) is
        // retried on the next poll, never turned into "unreadable".
        var vendor = command.Invoice is { } invoice ? await MatchVendorAsync(_state, _tenant, company, invoice.Seller, cancellationToken).ConfigureAwait(false) : null;
        return await RecordAsync(context, command with { VendorId = vendor }, message, inboundId, cancellationToken).ConfigureAwait(false);
    }

    private async Task<EInvoiceOutcome> RecordAsync(CommandContext context, ReceiveEInvoice command, EInvoiceInboundMessage message, Guid inboundId, CancellationToken cancellationToken)
    {
        var result = await _kernel.ExecuteAsync(context, command, cancellationToken).ConfigureAwait(false);
        if (result.Duplicate)
        {
            return new EInvoiceOutcome(EInvoiceOutcomeKind.AlreadyReceived, MessageId: message.MessageId, InboundId: inboundId);
        }

        if (result.Succeeded)
        {
            var received = result.Events.Select(e => e.Event).OfType<EInvoiceReceived>().Single();
            var kind = EInvoicingHandlers.ReceivedStatus(received) switch
            {
                InboundEInvoiceStatus.Unreadable => EInvoiceOutcomeKind.Unreadable,
                InboundEInvoiceStatus.NeedsAttention => EInvoiceOutcomeKind.NeedsAttention,
                _ => EInvoiceOutcomeKind.Received,
            };
            return new EInvoiceOutcome(kind, MessageId: message.MessageId, InboundId: inboundId);
        }

        if (!result.Errors.Any(e => e.Code == EInvoiceErrors.DuplicateFile)
            && result.Errors.Any(e => e.Code == EInvoiceErrors.DuplicateNumber)
            && command is { Invoice: { } duplicateInvoice, Format: { } format })
        {
            // A repeated seller number is recorded so people see it (#289); the handler finds the holder itself, by the
            // seller's identifier and the number only (design rule 7).
            var duplicate = new RecordDuplicateEInvoice(
                DuplicateCommandId(_tenant, context.Company, command.Channel, command.MessageId),
                inboundId,
                command.Channel,
                command.MessageId,
                command.ContentSha256,
                command.Length,
                format,
                duplicateInvoice,
                command.ParseProblems ?? [],
                command.PdfSha256,
                command.VendorId);
            return await RecordDuplicateAsync(context, duplicate, message, inboundId, result.Errors, cancellationToken).ConfigureAwait(false);
        }

        var outcome = result.Errors.Any(e => e.Code == EInvoiceErrors.DuplicateFile) ? EInvoiceOutcomeKind.DuplicateFile
            : result.Errors.Any(e => e.Code == EInvoiceErrors.DuplicateNumber) ? EInvoiceOutcomeKind.DuplicateNumber
            : result.Errors.Any(e => e.Code is EInvoiceErrors.InboundExists or KernelErrorCodes.CommandIdReused) ? EInvoiceOutcomeKind.AlreadyReceived
            : throw new InvalidOperationException(
                $"Recording the e-invoice message {message.MessageId} was refused: {string.Join("; ", result.Errors.Select(e => $"{e.Code} {e.Message}"))}");
        return new EInvoiceOutcome(outcome, MessageId: message.MessageId, InboundId: inboundId, Errors: result.Errors);
    }

    /// <summary>Records a refused duplicate number as a <c>duplicate</c> inbound e-invoice; the outcome carries the receive's refusal.</summary>
    private async Task<EInvoiceOutcome> RecordDuplicateAsync(
        CommandContext context, RecordDuplicateEInvoice command, EInvoiceInboundMessage message, Guid inboundId, IReadOnlyList<TypedError> refusal, CancellationToken cancellationToken)
    {
        var result = await _kernel.ExecuteAsync(context, command, cancellationToken).ConfigureAwait(false);
        if (result.Succeeded && !result.Duplicate)
        {
            return new EInvoiceOutcome(EInvoiceOutcomeKind.DuplicateNumber, MessageId: message.MessageId, InboundId: inboundId, Errors: refusal);
        }

        if (result.Duplicate || result.Errors.Any(e => e.Code is EInvoiceErrors.InboundExists or KernelErrorCodes.CommandIdReused))
        {
            return new EInvoiceOutcome(EInvoiceOutcomeKind.AlreadyReceived, MessageId: message.MessageId, InboundId: inboundId);
        }

        if (result.Errors.FirstOrDefault(e => e.Code == EInvoiceErrors.DuplicateFile) is { } sameFile)
        {
            return new EInvoiceOutcome(EInvoiceOutcomeKind.DuplicateFile, MessageId: message.MessageId, InboundId: inboundId, Errors: [sameFile]);
        }

        // The holder let the number go meanwhile (not-a-duplicate), or something else refused: read again on the next poll.
        throw new InvalidOperationException(
            $"Recording the e-invoice message {message.MessageId} as a duplicate was refused: {string.Join("; ", result.Errors.Select(e => e.Code))}");
    }

    /// <summary>
    /// <paramref name="unreadable"/> with the format, invoice and problems the installed formats read from
    /// <paramref name="content"/> (typed fields only); unreadable with a problem when a format or the rules throw on it.
    /// </summary>
    internal static ReceiveEInvoice Parse(ReceiveEInvoice unreadable, ReadOnlyMemory<byte> content, EInvoiceProviderSet providers, CancellationToken cancellationToken)
    {
        try
        {
            // Only reading the file can make it unreadable: a format that throws on it, or rules that cannot check it.
            var (format, read) = EInvoiceFormats.Read(content, providers.Formats);
            if (read.Invoice is { } parsed)
            {
                _ = EInvoiceRules.Check(parsed);
            }

            return unreadable with { Format = read.Invoice is null ? null : format, Invoice = read.Invoice, ParseProblems = read.Problems };
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // A poison file is recorded as unreadable, stored as it came, so the inbox goes on.
            return unreadable with { ParseProblems = [new EInvoiceProblem(EInvoiceErrors.FieldInvalid, "The file could not be read.")] };
        }
    }

    /// <summary>The vendor the seller's identifiers name, and only when nothing contradicts it (never by name).</summary>
    internal static async Task<Guid?> MatchVendorAsync(IStateStore state, TenantId tenant, CompanyId company, EInvoiceParty seller, CancellationToken cancellationToken)
    {
        var vendors = (await EInvoiceStates.ListAsync(state, tenant, PurchaseStreams.VendorCategory, company, cancellationToken).ConfigureAwait(false))
            .Select(r => r.State)
            .OfType<VendorState>()
            .Select(v => new VendorCandidate(v.VendorId, v.RegistrationNumber, v.VatNumber))
            .ToArray();
        return VendorMatcher.Match(seller, vendors) is { } match && VendorMatcher.Agrees(seller, vendors.Single(v => v.VendorId == match)) ? match : null;
    }
}

/// <summary>
/// How the outbound subscriber treats failures, so one bad event never blocks sending (a poison event): every failure
/// of an event is counted, and after <see cref="MaxAttempts"/> tries the worker gives up on it
/// (<see cref="EInvoiceOutboundWorker.GiveUpAsync(RecordedEvent, Exception, CancellationToken)"/>): a send request is recorded
/// as failed, a marked posting as a refused automatic send. A failure that says "not now" (an unreachable or paused channel, a
/// receiver list that was never read, an answer that could not be recorded, a PDF that is not there or could not be made) is
/// thrown on without counting: <see cref="EInvoiceDeliveries"/> lets the event wait (spec e-invoice-channel-seams, decisions 11,
/// 13 and 14a). A failure of the moment, such as a database that is away (<see cref="SubscriberFailures.Passes"/>), is not counted
/// either, unless it came out of the channel's call (<see cref="EInvoiceCallFailedException"/>): it is thrown on, and the event comes
/// again (#1061). Counts are kept per event in memory, by its stream and version, so every tenant has its own.
/// </summary>
/// <param name="maxAttempts">Tries of an event before giving up; at least 1.</param>
public sealed class EInvoiceRetries(int maxAttempts = 5)
{
    private readonly ConcurrentDictionary<(StreamId Stream, long Version), int> _failures = new();

    /// <summary>Tries of an event before giving up.</summary>
    public int MaxAttempts { get; } = maxAttempts >= 1 ? maxAttempts : throw new ArgumentOutOfRangeException(nameof(maxAttempts));

    /// <summary>Handles one event; rethrows a failure that is to be tried again, and gives up after the last attempt.</summary>
    /// <param name="worker">The worker of the event's tenant.</param>
    /// <param name="recorded">The event.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public Task<EInvoiceOutcome> HandleAsync(EInvoiceOutboundWorker worker, RecordedEvent recorded, CancellationToken cancellationToken = default) =>
        HandleAsync(worker, recorded, madeFor: null, cancellationToken);

    /// <summary>Handles one event that may have waited, as <see cref="HandleAsync(EInvoiceOutboundWorker, RecordedEvent, CancellationToken)"/> does.</summary>
    /// <param name="worker">The worker of the event's tenant.</param>
    /// <param name="recorded">The event.</param>
    /// <param name="madeFor">The environment it waited for, or null.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    internal async Task<EInvoiceOutcome> HandleAsync(EInvoiceOutboundWorker worker, RecordedEvent recorded, string? madeFor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(worker);
        ArgumentNullException.ThrowIfNull(recorded);
        EInvoiceOutcome outcome;
        try
        {
            outcome = await worker.HandleAsync(recorded, mayCall: true, madeFor, mayAskForPdf: true, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (!EInvoiceDeliveries.MustWait(e) && (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested))
        {
            if (IsOfTheMoment(e) || !UsesUpTheLast(recorded))
            {
                throw;
            }

            outcome = await worker.GiveUpAsync(recorded, e, cancellationToken).ConfigureAwait(false);
        }

        Forget(recorded);
        return outcome;
    }

    /// <summary>Counts a failure of the event; true when that was its last try.</summary>
    /// <param name="recorded">The event.</param>
    internal bool UsesUpTheLast(RecordedEvent recorded) => _failures.AddOrUpdate((recorded.Stream, recorded.Version), 1, (_, n) => n + 1) >= MaxAttempts;

    /// <summary>
    /// A failure of the moment that is ours. What the channel's call throws and what says "not now" (<see cref="EInvoiceDeliveries.MustWait"/>)
    /// is not, though the time limit of a call may be inside it.
    /// </summary>
    internal static bool IsOfTheMoment(Exception failure) =>
        failure is not EInvoiceCallFailedException && !EInvoiceDeliveries.MustWait(failure) && SubscriberFailures.Passes(failure);

    /// <summary>Forgets the failures of an event that is done.</summary>
    /// <param name="recorded">The event.</param>
    internal void Forget(RecordedEvent recorded) => _failures.TryRemove((recorded.Stream, recorded.Version), out _);
}

/// <summary>Committed state as the workers read it.</summary>
internal static class EInvoiceStates
{
    /// <summary>The page size of a category listing.</summary>
    private const int Page = 500;

    public static async Task<TState?> GetAsync<TState>(IStateStore state, TenantId tenant, StreamId stream, CancellationToken cancellationToken)
        where TState : class =>
        (await state.GetStateAsync(tenant, stream, cancellationToken).ConfigureAwait(false))?.State as TState;

    /// <summary>Every stream of a category of one company (keys starting with its id).</summary>
    public static async Task<IReadOnlyList<StateRow>> ListAsync(IStateStore state, TenantId tenant, string category, CompanyId company, CancellationToken cancellationToken)
    {
        var prefix = company.Value.ToString("D") + ":";
        var rows = new List<StateRow>();
        string? after = null;
        while (true)
        {
            var page = await state.ListStatesAsync(tenant, category, prefix, after, Page, cancellationToken).ConfigureAwait(false);
            rows.AddRange(page);
            if (page.Count < Page)
            {
                return rows;
            }

            after = page[^1].Stream.Key;
        }
    }

    /// <summary>
    /// What <paramref name="keep"/> keeps of every stream of a category of the tenant, page by page until a page comes back
    /// empty. Only what is kept stays in memory, not the pages (review of #971).
    /// </summary>
    public static async Task<IReadOnlyList<T>> KeepAsync<T>(IStateStore state, TenantId tenant, string category, Func<StateRow, T?> keep, CancellationToken cancellationToken)
        where T : struct
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(keep);
        var limit = Math.Min(Page, QueryDefinition.MaxLimit);
        var kept = new List<T>();
        string? after = null;
        while (true)
        {
            var page = await state.ListStatesAsync(tenant, category, "", after, limit, cancellationToken).ConfigureAwait(false);
            if (page.Count == 0)
            {
                return kept;
            }

            // Read on until a page comes back empty: a store may return fewer rows than asked for before the end.
            foreach (var row in page)
            {
                if (keep(row) is { } item)
                {
                    kept.Add(item);
                }
            }

            after = page[^1].Stream.Key;
        }
    }

    /// <summary>Every e-invoicing setup of the tenant, page by page to the end (spec N95).</summary>
    public static async Task<IReadOnlyList<(CompanyId Company, EInvoicingSetup Setup)>> SetupsAsync(IStateStore state, TenantId tenant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);
        var limit = Math.Min(Page, QueryDefinition.MaxLimit);
        var setups = new List<(CompanyId, EInvoicingSetup)>();
        string? after = null;
        while (true)
        {
            var page = await state.ListStatesAsync(tenant, EInvoicingStreams.SetupCategory, "", after, limit, cancellationToken).ConfigureAwait(false);
            if (page.Count == 0)
            {
                return setups;
            }

            foreach (var row in page)
            {
                if (row.State is EInvoicingSetup setup && Guid.TryParseExact(row.Stream.Key, "D", out var id))
                {
                    setups.Add((new CompanyId(id), setup));
                }
            }

            // Read on until a page comes back empty: a store may return fewer rows than asked for before the end.
            after = page[^1].Stream.Key;
        }
    }

    /// <summary>
    /// The company's mailbox: the registration and VAT number of the finance seller (spec seller-master-data SM33): the
    /// company details', or without details the company's registration number and no VAT number.
    /// </summary>
    public static async Task<EInvoiceChannelAccount> AccountAsync(IStateStore state, TenantId tenant, CompanyId company, CancellationToken cancellationToken)
    {
        var details = await GetAsync<CompanyDetails>(state, tenant, FinanceStreams.CompanyDetails(company), cancellationToken).ConfigureAwait(false);
        var companyState = details is null ? await GetAsync<CompanyState>(state, tenant, FinanceStreams.Company(company), cancellationToken).ConfigureAwait(false) : null;
        return new EInvoiceChannelAccount(tenant, company, RegistrationNumber(details, companyState), Text(details?.VatNumber));
    }

    /// <summary>The registration number of the company card, the same for a call to the channel and for a connection request (24i).</summary>
    /// <param name="details">The company details, or null when nobody entered any.</param>
    /// <param name="company">The company, for one without details.</param>
    public static string? RegistrationNumber(CompanyDetails? details, CompanyState? company) => Text(details is null ? company?.RegistrationNo : details.RegistrationNumber);

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>Ids the workers derive from what triggered them, so a redelivery is a retry.</summary>
internal static class EInvoiceIds
{
    /// <summary>The tenant-derived id (<see cref="DerivedIds.For"/>) of a triggering event and a purpose.</summary>
    public static Guid Derive(TenantId tenant, RecordedEvent trigger, string purpose)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        return DerivedIds.For(tenant, "e-invoicing." + purpose, trigger.Stream.ToString(), trigger.Version.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>A channel's message id as a part of a derived id: its SHA-256, so any text (line feeds included) is safe.</summary>
    public static string Text(string messageId) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(messageId ?? "")));
}
