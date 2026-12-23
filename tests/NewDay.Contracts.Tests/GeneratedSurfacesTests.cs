using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NewDay.Contracts.Tests.Toy;
using NewDay.Host;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// The keywords every LLM provider accepts in a tool input schema, written down here independently
/// of the implementation's list: if McpToolSchema's list grows a keyword some provider rejects (e.g.
/// multipleOf, anyOf, $ref, x-*), these tests catch it instead of an agent at runtime.
/// </summary>
public static partial class ProviderSchema
{
    public static readonly IReadOnlySet<string> Keywords = new HashSet<string>(StringComparer.Ordinal)
    {
        "type", "properties", "required", "additionalProperties", "items", "enum", "title",
        "description", "format", "pattern", "minimum", "maximum", "minLength", "maxLength", "default",

        // The provenance envelope's sources are at most 20 (#368, spec provenance-and-activity-log PV1); Anthropic and
        // OpenAI (non-strict) accept maxItems.
        "maxItems",
    };

    private static readonly HashSet<string> JsonTypes = new(StringComparer.Ordinal) { "object", "array", "string", "number", "integer", "boolean", "null" };

    [GeneratedRegex("^[a-z0-9_]{1,64}$", RegexOptions.CultureInvariant)]
    public static partial Regex ToolName();

    /// <summary>Fails listing every keyword at any depth that a provider would reject.</summary>
    public static void AssertSafe(JsonNode? schema, string what)
    {
        var problems = new List<string>();
        Walk(schema, what, problems);
        if (problems.Count > 0)
        {
            Assert.Fail("A tool input schema must use only provider-safe keywords:" + Environment.NewLine + string.Join(Environment.NewLine, problems));
        }
    }

    private static void Walk(JsonNode? schema, string path, List<string> problems)
    {
        if (schema is not JsonObject node)
        {
            problems.Add($"{path} is not a schema object.");
            return;
        }

        foreach (var (keyword, value) in node)
        {
            if (!Keywords.Contains(keyword))
            {
                problems.Add($"{path}: keyword '{keyword}' is not provider-safe.");
            }

            switch (keyword)
            {
                case "type":
                    foreach (var type in Types(value).Where(t => !JsonTypes.Contains(t)))
                    {
                        problems.Add($"{path}: unknown type '{type}'.");
                    }

                    break;
                case "properties" when value is JsonObject properties:
                    foreach (var (name, child) in properties)
                    {
                        Walk(child, $"{path}.properties.{name}", problems);
                    }

                    break;
                case "items":
                    Walk(value, path + ".items", problems);
                    break;
                case "additionalProperties" when value is JsonObject:
                    Walk(value, path + ".additionalProperties", problems);
                    break;
            }
        }
    }
}

/// <summary>Scenario M1: MCP tool schemas are generated from the same records and are safe for every provider.</summary>
public sealed class McpToolGenerationTests
{
    [Fact]
    public void The_published_allowed_keywords_are_exactly_the_provider_safe_list()
    {
        // [SCENARIO] The list is a compatibility promise to every LLM provider; adding a keyword one
        // provider rejects (multipleOf, anyOf, $ref, x-*) would break tool registration there.
        Assert.True(
            McpToolSchema.AllowedKeywords.SetEquals(ProviderSchema.Keywords),
            "AllowedKeywords must be exactly: " + string.Join(", ", ProviderSchema.Keywords.Order(StringComparer.Ordinal)));
    }

    [Theory]
    [InlineData("toy.open-account", "toy_open_account")]
    [InlineData("toy.deposit", "toy_deposit")]
    [InlineData("sales.post-invoice", "sales_post_invoice")]
    [InlineData("localization.ee.submit-vat-return", "localization_ee_submit_vat_return")]
    public void A_tool_name_is_the_contract_name_with_dots_and_hyphens_as_underscores(string contract, string tool)
    {
        // [SCENARIO] Providers accept only [a-z0-9_] in tool names; the mapping must be predictable so
        // an agent (and a human reading logs) can tell which contract a tool runs.
        Assert.Equal(tool, McpToolSchema.ToolName(contract));
    }

    [Fact]
    public void Every_tool_input_schema_uses_only_provider_safe_keywords_at_every_depth()
    {
        // [SCENARIO] The full schema has x-scale, x-labels and multipleOf; the tool schema must drop
        // them everywhere, including inside the invoice line items, or providers refuse the tool.
        var contracts = ToyHost.ToyContracts();

        foreach (var command in contracts.Commands)
        {
            ProviderSchema.AssertSafe(command.ToolInputSchema(), command.ToolName);
        }

        foreach (var tool in Arr(contracts.ToMcpTools()["tools"]).Select(Obj))
        {
            Assert.Matches(ProviderSchema.ToolName(), Str(tool["name"]));
            ProviderSchema.AssertSafe(tool["inputSchema"], Str(tool["name"]));
        }
    }

