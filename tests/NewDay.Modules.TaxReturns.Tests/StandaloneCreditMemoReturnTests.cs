using System.Xml.Linq;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests;

/// <summary>
/// docs/specs/standalone-credit-memos.md SCM50–SCM56 (#405): a credit memo whose invoice is not in New Day counts in the
/// VAT return of its own period like any credit memo (negative), its reversal is a tax document of its own (positive),
/// and the Estonian KMD shows SCM5: the US vendor's credit note of 216.20 USD at 0.8650 lowers the reverse-charge
/// base (boxes 1 and 7), the self-assessed VAT (box 4) and the input VAT (box 5) by the same 44.88.
/// </summary>
public sealed class StandaloneCreditMemoReturnTests
{
    private static readonly Guid VendorA = new("00000000-0000-4000-8000-0000000f0e01");

    private static readonly TaxReturnParty V = new("vendor", VendorV.ToString("D"), "Kontoritarbed OÜ", "10000002", "EE100000002", null);

    private static Command[] UsVendor() =>
    [
        new CreateVendor(Id(), VendorA, "Antares Cloud Inc", EstonianPostingGroups.Foreign, 30, null, null, "100 Main St, Springfield", VatTreatment: PartyVatTreatment.NonEu),
        new CreateCurrency(Id(), "USD", "US dollar", 2),
        new SetExchangeRate(Id(), "USD", Nov(1), 0.8650m),
    ];

    /// <summary>SCM5, a US vendor's credit note ABCD1234-0005-CN-01 of 21 Nov: 1 × 216.20 USD to 4100 at RC-PURCHASE.</summary>
    private static PostStandalonePurchaseCreditMemo UsVendorCreditNote() =>
        new(Id(), VendorA, "ABCD1234-0005-CN-01", Nov(21), Nov(21), [Bought(1m, 216.20m, "4100", EstonianTaxCategories.ReverseChargePurchase, description: "Cloud API")], "ABCD1234-0005", null, "USD");

    /// <summary>SCM1: V's KR-77 of 20 Nov for A-0999 (not in New Day): 2 × 100.00 to 4000 and 1 × 40.00 to 4100, STANDARD.</summary>
    private static PostStandalonePurchaseCreditMemo Kr77(DateOnly? date = null, decimal? single = null) =>
        new(
            Id(),
            VendorV,
            "KR-77",
            date ?? Nov(20),
            date ?? Nov(20),
            single is { } amount ? [Bought(1m, amount)] : [Bought(2m, 100.00m), Bought(1m, 40.00m, "4100", description: "Courier")],
            "A-0999",
            null);

    private static IModule[] EstonianModules() => TaxReturnTestData.Modules();

    // --- SCM50: return lines ----------------------------------------------------------------------------

    [Fact]
    public void SCM50_a_standalone_purchase_credit_memo_gives_negative_return_lines_under_the_vendors_credit_memo_number()
    {
        var kernel = CoreKernel();

        var line = Assert.Single(Run(kernel, Kr77()).Events.SelectMany(e => TaxReturnLines.From(e.Stream, e.Event)));

        Assert.Equal(
            Json(new TaxReturnLine(TaxDocumentKinds.PurchaseCreditMemo, "PC-1", Nov(20), "KR-77", TaxDirection.Purchase, Nov(20), "STANDARD", TaxTreatment.Normal, 24m, -240.00m, -57.60m, -240.00m, -297.60m, V, PostingDate: Nov(20))),
            Json(line));
    }

    [Fact]
    public void SCM50_a_standalone_sales_credit_memo_gives_negative_return_lines_under_our_number()
    {
        var kernel = CoreKernel();

        var line = Assert.Single(Run(kernel, new PostStandaloneSalesCreditMemo(Id(), CustomerC, Nov(20), "2025-0142", [Services(1m, 200.00m)])).Events
            .SelectMany(e => TaxReturnLines.From(e.Stream, e.Event)));

        Assert.Equal((TaxDocumentKinds.SalesCreditMemo, "SC-1", TaxDirection.Sales, Nov(20)), (line.DocumentKind, line.DocumentNo, line.Direction, line.TaxDate));
        Assert.Equal((-200.00m, -48.00m, -200.00m, -248.00m), (line.Base, line.Tax, line.DocumentNet, line.DocumentTotal));
        Assert.Equal("Acme OÜ", line.Party!.Name);
    }

    // --- SCM51–SCM55: KMD (Localization.EE) -----------------------------------------------------------------

