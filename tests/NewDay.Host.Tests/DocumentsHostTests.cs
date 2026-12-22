using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Documents;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using NewDay.Platform;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>The modules of a sales company with documents.</summary>
internal static class DocumentsHost
{
    public static IModule[] Modules() =>
        [new FinanceModule(), new SalesModule(), new DocumentsModule(), new EuLocalizationModule(), new EstonianLocalizationModule()];

    public static CancellationToken Ct => TestContext.Current.CancellationToken;
}

/// <summary>Spec D45: the documents commands' scopes; the two record commands have none. No Docker.</summary>
public sealed class DocumentsCommandScopeTests
{
    [Theory]
    [InlineData("documents.define-template", NewDayScopes.DocumentsAdmin)]
    [InlineData("documents.activate-template-version", NewDayScopes.DocumentsAdmin)]
    [InlineData("documents.set-template-for-party", NewDayScopes.DocumentsAdmin)]
    [InlineData("documents.set-company-profile", NewDayScopes.DocumentsAdmin)]
    [InlineData("documents.clear-company-logo", NewDayScopes.DocumentsAdmin)]
    [InlineData("documents.upload-logo", NewDayScopes.DocumentsAdmin)] // the route operation of POST /documents/logo (#503)
    [InlineData("documents.request-render", NewDayScopes.DocumentsWrite)]
    [InlineData("attachment.add", NewDayScopes.DocumentsWrite)]
    [InlineData("attachment.remove", NewDayScopes.DocumentsWrite)]
    public void D45_each_documents_command_has_its_scope(string command, string scope) =>
        Assert.Equal(scope, ScopeCatalog.Default.ScopeFor(command));

    [Theory]
    [InlineData("documents.record-rendering")]
    [InlineData("documents.record-render-failure")]
    [InlineData("documents.set-company-logo")] // only POST /documents/logo runs it (#503)
    public void D45_the_record_commands_have_no_scope_so_only_the_worker_runs_them(string command) =>
        Assert.Null(ScopeCatalog.Default.ScopeFor(command));

    [Fact]
    public void D45_every_documents_command_is_one_of_the_listed_ones()
    {
        // Guards the theories above: a new documents command must be given a scope (or be listed as internal) on purpose.
        var commands = ModuleCatalog.Build(DocumentsHost.Modules()).Commands.Values
            .Where(n => n.StartsWith("documents.", StringComparison.Ordinal) || n.StartsWith("attachment.", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            ["attachment.add", "attachment.remove", "documents.activate-template-version", "documents.clear-company-logo", "documents.define-template", "documents.record-render-failure", "documents.record-rendering", "documents.request-render", "documents.set-company-logo", "documents.set-company-profile", "documents.set-template-for-party"],
            commands);
    }

    [Fact]
    public void D45_the_scopes_are_declared_in_the_catalog()
    {
        Assert.Contains(ScopeCatalog.Default.Scopes, s => s.Name == NewDayScopes.DocumentsAdmin);
        Assert.Contains(ScopeCatalog.Default.Scopes, s => s.Name == NewDayScopes.DocumentsWrite);
    }
}

/// <summary>Spec D33: the blob store is chosen by configuration; nothing needs Azure. No Docker.</summary>
public sealed class StorageConfigurationTests
{
    private static ServiceProvider Services(params string[] args)
    {
        var builder = NewDayHost.CreateBuilder(["--environment=Testing", .. args], DocumentsHost.Modules());
        return builder.Services.BuildServiceProvider();
    }

    [Fact]
    public void D33_without_a_provider_the_local_folder_store_is_used() =>
        Assert.IsType<LocalFolderBlobStore>(Services().GetRequiredService<IBlobStore>());

    [Fact]
    public void D33_provider_local_is_the_local_folder_store() =>
        Assert.IsType<LocalFolderBlobStore>(Services("--Storage:Provider=Local").GetRequiredService<IBlobStore>());

