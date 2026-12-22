using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Reporting;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/generated-module-routes.md GR23 (#376): on the shipped distribution every report route is served from
/// the declaration the catalog lists, and the only module routes still undeclared are the follow-up list. Needs Docker.
/// </summary>
public sealed class ShippedModuleRouteDriftTests(Postgres postgres) : IClassFixture<Postgres>
{
    /// <summary>The routes the spec leaves for the follow-up ("Not in this increment"); the list may only shrink.</summary>
    private static readonly HashSet<(string Method, string Path)> FollowUp =
    [
        ("POST", "/bank/statements"),
        ("GET", "/bank/payment-files/{fileId}"),
        ("GET", "/documents/{documentType}/{number}"),
        ("POST", "/documents/{documentType}/{number}/preview"),
        ("GET", "/attachments/{id}/content"),
        ("POST", "/attachments/content"),
        ("POST", "/files"),
        ("GET", "/inbox/{itemId}/content"),
        ("GET", "/vat/periods"),
        ("GET", "/vat/periods/{returnCode}/{periodStart}"),
    ];

    // The annual report (#89, docs/specs/annual-report.md) adds its four reads after explain_report_cell.
    private static readonly string[] ReportOperations =
    [
        "list_reports", "run_report", "get_gl_detail", "get_aged_report", "preview_report", "explain_report_cell",
        "list_annual_reports", "get_annual_report_mapping", "get_annual_report", "download_annual_report",
    ];

    [Fact]
    public async Task GR23_the_shipped_host_serves_every_report_route_from_its_declaration_and_nothing_new_is_undeclared()
    {
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: [.. global::NewDay.Server.Distribution.Modules()]);
        var catalog = host.App.Services.GetRequiredService<ModuleCatalog>();

        var problems = ModuleRouteContracts.Problems(host.App, catalog);

        Assert.DoesNotContain(problems, p => p.Path.StartsWith("/reports", StringComparison.OrdinalIgnoreCase));
        var unexpected = problems.Where(p => p.Kind != ModuleRouteProblemKind.Undeclared || !FollowUp.Contains((p.Method, p.Path))).ToArray();
        Assert.True(unexpected.Length == 0, "Only the follow-up routes may be undeclared; also: " + string.Join("; ", unexpected.Select(p => $"{p.Kind} {p.Module} {p.Method} {p.Path}")));

        var declared = catalog.Endpoints.Where(e => e.Module == ReportingModule.ModuleName).ToArray();
        Assert.Equal(ReportOperations, declared.Select(e => e.Contract.OperationId).ToArray());
        IEndpointRouteBuilder routes = host.App;
        var carried = routes.DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Select(e => e.Metadata.GetMetadata<EndpointContract>())
            .Where(c => c is not null)
            .ToArray();
        foreach (var endpoint in declared)
        {
            Assert.True(carried.Contains(endpoint.Contract), $"{endpoint.Contract.Method} {endpoint.Contract.Path} must be mapped from the declaration the catalog lists.");
        }
    }
}

