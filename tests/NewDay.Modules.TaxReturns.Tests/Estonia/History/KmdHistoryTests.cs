using System.Xml.Linq;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.History.HistoryTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.Estonia.History;

/// <summary>
/// Spec docs/specs/vat-returns-history.md §3–§7 with Demo OÜ (created after this change, fiscal years from 2024; 2023
/// for VH50 and VH54): KMD5 for June 2025 and KMD6 for July 2025 across the rate change, KMD4 for December 2024 and the
/// reduced rates of 2024–2025, amending a period before July 2025, the first period and its refusals and lists, the rate
/// check of the writer and the local fake's version checks. The files are compared byte for byte with the golden files
/// written from the spec (<c>Golden/kmd/kmd-2024-12.xml</c>, <c>kmd-2025-06.xml</c>, <c>kmd-2025-06-amended.xml</c>,
/// <c>kmd-2025-07.xml</c>, <c>Golden/vd/vd-2025-06.xml</c>). Documents carry the spec's numbers (SI-61 …), set through
/// the number series before each posting.
/// <para>
/// Scenarios covered here: VH20, VH21, VH22, VH23, VH24, VH25, VH26, VH30, VH31, VH32, VH40, VH41, VH42, VH43, VH44,
/// VH50, VH51, VH52, VH53, VH54, VH60, VH61, VH62. VH27 is in <see cref="KmdHistoryPropertyTests"/>.
/// </para>
/// </summary>
public sealed class KmdHistoryTests
{
    private static readonly DateOnly June2025 = M(2025, 6);
    private static readonly DateOnly July2025 = M(2025, 7);
    private static readonly DateOnly Dec2024 = M(2024, 12);
    private static readonly TenantId Tenant = TestContexts.Default.Tenant;

    private static readonly string[] Kmd4Codes =
        ["1", "1^1", "2", "2^1", "3", "3.1", "3.1.1", "3.2", "3.2.1", "4", "4^1", "5", "5.1", "5.2", "5.3", "5.4", "6", "6.1", "7", "7.1", "8", "9", "10", "11", "12", "13"];

    private static readonly string[] Kmd5Codes =
        ["1", "1^1", "2", "2^1", "2^2", "3", "3.1", "3.1.1", "3.2", "3.2.1", "4", "4^1", "5", "5.1", "5.2", "5.3", "5.4", "6", "6.1", "7", "7.1", "8", "9", "10", "11", "12", "13"];

    private static readonly string[] Kmd6Codes =
        ["1", "1^1", "1^2", "2", "2^1", "2^2", "3", "3.1", "3.1.1", "3.2", "3.2.1", "4", "4^1", "5", "5.1", "5.2", "5.3", "5.4", "6", "6.1", "7", "7.1", "8", "9", "10", "11", "12", "13"];

    internal static string Golden(string kind, string name) =>
        System.IO.File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Golden", kind, name), new System.Text.UTF8Encoding(false));

    /// <summary>June 2025 of the test data: SI-61 … SI-64, PI-61 (V A-2001), PI-62 (W IE-90).</summary>
    internal static void PostJune2025(InMemoryKernel kernel)
    {
        PostSi(kernel, 61, Sale(CustomerC, D(2025, 6, 10), Services(2m, 1000.00m)));
        PostSi(kernel, 62, Sale(CustomerC, D(2025, 6, 12), Services(1m, 300.00m, EstonianTaxCategories.Accommodation, "Hotel"), Services(1m, 200.00m)));
        PostSi(kernel, 63, Sale(CustomerD, D(2025, 6, 20), Services(1m, 500.00m, EstonianTaxCategories.Press, "Magazines")));
        PostSi(kernel, 64, Sale(CustomerN, D(2025, 6, 18), Services(1m, 800.00m, EstonianTaxCategories.EuServices)));
        Run(kernel, Purchase(VendorV, "A-2001", D(2025, 6, 5), D(2025, 6, 6), Bought(1m, 1500.00m)));
        Run(kernel, Purchase(VendorW, "IE-90", D(2025, 6, 9), D(2025, 6, 10), Bought(1m, 400.00m, "4100", EstonianTaxCategories.ReverseChargePurchase, description: "Hosting")));
    }

    /// <summary>July 2025 of the test data (after KMD June is filed): SI-71, SC-71 (crediting SI-62), PI-71 (A-2101), PI-63 (A-2002, dated 27 Jun, posted 16 Jul).</summary>
    private static ExecutionResult PostJuly2025(InMemoryKernel kernel)
    {
        PostSi(kernel, 71, Sale(CustomerC, D(2025, 7, 3), Services(1m, 2000.00m)));
        PostSc(kernel, 71, SalesCredit("SI-62", D(2025, 7, 8)));
        Run(kernel, Purchase(VendorV, "A-2101", D(2025, 7, 4), D(2025, 7, 4), Bought(1m, 500.00m)));
        return Run(kernel, Purchase(VendorV, "A-2002", D(2025, 6, 27), D(2025, 7, 16), Bought(1m, 1000.00m)));
    }

