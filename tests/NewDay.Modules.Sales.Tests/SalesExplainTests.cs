using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Slice 1 spec E1 and E2: explain walks from the customer's receivables balance back to the entries,
/// commands and actors, and from a VAT line to the category, the dated rate row and the base (facts from
/// the sales module's line explainer, codes in <see cref="TaxLineFacts"/>).
/// </summary>
public sealed class SalesExplainTests
{
    private static readonly DateOnly Nov20 = new(2026, 11, 20);

    /// <summary>SI-1 posted by an agent for the user, SC-1 by the user.</summary>
    private static (InMemoryKernel Kernel, PostSalesInvoice Invoice, PostSalesCreditMemo CreditMemo) Si1AndSc1()
    {
        var kernel = NewKernel(null, NewCustomer());
        var invoice = V1Invoice();
        var creditMemo = CreditMemo("SI-1", Nov20);
        Run(kernel, TestContexts.AgentForUser, invoice);
        Run(kernel, TestContexts.Default, creditMemo);
        return (kernel, invoice, creditMemo);
    }

    private static async Task<Explanation> ExplainAsync(InMemoryKernel kernel, ExplainTarget target)
    {
        var explanation = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(target), Ct);
        Assert.NotNull(explanation);
        return explanation;
    }

    private static ExplainFact Fact(ExplainedLine line, string code) => Assert.Single(line.Facts, f => f.Code == code);

    private static ExplainedLine LineOn(Explanation explanation, string documentNo, string account) =>
        Assert.Single(Assert.Single(explanation.Entries, e => e.DocumentNo == documentNo).Lines, l => l.Line.Account == account);

    [Fact]
    public async Task E1_the_customers_receivables_balance_lists_SI_1_and_SC_1_with_their_commands_and_actors()
    {
        // [SCENARIO] E1: the balance of 1200 for customer C is 0 and is made of exactly two entries, each
        // traced to its command and to who ran it: the invoice by an agent acting for the user, the credit
        // memo by the user.
        var (kernel, invoice, creditMemo) = Si1AndSc1();

        var explanation = await ExplainAsync(kernel, new BalanceTarget(EstonianAccounts.Receivables, SalesStreams.Party(CustomerC)));

        Assert.Equal(0m, explanation.Amount);
        Assert.Equal(2, explanation.EntryCount);
        Assert.False(explanation.Truncated);
        Assert.Equal(new[] { "SI-1", "SC-1" }, explanation.Entries.Select(e => e.DocumentNo).ToArray());
        Assert.Equal(new[] { 434.00m, -434.00m }, explanation.Entries.Select(e => e.Amount).ToArray());

        var si1 = explanation.Entries[0].Command;
        Assert.Equal(invoice.CommandId, si1.CommandId);
        Assert.Equal("sales.post-invoice", si1.CommandName);
        Assert.Equal(new Actor("test-agent", ActorKind.Agent), si1.Actor);
        Assert.Equal(new Actor("test-user", ActorKind.Person), si1.OnBehalfOf);

        var sc1 = explanation.Entries[1].Command;
        Assert.Equal(creditMemo.CommandId, sc1.CommandId);
        Assert.Equal("sales.post-credit-memo", sc1.CommandName);
        Assert.Equal(TestContexts.Default.Actor, sc1.Actor);
        Assert.Null(sc1.OnBehalfOf);
        Assert.Equal(Nov5, explanation.Entries[0].PostingDate);
        Assert.Equal(Nov20, explanation.Entries[1].PostingDate);
    }

    [Fact]
    public async Task E1_the_balance_of_one_customer_leaves_out_another_customers_invoices()
    {
        // [SCENARIO] The party on the receivable line is what separates customers on the shared 1200 account.
        var kernel = NewKernel(null, NewCustomer(), NewCustomer(CustomerD, name: "Beta AS"));
        Run(kernel, TestContexts.Default, V1Invoice());
        Run(kernel, TestContexts.Default, V1Invoice() with { CustomerId = CustomerD });

        var explanation = await ExplainAsync(kernel, new BalanceTarget(EstonianAccounts.Receivables, SalesStreams.Party(CustomerD)));

        Assert.Equal(434.00m, explanation.Amount);
        Assert.Equal("SI-2", Assert.Single(explanation.Entries).DocumentNo);
    }

    [Fact]
    public async Task E2_the_VAT_line_of_SI_1_shows_the_category_the_dated_rate_and_the_base()
    {
        // [SCENARIO] E2: "rate 24% from the dated rate table": the category and the rate point at the tax
        // category's stream (where the rate table lives), the base at the invoice it was charged on.
        var kernel = NewKernel(null, NewCustomer(), V1Invoice());
        var sequence = Entry(kernel, "SI-1").Sequence;

        var explanation = await ExplainAsync(kernel, new JournalLineTarget(sequence, 2));

        var line = Assert.Single(Assert.Single(explanation.Entries).Lines);
        Assert.Equal(EstonianAccounts.VatPayable, line.Line.Account);
        var category = FinanceStreams.TaxCategory(Company, EstonianTaxCategories.Standard);
        Assert.Equal(EstonianTaxCategories.Standard, Fact(line, TaxLineFacts.Category).Value);
        Assert.Equal(category, Fact(line, TaxLineFacts.Category).Source);
        Assert.Equal("normal", Fact(line, TaxLineFacts.Treatment).Value);
        Assert.Equal("24", Fact(line, TaxLineFacts.Rate).Value);
        Assert.Equal(category, Fact(line, TaxLineFacts.Rate).Source);
        Assert.Equal("2025-07-01", Fact(line, TaxLineFacts.RateValidFrom).Value);
        Assert.Equal("2026-11-05", Fact(line, TaxLineFacts.TaxDate).Value);
        Assert.Equal("350.00", Fact(line, TaxLineFacts.Base).Value);
        Assert.Equal(SalesStreams.Invoice(Company, "SI-1"), Fact(line, TaxLineFacts.Base).Source);
        Assert.DoesNotContain(line.Facts, f => f.Code == TaxLineFacts.DocumentBase);
        Assert.All(line.Facts, f => Assert.False(string.IsNullOrWhiteSpace(f.Label), $"Fact {f.Code} needs a label."));
    }

    [Fact]
    public async Task E2_explaining_the_document_gives_tax_facts_only_on_the_tax_line()
    {
        // [SCENARIO] The receivable and revenue lines are not tax; facts about a rate there would mislead.
        var kernel = NewKernel(null, NewCustomer(), V1Invoice());

        var explanation = await ExplainAsync(kernel, new DocumentTarget("SI-1"));

        var entry = Assert.Single(explanation.Entries);
        Assert.Equal(3, entry.Lines.Count);
        Assert.DoesNotContain(entry.Lines[0].Facts, f => f.Code.StartsWith("tax.", StringComparison.Ordinal));
        Assert.DoesNotContain(entry.Lines[1].Facts, f => f.Code.StartsWith("tax.", StringComparison.Ordinal));
        Assert.Equal("24", Fact(LineOn(explanation, "SI-1", EstonianAccounts.VatPayable), TaxLineFacts.Rate).Value);
    }

    [Fact]
    public async Task E2_a_foreign_currency_invoice_explains_the_base_in_EUR_and_as_on_the_document()
    {
        // [SCENARIO] The VAT return reports the EUR base (92.00); the customer's document says 100.00 USD.
        var kernel = NewKernel(null, NewCustomer(), CreateUsd(), UsdRate(new DateOnly(2026, 11, 1), 0.92m), V1Invoice() with { Currency = Usd, Lines = [Line(1m, 100.00m)] });

        var explanation = await ExplainAsync(kernel, new DocumentTarget("SI-1"));

        var line = LineOn(explanation, "SI-1", EstonianAccounts.VatPayable);
        Assert.Equal("92.00", Fact(line, TaxLineFacts.Base).Value);
        Assert.Equal("100.00 USD", Fact(line, TaxLineFacts.DocumentBase).Value);
        Assert.Equal("24", Fact(line, TaxLineFacts.Rate).Value);
    }

    [Fact]
    public async Task E2_a_credit_memos_tax_line_is_explained_with_a_positive_base_from_the_credit_memo()
    {
        // [SCENARIO] The credit memo's VAT line reverses 84.00; its explanation shows the same category and
        // the rate the invoice charged, with the base as printed on the credit memo (positive).
        var (kernel, _, _) = Si1AndSc1();

        var explanation = await ExplainAsync(kernel, new DocumentTarget("SC-1"));

        var line = LineOn(explanation, "SC-1", EstonianAccounts.VatPayable);
        Assert.Equal(84.00m, line.Line.Amount.Amount);
        Assert.Equal(EstonianTaxCategories.Standard, Fact(line, TaxLineFacts.Category).Value);
        Assert.Equal("24", Fact(line, TaxLineFacts.Rate).Value);
        Assert.Equal("2025-07-01", Fact(line, TaxLineFacts.RateValidFrom).Value);
        Assert.Equal("350.00", Fact(line, TaxLineFacts.Base).Value);
        Assert.Equal(SalesStreams.CreditMemo(Company, "SC-1"), Fact(line, TaxLineFacts.Base).Source);
    }
}
