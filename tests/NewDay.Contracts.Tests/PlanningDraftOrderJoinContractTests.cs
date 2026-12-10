using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/planning.md <i>C1: change proposals for draft orders</i> and planning-extensions.md <i>C1:
/// <c>planning.draft-order-join</c></i> (#610) on the shipped catalog, no Docker: PX109 (the System page lists the new rule,
/// built-in, with its en/et title; the generator writes its request and result schemas with the spec's members), the
/// C1 labels (<i>Labels (C1)</i>) on <c>planning.set-item-parameters</c>, <c>planning.item-parameter-list</c>,
/// <c>planning.proposals</c> and <c>planning.save-proposals</c>, the new lot-size request members, and en/et texts with a
/// next step for every C1 error code (<i>Errors (C1)</i>, as MRP85). Names only.
/// </summary>
public sealed class PlanningDraftOrderJoinContractTests
{
    private const string Slot = "planning.draft-order-join";

    private static readonly SystemCoreInfo Core = new("1.0.0", "3f2a9c1", 9, "sha256:0123456789abcdef");

    private static readonly Lazy<ModuleCatalog> Catalog = new(() => ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    private static readonly Lazy<ContractSet> Contracts = new(() => ContractSet.Generate(Catalog.Value).WithCommandScopes(ScopeCatalog.Default.ScopeFor));

    private static readonly Lazy<JsonObject> Metadata = new(() => Contracts.Value.ToUiMetadata());

    private static SystemCompanyInfo DemoCompany() =>
        SystemOverview.Build(Core, Catalog.Value, new CompanyCountryPacks("EE", []), []).Company!;

    private static JsonObject Schemas() => Obj(Obj(Contracts.Value.ToOpenApi()["components"])["schemas"]);

    private static string[] Members(JsonObject schema) => [.. Obj(schema["properties"]).Select(p => p.Key).Order(StringComparer.Ordinal)];

    private static JsonObject Schema(string name) =>
        Schemas()[name] as JsonObject ?? throw new Xunit.Sdk.XunitException($"No schema {name}.");

    private static JsonObject Query(string name) =>
        Arr(Metadata.Value["queries"]).Select(Obj).SingleOrDefault(q => Str(q["name"]) == name)
            ?? throw new Xunit.Sdk.XunitException($"The UI metadata has no query '{name}'.");

    private static JsonObject UiCommand(string name) =>
        Arr(Metadata.Value["commands"]).Select(Obj).SingleOrDefault(c => Str(c["name"]) == name)
            ?? throw new Xunit.Sdk.XunitException($"The UI metadata has no command '{name}'.");

    private static JsonObject Field(JsonObject command, string path) =>
        Arr(command["fields"]).Select(Obj).SingleOrDefault(f => Str(f["path"]) == path)
            ?? throw new Xunit.Sdk.XunitException($"{Str(command["name"])} has no field '{path}'.");

    private static JsonObject Column(JsonObject query, string name) =>
        Arr(query["columns"]).Select(Obj).SingleOrDefault(c => Str(c["name"]) == name)
            ?? throw new Xunit.Sdk.XunitException($"{Str(query["name"])} has no column '{name}'.");

    private static (string En, string Et) Label(JsonNode? label) => (Str(Obj(label)["en"]), Str(Obj(label)["et"]));

    // ==== PX109 ==============================================================================================================

    [Fact]
    public void PX109_the_system_page_lists_the_draft_order_join_rule_built_in_with_its_title()
    {
        // [SCENARIO] PX109: Demo OÜ, no binding record; title en "Joining draft orders", et "Mustandtellimustega liitmine".
        var company = DemoCompany();
        var rule = Assert.Single(company.Rules, r => r.Slot == Slot);

        Assert.Equal("planning", rule.Module);
        Assert.Equal((RuleBindings.BuiltIn, (int?)null, false), (rule.Provider, rule.BindingVersion, rule.ProviderMissing));
        Assert.Equal(("Joining draft orders", "Mustandtellimustega liitmine"), (rule.Title["en"], rule.Title["et"]));
        Assert.False(string.IsNullOrWhiteSpace(rule.Description.GetValueOrDefault("en")), "The rule needs an English description.");
        Assert.False(string.IsNullOrWhiteSpace(rule.Description.GetValueOrDefault("et")), "The rule needs an Estonian description.");
        Assert.Empty(rule.Providers);
        Assert.Equal(SystemPointStatus.Provided, Assert.Single(company.ExtensionPoints, p => p.Point == Slot).Status);
    }

    [Fact]
    public void PX109_the_catalog_knows_the_slot_as_a_chained_decision_rule_declared_by_planning()
    {
        var described = Catalog.Value.DescribeSlot(Slot);

        Assert.NotNull(described);
        Assert.Equal((SlotMode.Chained, true), (described.Mode, described.IsRule));
        var declared = Assert.Single(Catalog.Value.DecisionRules, r => r.Point.Code == Slot);
        Assert.Equal("planning", declared.Module);
        Assert.Equal(Slot + "-request", ContractNameAttribute.Of(declared.RequestType));
        Assert.Equal(Slot + "-result", ContractNameAttribute.Of(declared.ResultType));
    }

    [Fact]
    public void PX109_the_generator_writes_the_request_and_result_schemas_with_the_spec_members_and_lists_the_rule()
    {
        // [SCENARIO] PX109: the records of planning-extensions C1, camelCase.
        Assert.Equal(
            ["asOf", "batchWindowDays", "candidates", "company", "currency", "itemNo", "joinDraftOrders", "kind", "locationCode", "neededOn", "quantity", "vendorId"],
            Members(Schema(Slot + "-request")));
        Assert.Equal(["candidate"], Members(Schema(Slot + "-result")));

        var rule = Arr(Metadata.Value["rules"]).Select(Obj).SingleOrDefault(r => Str(r["slot"]) == Slot)
            ?? throw new Xunit.Sdk.XunitException($"No generated rule {Slot}.");
        Assert.Equal("planning", Str(rule["module"]));
        Assert.Equal(("Joining draft orders", "Mustandtellimustega liitmine"), Label(rule["labels"]));
        Assert.Equal((Slot + "-request", Slot + "-result"), (Str(rule["request"]), Str(rule["result"])));
    }

    [Fact]
    public void PX109_the_candidate_schema_has_the_spec_members()
    {
        var request = Schema(Slot + "-request");
        var candidates = Obj(Obj(request["properties"])["candidates"]);
        var items = candidates["items"] as JsonObject ?? throw new Xunit.Sdk.XunitException($"candidates has no items: {candidates.ToJsonString()}");
        var candidate = items["$ref"] is JsonValue reference
            ? Schema(Str(reference).Split('/')[^1])
            : items;

        Assert.Equal(["dueDate", "lineNo", "orderNo", "orderVersion", "quantity", "startOrOrderDate"], Members(candidate));
    }

    [Fact]
    public void The_lot_size_request_gains_changesOrder_and_quantityBefore()
    {
        // planning-extensions C1: "LotSizeRequest gains two optional members after #600's".
        var members = Members(Schema("planning.lot-size-request"));

        Assert.Contains("changesOrder", members);
        Assert.Contains("quantityBefore", members);
    }

    // ==== Labels (C1) ==========================================================================================================

    [Fact]
    public void The_parameter_command_and_list_label_joinDraftOrders()
    {
        Assert.Equal(("Change draft orders", "Muuda mustandtellimusi"), Label(Field(UiCommand("planning.set-item-parameters"), "joinDraftOrders")["labels"]));
        Assert.Equal(("Change draft orders", "Muuda mustandtellimusi"), Label(Column(Query("planning.item-parameter-list"), "joinDraftOrders")["label"]));
    }

    [Theory]
    [InlineData("changesOrder", "Changes order", "Muudab tellimust")]
    [InlineData("changesLine", "Order line", "Tellimuse rida")]
    [InlineData("orderVersion", "Order version", "Tellimuse versioon")]
    [InlineData("quantityBefore", "Quantity before", "Kogus enne")]
    public void The_planned_orders_grid_and_the_save_carry_the_C1_columns(string member, string en, string et)
    {
        // Labels (C1); Web: Planned orders shows Changes order and Quantity before.
        Assert.Equal((en, et), Label(Column(Query("planning.proposals"), member)["label"]));
        Assert.Equal((en, et), Label(Field(UiCommand("planning.save-proposals"), "proposals[]." + member)["labels"]));
    }

    [Fact]
    public void The_tool_schemas_stay_provider_safe()
    {
        ProviderSchema.AssertSafe(Contracts.Value.FindCommand("planning.save-proposals")!.ToolInputSchema(), "planning_save_proposals");
        ProviderSchema.AssertSafe(Contracts.Value.FindCommand("planning.set-item-parameters")!.ToolInputSchema(), "planning_set_item_parameters");
    }

    // ==== Errors (C1) ==========================================================================================================

    [Theory]
    [InlineData("planning.order-not-found")]
    [InlineData("planning.order-not-draft")]
    [InlineData("planning.order-changed")]
    [InlineData("planning.change-mismatch")]
    [InlineData("planning.change-duplicate")]
    public void Every_C1_code_has_en_and_et_texts_and_a_next_step_in_both(string code)
    {
        // Errors (C1), as MRP85.
        var errors = Obj(Obj(Metadata.Value["messages"])["errors"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)errors[code]?["message"]?["en"]), $"{code} needs an English text.");
        Assert.False(string.IsNullOrWhiteSpace((string?)errors[code]?["message"]?["et"]), $"{code} needs an Estonian text.");
        Assert.False(string.IsNullOrWhiteSpace((string?)errors[code]?["nextStep"]?["en"]), $"{code} needs an English next step.");
        Assert.False(string.IsNullOrWhiteSpace((string?)errors[code]?["nextStep"]?["et"]), $"{code} needs an Estonian next step.");
    }
}
