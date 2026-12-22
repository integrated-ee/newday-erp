using System.Globalization;
using System.Text.RegularExpressions;
using NewDay.Kernel;

namespace NewDay.Modules.Documents.Inbox;

/// <summary>
/// The handlers and the fold of inbox items (spec IN1-IN13). Pure: the command and the item's state in, events or typed
/// errors out. They see the file's hash, length, detected type, cleaned name, classification and provenance, never its
/// bytes or any text of it (design rule 7); provenance is recorded, never decided on.
/// </summary>
internal static class InboxHandlers
{
    private static readonly string ReopenCommand = ContractNameAttribute.Of(typeof(ReopenInboxItem))!;

    public static Decision Receive(ReceiveInboundFile command, IReadContext reads)
    {
        var errors = InboxRules.ReceiveErrors(command);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var context = reads.Context;
        var itemId = InboxIds.Item(context.Tenant, context.Company, command.ContentSha256);
        var stream = InboxStreams.Item(context.Company, itemId);
        if (reads.Get<InboxItemState>(stream) is not null)
        {
            // Evidence is kept once per company, whatever became of the first item (spec IN4, IN5).
            return Decision.Refuse(new TypedError(
                InboxErrors.Duplicate,
                $"This company already has this file as inbox item {itemId:D}.",
                "contentSha256",
                "content-once-per-company",
                args: new Dictionary<string, string>(StringComparer.Ordinal) { ["itemId"] = itemId.ToString("D") }));
        }

        var provenance = new InboundProvenance(
            command.Channel,
            command.ReceivedAt,
            context.Actor.Id,
            command.Sender,
            command.Recipient,
            command.MessageId,
            command.MessageSha256,
            command.Authentication,
            command.Unparseable is { Count: > 0 } unparseable ? [.. unparseable] : null,

            // Who recorded an upload or a file drop decides whether its sender counts as authenticated (spec
            // inbox-hand-on IN107); a mail's DMARC result decides for mail.
            command.Channel == InboundChannel.Mailbox ? null : context.Actor.Kind);
        return Decision.Emit(stream, new InboxItemReceived(
            itemId, command.ContentSha256, command.Length, command.FileName, command.MediaType, command.Kind, command.Format, provenance));
    }

    /// <summary>Stores the company's inbox address at its first assignment; it never changes afterwards (spec IN52).</summary>
    public static Decision AssignAddress(AssignInboxAddress command, IReadContext reads)
    {
        var context = reads.Context;
        if (!InboxRules.IsAddressOf(command.Address, context.Tenant, context.Company))
        {
            return Decision.Refuse(new TypedError(
                InboxErrors.AddressInvalid,
                $"The address must be one address local@domain whose local part (at most {InboxAddresses.MaxLocalPart} characters) ends with -{InboxAddresses.Suffix(context.Tenant, context.Company)}.",
                "address",
                "address-of-company"));
        }

        var stream = InboxStreams.Mailbox(context.Company);
        return reads.Get<InboxMailboxState>(stream) is { } assigned
            ? Decision.Refuse(new TypedError(InboxErrors.AddressAssigned, $"The company's inbox address is {assigned.Address}; it never changes.", null, "address-once"))
            : Decision.Emit(stream, new InboxAddressAssigned(context.Company.Value, command.Address));
    }

    /// <summary>The fold of a company's mailbox stream.</summary>
    public static InboxMailboxState? FoldMailbox(InboxMailboxState? state, Event @event) =>
        @event is InboxAddressAssigned assigned ? new InboxMailboxState(assigned.Company, assigned.Address) : state;

    public static Decision Complete(CompleteInboxItem command, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (command.Record is { } record && !InboxRules.IsRecordOf(record, company))
        {
            // The text names no category (#407): its earlier example was a category no module has, and agents copied it
            // into attachment.add. The record's name is the stream its record read returns.
            return Decision.Refuse(new TypedError(
                InboxErrors.RecordInvalid,
                "The record must be a stream of this company in category/key form: the stream its record read returns (GET /records/{entity}/{id}, or get_record).",
                "record",
                "record-of-company"));
        }

        var stream = InboxStreams.Item(company, command.ItemId);
        if (Find(reads, stream, command.ItemId) is { } missing)
        {
            return missing;
        }

        return reads.Get<InboxItemState>(stream)!.Status != InboxItemStatus.New
            ? Decision.Refuse(NotNew(command.ItemId))
            : Decision.Emit(stream, new InboxItemCompleted(command.ItemId, command.Record));
    }

