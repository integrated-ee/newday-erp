using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/costing.md COST70 (part B, #141): <c>cost.adjust</c> ships as a REST route, an MCP tool and UI metadata with
/// en and et labels; its schema, scope, event and reads; every new error code has en and et texts and next steps; the
/// spec's labels; <c>item.create</c> accepts <c>fifo</c>. Only contract names are used, so this file compiles before the
/// part B types exist and fails until they ship.
/// </summary>
public sealed partial class CostingContractTests
{
    private static readonly Lazy<ContractSet> Contracts = new(() =>
        ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules())).WithCommandScopes(ScopeCatalog.Default.ScopeFor));

    private static readonly Lazy<JsonObject> Metadata = new(() => Contracts.Value.ToUiMetadata());

    private static readonly Lazy<JsonObject> Shipped = new(() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(ContractSnapshots.RepoRoot, "contracts", "ui-metadata.json")))!.AsObject());

    private static CommandContract Command(string name) =>
        Contracts.Value.FindCommand(name) ?? throw new InvalidOperationException($"The distribution must ship {name}.");

    private static JsonObject UiCommand(string name) =>
        Arr(Metadata.Value["commands"]).Select(Obj).SingleOrDefault(c => Str(c["name"]) == name)
            ?? throw new InvalidOperationException($"The metadata has no command {name}.");

    private static JsonObject UiQuery(string name) =>
        Arr(Metadata.Value["queries"]).Select(Obj).SingleOrDefault(q => Str(q["name"]) == name)
            ?? throw new InvalidOperationException($"The metadata has no query {name}.");

    private static string[] Sorted(IEnumerable<string> names) => [.. names.Order(StringComparer.Ordinal)];

    private static JsonObject Errors() => Obj(Obj(Shipped.Value["messages"])["errors"]);

    /// <summary>A message with its placeholders' kinds dropped ("{date:date}" → "{date}").</summary>
    private static string? Plain(JsonNode? text) => text is null ? null : PlaceholderKind().Replace((string)text!, "}");

    [GeneratedRegex(":[a-z]+\\}", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderKind();

    [Fact]
    public void COST70_cost_adjust_ships_as_REST_an_MCP_tool_and_UI_metadata_labelled_en_and_et()
    {
        // [SCENARIO] COST70
        var command = Command("cost.adjust");
        Assert.Equal("cost_adjust", command.ToolName);
        var schema = command.ToolInputSchema();
        ProviderSchema.AssertSafe(schema, "cost_adjust");

        var paths = Obj(Contracts.Value.ToOpenApi()["paths"]);
        Assert.True(paths.ContainsKey("/commands/cost.adjust"));
        Assert.True(paths.ContainsKey("/commands/cost.adjust/simulate"));

        var ui = UiCommand("cost.adjust");
        Assert.Equal(("Adjust cost", "Korrigeeri kulu"), (Str(ui["labels"]!["en"]), Str(ui["labels"]!["et"])));
        Assert.All(Arr(ui["fields"]).Select(Obj), f =>
        {
            Assert.False(string.IsNullOrWhiteSpace((string?)f["labels"]?["en"]), $"cost.adjust.{Str(f["path"])} needs an English label.");
            Assert.False(string.IsNullOrWhiteSpace((string?)f["labels"]?["et"]), $"cost.adjust.{Str(f["path"])} needs an Estonian label.");
        });
    }

    [Fact]
    public void COST70_the_tool_schema_has_the_specs_properties_and_required_fields()
    {
        var schema = Command("cost.adjust").ToolInputSchema();

        Assert.Equal(new[] { "commandId", "fromVersion", "itemNo", "locationCode", "sources", "toVersion" }, Sorted(Keys(schema["properties"]).Where(k => k != "provenance")));
        Assert.Equal(new[] { "commandId", "itemNo", "locationCode" }, Sorted(Strings(schema["required"])));
    }

    [Fact]
    public void COST70_the_scope_is_cost_adjust() =>
        Assert.Equal("cost.adjust", ScopeCatalog.Default.ScopeFor("cost.adjust"));

    [Fact]
    public void COST70_the_cost_applied_event_is_listed_with_its_schema()
    {
        var @event = Arr(Metadata.Value["events"]).Select(Obj).SingleOrDefault(e => Str(e["name"]) == "cost.applied");
        Assert.NotNull(@event);
        var properties = Keys(Obj(@event["schema"])["properties"]);
        foreach (var name in new[] { "itemNo", "locationCode", "fromVersion", "toVersion", "movementDate", "entryDate", "documentNo", "lines", "layersOpened", "dependants" })
        {
            Assert.Contains(name, properties);
        }
    }

    [Fact]
    public void COST70_the_reads_cost_layers_and_cost_pending_ship_and_the_position_shows_cost_pending()
    {
        var layers = UiQuery("cost.layers");
        Assert.Equal(("Cost layers", "Kulukihid"), (Str(Obj(layers["label"])["en"]), Str(Obj(layers["label"])["et"])));
        UiQuery("cost.pending");

        var costPending = Arr(UiQuery("stock.position")["columns"]).Select(Obj).Single(c => Str(c["name"]) == "costPending");
        Assert.Equal(("Cost pending", "Kulu arvestamata"), (Str(Obj(costPending["label"])["en"]), Str(Obj(costPending["label"])["et"])));
        var ledger = Sorted(Arr(UiQuery("stock.ledger")["columns"]).Select(Obj).Select(c => Str(c["name"])));
        Assert.Contains("cost", ledger);
        Assert.Contains("costStatus", ledger);
    }

    [Fact]
    public void COST70_item_create_accepts_fifo()
    {
        var costingMethod = Obj(Command("item.create").ToolInputSchema()["properties"])["costingMethod"];
        Assert.NotNull(costingMethod);
        Assert.Contains("\"fifo\"", costingMethod!.ToJsonString(), StringComparison.Ordinal);
    }

    private static readonly string[] NewErrorCodes = ["cost.stale-batch", "cost.up-to-date", "cost.source-pending", "cost.version-invalid", "cost.pending"];

    [Fact]
    public void COST70_every_new_error_code_has_en_and_et_texts_and_next_steps()
    {
        var errors = Errors();
        var missing = NewErrorCodes.Where(c =>
            string.IsNullOrWhiteSpace((string?)errors[c]?["message"]?["en"]) || string.IsNullOrWhiteSpace((string?)errors[c]?["message"]?["et"])
            || string.IsNullOrWhiteSpace((string?)errors[c]?["nextStep"]?["en"]) || string.IsNullOrWhiteSpace((string?)errors[c]?["nextStep"]?["et"])).ToArray();
        Assert.True(missing.Length == 0, "Without en and et messages and next steps: " + string.Join(", ", missing));
    }

    [Theory]
    [InlineData("cost.pending", "Cost is pending for {item} at {location} from {date}.", "Kauba {item} kulu laos {location} on alates {date} arvestamata.")]
    [InlineData("cost.stale-batch", "This cost batch does not start where costing stands (version {position}).", "See kulupakett ei alga sealt, kus kuluarvestus on (versioon {position}).")]
    [InlineData("cost.source-pending", "The cost of {item} at {location} must be brought up to date in order first.", "Kauba {item} kulu laos {location} tuleb enne järjekorras lõpuni arvestada.")]
    [InlineData("cost.version-invalid", "Stock movement {version} of {item} at {location} does not exist.", "Kauba {item} laoliikumist {version} laos {location} pole olemas.")]
    public void COST70_the_error_texts_are_the_specs(string code, string en, string et)
    {
        var message = Errors()[code]?["message"];
        Assert.Equal((en, et), (Plain(message?["en"]), Plain(message?["et"])));
    }
}
