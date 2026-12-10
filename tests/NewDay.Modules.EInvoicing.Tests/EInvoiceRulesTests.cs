using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>Spec §3 (N12–N19): the EN 16931 rules checked before anything leaves, and the send refusing on them.</summary>
public sealed class EInvoiceRulesTests
{
    [Fact]
    public void N12_SI_1_breaks_no_rule()
    {
        // [SCENARIO] N12
        Assert.Empty(EInvoiceRules.Check(Si1Model()));
        Assert.Empty(EInvoiceRules.Check(Sc1Model()));
        Assert.Empty(EInvoiceRules.Check(D1()));
    }

    public static TheoryData<string, string, string, bool> OneBrokenRule => new()
    {
        // case, rule, field, only this rule?
        { "blank number", "BR-02", "invoice.number", true },
        { "lower-case currency", "BR-05", "invoice.currency", true },
        { "no seller name", "BR-06", "invoice.seller.name", true },
        { "no buyer name", "BR-07", "invoice.buyer.name", true },
        { "no seller address", "BR-08", "invoice.seller.address", true },
        { "three-letter seller country", "BR-09", "invoice.seller.address.countryCode", true },
        { "no buyer address", "BR-10", "invoice.buyer.address", true },
        { "blank buyer country", "BR-11", "invoice.buyer.address.countryCode", true },
        { "no lines", "BR-16", "invoice.lines", false },
        { "blank line id", "BR-21", "invoice.lines[0].id", true },
        { "blank item name", "BR-25", "invoice.lines[1].itemName", true },
        { "negative net price", "BR-27", "invoice.lines[0].netPrice", true },
        { "buyer VAT number without prefix", "BR-CO-09", "invoice.buyer.vatNumber", true },
        { "line net total off", "BR-CO-10", "invoice.totals.lineNetTotal", false },
        { "total without VAT off", "BR-CO-13", "invoice.totals.taxExclusive", false },
        { "VAT total off", "BR-CO-14", "invoice.totals.taxTotal", false },
        { "total with VAT off", "BR-CO-15", "invoice.totals.taxInclusive", false },
        { "payable off", "BR-CO-16", "invoice.totals.payable", true },
        { "breakdown tax off by more than rounding", "BR-CO-17", "invoice.vatBreakdown[0].taxAmount", true },
        { "no breakdown", "BR-CO-18", "invoice.vatBreakdown", false },
        { "breakdown taxable off", "BR-S-08", "invoice.vatBreakdown[0].taxableAmount", false },
        { "no due date", "BR-CO-25", "invoice.dueDate", true },
        { "seller without identifiers", "BR-CO-26", "invoice.seller", false },
        { "seller without VAT number", "BR-S-02", "invoice.seller.vatNumber", true },
        { "tax currency without its VAT total", "BR-53", "invoice.totals.taxTotalInTaxCurrency", true },
        { "S line at 0%", "BR-S-05", "invoice.lines[0].vat.rate", false },
    };

    [Theory]
    [MemberData(nameof(OneBrokenRule))]
    public void N18_each_broken_rule_is_reported_on_its_field(string brokenCase, string rule, string field, bool onlyThisRule)
    {
        // [SCENARIO] N18: one mutation of SI-1's model per rule.
        var errors = EInvoiceRules.Check(Break(Si1Model(), brokenCase));

        Assert.Contains(errors, e => e.Code == EInvoiceErrors.BusinessRule && e.Rule == rule && e.Field == field);
        Assert.All(errors, e => Assert.Equal(EInvoiceErrors.BusinessRule, e.Code));
        if (onlyThisRule)
        {
            Assert.True(errors.Count == 1, $"Only {rule} is broken, but got {Json(errors.Select(e => e.Rule))}.");
        }
    }

