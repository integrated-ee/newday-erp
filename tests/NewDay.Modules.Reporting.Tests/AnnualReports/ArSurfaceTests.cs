using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NewDay.Contracts;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Reporting.Tests.AnnualReports.ArTestData;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests.AnnualReports;

/// <summary>
/// docs/specs/annual-report.md AR53–AR55 and the read errors' statuses (AR38, AR39, AR54): the reads over REST and MCP
/// from one contract, on the real host (TestServer) with the in-memory kernel and the development caller. No Docker.
/// </summary>
public sealed class ArSurfaceTests
{
    private const string KnownAt = "2026-05-02T09:30:00Z";

    private const string PreviewPath = "/annual-reports/T-AR/2026-01-01?on=2027-03-15&knownAt=" + KnownAt;

    private const string FilePath = "/annual-reports/T-AR/2026-01-01/file?on=2027-03-15";

    private static readonly string[] ReadTools = ["list_annual_reports", "get_annual_report", "get_annual_report_mapping"];

    // The command tools carry the MCP names: McpToolSchema replaces '.' and '-' with '_'.
    private static readonly string[] CommandTools = ["annual_report_set_mapping", "annual_report_set_comparatives"];

    /// <summary>The development caller's company: the host's REST and MCP callers read it.</summary>
    private static CommandContext Dev => TestContexts.Default with { Tenant = DevelopmentCallerContext.Tenant, Company = DevelopmentCallerContext.Company };