    /// <summary>December 2024 of the test data: SI-121 (22 %), SI-122 (accommodation 9 %), SI-123 (press 5 %).</summary>
    private static void PostDecember2024(InMemoryKernel kernel)
    {
        PostSi(kernel, 121, Sale(CustomerC, D(2024, 12, 10), Services(1m, 1200.00m)));
        PostSi(kernel, 122, Sale(CustomerC, D(2024, 12, 11), Services(1m, 100.00m, EstonianTaxCategories.Accommodation, "Hotel")));
        PostSi(kernel, 123, Sale(CustomerC, D(2024, 12, 12), Services(1m, 100.00m, EstonianTaxCategories.Press, "Magazines")));
    }

    private static InMemoryKernel JuneKernel()
    {
        var kernel = DemoKernel();
        PostJune2025(kernel);
        return kernel;
    }

    private static Dictionary<string, decimal> NonZero(TaxReturn taxReturn) =>
        taxReturn.Boxes.Where(b => b.Amount != 0m).ToDictionary(b => b.Code, b => b.Amount, StringComparer.Ordinal);

    private static string Sorted(IEnumerable<TaxSettlementLine> lines) =>
        Json(lines.Where(l => l.Amount != 0m).OrderBy(l => l.Account, StringComparer.Ordinal).ToArray());

    private static TaxSettlementLine L(string account, decimal amount) => new(account, amount);

    /// <summary>Files (simulated first: the simulation must return the same events) and returns the committed result.</summary>
    private static ExecutionResult FileChecked(InMemoryKernel kernel, Command command)
    {
        var simulated = Simulate(kernel, command);
        var executed = Run(kernel, command);
        Assert.Equal(Json(simulated.Events.Select(e => e.Event)), Json(executed.Events.Select(e => e.Event)));
        return executed;
    }

    // ---------------------------------------------------------------- §3 Filing across the rate change

    [Fact]
    public void VH20_June_2025_reads_as_KMD5_with_its_rows_and_reconciles()
    {
        // [SCENARIO] VH20.
        var detail = Detail(JuneKernel(), Kmd, June2025, D(2025, 7, 10));

        Assert.Equal(Kmd5Codes, detail.Layout.Boxes.Select(b => b.Code));
        Assert.Equal(Kmd5Codes, detail.Preview.Return.Boxes.Select(b => b.Code));
        Assert.Equal(
            Json(new SortedDictionary<string, decimal>(StringComparer.Ordinal)
            {
                ["1"] = 2600.00m, ["2"] = 500.00m, ["2^2"] = 300.00m, ["3"] = 800.00m, ["3.1"] = 800.00m, ["4"] = 656.00m, ["5"] = 418.00m, ["6"] = 400.00m, ["12"] = 238.00m,
            }),
            Json(new SortedDictionary<string, decimal>(NonZero(detail.Preview.Return), StringComparer.Ordinal)));
        Assert.Equal(["PI-2", "SI-61", "SI-62"], BoxValue(detail.Preview.Return, "1").Sources.Select(s => s.DocumentNo).Distinct().Order(StringComparer.Ordinal));
        var output = detail.Preview.Reconciliation.Single(c => c.Code == "output-vat");
        var input = detail.Preview.Reconciliation.Single(c => c.Code == "input-vat");
        Assert.Equal((656.00m, 656.00m, true), (output.Declared, output.Booked, output.Reconciles));
        Assert.Equal((418.00m, 418.00m, true), (input.Declared, input.Booked, input.Reconciles));
        Assert.Empty(detail.Preview.Warnings);
        Assert.Empty(detail.Preview.Errors);
        Assert.Equal([TaxFilingChannels.Manual, KmdReturn.ChannelCode], detail.Preview.Channels.Select(c => c.Code));
        Assert.Equal(("VAT return (KMD) with annex INF", "Käibedeklaratsioon (KMD) koos lisaga INF"), (detail.ReturnLabels["en"], detail.ReturnLabels["et"]));
    }

    [Fact]
    public void VH21_filing_June_2025_writes_the_golden_KMD5_file_and_settles_it()
    {
        // [SCENARIO] VH21.
        var kernel = JuneKernel();

        var result = FileChecked(kernel, File(Kmd, June2025));

        var filed = Filed(result);
        Assert.Equal((1, "KMD-12345678-2025-06.xml", "application/xml"), (filed.FilingNo, filed.File.FileName, filed.File.MediaType));
        Assert.Equal(Golden("kmd", "kmd-2025-06.xml"), filed.File.Content);
        Assert.Equal(Sha256(filed.File.Content), filed.File.Hash);
        var settled = OneEvent<TaxReturnSettled>(result);
        Assert.Equal((Kmd, June2025, 1, D(2025, 6, 30), "KMD-2025-06-1", 238.00m), (settled.ReturnCode, settled.PeriodStart, settled.FilingNo, settled.PostingDate, settled.DocumentNo, settled.Payable));
        Assert.Equal(
            Sorted([L(EstonianAccounts.VatPayable, 568.00m), L(EstonianAccounts.ReverseChargeVatPayable, 88.00m), L(EstonianAccounts.VatDeductible, -418.00m), L(EstonianAccounts.TaxAuthority, -238.00m)]),
            Sorted(settled.Lines));
        Assert.All(result.Events, e => Assert.Equal(TaxReturnStreams.Period(Company, Kmd, June2025), e.Stream));
    }

