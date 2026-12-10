using static NewDay.Kernel.Tests.Audit.Books;
using static NewDay.Kernel.Tests.Audit.SalesTestModule;

namespace NewDay.Kernel.Tests.Audit;

/// <summary>
/// Spec E1 (slice 1, section 6): explaining a balance walks back to the journal entries behind it and,
/// for each, the command that posted it, who issued it (person or agent, and for whom), when, and from
/// which source document. Also the balance filters: party, account, posting dates, and what an empty
/// match looks like.
/// </summary>
public sealed class ExplainBalanceTests
{
    private static readonly PartyRef C = Party("C");

    private static readonly SourceReference OrderEmail = new("email", "<order-77@customer.example>", Label: "Order 77");

    private static readonly SourceReference OrderPdf = new("file", "evidence/3f/ab12", "sha256:3fab12", "order-77.pdf");

    /// <summary>
    /// SI-1 for C (person, from an email and its PDF), SI-2 for D, a prepayment from C on another
    /// account, then SC-1 crediting SI-1 issued by an agent for the person. Returns the commands.
    /// </summary>
    private static (PostInvoice Si1, PostCreditMemo Sc1) PostE1(Books books, decimal? creditNet = null)
    {
        books.Run(At(9), Person, NewCustomer("C", "Customer C"), NewCustomer("D", "Customer D"));
        var si1 = NewInvoice("C", 350.00m, new DateOnly(2026, 11, 5));
        books.Run(At(10), Person with { Provenance = new Provenance("Order 77 received by email", [OrderEmail, OrderPdf]) }, si1);
        books.Run(At(11), Person, NewInvoice("D", 1000.00m, new DateOnly(2026, 11, 6)));
        books.Run(At(12), Person, new ReceivePrepayment(Guid.NewGuid(), "C", new DateOnly(2026, 11, 7), 200.00m));
        var sc1 = new PostCreditMemo(Guid.NewGuid(), "SI-1", new DateOnly(2026, 11, 10), creditNet);
        books.Run(At(13), Agent with { Provenance = new Provenance("Customer returned the goods") }, sc1);
        return (si1, sc1);
    }

    [Fact]
    public async Task E1_receivables_balance_of_a_customer_lists_its_entries_with_command_actor_time_and_source()
    {
        var books = Books.With();
        var (si1, sc1) = PostE1(books);
        var target = new BalanceTarget(Receivables, C);

        // A person's explain panel asks for free text (reasons, source labels).
        var explanation = await books.Explain(target, includeFreeText: true);

        Assert.NotNull(explanation);
        Assert.Equal(target, explanation.Target);
        Assert.Equal(0m, explanation.Amount);
        Assert.Equal("EUR", explanation.Currency);
        Assert.Equal(2, explanation.EntryCount);
        Assert.False(explanation.Truncated);
        Assert.Equal(new[] { books.Entry("SI-1").Sequence, books.Entry("SC-1").Sequence }, explanation.Entries.Select(e => e.Sequence));

        var invoice = explanation.Entries[0];
        Assert.Equal("SI-1", invoice.DocumentNo);
        Assert.Equal(new DateOnly(2026, 11, 5), invoice.PostingDate);
        Assert.Equal("Sales invoice SI-1", invoice.Description);
        Assert.Equal(434.00m, invoice.Amount);
        var receivable = Assert.Single(invoice.Lines);
        Assert.Equal(2, receivable.Index);
        Assert.Equal(Receivables, receivable.Line.Account);
        Assert.Equal(C, receivable.Line.Party);
        Assert.Equal(434.00m, receivable.Line.Amount.Amount);

        var issued = invoice.Command;
        Assert.Equal(si1.CommandId, issued.CommandId);
        Assert.Equal("sales.post-invoice", issued.CommandName);
        Assert.Equal(si1.CommandId, issued.PlanId);
        Assert.Equal(new Actor("test-user", ActorKind.Person), issued.Actor);
        Assert.Null(issued.OnBehalfOf);
        Assert.Equal(At(10), issued.CommittedAt);
        Assert.Equal("Order 77 received by email", issued.Reason);
        Assert.Equal(new[] { OrderEmail, OrderPdf }, issued.Sources);
        Assert.Empty(issued.PolicyDecisions);
        Assert.Equal(new[] { new EventRef(Invoice("SI-1"), 1, "sales.invoice-posted") }, issued.Events);

        var credit = explanation.Entries[1];
        Assert.Equal("SC-1", credit.DocumentNo);
        Assert.Equal(new DateOnly(2026, 11, 10), credit.PostingDate);
        Assert.Equal(-434.00m, credit.Amount);
        var reversed = Assert.Single(credit.Lines);
        Assert.Equal(2, reversed.Index);
        Assert.Equal(-434.00m, reversed.Line.Amount.Amount);

        var credited = credit.Command;
        Assert.Equal(sc1.CommandId, credited.CommandId);
        Assert.Equal("sales.post-credit-memo", credited.CommandName);
        Assert.Equal(new Actor("test-agent", ActorKind.Agent), credited.Actor);
        Assert.Equal(new Actor("test-user", ActorKind.Person), credited.OnBehalfOf);
        Assert.Equal(At(13), credited.CommittedAt);
        Assert.Equal("Customer returned the goods", credited.Reason);
        Assert.Empty(credited.Sources);
        Assert.Equal(
            new[] { new EventRef(CreditMemo("SC-1"), 1, "sales.credit-memo-posted"), new EventRef(Invoice("SI-1"), 2, "sales.invoice-credited") },
            credited.Events);
    }

