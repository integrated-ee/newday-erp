using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Regressions for the code review of #60/#65: credit memos reverse what the invoice charged even after a
/// back-dated rate change, are never dated before the invoice, document numbers may contain '/', and
/// amounts that could overflow are refused with a typed error.
/// </summary>
public sealed class ReviewRegressionTests
{
    [Fact]
    public void A_credit_memo_reverses_the_charged_tax_even_after_a_back_dated_rate_change()
    {
        // SI-1 charged 24% on 5 Nov. A 22% rate later set valid from 1 Nov must not change what SC-1 credits.
        var result = WithCustomer()
            .GivenExecuted(V1Invoice(), new SetTaxRate(Id(), EstonianTaxCategories.Standard, new DateOnly(2026, 11, 1), 22m))
            .When(CreditMemo("SI-1", new DateOnly(2026, 11, 20)));

        result
            .ThenLines((EstonianAccounts.Receivables, -434.00m), (EstonianAccounts.Revenue, 350.00m), (EstonianAccounts.VatPayable, 84.00m))
            .ThenLedgerBalances();
        var invoice = Entry(result.Kernel, "SI-1").Entry;
        var credit = Entry(result.Kernel, "SC-1").Entry;
        Assert.Equal(invoice.Lines.Select(l => -l.Amount.Amount), credit.Lines.Select(l => l.Amount.Amount));
        Assert.Equal(0m, result.Kernel.Journal.SelectMany(e => e.Entry.Lines).Where(l => l.Party == SalesStreams.Party(CustomerC)).Sum(l => l.Amount.Amount));
    }

    [Fact]
    public void A_credit_memo_dated_before_the_invoice_is_refused()
    {
        WithCustomer()
            .GivenExecuted(V1Invoice())
            .When(new PostSalesCreditMemo(Id(), "SI-1", new DateOnly(2026, 11, 20), DocumentDate: new DateOnly(2026, 1, 1)))
            .ThenRefused(SalesErrors.CreditMemoBeforeInvoice, "documentDate");
    }

    [Fact]
    public void Document_numbers_with_a_slash_post_and_can_be_credited()
    {
        // Slash numbering (e.g. 2026/1) is common; the number is escaped in the stream key.
        var result = Scenario.For(AllModules())
            .GivenExecuted(
                NewCompany(),
                new DefineNumberSeries(Id(), SalesNumberSeries.Invoice, "2026/", 0),
                new DefineNumberSeries(Id(), SalesNumberSeries.CreditMemo, "C2026/", 0),
                ApplyPack(),
                NewCustomer(),
                V1Invoice())
            .When(CreditMemo("2026/1", Nov5));

        result.ThenNumbers("C2026/1").ThenLedgerBalances();
        var invoice = result.Kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, "2026/1"));
        Assert.Equal("C2026/1", invoice?.CreditMemoNo);
    }

    [Theory]
    [InlineData("1000000000000", "1")]
    [InlineData("1", "1000000000000")]
    public void Quantities_and_prices_too_large_to_post_safely_are_refused(string quantity, string price)
    {
        var line = Line(Dec(quantity), Dec(price));
        var code = Dec(quantity) >= 1_000_000_000_000m ? SalesErrors.InvoiceQuantityInvalid : SalesErrors.InvoiceUnitPriceInvalid;
        var field = Dec(quantity) >= 1_000_000_000_000m ? "lines[0].quantity" : "lines[0].unitPrice";

        WithCustomer().When(Invoice(line)).ThenRefused(code, field);
    }

    [Fact]
    public void A_missing_line_is_refused_as_line_required()
    {
        WithCustomer().When(new PostSalesInvoice(Id(), CustomerC, Nov5, [null!])).ThenRefused(SalesErrors.InvoiceLineRequired, "lines[0]");
    }

    [Fact]
    public void A_credit_memo_into_a_closed_period_is_refused()
    {
        WithCustomer()
            .GivenExecuted(V1Invoice(), new ClosePeriod(Id(), new DateOnly(2026, 11, 1)))
            .When(CreditMemo("SI-1", new DateOnly(2026, 11, 20)))
            .ThenRefused("period.closed");
    }

    [Fact]
    public void A_credit_memo_whose_tax_date_falls_before_the_invoices_is_refused()
    {
        // Invoiced 5 Nov for a supply on 30 Nov: tax date 30 Nov. A credit memo of 20 Nov would reverse the VAT
        // in a tax period before the one it was charged in.
        WithCustomer()
            .GivenExecuted(V1Invoice() with { SupplyDate = new DateOnly(2026, 11, 30) })
            .When(CreditMemo("SI-1", new DateOnly(2026, 11, 20)))
            .ThenRefused(SalesErrors.CreditMemoBeforeInvoice, "documentDate");
    }

    [Fact]
    public void A_credit_memo_reverses_the_vat_on_the_invoices_tax_account_after_the_category_changed()
    {
        var result = WithCustomer()
            .GivenExecuted(V1Invoice(), new UpdateTaxCategory(Id(), EstonianTaxCategories.Standard, PayableAccount: EstonianAccounts.ReverseChargeVatPayable))
            .When(CreditMemo("SI-1", Nov5));

        result.ThenLines((EstonianAccounts.Receivables, -434.00m), (EstonianAccounts.Revenue, 350.00m), (EstonianAccounts.VatPayable, 84.00m));
    }

    [Fact]
    public void The_kernels_generic_restore_is_refused_for_customers()
    {
        // It would save version 1's state, version number included, as record version 3.
        WithCustomer()
            .GivenExecuted(new UpdateCustomer(Id(), CustomerC, Name: "Renamed"))
            .When(new RestoreRecordVersion(Id(), SalesStreams.Customer(Company, CustomerC).ToString(), 1))
            .ThenRefused(SalesErrors.CustomerRestoreThroughCustomerCommand, "record");
    }

    [Fact]
    public void Amounts_that_overflow_when_converted_are_refused_with_a_typed_error()
    {
        WithCustomer()
            .GivenExecuted(CreateUsd(), UsdRate(new DateOnly(2026, 1, 1), 1_000_000_000m))
            .When(Invoice(Line(999_999_999_999m, 999_999_999_999m)) with { Currency = Usd })
            .ThenRefused(SalesErrors.InvoiceAmountTooLarge, "lines");
    }

    [Fact]
    public void A_blank_currency_means_the_base_currency()
    {
        WithCustomer()
            .When(V1Invoice() with { Currency = " " })
            .ThenLines((EstonianAccounts.Receivables, 434.00m), (EstonianAccounts.Revenue, -350.00m), (EstonianAccounts.VatPayable, -84.00m));
    }
}
