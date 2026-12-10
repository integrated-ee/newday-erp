using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// Slice 1 spec S2/S3 with the Estonian pack, and the Estonian setup it ships: chart of accounts,
/// VAT categories with dated rates and tax point rules, posting groups and number series.
/// Account names and descriptions are the pack's business; only their presence is checked.
/// </summary>
public sealed class EstonianPackTests
{
    private static readonly CompanyId Company = TestContexts.Default.Company;

    private static Guid Id() => Guid.NewGuid();

    private static DateOnly Day(string iso) => DateOnly.ParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static CreateCompany NewCompany(string country = "EE") =>
        new(Id(), Company.Value, "Demo OÜ", "12345678", "EUR", country, new DateOnly(2026, 1, 1));

    public static ApplyCountryPack ApplyPack() => new(Id(), EstonianLocalizationModule.PackCode);

    public static Scenario Estonian() =>
        Scenario.For(new FinanceModule(), new InventoryModule(), new EuLocalizationModule(), new EstonianLocalizationModule(), new TestInvoiceModule());

    /// <summary>A company in Estonia with the Estonian pack applied.</summary>
    public static Scenario WithPack() => Estonian().GivenExecuted(NewCompany(), ApplyPack());

    /// <summary>The pack applied, as the When of a scenario, so its state can be inspected.</summary>
    private static ScenarioResult Applied() => Estonian().GivenExecuted(NewCompany()).When(ApplyPack());

    private static TaxCategoryState Category(ScenarioResult applied, string code)
    {
        var state = applied.Kernel.State<TaxCategoryState>(FinanceStreams.TaxCategory(Company, code));
        Assert.NotNull(state);
        return state;
    }

    [Fact]
    public void Applying_the_pack_simulates_one_step_per_record_with_derived_ids_and_commits_them()
    {
        // S2: step 0 records the application; then every pack record, in pack order.
        var pack = EstonianSetup.Pack;
        var apply = ApplyPack();

        var result = Estonian().GivenExecuted(NewCompany()).When(apply);

        Assert.Equal(EstonianLocalizationModule.PackCode, pack.Code);
        Assert.Equal(EstonianSetup.Version, pack.Version);
        Assert.Equal("EE", pack.Country);
        // A new company gets each category's rates with the category, so the separate rate steps are skipped; it gets
        // its accounts as the pack makes them, so the guarded account updates (from version 12) are skipped too.
        // This kernel has no orders module, so the order posting setup (from version 13, only where the system has the
        // orders module) is skipped; the PO- and GR- series are pack records like any other and run. Version 17's
        // manufacturing step (spec manufacturing "Localization", decisions 71 and 81) runs only where the system has the
        // manufacturing module, which this kernel lacks; its inventory step runs, as the kernel has the inventory module,
        // except the update of an existing GOODS setup: a new company gets GOODS complete, as with the account updates.
        // Version 19's year-end result account step is skipped too: a new company gets 2990 with the ledger setup the
        // ledger slot makes when the pack is applied (spec year-end-close YE3). Version 20's PRESS correction is skipped:
        // a new company has no PRESS row from 2022-01-01 to correct (spec vat-returns-history "EE pack v20", PP2).
        string[] manufacturingStep =
        [
            "account:1520", "account:4050", "account:4070", "account:4400",
            "manufacturing-setup:GOODS", "manufacturing-setup:PRODUCTS", "manufacturing-settings",
            "number-series:MO", "number-series:MP",
            "manufacturing-settings-capitalisation", "inventory-setup-consumption:GOODS",
        ];
        var fresh = pack.Steps.Where(s =>
            !s.Key.StartsWith("tax-rate:", StringComparison.Ordinal)
            && !s.Key.StartsWith("account-update:", StringComparison.Ordinal)
            && !s.Key.StartsWith("order-setup:", StringComparison.Ordinal)
            && s.Key != "inventory-setup-standard:GOODS"
            && s.Key != "ledger-setup:year-end-result-account"
            && s.Key != "tax-rate-correction:PRESS:2022-01-01"
            && s.Key != "number-series:PLN" // v21: only with the planning module, which this kernel lacks
            && !manufacturingStep.Contains(s.Key, StringComparer.Ordinal)).ToArray();
        Assert.All(manufacturingStep, key => Assert.Contains(pack.Steps, s => s.Key == key));
        Assert.Contains(pack.Steps, s => s.Key == "inventory-setup-standard:GOODS");
        Assert.Contains(fresh, s => s.Key == "inventory-setup:PRODUCTS");
        Assert.Contains(fresh, s => s.Key == "number-series:SV");
        Assert.Contains(fresh, s => s.Key == "number-series:GR");
        Assert.Equal(1 + fresh.Length, result.Simulated.Steps.Count);
        Assert.Equal(KernelJson.Canonical(apply), KernelJson.Canonical(result.Simulated.Steps[0].Command));
        Assert.Equal(
            KernelJson.Canonical(fresh.Select(s => s.Create(SetupPacks.StepCommandId(TestContexts.Default.Tenant, Company, pack.Code, pack.Version, s.Key))).ToArray()),
            KernelJson.Canonical(result.Simulated.Steps.Skip(1).Select(s => s.Command).ToArray()));
        Assert.True(result.Executed.Committed);
        result
            .ThenEventsIn(FinanceStreams.SetupPack(Company, "EE"), new CountryPackApplied("EE", EstonianSetup.Version, "EE"))
            .ThenState(FinanceStreams.SetupPack(Company, "EE"), new AppliedSetupPackState("EE", EstonianSetup.Version));
    }

