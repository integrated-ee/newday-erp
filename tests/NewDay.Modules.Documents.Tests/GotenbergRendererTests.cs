using System.Net;
using System.Text;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>
/// The Gotenberg client against a stub HTTP handler (no Docker): the Chromium HTML route with PDF/A-3b, the parts as
/// form files, the version from /version, and failures as <see cref="PdfRendererUnavailableException"/>. D40 checks the
/// real container.
/// </summary>
public sealed class GotenbergRendererTests
{
    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.7 stub");

    private static RenderedHtml Html() => new(
        "<!DOCTYPE html><html><body>page</body></html>",
        "<!DOCTYPE html><html><body>head</body></html>",
        "<!DOCTYPE html><html><body>foot</body></html>",
        [new RenderAsset("Roboto-Regular.ttf", "font/ttf", [1, 2, 3])]);

    private sealed class Stub(Func<HttpRequestMessage, string?, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string? Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request, body));
            return answer(request, body);
        }
    }

    private static HttpResponseMessage Ok(HttpRequestMessage request) => request.RequestUri!.AbsolutePath switch
    {
        "/version" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("8.21.1") },
        "/forms/chromium/convert/html" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Pdf) },
        _ => new HttpResponseMessage(HttpStatusCode.NotFound),
    };

    [Fact]
    public async Task Posts_the_parts_to_the_chromium_html_route_with_pdf_a_3b_and_returns_the_bytes_and_version()
    {
        var stub = new Stub((r, _) => Ok(r));
        using var http = new HttpClient(stub) { BaseAddress = new Uri("http://gotenberg:3000/") };

        var pdf = await new GotenbergPdfRenderer(http).RenderAsync(Html(), Ct);

        Assert.Equal(Pdf, pdf.Content);
        Assert.Equal("gotenberg 8.21.1", pdf.RendererVersion);
        var (request, body) = Assert.Single(stub.Requests, r => r.Request.RequestUri!.AbsolutePath == "/forms/chromium/convert/html");
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("multipart/form-data", request.Content!.Headers.ContentType!.MediaType);
        Assert.NotNull(body);
        Assert.Contains("name=pdfa", body.Replace("\"", "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("PDF/A-3b", body, StringComparison.Ordinal);
        foreach (var file in new[] { "index.html", "header.html", "footer.html", "Roboto-Regular.ttf" })
        {
            Assert.Contains("filename=" + file, body.Replace("\"", "", StringComparison.Ordinal), StringComparison.Ordinal);
        }

        Assert.Contains("<body>page</body>", body, StringComparison.Ordinal);
        Assert.DoesNotContain(stub.Requests, r => r.Request.RequestUri!.AbsolutePath.Contains("metadata", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Sends_a4_paper()
    {
        var stub = new Stub((r, _) => Ok(r));
        using var http = new HttpClient(stub) { BaseAddress = new Uri("http://gotenberg:3000/") };

        await new GotenbergPdfRenderer(http).RenderAsync(Html(), Ct);

        var body = Assert.Single(stub.Requests, r => r.Request.RequestUri!.AbsolutePath == "/forms/chromium/convert/html").Body!.Replace("\"", "", StringComparison.Ordinal);
        Assert.Contains("name=paperWidth", body, StringComparison.Ordinal);
        Assert.Contains("8.27", body, StringComparison.Ordinal);
        Assert.Contains("name=paperHeight", body, StringComparison.Ordinal);
        Assert.Contains("11.7", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_header_and_footer_only_the_page_is_sent()
    {
        var stub = new Stub((r, _) => Ok(r));
        using var http = new HttpClient(stub) { BaseAddress = new Uri("http://gotenberg:3000/") };

        await new GotenbergPdfRenderer(http).RenderAsync(Html() with { HeaderHtml = null, FooterHtml = null }, Ct);

        var body = Assert.Single(stub.Requests, r => r.Request.RequestUri!.AbsolutePath == "/forms/chromium/convert/html").Body!.Replace("\"", "", StringComparison.Ordinal);
        Assert.Contains("filename=index.html", body, StringComparison.Ordinal);
        Assert.DoesNotContain("filename=header.html", body, StringComparison.Ordinal);
        Assert.DoesNotContain("filename=footer.html", body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task A_failed_conversion_is_renderer_unavailable(HttpStatusCode status)
    {
        var stub = new Stub((r, _) => r.RequestUri!.AbsolutePath == "/version" ? Ok(r) : new HttpResponseMessage(status));
        using var http = new HttpClient(stub) { BaseAddress = new Uri("http://gotenberg:3000/") };

        await Assert.ThrowsAsync<PdfRendererUnavailableException>(() => new GotenbergPdfRenderer(http).RenderAsync(Html(), Ct));
    }

    [Fact]
    public async Task An_unreachable_gotenberg_is_renderer_unavailable()
    {
        using var http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:1/"), Timeout = TimeSpan.FromSeconds(5) };

        await Assert.ThrowsAsync<PdfRendererUnavailableException>(() => new GotenbergPdfRenderer(http).RenderAsync(Html(), Ct));
    }
}
