using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Sales;
using static NewDay.Modules.Crm.Tests.CrmTestData;

namespace NewDay.Modules.Crm.Tests;

/// <summary>
/// Spec R37–R40: an accepted quote proposes a sales invoice that the user simulates and commits through
/// the existing <c>sales.post-invoice</c>, with the quote's id. The CRM module defaults the lines, currency
/// and reference from the quote, refuses an invoice the quote does not allow, and links the quote to the
/// invoice in the same commit. The invoice links back to the quote.
/// </summary>
public sealed class QuoteInvoiceTests
{
    private static readonly StreamId Q = CrmStreams.Quote(Company, QuoteQ);
    private static readonly StreamId SI1 = SalesStreams.Invoice(Company, "SI-1");

    private static readonly Command[] AcceptedQ = [NewQuote(reference: "RFQ-7"), Issue(), Accept(Day("2026-11-05"))];

    [Fact]
    public void R37_an_invoice_from_an_accepted_quote_gets_the_quotes_lines_and_totals()
    {
        var result = WithCustomer()
            .GivenExecuted(AcceptedQ)
            .When(InvoiceFromQuote())
            .ThenNumbers("SI-1")
            .ThenLines((EstonianAccounts.Receivables, 434.00m), (EstonianAccounts.Revenue, -350.00m), (EstonianAccounts.VatPayable, -84.00m))
            .ThenLedgerBalances();

        var invoice = Assert.IsType<SalesInvoicePosted>(Assert.Single(result.Executed.Events, e => e.Stream == SI1).Event);
        Assert.Equal(QuoteQ, invoice.QuoteId);
        Assert.Equal("RFQ-7", invoice.Reference);
        Assert.Equal((350.00m, 84.00m, 434.00m, Eur), (invoice.Net, invoice.Tax, invoice.Total, invoice.Currency));
        Assert.Equal(
            new[] { ("Consulting", 3m, 100.00m, 300.00m, 72.00m), ("Travel", 1m, 50.00m, 50.00m, 12.00m) },
            invoice.Lines.Select(l => (l.Description, l.Quantity, l.UnitPrice, l.Amount, l.TaxAmount)).ToArray());

        // The step's command is the command as decided, after the defaulter: the lines the user simulated.
        var decided = Assert.IsType<PostSalesInvoice>(Assert.Single(result.Executed.Steps).Command);
        JsonEqual(R27Lines(), decided.Lines);
    }

    [Fact]
    public void R37_the_quote_records_the_invoice_in_the_same_commit()
    {
        var result = WithCustomer()
            .GivenExecuted(AcceptedQ)
            .When(InvoiceFromQuote())
            .ThenEventsIn(Q, new SalesQuoteInvoiced(QuoteQ, "SI-1"));

        var quote = result.Kernel.State<SalesQuoteState>(Q)!;
        Assert.Equal(("SI-1", QuoteStatus.Accepted), (quote.InvoiceNo, quote.Status));
    }

    [Fact]
    public void R37_the_proposal_helper_is_the_invoice_command_with_the_quote_and_no_lines()
    {
        var kernel = NewKernel(AcceptedQ);
        var quote = State<SalesQuoteState>(kernel, Q)!;
        var commandId = Id();

        var proposal = SalesQuotes.InvoiceProposal(quote, commandId, Nov5);

        JsonEqual(new PostSalesInvoice(commandId, CustomerC, Nov5, [], QuoteId: QuoteQ), proposal);
        var executed = Try(kernel, proposal);
        Assert.True(executed.Committed, Json(executed.Errors));
        Assert.Equal("SI-1", State<SalesQuoteState>(kernel, Q)!.InvoiceNo);
    }

