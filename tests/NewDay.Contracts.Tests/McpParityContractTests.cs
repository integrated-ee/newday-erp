using System.Text.Json.Nodes;
using NewDay.Contracts.Tests.Toy;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Modules.TaxReturns;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>A form record for an upload declaration (spec mcp-parity decision 5).</summary>
/// <param name="Reason">Why the file is uploaded.</param>
public sealed record ToyUploadForm(string? Reason);

/// <summary>A form record with a member the tool's own <c>fileName</c> argument would shadow.</summary>
/// <param name="FileName">Clashes with the tool argument.</param>
public sealed record ToyFormWithFileName(string? FileName);

/// <summary>A form record with a member the tool's own <c>content</c> argument would shadow.</summary>
/// <param name="Content">Clashes with the tool argument.</param>
public sealed record ToyFormWithContent(string? Content);

/// <summary>A query record with a member the tool's own <c>content</c> argument would shadow.</summary>
/// <param name="Content">Clashes with the tool argument.</param>
public sealed record ToyQueryWithContent(bool? Content);

/// <summary>A query record for an upload (like the bank route's <c>simulate</c>).</summary>
/// <param name="Simulate">Whether to simulate only.</param>
public sealed record ToyUploadQuery(bool? Simulate);

/// <summary>
/// docs/specs/mcp-parity.md decision 8 (#578 increment 1): <see cref="EndpointContract"/> gains <c>Upload</c>,
/// <c>Binary</c>, <c>AgentWritable</c> and <c>Command</c>, and inconsistent declarations are catalog problems
/// (<see cref="ModuleCatalogException"/>, as GR5). Every refusal has an accepted twin, so an implementation that refuses
/// every new member fails too. No Docker.
/// </summary>
public sealed class McpParityDeclarationTests
{
    private const string Module = "toy.bad";

    private static readonly EndpointRefusal[] Refusals = [new EndpointRefusal(403, "Not permitted.")];

    /// <summary>A POST with a JSON body and answer, no authorization and no agent flag: the base the cases vary.</summary>
    private static EndpointContract Post() =>
        new("POST", "/toy/thing", "post_toy_thing", "Toy thing", "Does a toy thing.", typeof(ToyTransferRequest), typeof(ToyLedgerPage), "Done.", [], Refusals);

    /// <summary>A GET with no body and no answer record.</summary>
    private static EndpointContract Get() =>
        new("GET", "/toy/thing/{id}", "get_toy_thing", "Toy thing", "Reads a toy thing.", null, typeof(ToyLedgerPage), "The thing.",
            [new EndpointParameter("id", typeof(string), "The id.")], Refusals);

    /// <summary>A POST upload: no JSON body, a file field, a form.</summary>
    private static EndpointContract Upload() =>
        new("POST", "/toy/upload", "upload_toy_file", "Upload a toy file", "Takes a toy file.", null, typeof(ToyLedgerPage), "Taken.", [], Refusals)
        {
            Upload = new EndpointUpload("file", 1024, typeof(ToyUploadForm)),
            Operation = "toy.upload",
        };

    /// <summary>A GET whose answer is a file.</summary>
    private static EndpointContract Download() =>
        new("GET", "/toy/file/{id}", "download_toy_file", "Download a toy file", "Answers a toy file.", null, null, "The file.",
            [new EndpointParameter("id", typeof(string), "The id.")], Refusals)
        {
            Binary = new EndpointBinary(["application/pdf"]),
            Operation = "toy.read",
        };

    /// <summary>Builds the catalog with the toy command module (so <c>toy.deposit</c> is a registered command) and the declaration.</summary>
    private static ModuleCatalog Build(EndpointContract endpoint) => ModuleCatalog.Build([new ToyModule(), new DeclaringModule(Module, endpoint)]);

    private static ModuleCatalogException Refused(EndpointContract endpoint) =>
        Assert.Throws<ModuleCatalogException>(() => Build(endpoint));

    private static void Accepted(EndpointContract endpoint)
    {
        var catalog = Build(endpoint);
        Assert.Contains(catalog.Endpoints, e => e.Module == Module && e.Contract.OperationId == endpoint.OperationId);
    }

    private static void AssertNamed(ModuleCatalogException error, string culprit) =>
        Assert.True(
            error.Problems.Any(p => p.Contains(Module, StringComparison.Ordinal) && p.Contains(culprit, StringComparison.Ordinal)),
            $"A problem must name {Module} and {culprit}; got: {string.Join(" | ", error.Problems)}");

