using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Sales;
using static NewDay.Modules.Crm.Tests.CrmTestData;

namespace NewDay.Modules.Crm.Tests;

/// <summary>
/// The CLAUDE.md invariants the CRM stream touches, over random command sequences (CsCheck, in memory):
/// every entry balances, replay rebuilds identical state and simulate equals execute
/// (<see cref="KernelProperties.Check"/>); quotes never post (R41); quote numbers are gapless and unique;
/// every quote is invoiced at most once; and a quote's totals equal the invoice it becomes (R42).
/// </summary>
public sealed class CrmPropertyTests
{
    private static readonly Guid[] Quotes = [QuoteQ, QuoteQ2, new("00000000-0000-4000-8000-0000000000e3")];
    private static readonly Guid[] Opportunities = [OpportunityO, new("00000000-0000-4000-8000-0000000000d2")];

    private static readonly string[] Categories =
    [
        EstonianTaxCategories.Standard,
        EstonianTaxCategories.Accommodation,
        EstonianTaxCategories.Reduced9,
        EstonianTaxCategories.Zero,
        EstonianTaxCategories.Exempt,
    ];

    private static readonly string[] Stages = ["QUALIFY", "ANALYSIS", "PROPOSAL", "NEGOTIATION"];

    /// <summary>A line: quantity above 0 with up to 3 decimals, price with up to 6 decimals.</summary>
    private static readonly Gen<SalesLine> LineGen =
        Gen.Select(Gen.Int[1, 100_000], Gen.Long[0, 10_000_000_000L], Gen.OneOf(Categories), Gen.OneOf(EstonianPostingGroups.Services, EstonianPostingGroups.Goods), (q, p, category, group) =>
            new SalesLine("Line", q / 1000m, p / 1_000_000m, group, category));

    private static readonly Gen<SalesLine[]> LinesGen = LineGen.Array[1, 6];

    private static readonly Gen<Command> QuoteCommand = Gen.OneOf(
        Gen.Select(Gen.Guid, Gen.OneOf(Quotes), LinesGen, Gen.OneOf<string?>(null, Usd), (id, q, lines, currency) =>
            (Command)new CreateSalesQuote(id, q, CustomerC, Nov5, Nov30, lines, currency)),
        Gen.Select(Gen.Guid, Gen.OneOf(Quotes), LinesGen, (id, q, lines) => (Command)new UpdateSalesQuote(id, q, Lines: lines)),
        Gen.Select(Gen.Guid, Gen.OneOf(Quotes), (id, q) => (Command)new IssueSalesQuote(id, q)),
        Gen.Select(Gen.Guid, Gen.OneOf(Quotes), Gen.Int[1, 30], (id, q, day) => (Command)new AcceptSalesQuote(id, q, new DateOnly(2026, 11, day))),
        Gen.Select(Gen.Guid, Gen.OneOf(Quotes), Gen.Int[1, 30], (id, q, day) => (Command)new DeclineSalesQuote(id, q, new DateOnly(2026, 11, day))),
        Gen.Select(Gen.Guid, Gen.OneOf(Quotes), Gen.Int[1, 31], (id, q, day) => (Command)new ExpireSalesQuote(id, q, new DateOnly(2026, 12, day))),
        Gen.Select(Gen.Guid, Gen.OneOf(Quotes), (id, q) => (Command)new ReviseSalesQuote(id, q)),
        Gen.Select(Gen.Guid, Gen.OneOf(Quotes), Gen.Int[1, 30], (id, q, day) => (Command)new PostSalesInvoice(id, CustomerC, new DateOnly(2026, 11, day), [], QuoteId: q)));

    private static readonly Gen<Command> OpportunityCommand = Gen.OneOf(
        Gen.Select(Gen.Guid, Gen.OneOf(Opportunities), Gen.Int[0, 1_000_000], (id, o, amount) => (Command)new CreateOpportunity(id, o, "Deal", ContactK, amount, Dec15)),
        Gen.Select(Gen.Guid, Gen.OneOf(Opportunities), Gen.OneOf(Stages), (id, o, stage) => (Command)new MoveOpportunity(id, o, stage)),
        Gen.Select(Gen.Guid, Gen.OneOf(Opportunities), (id, o) => (Command)new WinOpportunity(id, o, Nov30)),
        Gen.Select(Gen.Guid, Gen.OneOf(Opportunities), (id, o) => (Command)new LoseOpportunity(id, o, Nov30, "Price")),
        Gen.Select(Gen.Guid, Gen.OneOf(Opportunities), (id, o) => (Command)new ReopenOpportunity(id, o)),
        Gen.Select(Gen.Guid, Gen.Guid, Gen.OneOf(Opportunities), (id, i, o) => (Command)new LogInteraction(id, i, InteractionKind.Call, "Call", new DateTimeOffset(2026, 11, 5, 9, 0, 0, TimeSpan.Zero), ContactK, o)),
        Gen.Select(Gen.Guid, Gen.Int[0, 3], (id, phone) => (Command)new UpdateContact(id, ContactK, Phone: Optional.Of("+372 600 000" + phone))));

    private static InMemoryKernel NewCrmKernel() => NewKernel(CreateUsd(), UsdRate(Day("2026-01-01"), 0.92m), NewCompanyContact(), NewPerson());

    [Fact]
    public void R41_random_quote_and_crm_commands_keep_the_kernel_invariants_and_never_post_from_a_quote() =>
        KernelProperties.Check(NewCrmKernel, Gen.OneOf(QuoteCommand, QuoteCommand, OpportunityCommand), Invariants, iterations: 60, maxLength: 15);

