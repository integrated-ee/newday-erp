using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// Spec purchases P1, P4, P59 and the Estonian half of P21/P27: what the Estonian pack brings for purchases - vendor
/// posting groups on 2100, the purchase number series PI and PC, and the purchase VAT categories it already had (input
/// VAT 1310, self-assessed VAT 2411) - as a new pack version, so companies on an older version get exactly what is
/// new; and the demo vendors of local development.
/// </summary>
public sealed class EstonianPurchasePackTests
{
    private static readonly CompanyId Company = TestContexts.Default.Company;

    private static readonly string[] Groups = [EstonianPostingGroups.Domestic, EstonianPostingGroups.EuropeanUnion, EstonianPostingGroups.Foreign];

    private static bool IsPurchaseStep(SetupStep step) =>
        step.Key.StartsWith("vendor-posting-group:", StringComparison.Ordinal)
        || step.Key is "number-series:" + EstonianNumberSeries.PurchaseInvoice or "number-series:" + EstonianNumberSeries.PurchaseCreditMemo;

    private static ScenarioResult Applied() => EstonianPackTests.Estonian().GivenExecuted(EstonianPackTests.NewCompany()).When(EstonianPackTests.ApplyPack());

    // --- P1 ----------------------------------------------------------------------------------------

    [Fact]
    public void P1_the_pack_that_adds_purchases_is_version_4_or_later()
    {
        // [SCENARIO] New pack records are a new pack version, or companies on version 3 could never receive them.
        Assert.InRange(EstonianSetup.Version, 4, int.MaxValue);
        Assert.Equal(EstonianSetup.Version, EstonianSetup.Pack.Version);
    }

    [Theory]
    [InlineData(EstonianPostingGroups.Domestic)]
    [InlineData(EstonianPostingGroups.EuropeanUnion)]
    [InlineData(EstonianPostingGroups.Foreign)]
    public void P1_every_vendor_posting_group_collects_payables_on_2100_with_an_Estonian_description(string code)
    {
        var applied = Applied();
        var group = applied.Kernel.State<VendorPostingGroupState>(FinanceStreams.VendorPostingGroup(Company, code));
        var customers = applied.Kernel.State<CustomerPostingGroupState>(FinanceStreams.CustomerPostingGroup(Company, code));

        Assert.NotNull(group);
        Assert.Equal(EstonianAccounts.Payables, group.PayablesAccount);
        Assert.False(string.IsNullOrWhiteSpace(group.Description));
        Assert.NotEqual(customers?.Description, group.Description); // vendors are not described as customers ("kliendid")
        Assert.Equal(1L, group.Version);
    }

    [Theory]
    [InlineData(EstonianNumberSeries.PurchaseInvoice, "PI-")]
    [InlineData(EstonianNumberSeries.PurchaseCreditMemo, "PC-")]
    public void P1_the_pack_defines_the_purchase_document_number_series(string code, string prefix)
    {
        var series = Applied().Kernel.State<NumberSeriesState>(NumberSeries.Definition(Company, code));

        Assert.NotNull(series);
        Assert.Equal(prefix, series.Prefix);
        Assert.Equal(0, series.Width);
    }

    [Fact]
    public void P1_the_pack_series_are_the_ones_the_purchasing_module_draws_from() =>
        Assert.Equal(
            (PurchaseNumberSeries.Invoice, PurchaseNumberSeries.CreditMemo),
            (EstonianNumberSeries.PurchaseInvoice, EstonianNumberSeries.PurchaseCreditMemo));

    [Fact]
    public void P1_the_pack_has_exactly_three_vendor_posting_groups_and_two_purchase_series()
    {
        var keys = EstonianSetup.Pack.Steps.Where(IsPurchaseStep).Select(s => s.Key).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(
            new[] { "number-series:PC", "number-series:PI", "vendor-posting-group:DOMESTIC", "vendor-posting-group:EU", "vendor-posting-group:FOREIGN" },
            keys);
    }

