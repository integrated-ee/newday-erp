using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using NewDay.Contracts.Tests.Toy;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;
using KernelExplainRequest = NewDay.Kernel.ExplainRequest;
using KernelExplainService = NewDay.Kernel.IExplainService;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Issue #107: external agents use the MCP server (official C# SDK client, Streamable HTTP, over
/// TestServer). Same caller, policy and kernel as REST, so an agent can do nothing a REST client could not.
/// </summary>
public sealed class McpToolListTests
{
    [Fact]
    public async Task Tools_list_has_one_tool_per_command_then_simulate_and_explain_with_provider_safe_schemas()
    {
        // [SCENARIO] What the agent sees is the generated tool list: names, titles, the warning that a
        // command tool commits, annotations, and schemas every provider accepts.
        await using var app = await StartAsync(ToyKernel());
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var tools = await mcp.ListToolsAsync();

        Assert.Equal(
            new[] { "toy_deposit", "toy_issue_invoice", "toy_open_account", "simulate", "explain", "execute_plan" }.Concat(McpReadTools.Generic).ToArray(), // mcp-parity decision 10 (#578 increment 2)
            tools.Select(t => t.Name).ToArray());
        foreach (var tool in tools)
        {
            Assert.Matches(ProviderSchema.ToolName(), tool.Name);
            ProviderSchema.AssertSafe(JsonSerializer.SerializeToNode(tool.InputSchema), tool.Name);
        }

        var deposit = tools[0];
        Assert.Equal("Deposit", deposit.Title);
        Assert.Contains("Deposits money into an account.", deposit.Description, StringComparison.Ordinal);
        Assert.Contains("simulate", deposit.Description, StringComparison.Ordinal);
        Assert.False(deposit.Annotations?.ReadOnlyHint, "A command tool changes state.");
        Assert.True(deposit.Annotations?.IdempotentHint, "Retrying with the same commandId is safe.");
        Assert.True(tools[3].Annotations?.ReadOnlyHint, "simulate never commits.");
        Assert.True(tools[4].Annotations?.ReadOnlyHint, "explain never commits.");
        var amount = Obj(Obj(Obj(JsonSerializer.SerializeToNode(deposit.InputSchema))["properties"])["amount"]);
        Assert.Equal(new[] { "number" }, Types(amount["type"]));
    }

    [Fact]
    public async Task I4_an_agent_sees_only_the_commands_its_scopes_allow_plus_simulate_and_explain()
    {
        // [SCENARIO] I4: an agent registered with the accountant's scopes must not even see the tools
        // it may not run; simulate's command enum is narrowed the same way.
        var policy = new AllowOnlyPolicy(["toy.deposit", "toy.open-account"]);
        await using var app = await StartAsync(ToyKernel(), s => s.AddSingleton<ICommandAccessPolicy>(policy));
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var tools = await mcp.ListToolsAsync();

        Assert.Equal(new[] { "toy_deposit", "toy_open_account", "simulate", "explain", "execute_plan" }.Concat(McpReadTools.Generic).ToArray(), tools.Select(t => t.Name).ToArray()); // mcp-parity decision 10 (#578 increment 2)
        var simulate = Obj(JsonSerializer.SerializeToNode(tools[2].InputSchema));
        var command = Obj(Obj(Obj(Obj(simulate["properties"])["steps"])["items"])["properties"])["command"];
        Assert.Equal(new[] { "toy.deposit", "toy.open-account" }, Strings(Obj(command)["enum"]));
    }

    [Fact]
    public async Task I4_calling_a_tool_the_policy_refuses_is_an_error_with_the_policy_code_and_nothing_executes()
    {
        // [SCENARIO] Hiding a tool is not enough: an agent that calls it by name anyway gets the
        // policy's refusal, and no invoice number is drawn.
        var inner = ToyKernel();
        var log = inner.Log.Count;
        var kernel = new SpyKernel(inner);
        await using var app = await StartAsync(kernel, s => s.AddSingleton<ICommandAccessPolicy>(new AllowOnlyPolicy(["toy.deposit"])));
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var result = await mcp.CallAsync("toy_issue_invoice", Payloads.Invoice(Guid.NewGuid(), "A-1"));

        Assert.True(result.IsError, "A refused tool call is an error result.");
        Assert.Equal(new[] { AllowOnlyPolicy.Code }, ErrorCodes(McpTestClient.Structured(result)));
        Assert.Empty(kernel.Calls);
        Assert.Equal(log, inner.Log.Count);
        Assert.Equal(0L, inner.NumberSeries()[ToyModule.InvoiceSeries]);
    }

    [Fact]
    public async Task I4_simulating_a_command_the_policy_refuses_is_an_error_and_nothing_is_simulated()
    {
        // [SCENARIO] simulate is always listed, but it may not be used to preview commands the agent
        // may not run (a preview leaks numbers, amounts and accounts).
        var kernel = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(kernel, s => s.AddSingleton<ICommandAccessPolicy>(new AllowOnlyPolicy(["toy.deposit"])));
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var result = await mcp.CallAsync(McpToolSchema.SimulateTool, Payloads.Plan(
            Payloads.Step("toy_issue_invoice", Payloads.Invoice(Guid.NewGuid(), "A-1"))));

        Assert.True(result.IsError, "Simulating a forbidden command is an error result.");
        Assert.Contains(AllowOnlyPolicy.Code, ErrorCodes(McpTestClient.Structured(result)));
        Assert.Empty(kernel.Calls);
    }
}

