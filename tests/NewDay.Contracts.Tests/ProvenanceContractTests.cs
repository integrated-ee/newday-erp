using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>A command with a member the envelope reserves (spec PV3).</summary>
[ContractName("prov-clash.do")]
public sealed record ProvenanceClash(Guid CommandId, string Provenance) : Command(CommandId);

[ContractName("prov-clash.done")]
public sealed record ProvenanceClashDone(string Text) : Event;

public sealed class ProvenanceClashModule : IModule
{
    public string Name => "prov-clash";

    public void Register(IModuleBuilder builder) => builder
        .Event<ProvenanceClashDone>()
        .Handle<ProvenanceClash>((c, _) => Decision.Emit(StreamId.For("prov-clash.thing", "k"), new ProvenanceClashDone(c.Provenance)));
}

/// <summary>
/// Spec docs/specs/provenance-and-activity-log.md PV1-PV3, PV40, PV41 and the activity log's metadata (section 5), on the
/// contracts generated from the shipped modules: one generated <c>provenance</c> envelope in every command tool, command
/// schema and plan; its source kinds; the reserved name; which commands require a reason and how the surfaces say so;
/// and the <c>activity.list</c> query and view. No Docker.
/// </summary>
public sealed class ProvenanceContractTests
{
    /// <summary>The commands of spec section 3 that the shipped surfaces offer, in ordinal order.</summary>
    private static readonly string[] Marked =
    [
        "bank-entry.reverse-posting",
        "company.archive", // company-archive (#699)
        "company.set-country", // parties section 9 (#1017)
        "company.set-time-zone",
        "company.unarchive", // company-archive (#699)
        "dimension.set-global",
        "documents.set-company-profile",
        "e-invoice.connect-channel", // e-invoice-channel-seams decision 24 (#84)
        "e-invoice.disconnect-channel",
        "e-invoice.set-up",
        "feature.disable",
        "feature.enable",
        "follow-up.set-settings", // sales-assistant (#582): settings, [RequiresReason] (SA12)
        "inventory.set-late-cost-rule", // manufacturing M3 (#516), MF190, erratum E31
        "item.change-costing-method", // manufacturing M2 (#151), erratum E13
        "item.reverse-costing-method-change",
        "journal.post",
        "journal.reverse",
        "ledger-setup.set",
        "lot.correct-attributes", // manufacturing M2 (#151), erratum E13
        "payment-setup.set",
        "payment.reverse",
        "period.reopen",
        "planning.discard-proposals", // planning.md P3: [RequiresReason] (MRP74 (d), reason "re-plan")
        "policy.set-second-person", // second-person-setting decision 3 (#1107)
        "policy.update",
        "posting.set-general-setup",
        "production.cancel-order", // manufacturing M2 (#151)
        "production.close-order",
        "production.reopen-order",
        "production.reverse-posting",
        "project-entry.reverse",
        "project.set-billing-settings", // invoice-line-person-names decision 4 (#508)
        "project.set-invoice-line-person", // invoice-line-person-names decision 4 (#508)
        "project.set-posting-setup",
        "purchase.cancel-order", // orders O1 (#139), OR200
        "purchase.close-order",
        "purchase.mark-internal-correction", // annex-internal-pairs decision 1 (#435)
        "purchase.post-credit-memo",
        "purchase.reverse-credit-memo", // standalone-credit-memos SCM64 (#405)
        "purchase.reverse-receipt", // orders O1 (#139)
        "purchase.reverse-return-shipment", // orders O3 (#139)
        "purchase.unmark-internal-correction",
        "release-ring.set",
        "revaluation.reverse",
        "sales.cancel-order", // orders O2 (#139), OR200
        "sales.close-order",
        "sales.mark-internal-correction",
        "sales.post-credit-memo",
        "sales.reverse-credit-memo",
        "sales.reverse-return-receipt", // orders O3 (#139)
        "sales.reverse-shipment", // orders O2 (#139)
        "sales.unmark-internal-correction",
        "settlement.write-off",
        "stock.reverse", // inventory (#140)
        "vendor.confirm-bank-account-change",
        "vendor.request-bank-account-change",
        "year-end.hard-close", // year-end-close decisions 13 and 14 (#71, increment B), erratum YEE14
        "year-end.reopen",
    ];

