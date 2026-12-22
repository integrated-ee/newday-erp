using NewDay.Kernel;

namespace NewDay.Modules.Documents;

/// <summary>Where an attachment came from.</summary>
public enum AttachmentSource
{
    /// <summary>A person or agent uploaded it.</summary>
    Upload,

    /// <summary>It arrived by e-mail.</summary>
    Email,

    /// <summary>It came with a data import or migration.</summary>
    Import,

    /// <summary>The render worker made it (a posted document's PDF); only <see cref="RecordDocumentRendering"/> adds these.</summary>
    Rendered,
}

/// <summary>Retention classes of attachments.</summary>
public static class RetentionClasses
{
    /// <summary>A source document of the books: kept for the statutory period from the end of the financial year.</summary>
    public const string SourceDocument = "source-document";
}

/// <summary>
/// Links content already in the tenant's content store to a record (stream
/// <see cref="DocumentStreams.Attachments"/>). The attachment id is the command id. Refused when the hash is not 64
/// lowercase hex (<c>attachment.sha256-invalid</c>), the file name is empty, longer than 255 characters or holds a
/// path separator or "..", or, for <see cref="AttachmentSource.Upload"/>, a Unicode format character such as U+202E
/// (<c>attachment.file-name-invalid</c>), the media type is not <c>type/subtype</c>
/// (<c>attachment.media-type-invalid</c>), the source is <see cref="AttachmentSource.Upload"/> and the media type is not
/// one of <see cref="AttachmentUploads.AllowedMediaTypes"/> (<c>attachment.media-type-not-allowed</c>), the length is not 1 to 52,428,800 bytes (<c>attachment.length-invalid</c>),
/// the record is not <c>category/key</c> with a key of the context's company (<c>attachment.record-invalid</c>), the
/// source is <see cref="AttachmentSource.Rendered"/> (<c>attachment.source-reserved</c>), or the same hash is already
/// attached to the record (<c>attachment.duplicate</c>). After those checks the record must take attachments (a record
/// read of its category says <see cref="RecordReadDefinition.Attachments"/>; rule <c>attachable-record</c>, decided
/// before anything is read) and exist, a record created by an earlier step of the plan included (rule
/// <c>record-exists</c>): otherwise <c>attachment.record-not-found</c> (#407).
/// <para>
/// Creating a record and attaching to it in one plan is safe only when the caller chooses the record's key: the id of
/// a customer, vendor, project entry or inbound e-invoice. Attach a document whose number its posting draws (an invoice,
/// a credit memo, a journal) after the posting has committed, by the committed number or the record read's
/// <c>stream</c>. In one plan the attach can only name the number the caller expects. If another posting takes that
/// number before the plan commits, the plan is decided again, its posting draws the next number, and the file lands on
/// the other posting's document, which exists, so the existence check cannot tell (file-upload decision 4).
/// </para>
/// </summary>
/// <param name="CommandId">The idempotency key; also the attachment id.</param>
/// <param name="Record">The record's stream as its record read returns it (<c>stream</c>), e.g. <c>sales.invoice/{company}:SI-1</c>.</param>
/// <param name="Sha256">Lowercase hex SHA-256 of the content (<see cref="ContentStore"/>).</param>
/// <param name="Length">The content's length in bytes.</param>
/// <param name="FileName">The file name shown and used on download.</param>
/// <param name="MediaType">The media type, e.g. <c>application/pdf</c>.</param>
/// <param name="Source">Where it came from; not <see cref="AttachmentSource.Rendered"/>.</param>
[ContractName("attachment.add")]
[Label("en", "Add attachment")]
[Label("et", "Lisa manus")]
public sealed record AddAttachment(
    Guid CommandId,
    [Label("en", "Record"), Label("et", "Kirje")]
    [Hint("en", "The record's stream, exactly as its record read returns it in the field stream (GET /records/{entity}/{id}, or get_record); never build it by hand. Only a record type whose entry in describe_read (kind record) or GET /contracts has attachments true.")]
    [Hint("et", "Kirje voog täpselt nii, nagu kirje lugemine selle väljal stream tagastab (GET /records/{entity}/{id} või get_record); ära koosta seda käsitsi. Ainult kirjetüüp, mille kirjel describe_read'is (kind record) või GET /contracts vastuses on attachments true.")]
    string Record,
    [Label("en", "SHA-256"), Label("et", "SHA-256")] string Sha256,
    [Label("en", "Size (bytes)"), Label("et", "Suurus (baiti)")] long Length,
    [UntrustedText("an uploaded, mailed or imported file: its name as the sender gave it")] [Label("en", "File name"), Label("et", "Faili nimi")] string FileName,
    [Label("en", "Media type"), Label("et", "Meediatüüp")] string MediaType,
    [Label("en", "Source"), Label("et", "Allikas")] AttachmentSource Source = AttachmentSource.Upload) : Command(CommandId);

