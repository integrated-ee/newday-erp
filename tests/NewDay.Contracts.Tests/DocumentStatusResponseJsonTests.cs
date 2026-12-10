using System.Text.Json;
using NewDay.Modules.Documents;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/mcp-parity.md decision 6 (review of #578 increment 2, m3): <c>GET /documents/{documentType}/{number}</c>
/// answers <see cref="DocumentStatusResponse"/> serialized with <see cref="ContractJson.Options"/>, and the bytes are
/// exactly what the route's hand-built JSON (<c>JsonObject.ToJsonString()</c> with the default encoder) wrote before it
/// was declared: a pending document has only <c>status</c> and <c>versions</c>, a failed one also <c>error</c> (its null
/// members written), a rendered one writes <c>reason</c> even when null, times are UTC in the round-trip format, and
/// non-ASCII text and <c>+</c> are escaped as the default encoder escapes them. No Docker.
/// </summary>
public sealed class DocumentStatusResponseJsonTests
{
    private static readonly Guid A1 = new("6f1c2a5e-0000-4000-8000-0000000000a1");

    private static readonly Guid A2 = new("6f1c2a5e-0000-4000-8000-0000000000a2");

    private static readonly TemplateRef Template = new(TemplateSource.System, "sales-invoice", 3, "et");

    private static string Json(DocumentRenderState? state) => JsonSerializer.Serialize(DocumentStatusResponse.Of(state), ContractJson.Options);

    private static DocumentRendered Version(int version, Guid attachment, string fileName, DateTimeOffset at, string? reason) =>
        new("sales-invoice", "SI-1", attachment, Template, "1", "fake 1.0", "ab" + version, 100, "application/pdf", fileName, at, version, "cd" + version, reason);

    private static DocumentRenderState State(IReadOnlyList<DocumentRendered> versions, DocumentRenderFailed? failure = null, DocumentRenderRequested? pending = null) =>
        new("sales-invoice", "SI-1", versions, failure, 0, pending);

    [Fact]
    public void No_state_and_no_version_are_pending_with_status_and_versions_only()
    {
        Assert.Equal("""{"status":"pending","versions":[]}""", Json(null));
        Assert.Equal("""{"status":"pending","versions":[]}""", Json(State([])));
    }

    [Fact]
    public void A_failure_writes_the_error_with_its_null_members()
    {
        var failed = State([], new DocumentRenderFailed("sales-invoice", "SI-1", Template, "template.limit-exceeded", "Mall on liiga suur", null, "template-limit"));

        Assert.Equal(
            """{"status":"failed","error":{"code":"template.limit-exceeded","message":"Mall on liiga suur","field":null,"rule":"template-limit"},"versions":[]}""",
            Json(failed));
    }

    [Fact]
    public void A_rendered_document_with_a_null_reason_writes_reason_null_and_times_in_UTC()
    {
        var rendered = State([Version(1, A1, "SI-1.pdf", new DateTimeOffset(2026, 11, 5, 10, 0, 0, TimeSpan.FromHours(2)), null)]);

        Assert.Equal(
            """{"status":"rendered","attachmentId":"6f1c2a5e-0000-4000-8000-0000000000a1","fileName":"SI-1.pdf","sha256":"ab1","template":{"source":"System","code":"sales-invoice","version":3,"language":"et"},"renderedAt":"2026-11-05T08:00:00.0000000\u002B00:00","version":1,"htmlSha256":"cd1","reason":null,"requested":false,"versions":[{"version":1,"attachmentId":"6f1c2a5e-0000-4000-8000-0000000000a1","fileName":"SI-1.pdf","sha256":"ab1","renderedAt":"2026-11-05T08:00:00.0000000\u002B00:00","reason":null}]}""",
            Json(rendered));
    }

    [Fact]
    public void Two_versions_with_a_non_ASCII_file_name_and_a_reason_and_a_pending_request()
    {
        var rendered = State(
            [
                Version(1, A1, "Arve-Müük.pdf", new DateTimeOffset(2026, 11, 5, 8, 0, 0, TimeSpan.Zero), null),
                Version(2, A2, "Arve-Müük.pdf", new DateTimeOffset(2026, 11, 6, 9, 30, 0, TimeSpan.Zero), "Aadress parandatud"),
            ],
            pending: new DocumentRenderRequested("sales-invoice", "SI-1", "veel kord"));

        Assert.Equal(
            """{"status":"rendered","attachmentId":"6f1c2a5e-0000-4000-8000-0000000000a2","fileName":"Arve-M\u00FC\u00FCk.pdf","sha256":"ab2","template":{"source":"System","code":"sales-invoice","version":3,"language":"et"},"renderedAt":"2026-11-06T09:30:00.0000000\u002B00:00","version":2,"htmlSha256":"cd2","reason":"Aadress parandatud","requested":true,"versions":[{"version":1,"attachmentId":"6f1c2a5e-0000-4000-8000-0000000000a1","fileName":"Arve-M\u00FC\u00FCk.pdf","sha256":"ab1","renderedAt":"2026-11-05T08:00:00.0000000\u002B00:00","reason":null},{"version":2,"attachmentId":"6f1c2a5e-0000-4000-8000-0000000000a2","fileName":"Arve-M\u00FC\u00FCk.pdf","sha256":"ab2","renderedAt":"2026-11-06T09:30:00.0000000\u002B00:00","reason":"Aadress parandatud"}]}""",
            Json(rendered));
    }
}
