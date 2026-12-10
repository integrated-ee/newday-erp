using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Slice 1 spec V1, V2, V3, V5, V6 and the posting rule of sales.post-invoice: one journal entry per
/// invoice with the receivable first (naming the customer), then revenue grouped by account and
/// dimensions, then tax grouped by account, category, rate and tax date; amounts rounded per line half
/// away from zero; numbers from series SI without gaps.
/// </summary>
public sealed class SalesInvoiceTests
{
    private static readonly Dimensions NoDimensions = Dimensions.None;

    /// <summary>The SalesInvoicePosted event spec V1 must produce.</summary>
    public static SalesInvoicePosted V1Posted() => new(
        "SI-1",
        CustomerC,
        CustomerName,
        null,
        Nov5,
        Nov5,
        Nov5,
        new DateOnly(2026, 11, 19),
        Eur,
        1m,
        350.00m,
        84.00m,
        434.00m,
        434.00m,
        EstonianAccounts.Receivables,
        [
            new PostedSalesLine(1, "Consulting", 3m, 100.00m, 300.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard, 24m, 72.00m, Nov5, EstonianAccounts.Revenue, NoDimensions),
            new PostedSalesLine(2, "Travel", 1m, 50.00m, 50.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard, 24m, 12.00m, Nov5, EstonianAccounts.Revenue, NoDimensions),
        ],
        [new PostedTaxLine(2, EstonianTaxCategories.Standard, TaxTreatment.Normal, 24m, StandardRateFrom, Nov5, 350.00m, 84.00m, 350.00m, 84.00m, EstonianAccounts.VatPayable)],
        PartySnapshotTests.C1, // party-snapshot spec S1: customer C version 1 as posted
        PostingGroup: EstonianPostingGroups.Domestic,
        PaymentTermsDays: 14); // explain-palette-et decision 2: the group and terms as posted

    // --- V1 --------------------------------------------------------------------------------------

    [Fact]
    public void V1_an_invoice_of_3_times_100_and_1_times_50_at_24_percent_posts_434_350_84_as_SI_1()
    {
        // [SCENARIO] V1: DOMESTIC -> receivables 1200, DOMESTIC x SERVICES -> revenue 3000, STANDARD on
        // 5 Nov 2026 -> 24% (rate row from 1 Jul 2025) to 2410. Due 14 days after the invoice date; the
        // VAT date is the line tax date.
        var result = WithCustomer()
            .When(V1Invoice())
            .ThenEvents(V1Posted())
            .ThenEventsIn(SalesStreams.Invoice(Company, "SI-1"), V1Posted())
            .ThenNumbers("SI-1")
            .ThenLines(
                (EstonianAccounts.Receivables, 434.00m),
                (EstonianAccounts.Revenue, -350.00m),
                (EstonianAccounts.VatPayable, -84.00m))
            .ThenState(SalesStreams.Invoice(Company, "SI-1"), new SalesInvoiceState(V1Posted(), null))
            .ThenLedgerBalances();

        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal(Nov5, entry.PostingDate);
        Assert.Equal("SI-1", entry.DocumentNo);
        Assert.Null(entry.Description);
    }

    [Fact]
    public void V1_only_the_receivable_line_names_the_customer_and_every_line_has_a_description_from_data()
    {
        // [SCENARIO] The party on the receivable is what lets explain total customer C's balance (E1). Every
        // line's description is built from data in the company's language, never English text (ADR 0009 item
        // 4, amended by ADR 0024 consequence 1): the receivable "SI-1" (the number only; the customer is named by
        // the party, never by text in the ledger), the revenue "SI-1 Teenused" (number and the SERVICES group's
        // description from the Estonian pack), the tax "SI-1 Standardmäär 24%".
        var result = WithCustomer().When(V1Invoice());

        var lines = Assert.Single(result.Executed.JournalEntries).Lines;
        Assert.Equal(SalesStreams.Party(CustomerC), lines[0].Party);
        Assert.Equal(new PartyRef("customer", CustomerC.ToString("D")), lines[0].Party);
        Assert.Null(lines[1].Party);
        Assert.Null(lines[2].Party);
        Assert.Equal("SI-1", lines[0].Description);
        Assert.Equal("SI-1 Teenused", lines[1].Description);
        Assert.Equal("SI-1 Standardmäär 24%", lines[2].Description);
        Assert.Null(lines[2].TaxDate); // the tax date is the posting date, so the line does not repeat it
        Assert.All(lines, l => Assert.Equal(Eur, l.Amount.Currency.Code));
        Assert.All(lines, l => Assert.Null(l.Ledger));
    }

