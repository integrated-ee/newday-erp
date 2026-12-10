using System.Net;
using System.Text;
using System.Text.Json;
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
/// docs/specs/mcp-parity.md decision 8 (#578 increment 1): a declared route authorized by a <b>command</b> is checked by
/// <see cref="ICommandAccessPolicy.Check"/> once, before its handler, and refuses exactly as <c>POST /commands/{command}</c>
/// refuses the same caller; its tool is listed exactly when the caller may run that command and a refused call is
/// refused before its arguments are read (GR32). An <b>agent-writable</b> route is a tool that is not read-only and runs the
/// route's own handler. And MP4's G-0 on the toy host: an agent that may do nothing sees only the fixed tools. No Docker.
/// </summary>
public sealed class McpParityServingTests
{
    private const string BalanceUrl = "/toy/balance/A-1";

    private static JsonObject TransferBody() => new() { ["account"] = "A-1", ["amount"] = 12.34m, ["note"] = "rent" };

    private static async Task<WebApplication> StartAsync(ToyParityRoutesModule routes, ICommandAccessPolicy policy, ICallerContext? callers = null, IKernel? kernel = null)
    {
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], [new ToyModule(), routes]);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(kernel ?? ToyKernel());
        builder.Services.AddSingleton<ICallerContext>(callers ?? FakeCallerContext.AgentForPerson());
        builder.Services.AddSingleton(policy);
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

    private static JsonObject SingleError(JsonNode? body) => Obj(Assert.Single(Arr(Obj(body)["errors"])));

    private static (string? Code, string? Message, string? Rule) Triple(JsonObject error) =>
        ((string?)error["code"], (string?)error["message"], (string?)error["rule"]);

    // ---- REST: MapContract checks the declared command once, before the handler -------------------------------------------

    [Fact]
    public async Task A_permitted_caller_gets_the_handlers_answer_after_exactly_one_command_check()
    {
        var routes = new ToyParityRoutesModule();
        var policy = CommandRulePolicy.PermitAll();
        await using var app = await StartAsync(routes, policy);
        using var client = app.GetTestClient();

        var (status, body) = await SendAsync(client, HttpMethod.Get, BalanceUrl);

        Assert.True(status == HttpStatusCode.OK, $"GET {BalanceUrl} must answer 200; got {(int)status}: {body?.ToJsonString()}");
        Assert.Equal("A-1", Str(Obj(body)["account"]));
        Assert.Equal(["get_toy_balance"], routes.Runs);
        Assert.Equal([("person-3", ActorKind.Person, ToyParityEndpoints.Command)], policy.Checked);
        Assert.Empty(policy.CheckedOperations);
    }

    [Fact]
    public async Task A_refused_caller_gets_403_with_exactly_the_error_POST_commands_gives_and_the_handler_does_not_run()
    {
        var routes = new ToyParityRoutesModule();
        var inner = ToyKernel();
        var kernel = new SpyKernel(inner);
        var policy = CommandRulePolicy.RefuseAll();
        await using var app = await StartAsync(routes, policy, kernel: kernel);
        using var client = app.GetTestClient();

        var (routeStatus, routeBody) = await SendAsync(client, HttpMethod.Get, BalanceUrl);
        var (commandStatus, commandBody) = await SendAsync(client, HttpMethod.Post, "/commands/" + ToyParityEndpoints.Command, Payloads.Deposit(Guid.NewGuid(), "A-1", 1m));

        Assert.Equal(HttpStatusCode.Forbidden, commandStatus);
        Assert.True(routeStatus == HttpStatusCode.Forbidden, $"GET {BalanceUrl} must answer 403; got {(int)routeStatus}: {routeBody?.ToJsonString()}");
        var expected = CommandRulePolicy.Refusal(ToyParityEndpoints.Command);
        Assert.Equal((expected.Code, expected.Message, expected.Rule), Triple(SingleError(routeBody)));
        Assert.Equal(Triple(SingleError(commandBody)), Triple(SingleError(routeBody)));
        Assert.Empty(routes.Runs);
        Assert.Empty(kernel.Calls);
    }

    [Fact]
    public async Task Without_a_caller_the_command_authorized_route_answers_401_and_the_handler_does_not_run()
    {
        var routes = new ToyParityRoutesModule();
        var policy = CommandRulePolicy.PermitAll();
        await using var app = await StartAsync(routes, policy, FakeCallerContext.Anonymous());
        using var client = app.GetTestClient();

        var (status, body) = await SendAsync(client, HttpMethod.Get, BalanceUrl);

        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Equal(AccessErrorCodes.Unauthenticated, Str(SingleError(body)["code"]));
        Assert.Empty(routes.Runs);
        Assert.Empty(policy.Checked);
    }

    [Fact]
    public async Task The_agent_writable_route_is_still_checked_by_its_operation_over_REST()
    {
        var routes = new ToyParityRoutesModule();
        var policy = new CommandRulePolicy((_, _) => true, (_, _) => false);
        await using var app = await StartAsync(routes, policy);
        using var client = app.GetTestClient();

        var (status, body) = await SendAsync(client, HttpMethod.Post, ToyParityEndpoints.TransferPath, TransferBody());

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal(CommandRulePolicy.OperationCode, Str(SingleError(body)["code"]));
        Assert.Empty(routes.Runs);
        Assert.Equal([("person-3", ActorKind.Person, ToyParityEndpoints.WriteOperation)], policy.CheckedOperations);
    }

    // ---- MCP tools/list: by the command, by the operation -----------------------------------------------------------------

    [Fact]
    public async Task Decision_10_the_agent_permitted_everything_sees_the_command_tools_the_fixed_tools_and_the_endpoint_tools_in_order()
    {
        await using var app = await StartAsync(new ToyParityRoutesModule(), CommandRulePolicy.PermitAll());
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var tools = await mcp.ListToolsAsync();

        Assert.Equal(
            ["toy_deposit", "toy_issue_invoice", "toy_open_account", "simulate", "explain", "execute_plan", "get_toy_balance", "post_toy_transfer", .. McpReadTools.Generic],
            tools.Select(t => t.Name).ToArray());
        Assert.True(tools.Single(t => t.Name == "get_toy_balance").Annotations?.ReadOnlyHint, "get_toy_balance only reads.");
        Assert.False(tools.Single(t => t.Name == "post_toy_transfer").Annotations?.ReadOnlyHint ?? true, "post_toy_transfer is agent-writable: not read-only.");
        Assert.False(tools.Single(t => t.Name == "execute_plan").Annotations?.ReadOnlyHint ?? true, "execute_plan commits.");
    }

    [Fact]
    public async Task A_command_authorized_tool_is_listed_exactly_when_the_agent_may_run_that_command()
    {
        // The agent may run toy.issue-invoice but not toy.deposit: get_toy_balance goes with toy_deposit, not with the
        // rest. The transfer's operation is permitted, so it stays.
        await using var app = await StartAsync(new ToyParityRoutesModule(), CommandRulePolicy.AgentCommands("toy.issue-invoice"));
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var names = (await mcp.ListToolsAsync()).Select(t => t.Name).ToArray();

        Assert.Equal(["toy_issue_invoice", "simulate", "explain", "execute_plan", "post_toy_transfer", .. McpReadTools.Generic], names);
    }

    [Fact]
    public async Task With_only_the_command_permitted_the_command_authorized_tool_is_listed()
    {
        await using var app = await StartAsync(new ToyParityRoutesModule(), CommandRulePolicy.AgentCommands(ToyParityEndpoints.Command));
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var names = (await mcp.ListToolsAsync()).Select(t => t.Name).ToArray();

        Assert.Equal(["toy_deposit", "simulate", "explain", "execute_plan", "get_toy_balance", "post_toy_transfer", .. McpReadTools.Generic], names);
    }

    [Fact]
    public async Task MP4_an_agent_that_may_do_nothing_sees_only_simulate_explain_and_execute_plan_with_the_same_schema()
    {
        // G-0 on the toy host: no command and no operation. simulate and execute_plan stay, and agree.
        await using var app = await StartAsync(new ToyParityRoutesModule(), CommandRulePolicy.NothingForAgents());
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var tools = await mcp.ListToolsAsync();

        // Increment 2: reads need membership only, so G-0 still sees the generic reads (decision 4).
        Assert.Equal(["simulate", "explain", "execute_plan", .. McpReadTools.Generic], tools.Select(t => t.Name).ToArray());
        Assert.True(
            JsonNode.DeepEquals(JsonSerializer.SerializeToNode(tools[0].InputSchema), JsonSerializer.SerializeToNode(tools[2].InputSchema)),
            "execute_plan is listed exactly as simulate is, with the same (empty) command choice.");
        var command = Obj(Obj(Obj(Obj(Obj(JsonSerializer.SerializeToNode(tools[2].InputSchema))["properties"])["steps"])["items"])["properties"])["command"];
        Assert.Empty(Obj(command)["enum"] is JsonArray values ? Strings(values) : []);
    }

    // ---- MCP tools/call: the command is checked before the arguments are read (GR32) --------------------------------------

    [Fact]
    public async Task A_permitted_call_answers_what_the_route_answers_with_one_command_check_for_the_agent()
    {
        var routes = new ToyParityRoutesModule();
        var policy = CommandRulePolicy.PermitAll();
        await using var app = await StartAsync(routes, policy);
        using var client = app.GetTestClient();
        var (_, rest) = await SendAsync(client, HttpMethod.Get, BalanceUrl);
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var result = await mcp.CallAsync("get_toy_balance", new JsonObject { ["account"] = "A-1" });

        Assert.False(result.IsError == true, "get_toy_balance must answer; got " + McpTestClient.Text(result));
        var structured = McpTestClient.Structured(result);
        Assert.True(JsonNode.DeepEquals(rest, structured), $"REST: {rest?.ToJsonString()} MCP: {structured.ToJsonString()}");
        Assert.Equal(["get_toy_balance", "get_toy_balance"], routes.Runs);
        Assert.Equal(1, policy.Checked.Count(c => c == ("agent-7", ActorKind.Agent, ToyParityEndpoints.Command)));
        Assert.Equal(1, policy.Checked.Count(c => c == ("person-3", ActorKind.Person, ToyParityEndpoints.Command)));
        Assert.Equal(2, policy.Checked.Count);
    }

    [Fact]
    public async Task A_refused_agent_with_bad_arguments_gets_the_command_policys_refusal_not_invalid_payload()
    {
        var routes = new ToyParityRoutesModule();
        var policy = CommandRulePolicy.NothingForAgents();
        await using var app = await StartAsync(routes, policy);
        await using var mcp = await McpTestClient.ConnectAsync(app);

        // No account (required) and an unknown argument: a refused agent learns nothing about its arguments.
        var result = await mcp.CallAsync("get_toy_balance", new JsonObject { ["extra"] = 1 });

        Assert.True(result.IsError, "A refused tool call is an error result.");
        var codes = ErrorCodes(McpTestClient.Structured(result));
        Assert.Contains(CommandRulePolicy.CommandCode, codes);
        Assert.DoesNotContain(ContractErrorCodes.InvalidPayload, codes);
        Assert.Empty(routes.Runs);
        Assert.Equal([("agent-7", ActorKind.Agent, ToyParityEndpoints.Command)], policy.Checked);
    }

    // ---- MCP tools/call: an agent-writable route runs its own handler -----------------------------------------------------

    [Fact]
    public async Task An_agent_writable_tool_call_sends_its_arguments_as_the_body_and_answers_what_the_route_answers()
    {
        var routes = new ToyParityRoutesModule();
        var policy = CommandRulePolicy.PermitAll();
        await using var app = await StartAsync(routes, policy);
        using var client = app.GetTestClient();
        var (status, rest) = await SendAsync(client, HttpMethod.Post, ToyParityEndpoints.TransferPath, TransferBody());
        Assert.Equal(HttpStatusCode.OK, status);
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var result = await mcp.CallAsync("post_toy_transfer", TransferBody());

        Assert.False(result.IsError == true, "post_toy_transfer must answer; got " + McpTestClient.Text(result));
        var structured = McpTestClient.Structured(result);
        Assert.True(JsonNode.DeepEquals(rest, structured), $"REST: {rest?.ToJsonString()} MCP: {structured.ToJsonString()}");
        Assert.Equal("amount=12.34;note=rent", Str(structured["echo"]));
        Assert.Equal(["post_toy_transfer", "post_toy_transfer"], routes.Runs);
        Assert.Equal(1, policy.CheckedOperations.Count(c => c == ("agent-7", ActorKind.Agent, ToyParityEndpoints.WriteOperation)));
    }

    [Fact]
    public async Task An_agent_refused_the_writable_routes_operation_is_refused_and_the_handler_does_not_run()
    {
        var routes = new ToyParityRoutesModule();
        await using var app = await StartAsync(routes, CommandRulePolicy.NothingForAgents());
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var result = await mcp.CallAsync("post_toy_transfer", TransferBody());

        Assert.True(result.IsError, "A refused tool call is an error result.");
        Assert.Contains(CommandRulePolicy.OperationCode, ErrorCodes(McpTestClient.Structured(result)));
        Assert.Empty(routes.Runs);
    }
}