    // ---- The four members exist with their defaults -------------------------------------------------------------------------

    [Fact]
    public void The_new_members_default_to_null_and_false_so_every_existing_declaration_means_the_same()
    {
        var endpoint = Post();

        Assert.Null(endpoint.Upload);
        Assert.Null(endpoint.Binary);
        Assert.False(endpoint.AgentWritable);
        Assert.Null(endpoint.Command);
        Accepted(endpoint);
    }

    // ---- AgentReadable and AgentWritable both set ---------------------------------------------------------------------------

    [Fact]
    public void Agent_readable_and_agent_writable_together_are_refused()
    {
        var error = Refused(Post() with { Operation = "toy.write", AgentReadable = true, AgentWritable = true });

        AssertNamed(error, "post_toy_thing");
    }

    [Fact]
    public void An_agent_writable_POST_with_an_operation_is_accepted()
    {
        Accepted(Post() with { Operation = "toy.write", AgentWritable = true });
    }

    // ---- AgentWritable on a method other than POST ----------------------------------------------------------------------------

    [Theory]
    [InlineData("GET")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public void Agent_writable_on_a_method_other_than_POST_is_refused(string method)
    {
        var error = Refused(Get() with { Method = method, Operation = "toy.write", AgentWritable = true });

        AssertNamed(error, method);
    }

    // ---- Exactly one of Operation and Command ------------------------------------------------------------------------------

    [Fact]
    public void An_agent_writable_endpoint_with_neither_operation_nor_command_is_refused()
    {
        var error = Refused(Post() with { AgentWritable = true });

        AssertNamed(error, "post_toy_thing");
    }

    [Fact]
    public void An_agent_readable_endpoint_with_both_an_operation_and_a_command_is_refused()
    {
        var error = Refused(Get() with { Operation = "toy.read", Command = "toy.deposit", AgentReadable = true });

        AssertNamed(error, "get_toy_thing");
    }

    [Fact]
    public void An_agent_writable_endpoint_with_both_an_operation_and_a_command_is_refused()
    {
        var error = Refused(Post() with { Operation = "toy.write", Command = "toy.deposit", AgentWritable = true });

        AssertNamed(error, "post_toy_thing");
    }

    [Fact]
    public void An_agent_readable_endpoint_authorized_by_a_registered_command_alone_is_accepted()
    {
        // GR5 becomes "without one of Operation and Command": a command alone is enough.
        Accepted(Get() with { Command = "toy.deposit", AgentReadable = true });
    }

    [Fact]
    public void An_agent_writable_endpoint_authorized_by_a_registered_command_alone_is_accepted()
    {
        Accepted(Post() with { Command = "toy.issue-invoice", AgentWritable = true });
    }

    // ---- Command naming no registered command -----------------------------------------------------------------------------

    [Fact]
    public void A_command_naming_no_registered_command_is_refused_naming_it()
    {
        var error = Refused(Get() with { Command = "toy.withdraw", AgentReadable = true });

        AssertNamed(error, "toy.withdraw");
    }

    [Fact]
    public void A_command_naming_no_registered_command_is_refused_on_a_route_for_people_too()
    {
        // The rule is about the declaration, not the tool: a route that is no tool still checks a command that must exist.
        var error = Refused(Get() with { Command = "toy.withdraw" });

        AssertNamed(error, "toy.withdraw");
    }

    // ---- Upload ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void An_upload_on_POST_with_a_positive_limit_a_form_and_a_query_is_accepted()
    {
        Accepted(Upload() with { Query = typeof(ToyUploadQuery) });
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("PUT")]
    public void An_upload_on_a_method_other_than_POST_is_refused(string method)
    {
        var error = Refused(Upload() with { Method = method });

        AssertNamed(error, "upload_toy_file");
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    public void An_upload_without_a_positive_limit_is_refused(long maxBytes)
    {
        var error = Refused(Upload() with { Upload = new EndpointUpload("file", maxBytes, typeof(ToyUploadForm)) });

        AssertNamed(error, "upload_toy_file");
    }

    [Fact]
    public void An_upload_with_a_JSON_request_body_too_is_refused()
    {
        var error = Refused(Upload() with { Request = typeof(ToyTransferRequest) });

        AssertNamed(error, "upload_toy_file");
    }

    [Theory]
    [InlineData(typeof(ToyFormWithFileName), "fileName")]
    [InlineData(typeof(ToyFormWithContent), "content")]
    public void An_upload_whose_form_has_a_member_named_like_the_tools_file_arguments_is_refused(Type form, string member)
    {
        var error = Refused(Upload() with { Upload = new EndpointUpload("file", 1024, form) });

        AssertNamed(error, member);
    }

    [Fact]
    public void An_upload_whose_query_has_a_member_named_content_is_refused()
    {
        var error = Refused(Upload() with { Query = typeof(ToyQueryWithContent) });

        AssertNamed(error, "content");
    }

    [Fact]
    public void A_form_with_a_member_named_content_is_no_problem_without_an_upload()
    {
        // The reserved names belong to uploads: a plain GET query record may have a member named content.
        Accepted(Get() with { Query = typeof(ToyQueryWithContent) });
    }

    // ---- Binary ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_binary_answer_with_a_media_type_and_no_response_record_is_accepted()
    {
        Accepted(Download());
    }

    [Fact]
    public void A_binary_answer_with_a_response_record_too_is_refused()
    {
        var error = Refused(Download() with { Response = typeof(ToyLedgerPage) });

        AssertNamed(error, "download_toy_file");
    }

    [Fact]
    public void A_binary_answer_with_no_media_type_is_refused()
    {
        var error = Refused(Download() with { Binary = new EndpointBinary([]) });

        AssertNamed(error, "download_toy_file");
    }
}

/// <summary>
/// docs/specs/mcp-parity.md decisions 7, 8, 10 and 12, MP1, MP4, MP102, MP103 (#578 increment 1): the generated MCP tool
/// list. <c>execute_plan</c> joins after <c>explain</c> with <c>simulate</c>'s schema; agent-writable endpoints are tools
/// that are not read-only; command-authorized endpoints are tools; <c>preview_report</c> and the two VAT period routes are
/// read tools; every tool is provider-safe and generated from a declaration. No Docker.
/// </summary>
public sealed class McpParityToolGenerationTests
{
    private const string ExecutePlan = "execute_plan";

    private static ContractSet Shipped() =>
        ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()))
            .WithCommandScopes(ScopeCatalog.Default.ScopeFor, ScopeCatalog.Default.Labels);