public sealed class McpSimulateAndExecuteTests
{
    [Fact]
    public async Task M2_simulate_returns_the_journal_lines_writes_nothing_and_previews_the_number_without_consuming_it()
    {
        // [SCENARIO] M2: "Simulate an invoice" through MCP shows credit revenue 3000 150.00 / debit
        // receivables 1100 150.00 under number INV-0001; nothing is written, so the real execution
        // afterwards still gets INV-0001 (gapless numbering).
        var inner = ToyKernel();
        var log = inner.Log.Count;
        var kernel = new SpyKernel(inner);
        await using var app = await StartAsync(kernel);
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var simulated = await mcp.CallAsync(McpToolSchema.SimulateTool, Payloads.Plan(
            Payloads.Step("toy.issue-invoice", Payloads.Invoice(Guid.NewGuid(), "A-1"))));

        Assert.False(simulated.IsError ?? false, McpTestClient.Text(simulated));
        var preview = McpTestClient.Result(simulated);
        Assert.Equal(ExecutionMode.Simulate, preview.Mode);
        Assert.False(preview.Committed, "A simulation never commits.");
        var step = Assert.Single(preview.Steps);
        var entry = Assert.Single(step.JournalEntries);
        Assert.Equal("INV-0001", entry.DocumentNo);
        Assert.Equal(new[] { ("3000", -150.00m), ("1100", 150.00m) }, entry.Lines.Select(l => (l.Account, l.Amount)).ToArray());
        Assert.Equal("INV-0001", Assert.Single(step.Numbers).Value);
        Assert.Equal(log, inner.Log.Count);
        Assert.Empty(inner.Journal);
        Assert.Equal(0L, inner.NumberSeries()[ToyModule.InvoiceSeries]);
        Assert.Equal(ExecutionMode.Simulate, Assert.Single(kernel.Calls).Mode);

        var executed = await mcp.CallAsync("toy_issue_invoice", Payloads.Because(Payloads.Invoice(Guid.NewGuid(), "A-1")));

        Assert.False(executed.IsError ?? false, McpTestClient.Text(executed));
        var committed = McpTestClient.Result(executed);
        Assert.True(committed.Committed, "Calling the command tool commits.");
        Assert.Equal("INV-0001", Assert.Single(Assert.Single(committed.Steps).Numbers).Value);
        Assert.Equal("INV-0001", Assert.Single(inner.Journal).Entry.DocumentNo);
    }

    [Fact]
    public async Task The_text_content_carries_the_same_json_as_the_structured_content()
    {
        // [SCENARIO] Clients that ignore structured content (many do) read the one text block; it
        // must say the same thing.
        await using var app = await StartAsync(ToyKernel());
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var result = await mcp.CallAsync("toy_deposit", Payloads.Because(Payloads.Deposit(Guid.NewGuid(), "A-1", 3m)));

        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
        Assert.True(JsonNode.DeepEquals(McpTestClient.Structured(result), JsonNode.Parse(text)), "Text and structured content must be the same JSON.");
    }

    [Fact]
    public async Task A_refused_command_tool_call_is_an_error_carrying_the_typed_error()
    {
        // [SCENARIO] The agent reads code, field and suggestion to recover (open the account first).
        var inner = ToyKernel();
        var log = inner.Log.Count;
        await using var app = await StartAsync(inner);
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var result = await mcp.CallAsync("toy_deposit", Payloads.Because(Payloads.Deposit(Guid.NewGuid(), "NOPE", 3m)));

        Assert.True(result.IsError, "A refused command is an error result.");
        var error = Assert.Single(McpTestClient.Result(result).Errors);
        Assert.Equal(("toy.account-not-found", "accountNo", "toy.open-account"), (error.Code, error.Field, error.Suggestion?.Command));
        Assert.Equal(log, inner.Log.Count);
    }

    [Fact]
    public async Task A_simulated_plan_with_a_refused_step_is_an_error_and_writes_nothing()
    {
        // [SCENARIO] The preview of an impossible plan must look like a failure to the agent.
        var inner = ToyKernel();
        var log = inner.Log.Count;
        await using var app = await StartAsync(inner);
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var result = await mcp.CallAsync(McpToolSchema.SimulateTool, Payloads.Plan(
            Payloads.Step("toy_deposit", Payloads.Deposit(Guid.NewGuid(), "NOPE", 3m))));

        Assert.True(result.IsError, "A refused simulation is an error result.");
        Assert.Contains("toy.account-not-found", ErrorCodes(McpTestClient.Structured(result)));
        Assert.Equal(log, inner.Log.Count);
    }

