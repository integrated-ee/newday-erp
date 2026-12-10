using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/inventory.md §10 Contracts, the part A2 additions to INV100–INV104: <c>stock.post-transfer</c>,
/// <c>stock.move-bins</c> and <c>stock.post-count</c> ship as REST routes, MCP tools with provider-safe schemas and UI
/// metadata labelled en and et; the count's schema has no <c>approvedBy</c>; the A2 events are listed with their
/// schemas; the A2 error codes have en and et texts. Only contract names are used here, so this file compiles before the
/// A2 types exist and fails until they ship.
/// </summary>
public sealed class InventoryA2ContractTests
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

    private static JsonObject LineProperties(JsonObject schema) => Obj(Obj(Obj(Obj(schema["properties"])["lines"])["items"])["properties"]);

    private static JsonObject LineSchema(JsonObject schema) => Obj(Obj(Obj(schema["properties"])["lines"])["items"]);

    private static string[] Sorted(IEnumerable<string> names) => [.. names.Order(StringComparer.Ordinal)];

    [Theory]
    [InlineData("stock.post-transfer", "stock_post_transfer")]
    [InlineData("stock.move-bins", "stock_move_bins")]
    [InlineData("stock.post-count", "stock_post_count")]
    public void INV100_A2_each_command_ships_as_REST_an_MCP_tool_and_UI_metadata_labelled_en_and_et(string contract, string tool)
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
    [InlineData("stock.post-transfer", "en", "Post stock transfer")]
    [InlineData("stock.post-transfer", "et", "Konteeri laoliikumine")]
    [InlineData("stock.move-bins", "en", "Move between bins")]
    [InlineData("stock.move-bins", "et", "Liiguta riiulite vahel")]
    [InlineData("stock.post-count", "en", "Post stock count")]
    [InlineData("stock.post-count", "et", "Konteeri inventuur")]
    public void INV100_A2_command_labels_are_the_specs(string contract, string language, string label) =>
        Assert.Equal(label, Str(UiCommand(contract)["labels"]![language]));

    [Fact]
    public void INV100_A2_the_counted_by_field_is_labelled_as_the_spec_says()
    {
        var field = Arr(UiCommand("stock.post-count")["fields"]).Select(Obj).First(f => Str(f["path"]).StartsWith("countedBy", StringComparison.Ordinal));
        Assert.Equal(("Counted by", "Loendajad"), (Str(field["labels"]!["en"]), Str(field["labels"]!["et"])));
    }

    [Fact]
    public void INV101_A2_the_count_tool_schema_requires_the_count_fields_and_has_no_approvedBy()
    {
        var schema = Command("stock.post-count").ToolInputSchema();
        var properties = Keys(schema["properties"]).Where(k => k != "provenance").ToArray();
        Assert.Equal(new[] { "commandId", "countDate", "countedBy", "lines", "locationCode", "postingDate", "reason" }, Sorted(properties));
        Assert.Equal(new[] { "commandId", "countDate", "countedBy", "lines", "locationCode", "postingDate", "reason" }, Sorted(Strings(schema["required"])));
        Assert.DoesNotContain("approvedBy", schema.ToJsonString(), StringComparison.Ordinal);

        Assert.Equal(
            new[] { "bin", "countedQuantity", "dimensions", "expectedQuantity", "itemNo", "lot", "serial", "unitCost" },
            Sorted(LineProperties(schema).Select(p => p.Key)));
        Assert.Equal(new[] { "countedQuantity", "itemNo" }, Sorted(Strings(LineSchema(schema)["required"])));
    }

    [Fact]
    public void INV101_A2_the_transfer_and_bin_move_tool_schemas_list_the_spec_fields()
    {
        var transfer = Command("stock.post-transfer").ToolInputSchema();
        Assert.Equal(new[] { "commandId", "fromLocationCode", "lines", "postingDate", "toLocationCode" }, Sorted(Keys(transfer["properties"])));
        Assert.Equal(new[] { "commandId", "fromLocationCode", "lines", "postingDate", "toLocationCode" }, Sorted(Strings(transfer["required"])));
        Assert.Equal(new[] { "fromBin", "itemNo", "lot", "quantity", "serials", "toBin" }, Sorted(LineProperties(transfer).Select(p => p.Key)));
        Assert.Contains("itemNo", Strings(LineSchema(transfer)["required"]));
        Assert.Contains("quantity", Strings(LineSchema(transfer)["required"]));
        Assert.DoesNotContain("unitCost", transfer.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("offsetAccount", transfer.ToJsonString(), StringComparison.Ordinal);

        var move = Command("stock.move-bins").ToolInputSchema();
        Assert.Equal(new[] { "commandId", "lines", "locationCode", "postingDate" }, Sorted(Keys(move["properties"])));
        Assert.Equal(new[] { "fromBin", "itemNo", "lot", "quantity", "serials", "toBin" }, Sorted(LineProperties(move).Select(p => p.Key)));
        Assert.Contains("itemNo", Strings(LineSchema(move)["required"]));
        Assert.Contains("quantity", Strings(LineSchema(move)["required"]));
        Assert.DoesNotContain("offsetAccount", move.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void INV101_A2_none_of_the_A2_postings_requires_a_reason_field_from_the_kernel()
    {
        // stock.reverse is the only [RequiresReason] stock command; the count's own `reason` is a document field.
        foreach (var name in new[] { "stock.post-transfer", "stock.move-bins", "stock.post-count" })
        {
            var ui = UiCommand(name);
            Assert.True(ui["requiresReason"] is null || !Bool(ui["requiresReason"]), $"{name} must not require a kernel reason.");
        }
    }

    [Theory]
    [InlineData("stock.post-transfer", "fromLocationCode", "location")]
    [InlineData("stock.post-transfer", "toLocationCode", "location")]
    [InlineData("stock.post-transfer", "lines[].itemNo", "item")]
    [InlineData("stock.post-transfer", "lines[].fromBin", "bin")]
    [InlineData("stock.post-transfer", "lines[].toBin", "bin")]
    [InlineData("stock.post-transfer", "lines[].lot", "lot")]
    [InlineData("stock.move-bins", "locationCode", "location")]
    [InlineData("stock.move-bins", "lines[].itemNo", "item")]
    [InlineData("stock.move-bins", "lines[].fromBin", "bin")]
    [InlineData("stock.move-bins", "lines[].toBin", "bin")]
    [InlineData("stock.post-count", "locationCode", "location")]
    [InlineData("stock.post-count", "lines[].itemNo", "item")]
    [InlineData("stock.post-count", "lines[].bin", "bin")]
    [InlineData("stock.post-count", "lines[].lot", "lot")]
    public void INV102_A2_pickers_come_from_the_contract_references(string command, string path, string reference) =>
        Assert.Equal(reference, Str(UiField(command, path)["reference"]));

    [Fact]
    public void INV102_A2_counted_by_uses_the_person_picker()
    {
        var field = Arr(UiCommand("stock.post-count")["fields"]).Select(Obj).First(f => Str(f["path"]).StartsWith("countedBy", StringComparison.Ordinal));
        Assert.Equal("person", Str(field["reference"]));
        Assert.Contains(Arr(Metadata.Value["lookups"]).Select(Obj), l => Str(l["entity"]) == "person");
    }

    // --- review of PR #472 (#194, M2): arrays of references ---------------------------------------------------------

    /// <summary>Every array member that carries a reference, in the UI metadata, as "command.path".</summary>
    private static string[] ArrayReferencesInMetadata() =>
        [.. Arr(Metadata.Value["commands"]).Select(Obj)
            .SelectMany(c => Arr(c["fields"]).Select(Obj)
                .Where(f => f["kind"] is JsonValue kind && kind.ToString() == "array" && f["reference"] is JsonValue)
                .Select(f => Str(c["name"]) + "." + Str(f["path"])))
            .Order(StringComparer.Ordinal)];

    /// <summary>Every array property with <c>x-reference</c> in the commands' OpenAPI schemas, as "command.path".</summary>
    private static string[] ArrayReferencesInSchemas()
    {
        var found = new List<string>();
        void Walk(string command, string path, JsonNode? node)
        {
            if (node is not JsonObject schema)
            {
                return;
            }

            var isArray = schema["type"] switch
            {
                JsonValue one => one.GetValueKind() == System.Text.Json.JsonValueKind.String && one.GetValue<string>() == "array",
                JsonArray many => many.Any(t => t is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.String && v.GetValue<string>() == "array"),
                _ => false,
            };
            if (isArray && schema["x-reference"] is not null)
            {
                found.Add(command + "." + path);
            }

            if (schema["properties"] is JsonObject properties)
            {
                foreach (var (name, child) in properties)
                {
                    Walk(command, path.Length == 0 ? name : path + "." + name, child);
                }
            }

            if (schema["items"] is JsonNode items)
            {
                Walk(command, path + "[]", items);
            }
        }

        // The REST schemas carry x-reference (the MCP tool schemas leave it out); one component per command.
        var schemas = Obj(Obj(Contracts.Value.ToOpenApi()["components"])["schemas"]);
        foreach (var command in Contracts.Value.Commands)
        {
            Walk(command.Name, "", schemas[command.Name]);
        }

        return [.. found.Order(StringComparer.Ordinal)];
    }

    [Fact]
    public void Review_M2_the_only_array_of_references_is_the_counts_countedBy()
    {
        // The web adapter learned arrays of references (a multi-picker that sends an array) for countedBy. A new array of
        // references must be noticed: add it here once the web handles it. #504 adds standard-cost.roll-up's itemNos (OW54);
        // planning P3 (#492) adds planning.save-proposals' scope.itemNo (the plan's items, prefilled by Save proposals).
        string[] expected = ["planning.save-proposals.scope.itemNo", "standard-cost.roll-up.itemNos", "stock.post-count.countedBy"];
        Assert.Equal(expected, ArrayReferencesInMetadata());
        Assert.Equal(expected, ArrayReferencesInSchemas());
        var countedBy = Obj(Obj(Obj(Obj(Obj(Contracts.Value.ToOpenApi()["components"])["schemas"])["stock.post-count"])["properties"])["countedBy"]);
        Assert.Equal(("person", "string"), (Str(countedBy["x-reference"]), Str(Obj(countedBy["items"])["type"])));
    }

    [Theory]
    [InlineData("stock.transfer-posted")]
    [InlineData("stock.bins-moved")]
    [InlineData("stock.count-posted")]
    public void INV103_A2_the_events_are_listed_with_their_schemas(string name)
    {
        var @event = Arr(Metadata.Value["events"]).Select(Obj).SingleOrDefault(e => Str(e["name"]) == name);
        Assert.NotNull(@event);
        Assert.NotEmpty(Obj(Obj(@event["schema"])["properties"]));
    }

    [Fact]
    public void INV103_A2_the_count_event_records_the_count_document_fields()
    {
        var schema = Obj(Arr(Metadata.Value["events"]).Select(Obj).Single(e => Str(e["name"]) == "stock.count-posted")["schema"]);
        var properties = Keys(schema["properties"]);
        foreach (var name in new[] { "countDate", "countedBy", "approvedBy", "reason", "locationCode", "lines" })
        {
            Assert.Contains(name, properties);
        }
    }

    private static readonly string[] NewErrorCodes =
    [
        "stock.same-location", "stock.same-bin",
        "count.book-changed", "count.unit-cost-required", "count.serial-quantity", "count.duplicate-line",
        "count.counted-by-required", "count.person-not-member", "count.reason-required", "count.date-after-posting",
        "count.needs-person", "count.approver-is-counter",
    ];

    private static JsonObject Errors() => Obj(Obj(Shipped.Value["messages"])["errors"]);

    [Fact]
    public void INV104_A2_every_new_error_code_has_an_English_and_an_Estonian_message()
    {
        var errors = Errors();
        var missing = NewErrorCodes.Where(c => string.IsNullOrWhiteSpace((string?)errors[c]?["message"]?["en"]) || string.IsNullOrWhiteSpace((string?)errors[c]?["message"]?["et"])).ToArray();
        Assert.True(missing.Length == 0, "Without en and et messages: " + string.Join(", ", missing));
    }

    [Fact]
    public void INV104_A2_the_approver_is_counter_warning_is_the_specs_text()
    {
        var message = Errors()["count.approver-is-counter"]?["message"];
        Assert.Equal("The person approving this count also counted it.", (string?)message?["en"]);
        Assert.Equal("Inventuuri kinnitaja oli ka loendaja.", (string?)message?["et"]);
    }
}
