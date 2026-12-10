using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/orders.md §12 Contracts, the O2 part (order to cash, #139): OR200 (the sales order commands), OR101's
/// schema refusal (a sales order line requires <c>unitPrice</c>), OR202 (<c>sales.post-invoice</c> lines gain
/// <c>shipmentNo</c>, <c>shipmentLineNo</c> and <c>supplyDate</c>, the required list unchanged), OR203 (the sales events),
/// OR204 (pickers and scopes) and OR205 (every new O2 error code in en and et). These tests name contracts by string, so
/// they compile before the O2 code exists.
/// </summary>
public sealed class OrdersO2ContractTests
{
    private static readonly string[] Commands =
    [
        "sales.create-order",
        "sales.change-order",
        "sales.release-order",
        "sales.cancel-order",
        "sales.close-order",
        "sales.reopen-order",
        "sales.post-shipment",
        "sales.reverse-shipment",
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
    [InlineData("sales.create-order", "sales_create_order")]
    [InlineData("sales.change-order", "sales_change_order")]
    [InlineData("sales.release-order", "sales_release_order")]
    [InlineData("sales.cancel-order", "sales_cancel_order")]
    [InlineData("sales.close-order", "sales_close_order")]
    [InlineData("sales.reopen-order", "sales_reopen_order")]
    [InlineData("sales.post-shipment", "sales_post_shipment")]
    [InlineData("sales.reverse-shipment", "sales_reverse_shipment")]
    public void OR200_each_sales_order_command_ships_as_REST_an_MCP_tool_and_UI_metadata_labelled_en_and_et(string contract, string tool)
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
    [InlineData("sales.create-order", "en", "Create sales order")]
    [InlineData("sales.create-order", "et", "Loo müügitellimus")]
    [InlineData("sales.release-order", "en", "Release sales order")]
    [InlineData("sales.release-order", "et", "Kinnita müügitellimus")]
    [InlineData("sales.post-shipment", "en", "Post shipment")]
    [InlineData("sales.post-shipment", "et", "Konteeri lähetus")]
    [InlineData("sales.reverse-shipment", "en", "Reverse shipment")]
    [InlineData("sales.reverse-shipment", "et", "Tühista lähetus")]
    public void OR200_command_labels_are_the_specs(string contract, string language, string label) =>
        Assert.Equal(label, Str(UiCommand(contract)["labels"]![language]));

    [Fact]
    public void OR200_the_O2_sales_order_commands_are_exactly_these_eight()
    {
        // A missing command is a missing feature, an extra one an unreviewed contract. O3 adds the return commands
        // (sales.post-return-receipt, sales.reverse-return-receipt), which this filter leaves out.
        var orderCommands = Contracts.Value.Commands.Select(c => c.Name)
            .Where(n => n.StartsWith("sales.", StringComparison.Ordinal))
            .Where(n => n.EndsWith("-order", StringComparison.Ordinal) || n.EndsWith("-shipment", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);
        Assert.Equal(Commands.Order(StringComparer.Ordinal), orderCommands);
    }

    [Theory]
    [InlineData("sales.cancel-order", true)]
    [InlineData("sales.close-order", true)]
    [InlineData("sales.reverse-shipment", true)]
    [InlineData("sales.create-order", false)]
    [InlineData("sales.release-order", false)]
    [InlineData("sales.post-shipment", false)]
    [InlineData("sales.reopen-order", false)]
    public void OR200_cancel_close_and_reverse_require_a_reason(string contract, bool required)
    {
        var flag = UiCommand(contract)["requiresReason"];
        Assert.Equal(required, flag is not null && Bool(flag));
    }

    // --- the tool schemas (OR101's schema refusal, the spec's field lists) -------------------------------------------

    [Fact]
    public void OR101_the_order_tools_have_the_specs_fields_and_a_line_may_leave_its_unit_price_out()
    {
        var create = Command("sales.create-order").ToolInputSchema();
        Assert.Equal(new[] { "commandId", "currency", "customerId", "customerReference", "lines", "locationCode", "orderDate", "requestedDate" }, Keys(create["properties"]));
        Assert.Equal(new[] { "commandId", "customerId", "lines", "locationCode", "orderDate" }, Strings(create["required"]).Order(StringComparer.Ordinal).ToArray());
        // price-rules PR2 (#549): lines gain the hidden priceRule, and unitPrice is optional (OR101's "no unit price" is
        // refused sales.order-unit-price-required by the handler, not by the schema).
        Assert.Equal(new[] { "description", "dimensions", "itemNo", "lineNo", "locationCode", "priceRule", "quantity", "taxCategory", "unitPrice" }, LineProperties(create).Select(p => p.Key).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "itemNo", "quantity" }, Strings(LineSchema(create)["required"]).Order(StringComparer.Ordinal).ToArray());

        var change = Command("sales.change-order").ToolInputSchema();
        Assert.Contains("expectedVersion", Keys(change["properties"]));
        Assert.Equal(new[] { "commandId", "lines", "orderNo" }, Strings(change["required"]).Order(StringComparer.Ordinal).ToArray());

        var ship = Command("sales.post-shipment").ToolInputSchema();
        Assert.Equal(new[] { "commandId", "lines", "orderNo", "postingDate" }, Keys(ship["properties"]));
        Assert.Equal(new[] { "commandId", "lines", "orderNo", "postingDate" }, Strings(ship["required"]).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "bin", "lot", "orderLineNo", "quantity", "serials" }, LineProperties(ship).Select(p => p.Key).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "orderLineNo", "quantity" }, Strings(LineSchema(ship)["required"]).Order(StringComparer.Ordinal).ToArray());

        var reverse = Command("sales.reverse-shipment").ToolInputSchema();
        Assert.Equal(new[] { "commandId", "postingDate", "shipmentNo" }, Strings(reverse["required"]).Order(StringComparer.Ordinal).ToArray());

        foreach (var name in new[] { "sales.release-order", "sales.cancel-order", "sales.close-order", "sales.reopen-order" })
        {
            Assert.Equal(new[] { "commandId", "orderNo" }, Strings(Command(name).ToolInputSchema()["required"]).Order(StringComparer.Ordinal).ToArray());
        }
    }

    // --- OR202 --------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR202_sales_invoice_lines_gain_the_shipment_reference_and_supply_date_and_the_required_list_is_unchanged()
    {
        var schema = Command("sales.post-invoice").ToolInputSchema();

        var properties = LineProperties(schema).Select(p => p.Key).ToArray();
        Assert.Contains("shipmentNo", properties);
        Assert.Contains("shipmentLineNo", properties);
        Assert.Contains("supplyDate", properties);
        Assert.Equal(new[] { "description", "productGroup", "quantity", "unitPrice" }, Strings(LineSchema(schema)["required"]).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "commandId", "customerId", "lines", "postingDate" }, Strings(schema["required"]).Order(StringComparer.Ordinal).ToArray());
    }

    // --- OR203 --------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("sales.order-created")]
    [InlineData("sales.order-changed")]
    [InlineData("sales.order-released")]
    [InlineData("sales.order-cancelled")]
    [InlineData("sales.order-closed")]
    [InlineData("sales.order-reopened")]
    [InlineData("sales.order-shipped")]
    [InlineData("sales.order-shipment-reversed")]
    [InlineData("sales.shipment-posted")]
    [InlineData("sales.shipment-reversed")]
    [InlineData("sales.shipment-invoiced")]
    [InlineData("sales.shipment-invoice-credited")]
    public void OR203_the_sales_events_are_listed_with_their_schemas(string name)
    {
        var @event = Arr(Metadata.Value["events"]).Select(Obj).SingleOrDefault(e => Str(e["name"]) == name);
        Assert.NotNull(@event);
        Assert.NotEmpty(Obj(Obj(@event["schema"])["properties"]));
    }

    // --- OR204 --------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("sales.post-shipment", "orderNo", "sales-order")]
    [InlineData("sales.change-order", "orderNo", "sales-order")]
    [InlineData("sales.release-order", "orderNo", "sales-order")]
    [InlineData("sales.cancel-order", "orderNo", "sales-order")]
    [InlineData("sales.close-order", "orderNo", "sales-order")]
    [InlineData("sales.reopen-order", "orderNo", "sales-order")]
    [InlineData("sales.reverse-shipment", "shipmentNo", "sales-shipment")]
    [InlineData("sales.create-order", "customerId", "customer")]
    [InlineData("sales.create-order", "lines[].itemNo", "item")]
    [InlineData("sales.create-order", "locationCode", "location")]
    [InlineData("sales.create-order", "lines[].locationCode", "location")]
    [InlineData("sales.create-order", "lines[].taxCategory", "tax-category")]
    [InlineData("sales.post-shipment", "lines[].bin", "bin")]
    [InlineData("sales.post-shipment", "lines[].lot", "lot")]
    public void OR204_pickers_come_from_the_contract_references(string command, string path, string reference) =>
        Assert.Equal(reference, Str(UiField(command, path)["reference"]));

    [Fact]
    public void OR204_the_order_line_and_shipment_pickers_filter_by_order_and_customer()
    {
        var lookups = Arr(Metadata.Value["lookups"]).Select(Obj).ToArray();
        Assert.Contains(lookups, l => Str(l["entity"]) == "sales-order");

        var orderLine = Str(UiField("sales.post-shipment", "lines[].orderLineNo")["reference"]);
        var orderLineLookup = Assert.Single(lookups, l => Str(l["entity"]) == orderLine);
        Assert.Contains("orderNo", Strings(orderLineLookup["filters"]));

        var shipment = Str(UiField("sales.post-invoice", "lines[].shipmentNo")["reference"]);
        var shipmentLookup = Assert.Single(lookups, l => Str(l["entity"]) == shipment);
        Assert.Contains("customerId", Strings(shipmentLookup["filters"]));
        Assert.False(string.IsNullOrWhiteSpace(Str(UiField("sales.post-invoice", "lines[].shipmentLineNo")["reference"])));
    }

    [Theory]
    [InlineData("sales.create-order", "sales.order")]
    [InlineData("sales.change-order", "sales.order")]
    [InlineData("sales.release-order", "sales.order")]
    [InlineData("sales.cancel-order", "sales.order")]
    [InlineData("sales.close-order", "sales.order")]
    [InlineData("sales.reopen-order", "sales.order")]
    [InlineData("sales.post-shipment", "sales.ship")]
    [InlineData("sales.reverse-shipment", "sales.ship")]
    public void OR204_scopes_are_the_specs(string command, string scope) =>
        Assert.Equal(scope, ScopeCatalog.Default.ScopeFor(command));

    // --- OR205 --------------------------------------------------------------------------------------------------------

    private static readonly string[] NewErrorCodes =
    [
        "sales.order-no-lines", "sales.order-too-many-lines", "sales.order-quantity-invalid", "sales.order-unit-price-invalid",
        "sales.order-version-conflict", "sales.order-line-locked", "sales.order-quantity-below-shipped", "sales.order-line-has-shipments",
        "sales.order-customer-locked", "sales.order-currency-locked", "sales.order-already-released", "sales.order-cancelled",
        "sales.order-has-shipments", "sales.order-closed", "sales.order-not-closed", "sales.order-not-found", "sales.order-not-released",
        "sales.order-line-not-found", "sales.over-shipment",
        "sales.shipment-matching-unavailable", "sales.shipment-not-found", "sales.shipment-line-not-found", "sales.shipment-reversed",
        "sales.shipment-customer-mismatch", "sales.shipment-currency-mismatch", "sales.shipment-product-group-mismatch",
        "sales.shipment-over-invoiced", "sales.shipment-invoiced", "sales.shipment-already-reversed", "sales.reverse-before-shipment",
    ];

    private static JsonObject Errors() => Obj(Obj(Shipped.Value["messages"])["errors"]);

    [Fact]
    public void OR205_every_new_O2_error_code_has_an_English_and_an_Estonian_message()
    {
        var errors = Errors();
        var missing = NewErrorCodes.Where(c => string.IsNullOrWhiteSpace((string?)errors[c]?["message"]?["en"]) || string.IsNullOrWhiteSpace((string?)errors[c]?["message"]?["et"])).ToArray();
        Assert.True(missing.Length == 0, "Without en and et messages: " + string.Join(", ", missing));
    }

    [Theory]
    [InlineData("sales.over-shipment")]
    [InlineData("sales.order-not-released")]
    [InlineData("sales.order-has-shipments")]
    [InlineData("sales.order-closed")]
    [InlineData("sales.shipment-invoiced")]
    public void OR205_a_code_that_suggests_a_command_has_a_next_step_in_both_languages(string code)
    {
        var next = Errors()[code]?["nextStep"];
        Assert.False(string.IsNullOrWhiteSpace((string?)next?["en"]), $"{code} needs an English next step.");
        Assert.False(string.IsNullOrWhiteSpace((string?)next?["et"]), $"{code} needs an Estonian next step.");
    }

    [Theory]
    [InlineData("shipment")]
    public void OR203_the_stock_ledger_kind_list_has_the_shipment_kind(string kind)
    {
        // The options of the stock.ledger row's kind column, as the checked-in metadata lists them (I2).
        var ledger = Arr(Shipped.Value["queries"]).Select(Obj).Single(q => Str(q["name"]) == "stock.ledger");
        var column = Arr(ledger["columns"]).Select(Obj).Single(c => Str(c["name"]) == "kind");
        Assert.Contains(kind, Arr(column["options"]).Select(Obj).Select(o => Str(o["value"])));
    }
}