    public static Decision Dismiss(DismissInboxItem command, IReadContext reads)
    {
        var stream = InboxStreams.Item(reads.Context.Company, command.ItemId);
        if (Find(reads, stream, command.ItemId) is { } missing)
        {
            return missing;
        }

        if (string.IsNullOrWhiteSpace(command.Reason))
        {
            return Decision.Refuse(ReasonRequired());
        }

        return reads.Get<InboxItemState>(stream)!.Status != InboxItemStatus.New
            ? Decision.Refuse(NotNew(command.ItemId))
            : Decision.Emit(stream, new InboxItemDismissed(command.ItemId, command.Reason.Trim()));
    }

    public static Decision Reopen(ReopenInboxItem command, IReadContext reads)
    {
        var stream = InboxStreams.Item(reads.Context.Company, command.ItemId);
        if (Find(reads, stream, command.ItemId) is { } missing)
        {
            return missing;
        }

        if (string.IsNullOrWhiteSpace(command.Reason))
        {
            return Decision.Refuse(ReasonRequired());
        }

        return reads.Get<InboxItemState>(stream)!.Status == InboxItemStatus.New
            ? Decision.Refuse(new TypedError(InboxErrors.ItemAlreadyNew, $"Inbox item {command.ItemId:D} is open already.", "itemId", "item-handled"))
            : Decision.Emit(stream, new InboxItemReopened(command.ItemId, command.Reason.Trim()));
    }

    /// <summary>The fold of an item's stream.</summary>
    public static InboxItemState? Fold(InboxItemState? state, Event @event) => @event switch
    {
        InboxItemReceived r => new InboxItemState(r.ItemId, r.ContentSha256, r.Length, r.FileName, r.MediaType, r.Kind, r.Format, r.Provenance, InboxItemStatus.New, null, null),
        InboxItemCompleted c when state is not null => state with
        {
            Status = InboxItemStatus.Done,
            Record = c.Record,
            Reason = null,
            CompletedBefore = state.CompletedBefore || InboxHandOn.HandedOnKinds.Contains(state.Kind),
        },
        InboxItemDismissed d when state is not null => state with { Status = InboxItemStatus.Dismissed, Record = null, Reason = d.Reason },
        InboxItemReopened when state is not null => state with { Status = InboxItemStatus.New, Record = null, Reason = null },
        InboxHandOnRefused refused when state is not null => state with { HandOnRefusal = new InboxHandOnRefusal(refused.Target, refused.Errors, refused.ErrorCount) },
        _ => state,
    };

    /// <summary>The refusal when the company has no item <paramref name="itemId"/> (another company's id reads as none), or null.</summary>
    private static Decision? Find(IReadContext reads, StreamId stream, Guid itemId) =>
        reads.Get<InboxItemState>(stream) is null
            ? Decision.Refuse(new TypedError(InboxErrors.ItemNotFound, $"This company has no inbox item {itemId:D}.", "itemId", "item-exists"))
            : null;

    private static TypedError NotNew(Guid itemId) => new(
        InboxErrors.ItemNotNew,
        $"Inbox item {itemId:D} has been handled already.",
        "itemId",
        "item-new",
        new SuggestedCommand(ReopenCommand, "Reopen the item first, then handle it again."));

    private static TypedError ReasonRequired() => new(InboxErrors.ReasonRequired, "Give a reason.", "reason", "reason-required");
}

/// <summary>The rules of a receive (spec IN7-IN9, IN47-IN50), shared by the handler, the classifiers and the mailbox worker.</summary>
internal static partial class InboxRules
{
    /// <summary>The longest kind or format code.</summary>
    private const int MaxCode = 64;

    /// <summary>The longest address (RFC 5321 path limit).</summary>
    private const int MaxAddress = 254;

    private static readonly string[] ProvenanceFields = [InboxProvenanceFields.Sender, InboxProvenanceFields.MessageId];

