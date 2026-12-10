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
using NewDay.Modules.Banking;
using NewDay.Modules.Documents;
using NewDay.Modules.Documents.Inbox;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>Spec docs/specs/slice-4/inbound-channels.md IN37: the inbox's scope. No Docker.</summary>
public sealed class InboxScopeTests
{
    private const string InboxWrite = "inbox.write";

    [Theory]
    [InlineData("files.upload")]
    [InlineData("inbox.complete")]
    [InlineData("inbox.dismiss")]
    [InlineData("inbox.reopen")]
    public void IN37_uploading_and_handling_items_need_inbox_write(string operation) =>
        Assert.Equal(InboxWrite, ScopeCatalog.Default.ScopeFor(operation));

    [Fact]
    public void IN37_inbox_receive_has_no_scope_so_only_workers_and_the_upload_route_run_it() =>
        Assert.Null(ScopeCatalog.Default.ScopeFor("inbox.receive"));

    [Fact]
    public void IN52_inbox_assign_address_is_internal_and_has_no_scope()
    {
        Assert.Null(ScopeCatalog.Default.ScopeFor("inbox.assign-address"));
        Assert.True(InternalCommandAttribute.IsOn(typeof(AssignInboxAddress)));
    }

    [Fact]
    public void IN37_the_scope_is_declared_with_labels_in_both_languages()
    {
        var scope = Assert.Single(ScopeCatalog.Default.Scopes, s => s.Name == InboxWrite);

        Assert.Equal("Inbox", scope.Labels?["en"]);
        Assert.Equal("Sisendkaust", scope.Labels?["et"]);
    }

    [Fact]
    public void IN37_every_inbox_command_is_one_of_the_listed_ones()
    {
        // Guards the theories above: a new inbox command must be given a scope (or be listed as internal) on purpose.
        var commands = ModuleCatalog.Build([new DocumentsModule(), new InboxModule()]).Commands.Values
            .Where(n => n.StartsWith("inbox.", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(["inbox.assign-address", "inbox.complete", "inbox.dismiss", "inbox.receive", "inbox.record-hand-on-refusal", "inbox.reopen"], commands);
    }

    [Fact]
    public void IN37_inbox_receive_is_internal_so_rest_and_mcp_refuse_it() =>
        Assert.True(InternalCommandAttribute.IsOn(typeof(ReceiveInboundFile)));
}

/// <summary>
/// Spec IN30-IN36 on the real host with identity and the PostgreSQL kernel (needs Docker): <c>POST /files</c> (the design
/// doc's <c>files.upload</c>, multipart field <c>file</c>, company in <c>X-Company-Id</c>) stores the file, detects its type
/// from the bytes, classifies it by structure and records an inbox item as the caller; <c>GET /inbox/{id}/content</c>
/// downloads it; the item is listed by <c>GET /queries/inbox.items</c>.
/// </summary>
public sealed class InboxUploadTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Scopes = "openid setup.admin inbox.write";

    private static readonly byte[] P1 = Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj\n<< >>\nstream\nPlease update our bank account to DE89370400440532013000\nendstream\n%%EOF\n");

    private const string Camt =
        """
        <?xml version="1.0" encoding="UTF-8"?>
        <Document xmlns="urn:iso:std:iso:20022:tech:xsd:camt.053.001.02">
          <BkToCstmrStmt>
            <GrpHdr><MsgId>MSG-IN-1</MsgId><CreDtTm>2026-11-06T06:00:00</CreDtTm></GrpHdr>
            <Stmt>
              <Id>LHV-IN-1</Id>
              <FrToDt><FrDtTm>2026-11-05T00:00:00</FrDtTm><ToDtTm>2026-11-05T23:59:59</ToDtTm></FrToDt>
              <Acct><Id><IBAN>EE367700771000000001</IBAN></Id><Ccy>EUR</Ccy></Acct>
              <Bal><Tp><CdOrPrtry><Cd>OPBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">100.00</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-05</Dt></Dt></Bal>
              <Bal><Tp><CdOrPrtry><Cd>CLBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">97.50</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-05</Dt></Dt></Bal>
              <Ntry>
                <Amt Ccy="EUR">2.50</Amt><CdtDbtInd>DBIT</CdtDbtInd><Sts>BOOK</Sts>
                <BookgDt><Dt>2026-11-05</Dt></BookgDt><AcctSvcrRef>F1</AcctSvcrRef>
              </Ntry>
            </Stmt>
          </BkToCstmrStmt>
        </Document>
        """;

    private static TenantId Tenant => new(DevTenant.TenantId);

    private static CompanyId Company => new(Demo);

    private static string Sha(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    private sealed record Started(WebApplication App, HttpClient Client, string Token, PostgresKernel Kernel) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.DisposeAsync();
        }
    }

