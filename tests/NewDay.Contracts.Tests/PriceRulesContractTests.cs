using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/price-rules.md on the shipped catalog (#549), no Docker: PR1 (the System page lists <c>sales.price</c> and
/// <c>purchase.price</c>, built-in, with Planning's <c>planning.sourcing-price</c> on the purchase rule; twelve rules in
/// all since reservation-due-date-numbering-rules), PR2 (the request and result schemas, the reference's Decision rules page, <c>unitPrice</c> optional on sales
/// order lines, <c>priceRule</c> in the contract and hidden in the UI metadata), the Labels table (titles, descriptions,
/// hints), and PR57's MCP half (the four order tools describe the optional price, decision 11). These tests name
/// contracts by string, so they compile before the price rules exist.
/// </summary>
public sealed class PriceRulesContractTests
{
    private const string SalesSlot = "sales.price";
    private const string PurchaseSlot = "purchase.price";
    private const string SourcingPrice = "planning.sourcing-price";

    private static readonly SystemCoreInfo Core = new("1.0.0", "3f2a9c1", 9, "sha256:0123456789abcdef");

    private static readonly Lazy<ModuleCatalog> Catalog = new(() => ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    private static readonly Lazy<ContractSet> Contracts = new(() => ContractSet.Generate(Catalog.Value).WithCommandScopes(ScopeCatalog.Default.ScopeFor));

    private static readonly Lazy<JsonObject> Metadata = new(() => Contracts.Value.ToUiMetadata());

    private static SystemCompanyInfo DemoCompany() =>
        SystemOverview.Build(Core, Catalog.Value, new CompanyCountryPacks("EE", []), []).Company!;

    /// <summary>The two rules with their Labels (en, et).</summary>
    public static TheoryData<string, string, string, string, string> Rules() => new()
    {
        {
            SalesSlot, "Sales price", "Müügihind",
            "The unit price of a sales order line given without one. Built-in: none, so a price must be given.",
            "Ilma hinnata antud müügitellimuse rea ühikuhind. Sisseehitatud reegel ei anna hinda, seega tuleb hind sisestada."
        },
        {
            PurchaseSlot, "Purchase price", "Ostuhind",
            "The unit price of a purchase order line given without one. Built-in: the unit cost on hand at the line's location, in the order currency.",
            "Ilma hinnata antud ostutellimuse rea ühikuhind. Sisseehitatud reegel: rea lao keskmine ühikukulu tellimuse valuutas."
        },
    };

    // ==== PR1 =================================================================================================================

    [Fact]
    public void PR1_the_system_page_lists_both_price_rules_built_in_and_twelve_rules_in_all()
    {
        // [SCENARIO] PR1: Demo OÜ, no binding record. "Main's rules plus exactly these two": the spec counts six on main,
        // but the shipped catalog on this branch has five (the four planning rules of X1 and projects.invoice-line-text;
        // the sixth arrives with planning X3). So the test pins the five it knows and that orders adds exactly two.
        var company = DemoCompany();
        string[] main = ["planning.demand-order", "planning.lot-size", "planning.sourcing-choice", "planning.supply-order", "projects.invoice-line-text"];

        Assert.Subset(company.Rules.Select(r => r.Slot).ToHashSet(StringComparer.Ordinal), main.ToHashSet(StringComparer.Ordinal));
        Assert.Equal([PurchaseSlot, SalesSlot], company.Rules.Where(r => r.Module == "orders").Select(r => r.Slot).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(company.Rules, r => r.Module != "orders" && r.Slot is SalesSlot or PurchaseSlot);
        Assert.Equal(15, company.Rules.Count); // reservation-due-date-numbering-rules (#549), Changes to other specs: twelve rules; planning C1 (#610, PX109) adds planning.draft-order-join, so thirteen; the annual report (#89, docs/specs/annual-report.md) adds reporting.annual-report-line, so fourteen; sales-assistant (#582) adds follow-up.signals, so fifteen.
        foreach (var slot in new[] { SalesSlot, PurchaseSlot })
        {
            var rule = Assert.Single(company.Rules, r => r.Slot == slot);
            Assert.Equal("orders", rule.Module);
            Assert.Equal(RuleBindings.BuiltIn, rule.Provider);
            Assert.Null(rule.BindingVersion);
            Assert.False(rule.ProviderMissing);
            Assert.Equal(SystemPointStatus.Provided, Assert.Single(company.ExtensionPoints, p => p.Point == slot).Status);
        }
    }

    [Fact]
    public void PR1_purchase_price_lists_planning_sourcing_price_and_sales_price_lists_none()
    {
        // [SCENARIO] PR1
        var company = DemoCompany();

        Assert.Empty(Assert.Single(company.Rules, r => r.Slot == SalesSlot).Providers);
        var provider = Assert.Single(Assert.Single(company.Rules, r => r.Slot == PurchaseSlot).Providers);
        Assert.Equal((SourcingPrice, "planning"), (provider.Name, provider.Module));
        Assert.Equal(("Sourcing price", "Hankeallika hind"), (provider.Title["en"], provider.Title["et"]));
    }

    [Theory]
    [MemberData(nameof(Rules))]
    public void PR1_each_price_rule_has_the_spec_title_and_description_in_en_and_et(string slot, string en, string et, string enDescription, string etDescription)
    {
        // Labels table.
        var rule = Assert.Single(DemoCompany().Rules, r => r.Slot == slot);

        Assert.Equal((en, et), (rule.Title["en"], rule.Title["et"]));
        Assert.Equal((enDescription, etDescription), (rule.Description["en"], rule.Description["et"]));
    }

    // ==== PR2 =================================================================================================================

    private static JsonObject Schemas() => Obj(Obj(Contracts.Value.ToOpenApi()["components"])["schemas"]);

    private static string[] Members(string schema) =>
        [.. Obj(Obj(Schemas()[schema] ?? throw new Xunit.Sdk.XunitException($"No schema {schema}."))["properties"]).Select(p => p.Key).Order(StringComparer.Ordinal)];

    private static JsonObject UiRule(string slot) =>
        Arr(Metadata.Value["rules"]).Select(Obj).SingleOrDefault(r => Str(r["slot"]) == slot)
            ?? throw new Xunit.Sdk.XunitException($"No generated rule {slot}.");

    private static string ProviderName(JsonNode? provider) =>
        provider is JsonObject o ? Str(o["name"]) : Str(provider);

    [Fact]
    public void PR2_the_request_and_result_schemas_have_the_spec_members()
    {
        // [SCENARIO] PR2
        Assert.Equal(
            ["baseCurrency", "company", "currency", "customerId", "itemNo", "locationCode", "orderDate", "quantity", "requestedDate"],
            Members("sales.price-request"));
        Assert.Equal(["unitPrice"], Members("sales.price-result"));
        Assert.Equal(
            ["baseCurrency", "company", "currency", "expectedDate", "itemNo", "locationCode", "orderDate", "quantity", "stockUnitCost", "stockUnitCostInCurrency", "vendorId"],
            Members("purchase.price-request"));
        Assert.Equal(["unitPrice"], Members("purchase.price-result"));
    }

    [Theory]
    [MemberData(nameof(Rules))]
    public void PR2_the_ui_metadata_lists_each_rule_with_its_records_and_providers(string slot, string en, string et, string enDescription, string etDescription)
    {
        _ = (enDescription, etDescription);
        var rule = UiRule(slot);

        Assert.Equal("orders", Str(rule["module"]));
        Assert.Equal((en, et), (Str(Obj(rule["labels"])["en"]), Str(Obj(rule["labels"])["et"])));
        Assert.Equal((slot + "-request", slot + "-result"), (Str(rule["request"]), Str(rule["result"])));
        Assert.Equal(slot == PurchaseSlot ? [SourcingPrice] : [], Arr(rule["providers"]).Select(ProviderName).ToArray());
    }

    [Fact]
    public void PR2_the_reference_decision_rules_page_lists_both_price_rules()
    {
        // [SCENARIO] PR2: docs/system/reference/decision-rules.md, generated by tools/system-docs.py from the UI metadata.
        var page = File.ReadAllText(Path.Combine(ContractSnapshots.RepoRoot, "docs", "system", "reference", "decision-rules.md"));

        foreach (var slot in new[] { SalesSlot, PurchaseSlot })
        {
            Assert.Contains(slot + "-request", page, StringComparison.Ordinal);
            Assert.Contains(slot + "-result", page, StringComparison.Ordinal);
        }

        Assert.Contains(SourcingPrice, page, StringComparison.Ordinal);
    }

    private static JsonObject LineSchema(string command) =>
        Obj(Obj(Obj((Contracts.Value.FindCommand(command) ?? throw new Xunit.Sdk.XunitException($"No command {command}.")).ToolInputSchema()["properties"])["lines"])["items"]);

    [Theory]
    [InlineData("sales.create-order")]
    [InlineData("sales.change-order")]
    [InlineData("purchase.create-order")]
    [InlineData("purchase.change-order")]
    public void PR2_unitPrice_is_optional_and_priceRule_is_in_the_line_contract(string command)
    {
        // [SCENARIO] PR2: unitPrice leaves the required list of the sales lines (purchase lines never required it).
        var line = LineSchema(command);
        var required = line["required"] is JsonArray r ? Strings(r) : [];

        Assert.DoesNotContain("unitPrice", required);
        Assert.Contains("unitPrice", Obj(line["properties"]).Select(p => p.Key));
        Assert.Contains("priceRule", Obj(line["properties"]).Select(p => p.Key));
        Assert.DoesNotContain("priceRule", required);
    }

    private static JsonObject UiField(string command, string path)
    {
        var ui = Arr(Metadata.Value["commands"]).Select(Obj).SingleOrDefault(c => Str(c["name"]) == command)
            ?? throw new Xunit.Sdk.XunitException($"The metadata has no command {command}.");
        return Arr(ui["fields"]).Select(Obj).SingleOrDefault(f => Str(f["path"]) == path)
            ?? throw new Xunit.Sdk.XunitException($"{command} has no field {path}.");
    }

    [Theory]
    [InlineData("sales.create-order")]
    [InlineData("sales.change-order")]
    [InlineData("purchase.create-order")]
    [InlineData("purchase.change-order")]
    public void PR2_priceRule_is_hidden_in_the_ui_metadata_and_labelled(string command)
    {
        // [SCENARIO] PR2; Labels: priceRule "Price rule" / "Hinnareegel".
        var field = UiField(command, "lines[].priceRule");

        // A command field carries hidden as ui.hidden; hints is its help-text map.
        Assert.True(field["ui"] is JsonObject ui && ui["hidden"] is JsonValue v && v.GetValue<bool>(), $"{command} lines[].priceRule must be hidden: {field.ToJsonString()}");
        Assert.Equal(("Price rule", "Hinnareegel"), ((string?)field["labels"]?["en"], (string?)field["labels"]?["et"]));
    }

    [Theory]
    [InlineData("sales.create-order", "Left empty, the company's price rule sets it; without a rule the price is required.", "Tühjaks jättes määrab selle ettevõtte hinnareegel; reegli puudumisel on hind kohustuslik.")]
    [InlineData("sales.change-order", "Left empty, the company's price rule sets it; without a rule the price is required.", "Tühjaks jättes määrab selle ettevõtte hinnareegel; reegli puudumisel on hind kohustuslik.")]
    [InlineData("purchase.create-order", "Left empty, the company's price rule sets it; by default the unit cost on hand at the location.", "Tühjaks jättes määrab selle ettevõtte hinnareegel; vaikimisi lao keskmine ühikukulu.")]
    [InlineData("purchase.change-order", "Left empty, the company's price rule sets it; by default the unit cost on hand at the location.", "Tühjaks jättes määrab selle ettevõtte hinnareegel; vaikimisi lao keskmine ühikukulu.")]
    public void PR55_the_unit_price_field_is_optional_with_the_spec_hint(string command, string en, string et)
    {
        // [SCENARIO] PR55 (metadata half): the forms make Unit price optional, with the hints under Labels.
        var field = UiField(command, "lines[].unitPrice");

        Assert.False(field["required"] is JsonValue req && req.GetValue<bool>(), $"{command} lines[].unitPrice must be optional.");
        Assert.Equal((en, et), ((string?)field["hints"]?["en"], (string?)field["hints"]?["et"]));
    }

    // ==== PR57 (MCP) ==========================================================================================================

    [Theory]
    [InlineData("sales_create_order")]
    [InlineData("sales_change_order")]
    [InlineData("purchase_create_order")]
    [InlineData("purchase_change_order")]
    public void PR57_the_order_tools_say_leave_unitPrice_out_and_an_explicit_price_wins(string name)
    {
        // [SCENARIO] PR57: the sentence of Web and agents (Generated contracts), word for word.
        var tool = Arr(Contracts.Value.ToMcpTools()["tools"]).Select(Obj).SingleOrDefault(t => Str(t["name"]) == name)
            ?? throw new Xunit.Sdk.XunitException($"No MCP tool {name}.");

        Assert.Contains(
            "Leave `unitPrice` out to let the company's price rule set it; an explicit price always wins.",
            Str(tool["description"]),
            StringComparison.Ordinal);
    }
}