    [Fact]
    public void P1_the_purchase_VAT_categories_deduct_on_1310_and_self_assess_on_2411()
    {
        // [SCENARIO] P21, P27, P28: the categories purchases use. STANDARD deducts on 1310; the two reverse-charge
        // categories deduct on 1310 and self-assess on 2411, at the standard rate.
        var applied = Applied();
        TaxCategoryState Category(string code) => applied.Kernel.State<TaxCategoryState>(FinanceStreams.TaxCategory(Company, code))!;

        Assert.Equal(EstonianAccounts.VatDeductible, Category(EstonianTaxCategories.Standard).DeductibleAccount);
        foreach (var code in new[] { EstonianTaxCategories.ReverseChargePurchase, EstonianTaxCategories.ReverseChargeEuGoods })
        {
            var category = Category(code);
            Assert.Equal(TaxTreatment.ReverseCharge, category.Treatment);
            Assert.Equal(EstonianAccounts.VatDeductible, category.DeductibleAccount);
            Assert.Equal(EstonianAccounts.ReverseChargeVatPayable, category.ReverseChargePayableAccount);
            Assert.Equal(24m, category.RateOn(new DateOnly(2026, 11, 5))!.Percent);
        }

        Assert.Equal(new TaxPointRule(TaxPointBasis.DayOfFollowingMonthOrDocumentDate, 15), Category(EstonianTaxCategories.ReverseChargeEuGoods).TaxPoint);
    }

    [Theory]
    [InlineData("4000")]
    [InlineData("4100")]
    [InlineData(EstonianAccounts.VatDeductible)]
    public void P1_the_expense_and_input_VAT_accounts_allow_direct_posting_and_payables_does_not(string account)
    {
        var applied = Applied();

        Assert.True(applied.Kernel.State<AccountState>(FinanceStreams.Account(Company, account))!.DirectPosting);
        Assert.False(applied.Kernel.State<AccountState>(FinanceStreams.Account(Company, EstonianAccounts.Payables))!.DirectPosting);
    }

    [Fact]
    public void P1_the_whole_pack_still_fits_in_one_plan_with_an_in_company_company_create()
    {
        // ADR 0005 item 9: a plan is at most CommandPlan.DefaultMaxSteps steps (250 since ADR 0032); company.create in its own context takes 13 (with the periods).
        // ADR 0027 item 6 (spec bank-web, #370): countrypack.apply counts only the steps that would run, so a new
        // company's missing steps plus the apply must fit, not the whole pack.
        var missing = EstonianPackTests.Estonian().GivenExecuted(EstonianPackTests.NewCompany()).When(EstonianPackTests.ApplyPack()).Simulated.Steps.Count - 1;
        Assert.InRange(missing + 1, 2, CommandPlan.DefaultMaxSteps);
        var result = EstonianPackTests.Estonian().When(EstonianPackTests.NewCompany(), EstonianPackTests.ApplyPack());
        Assert.True(result.Executed.Committed, KernelJson.Canonical(result.Executed.Errors));
    }

    // --- P4 ----------------------------------------------------------------------------------------

