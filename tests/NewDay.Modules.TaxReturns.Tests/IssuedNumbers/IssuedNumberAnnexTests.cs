using System.Xml.Linq;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.IssuedNumbers.IssuedNumbersTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.IssuedNumbers;

/// <summary>
/// docs/specs/issued-numbers-and-annex-warnings.md §2 (IN20–IN25, #409): the annexes list a sales document by the number
/// it was issued under (<see cref="TaxReturnAnnexRow.ListedNo"/>, and KMD INF A's <c>invoiceNumber</c>); our number stays
/// the row's <c>documentNo</c> and the box sources'. Without F's November, C's migrated invoice is SI-7 (spec test data).
/// </summary>
public sealed class IssuedNumberAnnexTests
{
    private static InMemoryKernel KmdKernel(params Command[] more) => NewKernel(TaxReturnTestData.Modules(), [.. NovemberDocuments(), .. more]);

    /// <summary>C's migrated invoice: 27 Nov, 1 × 600.00 SERVICES, issued as MA2600040 (SI-7 here).</summary>
    private static PostSalesInvoice Migrated() => Issued(CustomerC, Nov(27), "MA2600040", Services(1m, 600.00m));

    private static string GoldenK47() =>
        System.IO.File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Golden", "kmd", "kmd-2026-11.xml"), new System.Text.UTF8Encoding(false));

    private static XElement[] SaleLines(string xml) => [.. XDocument.Parse(xml).Descendants("saleLine")];

    private static string? Value(XElement line, string name) => line.Element(name)?.Value;

    [Fact]
    public void IN20_INF_A_lists_the_migrated_invoice_by_its_issued_number_and_the_box_sources_by_ours()
    {
        // [SCENARIO] IN20.
        var k47 = Filed(Run(KmdKernel(), File(Kmd, November)));
        var kernel = KmdKernel(Migrated());

        var filed = Filed(Run(kernel, File(Kmd, November)));

        var infA = Annex(filed.Return, KmdReturn.SalesAnnex);
        var row = Assert.Single(infA.Rows, r => r.DocumentNo == "SI-7");
        Assert.Equal(
            Json(new TaxReturnAnnexRow(TaxDocumentKinds.SalesInvoice, "SI-7", "MA2600040", Nov(27), "10000001", "Acme OÜ", 600.00m, 744.00m, 24m, 600.00m, 144.00m, [])),
            Json(row));
        Assert.Contains(BoxValue(filed.Return, "1").Sources, s => s.DocumentNo == "SI-7" && s.Amount == 600.00m);
        Assert.DoesNotContain(filed.Return.Boxes.SelectMany(b => b.Sources), s => s.DocumentNo == "MA2600040");

        // Every other row is K47's.
        Assert.Equal(
            Json(Annex(k47.Return, KmdReturn.SalesAnnex).Rows),
            Json(infA.Rows.Where(r => r.DocumentNo != "SI-7")));
        Assert.Equal(Json(Annex(k47.Return, KmdReturn.PurchasesAnnex).Rows), Json(Annex(filed.Return, KmdReturn.PurchasesAnnex).Rows));
    }

    [Fact]
    public void IN21_the_KMD_file_carries_the_issued_number_as_invoiceNumber_never_ours()
    {
        // [SCENARIO] IN21.
        var filed = Filed(Run(KmdKernel(Migrated()), File(Kmd, November)));

        var lines = SaleLines(filed.File.Content);
        var line = Assert.Single(lines, l => Value(l, "invoiceNumber") == "MA2600040");
        Assert.Equal(
            ("10000001", "2026-11-27", "600.00", "24", "600.00"),
            (Value(line, "buyerRegCode"), Value(line, "invoiceDate"), Value(line, "invoiceSum"), Value(line, "taxRate"), Value(line, "sumForRateInPeriod")));
        Assert.DoesNotContain(lines, l => Value(l, "invoiceNumber") == "SI-7");
    }

    [Theory]
    [InlineData("MA2600050", "MA2600050")]
    [InlineData(null, "SC-2")]
    public void IN22_a_credit_memo_is_listed_by_its_own_issued_number_or_ours(string? issuedNo, string listed)
    {
        // [SCENARIO] IN22: SC-2 credits the migrated invoice on 28 Nov.
        var kernel = KmdKernel(Migrated(), SalesCredit("SI-7", Nov(28)) with { IssuedNo = issuedNo });

        var filed = Filed(Run(kernel, File(Kmd, November)));

        var row = Assert.Single(Annex(filed.Return, KmdReturn.SalesAnnex).Rows, r => r.DocumentNo == "SC-2");
        Assert.Equal((listed, -600.00m), (row.ListedNo, row.DocumentNet));
        var line = Assert.Single(SaleLines(filed.File.Content), l => Value(l, "invoiceNumber") == listed);
        Assert.Equal("-600.00", Value(line, "invoiceSum"));

        // The credited invoice keeps its issued number in the annex (it is not the credit memo's).
        Assert.Equal("MA2600040", Assert.Single(Annex(filed.Return, KmdReturn.SalesAnnex).Rows, r => r.DocumentNo == "SI-7").ListedNo);
    }

    [Fact]
    public void IN23_without_issued_numbers_the_file_is_K47s_golden_file_byte_for_byte()
    {
        // [SCENARIO] IN23 (a regression guard: nothing changes for documents without an issued number).
        var filed = Filed(Run(KmdKernel(), File(Kmd, November)));

        Assert.Equal(GoldenK47(), filed.File.Content);
        Assert.All(filed.Return.Annexes.Where(a => a.Code == KmdReturn.SalesAnnex).SelectMany(a => a.Rows), r => Assert.Equal(r.DocumentNo, r.ListedNo));
    }

    [Fact]
    public void IN24_the_amendment_adds_the_late_invoice_by_its_issued_number()
    {
        // [SCENARIO] IN24: KMD November filed; then an invoice to C dated 28 Nov issued as MA2600041, posted 10 Dec.
        var kernel = KmdKernel();
        Run(kernel, File(Kmd, November));
        var late = Run(kernel, SaleDated(CustomerC, Dec(10), Nov(28), Services(1m, 500.00m)) with { IssuedNo = "MA2600041" });
        var no = InvoiceNo(late);

        var amended = OneEvent<TaxReturnAmended>(Run(kernel, Amend(Kmd, November)));

        var change = Assert.Single(amended.Difference.Annexes, a => a.Code == KmdReturn.SalesAnnex);
        var added = Assert.Single(change.Added);
        Assert.Equal((no, "MA2600041"), (added.DocumentNo, added.ListedNo));
        Assert.Empty(change.Removed);
        Assert.Contains(SaleLines(amended.File.Content), l => Value(l, "invoiceNumber") == "MA2600041");
    }

    [Fact]
    public void IN25_the_core_annex_lists_the_issued_number_whatever_the_format()
    {
        // [SCENARIO] IN25: the test definition TEST (no localization rule).
        var kernel = CoreKernel(Issued(CustomerC, Nov(5), "MA2600040", Services(1m, 1500.00m, EstonianTaxCategories.Standard)));

        var filed = Filed(Run(kernel, File(Test, November)));

        var row = Assert.Single(Annex(filed.Return, "TEST-A").Rows);
        Assert.Equal(("SI-1", "MA2600040"), (row.DocumentNo, row.ListedNo));
        Assert.Contains("\"TEST-A:MA2600040\"", filed.File.Content, StringComparison.Ordinal);
        Assert.Equal("SI-1", Assert.Single(BoxValue(filed.Return, "S-STD").Sources).DocumentNo);
    }
}
