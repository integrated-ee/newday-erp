using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using NewDay.Modules.Documents;
using NewDay.Modules.Finance;
using UglyToad.PdfPig;

namespace NewDay.Localization.EE.Tests;

/// <summary>Gotenberg 8 (the renderer the design doc chose) and veraPDF (the validator, MPL-2.0, test only) in Docker.</summary>
public sealed class RenderContainers : IAsyncLifetime
{
    public const string GotenbergImage = "gotenberg/gotenberg:8";

    public const string VeraPdfImage = "verapdf/cli:latest";

    private IContainer? _gotenberg;
    private IContainer? _verapdf;
    private TcpListener? _listener;
    private int _connections;

    public Uri GotenbergUrl => new($"http://{_gotenberg!.Hostname}:{_gotenberg.GetMappedPublicPort(3000)}/");

    /// <summary>A listener on the test host that Gotenberg's container can reach (spec D40c): any request a template makes would land here.</summary>
    public string ListenerUrl => $"http://host.testcontainers.internal:{((IPEndPoint)_listener!.LocalEndpoint).Port}";

    /// <summary>How many connections the listener has accepted.</summary>
    public int Connections => Volatile.Read(ref _connections);

    /// <summary>Calls the listener from inside Gotenberg's container with curl: proves the listener is reachable at all.</summary>
    public Task ProbeListenerFromGotenbergAsync() => _gotenberg!.ExecAsync(["curl", "-s", "-m", "5", ListenerUrl + "/probe"]);

    public async ValueTask InitializeAsync()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        _ = AcceptAsync(_listener);

        // Before the containers are created, so Gotenberg's container gets the host alias.
        await TestcontainersSettings.ExposeHostPortsAsync((ushort)((IPEndPoint)_listener.LocalEndpoint).Port);

        // As the AppHost starts it: no JavaScript, Chromium may load only the request's own files (/tmp).
        // --api-timeout=120s (default 30 s) only here: local CI shares a loaded laptop; the AppHost keeps its own setting.
        _gotenberg = new ContainerBuilder(GotenbergImage)
            .WithCommand("gotenberg", "--chromium-disable-javascript=true", "--chromium-allow-list=^file:///tmp/.*", "--api-timeout=120s")
            .WithPortBinding(3000, assignRandomHostPort: true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(3000).ForPath("/health")))
            .Build();
        _verapdf = new ContainerBuilder(VeraPdfImage)
            .WithEntrypoint("sleep")
            .WithCommand("infinity")
            .Build();
        await Task.WhenAll(_gotenberg.StartAsync(), _verapdf.StartAsync());
    }

    /// <summary>
    /// Renders through Gotenberg, trying again (at most <paramref name="attempts"/> times in all) when Gotenberg answers
    /// 5xx. Under CPU load Chromium inside the container sometimes fails a conversion with a 500 that passes on the next
    /// try (#437); the product's render worker also retries a failed render a few times (<c>RenderRetries</c>). Any other
    /// failure, and a 5xx on the last attempt, still fails the test.
    /// </summary>
    public async Task<RenderedPdf> RenderAsync(RenderedHtml html, CancellationToken cancellationToken, int attempts = 3)
    {
        using var http = new HttpClient { BaseAddress = GotenbergUrl, Timeout = TimeSpan.FromSeconds(150) };
        var renderer = new GotenbergPdfRenderer(http);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await renderer.RenderAsync(html, cancellationToken);
            }
            catch (PdfRendererUnavailableException e) when (e.StatusCode >= 500 && attempt < attempts)
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken);
            }
        }
    }

    /// <summary>Runs veraPDF on the bytes with the given flavour and returns its XML report.</summary>
    public async Task<string> ValidateAsync(byte[] pdf, string flavour)
    {
        await _verapdf!.CopyAsync(pdf, "/tmp/document.pdf");
        var result = await _verapdf.ExecAsync(["/opt/verapdf/verapdf", "--flavour", flavour, "/tmp/document.pdf"]);
        return result.Stdout;
    }

    private async Task AcceptAsync(TcpListener listener)
    {
        try
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync();
                Interlocked.Increment(ref _connections);
                var stream = client.GetStream();
                await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray());
            }
        }
        catch (Exception e) when (e is ObjectDisposedException or SocketException or IOException or InvalidOperationException)
        {
            // Stopped.
        }
    }

    public async ValueTask DisposeAsync()
    {
        _listener?.Stop();
        if (_gotenberg is not null)
        {
            await _gotenberg.DisposeAsync();
        }

        if (_verapdf is not null)
        {
            await _verapdf.DisposeAsync();
        }
    }
}

