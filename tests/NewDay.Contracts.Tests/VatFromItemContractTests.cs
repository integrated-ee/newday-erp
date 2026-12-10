using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec <c>docs/specs/vat-from-item.md</c> T29–T30: generated from the C# records (design rule 5), a line's tax
/// category is optional wherever a line has one, purchase lines may name a product posting group, parties carry an
/// optional VAT treatment with three country-neutral options, product groups an optional default category, the
/// treatment mapping is a setup command, and posted lines carry an optional, nullable source.
/// </summary>
public sealed class VatFromItemContractTests
{
    // As the server serves them: with the scope each command needs, from the scope catalog that authorizes it (#221).
    private static ContractSet Shipped() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()))
        .WithCommandScopes(global::NewDay.Host.Identity.ScopeCatalog.Default.ScopeFor);

    private static JsonObject Ui() => Shipped().ToUiMetadata();

    private static JsonObject Command(string name) =>
        Arr(Ui()["commands"]).Select(Obj).SingleOrDefault(c => Str(c["name"]) == name) ?? throw new Xunit.Sdk.XunitException($"No generated command {name}.");

    private static JsonObject Field(string command, string path) =>
        Arr(Command(command)["fields"]).Select(Obj).SingleOrDefault(f => Str(f["path"]) == path) ?? throw new Xunit.Sdk.XunitException($"{command} has no field {path}.");

    private static JsonObject EventSchema(string name) => Obj(Obj(Arr(Ui()["events"]).Select(Obj).Single(e => Str(e["name"]) == name))["schema"]);

    [Theory]
    [InlineData("sales.post-invoice")]
    [InlineData("sales.create-quote")]
    [InlineData("sales.update-quote")]
    [InlineData("purchase.post-invoice")]
    public void T29_a_lines_tax_category_is_optional_and_still_a_tax_category_reference(string command)
    {
        // [SCENARIO] T29: left out, the product group's default applies (decision 2); given, it must be a category.
        var field = Field(command, "lines[].taxCategory");

        Assert.False(Bool(field["required"]), $"{command}: lines[].taxCategory must be optional.");
        Assert.Equal("tax-category", Str(field["reference"]));
        Assert.DoesNotContain("taxCategory", Strings(Obj(Obj(Shipped().FindCommand(command)!.ToolInputSchema()["properties"])["lines"])["items"]!["required"] ?? new JsonArray()));
    }

    [Fact]
    public void T29_a_purchase_line_may_name_a_product_posting_group()
    {
        var field = Field("purchase.post-invoice", "lines[].productGroup");

        Assert.False(Bool(field["required"]));
        Assert.Equal("product-posting-group", Str(field["reference"]));
        Assert.False(string.IsNullOrWhiteSpace(Str(Obj(field["labels"])["et"])));
    }

    [Theory]
    [InlineData("customer.create", true)]
    [InlineData("customer.update", false)]
    [InlineData("vendor.create", true)]
    [InlineData("vendor.update", false)]
    public void T29_parties_have_a_vat_treatment_with_three_country_neutral_options_required_on_create(string command, bool required)
    {
        // [SCENARIO] T29 (amended 30 Nov, #194 item 59.1): an API caller creating a party must state the treatment;
        // on update, left out keeps it.
        var field = Field(command, "vatTreatment");

        Assert.Equal(required, Bool(field["required"]));
        Assert.Equal(required, Strings(Shipped().FindCommand(command)!.ToolInputSchema()["required"] ?? new JsonArray()).Contains("vatTreatment"));
        Assert.Equal(new[] { "domestic", "eu", "non-eu" }, Strings(field["options"]));
        Assert.Equal("VAT treatment", Str(Obj(field["labels"])["en"]));
        Assert.False(string.IsNullOrWhiteSpace(Str(Obj(field["labels"])["et"])));
    }

    [Theory]
    [InlineData("posting.create-product-group")]
    [InlineData("posting.update-product-group")]
    public void T29_product_groups_have_an_optional_default_tax_category(string command)
    {
        var field = Field(command, "defaultTaxCategory");

        Assert.False(Bool(field["required"]));
        Assert.Equal("tax-category", Str(field["reference"]));
    }

    [Fact]
    public void T29_the_treatment_mapping_is_a_setup_command()
    {
        // [SCENARIO] T29/T3: setup data only setup.admin changes; rows of direction, category, effective category and group.
        var command = Command("tax.set-treatment-mapping");

        Assert.Contains("setup.admin", Strings(command["scopes"]));
        Assert.Equal(new[] { "domestic", "eu", "non-eu" }, Strings(Field("tax.set-treatment-mapping", "treatment")["options"]));
        Assert.True(Bool(Field("tax.set-treatment-mapping", "rows[].effectiveCategory")["required"]));
        Assert.False(Bool(Field("tax.set-treatment-mapping", "rows[].productGroup")["required"]));
    }

    [Theory]
    [InlineData("sales.invoice-posted")]
    [InlineData("sales.credit-memo-posted")]
    [InlineData("purchase.invoice-posted")]
    [InlineData("purchase.credit-memo-posted")]
    [InlineData("sales.quote-created")]
    public void T29_posted_lines_have_an_optional_nullable_tax_default(string eventName)
    {
        // [SCENARIO] T29/T17: optional, so events stored before this change stay valid; null means "set on the line".
        var line = Obj(Obj(Obj(EventSchema(eventName)["properties"])["lines"])["items"]);

        Assert.DoesNotContain("taxDefault", Strings(line["required"]));
        var taxDefault = Obj(Obj(line["properties"])["taxDefault"]);
        Assert.Contains("null", Types(taxDefault["type"]));
        Assert.Equal(new[] { "defaultCategory", "productGroup", "treatment" }, Keys(taxDefault["properties"]));
    }

    private static JsonElement View(string id) =>
        ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()).Views
            .Select(v => JsonElement.Parse(v))
            .SingleOrDefault(v => v.GetProperty("id").GetString() == id) is { ValueKind: JsonValueKind.Object } view
            ? view
            : throw new Xunit.Sdk.XunitException($"No shipped view {id}.");

    [Theory]
    [InlineData("customer.create")]
    [InlineData("vendor.create")]
    public void T30_the_create_forms_preselect_domestic(string viewId)
    {
        // [SCENARIO] T30 (amended 30 Nov, #194 item 59.1): the contract requires the treatment, the person's form
        // starts at the common case; a person can change it before saving.
        var view = View(viewId);

        Assert.True(view.TryGetProperty("defaults", out var defaults), $"The {viewId} view must declare defaults.");
        Assert.Equal("domestic", defaults.GetProperty("vatTreatment").GetString());
    }

    [Theory]
    [InlineData("customer.update")]
    [InlineData("vendor.update")]
    public void T30_the_update_forms_do_not_preselect_a_treatment(string viewId)
    {
        // [SCENARIO] T30: on update an empty treatment keeps the party's; a preselected one would overwrite it.
        var view = View(viewId);

        Assert.False(view.TryGetProperty("defaults", out var defaults) && defaults.TryGetProperty("vatTreatment", out _), $"The {viewId} view must not default vatTreatment.");
    }

    [Fact]
    public void T40_the_quote_records_lines_show_the_effective_category_and_carry_the_named_one_hidden()
    {
        // [SCENARIO] T40 (#194 item 59.6): `taxCategory` is what the line named (optional, hidden; the invoice prefill
        // copies it by name), `effectiveTaxCategory` is what the line got, shown as the tax category.
        var record = Arr(Ui()["records"]).Select(Obj).Single(r => Str(r["entity"]) == "sales-quote");
        var lineFields = Arr(Obj(Arr(record["fields"]).Select(Obj).Single(f => Str(f["name"]) == "lines"))["fields"]).Select(Obj).ToArray();

        var named = lineFields.Single(f => Str(f["name"]) == "taxCategory");
        Assert.False(Bool(named["required"]));
        Assert.True(Bool(Obj(named["hints"])["hidden"]));

        var effective = lineFields.SingleOrDefault(f => Str(f["name"]) == "effectiveTaxCategory");
        Assert.NotNull(effective);
        Assert.Equal(("Tax category", "Maksukategooria"), (Str(Obj(effective["label"])["en"]), Str(Obj(effective["label"])["et"])));
        Assert.False(effective["hints"] is JsonObject hints && hints["hidden"] is not null && Bool(hints["hidden"]));
    }

    [Theory]
    [InlineData("customer")]
    [InlineData("vendor")]
    public void T30_the_customer_and_vendor_records_show_the_vat_treatment(string entity)
    {
        var record = Arr(Ui()["records"]).Select(Obj).Single(r => Str(r["entity"]) == entity);

        var field = Arr(record["fields"]).Select(Obj).SingleOrDefault(f => Str(f["name"]) == "vatTreatment");
        Assert.NotNull(field);
        Assert.False(string.IsNullOrWhiteSpace(Str(Obj(field["label"])["et"])));
    }
}