    [Fact]
    public void VH22_VD_June_2025_lists_N_and_files_the_golden_file_without_a_settlement()
    {
        // [SCENARIO] VH22.
        var kernel = JuneKernel();
        Run(kernel, File(Kmd, June2025));

        var detail = Detail(kernel, Vd, June2025, D(2025, 7, 10));
        var result = FileChecked(kernel, File(Vd, June2025));

        Assert.Equal([(VdReturn.Goods, 0.00m), (VdReturn.Triangular, 0.00m), (VdReturn.Services, 800.00m)], detail.Preview.Return.Boxes.Select(b => (b.Code, b.Amount)));
        var buyer = Assert.Single(Annex(detail.Preview.Return, VdReturn.BuyersAnnex).PartyRows!);
        Assert.Equal(("SE556677889901", 800.00m), (buyer.VatNumber, buyer.Amounts.Single(a => a.Column == VdReturn.Services).Amount));
        Assert.Equal(["SI-64"], buyer.Amounts.Single(a => a.Column == VdReturn.Services).Sources.Select(s => s.DocumentNo));
        var filed = Filed(result);
        Assert.Equal("VD-12345678-2025-06.xml", filed.File.FileName);
        Assert.Equal(Golden("vd", "vd-2025-06.xml"), filed.File.Content);
        Assert.DoesNotContain(result.Events, e => e.Event is TaxReturnSettled);
        Assert.Empty(result.JournalEntries);
    }

    [Fact]
    public void VH23_a_June_purchase_posted_after_June_was_filed_is_deducted_in_July_at_the_tax_points_rate()
    {
        // [SCENARIO] VH23.
        var kernel = JuneKernel();
        Run(kernel, File(Kmd, June2025));

        var posting = PostJuly2025(kernel);

        Assert.DoesNotContain(posting.Events.Select(e => e.Event).OfType<TaxReturnAmendmentDue>(), d => d.ReturnCode == Kmd);
        var tax = Assert.Single(OneEvent<PurchaseInvoicePosted>(posting).TaxLines);
        Assert.Equal((22m, new DateOnly(2024, 1, 1), D(2025, 7, 16), 220.00m), (tax.Rate, tax.RateValidFrom, tax.TaxDate, tax.AmountAccounting));
        Assert.Empty(Period(kernel, Kmd, June2025)!.LateDocuments);
    }

    [Fact]
    public void VH24_July_2025_reads_as_KMD6_with_the_credit_memo_in_rows_1_2_and_2_2()
    {
        // [SCENARIO] VH24.
        var kernel = JuneKernel();
        Run(kernel, File(Kmd, June2025));
        PostJuly2025(kernel);

        var detail = Detail(kernel, Kmd, July2025, D(2025, 8, 10));

        Assert.Equal(Kmd6Codes, detail.Layout.Boxes.Select(b => b.Code));
        Assert.Equal(
            Json(new SortedDictionary<string, decimal>(StringComparer.Ordinal) { ["1"] = 2000.00m, ["1^2"] = -200.00m, ["2^2"] = -300.00m, ["4"] = 397.00m, ["5"] = 340.00m, ["12"] = 57.00m }),
            Json(new SortedDictionary<string, decimal>(NonZero(detail.Preview.Return), StringComparer.Ordinal)));
        var output = detail.Preview.Reconciliation.Single(c => c.Code == "output-vat");
        Assert.Equal((397.00m, 397.00m, true), (output.Declared, output.Booked, output.Reconciles));
        Assert.Empty(detail.Preview.Warnings);
    }

    [Fact]
    public void VH25_filing_July_2025_writes_the_golden_KMD6_file_and_settles_it()
    {
        // [SCENARIO] VH25.
        var kernel = JuneKernel();
        Run(kernel, File(Kmd, June2025));
        PostJuly2025(kernel);

        var result = FileChecked(kernel, File(Kmd, July2025));

        var filed = Filed(result);
        Assert.Equal("KMD-12345678-2025-07.xml", filed.File.FileName);
        Assert.Equal(Golden("kmd", "kmd-2025-07.xml"), filed.File.Content);
        var settled = OneEvent<TaxReturnSettled>(result);
        Assert.Equal((D(2025, 7, 31), "KMD-2025-07-1", 57.00m), (settled.PostingDate, settled.DocumentNo, settled.Payable));
        Assert.Equal(
            Sorted([L(EstonianAccounts.VatPayable, 397.00m), L(EstonianAccounts.VatDeductible, -340.00m), L(EstonianAccounts.TaxAuthority, -57.00m)]),
            Sorted(settled.Lines));
    }

