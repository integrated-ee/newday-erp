using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using NewDay.Contracts;
using NewDay.Host;
using NewDay.Kernel;

namespace NewDay.Modules.Documents;

/// <summary>The host's sender address (configuration <c>Email:From</c>); the display name is the company's name.</summary>
/// <param name="Address">The address messages are sent from, e.g. <c>invoices@newday.test</c>.</param>
public sealed record EmailSender(string Address);

/// <summary>What the email worker did with one event.</summary>
public enum EmailOutcomeKind
{
    /// <summary>The event is not an <see cref="DocumentEmailRequested"/>.</summary>
    Ignored,

    /// <summary>The transport accepted the message; <see cref="EmailSent"/> was recorded.</summary>
    Sent,

    /// <summary>The server refused the recipient permanently; the hard bounce was recorded.</summary>
    Bounced,

    /// <summary>The message could not be sent; <see cref="EmailFailed"/> was recorded.</summary>
    Failed,

    /// <summary>The message's outcome was recorded already; nothing was sent.</summary>
    AlreadyHandled,

    /// <summary>The company reached its daily sending limit; the message stays requested and is sent from the next UTC day on (spec E47).</summary>
    Held,
}

/// <summary>The result of handling one event.</summary>
/// <param name="Kind">What happened.</param>
/// <param name="MessageId">The message, when the event was a request.</param>
public sealed record EmailOutcome(EmailOutcomeKind Kind, Guid? MessageId = null)
{
    /// <summary>The last unexpected error of a message that <see cref="EmailRetries"/> gave up; null for any other outcome.</summary>
    internal Exception? GivenUpAfter { get; init; }
}

/// <summary>
/// Sends requested messages after their request commits (spec E12–E19). The host runs it as subscriber
/// <c>documents.email</c> of the event log (at-least-once, in commit order); it handles <c>email.requested</c> and
/// ignores every other event. For a message still <see cref="EmailStatus.Requested"/>: reads the PDF from the content
/// store, hands an <see cref="OutgoingEmail"/> to the transport (Message-ID <see cref="MessageIdHeader"/>, from
/// <see cref="EmailSender"/> named after the company, Reply-To and the request's subject and body) and records the
/// outcome as <see cref="Actor"/> in the message's company, with a command id derived from the triggering event.
/// </summary>
public sealed class DocumentEmailWorker
{
    private readonly IKernel _kernel;
    private readonly IStateStore _state;
    private readonly IEmailTransport _transport;
    private readonly ContentStore _content;
    private readonly EmailSender _sender;
    private readonly TenantId _tenant;

    /// <summary>
    /// Answers of the transport not recorded yet (the recording failed): the next attempt records them without asking
    /// the transport again (spec E52). In memory: after a restart the message may be sent again, with the same Message-ID.
    /// </summary>
    private readonly ConcurrentDictionary<Guid, (EmailSendResult Result, DateOnly Day)> _unrecorded = new();

    /// <summary>How many messages the transport has answered while the record of that is missing.</summary>
    internal int Unrecorded => _unrecorded.Count;

    /// <summary>True when the transport has answered the message and only the record is missing: another try sends nothing.</summary>
    /// <param name="messageId">The message.</param>
    internal bool IsUnrecorded(Guid messageId) => _unrecorded.ContainsKey(messageId);

    /// <summary>Creates the worker.</summary>
    /// <param name="kernel">The kernel the record commands go to.</param>
    /// <param name="state">Committed state.</param>
    /// <param name="transport">The transport.</param>
    /// <param name="content">The content store holding the PDFs.</param>
    /// <param name="sender">The host's sender address.</param>
    /// <param name="tenant">The tenant whose event log this worker follows.</param>
    public DocumentEmailWorker(IKernel kernel, IStateStore state, IEmailTransport transport, ContentStore content, EmailSender sender, TenantId tenant)
    {
        _kernel = kernel ?? throw new ArgumentNullException(nameof(kernel));
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _content = content ?? throw new ArgumentNullException(nameof(content));
        _sender = sender ?? throw new ArgumentNullException(nameof(sender));
        _tenant = tenant;
    }