    [Fact]
    public void The_tool_schema_keeps_the_shape_and_the_english_text_of_the_full_schema()
    {
        // [SCENARIO] Provider-safe means dropping keywords, not meaning: the agent still sees which
        // members are required, that unknown ones are refused, the nested lines and the captions.
        var invoice = ToyHost.ToyContracts().FindCommand("toy.issue-invoice")!.ToolInputSchema();
        var deposit = ToyHost.ToyContracts().FindCommand("toy.deposit")!.ToolInputSchema();
        var amount = Obj(Obj(deposit["properties"])["amount"]);
        var line = Obj(Obj(Obj(Obj(invoice["properties"])["lines"])["items"])["properties"]);

        Assert.Equal("Deposit", Str(deposit["title"]));
        Assert.False(Bool(deposit["additionalProperties"]));
        Assert.Equal(new[] { "accountNo", "amount", "commandId" }, Strings(deposit["required"]).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "number" }, Types(amount["type"]));
        Assert.False(amount.ContainsKey("multipleOf"));
        Assert.False(amount.ContainsKey("x-scale"));
        Assert.Equal("Line text", Str(Obj(line["description"])["title"]));
        Assert.Equal(new[] { "number" }, Types(Obj(line["quantity"])["type"]));
    }

    [Fact]
    public void ProviderSafe_strips_unsafe_keywords_inside_properties_items_and_additionalProperties_and_leaves_the_input_alone()
    {
        // [SCENARIO] A hand-made schema with every kind of unsafe keyword at every nesting level the
        // spec names; the input object must not be modified (contracts hand out fresh copies).
        var input = Obj(JsonNode.Parse("""
            {
              "type": "object", "title": "T", "x-module": "toy", "$schema": "https://json-schema.org/draft/2020-12/schema",
              "properties": {
                "a": { "type": "number", "multipleOf": 0.01, "x-scale": 2, "minimum": 0 },
                "b": { "type": "array", "items": { "type": "object", "anyOf": [], "properties": { "c": { "$ref": "#/x", "type": "string", "x-labels": {} } } } },
                "d": { "type": "object", "additionalProperties": { "type": "string", "x-hints": {} } }
              },
              "required": ["a"], "additionalProperties": false
            }
            """));
        var before = input.ToJsonString();

        var safe = McpToolSchema.ProviderSafe(input);

        ProviderSchema.AssertSafe(safe, "hand-made");
        Assert.Equal(before, input.ToJsonString());
        Assert.Equal("T", Str(safe["title"]));
        Assert.Equal(0m, Num(Obj(Obj(safe["properties"])["a"])["minimum"]));
        Assert.Equal("string", Str(Obj(Obj(Obj(Obj(Obj(safe["properties"])["b"])["items"])["properties"])["c"])["type"]));
        Assert.Equal("string", Str(Obj(Obj(Obj(safe["properties"])["d"])["additionalProperties"])["type"]));
        Assert.Equal(new[] { "a" }, Strings(safe["required"]));
    }

    [Fact]
    public void Mcp_tools_list_every_command_tool_by_name_then_simulate_then_explain()
    {
        // [SCENARIO] Command tools execute and commit, so they say so and are not read-only; simulate
        // and explain never change anything. Order is fixed so the generated file never reshuffles.
        var tools = Arr(ToyHost.ToyContracts().ToMcpTools()["tools"]).Select(Obj).ToArray();

        Assert.Equal(
            new[] { "toy_deposit", "toy_issue_invoice", "toy_open_account", McpToolSchema.SimulateTool, McpToolSchema.ExplainTool, McpToolSchema.ExecutePlanTool }.Concat(McpReadTools.Generic).ToArray(),
            tools.Select(t => Str(t["name"])).ToArray());
        var deposit = tools[0];
        Assert.Equal("Deposit", Str(deposit["title"]));
        Assert.Contains("Deposits money into an account.", Str(deposit["description"]), StringComparison.Ordinal);
        Assert.Contains("simulate", Str(deposit["description"]), StringComparison.Ordinal);
        var annotations = Obj(deposit["annotations"]);
        Assert.False(Bool(annotations["readOnlyHint"]));
        Assert.False(Bool(annotations["destructiveHint"]));
        Assert.True(Bool(annotations["idempotentHint"]));
        Assert.False(Bool(annotations["openWorldHint"]));
        Assert.True(Bool(Obj(tools[3]["annotations"])["readOnlyHint"]));
        Assert.True(Bool(Obj(tools[4]["annotations"])["readOnlyHint"]));
    }

    [Fact]
    public void The_simulate_tool_takes_steps_of_known_commands_and_the_explain_tool_a_kind_of_target()
    {
        // [SCENARIO] The step's command is an enum of contract names, so an agent cannot invent a
        // command; input is any object (each command's own schema is on its own tool).
        var tools = Arr(ToyHost.ToyContracts().ToMcpTools()["tools"]).Select(Obj).ToArray();
        var simulate = Obj(tools[3]["inputSchema"]);
        var step = Obj(Obj(Obj(simulate["properties"])["steps"])["items"]);
        var explain = Obj(tools[4]["inputSchema"]);

        Assert.Equal(new[] { "steps" }, Strings(simulate["required"]));
        Assert.False(Bool(simulate["additionalProperties"]));
        Assert.Equal(new[] { "null", "string" }, Types(Obj(Obj(simulate["properties"])["planId"])["type"]).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "toy.deposit", "toy.issue-invoice", "toy.open-account" }, Strings(Obj(Obj(step["properties"])["command"])["enum"]));
        Assert.Equal(new[] { "command", "input" }, Strings(step["required"]).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("object", Str(Obj(Obj(step["properties"])["input"])["type"]));
        Assert.Equal(new[] { "kind" }, Strings(explain["required"]));
        Assert.Equal("string", Str(Obj(Obj(explain["properties"])["kind"])["type"]));
    }

    [Fact]
    public void Two_contract_names_that_map_to_one_tool_name_are_refused_naming_the_tool()
    {
        // [SCENARIO] "clash.a-b" and "clash.a.b" both become "clash_a_b"; silently keeping one would
        // let an agent run a different command than it asked for.
        var catalog = ModuleCatalog.Build([new ClashModule()]);

        var exception = Assert.Throws<ContractGenerationException>(() => ContractSet.Generate(catalog));

        Assert.Contains(exception.Problems, p => p.Contains("clash_a_b", StringComparison.Ordinal));
    }

    [Fact]
    public void A_tool_name_longer_than_64_characters_is_refused()
    {
        // [SCENARIO] Providers reject tool names over 64 characters; failing at startup is better
        // than a tool that silently never appears for the agent.
        Assert.True(McpToolSchema.ToolName(LongNameModule.ContractName).Length > 64, "Precondition: the test name must be too long.");

        var exception = Assert.Throws<ContractGenerationException>(() => ContractSet.Generate(ModuleCatalog.Build([new LongNameModule()])));

        Assert.NotEmpty(exception.Problems);
    }

    [Fact]
    public void Every_generation_problem_is_listed_at_once()
    {
        // [SCENARIO] A module author fixes all problems in one go rather than one per build.
        var exception = Assert.Throws<ContractGenerationException>(() =>
            ContractSet.Generate(ModuleCatalog.Build([new ClashModule(), new LongNameModule()])));

        Assert.True(exception.Problems.Count >= 2, "Both the collision and the over-long name must be reported: " + string.Join(" | ", exception.Problems));
    }

    [Fact]
    public void The_host_refuses_to_start_with_colliding_tool_names()
    {
        // [SCENARIO] Contracts are generated eagerly when services are added, so a bad module stops the
        // host at startup rather than at the first MCP request.
        Assert.Throws<ContractGenerationException>(() => NewDayHost.CreateBuilder(["--environment=Testing"], [new ClashModule()]));
    }
}