/// <summary>
/// docs/specs/generated-module-routes.md GR24–GR26 (#376): the report routes are authorized as the route operation
/// <c>reporting.read</c> (what <c>GET /me/commands</c> lists), and the accountant's MCP agent reads reports through the
/// read tools, which answer exactly what the routes answer. On the real host with the PostgreSQL kernel and the token
/// service. Needs Docker.
/// </summary>
public sealed class ReportReadToolTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string ReaderScopes = AccountantScopes + " reporting.read";

    private const string November = "from=2026-11-01&to=2026-11-30";

    private static readonly Guid Acme = new("00000000-0000-4000-8000-00000000c0c1");

    // mcp-parity decision 7: preview_report is a read tool too.
    private static readonly string[] ReportTools = ["list_reports", "run_report", "get_gl_detail", "get_aged_report", "preview_report", "explain_report_cell"];

    private static IModule[] Modules() =>
        [.. SalesModules(), new PurchasingModule(), new PurchasePaymentsModule(), new PaymentsModule(), new ReportingModule()];

    /// <summary>The demo company with Acme and SI-1 (434.00, 5 Nov), as the reporting host tests seed it.</summary>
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

    private static async Task<JsonObject> ReadAsync(McpClient mcp, string tool, JsonObject arguments)
    {
        var result = await CallAsync(mcp, tool, arguments);
        Assert.False(result.IsError == true, $"{tool} {arguments.ToJsonString()} must answer; got {Text(result)}");
        return Assert.IsType<JsonObject>(JsonSerializer.SerializeToNode(result.StructuredContent));
    }

    private static async Task<JsonNode> PostOkAsync(IdentityTestHost host, string path, JsonObject body, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        using var response = await host.Client.SendAsync(request, Ct);
        return await OkBodyAsync(response, path);
    }

    private static void AssertSame(JsonNode rest, JsonNode? mcp, string what) =>
        Assert.True(JsonNode.DeepEquals(rest, mcp), $"{what}: the tool must answer what the route answers.{Environment.NewLine}REST: {rest.ToJsonString()}{Environment.NewLine}MCP:  {mcp?.ToJsonString()}");

    private static JsonObject CellOf(JsonNode report, string row, string column)
    {
        var found = Assert.Single(Assert.IsType<JsonArray>(report["rows"]), r => (string?)r?["code"] == row);
        return Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(found!["cells"]), c => (string?)c?["column"] == column));
    }

    // ---- GR24: the routes and /me/commands decide alike ----------------------------------------------------------------

    [Fact]
    public async Task GR24_me_commands_lists_reporting_read_exactly_for_the_caller_the_report_routes_serve()
    {
        await using var host = await StartAsync();
        var reader = (await host.SignInWebAsync(DevTenant.Accountant, ReaderScopes)).RequireAccessToken();
        var nonReader = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();

        var readerCommands = Assert.IsType<JsonArray>((await OkAsync(host, ReadPaths.MyCommands, reader, DemoId))["commands"]).Select(c => (string?)c).ToArray();
        var nonReaderCommands = Assert.IsType<JsonArray>((await OkAsync(host, ReadPaths.MyCommands, nonReader, DemoId))["commands"]).Select(c => (string?)c).ToArray();

        Assert.Contains(NewDayScopes.ReportingRead, readerCommands);
        Assert.DoesNotContain(NewDayScopes.ReportingRead, nonReaderCommands);
        foreach (var path in new[] { "/reports", "/reports/run/TB?" + November, "/reports/gl-detail?" + November, "/reports/aged/receivables?asOf=2026-11-30" })
        {
            _ = await OkAsync(host, path, reader, DemoId);
            var refused = await RefusedAsync(host, path, nonReader, DemoId, HttpStatusCode.Forbidden);
            Assert.Equal((AccessErrorCodes.MissingScope, NewDayScopes.ReportingRead), (refused.Code, refused.Rule));
        }
    }

    // ---- GR25: the agent reads reports through the tools ----------------------------------------------------------------

    [Fact]
    public async Task GR25_the_agent_with_reporting_read_sees_the_six_report_tools()
    {
        await using var host = await StartAsync();
        await using var mcp = await ConnectAgentAsync(host, ReaderScopes);

        var tools = (await mcp.ListToolsAsync(new ListToolsRequestParams(), Ct)).Tools;

        var names = tools.Select(t => t.Name).ToArray();
        Assert.Equal(ReportTools, names.Where(ReportTools.Contains).ToArray());
        Assert.All(tools.Where(t => ReportTools.Contains(t.Name)), t => Assert.True(t.Annotations?.ReadOnlyHint, $"{t.Name} only reads."));
    }

    [Fact]
    public async Task GR25_each_report_tool_answers_what_its_route_answers()
    {
        await using var host = await StartAsync();
        // One read instant for both surfaces, after the seed and (report.known-at-too-recent) at least 5 seconds
        // in the past when the reads run; without it each answer would state its own read instant.
        var afterSeed = DateTimeOffset.UtcNow;
        var reader = (await host.SignInWebAsync(DevTenant.Accountant, ReaderScopes)).RequireAccessToken();
        await using var mcp = await ConnectAgentAsync(host, ReaderScopes);
        var wait = afterSeed.AddSeconds(6) - DateTimeOffset.UtcNow;
        if (wait > TimeSpan.Zero)
        {
            await Task.Delay(wait, Ct);
        }

        var knownAt = afterSeed.ToString("O", CultureInfo.InvariantCulture);
        var escaped = Uri.EscapeDataString(knownAt);

        // run_report: TB for November, as of the same instant.
        var tbRest = await OkAsync(host, $"/reports/run/TB?{November}&knownAt={escaped}", reader, DemoId);
        var tbTool = await ReadAsync(mcp, "run_report", new JsonObject { ["code"] = "TB", ["from"] = "2026-11-01", ["to"] = "2026-11-30", ["knownAt"] = knownAt });
        AssertSame(tbRest, tbTool, "run_report TB");
        Assert.Equal(434.00m, (decimal?)CellOf(tbTool, "ACCOUNTS:" + EstonianAccounts.Receivables, "CLOSING")["amount"]);

        // get_gl_detail: November.
        var glRest = await OkAsync(host, $"/reports/gl-detail?{November}&knownAt={escaped}", reader, DemoId);
        var glTool = await ReadAsync(mcp, "get_gl_detail", new JsonObject { ["from"] = "2026-11-01", ["to"] = "2026-11-30", ["knownAt"] = knownAt });
        AssertSame(glRest, glTool, "get_gl_detail");

        // get_aged_report: receivables at 30 Nov.
        var agedRest = await OkAsync(host, "/reports/aged/receivables?asOf=2026-11-30", reader, DemoId);
        var agedTool = await ReadAsync(mcp, "get_aged_report", new JsonObject { ["kind"] = "receivables", ["asOf"] = "2026-11-30" });
        AssertSame(agedRest, agedTool, "get_aged_report");
        Assert.Equal("receivables", (string?)agedTool["kind"]);

        // explain_report_cell: the receivables closing cell, its query exactly as run_report returned it.
        var query = CellOf(tbTool, "ACCOUNTS:" + EstonianAccounts.Receivables, "CLOSING")["query"]!;
        var explainRest = await PostOkAsync(host, "/reports/explain", new JsonObject { ["query"] = query.DeepClone(), ["maxLines"] = 10 }, reader);
        var explainTool = await ReadAsync(mcp, "explain_report_cell", new JsonObject { ["query"] = query.DeepClone(), ["maxLines"] = 10 });
        AssertSame(explainRest, explainTool, "explain_report_cell");
        Assert.Equal(434.00m, (decimal?)explainTool["amount"]);

        // list_reports: the catalogue array, wrapped as items.
        var catalogueRest = await OkAsync(host, "/reports", reader, DemoId);
        var catalogueTool = await ReadAsync(mcp, "list_reports", new JsonObject());
        Assert.Equal(["items"], catalogueTool.Select(p => p.Key).ToArray());
        AssertSame(catalogueRest, catalogueTool["items"], "list_reports");
    }

    // ---- GR26: an agent without the scope ------------------------------------------------------------------------------

    [Fact]
    public async Task GR26_an_agent_without_reporting_read_sees_no_report_tool_and_is_refused_by_name()
    {
        await using var host = await StartAsync();
        await using var mcp = await ConnectAgentAsync(host, AccountantScopes);

        var names = (await mcp.ListToolsAsync(new ListToolsRequestParams(), Ct)).Tools.Select(t => t.Name).ToArray();
        var result = await CallAsync(mcp, "run_report", new JsonObject { ["code"] = "TB", ["from"] = "2026-11-01", ["to"] = "2026-11-30" });

        Assert.DoesNotContain(names, ReportTools.Contains);
        Assert.True(result.IsError, "A refused report tool call is an error result; got " + Text(result));
        var structured = Assert.IsType<JsonObject>(JsonSerializer.SerializeToNode(result.StructuredContent));
        var codes = Assert.IsType<JsonArray>(structured["errors"]).Select(e => (string?)e?["code"]).ToArray();
        Assert.Contains(AccessErrorCodes.MissingScope, codes);
    }
}
