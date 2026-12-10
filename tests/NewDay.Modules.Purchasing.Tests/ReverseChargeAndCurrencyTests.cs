using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// Spec purchases P27, P28, P31 and P32: reverse charge (the self-assessed pair the tax engine already gives for
/// purchases, #160) and foreign currency (the rate valid on the posting date, as for sales, ADR 0007 item 7).
/// </summary>
public sealed class ReverseChargeAndCurrencyTests
{
    private static readonly DateOnly Nov2 = new(2026, 11, 2);

    private static Scenario WithUsd() =>
        WithVendors().GivenExecuted(CreateUsd(), UsdRate(new DateOnly(2026, 11, 1), 0.92m));

    // --- P27: reverse-charged services ------------------------------------------------------------

    [Fact]
    public void P27_a_reverse_charged_service_debits_the_expense_and_1310_and_credits_2411_and_the_vendor_is_owed_the_net_only()
    {
        // [SCENARIO] P27: Cloudware Ltd charges no VAT; the company self-assesses 24% on 200.00 and deducts it in the
        // same period. The vendor is owed 200.00; 1310 and 2411 cancel out.
        var expected = new PurchaseInvoicePosted(
            "PI-1",
            VendorW,
            VendorWName,
            "IE-77",
            Nov5,
            Nov2,
            Nov2,
            new DateOnly(2026, 12, 2),
            Eur,
            1m,
            200.00m,
            0m,
            200.00m,
            200.00m,
            EstonianAccounts.Payables,
            [new PostedPurchaseLine(1, "Hosting", 1m, 200.00m, 200.00m, OtherExpenses, EstonianTaxCategories.ReverseChargePurchase, 24m, 0m, 48.00m, Nov2, Dimensions.None)],
            [new PostedPurchaseTaxLine(2, 3, EstonianTaxCategories.ReverseChargePurchase, TaxTreatment.ReverseCharge, 24m, StandardRateFrom, Nov2, 200.00m, 48.00m, 200.00m, 48.00m, EstonianAccounts.VatDeductible, EstonianAccounts.ReverseChargeVatPayable)],
            PurchasePartySnapshotTests.W1, // party-snapshot spec S15: vendor W, no registration number
            PostingGroup: EstonianPostingGroups.EuropeanUnion,
            PaymentTermsDays: 30); // explain-palette-et decision 2: the group and terms as posted

        var result = WithVendors()
            .When(P27Invoice())
            .ThenEvents(expected)
            .ThenLines(
                (EstonianAccounts.Payables, -200.00m),
                (OtherExpenses, 200.00m),
                (EstonianAccounts.VatDeductible, 48.00m),
                (EstonianAccounts.ReverseChargeVatPayable, -48.00m))
            .ThenLedgerBalances();

        var lines = Assert.Single(result.Executed.JournalEntries).Lines;
        Assert.Equal(PurchaseStreams.Party(VendorW), lines[0].Party);
        Assert.Equal(Nov2, lines[2].TaxDate);
        Assert.Equal(Nov2, lines[3].TaxDate); // output and input VAT fall on the same tax point
        Assert.Equal("PI-1", lines[0].Description); // ADR 0024 consequence 1: the vendor is named by the party, not the text
        Assert.Equal("PI-1 Pöördmaksustatav ost (teenused välismaalt) 24%", lines[2].Description);
        Assert.Equal("PI-1 Pöördmaksustatav ost (teenused välismaalt) 24%", lines[3].Description);
    }

    [Fact]
    public void A_normal_and_a_reverse_charged_line_on_one_invoice_keep_their_VAT_lines_apart()
    {
        // [SCENARIO] Lines of the payables, then the expense lines, then per tax group the deductible and (for reverse
        // charge) the self-assessed line, groups in order of first appearance.
        var result = WithVendors()
            .When(P27Invoice() with
            {
                Lines =
                [
                    Line(1m, 100m, "Licence", OtherExpenses, EstonianTaxCategories.Standard),
                    Line(1m, 200m, "Hosting", OtherExpenses, EstonianTaxCategories.ReverseChargePurchase),
                ],
            })
            .ThenLines(
                (EstonianAccounts.Payables, -324.00m),
                (OtherExpenses, 300.00m),
                (EstonianAccounts.VatDeductible, 24.00m),
                (EstonianAccounts.VatDeductible, 48.00m),
                (EstonianAccounts.ReverseChargeVatPayable, -48.00m))
            .ThenLedgerBalances();

        var posted = PostedInvoice(result);
        Assert.Equal((300.00m, 24.00m, 324.00m), (posted.Net, posted.Tax, posted.Total));
        Assert.Equal(new (int?, int?)[] { (2, null), (3, 4) }, posted.TaxLines.Select(t => (t.DeductibleEntryLine, t.ReverseChargeEntryLine)).ToArray());
    }