/// <summary>Scenario M1: the contract version fingerprints every schema.</summary>
public sealed class ContractVersionTests
{
    private static string VersionOf(params IModule[] modules) => ContractSet.Generate(ModuleCatalog.Build(modules)).Version;

    [Fact]
    public void The_version_is_sha256_with_16_lowercase_hex_characters()
    {
        // [SCENARIO] Clients cache contracts by version; the format is part of the contract.
        Assert.Matches("^sha256:[0-9a-f]{16}$", VersionOf(new ToyModule()));
    }

    [Fact]
    public void The_same_modules_always_give_the_same_version()
    {
        // [SCENARIO] Deterministic: two builds of the same code must not report different contracts
        // (no timestamps, no dictionary order, no hash codes).
        Assert.Equal(VersionOf(new ToyModule()), VersionOf(new ToyModule()));
        var contracts = ToyHost.ToyContracts();
        Assert.Equal(contracts.Version, contracts.Version);
    }

    [Fact]
    public void Renaming_the_csharp_type_does_not_change_the_version()
    {
        // [SCENARIO] The contract name is the identity, the C# type name may change freely; a rename
        // must not look like a contract change to clients.
        Assert.Equal(VersionOf(new VersionModule<RenameV1>()), VersionOf(new VersionModule<RenameV1Renamed>()));
    }

