using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Banking;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.TaxReturns.Tests.Settlement.SettlementTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests;

/// <summary>
/// docs/specs/bank-web.md BW76a–BW76e, BW79, BW79b and BW79c (VAT re-review of #370), filed through <c>vat.file-return</c>
/// with the Estonian KMD:
/// <list type="bullet">
/// <item>B1: a reversal is a tax document of its own kind (<c>bank-posting-reversal</c>, the posting's number), counted like
/// a credit memo in the boxes, the annex and its threshold, and in the settlement's rounding allowance;</item>
/// <item>M1: INF B lists the vendor's document number given on the posting, and the return warns when a listed posting has
/// none (open question 11, needs Villem);</item>
/// <item>INF B never lists an EU vendor's reverse charge.</item>
/// </list>
/// </summary>
public sealed class BankPostingReversalReturnTests
{
    private const string Lhv = "LHV";
    private const string LhvIban = "EE367700771000000001";
    private const string Expenses = "4100";
    private const string Standard = EstonianTaxCategories.Standard;
    private const string ReverseCharge = EstonianTaxCategories.ReverseChargePurchase;

    private static int statements;

    private static IModule[] BankModules() => TaxReturnTestData.Modules(new PaymentsModule(), new PurchasePaymentsModule(), new BankModule());

    private static readonly CommandContext Person = TestContexts.Default with { SignedInAt = DateTimeOffset.UtcNow };

    /// <summary>The Estonian KMD kernel with payments and the bank: LHV on 1020.</summary>
    private static InMemoryKernel BankKernel()
    {
        var kernel = NewKernel(BankModules());
        Run(kernel, new CreateBankAccount(Id(), Lhv, "LHV arveldus", LhvIban, EstonianAccounts.Bank, null, "LHVBEE22"), Person);
        return kernel;
    }

    /// <summary>Imports a one-line statement of <paramref name="bankAccount"/> and returns the entry's id.</summary>
    private static Guid Line(InMemoryKernel kernel, DateOnly date, decimal amount, string bankAccount = Lhv, string iban = LhvIban, string currency = "EUR")
    {
        var id = "RV-" + Interlocked.Increment(ref statements).ToString(System.Globalization.CultureInfo.InvariantCulture);
        Run(kernel, new ImportBankStatement(Id(), bankAccount, iban, id, date, date, currency, 0m, amount, [new BankStatementLine(date, amount, null, "R" + id)]));
        return BankEntries.Id(TestContexts.Default.Tenant, Company, bankAccount, id, 1);
    }

    private static PostBankEntryToAccount Post(Guid entry, string tax, Guid? vendor = null, string? vendorDocumentNo = null) =>
        new(Id(), entry, [new BankEntryPostingLine(Expenses, null, null, tax)], VendorId: vendor, VendorDocumentNo: vendorDocumentNo);

    private static IReadOnlyList<TaxReturnAnnexRow> InfB(TaxReturn taxReturn) => Annex(taxReturn, KmdReturn.PurchasesAnnex).Rows;

    [Fact]
    public void BW76_a_reversal_is_its_own_tax_document_under_the_postings_number()
    {
        // [SCENARIO] BW76 (amended by B1): kind bank-posting-reversal, never the posting's own identity.
        var kernel = BankKernel();
        var entry = Line(kernel, Nov(10), -1550.00m);
        Run(kernel, Post(entry, Standard, VendorV, "K-1"));

        var reversed = OneEvent<BankEntryPostingReversed>(Run(kernel, new ReverseBankEntryPosting(Id(), entry, Nov(20))));

        Assert.Equal(new TaxDocumentRef(TaxDocumentKinds.BankPostingReversal, "BP-1"), TaxReturnLines.DocumentOf(reversed));
        var line = Assert.Single(TaxReturnLines.From(default, reversed));
        Assert.Equal((TaxDocumentKinds.BankPostingReversal, "BP-1", Nov(20), -1250.00m, -300.00m), (line.DocumentKind, line.DocumentNo, line.TaxDate, line.Base, line.Tax));
        Assert.All(TaxReturnLines.Booked(reversed), b => Assert.Equal(TaxDocumentKinds.BankPostingReversal, b.DocumentKind));
    }

    [Fact]
    public void BW76a_a_posting_reversed_in_the_same_month_leaves_box_5_at_zero_and_no_INF_B_row()
    {
        // [SCENARIO] BW76a (B1): before, the annex grouped the posting and its reversal into one row with the full total
        // and 0.00 VAT.
        var kernel = BankKernel();
        var entry = Line(kernel, Nov(10), -1550.00m);
        Run(kernel, Post(entry, Standard, VendorV, "K-1"));
        Run(kernel, new ReverseBankEntryPosting(Id(), entry, Nov(20)));

        var filed = Filed(Run(kernel, File(Kmd, November))).Return;

        Assert.Equal(0.00m, Box(filed, "5"));
        Assert.Empty(InfB(filed));
    }