    [Fact]
    public async Task E1_by_default_reasons_and_source_labels_are_left_out_but_kinds_ids_and_hashes_kept()
    {
        // Design rule 7: an agent explaining a number must not receive outside text (an email's words,
        // a sender's file name) on its way to choosing its next command. The evidence stays traceable.
        var books = Books.With();
        var (si1, sc1) = PostE1(books);

        var explanation = await books.Explain(new BalanceTarget(Receivables, C));

        Assert.NotNull(explanation);
        Assert.Equal(new[] { si1.CommandId, sc1.CommandId }, explanation.Entries.Select(e => e.Command.CommandId));
        Assert.All(explanation.Entries, e => Assert.Null(e.Command.Reason));
        var sources = explanation.Entries[0].Command.Sources;
        Assert.Equal(new[] { OrderEmail with { Label = null }, OrderPdf with { Label = null } }, sources);
        Assert.Equal("sha256:3fab12", sources[1].ContentHash);

        // Everything that is not free text is unchanged.
        Assert.Equal(new Actor("test-agent", ActorKind.Agent), explanation.Entries[1].Command.Actor);
        Assert.Equal(new Actor("test-user", ActorKind.Person), explanation.Entries[1].Command.OnBehalfOf);
        Assert.Equal(At(10), explanation.Entries[0].Command.CommittedAt);
        Assert.Equal(0m, explanation.Amount);
    }

    [Fact]
    public async Task Free_text_redaction_applies_to_entry_line_and_document_targets_too()
    {
        var books = Books.With();
        PostE1(books);
        var si1 = books.Entry("SI-1");
        ExplainTarget[] targets = [new EntryTarget(si1.Sequence), new JournalLineTarget(si1.Sequence, 2), new DocumentTarget("SI-1"), new BalanceTarget(Party: C)];

        foreach (var target in targets)
        {
            var redacted = await books.Explain(target);
            var full = await books.Explain(target, includeFreeText: true);

            Assert.NotNull(redacted);
            Assert.NotNull(full);
            var redactedInvoice = Assert.Single(redacted.Entries, e => e.Sequence == si1.Sequence).Command;
            var fullInvoice = Assert.Single(full.Entries, e => e.Sequence == si1.Sequence).Command;
            Assert.Null(redactedInvoice.Reason);
            Assert.All(redactedInvoice.Sources, s => Assert.Null(s.Label));
            Assert.Equal("Order 77 received by email", fullInvoice.Reason);
            Assert.Equal(new[] { OrderEmail, OrderPdf }, fullInvoice.Sources);
        }
    }

    [Fact]
    public async Task E1_after_a_partial_credit_memo_the_balance_is_what_is_still_owed()
    {
        // 350.00 + 24% = 434.00 invoiced; 100.00 + 24.00 credited; 310.00 still owed.
        var books = Books.With();
        PostE1(books, creditNet: 100.00m);

        var explanation = await books.Explain(new BalanceTarget(Receivables, C));

        Assert.NotNull(explanation);
        Assert.Equal(310.00m, explanation.Amount);
        Assert.Equal(2, explanation.EntryCount);
        Assert.Equal(new[] { 434.00m, -124.00m }, explanation.Entries.Select(e => e.Amount));
        Assert.Equal(new string?[] { "SI-1", "SC-1" }, explanation.Entries.Select(e => e.DocumentNo));
    }

    [Fact]
    public async Task A_party_balance_without_an_account_covers_the_party_on_every_account_and_nothing_else()
    {
        // C: +434 receivables (SI-1), -200 prepayments, -434 receivables (SC-1). D's invoice is not C's.
        var books = Books.With();
        PostE1(books);

        var explanation = await books.Explain(new BalanceTarget(Party: C));

        Assert.NotNull(explanation);
        Assert.Equal(-200.00m, explanation.Amount);
        Assert.Equal(3, explanation.EntryCount);
        Assert.Equal(new string?[] { "SI-1", null, "SC-1" }, explanation.Entries.Select(e => e.DocumentNo));
        var prepayment = explanation.Entries[1];
        var line = Assert.Single(prepayment.Lines);
        Assert.Equal(Prepayments, line.Line.Account);
        Assert.Equal(1, line.Index);
        Assert.All(explanation.Entries.SelectMany(e => e.Lines), l => Assert.Equal(C, l.Line.Party));
    }

