using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// Spec <c>docs/specs/vat-from-item.md</c> as amended on 30 Nov 2026 (#194 item 59) with the Estonian pack's real
/// categories: treatment mapping rows are validated (T41, decision 13: no self-assessed reverse charge on a sales row,
/// a deductible account on a purchase row), product group defaults are plain categories (T42, decision 14), and the
/// demo company's parties are seeded with their treatments, Cloudware as EU (T43, item 59.2).
/// </summary>
public sealed class EstonianVatSetupValidationTests
{
    private static readonly CompanyId Company = TestContexts.Default.Company;

    // Codes and rules the amended spec names; no constants exist for them yet.
    private const string MappingCategoryInvalid = "tax.mapping-category-invalid";
    private const string DefaultCategoryInvalid = "posting.default-category-invalid";

    private static Guid Id() => Guid.NewGuid();

    private static StreamId EuMapping => FinanceStreams.TaxTreatmentMapping(Company, PartyVatTreatment.Eu);

    private static SetTaxTreatmentMapping EuMappingOf(params TaxTreatmentMappingRow[] rows) => new(Id(), PartyVatTreatment.Eu, rows);

    // --- T41: mapping rows ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData(EstonianTaxCategories.ReverseChargePurchase)]
    [InlineData(EstonianTaxCategories.ReverseChargeEuGoods)]
    public void T41_a_sales_row_may_not_map_to_a_self_assessed_reverse_charge_category(string effective)
    {
        // [SCENARIO] T41, decision 13: a sales line would self-assess VAT on the seller's own sale.
        var result = EstonianPackTests.WithPack()
            .When(EuMappingOf(new TaxTreatmentMappingRow(TaxDirection.Sales, EstonianTaxCategories.Standard, effective, EstonianPostingGroups.Services)))
            .ThenRefused(MappingCategoryInvalid, "rows[0].effectiveCategory");

        Assert.Equal("sales-no-self-assessed-reverse-charge", Assert.Single(result.Executed.Errors, e => e.Code == MappingCategoryInvalid).Rule);
        var kept = result.Kernel.State<TaxTreatmentMappingState>(EuMapping)!;
        Assert.Equal((12, 2L), (kept.Rows.Count, kept.Version)); // the pack's eu mapping: version 2 with v22's PRODUCTS rows (this kernel has inventory, #599)
    }

    [Fact]
    public void T41_a_sales_row_to_eu_services_is_valid_because_the_buyer_self_assesses()
    {
        // [SCENARIO] T41: EU-SERVICES is a reverse-charge category too, but without a reverse-charge payable account;
        // a literal "no reverse charge on sales" would refuse the pack's own rows.
        var result = EstonianPackTests.WithPack()
            .When(EuMappingOf(
                new TaxTreatmentMappingRow(TaxDirection.Sales, EstonianTaxCategories.Standard, EstonianTaxCategories.EuServices, EstonianPostingGroups.Services),
                new TaxTreatmentMappingRow(TaxDirection.Purchase, EstonianTaxCategories.Standard, EstonianTaxCategories.ReverseChargeEuGoods, EstonianPostingGroups.Goods)));

        Assert.True(result.Executed.Committed, KernelJson.Canonical(result.Executed.Errors));
        Assert.Equal(2, result.Kernel.State<TaxTreatmentMappingState>(EuMapping)!.Rows.Count);
    }

    [Theory]
    [InlineData(EstonianTaxCategories.EuGoods)]
    [InlineData(EstonianTaxCategories.Export)]
    [InlineData(EstonianTaxCategories.OutsideScope)]
    public void T41_a_purchase_row_needs_an_effective_category_with_a_deductible_account(string effective)
    {
        // [SCENARIO] T41, decision 13: the purchase line could not book its input VAT anywhere.
        var result = EstonianPackTests.WithPack()
            .When(EuMappingOf(
                new TaxTreatmentMappingRow(TaxDirection.Sales, EstonianTaxCategories.Standard, EstonianTaxCategories.EuServices, EstonianPostingGroups.Services),
                new TaxTreatmentMappingRow(TaxDirection.Purchase, EstonianTaxCategories.Standard, effective, EstonianPostingGroups.Goods)))
            .ThenRefused(MappingCategoryInvalid, "rows[1].effectiveCategory");

        Assert.Equal("purchase-needs-deductible-account", Assert.Single(result.Executed.Errors, e => e.Code == MappingCategoryInvalid).Rule);
        Assert.DoesNotContain(result.Executed.Errors, e => e.Field == "rows[0].effectiveCategory");
    }

    // --- T45: exempt to exempt on purchase rows (decision 13 as amended 1 Dec, #194 item 84) ----------------------

    private static readonly TaxTreatmentMappingRow ServicesReverseCharge =
        new(TaxDirection.Purchase, EstonianTaxCategories.Standard, EstonianTaxCategories.ReverseChargePurchase, EstonianPostingGroups.Services);

