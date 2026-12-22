using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Purchasing;
using NewDay.Modules.TaxReturns;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/mcp-parity.md MP21 and module routes (#578 increment 1): <c>GET /vat/periods</c> and
/// <c>GET /vat/periods/{returnCode}/{periodStart}</c> are the read tools <c>list_tax_periods</c> and <c>get_tax_period</c>,
/// authorized by <c>reporting.read</c> like the routes: the accountant's agent with the scope sees them and gets what the
/// routes answer; without it they are not listed and a call is refused <c>auth.missing-scope</c> (rule
/// <c>reporting.read</c>). On the real host with the PostgreSQL kernel and the token service. Needs Docker.
/// </summary>
public sealed class McpTaxPeriodToolTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string ReaderScopes = AccountantScopes + " reporting.read";

    private static readonly Guid Acme = new("00000000-0000-4000-8000-00000000c0c1");

    private static readonly string[] TaxTools = ["list_tax_periods", "get_tax_period"];

    private static IModule[] Modules() => [.. SalesModules(), new PurchasingModule(), new TaxReturnsModule()];

    /// <summary>The demo company with Acme and SI-1 (as VR41's tests seed it).</summary>
    private async Task<IdentityTestHost> StartAsync()
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: Modules());
        try
        {
            var kernel = KernelOf(host);
            await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
            await GivenAsync(kernel, Demo, Customer(Acme, "Acme OÜ", "10000001"), V1Invoice(Acme));
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private static async Task<McpClient> ConnectAgentAsync(IdentityTestHost host, string scopes)
    {
        var token = (await host.SignInMcpAsync(DevTenant.Accountant, scopes)).RequireAccessToken();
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
        var args = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (name, value) in arguments)
        {
            args[name] = JsonSerializer.SerializeToElement(value);
        }

        return await mcp.CallToolAsync(tool, args, null, null, Ct);
    }

    private static string Text(CallToolResult result) =>
        string.Join(Environment.NewLine, result.Content.OfType<TextContentBlock>().Select(b => b.Text));

    private static JsonObject Structured(CallToolResult result) =>
        Assert.IsType<JsonObject>(JsonSerializer.SerializeToNode(result.StructuredContent));

    private static void AssertSame(JsonNode rest, JsonNode? mcp, string what) =>
        Assert.True(JsonNode.DeepEquals(rest, mcp), $"{what}: the tool must answer what the route answers.{Environment.NewLine}REST: {rest.ToJsonString()}{Environment.NewLine}MCP:  {mcp?.ToJsonString()}");

    [Fact]
    public async Task The_agent_with_reporting_read_sees_both_tax_period_tools_and_each_answers_what_its_route_answers()
    {
        await using var host = await StartAsync();
        var reader = (await host.SignInWebAsync(DevTenant.Accountant, ReaderScopes)).RequireAccessToken();
        await using var mcp = await ConnectAgentAsync(host, ReaderScopes);

        var tools = (await mcp.ListToolsAsync(new ListToolsRequestParams(), Ct)).Tools;
        Assert.Equal(TaxTools, tools.Select(t => t.Name).Where(TaxTools.Contains).ToArray());
        Assert.All(tools.Where(t => TaxTools.Contains(t.Name)), t => Assert.True(t.Annotations?.ReadOnlyHint, $"{t.Name} only reads."));

        var periodsRest = await OkAsync(host, "/vat/periods", reader, DemoId);
        var periodsTool = await CallAsync(mcp, "list_tax_periods", new JsonObject());
        Assert.False(periodsTool.IsError == true, "list_tax_periods must answer; got " + Text(periodsTool));
        var periods = Structured(periodsTool);
        Assert.Equal(["items"], periods.Select(p => p.Key).ToArray());
        AssertSame(periodsRest, periods["items"], "list_tax_periods");
        Assert.Contains(Assert.IsType<JsonArray>(periods["items"]), p => (string?)p?["returnCode"] == "KMD" && (string?)p?["start"] == "2026-11-01");

        var periodRest = await OkAsync(host, "/vat/periods/KMD/2026-11-01", reader, DemoId);
        var periodTool = await CallAsync(mcp, "get_tax_period", new JsonObject { ["returnCode"] = "KMD", ["periodStart"] = "2026-11-01" });
        Assert.False(periodTool.IsError == true, "get_tax_period must answer; got " + Text(periodTool));
        AssertSame(periodRest, Structured(periodTool), "get_tax_period");
        Assert.Equal("KMD", (string?)Structured(periodTool)["returnCode"]);
    }

    [Fact]
    public async Task MP21_without_reporting_read_the_tax_period_tools_are_not_listed_and_a_call_is_refused_missing_scope()
    {
        await using var host = await StartAsync();
        await using var mcp = await ConnectAgentAsync(host, AccountantScopes);

        var names = (await mcp.ListToolsAsync(new ListToolsRequestParams(), Ct)).Tools.Select(t => t.Name).ToArray();

        Assert.DoesNotContain(names, TaxTools.Contains);
        Assert.DoesNotContain("preview_report", names);
        foreach (var (tool, arguments) in new[]
        {
            ("list_tax_periods", new JsonObject()),
            ("get_tax_period", new JsonObject { ["returnCode"] = "KMD", ["periodStart"] = "2026-11-01" }),
        })
        {
            var result = await CallAsync(mcp, tool, arguments);

            Assert.True(result.IsError == true, $"{tool} must be refused; got {Text(result)}");
            var error = Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(Structured(result)["errors"])));
            Assert.Equal((AccessErrorCodes.MissingScope, NewDayScopes.ReportingRead), ((string?)error["code"], (string?)error["rule"]));
        }
    }

    [Fact]
    public async Task MP21_a_refused_agent_with_bad_arguments_gets_missing_scope_not_invalid_payload()
    {
        // GR32 for the new tools: the operation is checked before the arguments are read.
        await using var host = await StartAsync();
        await using var mcp = await ConnectAgentAsync(host, AccountantScopes);

        var result = await CallAsync(mcp, "get_tax_period", new JsonObject { ["periodStart"] = "not a date", ["extra"] = true });

        Assert.True(result.IsError == true, "A refused call is an error result; got " + Text(result));
        var codes = Assert.IsType<JsonArray>(Structured(result)["errors"]).Select(e => (string?)e?["code"]).ToArray();
        Assert.Contains(AccessErrorCodes.MissingScope, codes);
        Assert.DoesNotContain(ContractErrorCodes.InvalidPayload, codes);
    }
}
