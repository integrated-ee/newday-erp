using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Crm.Tests.CrmTestData;

namespace NewDay.Modules.Crm.Tests;

/// <summary>
/// Spec R27–R36: quotes are sales documents with sales invoice lines, calculated like an invoice (line
/// amount rounded half away from zero, tax per line by the tax engine for the quote date), event-sourced,
/// never posted. Draft → sent (number from series SQ at the first issue) → accepted, declined or expired;
/// a revision keeps the number and shows as SQ-1/2.
/// </summary>
public sealed class QuoteTests
{
    private static readonly StreamId Q = CrmStreams.Quote(Company, QuoteQ);

    private static QuotedLine QLine(int no, string description, decimal quantity, decimal price, decimal amount, decimal rate, decimal tax, string category = EstonianTaxCategories.Standard) =>
        new(no, description, quantity, price, amount, EstonianPostingGroups.Services, category, rate, tax, null);

    private static QuotedLine[] R27Quoted() => [QLine(1, "Consulting", 3m, 100.00m, 300.00m, 24m, 72.00m), QLine(2, "Travel", 1m, 50.00m, 50.00m, 24m, 12.00m)];

    private static SalesQuoteCreated R27Created(Guid? contact = null, Guid? opportunity = null, string? reference = null) =>
        new(QuoteQ, CustomerC, CustomerName, Nov5, Nov30, Eur, reference, contact, opportunity, R27Quoted(), 350.00m, 84.00m, 434.00m);

    private static SalesQuoteState Draft() =>
        new(QuoteQ, QuoteStatus.Draft, null, 1, CustomerC, CustomerName, Nov5, Nov30, Eur, null, null, null, R27Quoted(), 350.00m, 84.00m, 434.00m, null, null, null);

    private static void AssertNoLedgerAndNoInvoiceNumber(ScenarioResultLike result)
    {
        Assert.Empty(result.JournalEntries);
        Assert.DoesNotContain(result.Numbers, n => n.Series == SalesNumberSeries.Invoice);
    }

    // --- R27–R30: create ---------------------------------------------------------------------------

    [Fact]
    public void R27_a_draft_quote_is_calculated_like_an_invoice_and_posts_nothing()
    {
        var result = WithCustomer()
            .When(NewQuote())
            .ThenEvents(R27Created())
            .ThenState(Q, Draft());

        Assert.Empty(result.Executed.JournalEntries);
        Assert.Empty(result.Executed.Numbers); // a draft has no number (design doc: drafts show the next number only as a hint)
        Assert.Empty(result.Kernel.Journal);
    }

    [Fact]
    public void R27_a_quote_names_its_contact_opportunity_and_reference() =>
        WithOpportunity()
            .When(NewQuote(contactId: PersonP, opportunityId: OpportunityO, reference: "RFQ-7"))
            .ThenEvents(R27Created(PersonP, OpportunityO, "RFQ-7"));

    [Fact]
    public void R28_unknown_dimension_values_are_refused_like_on_an_invoice()
    {
        // Dimension values are checked like an invoice's (the finance dimension codes) and kept on the line.
        var result = WithCustomer().When(NewQuote(lines: [new SalesLine("Consulting", 1m, 10m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard, [new DimensionValueRef("UNKNOWN-DIM", "X")])]));

        Assert.False(result.Executed.Succeeded);
        Assert.All(result.Executed.Errors, e => Assert.StartsWith("dimension.", e.Code, StringComparison.Ordinal));
        Assert.Contains(result.Executed.Errors, e => e.Field != null && e.Field.StartsWith("lines[0].dimensions", StringComparison.Ordinal));
    }