    /// <summary>The system actor the worker's commands run as: id <c>documents.email</c>.</summary>
    public static Actor Actor { get; } = new("documents.email", ActorKind.System);

    /// <summary>The worker's clock: the UTC day of the daily sending limit (spec E47).</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>
    /// Asked before a message is handed to the transport and before a failure is recorded that is no answer of the transport,
    /// once what the step needs was read; what it throws ends the work as it is. Never asked between an answer and its
    /// record. A host that runs the worker under a lease asks here whether it still has the lease (#906). Null asks nothing.
    /// </summary>
    public Func<CancellationToken, Task>? BeforeStep { get; init; }

    /// <summary>The id of the <see cref="RecordEmailSent"/> for a triggering event.</summary>
    /// <param name="trigger">The <c>email.requested</c> event.</param>
    public static Guid SentCommandId(RecordedEvent trigger) => Derive(trigger, "sent");

    /// <summary>The id of the <see cref="RecordEmailDeliveryStatus"/> of a refusal at sending; differs from the others.</summary>
    /// <param name="trigger">The <c>email.requested</c> event.</param>
    public static Guid BounceCommandId(RecordedEvent trigger) => Derive(trigger, "bounce");

    /// <summary>The id of the <see cref="RecordEmailFailure"/> for a triggering event; differs from the others.</summary>
    /// <param name="trigger">The <c>email.requested</c> event.</param>
    public static Guid FailureCommandId(RecordedEvent trigger) => Derive(trigger, "failure");

    /// <summary>The <c>Message-ID</c> of a message: <c>{message id "D"}@{domain of the sender address}</c>.</summary>
    /// <param name="messageId">The message id.</param>
    /// <param name="sender">The host's sender.</param>
    public static string MessageIdHeader(Guid messageId, EmailSender sender)
    {
        ArgumentNullException.ThrowIfNull(sender);
        var address = EmailAddresses.Normalize(sender.Address);
        var at = address.LastIndexOf('@');
        var domain = at >= 0 && at < address.Length - 1 ? address[(at + 1)..] : "localhost";
        return messageId.ToString("D") + "@" + domain;
    }