    private static JsonObject[] Tools(JsonNode mcp) => [.. Arr(mcp["tools"]).Select(Obj)];

    private static string[] Names(JsonNode mcp) => [.. Tools(mcp).Select(t => Str(t["name"]))];

    private static JsonObject Tool(JsonNode mcp, string name) =>
        Tools(mcp).SingleOrDefault(t => Str(t["name"]) == name) ?? throw new InvalidOperationException($"No MCP tool {name}; tools from simulate on: {string.Join(", ", Names(mcp).SkipWhile(n => n != "simulate"))}");

    private static bool? Hint(JsonObject tool, string hint) => tool["annotations"]?[hint]?.GetValue<bool>();

    // ---- Decision 7: execute_plan ------------------------------------------------------------------------------------------

    [Fact]
    public void MP1_execute_plan_follows_explain_and_takes_exactly_simulates_input()
    {
        var mcp = ToyHost.ToyContracts().ToMcpTools();

        Assert.Equal(["toy_deposit", "toy_issue_invoice", "toy_open_account", "simulate", "explain", ExecutePlan, .. McpReadTools.Generic], Names(mcp));
        var simulate = Tool(mcp, McpToolSchema.SimulateTool);
        var execute = Tool(mcp, ExecutePlan);
        Assert.True(
            JsonNode.DeepEquals(simulate["inputSchema"], execute["inputSchema"]),
            $"execute_plan takes PlanRequest like simulate, with the same command enum and provenance envelope.{Environment.NewLine}simulate:     {simulate["inputSchema"]?.ToJsonString()}{Environment.NewLine}execute_plan: {execute["inputSchema"]?.ToJsonString()}");
        var command = Obj(Obj(Obj(Obj(Obj(execute["inputSchema"])["properties"])["steps"])["items"])["properties"])["command"];
        Assert.Equal(["toy.deposit", "toy.issue-invoice", "toy.open-account"], Strings(Obj(command)["enum"]).Order(StringComparer.Ordinal).ToArray());
        Assert.NotNull(Obj(Obj(execute["inputSchema"])["properties"])["provenance"]);
    }

    [Fact]
    public void Decision_7_execute_plan_commits_so_it_is_not_read_only_and_says_to_simulate_first()
    {
        var execute = Tool(ToyHost.ToyContracts().ToMcpTools(), ExecutePlan);

        Assert.False(Hint(execute, "readOnlyHint") ?? true, "execute_plan commits.");
        Assert.Contains("Executes and commits every step or none. Simulate the same plan first.", Str(execute["description"]), StringComparison.Ordinal);
        Assert.Equal("Execute a plan", Str(execute["title"]));
        ProviderSchema.AssertSafe(execute["inputSchema"], ExecutePlan);
    }

