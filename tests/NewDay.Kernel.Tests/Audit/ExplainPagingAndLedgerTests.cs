using static NewDay.Kernel.Tests.Audit.Books;
using static NewDay.Kernel.Tests.Audit.SalesTestModule;

namespace NewDay.Kernel.Tests.Audit;

/// <summary>
/// Paging through a large balance, primary-ledger-only totals, and a failing module explainer.
/// A receivables account has many thousands of entries, so explain pages its detail by sequence while
/// the amount and count always cover everything; a parallel ledger must never double a balance; and
/// when a partner's explainer breaks, the error must name it.
/// </summary>
public sealed class ExplainPagingAndLedgerTests
{
    private static readonly PartyRef C = Party("C");

    /// <summary>C gets SI-1, SI-3, SI-4, SI-6, SI-7 (100..500 net, 1860.00 gross in total); D gets SI-2 and SI-5 in between.</summary>
    private static (Books Books, long[] CEntries) InterleavedInvoices()
    {
        var books = Books.With();
        books.Run(Person, NewCustomer("C"), NewCustomer("D"));
        books.Run(Person, NewInvoice("C", 100.00m));
        books.Run(Person, NewInvoice("D", 100.00m));
        books.Run(Person, NewInvoice("C", 200.00m));
        books.Run(Person, NewInvoice("C", 300.00m));
        books.Run(Person, NewInvoice("D", 100.00m));
        books.Run(Person, NewInvoice("C", 400.00m));
        books.Run(Person, NewInvoice("C", 500.00m));
        return (books, new[] { "SI-1", "SI-3", "SI-4", "SI-6", "SI-7" }.Select(no => books.Entry(no).Sequence).ToArray());
    }

    [Fact]
    public async Task Pages_follow_the_last_listed_sequence_and_keep_the_totals_of_every_page()
    {
        var (books, c) = InterleavedInvoices();
        var target = new BalanceTarget(Receivables, C);

        var first = await books.Explain(target, maxEntries: 2);
        var second = await books.Explain(target, maxEntries: 2, after: c[1]);
        var last = await books.Explain(target, maxEntries: 2, after: c[3]);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotNull(last);
        Assert.Equal(new[] { c[0], c[1] }, first.Entries.Select(e => e.Sequence));
        Assert.Equal(new[] { c[2], c[3] }, second.Entries.Select(e => e.Sequence));
        Assert.Equal(new[] { c[4] }, last.Entries.Select(e => e.Sequence));
        Assert.Equal(new[] { true, true, false }, new[] { first.Truncated, second.Truncated, last.Truncated });
        Assert.All(new[] { first, second, last }, page =>
        {
            Assert.Equal(1860.00m, page.Amount);
            Assert.Equal(5, page.EntryCount);
            Assert.Equal("EUR", page.Currency);
        });
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(6)]
    public async Task Walking_every_page_visits_each_entry_once_in_order_and_only_the_last_page_is_not_truncated(int pageSize)
    {
        var (books, c) = InterleavedInvoices();
        var target = new BalanceTarget(Receivables, C);
        var pages = new List<Explanation>();
        long? after = null;
        do
        {
            var page = await books.Explain(target, maxEntries: pageSize, after: after);
            Assert.NotNull(page);
            pages.Add(page);
            Assert.True(pages.Count <= c.Length, "Paging must end.");
            after = page.Entries.Count > 0 ? page.Entries[^1].Sequence : after;
        }
        while (pages[^1].Truncated);

        Assert.Equal(c, pages.SelectMany(p => p.Entries).Select(e => e.Sequence));
        Assert.Equal((c.Length + pageSize - 1) / pageSize, pages.Count);
        Assert.All(pages.SkipLast(1), p => Assert.Equal(pageSize, p.Entries.Count));
    }

    [Fact]
    public async Task After_may_be_the_sequence_of_an_entry_that_does_not_match()
    {
        var (books, c) = InterleavedInvoices();

        var page = await books.Explain(new BalanceTarget(Receivables, C), maxEntries: 2, after: books.Entry("SI-2").Sequence);

        Assert.NotNull(page);
        Assert.Equal(new[] { c[1], c[2] }, page.Entries.Select(e => e.Sequence));
        Assert.True(page.Truncated);
    }

    [Fact]
    public async Task A_page_after_the_last_entry_is_empty_and_not_truncated_but_keeps_the_totals()
    {
        var (books, c) = InterleavedInvoices();

        var page = await books.Explain(new BalanceTarget(Receivables, C), after: c[^1]);

        Assert.NotNull(page);
        Assert.Empty(page.Entries);
        Assert.False(page.Truncated);
        Assert.Equal(1860.00m, page.Amount);
        Assert.Equal(5, page.EntryCount);
        Assert.Equal("EUR", page.Currency);
    }

    [Fact]
    public async Task A_line_target_ignores_After()
    {
        var (books, c) = InterleavedInvoices();

        var line = await books.Explain(new JournalLineTarget(c[0], 2), after: c[^1]);

        Assert.NotNull(line);
        var entry = Assert.Single(line.Entries);
        Assert.Equal(c[0], entry.Sequence);
        Assert.Equal(2, Assert.Single(entry.Lines).Index);
        Assert.Equal(124.00m, line.Amount);
    }

    /// <summary>SI-1 for C (434.00 receivables); ADJ-1: primary 1200 +100 / 3000 -100, parallel 1200 +500 (C) / 3900 -500.</summary>
    private static (Books Books, PostedEntry Adjustment) WithParallelLedger()
    {
        var books = Books.With();
        books.Run(Person, NewCustomer("C"));
        books.Run(Person, NewInvoice("C", 350.00m));
        books.Run(Person, new PostAdjustment(Guid.NewGuid(), "C", "ADJ-1", new DateOnly(2026, 11, 6), 100.00m, 500.00m));
        return (books, books.Entry("ADJ-1"));
    }