/// <summary>Content was attached to a record (stream <see cref="DocumentStreams.Attachments"/>). When: the commit time.</summary>
/// <param name="AttachmentId">The attachment's id.</param>
/// <param name="Record">The record's stream.</param>
/// <param name="Sha256">The content's SHA-256.</param>
/// <param name="Length">The content's length.</param>
/// <param name="FileName">The file name.</param>
/// <param name="MediaType">The media type.</param>
/// <param name="Source">Where it came from.</param>
/// <param name="RetentionClass">The retention class (<see cref="RetentionClasses"/>).</param>
/// <param name="AddedBy">The id of the actor who added it.</param>
[ContractName("attachment.added")]
[Label("et", "Manus lisatud")]
public sealed record AttachmentAdded(
    Guid AttachmentId,
    string Record,
    string Sha256,
    long Length,
    [UntrustedText("an uploaded, mailed or imported file: its name as the sender gave it")] string FileName,
    string MediaType,
    AttachmentSource Source,
    string RetentionClass,
    string AddedBy) : Event;

/// <summary>
/// Unlinks an attachment from its record (the compensating command of <see cref="AddAttachment"/>). The content
/// stays in the store for its retention period. Refused <c>attachment.not-found</c> (field <c>attachmentId</c>) and,
/// for a rendered document's PDF, <c>attachment.rendered-document</c>.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Record">The record's stream.</param>
/// <param name="AttachmentId">The attachment.</param>
/// <param name="Reason">Why, in plain text; optional.</param>
[ContractName("attachment.remove")]
[Label("en", "Remove attachment")]
[Label("et", "Eemalda manus")]
public sealed record RemoveAttachment(
    Guid CommandId,
    [Label("en", "Record"), Label("et", "Kirje")] string Record,
    [Label("en", "Attachment"), Label("et", "Manus")] Guid AttachmentId,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Reason"), Label("et", "Põhjus")] string? Reason = null) : Command(CommandId);

/// <summary>An attachment was unlinked from its record (stream <see cref="DocumentStreams.Attachments"/>).</summary>
/// <param name="AttachmentId">The attachment.</param>
/// <param name="Record">The record's stream.</param>
/// <param name="Reason">The reason, or null.</param>
[ContractName("attachment.removed")]
[Label("et", "Manus eemaldatud")]
public sealed record AttachmentRemoved(Guid AttachmentId, string Record, [AgentVisible(TrustReasons.CompanyText)] string? Reason) : Event;

/// <summary>One current attachment of a record.</summary>
/// <param name="AttachmentId">The id.</param>
/// <param name="Sha256">The content's SHA-256.</param>
/// <param name="Length">The length.</param>
/// <param name="FileName">The file name.</param>
/// <param name="MediaType">The media type.</param>
/// <param name="Source">The source.</param>
/// <param name="RetentionClass">The retention class.</param>
/// <param name="AddedBy">Who added it.</param>
public sealed record AttachmentInfo(
    Guid AttachmentId,
    string Sha256,
    long Length,
    [UntrustedText("an uploaded, mailed or imported file: its name as the sender gave it")] string FileName,
    string MediaType,
    AttachmentSource Source,
    string RetentionClass,
    string AddedBy);

/// <summary>The current attachments of one record (stream <see cref="DocumentStreams.Attachments"/>), in the order added.</summary>
/// <param name="Record">The record's stream.</param>
/// <param name="Attachments">The attachments not removed.</param>
public sealed record RecordAttachmentsState(string Record, IReadOnlyList<AttachmentInfo> Attachments);

/// <summary>A row of the query <see cref="DocumentReadNames.AttachmentsQuery"/> (read model <see cref="DocumentReadNames.AttachmentsModel"/>, keyed by the attachment id in "D" format).</summary>
/// <param name="Id">The attachment id in "D" format.</param>
/// <param name="Record">The record's stream; the query's filter.</param>
/// <param name="FileName">The file name.</param>
/// <param name="MediaType">The media type.</param>
/// <param name="Length">The length in bytes.</param>
/// <param name="Sha256">The content's SHA-256.</param>
/// <param name="Source">The source in lowercase: <c>upload</c>, <c>email</c>, <c>import</c> or <c>rendered</c>.</param>
/// <param name="AddedBy">Who added it.</param>
/// <param name="AddedAt">When: the commit time of the add.</param>
public sealed record AttachmentRow(
    [Hidden] string Id,
    [Hidden, Filter] string Record,
    [UntrustedText("an uploaded, mailed or imported file: its name as the sender gave it")] [Label("en", "File name"), Label("et", "Faili nimi")] string? FileName,
    [Label("en", "Type"), Label("et", "Tüüp")] string MediaType,
    [Label("en", "Size"), Label("et", "Suurus")] long Length,
    [Hidden] string Sha256,
    [Label("en", "Source"), Label("et", "Allikas"), Option("upload", "en", "Upload"), Option("upload", "et", "Üles laaditud"), Option("email", "en", "E-mail"), Option("email", "et", "E-post"), Option("import", "en", "Import"), Option("import", "et", "Import"), Option("rendered", "en", "Rendered"), Option("rendered", "et", "Koostatud")] string Source,
    [Label("en", "Added by"), Label("et", "Lisaja")] string AddedBy,
    [Label("en", "Added at"), Label("et", "Lisatud")] DateTimeOffset AddedAt);