    [Fact]
    public void MP4_execute_plan_is_listed_even_with_no_command_at_all_as_simulate_is()
    {
        // A catalog with no command: simulate, explain and execute_plan are still the fixed tools, with the same schema.
        var mcp = ContractSet.Generate(ModuleCatalog.Build([new DeclaringModule("toy.none")])).ToMcpTools();

        Assert.Equal(["simulate", "explain", ExecutePlan, .. McpReadTools.Generic], Names(mcp));
        Assert.True(JsonNode.DeepEquals(Tool(mcp, "simulate")["inputSchema"], Tool(mcp, ExecutePlan)["inputSchema"]), "Same schema as simulate.");
    }

    // ---- Decision 10: the order of tools, with agent-writable and command-authorized endpoints -----------------------------

    [Fact]
    public void Decision_10_declared_endpoint_tools_follow_execute_plan_in_module_order_readable_and_writable_alike()
    {
        var readA = new EndpointContract("GET", "/toy/a", "get_toy_a", "A", "Reads A.", null, typeof(ToyLedgerPage), "A.", [], []) { Operation = "toy.read", AgentReadable = true };
        var writeA = new EndpointContract("POST", "/toy/a", "post_toy_a", "Post A", "Changes A.", typeof(ToyTransferRequest), typeof(ToyLedgerPage), "A.", [], []) { Operation = "toy.write", AgentWritable = true };
        var peopleA = new EndpointContract("POST", "/toy/a/preview", "preview_toy_a", "Preview A", "For people.", typeof(ToyPreviewRequest), typeof(ToyLedgerPage), "A.", [], []) { Operation = "toy.read" };
        var readB = new EndpointContract("GET", "/toy/b/{account}", "get_toy_b", "B", "Reads B.", null, typeof(ToyLedgerPage), "B.", [new EndpointParameter("account", typeof(string), "The account.")], [])
        {
            Command = "toy.deposit",
            AgentReadable = true,
        };
        var contracts = ContractSet.Generate(ModuleCatalog.Build([new ToyModule(), new DeclaringModule("toy.a", readA, writeA, peopleA), new DeclaringModule("toy.b", readB)]));

        Assert.Equal(
            ["toy_deposit", "toy_issue_invoice", "toy_open_account", "simulate", "explain", ExecutePlan, "get_toy_a", "post_toy_a", "get_toy_b", .. McpReadTools.Generic],
            Names(contracts.ToMcpTools()));
    }

    [Fact]
    public void Decision_8_an_agent_writable_POST_is_a_tool_that_is_not_read_only_with_the_body_as_its_arguments()
    {
        var tool = Tool(ContractSet.Generate(ModuleCatalog.Build([new DeclaringModule(ToyParityRoutesModule.ModuleName, ToyParityEndpoints.Transfer())])).ToMcpTools(), "post_toy_transfer");

        Assert.Equal("Toy transfer", Str(tool["title"]));
        Assert.Contains("Moves money between toy accounts through commands.", Str(tool["description"]), StringComparison.Ordinal);
        Assert.False(Hint(tool, "readOnlyHint") ?? true, "An agent-writable route changes state.");
        var input = Obj(tool["inputSchema"]);
        Assert.Equal(["account", "amount", "note"], Obj(input["properties"]).Select(p => p.Key).ToArray());
        Assert.Equal(["account", "amount"], Strings(input["required"]).Order(StringComparer.Ordinal).ToArray());
        Assert.False(input["additionalProperties"]?.GetValue<bool>() ?? true, "Unknown arguments are refused.");
        ProviderSchema.AssertSafe(input, "post_toy_transfer");
    }

    [Fact]
    public void Decision_8_a_command_authorized_agent_readable_route_is_a_read_tool()
    {
        var tool = Tool(ContractSet.Generate(ModuleCatalog.Build([new ToyModule(), new DeclaringModule(ToyParityRoutesModule.ModuleName, ToyParityEndpoints.Balance())])).ToMcpTools(), "get_toy_balance");

        Assert.True(Hint(tool, "readOnlyHint"), "A read authorized by a command still only reads.");
        Assert.Equal(["account"], Strings(Obj(tool["inputSchema"])["required"]));
    }