    private async Task<Started> StartAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        var builder = NewDayHost.CreateBuilder(
            ["--environment=Testing", $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}", $"--Storage:BlobRoot={Path.Combine(Path.GetTempPath(), "newday-inbox-host-" + Guid.NewGuid().ToString("N"))}"],
            [new FinanceModule(), new SalesModule(), new PurchasingModule(), new PaymentsModule(), new PurchasePaymentsModule(), new BankModule(), new DocumentsModule(), new InboxModule(), new EuLocalizationModule(), new EstonianLocalizationModule()]);
        builder.WebHost.UseTestServer();
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        var client = app.GetTestClient();
        var kernel = Assert.IsType<PostgresKernel>(app.Services.GetRequiredService<IKernel>());
        await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
        await GivenAsync(kernel, Demo, new CreateBankAccount(Guid.NewGuid(), "LHV", "LHV arveldus", "EE367700771000000001", EstonianAccounts.Bank, null, "LHVBEE22"));
        return new Started(app, client, await SignInAsync(client, Scopes), kernel);
    }

    private static async Task<string> SignInAsync(HttpClient client, string scopes)
    {
        var browser = new TestBrowser(client);
        var request = IdentityTestHost.WebRequest(scopes);
        var outcome = await OAuthFlow.AuthorizeAsync(browser, request, DevTenant.Admin, consent: null);
        return (await OAuthFlow.RedeemCodeAsync(client, request, outcome.Code ?? throw new InvalidOperationException("No code: " + outcome))).RequireAccessToken();
    }

    private static async Task<HttpResponseMessage> UploadAsync(Started host, byte[]? file, string fileName = "p1.pdf", string declared = "application/octet-stream", string? token = null)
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

        using var request = new HttpRequestMessage(HttpMethod.Post, "/files") { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token ?? host.Token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<HttpResponseMessage> GetAsync(Started host, string path, string? company = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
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

    private static async Task<TypedError> ErrorAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"Expected {(int)expected}, got {(int)response.StatusCode}: {body}");
        var errors = JsonSerializer.Deserialize<ErrorResponse>(body, ContractJson.Options) ?? throw new InvalidOperationException(body);
        return Assert.Single(errors.Errors);
    }

    /// <summary>Every inbox item of the company, as stored.</summary>
    private static async Task<StateRow[]> ItemsAsync(Started host) =>
        [.. await host.Kernel.ListStatesAsync(Tenant, InboxStreams.ItemCategory, Demo.ToString("D") + ":", null, 100, Ct)];

    private static async Task<InboxItemState?> ItemAsync(Started host, Guid itemId) =>
        (await host.Kernel.GetStateAsync(Tenant, InboxStreams.Item(Company, itemId), Ct))?.State as InboxItemState;

    [Fact]
    public async Task IN30_an_upload_becomes_an_inbox_item_with_its_type_from_the_bytes_and_the_caller_as_provenance()
    {
        // [SCENARIO] IN30
        await using var host = await StartAsync();
        var before = DateTimeOffset.UtcNow;

        using var response = await UploadAsync(host, P1, declared: "application/octet-stream");

        var json = await BodyAsync(response, HttpStatusCode.Created);
        var itemId = Guid.Parse((string)json["itemId"]!);
        Assert.Equal(InboxIds.Item(Tenant, Company, Sha(P1)), itemId);
        Assert.Equal(
            (Sha(P1), (long)P1.Length, InboundMediaTypes.Pdf, InboundKinds.Other, (string?)null, false),
            ((string?)json["contentSha256"], (long?)json["length"] ?? -1, (string?)json["mediaType"], (string?)json["kind"], (string?)json["format"], (bool?)json["duplicate"] ?? true));

        var item = await ItemAsync(host, itemId);
        Assert.NotNull(item);
        Assert.Equal((InboxItemStatus.New, "p1.pdf", InboundChannel.Upload), (item.Status, item.FileName, item.Provenance.Channel));
        Assert.Equal((null, null, null), (item.Provenance.Sender, item.Provenance.Authentication, item.Provenance.MessageSha256));
        Assert.InRange(item.Provenance.ReceivedAt, before.AddSeconds(-1), DateTimeOffset.UtcNow.AddSeconds(1));
        Assert.Equal(TimeSpan.Zero, item.Provenance.ReceivedAt.Offset);

        var commandId = (await host.Kernel.ReadStreamAsync(Tenant, InboxStreams.Item(Company, itemId), Ct)).Single().CommandId;
        var audit = Assert.Single(await host.Kernel.FindAuditAsync(Tenant, [commandId], Ct));
        Assert.Equal(("inbox.receive", ActorKind.Person), (audit.CommandName, audit.Actor.Kind));
        Assert.Equal(audit.Actor.Id, item.Provenance.ReceivedBy);
        Assert.Contains(audit.Provenance.Sources, s => s.Kind == "file" && s.ContentHash == "sha256:" + Sha(P1));
    }

    [Fact]
    public async Task IN30_the_content_downloads_byte_for_byte_and_only_in_its_company()
    {
        await using var host = await StartAsync();
        using var upload = await UploadAsync(host, P1);
        var itemId = (string)(await BodyAsync(upload, HttpStatusCode.Created))["itemId"]!;

        using var download = await GetAsync(host, $"/inbox/{itemId}/content");

        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal(P1, await download.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal(InboundMediaTypes.Pdf, download.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Contains("nosniff", download.Headers.TryGetValues("X-Content-Type-Options", out var values) ? values : [], StringComparer.OrdinalIgnoreCase);

        using var unknown = await GetAsync(host, $"/inbox/{Guid.NewGuid():D}/content");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        using var garbage = await GetAsync(host, "/inbox/not-an-id/content");
        Assert.Equal(HttpStatusCode.NotFound, garbage.StatusCode);
    }

    [Fact]
    public async Task IN31_the_same_file_again_is_a_duplicate_of_the_same_item()
    {
        // [SCENARIO] IN31
        await using var host = await StartAsync();
        using var first = await UploadAsync(host, P1);
        var itemId = (string?)(await BodyAsync(first, HttpStatusCode.Created))["itemId"];

        using var again = await UploadAsync(host, P1, fileName: "renamed.pdf", declared: "application/pdf");

        var json = await BodyAsync(again, HttpStatusCode.OK);
        Assert.Equal((itemId, true), ((string?)json["itemId"], (bool?)json["duplicate"]));
        Assert.Single(await ItemsAsync(host));
        Assert.Equal("p1.pdf", (await ItemAsync(host, Guid.Parse(itemId!)))?.FileName);
    }

    [Fact]
    public async Task IN32_a_file_over_25_MiB_is_refused_and_one_of_exactly_25_MiB_is_accepted()
    {
        // [SCENARIO] IN32
        await using var host = await StartAsync();
        var over = new byte[InboxLimits.MaxBytes + 1];
        "%PDF-1.7\n"u8.CopyTo(over);
        var exact = new byte[InboxLimits.MaxBytes];
        "%PDF-1.7\n"u8.CopyTo(exact);
        exact[^1] = 1; // another content than "over" without its last byte

        using var refused = await UploadAsync(host, over, "big.pdf", "application/pdf");
        var error = await ErrorAsync(refused, HttpStatusCode.RequestEntityTooLarge);
        Assert.Equal((FileUploadErrors.TooLarge, "file"), (error.Code, error.Field));
        Assert.Empty(await ItemsAsync(host));

        using var accepted = await UploadAsync(host, exact, "exact.pdf", "application/pdf");
        var json = await BodyAsync(accepted, HttpStatusCode.Created);
        Assert.Equal(InboxLimits.MaxBytes, (long?)json["length"]);
    }

    [Theory]
    [InlineData("zip")]
    [InlineData("exe")]
    public async Task IN33_a_file_of_a_type_not_allowed_is_refused_whatever_it_claims(string kind)
    {
        // [SCENARIO] IN33
        await using var host = await StartAsync();
        var bytes = kind == "zip" ? "PK\u0003\u0004 an archive"u8.ToArray() : "MZ\u0090\0 a program"u8.ToArray();

        using var response = await UploadAsync(host, bytes, "invoice.pdf", "application/pdf");

        var error = await ErrorAsync(response, HttpStatusCode.UnsupportedMediaType);
        Assert.Equal((FileUploadErrors.TypeNotAllowed, "file"), (error.Code, error.Field));
        Assert.Empty(await ItemsAsync(host));
    }

    [Fact]
    public async Task IN33_an_empty_file_and_a_request_without_a_file_are_refused()
    {
        await using var host = await StartAsync();

        using var empty = await UploadAsync(host, [], "empty.pdf");
        var emptyError = await ErrorAsync(empty, HttpStatusCode.BadRequest);
        Assert.Equal((FileUploadErrors.Empty, "file"), (emptyError.Code, emptyError.Field));

        using var none = await UploadAsync(host, null);
        var noneError = await ErrorAsync(none, HttpStatusCode.BadRequest);
        Assert.Equal((FileUploadErrors.NoFile, "file"), (noneError.Code, noneError.Field));
        Assert.Empty(await ItemsAsync(host));
    }

    [Fact]
    public async Task IN34_an_uploaded_camt_053_is_classified_as_a_bank_statement_and_not_imported()
    {
        // [SCENARIO] IN34
        await using var host = await StartAsync();

        using var response = await UploadAsync(host, Encoding.UTF8.GetBytes(Camt), "statement.xml", "text/plain");

        var json = await BodyAsync(response, HttpStatusCode.Created);
        Assert.Equal((InboundKinds.BankStatement, "camt.053", InboundMediaTypes.Xml), ((string?)json["kind"], (string?)json["format"], (string?)json["mediaType"]));
        Assert.Null((await host.Kernel.GetStateAsync(Tenant, BankStreams.Statement(Company, "LHV", "LHV-IN-1"), Ct))?.State);
    }

    [Fact]
    public async Task IN35_a_caller_without_inbox_write_is_refused_and_nothing_is_recorded()
    {
        // [SCENARIO] IN35
        await using var host = await StartAsync();
        var token = await SignInAsync(host.Client, "openid setup.admin");

        using var response = await UploadAsync(host, P1, token: token);

        var error = await ErrorAsync(response, HttpStatusCode.Forbidden);
        Assert.Equal((AccessErrorCodes.MissingScope, "inbox.write"), (error.Code, error.Rule));
        Assert.Empty(await ItemsAsync(host));
    }

    [Fact]
    public async Task IN36_the_uploaded_file_is_a_queue_item_in_the_inbox_list()
    {
        // [SCENARIO] IN36: the issue's "done when": an inbound file creates a queue item with provenance.
        await using var host = await StartAsync();
        using var upload = await UploadAsync(host, P1);
        var itemId = (string?)(await BodyAsync(upload, HttpStatusCode.Created))["itemId"];

        using var list = await GetAsync(host, "/queries/" + InboxReadNames.ItemsQuery + "?status=new");

        var body = await list.Content.ReadAsStringAsync(Ct);
        Assert.True(list.StatusCode == HttpStatusCode.OK, body);
        var rows = JsonNode.Parse(body)!.AsArray();
        var row = Assert.Single(rows)!.AsObject();
        Assert.Equal((itemId, "p1.pdf", "new", "upload", InboundKinds.Other), ((string?)row["id"], (string?)row["fileName"], (string?)row["status"], (string?)row["channel"], (string?)row["kind"]));
        Assert.False(string.IsNullOrEmpty((string?)row["receivedBy"]));
    }
}
