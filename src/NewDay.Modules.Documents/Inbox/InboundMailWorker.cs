using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NewDay.Contracts;
using NewDay.Kernel;

namespace NewDay.Modules.Documents.Inbox;

/// <summary>
/// Reads a company's mailbox (spec sections 4 and 7): stores each raw message and attachment in the content store,
/// classifies by structure and records <c>inbox.receive</c> as <see cref="Actor"/>; acknowledges a message (by the
/// provider's id) once every part of it was received, a duplicate or skipped. Nothing a provider hands over is dropped
/// silently: a sender or Message-ID that does not parse is recorded as unparseable (IN48), a message that keeps failing
/// becomes an <see cref="InboundKinds.Unreadable"/> item after <see cref="MaxAttempts"/> attempts (IN49), and one over
/// <see cref="InboxLimits.MaxMessageBytes"/> a <see cref="InboundKinds.TooLarge"/> item (IN50). The mail's subject and
/// body are never read: they stay inside the stored raw message (design rule 7).
/// </summary>
public sealed partial class InboundMailWorker
{
    /// <summary>The file name of an item made of a raw message (a mail without an allowed attachment).</summary>
    public const string MessageFileName = "message.eml";

    /// <summary>How many failed attempts a message gets before it is recorded as <see cref="InboundKinds.Unreadable"/> (spec IN49).</summary>
    public const int MaxAttempts = 5;

    /// <summary>The name of an attachment whose own name leaves nothing usable.</summary>
    private const string AttachmentFallback = "attachment";

    private readonly IKernel _kernel;
    private readonly ContentStore _content;
    private readonly IInboundMailProvider _provider;
    private readonly InboxClassifiers _classifiers;
    private readonly TenantId _tenant;
    private readonly ILogger _logger;

    /// <summary>Failed attempts per address and message, until the message is acknowledged.</summary>
    private readonly ConcurrentDictionary<string, int> _attempts = new(StringComparer.Ordinal);

    /// <summary>Creates the worker.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <param name="content">The content store.</param>
    /// <param name="provider">The mail provider.</param>
    /// <param name="classifiers">The installed classifiers.</param>
    /// <param name="tenant">The tenant.</param>
    public InboundMailWorker(IKernel kernel, ContentStore content, IInboundMailProvider provider, InboxClassifiers classifiers, TenantId tenant)
        : this(kernel, content, provider, classifiers, tenant, NullLogger.Instance)
    {
    }

    /// <summary>Creates the worker with a logger for failures (message ids escaped, spec IN49).</summary>
    /// <param name="kernel">The kernel.</param>
    /// <param name="content">The content store.</param>
    /// <param name="provider">The mail provider.</param>
    /// <param name="classifiers">The installed classifiers.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="logger">Where failures are logged.</param>
    public InboundMailWorker(IKernel kernel, ContentStore content, IInboundMailProvider provider, InboxClassifiers classifiers, TenantId tenant, ILogger logger)
    {
        _kernel = kernel ?? throw new ArgumentNullException(nameof(kernel));
        _content = content ?? throw new ArgumentNullException(nameof(content));
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _classifiers = classifiers ?? throw new ArgumentNullException(nameof(classifiers));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _tenant = tenant;
    }

    /// <summary>The system actor the worker records as.</summary>
    public static Actor Actor { get; } = new("inbox.mailbox", ActorKind.System);

    /// <summary>Fetches and records the messages waiting for the company's address; one outcome per part.</summary>
    /// <param name="company">The company.</param>
    /// <param name="address">The company's inbox address.</param>
    /// <param name="cancellationToken">Cancels the poll.</param>
    public async Task<IReadOnlyList<InboxOutcome>> PollAsync(CompanyId company, string address, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(address);
        var outcomes = new List<InboxOutcome>();
        foreach (var mail in await _provider.FetchAsync(address, cancellationToken).ConfigureAwait(false))
        {
            var key = MessageKey(mail);
            var attempts = address.ToLowerInvariant() + "\n" + key;
            var parts = await ReceiveMessageAsync(company, mail, key, attempts, cancellationToken).ConfigureAwait(false);
            outcomes.AddRange(parts);

            // A message stays listed until every part of it is recorded, a duplicate or skipped: a retry reads it again.
            if (parts.All(p => p.Kind != InboxOutcomeKind.Retry))
            {
                _attempts.TryRemove(attempts, out _);
                await _provider.AcknowledgeAsync(address, string.IsNullOrEmpty(mail.ProviderId) ? mail.MessageId : mail.ProviderId, cancellationToken).ConfigureAwait(false);
            }
        }

        return outcomes;
    }

