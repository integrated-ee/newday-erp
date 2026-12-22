using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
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
    Waiting, // stub for tests (#84)
}

/// <summary>The result of one worker step.</summary>
/// <param name="Kind">What happened.</param>
/// <param name="DocumentType">The document type, for outbound steps.</param>
/// <param name="DocumentNo">The document number, for outbound steps.</param>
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
/// <param name="MaxAttempts">Deliveries of one request before the subscriber gives up on an unreachable channel; default 5.</param>
/// <param name="StatusWindow">How long after the last delivery status change the channel is still asked (open question 29); null for 30 days.</param>
/// <param name="Time">The clock for <paramref name="StatusWindow"/>; null for the system clock.</param>
/// <param name="StatusRefreshInterval">
/// The shortest time between two delivery-status refreshes of a company across every instance that shares the leases
/// (spec N112, open question 46); null for <see cref="DefaultStatusRefreshInterval"/>. Applies only to a worker built
/// with a lease store. The hosted worker passes <see cref="EInvoicingServer.StatusRefreshInterval"/> of its poll interval.
/// </param>
/// <param name="Logger">
/// Where a refresh logs what is not a failure of the refresh (spec N122): a lease lost to another instance, a lease that
/// could not be ended; null for none.
/// </param>
public sealed record EInvoiceWorkerOptions(bool AttachPdf = true, int MaxAttempts = 5, TimeSpan? StatusWindow = null, TimeProvider? Time = null, TimeSpan? StatusRefreshInterval = null, Microsoft.Extensions.Logging.ILogger? Logger = null)
{
    /// <summary>The status window when none is given: 30 days.</summary>
    public static TimeSpan DefaultStatusWindow { get; } = TimeSpan.FromDays(30);

    /// <summary>The status refresh interval when none is given: 2 minutes (spec N112).</summary>
    public static TimeSpan DefaultStatusRefreshInterval { get; } = TimeSpan.FromMinutes(2);
}