    [Fact]
    public void Adding_a_member_changes_the_version()
    {
        // [SCENARIO] Any schema change must change the version, or cached clients keep a stale schema.
        Assert.NotEqual(VersionOf(new VersionModule<RenameV1>()), VersionOf(new VersionModule<RenameV2>()));
    }

    [Fact]
    public void Changing_only_a_label_changes_the_version()
    {
        // [SCENARIO] Labels are in the schema (title, x-labels) that UIs cache, so they count too.
        Assert.NotEqual(VersionOf(new VersionModule<RenameV1>()), VersionOf(new VersionModule<RenameV3>()));
    }
}

/// <summary>Scenario M1: OpenAPI is generated from the same contracts.</summary>
public sealed class OpenApiGenerationTests
{
    [Fact]
    public void OpenApi_describes_every_command_route_with_its_schema_and_the_version()
    {
        // [SCENARIO] Execute and simulate routes per command, plus the plan, simulate and contracts
        // routes; operation ids are the tool names so REST and MCP clients name things alike.
        var contracts = ToyHost.ToyContracts();
        var openApi = contracts.ToOpenApi();
        var paths = Obj(openApi["paths"]);

        Assert.Equal("3.1.0", Str(openApi["openapi"]));
        Assert.Equal("New Day ERP", Str(Obj(openApi["info"])["title"]));
        Assert.Equal(contracts.Version, Str(Obj(openApi["info"])["version"]));
        foreach (var command in contracts.Commands)
        {
            var execute = Obj(Obj(paths["/commands/" + command.Name])["post"]);
            var simulate = Obj(Obj(paths["/commands/" + command.Name + "/simulate"])["post"]);
            Assert.Equal(command.ToolName, Str(execute["operationId"]));
            Assert.Equal(command.ToolName + "_simulate", Str(simulate["operationId"]));
            var body = Obj(Obj(Obj(Obj(execute["requestBody"])["content"])["application/json"])["schema"]);
            Assert.Equal("#/components/schemas/" + command.Name, Str(body["$ref"]));
        }

        Assert.True(paths.ContainsKey("/simulate"), "POST /simulate must be described.");
        Assert.True(paths.ContainsKey("/plans"), "POST /plans must be described.");
        Assert.True(paths.ContainsKey("/contracts"), "GET /contracts must be described.");
    }

    [Fact]
    public void OpenApi_components_hold_every_full_command_schema_and_the_wire_records()
    {
        // [SCENARIO] REST clients get the full schema (x-scale kept, unlike MCP) and the shapes of
        // results and errors, all generated from the records.
        var openApi = ToyHost.ToyContracts().ToOpenApi();
        var schemas = Obj(Obj(openApi["components"])["schemas"]);

        foreach (var name in new[] { "toy.deposit", "toy.issue-invoice", "toy.open-account", "CommandResult", "PlanRequest", "ErrorResponse", "TypedError" })
        {
            Assert.True(schemas.ContainsKey(name), $"components.schemas must contain {name}.");
        }

        Assert.Equal(2m, Num(Obj(Obj(Obj(schemas["toy.deposit"])["properties"])["amount"])["x-scale"]));
    }

    [Fact]
    public void ToOpenApi_ToMcpTools_and_ToUiMetadata_return_fresh_copies()
    {
        // [SCENARIO] An endpoint or overlay editing its copy must not change what the next caller gets.
        var contracts = ToyHost.ToyContracts();

        contracts.ToOpenApi()["openapi"] = "2.0";
        Arr(contracts.ToMcpTools()["tools"]).Clear();
        contracts.ToUiMetadata()["version"] = "changed";

        Assert.Equal("3.1.0", Str(contracts.ToOpenApi()["openapi"]));
        Assert.Equal(16, Arr(contracts.ToMcpTools()["tools"]).Count); // 3 commands, simulate, explain, execute_plan, 9 generic reads (search: global-search.md, #122; get_approval: approval-review-card.md, #116), describe_read
        Assert.Equal(contracts.Version, Str(contracts.ToUiMetadata()["version"]));
    }
}