    [Fact]
    public void R37_a_foreign_currency_quote_becomes_an_invoice_in_that_currency_at_the_posting_dates_rate()
    {
        // The quote needs no rate; the invoice does, and posts in EUR at it (slice 1 V7: 100 USD at 0.92).
        var kernel = NewKernel(CreateUsd(), UsdRate(Day("2026-01-01"), 0.92m), NewQuote(lines: [Line(1m, 100.00m)], currency: Usd), Issue(), Accept(Nov5));

        var result = Try(kernel, InvoiceFromQuote());

        Assert.True(result.Committed, Json(result.Errors));
        var invoice = Assert.IsType<SalesInvoicePosted>(Assert.Single(result.Events, e => e.Stream == SI1).Event);
        Assert.Equal((Usd, 100.00m, 24.00m, 124.00m, 114.08m), (invoice.Currency, invoice.Net, invoice.Tax, invoice.Total, invoice.TotalAccounting));
    }

    [Fact]
    public void R38_accepting_and_invoicing_in_one_plan_simulates_with_a_number_hint_and_commits_both()
    {
        var kernel = NewKernel(NewQuote(), Issue());
        var plan = new CommandPlan(Id(), [Accept(Day("2026-11-05")), InvoiceFromQuote()]);
        var logBefore = kernel.Log.Count;

        var simulated = kernel.Simulate(TestContexts.Default, plan);

        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Equal(2, simulated.Steps.Count);
        Assert.Equal(new[] { "SI-1" }, simulated.Numbers.Select(n => n.Value).ToArray());
        Assert.Equal(logBefore, kernel.Log.Count);
        Assert.Empty(kernel.Journal);
        Assert.Equal(QuoteStatus.Sent, State<SalesQuoteState>(kernel, Q)!.Status);

        var executed = kernel.Execute(TestContexts.Default, plan);

        Assert.True(executed.Committed, Json(executed.Errors));
        Assert.Equal(Json(simulated.Events), Json(executed.Events));
        var quote = State<SalesQuoteState>(kernel, Q)!;
        Assert.Equal((QuoteStatus.Accepted, "SI-1"), (quote.Status, quote.InvoiceNo));
        Assert.Single(kernel.Journal);
    }

    [Fact]
    public void R39_an_invoice_from_a_quote_that_is_not_accepted_is_refused_with_accept_as_the_next_step()
    {
        var result = WithCustomer().GivenExecuted(NewQuote(), Issue()).When(InvoiceFromQuote()).ThenRefused(CrmErrors.QuoteNotAccepted, "quoteId");

        Assert.Equal("sales.accept-quote", Assert.Single(result.Executed.Errors).Suggestion?.Command);
        Assert.Empty(result.Executed.Numbers);
        Assert.Empty(result.Kernel.Journal);
    }

    [Fact]
    public void R39_a_draft_quote_cannot_be_invoiced() =>
        WithCustomer().GivenExecuted(NewQuote()).When(InvoiceFromQuote()).ThenRefused(CrmErrors.QuoteNotAccepted, "quoteId");

    [Fact]
    public void R39_a_quote_is_invoiced_once()
    {
        var kernel = NewKernel([.. AcceptedQ, InvoiceFromQuote()]);

        var again = Try(kernel, InvoiceFromQuote());

        Refused(again, CrmErrors.QuoteAlreadyInvoiced, "quoteId");
        Assert.Empty(again.Numbers);
        Assert.Single(kernel.Journal);
        Assert.Equal(1L, kernel.NumberSeries()[SalesNumberSeries.Invoice]);
    }

    [Fact]
    public void R39_an_invoice_to_another_customer_is_refused() =>
        WithCustomer()
            .GivenExecuted([NewCustomer(CustomerD, "Beta AS"), .. AcceptedQ])
            .When(InvoiceFromQuote(customerId: CustomerD))
            .ThenRefused(CrmErrors.QuoteCustomerMismatch, "customerId");

    [Fact]
    public void R39_an_invoice_in_another_currency_is_refused() =>
        WithCustomer()
            .GivenExecuted([CreateUsd(), UsdRate(Day("2026-01-01"), 0.92m), .. AcceptedQ])
            .When(InvoiceFromQuote(currency: Usd))
            .ThenRefused(CrmErrors.QuoteCurrencyMismatch, "currency");