    [Fact]
    public void SCM51_The_US_vendors_credit_note_lowers_boxes_1_and_7_and_both_box_4_and_box_5_by_44_88()
    {
        // [SCENARIO] SCM51, SCM5's credit note alone in November: 216.20 USD × 0.8650 = 187.01; 24 % = 44.88.
        var kernel = NewKernel(EstonianModules(), [.. UsVendor(), UsVendorCreditNote()]);

        var filed = Filed(Run(kernel, File(Kmd, November)));

        var boxes = filed.Return.Boxes.ToDictionary(b => b.Code, b => b.Amount, StringComparer.Ordinal);
        Assert.Equal(-187.01m, boxes["1"]);
        Assert.Equal(-44.88m, boxes["4"]);
        Assert.Equal(-44.88m, boxes["5"]);
        Assert.Equal(-187.01m, boxes["7"]); // a US vendor: not eu (tax-returns open question 5)
        Assert.Equal(0.00m, boxes["6"]);
        Assert.Equal((0.00m, 0.00m), (boxes["12"], boxes["13"]));
        Assert.All(filed.Return.Boxes.Where(b => b.Code is not ("1" or "4" or "5" or "7")), b => Assert.Equal(0.00m, b.Amount));
        Assert.Equal(Json(new[] { new TaxReturnSource(TaxDocumentKinds.PurchaseCreditMemo, "PC-1", -187.01m) }), Json(BoxValue(filed.Return, "1").Sources));
        Assert.Equal(Json(new[] { new TaxReturnSource(TaxDocumentKinds.PurchaseCreditMemo, "PC-1", -44.88m) }), Json(BoxValue(filed.Return, "5").Sources));

        // INF B lists normal-treatment purchases from partners with an Estonian registry code only.
        Assert.Empty(Annex(filed.Return, KmdReturn.PurchasesAnnex).Rows);
        var body = XDocument.Parse(filed.File.Content).Root!.Element("declarationBody")!;
        Assert.Equal("true", body.Element("noPurchases")!.Value);

        // The books agree: the self-assessed VAT and the input VAT reversed for November net to zero, each 44.88.
        var vatLines = kernel.Journal.Where(e => e.Entry.DocumentNo == "PC-1").SelectMany(e => e.Entry.Lines).ToArray();
        Assert.Equal(-44.88m, vatLines.Where(l => l.Account == EstonianAccounts.VatDeductible).Sum(l => l.Amount.Amount));
        Assert.Equal(44.88m, vatLines.Where(l => l.Account == EstonianAccounts.ReverseChargeVatPayable).Sum(l => l.Amount.Amount));
    }

    [Fact]
    public void SCM52_an_EU_vendors_reverse_charged_credit_note_goes_to_box_6()
    {
        var kernel = NewKernel(EstonianModules(), new PostStandalonePurchaseCreditMemo(Id(), VendorW, "IE-77-CN", Nov(20), Nov(20), [Bought(1m, 200.00m, "4100", EstonianTaxCategories.ReverseChargePurchase, description: "Hosting")]));

        var taxReturn = Filed(Run(kernel, File(Kmd, November))).Return;

        Assert.Equal((-200.00m, -48.00m, -48.00m, -200.00m, 0.00m), (Box(taxReturn, "1"), Box(taxReturn, "4"), Box(taxReturn, "5"), Box(taxReturn, "6"), Box(taxReturn, "7")));
    }

    [Fact]
    public void SCM53_INF_B_lists_a_domestic_vendors_standalone_credit_memo_under_its_number_and_never_the_original()
    {
        // [SCENARIO] SCM53: V's net 1500.00 − 200.00 = 1300.00 ≥ 1000.00, so both documents are rows.
        var kernel = NewKernel(EstonianModules(), Purchase(VendorV, "A-4100", Nov(3), Nov(5), Bought(1m, 1500.00m)), Kr77(single: 200.00m));

        var filed = Filed(Run(kernel, File(Kmd, November)));

        Assert.Equal(312.00m, Box(filed.Return, "5"));
        var rows = Annex(filed.Return, KmdReturn.PurchasesAnnex).Rows;
        Assert.Equal(
            new[] { ("A-4100", Nov(3), 1860.00m, 360.00m), ("KR-77", Nov(20), -248.00m, -48.00m) },
            rows.Select(r => (r.ListedNo, r.DocumentDate, r.DocumentTotal, r.Tax)).ToArray());
        Assert.Equal((TaxDocumentKinds.PurchaseCreditMemo, "PC-1"), (rows[1].DocumentKind, rows[1].DocumentNo));

        var annex = XDocument.Parse(filed.File.Content).Root!.Element("purchasesAnnex")!;
        var line = Assert.Single(annex.Elements("purchaseLine"), l => l.Element("invoiceNumber")!.Value == "KR-77");
        Assert.Equal("2026-11-20", line.Element("invoiceDate")!.Value);
        Assert.DoesNotContain("A-0999", filed.File.Content, StringComparison.Ordinal);
    }

