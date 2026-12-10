using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.Modules.Documents;

/// <summary>
/// The documents module's declared routes (spec docs/specs/mcp-parity.md decisions 5 and 6), each declared once and mapped from its
/// declaration with <c>MapContract</c> by <see cref="DocumentsServer"/>, so each is an MCP read tool that runs the route's
/// own handler: <c>get_attachment_content</c> and <c>preview_document</c> answer a file, <c>get_document_status</c> a
/// <see cref="DocumentStatusResponse"/>. The status and the content are the member operation <c>documents.read</c>; a
/// preview is the operation <c>documents.preview</c> (scope <c>documents.write</c>), and with a template code it also
/// needs <c>documents.admin</c>, which the handler checks. <c>upload_attachment_content</c> (<see cref="AttachmentContentUpload"/>,
/// operation <c>attachment.upload</c>) stores a file's bytes; the module registers it on its own.
/// </summary>
public static class DocumentRoutes
{
    /// <summary>The read routes' declarations, in the order the module declares them (the upload is registered on its own).</summary>
    public static IReadOnlyList<EndpointContract> All => [AttachmentContent, Status, Preview];

    private static readonly EndpointRefusal NoCompany = new(400, $"No company is named ({AccessErrorCodes.CompanyRequired}).");

    private static readonly EndpointRefusal SignedOut = new(401, $"Not signed in ({AccessErrorCodes.Unauthenticated}).");

    /// <summary>
    /// <c>GET /attachments/{id}/content</c> (spec D43, file-upload FU12): an attachment's stored bytes, the MCP tool
    /// <c>get_attachment_content</c>. Content that did not come from the render worker is for persons only (spec
    /// agent-redaction decision 9): an agent is refused it with <c>read.untrusted-content</c>.
    /// </summary>
    public static readonly EndpointContract AttachmentContent = new(
        "GET",
        "/attachments/{id}/content",
        "get_attachment_content",
        "Attachment content",
        "The stored bytes of one attachment of the company, under the media type it was stored with (anything not on the allowed list as application/octet-stream). An agent gets only files the system rendered itself; an uploaded or received file is for persons only.",
        null,
        null,
        "The file.",
        [new EndpointParameter("id", typeof(string), "The attachment's id, as the attachment list names it.")],
        [
            NoCompany,
            SignedOut,
            new EndpointRefusal(403, $"The caller may not read the company, or the content came from outside and the caller is an agent ({AccessErrorCodes.NotPermitted}, {ContractErrorCodes.ReadUntrustedContent})."),
            new EndpointRefusal(404, $"The company has no such attachment ({DocumentErrors.AttachmentNotFound})."),
            new EndpointRefusal(500, "The stored bytes do not match their SHA-256 (attachment.content-damaged)."),
        ])
    {
        Operation = MemberOperations.DocumentsRead,
        AgentReadable = true,
        Binary = new EndpointBinary([.. AttachmentUploads.AllowedMediaTypes, "application/octet-stream"]),
    };

    /// <summary>
    /// <c>GET /documents/{documentType}/{number}</c> (spec D42): where a posted document's PDF stands, the MCP tool
    /// <c>get_document_status</c>.
    /// </summary>
    public static readonly EndpointContract Status = new(
        "GET",
        "/documents/{documentType}/{number}",
        "get_document_status",
        "Document status",
        "Where a posted document's PDF stands: pending, failed (with the error) or rendered, with the latest version's attachment, file name, SHA-256, template and time, whether a new render is pending, and every version.",
        null,
        typeof(DocumentStatusResponse),
        "The document's status.",
        [
            new EndpointParameter("documentType", typeof(string), "The document type, e.g. sales-invoice or sales-credit-memo."),
            new EndpointParameter("number", typeof(string), "The document's number."),
        ],
        [
            NoCompany,
            SignedOut,
            new EndpointRefusal(403, $"The caller may not read the company ({AccessErrorCodes.NotPermitted})."),
            new EndpointRefusal(404, $"No such document is posted in the company ({DocumentErrors.UnknownDocument})."),
        ])
    {
        Operation = MemberOperations.DocumentsRead,
        AgentReadable = true,
    };