    public static IReadOnlyList<TypedError> ReceiveErrors(ReceiveInboundFile command)
    {
        var errors = new List<TypedError>();
        if (!ContentStore.IsSha256(command.ContentSha256))
        {
            errors.Add(new TypedError(InboxErrors.Sha256Invalid, "The hash must be the file's SHA-256 in 64 lowercase hex characters.", "contentSha256", "sha256-hex"));
        }

        // A too-large raw message is recorded, never stored: its length may pass the file limit (spec IN50).
        // A too-large part or raw message from the mailbox is recorded, never stored: its length is above the file limit,
        // every other file's within it (spec IN50, IN55).
        var tooLarge = command.Kind == InboundKinds.TooLarge && command.Channel == InboundChannel.Mailbox;
        if (tooLarge ? command.Length <= InboxLimits.MaxBytes : command.Length is < 1 or > InboxLimits.MaxBytes)
        {
            errors.Add(new TypedError(
                InboxErrors.LengthInvalid,
                tooLarge
                    ? string.Create(CultureInfo.InvariantCulture, $"A too-large item is above {InboxLimits.MaxBytes} bytes.")
                    : string.Create(CultureInfo.InvariantCulture, $"An inbound file is 1 to {InboxLimits.MaxBytes} bytes."),
                "length",
                "inbound-length"));
        }

        if (!IsFileName(command.FileName))
        {
            errors.Add(new TypedError(
                InboxErrors.FileNameInvalid,
                "A file name is 1 to 255 characters with no path ('/', '\\' or '..') and no control characters.",
                "fileName",
                "file-name"));
        }

        if (!IsAllowedMediaType(command.MediaType, command.Channel))
        {
            errors.Add(new TypedError(
                InboxErrors.MediaTypeNotAllowed,
                command.MediaType == InboundMediaTypes.Message
                    ? "A raw message is received only from the mailbox."
                    : "The media type must be one the inbox accepts: " + string.Join(", ", InboundMediaTypes.Allowed) + ".",
                "mediaType",
                "inbound-media-type"));
        }

        if (command.ReceivedAt.Offset != TimeSpan.Zero)
        {
            errors.Add(new TypedError(InboxErrors.ReceivedAtInvalid, "The received time must be given in UTC (offset +00:00).", "receivedAt", "utc"));
        }

        if (command.Kind == InboundKinds.Unreadable ? !IsRawMessage(command) : command.Kind == InboundKinds.TooLarge && command.Channel != InboundChannel.Mailbox)
        {
            errors.Add(new TypedError(
                InboxErrors.ClassificationInvalid,
                command.Kind == InboundKinds.Unreadable
                    ? "Only a raw message from the mailbox (message/rfc822) is unreadable."
                    : "Only a part or a raw message from the mailbox is too large; an upload over the limit is refused.",
                "kind",
                "kind-of-mailbox"));
        }
        else if (ClassificationError(command.Kind, command.Format) is { } classification)
        {
            errors.Add(classification);
        }

        errors.AddRange(ProvenanceErrors(command));
        return errors;
    }

    /// <summary>True for the kinds the mailbox gives raw messages it could not read or store (spec IN49, IN50); no classifier gives them.</summary>
    public static bool IsReservedKind(string? kind) => kind is InboundKinds.Unreadable or InboundKinds.TooLarge;

    /// <summary>Null when the kind is well formed and the format fits it; otherwise the error.</summary>
    public static TypedError? ClassificationError(string? kind, string? format)
    {
        if (kind is null || kind.Length > MaxCode || !KindPattern().IsMatch(kind))
        {
            return new TypedError(InboxErrors.ClassificationInvalid, "The kind is lowercase letters, digits and '-', e.g. e-invoice.", "kind", "kind-code");
        }

        if (kind == InboundKinds.Other || IsReservedKind(kind))
        {
            return format is null
                ? null
                : new TypedError(InboxErrors.ClassificationInvalid, $"A file of kind '{kind}' has no format.", "format", "format-fits-kind");
        }

        return format is not null && format.Length <= MaxCode && FormatPattern().IsMatch(format)
            ? null
            : new TypedError(InboxErrors.ClassificationInvalid, $"A file of kind '{kind}' names the format that recognized it.", "format", "format-fits-kind");
    }

    /// <summary>True when <paramref name="record"/> is a <c>category/key</c> stream of the company.</summary>
    public static bool IsRecordOf(string record, CompanyId company)
    {
        StreamId stream;
        try
        {
            stream = StreamId.Parse(record);
        }
        catch (Exception e) when (e is FormatException or ArgumentException)
        {
            return false;
        }

        return DocumentStreams.CompanyOf(stream.Key) == company && stream.ToString() == record;
    }

    /// <summary>A Message-ID kept as provenance: 1 to 255 printable ASCII characters, <c>!</c> to <c>~</c> (spec IN47).</summary>
    public static bool IsMessageId(string? messageId) =>
        messageId is { Length: > 0 and <= InboxLimits.MaxMessageIdLength } && messageId.All(c => c is >= '!' and <= '~');

    /// <summary>One plain address: a dot-atom local part, <c>@</c>, a dot-atom domain (spec IN47); no quotes, no display name.</summary>
    public static bool IsAddress(string? address) =>
        address is { Length: > 0 and <= MaxAddress } && AddressPattern().IsMatch(address);

    /// <summary>True when <paramref name="address"/> is a plain address whose local part (at most 64 characters) ends with the company's suffix (spec IN52).</summary>
    public static bool IsAddressOf(string? address, TenantId tenant, CompanyId company)
    {
        if (!IsAddress(address))
        {
            return false;
        }

        var local = address![..address!.IndexOf('@', StringComparison.Ordinal)];
        return local.Length <= InboxAddresses.MaxLocalPart && local.EndsWith("-" + InboxAddresses.Suffix(tenant, company), StringComparison.Ordinal);
    }

    private static bool IsRawMessage(ReceiveInboundFile command) =>
        command.Channel == InboundChannel.Mailbox && command.MediaType == InboundMediaTypes.Message;