    /// <summary>Handles one committed event.</summary>
    /// <param name="recorded">The event.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="EmailTransportException">The transport could not be used, or deferred the message; nothing was recorded.</exception>
    public async Task<EmailOutcome> HandleAsync(RecordedEvent recorded, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        if (Trigger(recorded) is not var (company, request))
        {
            return new EmailOutcome(EmailOutcomeKind.Ignored);
        }

        var id = request.MessageId;
        var state = (await _state.GetStateAsync(_tenant, recorded.Stream, cancellationToken).ConfigureAwait(false))?.State as EmailMessageState;
        if (state is null)
        {
            return new EmailOutcome(EmailOutcomeKind.Ignored, id);
        }

        if (state.Status != EmailStatus.Requested)
        {
            _unrecorded.TryRemove(id, out _);
            return new EmailOutcome(EmailOutcomeKind.AlreadyHandled, id);
        }

        // The transport answered before and only the recording failed: record that answer, never send again (E52).
        if (_unrecorded.TryGetValue(id, out var earlier))
        {
            return await RecordAsync(company, recorded, earlier.Result, earlier.Day, cancellationToken).ConfigureAwait(false);
        }

        // At most EmailLimits.SendsPerCompanyPerDay per company per UTC day of the worker's clock (E47): the rest stay
        // requested and are sent from the next day on.
        var today = DateOnly.FromDateTime(Clock.GetUtcNow().UtcDateTime);
        if ((await _state.GetStateAsync(_tenant, EmailStreams.Daily(company, today), cancellationToken).ConfigureAwait(false))?.State
            is EmailDailyCount { Sent: >= EmailLimits.SendsPerCompanyPerDay })
        {
            return new EmailOutcome(EmailOutcomeKind.Held, id);
        }

        // The request names its PDF: a version rendered later does not change what is sent.
        byte[]? pdf = null;
        var missing = $"The PDF {request.Attachment.FileName} ({request.Attachment.Sha256}) is not in the content store.";
        try
        {
            pdf = await _content.ReadAsync(_tenant, company, request.Attachment.Sha256, cancellationToken).ConfigureAwait(false);
        }
        catch (ContentIntegrityException e)
        {
            missing = "The stored PDF is damaged: " + e.Message;
        }

        // Everything is read. What follows is one message and the record of its answer, or one failure recorded without a message.
        await AskAsync(cancellationToken).ConfigureAwait(false);
        if (pdf is null)
        {
            return await RecordFailureAsync(company, recorded, EmailErrors.AttachmentMissing, missing, cancellationToken).ConfigureAwait(false);
        }

        var email = new OutgoingEmail(
            MessageIdHeader(id, _sender),
            new EmailAddress(_sender.Address, request.FromName),
            request.ReplyTo is null ? null : new EmailAddress(request.ReplyTo),
            [new EmailAddress(request.To)],
            request.Subject,
            request.Body,
            [new EmailAttachment(request.Attachment.FileName, request.Attachment.MediaType, pdf)]);
        var result = await _transport.SendAsync(email, cancellationToken).ConfigureAwait(false);
        if (result.Outcome == EmailSendOutcome.Accepted || result.Permanent)
        {
            _unrecorded[id] = (result, today);
        }

        return await RecordAsync(company, recorded, result, today, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Records the transport's answer; a deferral (4xx) records nothing and throws, so it is tried again later.</summary>
    private async Task<EmailOutcome> RecordAsync(CompanyId company, RecordedEvent recorded, EmailSendResult result, DateOnly day, CancellationToken cancellationToken)
    {
        // The answer is text from outside. A NUL in it would be refused by the database each time.
        var id = ((DocumentEmailRequested)recorded.Event).MessageId;
        var detail = ProvenanceText.WithoutNul(result.Detail) ?? (result.Code is { } code ? code.ToString(CultureInfo.InvariantCulture) : "no answer text");
        EmailOutcome outcome;
        switch (result.Outcome)
        {
            case EmailSendOutcome.Accepted:
                var sent = await ExecuteAsync(
                    company, recorded, new RecordEmailSent(SentCommandId(recorded), id, _transport.Name, ProvenanceText.WithoutNul(result.ProviderMessageId), day), cancellationToken).ConfigureAwait(false);
                outcome = new EmailOutcome(sent ? EmailOutcomeKind.Sent : EmailOutcomeKind.AlreadyHandled, id);
                break;
            case EmailSendOutcome.RecipientRejected when result.Permanent:
                var bounced = await ExecuteAsync(
                    company, recorded, new RecordEmailDeliveryStatus(BounceCommandId(recorded), id, EmailDeliveryStatus.HardBounce, detail), cancellationToken).ConfigureAwait(false);
                outcome = new EmailOutcome(bounced ? EmailOutcomeKind.Bounced : EmailOutcomeKind.AlreadyHandled, id);
                break;
            case EmailSendOutcome.MessageRejected when result.Permanent:
                outcome = await RecordFailureAsync(company, recorded, EmailErrors.RejectedByServer, "The mail server refused the email: " + detail, cancellationToken).ConfigureAwait(false);
                break;
            default:
                // A 4xx: the server wants it again later. EmailRetries tries again until a day after the request.
                throw new EmailTransportException("The mail server deferred the email: " + detail) { IsConnectionFailure = false, Code = result.Code };
        }

        _unrecorded.TryRemove(id, out _);
        return outcome;
    }

    /// <summary>Records <c>email.send-failed</c> for a message after the retries ran out (<see cref="EmailRetries"/>).</summary>
    /// <param name="recorded">The <c>email.requested</c> event.</param>
    /// <param name="error">The last failure.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="InvalidOperationException">
    /// The transport answered the message already and only recording that answer failed: such a message is never
    /// recorded as failed; the recording is retried instead (spec E58).
    /// </exception>
    public async Task<EmailOutcome> GiveUpAsync(RecordedEvent recorded, Exception error, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        ArgumentNullException.ThrowIfNull(error);
        if (Trigger(recorded) is not var (company, request))
        {
            return new EmailOutcome(EmailOutcomeKind.Ignored);
        }

        if (_unrecorded.ContainsKey(request.MessageId))
        {
            throw new InvalidOperationException(
                $"Email {request.MessageId:D} was handed to the mail server already; only recording that is retried, it is never recorded as failed. Last error: {error.Message}",
                error);
        }

        if (error is not EmailTransportException)
        {
            await AskAsync(cancellationToken).ConfigureAwait(false);
        }

        return await RecordFailureAsync(company, recorded, EmailErrors.SendFailed, "The email could not be sent: " + error.Message, cancellationToken).ConfigureAwait(false);
    }

    private Task AskAsync(CancellationToken cancellationToken) => BeforeStep?.Invoke(cancellationToken) ?? Task.CompletedTask;

    private async Task<EmailOutcome> RecordFailureAsync(CompanyId company, RecordedEvent recorded, string code, string message, CancellationToken cancellationToken)
    {
        var id = ((DocumentEmailRequested)recorded.Event).MessageId;
        var failed = await ExecuteAsync(company, recorded, new RecordEmailFailure(FailureCommandId(recorded), id, code, ProvenanceText.WithoutNul(message)), cancellationToken).ConfigureAwait(false);
        return new EmailOutcome(failed ? EmailOutcomeKind.Failed : EmailOutcomeKind.AlreadyHandled, id);
    }

    /// <summary>Runs a record command; true when it committed now, false when the outcome was recorded already (by this or another worker).</summary>
    private async Task<bool> ExecuteAsync(CompanyId company, RecordedEvent recorded, Command command, CancellationToken cancellationToken)
    {
        var context = new CommandContext(
            _tenant,
            company,
            Actor,
            Provenance: new Provenance(
                $"Send the email after {recorded.ContractName}",
                [new SourceReference("event", string.Create(CultureInfo.InvariantCulture, $"{recorded.Stream}@{recorded.Version}"))]) { Vouched = true });
        var result = await _kernel.ExecuteAsync(context, command, cancellationToken).ConfigureAwait(false);
        TransientResultException.ThrowIfTransient(result);
        if (result.Duplicate || (!result.Succeeded && result.Errors.Any(e => e.Code is EmailErrors.AlreadyRecorded or KernelErrorCodes.CommandIdReused)))
        {
            return false;
        }

        if (!result.Committed || !result.Succeeded)
        {
            throw new InvalidOperationException(
                $"Recording the outcome of email {((DocumentEmailRequested)recorded.Event).MessageId:D} was refused: {string.Join("; ", result.Errors.Select(e => $"{e.Code} {e.Message}"))}");
        }

        return true;
    }

    /// <summary>The company and request of an <c>email.requested</c> event, or null for any other event.</summary>
    private static (CompanyId Company, DocumentEmailRequested Request)? Trigger(RecordedEvent recorded) =>
        recorded.Event is DocumentEmailRequested request
        && recorded.Stream.Category == EmailStreams.MessageCategory
        && DocumentStreams.CompanyOf(recorded.Stream.Key) is { } company
            ? (company, request)
            : null;

    /// <summary>
    /// A GUID (version 8, RFC 9562 variant) from the first 16 bytes of the SHA-256 of the trigger's stream, version and
    /// purpose: one id per request and purpose, unique across companies (the stream key starts with the company id).
    /// </summary>
    private static Guid Derive(RecordedEvent trigger, string purpose)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        var name = string.Create(CultureInfo.InvariantCulture, $"documents.email\n{trigger.Stream}\n{trigger.Version}\n{purpose}");
        Span<byte> bytes = stackalloc byte[16];
        SHA256.HashData(Encoding.UTF8.GetBytes(name)).AsSpan(0, 16).CopyTo(bytes);
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }
}

/// <summary>
/// How the email subscriber treats failures (spec E16, E17, E51), like <see cref="RenderRetries"/>: a transport that
/// cannot be used (<see cref="EmailTransportException.IsConnectionFailure"/>), an unreachable database or a commit
/// conflict is retried without giving up; a deferral (a 4xx) is retried until <see cref="GiveUpAfter"/> after the
/// request's commit time by <see cref="Clock"/>; an unexpected error, a database error that does not pass included
/// (<see cref="SubscriberFailures.Passes"/>, #964), is retried up to <see cref="MaxAttempts"/> times.
/// Giving up records the failure with <see cref="DocumentEmailWorker.GiveUpAsync"/>; when that fails too, each further try
/// is the last one again. Attempts are counted per event in memory: after a restart an event gets its attempts again.
/// </summary>
/// <param name="maxAttempts">Attempts per event before giving up; at least 1.</param>
/// <param name="isTransient">Recognises further transient failures; may be null.</param>
public sealed class EmailRetries(int maxAttempts = EmailRetries.DefaultMaxAttempts, Func<Exception, bool>? isTransient = null)
{
    /// <summary>The default number of attempts per event.</summary>
    public const int DefaultMaxAttempts = 5;

