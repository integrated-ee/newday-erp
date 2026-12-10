using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts.Tests.Toy;
using NewDay.Host;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/generated-module-routes.md GR9–GR14 (#376): a declared route is authorized by its declared operation
/// through <see cref="ICommandAccessPolicy.CheckOperation"/> before its handler runs, <c>GET /me/commands</c> lists the
/// operation from the declarations, and an agent-readable route is an MCP read tool that runs the same handler. The toy
/// ledger module's handlers authorize nothing themselves. No Docker.
/// </summary>
public sealed class ModuleRouteServingTests
{
    private const string LedgerQuery = "from=2026-11-01&to=2026-11-30&knownAt=2026-11-30T10:00:00Z&dimension=DEPT:ADMIN&dimension=AREA:N&limit=5&kind=opening";

    private const string LedgerUrl = "/toy/ledger/A-1?" + LedgerQuery;

    private static JsonObject LedgerArguments() => new()
    {
        ["account"] = "A-1",
        ["from"] = "2026-11-01",
        ["to"] = "2026-11-30",
        ["knownAt"] = "2026-11-30T10:00:00Z",
        ["dimension"] = new JsonArray("DEPT:ADMIN", "AREA:N"),
        ["limit"] = 5,
        ["kind"] = "opening",
    };

    private static JsonObject ExplainBody() => new()
    {
        ["line"] = new JsonObject { ["account"] = "B-2", ["amount"] = 2.20m, ["postingDate"] = "2026-11-02" },
        ["maxLines"] = 3,
    };

    private static async Task<WebApplication> StartAsync(ToyLedgerRoutesModule routes, ICommandAccessPolicy policy, ICallerContext? callers = null)
    {
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], [new ToyModule(), routes]);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(ToyKernel());
        builder.Services.AddSingleton<ICallerContext>(callers ?? FakeCallerContext.AgentForPerson());
        builder.Services.AddSingleton<ICommandAccessPolicy>(policy);
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return app;
    }

    private static async Task<(HttpStatusCode Status, JsonNode? Body)> SendAsync(HttpClient client, HttpMethod method, string url, JsonObject? body = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        }

        using var response = await client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text));
    }

    private static async Task<JsonNode> OkAsync(HttpClient client, HttpMethod method, string url, JsonObject? body = null)
    {
        var (status, answer) = await SendAsync(client, method, url, body);
        Assert.True(status == HttpStatusCode.OK, $"{method} {url} must answer 200; got {(int)status}: {answer?.ToJsonString()}");
        return answer!;
    }

    private static JsonObject SingleError(JsonNode? body) => Obj(Assert.Single(Arr(Obj(body)["errors"])));

    // ---- GR9: the declared operation authorizes the route -----------------------------------------------------------------

    [Fact]
    public async Task GR9_a_permitted_caller_gets_the_handlers_answer_after_the_operation_check()
    {
        var routes = new ToyLedgerRoutesModule();
        var policy = OperationPolicy.PermitAll();
        await using var app = await StartAsync(routes, policy);
        using var client = app.GetTestClient();

        var body = Obj(await OkAsync(client, HttpMethod.Get, LedgerUrl));

        Assert.Equal("A-1", Str(body["account"]));
        Assert.Equal("from=2026-11-01;to=2026-11-30;knownAt=2026-11-30T10:00:00Z;dimension=DEPT:ADMIN|AREA:N;limit=5;kind=opening", Str(body["echo"]));
        Assert.Equal(["get_toy_ledger"], routes.Runs);
        // Exactly once: a route that also checked inside the handler, or twice in a filter chain, would log two refusals.
        Assert.Equal([("person-3", ActorKind.Person, ToyLedgerEndpoints.Operation)], policy.Checked);
    }

    // ---- GR10: refused and anonymous callers never reach the handler ------------------------------------------------------

    [Fact]
    public async Task GR10_a_refused_caller_gets_403_with_exactly_the_policys_error_and_the_handler_does_not_run()
    {
        var routes = new ToyLedgerRoutesModule();
        await using var app = await StartAsync(routes, OperationPolicy.RefuseAll());
        using var client = app.GetTestClient();

        foreach (var (method, url, body) in new (HttpMethod, string, JsonObject?)[]
        {
            (HttpMethod.Get, LedgerUrl, null),
            (HttpMethod.Get, ToyLedgerEndpoints.AccountsPath, null),
            (HttpMethod.Post, ToyLedgerEndpoints.ExplainPath, ExplainBody()),
            (HttpMethod.Post, ToyLedgerEndpoints.PreviewPath, ExplainBody()),
        })
        {
            var (status, answer) = await SendAsync(client, method, url, body);

            Assert.True(status == HttpStatusCode.Forbidden, $"{method} {url} must answer 403; got {(int)status}: {answer?.ToJsonString()}");
            var error = SingleError(answer);
            Assert.Equal((OperationPolicy.Code, "operation:" + ToyLedgerEndpoints.Operation), (Str(error["code"]), Str(error["rule"])));
        }

        Assert.Empty(routes.Runs);
    }

    [Fact]
    public async Task GR10_without_a_caller_the_route_answers_401_and_the_handler_does_not_run()
    {
        var routes = new ToyLedgerRoutesModule();
        await using var app = await StartAsync(routes, OperationPolicy.PermitAll(), FakeCallerContext.Anonymous());
        using var client = app.GetTestClient();

        var (status, answer) = await SendAsync(client, HttpMethod.Get, LedgerUrl);

        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Equal(AccessErrorCodes.Unauthenticated, Str(SingleError(answer)["code"]));
        Assert.Empty(routes.Runs);
    }

    // ---- GR11: GET /me/commands lists the declared operation -----------------------------------------------------------

    [Fact]
    public async Task GR11_me_commands_lists_the_declared_operation_once_when_the_policy_permits_it()
    {
        await using var app = await StartAsync(new ToyLedgerRoutesModule(), OperationPolicy.PermitAll());
        using var client = app.GetTestClient();

        var commands = Strings(Obj(await OkAsync(client, HttpMethod.Get, ReadPaths.MyCommands))["commands"]);

        Assert.Equal(1, commands.Count(c => c == ToyLedgerEndpoints.Operation));
        Assert.Contains("toy.deposit", commands);
    }

    [Fact]
    public async Task GR11_me_commands_leaves_the_operation_out_when_the_policy_refuses_it()
    {
        await using var app = await StartAsync(new ToyLedgerRoutesModule(), OperationPolicy.RefuseAll());
        using var client = app.GetTestClient();

        var commands = Strings(Obj(await OkAsync(client, HttpMethod.Get, ReadPaths.MyCommands))["commands"]);

        Assert.DoesNotContain(ToyLedgerEndpoints.Operation, commands);
        Assert.Contains("toy.deposit", commands);
    }

    // ---- GR12–GR14: MCP read tools run the same handler ----------------------------------------------------------------

    [Fact]
    public async Task GR12_the_agent_sees_the_agent_readable_routes_as_read_tools_and_not_the_preview()
    {
        await using var app = await StartAsync(new ToyLedgerRoutesModule(), OperationPolicy.PermitAll());
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var tools = await mcp.ListToolsAsync();

        Assert.Equal(
            ["toy_deposit", "toy_issue_invoice", "toy_open_account", "simulate", "explain", "execute_plan", "get_toy_ledger", "list_toy_accounts", "explain_toy_line", .. McpReadTools.Generic],
            tools.Select(t => t.Name).ToArray());
        foreach (var tool in tools.Where(t => t.Name is "get_toy_ledger" or "list_toy_accounts" or "explain_toy_line"))
        {
            Assert.True(tool.Annotations?.ReadOnlyHint, $"{tool.Name} only reads.");
        }
    }

    [Fact]
    public async Task GR12_a_tool_call_answers_what_the_route_answers_for_the_same_input_checked_for_the_agent()
    {
        var routes = new ToyLedgerRoutesModule();
        var policy = OperationPolicy.PermitAll();
        await using var app = await StartAsync(routes, policy);
        using var client = app.GetTestClient();
        var rest = await OkAsync(client, HttpMethod.Get, LedgerUrl);
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var result = await mcp.CallAsync("get_toy_ledger", LedgerArguments());

        Assert.False(result.IsError == true, "get_toy_ledger must answer; got " + McpTestClient.Text(result));
        var structured = McpTestClient.Structured(result);
        Assert.True(JsonNode.DeepEquals(rest, structured), $"The tool must answer the route's body.{Environment.NewLine}REST: {rest.ToJsonString()}{Environment.NewLine}MCP:  {structured.ToJsonString()}");
        Assert.Equal(["get_toy_ledger", "get_toy_ledger"], routes.Runs);
        // Exactly once each: the REST request with the person, the tool call with the agent (tools/list asks Permits, not Check).
        Assert.Equal(1, policy.Checked.Count(c => c == ("person-3", ActorKind.Person, ToyLedgerEndpoints.Operation)));
        Assert.Equal(1, policy.Checked.Count(c => c == ("agent-7", ActorKind.Agent, ToyLedgerEndpoints.Operation)));
        Assert.Equal(2, policy.Checked.Count);
    }

    [Fact]
    public async Task GR13_an_array_answer_is_wrapped_as_items()
    {
        await using var app = await StartAsync(new ToyLedgerRoutesModule(), OperationPolicy.PermitAll());
        using var client = app.GetTestClient();
        var rest = await OkAsync(client, HttpMethod.Get, ToyLedgerEndpoints.AccountsPath);
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var result = await mcp.CallAsync("list_toy_accounts", new JsonObject());

        Assert.False(result.IsError == true, "list_toy_accounts must answer; got " + McpTestClient.Text(result));
        var structured = McpTestClient.Structured(result);
        Assert.Equal(["items"], Keys(structured));
        Assert.True(JsonNode.DeepEquals(rest, structured["items"]), $"items must be the route's array. REST: {rest.ToJsonString()} MCP: {structured.ToJsonString()}");
        Assert.Equal(2, Arr(structured["items"]).Count);
    }

    [Fact]
    public async Task GR13_a_POST_tool_sends_its_arguments_as_the_body()
    {
        await using var app = await StartAsync(new ToyLedgerRoutesModule(), OperationPolicy.PermitAll());
        using var client = app.GetTestClient();
        var rest = await OkAsync(client, HttpMethod.Post, ToyLedgerEndpoints.ExplainPath, ExplainBody());
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var result = await mcp.CallAsync("explain_toy_line", ExplainBody());

        Assert.False(result.IsError == true, "explain_toy_line must answer; got " + McpTestClient.Text(result));
        var structured = McpTestClient.Structured(result);
        Assert.True(JsonNode.DeepEquals(rest, structured), $"REST: {rest.ToJsonString()} MCP: {structured.ToJsonString()}");
        Assert.Equal("maxLines=3", Str(structured["echo"]));
    }

    [Fact]
    public async Task GR13_a_route_refusal_is_an_error_result_with_the_routes_errors()
    {
        // The handler's own 400 (from is missing) reaches the agent as the same typed error.
        await using var app = await StartAsync(new ToyLedgerRoutesModule(), OperationPolicy.PermitAll());
        await using var mcp = await McpTestClient.ConnectAsync(app);
        var arguments = LedgerArguments();
        arguments.Remove("from");

        var result = await mcp.CallAsync("get_toy_ledger", arguments);

        Assert.True(result.IsError, "A call without a required argument is an error result.");
        Assert.Contains(ContractErrorCodes.InvalidPayload, ErrorCodes(McpTestClient.Structured(result)));
    }

    [Fact]
    public async Task GR14_an_agent_the_policy_refuses_sees_no_toy_tool_and_its_call_runs_nothing()
    {
        var routes = new ToyLedgerRoutesModule();
        await using var app = await StartAsync(routes, OperationPolicy.PeopleOnly());
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var tools = (await mcp.ListToolsAsync()).Select(t => t.Name).ToArray();
        var result = await mcp.CallAsync("get_toy_ledger", LedgerArguments());

        Assert.Equal(["toy_deposit", "toy_issue_invoice", "toy_open_account", "simulate", "explain", "execute_plan", .. McpReadTools.Generic], tools);
        Assert.True(result.IsError, "A refused tool call is an error result.");
        Assert.Contains(OperationPolicy.Code, ErrorCodes(McpTestClient.Structured(result)));
        Assert.Empty(routes.Runs);
    }

    [Fact]
    public async Task GR14_a_route_for_people_is_no_tool_even_by_name()
    {
        var routes = new ToyLedgerRoutesModule();
        await using var app = await StartAsync(routes, OperationPolicy.PermitAll());
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var called = false;
        try
        {
            var result = await mcp.CallAsync("preview_toy_ledger", ExplainBody());
            called = result.IsError != true;
        }
        catch (Exception e) when (e is not Xunit.Sdk.XunitException)
        {
            // An unknown tool may also be a protocol error; either way it is not served.
        }

        Assert.False(called, "preview_toy_ledger is not agent-readable, so no tool may run it.");
        Assert.DoesNotContain("preview_toy_ledger", routes.Runs);
    }

    // ---- GR32: the operation is checked before the arguments are read ----------------------------------------------------

    [Fact]
    public async Task GR32_a_refused_agent_with_bad_arguments_gets_the_policys_refusal_not_invalid_payload()
    {
        var routes = new ToyLedgerRoutesModule();
        await using var app = await StartAsync(routes, OperationPolicy.PeopleOnly());
        await using var mcp = await McpTestClient.ConnectAsync(app);
        var arguments = LedgerArguments();
        arguments.Remove("from");
        arguments["extra"] = 1;

        var result = await mcp.CallAsync("get_toy_ledger", arguments);

        Assert.True(result.IsError, "A refused tool call is an error result.");
        var codes = ErrorCodes(McpTestClient.Structured(result));
        Assert.Contains(OperationPolicy.Code, codes);
        Assert.DoesNotContain(ContractErrorCodes.InvalidPayload, codes);
        Assert.Empty(routes.Runs);
    }

    [Fact]
    public async Task GR32_a_refused_REST_caller_with_a_bad_query_gets_the_policys_refusal()
    {
        var routes = new ToyLedgerRoutesModule();
        await using var app = await StartAsync(routes, OperationPolicy.RefuseAll());
        using var client = app.GetTestClient();

        var (status, answer) = await SendAsync(client, HttpMethod.Get, "/toy/ledger/A-1?limit=five");

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal(OperationPolicy.Code, Str(SingleError(answer)["code"]));
        Assert.Empty(routes.Runs);
    }

    // ---- GR30: a declared route mapped without MapContract is not served as a tool ------------------------------------

    [Fact]
    public async Task GR30_a_tool_call_to_a_route_mapped_without_MapContract_is_refused_and_runs_nothing()
    {
        var module = new UncheckedRouteModule();
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], [new ToyModule(), module]);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(ToyKernel());
        builder.Services.AddSingleton<ICallerContext>(FakeCallerContext.AgentForPerson());
        builder.Services.AddSingleton<ICommandAccessPolicy>(OperationPolicy.PermitAll());
        await using var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var called = false;
        string[] codes = [];
        try
        {
            var result = await mcp.CallAsync(UncheckedRouteModule.OperationId, new JsonObject());
            called = result.IsError != true;
            codes = !called && result.StructuredContent is not null && McpTestClient.Structured(result)["errors"] is not null
                ? ErrorCodes(McpTestClient.Structured(result))
                : [];
        }
        catch (Exception e) when (e is not Xunit.Sdk.XunitException)
        {
            // A protocol error is not the typed refusal the spec asks for; the assertions below report it.
        }

        Assert.False(called, "A route whose operation nothing checks must not be served as a tool.");
        Assert.Contains(UncheckedRouteModule.RefusalCode, codes);
        Assert.Equal(0, module.Runs);
    }
}