    [Fact]
    public void R39_an_invoice_from_an_unknown_quote_is_refused() =>
        WithCustomer().When(InvoiceFromQuote(quoteId: Guid.NewGuid())).ThenRefused(CrmErrors.QuoteNotFound, "quoteId");

    [Fact]
    public void R39_a_quote_of_another_company_is_not_found()
    {
        // Quotes are keyed by company; the same quote id in another company of the tenant is another quote.
        var other = TestContexts.Default with { Company = new CompanyId(new Guid("00000000-0000-0000-0000-0000000000c2")) };
        var kernel = NewKernel(AcceptedQ);
        Given(kernel, other, new Finance.CreateCompany(Id(), other.Company.Value, "Other OÜ", "87654321", Eur, "EE", new DateOnly(2026, 1, 1)), ApplyPack(), NewCustomer());

        var result = kernel.Execute(other, CommandPlan.Of(InvoiceFromQuote()));

        Refused(result, CrmErrors.QuoteNotFound, "quoteId");
    }

    [Fact]
    public void R40_lines_given_by_the_user_win_over_the_quotes_and_the_invoice_still_links_to_it()
    {
        var edited = new[] { Line(3m, 100.00m, "Consulting") };

        var result = WithCustomer()
            .GivenExecuted(AcceptedQ)
            .When(InvoiceFromQuote(lines: edited))
            .ThenLines((EstonianAccounts.Receivables, 372.00m), (EstonianAccounts.Revenue, -300.00m), (EstonianAccounts.VatPayable, -72.00m))
            .ThenEventsIn(Q, new SalesQuoteInvoiced(QuoteQ, "SI-1"));

        var invoice = Assert.IsType<SalesInvoicePosted>(Assert.Single(result.Executed.Events, e => e.Stream == SI1).Event);
        Assert.Equal(QuoteQ, invoice.QuoteId);
        Assert.Single(invoice.Lines);
    }

    [Fact]
    public void R40_a_reference_given_by_the_user_wins_over_the_quotes()
    {
        var command = InvoiceFromQuote() with { Reference = "PO-123" };

        var result = WithCustomer().GivenExecuted(AcceptedQ).When(command);

        var invoice = Assert.IsType<SalesInvoicePosted>(Assert.Single(result.Executed.Events, e => e.Stream == SI1).Event);
        Assert.Equal("PO-123", invoice.Reference);
    }

    [Fact]
    public void An_invoice_without_a_quote_is_unchanged_by_the_crm_module()
    {
        // The CRM hooks act only on invoices that name a quote: slice 1 V1 still posts exactly as before.
        var result = WithCustomer()
            .When(new PostSalesInvoice(Id(), CustomerC, Nov5, R27Lines()))
            .ThenLines((EstonianAccounts.Receivables, 434.00m), (EstonianAccounts.Revenue, -350.00m), (EstonianAccounts.VatPayable, -84.00m));

        var invoice = Assert.IsType<SalesInvoicePosted>(Assert.Single(result.Executed.Events).Event);
        Assert.Null(invoice.QuoteId);
    }

    [Fact]
    public void An_invoice_without_a_quote_and_without_lines_is_still_refused_as_before() =>
        WithCustomer().When(new PostSalesInvoice(Id(), CustomerC, Nov5, [])).ThenRefused(SalesErrors.InvoiceNoLines, "lines");

    [Fact]
    public void Crediting_an_invoice_from_a_quote_leaves_the_quote_invoiced()
    {
        // Spec "not in this slice": re-invoicing a quote after its invoice was credited.
        var kernel = NewKernel([.. AcceptedQ, InvoiceFromQuote()]);

        Run(kernel, new PostSalesCreditMemo(Id(), "SI-1", Nov5));

        Assert.Equal("SI-1", State<SalesQuoteState>(kernel, Q)!.InvoiceNo);
        Refused(Try(kernel, InvoiceFromQuote()), CrmErrors.QuoteAlreadyInvoiced, "quoteId");
    }
}