    [Fact]
    public void BW76b_post_reverse_and_repost_in_one_month_lists_the_vendor_at_its_net_and_never_a_row_without_its_vat()
    {
        // [SCENARIO] BW76b (B1): V's net in November is 1250.00 + −1250.00 + 1250.00 = 1250.00 (not 2500.00). As for an
        // invoice and its full credit memo in one period (tax-returns K53a), the reversal is a row of its own, negative.
        var kernel = BankKernel();
        var entry = Line(kernel, Nov(10), -1550.00m);
        Run(kernel, Post(entry, Standard, VendorV, "K-1"));
        Run(kernel, new ReverseBankEntryPosting(Id(), entry, Nov(12)));
        Run(kernel, Post(entry, Standard, VendorV, "K-2"));

        var filed = Filed(Run(kernel, File(Kmd, November))).Return;

        Assert.Equal(300.00m, Box(filed, "5"));
        var rows = InfB(filed);
        Assert.Equal((1250.00m, 300.00m), (rows.Sum(r => r.Base), rows.Sum(r => r.Tax)));
        var current = Assert.Single(rows, r => r.DocumentKind == TaxDocumentKinds.BankPosting && r.DocumentNo == "BP-2");
        Assert.Equal(("K-2", 1250.00m, 300.00m), (current.ListedNo, current.Base, current.Tax));
        Assert.DoesNotContain(rows, r => r.Tax == 0m && r.Base != 0m);
        Assert.All(rows.Where(r => r.DocumentNo == "BP-1"), r => Assert.Equal(1250.00m, Math.Abs(r.Base)));
    }

    [Fact]
    public void BW76c_the_threshold_counts_a_reversal_negative_so_a_repost_below_it_is_not_listed()
    {
        // [SCENARIO] BW76c (B1): 775.00 gross = 625.00 net. Counted as the bug did (625 + 625) V would pass 1000.00; net it is 625.00.
        var kernel = BankKernel();
        var entry = Line(kernel, Nov(10), -775.00m);
        Run(kernel, Post(entry, Standard, VendorV, "K-1"));
        Run(kernel, new ReverseBankEntryPosting(Id(), entry, Nov(12)));
        Run(kernel, Post(entry, Standard, VendorV, "K-2"));

        var filed = Filed(Run(kernel, File(Kmd, November))).Return;

        Assert.Equal(150.00m, Box(filed, "5"));
        Assert.Empty(InfB(filed));
    }

    [Fact]
    public void BW76d_a_november_posting_reversed_in_december_files_december_as_a_credit_memo_of_a_november_invoice()
    {
        // [SCENARIO] BW76d (B1): the same December box 5 and INF B rows (amounts, dates, totals) as V's purchase invoice of
        // November (1 × 1250.00 STANDARD) credited in full on 5 Dec.
        var bank = BankKernel();
        var entry = Line(bank, Nov(10), -1550.00m);
        Run(bank, Post(entry, Standard, VendorV, "K-1"));
        Run(bank, File(Kmd, November));
        Run(bank, new ReverseBankEntryPosting(Id(), entry, Dec(5)));

        var invoices = BankKernel();
        var invoice = Posted(Run(invoices, Purchase(VendorV, "K-1", Nov(10), Nov(10), Bought(1m, 1250.00m, Expenses))));
        Run(invoices, File(Kmd, November));
        Run(invoices, PurchaseCredit(invoice.No, Dec(5), Dec(5), "K-1"));

        var byBank = Filed(Run(bank, File(Kmd, December))).Return;
        var byInvoice = Filed(Run(invoices, File(Kmd, December))).Return;

        Assert.Equal(-300.00m, Box(byBank, "5"));
        Assert.Equal(Box(byInvoice, "5"), Box(byBank, "5"));
        Assert.Equal(
            InfB(byInvoice).Select(r => (r.DocumentDate, r.DocumentNet, r.DocumentTotal, r.Base, r.Tax)),
            InfB(byBank).Select(r => (r.DocumentDate, r.DocumentNet, r.DocumentTotal, r.Base, r.Tax)));
        Assert.All(InfB(byBank), r => Assert.Equal(TaxDocumentKinds.BankPostingReversal, r.DocumentKind));
    }

