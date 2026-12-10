using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// TaxEngine.Calculate, called the way a posting handler calls it (through <see cref="TestPostModule"/>).
/// Currency EUR with 2 decimals; rounding is per line, half away from zero.
/// </summary>
public sealed class TaxEngineTests
{
    private static readonly DateOnly From2024 = new(2024, 1, 1);
    private static readonly DateOnly From2026 = new(2026, 7, 1);

    /// <summary>
    /// STD: normal, 20% from 2024 and 25% from 1 Jul 2026, by supply date, payable 2400, deductible 1400.
    /// R24: normal, 24%, by document date. RC: reverse charge 25%, deductible 1400, self-assessed payable 2410.
    /// ZERO, EXEMPT, OUT: no tax. NOACC, RC-NO-DED, RC-NO-PAY: tax accounts missing.
    /// </summary>
    private static Scenario WithTaxSetup(params IModule[] more) => WithCompany([new TestPostModule(), .. more])
        .GivenExecuted(
            NewAccount("1400"),
            NewAccount("2400", AccountCategory.Liability),
            NewAccount("2410", AccountCategory.Liability),
            new CreateTaxCategory(Id(), "STD", "Standard", TaxTreatment.Normal, [new TaxRate(From2024, 20m), new TaxRate(From2026, 25m)], new TaxPointRule(TaxPointBasis.SupplyDate), "2400", "1400", null, "S1", "Standard note"),
            new CreateTaxCategory(Id(), "R24", "Rate 24", TaxTreatment.Normal, [new TaxRate(From2024, 24m)], new TaxPointRule(TaxPointBasis.DocumentDate), "2400", "1400"),
            new CreateTaxCategory(Id(), "RC", "Reverse charge", TaxTreatment.ReverseCharge, [new TaxRate(From2024, 25m)], new TaxPointRule(TaxPointBasis.SupplyDate), null, "1400", "2410", "RC1", "Reverse charge"),
            new CreateTaxCategory(Id(), "ZERO", "Zero rated", TaxTreatment.ZeroRated, [], new TaxPointRule(TaxPointBasis.DocumentDate), ReportCode: "Z1"),
            new CreateTaxCategory(Id(), "EXEMPT", "Exempt", TaxTreatment.Exempt, [], new TaxPointRule(TaxPointBasis.DocumentDate)),
            new CreateTaxCategory(Id(), "OUT", "Outside scope", TaxTreatment.OutsideScope, [], new TaxPointRule(TaxPointBasis.DocumentDate)),
            new CreateTaxCategory(Id(), "NOACC", "No accounts", TaxTreatment.Normal, [new TaxRate(From2024, 20m)], new TaxPointRule(TaxPointBasis.DocumentDate)),
            new CreateTaxCategory(Id(), "RC-NO-DED", "Reverse charge without deductible", TaxTreatment.ReverseCharge, [new TaxRate(From2024, 25m)], new TaxPointRule(TaxPointBasis.DocumentDate), ReverseChargePayableAccount: "2410"),
            new CreateTaxCategory(Id(), "RC-NO-PAY", "Reverse charge without payable", TaxTreatment.ReverseCharge, [new TaxRate(From2024, 25m)], new TaxPointRule(TaxPointBasis.DocumentDate), DeductibleAccount: "1400"));

    private static TestTaxLine Line(string category, decimal amount, string document = "2026-11-10", string? supply = "2026-11-05") =>
        new(category, amount, new TaxPointFacts(Day(document), supply is null ? null : Day(supply)));

    private static CalculateTax Sale(params TestTaxLine[] lines) => new(Id(), TaxDirection.Sales, lines);

    private static CalculateTax Purchase(params TestTaxLine[] lines) => new(Id(), TaxDirection.Purchase, lines);

    private static TaxCalculation[] Calculations(ScenarioResult result) =>
        result.Executed.Events.Select(e => e.Event).OfType<TaxCalculated>().OrderBy(t => t.Line).Select(t => t.Calculation).ToArray();

    private static TaxCalculation Single(ScenarioResult result) => Assert.Single(Calculations(result));

