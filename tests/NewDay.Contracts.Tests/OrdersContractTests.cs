using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/orders.md §12 Contracts, the O1 part: OR200–OR205. The shipped distribution carries the order commands of
/// O1, generated from the C# records (design rule 5), as REST routes, MCP tools with provider-safe schemas and UI metadata
/// labelled en and et; <c>purchase.post-invoice</c> lines gain the receipt reference and lose the required account; the O1
/// events are listed with schemas; pickers and scopes are as the spec says; every new error code has en and et texts.
/// These tests name contracts by string, so they compile before NewDay.Modules.Orders exists.
/// </summary>
public sealed partial class OrdersContractTests
{
    /// <summary>The O1 commands (OR200); O2 adds the sales.* order commands and O3 the returns.</summary>
    private static readonly string[] Commands =
    [
        "order.set-posting-setup",
        "purchase.create-order",
        "purchase.change-order",
        "purchase.issue-order",
        "purchase.cancel-order",
        "purchase.close-order",
        "purchase.reopen-order",
        "purchase.post-receipt",
        "purchase.reverse-receipt",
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
    [InlineData("order.set-posting-setup", "order_set_posting_setup")]
    [InlineData("purchase.create-order", "purchase_create_order")]
    [InlineData("purchase.change-order", "purchase_change_order")]
    [InlineData("purchase.issue-order", "purchase_issue_order")]
    [InlineData("purchase.cancel-order", "purchase_cancel_order")]
    [InlineData("purchase.close-order", "purchase_close_order")]
    [InlineData("purchase.reopen-order", "purchase_reopen_order")]
    [InlineData("purchase.post-receipt", "purchase_post_receipt")]
    [InlineData("purchase.reverse-receipt", "purchase_reverse_receipt")]
    public void OR200_each_command_ships_as_REST_an_MCP_tool_and_UI_metadata_labelled_en_and_et(string contract, string tool)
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
    [InlineData("purchase.create-order", "en", "Create purchase order")]
    [InlineData("purchase.create-order", "et", "Loo ostutellimus")]
    [InlineData("purchase.issue-order", "en", "Issue purchase order")]
    [InlineData("purchase.issue-order", "et", "Saada ostutellimus")]
    [InlineData("purchase.post-receipt", "en", "Post purchase receipt")]
    [InlineData("purchase.post-receipt", "et", "Konteeri kauba vastuvõtt")]
    [InlineData("purchase.reverse-receipt", "en", "Reverse purchase receipt")]
    [InlineData("purchase.reverse-receipt", "et", "Tühista kauba vastuvõtt")]
    [InlineData("order.set-posting-setup", "en", "Set order posting setup")]
    [InlineData("order.set-posting-setup", "et", "Määra tellimuste konteerimine")]
    public void OR200_command_labels_are_the_specs(string contract, string language, string label) =>
        Assert.Equal(label, Str(UiCommand(contract)["labels"]![language]));

    [Fact]
    public void OR200_the_O1_order_commands_are_exactly_these_nine()
    {
        // A missing command is a missing feature, an extra one an unreviewed contract. O2 adds the sales.* order commands,
        // O3 the return commands.
        var orderCommands = Contracts.Value.Commands.Select(c => c.Name)
            .Where(n => n.StartsWith("order.", StringComparison.Ordinal) || n.EndsWith("-order", StringComparison.Ordinal) || n.Contains("-receipt", StringComparison.Ordinal))
            .Where(n => n.StartsWith("purchase.", StringComparison.Ordinal) || n.StartsWith("order.", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);
        Assert.Equal(Commands.Order(StringComparer.Ordinal), orderCommands);
    }

    [Theory]
    [InlineData("purchase.cancel-order", true)]
    [InlineData("purchase.close-order", true)]
    [InlineData("purchase.reverse-receipt", true)]
    [InlineData("purchase.create-order", false)]
    [InlineData("purchase.post-receipt", false)]
    [InlineData("purchase.reopen-order", false)]
    public void OR200_cancel_close_and_reverse_require_a_reason(string contract, bool required)
    {
        var flag = UiCommand(contract)["requiresReason"];
        Assert.Equal(required, flag is not null && Bool(flag));
    }

    // --- OR201 --------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR201_the_receipt_tool_schema_lists_exactly_its_fields_and_required_ones()
    {
        var schema = Command("purchase.post-receipt").ToolInputSchema();

        // The spec's list, plus `opening` (the opening receipt of OR40; see the open questions).
        Assert.Equal(new[] { "commandId", "lines", "opening", "orderNo", "postingDate", "vendorDeliveryNote" }, Keys(schema["properties"]));
        Assert.Equal(new[] { "commandId", "lines", "orderNo", "postingDate" }, Strings(schema["required"]).Order(StringComparer.Ordinal).ToArray());
        // forUnit on receipt lines: manufacturing MF192 and erratum E43 (M4).
        Assert.Equal(new[] { "bin", "forUnit", "lot", "lotAttributes", "lotExpiry", "orderLineNo", "quantity", "serials" }, LineProperties(schema).Select(p => p.Key).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "orderLineNo", "quantity" }, Strings(LineSchema(schema)["required"]).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void OR201_invoice_lines_gain_the_receipt_reference_and_account_is_no_longer_required()
    {
        var schema = Command("purchase.post-invoice").ToolInputSchema();

        var properties = LineProperties(schema).Select(p => p.Key).ToArray();
        Assert.Contains("receiptNo", properties);
        Assert.Contains("receiptLineNo", properties);
        Assert.Contains("account", properties);
        var required = Strings(LineSchema(schema)["required"]);
        Assert.DoesNotContain("account", required);
        Assert.DoesNotContain("receiptNo", required);
        Assert.DoesNotContain("receiptLineNo", required);
        Assert.Contains("description", required);
        Assert.Contains("quantity", required);
        Assert.Contains("unitPrice", required);

        // The one contract change to an existing command: the rest of the invoice's required list is unchanged.
        Assert.Equal(new[] { "commandId", "documentDate", "lines", "postingDate", "vendorId", "vendorInvoiceNo" }, Strings(schema["required"]).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void OR201_the_order_tools_have_the_specs_fields()
    {
        var create = Command("purchase.create-order").ToolInputSchema();
        // Planning P3 (#492): purchase.create-order gains sourceRef (MRP84).
        Assert.Equal(new[] { "commandId", "currency", "expectedDate", "lines", "locationCode", "orderDate", "sourceRef", "vendorId", "vendorReference" }, Keys(create["properties"]));
        Assert.Equal(new[] { "commandId", "lines", "locationCode", "orderDate", "vendorId" }, Strings(create["required"]).Order(StringComparer.Ordinal).ToArray());
        // Manufacturing MF192 (M4): lines gain kind, productionOrderNo and operationNo; itemNo is required only for item lines,
        // so the schema no longer requires it.
        // price-rules PR2 (#549): lines gain the hidden priceRule.
        Assert.Equal(new[] { "description", "dimensions", "expectedDate", "itemNo", "kind", "lineNo", "locationCode", "operationNo", "priceRule", "productionOrderNo", "quantity", "unitPrice" }, LineProperties(create).Select(p => p.Key).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "quantity" }, Strings(LineSchema(create)["required"]).Order(StringComparer.Ordinal).ToArray());

        var change = Command("purchase.change-order").ToolInputSchema();
        Assert.Contains("expectedVersion", Keys(change["properties"]));
        Assert.Equal(new[] { "commandId", "lines", "orderNo" }, Strings(change["required"]).Order(StringComparer.Ordinal).ToArray());

        var setup = Command("order.set-posting-setup").ToolInputSchema();
        Assert.Equal(new[] { "cogsAccount", "commandId", "grniAccount", "priceDifferenceAccount", "productGroup", "shippedNotInvoicedAccount" }, Keys(setup["properties"]));

        var reverse = Command("purchase.reverse-receipt").ToolInputSchema();
        Assert.Equal(new[] { "commandId", "postingDate", "receiptNo" }, Strings(reverse["required"]).Order(StringComparer.Ordinal).ToArray());
    }

    // --- OR203 --------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("order.posting-setup-set")]
    [InlineData("purchase.order-created")]
    [InlineData("purchase.order-changed")]
    [InlineData("purchase.order-issued")]
    [InlineData("purchase.order-cancelled")]
    [InlineData("purchase.order-closed")]
    [InlineData("purchase.order-reopened")]
    [InlineData("purchase.order-received")]
    [InlineData("purchase.order-receipt-reversed")]
    [InlineData("purchase.receipt-posted")]
    [InlineData("purchase.receipt-reversed")]
    [InlineData("purchase.receipt-invoiced")]
    [InlineData("purchase.receipt-invoice-credited")]
    public void OR203_the_events_are_listed_with_their_schemas(string name)
    {
        var @event = Arr(Metadata.Value["events"]).Select(Obj).SingleOrDefault(e => Str(e["name"]) == name);
        Assert.NotNull(@event);
        Assert.NotEmpty(Obj(Obj(@event["schema"])["properties"]));
    }

    [Theory]
    [InlineData("purchase-receipt")]
    [InlineData("price-difference")]
    public void OR203_the_stock_ledger_kind_list_has_the_new_movement_kinds(string kind) =>
        Assert.Contains(kind, Shipped.Value.ToJsonString(), StringComparison.Ordinal);

    // --- OR204 --------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("purchase.post-receipt", "orderNo", "purchase-order")]
    [InlineData("purchase.change-order", "orderNo", "purchase-order")]
    [InlineData("purchase.issue-order", "orderNo", "purchase-order")]
    [InlineData("purchase.cancel-order", "orderNo", "purchase-order")]
    [InlineData("purchase.close-order", "orderNo", "purchase-order")]
    [InlineData("purchase.reopen-order", "orderNo", "purchase-order")]
    [InlineData("purchase.reverse-receipt", "receiptNo", "purchase-receipt")]
    [InlineData("purchase.create-order", "vendorId", "vendor")]
    [InlineData("purchase.create-order", "lines[].itemNo", "item")]
    [InlineData("purchase.create-order", "locationCode", "location")]
    [InlineData("purchase.create-order", "lines[].locationCode", "location")]
    [InlineData("purchase.post-receipt", "lines[].bin", "bin")]
    [InlineData("purchase.post-receipt", "lines[].lot", "lot")]
    [InlineData("order.set-posting-setup", "productGroup", "product-posting-group")]
    [InlineData("order.set-posting-setup", "grniAccount", "posting-account")]
    [InlineData("order.set-posting-setup", "shippedNotInvoicedAccount", "posting-account")]
    [InlineData("order.set-posting-setup", "cogsAccount", "posting-account")]
    [InlineData("order.set-posting-setup", "priceDifferenceAccount", "posting-account")]
    public void OR204_pickers_come_from_the_contract_references(string command, string path, string reference) =>
        Assert.Equal(reference, Str(UiField(command, path)["reference"]));

    [Fact]
    public void OR204_the_order_line_and_receipt_pickers_filter_by_order_and_vendor()
    {
        var lookups = Arr(Metadata.Value["lookups"]).Select(Obj).ToArray();
        Assert.Contains(lookups, l => Str(l["entity"]) == "purchase-order");

        var orderLine = Str(UiField("purchase.post-receipt", "lines[].orderLineNo")["reference"]);
        var orderLineLookup = Assert.Single(lookups, l => Str(l["entity"]) == orderLine);
        Assert.Contains("orderNo", Strings(orderLineLookup["filters"]));

        var receipt = Str(UiField("purchase.post-invoice", "lines[].receiptNo")["reference"]);
        var receiptLookup = Assert.Single(lookups, l => Str(l["entity"]) == receipt);
        Assert.Contains("vendorId", Strings(receiptLookup["filters"]));
        Assert.False(string.IsNullOrWhiteSpace(Str(UiField("purchase.post-invoice", "lines[].receiptLineNo")["reference"])));
    }

    [Theory]
    [InlineData("purchase.create-order", "purchase.order")]
    [InlineData("purchase.change-order", "purchase.order")]
    [InlineData("purchase.issue-order", "purchase.order")]
    [InlineData("purchase.cancel-order", "purchase.order")]
    [InlineData("purchase.close-order", "purchase.order")]
    [InlineData("purchase.reopen-order", "purchase.order")]
    [InlineData("purchase.post-receipt", "purchase.receive")]
    [InlineData("purchase.reverse-receipt", "purchase.receive")]
    [InlineData("order.set-posting-setup", "inventory.setup")]
    public void OR204_scopes_are_the_specs(string command, string scope) =>
        Assert.Equal(scope, ScopeCatalog.Default.ScopeFor(command));

    // --- OR205 --------------------------------------------------------------------------------------------------------

    private static readonly string[] NewErrorCodes =
    [
        "order.account-allows-direct-posting", "order.account-locked", "order.accounts-same", "order.setup-missing", "order.unreferenced-balance",
        "purchase.unit-price-required", "purchase.order-no-lines", "purchase.order-too-many-lines", "purchase.order-quantity-invalid",
        "purchase.order-unit-price-invalid", "purchase.order-version-conflict", "purchase.order-line-locked", "purchase.order-quantity-below-received",
        "purchase.order-line-has-receipts", "purchase.order-vendor-locked", "purchase.order-currency-locked", "purchase.order-already-issued",
        "purchase.order-cancelled", "purchase.order-has-receipts", "purchase.order-closed", "purchase.order-not-found", "purchase.order-not-issued",
        "purchase.order-line-not-found", "purchase.over-receipt", "purchase.opening-offset",
        "purchase.receipt-matching-unavailable", "purchase.receipt-line-account", "purchase-invoice.account-required",
        "purchase.receipt-not-found", "purchase.receipt-line-not-found", "purchase.receipt-reversed", "purchase.receipt-vendor-mismatch",
        "purchase.receipt-currency-mismatch", "purchase.receipt-over-invoiced", "purchase.receipt-invoiced", "purchase.receipt-already-reversed",
        "purchase.reverse-before-receipt", "stock.reverse-through-source",
    ];

    private static JsonObject Errors() => Obj(Obj(Shipped.Value["messages"])["errors"]);

    [GeneratedRegex(":[a-z]+\\}", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderKind();

    [Fact]
    public void OR205_every_new_error_code_has_an_English_and_an_Estonian_message()
    {
        var errors = Errors();
        var missing = NewErrorCodes.Where(c => string.IsNullOrWhiteSpace((string?)errors[c]?["message"]?["en"]) || string.IsNullOrWhiteSpace((string?)errors[c]?["message"]?["et"])).ToArray();
        Assert.True(missing.Length == 0, "Without en and et messages: " + string.Join(", ", missing));
    }

    [Theory]
    [InlineData("order.account-allows-direct-posting")]
    [InlineData("order.setup-missing")]
    [InlineData("purchase.over-receipt")]
    [InlineData("purchase.order-not-issued")]
    [InlineData("purchase.order-has-receipts")]
    [InlineData("purchase.order-closed")]
    [InlineData("purchase.receipt-invoiced")]
    [InlineData("stock.reverse-through-source")]
    public void OR205_a_code_that_suggests_a_command_has_a_next_step_in_both_languages(string code)
    {
        var next = Errors()[code]?["nextStep"];
        Assert.False(string.IsNullOrWhiteSpace((string?)next?["en"]), $"{code} needs an English next step.");
        Assert.False(string.IsNullOrWhiteSpace((string?)next?["et"]), $"{code} needs an Estonian next step.");
    }

    [Theory]
    [InlineData("purchase.over-receipt", "Only {outstanding} of this line is still expected: {ordered} ordered, {received} received.", "Sellelt realt oodatakse veel ainult {outstanding}: tellitud {ordered}, vastu võetud {received}.")]
    [InlineData("purchase.receipt-over-invoiced", "Only {notInvoiced} of this receipt line is not yet invoiced.", "Sellest vastuvõtu reast on arveta veel ainult {notInvoiced}.")]
    public void OR205_the_spec_texts_are_the_messages(string code, string en, string et)
    {
        var message = Errors()[code]?["message"];
        Assert.Equal(en, PlaceholderKind().Replace((string)message!["en"]!, "}"));
        Assert.Equal(et, PlaceholderKind().Replace((string)message["et"]!, "}"));
    }
}
