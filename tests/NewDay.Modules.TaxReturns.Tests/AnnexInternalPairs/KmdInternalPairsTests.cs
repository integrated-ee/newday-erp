using System.Xml.Linq;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.AnnexInternalPairs.InternalPairsTestData;
using static NewDay.Modules.TaxReturns.Tests.IssuedNumbers.IssuedNumbersTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;
using static NewDay.Modules.TaxReturns.Tests.VatReturnsWeb.VatReturnsWebTestData;

namespace NewDay.Modules.TaxReturns.Tests.AnnexInternalPairs;

/// <summary>
/// docs/specs/annex-internal-pairs.md §2 and §4–§7 (#435) on KMD (Localization.EE): INF A and INF B leave out an invoice
/// and the credit memo that credits it, when the credit memo is marked an internal correction and both fall in the
/// period; the boxes, their sources and every other row stay as they were, and the annex records what it left out.
/// </summary>
public sealed class KmdInternalPairsTests
{
    private static readonly string[] Acme = ["10000001", "Acme OÜ"];

    private static XElement[] SaleLines(string xml) => [.. XDocument.Parse(xml).Descendants("saleLine")];

    private static XElement[] PurchaseLines(string xml) => [.. XDocument.Parse(xml).Descendants("purchaseLine")];

    private static string? Value(XElement line, string name) => line.Element(name)?.Value;

    private static TaxReturnAnnexRow SalesRow(string kind, string no, string listed, DateOnly date, decimal net, decimal tax) =>
        new(kind, no, listed, date, Acme[0], Acme[1], net, net + tax, 24m, net, tax, []);

    /// <summary>The golden K47 file with the <c>saleLine</c> elements of <paramref name="documentNos"/> cut out, byte for byte otherwise.</summary>
    private static string GoldenWithout(params string[] documentNos)
    {
        var golden = GoldenKmdNovember();
        foreach (var no in documentNos)
        {
            var marker = $"<invoiceNumber>{no}</invoiceNumber>";
            while (golden.Contains(marker, StringComparison.Ordinal))
            {
                var at = golden.IndexOf(marker, StringComparison.Ordinal);
                var start = golden.LastIndexOf("    <saleLine>", at, StringComparison.Ordinal);
                var end = golden.IndexOf("</saleLine>", at, StringComparison.Ordinal) + "</saleLine>".Length;
                end = golden.IndexOf('\n', end) + 1;
                golden = golden[..start] + golden[end..];
            }
        }

        return golden;
    }

    // --- §2 The November case -----------------------------------------------------------------------------------------

    [Fact]
    public async Task AP1_INF_A_lists_only_the_invoice_the_customer_received_and_records_the_marked_pair()
    {
        // [SCENARIO] AP1.
        var kernel = KmdKernel(NovemberCase());

        var preview = (await DetailAsync(kernel, Kmd, November)).Preview;
        var filed = Filed(Run(kernel, File(Kmd, November)));

        foreach (var taxReturn in new[] { preview.Return, filed.Return })
        {
            var infA = Annex(taxReturn, InfA);
            Assert.Equal(
                Json(new[] { SalesRow(TaxDocumentKinds.SalesInvoice, "SI-3", "MA2600040", Nov(3), 3000.00m, 720.00m) }),
                Json(infA.Rows));
            Assert.Equal(
                Json(new[]
                {
                    new TaxReturnAnnexOmission(
                        TaxReturnOmissionRules.InternalCorrection,
                        [SalesInvoice("SI-2"), SalesCreditMemo("SC-1")],
                        [
                            SalesRow(TaxDocumentKinds.SalesInvoice, "SI-2", "SI-2", Nov(3), 3000.00m, 720.00m),
                            SalesRow(TaxDocumentKinds.SalesCreditMemo, "SC-1", "SC-1", Nov(30), -3000.00m, -720.00m),
                        ]),
                }),
                Json(infA.Omitted));

            // The boxes and their sources do not change: the pair still explains box 1.
            Assert.Equal(3900.00m, Box(taxReturn, "1"));
            Assert.Equal(936.00m, Box(taxReturn, "4"));
            Assert.Equal(
                Json(new[]
                {
                    new TaxReturnSource(TaxDocumentKinds.SalesCreditMemo, "SC-1", -3000.00m),
                    new TaxReturnSource(TaxDocumentKinds.SalesInvoice, "SI-1", 900.00m),
                    new TaxReturnSource(TaxDocumentKinds.SalesInvoice, "SI-2", 3000.00m),
                    new TaxReturnSource(TaxDocumentKinds.SalesInvoice, "SI-3", 3000.00m),
                }),
                Json(BoxValue(taxReturn, "1").Sources));
        }

        Assert.Empty(preview.Warnings);
        Assert.Null(filed.ConfirmedWarnings);
    }