/// <summary>
/// docs/specs/mcp-parity.md decision 7 and MP50 (#578 increment 1): the MCP tool <c>execute_plan</c> takes the plan
/// <c>simulate</c> takes and commits it as <c>POST /plans</c> does: exactly what the simulation showed, all steps or none,
/// once per plan id, and only the commands the caller may run. On the toy kernel, no Docker.
/// </summary>
public sealed class McpExecutePlanTests
{
    private const string ExecutePlan = "execute_plan";

    /// <summary>Open account B-9, then invoice it: two steps, the second sees the first and draws INV-0001.</summary>
    private static JsonObject TwoStepPlan(Guid planId)
    {
        var plan = Payloads.Plan(
            Payloads.Step("toy.open-account", Payloads.OpenAccount(Guid.NewGuid(), "B-9", "Bea")),
            Payloads.Step("toy_issue_invoice", Payloads.Invoice(Guid.NewGuid(), "B-9")));
        plan["planId"] = planId;
        return Payloads.Because(plan, "Month-end billing for Bea");
    }

    private static JsonObject Clone(JsonObject plan) => Obj(plan.DeepClone());

    [Fact]
    public async Task MP50_execute_plan_commits_exactly_what_simulate_showed()
    {
        var inner = ToyKernel();
        var log = inner.Log.Count;
        var kernel = new SpyKernel(inner);
        await using var app = await StartAsync(kernel, s => s.AddSingleton<ICallerContext>(FakeCallerContext.AgentForPerson()));
        await using var mcp = await McpTestClient.ConnectAsync(app);
        var plan = TwoStepPlan(Guid.NewGuid());

        var simulated = await mcp.CallAsync(McpToolSchema.SimulateTool, Clone(plan));
        Assert.False(simulated.IsError ?? false, McpTestClient.Text(simulated));
        var preview = McpTestClient.Result(simulated);
        Assert.Equal(log, inner.Log.Count);

        var executed = await mcp.CallAsync(ExecutePlan, Clone(plan));

        Assert.False(executed.IsError ?? false, McpTestClient.Text(executed));
        var committed = McpTestClient.Result(executed);
        Assert.Equal(ExecutionMode.Execute, committed.Mode);
        Assert.True(committed.Committed, "execute_plan commits.");
        Assert.False(committed.Duplicate, "The first execution is no duplicate.");
        Assert.Equal(["toy.open-account", "toy.issue-invoice"], committed.Steps.Select(s => s.Command).ToArray());
        Assert.Equal(preview.Steps.Count, committed.Steps.Count);
        foreach (var (simulatedStep, executedStep) in preview.Steps.Zip(committed.Steps))
        {
            Assert.Equal(Wire(simulatedStep.Events), Wire(executedStep.Events));
            Assert.Equal(Wire(simulatedStep.JournalEntries), Wire(executedStep.JournalEntries));
            Assert.Equal(Wire(simulatedStep.Numbers), Wire(executedStep.Numbers));
        }

        Assert.Equal("INV-0001", Assert.Single(committed.Steps[1].Numbers).Value);
        Assert.Equal(log + 2, inner.Log.Count);
        Assert.Equal(1L, inner.NumberSeries()[ToyModule.InvoiceSeries]);
        Assert.Equal(new ToyAccount("B-9", "Bea", AccountKind.SavingsPlus, 0m), inner.State<ToyAccount>(ToyModule.Account("B-9")));
        var execution = Assert.Single(kernel.Calls, c => c.Mode == ExecutionMode.Execute);
        Assert.Equal(new Actor("agent-7", ActorKind.Agent), execution.Context.Actor);
    }