    [Fact]
    public async Task VH26_June_and_July_2025_filed_through_emta_are_accepted_by_the_local_fake()
    {
        // [SCENARIO] VH26.
        var kernel = JuneKernel();
        var june = Filed(Run(kernel, File(Kmd, June2025, KmdReturn.ChannelCode)));
        Assert.Equal(TaxFilingOutcome.Accepted, await WorkAsync(kernel));
        PostJuly2025(kernel);
        var july = Filed(Run(kernel, File(Kmd, July2025, KmdReturn.ChannelCode)));
        Assert.Equal(TaxFilingOutcome.Accepted, await WorkAsync(kernel));

        Assert.Equal(Golden("kmd", "kmd-2025-06.xml"), june.File.Content);
        foreach (var (start, filed) in new[] { (June2025, june), (July2025, july) })
        {
            var filing = Assert.Single(Period(kernel, Kmd, start)!.Filings);
            Assert.Equal((TaxFilingStatus.Accepted, "LOCAL-" + filed.File.Hash["sha256:".Length..][..12]), (filing.Status, filing.Reference));
        }
    }

    private static async Task<TaxFilingOutcome?> WorkAsync(InMemoryKernel kernel) =>
        await new TaxFilingWorker(kernel, kernel, [new LocalEmtaFilingChannel()], Tenant).HandleAsync(kernel.Log.Last(e => e.Event is TaxReturnFiled or TaxReturnAmended), Ct);

    // ---------------------------------------------------------------- §4 KMD4

    [Fact]
    public void VH30_December_2024_reads_as_KMD4_with_the_reduced_rates_of_2024()
    {
        // [SCENARIO] VH30.
        var kernel = DemoKernel();
        PostDecember2024(kernel);

        var detail = Detail(kernel, Kmd, Dec2024, D(2025, 1, 10));

        Assert.Equal(Kmd4Codes, detail.Layout.Boxes.Select(b => b.Code));
        Assert.Equal(
            Json(new SortedDictionary<string, decimal>(StringComparer.Ordinal) { ["1"] = 1200.00m, ["2"] = 100.00m, ["2^1"] = 100.00m, ["4"] = 278.00m, ["12"] = 278.00m }),
            Json(new SortedDictionary<string, decimal>(NonZero(detail.Preview.Return), StringComparer.Ordinal)));
        Assert.Empty(detail.Preview.Warnings);
    }

    [Fact]
    public void VH31_filing_December_2024_writes_the_golden_KMD4_file_and_settles_it()
    {
        // [SCENARIO] VH31.
        var kernel = DemoKernel();
        PostDecember2024(kernel);

        var result = FileChecked(kernel, File(Kmd, Dec2024));

        var filed = Filed(result);
        Assert.Equal("KMD-12345678-2024-12.xml", filed.File.FileName);
        Assert.Equal(Golden("kmd", "kmd-2024-12.xml"), filed.File.Content);
        var settled = OneEvent<TaxReturnSettled>(result);
        Assert.Equal((D(2024, 12, 31), "KMD-2024-12-1", 278.00m), (settled.PostingDate, settled.DocumentNo, settled.Payable));
    }

    [Fact]
    public void VH32_January_2025_is_KMD5_with_accommodation_at_13_and_press_at_9()
    {
        // [SCENARIO] VH32.
        var kernel = DemoKernel();
        PostSi(kernel, 1, Sale(CustomerC, D(2025, 1, 15), Services(1m, 100.00m, EstonianTaxCategories.Accommodation, "Hotel"), Services(1m, 100.00m, EstonianTaxCategories.Press, "Magazines"), Services(1m, 1000.00m)));

        var filed = Filed(Run(kernel, File(Kmd, M(2025, 1))));

        Assert.Equal(
            Json(new SortedDictionary<string, decimal>(StringComparer.Ordinal) { ["1"] = 1000.00m, ["2"] = 100.00m, ["2^2"] = 100.00m, ["4"] = 242.00m, ["12"] = 242.00m }),
            Json(new SortedDictionary<string, decimal>(NonZero(filed.Return), StringComparer.Ordinal)));
        var root = XDocument.Parse(filed.File.Content).Root!;
        Assert.Equal("KMD5", root.Element("version")!.Value);
        var body = root.Element("declarationBody")!;
        Assert.Equal(
            ["noSales", "noPurchases", "sumPerPartnerSales", "sumPerPartnerPurchases", "transactions22", "transactions9", "transactions13"],
            body.Elements().Select(e => e.Name.LocalName));
        Assert.Equal(("1000.00", "100.00", "100.00"), (body.Element("transactions22")!.Value, body.Element("transactions9")!.Value, body.Element("transactions13")!.Value));
        var rows = root.Element("salesAnnex")!.Elements("saleLine").ToArray();
        Assert.Equal(["22", "13", "9"], rows.Select(r => r.Element("taxRate")!.Value));
        Assert.All(rows, r => Assert.Equal(("SI-1", "1200.00", "03"), (r.Element("invoiceNumber")!.Value, r.Element("invoiceSum")!.Value, r.Element("comments")?.Value)));
    }

    // ---------------------------------------------------------------- §5 Amending a period before July 2025

