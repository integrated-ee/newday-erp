using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// Spec <c>docs/specs/explain-palette-et.md</c> E7 and E8 (#241): the expense lines of a purchase invoice or credit
/// memo cite the document lines posted into them; the payables line cites the vendor posting group, the due date and
/// the payment terms; every fact has a source.
/// </summary>
public sealed class PurchaseLineExplainCoverageTests
{
    private static readonly DateOnly Nov20 = new(2026, 11, 20);

    private static async Task<ExplainedEntry> ExplainDocumentAsync(InMemoryKernel kernel, string no)
    {
        var explanation = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new DocumentTarget(no)), Ct);
        Assert.NotNull(explanation);
        return Assert.Single(explanation.Entries);
    }

    private static ExplainedLine On(ExplainedEntry entry, string account) => Assert.Single(entry.Lines, l => l.Line.Account == account);

    private static (string Code, string Value, StreamId? Source)[] PostingFacts(ExplainedLine line) =>
        [.. line.Facts.Where(f => f.Code.StartsWith("posting.", StringComparison.Ordinal) || f.Code.StartsWith("document.", StringComparison.Ordinal)).Select(f => (f.Code, f.Value, f.Source))];

    [Fact]
    public async Task E7_each_expense_line_of_PI_1_cites_its_document_line_and_no_posting_setup()
    {
        // [SCENARIO] E7: 4000 = 2 × 150.00, 4100 = 1 × 40.00; the accounts were chosen on the lines, so no setup row is cited.
        var kernel = NewKernel(null, NewVendor(), P21Invoice());
        var pi1 = PurchaseStreams.Invoice(Company, "PI-1");

        var entry = await ExplainDocumentAsync(kernel, "PI-1");

        Assert.Equal(new (string, string, StreamId?)[] { (PostingLineFacts.SourceLine, "300.00", pi1) }, PostingFacts(On(entry, EstonianAccounts.Purchases)));
        Assert.Equal(new (string, string, StreamId?)[] { (PostingLineFacts.SourceLine, "40.00", pi1) }, PostingFacts(On(entry, OtherExpenses)));
    }

    [Fact]
    public async Task E7_the_payables_line_cites_the_vendor_group_the_due_date_and_the_terms_after_the_party_snapshot()
    {
        // [SCENARIO] E7: V is DOMESTIC with 14 days; A-1001 dated 3 Nov is due 17 Nov.
        var kernel = NewKernel(null, NewVendor(), P21Invoice());
        var pi1 = PurchaseStreams.Invoice(Company, "PI-1");

        var payable = On(await ExplainDocumentAsync(kernel, "PI-1"), EstonianAccounts.Payables);

        Assert.Equal(PartySnapshotFacts.Name, payable.Facts[0].Code);
        Assert.Equal(
            new (string, string, StreamId?)[]
            {
                (PostingLineFacts.PartyGroup, EstonianPostingGroups.Domestic, FinanceStreams.VendorPostingGroup(Company, EstonianPostingGroups.Domestic)),
                (PostingLineFacts.DueDate, "2026-11-17", pi1),
                (PostingLineFacts.PaymentTerms, "14", pi1),
            },
            PostingFacts(payable));
    }

    [Fact]
    public async Task E7_two_lines_to_the_same_account_are_both_cited_in_line_order()
    {
        var kernel = NewKernel(null, NewVendor(), Invoice(Line(2m, 150.00m, "Paper"), Line(1m, 40.00m, "Toner"), Line(1m, 12.50m, "Courier", OtherExpenses)));

        var entry = await ExplainDocumentAsync(kernel, "PI-1");

        Assert.Equal(new[] { "300.00", "40.00" }, On(entry, EstonianAccounts.Purchases).Facts.Where(f => f.Code == PostingLineFacts.SourceLine).Select(f => f.Value).ToArray());
        Assert.Equal(new[] { "12.50" }, On(entry, OtherExpenses).Facts.Where(f => f.Code == PostingLineFacts.SourceLine).Select(f => f.Value).ToArray());
    }

    [Fact]
    public async Task E8_the_credit_memo_cites_its_lines_sourced_to_itself_and_the_vendor_group_without_a_due_date()
    {
        // [SCENARIO] E8
        var kernel = NewKernel(null, NewVendor(), P21Invoice(), CreditMemo("PI-1", Nov20, "KR-5"));
        var pc1 = PurchaseStreams.CreditMemo(Company, "PC-1");

        var entry = await ExplainDocumentAsync(kernel, "PC-1");

        Assert.Equal(new (string, string, StreamId?)[] { (PostingLineFacts.SourceLine, "300.00", pc1) }, PostingFacts(On(entry, EstonianAccounts.Purchases)));
        Assert.Equal(
            new (string, string, StreamId?)[] { (PostingLineFacts.PartyGroup, EstonianPostingGroups.Domestic, FinanceStreams.VendorPostingGroup(Company, EstonianPostingGroups.Domestic)) },
            PostingFacts(On(entry, EstonianAccounts.Payables)));
    }

    [Fact]
    public async Task E13_no_line_of_a_purchase_invoice_or_credit_memo_is_empty_and_every_fact_has_a_source()
    {
        var kernel = NewKernel(null, NewVendor(), P21Invoice(), CreditMemo("PI-1", Nov20, "KR-5"));

        foreach (var no in new[] { "PI-1", "PC-1" })
        {
            var entry = await ExplainDocumentAsync(kernel, no);
            Assert.All(entry.Lines, line =>
            {
                Assert.NotEmpty(line.Facts);
                Assert.All(line.Facts, f => Assert.True(f.Source is not null, $"{no} line {line.Index} ({line.Line.Account}): fact {f.Code} has no source."));
            });
        }
    }
}