    [Fact]
    public void P4_a_company_on_version_3_gets_exactly_the_vendor_posting_groups_and_purchase_series()
    {
        // [SCENARIO] P4: setup packs add only what is new. A company that applied version 3 (no vendor groups, no PI or
        // PC) applies the current pack and gets the three vendor groups and the two series, and nothing else runs again.
        var version3 = new SetupPack(EstonianLocalizationModule.PackCode, 3, "EE", [.. EstonianSetup.Pack.Steps.Where(s => !IsPurchaseStep(s))]);
        var onVersion3 = Scenario.For(new FinanceModule(), new EuLocalizationModule(), new PackModule(version3))
            .GivenExecuted(EstonianPackTests.NewCompany())
            .When(EstonianPackTests.ApplyPack());
        Assert.True(onVersion3.Executed.Committed, "Test setup: version 3 must apply; got " + KernelJson.Canonical(onVersion3.Executed.Errors));
        Assert.Null(onVersion3.Kernel.State<VendorPostingGroupState>(FinanceStreams.VendorPostingGroup(Company, EstonianPostingGroups.Domestic)));

        var upgrade = Scenario.For(new FinanceModule(), new EuLocalizationModule(), new EstonianLocalizationModule());
        foreach (var recorded in onVersion3.Kernel.Log)
        {
            upgrade.Given(recorded.Stream, recorded.Event);
        }

        var pack = EstonianSetup.Pack;
        var result = upgrade.When(EstonianPackTests.ApplyPack());

        var expected = pack.Steps
            .Where(IsPurchaseStep)
            .Select(s => s.Create(SetupPacks.StepCommandId(TestContexts.Default.Tenant, Company, pack.Code, pack.Version, s.Key)))
            .ToArray();
        Assert.Equal(5, expected.Length);
        Assert.Equal(KernelJson.Canonical(expected), KernelJson.Canonical(result.Simulated.Steps.Skip(1).Select(s => s.Command).ToArray()));
        result.ThenState(FinanceStreams.SetupPack(Company, EstonianLocalizationModule.PackCode), new AppliedSetupPackState(EstonianLocalizationModule.PackCode, pack.Version));
        foreach (var code in Groups)
        {
            Assert.Equal(EstonianAccounts.Payables, result.Kernel.State<VendorPostingGroupState>(FinanceStreams.VendorPostingGroup(Company, code))?.PayablesAccount);
        }
    }

    // --- P60: the dev seed brings an older demo company up to the current pack ---------------------

    /// <summary>A demo company seeded before purchases: the demo plan run with the pack at version 3.</summary>
    private static Scenario DemoCompanyOnVersion3()
    {
        var version3 = new SetupPack(EstonianLocalizationModule.PackCode, 3, "EE", [.. EstonianSetup.Pack.Steps.Where(s => !IsPurchaseStep(s))]);
        var seeded = Scenario.For(new FinanceModule(), new EuLocalizationModule(), new PackModule(version3))
            .When(EstonianDemoCompany.Plan(Company.Value, 2026));
        Assert.True(seeded.Executed.Committed, "Test setup: the demo company must seed on version 3; got " + KernelJson.Canonical(seeded.Executed.Errors));

        var current = Scenario.For(new FinanceModule(), new PurchasingModule(), new EuLocalizationModule(), new EstonianLocalizationModule());
        foreach (var recorded in seeded.Kernel.Log)
        {
            current.Given(recorded.Stream, recorded.Event);
        }

        return current;
    }

    [Fact]
    public void P60_the_current_pack_plan_upgrades_a_demo_company_seeded_on_version_3_with_only_the_purchase_records()
    {
        // [SCENARIO] P60: a dev database whose demo company has pack version 3. On server start the seed runs the
        // current pack plan: the three vendor groups and the two series are added, nothing else runs again, and
        // purchase invoices can be posted on dev.
        var pack = EstonianSetup.Pack;
        var result = DemoCompanyOnVersion3().When(EstonianDemoCompany.CurrentPackPlan(Company.Value));

        Assert.True(result.Executed.Committed, KernelJson.Canonical(result.Executed.Errors));
        var apply = Assert.IsType<ApplyCountryPack>(Assert.Single(result.Executed.Steps, s => s.Command is ApplyCountryPack).Command);
        Assert.Equal(EstonianLocalizationModule.PackCode, apply.PackCode);
        var expected = pack.Steps
            .Where(IsPurchaseStep)
            .Select(s => s.Create(SetupPacks.StepCommandId(TestContexts.Default.Tenant, Company, pack.Code, pack.Version, s.Key)))
            .ToArray();
        Assert.Equal(KernelJson.Canonical(expected), KernelJson.Canonical(result.Executed.Steps.Where(s => s.Command is not ApplyCountryPack).Select(s => s.Command).ToArray()));
        result.ThenState(FinanceStreams.SetupPack(Company, EstonianLocalizationModule.PackCode), new AppliedSetupPackState(EstonianLocalizationModule.PackCode, pack.Version));
        Assert.Equal("PI-", result.Kernel.State<NumberSeriesState>(NumberSeries.Definition(Company, PurchaseNumberSeries.Invoice))?.Prefix);
        Assert.Equal(EstonianAccounts.Payables, result.Kernel.State<VendorPostingGroupState>(FinanceStreams.VendorPostingGroup(Company, EstonianPostingGroups.Domestic))?.PayablesAccount);
    }