    [Fact]
    public async Task Only_primary_ledger_lines_count_in_a_party_balance_on_an_account()
    {
        var (books, adjustment) = WithParallelLedger();

        var explanation = await books.Explain(new BalanceTarget(Receivables, C));

        Assert.NotNull(explanation);
        Assert.Equal(534.00m, explanation.Amount); // 434.00 + 100.00; the parallel 500.00 must not double it
        Assert.Equal(2, explanation.EntryCount);
        var adjusted = Assert.Single(explanation.Entries, e => e.Sequence == adjustment.Sequence);
        var line = Assert.Single(adjusted.Lines);
        Assert.Equal(0, line.Index);
        Assert.Null(line.Line.Ledger);
        Assert.Equal(100.00m, adjusted.Amount);
    }

    [Fact]
    public async Task Only_primary_ledger_lines_count_in_a_party_balance_over_all_accounts()
    {
        var (books, _) = WithParallelLedger();

        var explanation = await books.Explain(new BalanceTarget(Party: C));

        Assert.NotNull(explanation);
        Assert.Equal(534.00m, explanation.Amount);
        Assert.All(explanation.Entries.SelectMany(e => e.Lines), l => Assert.Null(l.Line.Ledger));
    }

    [Fact]
    public async Task An_account_used_only_by_a_parallel_ledger_has_no_primary_balance()
    {
        var (books, _) = WithParallelLedger();

        var explanation = await books.Explain(new BalanceTarget(ParallelOnly));

        Assert.NotNull(explanation);
        Assert.Equal(0m, explanation.Amount);
        Assert.Equal(0, explanation.EntryCount);
        Assert.Null(explanation.Currency);
        Assert.Empty(explanation.Entries);
    }

    [Fact]
    public async Task Entry_and_document_targets_list_only_primary_ledger_lines()
    {
        var (books, adjustment) = WithParallelLedger();

        var byEntry = await books.Explain(new EntryTarget(adjustment.Sequence));
        var byDocument = await books.Explain(new DocumentTarget("ADJ-1"));

        Assert.All(new[] { byEntry, byDocument }, explanation =>
        {
            Assert.NotNull(explanation);
            Assert.Equal(0m, explanation.Amount);
            var entry = Assert.Single(explanation.Entries);
            Assert.Equal(new[] { 0, 1 }, entry.Lines.Select(l => l.Index));
            Assert.Equal(new[] { Receivables, Revenue }, entry.Lines.Select(l => l.Line.Account));
            Assert.All(entry.Lines, l => Assert.Null(l.Line.Ledger));
        });
    }

    [Fact]
    public async Task A_line_target_can_still_address_a_parallel_ledger_line_by_index()
    {
        var (books, adjustment) = WithParallelLedger();

        var receivable = await books.Explain(new JournalLineTarget(adjustment.Sequence, 2));
        var parallelOnly = await books.Explain(new JournalLineTarget(adjustment.Sequence, 3));

        Assert.NotNull(receivable);
        var line = Assert.Single(Assert.Single(receivable.Entries).Lines);
        Assert.Equal(2, line.Index);
        Assert.Equal(adjustment.Entry.Lines[2], line.Line);
        Assert.Equal(ParallelLedger, line.Line.Ledger);

        Assert.NotNull(parallelOnly);
        var other = Assert.Single(Assert.Single(parallelOnly.Entries).Lines);
        Assert.Equal(3, other.Index);
        Assert.Equal(ParallelOnly, other.Line.Account);
    }

    [Fact]
    public async Task A_failing_line_explainer_is_named_in_the_error_with_the_original_as_inner_exception()
    {
        // A partner module's explainer breaking must point at that module, not look like a kernel bug.
        var books = Books.With(new FaultyExplainerModule());
        books.Run(Person, NewCustomer("C"));
        books.Run(Person, NewInvoice("C", 350.00m));
        var si1 = books.Entry("SI-1");

        var onBalance = await Assert.ThrowsAsync<InvalidOperationException>(() => books.Explain(new BalanceTarget(Receivables, C)));
        var onLine = await Assert.ThrowsAsync<InvalidOperationException>(() => books.Explain(new JournalLineTarget(si1.Sequence, 1)));

        Assert.All(new[] { onBalance, onLine }, e =>
        {
            Assert.Contains(typeof(ThrowingLineExplainer).FullName!, e.Message, StringComparison.Ordinal);
            Assert.Same(ThrowingLineExplainer.Failure, e.InnerException);
        });
    }

    [Fact]
    public void A_failing_line_explainer_leaves_a_command_results_party_line_with_its_stored_text_and_reports_the_failure()
    {
        // ADR 0024: a party name in a command result is display only, so an explainer failing there must not fail the
        // result (a committed command, and every retry of it, would answer an error): the line keeps its stored text and
        // the failure is reported (the gateway logs it).
        var books = Books.With(new FaultyExplainerModule());
        books.Run(Person, NewCustomer("C"));
        var result = books.Run(Person, NewInvoice("C", 350.00m));
        var step = Assert.Single(result.Steps);
        var failures = new List<Exception>();

        var texts = PartyLineNames.Texts(books.Kernel.Catalog, Person, result.PlanId, 0, step, failures.Add);

        var entry = Assert.Single(step.JournalEntries);
        Assert.Contains(entry.Lines, l => l.Party is not null);
        Assert.Equal(entry.Lines.Select(l => l.Description), Assert.Single(texts));
        Assert.Equal(entry.Lines.Count(l => l.Party is not null), failures.Count);
        Assert.All(failures, e => Assert.Same(ThrowingLineExplainer.Failure, e.InnerException));
    }
}
