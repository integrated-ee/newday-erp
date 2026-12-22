using System.Net;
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
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/planning.md erratum PE13 (#492, the coordinator's ruling on question 1): the plan's header reaches REST and
/// MCP as the query <c>planning.plan</c>. On the real host with the PostgreSQL kernel and the shipped distribution,
/// <c>GET /queries/planning.plan</c> answers one row (scope, <c>asOf</c>, horizon, status, warnings, basis) whose basis is the
/// basis of the rows of <c>planning.requirements</c>; it refuses what the rows queries refuse (400, typed); and the agent's
/// read tool <c>planning_plan</c> (named as MRP86 names the plan tools) answers what the route answers. Only wire names are
/// used, so this compiles without the Planning module. Needs Docker.
/// </summary>
public sealed class PlanningPlanHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Scopes = "openid setup.admin customer.write sales.post";
    private const string Widget = "WIDGET";
    private const string Plant = "PLANT";
    private const string AsOf = "2026-12-07";

    private static readonly Guid Acme = new("00000000-0000-4000-8000-0000004920c1");

    private static string Query(string name, string filters) => $"/queries/{name}?{filters}";

    private static readonly string Filters = $"itemNo={Widget}&locationCode={Plant}&asOf={AsOf}";

    /// <summary>
    /// The demo company with PLANT, WIDGET (no BOM, so purchased; no sourcing, no stock) and a released sales order of
    /// WIDGET 5 requested 14 Dec: the plan is one purchase proposal without a vendor, warning planning.no-sourcing (MRP15,
    /// MRP35).
    /// </summary>
    private async Task<IdentityTestHost> StartAsync()
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: global::NewDay.Server.Distribution.Modules());
        try
        {
            var kernel = KernelOf(host);
            await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
            await GivenAsync(
                kernel,
                Demo,
                Customer(Acme, "Acme OÜ", "10000001"),
                new CreateLocation(Guid.NewGuid(), Plant, "Plant"),
                new CreateItem(Guid.NewGuid(), Widget, "Widget", "PCS", "GOODS"));
            var created = await kernel.ExecuteAsync(
                Seed(Demo),
                CommandPlan.Of(new CreateSalesOrder(Guid.NewGuid(), Acme, new DateOnly(2026, 12, 3), Plant, [new SalesOrderLineInput(Widget, 5m, 10.00m)], RequestedDate: new DateOnly(2026, 12, 14))),
                Ct);
            Assert.True(created.Committed, KernelJson.Canonical(created.Errors));
            var order = Assert.Single(created.Numbers, n => n.Series == OrderNumberSeries.SalesOrder).Value;
            await GivenAsync(kernel, Demo, new ReleaseSalesOrder(Guid.NewGuid(), order));
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    [Fact]
    public async Task PE13_GET_planning_plan_answers_one_row_with_the_header_and_the_rows_basis()
    {
        await using var host = await StartAsync();
        var token = (await host.SignInWebAsync(DevTenant.Accountant, Scopes)).RequireAccessToken();

        using var response = await GetAsync(host, Query("planning.plan", Filters), token, DemoId);
        var rows = Arr(await OkBodyAsync(response, "planning.plan"));
        Assert.False(response.Headers.Contains(ReadPaths.NextPageHeader), "planning.plan is one row: no next page.");
        var row = Obj(Assert.Single(rows));

        Assert.Equal(Widget, Str(row["itemNo"]));
        Assert.Equal(Plant, Str(row["locationCode"]));
        Assert.Equal(AsOf, Str(row["asOf"]));
        Assert.Equal(90, (int)row["horizonDays"]!);
        Assert.Equal("2027-03-07", Str(row["horizonEnd"]));
        var scope = Obj(Assert.Single(Arr(row["scope"])));
        Assert.Equal((Widget, 0), (Str(scope["itemNo"]), (int)scope["level"]!));
        Assert.Equal("proposed", Str(row["status"]));
        var warning = Obj(Assert.Single(Arr(row["warnings"])));
        Assert.Equal("planning.no-sourcing", Str(warning["code"]));
        Assert.Equal(Widget, Str(Obj(warning["args"])["item"]));
        var basis = Str(row["basis"]) ?? string.Empty;
        Assert.Matches("^[0-9a-f]{64}$", basis);

        var requirements = Arr(await OkAsync(host, Query("planning.requirements", Filters), token, DemoId)).Select(Obj).ToArray();
        Assert.NotEmpty(requirements);
        Assert.All(requirements, r => Assert.Equal(basis, Str(r["basis"])));
    }

    [Theory]
    [InlineData("locationCode=PLANT", "query.parameter-required", "itemNo")]
    [InlineData("itemNo=WIDGET", "query.parameter-required", "locationCode")]
    [InlineData("itemNo=WIDGET&locationCode=PLANT&horizonDays=0", "query.parameter-invalid", "horizonDays")]
    [InlineData("itemNo=NOPE&locationCode=PLANT", "item.not-found", "itemNo")]
    public async Task PE13_GET_planning_plan_refuses_what_the_rows_queries_refuse_with_400(string filters, string code, string field)
    {
        await using var host = await StartAsync();
        var token = (await host.SignInWebAsync(DevTenant.Accountant, Scopes)).RequireAccessToken();

        var plan = await RefusedAsync(host, Query("planning.plan", filters), token, DemoId, HttpStatusCode.BadRequest);
        var requirements = await RefusedAsync(host, Query("planning.requirements", filters), token, DemoId, HttpStatusCode.BadRequest);

        Assert.Equal((code, field), (plan.Code, plan.Field));
        Assert.Equal((requirements.Code, requirements.Field), (plan.Code, plan.Field));
    }

    [Fact]
    public async Task PE13_the_agents_planning_plan_tool_answers_what_the_route_answers()
    {
        await using var host = await StartAsync();
        var web = (await host.SignInWebAsync(DevTenant.Accountant, Scopes)).RequireAccessToken();
        var rest = Obj(Assert.Single(Arr(await OkAsync(host, Query("planning.plan", Filters), web, DemoId))));

        var agentToken = (await host.SignInMcpAsync(DevTenant.Accountant, Scopes)).RequireAccessToken();
        var http = host.App.GetTestClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", agentToken);
        await using var transport = new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, ContractEndpoints.McpPath), TransportMode = HttpTransportMode.StreamableHttp },
            http,
            NullLoggerFactory.Instance,
            ownsHttpClient: true);
        await using var mcp = await McpClient.CreateAsync(transport, McpTestOptions.Client(), null, Ct);

        var tools = (await mcp.ListToolsAsync(new ListToolsRequestParams(), Ct)).Tools;
        var tool = tools.SingleOrDefault(t => t.Name == "planning_plan")
            ?? throw new Xunit.Sdk.XunitException("tools/list has no planning_plan (PE13): " + string.Join(", ", tools.Select(t => t.Name).Where(n => n.StartsWith("planning", StringComparison.Ordinal))));
        Assert.True(tool.Annotations?.ReadOnlyHint, "planning_plan only reads.");
        var schema = JsonNode.Parse(tool.InputSchema.GetRawText())!.AsObject();
        var properties = Obj(schema["properties"]);
        foreach (var name in new[] { "itemNo", "locationCode", "asOf", "horizonDays" })
        {
            Assert.True(properties.ContainsKey(name), $"planning_plan takes {name}: {schema.ToJsonString()}");
        }

        Assert.Equal(["itemNo", "locationCode"], (schema["required"] as JsonArray ?? []).Select(n => (string?)n).Order(StringComparer.Ordinal));
        Assert.DoesNotContain("oneOf", schema.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("anyOf", schema.ToJsonString(), StringComparison.Ordinal);

        var result = await mcp.CallToolAsync(
            "planning_plan",
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["itemNo"] = JsonSerializer.SerializeToElement(Widget),
                ["locationCode"] = JsonSerializer.SerializeToElement(Plant),
                ["asOf"] = JsonSerializer.SerializeToElement(AsOf),
            },
            null,
            null,
            Ct);
        Assert.False(result.IsError == true, "planning_plan must answer.");
        var structured = JsonSerializer.SerializeToNode(result.StructuredContent);

        // A list read tool answers an object whose 'items' is the list (EndpointOperations); the one row is its only item.
        var answered = structured is JsonObject o && o["items"] is JsonArray items ? Assert.Single(items) : structured;
        Assert.True(JsonNode.DeepEquals(rest, answered), $"The tool must answer what the route answers.{Environment.NewLine}REST: {rest.ToJsonString()}{Environment.NewLine}MCP:  {structured?.ToJsonString()}");

        var refused = await mcp.CallToolAsync(
            "planning_plan",
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["itemNo"] = JsonSerializer.SerializeToElement(Widget) },
            null,
            null,
            Ct);
        Assert.True(refused.IsError == true, "planning_plan without locationCode is refused.");
        Assert.Contains("locationCode", JsonSerializer.Serialize(refused), StringComparison.Ordinal);
    }
}