    [Fact]
    public void The_reference_and_the_customers_name_at_posting_are_kept_on_the_invoice()
    {
        // [SCENARIO] The invoice prints what the customer was called when it was posted, even if the
        // customer is renamed later.
        var invoice = V1Invoice() with { Reference = "PO-77" };

        var result = WithCustomer()
            .When(invoice)
            .ThenEvents(V1Posted() with { Reference = "PO-77" });

        _ = result.ThenLedgerBalances();
    }

    [Fact]
    public void An_explicit_EUR_currency_is_the_base_currency_at_rate_1()
    {
        WithCustomer()
            .When(V1Invoice() with { Currency = Eur })
            .ThenEvents(V1Posted())
            .ThenLines(
                (EstonianAccounts.Receivables, 434.00m),
                (EstonianAccounts.Revenue, -350.00m),
                (EstonianAccounts.VatPayable, -84.00m));
    }

    // --- dates -----------------------------------------------------------------------------------

    [Fact]
    public void The_due_date_is_the_document_date_plus_the_customers_payment_terms()
    {
        // [SCENARIO] Terms count from the invoice date, not the posting date: an invoice dated 1 Nov and
        // posted 5 Nov with 14 days is due 15 Nov.
        var result = WithCustomer().When(V1Invoice() with { DocumentDate = new DateOnly(2026, 11, 1) });

        var posted = Assert.IsType<SalesInvoicePosted>(Assert.Single(result.Executed.Events).Event);
        Assert.Equal(new DateOnly(2026, 11, 1), posted.DocumentDate);
        Assert.Equal(new DateOnly(2026, 11, 15), posted.DueDate);
        Assert.Equal(Nov5, posted.PostingDate);
        Assert.Equal(Nov5, Assert.Single(result.Executed.JournalEntries).PostingDate);
    }

    [Fact]
    public void A_given_due_date_wins_over_the_payment_terms()
    {
        var result = WithCustomer().When(V1Invoice() with { DueDate = new DateOnly(2026, 12, 31) });

        Assert.Equal(new DateOnly(2026, 12, 31), Assert.IsType<SalesInvoicePosted>(Assert.Single(result.Executed.Events).Event).DueDate);
    }

    [Fact]
    public void A_due_date_on_the_document_date_is_accepted()
    {
        var result = WithCustomer().When(V1Invoice() with { DueDate = Nov5 });

        Assert.Equal(Nov5, Assert.IsType<SalesInvoicePosted>(Assert.Single(result.Executed.Events).Event).DueDate);
    }

    [Fact]
    public void Zero_payment_terms_make_the_invoice_due_on_its_date()
    {
        var result = WithPack()
            .GivenExecuted(NewCustomer(paymentTermsDays: 0))
            .When(V1Invoice());

        Assert.Equal(Nov5, Assert.IsType<SalesInvoicePosted>(Assert.Single(result.Executed.Events).Event).DueDate);
    }

    [Fact]
    public void A_due_date_before_the_document_date_is_refused() =>
        WithCustomer()
            .When(V1Invoice() with { DueDate = new DateOnly(2026, 11, 4) })
            .ThenRefused(SalesErrors.InvoiceDueDateBeforeDocumentDate, "dueDate");

    [Fact]
    public void An_earlier_supply_date_gives_the_lines_their_tax_date_and_the_tax_line_carries_it()
    {
        // [SCENARIO] STANDARD's tax point is the supply (or earlier payment) date, so a service done on
        // 30 Oct and invoiced on 5 Nov is October VAT. The VAT date is the earliest line tax date, and the
        // tax journal line names its tax date because it differs from the posting date.
        var supply = new DateOnly(2026, 10, 30);

        var result = WithCustomer().When(V1Invoice() with { SupplyDate = supply });

        var posted = Assert.IsType<SalesInvoicePosted>(Assert.Single(result.Executed.Events).Event);
        Assert.Equal(supply, posted.VatDate);
        Assert.All(posted.Lines, l => Assert.Equal(supply, l.TaxDate));
        Assert.Equal(supply, Assert.Single(posted.TaxLines).TaxDate);
        var lines = Assert.Single(result.Executed.JournalEntries).Lines;
        Assert.Equal(EstonianAccounts.VatPayable, lines[2].Account);
        Assert.Equal(supply, lines[2].TaxDate);
    }