    /// <summary>A message the server keeps deferring (4xx) is given up this long after its request (spec E51).</summary>
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromHours(24);

    /// <summary>The longest wait between attempts (spec E51).</summary>
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(15);

    /// <summary>The worker's clock: deferrals are given up <see cref="GiveUpAfter"/> after the request's commit time.</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>The wait before the next attempt after <paramref name="failures"/> failures in a row: doubling from <paramref name="first"/>, at most <see cref="MaxBackoff"/>.</summary>
    /// <param name="first">The first wait.</param>
    /// <param name="failures">Failures in a row, from 1.</param>
    public static TimeSpan Backoff(TimeSpan first, int failures)
    {
        var factor = Math.Pow(2, Math.Clamp(failures - 1, 0, 30));
        return TimeSpan.FromTicks((long)Math.Min(first.Ticks * factor, MaxBackoff.Ticks));
    }

    private readonly ConcurrentDictionary<(StreamId Stream, long Version), int> _failures = new();

    /// <summary>Attempts per event before giving up.</summary>
    public int MaxAttempts { get; } = maxAttempts >= 1 ? maxAttempts : throw new ArgumentOutOfRangeException(nameof(maxAttempts));

    /// <summary>How many attempts at the event ended with an unexpected error so far; a deferral or a failure that passes is none.</summary>
    /// <param name="recorded">The event.</param>
    internal int FailuresOf(RecordedEvent recorded) => _failures.GetValueOrDefault((recorded.Stream, recorded.Version));