    [Fact]
    public void N18_three_broken_rules_are_reported_together()
    {
        // [SCENARIO] N18
        var model = Si1Model() with
        {
            Seller = Seller() with { Name = "" },
            DueDate = null,
            Buyer = Buyer() with { VatNumber = "100000001" },
        };

        Assert.Equal(new[] { "BR-06", "BR-CO-09", "BR-CO-25" }, EInvoiceRules.Check(model).Select(e => e.Rule).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void N18_per_line_rounding_within_the_bound_is_not_a_BR_CO_17_problem()
    {
        // [SCENARIO] N18 / open question 8: 3 lines of 0.15 at 24% post 0.04 each (0.12), while 0.45 × 24% = 0.108 → 0.11.
        // The bound is 0.005 × (3 + 1) = 0.02, so 0.12 passes; 0.15 would not.
        var lines = Enumerable.Range(1, 3).Select(i => new EInvoiceLine(i.ToString(System.Globalization.CultureInfo.InvariantCulture), "Pen", 1m, "C62", 0.15m, 0.15m, new EInvoiceVatCategory("S", 24m))).ToArray();
        EInvoice With(decimal tax) => Si1Model() with
        {
            Lines = lines,
            VatBreakdown = [new EInvoiceVatBreakdown("S", 24m, 0.45m, tax, null, null)],
            Totals = new EInvoiceTotals(0.45m, 0m, 0m, 0.45m, tax, null, 0.45m + tax, 0m, 0m, 0.45m + tax),
        };

        Assert.Empty(EInvoiceRules.Check(With(0.12m)));
        Assert.Equal("BR-CO-17", Assert.Single(EInvoiceRules.Check(With(0.15m))).Rule);
    }

    [Fact]
    public void N18_amounts_with_three_decimals_break_a_BR_DEC_rule_but_unit_prices_may_have_more()
    {
        // [SCENARIO] N17/N18
        var fine = Si1Model() with { Lines = [Si1Model().Lines[0] with { NetPrice = 100.000001m }, Si1Model().Lines[1]] };
        Assert.Empty(EInvoiceRules.Check(fine));

        var broken = Si1Model() with
        {
            Lines = [Si1Model().Lines[0] with { NetAmount = 300.001m }, Si1Model().Lines[1]],
            VatBreakdown = [new EInvoiceVatBreakdown("S", 24m, 350.001m, 84.00m, null, null)],
            Totals = new EInvoiceTotals(350.001m, 0m, 0m, 350.001m, 84.00m, null, 434.001m, 0m, 0m, 434.001m),
        };
        var errors = EInvoiceRules.Check(broken);
        Assert.NotEmpty(errors);
        Assert.All(errors, e => Assert.StartsWith("BR-DEC", e.Rule, StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Field == "invoice.lines[0].netAmount");
    }

    [Fact]
    public void N16_N18_reverse_charge_exempt_and_outside_scope_need_a_reason_code_or_text()
    {
        // [SCENARIO] N16: BR-E-10 / BR-AE-10 / BR-O-10; a code alone or a text alone is enough.
        EInvoice With(string code, string? reasonCode, string? reason) => Si1Model() with
        {
            Lines = [new EInvoiceLine("1", "Service", 1m, "C62", 100.00m, 100.00m, new EInvoiceVatCategory(code, 0m))],
            VatBreakdown = [new EInvoiceVatBreakdown(code, 0m, 100.00m, 0m, reasonCode, reason)],
            Totals = new EInvoiceTotals(100.00m, 0m, 0m, 100.00m, 0m, null, 100.00m, 0m, 0m, 100.00m),
        };

        foreach (var code in new[] { "E", "AE", "O" })
        {
            var errors = EInvoiceRules.Check(With(code, null, null));
            Assert.Contains(errors, e => e.Rule == $"BR-{code}-10" && e.Field == "invoice.vatBreakdown[0].exemptionReason");
            Assert.DoesNotContain(EInvoiceRules.Check(With(code, "VATEX-EU-X", null)), e => e.Rule == $"BR-{code}-10");
            Assert.DoesNotContain(EInvoiceRules.Check(With(code, null, "Exempt under article 132")), e => e.Rule == $"BR-{code}-10");
        }
    }

    [Fact]
    public void N15_reverse_charge_needs_the_buyers_VAT_or_registration_number()
    {
        // [SCENARIO] N15 (BR-AE-02): either buyer identifier is enough; neither breaks the rule.
        EInvoice With(string? reg, string? vat) => Si1Model() with
        {
            Buyer = Buyer() with { RegistrationNumber = reg, VatNumber = vat },
            Lines = [new EInvoiceLine("1", "Service", 1m, "C62", 100.00m, 100.00m, new EInvoiceVatCategory("AE", 0m))],
            VatBreakdown = [new EInvoiceVatBreakdown("AE", 0m, 100.00m, 0m, "VATEX-EU-AE", "pöördmaksustamine")],
            Totals = new EInvoiceTotals(100.00m, 0m, 0m, 100.00m, 0m, null, 100.00m, 0m, 0m, 100.00m),
        };

        Assert.Empty(EInvoiceRules.Check(With(CustomerRegNo, null)));
        Assert.Empty(EInvoiceRules.Check(With(null, CustomerVatNo)));
        Assert.Contains(EInvoiceRules.Check(With(null, null)), e => e.Rule == "BR-AE-02" && e.Field == "invoice.buyer.vatNumber");
    }

    [Fact]
    public void N13_a_buyer_without_an_address_refuses_the_send_and_nothing_is_written()
    {
        // [SCENARIO] N13: never half-sent.
        var result = WithCompany().GivenExecuted(SetUp(), NewCustomerB(), new PostSalesInvoice(Id(), CustomerB, Nov5, [Line(1m, 100.00m)])).When(Send());

        result.ThenRefused(EInvoiceErrors.BusinessRule, "invoice.buyer.address");
        Assert.Contains(result.Executed.Errors, e => e.Rule == "BR-10");
        Assert.Null(result.Kernel.State<OutboundEInvoiceState>(Outbound()));
        Assert.DoesNotContain(result.Kernel.Log, e => e.Stream.Category == EInvoicingStreams.OutboundCategory);
    }

    [Fact]
    public void N14_without_a_document_profile_the_seller_address_is_missing_and_the_profile_is_suggested()
    {
        // [SCENARIO] N14
        var result = Scenario.For(AllModules())
            .GivenExecuted(NewCompany(), ApplyPack(), NewCustomer(), SetUp(), Si1())
            .When(Send());

        result.ThenRefused(EInvoiceErrors.BusinessRule, "invoice.seller.address");
        var error = Assert.Single(result.Executed.Errors, e => e.Rule == "BR-08");
        Assert.Equal("company.set-details", error.Suggestion?.Command); // #282: the seller is finance company details
    }

    [Fact]
    public void N15_a_reverse_charge_invoice_to_a_customer_without_identifiers_is_refused()
    {
        // [SCENARIO] N15
        var result = WithCompany()
            .GivenExecuted(SetUp(), NewCustomerEuWithoutIds(), new PostSalesInvoice(Id(), CustomerEu, Nov5, [Line(1m, 300.00m, "Consulting", EstonianTaxCategories.EuServices)]))
            .When(Send());

        result.ThenRefused(EInvoiceErrors.BusinessRule, "invoice.buyer.vatNumber");
        Assert.Contains(result.Executed.Errors, e => e.Rule == "BR-AE-02");
    }

    [Fact]
    public void N16_an_exempt_line_of_the_estonian_pack_without_an_invoice_note_is_refused()
    {
        // [SCENARIO] N16: the pack's EXEMPT category has no invoice note yet, so BR-E-10 refuses it (open question 17).
        var result = WithCompany()
            .GivenExecuted(SetUp(), new PostSalesInvoice(Id(), CustomerC, Nov5, [Line(1m, 100.00m, "Insurance", EstonianTaxCategories.Exempt)]))
            .When(Send());

        result.ThenRefused(EInvoiceErrors.BusinessRule, "invoice.vatBreakdown[0].exemptionReason");
        Assert.Contains(result.Executed.Errors, e => e.Rule == "BR-E-10");
    }

    [Fact]
    public void N17_an_invoice_in_a_three_decimal_currency_is_refused_by_a_BR_DEC_rule()
    {
        // [SCENARIO] N17: EN 16931 amounts have at most 2 decimals.
        var result = WithCompany()
            .GivenExecuted(new CreateCurrency(Id(), "KWD", "Kuwaiti dinar", 3), new SetExchangeRate(Id(), "KWD", Nov1, 3.0m), SetUp())
            .GivenExecuted(new PostSalesInvoice(Id(), CustomerC, Nov5, [Line(1m, 10.125m)], Currency: "KWD"))
            .When(Send());

        result.ThenRefused(EInvoiceErrors.BusinessRule);
        Assert.Contains(result.Executed.Errors, e => e.Rule?.StartsWith("BR-DEC", StringComparison.Ordinal) == true);
    }

    [Fact]
    public void N19_the_formats_own_rule_refuses_the_send_too()
    {
        // [SCENARIO] N19: the test format refuses numbers longer than 3 characters here ("SI-1" has 4).
        var result = WithCompany(new TestJsonFormat(maxNumberLength: 3)).GivenExecuted(SetUp(), Si1()).When(Send());

        result.ThenRefused(EInvoiceErrors.BusinessRule, "invoice.number");
        Assert.Equal("TEST-01", Assert.Single(result.Executed.Errors).Rule);
        Assert.Null(result.Kernel.State<OutboundEInvoiceState>(Outbound()));
    }

    /// <summary>SI-1's model with one rule broken, by case name.</summary>
    private static EInvoice Break(EInvoice m, string brokenCase) => brokenCase switch
    {
        "blank number" => m with { Number = "  " },
        "lower-case currency" => m with { Currency = "eur" },
        "no seller name" => m with { Seller = m.Seller with { Name = "" } },
        "no buyer name" => m with { Buyer = m.Buyer with { Name = " " } },
        "no seller address" => m with { Seller = m.Seller with { Address = null } },
        "three-letter seller country" => m with { Seller = m.Seller with { Address = m.Seller.Address! with { CountryCode = "EST" } } },
        "no buyer address" => m with { Buyer = m.Buyer with { Address = null } },
        "blank buyer country" => m with { Buyer = m.Buyer with { Address = m.Buyer.Address! with { CountryCode = "" } } },
        "no lines" => m with { Lines = [] },
        "blank line id" => m with { Lines = [m.Lines[0] with { Id = "" }, m.Lines[1]] },
        "blank item name" => m with { Lines = [m.Lines[0], m.Lines[1] with { ItemName = " " }] },
        "negative net price" => m with { Lines = [m.Lines[0] with { NetPrice = -100.00m }, m.Lines[1]] },
        "buyer VAT number without prefix" => m with { Buyer = m.Buyer with { VatNumber = "100000001" } },
        "line net total off" => m with { Totals = m.Totals with { LineNetTotal = 351.00m } },
        "total without VAT off" => m with { Totals = m.Totals with { TaxExclusive = 351.00m } },
        "VAT total off" => m with { Totals = m.Totals with { TaxTotal = 85.00m } },
        "total with VAT off" => m with { Totals = m.Totals with { TaxInclusive = 435.00m } },
        "payable off" => m with { Totals = m.Totals with { Payable = 433.00m } },
        "breakdown tax off by more than rounding" => m with
        {
            VatBreakdown = [m.VatBreakdown[0] with { TaxAmount = 85.00m }],
            Totals = m.Totals with { TaxTotal = 85.00m, TaxInclusive = 435.00m, Payable = 435.00m },
        },
        "no breakdown" => m with { VatBreakdown = [] },
        "breakdown taxable off" => m with { VatBreakdown = [m.VatBreakdown[0] with { TaxableAmount = 349.00m }] },
        "no due date" => m with { DueDate = null },
        "seller without identifiers" => m with { Seller = m.Seller with { RegistrationNumber = null, VatNumber = null } },
        "seller without VAT number" => m with { Seller = m.Seller with { VatNumber = null } },
        "tax currency without its VAT total" => m with { TaxCurrency = "USD" },
        "S line at 0%" => m with { Lines = [m.Lines[0] with { Vat = new EInvoiceVatCategory("S", 0m) }, m.Lines[1]] },
        _ => throw new ArgumentOutOfRangeException(nameof(brokenCase), brokenCase, null),
    };
}
