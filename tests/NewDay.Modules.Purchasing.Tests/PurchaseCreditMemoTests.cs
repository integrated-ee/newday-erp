using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// Spec purchases P42–P46: <c>purchase.post-credit-memo</c> is the compensating command of a purchase invoice
/// (design rule 4). It credits one invoice in full, once, reversing exactly what the invoice posted - the invoice's
/// rates, tax amounts, tax accounts and exchange rate - so the vendor's payables from it return to zero; its own
/// dates decide its tax date and period.
/// </summary>
public sealed class PurchaseCreditMemoTests
{
    private static readonly DateOnly Nov20 = new(2026, 11, 20);

    private static PurchaseCreditMemoPosted P42Posted() => new(
        "PC-1",
        "PI-1",
        VendorV,
        VendorVName,
        "KR-5",
        Nov20,
        Nov20,
        Nov20,
        Eur,
        1m,
        340.00m,
        81.60m,
        421.60m,
        421.60m,
        EstonianAccounts.Payables,
        PurchaseInvoiceTests.P21Posted().Lines,
        [new PostedPurchaseTaxLine(3, null, EstonianTaxCategories.Standard, TaxTreatment.Normal, 24m, StandardRateFrom, Nov20, 340.00m, 81.60m, 340.00m, 81.60m, EstonianAccounts.VatDeductible, null)],
        PurchasePartySnapshotTests.V1, // party-snapshot spec S17: PI-1's snapshot
        PostingGroup: EstonianPostingGroups.Domestic); // explain-palette-et decision 2: the group and terms as posted

    [Fact]
    public void P42_crediting_PI_1_in_full_posts_PC_1_reversing_every_line_and_links_both_documents()
    {
        // [SCENARIO] P42: the entry is PI-1's negated line by line; PI-1's stream records purchase.invoice-credited;
        // the credit memo falls in its own VAT period (its date, 20 Nov), not the invoice's.
        var result = WithVendor()
            .GivenExecuted(P21Invoice())
            .When(CreditMemo("PI-1", Nov20, "KR-5"))
            .ThenEventsIn(PurchaseStreams.CreditMemo(Company, "PC-1"), P42Posted())
            .ThenEventsIn(PurchaseStreams.Invoice(Company, "PI-1"), new PurchaseInvoiceCredited("PI-1", "PC-1"))
            .ThenNumbers("PC-1")
            .ThenLines(
                (EstonianAccounts.Payables, 421.60m),
                (EstonianAccounts.Purchases, -300.00m),
                (OtherExpenses, -40.00m),
                (EstonianAccounts.VatDeductible, -81.60m))
            .ThenState(PurchaseStreams.Invoice(Company, "PI-1"), new PurchaseInvoiceState(PurchaseInvoiceTests.P21Posted(), "PC-1"))
            .ThenState(PurchaseStreams.CreditMemo(Company, "PC-1"), new PurchaseCreditMemoState(P42Posted()))
            .ThenLedgerBalances();

        Assert.Equal(0m, Balance(result.Kernel, EstonianAccounts.Payables, VendorV));
        var lines = Assert.Single(result.Executed.JournalEntries).Lines;
        Assert.Equal("PC-1", Assert.Single(result.Executed.JournalEntries).DocumentNo);
        Assert.Equal(PurchaseStreams.Party(VendorV), lines[0].Party);
        Assert.Null(lines[3].TaxDate); // the credit memo's tax date is its posting date
        Assert.Equal("PC-1", lines[0].Description); // ADR 0024 consequence 1: the vendor is named by the party, not the text
        Assert.Equal("PC-1 Standardmäär 24%", lines[3].Description);
    }

    [Fact]
    public void P42_a_credit_memo_without_a_vendor_number_and_document_date_is_dated_by_its_posting_date()
    {
        var result = WithVendor().GivenExecuted(P21Invoice()).When(CreditMemo("PI-1", Nov20));

        var posted = PostedCreditMemo(result);
        Assert.Null(posted.VendorCreditMemoNo);
        Assert.Equal((Nov20, Nov20), (posted.DocumentDate, posted.VatDate));
    }

    [Fact]
    public void P43_crediting_a_reverse_charged_invoice_reverses_both_VAT_lines()
    {
        var result = WithVendors()
            .GivenExecuted(P27Invoice())
            .When(CreditMemo("PI-1", Nov20))
            .ThenLines(
                (EstonianAccounts.Payables, 200.00m),
                (OtherExpenses, -200.00m),
                (EstonianAccounts.VatDeductible, -48.00m),
                (EstonianAccounts.ReverseChargeVatPayable, 48.00m))
            .ThenLedgerBalances();

        var tax = Assert.Single(PostedCreditMemo(result).TaxLines);
        Assert.Equal((2, 3), (tax.DeductibleEntryLine, tax.ReverseChargeEntryLine));
        Assert.Equal(48.00m, tax.Amount);
        Assert.Equal(0m, Balance(result.Kernel, EstonianAccounts.Payables, VendorW));
    }

    [Fact]
    public void P44_an_invoice_can_be_credited_only_once() =>
        WithVendor()
            .GivenExecuted(P21Invoice(), CreditMemo("PI-1", Nov20))
            .When(CreditMemo("PI-1", Nov20))
            .ThenRefused(PurchaseErrors.InvoiceAlreadyCredited, "invoiceNo");