    /// <summary>
    /// <c>POST /documents/{documentType}/{number}/preview</c> (spec D26, D44): the document rendered now as a draft, nothing
    /// stored, the MCP tool <c>preview_document</c>.
    /// </summary>
    public static readonly EndpointContract Preview = new(
        "POST",
        "/documents/{documentType}/{number}/preview",
        "preview_document",
        "Preview a document",
        "The document rendered now as a draft with the company's templates, as a PDF (the default) or HTML; nothing is stored. Previewing with a template code (a template not yet activated) also needs the scope documents.admin.",
        typeof(DocumentPreviewRequest),
        null,
        "The rendered document.",
        [
            new EndpointParameter("documentType", typeof(string), "The document type, e.g. sales-invoice or sales-credit-memo."),
            new EndpointParameter("number", typeof(string), "The document's number."),
        ],
        [
            new EndpointRefusal(400, $"No company is named, or the request is not valid ({AccessErrorCodes.CompanyRequired}, {ContractErrorCodes.InvalidPayload})."),
            SignedOut,
            new EndpointRefusal(403, $"The caller may not preview documents, or a template code needs documents.admin ({AccessErrorCodes.MissingScope}, {AccessErrorCodes.NotPermitted})."),
            new EndpointRefusal(404, $"No such document is posted in the company ({DocumentErrors.UnknownDocument})."),
            new EndpointRefusal(422, "The document cannot be rendered with the chosen template (the render error)."),
            new EndpointRefusal(503, $"No renderer is configured ({DocumentErrors.RendererUnavailable})."),
        ])
    {
        Operation = DocumentsPreview,
        AgentReadable = true,
        Binary = new EndpointBinary(["application/pdf", "text/html"]),
    };

    /// <summary>
    /// <c>POST /attachments/content</c>: the MCP tool <c>upload_attachment_content</c>. Authorized by the route operation
    /// <c>attachment.upload</c>; the file in the multipart field <c>file</c>, at most <see cref="AttachmentUploads.MaxBytes"/>,
    /// and no other field. The answer (<see cref="UploadedContent"/>) is what <c>attachment.add</c> takes.
    /// </summary>
    public static readonly EndpointContract AttachmentContentUpload = new(
        "POST",
        AttachmentUploads.Route,
        "upload_attachment_content",
        "Upload an attachment's content",
        "Stores one file's bytes in the company's content store, deciding its media type from the bytes and cleaning its name. "
            + "It links nothing and writes no event: give the answer's sha256, length, fileName and mediaType to attachment.add to attach it to a record. "
            + "The same bytes again answer duplicate true.",
        null,
        typeof(UploadedContent),
        "The stored content: its SHA-256, length, media type and cleaned file name (HTTP 201 when stored now, 200 when the company had it).",
        [],
        [
            new EndpointRefusal(400, $"No file ({DocumentErrors.AttachmentNoFile}), an empty file ({DocumentErrors.AttachmentEmpty}) or a malformed multipart body ({ContractErrorCodes.InvalidPayload})."),
            new EndpointRefusal(401, $"Not signed in ({AccessErrorCodes.Unauthenticated})."),
            new EndpointRefusal(403, $"The caller may not upload attachments ({AccessErrorCodes.MissingScope}, {AccessErrorCodes.NotPermitted})."),
            new EndpointRefusal(413, $"The file is larger than 50 MiB ({DocumentErrors.AttachmentTooLarge})."),
            new EndpointRefusal(415, $"By its bytes the file is no type that can be attached ({DocumentErrors.AttachmentTypeNotAllowed})."),
            new EndpointRefusal(503, $"Every upload slot stayed taken ({DocumentErrors.UploadBusy}, with Retry-After)."),
        ])
    {
        Operation = AttachmentUploads.Operation,
        AgentWritable = true,
        Upload = new EndpointUpload("file", AttachmentUploads.MaxBytes, null),
    };

    /// <summary>The route operation of a preview, in the scope <c>documents.write</c>.</summary>
    public const string DocumentsPreview = "documents.preview";
}

/// <summary>The body of <c>POST /documents/{documentType}/{number}/preview</c>.</summary>
/// <param name="Format"><c>pdf</c> (default) or <c>html</c>.</param>
/// <param name="TemplateCode">A company template to preview with, or null for the one that applies (needs <c>documents.admin</c>).</param>
/// <param name="Language">The language to select the template for, or null for the customer's.</param>
/// <param name="RenderTime">The time printed on the draft, or null for now.</param>
public sealed record DocumentPreviewRequest(
    [Hint("en", "pdf (default) or html.")] string? Format = null,
    [Hint("en", "A company template to preview with; needs the scope documents.admin.")] string? TemplateCode = null,
    [Hint("en", "The language to select the template for.")] string? Language = null,
    [Hint("en", "The time printed on the draft.")] DateTimeOffset? RenderTime = null);