    [Fact]
    public async Task AP1_without_the_mark_the_pair_is_listed_nothing_is_inferred()
    {
        // [SCENARIO] AP1 (last sentence).
        var kernel = KmdKernel(NovemberCase(marked: false));

        var infA = Annex((await DetailAsync(kernel, Kmd, November)).Preview.Return, InfA);

        Assert.Equal(["SI-2", "MA2600040", "SC-1"], infA.Rows.Select(r => r.ListedNo));
        Assert.Null(infA.Omitted);
    }

    [Fact]
    public void AP2_the_file_lists_the_issued_number_only()
    {
        // [SCENARIO] AP2.
        var filed = Filed(Run(KmdKernel(NovemberCase()), File(Kmd, November)));

        Assert.Equal(["MA2600040"], SaleLines(filed.File.Content).Select(l => Value(l, "invoiceNumber")));
    }

    [Fact]
    public void AP3_the_pack_omits_marked_pairs_on_INF_A_and_INF_B_and_lists_them_elsewhere()
    {
        // [SCENARIO] AP3.
        Assert.Equal(
            [(InfA, TaxReturnInternalPairs.Omit), (InfB, TaxReturnInternalPairs.Omit)],
            KmdReturn.Definition.Annexes.Select(a => (a.Code, a.InternalPairs)).ToArray());
        Assert.All(VdReturn.Definition.Annexes, a => Assert.Equal(TaxReturnInternalPairs.List, a.InternalPairs));
        Assert.All(TestReturnModule.Definition.Annexes, a => Assert.Equal(TaxReturnInternalPairs.List, a.InternalPairs));
    }

    [Fact]
    public void AP4_AP35_the_November_test_data_unmarked_is_the_golden_file()
    {
        // [SCENARIO] AP4 (unmarked), AP35: K47's golden file byte for byte, with SC-1's negative row; INF-B unchanged.
        var filed = Filed(Run(KmdNovember(), File(Kmd, November)));

        Assert.Equal(GoldenKmdNovember(), filed.File.Content);
        Assert.Null(Annex(filed.Return, InfA).Omitted);
        var infB = Annex(filed.Return, InfB);
        Assert.Equal(["A-1001", "A-1002"], infB.Rows.Select(r => r.ListedNo));
        Assert.Null(infB.Omitted);
    }

    [Fact]
    public void AP4_the_November_test_data_with_SC_1_marked_lists_SI_2_only()
    {
        // [SCENARIO] AP4 (marked): SC-1 credits SI-1 in full on 26 Nov.
        var filed = Filed(Run(KmdNovember(Mark("SC-1")), File(Kmd, November)));

        // The file is the golden one without SI-1's and SC-1's saleLines: exactly the two of SI-2 (24 % and 9 %, code 03).
        Assert.Equal(GoldenWithout("SI-1", "SC-1"), filed.File.Content);
        Assert.Equal(
            [("SI-2", "24", "1500.00", "1600.00", "03"), ("SI-2", "9", "100.00", "1600.00", "03")],
            SaleLines(filed.File.Content).Select(l => (Value(l, "invoiceNumber"), Value(l, "taxRate"), Value(l, "sumForRateInPeriod"), Value(l, "invoiceSum"), Value(l, "comments"))));

        var infA = Annex(filed.Return, InfA);
        var omission = Assert.Single(infA.Omitted ?? []);
        Assert.Equal([SalesInvoice("SI-1"), SalesCreditMemo("SC-1")], omission.Documents);
        Assert.Equal([("SI-1", 350.00m), ("SC-1", -350.00m)], omission.Rows!.Select(r => (r.DocumentNo, r.Base)));

        var infB = Annex(filed.Return, InfB);
        Assert.Equal(["A-1001", "A-1002"], infB.Rows.Select(r => r.ListedNo));
        Assert.Null(infB.Omitted);

        Assert.Equal((3700.00m, 100.00m, 897.00m, 609.60m), (Box(filed.Return, "1"), Box(filed.Return, "2"), Box(filed.Return, "4"), Box(filed.Return, "5")));
    }

