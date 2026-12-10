using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/manufacturing.md §18, the M3 rows of MF190 and MF192 (#516), with errata E23–E25 and E31:
/// <c>inventory.set-late-cost-rule</c> ships as REST, an MCP tool and UI metadata with en and et labels, scope
/// <c>inventory.setup</c> and a required reason; the M3 contract changes to existing commands; the M3 event; en and et
/// texts for the M3 error codes and the warning. Fails until the shipped distribution has the M3 contracts.
/// </summary>
public sealed class ManufacturingM3ContractTests
{
    private const string LateCostRule = "inventory.set-late-cost-rule";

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

    private static JsonObject Properties(string command) => Obj(Command(command).ToolInputSchema()["properties"]);

    private static string[] Required(string command) => Strings(Command(command).ToolInputSchema()["required"]).ToArray();

    private static JsonObject LineProperties(string command) =>
        Obj(Obj(Obj(Properties(command)["lines"])["items"])["properties"]);

    // --- MF190 ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF190_the_late_cost_rule_command_ships_as_REST_an_MCP_tool_and_UI_metadata()
    {
        var command = Command(LateCostRule);
        Assert.Equal("inventory_set_late_cost_rule", command.ToolName);
        var schema = command.ToolInputSchema();
        ProviderSchema.AssertSafe(schema, command.ToolName);
        Assert.DoesNotContain("\"oneOf\"", schema.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("\"anyOf\"", schema.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(new[] { "commandId", "rule", "validFrom" }, Keys(schema["properties"]));
        Assert.Equal(new[] { "commandId", "rule", "validFrom" }, Required(LateCostRule).Order(StringComparer.Ordinal).ToArray());

        var paths = Obj(Contracts.Value.ToOpenApi()["paths"]);
        Assert.True(paths.ContainsKey($"/commands/{LateCostRule}"), "REST must offer the command.");
        Assert.True(paths.ContainsKey($"/commands/{LateCostRule}/simulate"), "REST must offer its simulation.");

        var ui = UiCommand(LateCostRule);
        Assert.Equal(("Set the late cost rule", "Määra hilinenud kulude reegel"), (Str(ui["labels"]!["en"]), Str(ui["labels"]!["et"])));
        Assert.True(Bool(ui["requiresReason"]));
        foreach (var path in new[] { "rule", "validFrom" })
        {
            var field = UiField(LateCostRule, path);
            Assert.False(string.IsNullOrWhiteSpace((string?)field["labels"]?["en"]), $"{path} needs an English label.");
            Assert.False(string.IsNullOrWhiteSpace((string?)field["labels"]?["et"]), $"{path} needs an Estonian label.");
        }
    }

    [Fact]
    public void MF190_the_late_cost_rule_needs_the_inventory_setup_scope() =>
        Assert.Equal("inventory.setup", ScopeCatalog.Default.ScopeFor(LateCostRule));

    [Fact]
    public void MF190_the_late_cost_rule_event_is_listed_with_its_schema()
    {
        var @event = Arr(Metadata.Value["events"]).Select(Obj).SingleOrDefault(e => Str(e["name"]) == "inventory.late-cost-rule-set");
        Assert.NotNull(@event);
        var properties = Keys(Obj(@event["schema"])["properties"]);
        Assert.Contains("rule", properties);
        Assert.Contains("validFrom", properties);
    }

    // --- MF192 ------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("bom.save-version", "alternative")]
    [InlineData("bom.save-version", "allocation")]
    [InlineData("bom.certify", "alternative")]
    [InlineData("bom.close-version", "alternative")]
    [InlineData("production.create-order", "bomAlternative")]
    [InlineData("production.create-order", "batches")]
    [InlineData("production.create-order", "allocation")]
    [InlineData("item.create", "defaultBomAlternative")]
    [InlineData("item.update", "defaultBomAlternative")]
    public void MF192_the_M3_fields_are_optional_on_existing_commands(string command, string field)
    {
        Assert.True(Properties(command).ContainsKey(field), $"{command} must accept {field}.");
        Assert.DoesNotContain(field, Required(command));
        var ui = UiField(command, field);
        Assert.False(string.IsNullOrWhiteSpace((string?)ui["labels"]?["en"]), $"{command}.{field} needs an English label.");
        Assert.False(string.IsNullOrWhiteSpace((string?)ui["labels"]?["et"]), $"{command}.{field} needs an Estonian label.");
    }

    [Fact]
    public void MF192_the_allocation_names_its_methods_and_the_price_list()
    {
        var schema = Command("bom.save-version").ToolInputSchema().ToJsonString();
        foreach (var token in new[] { "\"sales-value\"", "\"physical\"", "\"ratio\"", "\"priceList\"", "\"weights\"" })
        {
            Assert.Contains(token, schema, StringComparison.Ordinal);
        }

        var order = Command("production.create-order").ToolInputSchema().ToJsonString();
        Assert.Contains("\"weights\"", order, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("purchase.post-invoice")]
    [InlineData("purchase.post-standalone-credit-memo")]
    public void MF192_purchase_lines_gain_the_optional_charge_reference(string command)
    {
        var line = LineProperties(command);
        Assert.True(line.ContainsKey("chargeReceiptNo"), $"{command} lines must accept chargeReceiptNo.");
        Assert.True(line.ContainsKey("chargeReceiptLineNo"), $"{command} lines must accept chargeReceiptLineNo.");
        var required = Strings(Obj(Obj(Properties(command)["lines"])["items"])["required"]).ToArray();
        Assert.DoesNotContain("chargeReceiptNo", required);
        Assert.DoesNotContain("chargeReceiptLineNo", required);
    }

    [Fact]
    public void MF192_the_stock_ledger_kind_list_has_the_landed_cost_kind()
    {
        var ledger = Arr(Shipped.Value["queries"]).Select(Obj).Single(q => Str(q["name"]) == "stock.ledger");
        var column = Arr(ledger["columns"]).Select(Obj).Single(c => Str(c["name"]) == "kind");
        Assert.Contains("landed-cost", Arr(column["options"]).Select(Obj).Select(o => Str(o["value"])));
    }

    // --- error texts --------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("inventory.late-cost-rule-past")]
    [InlineData("purchase.charge-over-credited")]
    [InlineData("production.byproduct-exceeds-joint")]
    public void The_M3_codes_have_en_and_et_texts(string code)
    {
        var errors = Obj(Obj(Shipped.Value["messages"])["errors"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)errors[code]?["message"]?["en"]), $"{code} needs an English message.");
        Assert.False(string.IsNullOrWhiteSpace((string?)errors[code]?["message"]?["et"]), $"{code} needs an Estonian message.");
    }
}
