using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>Tax categories and their dated rate tables: tax.create-category, tax.update-category, tax.set-rate.</summary>
public sealed class TaxSetupTests
{
    private static readonly TaxRate Rate2024 = new(new DateOnly(2024, 1, 1), 20m);
    private static readonly TaxRate Rate2025 = new(new DateOnly(2025, 1, 1), 22m);
    private static readonly TaxRate Rate2026 = new(new DateOnly(2026, 7, 1), 25m);
    private static readonly TaxPointRule BySupply = new(TaxPointBasis.SupplyDate);

    /// <summary>Accounts 1400 (deductible), 2400 (payable), 2410 (reverse-charge payable).</summary>
    private static Scenario WithTaxAccounts() => WithCompany()
        .GivenExecuted(
            NewAccount("1400"),
            NewAccount("2400", AccountCategory.Liability),
            NewAccount("2410", AccountCategory.Liability));

    private static CreateTaxCategory Category(
        string code = "STD",
        TaxTreatment treatment = TaxTreatment.Normal,
        IReadOnlyList<TaxRate>? rates = null,
        TaxPointRule? taxPoint = null) =>
        new(Id(), code, "Standard", treatment, rates ?? new[] { Rate2024 }, taxPoint ?? BySupply);

    /// <summary>STD: Normal, 20% from 2024, by supply date, payable 2400, deductible 1400, report code S1, note "Note".</summary>
    private static CreateTaxCategory Standard() =>
        new(Id(), "STD", "Standard", TaxTreatment.Normal, [Rate2024], BySupply, "2400", "1400", null, "S1", "Note");

    // --- tax.create-category ------------------------------------------------------------------

    [Fact]
    public void Creating_a_tax_category_records_its_rates_ordered_by_date() =>
        WithTaxAccounts()
            .When(new CreateTaxCategory(Id(), "STD", "Standard", TaxTreatment.Normal, [Rate2026, Rate2024, Rate2025], BySupply, "2400", "1400", "2410", "S1", "Note"))
            .ThenEventsIn(
                FinanceStreams.TaxCategory(Company, "STD"),
                new TaxCategoryCreated("STD", "Standard", TaxTreatment.Normal, [Rate2024, Rate2025, Rate2026], BySupply, "2400", "1400", "2410", "S1", "Note"))
            .ThenState(
                FinanceStreams.TaxCategory(Company, "STD"),
                new TaxCategoryState("STD", "Standard", TaxTreatment.Normal, [Rate2024, Rate2025, Rate2026], BySupply, "2400", "1400", "2410", "S1", "Note", 1));

    [Theory]
    [InlineData("")]
    [InlineData("std")]
    [InlineData("S T D")]
    [InlineData("ABCDEFGHIJ01234567890")]
    public void A_malformed_tax_category_code_is_refused(string code) =>
        WithTaxAccounts()
            .When(Category(code))
            .ThenRefused("tax.code-invalid", "code");

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void A_tax_category_needs_a_name(string name) =>
        WithTaxAccounts()
            .When(Category() with { Name = name })
            .ThenRefused("tax.name-required", "name");

    [Fact]
    public void A_tax_treatment_that_is_not_defined_is_refused() =>
        WithTaxAccounts()
            .When(Category(treatment: (TaxTreatment)99))
            .ThenRefused("tax.treatment-invalid", "treatment");

    [Fact]
    public void Creating_an_existing_tax_category_is_refused_and_suggests_updating_it()
    {
        var result = WithTaxAccounts()
            .GivenExecuted(Category())
            .When(Category())
            .ThenRefused("tax.category-duplicate", "code");

        Assert.Equal("tax.update-category", Error(result, "tax.category-duplicate").Suggestion?.Command);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("-0.0001")]
    [InlineData("100.0001")]
    [InlineData("101")]
    [InlineData("12.34567")]
    public void A_rate_outside_0_to_100_or_with_more_than_4_decimals_is_refused_at_its_index(string percent) =>
        WithTaxAccounts()
            .When(Category(rates: [Rate2024, new TaxRate(new DateOnly(2025, 1, 1), Dec(percent))]))
            .ThenRefused("tax.rate-invalid", "rates[1].percent");

    [Theory]
    [InlineData("0")]
    [InlineData("100")]
    [InlineData("12.3456")]
    public void Rates_from_0_to_100_with_up_to_4_decimals_are_accepted(string percent) =>
        WithTaxAccounts()
            .When(Category(rates: [new TaxRate(new DateOnly(2024, 1, 1), Dec(percent))]))
            .ThenEvents(new TaxCategoryCreated("STD", "Standard", TaxTreatment.Normal, [new TaxRate(new DateOnly(2024, 1, 1), Dec(percent))], BySupply, null, null, null, null, null));

    [Theory]
    [InlineData(TaxTreatment.ZeroRated)]
    [InlineData(TaxTreatment.Exempt)]
    [InlineData(TaxTreatment.OutsideScope)]
    public void A_treatment_that_charges_no_tax_refuses_a_non_zero_rate(TaxTreatment treatment) =>
        WithTaxAccounts()
            .When(Category("ZERO", treatment, [new TaxRate(new DateOnly(2024, 1, 1), 5m)]))
            .ThenRefused("tax.rate-invalid", "rates[0].percent");