    [Fact]
    public void A_POST_for_people_is_still_no_tool()
    {
        // Decision 8 adds AgentWritable; it does not make every POST a tool.
        var names = Names(ContractSet.Generate(ModuleCatalog.Build([new DeclaringModule("toy.ledger", ToyLedgerEndpoints.Preview())])).ToMcpTools());

        Assert.DoesNotContain("preview_toy_ledger", names);
    }

    // ---- MP1 on the shipped catalog (increment 1) -------------------------------------------------------------------------

    /// <summary>
    /// The declared endpoint tools of the shipped catalog after increments 1, 2 and 3, in module order (MP1): SalesAssistant
    /// (<c>preview_follow_ups</c>, sales-assistant #582), TaxReturns,
    /// Bank (<c>upload_bank_statement</c>, <c>download_payment_file</c>), Documents (the file and document reads, then
    /// <c>upload_attachment_content</c>), Reporting, Home, Inbox (<c>upload_inbox_file</c>), Planning, System.
    /// </summary>
    private static readonly string[] ShippedEndpointTools =
    [
        "preview_follow_ups",
        "list_tax_periods", "get_tax_period", "get_tax_first_period_change", "get_vat_reconciliation",
        "upload_bank_statement", "download_payment_file",
        "get_attachment_content", "get_document_status", "preview_document", "upload_attachment_content",
        "list_reports", "run_report", "get_gl_detail", "get_aged_report", "preview_report", "explain_report_cell",
        "list_annual_reports", "get_annual_report_mapping", "get_annual_report", "download_annual_report", // the annual report (#89, docs/specs/annual-report.md)
        "get_key_figures",
        "upload_inbox_file",
        "planning_plan", "get_system_modules",
    ];

    [Fact]
    public void MP1_after_the_command_tools_come_simulate_explain_execute_plan_and_the_declared_endpoint_tools_in_module_order()
    {
        var contracts = Shipped();
        var names = Names(contracts.ToMcpTools());
        var simulate = Array.IndexOf(names, "simulate");

        Assert.True(simulate > 0, "simulate must follow the command tools.");
        Assert.All(names.Take(simulate), name => Assert.True(contracts.FindCommand(name) is not null, $"{name} comes before simulate, so it must be a command tool."));
        Assert.Equal(["simulate", "explain", ExecutePlan, .. ShippedEndpointTools, .. McpReadTools.Generic], names.Skip(simulate).ToArray());
    }

    [Fact]
    public void MP1_the_checked_in_tool_list_has_the_generated_names_in_the_generated_order()
    {
        var checkedIn = JsonNode.Parse(File.ReadAllText(Path.Combine(ContractSnapshots.RepoRoot, "contracts", ContractFiles.McpTools)))!;

        Assert.Equal(Names(Shipped().ToMcpTools()), Names(checkedIn));
    }

    [Fact]
    public void Decision_7_preview_report_is_a_read_tool_taking_the_preview_body()
    {
        var tool = Tool(Shipped().ToMcpTools(), "preview_report");
        var input = Obj(tool["inputSchema"]);

        Assert.True(Hint(tool, "readOnlyHint"), "preview_report runs a definition without saving it: a read.");
        Assert.False(Hint(tool, "destructiveHint") ?? true, "preview_report destroys nothing.");
        Assert.Equal(["definition", "parameters"], Obj(input["properties"]).Select(p => p.Key).ToArray());
        Assert.Equal(["definition", "parameters"], Strings(input["required"]).Order(StringComparer.Ordinal).ToArray());
        ProviderSchema.AssertSafe(input, "preview_report");
    }

