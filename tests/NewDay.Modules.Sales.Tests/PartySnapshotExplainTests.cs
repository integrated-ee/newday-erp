using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/party-snapshot.md</c> S13 beyond the invoice (code review of #247): a credit memo's
/// receivables line cites the snapshot it copied from its invoice, sourced to the credit memo; a document
/// without a snapshot gets no party facts; and only the document's own party line gets them, not line 0 of
/// any entry that happens to carry the same document number.
/// </summary>
public sealed class PartySnapshotExplainTests
{
    private static readonly DateOnly Nov20 = new(2026, 11, 20);

    private static UpdateCustomer Move() => new(Id(), CustomerC, Name: "Acme Group OÜ", VatNumber: Optional.Of("EE199999999"), Address: Optional.Of("Narva mnt 5, Tartu"));

    [Fact]
    public async Task Explaining_a_credit_memo_after_the_customer_changed_cites_the_invoices_snapshot_sourced_to_the_credit_memo()
    {
        var kernel = NewKernel(null, NewCustomer(), V1Invoice(), Move(), CreditMemo("SI-1", Nov20));
        var sc1 = SalesStreams.CreditMemo(Company, "SC-1");

        var explanation = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new DocumentTarget("SC-1")), Ct);

        var entry = Assert.Single(explanation!.Entries);
        var receivable = entry.Lines[0];
        Assert.Equal(EstonianAccounts.Receivables, receivable.Line.Account);
        var expected = PartySnapshotFacts.Of(PartySnapshotTests.C1, sc1).Select(f => (f.Code, f.Value, f.Source)).ToArray();
        Assert.Equal(5, expected.Length);
        Assert.Equal(expected, PartyFacts(receivable).Select(f => (f.Code, f.Value, f.Source)).ToArray());
        Assert.All(entry.Lines.Skip(1), l => Assert.Empty(PartyFacts(l)));
    }

    [Fact]
    public async Task Crediting_an_old_invoice_without_a_snapshot_gives_no_party_facts()
    {
        var kernel = NewKernel(null, NewCustomer(), Move());
        kernel.Seed(SalesStreams.Invoice(Company, "SI-1"), SalesInvoiceTests.V1Posted() with { Customer = null });
        Run(kernel, TestContexts.Default, CreditMemo("SI-1", Nov20));

        var explanation = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new DocumentTarget("SC-1")), Ct);

        var entry = Assert.Single(explanation!.Entries);
        Assert.All(entry.Lines, l => Assert.Empty(PartyFacts(l)));
    }

    [Fact]
    public void An_old_invoice_without_a_snapshot_gives_no_party_facts_on_its_receivables_line()
    {
        // The posting of an invoice as it was before snapshots: the same entry, events and audit, with the
        // posted event's customer member missing.
        var kernel = NewKernel(null, NewCustomer());
        var invoice = V1Invoice();
        Run(kernel, TestContexts.Default, invoice);
        var context = Context(kernel, invoice.CommandId, e => e is SalesInvoicePosted p ? p with { Customer = null } : e);

        Assert.Empty(PartyFacts(kernel, context));
    }

    [Fact]
    public void Line_0_of_another_entry_with_the_same_document_number_gets_no_party_facts()
    {
        var kernel = NewKernel(null, NewCustomer());
        var invoice = V1Invoice();
        Run(kernel, TestContexts.Default, invoice);
        var real = Context(kernel, invoice.CommandId, e => e);
        Assert.NotEmpty(PartyFacts(kernel, real));

        // A second entry of the same command and document number whose first line is not the customer's line.
        var lines = real.Entry.Entry.Lines;
        var second = new JournalEntry(
            real.Entry.Entry.PostingDate,
            [lines[1] with { Party = null }, lines[1] with { Account = EstonianAccounts.Receivables, Amount = new Money(-lines[1].Amount.Amount, lines[1].Amount.Currency), Party = null }],
            real.Entry.Entry.DocumentNo);
        var other = real with { Entry = new PostedEntry(real.Entry.Sequence + 1, invoice.CommandId, second) };

        Assert.Empty(PartyFacts(kernel, other));
    }

    private static LineExplainContext Context(InMemoryKernel kernel, Guid commandId, Func<Event, Event> map)
    {
        var entry = Assert.Single(kernel.Journal, e => e.CommandId == commandId);
        var audit = Assert.Single(kernel.Audit, a => a.CommandId == commandId);
        var events = kernel.Log.Where(e => e.CommandId == commandId).Select(e => e with { Event = map(e.Event) }).ToArray();
        return new LineExplainContext(entry, 0, audit, events);
    }

    private static ExplainFact[] PartyFacts(InMemoryKernel kernel, LineExplainContext context) =>
        kernel.Catalog.LineExplainers.SelectMany(x => x.Explain(context)).Where(IsParty).ToArray();

    private static ExplainFact[] PartyFacts(ExplainedLine line) => line.Facts.Where(IsParty).ToArray();

    private static bool IsParty(ExplainFact fact) => fact.Code.StartsWith("party.", StringComparison.Ordinal);
}