    private static void AssertCalculation(TaxCalculation expected, TaxCalculation actual) => Assert.Equal(Json(expected), Json(actual));

    // --- normal treatment ---------------------------------------------------------------------

    [Fact]
    public void A_normal_sale_charges_tax_at_the_rate_valid_on_the_tax_date_and_credits_the_payable_account()
    {
        // Tax point by supply date: supplied 5 Nov, invoiced 10 Nov, so 5 Nov decides; 25% applies from 1 Jul 2026.
        var result = WithTaxSetup().When(Sale(Line("STD", 350.00m)));

        AssertCalculation(
            new TaxCalculation("STD", TaxTreatment.Normal, new DateOnly(2026, 11, 5), 25m, From2026, 350.00m, 87.50m, 87.50m, [new TaxPosting("2400", -87.50m)], "S1", "Standard note"),
            Single(result));
        result.ThenLines(("3000", -350.00m), ("2400", -87.50m), ("1200", 437.50m)).ThenLedgerBalances();
    }

    [Fact]
    public void A_normal_purchase_debits_the_deductible_account_and_the_tax_is_charged_by_the_seller() =>
        AssertCalculation(
            new TaxCalculation("STD", TaxTreatment.Normal, new DateOnly(2026, 11, 5), 25m, From2026, 100m, 25m, 25m, [new TaxPosting("1400", 25m)], "S1", "Standard note"),
            Single(WithTaxSetup().When(Purchase(Line("STD", 100m))).ThenLedgerBalances()));

    [Theory]
    [InlineData("2026-06-30", 20, "2024-01-01")]
    [InlineData("2026-07-01", 25, "2026-07-01")]
    [InlineData("2024-01-01", 20, "2024-01-01")]
    public void The_rate_is_the_row_valid_on_the_tax_date(string supply, int rate, string validFrom)
    {
        var calculation = Single(WithTaxSetup().When(Sale(Line("STD", 100m, supply: supply))));

        Assert.Equal(Day(supply), calculation.TaxDate);
        Assert.Equal((decimal)rate, calculation.Rate);
        Assert.Equal(Day(validFrom), calculation.RateValidFrom);
        Assert.Equal((decimal)rate, calculation.TaxAmount);
    }

    [Fact]
    public void A_tax_date_before_the_first_rate_row_is_refused_on_the_lines_field_and_suggests_setting_a_rate()
    {
        var result = WithTaxSetup()
            .When(Sale(Line("STD", 100m, supply: "2023-12-31")))
            .ThenRefused("tax.no-rate", TestPostModule.TaxField(0));

        Assert.Equal("tax.set-rate", Error(result, "tax.no-rate").Suggestion?.Command);
    }

    // --- credit memo across a rate change (rate date) -----------------------------------------

    private static TestTaxLine CreditLine(DateOnly? rateDate) =>
        new("STD", -100.00m, new TaxPointFacts(new DateOnly(2026, 7, 5), new DateOnly(2026, 7, 5)), rateDate);

    [Fact]
    public void A_credit_memo_reverses_tax_at_the_rate_of_the_original_invoice_but_keeps_its_own_tax_date()
    {
        // Spec V4: the invoice was taxed on 30 Jun 2026 at 20%; the credit memo of 5 Jul 2026 falls in the
        // new period (its own tax date) but must reverse exactly the 20% that was charged, not 25%.
        AssertCalculation(
            new TaxCalculation("STD", TaxTreatment.Normal, new DateOnly(2026, 7, 5), 20m, From2024, -100.00m, -20.00m, -20.00m, [new TaxPosting("2400", 20.00m)], "S1", "Standard note"),
            Single(WithTaxSetup().When(Sale(CreditLine(new DateOnly(2026, 6, 30)))).ThenLedgerBalances()));
    }

    [Fact]
    public void Without_a_rate_date_the_credit_memo_uses_the_rate_on_its_own_tax_date()
    {
        var calculation = Single(WithTaxSetup().When(Sale(CreditLine(null))));

        Assert.Equal(new DateOnly(2026, 7, 5), calculation.TaxDate);
        Assert.Equal(25m, calculation.Rate);
        Assert.Equal(From2026, calculation.RateValidFrom);
        Assert.Equal(-25.00m, calculation.TaxAmount);
    }

