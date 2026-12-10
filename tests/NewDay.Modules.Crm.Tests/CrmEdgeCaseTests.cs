using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Crm.Tests.CrmTestData;

namespace NewDay.Modules.Crm.Tests;

/// <summary>
/// Spec R53–R57: the edges the CRM scenarios imply. Rounding follows the currency's precision, not two
/// decimals; the quote's tax point is the quote date while the invoice's is its own; an invoice from a
/// quote in a closed period is refused and leaves the quote untouched; the order of steps in one plan
/// matters; a lost opportunity is as closed as a won one; and contacts are not de-duplicated.
/// </summary>
public sealed class CrmEdgeCaseTests
{
    private const string Jpy = "JPY";
    private static readonly StreamId Q = CrmStreams.Quote(Company, QuoteQ);
    private static readonly StreamId SI1 = SalesStreams.Invoice(Company, "SI-1");

    private static decimal Dec(string text) => decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

    private static CreateCurrency CreateJpy() => new(Id(), Jpy, "Japanese yen", 0);

    // --- R53: currency precision -------------------------------------------------------------------

    [Fact]
    public void R53_a_quote_in_a_currency_without_decimals_rounds_to_whole_units_half_away_from_zero()
    {
        // 3 × 33.5 = 100.5 → 101 and 1 × 10.5 → 11 (banker's rounding: 100 and 10; two decimals: 100.50 and 10.50).
        // Tax 24 %: 101 → 24.24 → 24; 11 → 2.64 → 3.
        var result = WithCustomer().GivenExecuted(CreateJpy()).When(NewQuote(lines: [Line(3m, 33.5m, "A"), Line(1m, 10.5m, "B")], currency: Jpy));

        var created = Assert.IsType<SalesQuoteCreated>(Assert.Single(result.Executed.Events).Event);
        Assert.Equal(new[] { 101m, 11m }, created.Lines.Select(l => l.Amount).ToArray());
        Assert.Equal(new[] { 24m, 3m }, created.Lines.Select(l => l.TaxAmount).ToArray());
        Assert.Equal((Jpy, 112m, 27m, 139m), (created.Currency, created.Net, created.Tax, created.Total));
    }

    [Fact]
    public void R53_an_opportunity_amount_finer_than_its_currency_is_refused()
    {
        var kernel = NewKernel(CreateJpy(), NewCompanyContact());

        Refused(Try(kernel, NewOpportunity(amount: 1.5m, currency: Jpy)), CrmErrors.OpportunityAmountInvalid, "amount");
        var accepted = Try(kernel, NewOpportunity(amount: 1500m, currency: Jpy));

        Assert.True(accepted.Committed, Json(accepted.Errors));
    }

    // --- R54: tax point ----------------------------------------------------------------------------

    [Theory]
    [InlineData("2025-06-30", 22, "66.00", "11.00", "427.00")]
    [InlineData("2025-07-01", 24, "72.00", "12.00", "434.00")]
    public void R54_a_quote_is_taxed_at_the_rate_valid_on_its_quote_date(string quoteDate, int rate, string tax1, string tax2, string total)
    {
        // The Estonian standard rate went from 22 % to 24 % on 1 July 2025.
        var create = new CreateSalesQuote(Id(), QuoteQ, CustomerC, Day(quoteDate), Day("2026-12-31"), R27Lines());

        var result = WithCustomer().When(create);

        var created = Assert.IsType<SalesQuoteCreated>(Assert.Single(result.Executed.Events).Event);
        Assert.All(created.Lines, l => Assert.Equal(rate, l.TaxRate));
        Assert.Equal(new[] { Dec(tax1), Dec(tax2) }, created.Lines.Select(l => l.TaxAmount).ToArray());
        Assert.Equal(Dec(total), created.Total);
    }

    [Fact]
    public void R54_an_invoice_after_a_rate_change_is_taxed_at_its_own_date_not_the_quotes()
    {
        // Open question 6: the quote keeps 22 % (total 427.00); the invoice of 5 Nov 2026 takes 24 % (434.00).
        var kernel = NewKernel(
            new CreateSalesQuote(Id(), QuoteQ, CustomerC, Day("2025-06-30"), Day("2026-12-31"), R27Lines()),
            Issue(),
            Accept(Day("2025-07-15")));

        var result = Try(kernel, InvoiceFromQuote());

        Assert.True(result.Committed, Json(result.Errors));
        var invoice = Assert.IsType<SalesInvoicePosted>(Assert.Single(result.Events, e => e.Stream == SI1).Event);
        Assert.All(invoice.Lines, l => Assert.Equal(24m, l.TaxRate));
        Assert.All(invoice.Lines, l => Assert.Equal(Nov5, l.TaxDate)); // the invoice's own tax point (open question 13)
        Assert.Equal((350.00m, 84.00m, 434.00m), (invoice.Net, invoice.Tax, invoice.Total));
        Assert.Equal(427.00m, State<SalesQuoteState>(kernel, Q)!.Total);
    }

    // --- R55: closed period ------------------------------------------------------------------------

