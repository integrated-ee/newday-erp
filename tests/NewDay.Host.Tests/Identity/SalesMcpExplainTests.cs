using System.Globalization;
using System.Net.Http.Headers;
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
using NewDay.Modules.Sales;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// ADR 0008 item 7 with slice 1 E1, E2 and M3 end to end: the accountant's MCP agent posts SI-1 over MCP
/// in the seeded demo company, then asks the MCP <c>explain</c> tool where the numbers came from - on the
/// real host with identity (its read check) and the PostgreSQL kernel's history. Needs Docker.
/// </summary>
public sealed class SalesMcpExplainTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AccountantAgentScopes = "openid customer.write sales.post";

    private static readonly Guid CustomerC = new("00000000-0000-4000-8000-00000000c0c1");

    private static readonly CommandContext Seed = new(
        new TenantId(DevTenant.TenantId),
        new CompanyId(DevTenant.DemoCompanyId),
        new Actor("seed", ActorKind.System));

    private static readonly string AgentId = DevTenant.McpAgentId.ToString("D");

    private static readonly string AccountantId = DevTenant.AccountantPersonId.ToString("D");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task E1_explaining_SI_1_and_customer_Cs_balance_over_mcp_names_the_agent_and_the_accountant_it_acted_for()
    {
        // [SCENARIO] E1 / M3 over MCP: the agent posts "2 hours of consulting at 80 EUR" (160.00 + 24% VAT
        // 38.40 = 198.40) as SI-1. Explaining document SI-1 lists that one entry - receivables 1200 debit
        // 198.40, revenue 3000 credit 160.00, VAT 2410 credit 38.40 - and customer C's balance is 198.40 over
        // that one entry. Both name who did it and for whom: actor = the MCP agent principal (agent),
        // onBehalfOf = accountant@dev (person). No reason was given, and MCP never returns one anyway.
        var host = await StartSeededAsync();
        await using (host)
        {
            await using var mcp = await ConnectAgentAsync(host);
            var commandId = Guid.NewGuid();
            await PostSi1Async(mcp, commandId);

            var document = await ExplainAsync(mcp, new JsonObject { ["kind"] = "document", ["documentNo"] = "SI-1" });

            Assert.Equal(("document", "SI-1"), (Str(Obj(document["target"])["kind"]), Str(Obj(document["target"])["documentNo"])));
            Assert.Equal(1m, Num(document["entryCount"]));
            Assert.Equal("EUR", Str(document["currency"]));
            var entry = Obj(Assert.Single(Arr(document["entries"])));
            Assert.Equal("SI-1", Str(entry["documentNo"]));
            Assert.Equal("2026-11-05", Str(entry["postingDate"]));
            Assert.Equal(
                new[] { ("1200", 198.40m), ("3000", -160.00m), ("2410", -38.40m) },
                Arr(entry["lines"]).Select(Obj).Select(l => (Str(l["account"]), Num(l["amount"]))).ToArray());
            AssertRunByTheAgentForTheAccountant(entry, commandId);

            var balance = await ExplainAsync(mcp, new JsonObject { ["kind"] = "balance", ["partyKind"] = "customer", ["partyId"] = CustomerC.ToString("D") });

            Assert.Equal("balance", Str(Obj(balance["target"])["kind"]));
            Assert.Equal(198.40m, Num(balance["amount"]));
            Assert.Equal("EUR", Str(balance["currency"]));
            Assert.Equal(1m, Num(balance["entryCount"]));
            Assert.False(Bool(balance["truncated"]), "One entry fits on the first page.");
            var balanceEntry = Obj(Assert.Single(Arr(balance["entries"])));
            Assert.Equal(198.40m, Num(balanceEntry["amount"]));
            Assert.Equal(("1200", 198.40m), (Str(Obj(Assert.Single(Arr(balanceEntry["lines"])))["account"]), Num(Obj(Assert.Single(Arr(balanceEntry["lines"])))["amount"])));
            AssertRunByTheAgentForTheAccountant(balanceEntry, commandId);
        }
    }

    [Fact]
    public async Task E2_explaining_the_VAT_line_of_SI_1_over_mcp_shows_category_STANDARD_rate_24_and_base_160()
    {
        // [SCENARIO] E2 over MCP: the VAT line of SI-1 (2410, credit 38.40) is explained by the tax engine's
        // facts - category STANDARD, rate 24 from the dated rate table and the base 160.00 - so the agent can
        // tell why the VAT is what it is without reading any document text.
        var host = await StartSeededAsync();
        await using (host)
        {
            await using var mcp = await ConnectAgentAsync(host);
            await PostSi1Async(mcp, Guid.NewGuid());
            var document = await ExplainAsync(mcp, new JsonObject { ["kind"] = "document", ["documentNo"] = "SI-1" });
            var entry = Obj(Assert.Single(Arr(document["entries"])));
            var sequence = (long)Num(entry["sequence"]);
            var vatIndex = (int)Num(Obj(Assert.Single(Arr(entry["lines"]), l => Str(Obj(l)["account"]) == EstonianAccounts.VatPayable))["index"]);

            var explained = await ExplainAsync(mcp, new JsonObject { ["kind"] = "line", ["sequence"] = sequence, ["line"] = vatIndex });

            Assert.Equal("line", Str(Obj(explained["target"])["kind"]));
            Assert.Equal(-38.40m, Num(explained["amount"]));
            var line = Obj(Assert.Single(Arr(Obj(Assert.Single(Arr(explained["entries"])))["lines"])));
            Assert.Equal((EstonianAccounts.VatPayable, -38.40m), (Str(line["account"]), Num(line["amount"])));
            var facts = Arr(line["facts"]).Select(Obj).ToDictionary(f => Str(f["code"]), f => Str(f["value"]), StringComparer.Ordinal);
            Assert.Equal(EstonianTaxCategories.Standard, facts.GetValueOrDefault("tax.category"));
            Assert.Equal("24", facts.GetValueOrDefault("tax.rate"));
            Assert.Equal(160.00m, decimal.Parse(facts.GetValueOrDefault("tax.base") ?? "NaN", NumberStyles.Number, CultureInfo.InvariantCulture));
        }
    }

    private static void AssertRunByTheAgentForTheAccountant(JsonObject entry, Guid commandId)
    {
        var command = Obj(entry["command"]);
        Assert.Equal(commandId, Guid.Parse(Str(command["commandId"])));
        Assert.Equal("sales.post-invoice", Str(command["command"]));
        Assert.Equal((AgentId, "agent"), (Str(Obj(command["actor"])["id"]), Str(Obj(command["actor"])["kind"])));
        Assert.Equal((AccountantId, "person"), (Str(Obj(command["onBehalfOf"])["id"]), Str(Obj(command["onBehalfOf"])["kind"])));
        Assert.Null(command["reason"]);
    }

    /// <summary>Posts "2 hours of consulting at 80 EUR" to customer C on 5 Nov 2026 through the command tool; fails unless SI-1 commits.</summary>
    private static async Task PostSi1Async(McpClient mcp, Guid commandId)
    {
        var call = await CallAsync(mcp, "sales_post_invoice", new JsonObject
        {
            ["commandId"] = commandId,
            ["customerId"] = CustomerC,
            ["postingDate"] = "2026-11-05",
            ["lines"] = new JsonArray(new JsonObject
            {
                ["description"] = "Consulting",
                ["quantity"] = 2,
                ["unitPrice"] = 80,
                ["productGroup"] = "SERVICES",
                ["taxCategory"] = "STANDARD",
            }),
        });
        Assert.False(call.IsError == true, $"Test setup: sales_post_invoice must commit SI-1; got {Text(call)}");
    }

    /// <summary>Calls the explain tool; fails unless it answers.</summary>
    private static async Task<JsonObject> ExplainAsync(McpClient mcp, JsonObject input)
    {
        var result = await CallAsync(mcp, McpToolSchema.ExplainTool, input);
        Assert.False(result.IsError == true, $"explain {input.ToJsonString()} must answer; got {Text(result)}");
        return Obj(JsonSerializer.SerializeToNode(result.StructuredContent));
    }

    /// <summary>The host on a fresh database with the demo company (pack applied, 2026 open) and customer C (DOMESTIC, 14 days).</summary>
    private async Task<IdentityTestHost> StartSeededAsync()
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(
            await postgres.CreateDatabaseAsync(),
            modules: [new FinanceModule(), new SalesModule(), new EuLocalizationModule(), new EstonianLocalizationModule()]);
        try
        {
            var kernel = Assert.IsType<PostgresKernel>(host.App.Services.GetRequiredService<IKernel>());
            var demo = await kernel.ExecuteAsync(Seed, EstonianDemoCompany.Plan(DevTenant.DemoCompanyId, 2026), Ct);
            Assert.True(demo.Committed && demo.Succeeded, "Test setup: the demo company must be seeded; got " + KernelJson.Canonical(demo.Errors));
            var customer = await kernel.ExecuteAsync(
                Seed, CommandPlan.Of(new NewDay.Modules.Sales.CreateCustomer(Guid.NewGuid(), CustomerC, "Acme OÜ", EstonianPostingGroups.Domestic, 14, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic)), Ct);
            Assert.True(customer.Committed && customer.Succeeded, "Test setup: customer C must be created; got " + KernelJson.Canonical(customer.Errors));
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    /// <summary>Signs the accountant's MCP agent in and connects an MCP client with its token.</summary>
    private static async Task<McpClient> ConnectAgentAsync(IdentityTestHost host)
    {
        var token = (await host.SignInMcpAsync(DevTenant.Accountant, AccountantAgentScopes)).RequireAccessToken();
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

    private static async Task<CallToolResult> CallAsync(McpClient mcp, string tool, JsonObject arguments)
    {
        // The MCP caller is an agent, and an agent always gives a reason (#368); explain takes none.
        if (tool != "explain" && !arguments.ContainsKey("provenance"))
        {
            arguments = ReadSurface.Because((JsonObject)arguments.DeepClone());
        }

        var args = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (name, value) in arguments)
        {
            args[name] = JsonSerializer.SerializeToElement(value);
        }

        return await mcp.CallToolAsync(tool, args, null, null, Ct);
    }

    private static string Text(CallToolResult result) =>
        string.Join(Environment.NewLine, result.Content.OfType<TextContentBlock>().Select(b => b.Text));

    private static JsonObject Obj(JsonNode? node) => Assert.IsType<JsonObject>(node);

    private static JsonArray Arr(JsonNode? node) => Assert.IsType<JsonArray>(node);

    private static string Str(JsonNode? node)
    {
        Assert.NotNull(node);
        return node.GetValue<string>();
    }

    private static bool Bool(JsonNode? node)
    {
        Assert.NotNull(node);
        return node.GetValue<bool>();
    }

    private static decimal Num(JsonNode? node)
    {
        Assert.NotNull(node);
        return decimal.Parse(node.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture);
    }
}