    private static (InMemoryKernel Kernel, ExecutionResult Posting) Vh40()
    {
        var kernel = JuneKernel();
        Run(kernel, File(Kmd, June2025));
        var posting = PostSi(kernel, 65, SaleDated(CustomerC, D(2025, 7, 16), D(2025, 6, 30), Services(1m, 500.00m)));
        return (kernel, posting);
    }

    [Fact]
    public void VH40_a_late_June_sale_keeps_22_percent_and_its_tax_point_and_raises_Junes_amendment()
    {
        // [SCENARIO] VH40.
        var (kernel, posting) = Vh40();

        var tax = Assert.Single(OneEvent<SalesInvoicePosted>(posting).TaxLines);
        Assert.Equal((22m, 500.00m, 110.00m, D(2025, 6, 30)), (tax.Rate, tax.BaseAccounting, tax.AmountAccounting, tax.TaxDate));
        var invoice = new TaxDocumentRef(TaxDocumentKinds.SalesInvoice, "SI-65");
        Assert.Equal(Json(new TaxReturnAmendmentDue(Kmd, June2025, invoice)), Json(Assert.Single(posting.Events.Select(e => e.Event).OfType<TaxReturnAmendmentDue>(), d => d.ReturnCode == Kmd)));
        var detail = Detail(kernel, Kmd, June2025, D(2025, 7, 20));
        Assert.Equal([invoice], detail.LateDocuments);
        Assert.Equal(TaxReturnNextStep.Amend, detail.Preview.Next);
    }

    [Fact]
    public void VH41_amending_June_2025_files_the_whole_KMD5_declaration_and_settles_the_difference()
    {
        // [SCENARIO] VH41.
        var (kernel, _) = Vh40();
        var detail = Detail(kernel, Kmd, June2025, D(2025, 7, 20));

        Assert.Equal(Kmd5Codes, detail.Layout.Boxes.Select(b => b.Code));
        Assert.Equal(
            Json(new[] { new TaxReturnBoxChange("1", 2600.00m, 3100.00m, 500.00m), new TaxReturnBoxChange("4", 656.00m, 766.00m, 110.00m), new TaxReturnBoxChange("12", 238.00m, 348.00m, 110.00m) }),
            Json(detail.Preview.Difference!.Boxes));
        var annex = Assert.Single(detail.Preview.Difference.Annexes);
        var added = Assert.Single(annex.Added);
        Assert.Equal((KmdReturn.SalesAnnex, "SI-65", (decimal?)22m, 500.00m), (annex.Code, added.DocumentNo, added.Rate, added.Base));
        Assert.Empty(annex.Removed);

        var result = FileChecked(kernel, Amend(Kmd, June2025, expectedHash: detail.Preview.File!.Hash));

        var amended = OneEvent<TaxReturnAmended>(result);
        Assert.Equal((2, 1), (amended.FilingNo, amended.AmendsFilingNo));
        Assert.Equal(Golden("kmd", "kmd-2025-06-amended.xml"), amended.File.Content);
        var settled = OneEvent<TaxReturnSettled>(result);
        Assert.Equal((2, D(2025, 6, 30), "KMD-2025-06-2", 110.00m), (settled.FilingNo, settled.PostingDate, settled.DocumentNo, settled.Payable));
        Assert.Equal(Sorted([L(EstonianAccounts.VatPayable, 110.00m), L(EstonianAccounts.TaxAuthority, -110.00m)]), Sorted(settled.Lines));
    }

    [Fact]
    public async Task VH42_the_amendment_through_emta_is_accepted_as_KMD5_for_June_2025()
    {
        // [SCENARIO] VH42.
        var (kernel, _) = Vh40();

        var amended = OneEvent<TaxReturnAmended>(Run(kernel, Amend(Kmd, June2025, KmdReturn.ChannelCode)));

        Assert.Equal("KMD5", XDocument.Parse(amended.File.Content).Root!.Element("version")!.Value);
        Assert.Equal(TaxFilingOutcome.Accepted, await WorkAsync(kernel));
    }

    [Fact]
    public void VH43_a_late_reverse_charge_keeps_its_June_tax_point_and_the_amendment_settles_per_account()
    {
        // [SCENARIO] VH43: June and July filed; W IE-95 dated 25 Jun, posted 20 Jul, 100.00 RC-PURCHASE.
        var kernel = JuneKernel();
        Run(kernel, File(Kmd, June2025));
        PostJuly2025(kernel);
        Run(kernel, File(Kmd, July2025));

        var posting = Run(kernel, Purchase(VendorW, "IE-95", D(2025, 6, 25), D(2025, 7, 20), Bought(1m, 100.00m, "4100", EstonianTaxCategories.ReverseChargePurchase, description: "Hosting")));

        var tax = Assert.Single(OneEvent<PurchaseInvoicePosted>(posting).TaxLines);
        Assert.Equal((TaxTreatment.ReverseCharge, 22m, D(2025, 6, 25)), (tax.Treatment, tax.Rate, tax.TaxDate));
        var due = posting.Events.Select(e => e.Event).OfType<TaxReturnAmendmentDue>().Where(d => d.ReturnCode == Kmd).ToArray();
        Assert.Equal([June2025], due.Select(d => d.PeriodStart));

        var result = Run(kernel, Amend(Kmd, June2025));
        var amended = OneEvent<TaxReturnAmended>(result);
        Assert.Equal(
            Json(new[]
            {
                new TaxReturnBoxChange("1", 2600.00m, 2700.00m, 100.00m), new TaxReturnBoxChange("4", 656.00m, 678.00m, 22.00m),
                new TaxReturnBoxChange("5", 418.00m, 440.00m, 22.00m), new TaxReturnBoxChange("6", 400.00m, 500.00m, 100.00m),
            }),
            Json(amended.Difference.Boxes));
        var settled = OneEvent<TaxReturnSettled>(result);
        Assert.Equal(0.00m, settled.Payable);
        Assert.Equal(Sorted([L(EstonianAccounts.ReverseChargeVatPayable, 22.00m), L(EstonianAccounts.VatDeductible, -22.00m)]), Sorted(settled.Lines));
        Assert.DoesNotContain(settled.Lines, l => l.Account == EstonianAccounts.TaxAuthority && l.Amount != 0m);
    }