    /// <summary>True for a failure that passes by itself: retried without giving up.</summary>
    /// <param name="exception">The failure.</param>
    public bool IsTransient(Exception exception) => exception switch
    {
        null => false,
        EmailTransportException transport => transport.IsConnectionFailure,
        IOException or System.Net.Sockets.SocketException or HttpRequestException => true,
        _ when TransportFailureIn(exception) is { } inside => inside.IsConnectionFailure,
        _ when SubscriberFailures.Passes(exception) => true,
        _ when exception.InnerException is { } inner && !ReferenceEquals(inner, exception) && IsTransient(inner) => true,
        _ => isTransient?.Invoke(exception) ?? false,
    };

    /// <summary>The mail server's own failure inside another one: it knows better than its cause whether to wait.</summary>
    private static EmailTransportException? TransportFailureIn(Exception exception)
    {
        var inner = exception.InnerException;
        while (inner is not (null or EmailTransportException))
        {
            inner = inner.InnerException;
        }

        return (EmailTransportException?)inner;
    }

    /// <summary>Handles one event; rethrows a failure that is to be retried; after the last attempt gives up and returns the outcome.</summary>
    /// <param name="worker">The worker of the event's tenant.</param>
    /// <param name="recorded">The event.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<EmailOutcome> HandleAsync(DocumentEmailWorker worker, RecordedEvent recorded, CancellationToken cancellationToken = default)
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
            if (IsTransient(e))
            {
                throw;
            }