    [Theory]
    [InlineData(TaxTreatment.ZeroRated)]
    [InlineData(TaxTreatment.Exempt)]
    [InlineData(TaxTreatment.OutsideScope)]
    public void A_treatment_that_charges_no_tax_accepts_a_zero_rate(TaxTreatment treatment) =>
        WithTaxAccounts()
            .When(Category("ZERO", treatment, [new TaxRate(new DateOnly(2024, 1, 1), 0m)]))
            .ThenEvents(new TaxCategoryCreated("ZERO", "Standard", treatment, [new TaxRate(new DateOnly(2024, 1, 1), 0m)], BySupply, null, null, null, null, null));

    [Fact]
    public void Two_rates_from_the_same_date_are_refused_on_the_later_one() =>
        WithTaxAccounts()
            .When(Category(rates: [Rate2024, Rate2025, new TaxRate(Rate2024.ValidFrom, 21m)]))
            .ThenRefused("tax.rate-duplicate-date", "rates[2].validFrom");

    [Fact]
    public void A_normal_category_needs_at_least_one_rate() =>
        WithTaxAccounts()
            .When(Category(rates: []))
            .ThenRefused("tax.rate-required", "rates");

    [Theory]
    [InlineData(TaxTreatment.ReverseCharge)]
    [InlineData(TaxTreatment.ZeroRated)]
    [InlineData(TaxTreatment.Exempt)]
    [InlineData(TaxTreatment.OutsideScope)]
    public void Other_treatments_may_have_no_rates(TaxTreatment treatment) =>
        WithTaxAccounts()
            .When(Category("OTHER", treatment, []))
            .ThenEvents(new TaxCategoryCreated("OTHER", "Standard", treatment, [], BySupply, null, null, null, null, null));

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(29)]
    public void The_day_of_the_following_month_must_be_from_1_to_28(int? day) =>
        WithTaxAccounts()
            .When(Category(taxPoint: new TaxPointRule(TaxPointBasis.DayOfFollowingMonthOrDocumentDate, day)))
            .ThenRefused("tax.tax-point-invalid", "taxPoint");

    [Theory]
    [InlineData(1)]
    [InlineData(28)]
    public void A_day_of_the_following_month_from_1_to_28_is_accepted(int day) =>
        WithTaxAccounts()
            .When(Category(taxPoint: new TaxPointRule(TaxPointBasis.DayOfFollowingMonthOrDocumentDate, day)))
            .ThenEvents(new TaxCategoryCreated("STD", "Standard", TaxTreatment.Normal, [Rate2024], new TaxPointRule(TaxPointBasis.DayOfFollowingMonthOrDocumentDate, day), null, null, null, null, null));

    [Fact]
    public void A_day_of_the_month_with_another_basis_is_refused() =>
        WithTaxAccounts()
            .When(Category(taxPoint: new TaxPointRule(TaxPointBasis.SupplyDate, 15)))
            .ThenRefused("tax.tax-point-invalid", "taxPoint");

    [Theory]
    [InlineData("payableAccount")]
    [InlineData("deductibleAccount")]
    [InlineData("reverseChargePayableAccount")]
    public void A_tax_account_that_does_not_exist_is_refused(string field) =>
        WithTaxAccounts()
            .When(Category() with
            {
                PayableAccount = field == "payableAccount" ? "9999" : "2400",
                DeductibleAccount = field == "deductibleAccount" ? "9999" : "1400",
                ReverseChargePayableAccount = field == "reverseChargePayableAccount" ? "9999" : "2410",
            })
            .ThenRefused("account.not-found", field);

    // --- tax.update-category ------------------------------------------------------------------

    [Fact]
    public void Renaming_a_tax_category_emits_the_whole_new_version_of_its_settings() =>
        WithTaxAccounts()
            .GivenExecuted(Standard())
            .When(new UpdateTaxCategory(Id(), "STD", Name: "Standard rate"))
            .ThenEvents(new TaxCategoryUpdated("STD", 2, "Standard rate", BySupply, "2400", "1400", null, "S1", "Note"))
            .ThenState(
                FinanceStreams.TaxCategory(Company, "STD"),
                new TaxCategoryState("STD", "Standard rate", TaxTreatment.Normal, [Rate2024], BySupply, "2400", "1400", null, "S1", "Note", 2));

    [Fact]
    public void Changing_the_tax_point_and_accounts_keeps_the_other_settings() =>
        WithTaxAccounts()
            .GivenExecuted(Standard())
            .When(new UpdateTaxCategory(
                Id(),
                "STD",
                TaxPoint: new TaxPointRule(TaxPointBasis.EarliestOfSupplyAndPayment),
                ReverseChargePayableAccount: "2410",
                ReportCode: "S2"))
            .ThenEvents(new TaxCategoryUpdated("STD", 2, "Standard", new TaxPointRule(TaxPointBasis.EarliestOfSupplyAndPayment), "2400", "1400", "2410", "S2", "Note"));

    [Fact]
    public void A_tax_category_update_that_changes_nothing_emits_nothing() =>
        WithTaxAccounts()
            .GivenExecuted(Standard())
            .When(new UpdateTaxCategory(Id(), "STD", Name: "Standard", TaxPoint: BySupply, PayableAccount: "2400"))
            .ThenNoEvents();

    [Fact]
    public void A_tax_category_update_with_every_field_null_emits_nothing() =>
        WithTaxAccounts()
            .GivenExecuted(Standard())
            .When(new UpdateTaxCategory(Id(), "STD"))
            .ThenNoEvents();

    [Fact]
    public void Updating_a_missing_tax_category_is_refused_and_suggests_creating_it()
    {
        var result = WithTaxAccounts()
            .When(new UpdateTaxCategory(Id(), "STD", Name: "Standard"))
            .ThenRefused("tax.category-not-found", "code");

        Assert.Equal("tax.create-category", Error(result, "tax.category-not-found").Suggestion?.Command);
    }

    // --- tax.set-rate -------------------------------------------------------------------------

    [Fact]
    public void Setting_a_new_rate_adds_a_row_and_a_version() =>
        WithTaxAccounts()
            .GivenExecuted(Standard())
            .When(new SetTaxRate(Id(), "STD", Rate2026.ValidFrom, 25m))
            .ThenEventsIn(FinanceStreams.TaxCategory(Company, "STD"), new TaxRateSet("STD", 2, Rate2026.ValidFrom, 25m))
            .ThenState(
                FinanceStreams.TaxCategory(Company, "STD"),
                new TaxCategoryState("STD", "Standard", TaxTreatment.Normal, [Rate2024, Rate2026], BySupply, "2400", "1400", null, "S1", "Note", 2));

    [Fact]
    public void A_rate_dated_before_the_existing_rows_is_kept_in_date_order()
    {
        var result = WithTaxAccounts()
            .GivenExecuted(Standard())
            .When(new SetTaxRate(Id(), "STD", new DateOnly(2023, 1, 1), 18m));

        var state = result.Kernel.State<TaxCategoryState>(FinanceStreams.TaxCategory(Company, "STD"));
        Assert.NotNull(state);
        Assert.Equal(Json(new[] { new TaxRate(new DateOnly(2023, 1, 1), 18m), Rate2024 }), Json(state.Rates.ToArray()));
    }

    [Fact]
    public void A_rate_on_an_existing_date_replaces_that_row() =>
        WithTaxAccounts()
            .GivenExecuted(Standard())
            .When(new SetTaxRate(Id(), "STD", Rate2024.ValidFrom, 21m))
            .ThenEvents(new TaxRateSet("STD", 2, Rate2024.ValidFrom, 21m))
            .ThenState(
                FinanceStreams.TaxCategory(Company, "STD"),
                new TaxCategoryState("STD", "Standard", TaxTreatment.Normal, [new TaxRate(Rate2024.ValidFrom, 21m)], BySupply, "2400", "1400", null, "S1", "Note", 2));

    [Fact]
    public void Setting_the_rate_a_row_already_has_emits_nothing() =>
        WithTaxAccounts()
            .GivenExecuted(Standard())
            .When(new SetTaxRate(Id(), "STD", Rate2024.ValidFrom, 20.00m))
            .ThenNoEvents();

    [Fact]
    public void Setting_a_rate_on_a_missing_category_is_refused() =>
        WithTaxAccounts()
            .When(new SetTaxRate(Id(), "STD", Rate2024.ValidFrom, 20m))
            .ThenRefused("tax.category-not-found", "category");

    [Theory]
    [InlineData("-1")]
    [InlineData("100.5")]
    [InlineData("20.12345")]
    public void Setting_an_invalid_rate_is_refused(string percent) =>
        WithTaxAccounts()
            .GivenExecuted(Standard())
            .When(new SetTaxRate(Id(), "STD", Rate2026.ValidFrom, Dec(percent)))
            .ThenRefused("tax.rate-invalid", "percent");

    [Fact]
    public void Setting_a_non_zero_rate_on_a_zero_rated_category_is_refused() =>
        WithTaxAccounts()
            .GivenExecuted(Category("ZERO", TaxTreatment.ZeroRated, []))
            .When(new SetTaxRate(Id(), "ZERO", Rate2024.ValidFrom, 5m))
            .ThenRefused("tax.rate-invalid", "percent");

    [Fact]
    public void Rate_changes_and_settings_changes_share_one_version_sequence() =>
        WithTaxAccounts()
            .GivenExecuted(Standard(), new SetTaxRate(Id(), "STD", Rate2026.ValidFrom, 25m))
            .When(new UpdateTaxCategory(Id(), "STD", Name: "Standard rate"))
            .ThenEvents(new TaxCategoryUpdated("STD", 3, "Standard rate", BySupply, "2400", "1400", null, "S1", "Note"));
}
