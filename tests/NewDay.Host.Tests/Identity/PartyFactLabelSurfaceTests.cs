using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec <c>docs/specs/party-snapshot.md</c> S22 (#636) on the surfaces: explaining SI-1's receivables line and
/// PI-1's payables line over REST <c>POST /explain</c> and over the MCP <c>explain</c> tool labels every
/// <c>party.*</c> fact with the messages catalogue's text (<c>messages.facts</c> of the UI metadata the same host
/// serves), the same on both surfaces. Real host with identity on the PostgreSQL kernel. Needs Docker.
/// </summary>
public sealed class PartyFactLabelSurfaceTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Scopes = "openid customer.write sales.post vendor.write purchase.post";

    private static readonly Guid CustomerC = new("00000000-0000-4000-8000-00000000c6c1");

    private static readonly Guid VendorV = new("00000000-0000-4000-8000-00000000f6f1");

    private static readonly CommandContext Seed = new(
        new TenantId(DevTenant.TenantId),
        new CompanyId(DevTenant.DemoCompanyId),
        new Actor("seed", ActorKind.System));

    private static readonly (string Code, string En)[] S22 =
    [
        (PartySnapshotFacts.Name, "Party name"),
        (PartySnapshotFacts.RegistrationNumber, "Party registration number"),
        (PartySnapshotFacts.VatNumber, "Party VAT number"),
        (PartySnapshotFacts.Address, "Party address"),
        (PartySnapshotFacts.Version, "Party record version"),
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("SI-1", EstonianAccounts.Receivables)]
    [InlineData("PI-1", EstonianAccounts.Payables)]
    public async Task Explaining_the_party_line_over_REST_and_MCP_labels_the_party_facts_with_the_catalogue_text(string documentNo, string account)
    {
        // [SCENARIO] S22: SI-1 (S13) and PI-1 (S19) posted; explain each document over both surfaces.
        var host = await StartSeededAsync();
        await using (host)
        {
            var target = new JsonObject { ["kind"] = "document", ["documentNo"] = documentNo };
            var rest = await ExplainOverRestAsync(host, target);
            await using var mcp = await ConnectAgentAsync(host);
            var overMcp = await ExplainOverMcpAsync(mcp, (JsonObject)target.DeepClone());
            var catalogue = await CatalogueAsync(host);

            var restLabels = PartyLabels(rest, account);
            var mcpLabels = PartyLabels(overMcp, account);

            Assert.Equal(S22, restLabels);
            Assert.Equal(S22, mcpLabels);
            Assert.Equal(S22, restLabels.Select(f => (f.Code, (string)catalogue[f.Code]?["label"]?["en"]!)).ToArray());
        }
    }

    /// <summary>The (code, label) of the <c>party.*</c> facts of the single line on <paramref name="account"/>, in order.</summary>
    private static (string Code, string Label)[] PartyLabels(JsonObject explanation, string account)
    {
        var entry = Obj(Assert.Single(Arr(explanation["entries"])));
        var line = Obj(Assert.Single(Arr(entry["lines"]), l => Str(Obj(l)["account"]) == account));
        return [.. Arr(line["facts"]).Select(Obj).Where(f => Str(f["code"]).StartsWith("party.", StringComparison.Ordinal)).Select(f => (Str(f["code"]), Str(f["label"])))];
    }

    /// <summary>The <c>messages.facts</c> section of the UI metadata this host serves.</summary>
    private static async Task<JsonObject> CatalogueAsync(IdentityTestHost host)
    {
        var token = (await host.SignInWebAsync(DevTenant.Accountant, Scopes)).RequireAccessToken();
        using var request = new HttpRequestMessage(HttpMethod.Get, ContractEndpoints.ContractsPath);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DevTenant.DemoCompanyId.ToString("D"));
        using var response = await host.Client.SendAsync(request, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        IdentityTestHost.ExpectStatus(response.StatusCode, HttpStatusCode.OK, $"UI metadata must be served; got {response.StatusCode}: {body}");
        return Obj(JsonNode.Parse(body)?["messages"]?["facts"]);
    }

    private static async Task<JsonObject> ExplainOverRestAsync(IdentityTestHost host, JsonObject target)
    {
        var token = (await host.SignInWebAsync(DevTenant.Accountant, Scopes)).RequireAccessToken();
        using var request = new HttpRequestMessage(HttpMethod.Post, ContractEndpoints.ExplainPath)
        {
            Content = new StringContent(new JsonObject { ["target"] = target.DeepClone() }.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DevTenant.DemoCompanyId.ToString("D"));
        using var response = await host.Client.SendAsync(request, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        IdentityTestHost.ExpectStatus(response.StatusCode, HttpStatusCode.OK, $"POST /explain must answer; got {response.StatusCode}: {body}");
        return Obj(JsonNode.Parse(body));
    }

    private static async Task<JsonObject> ExplainOverMcpAsync(McpClient mcp, JsonObject input)
    {
        var args = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (name, value) in input)
        {
            args[name] = JsonSerializer.SerializeToElement(value);
        }

        var result = await mcp.CallToolAsync(McpToolSchema.ExplainTool, args, null, null, Ct);
        Assert.False(result.IsError == true, $"explain {input.ToJsonString()} must answer; got {string.Join(Environment.NewLine, result.Content.OfType<TextContentBlock>().Select(b => b.Text))}");
        return Obj(JsonSerializer.SerializeToNode(result.StructuredContent));
    }

    /// <summary>The host on a fresh database with the demo company, customer C and vendor V (all fields set), SI-1 and PI-1 posted.</summary>
    private async Task<IdentityTestHost> StartSeededAsync()
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(
            await postgres.CreateDatabaseAsync(),
            modules: [new FinanceModule(), new SalesModule(), new PurchasingModule(), new EuLocalizationModule(), new EstonianLocalizationModule()]);
        try
        {
            var kernel = Assert.IsType<PostgresKernel>(host.App.Services.GetRequiredService<IKernel>());
            var demo = await kernel.ExecuteAsync(Seed, EstonianDemoCompany.Plan(DevTenant.DemoCompanyId, 2026), Ct);
            Assert.True(demo.Committed && demo.Succeeded, "Test setup: the demo company must be seeded; got " + KernelJson.Canonical(demo.Errors));
            var nov5 = new DateOnly(2026, 11, 5);
            Command[] setup =
            [
                new global::NewDay.Modules.Sales.CreateCustomer(Guid.NewGuid(), CustomerC, "Acme OÜ", EstonianPostingGroups.Domestic, 14, "10000001", "EE100000001", "Tartu mnt 1, Tallinn", VatTreatment: PartyVatTreatment.Domestic),
                new global::NewDay.Modules.Sales.PostSalesInvoice(Guid.NewGuid(), CustomerC, nov5, new global::NewDay.Modules.Sales.SalesLine[] { new("Consulting", 2m, 80m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard) }),
                new global::NewDay.Modules.Purchasing.CreateVendor(Guid.NewGuid(), VendorV, "Kontoritarbed OÜ", EstonianPostingGroups.Domestic, 14, "10000002", "EE100000002", "Pärnu mnt 10, Tallinn", VatTreatment: PartyVatTreatment.Domestic),
                new global::NewDay.Modules.Purchasing.PostPurchaseInvoice(Guid.NewGuid(), VendorV, "A-1001", new DateOnly(2026, 11, 3), nov5, new PurchaseLine[] { new("Paper", 2m, 150m, EstonianAccounts.Purchases, EstonianTaxCategories.Standard) }),
            ];
            foreach (var command in setup)
            {
                var result = await kernel.ExecuteAsync(Seed, CommandPlan.Of(command), Ct);
                Assert.True(result.Committed && result.Succeeded, $"Test setup: {command.GetType().Name} must commit; got " + KernelJson.Canonical(result.Errors));
            }

            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private static async Task<McpClient> ConnectAgentAsync(IdentityTestHost host)
    {
        var token = (await host.SignInMcpAsync(DevTenant.Accountant, Scopes)).RequireAccessToken();
        var http = host.App.GetTestClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(http.BaseAddress!, ContractEndpoints.McpPath),
                TransportMode = HttpTransportMode.StreamableHttp,
            },
            http,
            NullLoggerFactory.Instance,
            ownsHttpClient: true);
        try
        {
            return await McpClient.CreateAsync(transport, McpTestOptions.Client(), null, Ct);
        }
        catch
        {
            await transport.DisposeAsync();
            throw;
        }
    }

    private static JsonObject Obj(JsonNode? node) => Assert.IsType<JsonObject>(node);

    private static JsonArray Arr(JsonNode? node) => Assert.IsType<JsonArray>(node);

    private static string Str(JsonNode? node)
    {
        Assert.NotNull(node);
        return node.GetValue<string>();
    }
}