    [Fact]
    public void R55_an_invoice_from_a_quote_in_a_closed_period_is_refused_and_leaves_the_quote_uninvoiced()
    {
        var kernel = NewKernel(NewQuote(), Issue(), Accept(Nov5), new ClosePeriod(Id(), new DateOnly(2026, 11, 1)));

        var result = Try(kernel, InvoiceFromQuote());

        Refused(result, PeriodErrorCodes.Closed);
        Assert.Empty(kernel.Journal);
        Assert.Equal(0L, kernel.LastSequence(Company, SalesNumberSeries.Invoice));
        Assert.Empty(EventsOf(kernel, Q).OfType<SalesQuoteInvoiced>());
        var quote = State<SalesQuoteState>(kernel, Q)!;
        Assert.Equal((QuoteStatus.Accepted, (string?)null), (quote.Status, quote.InvoiceNo));

        // The quote can still be invoiced in an open period.
        var december = Try(kernel, InvoiceFromQuote(postingDate: new DateOnly(2026, 12, 1)));
        Assert.True(december.Committed, Json(december.Errors));
        Assert.Equal("SI-1", State<SalesQuoteState>(kernel, Q)!.InvoiceNo);
    }

    [Fact]
    public void R55_quote_commands_are_not_stopped_by_a_closed_period()
    {
        // A quote posts nothing (R41), so a closed period does not block quoting, issuing or accepting in it.
        var kernel = NewKernel(new ClosePeriod(Id(), new DateOnly(2026, 11, 1)));

        foreach (var command in new Command[] { NewQuote(), Issue(), Accept(Nov5) })
        {
            var result = Try(kernel, command);
            Assert.True(result.Committed, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        }
    }

    // --- R56: order of steps in one plan -----------------------------------------------------------

    [Fact]
    public void R56_invoicing_before_accepting_in_one_plan_is_refused_and_commits_neither()
    {
        // Later steps see earlier ones (kernel K1), so the order matters: the invoice step meets a sent quote.
        var kernel = NewKernel(NewQuote(), Issue());
        var plan = new CommandPlan(Id(), [InvoiceFromQuote(), Accept(Nov5)]);

        var simulated = kernel.Simulate(TestContexts.Default, plan);
        var executed = kernel.Execute(TestContexts.Default, plan);

        Assert.Equal(Json(simulated.Errors), Json(executed.Errors));
        Refused(executed, CrmErrors.QuoteNotAccepted, "quoteId");
        Assert.Equal(QuoteStatus.Sent, State<SalesQuoteState>(kernel, Q)!.Status);
        Assert.Equal(0L, kernel.LastSequence(Company, SalesNumberSeries.Invoice));
        Assert.Empty(kernel.Journal);
    }

    // --- R57: closed opportunities, answered quotes, duplicates ------------------------------------

    [Fact]
    public void R57_a_lost_opportunity_cannot_be_moved_won_or_changed_until_reopened()
    {
        var o = CrmStreams.Opportunity(Company, OpportunityO);
        var kernel = NewKernel(NewCompanyContact(), NewOpportunity(), new LoseOpportunity(Id(), OpportunityO, Day("2026-11-20"), "Price"));

        Refused(Try(kernel, new MoveOpportunity(Id(), OpportunityO, "PROPOSAL")), CrmErrors.OpportunityClosed, "opportunityId");
        Refused(Try(kernel, new WinOpportunity(Id(), OpportunityO, Day("2026-11-21"))), CrmErrors.OpportunityClosed, "opportunityId");
        Refused(Try(kernel, new UpdateOpportunity(Id(), OpportunityO, Amount: 1m)), CrmErrors.OpportunityClosed, "opportunityId");

        Run(kernel, new ReopenOpportunity(Id(), OpportunityO));
        Run(kernel, new MoveOpportunity(Id(), OpportunityO, "PROPOSAL"));
        var state = State<OpportunityState>(kernel, o)!;
        Assert.Equal((OpportunityStatus.Open, "PROPOSAL", (string?)null), (state.Status, state.Stage, state.CloseReason));
    }

    [Fact]
    public void R57_an_accepted_quote_does_not_expire_and_a_draft_cannot_be_declined()
    {
        var accepted = NewKernel(NewQuote(), Issue(), Accept(Nov5));
        Refused(Try(accepted, new ExpireSalesQuote(Id(), QuoteQ, Day("2026-12-01"))), CrmErrors.QuoteNotSent, "quoteId");
        Assert.Equal(QuoteStatus.Accepted, State<SalesQuoteState>(accepted, Q)!.Status);

        var draft = NewKernel(NewQuote());
        Refused(Try(draft, new DeclineSalesQuote(Id(), QuoteQ, Day("2026-11-21"), "No")), CrmErrors.QuoteNotSent, "quoteId");
    }

    [Fact]
    public void R57_two_contacts_with_the_same_name_and_registration_number_are_both_kept()
    {
        // Duplicate detection is not in this slice: a second contact with another id is a new contact.
        var second = Guid.NewGuid();
        var kernel = NewKernel(NewCompanyContact());

        var result = Try(kernel, NewCompanyContact(second));

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Equal("Põhja Puit OÜ", State<ContactState>(kernel, CrmStreams.Contact(Company, second))!.Name);
        Assert.Equal("Põhja Puit OÜ", State<ContactState>(kernel, CrmStreams.Contact(Company, ContactK))!.Name);
    }

    [Fact]
    public void R57_the_same_party_id_as_customer_and_as_vendor_is_two_links()
    {
        // A party ref is kind plus id; unlinking the vendor leaves the customer link.
        var kernel = NewKernel(
            NewCompanyContact(),
            new LinkContactParty(Id(), ContactK, CrmPartyKinds.Customer, CustomerC),
            new LinkContactParty(Id(), ContactK, CrmPartyKinds.Vendor, CustomerC));

        Run(kernel, new UnlinkContactParty(Id(), ContactK, CrmPartyKinds.Vendor, CustomerC));

        Assert.Equal(
            new[] { new PartyRef(CrmPartyKinds.Customer, CustomerC.ToString("D")) },
            State<ContactState>(kernel, CrmStreams.Contact(Company, ContactK))!.Parties.ToArray());
    }
}
