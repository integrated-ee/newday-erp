using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
using NewDay.Modules.Documents.Inbox;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>The modules of a company that buys and sells, with documents and the inbox.</summary>
internal static class UploadHost
{
    public static IModule[] Modules() =>
        [new FinanceModule(), new SalesModule(), new PurchasingModule(), new DocumentsModule(), new InboxModule(), new EuLocalizationModule(), new EstonianLocalizationModule()];
}

/// <summary>
/// Spec docs/specs/file-upload.md (#371) FU15 and the route's scope: purchase documents and vendors show attachments; the
/// upload operation needs <c>documents.write</c>. No Docker.
/// </summary>
public sealed class AttachmentUploadMetadataTests
{
    private static JsonObject RecordMeta(string entity)
    {
        var metadata = ContractSet.Generate(ModuleCatalog.Build(UploadHost.Modules())).ToUiMetadata();
        return Assert.IsType<JsonObject>(Assert.IsType<JsonArray>(metadata["records"]).Single(r => (string?)r!["entity"] == entity));
    }

    [Theory]
    [InlineData("vendor")]
    [InlineData("purchase-invoice")]
    [InlineData("purchase-credit-memo")]
    public void FU15_purchase_documents_and_vendors_show_attachments_but_have_no_rendered_document(string entity)
    {
        var record = RecordMeta(entity);

        Assert.True((bool?)record["attachments"], $"{entity} must declare attachments");
        Assert.Null(record["document"]);
    }

    [Theory]
    [InlineData("customer")]
    [InlineData("sales-invoice")]
    [InlineData("sales-credit-memo")]
    public void FU15_records_that_had_attachments_keep_them(string entity) =>
        Assert.True((bool?)RecordMeta(entity)["attachments"]);

    [Fact]
    public void FU7_the_upload_operation_needs_documents_write_like_attachment_add()
    {
        Assert.Equal("attachment.upload", AttachmentUploads.Operation);
        Assert.Equal(NewDayScopes.DocumentsWrite, ScopeCatalog.Default.ScopeFor(AttachmentUploads.Operation));
        Assert.Equal(ScopeCatalog.Default.ScopeFor("attachment.add"), ScopeCatalog.Default.ScopeFor(AttachmentUploads.Operation));
    }
}