    [Fact]
    public void AP5_simulating_the_filing_gives_what_executing_it_writes_and_replay_rebuilds_the_period()
    {
        // [SCENARIO] AP5.
        var kernel = KmdKernel(NovemberCase());

        var simulated = Filed(Simulate(kernel, File(Kmd, November)));
        var executed = Filed(Run(kernel, File(Kmd, November)));

        Assert.NotNull(Annex(executed.Return, InfA).Omitted);
        Assert.Equal(Json(simulated), Json(executed));

        var replayed = kernel.Replay();
        Assert.Equal(Json(Period(kernel, Kmd, November)), Json(replayed.State<TaxPeriodState>(TaxReturnStreams.Period(Company, Kmd, November))));
        Assert.Equal(StatesJson(kernel), StatesJson(replayed));
    }

    [Fact]
    public void AP6_a_definition_that_lists_pairs_is_unchanged()
    {
        // [SCENARIO] AP6.
        var filed = Filed(Run(CoreKernel(NovemberCase()), File(Test, November)));

        var testA = Annex(filed.Return, TestA);
        Assert.Equal(["SI-2", "SI-3", "SC-1"], testA.Rows.Select(r => r.DocumentNo));
        Assert.Null(testA.Omitted);
    }

    // --- §3 AP27: a late credit memo dated in a filed period ----------------------------------------------------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AP27_a_marked_late_credit_memo_removes_its_invoice_from_the_amended_October(bool marked)
    {
        // [SCENARIO] AP27: KMD October filed with C's SI-1 (3000.00, 15 Oct) and SI-2 (1500.00, 16 Oct); SC-1 credits SI-1,
        // dated 28 Oct, posted 10 Nov.
        var kernel = KmdKernel(
            Sale(CustomerC, Oct(15), Services(1m, 3000.00m)),
            Sale(CustomerC, Oct(16), Services(1m, 1500.00m)));
        Run(kernel, File(Kmd, October));
        Run(kernel, SalesCredit("SI-1", Nov(10), Oct(28)));

        if (marked)
        {
            var mark = Run(kernel, Mark("SC-1"));
            Assert.Contains(
                Json(new TaxReturnAmendmentDue(Kmd, October, SalesCreditMemo("SC-1"))),
                mark.Events.Select(e => Json(e.Event)));
        }

        var amended = OneEvent<TaxReturnAmended>(Run(kernel, Amend(Kmd, October)));

        var box1 = Assert.Single(amended.Difference.Boxes, b => b.Code == "1");
        Assert.Equal(-3000.00m, box1.Change);
        var change = Assert.Single(amended.Difference.Annexes, a => a.Code == InfA);
        var infA = Annex(amended.Return, InfA);
        if (marked)
        {
            Assert.Equal(["SI-1"], change.Removed.Select(r => r.DocumentNo));
            Assert.Empty(change.Added);
            Assert.Equal(["SI-2"], infA.Rows.Select(r => r.DocumentNo));
            Assert.Equal(Json(new[] { new[] { SalesInvoice("SI-1"), SalesCreditMemo("SC-1") } }), Json(OmittedDocuments(infA)));
        }
        else
        {
            Assert.Equal([("SC-1", -3000.00m)], change.Added.Select(r => (r.DocumentNo, r.Base)));
            Assert.Empty(change.Removed);
            Assert.Null(infA.Omitted);
        }
    }

    // --- §4 Across periods and late postings --------------------------------------------------------------------------

