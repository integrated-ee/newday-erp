using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// Spec purchases P47–P50: explain walks from a vendor's payables balance back to the entries, commands and actors,
/// and from an input or self-assessed VAT line to the category, the dated rate row and the base (facts from the
/// purchasing module's line explainer, codes in <see cref="PurchaseTaxLineFacts"/>).
/// </summary>
public sealed class PurchaseExplainTests
{
    private static readonly DateOnly Nov20 = new(2026, 11, 20);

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
    public void The_fact_codes_are_the_same_as_for_sales_so_the_explain_panel_shows_them_alike()
    {
        Assert.Equal(
            new[] { "tax.category", "tax.treatment", "tax.rate", "tax.valid-from", "tax.date", "tax.base", "tax.document-base" },
            new[] { PurchaseTaxLineFacts.Category, PurchaseTaxLineFacts.Treatment, PurchaseTaxLineFacts.Rate, PurchaseTaxLineFacts.RateValidFrom, PurchaseTaxLineFacts.TaxDate, PurchaseTaxLineFacts.Base, PurchaseTaxLineFacts.DocumentBase });
    }

    [Fact]
    public async Task P47_the_vendors_payables_balance_lists_PI_1_and_PC_1_with_their_commands_and_actors()
    {
        // [SCENARIO] P47: the balance of 2100 for vendor V is 0, made of the invoice (an agent for the user) and the
        // credit memo (the user), each traced to its command.
        var kernel = NewKernel(null, NewVendor());
        var invoice = P21Invoice();
        var creditMemo = CreditMemo("PI-1", Nov20, "KR-5");
        Run(kernel, TestContexts.AgentForUser, invoice);
        Run(kernel, TestContexts.Default, creditMemo);

        var explanation = await ExplainAsync(kernel, new BalanceTarget(EstonianAccounts.Payables, PurchaseStreams.Party(VendorV)));

        Assert.Equal(0m, explanation.Amount);
        Assert.Equal(2, explanation.EntryCount);
        Assert.Equal(new[] { "PI-1", "PC-1" }, explanation.Entries.Select(e => e.DocumentNo).ToArray());
        Assert.Equal(new[] { -421.60m, 421.60m }, explanation.Entries.Select(e => e.Amount).ToArray());

        var pi1 = explanation.Entries[0].Command;
        Assert.Equal(invoice.CommandId, pi1.CommandId);
        Assert.Equal("purchase.post-invoice", pi1.CommandName);
        Assert.Equal(TestContexts.AgentForUser.Actor, pi1.Actor);
        Assert.Equal(TestContexts.AgentForUser.OnBehalfOf, pi1.OnBehalfOf);

        var pc1 = explanation.Entries[1].Command;
        Assert.Equal(creditMemo.CommandId, pc1.CommandId);
        Assert.Equal("purchase.post-credit-memo", pc1.CommandName);
        Assert.Equal(TestContexts.Default.Actor, pc1.Actor);
        Assert.Null(pc1.OnBehalfOf);
    }

    [Fact]
    public async Task P47_the_balance_of_one_vendor_leaves_out_another_vendors_invoices_and_the_customers_side()
    {
        var kernel = NewKernel(null, NewVendor(), NewVendorW());
        Run(kernel, TestContexts.Default, P21Invoice());
        Run(kernel, TestContexts.Default, P27Invoice());

        var explanation = await ExplainAsync(kernel, new BalanceTarget(EstonianAccounts.Payables, PurchaseStreams.Party(VendorW)));

        Assert.Equal(-200.00m, explanation.Amount);
        Assert.Equal("PI-2", Assert.Single(explanation.Entries).DocumentNo);
    }

    [Fact]
    public async Task P48_the_input_VAT_line_of_PI_1_shows_the_category_the_dated_rate_and_the_base()
    {
        var kernel = NewKernel(null, NewVendor(), P21Invoice());

        var explanation = await ExplainAsync(kernel, new JournalLineTarget(Entry(kernel, "PI-1").Sequence, 3));

        var line = Assert.Single(Assert.Single(explanation.Entries).Lines);
        Assert.Equal(EstonianAccounts.VatDeductible, line.Line.Account);
        var category = FinanceStreams.TaxCategory(Company, EstonianTaxCategories.Standard);
        Assert.Equal(EstonianTaxCategories.Standard, Fact(line, PurchaseTaxLineFacts.Category).Value);
        Assert.Equal(category, Fact(line, PurchaseTaxLineFacts.Category).Source);
        Assert.Equal("normal", Fact(line, PurchaseTaxLineFacts.Treatment).Value);
        Assert.Equal("24", Fact(line, PurchaseTaxLineFacts.Rate).Value);
        Assert.Equal(category, Fact(line, PurchaseTaxLineFacts.Rate).Source);
        Assert.Equal("2025-07-01", Fact(line, PurchaseTaxLineFacts.RateValidFrom).Value);
        Assert.Equal("2026-11-03", Fact(line, PurchaseTaxLineFacts.TaxDate).Value);
        Assert.Equal("340.00", Fact(line, PurchaseTaxLineFacts.Base).Value);
        Assert.Equal(PurchaseStreams.Invoice(Company, "PI-1"), Fact(line, PurchaseTaxLineFacts.Base).Source);
        Assert.DoesNotContain(line.Facts, f => f.Code == PurchaseTaxLineFacts.DocumentBase);
        Assert.All(line.Facts, f => Assert.False(string.IsNullOrWhiteSpace(f.Label), $"Fact {f.Code} needs a label."));
    }