/// <summary>
/// Sends e-invoices (spec §4, §5, §5a): reacts to <c>e-invoice.send-requested</c> (serialize, store, attach the PDF, call
/// the channel, record), to <c>sales.invoice-posted</c> and <c>sales.credit-memo-posted</c> that carry the auto-send
/// marker <c>e-invoice.auto-send-requested</c> (auto-send; the marker event itself is not a trigger), and polls delivery
/// status. Runs as the system actor <see cref="Actor"/>; every command it issues has an id derived from its trigger, so
/// a redelivery is a retry.
/// </summary>
public sealed class EInvoiceOutboundWorker
{
    private readonly IKernel _kernel;
    private readonly IStateStore _state;
    private readonly ContentStore _content;
    private readonly EInvoiceProviderSet _providers;
    private readonly IReadOnlyList<IEInvoiceChannel> _channels;
    private readonly TenantId _tenant;
    private readonly EInvoiceWorkerOptions _options;
    private readonly IEInvoicePollLeases? _leases;
    private readonly string? _holder;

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
        IEInvoiceReceiverStore? receivers = null, // stub for tests (#84): not used yet
        EInvoiceCallPause? pause = null) // stub for tests (#84): not used yet
    {
        _kernel = kernel ?? throw new ArgumentNullException(nameof(kernel));
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _content = content ?? throw new ArgumentNullException(nameof(content));
        _providers = providers ?? throw new ArgumentNullException(nameof(providers));
        _channels = channels ?? throw new ArgumentNullException(nameof(channels));
        _tenant = tenant;
        _options = options ?? new EInvoiceWorkerOptions();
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
        IEInvoiceReceiverStore? receivers = null, // stub for tests (#84)
        EInvoiceCallPause? pause = null) // stub for tests (#84)
        : this(kernel, state, content, providers, channels, tenant, options, receivers, pause)
    {
        ArgumentNullException.ThrowIfNull(leases);
        ArgumentException.ThrowIfNullOrWhiteSpace(holder);
        _leases = leases;
        _holder = holder;
    }

    /// <summary>The system actor the worker commits as.</summary>
    public static Actor Actor { get; } = new("e-invoicing.send", ActorKind.System);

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
    /// <exception cref="EInvoiceChannelUnavailableException">The channel is unreachable; nothing was recorded.</exception>
    /// <exception cref="EInvoicePdfNotReadyException">The PDF is not rendered yet; nothing was sent.</exception>
    public async Task<EInvoiceOutcome> HandleAsync(RecordedEvent recorded, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        if (EInvoicingStreams.CompanyOf(recorded.Stream.Key) is not { } company)
        {
            return new EInvoiceOutcome(EInvoiceOutcomeKind.Ignored);
        }

        return recorded.Event switch
        {
            EInvoiceSendRequested request when recorded.Stream.Category == EInvoicingStreams.OutboundCategory =>
                await SendAsync(company, recorded, request, cancellationToken).ConfigureAwait(false),
            SalesInvoicePosted invoice when recorded.Stream.Category == SalesStreams.InvoiceCategory =>
                await AutoSendAsync(company, recorded, EInvoiceDocumentTypes.SalesInvoice, invoice.No, Buyer(invoice.CustomerName, invoice.Customer), cancellationToken).ConfigureAwait(false),
            // A standalone credit memo is not issued yet (docs/specs/standalone-credit-memos.md SCM45, open question 8).
            SalesCreditMemoPosted memo when recorded.Stream.Category == SalesStreams.CreditMemoCategory && memo.InvoiceNo is not null =>
                await AutoSendAsync(company, recorded, EInvoiceDocumentTypes.SalesCreditMemo, memo.No, Buyer(memo.CustomerName, memo.Customer), cancellationToken).ConfigureAwait(false),
            _ => new EInvoiceOutcome(EInvoiceOutcomeKind.Ignored),
        };
    }

    /// <summary>Records a send request the subscriber gave up on (after <see cref="EInvoiceWorkerOptions.MaxAttempts"/>) as failed with <see cref="EInvoiceErrors.ChannelUnavailable"/>.</summary>
    /// <param name="recorded">The <c>e-invoice.send-requested</c> event.</param>
    /// <param name="reason">The last exception.</param>
    /// <param name="cancellationToken">Cancels the step.</param>
    public async Task<EInvoiceOutcome> GiveUpAsync(RecordedEvent recorded, Exception reason, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        ArgumentNullException.ThrowIfNull(reason);
        if (recorded.Event is not EInvoiceSendRequested request
            || recorded.Stream.Category != EInvoicingStreams.OutboundCategory
            || EInvoicingStreams.CompanyOf(recorded.Stream.Key) is not { } company)
        {
            // An automatic send that kept failing (its receiver check) is not recorded: a person can still send.
            return new EInvoiceOutcome(EInvoiceOutcomeKind.Ignored);
        }

        if (!await IsPendingAsync(company, request, cancellationToken).ConfigureAwait(false))
        {
            return new EInvoiceOutcome(EInvoiceOutcomeKind.AlreadyRecorded, request.DocumentType, request.DocumentNo);
        }

        // An unreachable channel is channel-unavailable; anything else that kept failing (the PDF never came, the file
        // could not be made) is channel-rejected, so a person sees it and can send again.
        var (code, message) = reason switch
        {
            EInvoiceChannelUnavailableException => (EInvoiceErrors.ChannelUnavailable, "The channel could not be reached, so the e-invoice was not sent."),
            EInvoicePdfNotReadyException => (EInvoiceErrors.ChannelRejected, "The document's PDF was not rendered in time, so the e-invoice was not sent."),
            _ => (EInvoiceErrors.ChannelRejected, $"The e-invoice could not be sent ({reason.GetType().Name})."),
        };
        var command = new RecordEInvoiceSendFailure(RecordCommandId(_tenant, recorded), request.DocumentType, request.DocumentNo, request.Attempt, code, message);
        return await RecordAsync(company, recorded, request, command, EInvoiceOutcomeKind.Failed, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Asks the channel about every sent attempt of the company that is not delivered or rejected yet and records what
    /// changed (spec N31). With a lease store (spec N112–N119, #307), only under the company's
    /// <see cref="EInvoiceLeaseKind.DeliveryStatus"/> lease: one <see cref="EInvoiceOutcomeKind.PollInProgress"/> while
    /// another instance refreshes it, one <see cref="EInvoiceOutcomeKind.Throttled"/> within
    /// <see cref="EInvoiceWorkerOptions.StatusRefreshInterval"/> of its last refresh; nothing to ask about takes no lease.
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="cancellationToken">Cancels the step.</param>
    /// <exception cref="EInvoiceChannelUnavailableException">The channel is unreachable; what was recorded before stays.</exception>
    public async Task<IReadOnlyList<EInvoiceOutcome>> RefreshStatusesAsync(CompanyId company, CancellationToken cancellationToken = default)
    {
        // Reading our own state costs the operator nothing: decide what to ask before taking a lease (N117).
        var questions = await QuestionsAsync(company, cancellationToken).ConfigureAwait(false);
        if (questions.Count == 0)
        {
            return [];
        }

        if (_leases is null || _holder is null)
        {
            return await AskAsync(company, questions, null, cancellationToken).ConfigureAwait(false);
        }

        // One refresh of a company at a time on any instance, and at most one per interval, also when the last one
        // failed: a refresh counts from the moment it is granted (N112, N113, N116).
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
                return [new EInvoiceOutcome(EInvoiceOutcomeKind.Throttled)];
            case EInvoicePollDecision.Leased:
                return [new EInvoiceOutcome(EInvoiceOutcomeKind.PollInProgress)];
        }

        var lease = new HeldLease(_leases, grant.Lease ?? throw new InvalidOperationException("A granted status lease must come with the lease."));
        IReadOnlyList<EInvoiceOutcome> outcomes;
        try
        {
            outcomes = await AskAsync(company, questions, lease, cancellationToken).ConfigureAwait(false);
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
        return outcomes;
    }

    /// <summary>The sent attempts of the company the channel is to be asked about, with the channel to ask.</summary>
    private async Task<List<StatusQuestion>> QuestionsAsync(CompanyId company, CancellationToken cancellationToken)
    {
        var questions = new List<StatusQuestion>();
        foreach (var row in await EInvoiceStates.ListAsync(_state, _tenant, EInvoicingStreams.OutboundCategory, company, cancellationToken).ConfigureAwait(false))
        {
            // The latest attempt that reached the channel: a status may change again (delivered, then rejected by the
            // buyer, then delivered after all), and each change is recorded.
            if (row.State is OutboundEInvoiceState { Attempts.Count: > 0 } state
                && state.Attempts[^1] is { MessageId: not null, Status: OutboundEInvoiceStatus.Sent or OutboundEInvoiceStatus.Delivered or OutboundEInvoiceStatus.ReceiverRejected } attempt
                && _channels.FirstOrDefault(c => c.Code == attempt.Channel) is { } channel
                && (attempt.Status == OutboundEInvoiceStatus.Sent || await StillAskedAsync(row.Stream, cancellationToken).ConfigureAwait(false)))
            {
                questions.Add(new StatusQuestion(row.Stream, row.Version, state, attempt, channel));
            }
        }

        return questions;
    }

    /// <summary>
    /// Asks the channel about each attempt and records what changed. Under a lease, renews it before each question (one
    /// question is one call of the operator, N115) and again after each answer before recording it (N123), and stops when
    /// the lease was lost to another instance.
    /// </summary>
    private async Task<IReadOnlyList<EInvoiceOutcome>> AskAsync(CompanyId company, List<StatusQuestion> questions, HeldLease? lease, CancellationToken cancellationToken)
    {
        var outcomes = new List<EInvoiceOutcome>();
        EInvoiceChannelAccount? account = null;
        foreach (var (stream, version, state, attempt, channel) in questions)
        {
            if (!await StillHeldAsync(company, lease, cancellationToken).ConfigureAwait(false))
            {
                break;
            }

            account ??= await EInvoiceStates.AccountAsync(_state, _tenant, company, cancellationToken).ConfigureAwait(false);
            if (await channel.GetStatusAsync(account, attempt.MessageId!, cancellationToken).ConfigureAwait(false) is not { } report)
            {
                continue;
            }

            // The answer may arrive after a stall past the lease: if another instance took the company over meanwhile, it
            // may already have recorded a newer answer, and recording this one would flip the status back (N123). The
            // answer is dropped and asked again in a later refresh. A lease that expired but was not taken renews.
            if (!await StillHeldAsync(company, lease, cancellationToken).ConfigureAwait(false))
            {
                break;
            }

            // One id per report and per stream version: the same report again is a retry, a later change is new.
            var command = new RecordEInvoiceDeliveryStatus(
                DerivedIds.For(
                    _tenant,
                    "e-invoicing.delivery-status",
                    stream.ToString(),
                    version.ToString(CultureInfo.InvariantCulture),
                    attempt.Attempt.ToString(CultureInfo.InvariantCulture),
                    report.Status.ToString(),
                    EInvoiceIds.Text(report.Detail ?? "")),
                state.DocumentType,
                state.DocumentNo,
                attempt.Attempt,
                report.Status,
                report.Detail);
            var context = Context(company, $"Record the delivery status {channel.Code} reported", new SourceReference("event", stream.ToString()));
            var result = await _kernel.ExecuteAsync(context, command, cancellationToken).ConfigureAwait(false);
            if (result.Committed && !result.Duplicate && result.Events.Count > 0)
            {
                outcomes.Add(new EInvoiceOutcome(EInvoiceOutcomeKind.StatusRecorded, state.DocumentType, state.DocumentNo));
            }
        }

        return outcomes;
    }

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

    /// <summary>
    /// True while a delivered or rejected attempt's last status change is younger than the status window (open question
    /// 29); without the stream's history the channel is not asked again after the first final status.
    /// </summary>
    private async Task<bool> StillAskedAsync(StreamId stream, CancellationToken cancellationToken)
    {
        if ((_state as IStreamLog ?? _kernel as IStreamLog) is not { } log)
        {
            return false;
        }

        var last = (await log.ReadStreamAsync(_tenant, stream, cancellationToken).ConfigureAwait(false))
            .LastOrDefault(e => e.Event is EInvoiceDeliveryStatusRecorded);
        return last is not null && Now() - last.CommittedAt <= (_options.StatusWindow ?? EInvoiceWorkerOptions.DefaultStatusWindow);
    }

    private async Task<EInvoiceOutcome> SendAsync(CompanyId company, RecordedEvent recorded, EInvoiceSendRequested request, CancellationToken cancellationToken)
    {
        if (!await IsPendingAsync(company, request, cancellationToken).ConfigureAwait(false))
        {
            return new EInvoiceOutcome(EInvoiceOutcomeKind.AlreadyRecorded, request.DocumentType, request.DocumentNo);
        }

        var format = _providers.Format(request.Format);
        if (_channels.FirstOrDefault(c => c.Code == request.Channel) is not { } channel || format is null)
        {
            // No connection to the channel (or the format is gone): recorded as failed, never left pending.
            var unavailable = new RecordEInvoiceSendFailure(
                RecordCommandId(_tenant, recorded),
                request.DocumentType,
                request.DocumentNo,
                request.Attempt,
                EInvoiceErrors.ChannelUnavailable,
                format is null ? "The e-invoice format is not installed, so the e-invoice was not sent." : "No connection to the channel is configured on this server, so the e-invoice was not sent.");
            return await RecordAsync(company, recorded, request, unavailable, EInvoiceOutcomeKind.Failed, cancellationToken).ConfigureAwait(false);
        }

        // The same request always serializes to the same bytes under the same key (spec N25): a retry after a crash
        // sends exactly what the channel may already have.
        var key = RecordCommandId(_tenant, recorded);
        var fileId = FileIdOf(key);
        if (await AttemptBytesAsync(company, key, fileId, format, recorded, request, cancellationToken).ConfigureAwait(false) is not { } attemptBytes)
        {
            // The attempt's pinned bytes are gone from the content store. Rebuilding them could send something other than
            // what the channel may already hold under this key (after an erasure, without the name), and throwing would
            // redeliver forever. Recorded as failed with a typed error instead: the next attempt has a new key and builds
            // its own bytes (#508 ILE3).
            var missing = new RecordEInvoiceSendFailure(
                key,
                request.DocumentType,
                request.DocumentNo,
                request.Attempt,
                EInvoiceErrors.AttemptContentMissing,
                "The stored file of this sending attempt is missing from the content store, so it was not sent again; send the e-invoice again.");
            return await RecordAsync(company, recorded, request, missing, EInvoiceOutcomeKind.Failed, cancellationToken).ConfigureAwait(false);
        }

        var (bytes, stored) = attemptBytes;
        var pdf = await PdfAsync(company, request.DocumentType, request.DocumentNo, cancellationToken).ConfigureAwait(false);
        var account = await EInvoiceStates.AccountAsync(_state, _tenant, company, cancellationToken).ConfigureAwait(false);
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
        var result = await channel.SendAsync(message, cancellationToken).ConfigureAwait(false);
        if (result.Accepted)
        {
            var sent = new RecordEInvoiceSent(key, request.DocumentType, request.DocumentNo, request.Attempt, stored.Sha256, stored.Length, fileName, result.MessageId ?? "", result.AlreadySent);
            return await RecordAsync(company, recorded, request, sent, EInvoiceOutcomeKind.Sent, cancellationToken).ConfigureAwait(false);
        }

        var error = result.Error ?? new EInvoiceProblem(EInvoiceErrors.ChannelRejected, $"{channel.Code} refused the e-invoice without a reason.");
        var failed = new RecordEInvoiceSendFailure(key, request.DocumentType, request.DocumentNo, request.Attempt, error.Code, error.Message, error.Field, error.Rule);
        return await RecordAsync(company, recorded, request, failed, EInvoiceOutcomeKind.Failed, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The bytes of a send attempt (#508 ILE2, ILE3). The first delivery serializes the request with each line's item
    /// name (BT-153) as it reads on the invoice: the line's sealed person text unless erased, else the plain description;
    /// the format never sees the sealed value. The bytes are stored and pinned under the attempt's key before sending, so
    /// a redelivery of the same attempt sends exactly those bytes again, even after the subject's erasure. Null when the
    /// attempt has a pin whose content is no longer in the store.
    /// </summary>
    private async Task<(byte[] Bytes, ContentRef Stored)?> AttemptBytesAsync(CompanyId company, Guid key, string fileId, IEInvoiceFormat format, RecordedEvent recorded, EInvoiceSendRequested request, CancellationToken cancellationToken)
    {
        var pin = "e-invoice-attempt-" + key.ToString("N");
        if (await _content.PinnedAsync(_tenant, company, pin, cancellationToken).ConfigureAwait(false) is { } pinned)
        {
            return await _content.ReadAsync(_tenant, company, pinned.Sha256, cancellationToken).ConfigureAwait(false) is { } earlier ? (earlier, pinned) : null;
        }

        var invoice = request.Invoice with
        {
            Lines = [.. request.Invoice.Lines.Select(l => l.PersonItemName is null ? l : l with { ItemName = SalesLineText.Display(l.ItemName, l.PersonItemName), PersonItemName = null })],
        };
        var bytes = format.Serialize(invoice, new EInvoiceSerializeContext(fileId, FileDateOf(recorded, request)));
        var stored = await _content.PutAsync(_tenant, company, bytes, cancellationToken).ConfigureAwait(false);
        var winner = await _content.PinAsync(_tenant, company, pin, stored, cancellationToken).ConfigureAwait(false);
        if (winner.Sha256 == stored.Sha256)
        {
            return (bytes, stored);
        }

        // Another delivery of the same attempt pinned first: send what it pinned.
        return await _content.ReadAsync(_tenant, company, winner.Sha256, cancellationToken).ConfigureAwait(false) is { } theirs ? (theirs, winner) : null;
    }

    private async Task<EInvoiceOutcome> RecordAsync(CompanyId company, RecordedEvent recorded, EInvoiceSendRequested request, Command command, EInvoiceOutcomeKind kind, CancellationToken cancellationToken)
    {
        var context = Context(company, $"Record the result of sending {request.DocumentNo} as an e-invoice", Source(recorded));
        var result = await _kernel.ExecuteAsync(context, command, cancellationToken).ConfigureAwait(false);
        if (result.Duplicate || (!result.Succeeded && result.Errors.Any(e => e.Code is EInvoiceErrors.AttemptNotPending or KernelErrorCodes.CommandIdReused)))
        {
            return new EInvoiceOutcome(EInvoiceOutcomeKind.AlreadyRecorded, request.DocumentType, request.DocumentNo);
        }

        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                $"Recording the e-invoice {request.DocumentNo} was refused: {string.Join("; ", result.Errors.Select(e => $"{e.Code} {e.Message}"))}");
        }

        return new EInvoiceOutcome(kind, request.DocumentType, request.DocumentNo);
    }

    private async Task<EInvoiceOutcome> AutoSendAsync(CompanyId company, RecordedEvent recorded, string documentType, string documentNo, EInvoiceParty buyer, CancellationToken cancellationToken)
    {
        // The posting decided (spec §5a, N104–N108): only a posting that carries the auto-send marker in its own commit
        // is sent, whatever the setup says now and whenever the posting is delivered; commit times decide nothing.
        if (await EInvoiceStates.GetAsync<EInvoiceAutoSendRequested>(_state, _tenant, EInvoicingStreams.AutoSend(company, documentType, documentNo), cancellationToken).ConfigureAwait(false) is null)
        {
            return new EInvoiceOutcome(EInvoiceOutcomeKind.Ignored, documentType, documentNo);
        }

        var setup = await EInvoiceStates.GetAsync<EInvoicingSetup>(_state, _tenant, EInvoicingStreams.Setup(company), cancellationToken).ConfigureAwait(false);
        if (setup is null || _channels.FirstOrDefault(c => c.Code == setup.Channel) is not { } channel)
        {
            return new EInvoiceOutcome(EInvoiceOutcomeKind.Ignored, documentType, documentNo);
        }

        if (await EInvoiceStates.GetAsync<OutboundEInvoiceState>(_state, _tenant, EInvoicingStreams.Outbound(company, documentType, documentNo), cancellationToken).ConfigureAwait(false) is not null)
        {
            return new EInvoiceOutcome(EInvoiceOutcomeKind.AlreadyRecorded, documentType, documentNo);
        }

        var account = await EInvoiceStates.AccountAsync(_state, _tenant, company, cancellationToken).ConfigureAwait(false);
        if (!await channel.IsReceiverAsync(account, buyer, cancellationToken).ConfigureAwait(false))
        {
            return new EInvoiceOutcome(EInvoiceOutcomeKind.NotAReceiver, documentType, documentNo);
        }

        var context = Context(company, $"Send {documentNo} as an e-invoice: the buyer receives them through {channel.Code}", Source(recorded));
        var result = await _kernel.ExecuteAsync(context, new SendEInvoice(AutoSendCommandId(_tenant, recorded), documentType, documentNo), cancellationToken).ConfigureAwait(false);

        // kernel.locks-exhausted is of the moment (period-close decision 18): nothing is recorded, the posting is delivered again.
        TransientResultException.ThrowIfTransient(result);
        if (result.Duplicate)
        {
            return new EInvoiceOutcome(EInvoiceOutcomeKind.AlreadyRecorded, documentType, documentNo);
        }

        if (result.Succeeded)
        {
            return new EInvoiceOutcome(EInvoiceOutcomeKind.Requested, documentType, documentNo);
        }

        if (!result.Errors.Any(e => e.Code == EInvoiceErrors.BusinessRule))
        {
            // Sent meanwhile by a person, e-invoicing turned off, or the pair marked an internal correction since the
            // posting (spec annex-internal-pairs decision 5): nothing to record, and nothing to retry.
            return new EInvoiceOutcome(EInvoiceOutcomeKind.AlreadyRecorded, documentType, documentNo, Errors: result.Errors);
        }

        var refusal = new RecordEInvoiceAutoSendRefusal(DerivedIds.For(_tenant, "e-invoicing.auto-send-refusal", recorded.Stream.ToString(), recorded.Version.ToString(CultureInfo.InvariantCulture)), documentType, documentNo, EInvoiceRules.AsProblems(result.Errors));
        var recordedRefusal = await _kernel.ExecuteAsync(context, refusal, cancellationToken).ConfigureAwait(false);
        TransientResultException.ThrowIfTransient(recordedRefusal);
        return recordedRefusal.Succeeded && !recordedRefusal.Duplicate
            ? new EInvoiceOutcome(EInvoiceOutcomeKind.AutoSendRefused, documentType, documentNo, Errors: result.Errors)
            : new EInvoiceOutcome(EInvoiceOutcomeKind.AlreadyRecorded, documentType, documentNo, Errors: result.Errors);
    }

    /// <summary>
    /// The e-invoice file's date (spec company-time-zone Z30–Z33, Z40): the send request's commit instant read in the
    /// zone the request recorded (<see cref="CompanyTime.Today"/>), never the worker's clock or the company's zone now, so
    /// a retry sends the same bytes. A request recorded before #316 has no zone and keeps the UTC date.
    /// </summary>
    private static DateOnly FileDateOf(RecordedEvent recorded, EInvoiceSendRequested request) =>
        CompanyTime.Today(recorded.CommittedAt, request.TimeZone);

    /// <summary>The PDF of the document's latest rendered version; null without the documents module or when rendering failed.</summary>
    private async Task<byte[]?> PdfAsync(CompanyId company, string documentType, string documentNo, CancellationToken cancellationToken)
    {
        if (!_options.AttachPdf)
        {
            return null;
        }

        var render = await EInvoiceStates.GetAsync<DocumentRenderState>(_state, _tenant, DocumentStreams.Document(company, documentType, documentNo), cancellationToken).ConfigureAwait(false);
        if (render?.Rendered is { } rendered)
        {
            return await _content.ReadAsync(_tenant, company, rendered.Sha256, cancellationToken).ConfigureAwait(false)
                ?? throw new EInvoicePdfNotReadyException($"The PDF of {documentNo} ({rendered.Sha256}) is not in the content store yet.");
        }

        if (render?.LastFailure is not null)
        {
            return null; // rendering failed: the e-invoice goes without a PDF, and the channel decides (spec N28)
        }

        throw new EInvoicePdfNotReadyException($"The PDF of {documentNo} is not rendered yet.");
    }

    private async Task<bool> IsPendingAsync(CompanyId company, EInvoiceSendRequested request, CancellationToken cancellationToken) =>
        (await EInvoiceStates.GetAsync<OutboundEInvoiceState>(_state, _tenant, EInvoicingStreams.Outbound(company, request.DocumentType, request.DocumentNo), cancellationToken).ConfigureAwait(false))
            ?.Attempts.FirstOrDefault(a => a.Attempt == request.Attempt)?.Status == OutboundEInvoiceStatus.Requested;

    private static EInvoiceParty Buyer(string postedName, PartySnapshot? snapshot) =>
        new(snapshot?.Name ?? postedName, snapshot?.RegistrationNumber, snapshot?.VatNumber, null, null);

    /// <summary>A file name from a document number: characters a file name cannot hold become '-'.</summary>
    private static string FileName(string documentNo) =>
        new([.. documentNo.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-')]);

    private CommandContext Context(CompanyId company, string reason, SourceReference source) =>
        new(_tenant, company, Actor, Provenance: new Provenance(reason, [source]) { Vouched = true });

    private static SourceReference Source(RecordedEvent recorded) =>
        new("event", string.Create(CultureInfo.InvariantCulture, $"{recorded.Stream}@{recorded.Version}"));

    /// <summary>A sent attempt to ask the channel about: its stream at the version read, and the channel to ask.</summary>
    private sealed record StatusQuestion(StreamId Stream, long Version, OutboundEInvoiceState State, OutboundEInvoiceAttempt Attempt, IEInvoiceChannel Channel);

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
                EInvoiceWorkerLog.StatusLeaseNotEnded(logger, company, e);
            }
        }
    }
}

/// <summary>What the e-invoice workers log that is not a failure of their step (spec N122).</summary>
internal static partial class EInvoiceWorkerLog
{
    [LoggerMessage(EventId = 4907, Level = LogLevel.Warning, Message = "E-invoicing: the delivery-status lease of {Company} was lost to another instance; this refresh stopped and the new holder asks the rest")]
    public static partial void StatusLeaseLost(ILogger logger, CompanyId company);

    [LoggerMessage(EventId = 4908, Level = LogLevel.Warning, Message = "E-invoicing: the delivery-status lease of {Company} could not be ended; it expires on its own")]
    public static partial void StatusLeaseNotEnded(ILogger logger, CompanyId company, Exception exception);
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
        foreach (var message in messages)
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
/// of an event is counted, and after <see cref="MaxAttempts"/> deliveries (<see cref="PdfAttempts"/> while the PDF is
/// still being rendered) the worker gives up on it (<see cref="EInvoiceOutboundWorker.GiveUpAsync"/>): a send request
/// is recorded as failed, a posting is not sent automatically. Counts are kept per event in memory.
/// </summary>
/// <param name="maxAttempts">Deliveries of an event before giving up; at least 1.</param>
/// <param name="pdfAttempts">Deliveries an event waits for its document's PDF before giving up; at least 1.</param>
public sealed class EInvoiceRetries(int maxAttempts = 5, int pdfAttempts = 30)
{
    private readonly ConcurrentDictionary<(StreamId Stream, long Version), int> _failures = new();

    /// <summary>Deliveries of an event before giving up.</summary>
    public int MaxAttempts { get; } = maxAttempts >= 1 ? maxAttempts : throw new ArgumentOutOfRangeException(nameof(maxAttempts));

    /// <summary>Deliveries an event waits for its PDF before giving up.</summary>
    public int PdfAttempts { get; } = pdfAttempts >= 1 ? pdfAttempts : throw new ArgumentOutOfRangeException(nameof(pdfAttempts));

    /// <summary>Handles one event; rethrows a failure that is to be delivered again, and gives up after the last attempt.</summary>
    /// <param name="worker">The worker of the event's tenant.</param>
    /// <param name="recorded">The event.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<EInvoiceOutcome> HandleAsync(EInvoiceOutboundWorker worker, RecordedEvent recorded, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(worker);
        ArgumentNullException.ThrowIfNull(recorded);
        var key = (recorded.Stream, recorded.Version);
        try
        {
            var outcome = await worker.HandleAsync(recorded, cancellationToken).ConfigureAwait(false);
            _failures.TryRemove(key, out _);
            return outcome;
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            var limit = e is EInvoicePdfNotReadyException ? PdfAttempts : MaxAttempts;
            if (_failures.AddOrUpdate(key, 1, (_, n) => n + 1) < limit)
            {
                throw;
            }

            var outcome = await worker.GiveUpAsync(recorded, e, cancellationToken).ConfigureAwait(false);
            _failures.TryRemove(key, out _);
            return outcome;
        }
    }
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
        if (await GetAsync<CompanyDetails>(state, tenant, FinanceStreams.CompanyDetails(company), cancellationToken).ConfigureAwait(false) is { } details)
        {
            return new EInvoiceChannelAccount(tenant, company, Text(details.RegistrationNumber), Text(details.VatNumber));
        }

        var companyState = await GetAsync<CompanyState>(state, tenant, FinanceStreams.Company(company), cancellationToken).ConfigureAwait(false);
        return new EInvoiceChannelAccount(tenant, company, Text(companyState?.RegistrationNo), null);
    }

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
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