    [Fact]
    public void P60_running_the_current_pack_plan_again_on_a_later_start_is_a_duplicate_that_writes_nothing()
    {
        var result = DemoCompanyOnVersion3().When(EstonianDemoCompany.CurrentPackPlan(Company.Value));
        Assert.True(result.Executed.Committed, "Test setup: the upgrade must commit; got " + KernelJson.Canonical(result.Executed.Errors));
        var log = result.Kernel.Log.Count;

        var again = result.Kernel.Execute(TestContexts.Default, EstonianDemoCompany.CurrentPackPlan(Company.Value));

        Assert.True(again.Duplicate, "A restart must not apply the pack a second time.");
        Assert.Equal(log, result.Kernel.Log.Count);
    }

    [Fact]
    public void P60_a_demo_company_seeded_on_the_current_pack_refuses_the_plan_as_already_applied_and_nothing_changes()
    {
        // [SCENARIO] A fresh dev database: the demo plan already applied the current pack, so the upgrade has nothing
        // to do. It is refused with countrypack.already-applied (which the seed takes as "up to date"), never re-run.
        var kernel = new InMemoryKernel(new FinanceModule(), new PurchasingModule(), new EuLocalizationModule(), new EstonianLocalizationModule());
        Assert.True(kernel.Execute(TestContexts.Default, EstonianDemoCompany.Plan(Company.Value, 2026)).Committed);
        var log = kernel.Log.Count;

        var result = kernel.Execute(TestContexts.Default, EstonianDemoCompany.CurrentPackPlan(Company.Value));

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == FinanceErrors.SetupPackAlreadyApplied);
        Assert.Equal(log, kernel.Log.Count);
    }

    [Fact]
    public void P60_the_current_pack_plan_id_is_fixed_per_company()
    {
        var plan = EstonianDemoCompany.CurrentPackPlan(Company.Value);
        var other = EstonianDemoCompany.CurrentPackPlan(new Guid("00000000-0000-0000-0000-0000000000c2"));

        Assert.Equal(plan.PlanId, EstonianDemoCompany.CurrentPackPlan(Company.Value).PlanId);
        Assert.NotEqual(plan.PlanId, other.PlanId);
        Assert.NotEqual(plan.PlanId, EstonianDemoCompany.Plan(Company.Value, 2026).PlanId);
        Assert.Equal(EstonianLocalizationModule.PackCode, Assert.IsType<ApplyCountryPack>(Assert.Single(plan.Commands)).PackCode);
    }

    // --- P59: demo vendors -------------------------------------------------------------------------

    [Fact]
    public void P59_the_demo_vendors_are_a_domestic_supplier_and_an_EU_software_vendor_with_fixed_ids_per_company()
    {
        var company = Company.Value;
        var vendors = EstonianDemoCompany.Vendors(company);

        Assert.Equal(2, vendors.Count);
        Assert.Equal(2, vendors.Select(v => v.Id).Distinct().Count());
        Assert.All(vendors, v =>
        {
            Assert.NotEqual(Guid.Empty, v.Id);
            Assert.False(string.IsNullOrWhiteSpace(v.Name));
            Assert.False(string.IsNullOrWhiteSpace(v.VatNumber));
            Assert.False(string.IsNullOrWhiteSpace(v.Address));
            Assert.InRange(v.PaymentTermsDays, 1, 999);
        });
        Assert.Single(vendors, v => v.PostingGroup == EstonianPostingGroups.Domestic && v.RegistrationNumber is { Length: 8 });
        Assert.Single(vendors, v => v.PostingGroup == EstonianPostingGroups.EuropeanUnion);
        Assert.Equal(vendors.Select(v => v.Id), EstonianDemoCompany.Vendors(company).Select(v => v.Id));
        Assert.DoesNotContain(EstonianDemoCompany.Vendors(new Guid("00000000-0000-0000-0000-0000000000c2")).Select(v => v.Id), id => vendors.Any(v => v.Id == id));
        Assert.DoesNotContain(EstonianDemoCompany.Customers(company).Select(c => c.Id), id => vendors.Any(v => v.Id == id));
    }

    [Fact]
    public void P59_the_demo_vendors_plan_creates_them_on_the_demo_company_and_a_second_run_is_a_duplicate()
    {
        var context = TestContexts.Default;
        var kernel = new InMemoryKernel(new FinanceModule(), new PurchasingModule(), new EuLocalizationModule(), new EstonianLocalizationModule());
        Assert.True(kernel.Execute(context, EstonianDemoCompany.Plan(Company.Value, 2026)).Committed);

        var first = kernel.Execute(context, EstonianDemoCompany.DemoVendorsPlan(Company.Value));
        var again = kernel.Execute(context, EstonianDemoCompany.DemoVendorsPlan(Company.Value));

        Assert.True(first.Committed && first.Succeeded, KernelJson.Canonical(first.Errors));
        Assert.True(again.Duplicate, "Seeding again on a restart must be a duplicate that writes nothing.");
        foreach (var vendor in EstonianDemoCompany.Vendors(Company.Value))
        {
            var state = kernel.State<VendorState>(PurchaseStreams.Vendor(Company, vendor.Id));
            Assert.NotNull(state);
            Assert.Equal((vendor.Name, vendor.PostingGroup, vendor.PaymentTermsDays, vendor.VatNumber), (state.Name, state.PostingGroup, state.PaymentTermsDays, state.VatNumber));
            Assert.Empty(state.BankAccounts); // demo data never puts a bank account in effect without a person
        }
    }

    [Fact]
    public void P59_a_demo_vendor_can_be_invoiced_right_away()
    {
        var context = TestContexts.Default;
        var kernel = new InMemoryKernel(new FinanceModule(), new PurchasingModule(), new EuLocalizationModule(), new EstonianLocalizationModule());
        Assert.True(kernel.Execute(context, EstonianDemoCompany.Plan(Company.Value, 2026)).Committed);
        Assert.True(kernel.Execute(context, EstonianDemoCompany.DemoVendorsPlan(Company.Value)).Committed);
        var domestic = EstonianDemoCompany.Vendors(Company.Value).Single(v => v.PostingGroup == EstonianPostingGroups.Domestic);

        var posted = kernel.Execute(context, CommandPlan.Of(new PostPurchaseInvoice(
            Guid.NewGuid(), domestic.Id, "DEMO-1", new DateOnly(2026, 11, 3), new DateOnly(2026, 11, 5),
            [new PurchaseLine("Paber", 1m, 100m, EstonianAccounts.Purchases, EstonianTaxCategories.Standard)])));

        Assert.True(posted.Committed && posted.Succeeded, KernelJson.Canonical(posted.Errors));
        Assert.Equal("PI-1", Assert.Single(posted.Numbers).Value);
    }

    /// <summary>Supplies the Estonian pack code with older content, standing in for the pack before purchases.</summary>
    private sealed class PackModule(SetupPack pack) : IModule
    {
        public string Name => "ee-version-3";

        public void Register(IModuleBuilder builder) => builder.Provide(SetupPacks.Content, new Supplier(pack));

        private sealed class Supplier(SetupPack pack) : IChainedProvider<SetupPackRequest, SetupPack?>
        {
            public SetupPack? Provide(SetupPackRequest request, SetupPack? previous, IReadContext reads) =>
                request.PackCode == pack.Code ? pack : previous;
        }
    }
}