    [Fact]
    public void A_rate_date_before_the_first_rate_row_is_refused()
    {
        var result = WithTaxSetup()
            .When(Sale(CreditLine(new DateOnly(2023, 12, 31))))
            .ThenRefused("tax.no-rate", TestPostModule.TaxField(0));

        Assert.Equal("tax.set-rate", Error(result, "tax.no-rate").Suggestion?.Command);
    }

    // --- rounding -----------------------------------------------------------------------------

    [Theory]
    [InlineData("R24", "0.15", "0.04")] // 0.036 rounds up
    [InlineData("R24", "-0.15", "-0.04")] // a credit memo line mirrors the sale
    [InlineData("STD", "0.02", "0.01")] // 0.005 is a midpoint: half away from zero, not to even
    [InlineData("STD", "-0.02", "-0.01")]
    [InlineData("STD", "0.06", "0.02")] // 0.015 midpoint
    [InlineData("STD", "123.45", "30.86")] // 30.8625
    public void Tax_is_rounded_per_line_to_the_currency_half_away_from_zero(string category, string amount, string tax)
    {
        var calculation = Single(WithTaxSetup().When(Sale(Line(category, Dec(amount)))).ThenLedgerBalances());

        Assert.Equal(Dec(tax), calculation.TaxAmount);
        Assert.Equal(Dec(tax), calculation.ChargedAmount);
        Assert.Equal(Json(new[] { new TaxPosting("2400", -Dec(tax)) }), Json(calculation.Postings.ToArray()));
    }

    [Fact]
    public void Three_lines_of_0_15_at_24_percent_carry_0_04_each_and_0_12_in_total() =>
        // Spec V3: rounding per line, not per document (3 x 0.036 = 0.108 would round to 0.11).
        WithTaxSetup()
            .When(Sale(Line("R24", 0.15m), Line("R24", 0.15m), Line("R24", 0.15m)))
            .ThenLines(
                ("3000", -0.15m), ("2400", -0.04m),
                ("3000", -0.15m), ("2400", -0.04m),
                ("3000", -0.15m), ("2400", -0.04m),
                ("1200", 0.57m))
            .ThenLedgerBalances();

    [Fact]
    public void A_credit_memo_line_debits_the_payable_account() =>
        AssertCalculation(
            new TaxCalculation("R24", TaxTreatment.Normal, new DateOnly(2026, 11, 10), 24m, From2024, -0.15m, -0.04m, -0.04m, [new TaxPosting("2400", 0.04m)], null, null),
            Single(WithTaxSetup().When(Sale(Line("R24", -0.15m)))));

    [Fact]
    public void A_tax_amount_that_rounds_to_zero_posts_nothing()
    {
        // 0.01 x 25% = 0.0025, which rounds to 0.00: a zero posting line is omitted.
        var calculation = Single(WithTaxSetup().When(Sale(Line("STD", 0.01m))));

        Assert.Equal(0m, calculation.TaxAmount);
        Assert.Empty(calculation.Postings);
    }

    // --- reverse charge -----------------------------------------------------------------------

    [Fact]
    public void A_reverse_charged_purchase_self_assesses_the_tax_and_deducts_it_in_one_balanced_pair() =>
        AssertCalculation(
            new TaxCalculation("RC", TaxTreatment.ReverseCharge, new DateOnly(2026, 11, 5), 25m, From2024, 100m, 25m, 0m, [new TaxPosting("1400", 25m), new TaxPosting("2410", -25m)], "RC1", "Reverse charge"),
            Single(WithTaxSetup().When(Purchase(Line("RC", 100m))).ThenLedgerBalances()));

    [Fact]
    public void A_reverse_charge_sale_charges_and_posts_no_tax() =>
        // The buyer accounts for the tax; the seller's invoice shows the note but no tax.
        AssertCalculation(
            new TaxCalculation("RC", TaxTreatment.ReverseCharge, new DateOnly(2026, 11, 5), 0m, null, 100m, 0m, 0m, [], "RC1", "Reverse charge"),
            Single(WithTaxSetup().When(Sale(Line("RC", 100m)))));