    [Fact]
    public void VH44_with_June_2025_closed_the_amendments_settlement_posts_on_the_first_open_date()
    {
        // [SCENARIO] VH44 (V13).
        var kernel = JuneKernel();
        Run(kernel, File(Kmd, June2025));
        Close(kernel, June2025);
        PostSi(kernel, 65, SaleDated(CustomerC, D(2025, 7, 16), D(2025, 6, 30), Services(1m, 500.00m)));

        var settled = OneEvent<TaxReturnSettled>(Run(kernel, Amend(Kmd, June2025)));

        Assert.Equal((D(2025, 7, 1), 110.00m), (settled.PostingDate, settled.Payable));
    }

    // ---------------------------------------------------------------- §6 The first period, the refusals and the lists

    private static InMemoryKernel Demo2023(params Command[] more) => NewCompanyKernel(TaxReturnTestData.Modules(), D(2023, 1, 1), more);

    [Fact]
    public void VH50_December_2023_is_before_every_definition_for_filing_and_for_the_read()
    {
        // [SCENARIO] VH50.
        var kernel = Demo2023(Sale(CustomerC, D(2023, 12, 15), Services(1m, 100.00m)));
        var before = Snapshot(kernel);

        var kmd = Try(kernel, File(Kmd, M(2023, 12)));
        var vd = Try(kernel, File(Vd, M(2023, 12)));
        var read = Assert.Throws<TaxReturnReadException>(() => Detail(kernel, Kmd, M(2023, 12)));

        Assert.Equal(
            (TaxReturnErrors.PeriodBeforeDefinition, "periodStart", "period-in-definition", "The KMD return applies to periods from 2024-01-01."),
            (Assert.Single(kmd.Errors).Code, kmd.Errors[0].Field, kmd.Errors[0].Rule, kmd.Errors[0].Message));
        Assert.Equal(
            (TaxReturnErrors.PeriodBeforeDefinition, "periodStart", "The VD return applies to periods from 2024-01-01."),
            (Assert.Single(vd.Errors).Code, vd.Errors[0].Field, vd.Errors[0].Message));
        Assert.Equal((TaxReturnErrors.PeriodBeforeDefinition, "periodStart"), (read.Error.Code, read.Error.Field));
        Assert.Equal(before, Snapshot(kernel));
    }

    [Fact]
    public void VH51_the_list_has_one_KMD_row_per_month_from_January_2024_labelled_by_its_version_and_VD_only_with_EU_sales()
    {
        // [SCENARIO] VH51: lines in December 2023 and every month to November 2026; EU sales in March 2024, April 2025, May 2026.
        var kernel = Demo2023([
            Sale(CustomerC, D(2023, 12, 15), Services(1m, 100.00m)),
            .. Months(M(2024, 1), M(2026, 11)).Select(m => (Command)Sale(CustomerC, m.AddDays(9), Services(1m, 100.00m))),
            Sale(CustomerN, D(2024, 3, 12), Services(1m, 50.00m)),
            Sale(CustomerN, D(2025, 4, 12), Services(1m, 50.00m)),
            Sale(CustomerN, D(2026, 5, 12), Services(1m, 50.00m)),
        ]);

        var rows = Periods(kernel, Dec4);

        Assert.Equal(Months(M(2024, 1), M(2026, 12)).Reverse(), rows.Where(r => r.ReturnCode == Kmd).Select(r => r.Start));
        Assert.All(rows.Where(r => r.ReturnCode == Kmd), r => Assert.Equal(("VAT return (KMD) with annex INF", "Käibedeklaratsioon (KMD) koos lisaga INF"), (r.ReturnLabels["en"], r.ReturnLabels["et"])));
        Assert.Equal([M(2026, 5), M(2025, 4), M(2024, 3)], rows.Where(r => r.ReturnCode == Vd).Select(r => r.Start));
    }