    /// <summary>What identifies a message for its command ids and attempts: the provider's id (IN51), else its Message-ID.</summary>
    private static string MessageKey(InboundMail mail) =>
        string.IsNullOrEmpty(mail.ProviderId) ? mail.MessageId : mail.ProviderId;

    private async Task<IReadOnlyList<InboxOutcome>> ReceiveMessageAsync(CompanyId company, InboundMail mail, string key, string attemptsKey, CancellationToken cancellationToken)
    {
        var origin = Origin.Of(mail);
        if (mail.Raw.Length > InboxLimits.MaxMessageBytes)
        {
            // Over 30 MiB the whole message is one too-large item: its parts are not read and nothing is stored (IN50).
            return [await TooLargeAsync(company, mail, key, origin, Sha256Of(mail.Raw.Span), mail.Raw, MessageFileName, InboundMediaTypes.Message, cancellationToken).ConfigureAwait(false)];
        }

        var raw = new ContentRef(Sha256Of(mail.Raw.Span), mail.Raw.Length);
        var parts = mail.Attachments
            .Select(a => (Attachment: a, Name: InboxFileNames.Clean(a.FileName, AttachmentFallback), MediaType: a.Content.IsEmpty ? null : InboundMediaTypes.Detect(a.Content.Span)))
            .ToArray();
        var allowed = parts.Any(p => p.MediaType is not null);

        // The raw message is evidence, stored first, when a part of it is recorded or it is itself an item of at most
        // 25 MiB (open question 18); never read into a decision.
        var keepRaw = allowed || mail.Raw.Length is > 0 and <= (int)InboxLimits.MaxBytes;
        List<InboxOutcome> outcomes;
        try
        {
            if (keepRaw)
            {
                await _content.PutAsync(_tenant, company, mail.Raw, cancellationToken).ConfigureAwait(false);
            }

            outcomes = [.. await PartsAsync(company, mail, key, origin, raw, parts, allowed, cancellationToken).ConfigureAwait(false)];
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return [Retry(mail, MessageFileName, e)];
        }

        if (outcomes.All(o => o.Kind != InboxOutcomeKind.Retry))
        {
            return outcomes;
        }

        // A message that keeps failing is kept as an unreadable item of its raw message, so it never blocks the mailbox (IN49).
        if (_attempts.AddOrUpdate(attemptsKey, 1, (_, n) => n + 1) < MaxAttempts)
        {
            return outcomes;
        }

        var unreadable = mail.Raw.Length > InboxLimits.MaxBytes
            ? await TooLargeAsync(company, mail, key + "\nunreadable", origin, raw.Sha256, mail.Raw, MessageFileName, InboundMediaTypes.Message, cancellationToken).ConfigureAwait(false)
            : await RecordAsync(
                company, mail, key + "\nunreadable", origin, raw.Sha256, raw.Sha256, raw.Length, MessageFileName, InboundMediaTypes.Message, InboundKinds.Unreadable, null, cancellationToken).ConfigureAwait(false);
        if (unreadable.Kind == InboxOutcomeKind.Retry)
        {
            return [.. outcomes, unreadable];
        }

        LogUnreadable(_logger, InboxLog.Escape(mail.MessageId), InboxLog.Escape(mail.ProviderId), MaxAttempts);
        return [.. outcomes.Where(o => o.Kind != InboxOutcomeKind.Retry), unreadable.Kind is InboxOutcomeKind.Received or InboxOutcomeKind.Duplicate ? unreadable with { Kind = InboxOutcomeKind.Unreadable } : unreadable];
    }