    private static ContractSet Shipped() =>
        ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()))
            .WithCommandScopes(ScopeCatalog.Default.ScopeFor, ScopeCatalog.Default.Labels);

    /// <summary>
    /// The tools that run a command: those whose name is a command's tool name. Not simulate and explain, and not the read
    /// tools of agent-readable routes (spec generated-module-routes, #376), which take no provenance.
    /// </summary>
    private static JsonObject[] CommandTools(ContractSet contracts, JsonObject tools) =>
        [.. Arr(tools["tools"]).Select(Obj).Where(t => contracts.FindCommand(Str(t["name"])) is not null)];

    private static JsonObject[] UiCommands(JsonObject metadata) => [.. Arr(metadata["commands"]).Select(Obj)];

    private static void AssertProvenanceSchema(JsonNode? node, string where)
    {
        var schema = Obj(node);
        Assert.True(Types(schema["type"]).Contains("object"), $"{where}: provenance must be an object.");
        Assert.False(Bool(schema["additionalProperties"]), $"{where}: provenance takes no other members.");
        var properties = Obj(schema["properties"]);
        Assert.Equal(["reason", "sources"], Keys(properties));

        var reason = Obj(properties["reason"]);
        Assert.Contains("string", Types(reason["type"]));
        Assert.Equal(1000m, Num(reason["maxLength"]));

        var sources = Obj(properties["sources"]);
        Assert.Contains("array", Types(sources["type"]));
        Assert.Equal(20m, Num(sources["maxItems"]));
        var item = Obj(sources["items"]);
        Assert.False(Bool(item["additionalProperties"]), $"{where}: a source is only kind and id (no label, hash or vouched).");
        Assert.Equal(["id", "kind"], Strings(item["required"]).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(["id", "kind"], Keys(item["properties"]));
        Assert.NotEmpty(Strings(Obj(Obj(item["properties"])["kind"])["enum"]));
        var id = Obj(Obj(item["properties"])["id"]);
        Assert.Equal((1m, 200m), (Num(id["minLength"]), Num(id["maxLength"])));
    }

    [Fact]
    public void PV1_every_command_tool_and_the_simulate_tool_take_the_same_optional_provenance()
    {
        // [SCENARIO] PV1: one generated definition (design rule 5); never required by the schema (the reason is required
        // of agents by the kernel, which knows the caller).
        var contracts = Shipped();
        var tools = contracts.ToMcpTools();
        var commandTools = CommandTools(contracts, tools);
        Assert.True(commandTools.Length > 100, "Precondition: the shipped tools.");

        string? first = null;
        foreach (var tool in commandTools.Append(Arr(tools["tools"]).Select(Obj).Single(t => Str(t["name"]) == McpToolSchema.SimulateTool)))
        {
            var input = Obj(tool["inputSchema"]);
            var name = Str(tool["name"]);
            Assert.True(Obj(input["properties"]).ContainsKey("provenance"), $"{name} must take provenance.");
            Assert.DoesNotContain("provenance", input["required"] is null ? [] : Strings(input["required"]));
            AssertProvenanceSchema(Obj(input["properties"])["provenance"], name);
            var text = Obj(input["properties"])["provenance"]!.ToJsonString();
            first ??= text;
            Assert.Equal(first, text);
        }
    }

    [Fact]
    public void PV1_openapi_describes_provenance_once_and_every_command_schema_and_the_plan_request_reference_it()
    {
        // [SCENARIO] PV1 on OpenAPI.
        var contracts = Shipped();
        var openApi = contracts.ToOpenApi();
        var schemas = Obj(Obj(openApi["components"])["schemas"]);
        AssertProvenanceSchema(schemas["Provenance"], "components.schemas.Provenance");

        // Command schemas by kind: the contract set's commands. Other contracts also carry x-contract (the decision-rule
        // request and result schemas of planning-extensions X1) and are not commands, so they have no provenance.
        var commandNames = contracts.Commands.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        var commandSchemas = schemas.Where(s => commandNames.Contains(s.Key)).ToArray();
        Assert.True(commandSchemas.Length > 100, "Precondition: the shipped command schemas.");
        Assert.All(commandSchemas, s => Assert.Equal(s.Key, Str(Obj(s.Value)["x-contract"])));
        foreach (var (name, schema) in commandSchemas.Append(new KeyValuePair<string, JsonNode?>("PlanRequest", schemas["PlanRequest"])))
        {
            var provenance = Obj(Obj(Obj(schema)["properties"])["provenance"]);
            Assert.Equal("#/components/schemas/Provenance", Str(provenance["$ref"]));
        }
    }

    [Fact]
    public void PV2_the_source_kinds_are_the_record_entities_bank_entries_and_files_never_the_vouched_kinds()
    {
        // [SCENARIO] PV2: a surface names the records and inputs it used; the kinds the kernel and its workers vouch for
        // (event, email, schedule, exchange-rates) cannot be claimed by a caller.
        var contracts = Shipped();
        var simulate = Arr(contracts.ToMcpTools()["tools"]).Select(Obj).Single(t => Str(t["name"]) == McpToolSchema.SimulateTool);
        var kind = Obj(Obj(Obj(Obj(Obj(Obj(simulate["inputSchema"])["properties"])["provenance"])["properties"])["sources"])["items"]);
        var kinds = Strings(Obj(Obj(kind["properties"])["kind"])["enum"]);
        string[] vouched = ["event", "email", "schedule", "exchange-rates"];

        // A record entity whose name is a kind the kernel vouches for (schedule) stays out (review of #368).
        var entities = Arr(contracts.ToUiMetadata()["records"]).Select(r => Str(Obj(r)["entity"])).Where(e => !vouched.Contains(e)).ToArray();

        Assert.Contains("inbound-e-invoice", entities);
        Assert.Contains("inbox-item", entities);
        Assert.All(entities, e => Assert.Contains(e, kinds));
        Assert.Contains("bank-entry", kinds);
        Assert.Contains("file", kinds);
        Assert.DoesNotContain("event", kinds);
        Assert.DoesNotContain("email", kinds);
        Assert.DoesNotContain("schedule", kinds);
        Assert.DoesNotContain("exchange-rates", kinds);
    }

    [Fact]
    public void PV3_a_command_member_named_provenance_fails_generation()
    {
        // [SCENARIO] PV3: the envelope member is reserved, as commandId is.
        var error = Assert.Throws<ContractGenerationException>(() => ContractSet.Generate(ModuleCatalog.Build([new ProvenanceClashModule()])));

        Assert.Contains("prov-clash.do", error.Message, StringComparison.Ordinal);
        Assert.Contains("provenance", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PV40_exactly_the_corrections_settings_and_erasure_carry_requires_reason()
    {
        // [SCENARIO] PV40: decision 2's list, with the choices of open question 3.
        var contracts = Shipped();
        var names = UiCommands(contracts.ToUiMetadata()).Select(c => Str(c["name"])).ToArray();

        var marked = names
            .Where(n => contracts.FindCommand(n)!.CommandType.IsDefined(typeof(RequiresReasonAttribute), inherit: false))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(Marked, marked);
        // settlement.write-off (#372, marked at integration) has its own reason member, as the credit memo.
        string[] withMember = ["sales.post-credit-memo", "settlement.write-off", "year-end.hard-close", "year-end.reopen"];
        Assert.All(withMember, n => Assert.Equal("Reason", RequiresReason(contracts.FindCommand(n)!.CommandType).Member));
        Assert.All(Marked.Where(n => !withMember.Contains(n)), n => Assert.Null(RequiresReason(contracts.FindCommand(n)!.CommandType).Member));
        Assert.True(typeof(ErasePersonalData).IsDefined(typeof(RequiresReasonAttribute), inherit: false), "person-data.erase needs a reason.");

        static RequiresReasonAttribute RequiresReason(Type type) =>
            (RequiresReasonAttribute)Attribute.GetCustomAttribute(type, typeof(RequiresReasonAttribute), inherit: false)!;
    }

    [Fact]
    public void PV1_every_tool_is_a_command_tool_with_provenance_or_a_read_only_tool_without_it()
    {
        // [SCENARIO] PV1 with generated-module-routes (#376): a tool that runs no command (explain, the report read tools)
        // is read-only and takes no provenance, like explain; every other tool but simulate runs a command. So narrowing
        // CommandTools to commands cannot let a state-changing tool without provenance slip through.
        var contracts = Shipped();
        var tools = Arr(contracts.ToMcpTools()["tools"]).Select(Obj).ToArray();
        // mcp-parity decision 7: execute_plan takes simulate's PlanRequest (with provenance) and runs commands.
        // mcp-parity decision 5: the three upload tools change state through their routes and take the reason as the form
        // member reason (ProvenanceEnvelope.ReadUploadReason), as over REST, not the provenance envelope. Exactly these.
        string[] uploadTools = ["upload_bank_statement", "upload_inbox_file", "upload_attachment_content"];
        Assert.Equal(uploadTools.Length, tools.Count(t => uploadTools.Contains(Str(t["name"]))));
        foreach (var upload in tools.Where(t => uploadTools.Contains(Str(t["name"]))))
        {
            var name = Str(upload["name"]);
            var properties = Obj(Obj(upload["inputSchema"])["properties"]);
            Assert.False(Bool(Obj(upload["annotations"])["readOnlyHint"]), $"{name} changes state, so it is not read-only.");
            Assert.False(properties.ContainsKey("provenance"), $"{name} takes its reason as a form member, not provenance.");
            Assert.Equal(name != "upload_attachment_content", properties.ContainsKey(ProvenanceEnvelope.UploadReasonField));
        }

        var readTools = tools.Where(t => Str(t["name"]) is not (McpToolSchema.SimulateTool or "execute_plan") && !uploadTools.Contains(Str(t["name"])) && contracts.FindCommand(Str(t["name"])) is null).ToArray();

        Assert.Contains(readTools, t => Str(t["name"]) == "explain");
        Assert.Contains(readTools, t => Str(t["name"]) == "run_report");
        foreach (var tool in readTools)
        {
            var name = Str(tool["name"]);
            Assert.True(Bool(Obj(tool["annotations"])["readOnlyHint"]), $"{name} runs no command, so it must be read-only.");
            Assert.False(Obj(Obj(tool["inputSchema"])["properties"]).ContainsKey("provenance"), $"{name} only reads, so it takes no provenance.");
        }

        foreach (var tool in tools.Where(t => contracts.FindCommand(Str(t["name"])) is not null || Str(t["name"]) == "execute_plan"))
        {
            Assert.True(Obj(Obj(tool["inputSchema"])["properties"]).ContainsKey("provenance"), $"{Str(tool["name"])} runs a command, so it takes provenance.");
        }
    }

    [Fact]
    public void PV41_the_ui_metadata_openapi_and_mcp_say_which_commands_need_a_reason()
    {
        // [SCENARIO] PV41: the web app builds its Reason field from requiresReason / reasonField; REST clients read
        // x-requires-reason; an agent reads the tool description.
        var contracts = Shipped();
        var commands = UiCommands(contracts.ToUiMetadata());

        var flagged = commands.Where(c => c["requiresReason"] is JsonValue v && v.GetValue<bool>()).Select(c => Str(c["name"])).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(Marked, flagged);
        Assert.Equal(["sales.post-credit-memo", "settlement.write-off", "year-end.hard-close", "year-end.reopen"], commands.Where(c => c.ContainsKey("reasonField")).Select(c => Str(c["name"])).Order(StringComparer.Ordinal));
        Assert.All(["sales.post-credit-memo", "settlement.write-off", "year-end.hard-close", "year-end.reopen"], n => Assert.Equal("reason", Str(commands.Single(c => Str(c["name"]) == n)["reasonField"])));

        var paths = Obj(contracts.ToOpenApi()["paths"]);
        foreach (var (path, item) in paths.Where(p => p.Key.StartsWith("/commands/", StringComparison.Ordinal)))
        {
            var name = path["/commands/".Length..].Replace("/simulate", "", StringComparison.Ordinal);
            var operation = Obj(Obj(item)["post"]);
            var says = operation["x-requires-reason"] is JsonValue v && v.GetValue<bool>();
            Assert.True(says == Marked.Contains(name), $"{path}: x-requires-reason must be {Marked.Contains(name)}.");
        }

        foreach (var tool in CommandTools(contracts, contracts.ToMcpTools()))
        {
            var description = Str(tool["description"]);
            var contract = contracts.FindCommand(Str(tool["name"]))!.Name;
            Assert.Contains("provenance.reason", description, StringComparison.Ordinal);
            Assert.Equal(Marked.Contains(contract), description.Contains("A reason is required", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void PV70_the_activity_log_query_has_its_columns_filters_and_date_range_in_both_languages()
    {
        // [SCENARIO] Section 5: the query's row members, labels (en / et) and filters, generated like every query.
        var queries = Arr(Shipped().ToUiMetadata()["queries"]).Select(Obj);
        var query = queries.Single(q => Str(q["name"]) == "activity.list");

        Assert.Equal("activity", Str(query["entity"]));
        Assert.Equal(("Activity log", "Tegevuslogi"), (Str(Obj(query["label"])["en"]), Str(Obj(query["label"])["et"])));
        // command-warnings.md CW35 adds the hasWarnings filter.
        Assert.Equal(["actorId", "actorKind", "command", "hasReason", "hasWarnings", "onBehalfOfId", "record"], Strings(query["filters"]).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(["committedOn"], Strings(query["ranges"]));

        var columns = Arr(query["columns"]).Select(Obj).ToDictionary(c => Str(c["name"]), StringComparer.Ordinal);
        var expected = new Dictionary<string, (string En, string Et)>
        {
            ["committedAt"] = ("When", "Aeg"),
            ["committedOn"] = ("Date", "Kuupäev"),
            ["actorKind"] = ("Actor kind", "Tegija liik"),
            ["actorId"] = ("Actor", "Tegija"),
            ["onBehalfOfId"] = ("On behalf of", "Kelle nimel"),
            ["command"] = ("Command", "Käsk"),
            ["record"] = ("Record", "Kirje"),
            ["documentNo"] = ("Document", "Dokument"),
            ["reason"] = ("Reason", "Põhjus"),
            ["hasReason"] = ("Has reason", "Põhjusega"),
            ["sources"] = ("Sources", "Allikad"),
            ["warnings"] = ("Warnings", "Hoiatused"),
            ["hasWarnings"] = ("Has warnings", "Hoiatustega"),
        };
        foreach (var (name, (en, et)) in expected)
        {
            Assert.True(columns.TryGetValue(name, out var column), $"activity.list must have the column {name}.");
            Assert.Equal((en, et), (Str(Obj(column["label"])["en"]), Str(Obj(column["label"])["et"])));
        }

        var options = Arr(columns["actorKind"]["options"]).Select(Obj)
            .ToDictionary(o => Str(o["value"]), o => (Str(Obj(o["label"])["en"]), Str(Obj(o["label"])["et"])), StringComparer.Ordinal);
        Assert.Equal(("Person", "Isik"), options["person"]);
        Assert.Equal(("AI agent", "AI-agent"), options["agent"]);
        Assert.Equal(("Integration", "Liidestus"), options["plugin"]);
        Assert.Equal(("System", "Süsteem"), options["system"]);
    }

    [Fact]
    public void PV79_the_activity_log_view_ships_with_its_columns_and_filters()
    {
        // [SCENARIO] Section 5, the screen: the grid view the web app renders (views as data).
        var view = ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()).Views
            .Select(v => JsonElement.Parse(v))
            .Single(v => v.GetProperty("id").GetString() == "activity.list");

        Assert.Equal("grid", view.GetProperty("kind").GetString());
        Assert.Equal("activity.list", view.GetProperty("query").GetString());
        Assert.Equal(("Activity log", "Tegevuslogi"), (view.GetProperty("title").GetProperty("en").GetString(), view.GetProperty("title").GetProperty("et").GetString()));
        Assert.Equal(
            ["committedAt", "actorId", "onBehalfOfId", "command", "record", "documentNo", "reason", "sources", "warnings"],
            view.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("field").GetString()));
        Assert.Equal(
            ["actorKind", "command", "hasReason", "hasWarnings", "committedOn"],
            view.GetProperty("filters").EnumerateArray().Select(c => c.GetProperty("field").GetString()));
    }
}