    [Fact]
    public async Task AP20_an_invoice_listed_in_October_and_its_marked_credit_memo_in_November_are_both_listed()
    {
        // [SCENARIO] AP20.
        var kernel = KmdKernel(Sale(CustomerC, Oct(28), Services(1m, 3000.00m)));
        var october = Filed(Run(kernel, File(Kmd, October)));
        Run(kernel, SalesCredit("SI-1", Nov(3)));
        var mark = Run(kernel, Mark("SC-1"));
        Run(kernel, Issued(CustomerC, Nov(3), "MA2600040", Services(1m, 3000.00m)));
        Run(kernel, Sale(CustomerC, Nov(5), Services(1m, 1500.00m)));

        Assert.DoesNotContain(mark.Events, e => e.Event is TaxReturnAmendmentDue);
        Assert.Empty(Period(kernel, Kmd, October)!.LateDocuments);
        Assert.Equal(["SI-1"], Annex(october.Return, InfA).Rows.Select(r => r.DocumentNo));

        var octoberNow = Annex((await DetailAsync(kernel, Kmd, October)).Preview.Return, InfA);
        Assert.Equal(["SI-1"], octoberNow.Rows.Select(r => r.DocumentNo));
        Assert.Null(octoberNow.Omitted);

        var november = Annex((await DetailAsync(kernel, Kmd, November)).Preview.Return, InfA);
        Assert.Equal(
            [("SC-1", "SC-1", -3000.00m), ("SI-2", "MA2600040", 3000.00m), ("SI-3", "SI-3", 1500.00m)],
            november.Rows.Select(r => (r.DocumentNo, r.ListedNo, r.Base)));
        Assert.Null(november.Omitted);
    }

    [Fact]
    public async Task AP22_a_late_marked_pair_needs_no_amendment()
    {
        // [SCENARIO] AP22: October filed with C's SI-1 (1000.00); SI-2 dated 27 Oct and its credit memo dated 28 Oct both
        // post on 10 Nov; the credit memo is marked. Neither a box nor an annex row changes.
        var kernel = KmdKernel(Sale(CustomerC, Oct(15), Services(1m, 1000.00m)));
        Run(kernel, File(Kmd, October));
        var invoice = Posted(Run(kernel, SaleDated(CustomerC, Nov(10), Oct(27), Services(1m, 400.00m))));
        var credit = Posted(Run(kernel, SalesCredit(invoice.No, Nov(10), Oct(28))));
        Run(kernel, Mark(credit.No));
        Assert.Equal([invoice, credit], Period(kernel, Kmd, October)!.LateDocuments);

        var preview = (await DetailAsync(kernel, Kmd, October)).Preview;
        Assert.Equal(Json(new[] { new[] { invoice, credit } }), Json(OmittedDocuments(Annex(preview.Return, InfA))));

        var simulated = Simulate(kernel, Amend(Kmd, October));
        var executed = Run(kernel, Amend(Kmd, October));

        var expected = Json(new TaxReturnAmendmentNotNeeded(Kmd, October, [invoice, credit]));
        Assert.Equal(expected, Json(Assert.Single(simulated.Events).Event));
        Assert.Equal(expected, Json(Assert.Single(executed.Events).Event));
        var period = Period(kernel, Kmd, October)!;
        Assert.Equal((1, TaxPeriodStatus.Filed), (period.Filings.Count, period.Status));
        Assert.Empty(period.LateDocuments);
    }

    // --- §5 Purchases: INF B ------------------------------------------------------------------------------------------

    /// <summary>E's invoice E-501 dated 3 Nov, 1 × 1500.00 to 4000 (PI-1).</summary>
    private static PostPurchaseInvoice E501() => Purchase(VendorE, "E-501", Nov(3), Nov(3), Bought(1m, 1500.00m));

    /// <summary>E-501 entered again, to 4100 (PI-2): P26, a credited invoice frees the vendor's number.</summary>
    private static PostPurchaseInvoice E501Again() => Purchase(VendorE, "E-501", Nov(3), Nov(3), Bought(1m, 1500.00m, "4100"));