    [Fact]
    public void BW76e_a_posting_and_its_reversal_are_two_tax_lines_for_the_settlements_rounding_allowance()
    {
        // [SCENARIO] BW76e (m1, rounding matters). In XTS at 3.00 EUR: BP-1 is 10.00 XTS reverse charge (tax 2.40 XTS =
        // 7.20 EUR), reversed in November: two foreign-currency tax lines, 2 × 2 = 4 cents of allowance (merged into one,
        // 2 cents). Two reverse-charge lines of 0.02 XTS book no tax (0.0048 → 0.00) but put 0.06 EUR each into box 1, so
        // box 4 is round(0.24 × 0.12) = 0.03 against 0.00 booked: a remainder of 0.03, within 0.04, beyond 0.02.
        var kernel = BankKernel();
        Run(kernel, new CreateCurrency(Id(), "XTS", "Test currency", 2));
        Run(kernel, new SetExchangeRate(Id(), "XTS", Nov(1), 3.00m));
        Run(kernel, new CreateAccount(Id(), "1021", "Pank XTS", AccountCategory.Asset));
        Run(kernel, new CreateBankAccount(Id(), "XT", "XTS konto", "EE231010220000000001", "1021", "XTS", null), Person);
        Guid Xts(DateOnly date, decimal amount) => Line(kernel, date, amount, "XT", "EE231010220000000001", "XTS");
        var p = Xts(Nov(10), -10.00m);
        Run(kernel, Post(p, ReverseCharge));
        Run(kernel, new ReverseBankEntryPosting(Id(), p, Nov(20)));
        Run(kernel, Post(Xts(Nov(11), -0.02m), ReverseCharge));
        Run(kernel, Post(Xts(Nov(12), -0.02m), ReverseCharge));

        var result = Try(kernel, File(Kmd, November));

        Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        Assert.DoesNotContain(result.Errors, e => e.Code == TaxReturnErrors.SettlementDifference);
        var filed = Filed(result).Return;
        Assert.Equal((0.12m, 0.03m, 0.00m), (Box(filed, "1"), Box(filed, "4"), Box(filed, "5")));
        Assert.Equal((0.00m, 0.00m), (Balance(kernel, Input), Balance(kernel, SelfAssessed)));
    }

    [Fact]
    public void BW79_INF_B_never_lists_an_eu_vendors_reverse_charge_even_above_the_threshold()
    {
        // [SCENARIO] BW79: W (EU, IE6388047V) for 1500.00 reverse charge: box 6, not INF B (normal VAT from Estonian
        // registration codes only).
        var kernel = BankKernel();
        Run(kernel, Post(Line(kernel, Nov(20), -1500.00m), ReverseCharge, VendorW, "IE-INV-9"));

        var filed = Filed(Run(kernel, File(Kmd, November))).Return;

        Assert.Equal(1500.00m, Box(filed, "6"));
        Assert.DoesNotContain(InfB(filed), r => r.DocumentNo == "BP-1");
        Assert.Empty(InfB(filed));
    }

    [Fact]
    public void BW79b_a_domestic_vendors_card_purchase_on_15_november_is_an_INF_B_row()
    {
        // [SCENARIO] BW79b as the spec states it: 1550.00 on 15 Nov to V is the row BP-1, base 1250.00, tax 300.00.
        var kernel = BankKernel();
        Run(kernel, Post(Line(kernel, Nov(15), -1550.00m), Standard, VendorV));

        var row = Assert.Single(InfB(Filed(Run(kernel, File(Kmd, November))).Return));

        Assert.Equal((TaxDocumentKinds.BankPosting, "BP-1", Nov(15), "10000002", 1250.00m, 300.00m, 1550.00m), (row.DocumentKind, row.DocumentNo, row.DocumentDate, row.PartyRegistrationNumber, row.Base, row.Tax, row.DocumentTotal));
    }

    [Fact]
    public void BW79c_INF_B_lists_the_vendors_document_number_given_on_the_posting()
    {
        // [SCENARIO] BW79c (M1, open question 11 needs Villem): the seller's INF A has its own invoice number, so ours lists it.
        var kernel = BankKernel();
        Run(kernel, Post(Line(kernel, Nov(15), -1550.00m), Standard, VendorV, "  K-1001 "));

        var result = Run(kernel, File(Kmd, November));

        var row = Assert.Single(InfB(Filed(result).Return));
        Assert.Equal(("BP-1", "K-1001"), (row.DocumentNo, row.ListedNo));
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void BW79c_a_listed_posting_without_the_vendors_number_is_a_warning_in_the_preview_and_the_filing()
    {
        // [SCENARIO] BW79c (M1): the return files (a warning, not a refusal) and says which posting needs the number.
        var kernel = BankKernel();
        Run(kernel, Post(Line(kernel, Nov(15), -1550.00m), Standard, VendorV));

        var preview = Simulate(kernel, File(Kmd, November));
        var result = Run(kernel, File(Kmd, November));

        Assert.Equal("BP-1", Assert.Single(InfB(Filed(result).Return)).ListedNo);
        foreach (var warnings in new[] { preview.Warnings, result.Warnings })
        {
            var warning = Assert.Single(warnings);
            Assert.Equal((TaxReturnErrors.BankPostingWithoutVendorDocument, "BP-1", KmdReturn.PurchasesAnnex), (warning.Code, warning.Args!["documentNo"], warning.Args!["annex"]));
        }
    }

    [Fact]
    public void BW79c_no_warning_for_a_posting_the_annex_does_not_list()
    {
        // [SCENARIO] BW79c: below the threshold, or reverse charge, or without a vendor, nothing is listed, nothing warns.
        var kernel = BankKernel();
        Run(kernel, Post(Line(kernel, Nov(15), -124.00m), Standard, VendorV));
        Run(kernel, Post(Line(kernel, Nov(16), -1500.00m), ReverseCharge, VendorW));
        Run(kernel, Post(Line(kernel, Nov(17), -1550.00m), Standard));

        var result = Run(kernel, File(Kmd, November));

        Assert.Empty(InfB(Filed(result).Return));
        Assert.DoesNotContain(result.Warnings, w => w.Code == TaxReturnErrors.BankPostingWithoutVendorDocument);
    }
}
