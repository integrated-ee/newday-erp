using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Slice 1 spec V7 and finance's <see cref="ExchangeRates.Lookup"/> through sales.post-invoice: an invoice
/// in a foreign currency keeps its amounts in that currency and posts in the base currency at the rate
/// valid on the posting date. Each revenue and tax journal line is its currency amount times the rate,
/// rounded half away from zero; the receivable balances the entry.
/// </summary>
public sealed class ForeignCurrencyInvoiceTests
{
    private static Scenario WithUsd(params SetExchangeRate[] rates) =>
        WithCustomer().GivenExecuted([CreateUsd(), .. rates]);

    private static PostSalesInvoice UsdInvoice(params SalesLine[] lines) => Invoice(lines) with { Currency = Usd };

    [Fact]
    public void V7_100_USD_at_0_92_posts_114_08_92_00_and_22_08_EUR_and_keeps_the_USD_amounts()
    {
        // [SCENARIO] V7: revenue 100.00 x 0.92 = 92.00, VAT 24.00 x 0.92 = 22.08, receivable 114.08; each line
        // also carries its USD amount, and the invoice keeps the USD totals and the rate it used.
        var expected = new SalesInvoicePosted(
            "SI-1",
            CustomerC,
            CustomerName,
            null,
            Nov5,
            Nov5,
            Nov5,
            new DateOnly(2026, 11, 19),
            Usd,
            0.92m,
            100.00m,
            24.00m,
            124.00m,
            114.08m,
            EstonianAccounts.Receivables,
            [new PostedSalesLine(1, "Consulting", 1m, 100.00m, 100.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard, 24m, 24.00m, Nov5, EstonianAccounts.Revenue, Dimensions.None)],
            [new PostedTaxLine(2, EstonianTaxCategories.Standard, TaxTreatment.Normal, 24m, StandardRateFrom, Nov5, 100.00m, 24.00m, 92.00m, 22.08m, EstonianAccounts.VatPayable)],
            PartySnapshotTests.C1, // party-snapshot spec S1
            PostingGroup: EstonianPostingGroups.Domestic,
            PaymentTermsDays: 14); // explain-palette-et decision 2: the group and terms as posted

        var result = WithUsd(UsdRate(new DateOnly(2026, 11, 1), 0.92m))
            .When(UsdInvoice(Line(1m, 100.00m)))
            .ThenEvents(expected)
            .ThenLines(
                (EstonianAccounts.Receivables, 114.08m),
                (EstonianAccounts.Revenue, -92.00m),
                (EstonianAccounts.VatPayable, -22.08m))
            .ThenLedgerBalances();

        var lines = Assert.Single(result.Executed.JournalEntries).Lines;
        Assert.Equal(new decimal?[] { 124.00m, -100.00m, -24.00m }, lines.Select(l => l.SourceAmount?.Amount).ToArray());
        Assert.All(lines, l => Assert.Equal(Usd, l.SourceAmount?.Currency.Code));
        Assert.All(lines, l => Assert.Equal(Eur, l.Amount.Currency.Code));
    }

    [Fact]
    public void Each_revenue_and_tax_line_is_converted_and_rounded_and_the_receivable_balances_the_entry()
    {
        // [SCENARIO] 100.05 USD at 0.915: revenue 91.54575 -> 91.55, VAT 24.01 x 0.915 = 21.96915 -> 21.97, so
        // the receivable is 113.52, not round(124.06 x 0.915) = 113.51. Converting the lines, not the total,
        // is what keeps revenue and VAT exact; the receivable takes the difference.
        var result = WithUsd(UsdRate(new DateOnly(2026, 11, 1), 0.915m))
            .When(UsdInvoice(Line(1m, 100.05m)))
            .ThenLines(
                (EstonianAccounts.Receivables, 113.52m),
                (EstonianAccounts.Revenue, -91.55m),
                (EstonianAccounts.VatPayable, -21.97m))
            .ThenLedgerBalances();

        var posted = Assert.IsType<SalesInvoicePosted>(Assert.Single(result.Executed.Events).Event);
        Assert.Equal(124.06m, posted.Total);
        Assert.Equal(113.52m, posted.TotalAccounting);
        var tax = Assert.Single(posted.TaxLines);
        Assert.Equal(91.55m, tax.BaseAccounting);
        Assert.Equal(21.97m, tax.AmountAccounting);
    }