    // --- V3 and grouping -------------------------------------------------------------------------

    [Fact]
    public void V3_three_lines_of_0_15_carry_0_04_vat_each_and_0_12_in_total()
    {
        // [SCENARIO] V3: VAT is rounded per line (0.036 -> 0.04), not on the total (0.108 -> 0.11); the
        // revenue and tax lines are then grouped, and the entry balances.
        var result = WithCustomer()
            .When(Invoice(Line(1m, 0.15m, "A"), Line(1m, 0.15m, "B"), Line(1m, 0.15m, "C")))
            .ThenLines(
                (EstonianAccounts.Receivables, 0.57m),
                (EstonianAccounts.Revenue, -0.45m),
                (EstonianAccounts.VatPayable, -0.12m))
            .ThenLedgerBalances();

        var posted = Assert.IsType<SalesInvoicePosted>(Assert.Single(result.Executed.Events).Event);
        Assert.Equal(0.45m, posted.Net);
        Assert.Equal(0.12m, posted.Tax);
        Assert.Equal(0.57m, posted.Total);
        Assert.All(posted.Lines, l => Assert.Equal(0.04m, l.TaxAmount));
        var tax = Assert.Single(posted.TaxLines);
        Assert.Equal(0.45m, tax.Base);
        Assert.Equal(0.12m, tax.Amount);
    }

    [Fact]
    public void A_line_amount_is_quantity_times_price_rounded_half_away_from_zero()
    {
        // [SCENARIO] 1.5 x 0.03 = 0.045 -> 0.05 (half away from zero, not banker's 0.04); its VAT
        // 0.012 -> 0.01. 2.5 x 0.01 = 0.025 -> 0.03; VAT 0.0072 -> 0.01.
        var result = WithCustomer()
            .When(Invoice(Line(1.5m, 0.03m, "A"), Line(2.5m, 0.01m, "B")))
            .ThenLines(
                (EstonianAccounts.Receivables, 0.10m),
                (EstonianAccounts.Revenue, -0.08m),
                (EstonianAccounts.VatPayable, -0.02m))
            .ThenLedgerBalances();

        var posted = Assert.IsType<SalesInvoicePosted>(Assert.Single(result.Executed.Events).Event);
        Assert.Equal(new[] { 0.05m, 0.03m }, posted.Lines.Select(l => l.Amount).ToArray());
        Assert.Equal(new[] { 0.01m, 0.01m }, posted.Lines.Select(l => l.TaxAmount).ToArray());
    }

    [Fact]
    public void Tax_lines_are_grouped_per_category_and_rate_in_order_of_first_appearance_with_their_descriptions()
    {
        // [SCENARIO] Two categories post to the same account 2410 but are separate tax lines, because
        // the VAT return reports them separately; revenue on one account and no dimensions is one line.
        var result = WithCustomer()
            .When(Invoice(
                Line(1m, 100m, "Service"),
                Line(1m, 100m, "Book", EstonianPostingGroups.Goods, EstonianTaxCategories.Reduced9),
                Line(1m, 50m, "More service")))
            .ThenLines(
                (EstonianAccounts.Receivables, 295.00m),
                (EstonianAccounts.Revenue, -250.00m),
                (EstonianAccounts.VatPayable, -36.00m),
                (EstonianAccounts.VatPayable, -9.00m))
            .ThenLedgerBalances();

        var lines = Assert.Single(result.Executed.JournalEntries).Lines;
        Assert.Equal("SI-1 Standardmäär 24%", lines[2].Description);
        Assert.Equal("SI-1 Vähendatud määr (raamatud, ravimid) 9%", lines[3].Description);
        var posted = Assert.IsType<SalesInvoicePosted>(Assert.Single(result.Executed.Events).Event);
        Assert.Equal(
            Json(new[]
            {
                new PostedTaxLine(2, EstonianTaxCategories.Standard, TaxTreatment.Normal, 24m, StandardRateFrom, Nov5, 150.00m, 36.00m, 150.00m, 36.00m, EstonianAccounts.VatPayable),
                new PostedTaxLine(3, EstonianTaxCategories.Reduced9, TaxTreatment.Normal, 9m, new DateOnly(2009, 1, 1), Nov5, 100.00m, 9.00m, 100.00m, 9.00m, EstonianAccounts.VatPayable),
            }),
            Json(posted.TaxLines));
    }

