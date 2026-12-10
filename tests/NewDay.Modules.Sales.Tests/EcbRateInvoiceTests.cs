using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec docs/specs/slice-2/currencies.md X37, X46 and X47: a sales invoice in USD posts at the imported ECB
/// rate the lookup picks (with the EU pack's TARGET calendar installed, as in the shipped distribution),
/// refuses a stale rate when a publishing day is missing, and a rate import for another day does not
/// invalidate a posted invoice's read (issue #59, "no mass retries").
/// </summary>
public sealed class EcbRateInvoiceTests
{
    private static readonly StreamId UsdStream = FinanceStreams.Currency(Company, Usd);

    private static DateOnly Nov(int day) => new(2026, 11, day);

    private static ImportExchangeRates Ecb(DateOnly date, decimal usdPerEuro) =>
        new(Id(), EcbReferenceRates.SourceCode, date, Eur, [new ImportedRate(Usd, usdPerEuro)], RateQuotation.UnitsPerBase);

    private static PostSalesInvoice UsdInvoice(DateOnly postingDate) => Invoice(Line(1m, 100.00m)) with { Currency = Usd, PostingDate = postingDate };

    [Fact]
    public void X46_an_invoice_posted_on_a_saturday_uses_fridays_ecb_rate()
    {
        // [SCENARIO] X46: 1 / 1.1590 = 0.8628127696; revenue 100.00 x rate = 86.28127696 -> 86.28, VAT 24.00 x rate =
        // 20.70750647 -> 20.71, receivable 106.99. Saturday has no publication; Friday's applies.
        var result = WithCustomer()
            .GivenExecuted(CreateUsd(), Ecb(Nov(5), 1.1550m), Ecb(Nov(6), 1.1590m))
            .When(UsdInvoice(Nov(7)))
            .ThenLines(
                (EstonianAccounts.Receivables, 106.99m),
                (EstonianAccounts.Revenue, -86.28m),
                (EstonianAccounts.VatPayable, -20.71m))
            .ThenLedgerBalances();

        var posted = Assert.IsType<SalesInvoicePosted>(Assert.Single(result.Executed.Events).Event);
        Assert.Equal(0.8628127696m, posted.ExchangeRate);
    }

    [Fact]
    public void X47_an_invoice_after_a_missing_ecb_publishing_day_is_refused_as_outdated()
    {
        // [SCENARIO] X47: rates up to Monday 9 Nov; Tuesday 10 Nov is a TARGET publishing day without a rate, so a
        // posting on Wednesday 11 Nov must not silently use Monday's rate.
        var result = WithCustomer()
            .GivenExecuted(CreateUsd(), Ecb(Nov(6), 1.1590m), Ecb(Nov(9), 1.1600m))
            .When(UsdInvoice(Nov(11)))
            .ThenRefused(FinanceErrors.CurrencyRateOutdated, "currency");

        Assert.Equal("currency.set-exchange-rate", Error(result, FinanceErrors.CurrencyRateOutdated).Suggestion?.Command);
        Assert.Empty(result.Kernel.Journal);
    }

    [Fact]
    public void X47_with_tuesdays_rate_imported_the_same_invoice_posts_at_it()
    {
        // [SCENARIO] Contrast to X47: Wednesday morning, before Wednesday's publication, Tuesday's rate applies (X42).
        WithCustomer()
            .GivenExecuted(CreateUsd(), Ecb(Nov(9), 1.1600m), Ecb(Nov(10), 1.1590m))
            .When(UsdInvoice(Nov(11)))
            .ThenLines(
                (EstonianAccounts.Receivables, 106.99m),
                (EstonianAccounts.Revenue, -86.28m),
                (EstonianAccounts.VatPayable, -20.71m));
    }

    [Fact]
    public void X41_an_invoice_after_easter_uses_the_thursday_before_easter_ecb_rate()
    {
        // [SCENARIO] X41 through the shipped EU calendar, at Easter 2026 (the company's open fiscal year): Good Friday
        // 3 Apr and Easter Monday 6 Apr are TARGET closing days, so a posting on Tuesday 7 Apr (before that day's
        // publication) uses Thursday 2 Apr. Without the calendar, Friday and Monday would count as missing days.
        var result = WithCustomer()
            .GivenExecuted(CreateUsd(), Ecb(new DateOnly(2026, 4, 2), 1.1590m))
            .When(UsdInvoice(new DateOnly(2026, 4, 7)));

        Assert.True(result.Executed.Succeeded, string.Join("; ", result.Executed.Errors.Select(e => e.Code)));
        Assert.Equal(0.8628127696m, Assert.IsType<SalesInvoicePosted>(Assert.Single(result.Executed.Events).Event).ExchangeRate);
    }

    [Fact]
    public void X37_a_rate_import_for_another_day_does_not_invalidate_a_posted_invoices_read_but_a_correction_of_its_day_does()
    {
        // [SCENARIO] X37 (issue #59, "no mass retries"): the invoice posted on 5 Nov read the 5 Nov row only. Importing
        // 6 Nov leaves that read valid, so in-flight postings of 5 Nov need no rerun; correcting 5 Nov invalidates it.
        var kernel = NewKernel(null, NewCustomer(), CreateUsd(), Ecb(Nov(5), 1.1590m));
        var posted = Run(kernel, TestContexts.Default, UsdInvoice(Nov(5)));
        var reads = posted.Steps[0].Reads.OfType<ValueRead>().Where(r => r.Stream == UsdStream).ToArray();
        Assert.NotEmpty(reads);

        Run(kernel, TestContexts.Default, Ecb(Nov(6), 1.1600m));
        var afterNextDay = kernel.State<CurrencyState>(UsdStream);
        Assert.All(reads, r => Assert.True(r.StillHolds(afterNextDay), "A 6 Nov rate must not rerun a 5 Nov posting."));

        Run(kernel, TestContexts.Default, Ecb(Nov(5), 1.1700m));
        var afterCorrection = kernel.State<CurrencyState>(UsdStream);
        Assert.Contains(reads, r => !r.StillHolds(afterCorrection));
    }
}