    [Fact]
    public async Task MP50_execute_plan_answers_what_POST_plans_answers_for_the_same_plan()
    {
        var planId = Guid.NewGuid();
        var plan = TwoStepPlan(planId);

        var restKernel = ToyKernel();
        await using var restApp = await StartAsync(restKernel);
        using var client = restApp.GetTestClient();
        using var response = await PostAsync(client, "/plans", Clone(plan));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var rest = await ResultAsync(response);

        var mcpKernel = ToyKernel();
        await using var mcpApp = await StartAsync(mcpKernel);
        await using var mcp = await McpTestClient.ConnectAsync(mcpApp);
        var executed = await mcp.CallAsync(ExecutePlan, Clone(plan));
        Assert.False(executed.IsError ?? false, McpTestClient.Text(executed));
        var tool = McpTestClient.Result(executed);

        Assert.Equal((rest.PlanId, rest.Mode, rest.Committed, rest.Succeeded), (tool.PlanId, tool.Mode, tool.Committed, tool.Succeeded));
        Assert.Equal(planId, tool.PlanId);
        Assert.Equal(Wire(rest.Steps.Select(s => new { s.Command, s.Events, s.JournalEntries, s.Numbers }).ToArray()), Wire(tool.Steps.Select(s => new { s.Command, s.Events, s.JournalEntries, s.Numbers }).ToArray()));
        Assert.Equal(restKernel.Log.Count, mcpKernel.Log.Count);
    }

