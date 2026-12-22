using System.Text;
using System.Text.RegularExpressions;
using NewDay.Kernel;

namespace NewDay.Modules.Documents;

/// <summary>Handlers and folds of attachments (spec D28–D31, #407). Pure.</summary>
internal static partial class AttachmentHandlers
{
    /// <summary>
    /// The next step of <c>attachment.record-not-found</c> (#407): where the record's name comes from. No command resolves
    /// the refusal, so it is told, not suggested; it names no category, so nobody copies one.
    /// </summary>
    private const string TakeTheRecordsStream =
        "Read the record the file belongs to (GET /records/{entity}/{id}, or get_record) and give the stream it returns as the record.";

    public static Decision Add(AddAttachment command, IReadContext reads)
    {
        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        if (!ContentStore.IsSha256(command.Sha256))
        {
            errors.Add(new TypedError(DocumentErrors.AttachmentSha256Invalid, "The hash must be the content's SHA-256 in 64 lowercase hex characters.", "sha256", "sha256-hex"));
        }

        if (!IsFileName(command.FileName))
        {
            errors.Add(new TypedError(DocumentErrors.AttachmentFileNameInvalid, "A file name is 1 to 255 characters with no path ('/', '\\' or '..').", "fileName", "file-name"));
        }
        else if (command.Source == AttachmentSource.Upload && HasFormatCharacter(command.FileName))
        {
            // A bidirectional override or an invisible character can disguise an uploaded file's extension (spec file-upload FU14).
            errors.Add(new TypedError(DocumentErrors.AttachmentFileNameInvalid, "An uploaded file's name has no invisible formatting characters (Unicode category Cf).", "fileName", "file-name-format"));
        }

        if (command.MediaType is null || !MediaTypePattern().IsMatch(command.MediaType))
        {
            errors.Add(new TypedError(DocumentErrors.AttachmentMediaTypeInvalid, "The media type must be type/subtype, e.g. application/pdf.", "mediaType", "media-type"));
        }
        else if (command.Source == AttachmentSource.Upload && !AttachmentUploads.IsAllowed(command.MediaType))
        {
            // An upload is linked only under a type the upload route can decide (spec file-upload FU11): never as HTML or SVG.
            errors.Add(new TypedError(
                DocumentErrors.AttachmentMediaTypeNotAllowed,
                "An uploaded file is attached as " + string.Join(", ", AttachmentUploads.AllowedMediaTypes) + ".",
                "mediaType",
                "upload-media-type"));
        }

        if (command.Length is < 1 or > DocumentHandlers.MaxAttachmentLength)
        {
            errors.Add(new TypedError(DocumentErrors.AttachmentLengthInvalid, "An attachment is 1 byte to 50 MiB.", "length", "attachment-length"));
        }

        if (RecordError(command.Record, company) is { } recordError)
        {
            errors.Add(recordError);
        }

        if (command.Source == AttachmentSource.Rendered)
        {
            errors.Add(new TypedError(DocumentErrors.AttachmentSourceReserved, "Only the render worker adds rendered documents.", "source", "rendered-reserved"));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        // The record (#407): its category must take attachments, which the catalog says before anything is read, so a
        // stream of any other category (a number index, an attachment list, personal data) is never read and is refused
        // the same whether it exists or not. Then the record must exist as the plan sees it, read as a predicate.
        var record = StreamId.Parse(command.Record);
        if (!reads.TakesAttachments(record.Category))
        {
            return Decision.Refuse(new TypedError(
                DocumentErrors.AttachmentRecordNotFound,
                "Records of this category do not take attachments. " + TakeTheRecordsStream,
                "record",
                "attachable-record"));
        }

        if (!reads.Exists(record))
        {
            return Decision.Refuse(new TypedError(
                DocumentErrors.AttachmentRecordNotFound,
                "This company has no such record. " + TakeTheRecordsStream,
                "record",
                "record-exists"));
        }

        var stream = DocumentStreams.Attachments(company, command.Record);
        var state = reads.Get<RecordAttachmentsState>(stream);
        if (state is not null && state.Attachments.Any(a => a.Sha256 == command.Sha256))
        {
            return Decision.Refuse(new TypedError(DocumentErrors.AttachmentDuplicate, "The record already has this content attached.", "sha256", "attachment-unique-per-record"));
        }

        return Decision.Emit(stream, new AttachmentAdded(
            command.CommandId,
            command.Record,
            command.Sha256,
            command.Length,
            command.FileName,
            command.MediaType!.ToLowerInvariant(),
            command.Source,
            RetentionClasses.SourceDocument,
            reads.Context.Actor.Id));
    }

    public static Decision Remove(RemoveAttachment command, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (RecordError(command.Record, company) is { } recordError)
        {
            return Decision.Refuse(recordError);
        }

        var stream = DocumentStreams.Attachments(company, command.Record);
        var attachment = reads.Get<RecordAttachmentsState>(stream)?.Attachments.FirstOrDefault(a => a.AttachmentId == command.AttachmentId);
        if (attachment is null)
        {
            return Decision.Refuse(new TypedError(DocumentErrors.AttachmentNotFound, $"The record has no attachment {command.AttachmentId:D}.", "attachmentId", "attachment-exists"));
        }

        if (attachment.Source == AttachmentSource.Rendered)
        {
            return Decision.Refuse(new TypedError(
                DocumentErrors.AttachmentRenderedDocument,
                "A rendered document's PDF is the issued copy and cannot be removed; request a new version instead.",
                "attachmentId",
                "issued-pdf-immutable"));
        }

        return Decision.Emit(stream, new AttachmentRemoved(command.AttachmentId, command.Record, string.IsNullOrWhiteSpace(command.Reason) ? null : command.Reason));
    }

    /// <summary>The fold of a record's attachments stream.</summary>
    public static RecordAttachmentsState? Fold(RecordAttachmentsState? state, Event @event) => @event switch
    {
        AttachmentAdded added => new RecordAttachmentsState(
            added.Record,
            [.. state?.Attachments ?? [], new AttachmentInfo(added.AttachmentId, added.Sha256, added.Length, added.FileName, added.MediaType, added.Source, added.RetentionClass, added.AddedBy)]),
        AttachmentRemoved removed when state is not null => state with { Attachments = [.. state.Attachments.Where(a => a.AttachmentId != removed.AttachmentId)] },
        _ => state,
    };

    /// <summary>The read model of current attachments, keyed by id.</summary>
    public static void Apply(RecordedEvent recorded, IReadModelRows<AttachmentRow> rows)
    {
        switch (recorded.Event)
        {
            case AttachmentAdded added:
                rows.Put(added.AttachmentId.ToString("D"), new AttachmentRow(
                    added.AttachmentId.ToString("D"),
                    added.Record,
                    added.FileName,
                    added.MediaType,
                    added.Length,
                    added.Sha256,
                    added.Source.ToString().ToLowerInvariant(),
                    added.AddedBy,
                    recorded.CommittedAt));
                break;
            case AttachmentRemoved removed:
                rows.Delete(removed.AttachmentId.ToString("D"));
                break;
        }
    }

    /// <summary>
    /// The read model of current attachments keyed <c>{company}|{escaped record}|{added at, ticks}|{id}</c>
    /// (<see cref="DocumentReadNames.AttachmentsByRecordModel"/>): a record's rows are one prefix, in the order added.
    /// An index row <c>id|{id}</c> keeps each attachment's key, so removing finds it.
    /// </summary>
    public static void ApplyByRecord(RecordedEvent recorded, IReadModelRows<AttachmentRow> rows)
    {
        switch (recorded.Event)
        {
            case AttachmentAdded added when RecordPrefix(added.Record) is { } prefix:
                var row = new AttachmentRow(
                    added.AttachmentId.ToString("D"),
                    added.Record,
                    added.FileName,
                    added.MediaType,
                    added.Length,
                    added.Sha256,
                    added.Source.ToString().ToLowerInvariant(),
                    added.AddedBy,
                    recorded.CommittedAt);
                rows.Put(prefix + OrderKey(row), row);
                rows.Put(IndexKey(added.AttachmentId), row);
                break;
            case AttachmentRemoved removed when rows.Get(IndexKey(removed.AttachmentId)) is { } indexed && RecordPrefix(indexed.Record) is { } prefix:
                rows.Delete(prefix + OrderKey(indexed));
                rows.Delete(IndexKey(removed.AttachmentId));
                break;
        }
    }

    /// <summary>The key prefix of a company's rows in <see cref="DocumentReadNames.AttachmentsByRecordModel"/>.</summary>
    public static string CompanyPrefix(CompanyId company) => company.Value.ToString("N") + "|";

    /// <summary>The key prefix of one record's rows, or null when the record is not a stream of a company.</summary>
    public static string? RecordPrefix(string record)
    {
        var slash = record.IndexOf('/', StringComparison.Ordinal);
        return slash > 0 && DocumentStreams.CompanyOf(record[(slash + 1)..]) is { } company
            ? CompanyPrefix(company) + Uri.EscapeDataString(record) + "|"
            : null;
    }

    private static string OrderKey(AttachmentRow row) =>
        row.AddedAt.UtcTicks.ToString("D19", System.Globalization.CultureInfo.InvariantCulture) + "|" + row.Id;

    private static string IndexKey(Guid attachmentId) => "id|" + attachmentId.ToString("D");

    /// <summary>Null when <paramref name="record"/> is a <c>category/key</c> stream of the company; otherwise the error.</summary>
    private static TypedError? RecordError(string? record, CompanyId company)
    {
        StreamId? stream = null;
        try
        {
            stream = record is null ? null : StreamId.Parse(record);
        }
        catch (Exception e) when (e is FormatException or ArgumentException)
        {
            stream = null;
        }

        return stream is { } s && DocumentStreams.CompanyOf(s.Key) == company && s.ToString() == record
            ? null
            : new TypedError(DocumentErrors.AttachmentRecordInvalid, "The record must be a stream of this company in category/key form, e.g. sales.invoice/{company}:SI-1.", "record", "record-of-company");
    }

    private static bool IsFileName(string? fileName) =>
        !string.IsNullOrWhiteSpace(fileName)
        && fileName.Length <= 255
        && !fileName.Contains('/', StringComparison.Ordinal)
        && !fileName.Contains('\\', StringComparison.Ordinal)
        && !fileName.Contains("..", StringComparison.Ordinal)
        && !fileName.Any(char.IsControl);

    private static bool HasFormatCharacter(string fileName) =>
        fileName.EnumerateRunes().Any(r => Rune.GetUnicodeCategory(r) == System.Globalization.UnicodeCategory.Format);

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9!#$&^_.+-]*/[A-Za-z0-9][A-Za-z0-9!#$&^_.+-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex MediaTypePattern();
}
