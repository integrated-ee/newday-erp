using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/planning.md P1 in the generated contracts and views of the shipped distribution: MRP80 (the entries 36,
/// 37 and 90, RN61), MRP84 (the P1 commands and queries, labels en and et, provider-safe tool schemas), MRP85 (every new
/// P1 error and warning code has en and et texts and every suggestion a next step in both), and the filter amendments
/// FP70 (<c>filterMultiple</c>) and LV80 (<c>filterRequired</c>). Only contract and view names are used (no Planning
/// type), so this file compiles today and fails until P1 ships.
/// </summary>
public sealed class PlanningP1ContractTests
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
            ?? throw new Xunit.Sdk.XunitException($"The UI metadata has no query '{name}' (planning.md P1).");

    private static JsonObject UiCommand(string name) =>
        Arr(Metadata.Value["commands"]).Select(Obj).SingleOrDefault(c => Str(c["name"]) == name)
            ?? throw new Xunit.Sdk.XunitException($"The UI metadata has no command '{name}' (planning.md P1).");

    private static (string En, string Et) Label(JsonNode? label) => (Str(Obj(label)["en"]), Str(Obj(label)["et"]));

    private static string[] Strings(JsonNode? node) => node is JsonArray array ? [.. array.Select(Str)] : [];

    // ==== MRP80: the entries ===========================================================================================

    [Theory]
    [InlineData(36, "planning.requirements", "Material requirements", "Materjalivajadus")]
    [InlineData(37, "planning.proposals", "Planned orders", "Planeeritud tellimused")]
    public void MRP80_the_plan_grids_are_entries_36_and_37_of_manufacturing_without_New(int navOrder, string query, string en, string et)
    {
        // [SCENARIO] MRP80, LV89 (#544)
        var view = ViewAt("manufacturing", navOrder) ?? throw new Xunit.Sdk.XunitException($"No manufacturing entry at navOrder {navOrder} (planning.md, Web and MCP).");

        Assert.Equal(("grid", query), (Str(view["kind"]), Str(view["query"])));
        Assert.Equal((en, et), Label(view["title"]));
        Assert.True(view["scope"] is null, $"{query} needs no scope: {view["scope"]?.ToJsonString()}");
        Assert.True(view["create"] is null || view["create"]!.ToJsonString() == "false", $"{query} create: {view["create"]?.ToJsonString()}");
        var filters = Arr(view["filters"]).Select(f => Str(Obj(f)["field"])).ToArray();
        Assert.Equal(["itemNo", "locationCode", "asOf"], filters);
    }

    [Fact]
    public void MRP80_planning_setup_is_entry_90_scoped_planning_setup_over_the_item_parameters()
    {
        // [SCENARIO] MRP80, as amended by erratum PE17: entry 90 keeps the item parameters; sourcing is entry 91.
        var view = ViewAt("manufacturing", 90) ?? throw new Xunit.Sdk.XunitException("No manufacturing entry at navOrder 90 (Planning setup).");

        Assert.Equal(("Planning setup", "Planeerimise seadistus"), Label(view["title"]));
        Assert.Equal("planning.setup", Str(view["scope"]));
        Assert.Equal(("grid", "planning.item-parameter-list"), (Str(view["kind"]), Str(view["query"])));
    }

    [Fact]
    public void PE17_sourcing_is_entry_91_scoped_planning_setup_with_New_set_sourcing()
    {
        // Erratum PE17 (the review of #492): sourcing could not be reached in the web; planning.sourcing-list ships as its
        // own entry 91 of manufacturing, scope planning.setup, create planning.set-sourcing.
        var view = ViewAt("manufacturing", 91) ?? throw new Xunit.Sdk.XunitException("No manufacturing entry at navOrder 91 (Sourcing, PE17).");

        Assert.Equal(("grid", "planning.sourcing-list", "planning.sourcing-list"), (Str(view["kind"]), Str(view["query"]), Str(view["id"])));
        Assert.Equal(("Sourcing", "Hankeallikad"), Label(view["title"]));
        Assert.Equal("planning.setup", Str(view["scope"]));
        Assert.True(view["create"] is JsonObject, $"Entry 91 must name its create form: {view["create"]?.ToJsonString()}");
        Assert.Equal("planning.set-sourcing", Str(view["create"]!["view"]));
        Assert.Contains(Views().Keys, id => id == "planning.set-sourcing");
    }

    [Fact]
    public void MRP80_RN61_no_two_views_of_a_section_share_a_navOrder_and_the_production_entries_keep_theirs()
    {
        // [SCENARIO] MRP80: RN61 holds; no navOrder of another entry changes.
        var placed = Views().Values
            .Where(v => v.TryGetProperty("section", out _) && v.TryGetProperty("navOrder", out _))
            .GroupBy(v => (v.GetProperty("section").GetProperty("id").GetString(), v.GetProperty("navOrder").GetInt32()))
            .Where(g => g.Count() > 1)
            .Select(g => $"{g.Key}: {string.Join(", ", g.Select(v => v.GetProperty("id").GetString()))}");
        Assert.Empty(placed);

        foreach (var (id, navOrder) in new[] { ("production.order-list", 10), ("production.posting-list", 20), ("production.wip", 30), ("production.wip-reconciliation", 32), ("production.absorption", 35) })
        {
            Assert.Equal(navOrder, Views()[id].GetProperty("navOrder").GetInt32());
        }
    }

    // ==== MRP84: commands, queries, labels, schemas ======================================================================

    [Theory]
    [InlineData("planning.set-item-parameters", "planning_set_item_parameters", "Set planning parameters", "Määra planeerimise parameetrid")]
    [InlineData("planning.set-sourcing", "planning_set_sourcing", "Set sourcing", "Määra hankeallikas")]
    public void MRP84_each_P1_command_ships_as_REST_an_MCP_tool_and_UI_metadata_labelled_en_and_et(string contract, string tool, string en, string et)
    {
        // [SCENARIO] MRP84
        var command = Contracts.Value.FindCommand(contract) ?? throw new Xunit.Sdk.XunitException($"The distribution must ship {contract}.");
        Assert.Equal(tool, command.ToolName);
        var schema = command.ToolInputSchema();
        ProviderSchema.AssertSafe(schema, tool);
        Assert.DoesNotContain("\"oneOf\"", schema.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("\"anyOf\"", schema.ToJsonString(), StringComparison.Ordinal);

        var paths = Obj(Contracts.Value.ToOpenApi()["paths"]);
        Assert.True(paths.ContainsKey($"/commands/{contract}"), $"REST must offer /commands/{contract}.");
        Assert.True(paths.ContainsKey($"/commands/{contract}/simulate"), $"REST must offer /commands/{contract}/simulate.");

        var ui = UiCommand(contract);
        Assert.Equal((en, et), Label(ui["labels"]));
        var unlabelled = Arr(ui["fields"]).Select(Obj).Where(f => Obj(f["labels"])["en"] is null || Obj(f["labels"])["et"] is null).Select(f => Str(f["path"])).ToArray();
        Assert.Empty(unlabelled);
    }

    [Theory]
    [InlineData("planning.set-item-parameters", "replenishment", "Replenishment: Purchase", "Täiendamine: Ost")]
    [InlineData("planning.set-item-parameters", "leadTimeDays", "Lead time (days)", "Tarneaeg (päeva)")]
    [InlineData("planning.set-item-parameters", "safetyStock", "Safety stock", "Kindlustusvaru")]
    [InlineData("planning.set-item-parameters", "minimumQuantity", "Minimum quantity", "Minimaalne kogus")]
    [InlineData("planning.set-item-parameters", "orderMultiple", "Order multiple", "Tellimuse kordsus")]
    [InlineData("planning.set-item-parameters", "batchWindowDays", "Batching window (days)", "Koondamise aken (päeva)")]
    [InlineData("planning.set-item-parameters", "nominalLength", "Nominal length", "Nominaalpikkus")]
    [InlineData("planning.set-item-parameters", "nominalWidth", "Nominal width (mm)", "Nominaallaius (mm)")]
    [InlineData("planning.set-item-parameters", "remnantLength", "Remnant below length", "Jääk alla pikkuse")]
    public void MRP84_the_parameter_fields_carry_the_labels_of_the_spec(string contract, string path, string en, string et)
    {
        // The Labels table. "Replenishment: Purchase / Production / None" is read as the field label "Replenishment" and
        // the option labels; the field label must start with the table's text before the colon.
        var field = Arr(UiCommand(contract)["fields"]).Select(Obj).SingleOrDefault(f => Str(f["path"]) == path)
            ?? throw new Xunit.Sdk.XunitException($"{contract} has no field '{path}'.");
        var (fieldEn, fieldEt) = Label(field["labels"]);
        if (en.Contains(':', StringComparison.Ordinal))
        {
            Assert.Equal((en.Split(':')[0], et.Split(':')[0]), (fieldEn, fieldEt));
        }
        else
        {
            Assert.Equal((en, et), (fieldEn, fieldEt));
        }
    }

    [Theory]
    [InlineData("planning.requirements")]
    [InlineData("planning.proposals")]
    [InlineData("planning.plan")]
    [InlineData("planning.item-parameter-list")]
    [InlineData("planning.sourcing-list")]
    public void MRP84_the_P1_queries_are_in_the_contracts_with_every_column_labelled_en_and_et(string name)
    {
        // [SCENARIO] MRP84
        var query = Query(name);
        var unlabelled = Arr(query["columns"]).Select(Obj).Where(c => c["label"] is not JsonObject l || l["en"] is null || l["et"] is null).Select(c => Str(c["name"])).ToArray();
        Assert.Empty(unlabelled);
        Assert.True(Obj(Contracts.Value.ToOpenApi()["paths"]).ContainsKey("/queries/{name}"));
    }

    [Theory]
    [InlineData("planning.requirements", "status", "covered,late,proposed,uncovered")]
    [InlineData("planning.requirements", "kind", "production-component,sales-line,planned-component,safety-stock")]
    [InlineData("planning.proposals", "kind", "production,purchase")]
    [InlineData("planning.plan", "status", "covered,late,proposed,uncovered")]
    public void MRP84_MRP81_the_enumerations_are_options_labelled_en_and_et(string name, string column, string values)
    {
        // [SCENARIO] MRP81 "status shown as en/et options"; the Labels table.
        var col = Arr(Query(name)["columns"]).Select(Obj).SingleOrDefault(c => Str(c["name"]) == column)
            ?? throw new Xunit.Sdk.XunitException($"{name} has no column '{column}'.");
        var options = col["options"] is JsonArray a ? a.Select(Obj).ToArray() : [];
        Assert.Equal(values.Split(',').Order(StringComparer.Ordinal), options.Select(o => Str(o["value"])).Order(StringComparer.Ordinal));
        Assert.All(options, o => Assert.False(string.IsNullOrWhiteSpace((string?)o["label"]?["et"]), $"{column} option {Str(o["value"])} needs an Estonian label."));
    }

    [Theory]
    [InlineData("status", "covered", "Covered", "Kaetud")]
    [InlineData("status", "late", "Late", "Hilineb")]
    [InlineData("status", "proposed", "Proposed", "Ettepanekuga")]
    [InlineData("status", "uncovered", "Uncovered", "Katmata")]
    [InlineData("kind", "safety-stock", "Safety stock", "Kindlustusvaru")]
    [InlineData("kind", "planned-component", "Planned component", "Planeeritud komponent")]
    public void MRP84_the_requirement_options_carry_the_labels_of_the_spec(string column, string value, string en, string et)
    {
        var col = Arr(Query("planning.requirements")["columns"]).Select(Obj).Single(c => Str(c["name"]) == column);
        var option = Arr(col["options"]).Select(Obj).Single(o => Str(o["value"]) == value);
        Assert.Equal((en, et), Label(option["label"]));
    }

    [Fact]
    public void MRP81_a_requirement_row_opens_the_item()
    {
        // [SCENARIO] MRP81 "a row opens the item" (OpenField itemNo).
        var query = Query("planning.requirements");
        Assert.Equal("itemNo", Str(query["openField"]));
    }

    // ==== FP70, LV80: several values and required filters ===============================================================

    [Fact]
    public void FP70_LV80_the_filter_attribute_gains_Multiple_and_Required()
    {
        // [SCENARIO] FP70, LV80 (contract): [Filter] gains Multiple and Required, both default false.
        var type = typeof(FilterAttribute);
        foreach (var name in new[] { "Multiple", "Required" })
        {
            var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            Assert.True(property is { CanWrite: true } && property.PropertyType == typeof(bool), $"[Filter] must have a settable bool {name}.");
            Assert.Equal(false, property!.GetValue(new FilterAttribute()));
        }
    }

    [Theory]
    [InlineData("planning.requirements")]
    [InlineData("planning.proposals")]
    [InlineData("planning.plan")]
    public void FP70_the_plan_grids_take_several_items_in_one_picker(string name)
    {
        // [SCENARIO] FP70: filterLookups itemNo → item (and locationCode → location); filterMultiple is [itemNo] only.
        var query = Query(name);
        var lookups = Obj(query["filterLookups"]);
        Assert.Equal("item", Str(lookups["itemNo"]));
        Assert.Equal("location", Str(lookups["locationCode"]));
        Assert.Equal(["itemNo"], Strings(query["filterMultiple"]));
    }

    [Theory]
    [InlineData("planning.requirements")]
    [InlineData("planning.proposals")]
    [InlineData("planning.plan")]
    public void LV80_the_plan_grids_require_item_and_location_in_the_querys_order(string name)
    {
        // [SCENARIO] LV80
        Assert.Equal(["itemNo", "locationCode"], Strings(Query(name)["filterRequired"]));
    }

    [Fact]
    public void FP70_LV80_a_query_without_such_filters_has_neither_list()
    {
        // FP70: "A filter without Multiple is not in it"; a query with neither has no entries (empty or absent).
        var query = Query("production.order-list");
        Assert.Empty(Strings(query["filterMultiple"]));
        Assert.Empty(Strings(query["filterRequired"]));
    }

    [Theory]
    [InlineData("planning.requirements", "asOf", "Planning date", "Planeerimise kuupäev")]
    [InlineData("planning.requirements", "horizonDays", "Horizon (days)", "Horisont (päeva)")]
    public void MRP81_the_plan_grid_filters_asOf_and_horizonDays_are_filters_with_the_spec_labels(string name, string filter, string en, string et)
    {
        // "The scope": asOf (default today) and horizonDays are read parameters; MRP81 shows asOf.
        var query = Query(name);
        var filters = Strings(query["filters"]);
        Assert.Contains(filter, filters);
        var column = Arr(query["columns"]).Select(Obj).SingleOrDefault(c => Str(c["name"]) == filter);
        Assert.NotNull(column);
        Assert.Equal((en, et), Label(column!["label"]));
    }

    // ==== PE13: planning.plan ================================================================================================

    [Fact]
    public void PE13_planning_plan_is_a_query_of_the_header_with_the_filters_of_the_rows_queries()
    {
        // Erratum PE13: one row with the header's members; the same filters as planning.requirements, in the same order.
        var plan = Query("planning.plan");
        var requirements = Query("planning.requirements");

        Assert.Equal(Strings(requirements["filters"]), Strings(plan["filters"]));
        Assert.Equal(["itemNo", "locationCode", "asOf", "horizonDays"], Strings(plan["filters"]));
        var label = Label(plan["label"]);
        Assert.False(string.IsNullOrWhiteSpace(label.En) || string.IsNullOrWhiteSpace(label.Et), "planning.plan needs an en and an et label.");
        var columns = Arr(plan["columns"]).Select(Obj).Select(c => Str(c["name"])).ToHashSet(StringComparer.Ordinal);
        foreach (var member in new[] { "itemNo", "locationCode", "asOf", "horizonDays", "horizonEnd", "scope", "status", "warnings", "basis" })
        {
            Assert.True(columns.Contains(member), $"planning.plan has no member '{member}': {string.Join(", ", columns)}.");
        }
    }

    // ==== MRP85: error texts and next steps ===============================================================================

    public static TheoryData<string> P1Codes() =>
    [
        "planning.parameter-invalid", "planning.nominal-needs-length-item", "planning.sourcing-version-past", "planning.cycle-in-scope",
        "planning.scope-too-large", "planning.plan-changed",
        "planning.partial-scope", "planning.replenishment-none", "planning.no-sourcing", "planning.rate-missing",
    ];

    [Theory]
    [MemberData(nameof(P1Codes))]
    public void MRP85_every_P1_code_has_en_and_et_texts(string code)
    {
        // [SCENARIO] MRP85
        var errors = Obj(Obj(Metadata.Value["messages"])["errors"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)errors[code]?["message"]?["en"]), $"{code} needs an English text.");
        Assert.False(string.IsNullOrWhiteSpace((string?)errors[code]?["message"]?["et"]), $"{code} needs an Estonian text.");
    }

    [Theory]
    [InlineData("planning.parameter-invalid")]
    [InlineData("planning.nominal-needs-length-item")]
    [InlineData("planning.sourcing-version-past")]
    [InlineData("planning.cycle-in-scope")]
    [InlineData("planning.scope-too-large")]
    [InlineData("planning.plan-changed")]
    public void MRP85_every_P1_refusal_has_a_next_step_in_en_and_et(string code)
    {
        // [SCENARIO] MRP85: "every suggestion has a next step in both".
        var errors = Obj(Obj(Metadata.Value["messages"])["errors"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)errors[code]?["nextStep"]?["en"]), $"{code} needs an English next step.");
        Assert.False(string.IsNullOrWhiteSpace((string?)errors[code]?["nextStep"]?["et"]), $"{code} needs an Estonian next step.");
    }
}