/// <summary>
/// Spec docs/specs/file-upload.md (#371) FU1–FU13 and FU16 on the real host with identity and the PostgreSQL kernel
/// (needs Docker): <c>POST /attachments/content</c> stores an upload's bytes in the caller's company after deciding its
/// type from the bytes and cleaning its name; <c>attachment.add</c> links it to a purchase invoice, credit memo or
/// vendor; every download is a sandboxed attachment.
/// </summary>
public sealed class AttachmentUploadEndpointTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Scopes = "openid setup.admin sales.post purchase.post vendor.write documents.write inbox.write";

    private static readonly Guid VendorV = new("00000000-0000-4000-8000-00000000f0f1");

    private static readonly Guid CompanyB = new("0d000000-0000-4000-8000-0000000000b7");

    private static readonly byte[] P1 = Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj\n<< >>\nstream\nInvoice A-1001 from Kontoritarbed OÜ\nendstream\n%%EOF\n");

    private static readonly byte[] G1 = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', .. new byte[17]];

    private static readonly byte[] X1 = Encoding.UTF8.GetBytes(
        """
        <?xml version="1.0" encoding="UTF-8"?>
        <Invoice xmlns="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"><ID>A-1001</ID></Invoice>
        """);

    private static readonly byte[] C1 = Encoding.ASCII.GetBytes("date;amount\n2026-11-05;10.00\n");

    private static readonly byte[] Z1 = [0x50, 0x4B, 0x03, 0x04, 0x14, 0, 0, 0, .. new byte[30]];

    private static readonly byte[] E1 = [(byte)'M', (byte)'Z', 0x90, 0x00, 0x03, .. new byte[59]];

    private static readonly byte[] S1 = Encoding.UTF8.GetBytes("""<svg xmlns="http://www.w3.org/2000/svg"><script>alert(1)</script></svg>""");

    private static readonly byte[] H1 = Encoding.UTF8.GetBytes("<!DOCTYPE html><html><body><script>alert(1)</script></body></html>");

    private static readonly byte[] H2 = Encoding.UTF8.GetBytes("""<html xmlns="http://www.w3.org/1999/xhtml"><body/></html>""");

    private static TenantId Tenant => new(DevTenant.TenantId);

    private static string Sha(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    private sealed record Started(WebApplication App, HttpClient Client, string Token, PostgresKernel Kernel, string InvoiceNo) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.DisposeAsync();
        }
    }

    /// <summary>The host; the demo company with vendor V and V's invoice A-1001 posted; signed in as the admin.</summary>
    private async Task<Started> StartAsync(bool companyB = false)
    {
        var database = await postgres.CreateDatabaseAsync();
        var builder = NewDayHost.CreateBuilder(
            ["--environment=Testing", $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}", $"--Storage:BlobRoot={Path.Combine(Path.GetTempPath(), "newday-upload-host-" + Guid.NewGuid().ToString("N"))}"],
            UploadHost.Modules());
        builder.WebHost.UseTestServer();
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        var client = app.GetTestClient();
        var kernel = Assert.IsType<PostgresKernel>(app.Services.GetRequiredService<IKernel>());
        await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
        await GivenAsync(
            kernel,
            Demo,
            new CreateVendor(Guid.NewGuid(), VendorV, "Kontoritarbed OÜ", EstonianPostingGroups.Domestic, 14, "10000002", "EE100000002", "Pärnu mnt 10, Tallinn", VatTreatment: PartyVatTreatment.Domestic));
        var posted = await kernel.ExecuteAsync(
            Seed(Demo),
            CommandPlan.Of(new PostPurchaseInvoice(Guid.NewGuid(), VendorV, "A-1001", new DateOnly(2026, 11, 3), Nov5, [new PurchaseLine("Paper", 2m, 150.00m, EstonianAccounts.Purchases, EstonianTaxCategories.Standard, null)])),
            Ct);
        Assert.True(posted.Committed && posted.Succeeded, KernelJson.Canonical(posted.Errors));
        var invoiceNo = Assert.Single(posted.Numbers).Value;
        if (companyB)
        {
            await GivenAsync(kernel, CompanyB, CompanyPlan(CompanyB, "Beta OÜ", "87654321"));

            // B's own vendor V (ids are per company): a download needs the record to exist (D43).
            await GivenAsync(
                kernel,
                CompanyB,
                new CreateVendor(Guid.NewGuid(), VendorV, "Kontoritarbed OÜ", EstonianPostingGroups.Domestic, 14, "10000002", "EE100000002", "Pärnu mnt 10, Tallinn", VatTreatment: PartyVatTreatment.Domestic));
        }

        return new Started(app, client, await SignInAsync(client, Scopes), kernel, invoiceNo);
    }

    private static async Task<string> SignInAsync(HttpClient client, string scopes)
    {
        var browser = new TestBrowser(client);
        var request = IdentityTestHost.WebRequest(scopes);
        var outcome = await OAuthFlow.AuthorizeAsync(browser, request, DevTenant.Admin, consent: null);
        return (await OAuthFlow.RedeemCodeAsync(client, request, outcome.Code ?? throw new InvalidOperationException("No code: " + outcome))).RequireAccessToken();
    }

    private static string InvoiceRecord(Started host) => PurchaseStreams.Invoice(new CompanyId(Demo), host.InvoiceNo).ToString();

    private static string VendorRecord(Guid company = default) => PurchaseStreams.Vendor(new CompanyId(company == default ? Demo : company), VendorV).ToString();

    /// <summary>POST /attachments/content with the multipart field <c>file</c> (or none), as the host's admin unless a token is given.</summary>
    private static async Task<HttpResponseMessage> UploadAsync(
        Started host,
        byte[]? file,
        string fileName = "invoice-a-1001.pdf",
        string declared = "application/octet-stream",
        string? token = null,
        string? company = null,
        bool noCompany = false,
        bool anonymous = false)
    {
        using var content = new MultipartFormDataContent();
        if (file is not null)
        {
            var part = new ByteArrayContent(file);
            part.Headers.ContentType = new MediaTypeHeaderValue(declared);
            content.Add(part, "file", fileName);
        }
        else
        {
            content.Add(new StringContent("nothing"), "other");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, AttachmentUploads.Route) { Content = content };
        if (!anonymous)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token ?? host.Token);
        }

        if (!noCompany)
        {
            request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, company ?? DemoId);
        }

        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<HttpResponseMessage> SendAsync(Started host, HttpMethod method, string path, HttpContent? content = null, string? company = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", host.Token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, company ?? DemoId);
        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<JsonObject> BodyAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"Expected {(int)expected}, got {(int)response.StatusCode}: {body}");
        return JsonNode.Parse(body)!.AsObject();
    }

    private static async Task<TypedError> RefusalAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"Expected {(int)expected}, got {(int)response.StatusCode}: {body}");
        var errors = JsonSerializer.Deserialize<ErrorResponse>(body, ContractJson.Options) ?? throw new InvalidOperationException(body);
        return Assert.Single(errors.Errors);
    }

    /// <summary>The route's answer for an upload that must be stored (201, or 200 when the company had the bytes).</summary>
    private static async Task<JsonObject> StoredAsync(Started host, byte[] file, string fileName, HttpStatusCode expected = HttpStatusCode.Created, string? company = null)
    {
        using var response = await UploadAsync(host, file, fileName, company: company);
        return await BodyAsync(response, expected);
    }

    /// <summary>POST /commands/attachment.add with what the route answered; returns the response.</summary>
    private static async Task<HttpResponseMessage> AttachAsync(Started host, string record, JsonObject stored, Guid commandId, string source = "upload", string? mediaType = null, string? fileName = null, string? company = null)
    {
        var body = new JsonObject
        {
            ["commandId"] = commandId,
            ["record"] = record,
            ["sha256"] = (string?)stored["sha256"],
            ["length"] = (long)stored["length"]!,
            ["fileName"] = fileName ?? (string?)stored["fileName"],
            ["mediaType"] = mediaType ?? (string?)stored["mediaType"],
            ["source"] = source,
        };
        using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        return await SendAsync(host, HttpMethod.Post, "/commands/attachment.add", content, company);
    }

    private static async Task AttachedAsync(Started host, string record, JsonObject stored, Guid commandId, string source = "upload", string? mediaType = null, string? fileName = null, string? company = null)
    {
        using var response = await AttachAsync(host, record, stored, commandId, source, mediaType, fileName, company);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"attachment.add must commit; got {(int)response.StatusCode}: {text}");
        Assert.True((bool?)JsonNode.Parse(text)!["committed"], text);
    }

    private static async Task<JsonArray> AttachmentsOfAsync(Started host, string record, string? company = null)
    {
        using var response = await SendAsync(host, HttpMethod.Get, $"/queries/{DocumentReadNames.AttachmentsQuery}?record={Uri.EscapeDataString(record)}", company: company);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"attachment.list: {(int)response.StatusCode} {text}");
        return Assert.IsType<JsonArray>(JsonNode.Parse(text));
    }

    private static async Task<HttpResponseMessage> DownloadAsync(Started host, Guid attachmentId, string? company = null) =>
        await SendAsync(host, HttpMethod.Get, $"/attachments/{attachmentId:D}/content", company: company);

    private static void AssertSandboxedDownload(HttpResponseMessage response, string mediaType, string fileName)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(mediaType, response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        var named = response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"');
        Assert.Equal(fileName, named);
        Assert.Equal("sandbox; default-src 'none'", string.Join(";", response.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
    }

    // --- FU1, FU2: storing ------------------------------------------------------------------------------

    [Fact]
    public async Task FU1_an_upload_is_stored_by_its_bytes_and_links_nothing()
    {
        await using var host = await StartAsync();

        var stored = await StoredAsync(host, P1, "invoice-a-1001.pdf");

        Assert.Equal(Sha(P1), (string?)stored["sha256"]);
        Assert.Equal(P1.Length, (long?)stored["length"]);
        Assert.Equal("application/pdf", (string?)stored["mediaType"]);
        Assert.Equal("invoice-a-1001.pdf", (string?)stored["fileName"]);
        Assert.False((bool?)stored["duplicate"]);

        // Nothing is linked and no inbox item is made: the upload is not POST /files.
        Assert.Empty(await AttachmentsOfAsync(host, InvoiceRecord(host)));
        Assert.Empty(await host.Kernel.ListStatesAsync(Tenant, InboxStreams.ItemCategory, DemoId + ":", null, 100, Ct));
    }

    [Fact]
    public async Task FU2_the_same_bytes_again_are_200_duplicate_with_the_same_hash_and_the_new_name()
    {
        await using var host = await StartAsync();
        await StoredAsync(host, P1, "invoice-a-1001.pdf");

        var again = await StoredAsync(host, P1, "copy.pdf", HttpStatusCode.OK);

        Assert.Equal((Sha(P1), true, "copy.pdf"), ((string?)again["sha256"], (bool?)again["duplicate"], (string?)again["fileName"]));
    }

    // --- FU3, FU4, FU5: limits and types ----------------------------------------------------------------------

    [Fact]
    public async Task FU3_one_byte_over_50_MiB_is_413_too_large_and_exactly_50_MiB_is_stored()
    {
        await using var host = await StartAsync();
        var exactly = new byte[AttachmentUploads.MaxBytes];
        P1.CopyTo(exactly, 0);
        var over = new byte[AttachmentUploads.MaxBytes + 1];
        P1.CopyTo(over, 0);

        using var tooLarge = await UploadAsync(host, over, "big.pdf");
        var error = await RefusalAsync(tooLarge, HttpStatusCode.RequestEntityTooLarge);
        Assert.Equal(("attachment.too-large", "file"), (error.Code, error.Field));

        var stored = await StoredAsync(host, exactly, "exactly.pdf");
        Assert.Equal((Sha(exactly), 52_428_800L), ((string?)stored["sha256"], (long?)stored["length"]));
    }

    public static TheoryData<string, byte[], string, string> Refused => new()
    {
        { "Z1 declared a PDF", Z1, "a.pdf", "application/pdf" },
        { "E1", E1, "setup.exe", "application/octet-stream" },
        { "S1", S1, "a.svg", "image/svg+xml" },
        { "H1", H1, "a.html", "text/html" },
        { "H2", H2, "a.xml", "application/xml" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task FU4_archives_executables_svg_and_html_are_415_type_not_allowed_and_nothing_is_stored(string file, byte[] content, string fileName, string declared)
    {
        await using var host = await StartAsync();

        using var response = await UploadAsync(host, content, fileName, declared);

        var error = await RefusalAsync(response, HttpStatusCode.UnsupportedMediaType);
        Assert.True((error.Code, error.Field) == ("attachment.type-not-allowed", "file"), $"{file}: {error.Code} {error.Field}");

        // Nothing stored: linking the hash commits (the handler cannot see the store), but there is nothing to download.
        var record = InvoiceRecord(host);
        var commandId = Guid.NewGuid();
        await AttachedAsync(host, record, new JsonObject { ["sha256"] = Sha(content), ["length"] = (long)content.Length, ["fileName"] = "x.csv", ["mediaType"] = "text/csv" }, commandId, source: "import");
        using var download = await DownloadAsync(host, commandId);
        Assert.Equal(HttpStatusCode.NotFound, download.StatusCode);
    }

    [Fact]
    public async Task FU4_an_empty_file_is_400_empty_and_no_file_field_is_400_no_file()
    {
        await using var host = await StartAsync();

        using var empty = await UploadAsync(host, [], "empty.pdf");
        using var none = await UploadAsync(host, null);

        var isEmpty = await RefusalAsync(empty, HttpStatusCode.BadRequest);
        Assert.Equal(("attachment.empty", "file"), (isEmpty.Code, isEmpty.Field));
        var noFile = await RefusalAsync(none, HttpStatusCode.BadRequest);
        Assert.Equal(("attachment.no-file", "file"), (noFile.Code, noFile.Field));
    }

    [Theory]
    [InlineData("G1", "scan.png", "image/png")]
    [InlineData("X1", "e-invoice.xml", "application/xml")]
    [InlineData("C1", "rows.csv", "text/csv")]
    public async Task FU5_png_xml_and_csv_are_stored_with_the_type_of_their_bytes(string file, string fileName, string expected)
    {
        await using var host = await StartAsync();
        var content = file switch { "G1" => G1, "X1" => X1, _ => C1 };

        // Declared wrongly on purpose: the declared type is never trusted.
        using var response = await UploadAsync(host, content, fileName, "application/pdf");
        var stored = await BodyAsync(response, HttpStatusCode.Created);

        Assert.Equal((expected, fileName), ((string?)stored["mediaType"], (string?)stored["fileName"]));
    }

    // --- FU6: names --------------------------------------------------------------------------------------

    [Theory]
    [InlineData("../../etc/in\u202Evoice.pdf", "invoice.pdf")]
    [InlineData("C:\\scans\\a.pdf", "a.pdf")]
    [InlineData("report.html", "report.html.pdf")]
    [InlineData("scan", "scan.pdf")]
    public async Task FU6_the_route_answers_the_cleaned_name_with_the_detected_types_extension(string declared, string expected)
    {
        await using var host = await StartAsync();

        var stored = await StoredAsync(host, P1, declared);

        Assert.Equal(expected, (string?)stored["fileName"]);
    }

    // --- FU7: who may upload -----------------------------------------------------------------------------

    [Fact]
    public async Task FU7_without_a_token_401_without_documents_write_403_and_without_a_company_400()
    {
        await using var host = await StartAsync();
        var noDocuments = await SignInAsync(host.Client, "openid setup.admin purchase.post inbox.write");

        using var anonymous = await UploadAsync(host, P1, anonymous: true);
        using var missingScope = await UploadAsync(host, P1, token: noDocuments);
        using var noCompany = await UploadAsync(host, P1, noCompany: true);

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        var scope = await RefusalAsync(missingScope, HttpStatusCode.Forbidden);
        Assert.Equal((AccessErrorCodes.MissingScope, NewDayScopes.DocumentsWrite), (scope.Code, scope.Rule));
        Assert.Equal(AccessErrorCodes.CompanyRequired, (await RefusalAsync(noCompany, HttpStatusCode.BadRequest)).Code);
    }

    // --- FU8: only the caller's company ---------------------------------------------------------------------

    [Fact]
    public async Task FU8_bytes_uploaded_in_company_B_are_stored_for_B_only()
    {
        await using var host = await StartAsync(companyB: true);
        var inB = await StoredAsync(host, G1, "scan.png", company: CompanyB.ToString("D"));

        // Linked in A, the hash names bytes A's store does not have: 404. Linked in B, it downloads.
        var inA = Guid.NewGuid();
        await AttachedAsync(host, InvoiceRecord(host), inB, inA);
        var ofB = Guid.NewGuid();
        await AttachedAsync(host, VendorRecord(CompanyB), inB, ofB, company: CompanyB.ToString("D"));

        using var fromA = await DownloadAsync(host, inA);
        using var fromB = await DownloadAsync(host, ofB, CompanyB.ToString("D"));
        Assert.Equal(HttpStatusCode.NotFound, fromA.StatusCode);
        Assert.Equal(HttpStatusCode.OK, fromB.StatusCode);
        Assert.Equal(G1, await fromB.Content.ReadAsByteArrayAsync(Ct));

        // And the same bytes uploaded in A are new there.
        Assert.False((bool?)(await StoredAsync(host, G1, "scan.png"))["duplicate"]);
    }

    // --- FU10, FU12, FU13, FU16: linking and downloading ------------------------------------------------------

    [Fact]
    public async Task FU10_FU16_an_uploaded_pdf_linked_to_the_purchase_invoice_is_listed_there_only_and_downloads_as_a_sandboxed_attachment()
    {
        await using var host = await StartAsync();
        var stored = await StoredAsync(host, P1, "invoice-a-1001.pdf");
        var attachmentId = Guid.NewGuid();

        await AttachedAsync(host, InvoiceRecord(host), stored, attachmentId);

        var row = Assert.IsType<JsonObject>(Assert.Single(await AttachmentsOfAsync(host, InvoiceRecord(host))));
        Assert.Equal((attachmentId.ToString("D"), "invoice-a-1001.pdf", "application/pdf", "upload", Sha(P1)), ((string?)row["id"], (string?)row["fileName"], (string?)row["mediaType"], (string?)row["source"], (string?)row["sha256"]));
        Assert.Empty(await AttachmentsOfAsync(host, VendorRecord()));

        using var download = await DownloadAsync(host, attachmentId);
        AssertSandboxedDownload(download, "application/pdf", "invoice-a-1001.pdf");
        Assert.Equal(P1, await download.Content.ReadAsByteArrayAsync(Ct));
    }

    [Fact]
    public async Task FU12_png_xml_and_csv_download_with_their_type_and_an_html_media_type_as_octet_stream_all_as_sandboxed_attachments()
    {
        await using var host = await StartAsync();
        var record = InvoiceRecord(host);
        var png = Guid.NewGuid();
        var xml = Guid.NewGuid();
        var csv = Guid.NewGuid();
        var html = Guid.NewGuid();
        var c1 = await StoredAsync(host, C1, "rows.csv");
        await AttachedAsync(host, record, await StoredAsync(host, G1, "scan.png"), png);
        await AttachedAsync(host, record, await StoredAsync(host, X1, "e-invoice.xml"), xml);
        await AttachedAsync(host, record, c1, csv);

        // An older import may carry any media type; it is never served as HTML.
        await AttachedAsync(host, VendorRecord(), c1, html, source: "import", mediaType: "text/html", fileName: "x.html");

        using (var response = await DownloadAsync(host, png))
        {
            AssertSandboxedDownload(response, "image/png", "scan.png");
        }

        using (var response = await DownloadAsync(host, xml))
        {
            AssertSandboxedDownload(response, "application/xml", "e-invoice.xml");
        }

        using (var response = await DownloadAsync(host, csv))
        {
            AssertSandboxedDownload(response, "text/csv", "rows.csv");
        }

        using (var response = await DownloadAsync(host, html))
        {
            AssertSandboxedDownload(response, "application/octet-stream", "x.html");
        }
    }

    [Fact]
    public async Task FU11_over_rest_an_upload_linked_as_text_html_is_refused_media_type_not_allowed()
    {
        await using var host = await StartAsync();
        var stored = await StoredAsync(host, C1, "rows.csv");

        using var response = await AttachAsync(host, InvoiceRecord(host), stored, Guid.NewGuid(), mediaType: "text/html", fileName: "x.html");

        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{(int)response.StatusCode}: {text}");
        var error = Assert.Single(Assert.IsType<JsonArray>(JsonNode.Parse(text)!["errors"]));
        Assert.Equal(("attachment.media-type-not-allowed", "mediaType"), ((string?)error!["code"], (string?)error["field"]));
        Assert.Empty(await AttachmentsOfAsync(host, InvoiceRecord(host)));
    }

    [Fact]
    public async Task FU13_removing_an_uploaded_attachment_unlinks_it()
    {
        await using var host = await StartAsync();
        var stored = await StoredAsync(host, P1, "invoice-a-1001.pdf");
        var attachmentId = Guid.NewGuid();
        await AttachedAsync(host, InvoiceRecord(host), stored, attachmentId);
        var body = new JsonObject { ["commandId"] = Guid.NewGuid(), ["record"] = InvoiceRecord(host), ["attachmentId"] = attachmentId, ["reason"] = "wrong file" };
        using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

        using var removed = await SendAsync(host, HttpMethod.Post, "/commands/attachment.remove", content);

        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Empty(await AttachmentsOfAsync(host, InvoiceRecord(host)));

        // The bytes stay: uploading them again is a duplicate of the company's store.
        Assert.True((bool?)(await StoredAsync(host, P1, "again.pdf", HttpStatusCode.OK))["duplicate"]);
    }
}