    [Fact]
    public void SCM54_INF_A_lists_a_standalone_sales_credit_memo_under_our_number()
    {
        var kernel = NewKernel(
            EstonianModules(),
            Sale(CustomerC, Nov(5), Services(1m, 1500.00m)),
            new PostStandaloneSalesCreditMemo(Id(), CustomerC, Nov(20), "2025-0142", [Services(1m, 200.00m)]));

        var taxReturn = Filed(Run(kernel, File(Kmd, November))).Return;

        Assert.Equal(1300.00m, Box(taxReturn, "1"));
        Assert.Equal(
            new[] { ("SI-1", (decimal?)24m, 1500.00m), ("SC-1", (decimal?)24m, -200.00m) },
            Annex(taxReturn, KmdReturn.SalesAnnex).Rows.Select(r => (r.ListedNo, r.Rate, r.Base)).ToArray());
    }

    [Fact]
    public void SCM55_a_standalone_credit_memo_dated_in_a_filed_period_keeps_its_date_and_raises_an_amendment()
    {
        // [SCENARIO] SCM55 (as K29 for a credit memo of an invoice).
        var kernel = NewKernel(EstonianModules());
        Run(kernel, File(Kmd, October));

        var posting = Run(kernel, new PostStandalonePurchaseCreditMemo(Id(), VendorV, "KR-78", Oct(28), Nov(5), [Bought(1m, 100.00m)]));

        Assert.All(OneEvent<PurchaseCreditMemoPosted>(posting).TaxLines, t => Assert.Equal(Oct(28), t.TaxDate));
        var due = Assert.Single(posting.Events, e => e.Event is TaxReturnAmendmentDue).Event;
        Assert.Equal(Json(new TaxReturnAmendmentDue(Kmd, October, new TaxDocumentRef(TaxDocumentKinds.PurchaseCreditMemo, "PC-1"))), Json(due));
        Assert.Equal([new TaxDocumentRef(TaxDocumentKinds.PurchaseCreditMemo, "PC-1")], Period(kernel, Kmd, October)!.LateDocuments);
    }

    // --- SCM56: reversal ---------------------------------------------------------------------------------

    [Fact]
    public void SCM56_a_reversal_is_a_tax_document_of_its_own_counted_positive_in_its_own_period()
    {
        var kernel = CoreKernel(Kr77());

        var reversal = Run(kernel, new ReversePurchaseCreditMemo(Id(), "PC-1", Dec(2)));

        var line = Assert.Single(reversal.Events.SelectMany(e => TaxReturnLines.From(e.Stream, e.Event)));
        Assert.Equal(("purchase-credit-memo-reversal", "PC-1", "KR-77", Dec(2)), (line.DocumentKind, line.DocumentNo, line.PartyDocumentNo, line.TaxDate));
        Assert.Equal((240.00m, 57.60m, TaxDirection.Purchase), (line.Base, line.Tax, line.Direction));

        var november = Filed(Simulate(kernel, File(Test, November))).Return;
        var december = Filed(Simulate(kernel, File(Test, December))).Return;
        Assert.Equal(Json(new[] { new TaxReturnSource(TaxDocumentKinds.PurchaseCreditMemo, "PC-1", -57.60m) }), Json(BoxValue(november, "P-TAX").Sources));
        Assert.Equal(Json(new[] { new TaxReturnSource("purchase-credit-memo-reversal", "PC-1", 57.60m) }), Json(BoxValue(december, "P-TAX").Sources));
        Assert.Equal((-57.60m, 57.60m), (Box(november, "P-TAX"), Box(december, "P-TAX")));
    }

    [Fact]
    public void SCM56_a_sales_reversal_is_a_tax_document_of_its_own()
    {
        var kernel = CoreKernel(new PostStandaloneSalesCreditMemo(Id(), CustomerC, Nov(20), "2025-0142", [Services(1m, 200.00m)]));

        var reversal = Run(kernel, new ReverseSalesCreditMemo(Id(), "SC-1", Dec(2)));

        var line = Assert.Single(reversal.Events.SelectMany(e => TaxReturnLines.From(e.Stream, e.Event)));
        Assert.Equal(("sales-credit-memo-reversal", "SC-1", Dec(2), 200.00m, 48.00m), (line.DocumentKind, line.DocumentNo, line.TaxDate, line.Base, line.Tax));
    }
}
