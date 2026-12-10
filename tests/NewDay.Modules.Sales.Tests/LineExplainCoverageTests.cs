using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/explain-palette-et.md</c> E1–E6 and E13 (#241): explain answers "why this account, why this
/// amount" for the revenue and receivables lines of sales invoices and credit memos, from what was posted, with a
/// source on every fact. Codes in <see cref="PostingLineFacts"/>.
/// </summary>
public sealed class LineExplainCoverageTests
{
    private static readonly DateOnly Nov20 = new(2026, 11, 20);

    /// <summary>The QA invoice: SERVICES 3 × 100.00 and GOODS 1 × 50.00 at 24 %, GOODS 1 × 21.00 at 9 %; all revenue to 3000.</summary>
    private static PostSalesInvoice Si2Lines(Guid? commandId = null) => new(
        commandId ?? Id(),
        CustomerC,
        Nov5,
        [
            Line(3m, 100.00m, "Consulting"),
            Line(1m, 50.00m, "Boxes", productGroup: EstonianPostingGroups.Goods),
            Line(1m, 21.00m, "Book", productGroup: EstonianPostingGroups.Goods, taxCategory: EstonianTaxCategories.Reduced9),
        ]);

    private static StreamId Doc(string no) => no.StartsWith("SC-", StringComparison.Ordinal) ? SalesStreams.CreditMemo(Company, no) : SalesStreams.Invoice(Company, no);

    private static StreamId Setup(string product) => FinanceStreams.GeneralPostingSetup(Company, EstonianPostingGroups.Domestic, product);

    private static async Task<ExplainedEntry> ExplainDocumentAsync(InMemoryKernel kernel, string no)
    {
        var explanation = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new DocumentTarget(no)), Ct);
        Assert.NotNull(explanation);
        return Assert.Single(explanation.Entries);
    }

    private static ExplainedLine On(ExplainedEntry entry, string account) => Assert.Single(entry.Lines, l => l.Line.Account == account);

    /// <summary>The facts of this change (posting.*, document.*), as (code, value, source), in order.</summary>
    private static (string Code, string Value, StreamId? Source)[] PostingFacts(ExplainedLine line) =>
        [.. line.Facts.Where(f => f.Code.StartsWith("posting.", StringComparison.Ordinal) || f.Code.StartsWith("document.", StringComparison.Ordinal)).Select(f => (f.Code, f.Value, f.Source))];

    [Fact]
    public async Task E1_the_revenue_line_of_SI_2_cites_its_three_invoice_lines_and_the_two_posting_setup_rows_that_chose_3000()
    {
        // [SCENARIO] E1: 371.00 on 3000 = 300.00 + 50.00 + 21.00, chosen by DOMESTIC × SERVICES and DOMESTIC × GOODS.
        var kernel = NewKernel(null, NewCustomer(), Si2Lines());

        var entry = await ExplainDocumentAsync(kernel, "SI-1");
        var revenue = On(entry, EstonianAccounts.Revenue);

        Assert.Equal(-371.00m, revenue.Line.Amount.Amount);
        Assert.Equal(
            new (string, string, StreamId?)[]
            {
                (PostingLineFacts.SourceLine, "300.00", Doc("SI-1")),
                (PostingLineFacts.SourceLine, "50.00", Doc("SI-1")),
                (PostingLineFacts.SourceLine, "21.00", Doc("SI-1")),
                (PostingLineFacts.Setup, "DOMESTIC × SERVICES", Setup(EstonianPostingGroups.Services)),
                (PostingLineFacts.Setup, "DOMESTIC × GOODS", Setup(EstonianPostingGroups.Goods)),
            },
            PostingFacts(revenue));
        // The tax engine's facts stay on the VAT lines only.
        Assert.DoesNotContain(revenue.Facts, f => f.Code.StartsWith("tax.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task E1_one_revenue_line_per_account_cites_only_the_document_lines_posted_into_it()
    {
        // [SCENARIO] Two invoices: the second invoice's lines never appear on the first invoice's revenue line, and a
        // one-group invoice names one setup row, not every row of the company.
        var kernel = NewKernel(null, NewCustomer(), V1Invoice(), Si2Lines());

        var si1 = await ExplainDocumentAsync(kernel, "SI-1");

        Assert.Equal(
            new (string, string, StreamId?)[]
            {
                (PostingLineFacts.SourceLine, "300.00", Doc("SI-1")),
                (PostingLineFacts.SourceLine, "50.00", Doc("SI-1")),
                (PostingLineFacts.Setup, "DOMESTIC × SERVICES", Setup(EstonianPostingGroups.Services)),
            },
            PostingFacts(On(si1, EstonianAccounts.Revenue)));
    }

    [Fact]
    public async Task E2_the_receivables_line_cites_the_customer_posting_group_the_due_date_and_the_payment_terms()
    {
        // [SCENARIO] E2: C is DOMESTIC with 14 days; SI-1 dated 5 Nov is due 19 Nov. The party snapshot comes first (S13).
        var kernel = NewKernel(null, NewCustomer(), V1Invoice());

        var receivable = On(await ExplainDocumentAsync(kernel, "SI-1"), EstonianAccounts.Receivables);

        Assert.Equal(
            new[] { PartySnapshotFacts.Name, PartySnapshotFacts.RegistrationNumber, PartySnapshotFacts.VatNumber, PartySnapshotFacts.Address, PartySnapshotFacts.Version },
            receivable.Facts.Where(f => f.Code.StartsWith("party.", StringComparison.Ordinal)).Select(f => f.Code).ToArray());
        Assert.Equal(
            new (string, string, StreamId?)[]
            {
                (PostingLineFacts.PartyGroup, EstonianPostingGroups.Domestic, FinanceStreams.CustomerPostingGroup(Company, EstonianPostingGroups.Domestic)),
                (PostingLineFacts.DueDate, "2026-11-19", Doc("SI-1")),
                (PostingLineFacts.PaymentTerms, "14", Doc("SI-1")),
            },
            PostingFacts(receivable));
    }

    [Fact]
    public async Task E3_explain_shows_the_group_and_terms_as_posted_not_the_customers_current_ones()
    {
        // [SCENARIO] E3: C moves to EU with 30 days after SI-1; SI-1's explanation does not change.
        var kernel = NewKernel(null, NewCustomer(), V1Invoice());
        Run(kernel, TestContexts.Default, new UpdateCustomer(Id(), CustomerC, PostingGroup: EstonianPostingGroups.EuropeanUnion, PaymentTermsDays: Optional.Of(30)));

        var entry = await ExplainDocumentAsync(kernel, "SI-1");

        Assert.Equal(
            new (string, string, StreamId?)[]
            {
                (PostingLineFacts.PartyGroup, EstonianPostingGroups.Domestic, FinanceStreams.CustomerPostingGroup(Company, EstonianPostingGroups.Domestic)),
                (PostingLineFacts.DueDate, "2026-11-19", Doc("SI-1")),
                (PostingLineFacts.PaymentTerms, "14", Doc("SI-1")),
            },
            PostingFacts(On(entry, EstonianAccounts.Receivables)));
        Assert.Contains((PostingLineFacts.Setup, "DOMESTIC × SERVICES", (StreamId?)Setup(EstonianPostingGroups.Services)), PostingFacts(On(entry, EstonianAccounts.Revenue)));

        // A new invoice cites the customer's new group and terms.
        Run(kernel, TestContexts.Default, V1Invoice());
        var si2 = await ExplainDocumentAsync(kernel, "SI-2");
        Assert.Equal(
            new (string, string, StreamId?)[]
            {
                (PostingLineFacts.PartyGroup, EstonianPostingGroups.EuropeanUnion, FinanceStreams.CustomerPostingGroup(Company, EstonianPostingGroups.EuropeanUnion)),
                (PostingLineFacts.DueDate, "2026-12-05", Doc("SI-2")),
                (PostingLineFacts.PaymentTerms, "30", Doc("SI-2")),
            },
            PostingFacts(On(si2, EstonianAccounts.Receivables)));
    }

    [Fact]
    public async Task E4_a_due_date_given_on_the_invoice_is_cited_without_payment_terms()
    {
        // [SCENARIO] E4: the terms did not make the due date, so they are not cited.
        var kernel = NewKernel(null, NewCustomer(), V1Invoice() with { DueDate = new DateOnly(2026, 11, 30) });

        var facts = PostingFacts(On(await ExplainDocumentAsync(kernel, "SI-1"), EstonianAccounts.Receivables));

        Assert.Contains((PostingLineFacts.DueDate, "2026-11-30", (StreamId?)Doc("SI-1")), facts);
        Assert.DoesNotContain(facts, f => f.Code == PostingLineFacts.PaymentTerms);
    }

    [Fact]
    public async Task E5_the_credit_memo_cites_its_own_lines_and_setups_and_has_no_due_date()
    {
        // [SCENARIO] E5: SC-1 reverses SI-1 (= SI-2's lines); its explanation is sourced to SC-1.
        var kernel = NewKernel(null, NewCustomer(), Si2Lines(), CreditMemo("SI-1", Nov20));

        var entry = await ExplainDocumentAsync(kernel, "SC-1");
        var revenue = On(entry, EstonianAccounts.Revenue);

        Assert.Equal(371.00m, revenue.Line.Amount.Amount);
        Assert.Equal(
            new (string, string, StreamId?)[]
            {
                (PostingLineFacts.SourceLine, "300.00", Doc("SC-1")),
                (PostingLineFacts.SourceLine, "50.00", Doc("SC-1")),
                (PostingLineFacts.SourceLine, "21.00", Doc("SC-1")),
                (PostingLineFacts.Setup, "DOMESTIC × SERVICES", Setup(EstonianPostingGroups.Services)),
                (PostingLineFacts.Setup, "DOMESTIC × GOODS", Setup(EstonianPostingGroups.Goods)),
            },
            PostingFacts(revenue));
        Assert.Equal(
            new (string, string, StreamId?)[]
            {
                (PostingLineFacts.PartyGroup, EstonianPostingGroups.Domestic, FinanceStreams.CustomerPostingGroup(Company, EstonianPostingGroups.Domestic)),
            },
            PostingFacts(On(entry, EstonianAccounts.Receivables)));
    }

    [Fact]
    public async Task E6_every_line_of_a_USD_invoice_cites_the_currency_and_the_rate_and_source_lines_are_in_USD()
    {
        // [SCENARIO] E6: 0.92 EUR per USD from 1 Nov. The revenue line is 322.00 EUR; its source lines read 300.00 and 50.00 (USD).
        var kernel = NewKernel(null, NewCustomer(), CreateUsd(), UsdRate(new DateOnly(2026, 11, 1), 0.92m), V1Invoice() with { Currency = Usd });

        var entry = await ExplainDocumentAsync(kernel, "SI-1");

        foreach (var line in entry.Lines)
        {
            var facts = PostingFacts(line);
            Assert.Contains((PostingLineFacts.Currency, Usd, (StreamId?)Doc("SI-1")), facts);
            Assert.Contains((PostingLineFacts.ExchangeRate, "0.92", (StreamId?)FinanceStreams.Currency(Company, Usd)), facts);
        }

        Assert.Equal(
            new[] { "300.00", "50.00" },
            On(entry, EstonianAccounts.Revenue).Facts.Where(f => f.Code == PostingLineFacts.SourceLine).Select(f => f.Value).ToArray());
    }

    [Fact]
    public async Task E6_a_base_currency_invoice_cites_no_currency_or_rate()
    {
        var kernel = NewKernel(null, NewCustomer(), V1Invoice());

        var entry = await ExplainDocumentAsync(kernel, "SI-1");

        Assert.All(entry.Lines, l => Assert.DoesNotContain(l.Facts, f => f.Code is PostingLineFacts.Currency or PostingLineFacts.ExchangeRate));
    }

    [Fact]
    public async Task E13_every_fact_on_every_line_of_an_invoice_and_its_credit_memo_has_a_source_and_no_line_is_empty()
    {
        // [SCENARIO] E13 + decision 3: tax.treatment and tax.date now name where they come from.
        var kernel = NewKernel(null, NewCustomer(), Si2Lines(), CreditMemo("SI-1", Nov20));

        foreach (var no in new[] { "SI-1", "SC-1" })
        {
            var entry = await ExplainDocumentAsync(kernel, no);
            Assert.All(entry.Lines, line =>
            {
                Assert.NotEmpty(line.Facts);
                Assert.All(line.Facts, f => Assert.True(f.Source is not null, $"{no} line {line.Index} ({line.Line.Account}): fact {f.Code} has no source."));
            });
            var vat = entry.Lines.First(l => l.Line.Account == EstonianAccounts.VatPayable);
            Assert.Equal(FinanceStreams.TaxCategory(Company, EstonianTaxCategories.Standard), Assert.Single(vat.Facts, f => f.Code == TaxLineFacts.Treatment).Source);
            Assert.Equal(Doc(no), Assert.Single(vat.Facts, f => f.Code == TaxLineFacts.TaxDate).Source);
        }
    }

    [Fact]
    public void Facts_are_identical_for_the_same_posting_on_two_kernels()
    {
        // Explainers read the posted event among the posting command's events, so two kernels posting the same
        // invoice give identical facts (replay equals state for explain).
        var first = NewKernel(null, NewCustomer());
        var second = NewKernel(null, NewCustomer());
        var command = Si2Lines();
        Run(first, TestContexts.Default, command);
        Run(second, TestContexts.Default, command);

        string Facts(InMemoryKernel kernel) =>
            Json(kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new DocumentTarget("SI-1")), Ct).GetAwaiter().GetResult()!.Entries
                .SelectMany(e => e.Lines).Select(l => l.Facts));

        Assert.Equal(Facts(first), Facts(second));
        Assert.Contains(PostingLineFacts.SourceLine, Facts(first), StringComparison.Ordinal);
    }
}
