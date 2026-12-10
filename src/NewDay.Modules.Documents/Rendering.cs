using NewDay.Kernel;

namespace NewDay.Modules.Documents;

/// <summary>Where a selected template came from (the variant order of the design doc).</summary>
public enum TemplateSource
{
    /// <summary>A system default shipped in code (<see cref="ISystemTemplateSource"/>).</summary>
    System,

    /// <summary>The company's activated template for the document type and language.</summary>
    Company,

    /// <summary>A template version pinned for the customer.</summary>
    Party,
}

/// <summary>Which template version rendered (or failed to render) a document.</summary>
/// <param name="Source">Where it came from.</param>
/// <param name="Code">The template code, e.g. <c>system.sales-invoice.en</c> or a company template's code.</param>
/// <param name="Version">The template version.</param>
/// <param name="Language">The template's language.</param>
public sealed record TemplateRef(
    [Label("en", "Source"), Label("et", "Allikas")] TemplateSource Source,
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Version"), Label("et", "Versioon")] long Version,
    [Label("en", "Language"), Label("et", "Keel")] string Language);

/// <summary>
/// Asks the render worker to render a posted document again. Issued PDFs are immutable: a render after the first
/// makes a new version (<see cref="DocumentRendered.Version"/> + 1) and every earlier version, its attachment and
/// its bytes stay as they are. Uses: a failed render after the template was fixed (no version yet; no reason
/// needed), a corrected layout or another language after a template or party-language change (a reason is
/// required). Emits <see cref="DocumentRenderRequested"/>. Refused <c>document.unknown-document</c> for a number
/// that is not posted, <c>document.reason-required</c> (<c>reason</c>) when the document already has a version and
/// no reason is given, <c>document.render-pending</c> while an earlier request has not been rendered yet.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="DocumentType">One of <see cref="DocumentTypes"/>.</param>
/// <param name="DocumentNo">The document number, e.g. <c>SI-1</c>.</param>
/// <param name="Reason">Why a new version is made; required once the document has a version.</param>
[ContractName("documents.request-render")]
[Label("en", "Render document again")]
[Label("et", "Koosta dokument uuesti")]
public sealed record RequestDocumentRender(
    Guid CommandId,
    [Label("en", "Document type"), Label("et", "Dokumendi liik")] string DocumentType,
    [Label("en", "Document no."), Label("et", "Dokumendi nr")] string DocumentNo,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Reason"), Label("et", "Põhjus")] string? Reason = null) : Command(CommandId);

/// <summary>A render of a posted document was requested (stream <see cref="DocumentStreams.Document"/>).</summary>
/// <param name="DocumentType">The document type.</param>
/// <param name="DocumentNo">The document number.</param>
/// <param name="Reason">The reason given, or null.</param>
[ContractName("documents.render-requested")]
[Label("et", "Dokumendi PDF tellitud")]
public sealed record DocumentRenderRequested(string DocumentType, string DocumentNo, [AgentVisible(TrustReasons.CompanyText)] string? Reason) : Event;

/// <summary>
/// Records the PDF the render worker made for a posted document. Only the worker runs it (no OAuth scope), with a
/// command id derived from the triggering event (<see cref="DocumentRenderWorker.RenderingCommandId"/>); the bytes
/// are already in the content store under <paramref name="Sha256"/>. Accepted when the document has no version yet,
/// or a request is pending (then it is version n + 1 and carries the request's reason); otherwise refused
/// <c>document.already-rendered</c>. Emits <see cref="DocumentRendered"/> in the document's stream and, unless the
/// record already has an attachment with the same <paramref name="Sha256"/>, <see cref="AttachmentAdded"/> (source
/// <see cref="AttachmentSource.Rendered"/>, attachment id = command id) in the document's attachments stream; when it
/// has, the new version points at that attachment. Refused <c>document.unknown-document</c> for a number not posted.
/// </summary>
/// <param name="CommandId">The idempotency key; also the attachment id of a new attachment.</param>
/// <param name="DocumentType">One of <see cref="DocumentTypes"/>.</param>
/// <param name="DocumentNo">The document number.</param>
/// <param name="Template">The template version used.</param>
/// <param name="ContractVersion">The data contract version of the model.</param>
/// <param name="RendererVersion">The PDF renderer's version, e.g. <c>gotenberg 8.21.1</c>.</param>
/// <param name="Sha256">Lowercase hex SHA-256 of the PDF.</param>
/// <param name="Length">The PDF's length in bytes.</param>
/// <param name="RenderedAt">When the version was made: the triggering event's commit time.</param>
/// <param name="HtmlSha256">Lowercase hex SHA-256 of the UTF-8 HTML handed to the PDF renderer (<see cref="RenderedHtml.ContentSha256"/>). Rendering the same posted document with the same template version, render time and time zone gives the same value.</param>
/// <param name="FromPosting">
/// True when the posting triggered this render: it can only be version 1 and never serves a pending request, which
/// stays pending for its own render (a request may arrive while the worker renders the posting). False when a
/// request triggered it: it serves the pending request.
/// </param>
/// <param name="TimeZone">The IANA time zone the worker rendered in (the company's, or <c>UTC</c>); recorded on <see cref="DocumentRendered.TimeZone"/>.</param>
[ContractName("documents.record-rendering")]
[InternalCommand]
[Label("en", "Record rendered document")]
[Label("et", "Salvesta koostatud dokument")]
public sealed record RecordDocumentRendering(
    Guid CommandId,
    [Label("en", "Document type"), Label("et", "Dokumendi liik")] string DocumentType,
    [Label("en", "Document no."), Label("et", "Dokumendi nr")] string DocumentNo,
    [Label("en", "Template"), Label("et", "Mall")] TemplateRef Template,
    [Label("en", "Contract version"), Label("et", "Andmelepingu versioon")] string ContractVersion,
    [Label("en", "Renderer version"), Label("et", "Koostaja versioon")] string RendererVersion,
    [Label("en", "SHA-256"), Label("et", "SHA-256")] string Sha256,
    [Label("en", "Size (bytes)"), Label("et", "Suurus (baiti)")] long Length,
    [Label("en", "Rendered at"), Label("et", "Koostatud")] DateTimeOffset RenderedAt,
    [Label("en", "HTML SHA-256"), Label("et", "HTML-i SHA-256")] string HtmlSha256,
    [Label("en", "From posting"), Label("et", "Kinnitamisest")] bool FromPosting = false,
    [Label("en", "Time zone"), Label("et", "Ajavöönd")] string? TimeZone = null) : Command(CommandId);

/// <summary>A version of a posted document was rendered and its PDF stored (stream <see cref="DocumentStreams.Document"/>).</summary>
/// <param name="DocumentType">The document type.</param>
/// <param name="DocumentNo">The document number.</param>
/// <param name="AttachmentId">The attachment holding the PDF.</param>
/// <param name="Template">The template version used.</param>
/// <param name="ContractVersion">The data contract version.</param>
/// <param name="RendererVersion">The renderer's version.</param>
/// <param name="Sha256">The PDF's SHA-256.</param>
/// <param name="Length">The PDF's length.</param>
/// <param name="MediaType"><c>application/pdf</c>.</param>
/// <param name="FileName">The document number plus <c>.pdf</c>, e.g. <c>SI-1.pdf</c> (characters unsafe in a file name replaced by '-'); from version 2 on <c>SI-1 (2).pdf</c>.</param>
/// <param name="RenderedAt">When this version was made.</param>
/// <param name="Version">1 for the first PDF of the document, then 2, 3, ...</param>
/// <param name="HtmlSha256">The SHA-256 of the HTML the PDF was made from.</param>
/// <param name="Reason">The request's reason, or null (version 1, or the first version after a failure).</param>
/// <param name="LeftRequestPending">True when the posting's render recorded this version while a request was pending; the request stays pending.</param>
/// <param name="TimeZone">
/// The IANA time zone the version was rendered in (the company's; <c>UTC</c> when it had none), so a preview of this
/// version prints the same dates after a later zone change. Null on versions recorded before #316 (rendered in UTC).
/// </param>
[ContractName("documents.document-rendered")]
[Label("et", "Dokumendi PDF koostatud")]
public sealed record DocumentRendered(
    string DocumentType,
    string DocumentNo,
    Guid AttachmentId,
    TemplateRef Template,
    string ContractVersion,
    string RendererVersion,
    string Sha256,
    long Length,
    string MediaType,
    [AgentVisible(TrustReasons.CompanyText)] string FileName,
    DateTimeOffset RenderedAt,
    int Version,
    string HtmlSha256,
    [AgentVisible(TrustReasons.CompanyText)] string? Reason,
    bool LeftRequestPending = false,
    string? TimeZone = null) : Event;

/// <summary>
/// Records that rendering a posted document failed for a template reason (syntax, unknown field, limit), so the
/// document shows the error and the worker does not retry it on its own. Only the worker runs it (no OAuth scope).
/// Emits <see cref="DocumentRenderFailed"/>. Refused <c>document.unknown-document</c> and <c>document.already-rendered</c>.
/// </summary>
/// <param name="CommandId">The idempotency key (<see cref="DocumentRenderWorker.FailureCommandId"/>).</param>
/// <param name="DocumentType">One of <see cref="DocumentTypes"/>.</param>
/// <param name="DocumentNo">The document number.</param>
/// <param name="Template">The template that failed, or null when none could be selected.</param>
/// <param name="Code">The typed error's code, e.g. <c>template.limit-exceeded</c>.</param>
/// <param name="Message">The typed error's message.</param>
/// <param name="Field">The typed error's field, or null.</param>
/// <param name="Rule">The typed error's rule, or null.</param>
/// <param name="FromPosting">True when the posting triggered the failed render: a pending request stays pending.</param>
[ContractName("documents.record-render-failure")]
[InternalCommand]
[Label("en", "Record render failure")]
[Label("et", "Salvesta koostamise viga")]
public sealed record RecordDocumentRenderFailure(
    Guid CommandId,
    [Label("en", "Document type"), Label("et", "Dokumendi liik")] string DocumentType,
    [Label("en", "Document no."), Label("et", "Dokumendi nr")] string DocumentNo,
    [Label("en", "Template"), Label("et", "Mall")] TemplateRef? Template,
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Message"), Label("et", "Teade")] string Message,
    [Label("en", "Field"), Label("et", "Väli")] string? Field = null,
    [Label("en", "Rule"), Label("et", "Reegel")] string? Rule = null,
    [Label("en", "From posting"), Label("et", "Kinnitamisest")] bool FromPosting = false) : Command(CommandId);

/// <summary>Rendering a posted document failed (stream <see cref="DocumentStreams.Document"/>).</summary>
/// <param name="DocumentType">The document type.</param>
/// <param name="DocumentNo">The document number.</param>
/// <param name="Template">The template that failed, or null.</param>
/// <param name="Code">The error code.</param>
/// <param name="Message">The error message.</param>
/// <param name="Field">The error's field, or null.</param>
/// <param name="Rule">The error's rule, or null.</param>
/// <param name="LeftRequestPending">True when the posting's render failed while a request was pending; the request stays pending.</param>
[ContractName("documents.document-render-failed")]
[Label("et", "Dokumendi PDF-i koostamine ebaõnnestus")]
public sealed record DocumentRenderFailed(
    string DocumentType,
    string DocumentNo,
    TemplateRef? Template,
    string Code,
    [AgentVisible(TrustReasons.CompanyText)] string Message,
    string? Field,
    string? Rule,
    bool LeftRequestPending = false) : Event;

/// <summary>The rendering state of one posted document (stream <see cref="DocumentStreams.Document"/>).</summary>
/// <param name="DocumentType">The document type.</param>
/// <param name="DocumentNo">The document number.</param>
/// <param name="Versions">Every rendered version, oldest first; a version never changes once added.</param>
/// <param name="LastFailure">The last failure since the last request or rendering, or null.</param>
/// <param name="Requests">How many times a render was requested with <see cref="RequestDocumentRender"/>.</param>
/// <param name="PendingRequest">The request not rendered yet, or null.</param>
public sealed record DocumentRenderState(
    string DocumentType,
    string DocumentNo,
    IReadOnlyList<DocumentRendered> Versions,
    DocumentRenderFailed? LastFailure,
    int Requests,
    DocumentRenderRequested? PendingRequest)
{
    /// <summary>The current (latest) version, or null before the first.</summary>
    public DocumentRendered? Rendered => Versions.Count == 0 ? null : Versions[^1];
}
