using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/manufacturing.md §18, the M1 part of MF190 and MF192–MF195: the fifteen M1 commands ship as REST routes, MCP
/// tools and UI metadata with en and et labels on every field and provider-safe schemas; the M1 contract changes to
/// existing commands; the M1 events; the pickers and scopes; en and et texts and next steps for every M1 error code. Only
/// contract names are used, so this file fails until the shipped distribution registers Manufacturing and the standard
/// cost commands. MF191 (production tool schemas) and the M2+ rows are deferred with their commands.
/// </summary>
public sealed class ManufacturingM1ContractTests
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

    private static JsonObject UiField(string command, string path) =>
        Arr(UiCommand(command)["fields"]).Select(Obj).SingleOrDefault(f => Str(f["path"]) == path)
            ?? throw new InvalidOperationException($"{command} has no field {path}.");

    private static string Tool(string contract) => contract.Replace('.', '_').Replace('-', '_');

    public static TheoryData<string> M1Commands() =>
    [
        "work-center.create", "work-center.update", "overhead-rule.set",
        "bom.save-version", "bom.certify", "bom.close-version",
        "routing.save-version", "routing.certify", "routing.close-version",
        "manufacturing.set-posting-setup", "manufacturing.set-settings",
        "standard-cost.create-version", "standard-cost.set", "standard-cost.roll-up", "standard-cost.activate",
    ];

    // --- MF190 ------------------------------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(M1Commands))]
    public void MF190_each_M1_command_ships_as_REST_an_MCP_tool_and_UI_metadata_labelled_en_and_et_on_every_field(string contract)
    {
        var command = Command(contract);
        Assert.Equal(Tool(contract), command.ToolName);
        var schema = command.ToolInputSchema();
        ProviderSchema.AssertSafe(schema, command.ToolName);
        Assert.DoesNotContain("\"oneOf\"", schema.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("\"anyOf\"", schema.ToJsonString(), StringComparison.Ordinal);

        var paths = Obj(Contracts.Value.ToOpenApi()["paths"]);
        Assert.True(paths.ContainsKey($"/commands/{contract}"), $"REST must offer /commands/{contract}.");
        Assert.True(paths.ContainsKey($"/commands/{contract}/simulate"), $"REST must offer /commands/{contract}/simulate.");

        var ui = UiCommand(contract);
        Assert.False(string.IsNullOrWhiteSpace((string?)ui["labels"]?["en"]), $"{contract} needs an English label.");
        Assert.False(string.IsNullOrWhiteSpace((string?)ui["labels"]?["et"]), $"{contract} needs an Estonian label.");
        var fields = Arr(ui["fields"]).Select(Obj).ToArray();
        Assert.NotEmpty(fields);
        Assert.All(fields, f =>
        {
            Assert.False(string.IsNullOrWhiteSpace((string?)f["labels"]?["en"]), $"{contract}.{Str(f["path"])} needs an English label.");
            Assert.False(string.IsNullOrWhiteSpace((string?)f["labels"]?["et"]), $"{contract}.{Str(f["path"])} needs an Estonian label.");
        });
    }

    [Fact]
    public void MF190_nested_lines_are_labelled_too()
    {
        foreach (var (command, path) in new[]
        {
            ("bom.save-version", "lines[].componentItemNo"), ("bom.save-version", "lines[].quantityPer"), ("bom.save-version", "lines[].scrapPercent"),
            ("bom.save-version", "outputs[].role"), ("routing.save-version", "operations[].workCenterCode"), ("routing.save-version", "operations[].runHours"),
            ("work-center.create", "rates[].labourRate"), ("standard-cost.set", "elements.material"),
        })
        {
            var field = UiField(command, path);
            Assert.False(string.IsNullOrWhiteSpace((string?)field["labels"]?["en"]), $"{command}.{path} needs an English label.");
            Assert.False(string.IsNullOrWhiteSpace((string?)field["labels"]?["et"]), $"{command}.{path} needs an Estonian label.");
        }
    }

    // --- MF192 ------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("item.create")]
    [InlineData("item.update")]
    public void MF192_item_create_and_update_accept_standard_and_specific(string contract)
    {
        var costingMethod = Obj(Command(contract).ToolInputSchema()["properties"])["costingMethod"];
        Assert.NotNull(costingMethod);
        Assert.Contains("\"standard\"", costingMethod!.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("\"specific\"", costingMethod.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void MF192_inventory_set_posting_setup_gains_the_PPV_and_standard_revaluation_accounts_as_optional_fields()
    {
        var schema = Command("inventory.set-posting-setup").ToolInputSchema();
        var properties = Keys(schema["properties"]);
        Assert.Contains("purchasePriceVarianceAccount", properties);
        Assert.Contains("standardRevaluationAccount", properties);
        Assert.DoesNotContain("purchasePriceVarianceAccount", Strings(schema["required"]));
        Assert.DoesNotContain("standardRevaluationAccount", Strings(schema["required"]));
    }

    [Fact]
    public void MF192_bom_outputs_have_the_returned_role_and_returnsComponent()
    {
        var schema = Command("bom.save-version").ToolInputSchema().ToJsonString();
        Assert.Contains("\"returned\"", schema, StringComparison.Ordinal);
        Assert.Contains("\"returnsComponent\"", schema, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("standard-revaluation")]
    public void MF192_the_stock_ledger_kind_list_has_the_standard_revaluation_kind(string kind)
    {
        var ledger = Arr(Shipped.Value["queries"]).Select(Obj).Single(q => Str(q["name"]) == "stock.ledger");
        var column = Arr(ledger["columns"]).Select(Obj).Single(c => Str(c["name"]) == "kind");
        Assert.Contains(kind, Arr(column["options"]).Select(Obj).Select(o => Str(o["value"])));
    }

    // --- MF193 ------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("bom.version-saved")]
    [InlineData("bom.version-certified")]
    [InlineData("bom.version-closed")]
    [InlineData("routing.version-saved")]
    [InlineData("routing.version-certified")]
    [InlineData("routing.version-closed")]
    [InlineData("cost-version.created")]
    [InlineData("standard-cost.set")]
    [InlineData("standard-cost.rolled-up")]
    [InlineData("standard-cost.activated")]
    public void MF193_the_M1_events_are_listed_with_their_schemas(string name)
    {
        var @event = Arr(Metadata.Value["events"]).Select(Obj).SingleOrDefault(e => Str(e["name"]) == name);
        Assert.NotNull(@event);
        Assert.NotEmpty(Obj(Obj(@event["schema"])["properties"]));
    }

    [Fact]
    public void MF193_the_activation_event_carries_the_revaluations()
    {
        var @event = Arr(Metadata.Value["events"]).Select(Obj).Single(e => Str(e["name"]) == "standard-cost.activated");
        var properties = Keys(Obj(@event["schema"])["properties"]);
        foreach (var name in new[] { "itemNo", "versionCode", "previousVersion", "postingDate", "documentNo", "revaluations" })
        {
            Assert.Contains(name, properties);
        }
    }

    // --- MF194 ------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("overhead-rule.set", "workCenterCode", "work-center")]
    [InlineData("routing.save-version", "operations[].workCenterCode", "work-center")]
    [InlineData("bom.save-version", "lines[].componentItemNo", "item")]
    [InlineData("bom.save-version", "itemNo", "item")]
    [InlineData("routing.save-version", "itemNo", "item")]
    [InlineData("standard-cost.set", "itemNo", "item")]
    [InlineData("standard-cost.activate", "itemNo", "item")]
    [InlineData("standard-cost.set", "versionCode", "cost-version")]
    [InlineData("standard-cost.activate", "versionCode", "cost-version")]
    [InlineData("standard-cost.roll-up", "versionCode", "cost-version")]
    public void MF194_pickers_come_from_the_contract_references(string command, string path, string reference) =>
        Assert.Equal(reference, Str(UiField(command, path)["reference"]));

    [Theory]
    [InlineData("work-center.create", "manufacturing.setup")]
    [InlineData("work-center.update", "manufacturing.setup")]
    [InlineData("overhead-rule.set", "manufacturing.setup")]
    [InlineData("bom.save-version", "manufacturing.setup")]
    [InlineData("bom.certify", "manufacturing.setup")]
    [InlineData("bom.close-version", "manufacturing.setup")]
    [InlineData("routing.save-version", "manufacturing.setup")]
    [InlineData("routing.certify", "manufacturing.setup")]
    [InlineData("routing.close-version", "manufacturing.setup")]
    [InlineData("manufacturing.set-posting-setup", "manufacturing.setup")]
    [InlineData("manufacturing.set-settings", "manufacturing.setup")]
    [InlineData("standard-cost.create-version", "standard-cost.manage")]
    [InlineData("standard-cost.set", "standard-cost.manage")]
    [InlineData("standard-cost.roll-up", "standard-cost.manage")]
    [InlineData("standard-cost.activate", "standard-cost.activate")]
    public void MF194_the_scopes_are_the_specs(string command, string scope) =>
        Assert.Equal(scope, ScopeCatalog.Default.ScopeFor(command));

    // --- MF195 ------------------------------------------------------------------------------------------------------------

    private static readonly string[] M1ErrorCodes =
    [
        "work-center.code-invalid", "work-center.name-required", "work-center.vendor-required", "work-center.rates-not-used",
        "work-center.rate-invalid", "work-center.rate-version-past", "work-center.not-found", "work-center.blocked",
        "overhead-rule.scope-required", "overhead-rule.work-center-required", "overhead-rule.rate-invalid",
        "bom.version-certified", "bom.cycle-method", "bom.returned-component-invalid", "bom.quantity-invalid", "bom.scrap-invalid",
        "bom.primary-output", "bom.no-co-product", "bom.fixed-value-required", "bom.not-found",
        "routing.hours-not-used", "routing.subcontract-price-not-used", "routing.operation-duplicate", "routing.version-certified", "routing.not-found",
        "manufacturing.account-allows-direct-posting", "manufacturing.account-locked",
        "standard-cost.component-cost-missing", "standard-cost.version-active", "standard-cost.not-standard-item", "standard-cost.entry-missing",
        "standard-cost.before-effective", "standard-cost.already-active", "standard-cost.too-many-items",
        "item.specific-needs-tracking", "item.standard-cost-missing", "item.cycle-method",
        "inventory.standard-accounts-missing", "count.unit-cost-standard",
    ];

    /// <summary>The M1 codes the error table gives a suggested next command.</summary>
    private static readonly string[] M1CodesWithSuggestion =
    [
        "bom.version-certified", "routing.version-certified", "routing.not-found", "manufacturing.account-allows-direct-posting",
        "standard-cost.component-cost-missing", "standard-cost.version-active", "standard-cost.entry-missing",
        "item.standard-cost-missing", "inventory.standard-accounts-missing",
    ];

    [Fact]
    public void MF195_every_M1_error_code_has_en_and_et_texts()
    {
        var errors = Obj(Obj(Shipped.Value["messages"])["errors"]);
        var missing = M1ErrorCodes.Where(c =>
            string.IsNullOrWhiteSpace((string?)errors[c]?["message"]?["en"]) || string.IsNullOrWhiteSpace((string?)errors[c]?["message"]?["et"])).ToArray();
        Assert.True(missing.Length == 0, "Without en and et messages: " + string.Join(", ", missing));
    }

    [Fact]
    public void MF195_every_M1_suggestion_has_a_next_step_in_en_and_et()
    {
        var errors = Obj(Obj(Shipped.Value["messages"])["errors"]);
        var missing = M1CodesWithSuggestion.Where(c =>
            string.IsNullOrWhiteSpace((string?)errors[c]?["nextStep"]?["en"]) || string.IsNullOrWhiteSpace((string?)errors[c]?["nextStep"]?["et"])).ToArray();
        Assert.True(missing.Length == 0, "Without en and et next steps: " + string.Join(", ", missing));
    }
}