    [Fact]
    public void The_whole_pack_fits_in_one_plan()
    {
        // The kernel refuses plans over CommandPlan.DefaultMaxSteps steps (250, ADR 0032); the apply command is one of them. ADR 0027 item 6 (spec bank-web,
        // #370): countrypack.apply counts only the steps that would run, the records the company does not have yet, so
        // what must fit is a new company's missing steps (what the simulation runs after the apply), not the whole pack.
        var result = Estonian().GivenExecuted(NewCompany()).When(ApplyPack());

        var missing = result.Simulated.Steps.Count - 1;
        Assert.InRange(missing + 1, 2, CommandPlan.DefaultMaxSteps);
        Assert.True(result.Executed.Committed, KernelJson.Canonical(result.Executed.Errors));
    }

    [Theory]
    [InlineData(EstonianAccounts.Cash, AccountCategory.Asset)]
    [InlineData(EstonianAccounts.Bank, AccountCategory.Asset)]
    [InlineData(EstonianAccounts.Receivables, AccountCategory.Asset)]
    [InlineData(EstonianAccounts.VatDeductible, AccountCategory.Asset)]
    [InlineData(EstonianAccounts.Payables, AccountCategory.Liability)]
    [InlineData(EstonianAccounts.VatPayable, AccountCategory.Liability)]
    [InlineData(EstonianAccounts.ReverseChargeVatPayable, AccountCategory.Liability)]
    [InlineData(EstonianAccounts.Revenue, AccountCategory.Income)]
    [InlineData(EstonianAccounts.Purchases, AccountCategory.Expense)]
    [InlineData(EstonianAccounts.Rounding, AccountCategory.Expense)]
    public void The_pack_creates_the_accounts_posting_rules_refer_to(string no, AccountCategory category)
    {
        var account = Applied().Kernel.State<AccountState>(FinanceStreams.Account(Company, no));

        Assert.NotNull(account);
        Assert.Equal(category, account.Category);
        Assert.False(string.IsNullOrWhiteSpace(account.Name), $"Account {no} needs a name.");
        Assert.False(account.Blocked);
    }

    [Theory]
    [InlineData(EstonianTaxCategories.Standard, "2026-11-05", 24)]
    [InlineData(EstonianTaxCategories.Standard, "2025-07-01", 24)]
    [InlineData(EstonianTaxCategories.Standard, "2025-06-30", 22)]
    [InlineData(EstonianTaxCategories.Standard, "2024-01-01", 22)]
    [InlineData(EstonianTaxCategories.Standard, "2023-12-31", 20)]
    [InlineData(EstonianTaxCategories.Accommodation, "2025-01-01", 13)]
    [InlineData(EstonianTaxCategories.Accommodation, "2024-12-31", 9)]
    [InlineData(EstonianTaxCategories.Reduced9, "2026-11-05", 9)]
    [InlineData(EstonianTaxCategories.Press, "2024-06-01", 5)]
    [InlineData(EstonianTaxCategories.Press, "2025-01-01", 9)]
    [InlineData(EstonianTaxCategories.Press, "2021-12-31", 9)]
    [InlineData(EstonianTaxCategories.Press, "2022-01-01", 9)] // PP2: 5 % only from 1 Aug 2022 (#499)
    [InlineData(EstonianTaxCategories.Press, "2022-07-31", 9)]
    [InlineData(EstonianTaxCategories.Press, "2022-08-01", 5)]
    [InlineData(EstonianTaxCategories.Press, "2024-12-31", 5)]
    [InlineData(EstonianTaxCategories.ReverseChargePurchase, "2026-11-05", 24)]
    public void Vat_rates_follow_the_dated_rate_tables(string category, string date, int percent)
    {
        var rate = Category(Applied(), category).RateOn(Day(date));

        Assert.NotNull(rate);
        Assert.Equal((decimal)percent, rate.Percent);
    }

    [Fact]
    public void The_standard_rate_is_charged_to_2410_deducted_from_1310_and_dated_by_the_earlier_of_supply_and_payment()
    {
        var standard = Category(Applied(), EstonianTaxCategories.Standard);

        Assert.Equal(TaxTreatment.Normal, standard.Treatment);
        Assert.Equal(EstonianAccounts.VatPayable, standard.PayableAccount);
        Assert.Equal(EstonianAccounts.VatDeductible, standard.DeductibleAccount);
        Assert.Equal(new TaxPointRule(TaxPointBasis.EarliestOfSupplyAndPayment), standard.TaxPoint);
    }

