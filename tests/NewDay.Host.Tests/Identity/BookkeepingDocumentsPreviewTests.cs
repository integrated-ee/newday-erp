using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Documents;
using NewDay.Modules.Finance;
using static NewDay.Host.Tests.Identity.ReadSurface;
using static NewDay.Host.Tests.McpAgentSession;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// #578 M1 (Villem, #632, option a): the seeded Bookkeeping permission set gains the exact pattern
/// <c>documents.preview</c>, so the accountant (role Accountant = Bookkeeping) previews a posted document with a
/// <c>documents.write</c> token, and the dev MCP agent (allow-list = Bookkeeping without <c>payment-file.*</c>) gains it
/// too and sees <c>preview_document</c>. A template code still needs <c>documents.admin</c>. An existing dev database
/// gains the pattern on the next start by the identity I49 merge (as #481's <c>cost.adjust</c>,
/// <see cref="BookkeepingCostAdjustTests"/>). The shipped distribution on the real host with identity, the PostgreSQL
/// kernel and the render worker; each test has its own database. Needs Docker.
/// </summary>
public sealed class BookkeepingDocumentsPreviewTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Preview = "documents.preview";

    private const string PreviewPath = "/documents/sales-invoice/SI-1/preview";

    private static readonly TenantId Dev = new(DevTenant.TenantId);

    private static readonly Guid Acme = new("00000000-0000-4000-8000-00000000c0c1");

    /// <summary>A PDF renderer whose bytes are derived from the HTML: the same document gives the same bytes on every render.</summary>
    private sealed class HashedPdf : IPdfRenderer
    {
        public Task<RenderedPdf> RenderAsync(RenderedHtml html, CancellationToken cancellationToken = default)
        {
            var random = new Random(BitConverter.ToInt32(SHA256.HashData(Encoding.UTF8.GetBytes(html.Html)), 0));
            var body = new byte[random.Next(1, 16 * 1024)];
            random.NextBytes(body);
            return Task.FromResult(new RenderedPdf([.. "%PDF-1.7\n"u8.ToArray(), .. body], "hashed 1.0"));
        }
    }

    private async Task<IdentityTestHost> StartAsync(string? database = null) =>
        await IdentityTestHost.StartOnDatabaseAsync(
            database ?? await postgres.CreateDatabaseAsync(),
            modules: [.. global::NewDay.Server.Distribution.Modules()],
            settings: ["Documents:PollInterval=00:00:00.200", "Storage:BlobRoot=" + Path.Combine(Path.GetTempPath(), "newday-bk-preview-" + Guid.NewGuid().ToString("N"))],
            services: s => s.AddSingleton<IPdfRenderer>(new HashedPdf()));

    /// <summary>The demo company with its document profile and details, customer Acme and SI-1 posted.</summary>
    private static async Task SeedAsync(IdentityTestHost host)
    {
        var kernel = KernelOf(host);
        await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
        await GivenAsync(
            kernel,
            Demo,
            Customer(Acme, "Acme OÜ", "10000001"),
            new SetCompanyDocumentProfile(Guid.NewGuid(), DocumentLanguages.Et),
            new SetCompanyDetails(Guid.NewGuid(), "Demo OÜ", "12345678", "EE123456780", new PostalAddress("Narva mnt 5", City: "Tallinn")),
            V1Invoice(Acme));
    }

    private static async Task<List<string>> BookkeepingAsync(IdentityTestHost host) =>
        [.. ((await Assert.IsAssignableFrom<IStateStore>(host.App.Services.GetRequiredService<IKernel>()).GetStateAsync(Dev, IdentityStreams.PermissionSet("Bookkeeping"), Ct))?.State as PermissionSetState
            ?? throw new InvalidOperationException("The dev seed must define Bookkeeping.")).Commands];

    private static async Task<List<string>> AgentCommandsAsync(IdentityTestHost host)
    {
        List<string>? commands = null;
        await host.UpdateIdentityAsync(async db =>
        {
            IQueryable<AgentPrincipalRecord> agents = db.AgentPrincipals;
            commands = [.. (await agents.SingleAsync(a => a.Id == DevTenant.McpAgentId, Ct)).Commands];
        });
        return commands ?? throw new InvalidOperationException("The dev seed must register the MCP agent.");
    }

    private static async Task<HttpResponseMessage> PostAsync(IdentityTestHost host, string path, string token, JsonObject body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        return await host.Client.SendAsync(request, Ct);
    }

    /// <summary>Polls the document status until the worker has rendered SI-1, at most 30 s.</summary>
    private static async Task WaitRenderedAsync(IdentityTestHost host, string token)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(30);
        while (true)
        {
            using var response = await GetAsync(host, "/documents/sales-invoice/SI-1", token, DemoId);
            var text = await response.Content.ReadAsStringAsync(Ct);
            if (response.StatusCode == HttpStatusCode.OK && JsonNode.Parse(text) is JsonObject status && (string?)status["status"] == "rendered")
            {
                return;
            }

            Assert.True(DateTimeOffset.UtcNow < until, $"SI-1 was not rendered within 30 s; last answer {(int)response.StatusCode}: {text}");
            await Task.Delay(200, Ct);
        }
    }

    // ---- 1. The seeded set and the dev agent's allow-list ------------------------------------------------------------

    [Fact]
    public async Task The_seeded_bookkeeping_set_and_the_dev_agents_allow_list_have_documents_preview_as_an_exact_pattern()
    {
        await using var host = await StartAsync();
        var bookkeeping = await BookkeepingAsync(host);
        var agent = await AgentCommandsAsync(host);

        Assert.Single(bookkeeping, p => p == Preview);
        // Exact, like its neighbours: no wider pattern brings in documents.* commands (templates are documents.admin).
        Assert.DoesNotContain(bookkeeping, p => p is "documents.*" or "*");
        Assert.Contains(Preview, agent);
        Assert.Equal([.. bookkeeping.Where(p => p != "payment-file.*")], agent);
        Assert.Equal(NewDayScopes.DocumentsWrite, ScopeCatalog.Default.ScopeFor(Preview));
    }

    // ---- 2. The accountant previews over REST; a template code still needs documents.admin --------------------------

    [Fact]
    public async Task The_accountant_with_a_documents_write_token_previews_SI_1_as_PDF_and_a_template_code_needs_documents_admin()
    {
        await using var host = await StartAsync();
        await SeedAsync(host);
        var token = await host.SignInWebAsync(DevTenant.Accountant, $"openid {NewDayScopes.SalesPost} {NewDayScopes.DocumentsWrite} {NewDayScopes.DocumentsAdmin}");

        Assert.Contains(NewDayScopes.SalesPost, token.Scopes); // control: the sign-in grants her scopes
        Assert.Contains(NewDayScopes.DocumentsWrite, token.Scopes);
        Assert.DoesNotContain(NewDayScopes.DocumentsAdmin, token.Scopes);
        var accountant = token.RequireAccessToken();
        await WaitRenderedAsync(host, accountant);

        using (var pdf = await PostAsync(host, PreviewPath, accountant, new JsonObject { ["format"] = "pdf" }))
        {
            var bytes = await pdf.Content.ReadAsByteArrayAsync(Ct);
            Assert.True(pdf.StatusCode == HttpStatusCode.OK, $"The accountant's preview must answer 200; got {(int)pdf.StatusCode}: {Encoding.UTF8.GetString(bytes)}");
            Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
            Assert.StartsWith("%PDF", Encoding.ASCII.GetString(bytes, 0, Math.Min(4, bytes.Length)), StringComparison.Ordinal);
            Assert.True(bytes.Length > 9, "The preview is the rendered document, not only the PDF header.");
        }

        using var templated = await PostAsync(host, PreviewPath, accountant, new JsonObject { ["format"] = "html", ["templateCode"] = "inv-plain" });
        var text = await templated.Content.ReadAsStringAsync(Ct);
        Assert.True(templated.StatusCode == HttpStatusCode.Forbidden, $"A template code without documents.admin must be refused; got {(int)templated.StatusCode}: {text}");
        var error = Obj(Assert.Single(Arr(JsonNode.Parse(text)!["errors"])));
        Assert.Equal((AccessErrorCodes.MissingScope, NewDayScopes.DocumentsAdmin), ((string?)error["code"], (string?)error["rule"]));
    }

    // ---- 3. The accountant's MCP agent sees and calls preview_document ------------------------------------------------

    [Fact]
    public async Task The_accountants_agent_with_documents_write_sees_preview_document_and_gets_the_RESTs_PDF_as_a_resource()
    {
        await using var host = await StartAsync();
        await SeedAsync(host);
        var person = (await host.SignInWebAsync(DevTenant.Accountant, $"openid {NewDayScopes.DocumentsWrite}")).RequireAccessToken();
        var agentToken = await host.SignInMcpAsync(DevTenant.Accountant, $"openid {NewDayScopes.SalesPost} {NewDayScopes.DocumentsWrite}");
        Assert.Contains(NewDayScopes.SalesPost, agentToken.Scopes); // control
        Assert.Contains(NewDayScopes.DocumentsWrite, agentToken.Scopes);
        await WaitRenderedAsync(host, person);
        await using var mcp = await ConnectAsync(host, agentToken.RequireAccessToken(), DemoId);

        var names = await ToolNamesAsync(mcp);
        var result = await CallAsync(mcp, "preview_document", new JsonObject { ["documentType"] = "sales-invoice", ["number"] = "SI-1" });
        using var rest = await PostAsync(host, PreviewPath, person, new JsonObject { ["format"] = "pdf" });
        var bytes = await rest.Content.ReadAsByteArrayAsync(Ct);

        Assert.Contains("preview_document", names);
        Assert.True(rest.StatusCode == HttpStatusCode.OK, $"The accountant's REST preview must answer 200; got {(int)rest.StatusCode}: {Encoding.UTF8.GetString(bytes)}");
        Assert.False(result.IsError == true, "preview_document must answer; got " + Text(result));
        var resource = Obj(Assert.Single(Arr(Wire(result)["content"]).Select(Obj), b => Str(b["type"]) == "resource")["resource"]);
        Assert.Equal("newday:/preview_document/sales-invoice/SI-1", Str(resource["uri"]));
        Assert.Equal("application/pdf", Str(resource["mimeType"]));
        Assert.Equal(bytes, Convert.FromBase64String(Str(resource["blob"]) ?? ""));
    }

    // ---- 4. An existing dev database gains documents.preview on the next start (identity I49) ------------------------

    [Fact]
    public async Task I49_a_dev_database_seeded_without_documents_preview_gains_it_on_restart_and_keeps_its_patterns()
    {
        var database = await postgres.CreateDatabaseAsync();
        List<string> before;
        await using (var first = await StartAsync(database))
        {
            before = [.. (await BookkeepingAsync(first)).Where(p => p != Preview), "tax.*"];
            var context = new CommandContext(Dev, new CompanyId(Guid.Empty), new Actor("test-admin", ActorKind.System));
            var changed = await first.App.Services.GetRequiredService<IKernel>().ExecuteAsync(context, new DefinePermissionSet(Guid.NewGuid(), "Bookkeeping", before), Ct);
            Assert.True(changed.Committed && changed.Succeeded, $"Test setup must redefine Bookkeeping; got {KernelJson.Canonical(changed.Errors)}");
        }

        await using var second = await StartAsync(database);
        Assert.Equal([.. before, Preview], await BookkeepingAsync(second));
        var accountant = await second.SignInWebAsync(DevTenant.Accountant, $"openid {NewDayScopes.DocumentsWrite}");
        Assert.Contains(NewDayScopes.DocumentsWrite, accountant.Scopes);
    }
}
