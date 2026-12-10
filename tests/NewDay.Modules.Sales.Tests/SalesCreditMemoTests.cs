using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Slice 1 spec V4: sales.post-credit-memo is the compensating command of sales.post-invoice (design
/// rule 4). It credits a posted invoice in full, once, with the invoice's lines reversed at the
/// invoice's tax rates and exchange rate, so the customer's balance from the invoice goes back to zero
/// exactly, even when rates changed in between.
/// </summary>
public sealed class SalesCreditMemoTests
{
    private static Scenario WithSi1() => WithCustomer().GivenExecuted(V1Invoice());

    private static SalesCreditMemoPosted Sc1Posted() => new(
        "SC-1",
        "SI-1",
        CustomerC,
        CustomerName,
        Nov5,
        Nov5,
        Nov5,
        Eur,
        1m,
        350.00m,
        84.00m,
        434.00m,
        434.00m,
        EstonianAccounts.Receivables,
        SalesInvoiceTests.V1Posted().Lines,
        [new PostedTaxLine(2, EstonianTaxCategories.Standard, TaxTreatment.Normal, 24m, StandardRateFrom, Nov5, 350.00m, 84.00m, 350.00m, 84.00m, EstonianAccounts.VatPayable)],
        PartySnapshotTests.C1, // party-snapshot spec S9: SI-1's snapshot
        PostingGroup: EstonianPostingGroups.Domestic); // explain-palette-et decision 2: the group and terms as posted

    [Fact]
    public void V4_crediting_SI_1_in_full_posts_SC_1_linked_to_SI_1_with_positive_amounts_and_reversing_lines()
    {
        // [SCENARIO] V4: the credit memo prints positive amounts like the invoice; its entry is the
        // invoice's entry negated line by line (same accounts, the receivable still names the customer).
        // Credited on the invoice's own date, so every date of the two documents is 5 Nov.
        var result = WithSi1()
            .When(CreditMemo("SI-1", Nov5))
            .ThenEventsIn(SalesStreams.CreditMemo(Company, "SC-1"), Sc1Posted())
            .ThenEventsIn(SalesStreams.Invoice(Company, "SI-1"), new SalesInvoiceCredited("SI-1", "SC-1"))
            .ThenNumbers("SC-1")
            .ThenLines(
                (EstonianAccounts.Receivables, -434.00m),
                (EstonianAccounts.Revenue, 350.00m),
                (EstonianAccounts.VatPayable, 84.00m))
            .ThenState(SalesStreams.Invoice(Company, "SI-1"), new SalesInvoiceState(SalesInvoiceTests.V1Posted(), "SC-1"))
            .ThenState(SalesStreams.CreditMemo(Company, "SC-1"), new SalesCreditMemoState(Sc1Posted()))
            .ThenLedgerBalances();

        Assert.Equal(2, result.Executed.Events.Count);
        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal("SC-1", entry.DocumentNo);
        Assert.Equal(Nov5, entry.PostingDate);
        Assert.Equal(SalesStreams.Party(CustomerC), entry.Lines[0].Party);
        Assert.Null(entry.Lines[1].Party);
        Assert.Null(entry.Lines[2].Party);
    }

    [Fact]
    public void V4_after_the_credit_memo_the_customers_receivable_balance_is_zero()
    {
        // [SCENARIO] V4 "customer balance back to 0": the party lines on 1200 of SI-1 and SC-1 cancel out.
        var kernel = NewKernel(null, NewCustomer(), V1Invoice());

        Run(kernel, TestContexts.Default, CreditMemo("SI-1", new DateOnly(2026, 11, 20)));

        var customerLines = kernel.Journal
            .SelectMany(e => e.Entry.Lines)
            .Where(l => l.Account == EstonianAccounts.Receivables && l.Party == SalesStreams.Party(CustomerC))
            .ToArray();
        Assert.Equal(2, customerLines.Length);
        Assert.Equal(0m, customerLines.Sum(l => l.Amount.Amount));
        Assert.Equal(0m, LedgerAssert.TrialBalance(kernel)[EstonianAccounts.Receivables]);
        LedgerAssert.Balanced(kernel);
    }

    [Fact]
    public void A_later_credit_memo_posts_on_its_own_date_and_negates_every_invoice_line()
    {
        var kernel = NewKernel(null, NewCustomer(), V1Invoice());
        var invoice = Entry(kernel, "SI-1").Entry;

        var result = Run(kernel, TestContexts.Default, CreditMemo("SI-1", new DateOnly(2026, 11, 20)));

        var entry = Assert.Single(result.JournalEntries);
        Assert.Equal(new DateOnly(2026, 11, 20), entry.PostingDate);
        AssertNegated(invoice, entry);
        var posted = Assert.IsType<SalesCreditMemoPosted>(Assert.Single(result.Events, e => e.Event is SalesCreditMemoPosted).Event);
        Assert.Equal(new DateOnly(2026, 11, 20), posted.PostingDate);
        Assert.Equal(new DateOnly(2026, 11, 20), posted.DocumentDate);
    }

    [Fact]
    public void A_credit_memo_across_a_vat_rate_change_reverses_exactly_what_the_invoice_charged()
    {
        // [SCENARIO] ADR 0005 item 10: the standard rate rises to 25% from 10 Nov; a credit memo on 20 Nov
        // must still take back 24%, or the customer would get back more VAT than they paid.
        var kernel = NewKernel(null, NewCustomer(), V1Invoice(), new SetTaxRate(Id(), EstonianTaxCategories.Standard, new DateOnly(2026, 11, 10), 25m));
        var invoice = Entry(kernel, "SI-1").Entry;

        var result = Run(kernel, TestContexts.Default, CreditMemo("SI-1", new DateOnly(2026, 11, 20)));

        AssertNegated(invoice, Assert.Single(result.JournalEntries));
        var posted = Assert.IsType<SalesCreditMemoPosted>(Assert.Single(result.Events, e => e.Event is SalesCreditMemoPosted).Event);
        var tax = Assert.Single(posted.TaxLines);
        Assert.Equal(24m, tax.Rate);
        Assert.Equal(StandardRateFrom, tax.RateValidFrom);
        Assert.Equal(84.00m, tax.Amount);
        Assert.Equal(84.00m, posted.Tax);
        Assert.Equal(434.00m, posted.TotalAccounting);
    }

    [Fact]
    public void A_credit_memo_of_a_foreign_currency_invoice_reverses_at_the_invoices_exchange_rate()
    {
        // [SCENARIO] A USD invoice posted at 0.92; the rate moves to 0.95 before the credit memo. Reversing at
        // the new rate would leave a residue on the customer's account; the credit memo takes back exactly
        // the EUR the invoice booked, and its source amounts are the USD ones negated.
        var kernel = NewKernel(
            null,
            NewCustomer(),
            CreateUsd(),
            UsdRate(new DateOnly(2026, 11, 1), 0.92m),
            V1Invoice() with { Currency = Usd, Lines = [Line(1m, 100.00m)] },
            UsdRate(new DateOnly(2026, 11, 10), 0.95m));
        var invoice = Entry(kernel, "SI-1").Entry;

        var result = Run(kernel, TestContexts.Default, CreditMemo("SI-1", new DateOnly(2026, 11, 20)));

        var entry = Assert.Single(result.JournalEntries);
        AssertNegated(invoice, entry);
        Assert.Equal(
            new[] { (EstonianAccounts.Receivables, -114.08m), (EstonianAccounts.Revenue, 92.00m), (EstonianAccounts.VatPayable, 22.08m) },
            AccountsAndAmounts(entry));
        Assert.Equal(
            new decimal?[] { -124.00m, 100.00m, 24.00m },
            entry.Lines.Select(l => l.SourceAmount?.Amount).ToArray());
        Assert.All(entry.Lines, l => Assert.Equal(Usd, l.SourceAmount?.Currency.Code));
        var posted = Assert.IsType<SalesCreditMemoPosted>(Assert.Single(result.Events, e => e.Event is SalesCreditMemoPosted).Event);
        Assert.Equal(Usd, posted.Currency);
        Assert.Equal(0.92m, posted.ExchangeRate);
        Assert.Equal(124.00m, posted.Total);
        Assert.Equal(114.08m, posted.TotalAccounting);
        Assert.Equal(0m, LedgerAssert.TrialBalance(kernel)[EstonianAccounts.Receivables]);
    }

    [Fact]
    public void Credit_memos_are_numbered_SC_1_SC_2_without_gaps()
    {
        var kernel = NewKernel(null, NewCustomer(), V1Invoice(), V1Invoice());

        var first = Run(kernel, TestContexts.Default, CreditMemo("SI-2", Nov5));
        var refused = kernel.Execute(TestContexts.Default, CommandPlan.Of(CreditMemo("SI-2", Nov5)));
        var second = Run(kernel, TestContexts.Default, CreditMemo("SI-1", Nov5));

        Assert.False(refused.Succeeded);
        Assert.Equal("SC-1", Assert.Single(first.Numbers).Value);
        Assert.Equal("SC-2", Assert.Single(second.Numbers).Value);
        Assert.Equal("SC-1", kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-2"))?.CreditMemoNo);
        Assert.Equal("SC-2", kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-1"))?.CreditMemoNo);
        Assert.Equal(2L, kernel.LastSequence(Company, SalesNumberSeries.CreditMemo));
    }

    [Theory]
    [InlineData("SI-99")]
    [InlineData("SI/1")]
    [InlineData("")]
    [InlineData("  ")]
    public void Crediting_an_invoice_number_that_was_never_posted_is_refused(string invoiceNo) =>
        // [SCENARIO] The number is caller input and part of a stream key; a '/' or a blank must be a typed
        // refusal, not a crash.
        WithSi1()
            .When(CreditMemo(invoiceNo, Nov5))
            .ThenRefused(SalesErrors.InvoiceNotFound, "invoiceNo");

    [Fact]
    public void An_invoice_can_be_credited_only_once()
    {
        // [SCENARIO] A second full credit would pay the customer back twice.
        var result = WithSi1()
            .GivenExecuted(CreditMemo("SI-1", Nov5))
            .When(CreditMemo("SI-1", Nov5))
            .ThenRefused(SalesErrors.InvoiceAlreadyCredited, "invoiceNo");

        Assert.Equal(1L, result.Kernel.LastSequence(Company, SalesNumberSeries.CreditMemo));
    }

    [Fact]
    public void A_credit_memo_dated_before_its_invoice_is_refused() =>
        WithSi1()
            .When(CreditMemo("SI-1", new DateOnly(2026, 11, 4)))
            .ThenRefused(SalesErrors.CreditMemoBeforeInvoice, "postingDate");

    private static void AssertNegated(JournalEntry invoice, JournalEntry creditMemo)
    {
        Assert.Equal(invoice.Lines.Count, creditMemo.Lines.Count);
        for (var i = 0; i < invoice.Lines.Count; i++)
        {
            var original = invoice.Lines[i];
            var reversed = creditMemo.Lines[i];
            Assert.Equal(original.Account, reversed.Account);
            Assert.Equal(-original.Amount.Amount, reversed.Amount.Amount);
            Assert.Equal(original.Amount.Currency, reversed.Amount.Currency);
            Assert.Equal(original.Party, reversed.Party);
            Assert.Equal(original.Dimensions, reversed.Dimensions);
        }
    }
}