    private static IEnumerable<TypedError> ProvenanceErrors(ReceiveInboundFile command)
    {
        if (!Enum.IsDefined(command.Channel))
        {
            yield return Provenance("channel", "The channel is mailbox, file-drop or upload.");
            yield break;
        }

        var unparseable = command.Unparseable ?? [];
        if (command.Channel != InboundChannel.Mailbox && unparseable.Count > 0)
        {
            yield return Provenance("unparseable", "Only a mail marks provenance fields it could not parse.");
        }
        else if (unparseable.Any(f => !ProvenanceFields.Contains(f, StringComparer.Ordinal)) || unparseable.Distinct(StringComparer.Ordinal).Count() != unparseable.Count)
        {
            yield return Provenance("unparseable", "Unparseable names sender or messageId, each once.");
        }

        if (command.Channel == InboundChannel.Mailbox)
        {
            var senderUnparseable = unparseable.Contains(InboxProvenanceFields.Sender, StringComparer.Ordinal);
            var messageIdUnparseable = unparseable.Contains(InboxProvenanceFields.MessageId, StringComparer.Ordinal);
            if (senderUnparseable ? command.Sender is not null : !IsAddress(command.Sender))
            {
                yield return Provenance("sender", senderUnparseable
                    ? "A sender marked unparseable is not given."
                    : "A mail names its sender as one plain address local@domain (a dot-atom, no quotes or display name).");
            }

            if (!IsAddress(command.Recipient))
            {
                yield return Provenance("recipient", "A mail names the address it was sent to as local@domain.");
            }

            if (messageIdUnparseable ? command.MessageId is not null : !IsMessageId(command.MessageId))
            {
                yield return Provenance("messageId", messageIdUnparseable
                    ? "A message id marked unparseable is not given."
                    : "A mail names its message id: 1 to 255 printable ASCII characters, no spaces or control characters.");
            }

            if (!ContentStore.IsSha256(command.MessageSha256))
            {
                yield return Provenance("messageSha256", "A mail names the SHA-256 of its raw message in 64 lowercase hex characters.");
            }

            if (command.Authentication is not { } auth || !Enum.IsDefined(auth.Spf) || !Enum.IsDefined(auth.Dkim) || !Enum.IsDefined(auth.Dmarc))
            {
                yield return Provenance("authentication", "A mail carries the provider's SPF, DKIM and DMARC results.");
            }

            yield break;
        }

        // Uploads and file drops are not mail: they carry none of a mail's provenance (a file drop may name its drop id).
        if (command.Sender is not null)
        {
            yield return Provenance("sender", "Only a mail has a sender.");
        }

        if (command.Recipient is not null)
        {
            yield return Provenance("recipient", "Only a mail has a recipient.");
        }

        if (command.MessageId is not null && (command.Channel == InboundChannel.Upload || !IsMessageId(command.MessageId)))
        {
            yield return Provenance("messageId", "Only a mail has a message id; a file drop may name its drop id (printable ASCII).");
        }

        if (command.MessageSha256 is not null)
        {
            yield return Provenance("messageSha256", "Only a mail has a raw message.");
        }

        if (command.Authentication is not null)
        {
            yield return Provenance("authentication", "Only a mail has SPF, DKIM and DMARC results.");
        }
    }

    private static TypedError Provenance(string field, string message) => new(InboxErrors.ProvenanceInvalid, message, field, "provenance-fits-channel");

    private static bool IsAllowedMediaType(string? mediaType, InboundChannel channel) =>
        mediaType is not null
        && (InboundMediaTypes.Allowed.Contains(mediaType, StringComparer.Ordinal) || (mediaType == InboundMediaTypes.Message && channel == InboundChannel.Mailbox));

    private static bool IsFileName(string? fileName) =>
        !string.IsNullOrWhiteSpace(fileName)
        && fileName.Length <= InboxFileNames.MaxLength
        && !fileName.Contains('/', StringComparison.Ordinal)
        && !fileName.Contains('\\', StringComparison.Ordinal)
        && !fileName.Contains("..", StringComparison.Ordinal)
        && !fileName.Any(c => char.IsControl(c) || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format);

    [GeneratedRegex("^[a-z][a-z0-9-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex KindPattern();

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex FormatPattern();

    /// <summary>A dot-atom local part (RFC 5322 atext), <c>@</c>, and a domain of dot-separated labels.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9!#$%&'*+/=?^_`{|}~-]+(\.[A-Za-z0-9!#$%&'*+/=?^_`{|}~-]+)*@[A-Za-z0-9]([A-Za-z0-9-]*[A-Za-z0-9])?(\.[A-Za-z0-9]([A-Za-z0-9-]*[A-Za-z0-9])?)*$", RegexOptions.CultureInvariant)]
    private static partial Regex AddressPattern();
}
