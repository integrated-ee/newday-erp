using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/manufacturing.md, the M3b rows of MF190, MF192 and MF193 (#522): <c>cost.settle-cycle</c> ships as REST,
/// simulate, an MCP tool and UI metadata with the spec's en and et labels, scope <c>cost.adjust</c>; the event
/// <c>cost.cycle-settled</c>; the reads <c>cost.cycles</c> and <c>cost.cycle</c>; <c>bom.save-version</c> outputs gain
/// <c>provisionalUnitCost</c>; en and et texts for the M3b error codes. Only contract names are used, so this compiles
/// before the M3b types ship and fails until they do.
/// </summary>
public sealed partial class ManufacturingM3bContractTests
{
    private const string SettleCycle = "cost.settle-cycle";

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

    private static JsonObject UiField(string command, string path) =>
        Arr(UiCommand(command)["fields"]).Select(Obj).SingleOrDefault(f => Str(f["path"]) == path)
            ?? throw new InvalidOperationException($"{command} has no field {path}.");

    private static JsonObject UiQuery(string name) =>
        Arr(Metadata.Value["queries"]).Select(Obj).SingleOrDefault(q => Str(q["name"]) == name)
            ?? throw new InvalidOperationException($"The metadata has no query {name}.");

    private static JsonObject Properties(string command) => Obj(Command(command).ToolInputSchema()["properties"]);

    private static string[] Required(string command) => Strings(Command(command).ToolInputSchema()["required"]).ToArray();

    private static JsonObject Errors() => Obj(Obj(Shipped.Value["messages"])["errors"]);

    /// <summary>A message with its placeholders' kinds dropped ("{date:date}" → "{date}").</summary>
    private static string? Plain(JsonNode? text) => text is null ? null : PlaceholderKind().Replace((string)text!, "}");

    [GeneratedRegex(":[a-z]+\\}", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderKind();

    // --- MF190 ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF190_cost_settle_cycle_ships_as_REST_simulate_an_MCP_tool_and_UI_metadata()
    {
        // [SCENARIO] MF190 (M3b row)
        var command = Command(SettleCycle);
        Assert.Equal("cost_settle_cycle", command.ToolName);
        var schema = command.ToolInputSchema();
        ProviderSchema.AssertSafe(schema, command.ToolName);
        Assert.DoesNotContain("\"oneOf\"", schema.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("\"anyOf\"", schema.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(new[] { "commandId", "cycleKey", "period", "useFixedValues" }, Keys(schema["properties"]));
        Assert.Equal(new[] { "commandId", "cycleKey", "period" }, Required(SettleCycle).Order(StringComparer.Ordinal).ToArray());

        var paths = Obj(Contracts.Value.ToOpenApi()["paths"]);
        Assert.True(paths.ContainsKey($"/commands/{SettleCycle}"), "REST must offer the command.");
        Assert.True(paths.ContainsKey($"/commands/{SettleCycle}/simulate"), "REST must offer its simulation.");

        var ui = UiCommand(SettleCycle);
        Assert.Equal(("Settle production cycle", "Arvelda tootmistsükkel"), (Str(ui["labels"]!["en"]), Str(ui["labels"]!["et"])));
        foreach (var path in new[] { "cycleKey", "period", "useFixedValues" })
        {
            var field = UiField(SettleCycle, path);
            Assert.False(string.IsNullOrWhiteSpace((string?)field["labels"]?["en"]), $"{path} needs an English label.");
            Assert.False(string.IsNullOrWhiteSpace((string?)field["labels"]?["et"]), $"{path} needs an Estonian label.");
        }
    }

    [Fact]
    public void MF190_cost_settle_cycle_needs_the_cost_adjust_scope() =>
        Assert.Equal("cost.adjust", ScopeCatalog.Default.ScopeFor(SettleCycle));

    [Fact]
    public void MF190_the_period_is_a_date_like_the_other_settlements_and_useFixedValues_a_boolean()
    {
        // Erratum E60: the month's first day, as production.settle-variances and production.settle-fixed-overhead.
        var period = Obj(Properties(SettleCycle)["period"]);
        Assert.Equal(("string", "date"), (Str(period["type"]), (string?)period["format"]));
        // Three states (absent keeps the current basis, MF265): nullable boolean (E73).
        Assert.Equal(new[] { "boolean", "null" }, Strings(Obj(Properties(SettleCycle)["useFixedValues"])["type"]).ToArray());
    }

    // --- MF193 ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF193_the_cycle_settled_event_is_listed_with_its_schema()
    {
        var @event = Arr(Metadata.Value["events"]).Select(Obj).SingleOrDefault(e => Str(e["name"]) == "cost.cycle-settled");
        Assert.NotNull(@event);
        var properties = Keys(Obj(@event["schema"])["properties"]);
        foreach (var name in new[] { "cycleKey", "period", "members", "basis", "fingerprint" })
        {
            Assert.Contains(name, properties);
        }

        var schema = Obj(@event["schema"]).ToJsonString();
        foreach (var reason in new[] { "\"singular\"", "\"negative\"", "\"previous\"", "\"requested\"" })
        {
            Assert.Contains(reason, schema, StringComparison.Ordinal);
        }
    }

    // --- reads ------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("cost.cycles", "period")]
    [InlineData("cost.cycle", "key")]
    [InlineData("cost.cycle", "period")]
    public void The_cycle_reads_ship_with_their_parameters(string query, string parameter)
    {
        var ui = UiQuery(query);
        Assert.Contains(parameter, ui.ToJsonString(), StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace((string?)ui["label"]?["en"]), $"{query} needs an English label.");
        Assert.False(string.IsNullOrWhiteSpace((string?)ui["label"]?["et"]), $"{query} needs an Estonian label.");
    }

    [Fact]
    public void The_cycles_read_lists_every_status_of_the_spec()
    {
        var json = UiQuery("cost.cycles").ToJsonString();
        foreach (var status in new[] { "\"settled\"", "\"stale\"", "\"not-run\"", "\"singular\"", "\"negative\"", "\"previous\"", "\"posting\"" })
        {
            Assert.Contains(status, json, StringComparison.Ordinal);
        }
    }

    // --- MF192 ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF192_bom_outputs_gain_an_optional_provisionalUnitCost_next_to_returned_and_returnsComponent()
    {
        var outputs = Obj(Properties("bom.save-version")["outputs"]);
        var item = Obj(outputs["items"]);
        var line = Obj(item["properties"]);
        Assert.True(line.ContainsKey("provisionalUnitCost"), "bom.save-version outputs must accept provisionalUnitCost.");
        Assert.True(line.ContainsKey("returnsComponent"), "bom.save-version outputs must accept returnsComponent.");
        var required = item["required"] is null ? [] : Strings(item["required"]).ToArray();
        Assert.DoesNotContain("provisionalUnitCost", required);
        Assert.DoesNotContain("returnsComponent", required);
        Assert.Contains("\"returned\"", line.ToJsonString(), StringComparison.Ordinal);

        var ui = UiField("bom.save-version", "outputs[].provisionalUnitCost");
        Assert.False(string.IsNullOrWhiteSpace((string?)ui["labels"]?["en"]), "provisionalUnitCost needs an English label.");
        Assert.False(string.IsNullOrWhiteSpace((string?)ui["labels"]?["et"]), "provisionalUnitCost needs an Estonian label.");
    }

    // --- error texts --------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("cost.cycle-not-found")]
    [InlineData("cost.cycle-pending")]
    [InlineData("cost.cycle-up-to-date")]
    [InlineData("cost.cycle-singular")]
    [InlineData("cost.cycle-negative-cost")]
    [InlineData("cost.cycle-fixed-value-missing")]
    [InlineData("cost.cycle-previous-unsettled")]
    [InlineData("cost.cycle-unsettled")]
    [InlineData("production.provisional-cost-missing")]
    public void The_M3b_codes_have_en_and_et_texts(string code)
    {
        var errors = Errors();
        Assert.False(string.IsNullOrWhiteSpace((string?)errors[code]?["message"]?["en"]), $"{code} needs an English message.");
        Assert.False(string.IsNullOrWhiteSpace((string?)errors[code]?["message"]?["et"]), $"{code} needs an Estonian message.");
    }

    [Theory]
    [InlineData("cost.cycle-previous-unsettled", "Settle the cycle for {period} first.", "Arvelda tsükkel kõigepealt perioodiks {period}.")]
    [InlineData("cost.cycle-unsettled", "The production cycle {cycle} ({items}) is not settled for {period}.", "Tootmistsükkel {cycle} ({items}) ei ole perioodiks {period} arveldatud.")]
    [InlineData("cost.cycle-singular", "The costs of the cycle {items} have no single solution for {period}: no cost leaves the cycle.", "Tsükli {items} kuludel ei ole perioodil {period} ühest lahendit: ükski kulu ei välju tsüklist.")]
    public void The_M3b_error_texts_are_the_specs(string code, string en, string et)
    {
        var message = Errors()[code]?["message"];
        Assert.Equal((en, et), (Plain(message?["en"]), Plain(message?["et"])));
    }
}
