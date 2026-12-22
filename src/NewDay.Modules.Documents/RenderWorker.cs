using NewDay.Kernel;

namespace NewDay.Modules.Documents;

/// <summary>What the worker did with one event.</summary>
public enum RenderOutcomeKind
{
    /// <summary>The event does not concern rendering.</summary>
    Ignored,

    /// <summary>The document was rendered, stored and recorded.</summary>
    Rendered,

    /// <summary>The document already had a PDF; nothing was done.</summary>
    AlreadyRendered,

    /// <summary>The template failed; the failure was recorded.</summary>
    Failed,
}

/// <summary>The result of handling one event.</summary>
/// <param name="Kind">What happened.</param>
/// <param name="DocumentType">The document type, when the event concerned a document.</param>
/// <param name="DocumentNo">The document number, when the event concerned a document.</param>
/// <param name="Rendered">The recorded rendering, for <see cref="RenderOutcomeKind.Rendered"/>.</param>
/// <param name="Failure">The recorded failure, for <see cref="RenderOutcomeKind.Failed"/>.</param>
public sealed record RenderOutcome(
    RenderOutcomeKind Kind,
    string? DocumentType = null,
    string? DocumentNo = null,
    DocumentRendered? Rendered = null,
    DocumentRenderFailed? Failure = null);

/// <summary>The format of a preview.</summary>
public enum PreviewFormat
{
    /// <summary>A PDF from the renderer.</summary>
    Pdf,

    /// <summary>The rendered HTML page only.</summary>
    Html,
}

/// <summary>A preview request.</summary>
/// <param name="Format">PDF or HTML.</param>
/// <param name="TemplateCode">A company template to preview with (its current version), or null for the template the document would get.</param>
/// <param name="Language">The language to select the template for, or null for the document's own.</param>
/// <param name="RenderTime">The time printed, or null for the document's posting commit time.</param>
/// <param name="IncludeLogo">False leaves the logo out and does not read it (an agent's HTML preview).</param>
public sealed record PreviewRequest(
    PreviewFormat Format = PreviewFormat.Pdf,
    string? TemplateCode = null,
    string? Language = null,
    DateTimeOffset? RenderTime = null,
    bool IncludeLogo = true);

/// <summary>A preview: the bytes, or typed errors (unknown document, template problems).</summary>
/// <param name="Content">The PDF or HTML (UTF-8) bytes, or null on errors.</param>
/// <param name="MediaType"><c>application/pdf</c> or <c>text/html; charset=utf-8</c>, or null.</param>
/// <param name="Template">The template used, or null.</param>
/// <param name="Errors">The errors; empty on success.</param>
public sealed record PreviewResult(byte[]? Content, string? MediaType, TemplateRef? Template, IReadOnlyList<TypedError> Errors);

