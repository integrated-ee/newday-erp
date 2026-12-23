using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using ModelContextProtocol.Client;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing;
using static NewDay.Host.Tests.Identity.ReadSurface;
using static NewDay.Host.Tests.McpAgentSession;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/production-web.md PW139 (#910) on the real host: identity, the PostgreSQL kernel, the shipped distribution and both
/// hosted cost workers. A person puts out over REST; the admin's agent reverses, puts out again and closes over MCP; REST and MCP
/// show and explain the same reversal difference. Needs Docker.
/// </summary>
public sealed class ReversalDifferenceHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Screw = "SCREW";
    private const string Kit = "KIT";
    private const string Plant = "PLANT";

    [Fact]
    public async Task PW139_REST_and_MCP_show_and_explain_the_reversal_difference_of_an_order_the_hosted_workers_costed()
    {
        // [SCENARIO] PW139: 10 kits for 10.00; 4 put out at 4.00 and issued, 4 others received at 2.00; the output reversed, which takes
        // those for 8.00; 10 put out; closed.
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(
            await postgres.CreateDatabaseAsync(),
            modules: [.. global::NewDay.Server.Distribution.Modules()],
            settings: ["Costing:PollInterval=00:00:00.100", "ProductionCosting:PollInterval=00:00:00.100"]);
        await GivenCompanyAsync(host);
        await SetAgentCommandsAsync(host, commands => [.. commands, "production.*"]);
        var scopes = $"openid {NewDayScopes.ProductionOrder} {NewDayScopes.ProductionPost} {NewDayScopes.ProductionClose}";
        var person = (await host.SignInWebAsync(DevTenant.Admin, scopes)).RequireAccessToken();
        var agent = (await host.SignInMcpAsync(DevTenant.Admin, scopes)).RequireAccessToken();
        await using var mcp = await ConnectAsync(host, agent, DemoId);

        // The person, over REST.
        Task<CommandResult> PostAsync(string command, JsonObject body) => PostCommandAsync(host, person, command, Body(body), DemoId);
        var created = await PostAsync("production.create-order", new JsonObject { ["itemNo"] = Kit, ["locationCode"] = Plant, ["startDate"] = "2026-11-02", ["quantity"] = 10 });
        var order = Number(created, ProductionNumberSeries.Order);
        await PostAsync("production.release-order", new JsonObject { ["orderNo"] = order, ["postingDate"] = "2026-11-02" });
        await PostAsync("production.post-consumption", new JsonObject { ["orderNo"] = order, ["postingDate"] = "2026-11-02", ["lines"] = new JsonArray(new JsonObject { ["componentLineNo"] = 1, ["quantity"] = 100 }) });
        var output = Number(await PostAsync("production.post-output", Output(order, "2026-11-03", 4)), ProductionNumberSeries.Posting);
        await GivenAsync(KernelOf(host), Demo, new PostStockIssue(Guid.NewGuid(), new DateOnly(2026, 11, 4), Plant, [new StockIssueLine(Kit, 4m)]));
        await GivenAsync(KernelOf(host), Demo, new PostStockReceipt(Guid.NewGuid(), new DateOnly(2026, 11, 5), Plant, [new StockReceiptLine(Kit, 4m, 2.00m)]));

        // The agent, over MCP.
        await CallCommandAsync(mcp, "production_reverse_posting", new JsonObject { ["documentNo"] = output, ["postingDate"] = "2026-11-06" });
        await CallCommandAsync(mcp, "production_post_output", Output(order, "2026-11-07", 10));
        await AssertSameOnBothAsync(open: true);
        await CallCommandAsync(mcp, "production_close_order", new JsonObject { ["orderNo"] = order, ["postingDate"] = "2026-11-10" });
        await AssertSameOnBothAsync(open: false);

        // Both explain what is booked: which output was reversed, what it was posted at and what the units taken cost.
        using var rest = await ExplainAsync(host, agent, new JsonObject { ["kind"] = "balance", ["account"] = "4059" });
        await AssertSameAsRestAsync(rest, await CallAsync(mcp, "explain", new JsonObject { ["kind"] = "balance", ["account"] = "4059" }), "explain 4059");
        var explained = Obj(await OkBodyAsync(rest, "POST /explain"));
        var line = Obj(Assert.Single(Arr(Obj(Assert.Single(Arr(explained["entries"])))["lines"])));
        Assert.Equal(4.00m, Dec(line["amount"]));
        Assert.Equal([$"{output} ({order}, {Kit}, 2026-11-06)", "4.00", "8.00"], new[] { "production.reversed-output", "production.reversed-output-posted", "production.reversed-output-cost" }.Select(code => Str(Find(line["facts"], "code", code)["value"])));

        // The order record, its WIP row and its unit costs, once the workers have costed the order: 4.00, in WIP while it is open.
        async Task AssertSameOnBothAsync(bool open)
        {
            var record = await CostedAsync(host, agent, order, wip: open ? 4.00m : 0.00m);
            Assert.Equal((open ? "released" : "closed", 4.00m, 14.00m), (Str(record["status"])!, Dec(record["reversalDifference"]), Dec(record["charged"])));

            using var restRecord = await GetAsync(host, RecordPath(order), agent, DemoId);
            await AssertSameAsRestAsync(restRecord, await CallAsync(mcp, "get_record", new JsonObject { ["entity"] = "production-order", ["id"] = order }), "the record");
            var wip = Assert.Single(await RowsAsync("production.wip", "closed", open ? "false" : "true"));
            Assert.Equal((order, 4.00m, open ? 4.00m : 0.00m), (Str(wip["orderNo"])!, Dec(wip["reversalDifference"]), Dec(wip["wip"])));
            var units = await RowsAsync("production.unit-costs", "orderNo", order);
            var reversed = Assert.Single(units, u => Str(u["documentNo"]) == output);
            Assert.Equal((4.00m, "2026-11-06", 0.00m), (Dec(reversed["reversalDifference"]), Str(reversed["reversedOn"])!, Dec(reversed["attributed"])));
            Assert.Equal(10.00m, Dec(Assert.Single(units, u => u != reversed)["attributed"]));
        }

        async Task<JsonObject[]> RowsAsync(string query, string filter, string value)
        {
            using var rows = await GetAsync(host, $"/queries/{query}?{filter}={value}", agent, DemoId);
            await AssertSameAsRestAsync(rows, await CallAsync(mcp, "query", new JsonObject { ["name"] = query, ["params"] = new JsonObject { [filter] = new JsonArray(value) } }), query);
            return [.. Arr(await OkBodyAsync(rows, query)).Select(Obj)];
        }
    }

    /// <summary>The demo company with the manufacturing setups, a FIFO screw at 0.10 (100 on hand) and a FIFO kit of 10 screws.</summary>
    private static async Task GivenCompanyAsync(IdentityTestHost host)
    {
        var kernel = KernelOf(host);
        await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
        string[] expenses = ["4051", "4052", "4053", "4054", "4055", "4056", "4057", "4058", "4059", "4410", "4420", "4440", "4450"];
        await GivenAsync(kernel, Demo, [.. expenses.Select(no => new CreateAccount(Guid.NewGuid(), no, "Tootmine " + no, AccountCategory.Expense))]);
        await GivenAsync(
            kernel,
            Demo,
            Setup("GOODS"),
            Setup("PRODUCTS"),
            new SetManufacturingSettings(Guid.NewGuid(), "4410", "4420", CapitalisationAccount: "4450"),
            new CreateLocation(Guid.NewGuid(), Plant, "Plant"),
            new CreateItem(Guid.NewGuid(), Screw, "Screw", "PCS", "GOODS", ItemTracking.None, CostingMethod.Fifo),
            new CreateItem(Guid.NewGuid(), Kit, "Kit", "PCS", "PRODUCTS", ItemTracking.None, CostingMethod.Fifo),
            new SaveBomVersion(Guid.NewGuid(), Kit, "V1", new DateOnly(2026, 10, 1), [new BomLine(Screw, 10m, 0m)]),
            new CertifyBomVersion(Guid.NewGuid(), Kit, "V1"),
            new PostStockReceipt(Guid.NewGuid(), new DateOnly(2026, 11, 1), Plant, [new StockReceiptLine(Screw, 100m, 0.10m)]));

        static SetManufacturingPostingSetup Setup(string group) =>
            new(Guid.NewGuid(), group, "1520", "4051", "4052", "4053", "4054", "4055", "4056", "4057", "4058", "4059", "4440");
    }

    private static string Number(CommandResult result, string series) => Assert.Single(result.Steps.SelectMany(s => s.Numbers), n => n.Series == series).Value;

    private static JsonObject Output(string order, string date, decimal quantity) =>
        new() { ["orderNo"] = order, ["postingDate"] = date, ["lines"] = new JsonArray(new JsonObject { ["quantity"] = quantity }) };

    private static JsonObject Body(JsonObject body)
    {
        body["commandId"] = Guid.NewGuid();
        return body;
    }

    private static async Task CallCommandAsync(McpClient mcp, string tool, JsonObject body)
    {
        var result = await CallAsync(mcp, tool, Because(Body(body)));
        Assert.False(result.IsError == true, $"{tool}: {Text(result)}");
        Assert.True(Structured(result)["committed"]?.GetValue<bool>(), $"{tool} must commit: {Text(result)}");
    }

    private static string RecordPath(string order) => "/records/production-order/" + order;

    /// <summary>The order's values once the hosted workers have costed it; fails after a minute.</summary>
    private static async Task<JsonObject> CostedAsync(IdentityTestHost host, string token, string order, decimal wip)
    {
        for (var until = DateTimeOffset.UtcNow.AddMinutes(1); ; await Task.Delay(100, Ct))
        {
            var values = Obj(Obj(await OkAsync(host, RecordPath(order), token, DemoId))["values"]);
            if (!values["costPending"]!.GetValue<bool>() && Dec(values["wip"]) == wip)
            {
                return values;
            }

            Assert.True(DateTimeOffset.UtcNow < until, $"The hosted workers did not cost {order} to a WIP of {wip} within a minute: {values.ToJsonString()}");
        }
    }

    private static async Task<HttpResponseMessage> ExplainAsync(IdentityTestHost host, string token, JsonObject target)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, ContractEndpoints.ExplainPath)
        {
            Content = new StringContent(new JsonObject { ["target"] = target }.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        return await host.Client.SendAsync(request, Ct);
    }
}
