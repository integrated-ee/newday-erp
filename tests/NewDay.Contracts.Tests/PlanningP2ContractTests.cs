using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/planning.md P2 in the generated contracts and views of the shipped distribution: MRP62 (<c>planning.set-cut-pattern</c>
/// in REST, MCP and UI metadata with en/et labels; the cut members of the proposal rows labelled), the P2 rows of MRP84
/// (<c>planning.cut-pattern-list</c>, the cut columns and the lot class), MRP80 as amended by erratum PE24 (the cut
/// patterns are entry 92 of manufacturing) and MRP85 (the P2 codes have en and et texts and next steps). Only contract and
/// view names are used, so this file compiles today and fails until P2 ships.
/// </summary>
public sealed class PlanningP2ContractTests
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
            ?? throw new Xunit.Sdk.XunitException($"The UI metadata has no query '{name}' (planning.md P2).");

    private static JsonObject UiCommand(string name) =>
        Arr(Metadata.Value["commands"]).Select(Obj).SingleOrDefault(c => Str(c["name"]) == name)
            ?? throw new Xunit.Sdk.XunitException($"The UI metadata has no command '{name}' (planning.md P2).");

    private static JsonObject Column(JsonObject query, string name) =>
        Arr(query["columns"]).Select(Obj).SingleOrDefault(c => Str(c["name"]) == name)
            ?? throw new Xunit.Sdk.XunitException($"{Str(query["name"])} has no column '{name}' (planning.md P2, Result).");

    private static JsonObject Field(JsonObject column, string name) =>
        Arr(column["fields"]).Select(Obj).SingleOrDefault(f => Str(f["name"]) == name)
            ?? throw new Xunit.Sdk.XunitException($"{Str(column["name"])} has no member '{name}' (planning.md P2, Result).");

    private static (string En, string Et) Label(JsonNode? label) => (Str(Obj(label)["en"]), Str(Obj(label)["et"]));

    // ==== MRP62: the command ==========================================================================================

    [Fact]
    public void MRP62_set_cut_pattern_ships_as_REST_an_MCP_tool_and_UI_metadata_labelled_en_and_et()
    {
        // [SCENARIO] MRP62, MRP84
        var command = Contracts.Value.FindCommand("planning.set-cut-pattern") ?? throw new Xunit.Sdk.XunitException("The distribution must ship planning.set-cut-pattern.");
        Assert.Equal("planning_set_cut_pattern", command.ToolName);
        var schema = command.ToolInputSchema();
        ProviderSchema.AssertSafe(schema, "planning_set_cut_pattern");
        Assert.DoesNotContain("\"oneOf\"", schema.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("\"anyOf\"", schema.ToJsonString(), StringComparison.Ordinal);

        var paths = Obj(Contracts.Value.ToOpenApi()["paths"]);
        Assert.True(paths.ContainsKey("/commands/planning.set-cut-pattern"), "REST must offer /commands/planning.set-cut-pattern.");
        Assert.True(paths.ContainsKey("/commands/planning.set-cut-pattern/simulate"), "REST must offer its simulation.");

        var ui = UiCommand("planning.set-cut-pattern");
        Assert.Equal(("Set cutting pattern", "Määra lõikemuster"), Label(ui["labels"]));
        var unlabelled = Arr(ui["fields"]).Select(Obj).Where(f => Obj(f["labels"])["en"] is null || Obj(f["labels"])["et"] is null).Select(f => Str(f["path"])).ToArray();
        Assert.Empty(unlabelled);
        Assert.Contains("planning.setup", Arr(ui["scopes"]).Select(Str));
    }

    [Theory]
    [InlineData("pieces", "Pieces", "Tükid")]
    [InlineData("pieces[].width", "Width (mm)", "Laius (mm)")]
    [InlineData("pieces[].count", "Pieces across", "Tükke laiuses")]
    public void MRP62_the_pattern_fields_carry_the_labels_of_the_spec(string path, string en, string et)
    {
        // The Labels table: pieces / width / count.
        var field = Arr(UiCommand("planning.set-cut-pattern")["fields"]).Select(Obj).SingleOrDefault(f => Str(f["path"]) == path)
            ?? throw new Xunit.Sdk.XunitException($"planning.set-cut-pattern has no field '{path}'.");
        Assert.Equal((en, et), Label(field["labels"]));
    }

    // ==== MRP62: the cut columns of planning.proposals and the class of a coverage part ==============================

    [Theory]
    [InlineData("excessPieces", "Excess pieces", "Üleliigsed tükid")]
    [InlineData("cuts", "Cuts", "Lõiked")]
    [InlineData("materialCost", "Material", "Materjal")]
    [InlineData("byProductValue", "By-products", "Kõrvalsaadused")]
    [InlineData("operationCost", "Operations", "Operatsioonid")]
    [InlineData("totalCost", "Total cost", "Kogukulu")]
    [InlineData("costPerUnit", "Cost per unit", "Ühiku kulu")]
    public void MRP62_the_cut_columns_of_the_proposal_rows_are_labelled(string column, string en, string et)
    {
        // [SCENARIO] MRP62: "the cut members of the proposal rows are labelled"; the Labels table.
        Assert.Equal((en, et), Label(Column(Query("planning.proposals"), column)["label"]));
    }

    [Theory]
    [InlineData("source", "Source", "Allikas")]
    [InlineData("lengthUsed", "Length used", "Kasutatud pikkus")]
    [InlineData("lengthLeft", "Length left", "Järelejäänud pikkus")]
    [InlineData("endPiece", "End piece", "Otstükk")]
    [InlineData("inputArea", "Input area (m²)", "Sisendi pindala (m²)")]
    [InlineData("itemArea", "Item area (m²)", "Toote pindala (m²)")]
    [InlineData("otherArea", "Other outputs (m²)", "Muud väljundid (m²)")]
    [InlineData("scrapArea", "Width scrap (m²)", "Servajääk (m²)")]
    [InlineData("yieldPercent", "Yield %", "Väljatulek %")]
    [InlineData("scrapPercent", "Scrap %", "Jääk %")]
    [InlineData("batches", "Batches", "Partiide arv")]
    public void MRP62_each_member_of_a_cut_is_labelled_as_the_spec_says(string member, string en, string et)
    {
        // [SCENARIO] MRP62; the Labels table (cuts / source / lengthUsed / lengthLeft, the areas, endPiece, batches).
        var cuts = Column(Query("planning.proposals"), "cuts");
        Assert.Equal((en, et), Label(Field(cuts, member)["label"]));
    }

    [Fact]
    public void MRP62_every_member_of_a_cut_and_of_an_excess_piece_has_en_and_et()
    {
        var query = Query("planning.proposals");
        foreach (var column in new[] { "cuts", "excessPieces" })
        {
            var unlabelled = Arr(Column(query, column)["fields"]).Select(Obj)
                .Where(f => f["label"] is not JsonObject l || l["en"] is null || l["et"] is null)
                .Select(f => Str(f["name"])).ToArray();
            Assert.Empty(unlabelled);
        }

        Assert.Equal(["count", "itemNo"], Arr(Column(query, "excessPieces")["fields"]).Select(Obj).Select(f => Str(f["name"])).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("planning.proposals", "cuts")]
    [InlineData("planning.requirements", "coverage")]
    public void MRP62_the_lot_class_is_an_option_list_with_the_labels_of_the_spec(string query, string column)
    {
        // The Labels table: class remnant / opened / new / incoming / purchase, on a cut and (P2) on a coverage part.
        var field = Field(Column(Query(query), column), "class");
        Assert.True(field["label"] is JsonObject l && l["en"] is not null && l["et"] is not null, $"{query} {column}.class needs en and et labels.");
        var options = Arr(field["options"]).Select(Obj).ToDictionary(o => Str(o["value"]), o => Label(o["label"]), StringComparer.Ordinal);
        Assert.Equal(
            new Dictionary<string, (string, string)>(StringComparer.Ordinal)
            {
                ["remnant"] = ("Remnant", "Jääk"),
                ["opened"] = ("Opened coil", "Avatud rull"),
                ["new"] = ("New coil", "Uus rull"),
                ["incoming"] = ("Incoming", "Saabuv"),
                ["purchase"] = ("Planned supply", "Planeeritud varu"), // PE32 (p): class 5 is any new supply; the value stays purchase
            },
            options);
    }

    [Fact]
    public void MRP62_a_coverage_part_gains_plannedLot_labelled_planned_lot()
    {
        // Result: "P2: the lot class, and plannedLot" (plannedLot is set from P3 on; the member ships with P2).
        var field = Field(Column(Query("planning.requirements"), "coverage"), "plannedLot");
        Assert.Equal(("Planned lot", "Plaanitud partii"), Label(field["label"]));
    }

    // ==== MRP84 (P2 rows): the cut pattern list ============================================================================

    [Fact]
    public void MRP84_the_cut_pattern_list_is_a_query_with_every_column_labelled_and_an_item_picker()
    {
        var query = Query("planning.cut-pattern-list");
        var unlabelled = Arr(query["columns"]).Select(Obj).Where(c => c["label"] is not JsonObject l || l["en"] is null || l["et"] is null).Select(c => Str(c["name"])).ToArray();
        Assert.Empty(unlabelled);
        Assert.Equal("item", Str(Obj(query["filterLookups"])["itemNo"]));
        Assert.Equal(("Used width (mm)", "Kasutatud laius (mm)"), Label(Column(query, "usedWidth")["label"]));
        Assert.Equal(("Piece length", "Tüki pikkus"), Label(Column(query, "pieceLength")["label"]));
        Assert.Equal(("BOM alternative", "Koosluse alternatiiv"), Label(Column(query, "alternative")["label"]));
    }

    [Fact]
    public void PE24_the_cut_patterns_are_entry_92_of_manufacturing_scoped_planning_setup_with_New_set_cut_pattern()
    {
        // MRP80's entry 90 lists the cut patterns "on one entry with tabs"; as with sourcing (PE17) they ship as their own
        // entry, 92: Cutting patterns / Lõikemustrid, scope planning.setup, New = planning.set-cut-pattern (erratum PE24).
        var view = ViewAt("manufacturing", 92) ?? throw new Xunit.Sdk.XunitException("No manufacturing entry at navOrder 92 (Cutting patterns, PE24).");

        Assert.Equal(("grid", "planning.cut-pattern-list", "planning.cut-pattern-list"), (Str(view["kind"]), Str(view["query"]), Str(view["id"])));
        Assert.Equal(("Cutting patterns", "Lõikemustrid"), Label(view["title"]));
        Assert.Equal("planning.setup", Str(view["scope"]));
        Assert.True(view["create"] is JsonObject, $"Entry 92 must name its create form: {view["create"]?.ToJsonString()}");
        Assert.Equal("planning.set-cut-pattern", Str(view["create"]!["view"]));
        Assert.Contains(Views().Keys, id => id == "planning.set-cut-pattern");
    }

    // ==== MRP85: the P2 codes ==============================================================================================

    [Theory]
    [InlineData("planning.pattern-input-invalid")]
    [InlineData("planning.pattern-output-unknown")]
    [InlineData("planning.pattern-mismatch")]
    public void MRP85_every_P2_code_has_en_and_et_texts_and_a_next_step_in_both(string code)
    {
        // [SCENARIO] MRP85
        var errors = Obj(Obj(Metadata.Value["messages"])["errors"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)errors[code]?["message"]?["en"]), $"{code} needs an English text.");
        Assert.False(string.IsNullOrWhiteSpace((string?)errors[code]?["message"]?["et"]), $"{code} needs an Estonian text.");
        Assert.False(string.IsNullOrWhiteSpace((string?)errors[code]?["nextStep"]?["en"]), $"{code} needs an English next step.");
        Assert.False(string.IsNullOrWhiteSpace((string?)errors[code]?["nextStep"]?["et"]), $"{code} needs an Estonian next step.");
    }
}