    [Fact]
    public void A_reverse_charge_category_without_a_self_assessed_account_is_refused_with_the_fix() =>
        WithVendors()
            .GivenExecuted(new CreateTaxCategory(
                Id(), "RC-NOPAY", "Pöördmaksustatav ilma kontota", TaxTreatment.ReverseCharge, [new TaxRate(StandardRateFrom, 24m)],
                new TaxPointRule(TaxPointBasis.DocumentDate), DeductibleAccount: EstonianAccounts.VatDeductible))
            .When(P27Invoice() with { Lines = [Line(1m, 200m, "Hosting", OtherExpenses, "RC-NOPAY")] })
            .ThenRefused(FinanceErrors.SetupMissingAccount, "lines[0].taxCategory");

    // --- P28: intra-EU acquisition of goods --------------------------------------------------------

    [Fact]
    public void P28_intra_EU_goods_dispatched_in_October_and_invoiced_on_20_November_are_dated_15_November()
    {
        // [SCENARIO] P28: RC-EU-GOODS' tax point is the 15th of the month after dispatch, or the invoice date if
        // earlier: dispatched 20 Oct -> 15 Nov, earlier than the invoice date 20 Nov.
        var nov15 = new DateOnly(2026, 11, 15);
        var invoice = new PostPurchaseInvoice(
            Id(), VendorW, "IE-90", new DateOnly(2026, 11, 20), new DateOnly(2026, 11, 21),
            [Line(1m, 1000.00m, "Laptops", EstonianAccounts.Purchases, EstonianTaxCategories.ReverseChargeEuGoods)],
            SupplyDate: new DateOnly(2026, 10, 20));

        var result = WithVendors()
            .When(invoice)
            .ThenLines(
                (EstonianAccounts.Payables, -1000.00m),
                (EstonianAccounts.Purchases, 1000.00m),
                (EstonianAccounts.VatDeductible, 240.00m),
                (EstonianAccounts.ReverseChargeVatPayable, -240.00m))
            .ThenLedgerBalances();

        var posted = PostedInvoice(result);
        Assert.Equal(nov15, posted.VatDate);
        Assert.Equal(nov15, Assert.Single(posted.TaxLines).TaxDate);
        Assert.Equal(0m, posted.Tax);
        var lines = Assert.Single(result.Executed.JournalEntries).Lines;
        Assert.Equal(nov15, lines[2].TaxDate);
        Assert.Equal(nov15, lines[3].TaxDate);
    }

    [Fact]
    public void P28_goods_invoiced_before_the_15th_of_the_following_month_are_dated_by_the_invoice()
    {
        var invoice = new PostPurchaseInvoice(
            Id(), VendorW, "IE-91", new DateOnly(2026, 10, 25), Nov5,
            [Line(1m, 1000.00m, "Laptops", EstonianAccounts.Purchases, EstonianTaxCategories.ReverseChargeEuGoods)],
            SupplyDate: new DateOnly(2026, 10, 20));

        Assert.Equal(new DateOnly(2026, 10, 25), PostedInvoice(WithVendors().When(invoice)).VatDate);
    }

    // --- P31, P32: foreign currency ----------------------------------------------------------------