    [Fact]
    public void D33_an_unknown_provider_stops_start_up_naming_the_setting()
    {
        var error = Assert.ThrowsAny<Exception>(() => Services("--Storage:Provider=Nope").GetRequiredService<IBlobStore>());

        Assert.Contains("Storage:Provider", error.Message, StringComparison.Ordinal);
        Assert.Contains("Nope", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void D33_the_content_store_sits_on_the_configured_blob_store()
    {
        var services = Services();

        Assert.NotNull(services.GetService<ContentStore>());
    }

    [Fact]
    public void D33_with_a_gotenberg_url_the_renderer_is_gotenberg_and_without_one_there_is_none()
    {
        Assert.IsType<GotenbergPdfRenderer>(Services("--Gotenberg:Url=http://localhost:3999").GetRequiredService<IPdfRenderer>());
        Assert.Null(Services().GetService<IPdfRenderer>());
    }
}

/// <summary>Spec D46 (metadata): the invoice and credit memo records name their document type and show attachments; so does the customer.</summary>
public sealed class DocumentsRecordMetadataTests
{
    private static JsonObject RecordMeta(string entity)
    {
        var metadata = ContractSet.Generate(ModuleCatalog.Build(DocumentsHost.Modules())).ToUiMetadata();
        return Assert.IsType<JsonObject>(Assert.IsType<JsonArray>(metadata["records"]).Single(r => (string?)r!["entity"] == entity));
    }

    [Theory]
    [InlineData("sales-invoice", "sales-invoice")]
    [InlineData("sales-credit-memo", "sales-credit-memo")]
    public void D46_document_records_name_their_document_type_and_show_attachments(string entity, string documentType)
    {
        var record = RecordMeta(entity);

        Assert.Equal(documentType, (string?)record["document"]);
        Assert.True((bool?)record["attachments"]);
    }

    [Fact]
    public void D49_the_customer_shows_attachments_but_is_not_a_document()
    {
        var record = RecordMeta("customer");

        Assert.True((bool?)record["attachments"]);
        Assert.Null(record["document"]);
    }

    [Fact]
    public void D49_the_attachments_query_is_in_the_metadata_with_its_record_filter()
    {
        var metadata = ContractSet.Generate(ModuleCatalog.Build(DocumentsHost.Modules())).ToUiMetadata();
        var query = Assert.IsType<JsonArray>(metadata["queries"]).Single(q => (string?)q!["name"] == DocumentReadNames.AttachmentsQuery)!;

        Assert.Contains("record", Assert.IsType<JsonArray>(query["filters"]).Select(f => (string?)f), StringComparer.Ordinal);
    }
}

/// <summary>
/// Spec D20 on the real host, D27 (REST), D42–D44: the hosted render worker, document status, content download and
/// preview, with the PostgreSQL kernel and the token service. The PDF renderer is a fake. Needs Docker.
/// </summary>
public sealed class DocumentsEndpointTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AdminScopes = "openid customer.write sales.post setup.admin documents.admin documents.write";

    private sealed class FakePdf : IPdfRenderer
    {
        public int Calls;

        public Task<RenderedPdf> RenderAsync(RenderedHtml html, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(new RenderedPdf(Encoding.ASCII.GetBytes("%PDF-1.7 " + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(html.Html)))), "fake 1.0"));
        }
    }