    [Fact]
    public async Task M3_agent_half_executing_through_mcp_gives_the_kernel_the_agent_principal()
    {
        // [SCENARIO] M3: identity resolves the MCP caller as agent "agent-7" acting for "person-3"; the
        // kernel must receive the agent (ActorKind.Agent), never the person, so the audit (#33) can
        // tell what an agent did. The caller is resolved for the MCP surface.
        var inner = ToyKernel();
        var log = inner.Log.Count;
        var kernel = new SpyKernel(inner);
        var callers = FakeCallerContext.AgentForPerson();
        await using var app = await StartAsync(kernel, s => s.AddSingleton<ICallerContext>(callers));
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var result = await mcp.CallAsync("toy_deposit", Payloads.Because(Payloads.Deposit(Guid.NewGuid(), "A-1", 40.00m)));

        Assert.False(result.IsError ?? false, McpTestClient.Text(result));
        Assert.True(McpTestClient.Result(result).Committed, "The agent's command commits.");
        var call = Assert.Single(kernel.Calls);
        Assert.Equal(ExecutionMode.Execute, call.Mode);
        Assert.Equal(new Actor("agent-7", ActorKind.Agent), call.Context.Actor);
        Assert.Equal(FakeCallerContext.Tenant, call.Context.Tenant);
        Assert.Equal(FakeCallerContext.Company, call.Context.Company);
        Assert.Contains(ApiSurface.Mcp, callers.Surfaces);
        Assert.DoesNotContain(ApiSurface.Rest, callers.Surfaces);
        Assert.Equal(log + 1, inner.Log.Count);
    }

    [Fact]
    public async Task In_testing_the_dev_caller_runs_mcp_commands_as_the_dev_agent()
    {
        // [SCENARIO] Locally an agent works without identity: MCP calls run as "dev-agent" in the dev
        // tenant (REST would run as "dev-user").
        var kernel = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(kernel);
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var result = await mcp.CallAsync("toy_deposit", Payloads.Because(Payloads.Deposit(Guid.NewGuid(), "A-1", 1m)));

        Assert.False(result.IsError ?? false, McpTestClient.Text(result));
        var call = Assert.Single(kernel.Calls);
        Assert.Equal(new Actor(DevelopmentCallerContext.AgentId, ActorKind.Agent), call.Context.Actor);
        Assert.Equal(DevelopmentCallerContext.Tenant, call.Context.Tenant);
    }

    [Fact]
    public async Task Invalid_tool_arguments_are_an_error_with_invalid_payload_and_nothing_runs()
    {
        // [SCENARIO] An LLM sending "5" for an amount gets a typed error it can correct, not a crash.
        var kernel = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(kernel);
        await using var mcp = await McpTestClient.ConnectAsync(app);
        var args = Payloads.Deposit(Guid.NewGuid(), "A-1", 5m);
        args["amount"] = "5";

        var result = await mcp.CallAsync("toy_deposit", args);

        Assert.True(result.IsError, "Invalid arguments are an error result.");
        Assert.Contains(ContractErrorCodes.InvalidPayload, ErrorCodes(McpTestClient.Structured(result)));
        Assert.Empty(kernel.Calls);
    }

    [Fact]
    public async Task An_unknown_tool_is_an_error_with_unknown_command()
    {
        // [SCENARIO] Agents hallucinate tool names; they get the same stable code REST clients get.
        var kernel = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(kernel);
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var result = await mcp.CallAsync("toy_withdraw", Payloads.Deposit(Guid.NewGuid(), "A-1", 5m));

        Assert.True(result.IsError, "An unknown tool is an error result.");
        Assert.Contains(ContractErrorCodes.UnknownCommand, ErrorCodes(McpTestClient.Structured(result)));
        Assert.Empty(kernel.Calls);
    }

    [Fact]
    public async Task An_unauthenticated_mcp_client_cannot_run_a_command()
    {
        // [SCENARIO] Either the connection/call fails or the tool result is an error; in no case may
        // the kernel run a command for nobody.
        var kernel = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(kernel, s => s.AddSingleton<ICallerContext>(FakeCallerContext.Anonymous()));
        var isError = false;

        var exception = await Record.ExceptionAsync(async () =>
        {
            await using var mcp = await McpTestClient.ConnectAsync(app);
            var result = await mcp.CallAsync("toy_deposit", Payloads.Deposit(Guid.NewGuid(), "A-1", 5m));
            isError = result.IsError ?? false;
        });

        Assert.True(exception is not null || isError, "An unauthenticated call must not succeed.");
        Assert.Empty(kernel.Calls);
    }
}

/// <summary>
/// ADR 0008 item 7: the MCP <c>explain</c> tool takes the flat <see cref="McpExplainInput"/> and runs the
/// kernel's <see cref="KernelExplainService"/> (a registered one, else the built-in service over the
/// kernel's history), exactly like <c>POST /explain</c>, behind the same read check - but on MCP the
/// answer never carries free text from outside (design rule 7, #194 item 3).
/// </summary>
public sealed class McpExplainTests
{
    /// <summary>A code no product policy uses, to prove the tool answers the policy's own error.</summary>
    private const string RefusalCode = "test.read-refused";