    [Fact]
    public void P31_an_invoice_of_100_USD_at_0_92_posts_92_00_and_22_08_and_owes_114_08_EUR_keeping_the_USD_amounts()
    {
        var result = WithUsd()
            .When(new PostPurchaseInvoice(Id(), VendorV, "US-1", Nov3, Nov5, [Line(1m, 100.00m)], Currency: Usd))
            .ThenLines(
                (EstonianAccounts.Payables, -114.08m),
                (EstonianAccounts.Purchases, 92.00m),
                (EstonianAccounts.VatDeductible, 22.08m))
            .ThenLedgerBalances();

        var lines = Assert.Single(result.Executed.JournalEntries).Lines;
        Assert.Equal(new decimal?[] { -124.00m, 100.00m, 24.00m }, lines.Select(l => l.SourceAmount?.Amount).ToArray());
        Assert.All(lines, l => Assert.Equal(Usd, l.SourceAmount!.Value.Currency.Code));
        Assert.All(lines, l => Assert.Equal(Eur, l.Amount.Currency.Code));

        var posted = PostedInvoice(result);
        Assert.Equal((Usd, 0.92m), (posted.Currency, posted.ExchangeRate));
        Assert.Equal((100.00m, 24.00m, 124.00m, 114.08m), (posted.Net, posted.Tax, posted.Total, posted.TotalAccounting));
        var tax = Assert.Single(posted.TaxLines);
        Assert.Equal((100.00m, 24.00m, 92.00m, 22.08m), (tax.Base, tax.Amount, tax.BaseAccounting, tax.AmountAccounting));
    }

    [Fact]
    public void P32_a_reverse_charged_service_in_USD_owes_the_converted_net_and_self_assesses_the_converted_tax() =>
        WithUsd()
            .When(new PostPurchaseInvoice(Id(), VendorW, "US-2", Nov3, Nov5, [Line(1m, 100.00m, "Hosting", OtherExpenses, EstonianTaxCategories.ReverseChargePurchase)], Currency: Usd))
            .ThenLines(
                (EstonianAccounts.Payables, -92.00m),
                (OtherExpenses, 92.00m),
                (EstonianAccounts.VatDeductible, 22.08m),
                (EstonianAccounts.ReverseChargeVatPayable, -22.08m))
            .ThenLedgerBalances();

    [Fact]
    public void The_rate_of_the_posting_date_is_used_not_the_vendors_invoice_date()
    {
        // [SCENARIO] As for sales: the rate valid on the posting date (5 Nov: 0.95 from 4 Nov), not the 0.92 valid on
        // the vendor's invoice date (3 Nov).
        var result = WithUsd()
            .GivenExecuted(UsdRate(new DateOnly(2026, 11, 4), 0.95m))
            .When(new PostPurchaseInvoice(Id(), VendorV, "US-3", Nov3, Nov5, [Line(1m, 100.00m)], Currency: Usd))
            .ThenLines(
                (EstonianAccounts.Payables, -117.80m),
                (EstonianAccounts.Purchases, 95.00m),
                (EstonianAccounts.VatDeductible, 22.80m));

        Assert.Equal(0.95m, PostedInvoice(result).ExchangeRate);
    }

    [Fact]
    public void An_unknown_currency_is_refused() =>
        WithVendors()
            .When(new PostPurchaseInvoice(Id(), VendorV, "XX-1", Nov3, Nov5, [Line(1m, 100.00m)], Currency: "GBP"))
            .ThenRefused(FinanceErrors.CurrencyNotFound, "currency");

    [Fact]
    public void A_currency_without_a_rate_on_the_posting_date_is_refused() =>
        WithVendors()
            .GivenExecuted(CreateUsd(), UsdRate(new DateOnly(2026, 12, 1), 0.92m))
            .When(new PostPurchaseInvoice(Id(), VendorV, "US-4", Nov3, Nov5, [Line(1m, 100.00m)], Currency: Usd))
            .ThenRefused(FinanceErrors.CurrencyNoRate, "currency");

    [Fact]
    public void An_explicit_EUR_currency_is_the_base_currency_at_rate_1()
    {
        var result = WithVendor()
            .When(P21Invoice() with { Currency = Eur })
            .ThenLines(
                (EstonianAccounts.Payables, -421.60m),
                (EstonianAccounts.Purchases, 300.00m),
                (OtherExpenses, 40.00m),
                (EstonianAccounts.VatDeductible, 81.60m));

        Assert.Equal(1m, PostedInvoice(result).ExchangeRate);
        Assert.All(Assert.Single(result.Executed.JournalEntries).Lines, l => Assert.Null(l.SourceAmount));
    }
}