    [Fact]
    public void R28_a_quote_without_lines_is_refused() =>
        WithCustomer().When(NewQuote(lines: [])).ThenRefused(CrmErrors.QuoteNoLines, "lines");

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("0.0000001")]
    [InlineData("1000000000000")]
    public void R28_a_quantity_not_above_zero_too_fine_or_too_large_is_refused(string quantity) =>
        WithCustomer()
            .When(NewQuote(lines: [Line(decimal.Parse(quantity, System.Globalization.CultureInfo.InvariantCulture), 10m)]))
            .ThenRefused(CrmErrors.QuoteQuantityInvalid, "lines[0].quantity");

    [Fact]
    public void R28_a_negative_unit_price_is_refused() =>
        WithCustomer().When(NewQuote(lines: [Line(1m, -1m)])).ThenRefused(CrmErrors.QuoteUnitPriceInvalid, "lines[0].unitPrice");

    [Fact]
    public void R28_a_line_without_a_description_is_refused_on_that_line() =>
        WithCustomer().When(NewQuote(lines: [Line(1m, 10m), Line(1m, 10m, description: " ")])).ThenRefused(CrmErrors.QuoteDescriptionRequired, "lines[1].description");

    [Fact]
    public void R28_a_quote_to_an_unknown_customer_is_refused() =>
        WithCustomer().When(NewQuote(customerId: Guid.NewGuid())).ThenRefused(SalesErrors.CustomerNotFound, "customerId");

    [Fact]
    public void R28_a_valid_until_date_before_the_quote_date_is_refused() =>
        WithCustomer()
            .When(new CreateSalesQuote(Id(), QuoteQ, CustomerC, Nov5, Day("2026-11-04"), R27Lines()))
            .ThenRefused(CrmErrors.QuoteValidUntilBeforeQuoteDate, "validUntil");

    [Fact]
    public void R28_a_quote_valid_only_on_its_own_date_is_accepted() =>
        WithCustomer()
            .When(new CreateSalesQuote(Id(), QuoteQ, CustomerC, Nov5, Nov5, R27Lines()))
            .ThenState(Q, Draft() with { ValidUntil = Nov5 });

    [Fact]
    public void R28_an_unknown_tax_category_is_refused_with_a_tax_code_on_the_line()
    {
        var result = WithCustomer().When(NewQuote(lines: [Line(1m, 10m, taxCategory: "NO-SUCH-CATEGORY")]));

        Assert.False(result.Executed.Succeeded);
        var error = Assert.Single(result.Executed.Errors);
        Assert.StartsWith("tax.", error.Code, StringComparison.Ordinal);
        Assert.Equal("lines[0].taxCategory", error.Field);
    }

    [Fact]
    public void R28_an_unknown_contact_or_opportunity_is_refused()
    {
        WithCustomer().When(NewQuote(contactId: Guid.NewGuid())).ThenRefused(CrmErrors.ContactNotFound, "contactId");
        WithCustomer().When(NewQuote(opportunityId: Guid.NewGuid())).ThenRefused(CrmErrors.OpportunityNotFound, "opportunityId");
    }

    [Fact]
    public void R28_a_quote_id_already_used_is_refused() =>
        WithCustomer().GivenExecuted(NewQuote()).When(NewQuote()).ThenRefused(CrmErrors.QuoteExists, "quoteId");

    [Fact]
    public void R28_an_empty_quote_id_is_refused() =>
        WithCustomer().When(NewQuote(Guid.Empty)).ThenRefused(CrmErrors.QuoteIdRequired, "quoteId");

    [Fact]
    public void R28_every_line_error_is_reported_at_once()
    {
        var result = WithCustomer().When(NewQuote(lines: [Line(0m, 10m), Line(1m, -1m)]));

        Assert.Contains(result.Executed.Errors, e => e.Code == CrmErrors.QuoteQuantityInvalid && e.Field == "lines[0].quantity");
        Assert.Contains(result.Executed.Errors, e => e.Code == CrmErrors.QuoteUnitPriceInvalid && e.Field == "lines[1].unitPrice");
    }

    [Fact]
    public void R29_tax_is_rounded_per_line_like_an_invoice()
    {
        // [SCENARIO] R29 = slice 1 V3: 0.15 × 24 % = 0.036 → 0.04 per line, 0.12 in all (not 0.108 → 0.11).
        var result = WithCustomer().When(NewQuote(lines: [Line(1m, 0.15m, "A"), Line(1m, 0.15m, "B"), Line(1m, 0.15m, "C")]));

        var created = Assert.IsType<SalesQuoteCreated>(Assert.Single(result.Executed.Events).Event);
        Assert.Equal(new[] { 0.04m, 0.04m, 0.04m }, created.Lines.Select(l => l.TaxAmount).ToArray());
        Assert.Equal((0.45m, 0.12m, 0.57m), (created.Net, created.Tax, created.Total));
    }

    [Fact]
    public void R29_line_amounts_round_half_away_from_zero_to_the_currency_precision()
    {
        // 3 × 0.335 = 1.005 → 1.01 (banker's rounding would give 1.00).
        var result = WithCustomer().When(NewQuote(lines: [Line(3m, 0.335m)]));

        var created = Assert.IsType<SalesQuoteCreated>(Assert.Single(result.Executed.Events).Event);
        Assert.Equal(1.01m, created.Lines[0].Amount);
        Assert.Equal(0.24m, created.Lines[0].TaxAmount);
    }

    [Fact]
    public void R29_the_rate_of_each_category_is_the_one_valid_on_the_quote_date()
    {
        var result = WithCustomer().When(NewQuote(lines: [Line(1m, 100m, "Room", EstonianTaxCategories.Accommodation), Line(1m, 100m, "Book", EstonianTaxCategories.Reduced9), Line(1m, 100m, "Export", EstonianTaxCategories.Zero)]));

        var created = Assert.IsType<SalesQuoteCreated>(Assert.Single(result.Executed.Events).Event);
        Assert.Equal(new[] { 13m, 9m, 0m }, created.Lines.Select(l => l.TaxRate).ToArray());
        Assert.Equal(new[] { 13.00m, 9.00m, 0m }, created.Lines.Select(l => l.TaxAmount).ToArray());
        Assert.Equal(22.00m, created.Tax);
    }

    [Fact]
    public void R30_a_foreign_currency_quote_needs_no_exchange_rate()
    {
        var result = WithCustomer().GivenExecuted(CreateUsd()).When(NewQuote(lines: [Line(1m, 100.00m)], currency: Usd));

        var created = Assert.IsType<SalesQuoteCreated>(Assert.Single(result.Executed.Events).Event);
        Assert.Equal((Usd, 100.00m, 24.00m, 124.00m), (created.Currency, created.Net, created.Tax, created.Total));
    }

    [Fact]
    public void R30_an_unknown_currency_is_refused_with_the_finance_code() =>
        WithCustomer().When(NewQuote(currency: "XYZ")).ThenRefused(FinanceErrors.CurrencyNotFound, "currency");

    [Fact]
    public void R30_the_base_currency_code_is_the_same_as_none() =>
        WithCustomer().When(NewQuote(currency: Eur)).ThenEvents(R27Created());

    // --- R31: update -------------------------------------------------------------------------------

    [Fact]
    public void R31_updating_a_draft_carries_the_whole_new_content_and_totals()
    {
        var lines = new[] { Line(2m, 100.00m, "Consulting") };

        WithCustomer()
            .GivenExecuted(NewQuote())
            .When(new UpdateSalesQuote(Id(), QuoteQ, Lines: lines, Reference: "RFQ-7"))
            .ThenEvents(new SalesQuoteUpdated(QuoteQ, CustomerC, CustomerName, Nov5, Nov30, Eur, "RFQ-7", null, null, [QLine(1, "Consulting", 2m, 100.00m, 200.00m, 24m, 48.00m)], 200.00m, 48.00m, 248.00m))
            .ThenState(Q, Draft() with { Reference = "RFQ-7", Lines = [QLine(1, "Consulting", 2m, 100.00m, 200.00m, 24m, 48.00m)], Net = 200.00m, Tax = 48.00m, Total = 248.00m });
    }

    [Fact]
    public void R31_an_update_that_changes_nothing_emits_nothing()
    {
        var result = WithCustomer().GivenExecuted(NewQuote()).When(new UpdateSalesQuote(Id(), QuoteQ, Lines: R27Lines(), ValidUntil: Nov30));

        Assert.True(result.Executed.Succeeded, Json(result.Executed.Errors));
        Assert.Empty(result.Executed.Events);
    }

    [Fact]
    public void R31_an_update_to_another_customer_takes_its_name() =>
        WithCustomer()
            .GivenExecuted(NewCustomer(CustomerD, "Beta AS"), NewQuote())
            .When(new UpdateSalesQuote(Id(), QuoteQ, CustomerId: CustomerD))
            .ThenState(Q, Draft() with { CustomerId = CustomerD, CustomerName = "Beta AS" });

    [Fact]
    public void R31_an_empty_reference_and_an_empty_id_clear_them() =>
        WithOpportunity()
            .GivenExecuted(NewQuote(contactId: PersonP, opportunityId: OpportunityO, reference: "RFQ-7"))
            .When(new UpdateSalesQuote(Id(), QuoteQ, ContactId: Guid.Empty, OpportunityId: Guid.Empty, Reference: ""))
            .ThenState(Q, Draft());

    [Fact]
    public void R31_an_update_is_checked_like_a_create() =>
        WithCustomer()
            .GivenExecuted(NewQuote())
            .When(new UpdateSalesQuote(Id(), QuoteQ, ValidUntil: Day("2026-11-01")))
            .ThenRefused(CrmErrors.QuoteValidUntilBeforeQuoteDate, "validUntil");

    [Fact]
    public void R31_an_issued_quote_cannot_be_changed() =>
        WithCustomer()
            .GivenExecuted(NewQuote(), Issue())
            .When(new UpdateSalesQuote(Id(), QuoteQ, Reference: "late"))
            .ThenRefused(CrmErrors.QuoteNotDraft, "quoteId");

    [Fact]
    public void R31_updating_an_unknown_quote_is_refused() =>
        WithCustomer().When(new UpdateSalesQuote(Id(), Guid.NewGuid(), Reference: "x")).ThenRefused(CrmErrors.QuoteNotFound, "quoteId");

    // --- R32: issue and numbers --------------------------------------------------------------------

    [Fact]
    public void R32_issuing_draws_the_first_quote_number_and_sends_the_quote()
    {
        var result = WithCustomer()
            .GivenExecuted(NewQuote())
            .When(Issue())
            .ThenEvents(new SalesQuoteIssued(QuoteQ, "SQ-1", 1))
            .ThenNumbers("SQ-1")
            .ThenState(Q, Draft() with { Status = QuoteStatus.Sent, No = "SQ-1" });

        Assert.Empty(result.Executed.JournalEntries);
        Assert.Equal("SQ-1", SalesQuotes.DisplayNo("SQ-1", 1));
    }

    [Fact]
    public void R32_simulating_an_issue_previews_the_number_without_drawing_it()
    {
        var kernel = NewKernel(NewQuote(), NewQuote(QuoteQ2));

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(Issue()));
        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Equal(new[] { "SQ-1" }, simulated.Numbers.Select(n => n.Value).ToArray());

        Run(kernel, Issue(QuoteQ2));
        Run(kernel, Issue());

        Assert.Equal("SQ-1", State<SalesQuoteState>(kernel, CrmStreams.Quote(Company, QuoteQ2))!.No);
        Assert.Equal("SQ-2", State<SalesQuoteState>(kernel, Q)!.No);
    }

    [Fact]
    public void R32_issuing_twice_is_refused_and_draws_no_second_number()
    {
        var kernel = NewKernel(NewQuote(), Issue());

        Refused(Try(kernel, Issue()), CrmErrors.QuoteNotDraft, "quoteId");

        Assert.Equal(1L, kernel.NumberSeries()[CrmNumberSeries.Quote]);
    }

    [Fact]
    public void R32_issuing_an_unknown_quote_is_refused() =>
        WithCustomer().When(Issue(Guid.NewGuid())).ThenRefused(CrmErrors.QuoteNotFound, "quoteId");

    // --- R33–R35: answers --------------------------------------------------------------------------

    [Fact]
    public void R33_a_sent_quote_is_accepted_within_its_validity() =>
        WithCustomer()
            .GivenExecuted(NewQuote(), Issue())
            .When(Accept(Day("2026-11-20")))
            .ThenEvents(new SalesQuoteAccepted(QuoteQ, Day("2026-11-20")))
            .ThenState(Q, Draft() with { Status = QuoteStatus.Accepted, No = "SQ-1", AnsweredOn = Day("2026-11-20") });

    [Fact]
    public void R33_accepting_on_the_last_valid_day_is_allowed() =>
        WithCustomer().GivenExecuted(NewQuote(), Issue()).When(Accept(Nov30)).ThenEvents(new SalesQuoteAccepted(QuoteQ, Nov30));

    [Fact]
    public void R33_accepting_after_the_validity_is_refused_with_revise_as_the_next_step()
    {
        var result = WithCustomer().GivenExecuted(NewQuote(), Issue()).When(Accept(Day("2026-12-01"))).ThenRefused(CrmErrors.QuoteValidityPassed, "acceptedOn");

        var error = Assert.Single(result.Executed.Errors);
        Assert.Equal("sales.revise-quote", error.Suggestion?.Command);
    }

    [Fact]
    public void R33_accepting_before_the_quote_date_is_refused() =>
        WithCustomer().GivenExecuted(NewQuote(), Issue()).When(Accept(Day("2026-11-04"))).ThenRefused(CrmErrors.QuoteAcceptedBeforeQuoteDate, "acceptedOn");

    [Fact]
    public void R33_a_draft_cannot_be_accepted() =>
        WithCustomer().GivenExecuted(NewQuote()).When(Accept(Day("2026-11-20"))).ThenRefused(CrmErrors.QuoteNotSent, "quoteId");

    [Fact]
    public void R33_an_accepted_quote_cannot_be_accepted_or_declined_again()
    {
        var kernel = NewKernel(NewQuote(), Issue(), Accept(Day("2026-11-20")));

        Refused(Try(kernel, Accept(Day("2026-11-21"))), CrmErrors.QuoteNotSent, "quoteId");
        Refused(Try(kernel, new DeclineSalesQuote(Id(), QuoteQ, Day("2026-11-21"))), CrmErrors.QuoteNotSent, "quoteId");
    }

    [Fact]
    public void R34_a_sent_quote_is_declined_with_a_reason() =>
        WithCustomer()
            .GivenExecuted(NewQuote(), Issue())
            .When(new DeclineSalesQuote(Id(), QuoteQ, Day("2026-11-21"), "Too expensive"))
            .ThenEvents(new SalesQuoteDeclined(QuoteQ, Day("2026-11-21"), "Too expensive"))
            .ThenState(Q, Draft() with { Status = QuoteStatus.Declined, No = "SQ-1", AnsweredOn = Day("2026-11-21"), DeclineReason = "Too expensive" });

    [Fact]
    public void R35_a_sent_quote_expires_after_its_validity() =>
        WithCustomer()
            .GivenExecuted(NewQuote(), Issue())
            .When(new ExpireSalesQuote(Id(), QuoteQ, Day("2026-12-01")))
            .ThenEvents(new SalesQuoteExpired(QuoteQ, Day("2026-12-01")))
            .ThenState(Q, Draft() with { Status = QuoteStatus.Expired, No = "SQ-1" });

    [Fact]
    public void R35_a_quote_does_not_expire_on_its_last_valid_day() =>
        WithCustomer().GivenExecuted(NewQuote(), Issue()).When(new ExpireSalesQuote(Id(), QuoteQ, Nov30)).ThenRefused(CrmErrors.QuoteStillValid, "asOf");

    [Fact]
    public void R35_a_draft_does_not_expire() =>
        WithCustomer().GivenExecuted(NewQuote()).When(new ExpireSalesQuote(Id(), QuoteQ, Day("2026-12-01"))).ThenRefused(CrmErrors.QuoteNotSent, "quoteId");

    [Fact]
    public void R35_an_expired_quote_cannot_be_accepted() =>
        WithCustomer()
            .GivenExecuted(NewQuote(), Issue(), new ExpireSalesQuote(Id(), QuoteQ, Day("2026-12-01")))
            .When(Accept(Day("2026-11-29")))
            .ThenRefused(CrmErrors.QuoteNotSent, "quoteId");

    // --- R36: revisions ----------------------------------------------------------------------------

    [Fact]
    public void R36_revising_a_sent_quote_opens_draft_revision_2() =>
        WithCustomer()
            .GivenExecuted(NewQuote(), Issue())
            .When(new ReviseSalesQuote(Id(), QuoteQ))
            .ThenEvents(new SalesQuoteRevised(QuoteQ, 2))
            .ThenState(Q, Draft() with { No = "SQ-1", Revision = 2 });

    [Fact]
    public void R36_issuing_a_revision_keeps_the_number_and_draws_none()
    {
        var result = WithCustomer()
            .GivenExecuted(NewQuote(), Issue(), new ReviseSalesQuote(Id(), QuoteQ), new UpdateSalesQuote(Id(), QuoteQ, Lines: [Line(3m, 90.00m, "Consulting")]))
            .When(Issue())
            .ThenEvents(new SalesQuoteIssued(QuoteQ, "SQ-1", 2));

        Assert.Empty(result.Executed.Numbers);
        var state = result.Kernel.State<SalesQuoteState>(Q)!;
        Assert.Equal((QuoteStatus.Sent, "SQ-1", 2, 270.00m), (state.Status, state.No, state.Revision, state.Net));
        Assert.Equal("SQ-1/2", SalesQuotes.DisplayNo(state.No!, state.Revision));
    }

    [Fact]
    public void R36_declined_and_expired_quotes_can_be_revised()
    {
        WithCustomer()
            .GivenExecuted(NewQuote(), Issue(), new DeclineSalesQuote(Id(), QuoteQ, Day("2026-11-21"), "Too expensive"))
            .When(new ReviseSalesQuote(Id(), QuoteQ))
            .ThenEvents(new SalesQuoteRevised(QuoteQ, 2))
            .ThenState(Q, Draft() with { No = "SQ-1", Revision = 2 });

        WithCustomer()
            .GivenExecuted(NewQuote(), Issue(), new ExpireSalesQuote(Id(), QuoteQ, Day("2026-12-01")))
            .When(new ReviseSalesQuote(Id(), QuoteQ))
            .ThenEvents(new SalesQuoteRevised(QuoteQ, 2));
    }

    [Fact]
    public void R36_a_revised_quote_can_be_valid_longer_and_accepted_then()
    {
        var kernel = NewKernel(NewQuote(), Issue(), new ExpireSalesQuote(Id(), QuoteQ, Day("2026-12-01")), new ReviseSalesQuote(Id(), QuoteQ));

        Run(kernel, new UpdateSalesQuote(Id(), QuoteQ, ValidUntil: Day("2026-12-31")));
        Run(kernel, Issue());
        Run(kernel, Accept(Day("2026-12-10")));

        Assert.Equal(QuoteStatus.Accepted, State<SalesQuoteState>(kernel, Q)!.Status);
    }

    [Fact]
    public void R36_accepted_quotes_and_drafts_cannot_be_revised()
    {
        WithCustomer().GivenExecuted(NewQuote(), Issue(), Accept(Day("2026-11-20"))).When(new ReviseSalesQuote(Id(), QuoteQ)).ThenRefused(CrmErrors.QuoteNotRevisable, "quoteId");
        WithCustomer().GivenExecuted(NewQuote()).When(new ReviseSalesQuote(Id(), QuoteQ)).ThenRefused(CrmErrors.QuoteNotRevisable, "quoteId");
    }

    [Theory]
    [InlineData("SQ-1", 1, "SQ-1")]
    [InlineData("SQ-1", 2, "SQ-1/2")]
    [InlineData("SQ-1001", 12, "SQ-1001/12")]
    public void R36_the_display_number_adds_the_revision_from_revision_2(string no, int revision, string expected) =>
        Assert.Equal(expected, SalesQuotes.DisplayNo(no, revision));

    // --- R41 in scenarios: the whole life of a quote touches no ledger -----------------------------

    [Fact]
    public void R41_no_quote_command_posts_or_draws_an_invoice_number()
    {
        var kernel = NewKernel();
        foreach (var command in new Command[]
        {
            NewQuote(), new UpdateSalesQuote(Id(), QuoteQ, Reference: "r"), Issue(), new ReviseSalesQuote(Id(), QuoteQ), Issue(),
            new DeclineSalesQuote(Id(), QuoteQ, Day("2026-11-21")), new ReviseSalesQuote(Id(), QuoteQ), Issue(), Accept(Day("2026-11-22")),
        })
        {
            var result = Try(kernel, command);
            Assert.True(result.Committed, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
            AssertNoLedgerAndNoInvoiceNumber(new ScenarioResultLike(result.JournalEntries, result.Numbers));
        }

        Assert.Empty(kernel.Journal);
    }

    private sealed record ScenarioResultLike(IReadOnlyList<JournalEntry> JournalEntries, IReadOnlyList<DrawnNumber> Numbers);
}