    [Fact]
    public async Task AP30_a_marked_purchase_pair_is_left_out_of_INF_B()
    {
        // [SCENARIO] AP30.
        var kernel = KmdKernel(E501(), PurchaseCredit("PI-1", Nov(20)), MarkPurchase("PC-1"), E501Again());

        var preview = (await DetailAsync(kernel, Kmd, November)).Preview;
        var filed = Filed(Run(kernel, File(Kmd, November)));

        foreach (var taxReturn in new[] { preview.Return, filed.Return })
        {
            var infB = Annex(taxReturn, InfB);
            var row = Assert.Single(infB.Rows);
            Assert.Equal(
                ("PI-2", "E-501", Nov(3), "10000004", "Väike OÜ", 1860.00m, 360.00m),
                (row.DocumentNo, row.ListedNo, row.DocumentDate, row.PartyRegistrationNumber, row.PartyName, row.DocumentTotal, row.Tax));
            var omission = Assert.Single(infB.Omitted ?? []);
            Assert.Equal(TaxReturnOmissionRules.InternalCorrection, omission.Rule);
            Assert.Equal([PurchaseInvoice("PI-1"), PurchaseCreditMemo("PC-1")], omission.Documents);
            Assert.Equal(
                [("PI-1", 1860.00m, 360.00m), ("PC-1", -1860.00m, -360.00m)],
                omission.Rows!.Select(r => (r.DocumentNo, r.DocumentTotal, r.Tax)));
            Assert.Equal(360.00m, Box(taxReturn, "5"));
        }

        Assert.Equal(["E-501"], PurchaseLines(filed.File.Content).Select(l => Value(l, "invoiceNumber")));
    }

    [Fact]
    public async Task AP30_an_unmarked_purchase_pair_is_listed()
    {
        // [SCENARIO] AP30 (last sentence): nothing is inferred from a missing vendor credit memo number.
        var kernel = KmdKernel(E501(), PurchaseCredit("PI-1", Nov(20)), E501Again());

        var infB = Annex((await DetailAsync(kernel, Kmd, November)).Preview.Return, InfB);

        Assert.Equal(["PC-1", "PI-1", "PI-2"], infB.Rows.Select(r => r.DocumentNo).Order(StringComparer.Ordinal));
        Assert.Null(infB.Omitted);
    }

    [Fact]
    public async Task AP33_a_purchase_invoice_of_October_and_its_marked_credit_memo_of_November_are_listed()
    {
        // [SCENARIO] AP33.
        var kernel = KmdKernel(
            Purchase(VendorE, "E-490", Oct(28), Oct(28), Bought(1m, 1500.00m)),
            PurchaseCredit("PI-1", Nov(3)),
            MarkPurchase("PC-1"),
            Purchase(VendorE, "E-510", Nov(5), Nov(5), Bought(1m, 3000.00m)));

        var infB = Annex((await DetailAsync(kernel, Kmd, November)).Preview.Return, InfB);

        Assert.Equal(["PC-1", "PI-2"], infB.Rows.Select(r => r.DocumentNo).Order(StringComparer.Ordinal));
        Assert.Null(infB.Omitted);
    }

    [Fact]
    public async Task AP34_a_late_purchase_invoice_reported_in_November_pairs_with_its_marked_November_credit_memo()
    {
        // [SCENARIO] AP34: October filed (nil); E-495 dated 25 Oct posts on 10 Nov, so its line is reported on 10 Nov (K27).
        var kernel = KmdKernel();
        Run(kernel, File(Kmd, October));
        Run(kernel, Purchase(VendorE, "E-495", Oct(25), Nov(10), Bought(1m, 1500.00m)));
        Run(kernel, PurchaseCredit("PI-1", Nov(12)));
        Run(kernel, MarkPurchase("PC-1"));
        Run(kernel, Purchase(VendorE, "E-511", Nov(15), Nov(15), Bought(1m, 1500.00m)));

        var infB = Annex((await DetailAsync(kernel, Kmd, November)).Preview.Return, InfB);

        Assert.Equal(["PI-2"], infB.Rows.Select(r => r.DocumentNo));
        Assert.Equal(Json(new[] { new[] { PurchaseInvoice("PI-1"), PurchaseCreditMemo("PC-1") } }), Json(OmittedDocuments(infB)));
    }