    [Fact]
    public void Grouped_journal_lines_are_converted_from_their_currency_total()
    {
        // [SCENARIO] Three lines of 0.15 USD at 0.9137: the revenue line is 0.45 USD -> 0.41 EUR (not three
        // times 0.14), and the VAT line is 0.12 USD -> 0.11 EUR. The receivable balances at 0.52.
        WithUsd(UsdRate(new DateOnly(2026, 11, 1), 0.9137m))
            .When(UsdInvoice(Line(1m, 0.15m, "A"), Line(1m, 0.15m, "B"), Line(1m, 0.15m, "C")))
            .ThenLines(
                (EstonianAccounts.Receivables, 0.52m),
                (EstonianAccounts.Revenue, -0.41m),
                (EstonianAccounts.VatPayable, -0.11m))
            .ThenLedgerBalances();
    }

    [Fact]
    public void The_rate_used_is_the_latest_one_valid_on_or_before_the_posting_date()
    {
        // [SCENARIO] Rates from 1 Jan (0.90), 1 Nov (0.92) and 1 Dec (0.95): a 5 Nov posting uses 0.92.
        var result = WithUsd(
                UsdRate(new DateOnly(2026, 12, 1), 0.95m),
                UsdRate(new DateOnly(2026, 1, 1), 0.90m),
                UsdRate(new DateOnly(2026, 11, 1), 0.92m))
            .When(UsdInvoice(Line(1m, 100.00m)))
            .ThenLines(
                (EstonianAccounts.Receivables, 114.08m),
                (EstonianAccounts.Revenue, -92.00m),
                (EstonianAccounts.VatPayable, -22.08m));

        Assert.Equal(0.92m, Assert.IsType<SalesInvoicePosted>(Assert.Single(result.Executed.Events).Event).ExchangeRate);
    }

    [Fact]
    public void A_rate_starting_on_the_posting_date_applies_to_it() =>
        WithUsd(UsdRate(new DateOnly(2026, 1, 1), 0.90m), UsdRate(Nov5, 0.92m))
            .When(UsdInvoice(Line(1m, 100.00m)))
            .ThenLines(
                (EstonianAccounts.Receivables, 114.08m),
                (EstonianAccounts.Revenue, -92.00m),
                (EstonianAccounts.VatPayable, -22.08m));

    [Fact]
    public void An_invoice_in_a_currency_that_was_never_created_is_refused_suggesting_currency_create()
    {
        var result = WithCustomer()
            .When(Invoice(Line(1m, 100m)) with { Currency = "GBP" })
            .ThenRefused(FinanceErrors.CurrencyNotFound, "currency");

        Assert.Equal("currency.create", Error(result, FinanceErrors.CurrencyNotFound).Suggestion?.Command);
    }

    [Fact]
    public void An_invoice_dated_before_the_first_exchange_rate_is_refused_suggesting_a_rate()
    {
        // [SCENARIO] The only rate starts 6 Nov; on 5 Nov there is none, and guessing one would misstate revenue.
        var result = WithUsd(UsdRate(new DateOnly(2026, 11, 6), 0.92m))
            .When(UsdInvoice(Line(1m, 100m)))
            .ThenRefused(FinanceErrors.CurrencyNoRate, "currency");

        Assert.Equal("currency.set-exchange-rate", Error(result, FinanceErrors.CurrencyNoRate).Suggestion?.Command);
    }

    [Fact]
    public void An_invoice_in_a_currency_without_any_rate_is_refused() =>
        WithUsd()
            .When(UsdInvoice(Line(1m, 100m)))
            .ThenRefused(FinanceErrors.CurrencyNoRate, "currency");
}