    [Fact]
    public void VH52_with_lines_from_December_2024_and_nothing_filed_the_home_figure_is_KMD_December_2024_overdue()
    {
        // [SCENARIO] VH52.
        var kernel = DemoKernel([.. Months(M(2024, 12), M(2026, 11)).Select(m => (Command)Sale(CustomerC, m.AddDays(9), Services(1m, 100.00m)))]);

        var home = Wait(ReaderAt(kernel, Dec4).PeriodToFileAsync(Dec4, Ct));

        Assert.NotNull(home);
        Assert.Equal((Kmd, Dec2024, (DateOnly?)D(2025, 1, 20), true), (home.ReturnCode, home.Start, home.DueDate, home.Overdue));
        Assert.Equal(Dec2024, Periods(kernel, Dec4).Where(r => r.ReturnCode == Kmd).Min(r => r.Start));
    }

    [Fact]
    public void VH53_closing_December_2024_warns_that_KMD_December_is_not_filed_once()
    {
        // [SCENARIO] VH53: no EU sales in December, so no VD warning (VR29a).
        var kernel = DemoKernel();
        PostDecember2024(kernel);

        Assert.Equal([(Kmd, "2024-12-01")], NotFiled(Close(kernel, Dec2024)));
    }

    [Fact]
    public void VH53_with_EU_sales_in_December_VD_is_warned_too()
    {
        // [SCENARIO] VH53 (VR29a).
        var kernel = DemoKernel(Sale(CustomerN, D(2024, 12, 5), Services(1m, 100.00m)));
        PostDecember2024(kernel);

        Assert.Equal([(Kmd, "2024-12-01"), (Vd, "2024-12-01")], NotFiled(Close(kernel, Dec2024)));
    }

    [Fact]
    public void VH54_a_purchase_stays_in_its_unfiled_month_but_one_dated_before_the_first_period_moves_to_its_posting_month()
    {
        // [SCENARIO] VH54.
        var kernel = Demo2023();

        var june = Run(kernel, Purchase(VendorV, "A-2050", D(2025, 6, 15), D(2025, 7, 3), Bought(1m, 100.00m)));
        var old = Run(kernel, Purchase(VendorV, "A-0912", D(2023, 12, 20), D(2024, 1, 10), Bought(1m, 1500.00m)));

        Assert.Equal(D(2025, 6, 15), Assert.Single(OneEvent<PurchaseInvoicePosted>(june).TaxLines).TaxDate);
        var tax = Assert.Single(OneEvent<PurchaseInvoicePosted>(old).TaxLines);
        Assert.Equal((20m, D(2024, 1, 10), 300.00m), (tax.Rate, tax.TaxDate, tax.AmountAccounting));
        Assert.DoesNotContain(old.Events, e => e.Event is TaxReturnAmendmentDue);
        var january = Detail(kernel, Kmd, M(2024, 1)).Preview.Return;
        Assert.Equal(300.00m, Box(january, "5"));
        var row = Assert.Single(Annex(january, KmdReturn.PurchasesAnnex).Rows);
        Assert.Equal(("A-0912", D(2023, 12, 20), 1800.00m, 300.00m), (row.ListedNo, row.DocumentDate, row.DocumentTotal, row.Tax));
    }

    // ---------------------------------------------------------------- §7 The rate check and the local fake

    [Fact]
    public void VH60_a_24_percent_line_in_June_2025_is_in_no_KMD5_box_and_refuses_the_file()
    {
        // [SCENARIO] VH60: STANDARD given a wrongly dated 24 % row from 1 Jun 2025.
        var kernel = DemoKernel(new SetTaxRate(Id(), EstonianTaxCategories.Standard, D(2025, 6, 1), 24m));
        var invoice = Posted(Run(kernel, Sale(CustomerC, D(2025, 6, 10), Services(1m, 1000.00m))));

        var preview = Detail(kernel, Kmd, June2025, D(2025, 7, 10)).Preview;
        var before = Snapshot(kernel);
        var refused = Try(kernel, File(Kmd, June2025));

        Assert.Equal(0.00m, Box(preview.Return, "1"));
        var differs = Assert.Single(preview.Warnings, w => w.Code == TaxReturnErrors.ReconciliationBoxDiffers);
        var output = preview.Reconciliation.Single(c => c.Code == "output-vat");
        Assert.Equal((0.00m, 240.00m), (output.Declared, output.Booked));
        Assert.NotNull(differs);
        Assert.Null(preview.File);
        var error = Assert.Single(preview.Errors, e => e.Code == EstonianVatReturnErrors.KmdRateNotInVersion);
        Assert.Equal(("annexes", "inf-tax-rate"), (error.Field, error.Rule));
        Assert.Equal(Json(new SortedDictionary<string, string>(StringComparer.Ordinal) { ["documentNo"] = invoice.No, ["rate"] = "24", ["version"] = "KMD5" }), SortedArgs(error));
        Assert.Equal("The KMD5 VAT return has no rate 24% (document " + invoice.No + ").", error.Message);
        Assert.Contains(refused.Errors, e => e.Code == EstonianVatReturnErrors.KmdRateNotInVersion);
        Assert.False(refused.Committed);
        Assert.Equal(before, Snapshot(kernel));
    }