    // --- §6 A party is judged after the omission ----------------------------------------------------------------------

    [Fact]
    public async Task AP40_Foxtrot_corrected_by_credit_and_reissue_gets_no_warning_and_only_its_issued_invoices_are_listed()
    {
        // [SCENARIO] AP40: SI-7 and SI-8 to F without numbers, credited by SC-2 and SC-3 on 30 Nov (both marked) after F
        // got its registry code, and posted again as MA2600046 (SI-9) and MA2600047 (SI-10). The "no warning" part holds
        // on main for these givens (as IN42) while real data warned; this stays the specification of the rule.
        var kernel = KmdNovember(
        [
            NewF(),
            .. FNovember(),
            new UpdateCustomer(Id(), CustomerF, RegistrationNumber: Optional.Of("10000005")),
            SalesCredit("SI-7", Nov(30)),
            SalesCredit("SI-8", Nov(30)),
            Mark("SC-2"),
            Mark("SC-3"),
            Issued(CustomerF, Nov(12), "MA2600046", Services(1m, 4774.00m)),
            Issued(CustomerF, Nov(19), "MA2600047", Services(1m, 2604.00m)),
        ]);

        var preview = (await DetailAsync(kernel, Kmd, November)).Preview;

        Assert.Empty(Missing(preview.Warnings));
        var infA = Annex(preview.Return, InfA);
        Assert.Equal(
            [("MA2600046", "10000005", 4774.00m), ("MA2600047", "10000005", 2604.00m)],
            infA.Rows.Where(r => r.PartyName == Foxtrot).Select(r => (r.ListedNo, r.PartyRegistrationNumber, r.DocumentNet)));
        Assert.DoesNotContain(infA.Rows, r => r.DocumentNo is "SI-7" or "SI-8" or "SC-2" or "SC-3");

        // SC-1 of the test data is not marked: SI-1 and SC-1 stay listed.
        Assert.Contains(infA.Rows, r => r.DocumentNo == "SC-1");
        Assert.Equal(
            Json(new[]
            {
                new TaxReturnAnnexOmission(TaxReturnOmissionRules.InternalCorrection, [SalesInvoice("SI-7"), SalesCreditMemo("SC-2")], null),
                new TaxReturnAnnexOmission(TaxReturnOmissionRules.InternalCorrection, [SalesInvoice("SI-8"), SalesCreditMemo("SC-3")], null),
            }),
            Json(infA.Omitted));
        Assert.DoesNotContain(Foxtrot, Json(infA.Omitted));

        Assert.Null(Filed(Run(kernel, File(Kmd, November))).ConfirmedWarnings);
    }

    [Fact]
    public async Task AP41_the_missing_identifier_warning_names_only_the_documents_left_after_the_omission()
    {
        // [SCENARIO] AP41: F without numbers has SI-9 (3 Nov, 1500.00) besides SI-7 and SI-8, which SC-2 and SC-3 credit (marked).
        var kernel = KmdNovember(
        [
            NewF(),
            .. FNovember(),
            Sale(CustomerF, Nov(3), Services(1m, 1500.00m)),
            SalesCredit("SI-7", Nov(30)),
            SalesCredit("SI-8", Nov(30)),
            Mark("SC-2"),
            Mark("SC-3"),
        ]);

        var warning = Assert.Single(Missing((await DetailAsync(kernel, Kmd, November)).Preview.Warnings));

        Assert.Equal(
            ExpectedArgs([("annex", InfA), .. PartyArgs(kernel, "customer", CustomerF), ("amount", "1500.00"), ("threshold", "1000.00"), ("documents", "SI-9"), ("confirmKey", FKey())]),
            ArgsJson(warning));
    }

    // --- §7 Marking after filing --------------------------------------------------------------------------------------

