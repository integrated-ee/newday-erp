using System.Xml.Linq;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.IssuedNumbers;

/// <summary>
/// docs/specs/issued-numbers-and-annex-warnings.md IN-SCM15–IN-SCM17 (decision S5, #423): a standalone sales credit memo
/// with an issued number is listed by it in the annexes (KMD INF A's <c>invoiceNumber</c>, <see cref="TaxReturnAnnexRow.ListedNo"/>),
/// and so is its reversal; our number stays the row's <c>documentNo</c> and the box sources'. With the November test
/// data (SC-1 credits SI-1) the standalone credit memo is SC-2.
/// </summary>
public sealed class StandaloneIssuedNumberAnnexTests
{
    private const string IssuedNo = "MA2600060";

    private static PostStandaloneSalesCreditMemo Standalone(string? issuedNo, DateOnly? postingDate = null) =>
        new(Id(), CustomerC, postingDate ?? Nov(20), "2025-0142", [Services(1m, 200.00m)]) { IssuedNo = issuedNo };

    private static InMemoryKernel KmdKernel(params Command[] more) => NewKernel(TaxReturnTestData.Modules(), [.. NovemberDocuments(), .. more]);

    private static XElement[] SaleLines(string xml) => [.. XDocument.Parse(xml).Descendants("saleLine")];

    private static string? Value(XElement line, string name) => line.Element(name)?.Value;

    private static string MemoNo(InMemoryKernel kernel) =>
        kernel.Log.Select(e => e.Event).OfType<SalesCreditMemoPosted>().Single(m => m.InvoiceNo is null).No;

    [Fact]
    public void IN_SCM15_INF_A_lists_a_standalone_credit_memo_by_its_issued_number_and_the_box_sources_by_ours()
    {
        // [SCENARIO] IN-SCM15.
        var kernel = KmdKernel(Standalone(IssuedNo));
        var no = MemoNo(kernel);
        Assert.Equal("SC-2", no);

        var filed = Filed(Run(kernel, File(Kmd, November)));

        var row = Assert.Single(Annex(filed.Return, KmdReturn.SalesAnnex).Rows, r => r.DocumentNo == no);
        Assert.Equal((IssuedNo, -200.00m, Nov(20)), (row.ListedNo, row.Base, row.DocumentDate));
        Assert.Contains(BoxValue(filed.Return, "1").Sources, s => s.DocumentNo == no && s.Amount == -200.00m);
        Assert.DoesNotContain(filed.Return.Boxes.SelectMany(b => b.Sources), s => s.DocumentNo == IssuedNo);

        var lines = SaleLines(filed.File.Content);
        var line = Assert.Single(lines, l => Value(l, "invoiceNumber") == IssuedNo);
        Assert.Equal(("-200.00", "2026-11-20"), (Value(line, "invoiceSum"), Value(line, "invoiceDate")));
        Assert.DoesNotContain(lines, l => Value(l, "invoiceNumber") == no);
    }

    [Fact]
    public void IN_SCM15_control_without_an_issued_number_it_is_listed_under_our_number()
    {
        // [SCENARIO] IN-SCM15 control (SCM54 unchanged).
        var kernel = KmdKernel(Standalone(null));

        var row = Assert.Single(Annex(Filed(Run(kernel, File(Kmd, November))).Return, KmdReturn.SalesAnnex).Rows, r => r.DocumentNo == "SC-2");

        Assert.Equal("SC-2", row.ListedNo);
    }

    [Fact]
    public void IN_SCM16_the_reversal_is_listed_under_the_same_issued_number()
    {
        // [SCENARIO] IN-SCM16: reversed on 25 Nov; both rows of our number list MA2600060.
        var kernel = KmdKernel(Standalone(IssuedNo));
        var no = MemoNo(kernel);

        var reversal = Run(kernel, new ReverseSalesCreditMemo(Id(), no, Nov(25)));

        var line = Assert.Single(reversal.Events.SelectMany(e => TaxReturnLines.From(e.Stream, e.Event)));
        Assert.Equal((TaxDocumentKinds.SalesCreditMemoReversal, no, IssuedNo), (line.DocumentKind, line.DocumentNo, line.PartyDocumentNo));

        var filed = Filed(Run(kernel, File(Kmd, November)));
        var rows = Annex(filed.Return, KmdReturn.SalesAnnex).Rows.Where(r => r.DocumentNo == no).ToArray();
        Assert.Equal(new[] { -200.00m, 200.00m }, rows.Select(r => r.Base).Order().ToArray());
        Assert.All(rows, r => Assert.Equal(IssuedNo, r.ListedNo));
        Assert.DoesNotContain(SaleLines(filed.File.Content), l => Value(l, "invoiceNumber") == no);
    }

    [Fact]
    public void IN_SCM17_the_core_annex_lists_the_issued_number_whatever_the_format()
    {
        // [SCENARIO] IN-SCM17: the test definition TEST; C's November is SI-1 (1500.00) and the standalone SC-1 (−200.00).
        var kernel = CoreKernel(
            Sale(CustomerC, Nov(5), Services(1m, 1500.00m, EstonianTaxCategories.Standard)),
            Standalone(IssuedNo) with { Lines = [Services(1m, 200.00m, EstonianTaxCategories.Standard)] });

        var filed = Filed(Run(kernel, File(Test, November)));

        var row = Assert.Single(Annex(filed.Return, "TEST-A").Rows, r => r.DocumentNo == "SC-1");
        Assert.Equal(IssuedNo, row.ListedNo);
        Assert.Contains($"\"TEST-A:{IssuedNo}\"", filed.File.Content, StringComparison.Ordinal);
        Assert.Contains(BoxValue(filed.Return, "S-STD").Sources, s => s.DocumentNo == "SC-1");
    }
}