    [Theory]
    [InlineData("PI-9")]
    [InlineData("SI-1")]
    [InlineData("")]
    public void P44_a_credit_memo_for_an_invoice_that_was_not_posted_is_refused(string invoiceNo) =>
        WithVendor()
            .GivenExecuted(P21Invoice())
            .When(CreditMemo(invoiceNo, Nov20))
            .ThenRefused(PurchaseErrors.InvoiceNotFound, "invoiceNo");

    [Fact]
    public void P44_a_credit_memo_posted_before_the_invoice_is_refused() =>
        WithVendor()
            .GivenExecuted(P21Invoice())
            .When(CreditMemo("PI-1", new DateOnly(2026, 11, 4)))
            .ThenRefused(PurchaseErrors.CreditMemoBeforeInvoice, "postingDate");

    [Fact]
    public void P44_a_credit_memo_dated_before_the_vendors_invoice_is_refused() =>
        WithVendor()
            .GivenExecuted(P21Invoice())
            .When(new PostPurchaseCreditMemo(Id(), "PI-1", Nov20, DocumentDate: new DateOnly(2026, 11, 2)))
            .ThenRefused(PurchaseErrors.CreditMemoBeforeInvoice, "documentDate");

    [Fact]
    public void P44_a_credit_memo_dated_on_the_invoice_day_is_accepted() =>
        WithVendor()
            .GivenExecuted(P21Invoice())
            .When(new PostPurchaseCreditMemo(Id(), "PI-1", Nov5, DocumentDate: Nov3))
            .ThenNumbers("PC-1");

    [Fact]
    public void P45_a_foreign_credit_memo_reverses_at_the_invoices_rate_even_after_a_back_dated_rate_change()
    {
        // [SCENARIO] P45: the invoice posted at 0.92; a rate of 0.95 set afterwards from 1 Nov must not leave a balance.
        var result = WithVendors()
            .GivenExecuted(
                CreateUsd(),
                UsdRate(new DateOnly(2026, 11, 1), 0.92m),
                new PostPurchaseInvoice(Id(), VendorV, "US-1", Nov3, Nov5, [Line(1m, 100.00m)], Currency: Usd),
                UsdRate(new DateOnly(2026, 11, 1), 0.95m))
            .When(CreditMemo("PI-1", Nov20))
            .ThenLines(
                (EstonianAccounts.Payables, 114.08m),
                (EstonianAccounts.Purchases, -92.00m),
                (EstonianAccounts.VatDeductible, -22.08m))
            .ThenLedgerBalances();

        Assert.Equal(0.92m, PostedCreditMemo(result).ExchangeRate);
        Assert.Equal(0m, Balance(result.Kernel, EstonianAccounts.Payables, VendorV));
        Assert.Equal(
            new decimal?[] { 124.00m, -100.00m, -24.00m },
            Assert.Single(result.Executed.JournalEntries).Lines.Select(l => l.SourceAmount?.Amount).ToArray());
    }

    [Fact]
    public void A_credit_memo_across_a_rate_change_reverses_the_tax_at_the_rate_that_was_charged()
    {
        // [SCENARIO] The invoice charged 24%; a new 25% row from 15 Nov must not change what the credit memo of 20 Nov
        // reverses (ADR 0005 item 10, as for sales).
        var result = WithVendor()
            .GivenExecuted(P21Invoice(), new SetTaxRate(Id(), EstonianTaxCategories.Standard, new DateOnly(2026, 11, 15), 25m))
            .When(CreditMemo("PI-1", Nov20))
            .ThenLines(
                (EstonianAccounts.Payables, 421.60m),
                (EstonianAccounts.Purchases, -300.00m),
                (OtherExpenses, -40.00m),
                (EstonianAccounts.VatDeductible, -81.60m));

        Assert.Equal(24m, Assert.Single(PostedCreditMemo(result).TaxLines).Rate);
    }

    [Fact]
    public void P46_the_same_vendor_credit_memo_number_twice_for_one_vendor_is_refused() =>
        WithVendor()
            .GivenExecuted(P21Invoice(), P21Invoice(vendorInvoiceNo: "A-1002"), CreditMemo("PI-1", Nov20, "KR-5"))
            .When(CreditMemo("PI-2", Nov20, " kr-5"))
            .ThenRefused(PurchaseErrors.CreditMemoDuplicateVendorCreditMemo, "vendorCreditMemoNo");

    [Fact]
    public void P46_credit_memos_without_a_vendor_number_never_collide() =>
        WithVendor()
            .GivenExecuted(P21Invoice(), P21Invoice(vendorInvoiceNo: "A-1002"), CreditMemo("PI-1", Nov20))
            .When(CreditMemo("PI-2", Nov20))
            .ThenNumbers("PC-2");

    [Fact]
    public void A_credit_memo_in_a_closed_period_is_refused_and_the_invoice_stays_uncredited()
    {
        var result = WithVendor()
            .GivenExecuted(P21Invoice(), new ClosePeriod(Id(), new DateOnly(2026, 11, 1)))
            .When(CreditMemo("PI-1", Nov20))
            .ThenRefused(PeriodErrorCodes.Closed);

        Assert.Null(result.Kernel.State<PurchaseInvoiceState>(PurchaseStreams.Invoice(Company, "PI-1"))?.CreditMemoNo);
        Assert.Equal(0L, result.Kernel.LastSequence(Company, PurchaseNumberSeries.CreditMemo));
    }
}
