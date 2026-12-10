using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/standalone-credit-memos.md SCM60–SCM65 (#405): the shipped distribution's contracts carry the two new
/// posting commands and the two reversals, generated from the C# records (design rule 5), as REST routes, MCP tools with
/// provider-safe schemas (one meaning per tool: no <c>oneOf</c>), and UI metadata with en and et labels and pickers; the
/// credit memo events gain the original invoice as optional members; the existing credit memo commands are unchanged.
/// </summary>
public sealed class StandaloneCreditMemoContractTests
{
    private static readonly Lazy<ContractSet> Contracts = new(() =>
        ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules())).WithCommandScopes(ScopeCatalog.Default.ScopeFor));

    private static readonly Lazy<JsonObject> Metadata = new(() => Contracts.Value.ToUiMetadata());

    private static CommandContract Command(string name) =>
        Contracts.Value.FindCommand(name) ?? throw new InvalidOperationException($"The distribution must ship {name}.");

    private static JsonObject UiCommand(string name) =>
        Arr(Metadata.Value["commands"]).Select(Obj).SingleOrDefault(c => Str(c["name"]) == name)
            ?? throw new InvalidOperationException($"The shipped metadata has no command {name}.");

    private static JsonObject UiField(string command, string path) =>
        Arr(UiCommand(command)["fields"]).Select(Obj).SingleOrDefault(f => Str(f["path"]) == path)
            ?? throw new InvalidOperationException($"{command} has no field {path}.");

    private static JsonObject EventSchema(string name) =>
        Obj(Arr(Metadata.Value["events"]).Select(Obj).Single(e => Str(e["name"]) == name)["schema"]);

    [Theory]
    [InlineData("purchase.post-standalone-credit-memo", "purchase_post_standalone_credit_memo")]
    [InlineData("purchase.reverse-credit-memo", "purchase_reverse_credit_memo")]
    [InlineData("sales.post-standalone-credit-memo", "sales_post_standalone_credit_memo")]
    [InlineData("sales.reverse-credit-memo", "sales_reverse_credit_memo")]
    public void SCM60_each_new_command_ships_as_an_MCP_tool_with_a_provider_safe_schema_a_REST_route_and_labels(string contract, string tool)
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

        var labels = Obj(UiCommand(contract)["labels"]);
        Assert.False(string.IsNullOrWhiteSpace(Str(labels["en"])), $"{contract} needs an English label.");
        Assert.False(string.IsNullOrWhiteSpace(Str(labels["et"])), $"{contract} needs an Estonian label.");
        Assert.All(Arr(UiCommand(contract)["fields"]).Select(Obj), f =>
        {
            Assert.False(string.IsNullOrWhiteSpace((string?)f["labels"]?["en"]), $"{contract}.{Str(f["path"])} needs an English label.");
            Assert.False(string.IsNullOrWhiteSpace((string?)f["labels"]?["et"]), $"{contract}.{Str(f["path"])} needs an Estonian label.");
        });
    }

    [Fact]
    public void SCM60_the_labels_are_the_specs()
    {
        static (string, string) Labels(string name) => (Str(UiCommand(name)["labels"]!["en"]), Str(UiCommand(name)["labels"]!["et"]));

        Assert.Equal(("Post purchase credit memo with lines", "Kinnita ostu kreeditarve ridadega"), Labels("purchase.post-standalone-credit-memo"));
        Assert.Equal(("Post credit memo with lines", "Kinnita kreeditarve ridadega"), Labels("sales.post-standalone-credit-memo"));
        Assert.Equal(("Reverse purchase credit memo", "Tühista ostu kreeditarve"), Labels("purchase.reverse-credit-memo"));
        Assert.Equal(("Reverse credit memo", "Tühista kreeditarve"), Labels("sales.reverse-credit-memo"));
        Assert.Equal(("Original invoice no.", "Algse arve nr"), (Str(UiField("purchase.post-standalone-credit-memo", "originalInvoiceNo")["labels"]!["en"]), Str(UiField("purchase.post-standalone-credit-memo", "originalInvoiceNo")["labels"]!["et"])));
    }

    [Fact]
    public void SCM61_the_purchase_tool_requires_the_vendor_its_credit_memo_number_dates_and_lines()
    {
        var schema = Command("purchase.post-standalone-credit-memo").ToolInputSchema();

        Assert.Equal(
            new[] { "commandId", "currency", "documentDate", "lines", "originalInvoiceDate", "originalInvoiceNo", "postingDate", "vendorCreditMemoNo", "vendorId" },
            Keys(schema["properties"]));
        Assert.Equal(new[] { "commandId", "documentDate", "lines", "postingDate", "vendorCreditMemoNo", "vendorId" }, Strings(schema["required"]).Order(StringComparer.Ordinal).ToArray());
        // receiptNo and receiptLineNo: the line type is shared with matched invoices (orders O1, #139); the handler refuses
        // them on a standalone credit memo with purchase.receipt-matching-unavailable. returnShipmentNo and returnLineNo:
        // a vendor credit memo line matched to a return line (orders O3, S3).
        var line = Obj(Obj(Obj(Obj(schema["properties"])["lines"])["items"])["properties"]);
        // chargeReceiptNo and chargeReceiptLineNo: manufacturing M3 (#516), MF137 and errata E23, E31: a credit memo line
        // that credits a landed-cost charge.
        Assert.Equal(new[] { "account", "chargeReceiptLineNo", "chargeReceiptNo", "description", "dimensions", "productGroup", "quantity", "receiptLineNo", "receiptNo", "returnLineNo", "returnShipmentNo", "taxCategory", "unitPrice" }, line.Select(p => p.Key).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void SCM61_the_sales_tool_requires_the_customer_the_original_invoice_and_lines()
    {
        var schema = Command("sales.post-standalone-credit-memo").ToolInputSchema();

        Assert.Equal(
            new[] { "commandId", "currency", "customerId", "documentDate", "issuedNo", "lines", "originalInvoiceDate", "originalInvoiceNo", "postingDate", "reason" }, // issuedNo: issued-numbers IN-SCM18 (#423)
            Keys(schema["properties"]));
        Assert.Equal(new[] { "commandId", "customerId", "lines", "originalInvoiceNo", "postingDate" }, Strings(schema["required"]).Order(StringComparer.Ordinal).ToArray());
    }

    [Theory]
    [InlineData("purchase.reverse-credit-memo")]
    [InlineData("sales.reverse-credit-memo")]
    public void SCM61_a_reversal_names_the_credit_memo_and_its_date(string contract)
    {
        var schema = Command(contract).ToolInputSchema();

        Assert.Equal(new[] { "commandId", "creditMemoNo", "postingDate" }, Keys(schema["properties"]));
        Assert.Equal(new[] { "commandId", "creditMemoNo", "postingDate" }, Strings(schema["required"]).Order(StringComparer.Ordinal).ToArray());
    }

    [Theory]
    [InlineData("purchase.post-credit-memo", false)]
    [InlineData("sales.post-credit-memo", true)]
    public void SCM61_the_credit_memo_of_an_invoice_still_requires_the_invoice(string contract, bool hasLines)
    {
        var schema = Command(contract).ToolInputSchema();

        Assert.Contains("invoiceNo", Strings(schema["required"]));
        // Changed for orders O3, S4 (#139, decision 8): sales.post-credit-memo gains optional lines (the partial credit
        // memo of a New Day invoice); left out, it still credits the whole invoice. The purchase side is unchanged.
        Assert.Equal(hasLines, Keys(schema["properties"]).Contains("lines"));
        Assert.DoesNotContain("lines", Strings(schema["required"]));
        Assert.DoesNotContain("originalInvoiceNo", Keys(schema["properties"]));
    }

    [Fact]
    public void SCM62_pickers_come_from_the_contract_references()
    {
        Assert.Equal("vendor", Str(UiField("purchase.post-standalone-credit-memo", "vendorId")["reference"]));
        Assert.Equal("posting-account", Str(UiField("purchase.post-standalone-credit-memo", "lines[].account")["reference"]));
        Assert.Equal("tax-category", Str(UiField("purchase.post-standalone-credit-memo", "lines[].taxCategory")["reference"]));
        Assert.Equal("customer", Str(UiField("sales.post-standalone-credit-memo", "customerId")["reference"]));
        Assert.Equal("product-posting-group", Str(UiField("sales.post-standalone-credit-memo", "lines[].productGroup")["reference"]));
        Assert.Equal("purchase-credit-memo", Str(UiField("purchase.reverse-credit-memo", "creditMemoNo")["reference"]));
        Assert.Equal("sales-credit-memo", Str(UiField("sales.reverse-credit-memo", "creditMemoNo")["reference"]));

        // The reversals' pickers need lookups of the posted credit memos.
        var lookups = Arr(Metadata.Value["lookups"]).Select(l => Str(Obj(l)["entity"])).ToArray();
        Assert.Contains("purchase-credit-memo", lookups);
        Assert.Contains("sales-credit-memo", lookups);
    }

    [Theory]
    [InlineData("purchase.credit-memo-posted")]
    [InlineData("sales.credit-memo-posted")]
    public void SCM63_the_credit_memo_events_carry_the_original_invoice_and_no_longer_require_an_invoice(string name)
    {
        var schema = EventSchema(name);

        var properties = Obj(schema["properties"]);
        Assert.True(properties.ContainsKey("originalInvoiceNo") && properties.ContainsKey("originalInvoiceDate"), $"{name} must carry the original invoice.");
        var required = Strings(schema["required"]);
        Assert.DoesNotContain("originalInvoiceNo", required);
        Assert.DoesNotContain("invoiceNo", required); // a standalone credit memo has none (open question 2)
    }

    [Fact]
    public void SCM63_the_reversal_events_are_in_the_contracts()
    {
        var events = Arr(Metadata.Value["events"]).Select(e => Str(Obj(e)["name"])).ToArray();

        Assert.Contains("purchase.credit-memo-reversed", events);
        Assert.Contains("sales.credit-memo-reversed", events);
    }

    [Fact]
    public void SCM64_the_reversals_require_a_reason_the_posting_commands_do_not_and_the_scopes_are_the_modules()
    {
        Assert.True(Command("purchase.reverse-credit-memo").CommandType.IsDefined(typeof(RequiresReasonAttribute), inherit: false));
        Assert.True(Command("sales.reverse-credit-memo").CommandType.IsDefined(typeof(RequiresReasonAttribute), inherit: false));
        Assert.False(Command("purchase.post-standalone-credit-memo").CommandType.IsDefined(typeof(RequiresReasonAttribute), inherit: false));
        Assert.False(Command("sales.post-standalone-credit-memo").CommandType.IsDefined(typeof(RequiresReasonAttribute), inherit: false));

        Assert.Equal("purchase.post", ScopeCatalog.Default.ScopeFor("purchase.post-standalone-credit-memo"));
        Assert.Equal("purchase.post", ScopeCatalog.Default.ScopeFor("purchase.reverse-credit-memo"));
        Assert.Equal(NewDayScopes.SalesPost, ScopeCatalog.Default.ScopeFor("sales.post-standalone-credit-memo"));
        Assert.Equal(NewDayScopes.SalesPost, ScopeCatalog.Default.ScopeFor("sales.reverse-credit-memo"));
    }

    [Theory]
    [InlineData("purchase-credit-memo.no-lines")]
    [InlineData("purchase-credit-memo.vendor-credit-memo-no-required")]
    [InlineData("purchase-credit-memo.original-invoice-no-too-long")]
    [InlineData("purchase-credit-memo.original-invoice-after-credit-memo")]
    [InlineData("purchase-credit-memo.description-required")]
    [InlineData("purchase-credit-memo.quantity-invalid")]
    [InlineData("purchase-credit-memo.unit-price-invalid")]
    [InlineData("purchase-credit-memo.nothing-to-post")]
    [InlineData("purchase-credit-memo.not-found")]
    [InlineData("purchase-credit-memo.already-reversed")]
    [InlineData("purchase-credit-memo.credits-an-invoice")]
    [InlineData("purchase-credit-memo.reverse-before-credit-memo")]
    [InlineData("credit-memo.no-lines")]
    [InlineData("credit-memo.original-invoice-no-required")]
    [InlineData("credit-memo.original-invoice-no-too-long")]
    [InlineData("credit-memo.original-invoice-after-credit-memo")]
    [InlineData("credit-memo.description-required")]
    [InlineData("credit-memo.quantity-invalid")]
    [InlineData("credit-memo.unit-price-invalid")]
    [InlineData("credit-memo.nothing-to-post")]
    [InlineData("credit-memo.not-found")]
    [InlineData("credit-memo.already-reversed")]
    [InlineData("credit-memo.credits-an-invoice")]
    [InlineData("credit-memo.reverse-before-credit-memo")]
    [InlineData("open-item.applied")]
    public void SCM65_every_new_error_code_has_an_english_and_an_estonian_text(string code)
    {
        var errors = Obj(Obj(Metadata.Value["messages"])["errors"]);

        Assert.True(errors.ContainsKey(code), $"The message catalogue has no text for {code}.");
        Assert.False(string.IsNullOrWhiteSpace((string?)errors[code]?["message"]?["en"]), $"{code} needs an English text.");
        Assert.False(string.IsNullOrWhiteSpace((string?)errors[code]?["message"]?["et"]), $"{code} needs an Estonian text.");
    }
}
