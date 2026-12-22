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
    private static readonly string[] CommandTools = ["annual_report_set_mapping", "annual_report_set_comparatives", "annual_report_record_filing"];

    /// <summary>The development caller's company: the host's REST and MCP callers read it.</summary>
    private static CommandContext Dev => TestContexts.Default with { Tenant = DevelopmentCallerContext.Tenant, Company = DevelopmentCallerContext.Company };

    private static async Task<WebApplication> StartAsync(Action<InMemoryKernel>? more = null, ArModuleOptions? options = null)
    {
        var setup = new ArSetup(options, Context: Dev);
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
        // #394: no separate server/discover probe timeout (5 s by default): under a loaded run a cold host could answer
        // later, and the SDK's fallback to the initialize handshake then failed the connection. See NewDay.Contracts.Tests'
        // McpTestClient.Options.
        return await McpClient.CreateAsync(transport, new McpClientOptions { DiscoverProbeTimeout = Timeout.InfiniteTimeSpan }, null, Ct);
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
        // The literal mapping segment takes precedence over {fiscalYearStart} (erratum: no route constraint), so …/T-AR/mapping is the mapping read.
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

    // ---- The format-invalid and media type errata (increment A review) -----------------------------------------------

    private static readonly ArModuleOptions InvalidFormat = new() { ExtraNamespace = new XbrlNamespace("xbrli", "http://example.test/other") };

    private static JsonObject OneError(JsonNode? errors, string what)
    {
        var error = Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(errors, exactMatch: false)));
        Assert.True(
            ((string?)error["code"], (string?)error["field"], (string?)error["rule"]) == (AnnualReportErrors.FormatInvalid, "definition", "format-valid"),
            $"{what}: expected annual-report.format-invalid on definition, rule format-valid; got {error.ToJsonString()}");
        Assert.Equal("xbrli", (string?)error["args"]?["prefix"]);
        return error;
    }

    [Fact]
    public async Task Erratum_format_invalid_over_rest_the_preview_has_the_error_and_no_file_and_the_download_answers_400()
    {
        await using var app = await StartAsync(options: InvalidFormat);
        using var client = app.GetTestClient();

        var (previewStatus, previewBody, previewResponse) = await GetAsync(client, PreviewPath);
        previewResponse.Dispose();
        Assert.True(previewStatus == HttpStatusCode.OK, $"The preview reports the errors with 200 (no 500); got {(int)previewStatus}: {previewBody}");
        var preview = JsonNode.Parse(previewBody)!;
        Assert.Null(preview["file"]);
        OneError(preview["errors"], "preview");
        Assert.Equal(2940.00m, (decimal?)Assert.IsType<JsonArray>(preview["statements"]?[0]?["lines"], exactMatch: false).Single(l => (string?)l?["code"] == "CASH")!["current"]?["value"]);

        var (fileStatus, fileBody, fileResponse) = await GetAsync(client, FilePath);
        fileResponse.Dispose();
        Assert.True(fileStatus == HttpStatusCode.BadRequest, $"The download answers 400 with the errors (no 500); got {(int)fileStatus}: {fileBody}");
        OneError(JsonNode.Parse(fileBody)?["errors"], "download");
    }

    [Fact]
    public async Task Erratum_format_invalid_over_mcp_get_annual_report_equals_rest_and_download_annual_report_is_the_same_refusal()
    {
        await using var app = await StartAsync(options: InvalidFormat);
        using var client = app.GetTestClient();
        await using var mcp = await ConnectAsync(app);

        var (status, body, response) = await GetAsync(client, PreviewPath);
        response.Dispose();
        Assert.True(status == HttpStatusCode.OK, $"GET {PreviewPath} must answer 200; got {(int)status}: {body}");
        var read = await CallAsync(mcp, "get_annual_report", new JsonObject { ["definition"] = "T-AR", ["fiscalYearStart"] = "2026-01-01", ["on"] = "2027-03-15", ["knownAt"] = KnownAt });
        Assert.False(read.IsError == true, "get_annual_report reports the errors in its answer, not as a failure; got " + Text(read));
        var structured = JsonSerializer.SerializeToNode(read.StructuredContent);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(body), structured), $"get_annual_report must answer what the route answers.{Environment.NewLine}REST: {body}{Environment.NewLine}MCP:  {structured?.ToJsonString()}");
        Assert.Null(structured?["file"]);
        OneError(structured?["errors"], "get_annual_report");

        var download = await CallAsync(mcp, "download_annual_report", new JsonObject { ["definition"] = "T-AR", ["fiscalYearStart"] = "2026-01-01", ["on"] = "2027-03-15", ["knownAt"] = KnownAt });
        Assert.True(download.IsError == true, "download_annual_report must be an error result; got " + Text(download));
        Assert.DoesNotContain(download.Content, b => b is EmbeddedResourceBlock);
        OneError(JsonSerializer.SerializeToNode(download.StructuredContent)?["errors"], "download_annual_report");
    }

    [Theory]
    [InlineData("application/xml", "application/xml")]
    [InlineData("text/xml", "application/octet-stream")]
    [InlineData("text/html", "application/octet-stream")]
    [InlineData("application/pdf", "application/octet-stream")]
    public async Task Erratum_the_download_answers_application_xml_only_when_the_formats_media_type_is_that(string formatMediaType, string answered)
    {
        await using var app = await StartAsync(options: new ArModuleOptions { MediaType = formatMediaType });
        using var client = app.GetTestClient();

        var (previewStatus, previewBody, previewResponse) = await GetAsync(client, "/annual-reports/T-AR/2026-01-01?on=2027-03-15");
        previewResponse.Dispose();
        Assert.True(previewStatus == HttpStatusCode.OK, $"The preview must answer 200; got {(int)previewStatus}: {previewBody}");
        var content = (string?)JsonNode.Parse(previewBody)?["file"]?["content"];
        Assert.False(string.IsNullOrEmpty(content), "The preview carries the file: " + previewBody);

        using var response = await client.GetAsync(new Uri(FilePath, UriKind.Relative), Ct);
        var bytes = await response.Content.ReadAsByteArrayAsync(Ct);

        Assert.True(response.StatusCode == HttpStatusCode.OK, $"The download must answer 200; got {(int)response.StatusCode}: {Encoding.UTF8.GetString(bytes)}");
        Assert.Equal(answered, response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(new UTF8Encoding(false).GetBytes(content!), bytes);
        Assert.Equal(["nosniff"], response.Headers.TryGetValues("X-Content-Type-Options", out var values) ? values : []);
    }

    // ---- Increment C: the filing and the page (AR60, AR65, AR66, AR71) -------------------------------------------------

    private const string RecordPath = "/records/annual-report-year/T-AR:2026-01-01";

    private static JsonObject FilingBody(string hash, Guid? id = null) => new()
    {
        ["commandId"] = (id ?? Id()).ToString("D"),
        ["definition"] = "T-AR",
        ["fiscalYearStart"] = "2026-01-01",
        ["on"] = "2027-03-15",
        ["expectedHash"] = hash,
        ["provenance"] = new JsonObject { ["reason"] = TestContexts.Reason },
    };

    private static async Task<(HttpStatusCode Status, string Body)> PostAsync(HttpClient client, string path, JsonObject body)
    {
        using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(new Uri(path, UriKind.Relative), content, Ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task AR65_AR71_over_rest_the_filed_file_is_what_the_download_gave_and_the_list_and_record_show_it()
    {
        // [SCENARIO] AR65, AR71 over REST: download, file with the preview's hash, retry, then post and read the filing back.
        InMemoryKernel? books = null;
        await using var app = await StartAsync(kernel => books = kernel);
        using var client = app.GetTestClient();
        var (_, previewBody, preview) = await GetAsync(client, "/annual-reports/T-AR/2026-01-01?on=2027-03-15");
        preview.Dispose();
        var hash = (string?)JsonNode.Parse(previewBody)?["file"]?["sha256"] ?? "";
        var downloaded = await client.GetByteArrayAsync(new Uri(FilePath, UriKind.Relative), Ct);
        var body = FilingBody(hash);

        var (status, answer) = await PostAsync(client, "/commands/annual-report.record-filing", body);
        var (retryStatus, retryAnswer) = await PostAsync(client, "/commands/annual-report.record-filing", body);
        Run(books!, Dev, ArFilingData.LatePosting());

        Assert.True(status == HttpStatusCode.OK, $"The filing must commit (200); got {(int)status}: {answer}");
        Assert.True((bool?)JsonNode.Parse(answer)?["committed"], answer);
        Assert.True(retryStatus == HttpStatusCode.OK, $"The retry must answer 200; got {(int)retryStatus}: {retryAnswer}");
        Assert.True((bool?)JsonNode.Parse(retryAnswer)?["duplicate"], retryAnswer);
        var (recordStatus, recordBody, record) = await GetAsync(client, RecordPath);
        record.Dispose();
        Assert.True(recordStatus == HttpStatusCode.OK, $"GET {RecordPath} must answer 200; got {(int)recordStatus}: {recordBody}");
        var filing = Assert.Single(Assert.IsType<JsonArray>(JsonNode.Parse(recordBody)?["values"]?["filings"], exactMatch: false))!;
        Assert.Equal((1, "2027-03-15", "t-TEST-0001-2026.xbrl", hash), ((int)filing["filingNo"]!, (string?)filing["on"], (string?)filing["file"]?["fileName"], (string?)filing["file"]?["sha256"]));
        Assert.Equal(downloaded, new UTF8Encoding(false).GetBytes((string?)filing["file"]?["content"] ?? ""));
        var (_, listBody, list) = await GetAsync(client, "/annual-reports");
        list.Dispose();
        var year = Assert.Single(Assert.IsType<JsonArray>(JsonNode.Parse(listBody)?["fiscalYears"], exactMatch: false), y => (string?)y?["start"] == "2026-01-01")!;
        Assert.Equal(hash, (string?)year["latestHash"]);
        var summary = Assert.Single(Assert.IsType<JsonArray>(year["filings"], exactMatch: false))!;
        Assert.Equal(("T-AR", hash), ((string?)summary["definition"], (string?)summary["sha256"]));
    }

    [Fact]
    public async Task AR60_the_page_is_a_view_in_the_finance_section_with_english_and_estonian_titles()
    {
        // [SCENARIO] AR60, AR73: page reporting.annual-report, for everyone with reporting.read.
        await using var app = await StartAsync();
        using var client = app.GetTestClient();

        var (status, body, response) = await GetAsync(client, "/views");
        response.Dispose();

        Assert.True(status == HttpStatusCode.OK, $"GET /views must answer 200; got {(int)status}: {body}");
        var root = JsonNode.Parse(body);
        var views = root as JsonArray ?? Assert.IsType<JsonArray>(root?["views"], exactMatch: false);
        var view = Assert.Single(views, v => (string?)v?["id"] == "reporting.annual-report")!;
        Assert.Equal(("page", "annual-report", "finance", "reporting.read"), ((string?)view["kind"], (string?)view["page"], (string?)view["section"]?["id"], (string?)view["scope"]));
        Assert.Equal(("Annual report", "Majandusaasta aruanne"), ((string?)view["title"]?["en"], (string?)view["title"]?["et"]));
    }
}
