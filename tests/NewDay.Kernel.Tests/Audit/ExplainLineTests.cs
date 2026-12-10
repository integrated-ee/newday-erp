using static NewDay.Kernel.Tests.Audit.Books;
using static NewDay.Kernel.Tests.Audit.SalesTestModule;

namespace NewDay.Kernel.Tests.Audit;

/// <summary>
/// Spec E2 (slice 1, section 6): explaining the tax line of an invoice shows the tax category, the
/// rate from the dated rate table valid on the posting date, and the base. The facts come from module
/// line explainers, run in registration order, and sit on the line they explain. Also explaining a
/// whole entry, a single line and a document.
/// </summary>
public sealed class ExplainLineTests
{
    // SI-1 lines in order: 0 revenue credit, 1 tax credit, 2 receivables debit (BalanceTo).
    private const int RevenueLine = 0;
    private const int TaxLine = 1;
    private const int ReceivablesLine = 2;

    private static readonly StreamId StandardRates = TaxTestModule.RateTable(StandardCategory);

    private static ExplainFact[] TaxFacts(string rate, DateOnly validFrom, string net, string invoiceNo) =>
    [
        new("tax.category", "Tax category", StandardCategory, StandardRates),
        new("tax.rate", "Tax rate (%)", rate, StandardRates),
        new("tax.valid-from", "Rate valid from", validFrom.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), StandardRates),
        new("tax.base", "Tax base", net, Invoice(invoiceNo)),
    ];

    /// <summary>SI-1 on 5 Nov 2026 (24% applies); SI-2 on 3 Mar 2025 (22% still applied then).</summary>
    private static Books PostTwoInvoices(params IModule[] more)
    {
        var books = Books.With(more);
        books.Run(At(9), Person, NewCustomer("C"));
        books.Run(At(10), Person, NewInvoice("C", 350.00m, new DateOnly(2026, 11, 5)));
        books.Run(At(11), Person, NewInvoice("C", 100.00m, new DateOnly(2025, 3, 3)));
        return books;
    }

    [Fact]
    public async Task E2_the_tax_line_of_SI_1_shows_category_rate_24_from_the_dated_rate_table_and_the_base()
    {
        var books = PostTwoInvoices();
        var si1 = books.Entry("SI-1");

        var explanation = await books.Explain(new JournalLineTarget(si1.Sequence, TaxLine));

        Assert.NotNull(explanation);
        Assert.Equal(-84.00m, explanation.Amount);
        Assert.Equal(1, explanation.EntryCount);
        var entry = Assert.Single(explanation.Entries);
        Assert.Equal(si1.Sequence, entry.Sequence);
        Assert.Equal(-84.00m, entry.Amount);
        var line = Assert.Single(entry.Lines);
        Assert.Equal(TaxLine, line.Index);
        Assert.Equal(TaxPayable, line.Line.Account);
        Assert.Equal(TaxFacts("24", NewRateFrom, "350.00", "SI-1"), line.Facts);
    }

    [Fact]
    public async Task E2_the_command_behind_the_tax_line_read_the_24_percent_rate_as_a_value_not_the_22()
    {
        var books = PostTwoInvoices();

        var explanation = await books.Explain(new JournalLineTarget(books.Entry("SI-1").Sequence, TaxLine));

        Assert.NotNull(explanation);
        var reads = Assert.Single(explanation.Entries).Command.Reads;
        var rateRead = Assert.Single(reads, r => r.Stream == StandardRates);
        Assert.Equal(AuditReadKind.Value, rateRead.Kind);
        Assert.Null(rateRead.Version);
        Assert.Equal(KernelJson.Canonical(new TaxRateUsed(StandardCategory, 24m, NewRateFrom)), rateRead.Value);
    }

    [Fact]
    public async Task E2_an_invoice_posted_before_the_rate_change_is_explained_with_the_rate_valid_then()
    {
        // Proves the facts come from the audit of the command that posted this entry, not another one.
        var books = PostTwoInvoices();

        var explanation = await books.Explain(new JournalLineTarget(books.Entry("SI-2").Sequence, TaxLine));

        Assert.NotNull(explanation);
        var entry = Assert.Single(explanation.Entries);
        Assert.Equal(-22.00m, entry.Amount);
        Assert.Equal(TaxFacts("22", OldRateFrom, "100.00", "SI-2"), Assert.Single(entry.Lines).Facts);
        Assert.Equal(
            KernelJson.Canonical(new TaxRateUsed(StandardCategory, 22m, OldRateFrom)),
            Assert.Single(entry.Command.Reads, r => r.Stream == StandardRates).Value);
    }

    [Fact]
    public async Task E2_facts_appear_on_the_tax_line_only_not_on_the_receivables_or_revenue_line()
    {
        var books = PostTwoInvoices();

        var explanation = await books.Explain(new EntryTarget(books.Entry("SI-1").Sequence));

        Assert.NotNull(explanation);
        var lines = Assert.Single(explanation.Entries).Lines;
        Assert.Equal(new[] { RevenueLine, TaxLine, ReceivablesLine }, lines.Select(l => l.Index));
        Assert.Empty(lines[RevenueLine].Facts);
        Assert.Equal(TaxFacts("24", NewRateFrom, "350.00", "SI-1"), lines[TaxLine].Facts);
        Assert.Empty(lines[ReceivablesLine].Facts);
    }

    [Fact]
    public async Task Explainers_also_run_for_lines_of_a_balance()
    {
        var books = PostTwoInvoices();

        var explanation = await books.Explain(new BalanceTarget(TaxPayable));

        Assert.NotNull(explanation);
        Assert.Equal(-106.00m, explanation.Amount); // 84.00 + 22.00
        Assert.Equal(
            new[] { "24", "22" },
            explanation.Entries.Select(e => Assert.Single(Assert.Single(e.Lines).Facts, f => f.Code == "tax.rate").Value));
    }

    [Fact]
    public async Task Facts_of_several_explainers_come_in_module_registration_order()
    {
        var reviewLast = PostTwoInvoices(new TaxReviewModule());
        var reviewFirst = WithModulesAndInvoice(new TaxReviewModule(), new SalesTestModule(), new TaxTestModule());

        var last = await reviewLast.Explain(new JournalLineTarget(reviewLast.Entry("SI-1").Sequence, TaxLine));
        var first = await reviewFirst.Explain(new JournalLineTarget(reviewFirst.Entry("SI-1").Sequence, TaxLine));

        Assert.NotNull(last);
        Assert.NotNull(first);
        Assert.Equal(
            new[] { "tax.category", "tax.rate", "tax.valid-from", "tax.base", "tax-review.status" },
            Assert.Single(Assert.Single(last.Entries).Lines).Facts.Select(f => f.Code));
        Assert.Equal(
            new[] { "tax-review.status", "tax.category", "tax.rate", "tax.valid-from", "tax.base" },
            Assert.Single(Assert.Single(first.Entries).Lines).Facts.Select(f => f.Code));
    }

    [Fact]
    public async Task An_entry_explanation_lists_every_line_in_order_and_nets_to_zero()
    {
        var books = PostTwoInvoices();
        var si1 = books.Entry("SI-1");

        var explanation = await books.Explain(new EntryTarget(si1.Sequence));

        Assert.NotNull(explanation);
        Assert.Equal(0m, explanation.Amount);
        Assert.Equal("EUR", explanation.Currency);
        Assert.Equal(1, explanation.EntryCount);
        Assert.False(explanation.Truncated);
        var entry = Assert.Single(explanation.Entries);
        Assert.Equal(0m, entry.Amount);
        Assert.Equal(si1.Entry.Lines, entry.Lines.Select(l => l.Line));
        Assert.Equal(si1.CommandId, entry.Command.CommandId);
        Assert.Equal("sales.post-invoice", entry.Command.CommandName);
    }

    [Fact]
    public async Task A_document_explanation_returns_every_line_of_that_document_and_nothing_of_its_credit_memo()
    {
        var books = PostTwoInvoices();
        books.Run(At(12), Person, new PostCreditMemo(Guid.NewGuid(), "SI-1", new DateOnly(2026, 11, 10)));

        var explanation = await books.Explain(new DocumentTarget("SI-1"));

        Assert.NotNull(explanation);
        Assert.Equal(0m, explanation.Amount);
        Assert.Equal(1, explanation.EntryCount);
        var entry = Assert.Single(explanation.Entries);
        Assert.Equal(books.Entry("SI-1").Sequence, entry.Sequence);
        Assert.Equal("SI-1", entry.DocumentNo);
        Assert.Equal(new[] { Revenue, TaxPayable, Receivables }, entry.Lines.Select(l => l.Line.Account));
        Assert.Equal(new[] { -350.00m, -84.00m, 434.00m }, entry.Lines.Select(l => l.Line.Amount.Amount));
    }

    [Fact]
    public async Task Unknown_entries_lines_and_documents_explain_as_null()
    {
        var books = PostTwoInvoices();
        var si1 = books.Entry("SI-1");
        var missing = books.Kernel.Journal.Max(e => e.Sequence) + 100;

        Assert.Null(await books.Explain(new EntryTarget(missing)));
        Assert.Null(await books.Explain(new JournalLineTarget(missing, 0)));
        Assert.Null(await books.Explain(new JournalLineTarget(si1.Sequence, si1.Entry.Lines.Count)));
        Assert.Null(await books.Explain(new JournalLineTarget(si1.Sequence, -1)));
        Assert.Null(await books.Explain(new DocumentTarget("SI-404")));

        // The same targets that exist are found: the nulls above are about existence, nothing else.
        Assert.NotNull(await books.Explain(new JournalLineTarget(si1.Sequence, si1.Entry.Lines.Count - 1)));
        Assert.NotNull(await books.Explain(new DocumentTarget("SI-2")));
    }

    private static Books WithModulesAndInvoice(params IModule[] modules)
    {
        var books = Books.WithModules(modules);
        books.Run(At(9), Person, NewCustomer("C"));
        books.Run(At(10), Person, NewInvoice("C", 350.00m, new DateOnly(2026, 11, 5)));
        return books;
    }
}
