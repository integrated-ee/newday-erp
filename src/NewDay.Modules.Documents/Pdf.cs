using System.Globalization;
using System.Net.Http.Headers;
using System.Text;

namespace NewDay.Modules.Documents;

/// <summary>A PDF made from rendered HTML.</summary>
/// <param name="Content">The PDF's bytes.</param>
/// <param name="RendererVersion">The renderer and its version, e.g. <c>gotenberg 8.21.1</c>.</param>
public sealed record RenderedPdf(byte[] Content, string RendererVersion);

/// <summary>Converts rendered HTML to a PDF/A-3b document (I/O; used by the render worker, never by handlers).</summary>
public interface IPdfRenderer
{
    /// <summary>Converts the page, with its header, footer and assets, to PDF/A-3b on A4.</summary>
    /// <param name="html">The rendered template.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PdfRendererUnavailableException">The renderer cannot be reached or failed; try again later.</exception>
    Task<RenderedPdf> RenderAsync(RenderedHtml html, CancellationToken cancellationToken = default);
}

/// <summary>
/// The PDF renderer cannot be reached or did not produce a PDF. A connection failure
/// (<see cref="IsConnectionFailure"/>) is retried until the renderer is back; an answer with an error (a 4xx, a
/// conversion timeout) is retried a few times and then recorded as the document's failure (<see cref="RenderRetries"/>).
/// </summary>
public sealed class PdfRendererUnavailableException : Exception
{
    /// <summary>True when the renderer could not be reached at all (the default); false when it answered with an error or timed out.</summary>
    public bool IsConnectionFailure { get; init; } = true;

    /// <summary>The HTTP status the renderer answered, or null.</summary>
    public int? StatusCode { get; init; }

    /// <summary>Creates the exception.</summary>
    public PdfRendererUnavailableException()
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message.</param>
    public PdfRendererUnavailableException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public PdfRendererUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// <see cref="IPdfRenderer"/> over Gotenberg 8's Chromium route (<c>POST /forms/chromium/convert/html</c>): sends
/// <c>index.html</c>, <c>header.html</c>, <c>footer.html</c> and the assets as form files, with <c>pdfa=PDF/A-3b</c>,
/// A4 paper, and writes no metadata afterwards (that would break PDF/A). The renderer version comes from
/// <c>GET /version</c>. HTTP failures and non-success answers throw <see cref="PdfRendererUnavailableException"/>.
/// </summary>
public sealed class GotenbergPdfRenderer : IPdfRenderer
{
    /// <summary>Creates the renderer.</summary>
    /// <param name="http">A client whose base address is Gotenberg's URL (configuration <c>Gotenberg:Url</c>).</param>
    public GotenbergPdfRenderer(HttpClient http) => _http = http ?? throw new ArgumentNullException(nameof(http));

    private readonly HttpClient _http;
    private string? _version;

    /// <inheritdoc />
    public async Task<RenderedPdf> RenderAsync(RenderedHtml html, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(html);
        try
        {
            var version = _version ??= await VersionAsync(cancellationToken).ConfigureAwait(false);
            using var form = new MultipartFormDataContent();
            AddFile(form, "index.html", "text/html", Encoding.UTF8.GetBytes(html.Html));
            if (html.HeaderHtml is not null)
            {
                AddFile(form, "header.html", "text/html", Encoding.UTF8.GetBytes(html.HeaderHtml));
            }

            if (html.FooterHtml is not null)
            {
                AddFile(form, "footer.html", "text/html", Encoding.UTF8.GetBytes(html.FooterHtml));
            }

            foreach (var asset in html.Assets)
            {
                AddFile(form, asset.FileName, asset.MediaType, asset.Content);
            }

            // A4 in inches; PDF/A-3b by Gotenberg's conversion; no metadata is written afterwards (it would break PDF/A).
            AddField(form, "paperWidth", "8.27");
            AddField(form, "paperHeight", "11.7");
            AddField(form, "marginTop", "0.6");
            AddField(form, "marginBottom", "0.6");
            AddField(form, "marginLeft", "0.6");
            AddField(form, "marginRight", "0.6");
            AddField(form, "printBackground", "true");
            AddField(form, "pdfa", "PDF/A-3b");
            using var response = await _http.PostAsync(new Uri("forms/chromium/convert/html", UriKind.Relative), form, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var detail = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                throw new PdfRendererUnavailableException(
                    string.Create(CultureInfo.InvariantCulture, $"Gotenberg answered {(int)response.StatusCode} {response.ReasonPhrase}: {Truncate(detail)}"))
                {
                    IsConnectionFailure = false,
                    StatusCode = (int)response.StatusCode,
                };
            }

            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            return bytes.Length > 0
                ? new RenderedPdf(bytes, version)
                : throw new PdfRendererUnavailableException("Gotenberg answered with no PDF.") { IsConnectionFailure = false };
        }
        catch (HttpRequestException e)
        {
            // No status: the connection failed (retried until Gotenberg is back); with a status: an error answer.
            throw new PdfRendererUnavailableException("Gotenberg cannot be reached: " + e.Message, e)
            {
                IsConnectionFailure = e.StatusCode is null,
                StatusCode = (int?)e.StatusCode,
            };
        }
        catch (TaskCanceledException e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new PdfRendererUnavailableException("Gotenberg did not answer in time.", e) { IsConnectionFailure = false };
        }
    }

    private async Task<string> VersionAsync(CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(new Uri("version", UriKind.Relative), cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new PdfRendererUnavailableException(string.Create(CultureInfo.InvariantCulture, $"Gotenberg's version route answered {(int)response.StatusCode}."))
            {
                IsConnectionFailure = false,
                StatusCode = (int)response.StatusCode,
            };
        }

        var text = (await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)).Trim();
        return "gotenberg " + (text.Length == 0 ? "unknown" : Truncate(text));
    }

    private static void AddFile(MultipartFormDataContent form, string fileName, string mediaType, byte[] content)
    {
        var part = new ByteArrayContent(content);
        part.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        form.Add(part, "files", fileName);
    }

    private static void AddField(MultipartFormDataContent form, string name, string value) => form.Add(new StringContent(value), name);

    private static string Truncate(string text) => text.Length <= 200 ? text : text[..200];
}