    private sealed record Started(WebApplication App, HttpClient Client, string Token, FakePdf Pdf) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.DisposeAsync();
        }
    }

    /// <summary>The host with documents, a fake renderer and the demo company with SI-1 (and SC-1 when asked) posted; signed in as admin.</summary>
    private async Task<Started> StartAsync(bool renderer = true, bool creditMemo = false, IPdfRenderer? custom = null, int secondInvoices = 0)
    {
        var database = await postgres.CreateDatabaseAsync();
        var builder = NewDayHost.CreateBuilder(
            ["--environment=Testing", $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}", "--Documents:PollInterval=00:00:00.200", "--Documents:MaxAttempts=2", $"--Storage:BlobRoot={Path.Combine(Path.GetTempPath(), "newday-doc-host-" + Guid.NewGuid().ToString("N"))}"],
            DocumentsHost.Modules());
        builder.WebHost.UseTestServer();
        var pdf = new FakePdf();
        if (custom is not null)
        {
            builder.Services.AddSingleton(custom);
        }
        else if (renderer)
        {
            builder.Services.AddSingleton<IPdfRenderer>(pdf);
        }

        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(DocumentsHost.Ct);
        var client = app.GetTestClient();
        var kernel = Assert.IsType<PostgresKernel>(app.Services.GetRequiredService<IKernel>());
        await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
        await GivenAsync(
            kernel,
            Demo,
            Customer(SeededReadHost.AcmeId, "Acme OÜ", "10000001"),
            new SetCompanyDocumentProfile(Guid.NewGuid(), DocumentLanguages.Et),
            new SetCompanyDetails(Guid.NewGuid(), "Demo OÜ", "12345678", "EE123456780", new PostalAddress("Narva mnt 5", City: "Tallinn")), // #282
            V1Invoice(SeededReadHost.AcmeId));
        for (var i = 0; i < secondInvoices; i++)
        {
            await GivenAsync(kernel, Demo, V1Invoice(SeededReadHost.AcmeId));
        }

        if (creditMemo)
        {
            await GivenAsync(kernel, Demo, new PostSalesCreditMemo(Guid.NewGuid(), "SI-1", new DateOnly(2026, 11, 6)));
        }

        var token = await SignInAsync(client);
        return new Started(app, client, token, pdf);
    }

    private static async Task<string> SignInAsync(HttpClient client, string scopes = AdminScopes)
    {
        var browser = new TestBrowser(client);
        var request = IdentityTestHost.WebRequest(scopes);
        var outcome = await OAuthFlow.AuthorizeAsync(browser, request, DevTenant.Admin, consent: null);
        var token = await OAuthFlow.RedeemCodeAsync(client, request, outcome.Code ?? throw new InvalidOperationException("No code: " + outcome));
        return token.RequireAccessToken();
    }

    private static async Task<HttpResponseMessage> SendAsync(Started host, HttpMethod method, string path, string? token, string? company = null, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, company ?? DemoId);
        return await host.Client.SendAsync(request, DocumentsHost.Ct);
    }

    /// <summary>Polls the document's status until it is rendered (the hosted worker runs after commit), at most 30 s.</summary>
    private static async Task<JsonObject> RenderedAsync(Started host, string type, string number)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(30);
        while (true)
        {
            using var response = await SendAsync(host, HttpMethod.Get, $"/documents/{type}/{Uri.EscapeDataString(number)}", host.Token);
            var body = await response.Content.ReadAsStringAsync(DocumentsHost.Ct);
            if (response.StatusCode == HttpStatusCode.OK && JsonNode.Parse(body) is JsonObject status && (string?)status["status"] == "rendered")
            {
                return status;
            }

            Assert.True(DateTimeOffset.UtcNow < until, $"{type} {number} was not rendered within 30 s; last answer {(int)response.StatusCode}: {body}");
            await Task.Delay(200, DocumentsHost.Ct);
        }
    }

    [Fact]
    public async Task D20_D42_the_hosted_worker_renders_a_posted_invoice_and_its_status_says_so()
    {
        await using var host = await StartAsync();

        var status = await RenderedAsync(host, DocumentTypes.SalesInvoice, "SI-1");

        Assert.Equal("SI-1.pdf", (string?)status["fileName"]);
        Assert.Matches("^[0-9a-f]{64}$", (string?)status["sha256"] ?? "");
        Assert.True(Guid.TryParse((string?)status["attachmentId"], out _));
        var template = Assert.IsType<JsonObject>(status["template"]);
        Assert.Equal((EstonianDocumentTemplates.SalesInvoiceEt, "et"), ((string?)template["code"], (string?)template["language"]));
        Assert.NotNull(status["renderedAt"]);
        Assert.Equal(1, (int?)status["version"]);
        Assert.Matches("^[0-9a-f]{64}$", (string?)status["htmlSha256"] ?? "");
        var only = Assert.Single(Assert.IsType<JsonArray>(status["versions"]));
        Assert.Equal(((string?)status["attachmentId"], 1), ((string?)only!["attachmentId"], (int?)only["version"]));
        Assert.Equal(1, host.Pdf.Calls);
    }

    [Fact]
    public async Task D42a_a_render_request_with_a_reason_adds_version_2_and_version_1_stays_downloadable()
    {
        await using var host = await StartAsync();
        var v1 = await RenderedAsync(host, DocumentTypes.SalesInvoice, "SI-1");
        var request = new JsonObject { ["commandId"] = Guid.NewGuid(), ["documentType"] = "sales-invoice", ["documentNo"] = "SI-1", ["reason"] = "Customer asked for a copy" };
        using var content = new StringContent(request.ToJsonString(), Encoding.UTF8, "application/json");

        using var response = await SendAsync(host, HttpMethod.Post, "/commands/documents.request-render", host.Token, content: content);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        JsonObject? v2 = null;
        for (var i = 0; i < 150 && (int?)v2?["version"] != 2; i++)
        {
            await Task.Delay(200, DocumentsHost.Ct);
            v2 = await RenderedAsync(host, DocumentTypes.SalesInvoice, "SI-1");
        }

        Assert.Equal(2, (int?)v2!["version"]);
        Assert.Equal("Customer asked for a copy", (string?)v2["reason"]);
        Assert.Equal((string?)v1["htmlSha256"], (string?)v2["htmlSha256"]);
        var versions = Assert.IsType<JsonArray>(v2["versions"]);
        Assert.Equal([1, 2], versions.Select(v => (int)v!["version"]!).ToArray());
        using var old = await SendAsync(host, HttpMethod.Get, $"/attachments/{(string?)versions[0]!["attachmentId"]}/content", host.Token);
        Assert.Equal(HttpStatusCode.OK, old.StatusCode);
        Assert.Equal((string?)v1["sha256"], Convert.ToHexStringLower(SHA256.HashData(await old.Content.ReadAsByteArrayAsync(DocumentsHost.Ct))));
    }

    [Fact]
    public async Task D43_the_content_route_returns_the_stored_bytes_with_type_and_file_name()
    {
        await using var host = await StartAsync();
        var status = await RenderedAsync(host, DocumentTypes.SalesInvoice, "SI-1");

        using var response = await SendAsync(host, HttpMethod.Get, $"/attachments/{(string?)status["attachmentId"]}/content", host.Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("SI-1.pdf", response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        var bytes = await response.Content.ReadAsByteArrayAsync(DocumentsHost.Ct);
        Assert.Equal((string?)status["sha256"], Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    [Fact]
    public async Task D43_without_a_token_401_and_from_another_company_404()
    {
        await using var host = await StartAsync();
        var status = await RenderedAsync(host, DocumentTypes.SalesInvoice, "SI-1");
        var path = $"/attachments/{(string?)status["attachmentId"]}/content";

        using var anonymous = await SendAsync(host, HttpMethod.Get, path, null);
        using var otherCompany = await SendAsync(host, HttpMethod.Get, path, host.Token, SeededReadHost.Aurora.ToString("D"));
        using var unknown = await SendAsync(host, HttpMethod.Get, $"/attachments/{Guid.NewGuid():D}/content", host.Token);

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, otherCompany.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task D42_a_document_that_is_not_posted_is_404_and_without_a_renderer_a_posted_one_stays_pending()
    {
        await using var host = await StartAsync(renderer: false);

        using var missing = await SendAsync(host, HttpMethod.Get, "/documents/sales-invoice/SI-404", host.Token);
        using var pending = await SendAsync(host, HttpMethod.Get, "/documents/sales-invoice/SI-1", host.Token);

        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(HttpStatusCode.OK, pending.StatusCode);
        Assert.Equal("pending", (string?)JsonNode.Parse(await pending.Content.ReadAsStringAsync(DocumentsHost.Ct))!["status"]);
    }

    [Fact]
    public async Task D42_a_credit_memo_is_rendered_too()
    {
        await using var host = await StartAsync(creditMemo: true);

        var status = await RenderedAsync(host, DocumentTypes.SalesCreditMemo, "SC-1");

        Assert.Equal("SC-1.pdf", (string?)status["fileName"]);
    }

    [Fact]
    public async Task D44_an_html_preview_carries_the_draft_watermark_and_stores_nothing()
    {
        await using var host = await StartAsync(renderer: false);
        using var body = new StringContent("{\"format\":\"html\"}", Encoding.UTF8, "application/json");

        using var response = await SendAsync(host, HttpMethod.Post, "/documents/sales-invoice/SI-1/preview", host.Token, content: body);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        var html = await response.Content.ReadAsStringAsync(DocumentsHost.Ct);
        Assert.Contains("MUSTAND", WebUtility.HtmlDecode(html), StringComparison.Ordinal);
        using var status = await SendAsync(host, HttpMethod.Get, "/documents/sales-invoice/SI-1", host.Token);
        Assert.Equal("pending", (string?)JsonNode.Parse(await status.Content.ReadAsStringAsync(DocumentsHost.Ct))!["status"]);
    }

    [Fact]
    public async Task D44_a_pdf_preview_without_a_renderer_is_503_renderer_unavailable()
    {
        await using var host = await StartAsync(renderer: false);
        using var body = new StringContent("{\"format\":\"pdf\"}", Encoding.UTF8, "application/json");

        using var response = await SendAsync(host, HttpMethod.Post, "/documents/sales-invoice/SI-1/preview", host.Token, content: body);

        var error = await ErrorAsync(response, HttpStatusCode.ServiceUnavailable);
        Assert.Equal(DocumentErrors.RendererUnavailable, error.Code);
    }

    [Fact]
    public async Task D27_the_record_commands_are_refused_over_rest_even_for_an_admin()
    {
        await using var host = await StartAsync(renderer: false);
        var payload = new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["documentType"] = "sales-invoice",
            ["documentNo"] = "SI-1",
            ["template"] = new JsonObject { ["source"] = "System", ["code"] = "x", ["version"] = 1, ["language"] = "en" },
            ["contractVersion"] = "1.0.0",
            ["rendererVersion"] = "forged",
            ["sha256"] = new string('a', 64),
            ["length"] = 10,
            ["renderedAt"] = "2026-11-05T10:00:00Z",
            ["htmlSha256"] = new string('b', 64),
        };
        var failure = new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["documentType"] = "sales-invoice",
            ["documentNo"] = "SI-1",
            ["code"] = "template.limit-exceeded",
            ["message"] = "forged",
            ["fromPosting"] = true,
        };

        // Spec slice-4/internal-commands IC4 (#280): both record commands are internal, refused as such on commit and
        // simulate (was auth.unknown-command while they were merely unscoped).
        foreach (var (name, body) in new[] { ("documents.record-rendering", payload), ("documents.record-render-failure", failure) })
        {
            foreach (var path in new[] { "/commands/" + name, "/commands/" + name + "/simulate" })
            {
                using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
                using var response = await SendAsync(host, HttpMethod.Post, path, host.Token, content: content);

                var error = await ErrorAsync(response, HttpStatusCode.Forbidden);
                Assert.Equal((AccessErrorCodes.InternalCommand, "internal-command"), (error.Code, error.Rule));
            }
        }

        // Nothing was recorded: SI-1 is still waiting for the worker (there is no renderer).
        using var status = await SendAsync(host, HttpMethod.Get, "/documents/sales-invoice/SI-1", host.Token);
        Assert.Equal("pending", (string?)JsonNode.Parse(await status.Content.ReadAsStringAsync(DocumentsHost.Ct))!["status"]);
    }

    // --- Review of PR #260 -----------------------------------------------------------------------------

    /// <summary>Refuses (HTTP 400 from Gotenberg) the PDF of SI-1, renders the others.</summary>
    private sealed class RefusesSi1 : IPdfRenderer
    {
        public Task<RenderedPdf> RenderAsync(RenderedHtml html, CancellationToken cancellationToken = default) =>
            html.Html.Contains("<div class=\"number\">SI-1</div>", StringComparison.Ordinal)
                ? throw new PdfRendererUnavailableException("Gotenberg answered 400.") { IsConnectionFailure = false, StatusCode = 400 }
                : Task.FromResult(new RenderedPdf(Encoding.ASCII.GetBytes("%PDF-1.7 " + Guid.NewGuid()), "fake 1.0"));
    }

    [Fact]
    public async Task B3_a_document_the_renderer_keeps_refusing_is_recorded_as_failed_and_the_next_one_still_renders()
    {
        await using var host = await StartAsync(custom: new RefusesSi1(), secondInvoices: 1);

        var si2 = await RenderedAsync(host, DocumentTypes.SalesInvoice, "SI-2");
        var until = DateTimeOffset.UtcNow.AddSeconds(30);
        JsonObject? si1 = null;
        while (DateTimeOffset.UtcNow < until && (string?)si1?["status"] != "failed")
        {
            using var response = await SendAsync(host, HttpMethod.Get, "/documents/sales-invoice/SI-1", host.Token);
            si1 = JsonNode.Parse(await response.Content.ReadAsStringAsync(DocumentsHost.Ct)) as JsonObject;
            await Task.Delay(200, DocumentsHost.Ct);
        }

        Assert.Equal("SI-2.pdf", (string?)si2["fileName"]);
        Assert.Equal("failed", (string?)si1!["status"]);
        Assert.Equal(DocumentErrors.RendererRejected, (string?)si1["error"]!["code"]);
    }

    [Fact]
    public async Task M2_a_preview_needs_documents_write_and_with_a_template_documents_admin()
    {
        await using var host = await StartAsync(renderer: false);
        var readOnly = await SignInAsync(host.Client, "openid customer.write sales.post setup.admin");
        var writer = await SignInAsync(host.Client, "openid customer.write sales.post setup.admin documents.write");

        using var plain = new StringContent("{\"format\":\"html\"}", Encoding.UTF8, "application/json");
        using var refused = await SendAsync(host, HttpMethod.Post, "/documents/sales-invoice/SI-1/preview", readOnly, content: plain);
        var error = await ErrorAsync(refused, HttpStatusCode.Forbidden);
        Assert.Equal((AccessErrorCodes.MissingScope, NewDayScopes.DocumentsWrite), (error.Code, error.Rule));

        using var withTemplate = new StringContent("{\"format\":\"html\",\"templateCode\":\"inv-plain\"}", Encoding.UTF8, "application/json");
        using var refusedTemplate = await SendAsync(host, HttpMethod.Post, "/documents/sales-invoice/SI-1/preview", writer, content: withTemplate);
        Assert.Equal(NewDayScopes.DocumentsAdmin, (await ErrorAsync(refusedTemplate, HttpStatusCode.Forbidden)).Rule);

        using var again = new StringContent("{\"format\":\"html\"}", Encoding.UTF8, "application/json");
        using var allowed = await SendAsync(host, HttpMethod.Post, "/documents/sales-invoice/SI-1/preview", writer, content: again);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }

    [Fact]
    public async Task M2_an_html_preview_is_a_sandboxed_download_never_sniffed()
    {
        await using var host = await StartAsync(renderer: false);
        using var body = new StringContent("{\"format\":\"html\"}", Encoding.UTF8, "application/json");

        using var response = await SendAsync(host, HttpMethod.Post, "/documents/sales-invoice/SI-1/preview", host.Token, content: body);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("sandbox; default-src 'none'", string.Join(";", response.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
    }

    [Fact]
    public async Task Minor1_an_attachment_download_is_sandboxed_and_never_sniffed()
    {
        await using var host = await StartAsync();
        var status = await RenderedAsync(host, DocumentTypes.SalesInvoice, "SI-1");

        using var response = await SendAsync(host, HttpMethod.Get, $"/attachments/{(string?)status["attachmentId"]}/content", host.Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("sandbox; default-src 'none'", string.Join(";", response.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
    }
}

/// <summary>Second review of PR #260, minor 7: a download's file name survives any character. No Docker.</summary>
public sealed class DocumentsDispositionTests
{
    [Theory]
    [InlineData("ARVE-Ü1.html")]
    [InlineData("SI-1 (2).pdf")]
    [InlineData("a\"b;c.pdf")]
    public void The_file_name_of_a_download_round_trips_through_the_header(string fileName)
    {
        var header = Microsoft.Net.Http.Headers.ContentDispositionHeaderValue.Parse(NewDay.Host.Documents.DocumentsHosting.AttachmentDisposition(fileName));

        Assert.Equal("attachment", header.DispositionType.Value);
        Assert.Equal(fileName, header.FileNameStar.HasValue ? header.FileNameStar.Value : header.FileName.Value?.Trim('"'));
    }
}