    private static readonly TaxTreatmentMappingRow ExemptToExempt =
        new(TaxDirection.Purchase, EstonianTaxCategories.Exempt, EstonianTaxCategories.Exempt);

    [Theory]
    [InlineData(PartyVatTreatment.Eu)]
    [InlineData(PartyVatTreatment.NonEu)]
    public void T45_a_purchase_row_exempt_to_exempt_is_valid_for_eu_and_non_eu_vendors(PartyVatTreatment treatment)
    {
        // [SCENARIO] T45 (#194 item 84): an exempt service bought abroad (KMS §16: insurance, financial services; Stripe,
        // bank and insurance fees) stays exempt; the pack's EXEMPT has no tax accounts and needs none.
        TaxTreatmentMappingRow[] rows = [ServicesReverseCharge, ExemptToExempt];

        var result = EstonianPackTests.WithPack().When(new SetTaxTreatmentMapping(Id(), treatment, rows));

        Assert.True(result.Executed.Committed, KernelJson.Canonical(result.Executed.Errors));
        var state = result.Kernel.State<TaxTreatmentMappingState>(FinanceStreams.TaxTreatmentMapping(Company, treatment))!;
        Assert.Equal(3L, state.Version); // after the pack's version 1 and v22's version 2 (this kernel has inventory, #599)
        Assert.Equal(rows, state.Rows);
    }

    [Fact]
    public void T45_a_purchase_row_exempt_to_exempt_for_one_product_group_is_valid_too()
    {
        var result = EstonianPackTests.WithPack()
            .GivenExecuted(new CreateProductPostingGroup(Id(), "FINANCE", "Finantsteenused", EstonianTaxCategories.Exempt))
            .When(EuMappingOf(ServicesReverseCharge, ExemptToExempt with { ProductGroup = "FINANCE" }));

        Assert.True(result.Executed.Committed, KernelJson.Canonical(result.Executed.Errors));
    }

    [Theory]
    [InlineData(PartyVatTreatment.Eu, EstonianTaxCategories.Zero, EstonianTaxCategories.Zero)]
    [InlineData(PartyVatTreatment.NonEu, EstonianTaxCategories.Zero, EstonianTaxCategories.Zero)]
    [InlineData(PartyVatTreatment.Eu, EstonianTaxCategories.Standard, EstonianTaxCategories.Exempt)]
    [InlineData(PartyVatTreatment.NonEu, EstonianTaxCategories.Standard, EstonianTaxCategories.Exempt)]
    public void T45_zero_to_zero_and_standard_to_exempt_purchase_rows_stay_refused(PartyVatTreatment treatment, string category, string effective)
    {
        // [SCENARIO] T45: ZERO -> ZERO stays refused (#194 item 84); STANDARD -> EXEMPT would drop the reverse charge on a
        // taxable service bought abroad (open question 16). The pack's mapping is kept.
        var result = EstonianPackTests.WithPack()
            .When(new SetTaxTreatmentMapping(Id(), treatment, [ServicesReverseCharge, new TaxTreatmentMappingRow(TaxDirection.Purchase, category, effective)]))
            .ThenRefused(MappingCategoryInvalid, "rows[1].effectiveCategory");

        Assert.Equal("purchase-needs-deductible-account", Assert.Single(result.Executed.Errors, e => e.Code == MappingCategoryInvalid).Rule);
        Assert.Equal(2L, result.Kernel.State<TaxTreatmentMappingState>(FinanceStreams.TaxTreatmentMapping(Company, treatment))!.Version); // the pack's version 2 (v22 with inventory, #599)
    }

    [Fact]
    public void T45_a_sales_row_exempt_to_exempt_stays_valid()
    {
        // [SCENARIO] T45: sales rows have no account rule beyond "no self-assessed reverse charge".
        var result = EstonianPackTests.WithPack().When(EuMappingOf(
            new TaxTreatmentMappingRow(TaxDirection.Sales, EstonianTaxCategories.Exempt, EstonianTaxCategories.Exempt)));

        Assert.True(result.Executed.Committed, KernelJson.Canonical(result.Executed.Errors));
    }

    [Fact]
    public void T41_the_packs_own_mappings_pass_the_validation()
    {
        // [SCENARIO] T41/T26: the pack applies (its mapping steps run tax.set-treatment-mapping) with both mappings.
        var applied = EstonianPackTests.Estonian().GivenExecuted(EstonianPackTests.NewCompany()).When(EstonianPackTests.ApplyPack());
        Assert.True(applied.Executed.Committed, KernelJson.Canonical(applied.Executed.Errors));
        var kernel = applied.Kernel;

        // With inventory (this kernel) the v22 steps add the PRODUCTS rows: 8 → 12 and 7 → 10 (#599).
        Assert.Equal(12, kernel.State<TaxTreatmentMappingState>(EuMapping)!.Rows.Count);
        Assert.Equal(10, kernel.State<TaxTreatmentMappingState>(FinanceStreams.TaxTreatmentMapping(Company, PartyVatTreatment.NonEu))!.Rows.Count);
    }