    [Fact]
    public void A_rate_with_decimals_is_written_without_trailing_zeros_in_the_tax_line_description()
    {
        // [SCENARIO] The description is invariant: 20.50% prints as "20.5%", never "20,50%".
        var result = WithPack()
            .GivenExecuted(
                new CreateTaxCategory(Id(), "SPECIAL", "Erimäär", TaxTreatment.Normal, [new TaxRate(new DateOnly(2026, 1, 1), 20.50m)], new TaxPointRule(TaxPointBasis.DocumentDate), EstonianAccounts.VatPayable),
                NewCustomer())
            .When(Invoice(Line(1m, 100m, taxCategory: "SPECIAL")))
            .ThenLines(
                (EstonianAccounts.Receivables, 120.50m),
                (EstonianAccounts.Revenue, -100.00m),
                (EstonianAccounts.VatPayable, -20.50m));

        Assert.Equal("SI-1 Erimäär 20.5%", Assert.Single(result.Executed.JournalEntries).Lines[2].Description);
    }

    [Fact]
    public void Zero_rated_lines_post_no_tax_line_and_record_their_untaxed_base()
    {
        // [SCENARIO] A zero-rated sale has a base for the VAT return but no tax to post: its tax line in
        // the event has no entry line, no rate row and no account, and the entry has no 0.00 line.
        var result = WithCustomer()
            .When(Invoice(Line(1m, 100m, "Service"), Line(1m, 40m, "Export", EstonianPostingGroups.Goods, EstonianTaxCategories.Zero)))
            .ThenLines(
                (EstonianAccounts.Receivables, 164.00m),
                (EstonianAccounts.Revenue, -140.00m),
                (EstonianAccounts.VatPayable, -24.00m))
            .ThenLedgerBalances();

        var posted = Assert.IsType<SalesInvoicePosted>(Assert.Single(result.Executed.Events).Event);
        Assert.Equal(
            Json(new[]
            {
                new PostedTaxLine(2, EstonianTaxCategories.Standard, TaxTreatment.Normal, 24m, StandardRateFrom, Nov5, 100.00m, 24.00m, 100.00m, 24.00m, EstonianAccounts.VatPayable),
                new PostedTaxLine(null, EstonianTaxCategories.Zero, TaxTreatment.ZeroRated, 0m, null, Nov5, 40.00m, 0m, 40.00m, 0m, null),
            }),
            Json(posted.TaxLines));
    }

    [Fact]
    public void A_line_amounting_to_zero_is_left_out_of_the_entry()
    {
        // [SCENARIO] A free line (price 0) is printed on the invoice but posts nothing; a 0.00 journal line
        // would only be noise in the ledger.
        WithCustomer()
            .When(Invoice(Line(1m, 100m, "Service"), Line(2m, 0m, "Free onboarding")))
            .ThenLines(
                (EstonianAccounts.Receivables, 124.00m),
                (EstonianAccounts.Revenue, -100.00m),
                (EstonianAccounts.VatPayable, -24.00m))
            .ThenLedgerBalances();
    }

    [Fact]
    public void Revenue_lines_are_grouped_by_account_and_dimensions_in_order_of_first_appearance()
    {
        // [SCENARIO] Department reporting needs revenue split by dimension; lines with the same account and
        // dimensions add up to one journal line.
        DimensionValueRef[] sales = [new("DEPT", "SALES")];
        DimensionValueRef[] admin = [new("DEPT", "ADMIN")];
        var result = WithPack()
            .GivenExecuted(
                new CreateDimension(Id(), "DEPT", "Osakond"),
                new CreateDimensionValue(Id(), "DEPT", "SALES", "Müük"),
                new CreateDimensionValue(Id(), "DEPT", "ADMIN", "Haldus"),
                NewCustomer())
            .When(Invoice(Line(1m, 100m, "A", dimensions: sales), Line(1m, 50m, "B", dimensions: admin), Line(1m, 10m, "C", dimensions: sales)))
            .ThenLines(
                (EstonianAccounts.Receivables, 198.40m),
                (EstonianAccounts.Revenue, -110.00m),
                (EstonianAccounts.Revenue, -50.00m),
                (EstonianAccounts.VatPayable, -38.40m))
            .ThenLedgerBalances();

        var lines = Assert.Single(result.Executed.JournalEntries).Lines;
        Assert.Equal(DimensionSets.IdOf(sales), lines[1].Dimensions.DimensionSetId);
        Assert.Equal(DimensionSets.IdOf(admin), lines[2].Dimensions.DimensionSetId);
    }

