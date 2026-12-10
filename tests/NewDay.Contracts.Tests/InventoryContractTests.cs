using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/inventory.md §10 Contracts, part A1: INV100–INV104. The shipped distribution carries the inventory
/// commands, generated from the C# records (design rule 5), as REST routes, MCP tools with provider-safe schemas and UI
/// metadata labelled en and et; the events are listed with their schemas; every new error code has en and et texts.
/// </summary>
public sealed partial class InventoryContractTests
{
    private static readonly string[] Commands =
    [
        "item.create",
        "item.update",
        "location.create",
        "location.update",
        "inventory.set-posting-setup",
        "stock.post-receipt",
        "stock.post-issue",
        "stock.reverse",
        "stock.post-transfer",
        "stock.move-bins",
        "stock.post-count",
        "item.change-costing-method", // manufacturing M2 (#151), erratum E13
        "item.reverse-costing-method-change",
        "inventory.set-late-cost-rule", // manufacturing M3 (#516), MF190, erratum E31
    ];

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

    private static JsonObject LineProperties(JsonObject schema) => Obj(Obj(Obj(Obj(schema["properties"])["lines"])["items"])["properties"]);

    private static JsonObject LineSchema(JsonObject schema) => Obj(Obj(Obj(schema["properties"])["lines"])["items"]);

