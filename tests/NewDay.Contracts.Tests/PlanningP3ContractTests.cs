using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/planning.md P3 and planning-extensions X2 in the generated contracts and views of the shipped distribution:
/// MRP80 (entry 38 <i>Planning proposals</i>), MRP84 (the three commands, four events, the set list and record, the new
/// members of <c>production.create-order</c> and <c>purchase.create-order</c>, en and et labels, provider-safe tool
/// schemas), MRP85 (every P3 and X2 code has en and et texts and next steps), MRP86 (<c>planning_accept_proposals</c>
/// says only a person may run it) and the scopes (<c>planning.propose</c>, <c>planning.approve</c>). Names only.
/// </summary>
public sealed class PlanningP3ContractTests
{
    private static readonly Lazy<ModuleCatalog> Catalog = new(() => ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    private static readonly Lazy<ContractSet> Contracts = new(() => ContractSet.Generate(Catalog.Value).WithCommandScopes(ScopeCatalog.Default.ScopeFor));

    private static readonly Lazy<JsonObject> Metadata = new(() => Contracts.Value.ToUiMetadata());

    private static Dictionary<string, JsonElement> Views() =>
        Catalog.Value.Views.Select(v => JsonElement.Parse(v)).ToDictionary(v => v.GetProperty("id").GetString()!, StringComparer.Ordinal);

    private static JsonObject? ViewAt(string section, int navOrder) =>
        Views().Values
            .Where(v => v.TryGetProperty("section", out var s) && s.GetProperty("id").GetString() == section && v.TryGetProperty("navOrder", out var n) && n.GetInt32() == navOrder)
            .Select(v => JsonNode.Parse(v.GetRawText())!.AsObject())
            .SingleOrDefault();

    private static JsonObject Query(string name) =>
        Arr(Metadata.Value["queries"]).Select(Obj).SingleOrDefault(q => Str(q["name"]) == name)
            ?? throw new Xunit.Sdk.XunitException($"The UI metadata has no query '{name}' (planning.md P3).");

    private static JsonObject UiCommand(string name) =>
        Arr(Metadata.Value["commands"]).Select(Obj).SingleOrDefault(c => Str(c["name"]) == name)
            ?? throw new Xunit.Sdk.XunitException($"The UI metadata has no command '{name}' (planning.md P3).");

    private static JsonObject Field(JsonObject command, string path) =>
        Arr(command["fields"]).Select(Obj).SingleOrDefault(f => Str(f["path"]) == path)
            ?? throw new Xunit.Sdk.XunitException($"{Str(command["name"])} has no field '{path}'.");

    private static (string En, string Et) Label(JsonNode? label) => (Str(Obj(label)["en"]), Str(Obj(label)["et"]));

    // ==== MRP84: the commands ===============================================================================================

    [Theory]
    [InlineData("planning.save-proposals", "planning_save_proposals", "Save proposals", "Salvesta ettepanekud", "planning.propose")]
    [InlineData("planning.accept-proposals", "planning_accept_proposals", "Accept proposals", "Kinnita ettepanekud", "planning.approve")]
    [InlineData("planning.discard-proposals", "planning_discard_proposals", "Discard proposals", "Loobu ettepanekutest", "planning.propose")]
    public void MRP84_the_P3_commands_ship_as_REST_MCP_tools_and_UI_metadata_labelled_en_and_et_with_their_scope(string name, string tool, string en, string et, string scope)
    {
        // [SCENARIO] MRP84
        var command = Contracts.Value.FindCommand(name) ?? throw new Xunit.Sdk.XunitException($"The distribution must ship {name}.");
        Assert.Equal(tool, command.ToolName);
        var schema = command.ToolInputSchema();
        ProviderSchema.AssertSafe(schema, tool);
        Assert.DoesNotContain("\"oneOf\"", schema.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("\"anyOf\"", schema.ToJsonString(), StringComparison.Ordinal);

        var paths = Obj(Contracts.Value.ToOpenApi()["paths"]);
        Assert.True(paths.ContainsKey($"/commands/{name}"), $"REST must offer /commands/{name}.");
        Assert.True(paths.ContainsKey($"/commands/{name}/simulate"), $"REST must offer the simulation of {name}.");

        var ui = UiCommand(name);
        Assert.Equal((en, et), Label(ui["labels"]));
        var unlabelled = Arr(ui["fields"]).Select(Obj).Where(f => Obj(f["labels"])["en"] is null || Obj(f["labels"])["et"] is null).Select(f => Str(f["path"])).ToArray();
        Assert.Empty(unlabelled);
        Assert.Equal(scope, ScopeCatalog.Default.ScopeFor(name));
        Assert.Contains(scope, Arr(ui["scopes"]).Select(Str));
    }

    [Theory]
    [InlineData("setId", "Set", "Komplekt")]
    [InlineData("scope", "Plan scope", "Plaani ulatus")]
    [InlineData("basis", "Plan basis", "Plaani alus")]
    [InlineData("note", "Note", "Märkus")]
    [InlineData("source", "Source system", "Lähtesüsteem")]
    [InlineData("externalRef", "External reference", "Väline viide")]
    [InlineData("asOf", "Planning date", "Planeerimise kuupäev")]
    [InlineData("proposals[].cuts", "Cuts", "Lõiked")]
    [InlineData("proposals[].startDate", "Start date", "Alguskuupäev")]
    [InlineData("proposals[].dueDate", "Due date", "Tähtaeg")]
    [InlineData("proposals[].orderDate", "Order date", "Tellimuse kuupäev")]
    public void MRP84_the_save_fields_carry_the_labels_of_the_spec(string path, string en, string et)
    {
        // The Labels tables of planning.md and planning-extensions.md.
        Assert.Equal((en, et), Label(Field(UiCommand("planning.save-proposals"), path)["labels"]));
    }

    [Fact]
    public void MRP84_production_create_order_gains_plannedLots_and_sourceRef_and_purchase_create_order_gains_sourceRef()
    {
        // [SCENARIO] MRP84: "production.create-order gains plannedLots, sourceRef; purchase.create-order gains sourceRef".
        var production = UiCommand("production.create-order");
        Assert.Equal(("Planned lots", "Plaanitud partiid"), Label(Field(production, "plannedLots")["labels"]));
        Assert.Equal(("Source", "Allikas"), Label(Field(production, "sourceRef")["labels"]));
        foreach (var member in new[] { "plannedLots[].componentLineNo", "plannedLots[].lot", "plannedLots[].quantity" })
        {
            var labels = Obj(Field(production, member)["labels"]);
            Assert.True(labels["en"] is not null && labels["et"] is not null, $"{member} needs en and et labels.");
        }

        Assert.Equal(("Source", "Allikas"), Label(Field(UiCommand("purchase.create-order"), "sourceRef")["labels"]));
        ProviderSchema.AssertSafe(Contracts.Value.FindCommand("production.create-order")!.ToolInputSchema(), "production_create_order");

        // sourceRef is display text of at most 50 characters; the contract carries the bound (and the handlers refuse more, erratum PE33).
        foreach (var name in new[] { "production.create-order", "purchase.create-order" })
        {
            var schema = Contracts.Value.FindCommand(name)!.ToolInputSchema();
            Assert.Equal(50, (int?)Obj(Obj(schema["properties"])["sourceRef"])["maxLength"]);
        }
    }

    // ==== MRP84: the events ===================================================================================================

    [Theory]
    [InlineData("planning.proposals-saved")]
    [InlineData("planning.proposals-accepted")]
    [InlineData("planning.proposals-discarded")]
    [InlineData("planning.acceptance-recorded")]
    public void MRP84_the_P3_events_are_in_the_contracts_of_the_planning_module(string name)
    {
        // [SCENARIO] MRP84
        var e = Contracts.Value.Events.SingleOrDefault(x => x.Name == name) ?? throw new Xunit.Sdk.XunitException($"The distribution must ship the event {name}.");
        Assert.Equal("planning", e.Module);
    }

    // ==== MRP84: the list and the record; MRP80: entry 38 ===================================================================

    [Fact]
    public void MRP84_the_set_list_is_a_query_with_every_column_labelled_and_filters_status_location_and_origin()
    {
        // [SCENARIO] MRP84; X2: the origin column and filter.
        var query = Query("planning.proposal-set-list");
        var unlabelled = Arr(query["columns"]).Select(Obj).Where(c => c["label"] is not JsonObject l || l["en"] is null || l["et"] is null).Select(c => Str(c["name"])).ToArray();
        Assert.Empty(unlabelled);
        var columns = Arr(query["columns"]).Select(Obj).Select(c => Str(c["name"])).ToArray();
        Assert.Superset(new HashSet<string>(["setId", "no", "status", "locationCode", "origin"], StringComparer.Ordinal), new HashSet<string>(columns, StringComparer.Ordinal));
        var status = Arr(query["columns"]).Select(Obj).Single(c => Str(c["name"]) == "status");
        var options = Arr(status["options"]).Select(Obj).ToDictionary(o => Str(o["value"]), o => Label(o["label"]), StringComparer.Ordinal);
        Assert.Equal(("Saved", "Salvestatud"), options["saved"]);
        Assert.Equal(("Accepted", "Kinnitatud"), options["accepted"]);
        Assert.Equal(("Discarded", "Loobutud"), options["discarded"]);
    }

    [Fact]
    public void MRP80_planning_proposals_is_entry_38_of_manufacturing_without_New_opening_the_set_record()
    {
        // [SCENARIO] MRP80: 38 planning.proposal-set-list, Planning proposals / Planeerimise ettepanekud, row opens
        // planning-proposal-set, no scope, no New.
        var view = ViewAt("manufacturing", 38) ?? throw new Xunit.Sdk.XunitException("No manufacturing entry at navOrder 38 (Planning proposals).");

        Assert.Equal(("grid", "planning.proposal-set-list"), (Str(view["kind"]), Str(view["query"])));
        Assert.Equal(("Planning proposals", "Planeerimise ettepanekud"), Label(view["title"]));
        Assert.True(view["scope"] is null, $"Entry 38 needs no scope: {view["scope"]?.ToJsonString()}");
        Assert.True(view["create"] is null || view["create"]!.ToJsonString() == "false", $"Entry 38 has no New: {view["create"]?.ToJsonString()}");
        Assert.Contains(Catalog.Value.RecordReads, r => r.Entity == "planning-proposal-set");
    }

    // ==== MRP86: the accept tool ==============================================================================================

    [Fact]
    public void MRP86_the_accept_tools_description_says_only_a_person_may_run_it()
    {
        // [SCENARIO] MRP86
        var tool = Arr(Contracts.Value.ToMcpTools()["tools"]).Select(Obj).SingleOrDefault(t => Str(t["name"]) == "planning_accept_proposals")
            ?? throw new Xunit.Sdk.XunitException("No MCP tool planning_accept_proposals.");

        Assert.Contains("person", Str(tool["description"]), StringComparison.OrdinalIgnoreCase);
    }

    // ==== MRP85: the codes =====================================================================================================

    [Theory]
    [InlineData("planning.set-id-invalid")]
    [InlineData("planning.set-exists")]
    [InlineData("planning.proposals-required")]
    [InlineData("planning.proposal-duplicate-id")]
    [InlineData("planning.proposal-set-too-large")]
    [InlineData("planning.quantity-invalid")]
    [InlineData("planning.date-invalid")]
    [InlineData("planning.pattern-not-found")]
    [InlineData("planning.cut-lot-not-found")]
    [InlineData("planning.cut-lot-wrong-item")]
    [InlineData("planning.cut-too-narrow")]
    [InlineData("planning.cut-over-length")]
    [InlineData("planning.cut-source-invalid")]
    [InlineData("planning.proposal-skipped")]
    [InlineData("planning.accept-needs-person")]
    [InlineData("planning.set-not-found")]
    [InlineData("planning.set-not-open")]
    [InlineData("planning.proposals-superseded")]
    [InlineData("planning.proposal-not-found")]
    [InlineData("planning.proposal-depends")]
    [InlineData("planning.proposals-stale")]
    [InlineData("planning.stale-check-failed")]
    [InlineData("planning.nothing-to-save")]
    [InlineData("planning.scope-required")]
    [InlineData("planning.source-invalid")]
    [InlineData("planning.external-ref-invalid")]
    [InlineData("production.planned-lot-invalid")]
    [InlineData("production.source-ref-invalid")]
    [InlineData("purchase.source-ref-invalid")]
    public void MRP85_every_P3_and_X2_code_has_en_and_et_texts_and_a_next_step_in_both(string code)
    {
        // [SCENARIO] MRP85. planning.nothing-to-save's next step is "none needed" in words (Errors).
        var errors = Obj(Obj(Metadata.Value["messages"])["errors"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)errors[code]?["message"]?["en"]), $"{code} needs an English text.");
        Assert.False(string.IsNullOrWhiteSpace((string?)errors[code]?["message"]?["et"]), $"{code} needs an Estonian text.");
        Assert.False(string.IsNullOrWhiteSpace((string?)errors[code]?["nextStep"]?["en"]), $"{code} needs an English next step.");
        Assert.False(string.IsNullOrWhiteSpace((string?)errors[code]?["nextStep"]?["et"]), $"{code} needs an Estonian next step.");
    }
}