    // --- V2 --------------------------------------------------------------------------------------

    [Fact]
    public void V2_simulating_twice_previews_SI_1_writes_nothing_and_the_real_invoice_still_gets_SI_1()
    {
        // [SCENARIO] V2: a preview must not consume a number, or invoice numbers would have gaps.
        var kernel = NewKernel(null, NewCustomer());
        var journal = kernel.Journal.Count;
        var log = kernel.Log.Count;

        foreach (var _ in Enumerable.Range(0, 2))
        {
            var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(V1Invoice()));

            Assert.True(simulated.Succeeded, $"The simulation must succeed: {Json(simulated.Errors)}");
            Assert.False(simulated.Committed, "A simulation never commits.");
            Assert.Equal("SI-1", Assert.Single(simulated.Numbers).Value);
            var entry = Assert.Single(simulated.JournalEntries);
            Assert.Equal("SI-1", entry.DocumentNo);
            Assert.Equal(
                new[] { (EstonianAccounts.Receivables, 434.00m), (EstonianAccounts.Revenue, -350.00m), (EstonianAccounts.VatPayable, -84.00m) },
                AccountsAndAmounts(entry));
            Assert.Equal(journal, kernel.Journal.Count);
            Assert.Equal(log, kernel.Log.Count);
            Assert.Equal(0L, kernel.LastSequence(Company, SalesNumberSeries.Invoice));
            Assert.Null(kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-1")));
        }

        var executed = Run(kernel, TestContexts.Default, V1Invoice());

        Assert.Equal("SI-1", Assert.Single(executed.Numbers).Value);
        Assert.Equal(1L, kernel.LastSequence(Company, SalesNumberSeries.Invoice));
    }

    // --- numbering -------------------------------------------------------------------------------

    [Fact]
    public void Invoices_are_numbered_SI_1_SI_2_SI_3_without_gaps_even_around_a_refused_invoice()
    {
        // [SCENARIO] Invoice numbers are gapless per series: a refused invoice draws no number.
        var kernel = NewKernel(null, NewCustomer());

        var first = Run(kernel, TestContexts.Default, V1Invoice());
        var refused = kernel.Execute(TestContexts.Default, CommandPlan.Of(new PostSalesInvoice(Id(), CustomerC, Nov5, [])));
        var second = Run(kernel, TestContexts.Default, V1Invoice());
        var third = Run(kernel, TestContexts.Default, V1Invoice());

        Assert.False(refused.Succeeded);
        Assert.Equal(new[] { "SI-1", "SI-2", "SI-3" }, new[] { first, second, third }.Select(r => Assert.Single(r.Numbers).Value).ToArray());
        Assert.Equal(new[] { "SI-1", "SI-2", "SI-3" }, kernel.Journal.Select(e => e.Entry.DocumentNo).ToArray());
        Assert.NotNull(kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-3")));
        Assert.Equal(3L, kernel.LastSequence(Company, SalesNumberSeries.Invoice));
    }

    // --- V5 and line validation ------------------------------------------------------------------

    [Fact]
    public void V5_an_invoice_with_no_lines_is_refused() =>
        WithCustomer()
            .When(new PostSalesInvoice(Id(), CustomerC, Nov5, []))
            .ThenRefused(SalesErrors.InvoiceNoLines, "lines");

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_line_without_a_description_is_refused_on_that_line(string description) =>
        // [SCENARIO] The error names the line (JSON path), so the UI can mark the right row.
        WithCustomer()
            .When(Invoice(Line(1m, 10m), Line(1m, 10m, description)))
            .ThenRefused(SalesErrors.InvoiceDescriptionRequired, "lines[1].description");

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("0.0000001")]
    public void A_quantity_not_above_zero_or_with_more_than_6_decimals_is_refused(string quantity) =>
        // [SCENARIO] Credits go through credit memos, so a negative quantity is not a way to give money
        // back; precision beyond 6 decimals cannot be stored.
        WithCustomer()
            .When(Invoice(Line(1m, 10m), Line(Dec(quantity), 10m)))
            .ThenRefused(SalesErrors.InvoiceQuantityInvalid, "lines[1].quantity");

    [Theory]
    [InlineData("-0.01")]
    [InlineData("1.0000001")]
    public void A_negative_unit_price_or_one_with_more_than_6_decimals_is_refused(string price) =>
        WithCustomer()
            .When(Invoice(Line(1m, 10m), Line(1m, Dec(price))))
            .ThenRefused(SalesErrors.InvoiceUnitPriceInvalid, "lines[1].unitPrice");