    [Fact]
    public async Task Tools_list_offers_explain_with_the_flat_input_whose_only_required_member_is_kind()
    {
        // [SCENARIO] ADR 0008 item 7: tool schemas are reduced to keywords every LLM provider accepts, and a
        // polymorphic target would not survive that - so the agent sees one flat object: kind plus the members
        // of every kind, only kind required. The old placeholder "subject" input is gone.
        await using var app = await StartAsync(ToyKernel());
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var explain = Assert.Single(await mcp.ListToolsAsync(), t => t.Name == McpToolSchema.ExplainTool);

        var schema = Obj(JsonSerializer.SerializeToNode(explain.InputSchema));
        ProviderSchema.AssertSafe(schema, explain.Name);
        Assert.Equal(new[] { "kind" }, Strings(schema["required"]));
        Assert.Equal(
            new[] { "account", "after", "documentNo", "from", "kind", "line", "maxEntries", "partyId", "partyKind", "sequence", "to", "withoutCostObject" }.Order(StringComparer.Ordinal).ToArray(),
            Keys(schema["properties"]));
        Assert.Equal(new[] { "string" }, Types(Obj(Obj(schema["properties"])["kind"])["type"]));
        Assert.True(explain.Annotations?.ReadOnlyHint, "explain never commits.");
    }

