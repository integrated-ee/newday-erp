using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// Spec <c>docs/specs/party-snapshot.md</c> S19 beyond the invoice (code review of #247): a credit memo's
/// payables line cites the snapshot it copied from its invoice, sourced to the credit memo; a document
/// without a snapshot gets no party facts; and only the document's own party line gets them, not line 0 of
/// any entry that happens to carry the same document number.
/// </summary>
public sealed class PurchasePartySnapshotExplainTests
{
    private static readonly DateOnly Nov20 = new(2026, 11, 20);

    private static UpdateVendor Move() => new(Id(), VendorV, Name: "Kontoritarbed Grupp OÜ", VatNumber: Optional.Of("EE199999998"), Address: Optional.Of("Tähe 4, Tartu"));

    [Fact]
    public async Task Explaining_a_purchase_credit_memo_after_the_vendor_changed_cites_the_invoices_snapshot_sourced_to_the_credit_memo()
    {
        var kernel = NewKernel(null, NewVendor(), P21Invoice(), Move(), CreditMemo("PI-1", Nov20, "KR-5"));
        var pc1 = PurchaseStreams.CreditMemo(Company, "PC-1");

        var explanation = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new DocumentTarget("PC-1")), Ct);

        var entry = Assert.Single(explanation!.Entries);
        var payable = entry.Lines[0];
        Assert.Equal(EstonianAccounts.Payables, payable.Line.Account);
        var expected = PartySnapshotFacts.Of(PurchasePartySnapshotTests.V1, pc1).Select(f => (f.Code, f.Value, f.Source)).ToArray();
        Assert.Equal(5, expected.Length);
        Assert.Equal(expected, PartyFacts(payable).Select(f => (f.Code, f.Value, f.Source)).ToArray());
        Assert.All(entry.Lines.Skip(1), l => Assert.Empty(PartyFacts(l)));
    }

    [Fact]
    public async Task Crediting_an_old_purchase_invoice_without_a_snapshot_gives_no_party_facts()
    {
        var kernel = NewKernel(null, NewVendor(), Move());
        kernel.Seed(PurchaseStreams.Invoice(Company, "PI-1"), PurchaseInvoiceTests.P21Posted() with { Vendor = null });
        Run(kernel, TestContexts.Default, CreditMemo("PI-1", Nov20, "KR-5"));

        var explanation = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new DocumentTarget("PC-1")), Ct);

        var entry = Assert.Single(explanation!.Entries);
        Assert.All(entry.Lines, l => Assert.Empty(PartyFacts(l)));
    }

    [Fact]
    public void An_old_purchase_invoice_without_a_snapshot_gives_no_party_facts_on_its_payables_line()
    {
        // The posting of an invoice as it was before snapshots: the same entry, events and audit, with the
        // posted event's vendor member missing.
        var kernel = NewKernel(null, NewVendor());
        var invoice = P21Invoice();
        Run(kernel, TestContexts.Default, invoice);
        var context = Context(kernel, invoice.CommandId, e => e is PurchaseInvoicePosted p ? p with { Vendor = null } : e);

        Assert.Empty(PartyFacts(kernel, context));
    }

    [Fact]
    public void Line_0_of_another_entry_with_the_same_document_number_gets_no_party_facts()
    {
        var kernel = NewKernel(null, NewVendor());
        var invoice = P21Invoice();
        Run(kernel, TestContexts.Default, invoice);
        var real = Context(kernel, invoice.CommandId, e => e);
        Assert.NotEmpty(PartyFacts(kernel, real));

        // A second entry of the same command and document number whose first line is not the vendor's line.
        var lines = real.Entry.Entry.Lines;
        var second = new JournalEntry(
            real.Entry.Entry.PostingDate,
            [lines[1] with { Party = null }, lines[1] with { Account = EstonianAccounts.Payables, Amount = new Money(-lines[1].Amount.Amount, lines[1].Amount.Currency), Party = null }],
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