    [Fact]
    public void VH61_a_13_percent_line_in_December_2024_refuses_the_KMD4_file()
    {
        // [SCENARIO] VH61: ACCOMMODATION given a wrong 13 % row from 1 Dec 2024.
        var kernel = DemoKernel(new SetTaxRate(Id(), EstonianTaxCategories.Accommodation, D(2024, 12, 1), 13m));
        var invoice = Posted(Run(kernel, Sale(CustomerC, D(2024, 12, 10), Services(1m, 1000.00m, EstonianTaxCategories.Accommodation, "Hotel"))));

        var refused = Try(kernel, File(Kmd, Dec2024));

        var error = Assert.Single(refused.Errors, e => e.Code == EstonianVatReturnErrors.KmdRateNotInVersion);
        Assert.Equal(Json(new SortedDictionary<string, string>(StringComparer.Ordinal) { ["documentNo"] = invoice.No, ["rate"] = "13", ["version"] = "KMD4" }), SortedArgs(error));
        Assert.False(refused.Committed);
    }

    [Fact]
    public void Decision7_a_rate_KMD6_does_not_know_refuses_a_KMD6_file_too()
    {
        // Open question 5: the check applies to all three versions (a 25 % row on STANDARD from November 2026).
        var kernel = DemoKernel(new SetTaxRate(Id(), EstonianTaxCategories.Standard, D(2026, 11, 1), 25m));
        Run(kernel, Sale(CustomerC, D(2026, 11, 10), Services(1m, 1000.00m)));

        var refused = Try(kernel, File(Kmd, M(2026, 11)));

        var error = Assert.Single(refused.Errors, e => e.Code == EstonianVatReturnErrors.KmdRateNotInVersion);
        Assert.Equal(("25", "KMD6"), (error.Args!["rate"], error.Args["version"]));
    }

    private static readonly TaxReturnFiler Filer = new("Demo OÜ", "12345678", "EE", "EUR");

    private static TaxFilingSubmission Submission(DateOnly period, string content) =>
        new(Tenant, Company, Kmd, period, 1, TaxFilingKind.Original, Filer, TaxReturnFile.Of(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"KMD-12345678-{period:yyyy-MM}.xml"), "application/xml", content));

    public static TheoryData<string, string, string, string?> FakeCases()
    {
        var dec = Golden("kmd", "kmd-2024-12.xml");
        var jun = Golden("kmd", "kmd-2025-06.xml");
        var jul = Golden("kmd", "kmd-2025-07.xml");
        return new TheoryData<string, string, string, string?>
        {
            { "a", "2024-12-01", dec, null },
            { "b", "2025-06-01", jun, null },
            { "c", "2025-07-01", jul, null },
            { "d", "2025-06-01", jun.Replace("<version>KMD5</version>", "<version>KMD6</version>", StringComparison.Ordinal), "version" },
            { "e", "2024-12-01", dec.Replace("<version>KMD4</version>", "<version>KMD5</version>", StringComparison.Ordinal), "version" },
            { "f", "2025-07-01", jul.Replace("<version>KMD6</version>", "<version>KMD5</version>", StringComparison.Ordinal), "version" },
            { "g", "2025-06-01", jun.Replace("    <transactions22>", "    <transactions24>100.00</transactions24>\n    <transactions22>", StringComparison.Ordinal), "element" },
            { "h", "2024-12-01", dec.Replace("    <transactions5>100.00</transactions5>\n", "    <transactions5>100.00</transactions5>\n    <transactions13>10.00</transactions13>\n", StringComparison.Ordinal), "element" },
            { "i", "2025-06-01", ReplaceFirst(jun, "<taxRate>22</taxRate>", "<taxRate>24</taxRate>"), "tax-rate" },
            { "j", "2023-11-01", dec.Replace("<year>2024</year>", "<year>2023</year>", StringComparison.Ordinal).Replace("<month>12</month>", "<month>11</month>", StringComparison.Ordinal), "version" },
        };
    }

    private static string ReplaceFirst(string text, string from, string to)
    {
        var at = text.IndexOf(from, StringComparison.Ordinal);
        return text[..at] + to + text[(at + from.Length)..];
    }

    [Theory]
    [MemberData(nameof(FakeCases))]
    public async Task VH62_the_local_fake_checks_the_version_the_elements_and_the_rates_of_the_period(string @case, string period, string content, string? problem)
    {
        // [SCENARIO] VH62 (a)–(j).
        var receipt = await new LocalEmtaFilingChannel().SubmitAsync(Submission(DateOnly.Parse(period, System.Globalization.CultureInfo.InvariantCulture), content), Ct);

        if (problem is null)
        {
            Assert.True(receipt.Outcome == TaxFilingOutcome.Accepted, $"({@case}) {string.Join(", ", receipt.Problems)}");
            Assert.Empty(receipt.Problems);
        }
        else
        {
            Assert.True(receipt.Outcome == TaxFilingOutcome.Rejected, $"({@case}) must be rejected with {problem}.");
            Assert.Contains(problem, receipt.Problems);
        }
    }
}