    [Fact]
    public async Task AP50_marking_and_unmarking_a_filed_pair_raise_an_amendment_that_removes_and_adds_the_rows()
    {
        // [SCENARIO] AP50.
        var kernel = KmdKernel(NovemberCase(marked: false));
        var filed = Filed(Run(kernel, File(Kmd, November)));
        Assert.Equal(["SI-2", "MA2600040", "SC-1"], SaleLines(filed.File.Content).Select(l => Value(l, "invoiceNumber")));

        var due = Json(new TaxReturnAmendmentDue(Kmd, November, SalesCreditMemo("SC-1")));
        var mark = Run(kernel, Mark("SC-1"));
        Assert.Contains(due, mark.Events.Select(e => Json(e.Event)));
        Assert.Contains(SalesCreditMemo("SC-1"), Period(kernel, Kmd, November)!.LateDocuments);

        var difference = (await DetailAsync(kernel, Kmd, November)).Preview.Difference;
        Assert.NotNull(difference);
        Assert.Empty(difference.Boxes);
        var change = Assert.Single(difference.Annexes);
        Assert.Equal(InfA, change.Code);
        Assert.Equal([("SC-1", -3000.00m), ("SI-2", 3000.00m)], change.Removed.Select(r => (r.DocumentNo, r.Base)).OrderBy(r => r.DocumentNo, StringComparer.Ordinal));
        Assert.Empty(change.Added);

        var simulated = OneEvent<TaxReturnAmended>(Simulate(kernel, Amend(Kmd, November)));
        var amended = OneEvent<TaxReturnAmended>(Run(kernel, Amend(Kmd, November)));
        Assert.Equal(Json(simulated), Json(amended));
        Assert.Equal(Json(difference), Json(amended.Difference));
        Assert.Equal(["MA2600040"], SaleLines(amended.File.Content).Select(l => Value(l, "invoiceNumber")));
        Assert.NotNull(Annex(amended.Return, InfA).Omitted);

        var unmark = Run(kernel, Unmark("SC-1"));
        Assert.Contains(due, unmark.Events.Select(e => Json(e.Event)));

        var second = OneEvent<TaxReturnAmended>(Run(kernel, Amend(Kmd, November)));
        Assert.Empty(second.Difference.Boxes);
        var back = Assert.Single(second.Difference.Annexes);
        Assert.Equal([("SC-1", -3000.00m), ("SI-2", 3000.00m)], back.Added.Select(r => (r.DocumentNo, r.Base)).OrderBy(r => r.DocumentNo, StringComparer.Ordinal));
        Assert.Empty(back.Removed);
        Assert.Equal(["SI-2", "MA2600040", "SC-1"], SaleLines(second.File.Content).Select(l => Value(l, "invoiceNumber")));
        Assert.Null(Annex(second.Return, InfA).Omitted);
    }

    [Fact]
    public async Task AP51_marking_an_exempt_or_a_natural_persons_pair_in_a_filed_period_raises_no_amendment()
    {
        // [SCENARIO] AP51 (review m3): no line of either pair is covered by INF-A's rules, so the mark changes no annex.
        var kernel = KmdKernel(
            NewP(),
            Sale(CustomerC, Nov(3), Services(1m, 2000.00m, EstonianTaxCategories.Exempt, "Training")),
            SalesCredit("SI-1", Nov(30)),
            Sale(CustomerP, Nov(3), Services(1m, 3000.00m)),
            SalesCredit("SI-2", Nov(30)));
        Run(kernel, File(Kmd, November));

        foreach (var command in new Command[] { Mark("SC-1"), Mark("SC-2"), Unmark("SC-1"), Unmark("SC-2") })
        {
            var result = Run(kernel, command);
            Assert.DoesNotContain(result.Events, e => e.Event is TaxReturnAmendmentDue);
            Assert.Single(result.Events);
            var period = Period(kernel, Kmd, November)!;
            Assert.Empty(period.LateDocuments);
            Assert.Equal(TaxPeriodStatus.Filed, period.Status);
        }

        var difference = (await DetailAsync(kernel, Kmd, November)).Preview.Difference;
        Assert.True(difference is null || (difference.Boxes.Count == 0 && difference.Annexes.Count == 0), Json(difference));
    }
}