    [Fact]
    public async Task MP50_a_refused_step_refuses_the_plan_and_nothing_is_written()
    {
        var inner = ToyKernel();
        var log = inner.Log.Count;
        await using var app = await StartAsync(inner);
        await using var mcp = await McpTestClient.ConnectAsync(app);
        var plan = Payloads.Because(Payloads.Plan(
            Payloads.Step("toy.open-account", Payloads.OpenAccount(Guid.NewGuid(), "C-3", "Carol")),
            Payloads.Step("toy.issue-invoice", Payloads.Invoice(Guid.NewGuid(), "NOPE"))));

        var result = await mcp.CallAsync(ExecutePlan, plan);

        Assert.True(result.IsError, "A refused plan is an error result.");
        var refused = McpTestClient.Structured(result);
        Assert.Contains("toy.account-not-found", ErrorCodes(refused));
        Assert.NotEqual(true, refused["committed"]?.GetValue<bool>());
        Assert.Equal(log, inner.Log.Count);
        Assert.Null(inner.State<ToyAccount>(ToyModule.Account("C-3")));
        Assert.Empty(inner.Journal);
        Assert.Equal(0L, inner.NumberSeries()[ToyModule.InvoiceSeries]);
    }

    [Fact]
    public async Task MP50_executing_the_same_plan_id_again_returns_the_stored_result_and_writes_nothing_more()
    {
        var inner = ToyKernel();
        await using var app = await StartAsync(inner);
        await using var mcp = await McpTestClient.ConnectAsync(app);
        var plan = TwoStepPlan(Guid.NewGuid());

        var first = await mcp.CallAsync(ExecutePlan, Clone(plan));
        Assert.False(first.IsError ?? false, McpTestClient.Text(first));
        var log = inner.Log.Count;
        var journal = inner.Journal.Count;

        var again = await mcp.CallAsync(ExecutePlan, Clone(plan));

        Assert.False(again.IsError ?? false, McpTestClient.Text(again));
        var stored = McpTestClient.Result(again);
        Assert.True(stored.Duplicate, "The same plan id again is the stored result.");
        Assert.Equal(McpTestClient.Result(first).PlanId, stored.PlanId);
        Assert.Equal("INV-0001", Assert.Single(stored.Steps.Single(s => s.Command == "toy.issue-invoice").Numbers).Value);
        Assert.Equal(log, inner.Log.Count);
        Assert.Equal(journal, inner.Journal.Count);
        Assert.Equal(1L, inner.NumberSeries()[ToyModule.InvoiceSeries]);
    }