    [Fact]
    public async Task P48_explaining_the_document_gives_tax_facts_only_on_the_VAT_line()
    {
        var kernel = NewKernel(null, NewVendor(), P21Invoice());

        var explanation = await ExplainAsync(kernel, new DocumentTarget("PI-1"));

        var entry = Assert.Single(explanation.Entries);
        Assert.Equal(4, entry.Lines.Count);
        Assert.All(entry.Lines.Take(3), l => Assert.DoesNotContain(l.Facts, f => f.Code.StartsWith("tax.", StringComparison.Ordinal)));
        Assert.Equal("24", Fact(LineOn(explanation, "PI-1", EstonianAccounts.VatDeductible), PurchaseTaxLineFacts.Rate).Value);
    }

    [Fact]
    public async Task P49_both_lines_of_a_reverse_charge_explain_to_the_same_self_assessed_tax()
    {
        var kernel = NewKernel(null, NewVendorW(), P27Invoice());

        var explanation = await ExplainAsync(kernel, new DocumentTarget("PI-1"));

        foreach (var account in new[] { EstonianAccounts.VatDeductible, EstonianAccounts.ReverseChargeVatPayable })
        {
            var line = LineOn(explanation, "PI-1", account);
            Assert.Equal(EstonianTaxCategories.ReverseChargePurchase, Fact(line, PurchaseTaxLineFacts.Category).Value);
            Assert.Equal("reverse-charge", Fact(line, PurchaseTaxLineFacts.Treatment).Value);
            Assert.Equal("24", Fact(line, PurchaseTaxLineFacts.Rate).Value);
            Assert.Equal("2026-11-02", Fact(line, PurchaseTaxLineFacts.TaxDate).Value);
            Assert.Equal("200.00", Fact(line, PurchaseTaxLineFacts.Base).Value);
        }

        Assert.DoesNotContain(LineOn(explanation, "PI-1", OtherExpenses).Facts, f => f.Code.StartsWith("tax.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task P50_a_foreign_currency_invoice_explains_the_base_in_EUR_and_as_on_the_document()
    {
        var kernel = NewKernel(
            null,
            NewVendor(),
            CreateUsd(),
            UsdRate(new DateOnly(2026, 11, 1), 0.92m),
            new PostPurchaseInvoice(Id(), VendorV, "US-1", Nov3, Nov5, [Line(1m, 100.00m)], Currency: Usd));

        var line = LineOn(await ExplainAsync(kernel, new DocumentTarget("PI-1")), "PI-1", EstonianAccounts.VatDeductible);

        Assert.Equal("92.00", Fact(line, PurchaseTaxLineFacts.Base).Value);
        Assert.Equal("100.00 USD", Fact(line, PurchaseTaxLineFacts.DocumentBase).Value);
    }

    [Fact]
    public async Task A_credit_memos_VAT_line_is_explained_with_a_positive_base_from_the_credit_memo()
    {
        var kernel = NewKernel(null, NewVendor(), P21Invoice(), CreditMemo("PI-1", Nov20));

        var line = LineOn(await ExplainAsync(kernel, new DocumentTarget("PC-1")), "PC-1", EstonianAccounts.VatDeductible);

        Assert.Equal(-81.60m, line.Line.Amount.Amount);
        Assert.Equal("24", Fact(line, PurchaseTaxLineFacts.Rate).Value);
        Assert.Equal("2025-07-01", Fact(line, PurchaseTaxLineFacts.RateValidFrom).Value);
        Assert.Equal("2026-11-20", Fact(line, PurchaseTaxLineFacts.TaxDate).Value);
        Assert.Equal("340.00", Fact(line, PurchaseTaxLineFacts.Base).Value);
        Assert.Equal(PurchaseStreams.CreditMemo(Company, "PC-1"), Fact(line, PurchaseTaxLineFacts.Base).Source);
    }
}