            // A deferral (4xx) is retried without an attempt limit until a day after the request (spec E51).
            var isOver = e is EmailTransportException
                ? Clock.GetUtcNow() - recorded.CommittedAt >= GiveUpAfter
                : _failures.AddOrUpdate(key, 1, (_, n) => n + 1) >= MaxAttempts;
            if (!isOver)
            {
                throw;
            }

            var outcome = await worker.GiveUpAsync(recorded, e, cancellationToken).ConfigureAwait(false);
            _failures.TryRemove(key, out _);
            return outcome.Kind == EmailOutcomeKind.Failed && e is not EmailTransportException ? outcome with { GivenUpAfter = e } : outcome;
        }
    }
}

/// <summary>
/// The home queue's email items (spec E32, E33): one per message that ended <see cref="EmailStatus.HardBounce"/>,
/// <see cref="EmailStatus.Complaint"/>, <see cref="EmailStatus.Suppressed"/> or <see cref="EmailStatus.Failed"/>, until
/// a later message of the same document is <see cref="EmailStatus.Sent"/> or <see cref="EmailStatus.Delivered"/>.
/// </summary>
public sealed class EmailQueueSource : IQueueSource
{
    /// <summary>A message still requested this long after its request is a queue item (spec E53).</summary>
    public static readonly TimeSpan StuckAfter = TimeSpan.FromMinutes(30);

    /// <summary>The clock that decides which requested messages are stuck.</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <inheritdoc />
    public Task<IReadOnlyList<QueueItemResponse>> ItemsAsync(ReadScope scope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return EmailOpenProblems.ItemsAsync(scope, Clock.GetUtcNow(), cancellationToken);
    }
}

/// <summary>Configuration keys of email (spec "How it fits together").</summary>
public static class EmailHosting
{
    /// <summary>The SMTP host; without it there is no transport and no email worker.</summary>
    public const string SmtpHostKey = "Email:Smtp:Host";

    /// <summary>The SMTP port (default 25).</summary>
    public const string SmtpPortKey = "Email:Smtp:Port";

    /// <summary><c>StartTls</c> (default), <c>Tls</c> or <c>None</c>.</summary>
    public const string SmtpSecurityKey = "Email:Smtp:Security";

    /// <summary>The SMTP login, or none.</summary>
    public const string SmtpUserNameKey = "Email:Smtp:UserName";

    /// <summary>The SMTP password.</summary>
    public const string SmtpPasswordKey = "Email:Smtp:Password";

    /// <summary>The sender address; required when a host is set.</summary>
    public const string FromKey = "Email:From";

    /// <summary>The worker's wait between empty polls (a <see cref="TimeSpan"/>; default 2 s).</summary>
    public const string PollIntervalKey = "Email:PollInterval";

    /// <summary>Attempts per message before <c>email.send-failed</c> (default 5).</summary>
    public const string MaxAttemptsKey = "Email:MaxAttempts";

    /// <summary>The email subscriber's name.</summary>
    public const string SubscriberName = "documents.email";
}