/// <summary>Scenario M1: UI metadata is generated from the same contracts.</summary>
public sealed class UiMetadataGenerationTests
{
    [Fact]
    public void Ui_metadata_lists_version_languages_commands_and_events()
    {
        // [SCENARIO] Languages are every language any label or hint uses, sorted but English first
        // ("de" sorts before "en", so a plain sort would be wrong); the UI offers exactly these.
        var contracts = ToyHost.ToyContracts();
        var ui = contracts.ToUiMetadata();

        Assert.Equal(contracts.Version, Str(ui["version"]));
        Assert.Equal(new[] { "en", "de", "et" }, Strings(ui["languages"]));
        Assert.Equal(new[] { "toy.deposit", "toy.issue-invoice", "toy.open-account" }, Arr(ui["commands"]).Select(c => Str(Obj(c)["name"])).ToArray());
        Assert.Equal(new[] { "toy.account-opened", "toy.deposited", "toy.invoice-issued" }, Arr(ui["events"]).Select(e => Str(Obj(e)["name"])).ToArray());
    }

    [Fact]
    public void A_command_entry_carries_module_tool_labels_hints_full_schema_and_fields()
    {
        // [SCENARIO] One entry has everything a form needs, from the same record; the field entry shape
        // (kind, required, nullable, labels, hints, scale, options) is pinned for the UI.
        var deposit = Obj(Arr(ToyHost.ToyContracts().ToUiMetadata()["commands"])[0]);

        Assert.Equal("toy", Str(deposit["module"]));
        Assert.Equal("toy_deposit", Str(deposit["tool"]));
        Assert.Equal("Sissemakse", Str(Obj(deposit["labels"])["et"]));
        Assert.Equal("Deposits money into an account.", Str(Obj(deposit["hints"])["en"]));
        Assert.Equal("toy.deposit", Str(Obj(deposit["schema"])["x-contract"]));
        Assert.Equal(2m, Num(Obj(Obj(Obj(deposit["schema"])["properties"])["amount"])["x-scale"]));

        var fields = Arr(deposit["fields"]).Select(Obj).ToArray();
        var accountNo = Assert.Single(fields, f => Str(f["path"]) == "accountNo");
        Assert.Equal("text", Str(accountNo["kind"]));
        Assert.True(Bool(accountNo["required"]));
        Assert.False(Bool(accountNo["nullable"]));
        Assert.Equal("Konto nr", Str(Obj(accountNo["labels"])["et"]));
        Assert.Empty(Obj(accountNo["hints"]));
        var amount = Assert.Single(fields, f => Str(f["path"]) == "amount");
        Assert.Equal(2m, Num(amount["scale"]));
        Assert.DoesNotContain(fields, f => Str(f["path"]) == "commandId");
    }

    [Fact]
    public void Command_scopes_appear_in_the_ui_metadata_only_when_given_and_keep_the_version()
    {
        // [SCENARIO] #221: the UI shows a create button only when the user's scopes allow the command, so the
        // metadata names the scope from the same catalog the server authorizes with; without one, none is listed.
        var plain = ToyHost.ToyContracts();
        var scoped = plain.WithCommandScopes(name => name == "toy.deposit" ? "toy.write" : null);

        Assert.All(Arr(plain.ToUiMetadata()["commands"]).Select(Obj), c => Assert.False(c.ContainsKey("scopes")));
        var commands = Arr(scoped.ToUiMetadata()["commands"]).Select(Obj).ToArray();
        Assert.Equal(new[] { "toy.write" }, Strings(Assert.Single(commands, c => Str(c["name"]) == "toy.deposit")["scopes"]));
        Assert.False(Assert.Single(commands, c => Str(c["name"]) == "toy.open-account").ContainsKey("scopes"));
        Assert.Equal(plain.Version, scoped.Version);
        Assert.True(JsonNode.DeepEquals(plain.ToOpenApi(), scoped.ToOpenApi()), "Scopes do not change the OpenAPI document.");

        // A tenant's overlay keeps the scopes.
        var overlaid = scoped.WithCommandSchemas("t1", _ => null);
        Assert.True(Obj(Arr(overlaid.ToUiMetadata()["commands"])[0]).ContainsKey("scopes"));
    }

    [Fact]
    public void An_event_entry_carries_module_labels_and_schema()
    {
        // [SCENARIO] Events show up in timelines and the audit view with their own captions.
        var deposited = Obj(Arr(ToyHost.ToyContracts().ToUiMetadata()["events"])[1]);

        Assert.Equal("toy.deposited", Str(deposited["name"]));
        Assert.Equal("toy", Str(deposited["module"]));
        Assert.Equal("Eingezahlt", Str(Obj(deposited["labels"])["de"]));
        Assert.Equal("object", Str(Obj(deposited["schema"])["type"]));
    }
}