    private async Task<IReadOnlyList<InboxOutcome>> PartsAsync(
        CompanyId company,
        InboundMail mail,
        string key,
        Origin origin,
        ContentRef raw,
        IReadOnlyList<(InboundMailAttachment Attachment, string Name, string? MediaType)> parts,
        bool allowed,
        CancellationToken cancellationToken)
    {
        var outcomes = new List<InboxOutcome>();
        foreach (var (attachment, name, mediaType) in parts)
        {
            if (attachment.Content.IsEmpty)
            {
                outcomes.Add(new InboxOutcome(InboxOutcomeKind.Skipped, mail.MessageId, name, Errors: [LengthError()]));
            }
            else if (mediaType is null)
            {
                outcomes.Add(new InboxOutcome(InboxOutcomeKind.Skipped, mail.MessageId, name, Errors: [MediaTypeError()]));
            }
            else if (attachment.Content.Length > InboxLimits.MaxBytes)
            {
                // Above the file limit a part is recorded, never stored (IN55).
                outcomes.Add(await TooLargeAsync(company, mail, key, origin, raw.Sha256, attachment.Content, name, mediaType, cancellationToken).ConfigureAwait(false));
            }
            else
            {
                outcomes.Add(await ReceivePartAsync(company, mail, key, origin, raw, attachment.Content, name, mediaType, cancellationToken).ConfigureAwait(false));
            }
        }

        // Nothing arrives silently: a mail without an allowed attachment becomes an item of the raw message (open
        // question 10), a too-large one above 25 MiB (IN55).
        if (!allowed)
        {
            outcomes.Add(mail.Raw.Length switch
            {
                0 => new InboxOutcome(InboxOutcomeKind.Skipped, mail.MessageId, MessageFileName, Errors: [LengthError()]),
                > (int)InboxLimits.MaxBytes => await TooLargeAsync(company, mail, key, origin, raw.Sha256, mail.Raw, MessageFileName, InboundMediaTypes.Message, cancellationToken).ConfigureAwait(false),
                _ => await ReceivePartAsync(company, mail, key, origin, raw, mail.Raw, MessageFileName, InboundMediaTypes.Message, cancellationToken).ConfigureAwait(false),
            });
        }

        return outcomes;
    }