/// <summary>The tests that render real PDFs: they share one set of containers and run one after another.</summary>
[CollectionDefinition(Name)]
public sealed class RenderContainersGroup : ICollectionFixture<RenderContainers>
{
    /// <summary>The collection's name.</summary>
    public const string Name = "render containers";
}

/// <summary>
/// Spec D40: the Estonian invoice rendered through Gotenberg's Chromium route is a valid PDF/A-3b with embedded fonts,
/// as veraPDF reports. Needs Docker (Testcontainers), like the PostgreSQL tests.
/// </summary>
[Collection(RenderContainersGroup.Name)]
public sealed class EstonianPdfATests(RenderContainers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SalesInvoiceDocument Invoice() => new(
        DocumentContract.Version, "SI-1", new DateOnly(2026, 11, 5), new DateOnly(2026, 11, 5), new DateOnly(2026, 11, 5), null, new DateOnly(2026, 11, 19),
        "EUR", "EUR", 1m, null, "13",
        new DocumentCompany("Demo OÜ", "12345678", "EE123456780", "Narva mnt 5, 10117 Tallinn", null, null, null, [new DocumentBankAccount("EE382200221020145685", "LHV Pank", "LHVBEE22")]),
        new DocumentParty(Guid.NewGuid(), "Õunapuu ja Šokolaad OÜ", "10000001", "EE100000001", "Žõõ tänav 1, Tallinn", 1),
        [new DocumentLine(1, "Konsultatsioon (õhtune töö)", 3m, 100.00m, 300.00m, EstonianTaxCategories.Standard, 24m, 72.00m)],
        [new DocumentTaxLine(EstonianTaxCategories.Standard, "Standardmäär", TaxTreatment.Normal, 24m, 300.00m, 72.00m, 72.00m, null)],
        new DocumentTotals(300.00m, 72.00m, 372.00m, 72.00m, 372.00m),
        []);

    private async Task<RenderedPdf> RenderAsync(string code, SalesInvoiceDocument? model = null)
    {
        var template = Assert.Single(EstonianDocumentTemplates.All, t => t.Code == code);
        var html = DocumentTemplateEngine.Render(template.Content, model ?? Invoice(), new RenderSettings(template.Language, DateTimeOffset.UnixEpoch));
        Assert.True(html.Succeeded);
        return await containers.RenderAsync(html.Html!, Ct);
    }

    [Fact]
    public async Task D40_the_estonian_invoice_is_a_valid_pdf_a_3b_with_embedded_fonts()
    {
        var pdf = await RenderAsync(EstonianDocumentTemplates.SalesInvoiceEt);

        var latin1 = Encoding.Latin1.GetString(pdf.Content);
        Assert.StartsWith("%PDF-", latin1, StringComparison.Ordinal);
        Assert.Matches(new Regex("pdfaid:part(>|=\")3"), latin1);
        Assert.Matches(new Regex("pdfaid:conformance(>|=\")B"), latin1);
        Assert.Matches(new Regex("/FontFile[23]?"), latin1);
        Assert.StartsWith("gotenberg ", pdf.RendererVersion, StringComparison.Ordinal);

        var report = await containers.ValidateAsync(pdf.Content, "3b");
        Assert.Contains("isCompliant=\"true\"", report, StringComparison.Ordinal);
    }

    [Fact]
    public async Task D40_the_english_credit_memo_template_also_validates()
    {
        var template = Assert.Single(EstonianDocumentTemplates.All, t => t.Code == EstonianDocumentTemplates.SalesCreditMemoEn);
        var invoice = Invoice();
        var memo = new SalesCreditMemoDocument(
            DocumentContract.Version, "SC-1", new DateOnly(2026, 11, 6), new DateOnly(2026, 11, 6), new DateOnly(2026, 11, 6), "SI-1", new DateOnly(2026, 11, 5),
            "EUR", "EUR", 1m, invoice.Company, invoice.Customer, invoice.Lines, invoice.TaxLines, invoice.Totals, []);
        var html = DocumentTemplateEngine.Render(template.Content, memo, new RenderSettings(template.Language, DateTimeOffset.UnixEpoch));
        Assert.True(html.Succeeded);
        var pdf = await containers.RenderAsync(html.Html!, Ct);

        Assert.Contains("isCompliant=\"true\"", await containers.ValidateAsync(pdf.Content, "3b"), StringComparison.Ordinal);
    }

    /// <summary>The text of each page, as PdfPig reads it.</summary>
    private static string[] PageTexts(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return [.. document.GetPages().Select(page => string.Join(" ", page.GetWords().Select(w => w.Text)))];
    }

    [Fact]
    public async Task D40c_a_template_cannot_make_the_renderer_fetch_anything()
    {
        // SSRF and scripts (review B2): a company template is data, but HTML. Images, frames, style sheets, imports,
        // backgrounds and scripts pointing at a server the renderer can reach must not be fetched: the page's
        // Content-Security-Policy and Gotenberg's allow-list (only /tmp files) stop them.
        var url = containers.ListenerUrl;
        var template = new TemplateContent(
            "<p>{{ document.number }}</p>" + $"""
            <img src="{url}/img.png"><iframe src="{url}/frame"></iframe><object data="{url}/object"></object>
            <link rel="stylesheet" href="{url}/sheet.css"><script src="{url}/script.js"></script>
            <script>fetch('{url}/fetch');</script>
            <div style="background-image: url('{url}/inline-bg.png')">x</div>
            <base href="{url}/base/"><img src="relative-to-base.png">
            <svg width="10" height="10"><image href="{url}/svg-image.png" width="10" height="10"/></svg>
            <img srcset="{url}/srcset.png 1x, {url}/srcset2.png 2x">
            <div style="background-image: image-set(url('{url}/image-set.png') 1x)">y</div>
            <link rel="preconnect" href="{url}/preconnect"><link rel="prefetch" href="{url}/prefetch"><link rel="prerender" href="{url}/prerender">
            <link rel="preload" as="image" href="{url}/preload.png"><link rel="dns-prefetch" href="{url}/dns">
            <video poster="{url}/poster.png"></video><embed src="{url}/embed"><input type="image" src="{url}/input.png">
            <iframe srcdoc="<img src='{url}/srcdoc.png'>"></iframe><audio src="{url}/audio.mp3"></audio>
            """,
            Css: $"@import url('{url}/import.css'); body {{ background: url('{url}/bg.png'); }} @font-face {{ font-family: X; src: url('{url}/font.ttf'); }} p {{ font-family: X; }}");
        var html = DocumentTemplateEngine.Render(template, Invoice(), new RenderSettings(DocumentLanguages.Et, DateTimeOffset.UnixEpoch));
        Assert.True(html.Succeeded, string.Join("; ", html.Errors.Select(e => e.Message)));
        Assert.StartsWith("<!DOCTYPE html>\n<html lang=\"et\">\n<head>\n<meta http-equiv=\"Content-Security-Policy\"", html.Html!.Html, StringComparison.Ordinal);
        using var http = new HttpClient { BaseAddress = containers.GotenbergUrl, Timeout = TimeSpan.FromSeconds(150) };
        var before = containers.Connections;

        var pdf = await containers.RenderAsync(html.Html!, Ct);
        await Task.Delay(TimeSpan.FromSeconds(2), Ct);

        Assert.StartsWith("%PDF-", Encoding.Latin1.GetString(pdf.Content), StringComparison.Ordinal);
        Assert.Equal(before, containers.Connections);

        // A meta refresh navigates away: Chromium may refuse to print the page (a 400), but must not go there.
        var refresh = DocumentTemplateEngine.Render(
            new TemplateContent($"<meta http-equiv=\"refresh\" content=\"0;url={url}/refresh\"><p>x</p>"),
            Invoice(),
            new RenderSettings(DocumentLanguages.Et, DateTimeOffset.UnixEpoch));
        try
        {
            await new GotenbergPdfRenderer(http).RenderAsync(refresh.Html!, Ct);
        }
        catch (PdfRendererUnavailableException e) when (!e.IsConnectionFailure)
        {
            // Refused: fine.
        }

        await Task.Delay(TimeSpan.FromSeconds(2), Ct);
        Assert.Equal(before, containers.Connections);

        // The listener is reachable from the container, so the silence above is the defences, not the network.
        await containers.ProbeListenerFromGotenbergAsync();
        var until = DateTimeOffset.UtcNow.AddSeconds(10);
        while (containers.Connections == before && DateTimeOffset.UtcNow < until)
        {
            await Task.Delay(100, Ct);
        }

        Assert.True(containers.Connections > before, "The positive control (curl from Gotenberg's container) must reach the listener.");
    }

    [Fact]
    public async Task D40a_rendering_the_same_html_twice_gives_the_same_pages_and_text_though_the_bytes_may_differ()
    {
        // Chromium and the PDF/A pass stamp CreationDate/ModDate from the container clock and a random document ID;
        // Gotenberg's metadata writing would break PDF/A, so we do not override them. What must be equal is what a
        // reader sees: the page count and the text of every page. The content hash that is equal is the HTML's.
        var first = await RenderAsync(EstonianDocumentTemplates.SalesInvoiceEt);
        var second = await RenderAsync(EstonianDocumentTemplates.SalesInvoiceEt);

        Assert.Equal(PageTexts(first.Content), PageTexts(second.Content));
        var text = string.Join(" ", PageTexts(first.Content));
        Assert.Contains("Õunapuu ja Šokolaad OÜ", text, StringComparison.Ordinal);
        Assert.Contains("372,00", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task D40b_sixty_lines_flow_over_pages_that_each_repeat_the_column_headings_and_validate()
    {
        var lines = Enumerable.Range(1, 60)
            .Select(i => new DocumentLine(i, $"Rida {i} " + new string('ž', 60), 1m, 1.00m, 1.00m, EstonianTaxCategories.Standard, 24m, 0.24m))
            .ToArray();
        var model = Invoice() with
        {
            Customer = Invoice().Customer with { Name = "Väga Pika Nimega Õigusbüroo ja Partnerid Osaühing " + new string('š', 80) },
            Lines = lines,
            TaxLines = [new DocumentTaxLine(EstonianTaxCategories.Standard, "Standardmäär", TaxTreatment.Normal, 24m, 60.00m, 14.40m, 14.40m, null)],
            Totals = new DocumentTotals(60.00m, 14.40m, 74.40m, 14.40m, 74.40m),
        };

        var pdf = await RenderAsync(EstonianDocumentTemplates.SalesInvoiceEt, model);

        var pages = PageTexts(pdf.Content);
        Assert.True(pages.Length >= 2, $"60 lines take more than one page, got {pages.Length}.");
        Assert.All(pages.Where(p => p.Contains("Rida ", StringComparison.Ordinal)), p => Assert.Contains("Kogus", p, StringComparison.Ordinal));
        Assert.Contains("Rida 60", pages[^1], StringComparison.Ordinal);
        Assert.Contains("isCompliant=\"true\"", await containers.ValidateAsync(pdf.Content, "3b"), StringComparison.Ordinal);
    }
}
