using System.Globalization;
using System.Text.Json.Serialization;
using NewDay.Kernel;

namespace NewDay.Modules.Documents;

/// <summary>
/// The answer of <c>GET /documents/{documentType}/{number}</c> (spec docs/specs/mcp-parity.md decision 6): the latest
/// version's fields at the top level and every version in <see cref="Versions"/>. Its members are exactly those the
/// route's hand-built JSON wrote before it was declared, and it is written the same way: a pending document has only
/// <see cref="Status"/> and <see cref="Versions"/>, a failed one also <see cref="Error"/>; a rendered one writes
/// <see cref="Reason"/> even when it is null. Times are UTC in the round-trip format (<c>O</c>).
/// </summary>
/// <param name="Status"><c>pending</c>, <c>failed</c> or <c>rendered</c>.</param>
/// <param name="Error">Why the last render failed (failed only).</param>
/// <param name="AttachmentId">The latest version's attachment (rendered only).</param>
/// <param name="FileName">The latest version's file name.</param>
/// <param name="Sha256">The latest version's SHA-256, lower-case hex.</param>
/// <param name="Template">The template the latest version was rendered with.</param>
/// <param name="RenderedAt">When the latest version was rendered: UTC, round-trip format.</param>
/// <param name="Version">The latest version's number.</param>
/// <param name="HtmlSha256">The SHA-256 of the latest version's HTML.</param>
/// <param name="Reason">Why the latest version was requested (written for a rendered document, null included).</param>
/// <param name="Requested">Whether a new render is pending.</param>
/// <param name="Versions">Every rendered version, oldest first.</param>
public sealed record DocumentStatusResponse(
    string Status,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DocumentStatusError? Error,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? AttachmentId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), AgentVisible(TrustReasons.CompanyText)] string? FileName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Sha256,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DocumentStatusTemplate? Template,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RenderedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Version,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? HtmlSha256,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), AgentVisible(TrustReasons.CompanyText)] Optional<string?>? Reason,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Requested,
    IReadOnlyList<DocumentStatusVersion> Versions)
{
    /// <summary>The status of a document from its render state (none yet is pending).</summary>
    /// <param name="state">The document's render state, or null.</param>
    public static DocumentStatusResponse Of(DocumentRenderState? state)
    {
        if (state is null || state.Versions.Count == 0)
        {
            return state?.LastFailure is { } failure
                ? new DocumentStatusResponse("failed", new DocumentStatusError(failure.Code, failure.Message, failure.Field, failure.Rule), null, null, null, null, null, null, null, null, null, [])
                : new DocumentStatusResponse("pending", null, null, null, null, null, null, null, null, null, null, []);
        }

        var latest = state.Versions[^1];
        return new DocumentStatusResponse(
            "rendered",
            null,
            latest.AttachmentId,
            latest.FileName,
            latest.Sha256,
            new DocumentStatusTemplate(latest.Template.Source.ToString(), latest.Template.Code, latest.Template.Version, latest.Template.Language),
            Utc(latest.RenderedAt),
            latest.Version,
            latest.HtmlSha256,
            Optional.Of(latest.Reason),
            state.PendingRequest is not null,
            [.. state.Versions.Select(v => new DocumentStatusVersion(v.Version, v.AttachmentId, v.FileName, v.Sha256, Utc(v.RenderedAt), v.Reason))]);
    }

    private static string Utc(DateTimeOffset at) => at.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
}

/// <summary>Why the last render failed.</summary>
/// <param name="Code">The error code.</param>
/// <param name="Message">The message.</param>
/// <param name="Field">The field, if any.</param>
/// <param name="Rule">The rule, if any.</param>
public sealed record DocumentStatusError(string Code, [property: AgentVisible(TrustReasons.CompanyText)] string Message, string? Field, string? Rule);

/// <summary>The template a version was rendered with.</summary>
/// <param name="Source">Where the template comes from, as the template source's name (e.g. <c>System</c>).</param>
/// <param name="Code">The template's code.</param>
/// <param name="Version">The template's version.</param>
/// <param name="Language">The language.</param>
public sealed record DocumentStatusTemplate(string Source, string Code, long Version, string Language);

/// <summary>One rendered version.</summary>
/// <param name="Version">The version number.</param>
/// <param name="AttachmentId">Its attachment.</param>
/// <param name="FileName">Its file name.</param>
/// <param name="Sha256">Its SHA-256, lower-case hex.</param>
/// <param name="RenderedAt">When it was rendered: UTC, round-trip format.</param>
/// <param name="Reason">Why it was requested.</param>
public sealed record DocumentStatusVersion(
    int Version,
    Guid AttachmentId,
    [property: AgentVisible(TrustReasons.CompanyText)] string FileName,
    string Sha256,
    string RenderedAt,
    [property: AgentVisible(TrustReasons.CompanyText)] string? Reason);
