using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/orders.md §12 Contracts, the O3 part (returns, #139): OR200 (the four return commands, en and et labels on
/// every command and field, nested lines included, provider-safe schemas), S3 (standalone purchase credit memo lines gain
/// <c>returnShipmentNo</c> and <c>returnLineNo</c>), S4 (<c>sales.post-credit-memo</c> gains optional <c>lines</c>), OR203
/// (the return events and the stock ledger's return kinds) and OR205 (every new O3 error code in en and et). These tests
/// name contracts by string, so they compile before the O3 code exists.
/// </summary>
public sealed class OrdersO3ContractTests
{
    private static readonly string[] Commands =
    [
        "purchase.post-return-shipment",
        "purchase.reverse-return-shipment",
        "sales.post-return-receipt",
        "sales.reverse-return-receipt",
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

    // --- OR200 --------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("purchase.post-return-shipment", "purchase_post_return_shipment")]
    [InlineData("purchase.reverse-return-shipment", "purchase_reverse_return_shipment")]
    [InlineData("sales.post-return-receipt", "sales_post_return_receipt")]
    [InlineData("sales.reverse-return-receipt", "sales_reverse_return_receipt")]
    public void OR200_each_return_command_ships_as_REST_an_MCP_tool_and_UI_metadata_labelled_en_and_et(string contract, string tool)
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
    [InlineData("purchase.post-return-shipment", "en", "Post return to vendor")]
    [InlineData("purchase.post-return-shipment", "et", "Konteeri tagastus hankijale")] // operations-web.md decision 11: Hankija
    [InlineData("sales.post-return-receipt", "en", "Post customer return")]
    [InlineData("sales.post-return-receipt", "et", "Konteeri kliendi tagastus")]
    public void OR200_command_labels_are_the_specs(string contract, string language, string label) =>
        Assert.Equal(label, Str(UiCommand(contract)["labels"]![language]));

    [Fact]
    public void OR200_the_O3_return_commands_are_exactly_these_four()
    {
        var returnCommands = Contracts.Value.Commands.Select(c => c.Name)
            .Where(n => n.StartsWith("purchase.", StringComparison.Ordinal) || n.StartsWith("sales.", StringComparison.Ordinal))
            .Where(n => n.Contains("-return-", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);
        Assert.Equal(Commands.Order(StringComparer.Ordinal), returnCommands);
    }

    [Theory]
    [InlineData("purchase.reverse-return-shipment", true)]
    [InlineData("sales.reverse-return-receipt", true)]
    public void OR200_a_return_reversal_requires_a_reason_as_every_order_document_reversal_does(string contract, bool required)
    {
        var flag = UiCommand(contract)["requiresReason"];
        Assert.Equal(required, flag is not null && Bool(flag));
    }

    [Fact]
    public void OR200_the_return_tools_have_the_specs_fields()
    {
        var purchase = Command("purchase.post-return-shipment").ToolInputSchema();
        Assert.Equal(new[] { "commandId", "lines", "postingDate", "vendorId" }, Keys(purchase["properties"]));
        Assert.Equal(new[] { "commandId", "lines", "postingDate", "vendorId" }, Strings(purchase["required"]).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "bin", "lot", "quantity", "receiptLineNo", "receiptNo", "serials" }, LineProperties(purchase).Select(p => p.Key).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "quantity", "receiptLineNo", "receiptNo" }, Strings(LineSchema(purchase)["required"]).Order(StringComparer.Ordinal).ToArray());

        var sales = Command("sales.post-return-receipt").ToolInputSchema();
        Assert.Equal(new[] { "commandId", "customerId", "lines", "postingDate" }, Keys(sales["properties"]));
        Assert.Equal(new[] { "commandId", "customerId", "lines", "postingDate" }, Strings(sales["required"]).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "bin", "lot", "quantity", "serials", "shipmentLineNo", "shipmentNo" }, LineProperties(sales).Select(p => p.Key).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "quantity", "shipmentLineNo", "shipmentNo" }, Strings(LineSchema(sales)["required"]).Order(StringComparer.Ordinal).ToArray());

        Assert.Equal(new[] { "commandId", "postingDate", "returnShipmentNo" }, Strings(Command("purchase.reverse-return-shipment").ToolInputSchema()["required"]).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "commandId", "postingDate", "returnReceiptNo" }, Strings(Command("sales.reverse-return-receipt").ToolInputSchema()["required"]).Order(StringComparer.Ordinal).ToArray());
    }

    // --- S3, S4 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void S3_standalone_purchase_credit_memo_lines_gain_the_return_line_reference()
    {
        var schema = Command("purchase.post-standalone-credit-memo").ToolInputSchema();

        var properties = LineProperties(schema).Select(p => p.Key).ToArray();
        Assert.Contains("returnShipmentNo", properties);
        Assert.Contains("returnLineNo", properties);
        var required = Strings(LineSchema(schema)["required"]).ToArray();
        Assert.DoesNotContain("returnShipmentNo", required);
        Assert.DoesNotContain("returnLineNo", required);
        Assert.DoesNotContain("account", required);
        Assert.False(string.IsNullOrWhiteSpace(Str(UiField("purchase.post-standalone-credit-memo", "lines[].returnShipmentNo")["reference"])));
    }

    [Fact]
    public void S4_the_sales_credit_memo_gains_optional_lines_and_still_requires_the_invoice()
    {
        var schema = Command("sales.post-credit-memo").ToolInputSchema();

        Assert.Contains("lines", Keys(schema["properties"]));
        var required = Strings(schema["required"]).ToArray();
        Assert.Contains("invoiceNo", required);
        Assert.DoesNotContain("lines", required);
        Assert.Equal(new[] { "invoiceLineNo", "quantity", "returnLineNo", "returnReceiptNo" }, LineProperties(schema).Select(p => p.Key).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "invoiceLineNo", "quantity" }, Strings(LineSchema(schema)["required"]).Order(StringComparer.Ordinal).ToArray());
        Assert.All(new[] { "lines[].invoiceLineNo", "lines[].quantity", "lines[].returnReceiptNo", "lines[].returnLineNo" }, path =>
        {
            var field = UiField("sales.post-credit-memo", path);
            Assert.False(string.IsNullOrWhiteSpace((string?)field["labels"]?["en"]), $"{path} needs an English label.");
            Assert.False(string.IsNullOrWhiteSpace((string?)field["labels"]?["et"]), $"{path} needs an Estonian label.");
        });
    }

    // --- OR203 --------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("purchase.return-shipment-posted")]
    [InlineData("purchase.return-shipment-reversed")]
    [InlineData("purchase.return-shipment-credited")]
    [InlineData("purchase.return-shipment-credit-reversed")]
    [InlineData("sales.return-receipt-posted")]
    [InlineData("sales.return-receipt-reversed")]
    public void OR203_the_return_events_are_listed_with_their_schemas(string name)
    {
        var @event = Arr(Metadata.Value["events"]).Select(Obj).SingleOrDefault(e => Str(e["name"]) == name);
        Assert.NotNull(@event);
        Assert.NotEmpty(Obj(Obj(@event["schema"])["properties"]));
    }

    [Theory]
    [InlineData("purchase-return")]
    [InlineData("sales-return")]
    public void OR203_the_stock_ledger_kind_list_has_the_return_kinds(string kind)
    {
        // I2: the options of the stock.ledger row's kind column, as the checked-in metadata lists them.
        var ledger = Arr(Shipped.Value["queries"]).Select(Obj).Single(q => Str(q["name"]) == "stock.ledger");
        var column = Arr(ledger["columns"]).Select(Obj).Single(c => Str(c["name"]) == "kind");
        Assert.Contains(kind, Arr(column["options"]).Select(Obj).Select(o => Str(o["value"])));
    }

    // --- OR204 --------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("purchase.post-return-shipment", "vendorId", "vendor")]
    [InlineData("purchase.post-return-shipment", "lines[].bin", "bin")]
    [InlineData("purchase.post-return-shipment", "lines[].lot", "lot")]
    [InlineData("sales.post-return-receipt", "customerId", "customer")]
    [InlineData("sales.post-return-receipt", "lines[].bin", "bin")]
    [InlineData("sales.post-return-receipt", "lines[].lot", "lot")]
    public void OR204_pickers_come_from_the_contract_references(string command, string path, string reference) =>
        Assert.Equal(reference, Str(UiField(command, path)["reference"]));

    [Fact]
    public void OR204_the_return_commands_pick_their_documents()
    {
        Assert.False(string.IsNullOrWhiteSpace(Str(UiField("purchase.post-return-shipment", "lines[].receiptNo")["reference"])));
        Assert.False(string.IsNullOrWhiteSpace(Str(UiField("sales.post-return-receipt", "lines[].shipmentNo")["reference"])));
        Assert.False(string.IsNullOrWhiteSpace(Str(UiField("purchase.reverse-return-shipment", "returnShipmentNo")["reference"])));
        Assert.False(string.IsNullOrWhiteSpace(Str(UiField("sales.reverse-return-receipt", "returnReceiptNo")["reference"])));
    }

    [Theory]
    [InlineData("purchase.post-return-shipment", new[] { "purchase.receive", "purchase.order" })]
    [InlineData("purchase.reverse-return-shipment", new[] { "purchase.receive", "purchase.order" })]
    [InlineData("sales.post-return-receipt", new[] { "sales.ship", "sales.order" })]
    [InlineData("sales.reverse-return-receipt", new[] { "sales.ship", "sales.order" })]
    public void OR204_the_return_commands_have_an_order_scope(string command, string[] scopes) =>
        Assert.Contains(ScopeCatalog.Default.ScopeFor(command), scopes);

    // --- OR205 --------------------------------------------------------------------------------------------------------

    private static readonly string[] NewErrorCodes =
    [
        "purchase.over-return", "purchase.return-serial-not-received", "purchase.return-over-credited", "purchase.return-vendor-mismatch",
        "purchase.return-credited", "purchase.receipt-returned",
        "sales.over-return", "sales.return-serial-not-shipped", "sales.return-customer-mismatch", "sales.shipment-returned",
        "sales-credit-memo.over-credited",

        // Review M3 and the decided open questions (#194).
        "sales.return-not-of-invoice", "sales.return-credited", "sales-credit-memo.line-not-found",
        "project.partial-credit-not-allowed", "contract.partial-credit-not-allowed", "purchase.return-line-not-allowed",
    ];

    private static JsonObject Errors() => Obj(Obj(Shipped.Value["messages"])["errors"]);

    [Fact]
    public void OR205_every_new_O3_error_code_has_an_English_and_an_Estonian_message()
    {
        var errors = Errors();
        var missing = NewErrorCodes.Where(c => string.IsNullOrWhiteSpace((string?)errors[c]?["message"]?["en"]) || string.IsNullOrWhiteSpace((string?)errors[c]?["message"]?["et"])).ToArray();
        Assert.True(missing.Length == 0, "Without en and et messages: " + string.Join(", ", missing));
    }

    [Fact]
    public void OR205_sales_credit_returned_goods_is_removed_because_an_unnamed_credit_takes_the_returns_first()
    {
        // Review M1/M2 (#194): attribution makes the refusal unnecessary; a full credit after a full return posts.
        Assert.Null(Errors()["sales.credit-returned-goods"]);
    }

    [Theory]
    [InlineData("purchase.return-credited")]
    [InlineData("sales.return-credited")]
    public void OR205_a_code_that_suggests_a_command_has_a_next_step_in_both_languages(string code)
    {
        var next = Errors()[code]?["nextStep"];
        Assert.False(string.IsNullOrWhiteSpace((string?)next?["en"]), $"{code} needs an English next step.");
        Assert.False(string.IsNullOrWhiteSpace((string?)next?["et"]), $"{code} needs an Estonian next step.");
    }
}
