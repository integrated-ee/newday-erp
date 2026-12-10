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
/// docs/specs/bank-web.md BW79, BW79a and the review of #370 on the whole path: bank postings filed through
/// <c>vat.file-return</c> with the Estonian KMD. A named vendor's snapshot is the return line's party as at posting (an
/// EU vendor's reverse charge lands in box 6; a domestic vendor's purchase above the threshold in INF B); a money-in
/// line is a purchase refund; a posting and its reversal settle 1310 and 2411 to zero without a settlement difference.
/// </summary>
public sealed class BankPostingReturnTests
{
    private const string Lhv = "LHV";
    private const string LhvIban = "EE367700771000000001";
    private const string Bank = EstonianAccounts.Bank;
    private const string Expenses = "4100";

    private static int statements;

    private static IModule[] BankModules() => TaxReturnTestData.Modules(new PaymentsModule(), new PurchasePaymentsModule(), new BankModule());

    /// <summary>The Estonian KMD kernel with payments and the bank, LHV on 1020.</summary>
    private static InMemoryKernel BankKernel()
    {
        var kernel = NewKernel(BankModules());

        // A company bank account is a person's decision with a recent sign-in.
        Run(kernel, new CreateBankAccount(Id(), Lhv, "LHV arveldus", LhvIban, Bank, null, "LHVBEE22"), TestContexts.Default with { SignedInAt = DateTimeOffset.UtcNow });
        return kernel;
    }

    /// <summary>Imports a statement of one line on <paramref name="date"/> and returns its entry id.</summary>
    private static Guid Line(InMemoryKernel kernel, DateOnly date, decimal amount)
    {
        var id = "ST-" + Interlocked.Increment(ref statements).ToString(System.Globalization.CultureInfo.InvariantCulture);
        Run(kernel, new ImportBankStatement(Id(), Lhv, LhvIban, id, date, date, "EUR", 0m, amount, [new BankStatementLine(date, amount, null, "R" + id)]));
        return BankEntries.Id(TestContexts.Default.Tenant, Company, Lhv, id, 1);
    }

    private static PostBankEntryToAccount Post(Guid entry, string? tax, Guid? vendor = null, string? vendorDocumentNo = null) =>
        new(Id(), entry, [new BankEntryPostingLine(Expenses, null, null, tax)], VendorId: vendor, VendorDocumentNo: vendorDocumentNo);

    [Fact]
    public void BW79_an_eu_vendors_reverse_charged_card_purchase_is_box_6_with_the_vendor_as_at_posting()
    {
        // [SCENARIO] BW79: W is an EU vendor (VAT number IE6388047V); its later change does not change the posted entry.
        var kernel = BankKernel();
        var entry = Line(kernel, Nov(20), -25.00m);

        var posted = OneEvent<BankEntryPostedToAccount>(Run(kernel, Post(entry, EstonianTaxCategories.ReverseChargePurchase, VendorW)));
        Run(kernel, new UpdateVendor(Id(), VendorW, VatNumber: Optional.Of("IE9999999X")));

        Assert.Equal((VendorW, PartyVatTreatment.Eu, "IE6388047V", (string?)null), (posted.VendorId, posted.VendorVatTreatment, posted.Vendor?.VatNumber, posted.Vendor?.RegistrationNumber));
        var line = Assert.Single(TaxReturnLines.From(default, posted));
        Assert.Equal(("vendor", VendorW.ToString("D"), "IE6388047V", PartyVatTreatment.Eu), (line.Party?.Kind, line.Party?.Id, line.Party?.VatNumber, line.Party?.PostedTreatment));

        var filed = Filed(Run(kernel, File(Kmd, November))).Return;
        Assert.Equal(25.00m, Box(filed, "6"));
        Assert.Equal(0.00m, Box(filed, "7"));
    }

    [Fact]
    public void BW79_without_a_vendor_or_with_a_customer_the_return_line_has_no_party_and_counts_in_box_7()
    {
        // [SCENARIO] BW79: a reverse charge without an EU party is "other" acquisitions (box 7), as an invoice without one.
        var kernel = BankKernel();
        var plain = OneEvent<BankEntryPostedToAccount>(Run(kernel, Post(Line(kernel, Nov(20), -25.00m), EstonianTaxCategories.ReverseChargePurchase)));
        var customer = OneEvent<BankEntryPostedToAccount>(Run(kernel, new PostBankEntryToAccount(
            Id(), Line(kernel, Nov(21), -10.00m), [new BankEntryPostingLine(Expenses, null, null, EstonianTaxCategories.ReverseChargePurchase)], CustomerId: CustomerC)));

        Assert.Null(Assert.Single(TaxReturnLines.From(default, plain)).Party);
        Assert.Null(Assert.Single(TaxReturnLines.From(default, customer)).Party);
        var filed = Filed(Run(kernel, File(Kmd, November))).Return;
        Assert.Equal((0.00m, 35.00m), (Box(filed, "6"), Box(filed, "7")));
    }

    [Fact]
    public void BW79_a_domestic_vendors_card_purchase_above_the_threshold_is_listed_in_INF_B()
    {
        // Review of #370: a large card purchase of a vendor with an Estonian registration code is an INF B row, under the
        // posting's number (a bank posting has no vendor invoice number).
        var kernel = BankKernel();
        var entry = Line(kernel, Nov(15), -1550.00m);

        Run(kernel, Post(entry, EstonianTaxCategories.Standard, VendorV));

        var filed = Filed(Run(kernel, File(Kmd, November))).Return;
        var row = Assert.Single(Annex(filed, KmdReturn.PurchasesAnnex).Rows);
        Assert.Equal((TaxDocumentKinds.BankPosting, "BP-1", "10000002", 1250.00m, 300.00m), (row.DocumentKind, row.DocumentNo, row.PartyRegistrationNumber, row.Base, row.Tax));
    }