    [Theory]
    [InlineData("item.create", "item_create")]
    [InlineData("item.update", "item_update")]
    [InlineData("location.create", "location_create")]
    [InlineData("location.update", "location_update")]
    [InlineData("inventory.set-posting-setup", "inventory_set_posting_setup")]
    [InlineData("stock.post-receipt", "stock_post_receipt")]
    [InlineData("stock.post-issue", "stock_post_issue")]
    [InlineData("stock.reverse", "stock_reverse")]
    public void INV100_each_command_ships_as_REST_an_MCP_tool_and_UI_metadata_labelled_en_and_et(string contract, string tool)
    {
        var command = Command(contract);
        Assert.Equal(tool, command.ToolName);
        var schema = command.ToolInputSchema();
        ProviderSchema.AssertSafe(schema, tool);
        Assert.DoesNotContain("\"oneOf\"", schema.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("\"anyOf\"", schema.ToJsonString(), StringComparison.Ordinal);

        var paths = Obj(Contracts.Value.ToOpenApi()["paths"]);
        Assert.True(paths.ContainsKey($"/commands/{contract}"), $"REST must offer /commands/{contract}.");
        Assert.True(paths.ContainsKey($"/commands/{contract}/simulate"), $"REST must offer /commands/{contract}/simulate.");

        var ui = UiCommand(contract);
        Assert.False(string.IsNullOrWhiteSpace((string?)ui["labels"]?["en"]), $"{contract} needs an English label.");
        Assert.False(string.IsNullOrWhiteSpace((string?)ui["labels"]?["et"]), $"{contract} needs an Estonian label.");
        Assert.All(Arr(ui["fields"]).Select(Obj), f =>
        {
            Assert.False(string.IsNullOrWhiteSpace((string?)f["labels"]?["en"]), $"{contract}.{Str(f["path"])} needs an English label.");
            Assert.False(string.IsNullOrWhiteSpace((string?)f["labels"]?["et"]), $"{contract}.{Str(f["path"])} needs an Estonian label.");
        });
    }

    [Theory]
    [InlineData("item.create", "en", "Create item")]
    [InlineData("item.create", "et", "Loo kaup")]
    [InlineData("location.create", "et", "Loo ladu")]
    [InlineData("inventory.set-posting-setup", "et", "Määra varude konteerimine")]
    [InlineData("stock.post-receipt", "en", "Post stock receipt")]
    [InlineData("stock.post-receipt", "et", "Konteeri laosissetulek")]
    [InlineData("stock.post-issue", "et", "Konteeri laoväljaminek")]
    [InlineData("stock.reverse", "en", "Reverse stock document")]
    [InlineData("stock.reverse", "et", "Tühista laodokument")]
    public void INV100_command_labels_are_the_specs(string contract, string language, string label) =>
        Assert.Equal(label, Str(UiCommand(contract)["labels"]![language]));

    [Fact]
    public void INV100_field_labels_are_the_specs_including_nested_lines()
    {
        Assert.Equal(("Opening stock", "Algjääk"), (Str(UiField("stock.post-receipt", "opening")["labels"]!["en"]), Str(UiField("stock.post-receipt", "opening")["labels"]!["et"])));
        Assert.Equal(("Bin", "Riiul"), (Str(UiField("stock.post-receipt", "lines[].bin")["labels"]!["en"]), Str(UiField("stock.post-receipt", "lines[].bin")["labels"]!["et"])));
        Assert.Equal("Riiul", Str(UiField("stock.post-issue", "lines[].bin")["labels"]!["et"]));
    }

    [Fact]
    public void INV100_the_inventory_commands_are_exactly_the_eleven_of_part_A()
    {
        // A missing command is a missing feature, an extra one an unreviewed contract. A1 shipped eight; A2 adds
        // stock.post-transfer, stock.move-bins and stock.post-count; manufacturing M2 adds item.change-costing-method and
        // its compensating item.reverse-costing-method-change; manufacturing M3 adds inventory.set-late-cost-rule (erratum E31).
        var inventory = Contracts.Value.Commands.Select(c => c.Name)
            .Where(n => n.StartsWith("item.", StringComparison.Ordinal) || n.StartsWith("location.", StringComparison.Ordinal) || n.StartsWith("stock.", StringComparison.Ordinal) || n.StartsWith("inventory.", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);
        Assert.Equal(Commands.Order(StringComparer.Ordinal), inventory);
    }

    [Fact]
    public void INV101_the_receipt_tool_schema_lists_exactly_its_fields_and_required_ones()
    {
        var schema = Command("stock.post-receipt").ToolInputSchema();
        Assert.Equal(new[] { "commandId", "lines", "locationCode", "opening", "postingDate" }, Keys(schema["properties"]));
        Assert.Equal(new[] { "commandId", "lines", "locationCode", "postingDate" }, Strings(schema["required"]).Order(StringComparer.Ordinal).ToArray());

        Assert.Equal(new[] { "bin", "dimensions", "itemNo", "lot", "lotAttributes", "lotExpiry", "offsetAccount", "quantity", "serials", "unitCost" }, LineProperties(schema).Select(p => p.Key).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "itemNo", "quantity", "unitCost" }, Strings(LineSchema(schema)["required"]).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void INV101_the_issue_tool_schema_has_no_unit_cost()
    {
        var schema = Command("stock.post-issue").ToolInputSchema();
        Assert.Equal(new[] { "commandId", "lines", "locationCode", "postingDate" }, Keys(schema["properties"]));
        Assert.Equal(new[] { "bin", "dimensions", "itemNo", "lot", "offsetAccount", "quantity", "serials" }, LineProperties(schema).Select(p => p.Key).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "itemNo", "quantity" }, Strings(LineSchema(schema)["required"]).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void INV101_the_reversal_requires_document_and_date_and_a_reason()
    {
        var schema = Command("stock.reverse").ToolInputSchema();
        Assert.Equal(new[] { "commandId", "documentNo", "postingDate" }, Keys(schema["properties"]).Where(k => k != "provenance").ToArray());
        Assert.Equal(new[] { "commandId", "documentNo", "postingDate" }, Strings(schema["required"]).Order(StringComparer.Ordinal).ToArray());
        Assert.True(Bool(UiCommand("stock.reverse")["requiresReason"]));
        Assert.True(UiCommand("stock.post-receipt")["requiresReason"] is null || !Bool(UiCommand("stock.post-receipt")["requiresReason"]));
    }

    [Theory]
    [InlineData("stock.post-receipt", "lines[].itemNo", "item")]
    [InlineData("stock.post-receipt", "locationCode", "location")]
    [InlineData("stock.post-receipt", "lines[].bin", "bin")]
    [InlineData("stock.post-receipt", "lines[].lot", "lot")]
    [InlineData("stock.post-receipt", "lines[].offsetAccount", "posting-account")]
    [InlineData("stock.post-issue", "lines[].itemNo", "item")]
    [InlineData("stock.post-issue", "locationCode", "location")]
    [InlineData("stock.post-issue", "lines[].bin", "bin")]
    [InlineData("stock.post-issue", "lines[].lot", "lot")]
    [InlineData("stock.post-issue", "lines[].offsetAccount", "posting-account")]
    [InlineData("item.create", "productGroup", "product-posting-group")]
    [InlineData("item.update", "productGroup", "product-posting-group")]
    [InlineData("item.update", "no", "item")]
    [InlineData("location.update", "code", "location")]
    [InlineData("inventory.set-posting-setup", "productGroup", "product-posting-group")]
    [InlineData("inventory.set-posting-setup", "inventoryAccount", "posting-account")]
    [InlineData("inventory.set-posting-setup", "adjustmentAccount", "posting-account")]
    [InlineData("stock.reverse", "documentNo", "stock-document")]
    public void INV102_pickers_come_from_the_contract_references(string command, string path, string reference) =>
        Assert.Equal(reference, Str(UiField(command, path)["reference"]));

    [Fact]
    public void INV102_every_picker_has_a_lookup_and_the_bin_and_lot_pickers_filter()
    {
        var lookups = Arr(Metadata.Value["lookups"]).Select(Obj).ToArray();
        foreach (var entity in new[] { "item", "location", "bin", "lot", "stock-document" })
        {
            Assert.Contains(lookups, l => Str(l["entity"]) == entity);
        }

        var bin = lookups.Single(l => Str(l["entity"]) == "bin");
        Assert.Contains("locationCode", Strings(bin["filters"]));
        var lot = lookups.Single(l => Str(l["entity"]) == "lot");
        Assert.Contains("itemNo", Strings(lot["filters"]));
    }

    [Theory]
    [InlineData("stock.receipt-posted")]
    [InlineData("stock.issue-posted")]
    [InlineData("stock.document-reversed")]
    [InlineData("stock.movement-posted")]
    public void INV103_the_events_are_listed_with_their_schemas(string name)
    {
        var @event = Arr(Metadata.Value["events"]).Select(Obj).SingleOrDefault(e => Str(e["name"]) == name);
        Assert.NotNull(@event);
        Assert.NotEmpty(Obj(Obj(@event["schema"])["properties"]));
    }

    [Fact]
    public void INV103_the_movement_event_carries_version_and_the_first_movement_flags()
    {
        var schema = Obj(Arr(Metadata.Value["events"]).Select(Obj).Single(e => Str(e["name"]) == "stock.movement-posted")["schema"]);
        var properties = Keys(schema["properties"]);
        Assert.Contains("version", properties);
        Assert.Contains("firstOfStream", properties);
        Assert.Contains("firstOfItem", properties);
        Assert.Contains("itemNo", properties);
        Assert.Contains("locationCode", properties);
    }

    private static readonly string[] NewErrorCodes =
    [
        "item.no-invalid", "item.no-taken", "item.description-required", "item.unit-invalid", "item.costing-method-not-available",
        "item.tracking-not-available", "item.locked-after-movements", "item.blocked", "item.not-found",
        "location.code-invalid", "location.code-taken", "location.name-required", "location.bins-not-used", "location.bin-duplicate",
        "location.not-found", "location.blocked", "bin.code-invalid", "bin.not-found", "bin.blocked",
        "inventory.account-allows-direct-posting", "inventory.adjustment-is-inventory", "inventory.account-locked", "inventory.setup-missing",
        "inventory.unreferenced-balance", "inventory.setup-not-applied", "account.in-use",
        "stock.no-lines", "stock.too-many-lines", "stock.quantity-invalid", "stock.unit-cost-invalid", "stock.unit-cost-required",
        "stock.bin-required", "stock.bin-not-used", "stock.offset-is-inventory", "stock.opening-offset", "stock.lot-required", "stock.lot-not-used",
        "stock.lot-expiry-conflict", "stock.serial-in-stock", "stock.serial-not-in-stock", "stock.serial-count-mismatch", "stock.serial-duplicate",
        "stock.serials-not-used", "stock.insufficient", "stock.backdated", "stock.already-reversed", "stock.document-not-found",
        "stock.reverse-before-document",
    ];

    [GeneratedRegex(":[a-z]+\\}", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderKind();

    private static JsonObject Errors() => Obj(Obj(Shipped.Value["messages"])["errors"]);

    [Fact]
    public void INV104_every_new_error_code_has_an_English_and_an_Estonian_message()
    {
        var errors = Errors();
        var missing = NewErrorCodes.Where(c => string.IsNullOrWhiteSpace((string?)errors[c]?["message"]?["en"]) || string.IsNullOrWhiteSpace((string?)errors[c]?["message"]?["et"])).ToArray();
        Assert.True(missing.Length == 0, "Without en and et messages: " + string.Join(", ", missing));
    }

    [Theory]
    [InlineData("item.not-found")]
    [InlineData("location.not-found")]
    [InlineData("inventory.account-allows-direct-posting")]
    [InlineData("inventory.setup-missing")]
    [InlineData("inventory.setup-not-applied")]
    public void INV104_a_code_that_suggests_a_command_has_a_next_step_in_both_languages(string code)
    {
        var next = Errors()[code]?["nextStep"];
        Assert.False(string.IsNullOrWhiteSpace((string?)next?["en"]), $"{code} needs an English next step.");
        Assert.False(string.IsNullOrWhiteSpace((string?)next?["et"]), $"{code} needs an Estonian next step.");
    }

    [Theory]
    [InlineData("stock.insufficient", "There is not enough {item} in stock at {location}: {available} available, {requested} requested.", "Kaupa {item} pole laos {location} piisavalt: saadaval {available}, vaja {requested}.")]
    [InlineData("account.in-use", "Account {account} is already used as {use} by {owner}.", "Konto {account} on juba kasutusel: {use} ({owner}).")]
    [InlineData("inventory.unreferenced-balance", "Inventory account {account} has {balance} that no stock document posted. Bring the stock in with an opening receipt.", "Varude kontol {account} on {balance}, mida ükski laodokument pole konteerinud. Too varud sisse algjäägi sissetulekuga.")]
    [InlineData("inventory.setup-not-applied", "The pack did not set up {productGroup}, because account {account} was changed. Set the inventory posting setup by hand.", "Pakett ei seadistanud gruppi {productGroup}, sest kontot {account} on muudetud. Seadista varude konteerimine käsitsi.")]
    public void INV104_the_spec_texts_are_the_messages(string code, string en, string et)
    {
        var message = Errors()[code]?["message"];
        Assert.Equal(en, PlaceholderKind().Replace((string)message!["en"]!, "}"));
        Assert.Equal(et, PlaceholderKind().Replace((string)message["et"]!, "}"));
    }
}