    [Fact]
    public async Task An_account_balance_without_a_party_covers_every_party_on_that_account_only()
    {
        // Receivables: C nets to 0, D owes 1240.00 (1000.00 + 24%). Revenue and tax lines are not receivables.
        var books = Books.With();
        PostE1(books);

        var explanation = await books.Explain(new BalanceTarget(Receivables));

        Assert.NotNull(explanation);
        Assert.Equal(1240.00m, explanation.Amount);
        Assert.Equal(3, explanation.EntryCount);
        Assert.Equal(new string?[] { "SI-1", "SI-2", "SC-1" }, explanation.Entries.Select(e => e.DocumentNo));
        Assert.All(explanation.Entries, e => Assert.Equal(Receivables, Assert.Single(e.Lines).Line.Account));
    }

    [Fact]
    public async Task Posting_date_bounds_are_inclusive_on_both_ends()
    {
        // SI-1 posts on 5 Nov, SC-1 on 10 Nov.
        var books = Books.With();
        PostE1(books);

        var upToInvoice = await books.Explain(new BalanceTarget(Receivables, C, To: new DateOnly(2026, 11, 5)));
        var fromCredit = await books.Explain(new BalanceTarget(Receivables, C, From: new DateOnly(2026, 11, 10)));
        var both = await books.Explain(new BalanceTarget(Receivables, C, From: new DateOnly(2026, 11, 5), To: new DateOnly(2026, 11, 10)));
        var between = await books.Explain(new BalanceTarget(Receivables, C, From: new DateOnly(2026, 11, 6), To: new DateOnly(2026, 11, 9)));

        Assert.NotNull(upToInvoice);
        Assert.Equal(434.00m, upToInvoice.Amount);
        Assert.Equal("SI-1", Assert.Single(upToInvoice.Entries).DocumentNo);

        Assert.NotNull(fromCredit);
        Assert.Equal(-434.00m, fromCredit.Amount);
        Assert.Equal("SC-1", Assert.Single(fromCredit.Entries).DocumentNo);

        Assert.NotNull(both);
        Assert.Equal(2, both.EntryCount);

        Assert.NotNull(between);
        Assert.Equal(0, between.EntryCount);
        Assert.Empty(between.Entries);
    }

    [Fact]
    public async Task A_balance_with_no_matching_lines_is_zero_with_no_entries_and_no_currency()
    {
        var books = Books.With();
        PostE1(books);

        var explanation = await books.Explain(new BalanceTarget(Receivables, Party("NOBODY")));

        Assert.NotNull(explanation);
        Assert.Equal(0m, explanation.Amount);
        Assert.Null(explanation.Currency);
        Assert.Equal(0, explanation.EntryCount);
        Assert.False(explanation.Truncated);
        Assert.NotNull(explanation.Entries);
        Assert.Empty(explanation.Entries);
    }

    [Fact]
    public async Task A_balance_on_an_empty_ledger_is_zero_not_null()
    {
        var books = Books.With();

        var explanation = await books.Explain(new BalanceTarget(Receivables));

        Assert.NotNull(explanation);
        Assert.Equal(0m, explanation.Amount);
        Assert.Empty(explanation.Entries);
    }

    [Fact]
    public async Task More_matches_than_MaxEntries_lists_the_first_entries_but_counts_and_sums_all()
    {
        var books = Books.With();
        books.Run(Person, NewCustomer("C"));
        books.Run(Person, NewInvoice("C", 100.00m));
        books.Run(Person, NewInvoice("C", 200.00m));
        books.Run(Person, NewInvoice("C", 300.00m));

        var truncated = await books.Explain(new BalanceTarget(Receivables, C), maxEntries: 2);
        var exact = await books.Explain(new BalanceTarget(Receivables, C), maxEntries: 3);

        Assert.NotNull(truncated);
        Assert.True(truncated.Truncated);
        Assert.Equal(3, truncated.EntryCount);
        Assert.Equal(744.00m, truncated.Amount); // 600.00 + 24%
        Assert.Equal(new string?[] { "SI-1", "SI-2" }, truncated.Entries.Select(e => e.DocumentNo));

        Assert.NotNull(exact);
        Assert.False(exact.Truncated);
        Assert.Equal(3, exact.Entries.Count);
        Assert.Equal(744.00m, exact.Amount);
    }
}