    private static async Task<WebApplication> StartAsync(Action<InMemoryKernel>? more = null)
    {
        var setup = new ArSetup(Context: Dev);
        var kernel = Givens(setup);
        more?.Invoke(kernel);
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], ArModules(setup));
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(kernel);
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return app;
    }

    private static async Task<(HttpStatusCode Status, string Body, HttpResponseMessage Response)> GetAsync(HttpClient client, string path)
    {
        var response = await client.GetAsync(new Uri(path, UriKind.Relative), Ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct), response);
    }

    private static string[] ErrorCodes(string body)
    {
        Assert.False(string.IsNullOrWhiteSpace(body), "A refusal must carry an ErrorResponse body ({ errors: [...] }); got none.");
        return [.. Assert.IsType<JsonArray>(JsonNode.Parse(body)?["errors"], exactMatch: false).Select(e => (string?)e?["code"] ?? "")];
    }

    private static async Task<McpClient> ConnectAsync(WebApplication app)
    {
        var http = app.GetTestClient();
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, ContractEndpoints.McpPath), TransportMode = HttpTransportMode.StreamableHttp },
            http,
            NullLoggerFactory.Instance,
            ownsHttpClient: true);
        return await McpClient.CreateAsync(transport, null, null, Ct);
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

    private static string Text(CallToolResult result) => string.Join(Environment.NewLine, result.Content.OfType<TextContentBlock>().Select(b => b.Text));

    [Fact]
    public async Task AR53_the_download_answers_the_files_bytes_as_an_attachment()
    {
        // [SCENARIO] AR53.
        await using var app = await StartAsync();
        using var client = app.GetTestClient();

        var (previewStatus, previewBody, _) = await GetAsync(client, "/annual-reports/T-AR/2026-01-01?on=2027-03-15");
        Assert.True(previewStatus == HttpStatusCode.OK, $"The preview must answer 200; got {(int)previewStatus}: {previewBody}");
        var content = (string?)JsonNode.Parse(previewBody)?["file"]?["content"];
        Assert.False(string.IsNullOrEmpty(content), "The preview carries the file's content: " + previewBody);

        using var response = await client.GetAsync(new Uri(FilePath, UriKind.Relative), Ct);
        var bytes = await response.Content.ReadAsByteArrayAsync(Ct);

        Assert.True(response.StatusCode == HttpStatusCode.OK, $"The download must answer 200; got {(int)response.StatusCode}: {Encoding.UTF8.GetString(bytes)}");
        Assert.Equal(new UTF8Encoding(false).GetBytes(content!), bytes);
        Assert.Equal("application/xml", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("t-TEST-0001-2026.xbrl", response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.Equal(["nosniff"], response.Headers.TryGetValues("X-Content-Type-Options", out var values) ? values : []);
    }

    [Fact]
    public async Task AR54_the_download_answers_400_with_the_reports_errors()
    {
        // [SCENARIO] AR54: AR30 (1700 Equipment unmapped with 100.00).
        await using var app = await StartAsync(kernel =>
        {
            Run(kernel, Dev, Account("1700", "Equipment", AccountCategory.Asset));
            Run(kernel, Dev, Entry(Id(), D(12, 31), "EQ-1", new("1700", 100.00m), new(Bank, -100.00m)));
        });
        using var client = app.GetTestClient();

        var (status, body, response) = await GetAsync(client, FilePath);
        response.Dispose();

        Assert.True(status == HttpStatusCode.BadRequest, $"Expected 400; got {(int)status}: {body}");
        Assert.Equal([AnnualReportErrors.AccountUnmapped], ErrorCodes(body));
        Assert.Equal("1700", (string?)JsonNode.Parse(body)?["errors"]?[0]?["args"]?["account"]);
    }

    [Theory]
    [InlineData("/annual-reports/T-AR/2026-02-01?on=2027-03-15", HttpStatusCode.NotFound, "annual-report.fiscal-year-not-found")]
    [InlineData("/annual-reports/NOPE/2026-01-01?on=2027-03-15", HttpStatusCode.NotFound, "annual-report.definition-unknown")]
    [InlineData("/annual-reports/T-AR/2026-01-01?on=2019-12-31", HttpStatusCode.BadRequest, "annual-report.no-version")]
    [InlineData("/annual-reports/T-AR/2026-01-01/file?on=2019-12-31", HttpStatusCode.BadRequest, "annual-report.no-version")]
    [InlineData("/annual-reports/NOPE/mapping", HttpStatusCode.NotFound, "annual-report.definition-unknown")]
    public async Task AR38_AR39_the_read_errors_answer_404_for_an_unknown_definition_or_year_and_400_otherwise(string path, HttpStatusCode expected, string code)
    {
        // [SCENARIO] AR38, AR39.
        await using var app = await StartAsync();
        using var client = app.GetTestClient();

        var (status, body, response) = await GetAsync(client, path);
        response.Dispose();

        Assert.True(status == expected, $"GET {path}: expected {(int)expected}; got {(int)status}: {body}");
        Assert.Equal([code], ErrorCodes(body));
    }

    [Fact]
    public async Task AR38_the_mapping_route_never_matches_the_report_route()
    {
        // {fiscalYearStart} has a yyyy-MM-dd constraint, so …/T-AR/mapping is the mapping read.
        await using var app = await StartAsync();
        using var client = app.GetTestClient();

        var (status, body, response) = await GetAsync(client, "/annual-reports/T-AR/mapping?fiscalYearStart=2026-01-01");
        response.Dispose();

        Assert.True(status == HttpStatusCode.OK, $"Expected 200; got {(int)status}: {body}");
        var accounts = Assert.IsType<JsonArray>(JsonNode.Parse(body)?["accounts"], exactMatch: false);
        Assert.Equal("1000", (string?)accounts[0]?["account"]);
        Assert.Equal("CASH", (string?)accounts[0]?["line"]);
    }

    [Fact]
    public async Task AR55_the_mcp_tools_answer_what_the_routes_answer_and_the_tool_list_has_the_reads_and_commands()
    {
        // [SCENARIO] AR55: one contract; the known-at is given so both reads have the same read instant.
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        await using var mcp = await ConnectAsync(app);

        var tools = (await mcp.ListToolsAsync(new ListToolsRequestParams(), Ct)).Tools;
        var names = tools.Select(t => t.Name).ToArray();
        Assert.All(ReadTools.Concat(CommandTools), t => Assert.Contains(t, names));
        Assert.All(tools.Where(t => ReadTools.Contains(t.Name)), t => Assert.True(t.Annotations?.ReadOnlyHint, $"{t.Name} only reads."));

        foreach (var (tool, path, arguments) in new[]
        {
            ("get_annual_report", PreviewPath, new JsonObject { ["definition"] = "T-AR", ["fiscalYearStart"] = "2026-01-01", ["on"] = "2027-03-15", ["knownAt"] = KnownAt }),
            ("get_annual_report_mapping", "/annual-reports/T-AR/mapping?fiscalYearStart=2026-01-01", new JsonObject { ["definition"] = "T-AR", ["fiscalYearStart"] = "2026-01-01" }),
        })
        {
            var (status, body, response) = await GetAsync(client, path);
            response.Dispose();
            Assert.True(status == HttpStatusCode.OK, $"GET {path} must answer 200; got {(int)status}: {body}");
            var result = await CallAsync(mcp, tool, arguments);
            Assert.False(result.IsError == true, $"{tool} must answer; got {Text(result)}");
            var structured = JsonSerializer.SerializeToNode(result.StructuredContent);
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(body), structured), $"{tool} must answer what GET {path} answers.{Environment.NewLine}REST: {body}{Environment.NewLine}MCP:  {structured?.ToJsonString()}");
        }

        var list = await CallAsync(mcp, "list_annual_reports", []);
        Assert.False(list.IsError == true, "list_annual_reports must answer; got " + Text(list));
        var listed = JsonSerializer.SerializeToNode(list.StructuredContent)!.ToJsonString();
        Assert.Contains("\"T-AR\"", listed, StringComparison.Ordinal);
        Assert.Contains("2020-01-01", listed, StringComparison.Ordinal);
        Assert.Contains("test-2020", listed, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AR55_the_preview_over_rest_carries_the_spec_amounts_and_the_files_hash()
    {
        // The wire form of AR1: amounts as numbers, the legs per amount, the file with its sha256.
        await using var app = await StartAsync();
        using var client = app.GetTestClient();

        var (status, body, response) = await GetAsync(client, PreviewPath);
        response.Dispose();

        Assert.True(status == HttpStatusCode.OK, $"Expected 200; got {(int)status}: {body}");
        var preview = JsonNode.Parse(body)!;
        var lines = Assert.IsType<JsonArray>(preview["statements"]?[0]?["lines"], exactMatch: false);
        var cash = lines.Single(l => (string?)l?["code"] == "CASH")!;
        Assert.Equal(2940.00m, (decimal?)cash["current"]?["value"]);
        Assert.Equal(2, Assert.IsType<JsonArray>(cash["current"]?["legs"], exactMatch: false).Count);
        Assert.StartsWith("sha256:", (string?)preview["file"]?["sha256"], StringComparison.Ordinal);
        Assert.Equal("2026-05-02T09:30:00+00:00", ((string?)preview["readAt"])?.Replace("Z", "+00:00", StringComparison.Ordinal));
    }
}