    [Fact]
    public async Task The_checked_in_mcp_tools_contract_has_the_same_explain_schema_as_tools_list()
    {
        // [SCENARIO] Design rule 5: contracts/mcp-tools.json is the published contract agents are built
        // against. Its explain schema must be the flat McpExplainInput (kind required), the very schema the
        // server lists - a stale "subject" schema there would teach agents a call the server refuses.
        var file = Obj(JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(ContractSnapshots.RepoRoot, "contracts", "mcp-tools.json"), Ct)));
        var published = Obj(Assert.Single(Arr(file["tools"]), t => Str(Obj(t)["name"]) == McpToolSchema.ExplainTool));
        var publishedSchema = Obj(published["inputSchema"]);
        await using var app = await StartAsync(ToyKernel());
        await using var mcp = await McpTestClient.ConnectAsync(app);
        var listed = Assert.Single(await mcp.ListToolsAsync(), t => t.Name == McpToolSchema.ExplainTool);

        Assert.Equal(new[] { "kind" }, Strings(publishedSchema["required"]));
        Assert.Contains("kind", Keys(publishedSchema["properties"]));
        Assert.True(
            JsonNode.DeepEquals(publishedSchema, JsonSerializer.SerializeToNode(listed.InputSchema)),
            "The published explain schema must be the one tools/list serves; regenerate contracts/mcp-tools.json.");
    }

    [Fact]
    public async Task E1_explain_over_mcp_answers_the_same_json_as_post_explain_without_free_text()
    {
        // [SCENARIO] ADR 0008 item 7: REST, MCP and the UI show one explanation. For a document, a balance
        // (also paged: maxEntries 1, then after the first sequence), an entry and a line, the tool's
        // structured content must be exactly POST /explain's body for the same caller without free text -
        // target, amount, currency, entryCount, truncated, entries with their command, actor and on-behalf-of.
        // The text block carries the same JSON for clients that ignore structured content.
        var books = ExplainBooks.Posted();
        await using var app = await ExplainBooks.StartAsAsync(books.Kernel, ExplainBooks.AgentCaller);
        using var client = app.GetTestClient();
        await using var mcp = await McpTestClient.ConnectAsync(app);
        var cases = new (JsonObject Target, int? MaxEntries, long? After)[]
        {
            (ExplainBooks.Document("INV-0001"), null, null),
            (ExplainBooks.Balance("1000"), null, null),
            (ExplainBooks.Balance("1000"), 1, null),
            (ExplainBooks.Balance("1000"), 1, books.FirstDepositSequence),
            (ExplainBooks.Entry(books.FirstDepositSequence), null, null),
            (ExplainBooks.Line(books.InvoiceSequence, 1), null, null),
        };

        foreach (var (target, maxEntries, after) in cases)
        {
            var label = target.ToJsonString();
            using var rest = await ExplainBooks.PostExplainAsync(client, target, maxEntries, after, includeFreeText: false);
            Assert.True(rest.IsSuccessStatusCode, $"Control: POST /explain {label} must answer; got {rest.StatusCode}.");
            var expected = await BodyAsync(rest);

            var result = await mcp.CallAsync(McpToolSchema.ExplainTool, Flat(target, maxEntries, after));

            Assert.False(result.IsError ?? false, $"explain {label} must succeed; got {McpTestClient.Text(result)}");
            var structured = McpTestClient.Structured(result);
            Assert.True(
                JsonNode.DeepEquals(expected, structured),
                $"explain {label} over MCP must be POST /explain's answer.{Environment.NewLine}REST: {expected.ToJsonString()}{Environment.NewLine}MCP:  {structured.ToJsonString()}");
            var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
            Assert.True(JsonNode.DeepEquals(structured, JsonNode.Parse(text)), $"The text block of explain {label} must be the same JSON as the structured content.");
        }
    }

    [Fact]
    public async Task E1_the_entries_name_the_agent_that_ran_the_command_and_the_person_it_acted_for()
    {
        // [SCENARIO] E1 / M3: the explanation must say who did it and for whom. INV-0001 was issued by agent-7
        // acting for person-3, so the entry's command carries actor agent-7 (agent) and onBehalfOf person-3
        // (person), the command name and the commit time.
        var books = ExplainBooks.Posted();
        await using var app = await ExplainBooks.StartAsAsync(books.Kernel, ExplainBooks.AgentCaller);
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var result = await mcp.CallAsync(McpToolSchema.ExplainTool, new JsonObject { ["kind"] = "document", ["documentNo"] = "INV-0001" });

        Assert.False(result.IsError ?? false, McpTestClient.Text(result));
        var body = McpTestClient.Structured(result);
        Assert.Equal(("document", "INV-0001"), (Str(Obj(body["target"])["kind"]), Str(Obj(body["target"])["documentNo"])));
        Assert.Equal(1m, Num(body["entryCount"]));
        Assert.Equal("EUR", Str(body["currency"]));
        var entry = Obj(Assert.Single(Arr(body["entries"])));
        Assert.Equal(books.InvoiceSequence, (long)Num(entry["sequence"]));
        var command = Obj(entry["command"]);
        Assert.Equal(books.InvoiceId, Guid.Parse(Str(command["commandId"])));
        Assert.Equal("toy.issue-invoice", Str(command["command"]));
        Assert.Equal(("agent-7", "agent"), (Str(Obj(command["actor"])["id"]), Str(Obj(command["actor"])["kind"])));
        Assert.Equal(("person-3", "person"), (Str(Obj(command["onBehalfOf"])["id"]), Str(Obj(command["onBehalfOf"])["kind"])));
        Assert.Equal(ExplainBooks.InvoicedAt, ExplainBooks.Time(command["committedAt"]));
    }

    [Fact]
    public async Task Reasons_and_source_labels_never_reach_an_mcp_caller_but_the_sources_stay_identified()
    {
        // [SCENARIO] Design rule 7 / ADR 0008 item 7: INV-0001 was committed with the reason "From the email"
        // and the file blob-7f3a labelled "invoice.pdf" - text that may come from outside. On MCP the reason
        // and every source label are always null, whoever the MCP caller is (the agent, or a person's token on
        // the MCP surface). Kind, id and content hash are kernel-generated and stay, so the evidence is still
        // traceable.
        var books = ExplainBooks.Posted();
        foreach (var caller in new[] { ExplainBooks.AgentCaller, ExplainBooks.PersonCaller })
        {
            await using var app = await ExplainBooks.StartAsAsync(books.Kernel, caller);
            await using var mcp = await McpTestClient.ConnectAsync(app);

            var result = await mcp.CallAsync(McpToolSchema.ExplainTool, new JsonObject { ["kind"] = "document", ["documentNo"] = "INV-0001" });

            Assert.False(result.IsError ?? false, McpTestClient.Text(result));
            var command = ExplainBooks.FirstCommand(McpTestClient.Structured(result));
            Assert.Null(command["reason"]);
            var source = Obj(Assert.Single(Arr(command["sources"])));
            Assert.Null(source["label"]);
            Assert.Equal(("file", "blob-7f3a", "sha256:9f86d081"), (Str(source["kind"]), Str(source["id"]), Str(source["contentHash"])));
            Assert.DoesNotContain("From the email", McpTestClient.Text(result), StringComparison.Ordinal);
            Assert.DoesNotContain("invoice.pdf", McpTestClient.Text(result), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task An_agent_cannot_ask_for_free_text_with_an_extra_argument()
    {
        // [SCENARIO] Design rule 7: McpExplainInput has no includeFreeText, and smuggling one in must not open
        // the door. Whether the tool refuses the unknown argument or ignores it, the reason "From the email"
        // and the label "invoice.pdf" must not come back.
        var books = ExplainBooks.Posted();
        await using var app = await ExplainBooks.StartAsAsync(books.Kernel, ExplainBooks.AgentCaller);
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var result = await mcp.CallAsync(McpToolSchema.ExplainTool, new JsonObject { ["kind"] = "document", ["documentNo"] = "INV-0001", ["includeFreeText"] = true });

        Assert.DoesNotContain("From the email", McpTestClient.Text(result), StringComparison.Ordinal);
        Assert.DoesNotContain("invoice.pdf", McpTestClient.Text(result), StringComparison.Ordinal);
        if (result.IsError != true)
        {
            var command = ExplainBooks.FirstCommand(McpTestClient.Structured(result));
            Assert.Null(command["reason"]);
            Assert.Null(Obj(Assert.Single(Arr(command["sources"])))["label"]);
        }
    }

    [Fact]
    public async Task The_flat_input_becomes_the_kernel_request_of_its_kind_in_the_callers_context_without_free_text()
    {
        // [SCENARIO] ADR 0008 item 7: a registered NewDay.Kernel.IExplainService is the one the tool runs, with
        // the MCP caller's tenant, company and actor (so the company the read check approved is the company
        // read). Each kind maps to the kernel's target with its members; maxEntries and after pass through and
        // default to the kernel's (200, none); IncludeFreeText is always false on MCP. The service's answer
        // comes back mapped (the canned document X-1, -42.50 EUR).
        var explain = new RecordingKernelExplainService();
        await using var app = await ExplainBooks.StartAsAsync(ExplainBooks.Posted().Kernel, ExplainBooks.AgentCaller, s => s.AddSingleton<KernelExplainService>(explain));
        await using var mcp = await McpTestClient.ConnectAsync(app);
        var customer = new PartyRef("customer", "C");
        var cases = new (JsonObject Input, KernelExplainRequest Expected)[]
        {
            (new JsonObject { ["kind"] = "document", ["documentNo"] = "X-1" }, new KernelExplainRequest(new DocumentTarget("X-1"))),
            (
                new JsonObject
                {
                    ["kind"] = "balance", ["account"] = "1200", ["partyKind"] = "customer", ["partyId"] = "C",
                    ["from"] = "2026-11-01", ["to"] = "2026-11-30", ["maxEntries"] = 50, ["after"] = 3,
                },
                new KernelExplainRequest(new BalanceTarget("1200", customer, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30)), 50, 3)),
            (new JsonObject { ["kind"] = "balance", ["partyKind"] = "customer", ["partyId"] = "C" }, new KernelExplainRequest(new BalanceTarget(null, customer))),
            (new JsonObject { ["kind"] = "balance", ["account"] = "1200" }, new KernelExplainRequest(new BalanceTarget("1200"))),
            (new JsonObject { ["kind"] = "entry", ["sequence"] = 7 }, new KernelExplainRequest(new EntryTarget(7))),
            (new JsonObject { ["kind"] = "line", ["sequence"] = 7, ["line"] = 2 }, new KernelExplainRequest(new JournalLineTarget(7, 2))),
        };

        foreach (var (input, _) in cases)
        {
            var result = await mcp.CallAsync(McpToolSchema.ExplainTool, input);

            Assert.False(result.IsError ?? false, $"explain {input.ToJsonString()} must succeed; got {McpTestClient.Text(result)}");
            var body = McpTestClient.Structured(result);
            Assert.Equal(-42.50m, Num(body["amount"]));
            Assert.Equal(RecordingKernelExplainService.CommandId, Guid.Parse(Str(Obj(Obj(Assert.Single(Arr(body["entries"])))["command"])["commandId"])));
        }

        Assert.Equal(cases.Select(c => c.Expected).ToArray(), explain.Calls.Select(c => c.Request).ToArray());
        Assert.All(explain.Calls, call => Assert.False(call.Request.IncludeFreeText, "MCP never asks the kernel for free text."));
        Assert.All(explain.Calls, call =>
        {
            Assert.Equal(ExplainBooks.AgentCaller.Context.Tenant, call.Context.Tenant);
            Assert.Equal(ExplainBooks.AgentCaller.Context.Company, call.Context.Company);
            Assert.Equal(ExplainBooks.AgentCaller.Context.Actor, call.Context.Actor);
        });
    }

    [Theory]
    [InlineData("""{ "documentNo": "INV-0001" }""", "kind")]
    [InlineData("""{ "kind": "planet" }""", "kind")]
    [InlineData("""{ "kind": "document" }""", "documentNo")]
    [InlineData("""{ "kind": "balance", "partyKind": "customer" }""", "partyId")]
    [InlineData("""{ "kind": "balance", "account": "1200", "partyKind": "customer" }""", "partyId")]
    [InlineData("""{ "kind": "balance", "partyId": "C" }""", "partyKind")]
    [InlineData("""{ "kind": "balance", "partyKind": "Not a kind!", "partyId": "C" }""", "partyKind")]
    [InlineData("""{ "kind": "entry" }""", "sequence")]
    [InlineData("""{ "kind": "entry", "sequence": "5" }""", "sequence")]
    [InlineData("""{ "kind": "line", "line": 1 }""", "sequence")]
    [InlineData("""{ "kind": "line", "sequence": 5 }""", "line")]
    [InlineData("""{ "kind": "balance", "account": "1000", "maxEntries": 0 }""", "maxEntries")]
    [InlineData("""{ "kind": "balance", "account": "1000", "maxEntries": 1001 }""", "maxEntries")]
    public async Task Invalid_input_is_an_error_with_invalid_payload_naming_the_member_and_explain_is_not_run(string input, string field)
    {
        // [SCENARIO] ADR 0008 item 7: an LLM that leaves out a kind's member, sends an unknown kind or a page
        // size outside 1..1000 gets contract.invalid-payload with the camelCase member to fix as the field,
        // never an exception and never a half-built request reaching the explain service.
        var explain = new RecordingKernelExplainService();
        await using var app = await ExplainBooks.StartAsAsync(ExplainBooks.Posted().Kernel, ExplainBooks.AgentCaller, s => s.AddSingleton<KernelExplainService>(explain));
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var result = await mcp.CallAsync(McpToolSchema.ExplainTool, Obj(JsonNode.Parse(input)));

        Assert.True(result.IsError, $"explain {input} must be an error result.");
        var error = Obj(Assert.Single(Arr(McpTestClient.Structured(result)["errors"])));
        Assert.Equal((ContractErrorCodes.InvalidPayload, field), (Str(error["code"]), Str(error["field"])));
        Assert.Empty(explain.Calls);
    }

    [Fact]
    public async Task A_balance_with_neither_account_nor_party_is_invalid_payload_naming_one_of_them()
    {
        // [SCENARIO] ADR 0008 item 7: a balance needs an account, a party, or both; with neither there is no
        // number to explain. The error names one of the members that would fix it.
        var explain = new RecordingKernelExplainService();
        await using var app = await ExplainBooks.StartAsAsync(ExplainBooks.Posted().Kernel, ExplainBooks.AgentCaller, s => s.AddSingleton<KernelExplainService>(explain));
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var result = await mcp.CallAsync(McpToolSchema.ExplainTool, new JsonObject { ["kind"] = "balance" });

        Assert.True(result.IsError, "A balance of nothing must be an error result.");
        var error = Obj(Assert.Single(Arr(McpTestClient.Structured(result)["errors"])));
        Assert.Equal(ContractErrorCodes.InvalidPayload, Str(error["code"]));
        Assert.Contains(Str(error["field"]), new[] { "account", "partyKind", "partyId" });
        Assert.Empty(explain.Calls);
    }

    [Fact]
    public async Task An_unknown_document_entry_or_line_is_an_error_explain_not_found()
    {
        // [SCENARIO] Same as POST /explain's 404: nothing to explain is a stable error the agent can act on
        // (ask for another number), not an empty explanation that looks like a zero.
        var books = ExplainBooks.Posted();
        await using var app = await ExplainBooks.StartAsAsync(books.Kernel, ExplainBooks.AgentCaller);
        await using var mcp = await McpTestClient.ConnectAsync(app);
        var inputs = new[]
        {
            new JsonObject { ["kind"] = "document", ["documentNo"] = "INV-9999" },
            new JsonObject { ["kind"] = "entry", ["sequence"] = 987_654 },
            new JsonObject { ["kind"] = "line", ["sequence"] = books.InvoiceSequence, ["line"] = 99 },
        };

        foreach (var input in inputs)
        {
            var result = await mcp.CallAsync(McpToolSchema.ExplainTool, input);

            Assert.True(result.IsError, $"explain {input.ToJsonString()} must be an error result.");
            Assert.Equal(new[] { ContractErrorCodes.ExplainNotFound }, ErrorCodes(McpTestClient.Structured(result)));
        }
    }

    [Fact]
    public async Task Without_a_kernel_with_history_explain_is_an_error_not_available()
    {
        // [SCENARIO] ADR 0008 item 7: with no registered explain service, the built-in one needs a kernel that
        // keeps history. With no kernel at all, or one without history, the tool still exists and answers
        // explain.not-available - the same code as POST /explain's 503.
        var kernels = new IKernel?[] { null, new SpyKernel(ToyKernel()) };
        foreach (var kernel in kernels)
        {
            await using var app = await StartAsync(kernel);
            await using var mcp = await McpTestClient.ConnectAsync(app);

            var result = await mcp.CallAsync(McpToolSchema.ExplainTool, new JsonObject { ["kind"] = "document", ["documentNo"] = "INV-0001" });

            Assert.True(result.IsError, "explain without a kernel with history must be an error result.");
            Assert.Equal(new[] { ContractErrorCodes.ExplainUnavailable }, ErrorCodes(McpTestClient.Structured(result)));
        }
    }

    [Fact]
    public async Task A_read_the_policy_refuses_is_an_error_with_the_policys_error_and_nothing_is_explained()
    {
        // [SCENARIO] ADR 0008 item 7 / #119: an agent must not become the way around the company check. The
        // read policy is asked about the MCP caller (the agent and the person it acts for); its refusal comes
        // back unchanged as the only content, { "errors": [ ... ] }, and the explain service is never reached.
        var explain = new RecordingKernelExplainService();
        var policy = RecordingReadPolicy.Refusing(new TypedError(RefusalCode, "Refused by the test policy.", rule: "test"));
        await using var app = await ExplainBooks.StartAsAsync(ExplainBooks.Posted().Kernel, ExplainBooks.AgentCaller, s =>
        {
            s.AddSingleton<IReadAccessPolicy>(policy);
            s.AddSingleton<KernelExplainService>(explain);
        });
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var result = await mcp.CallAsync(McpToolSchema.ExplainTool, new JsonObject { ["kind"] = "document", ["documentNo"] = "X-1" });

        Assert.True(result.IsError, "A refused read is an error result.");
        var body = McpTestClient.Structured(result);
        Assert.Equal(new[] { "errors" }, Keys(body));
        Assert.Equal(new[] { RefusalCode }, ErrorCodes(body));
        Assert.Empty(explain.Calls);
        AssertAskedAbout(Assert.Single(policy.Asked), ExplainBooks.AgentCaller);
    }

    [Fact]
    public async Task An_allowed_read_asks_the_policy_about_the_mcp_caller_then_explains()
    {
        // [SCENARIO] The control for the refusal: a registered policy that allows is asked once, about the
        // very caller the MCP request resolved to, and the explanation follows.
        var explain = new RecordingKernelExplainService();
        var policy = RecordingReadPolicy.Allowing();
        await using var app = await ExplainBooks.StartAsAsync(ExplainBooks.Posted().Kernel, ExplainBooks.AgentCaller, s =>
        {
            s.AddSingleton<IReadAccessPolicy>(policy);
            s.AddSingleton<KernelExplainService>(explain);
        });
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var result = await mcp.CallAsync(McpToolSchema.ExplainTool, new JsonObject { ["kind"] = "document", ["documentNo"] = "X-1" });

        Assert.False(result.IsError ?? false, McpTestClient.Text(result));
        AssertAskedAbout(Assert.Single(policy.Asked), ExplainBooks.AgentCaller);
        Assert.Single(explain.Calls);
    }

    [Fact]
    public async Task An_unauthenticated_mcp_client_cannot_explain()
    {
        // [SCENARIO] An explanation names entries, commands and actors; nobody anonymous may read it. Either
        // the connection/call fails or the tool result is an error; in no case is the explain service run.
        var explain = new RecordingKernelExplainService();
        await using var app = await ExplainBooks.StartAsAsync(ExplainBooks.Posted().Kernel, caller: null, s => s.AddSingleton<KernelExplainService>(explain));
        var isError = false;

        var exception = await Record.ExceptionAsync(async () =>
        {
            await using var mcp = await McpTestClient.ConnectAsync(app);
            var result = await mcp.CallAsync(McpToolSchema.ExplainTool, new JsonObject { ["kind"] = "document", ["documentNo"] = "X-1" });
            isError = result.IsError ?? false;
        });

        Assert.True(exception is not null || isError, "An unauthenticated explain must not succeed.");
        Assert.Empty(explain.Calls);
    }

    /// <summary>The flat MCP input for a POST /explain target and its paging.</summary>
    private static JsonObject Flat(JsonObject target, int? maxEntries, long? after)
    {
        var input = Obj(target.DeepClone());
        if (maxEntries is int max)
        {
            input["maxEntries"] = max;
        }

        if (after is long afterSequence)
        {
            input["after"] = afterSequence;
        }

        return input;
    }

    private static void AssertAskedAbout(Caller asked, Caller expected)
    {
        Assert.Equal(expected.Context.Tenant, asked.Context.Tenant);
        Assert.Equal(expected.Context.Company, asked.Context.Company);
        Assert.Equal(expected.Context.Actor, asked.Context.Actor);
        Assert.Equal(expected.OnBehalfOf, asked.OnBehalfOf);
    }
}

/// <summary>The development stand-in for identity.</summary>
public sealed class DevelopmentCallerContextTests
{
    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    public async Task Over_rest_the_dev_caller_is_the_dev_person(string environment)
    {
        // [SCENARIO] Local REST calls run as person "dev-user" in the fixed dev tenant and company,
        // with no scopes and nobody to act for.
        var callers = new DevelopmentCallerContext(new FakeHostEnvironment(environment));

        var caller = await callers.ResolveAsync(new DefaultHttpContext(), ApiSurface.Rest, Ct);

        Assert.NotNull(caller);
        Assert.Equal(new Actor(DevelopmentCallerContext.PersonId, ActorKind.Person), caller.Context.Actor);
        Assert.Equal("dev-user", DevelopmentCallerContext.PersonId);
        Assert.Null(caller.OnBehalfOf);
        Assert.Empty(caller.Scopes);
        Assert.Equal(DevelopmentCallerContext.Tenant, caller.Context.Tenant);
        Assert.Equal(DevelopmentCallerContext.Company, caller.Context.Company);
        Assert.NotEqual(Guid.Empty, DevelopmentCallerContext.Tenant.Value);
        Assert.NotEqual(Guid.Empty, DevelopmentCallerContext.Company.Value);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    public async Task Over_mcp_the_dev_caller_is_the_dev_agent_acting_for_the_dev_person(string environment)
    {
        // [SCENARIO] Local MCP calls run as agent "dev-agent" on behalf of "dev-user", so M3 can be
        // seen locally without identity.
        var callers = new DevelopmentCallerContext(new FakeHostEnvironment(environment));

        var caller = await callers.ResolveAsync(new DefaultHttpContext(), ApiSurface.Mcp, Ct);

        Assert.NotNull(caller);
        Assert.Equal(new Actor("dev-agent", ActorKind.Agent), caller.Context.Actor);
        Assert.Equal(DevelopmentCallerContext.AgentId, caller.Context.Actor.Id);
        Assert.Equal("dev-user", caller.OnBehalfOf);
        Assert.Equal(DevelopmentCallerContext.Tenant, caller.Context.Tenant);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    public async Task Over_rest_the_dev_person_is_signed_in_at_the_request_time_and_the_dev_agent_is_not(string environment)
    {
        // [SCENARIO] The orchestrator's answer 5 on #813: a local run without identity can still run a command only a person
        // signed in may run (a VAT filing). The dev person's sign-in time is the request time by the host's clock; the dev
        // agent on MCP has none.
        var at = new DateTimeOffset(2026, 12, 22, 9, 30, 0, TimeSpan.Zero);
        var callers = new DevelopmentCallerContext(new FakeHostEnvironment(environment), new FixedClock(at));

        var person = await callers.ResolveAsync(new DefaultHttpContext(), ApiSurface.Rest, Ct);
        var agent = await callers.ResolveAsync(new DefaultHttpContext(), ApiSurface.Mcp, Ct);

        Assert.NotNull(person);
        Assert.Equal(at, person.Context.SignedInAt);
        Assert.True(RequiresSignedInPersonAttribute.IsSignedInPerson(person.Context));
        Assert.NotNull(agent);
        Assert.Null(agent.Context.SignedInAt);
    }

    [Theory]
    [InlineData("Production", ApiSurface.Rest)]
    [InlineData("Production", ApiSurface.Mcp)]
    [InlineData("Staging", ApiSurface.Rest)]
    [InlineData("Staging", ApiSurface.Mcp)]
    public async Task Outside_development_and_testing_nobody_is_authenticated(string environment, ApiSurface surface)
    {
        // [SCENARIO] A forgotten identity registration in production must mean 401 for everyone,
        // never "everyone is dev-user".
        var callers = new DevelopmentCallerContext(new FakeHostEnvironment(environment));

        Assert.Null(await callers.ResolveAsync(new DefaultHttpContext(), surface, Ct));
    }
}