    [Fact]
    public void Six_decimals_of_quantity_and_price_are_accepted()
    {
        // [SCENARIO] 0.000001 x 1000000.123456 = 1.000000123456 -> 1.00; VAT 0.24.
        WithCustomer()
            .When(Invoice(Line(0.000001m, 1000000.123456m)))
            .ThenLines(
                (EstonianAccounts.Receivables, 1.24m),
                (EstonianAccounts.Revenue, -1.00m),
                (EstonianAccounts.VatPayable, -0.24m));
    }

    [Fact]
    public void Every_line_error_is_reported_together()
    {
        WithCustomer()
            .When(Invoice(Line(0m, 10m, ""), Line(1m, -1m)))
            .ThenRefused(SalesErrors.InvoiceDescriptionRequired, "lines[0].description")
            .ThenRefused(SalesErrors.InvoiceQuantityInvalid, "lines[0].quantity")
            .ThenRefused(SalesErrors.InvoiceUnitPriceInvalid, "lines[1].unitPrice");
    }

    [Theory]
    [InlineData("0", "1")]
    [InlineData("0.001", "1")]
    public void An_invoice_whose_lines_all_amount_to_zero_is_refused(string price, string quantity) =>
        // [SCENARIO] 1 x 0.001 rounds to 0.00: there is nothing to post, and an empty entry is not an invoice.
        WithCustomer()
            .When(Invoice(Line(Dec(quantity), Dec(price)), Line(Dec(quantity), Dec(price))))
            .ThenRefused(SalesErrors.InvoiceNothingToPost, "lines");

    [Fact]
    public void An_invoice_to_an_unknown_customer_is_refused_suggesting_the_customer_be_created()
    {
        var result = WithPack()
            .When(V1Invoice())
            .ThenRefused(SalesErrors.CustomerNotFound, "customerId");

        Assert.Equal("customer.create", Error(result, SalesErrors.CustomerNotFound).Suggestion?.Command);
    }

    // --- V6 and setup errors ---------------------------------------------------------------------

    [Fact]
    public void V6_a_customer_in_a_posting_group_without_a_receivables_account_is_refused_with_the_fix()
    {
        // [SCENARIO] V6: the group exists and so does its revenue setup, only the receivables account is
        // missing. The error is on the customer and suggests the command that sets the account.
        var result = WithPack()
            .GivenExecuted(
                new CreateCustomerPostingGroup(Id(), "NORECV", "Ilma nõuete kontota", null),
                new SetGeneralPostingSetup(Id(), "NORECV", EstonianPostingGroups.Services, EstonianAccounts.Revenue, EstonianAccounts.Purchases),
                NewCustomer(postingGroup: "NORECV"))
            .When(V1Invoice())
            .ThenRefused(FinanceErrors.SetupMissingAccount, "customerId");

        Assert.Equal("posting.update-customer-group", Error(result, FinanceErrors.SetupMissingAccount).Suggestion?.Command);
        Assert.Empty(result.Kernel.Journal);
        Assert.Equal(0L, result.Kernel.LastSequence(Company, SalesNumberSeries.Invoice));
    }

    [Fact]
    public void A_product_group_without_general_posting_setup_is_refused_on_that_line() =>
        WithCustomer()
            .When(Invoice(Line(1m, 10m), Line(1m, 10m, productGroup: "NOSUCH")))
            .ThenRefused(FinanceErrors.SetupMissingPostingSetup, "lines[1].productGroup");

    [Fact]
    public void An_unknown_tax_category_is_refused_on_that_line() =>
        WithCustomer()
            .When(Invoice(Line(1m, 10m), Line(1m, 10m, taxCategory: "NOSUCH")))
            .ThenRefused(FinanceErrors.TaxCategoryNotFound, "lines[1].taxCategory");

    [Fact]
    public void An_invoice_in_a_closed_period_is_refused_by_the_kernel()
    {
        // [SCENARIO] K8 through sales: November is closed, so a 5 Nov invoice is refused and draws no number.
        var result = WithCustomer()
            .GivenExecuted(new ClosePeriod(Id(), new DateOnly(2026, 11, 1)))
            .When(V1Invoice())
            .ThenRefused(PeriodErrorCodes.Closed);

        Assert.Equal(0L, result.Kernel.LastSequence(Company, SalesNumberSeries.Invoice));
    }
}