    private async Task<InboxOutcome> ReceivePartAsync(
        CompanyId company, InboundMail mail, string key, Origin origin, ContentRef raw, ReadOnlyMemory<byte> content, string name, string mediaType, CancellationToken cancellationToken)
    {
        ContentRef stored;
        InboundClassification classification;
        try
        {
            stored = await _content.PutAsync(_tenant, company, content, cancellationToken).ConfigureAwait(false);
            classification = mediaType == InboundMediaTypes.Message ? InboundClassification.Other : _classifiers.Classify(content.Span);
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return Retry(mail, name, e);
        }

        return await RecordAsync(
            company, mail, key, origin, raw.Sha256, stored.Sha256, stored.Length, name, mediaType, classification.Kind, classification.Format, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A part or raw message above the limits: one item of its hash and length, nothing stored (IN50, IN55).</summary>
    private async Task<InboxOutcome> TooLargeAsync(
        CompanyId company, InboundMail mail, string key, Origin origin, string rawSha256, ReadOnlyMemory<byte> content, string name, string mediaType, CancellationToken cancellationToken)
    {
        var outcome = await RecordAsync(
            company, mail, key, origin, rawSha256, Sha256Of(content.Span), content.Length, name, mediaType, InboundKinds.TooLarge, null, cancellationToken).ConfigureAwait(false);
        return outcome.Kind == InboxOutcomeKind.Received ? outcome with { Kind = InboxOutcomeKind.TooLarge } : outcome;
    }

    private static string Sha256Of(ReadOnlySpan<byte> content) => Convert.ToHexStringLower(SHA256.HashData(content));

    private async Task<InboxOutcome> RecordAsync(
        CompanyId company,
        InboundMail mail,
        string key,
        Origin origin,
        string rawSha256,
        string sha256,
        long length,
        string name,
        string mediaType,
        string kind,
        string? format,
        CancellationToken cancellationToken)
    {
        try
        {
            var command = new ReceiveInboundFile(
                InboxIds.ReceiveCommandId(_tenant, company, key, sha256),
                InboundChannel.Mailbox,
                sha256,
                length,
                name,
                mediaType,
                mail.ReceivedAt.ToUniversalTime(),
                kind,
                format,
                origin.Sender,
                mail.To,
                origin.MessageId,
                rawSha256,
                mail.Authentication,
                origin.Unparseable);
            var context = new CommandContext(
                _tenant,
                company,
                Actor,
                Provenance: new Provenance(
                    "Mail to the company inbox",
                    [
                        new SourceReference(SourceIds.Email, SourceIds.OfEmail(origin.MessageId, rawSha256), "sha256:" + rawSha256),
                        new SourceReference("file", sha256, "sha256:" + sha256, name),
                    ]) { Vouched = true });
            var itemId = InboxIds.Item(_tenant, company, sha256);
            var result = await _kernel.ExecuteAsync(context, command, cancellationToken).ConfigureAwait(false);
            TransientResultException.ThrowIfTransient(result); // a retry, not a skipped part (period-close decision 18)
            if (result.Duplicate || (!result.Committed && result.Errors.Any(e => e.Code is InboxErrors.Duplicate or KernelErrorCodes.CommandIdReused)))
            {
                return new InboxOutcome(InboxOutcomeKind.Duplicate, mail.MessageId, name, itemId);
            }

            return result.Committed && result.Succeeded
                ? new InboxOutcome(InboxOutcomeKind.Received, mail.MessageId, name, itemId)
                : new InboxOutcome(InboxOutcomeKind.Skipped, mail.MessageId, name, Errors: result.Errors);
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Not recorded now (the database, a conflict): the message stays listed and is read again on the next poll.
            return Retry(mail, name, e);
        }
    }

    private static TypedError MediaTypeError() => new(
        InboxErrors.MediaTypeNotAllowed,
        "By its bytes the part is none of the types the inbox accepts: " + string.Join(", ", InboundMediaTypes.Allowed) + ".",
        "mediaType",
        "inbound-media-type");

    private static TypedError LengthError() => new(
        InboxErrors.LengthInvalid,
        string.Create(CultureInfo.InvariantCulture, $"An inbound file is 1 to {InboxLimits.MaxBytes} bytes."),
        "length",
        "inbound-length");

    private InboxOutcome Retry(InboundMail mail, string name, Exception e)
    {
        LogPartFailed(_logger, InboxLog.Escape(mail.MessageId), InboxLog.Escape(mail.ProviderId), InboxLog.Escape(name), e);
        return new InboxOutcome(
            InboxOutcomeKind.Retry,
            mail.MessageId,
            name,
            Errors:
            [
                new TypedError(
                    ContractErrorCodes.KernelUnavailable,
                    "The part could not be recorded now (" + e.GetType().Name + "); the message is read again on the next poll.",
                    null,
                    "receive-records"),
            ]);
    }

    [LoggerMessage(EventId = 5103, Level = LogLevel.Warning, Message = "Inbox: part {FileName} of message {MessageId} (provider id {ProviderId}) could not be recorded; it is read again on the next poll")]
    private static partial void LogPartFailed(ILogger logger, string messageId, string providerId, string fileName, Exception exception);

    [LoggerMessage(EventId = 5104, Level = LogLevel.Warning, Message = "Inbox: message {MessageId} (provider id {ProviderId}) failed {Attempts} times and was kept as an unreadable item")]
    private static partial void LogUnreadable(ILogger logger, string messageId, string providerId, int attempts);

    /// <summary>The provenance of a mail as the inbox keeps it: fields that do not parse are null and named (spec IN47, IN48).</summary>
    private sealed record Origin(string? Sender, string? MessageId, IReadOnlyList<string>? Unparseable)
    {
        public static Origin Of(InboundMail mail)
        {
            var sender = InboxRules.IsAddress(mail.From) ? mail.From : null;
            var messageId = InboxRules.IsMessageId(mail.MessageId) ? mail.MessageId : null;
            List<string> unparseable = [];
            if (sender is null)
            {
                unparseable.Add(InboxProvenanceFields.Sender);
            }

            if (messageId is null)
            {
                unparseable.Add(InboxProvenanceFields.MessageId);
            }

            return new Origin(sender, messageId, unparseable.Count == 0 ? null : unparseable);
        }
    }
}

/// <summary>Text from outside as it may be logged: control and line-separator characters escaped, cut short (spec IN49).</summary>
internal static class InboxLog
{
    /// <summary>The longest text logged.</summary>
    private const int MaxLength = 300;

    /// <summary>The text with every control, format or line-separator character written as <c>\uXXXX</c>.</summary>
    /// <param name="text">The text; null gives an empty text.</param>
    public static string Escape(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        var escaped = new StringBuilder(Math.Min(text.Length, MaxLength) + 8);
        foreach (var c in text)
        {
            if (escaped.Length >= MaxLength)
            {
                escaped.Append('…');
                break;
            }

            var category = CharUnicodeInfo.GetUnicodeCategory(c);
            if (char.IsControl(c) || category is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Surrogate)
            {
                escaped.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:x4}");
            }
            else
            {
                escaped.Append(c);
            }
        }

        return escaped.ToString();
    }
}