    [Fact]
    public async Task MP50_a_plan_with_a_command_the_agent_may_not_run_is_refused_by_the_policy_and_nothing_runs()
    {
        var kernel = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(kernel, s => s.AddSingleton<ICommandAccessPolicy>(new AllowOnlyPolicy(["toy.open-account"])));
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var result = await mcp.CallAsync(ExecutePlan, TwoStepPlan(Guid.NewGuid()));

        Assert.True(result.IsError, "A plan with a forbidden command is an error result.");
        Assert.Contains(AllowOnlyPolicy.Code, ErrorCodes(McpTestClient.Structured(result)));
        Assert.Empty(kernel.Calls);
    }

    [Fact]
    public async Task MP4_execute_plan_is_narrowed_to_the_callers_commands_exactly_as_simulate_is()
    {
        var policy = new AllowOnlyPolicy(["toy.deposit", "toy.open-account"]);
        await using var app = await StartAsync(ToyKernel(), s => s.AddSingleton<ICommandAccessPolicy>(policy));
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var tools = await mcp.ListToolsAsync();

        Assert.Equal(["toy_deposit", "toy_open_account", "simulate", "explain", ExecutePlan, .. McpReadTools.Generic], tools.Select(t => t.Name).ToArray());
        var schema = Obj(JsonSerializer.SerializeToNode(tools[4].InputSchema));
        Assert.True(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(tools[2].InputSchema), schema), "execute_plan's schema is simulate's for the same caller.");
        var command = Obj(Obj(Obj(Obj(schema["properties"])["steps"])["items"])["properties"])["command"];
        Assert.Equal(["toy.deposit", "toy.open-account"], Strings(Obj(command)["enum"]));
    }
}