    [Fact]
    public void The_two_VAT_period_routes_are_read_tools_with_their_path_parameters()
    {
        var mcp = Shipped().ToMcpTools();

        var list = Tool(mcp, "list_tax_periods");
        Assert.True(Hint(list, "readOnlyHint"), "list_tax_periods only reads.");
        Assert.Empty(Obj(list["inputSchema"])["required"] is JsonArray none ? Strings(none) : []);
        Assert.Equal("Tax periods", Str(list["title"]));

        var one = Tool(mcp, "get_tax_period");
        Assert.True(Hint(one, "readOnlyHint"), "get_tax_period only reads.");
        var input = Obj(one["inputSchema"]);
        Assert.Equal(["periodStart", "returnCode"], Strings(input["required"]).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(["periodStart", "returnCode"], Obj(input["properties"]).Select(p => p.Key).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("Tax period", Str(one["title"]));
    }

    [Fact]
    public void The_two_VAT_period_routes_are_declared_in_the_OpenAPI_with_reporting_read()
    {
        var openApi = Shipped().ToOpenApi();

        var list = Obj(openApi["paths"]?["/vat/periods"]?["get"]);
        Assert.Equal("list_tax_periods", Str(list["operationId"]));
        Assert.Equal(NewDayScopes.ReportingRead, Str(list["x-operation"]));
        var listAnswer = Obj(list["responses"]?["200"]?["content"]?["application/json"]?["schema"]);
        Assert.Equal(["array"], Types(listAnswer["type"]));
        Assert.Equal("#/components/schemas/" + nameof(TaxPeriodSummary), Str(listAnswer["items"]?["$ref"]));

        var one = Obj(openApi["paths"]?["/vat/periods/{returnCode}/{periodStart}"]?["get"]);
        Assert.Equal("get_tax_period", Str(one["operationId"]));
        Assert.Equal(NewDayScopes.ReportingRead, Str(one["x-operation"]));
        Assert.Equal("#/components/schemas/" + nameof(TaxPeriodDetail), Str(one["responses"]?["200"]?["content"]?["application/json"]?["schema"]?["$ref"]));
        Assert.Equal(["returnCode", "periodStart"], Arr(one["parameters"]).Where(p => Str(Obj(p)["in"]) == "path").Select(p => Str(Obj(p)["name"])).ToArray());
    }

    // ---- MP102: provider-safe, every tool ---------------------------------------------------------------------------------

    [Fact]
    public void MP102_every_shipped_tool_is_provider_safe_with_a_unique_name_and_a_closed_object_input()
    {
        var tools = Tools(Shipped().ToMcpTools());
        var names = tools.Select(t => Str(t["name"])).ToArray();

        Assert.Equal(names.Length, names.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains(ExecutePlan, names);
        Assert.Contains("list_tax_periods", names);
        Assert.Contains("get_tax_period", names);
        Assert.Contains("preview_report", names);
        Assert.Contains("query", names);
        Assert.Contains("describe_read", names);
        Assert.Contains("download_payment_file", names);
        foreach (var tool in tools)
        {
            var name = Str(tool["name"]);
            Assert.Matches(ProviderSchema.ToolName(), name);
            var input = Obj(tool["inputSchema"]);
            Assert.Equal(["object"], Types(input["type"]));
            Assert.False(input["additionalProperties"]?.GetValue<bool>() ?? true, $"{name} must refuse unknown arguments.");
            ProviderSchema.AssertSafe(input, name);
        }
    }

    // ---- MP103: no hand-written tool (increment 1: commands, PlanRequest, McpExplainInput, EndpointContract) ---------------

    [Fact]
    public void MP103_every_shipped_tool_comes_from_a_command_a_plan_explain_or_an_agent_endpoint_declaration()
    {
        var catalog = ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules());
        var contracts = Shipped();
        var endpointTools = catalog.Endpoints
            .Where(e => e.Contract.AgentReadable || e.Contract.AgentWritable)
            .Select(e => e.Contract.OperationId)
            .ToHashSet(StringComparer.Ordinal);
        var readRoutes = ReadRoutes.All.Select(r => r.ToolName).ToHashSet(StringComparer.Ordinal);

        foreach (var name in Names(contracts.ToMcpTools()))
        {
            var from = name switch
            {
                "simulate" or ExecutePlan => "PlanRequest",
                "explain" => "McpExplainInput",
                "describe_read" => "DescribeReadInput",
                _ when readRoutes.Contains(name) => "ReadRoute",
                _ when contracts.FindCommand(name) is not null => "command",
                _ when endpointTools.Contains(name) => "endpoint",
                _ => null,
            };
            Assert.True(from is not null, $"{name} comes from no declaration: a hand-written tool.");
        }

        // And the other way round: every agent endpoint of the catalog is a tool.
        Assert.All(endpointTools, operationId => Assert.Contains(operationId, Names(contracts.ToMcpTools())));
    }

    [Fact]
    public void MP103_the_execute_plan_schema_is_generated_from_PlanRequest_not_written_by_hand()
    {
        // Same members as the record, in order: a hand-written schema drifts from PlanRequest's members.
        var input = Obj(Tool(Shipped().ToMcpTools(), ExecutePlan)["inputSchema"]);

        Assert.Equal(["steps", "planId", "provenance"], Obj(input["properties"]).Select(p => p.Key).ToArray());
        Assert.Equal(["steps"], Strings(input["required"]));
    }
}