    [Theory]
    [InlineData(EstonianTaxCategories.Zero)]
    [InlineData(EstonianTaxCategories.Export)]
    [InlineData(EstonianTaxCategories.EuGoods)]
    public void Zero_rated_categories_charge_no_tax(string code)
    {
        var category = Category(Applied(), code);

        Assert.Equal(TaxTreatment.ZeroRated, category.Treatment);
        Assert.All(category.Rates, r => Assert.Equal(0m, r.Percent));
    }

    [Fact]
    public void Intra_community_supplies_of_goods_are_dated_the_15th_of_the_following_month_or_the_earlier_invoice_date() =>
        Assert.Equal(
            new TaxPointRule(TaxPointBasis.DayOfFollowingMonthOrDocumentDate, 15),
            Category(Applied(), EstonianTaxCategories.EuGoods).TaxPoint);

    [Fact]
    public void Services_to_other_member_states_are_reverse_charged_with_the_legal_note()
    {
        var category = Category(Applied(), EstonianTaxCategories.EuServices);

        Assert.Equal(TaxTreatment.ReverseCharge, category.Treatment);
        Assert.NotNull(category.InvoiceNote);
        Assert.Contains("pöördmaksustamine", category.InvoiceNote, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Exempt_supplies_have_the_exempt_treatment() =>
        Assert.Equal(TaxTreatment.Exempt, Category(Applied(), EstonianTaxCategories.Exempt).Treatment);

    [Fact]
    public void Reverse_charged_purchases_are_self_assessed_to_2411_and_deducted_from_1310()
    {
        var category = Category(Applied(), EstonianTaxCategories.ReverseChargePurchase);

        Assert.Equal(TaxTreatment.ReverseCharge, category.Treatment);
        Assert.Equal(EstonianAccounts.VatDeductible, category.DeductibleAccount);
        Assert.Equal(EstonianAccounts.ReverseChargeVatPayable, category.ReverseChargePayableAccount);
    }

    [Theory]
    [InlineData(EstonianPostingGroups.Domestic)]
    [InlineData(EstonianPostingGroups.EuropeanUnion)]
    [InlineData(EstonianPostingGroups.Foreign)]
    public void Every_customer_posting_group_collects_receivables_on_1200(string code)
    {
        var applied = Applied();
        var group = applied.Kernel.State<CustomerPostingGroupState>(FinanceStreams.CustomerPostingGroup(Company, code));

        Assert.NotNull(group);
        Assert.Equal(EstonianAccounts.Receivables, group.ReceivablesAccount);
        Assert.False(string.IsNullOrWhiteSpace(group.Description));

        foreach (var product in new[] { EstonianPostingGroups.Services, EstonianPostingGroups.Goods })
        {
            var row = applied.Kernel.State<GeneralPostingSetupState>(FinanceStreams.GeneralPostingSetup(Company, code, product));
            Assert.NotNull(row);
            Assert.Equal(EstonianAccounts.Revenue, row.SalesAccount);
            Assert.Equal(EstonianAccounts.Purchases, row.PurchaseAccount);
        }
    }

    [Theory]
    [InlineData(EstonianNumberSeries.SalesInvoice, "SI-")]
    [InlineData(EstonianNumberSeries.SalesCreditMemo, "SC-")]
    public void The_pack_defines_the_sales_document_number_series(string code, string prefix)
    {
        // Number series are kernel master data: the pack defines them with number-series.define.
        var series = Applied().Kernel.State<NumberSeriesState>(NumberSeries.Definition(Company, code));

        Assert.NotNull(series);
        Assert.Equal(code, series.Code);
        Assert.Equal(prefix, series.Prefix);
        Assert.Equal(0, series.Width);
    }

    [Fact]
    public void An_account_from_the_pack_cannot_be_created_again() =>
        // Spec S3.
        WithPack()
            .When(new CreateAccount(Id(), EstonianAccounts.Receivables, "Receivables", AccountCategory.Asset))
            .ThenRefused("account.duplicate", "no");

    [Fact]
    public void Applying_the_pack_twice_is_refused() =>
        WithPack()
            .When(ApplyPack())
            .ThenRefused("countrypack.already-applied", "packCode");

    [Fact]
    public void The_pack_cannot_be_applied_to_a_company_in_another_country() =>
        Estonian()
            .GivenExecuted(NewCompany("LV"))
            .When(ApplyPack())
            .ThenRefused("countrypack.country-mismatch", "packCode");

    [Fact]
    public void The_finance_core_does_not_reference_the_Estonian_pack() =>
        // Spec S4: the dependency points from the pack to the core, never back.
        Assert.DoesNotContain(
            typeof(FinanceModule).Assembly.GetReferencedAssemblies(),
            a => a.Name == typeof(EstonianLocalizationModule).Assembly.GetName().Name);
}