    // --- untaxed treatments -------------------------------------------------------------------

    [Theory]
    [InlineData("ZERO", TaxTreatment.ZeroRated, "Z1")]
    [InlineData("EXEMPT", TaxTreatment.Exempt, null)]
    [InlineData("OUT", TaxTreatment.OutsideScope, null)]
    public void Untaxed_treatments_charge_and_post_no_tax(string category, TaxTreatment treatment, string? reportCode)
    {
        AssertCalculation(
            new TaxCalculation(category, treatment, new DateOnly(2026, 11, 10), 0m, null, 100m, 0m, 0m, [], reportCode, null),
            Single(WithTaxSetup().When(Sale(Line(category, 100m)))));
        AssertCalculation(
            new TaxCalculation(category, treatment, new DateOnly(2026, 11, 10), 0m, null, 100m, 0m, 0m, [], reportCode, null),
            Single(WithTaxSetup().When(Purchase(Line(category, 100m)))));
    }

    // --- missing setup ------------------------------------------------------------------------

    [Fact]
    public void An_unknown_category_is_refused_on_the_lines_field_and_suggests_creating_it()
    {
        var result = WithTaxSetup()
            .When(Sale(Line("STD", 10m), Line("NOPE", 10m)))
            .ThenRefused("tax.category-not-found", TestPostModule.TaxField(1));

        Assert.Equal("tax.create-category", Error(result, "tax.category-not-found").Suggestion?.Command);
    }

    [Theory]
    [InlineData("NOACC", TaxDirection.Sales)] // no payable account
    [InlineData("NOACC", TaxDirection.Purchase)] // no deductible account
    [InlineData("RC-NO-DED", TaxDirection.Purchase)]
    [InlineData("RC-NO-PAY", TaxDirection.Purchase)]
    public void A_category_without_the_tax_account_it_needs_is_refused_and_suggests_updating_it(string category, TaxDirection direction)
    {
        var result = WithTaxSetup()
            .When(new CalculateTax(Id(), direction, [Line(category, 100m)]))
            .ThenRefused("setup.missing-account");

        Assert.Equal("tax.update-category", Error(result, "setup.missing-account").Suggestion?.Command);
    }

    // --- extension points ---------------------------------------------------------------------

    [Fact]
    public void Without_providers_the_tax_date_and_report_code_come_from_the_category()
    {
        var calculation = Single(WithTaxSetup().When(Sale(Line("STD", 100m, supply: "2026-06-15"))));

        Assert.Equal(new DateOnly(2026, 6, 15), calculation.TaxDate);
        Assert.Equal(20m, calculation.Rate);
        Assert.Equal("S1", calculation.ReportCode);
    }

    [Fact]
    public void A_tax_point_provider_moves_the_tax_date_and_so_changes_the_rate()
    {
        // The provider moves STD's tax date from 15 Jun to 1 Jul 2026, into the 25% period.
        var calculation = Single(WithTaxSetup(new NextMonthTaxPointModule()).When(Sale(Line("STD", 100m, supply: "2026-06-15"))));

        Assert.Equal(new DateOnly(2026, 7, 1), calculation.TaxDate);
        Assert.Equal(25m, calculation.Rate);
        Assert.Equal(From2026, calculation.RateValidFrom);
        Assert.Equal(25m, calculation.TaxAmount);
    }

    [Fact]
    public void A_tax_point_provider_leaves_categories_it_does_not_know_alone() =>
        Assert.Equal(
            new DateOnly(2026, 11, 10),
            Single(WithTaxSetup(new NextMonthTaxPointModule()).When(Sale(Line("R24", 100m)))).TaxDate);

    [Fact]
    public void A_rate_provider_can_replace_the_report_code()
    {
        var calculation = Single(WithTaxSetup(new ReportCodeModule()).When(Sale(Line("STD", 100m))));

        Assert.Equal(ReportCodeModule.Code, calculation.ReportCode);
        Assert.Equal(25m, calculation.Rate);
    }
}
