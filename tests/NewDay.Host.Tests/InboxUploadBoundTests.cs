using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using NewDay.Modules.Documents;
using NewDay.Modules.Documents.Inbox;
using NewDay.Modules.EInvoicing;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// Spec IN45 and IN46 on the real host (needs Docker): an upload of 25 MiB of repeated XML elements and an upload with
/// an entity-expansion DTD both become <c>other</c> items, with every classifying module installed.
/// </summary>
public sealed class InboxUploadBoundTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Lolz =
        """
        <?xml version="1.0"?>
        <!DOCTYPE Invoice [
          <!ENTITY lol "lol">
          <!ENTITY lol1 "&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;">
          <!ENTITY lol2 "&lol1;&lol1;&lol1;&lol1;&lol1;&lol1;&lol1;&lol1;&lol1;&lol1;">
          <!ENTITY lol3 "&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;">
          <!ENTITY lol4 "&lol3;&lol3;&lol3;&lol3;&lol3;&lol3;&lol3;&lol3;&lol3;&lol3;">
          <!ENTITY lol5 "&lol4;&lol4;&lol4;&lol4;&lol4;&lol4;&lol4;&lol4;&lol4;&lol4;">
          <!ENTITY lol6 "&lol5;&lol5;&lol5;&lol5;&lol5;&lol5;&lol5;&lol5;&lol5;&lol5;">
          <!ENTITY lol7 "&lol6;&lol6;&lol6;&lol6;&lol6;&lol6;&lol6;&lol6;&lol6;&lol6;">
          <!ENTITY lol8 "&lol7;&lol7;&lol7;&lol7;&lol7;&lol7;&lol7;&lol7;&lol7;&lol7;">
          <!ENTITY lol9 "&lol8;&lol8;&lol8;&lol8;&lol8;&lol8;&lol8;&lol8;&lol8;&lol8;">
        ]>
        <Invoice xmlns="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2">&lol9;</Invoice>
        """;

    private async Task<(WebApplication App, HttpClient Client, string Token)> StartAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        var builder = NewDayHost.CreateBuilder(
            ["--environment=Testing", $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}", $"--Storage:BlobRoot={Path.Combine(Path.GetTempPath(), "newday-inbox-bound-" + Guid.NewGuid().ToString("N"))}"],
            [new FinanceModule(), new SalesModule(), new PurchasingModule(), new PaymentsModule(), new PurchasePaymentsModule(), new BankModule(), new DocumentsModule(), new InboxModule(), new EInvoicingModule(), new EuLocalizationModule(), new EstonianLocalizationModule()]);
        builder.WebHost.UseTestServer();
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        var client = app.GetTestClient();
        var kernel = Assert.IsType<NewDay.Kernel.Postgres.PostgresKernel>(app.Services.GetService(typeof(NewDay.Kernel.IKernel)));
        await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
        var browser = new TestBrowser(client);
        var request = IdentityTestHost.WebRequest("openid setup.admin inbox.write");
        var outcome = await OAuthFlow.AuthorizeAsync(browser, request, DevTenant.Admin, consent: null);
        var token = (await OAuthFlow.RedeemCodeAsync(client, request, outcome.Code ?? throw new InvalidOperationException("No code: " + outcome))).RequireAccessToken();
        return (app, client, token);
    }

    private static async Task<JsonObject> UploadAsync(HttpClient client, string token, byte[] file, string name)
    {
        using var content = new MultipartFormDataContent();
        var part = new ByteArrayContent(file);
        part.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
        content.Add(part, "file", name);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/files") { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        using var response = await client.SendAsync(request, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode}: {body}");
        return JsonNode.Parse(body)!.AsObject();
    }

    [Fact]
    public async Task IN45_IN46_a_25_MiB_xml_and_an_entity_bomb_upload_as_other_items()
    {
        // [SCENARIO] IN45, IN46 through POST /files
        var (app, client, token) = await StartAsync();
        await using var _ = app;
        using var __ = client;
        var big = new byte[InboxLimits.MaxBytes];
        for (var i = 0; i < big.Length; i += 4)
        {
            "<a/>"u8.CopyTo(big.AsSpan(i));
        }

        var bigItem = await UploadAsync(client, token, big, "big.xml");
        var bomb = await UploadAsync(client, token, Encoding.UTF8.GetBytes(Lolz), "lol.xml");

        Assert.Equal((InboundKinds.Other, (string?)null, InboundMediaTypes.Xml, InboxLimits.MaxBytes), ((string?)bigItem["kind"], (string?)bigItem["format"], (string?)bigItem["mediaType"], (long?)bigItem["length"] ?? -1));
        Assert.Equal((InboundKinds.Other, (string?)null, InboundMediaTypes.Xml), ((string?)bomb["kind"], (string?)bomb["format"], (string?)bomb["mediaType"]));
    }
}