    [Fact]
    public void BW79a_money_in_at_standard_is_a_purchase_refund_that_reduces_deductible_vat()
    {
        // [SCENARIO] BW79a
        var kernel = BankKernel();
        var entry = Line(kernel, Nov(15), 12.40m);

        var result = Run(kernel, Post(entry, EstonianTaxCategories.Standard));

        Assert.Equal(
            new[] { (Bank, 12.40m), (Expenses, -10.00m), (Input, -2.40m) },
            result.JournalEntries.Single().Lines.Select(l => (l.Account, l.Amount.Amount)).ToArray());
        var line = Assert.Single(TaxReturnLines.From(default, OneEvent<BankEntryPostedToAccount>(result)));
        Assert.Equal((TaxDirection.Purchase, -10.00m, -2.40m), (line.Direction, line.Base, line.Tax));
    }

    [Fact]
    public void A_bank_posting_and_a_reversal_filed_with_KMD_clear_1310_and_2411_without_a_settlement_difference()
    {
        // Review of #370: the posting and its reversal (other dates, one of them reverse charge) are separate tax lines for
        // the settlement's allowance, and the filing clears the tax accounts exactly.
        var kernel = BankKernel();
        var card = Line(kernel, Nov(15), -12.40m);
        var service = Line(kernel, Nov(20), -25.00m);
        var fee = Line(kernel, Nov(10), -3.33m);
        Run(kernel, Post(card, EstonianTaxCategories.Standard));
        Run(kernel, Post(service, EstonianTaxCategories.ReverseChargePurchase, VendorW));
        Run(kernel, Post(fee, EstonianTaxCategories.Standard));
        Run(kernel, new ReverseBankEntryPosting(Id(), fee, Nov(25)));
        Run(kernel, new ReverseBankEntryPosting(Id(), service, Nov(20)));
        Run(kernel, Post(service, EstonianTaxCategories.ReverseChargePurchase, VendorW));

        var result = Try(kernel, File(Kmd, November));

        Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        Assert.DoesNotContain(result.Errors, e => e.Code == TaxReturnErrors.SettlementDifference);
        Assert.Equal((0.00m, 0.00m), (Balance(kernel, Input), Balance(kernel, SelfAssessed)));
        LedgerAssert.Balanced(kernel);
    }

    [Fact]
    public void A_posting_reversed_in_the_month_leaves_no_INF_B_row_and_a_repost_is_listed_once_net()
    {
        // Review of #370 (B1): the reversal is a document of its own kind, counted negative like a credit memo, so the
        // vendor's total in the month is what stands.
        var kernel = BankKernel();
        var entry = Line(kernel, Nov(10), -1550.00m);
        Run(kernel, Post(entry, EstonianTaxCategories.Standard, VendorV, "K-77"));
        var reversal = Run(kernel, new ReverseBankEntryPosting(Id(), entry, Nov(12)));

        Assert.Equal(new TaxDocumentRef(TaxDocumentKinds.BankPostingReversal, "BP-1"), TaxReturnLines.DocumentOf(OneEvent<BankEntryPostingReversed>(reversal)));
        var reversed = Filed(Simulate(kernel, File(Kmd, November))).Return;
        Assert.Empty(Annex(reversed, KmdReturn.PurchasesAnnex).Rows);

        Run(kernel, Post(entry, EstonianTaxCategories.Standard, VendorV, "K-78"));
        var filed = Filed(Run(kernel, File(Kmd, November))).Return;
        var rows = Annex(filed, KmdReturn.PurchasesAnnex).Rows;
        Assert.Equal(1250.00m, rows.Sum(r => r.Base));
        Assert.Equal(300.00m, rows.Sum(r => r.Tax));
        Assert.Contains(rows, r => r.DocumentKind == TaxDocumentKinds.BankPostingReversal && r.DocumentNo == "BP-1" && r.ListedNo == "K-77" && r.Base == -1250.00m);
        Assert.Contains(rows, r => r.DocumentKind == TaxDocumentKinds.BankPosting && r.DocumentNo == "BP-2" && r.ListedNo == "K-78");
    }

    [Fact]
    public void INF_B_lists_the_vendor_document_number_and_warns_when_a_posting_has_none()
    {
        // Review of #370 (M1): the annex names the vendor's invoice; without its number the return (and its preview) warns.
        var kernel = BankKernel();
        Run(kernel, Post(Line(kernel, Nov(10), -1550.00m), EstonianTaxCategories.Standard, VendorV, "K-1001"));
        Run(kernel, Post(Line(kernel, Nov(11), -1240.00m), EstonianTaxCategories.Standard, VendorV));

        var preview = Simulate(kernel, File(Kmd, November));
        var result = Run(kernel, File(Kmd, November));

        var rows = Annex(Filed(result).Return, KmdReturn.PurchasesAnnex).Rows;
        Assert.Equal(["BP-2", "K-1001"], rows.Select(r => r.ListedNo).Order(StringComparer.Ordinal));
        foreach (var warnings in new[] { preview.Warnings, result.Warnings })
        {
            var warning = Assert.Single(warnings);
            Assert.Equal((TaxReturnErrors.BankPostingWithoutVendorDocument, "BP-2", KmdReturn.PurchasesAnnex), (warning.Code, warning.Args!["documentNo"], warning.Args!["annex"]));
            Assert.Null(ShippedWarnings.Violation(warning, ShippedWarnings.All)); // command-warnings.md section 8
        }
    }
}