    private static void Invariants(InMemoryKernel kernel)
    {
        var quotes = Quotes
            .Select(q => kernel.State<SalesQuoteState>(CrmStreams.Quote(Company, q)))
            .OfType<SalesQuoteState>()
            .ToArray();

        // R41: every journal entry comes from an invoice; no quote command posts.
        var quoteCommands = kernel.Audit
            .Where(a => a.CommandName.EndsWith("-quote", StringComparison.Ordinal))
            .Select(a => a.CommandId)
            .ToHashSet();
        Assert.DoesNotContain(kernel.Journal, e => quoteCommands.Contains(e.CommandId));
        Assert.All(kernel.Journal, e => Assert.StartsWith("SI-", e.Entry.DocumentNo, StringComparison.Ordinal));

        // Quote numbers: SQ-1..SQ-n, unique, no gaps, one per issued quote, kept by every revision.
        var numbers = quotes.Where(q => q.No is not null).Select(q => q.No!).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(numbers.Distinct(StringComparer.Ordinal).Count(), numbers.Length);
        Assert.Equal(
            Enumerable.Range(1, numbers.Length).Select(n => FormattableString.Invariant($"SQ-{n}")).Order(StringComparer.Ordinal).ToArray(),
            numbers);
        Assert.All(quotes.Where(q => q.Status == QuoteStatus.Draft && q.Revision == 1), q => Assert.Null(q.No));

        // Totals are consistent, and every invoiced quote is accepted, invoiced by exactly one invoice that names it.
        var invoices = kernel.Log.Select(e => e.Event).OfType<SalesInvoicePosted>().ToArray();
        foreach (var quote in quotes)
        {
            Assert.Equal(quote.Net + quote.Tax, quote.Total);
            Assert.Equal(quote.Net, quote.Lines.Sum(l => l.Amount));
            Assert.Equal(quote.Tax, quote.Lines.Sum(l => l.TaxAmount));
            var fromQuote = invoices.Where(i => i.QuoteId == quote.QuoteId).ToArray();
            Assert.True(fromQuote.Length <= 1, $"Quote {quote.QuoteId} was invoiced {fromQuote.Length} times.");
            Assert.Equal(fromQuote.SingleOrDefault()?.No, quote.InvoiceNo);
            if (quote.InvoiceNo is not null)
            {
                Assert.Equal(QuoteStatus.Accepted, quote.Status);
            }
        }
    }

    [Fact]
    public void R42_a_quotes_lines_and_totals_equal_the_invoice_it_becomes_to_the_cent()
    {
        // [SCENARIO] R42 / #72 done-when "quote to invoice keeps lines": random lines, categories and currencies;
        // rates fixed, so the only difference allowed would be a bug in reusing the line calculation. JPY has no
        // decimals, so line amounts and tax round to whole units on both sides (R53).
        Gen.Select(LinesGen, Gen.OneOf<string?>(null, Usd, "JPY"), Gen.Int[5, 30]).Sample((lines, currency, day) =>
        {
            var kernel = NewKernel(
                CreateUsd(), UsdRate(Day("2026-01-01"), 0.92m),
                new Finance.CreateCurrency(Id(), "JPY", "Japanese yen", 0), new Finance.SetExchangeRate(Id(), "JPY", Day("2026-01-01"), 0.0061m));
            Run(kernel, NewQuote(lines: lines, currency: currency));

            // A quote of zero amounts cannot become an invoice, so it is refused at issue (R28c, #230); anything else
            // issues and becomes an invoice.
            var issued = Try(kernel, Issue());
            if (State<SalesQuoteState>(kernel, CrmStreams.Quote(Company, QuoteQ))!.Net == 0m)
            {
                Refused(issued, CrmErrors.QuoteNothingToInvoice, "lines");
                return;
            }

            Assert.True(issued.Committed, Json(issued.Errors));
            Run(kernel, Accept(Nov5));
            var quote = State<SalesQuoteState>(kernel, CrmStreams.Quote(Company, QuoteQ))!;

            var result = Try(kernel, InvoiceFromQuote(postingDate: new DateOnly(2026, 11, day)));
            Assert.True(result.Committed, Json(result.Errors));
            var invoice = result.Events.Select(e => e.Event).OfType<SalesInvoicePosted>().Single();
            Assert.Equal(quote.Currency, invoice.Currency);
            Assert.Equal((quote.Net, quote.Tax, quote.Total), (invoice.Net, invoice.Tax, invoice.Total));
            Assert.Equal(
                quote.Lines.Select(l => (l.LineNo, l.Description, l.Quantity, l.UnitPrice, l.Amount, l.TaxCategory, l.TaxRate, l.TaxAmount)).ToArray(),
                invoice.Lines.Select(l => (l.LineNo, l.Description, l.Quantity, l.UnitPrice, l.Amount, l.TaxCategory, l.TaxRate, l.TaxAmount)).ToArray());
            LedgerAssert.Balanced(kernel);
        }, iter: 80, threads: 1);
    }

    [Fact]
    public void Replaying_the_crm_event_log_rebuilds_identical_state()
    {
        var kernel = NewCrmKernel();
        Given(kernel, TestContexts.Default,
            NewOpportunity(), new MoveOpportunity(Id(), OpportunityO, "PROPOSAL"),
            new LogInteraction(Id(), Id(), InteractionKind.Task, "Follow up", ContactId: PersonP, DueDate: Nov30),
            NewQuote(opportunityId: OpportunityO), Issue(), Accept(Nov5), InvoiceFromQuote(),
            new WinOpportunity(Id(), OpportunityO, Nov30));

        ReplayAssert.RebuildsIdenticalState(kernel);
    }
}