    // --- T42: product group defaults -----------------------------------------------------------------------------

    [Theory]
    [InlineData(EstonianTaxCategories.ReverseChargePurchase)]
    [InlineData(EstonianTaxCategories.EuServices)]
    [InlineData(EstonianTaxCategories.OutsideScope)]
    public void T42_a_product_group_default_may_not_depend_on_the_party(string category)
    {
        // [SCENARIO] T42, decision 14: reverse charge and outside the scope are the mapping's to decide.
        var created = EstonianPackTests.WithPack()
            .When(new CreateProductPostingGroup(Id(), "CONSULTING", "Konsultatsioon", category))
            .ThenRefused(DefaultCategoryInvalid, "defaultTaxCategory");
        Assert.Equal("normal-zero-or-exempt", Assert.Single(created.Executed.Errors, e => e.Code == DefaultCategoryInvalid).Rule);
        Assert.Null(created.Kernel.State<ProductPostingGroupState>(FinanceStreams.ProductPostingGroup(Company, "CONSULTING")));

        var updated = EstonianPackTests.WithPack()
            .When(new UpdateProductPostingGroup(Id(), EstonianPostingGroups.Services, DefaultTaxCategory: Optional.Of(category)))
            .ThenRefused(DefaultCategoryInvalid, "defaultTaxCategory");
        Assert.Equal(EstonianTaxCategories.Standard, updated.Kernel.State<ProductPostingGroupState>(FinanceStreams.ProductPostingGroup(Company, EstonianPostingGroups.Services))!.DefaultTaxCategory);
    }

    [Theory]
    [InlineData(EstonianTaxCategories.Standard)]
    [InlineData(EstonianTaxCategories.Zero)]
    [InlineData(EstonianTaxCategories.Exempt)]
    public void T42_normal_zero_rated_and_exempt_categories_are_valid_defaults(string category)
    {
        var result = EstonianPackTests.WithPack().When(new CreateProductPostingGroup(Id(), "CONSULTING", "Konsultatsioon", category));

        Assert.True(result.Executed.Committed, KernelJson.Canonical(result.Executed.Errors));
        Assert.Equal(category, result.Kernel.State<ProductPostingGroupState>(FinanceStreams.ProductPostingGroup(Company, "CONSULTING"))!.DefaultTaxCategory);
    }

    // --- T43: the demo company's parties -------------------------------------------------------------------------

    [Fact]
    public void T43_a_new_demo_companys_customers_and_vendors_are_seeded_with_their_treatments_and_cloudware_is_eu()
    {
        // [SCENARIO] T43 (#194 item 59.2): seeded without one, every demo party would be refused on its first
        // defaulted line (decision 11); Cloudware, an Irish software vendor, is the demo's reverse-charge case.
        var context = TestContexts.Default;
        var kernel = new InMemoryKernel(new FinanceModule(), new SalesModule(), new PurchasingModule(), new EuLocalizationModule(), new EstonianLocalizationModule());
        Assert.True(kernel.Execute(context, EstonianDemoCompany.Plan(Company.Value, 2026)).Committed);
        var data = kernel.Execute(context, EstonianDemoCompany.DemoDataPlan(Company.Value));
        var vendors = kernel.Execute(context, EstonianDemoCompany.DemoVendorsPlan(Company.Value));
        Assert.True(data.Committed && vendors.Committed, KernelJson.Canonical(data.Errors.Concat(vendors.Errors)));

        foreach (var customer in EstonianDemoCompany.Customers(Company.Value))
        {
            PartyVatTreatment? treatment = kernel.State<CustomerState>(SalesStreams.Customer(Company, customer.Id))!.VatTreatment;
            Assert.Equal(PartyVatTreatment.Domestic, treatment);
        }

        foreach (var vendor in EstonianDemoCompany.Vendors(Company.Value))
        {
            PartyVatTreatment? treatment = kernel.State<VendorState>(PurchaseStreams.Vendor(Company, vendor.Id))!.VatTreatment;
            Assert.Equal(vendor.Name == "Cloudware Ltd" ? PartyVatTreatment.Eu : PartyVatTreatment.Domestic, treatment);
        }

        // Cloudware's services default to the reverse-charged purchase (T21) straight away.
        var cloudware = EstonianDemoCompany.Vendors(Company.Value).Single(v => v.Name == "Cloudware Ltd");
        var posted = kernel.Execute(context, CommandPlan.Of(new PostPurchaseInvoice(
            Id(), cloudware.Id, "CW-1", new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 5),
            [new PurchaseLine("Pilveteenus", 1m, 200.00m, "4100", TaxCategory: null, ProductGroup: EstonianPostingGroups.Services)])));
        Assert.True(posted.Committed, KernelJson.Canonical(posted.Errors));
        Assert.Equal(EstonianTaxCategories.ReverseChargePurchase, Assert.Single(posted.Events.Select(e => e.Event).OfType<PurchaseInvoicePosted>()).Lines.Single().TaxCategory);
    }
}
