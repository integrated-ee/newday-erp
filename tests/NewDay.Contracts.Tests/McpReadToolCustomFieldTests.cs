using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Sales;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/mcp-parity.md MP5 (#578 increment 2) on the real host with the in-memory kernel and every shipped module (no
/// Docker), following the custom-field host tests (<see cref="CustomFieldIsolationTests"/>): the demo company has the
/// custom field <c>territory</c> on customers and customer C carries <c>territory = North</c>. P reads over REST and over
/// MCP with the same caller (<see cref="ReaderCallerContext"/>, P and PMCP), so nothing is redacted between them.
/// <c>describe_read</c> answers the record <c>customer</c> exactly as the company's <c>GET /contracts</c> lists it, the MCP
/// tools that write a customer carry the field as the company's contracts do, and <c>get_record</c> answers C
/// exactly as <c>GET /records/customer/{id}</c> does. (The record read itself does not carry custom values today, on
/// either surface.)
/// </summary>
public sealed class McpReadToolCustomFieldTests
{
    private static readonly Guid CustomerC = new("00000000-0000-4000-8000-00000000c5f1");

    private static CancellationToken Ct => ToyHost.Ct;

    private static async Task<WebApplication> StartAsync()
    {
        var modules = global::NewDay.Server.Distribution.Modules().ToArray();
        var kernel = new InMemoryKernel(modules);
        var system = new CommandContext(DevelopmentCallerContext.Tenant, DevelopmentCallerContext.Company, new Actor("seed", ActorKind.System));
        Run(kernel, system, EstonianDemoCompany.Plan(DevelopmentCallerContext.Company.Value, 2026));
        var admin = new CommandContext(DevelopmentCallerContext.Tenant, DevelopmentCallerContext.Company, new Actor("admin", ActorKind.Person));
        Run(kernel, admin, CommandPlan.Of(new AddCustomField(Guid.NewGuid(), "customer", "territory", new Dictionary<string, string> { ["en"] = "Territory", ["et"] = "Territoorium" }, CustomFieldType.Text)));
        Run(kernel, system, CommandPlan.Of(new CreateCustomer(
            Guid.NewGuid(), CustomerC, "Põhja Puit OÜ", EstonianPostingGroups.Domestic, 14,
            VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic,
            Custom: CustomValues.Of(("territory", "North")))));

        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(kernel);
        builder.Services.AddSingleton<ICallerContext, ReaderCallerContext>();
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return app;
    }

    private static void Run(InMemoryKernel kernel, CommandContext context, CommandPlan plan)
    {
        var result = kernel.Execute(context, plan);
        Assert.True(result.Committed && result.Succeeded, "Test setup must commit; got " + KernelJson.Canonical(result.Errors));
    }

    private static async Task<JsonNode> RestAsync(WebApplication app, string path)
    {
        using var client = app.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.TryAddWithoutValidation(ReaderCallerContext.Header, "P");
        using var response = await client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {path}: {(int)response.StatusCode} {text}");
        return JsonNode.Parse(text)!;
    }

    private static async Task<McpClient> McpAsync(WebApplication app)
    {
        var http = app.GetTestClient();
        http.DefaultRequestHeaders.Add(ReaderCallerContext.Header, "PMCP");
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, ContractEndpoints.McpPath), TransportMode = HttpTransportMode.StreamableHttp },
            http,
            NullLoggerFactory.Instance,
            ownsHttpClient: true);
        return await McpClient.CreateAsync(transport, McpTestClient.Options(), null, Ct);
    }

    private static async Task<JsonObject> CallAsync(McpClient mcp, string tool, JsonObject arguments)
    {
        var args = arguments.ToDictionary(kv => kv.Key, kv => (object?)JsonSerializer.SerializeToElement(kv.Value), StringComparer.Ordinal);
        var result = await mcp.CallToolAsync(tool, args, null, null, Ct);
        Assert.False(result.IsError == true, $"{tool} must answer; got {string.Concat(result.Content.OfType<TextContentBlock>().Select(b => b.Text))}");
        return Obj(JsonSerializer.SerializeToNode(result.StructuredContent));
    }

    /// <summary>The members of a schema's <c>custom</c> object, or none.</summary>
    private static string[] CustomFields(JsonNode? schema) =>
        schema?["properties"]?["custom"]?["properties"] is JsonObject custom ? [.. custom.Select(p => p.Key)] : [];

    [Fact]
    public async Task MP5_describe_read_answers_the_record_customer_as_the_companys_contracts_list_it()
    {
        await using var app = await StartAsync();
        await using var mcp = await McpAsync(app);
        var contracts = Obj(await RestAsync(app, ContractEndpoints.ContractsPath));
        var listed = Arr(contracts["records"]).Select(Obj).Single(r => Str(r["entity"]) == "customer");

        var described = await CallAsync(mcp, "describe_read", new JsonObject { ["kind"] = "record", ["name"] = "customer" });

        Assert.True(JsonNode.DeepEquals(listed, described), $"describe_read must answer the company's /contracts entry.\n/contracts: {listed.ToJsonString()}\ndescribe_read: {described.ToJsonString()}");
    }

    [Fact]
    public async Task MP5_the_customer_tools_carry_the_custom_field_as_the_companys_contracts_do()
    {
        await using var app = await StartAsync();
        await using var mcp = await McpAsync(app);
        var metadata = Obj(await RestAsync(app, ContractEndpoints.ContractsPath));
        var create = Arr(metadata["commands"]).Select(Obj).Single(c => Str(c["name"]) == "customer.create");
        Assert.Contains("custom.territory", Arr(create["fields"]).Select(Obj).Select(f => Str(f["path"])));

        var tools = (await mcp.ListToolsAsync(new ListToolsRequestParams(), Ct)).Tools.ToDictionary(t => t.Name, StringComparer.Ordinal);

        Assert.Equal(["territory"], CustomFields(JsonSerializer.SerializeToNode(tools["customer_create"].InputSchema)));
        Assert.Equal(["territory"], CustomFields(JsonSerializer.SerializeToNode(tools["customer_update"].InputSchema)));
        Assert.Contains("get_record", tools.Keys);
        Assert.Contains("customer", Arr(JsonSerializer.SerializeToNode(tools["get_record"].InputSchema)?["properties"]?["entity"]?["enum"]).Select(e => Str(e)));
    }

    [Fact]
    public async Task MP5_get_record_answers_the_customer_of_a_company_with_custom_fields_exactly_as_REST()
    {
        await using var app = await StartAsync();
        await using var mcp = await McpAsync(app);
        var id = CustomerC.ToString("D");
        var rest = await RestAsync(app, "/records/customer/" + id);

        var record = await CallAsync(mcp, "get_record", new JsonObject { ["entity"] = "customer", ["id"] = id });

        Assert.True(JsonNode.DeepEquals(rest, record), $"get_record must answer the route's body.\nREST: {rest.ToJsonString()}\nMCP: {record.ToJsonString()}");
    }
}
