using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Documents;
using NewDay.Modules.EInvoicing;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.AnnexInternalPairs.InternalPairsTestData;
using static NewDay.Modules.TaxReturns.Tests.IssuedNumbers.IssuedNumbersTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.AnnexInternalPairs;

/// <summary>
/// docs/specs/annex-internal-pairs.md §1 (#435): <c>sales.mark-internal-correction</c> and
/// <c>purchase.mark-internal-correction</c> and their unmark twins. A mark is an annotation on the credit memo's stream,
/// versioned, posting nothing; it is refused where New Day's own records prove the party received a document (an issued
/// number, an e-invoice) and for a standalone credit memo. Givens: the November case (SI-1 to D, SI-2 to C, SC-1 credits
/// SI-2, SI-3 to C issued as MA2600040) unless a test says otherwise.
/// </summary>
public sealed class MarkingTests
{
    private const string NotIssued = "internal-correction-not-issued";

    private const string NotEInvoiced = "internal-correction-not-e-invoiced";

    private const string OfInvoice = "internal-correction-of-invoice";

    /// <summary>The November case with SI-2 and SC-1 as given (default: as in the spec), nothing marked.</summary>
    private static Command[] Case(PostSalesInvoice? si2 = null, Command? sc1 = null) =>
    [
        Sale(CustomerD, Nov(2), Services(1m, 900.00m)),
        si2 ?? Sale(CustomerC, Nov(3), Services(1m, 3000.00m)),
        sc1 ?? SalesCredit("SI-2", Nov(30)),
        Issued(CustomerC, Nov(3), "MA2600040", Services(1m, 3000.00m)),
    ];

    private static TaxReturnAnnex InfAOf(InMemoryKernel kernel) => Annex(Live(kernel, Kmd, November), InfA);

    private static void AssertPairOmitted(InMemoryKernel kernel)
    {
        var infA = InfAOf(kernel);
        Assert.Equal(["MA2600040"], infA.Rows.Select(r => r.ListedNo));
        Assert.Equal(Json(new[] { new[] { SalesInvoice("SI-2"), SalesCreditMemo("SC-1") } }), Json(OmittedDocuments(infA)));
    }

    private static void AssertPairListed(InMemoryKernel kernel)
    {
        var infA = InfAOf(kernel);
        Assert.Equal(["SI-2", "MA2600040", "SC-1"], infA.Rows.Select(r => r.ListedNo));
        Assert.Null(infA.Omitted);
    }

    private static T OneIn<T>(ExecutionResult result, StreamId stream)
        where T : Event
    {
        var emitted = Assert.Single(result.Events);
        Assert.Equal(stream, emitted.Stream);
        return Assert.IsType<T>(emitted.Event);
    }

    /// <summary>A rendered PDF of a posted document (the documents module's worker command, run directly).</summary>
    private static RecordDocumentRendering Rendered(string documentNo, string documentType) => new(
        Id(),
        documentType,
        documentNo,
        new TemplateRef(TemplateSource.System, documentType == DocumentTypes.SalesInvoice ? EstonianDocumentTemplates.SalesInvoiceEt : EstonianDocumentTemplates.SalesCreditMemoEt, 1, DocumentLanguages.Et),
        DocumentContract.Version,
        "fake 1.0",
        new string('a', 64),
        12_345,
        new DateTimeOffset(2026, 11, 30, 14, 0, 0, TimeSpan.Zero),
        new string('b', 64));

    [Fact]
    public void AP7_a_mark_is_a_versioned_annotation_on_the_credit_memo_and_repeating_it_writes_nothing()
    {
        // [SCENARIO] AP7.
        var kernel = KmdKernel(NovemberCase(marked: false));
        var stream = SalesStreams.CreditMemo(Company, "SC-1");
        var journal = kernel.Journal.Count;

        var simulated = Simulate(kernel, Mark("SC-1"));
        var marked = Run(kernel, Mark("SC-1"));
        Assert.Equal(Json(new SalesInternalCorrectionMarked("SC-1", "SI-2", 1)), Json(OneIn<SalesInternalCorrectionMarked>(marked, stream)));
        Assert.Equal(Json(simulated.Events), Json(marked.Events));

        var log = kernel.Log.Count;
        var again = Try(kernel, Mark("SC-1"));
        Assert.Empty(again.Errors);
        Assert.Empty(again.Events);
        Assert.Equal(log, kernel.Log.Count);

        var unmarked = Run(kernel, Unmark("SC-1"));
        Assert.Equal(Json(new SalesInternalCorrectionUnmarked("SC-1", "SI-2", 2)), Json(OneIn<SalesInternalCorrectionUnmarked>(unmarked, stream)));

        log = kernel.Log.Count;
        var unmarkAgain = Try(kernel, Unmark("SC-1"));
        Assert.Empty(unmarkAgain.Errors);
        Assert.Empty(unmarkAgain.Events);
        Assert.Equal(log, kernel.Log.Count);

        var remarked = Run(kernel, Mark("SC-1"));
        Assert.Equal(Json(new SalesInternalCorrectionMarked("SC-1", "SI-2", 3)), Json(OneIn<SalesInternalCorrectionMarked>(remarked, stream)));

        // An annotation posts nothing and draws no number: the next invoice and credit memo are SI-4 and SC-2.
        Assert.Equal(journal, kernel.Journal.Count);
        Assert.Equal(SalesInvoice("SI-4"), Posted(Run(kernel, Sale(CustomerC, Nov(10), Services(1m, 100.00m)))));
        Assert.Equal(SalesCreditMemo("SC-2"), Posted(Run(kernel, SalesCredit("SI-4", Nov(10)))));
    }

    [Fact]
    public void AP8_a_document_of_a_marked_pair_is_not_e_invoiced_until_it_is_unmarked()
    {
        // [SCENARIO] AP8: section 3's givens (SI-1 credited by SC-1, marked), e-invoicing set up without automatic sending.
        var kernel = CoreIssuingKernel(
            EInvoicingSetUp(autoSend: false),
            Sale(CustomerC, Nov(3), Services(1m, 3000.00m, EstonianTaxCategories.Standard)),
            Sale(CustomerC, Nov(5), Services(1m, 1500.00m, EstonianTaxCategories.Standard)),
            SalesCredit("SI-1", Nov(30)),
            Mark("SC-1"));

        AssertRefused(kernel, new SendEInvoice(Id(), EInvoiceDocumentTypes.SalesInvoice, "SI-1"), EInvoiceErrors.InternalCorrectionMarked, "documentNo", ("documentNo", "SI-1"), ("creditMemoNo", "SC-1"));
        AssertRefused(kernel, new SendEInvoice(Id(), EInvoiceDocumentTypes.SalesCreditMemo, "SC-1"), EInvoiceErrors.InternalCorrectionMarked, "documentNo", ("documentNo", "SC-1"), ("creditMemoNo", "SC-1"));

        Run(kernel, Unmark("SC-1"));
        var sent = Run(kernel, new SendEInvoice(Id(), EInvoiceDocumentTypes.SalesCreditMemo, "SC-1"));
        Assert.Contains(sent.Events, e => e.Event is EInvoiceSendRequested { DocumentNo: "SC-1" });
    }

    [Fact]
    public void AP9_marking_a_credit_memo_that_does_not_exist_is_refused()
    {
        // [SCENARIO] AP9.
        var kernel = KmdKernel(NovemberCase(marked: false));

        AssertRefused(kernel, Mark("SC-9"), SalesErrors.CreditMemoNotFound, "creditMemoNo");
    }

    [Fact]
    public void AP10_an_invoice_with_an_issued_number_cannot_be_marked()
    {
        // [SCENARIO] AP10.
        var kernel = KmdKernel(Case(si2: Issued(CustomerC, Nov(3), "MA2600039", Services(1m, 3000.00m))));

        var error = AssertRefused(kernel, Mark("SC-1"), SalesErrors.InternalCorrectionIssuedElsewhere, "creditMemoNo", ("document", "SI-2"), ("issuedNo", "MA2600039"));

        Assert.Equal(NotIssued, error.Rule);
        var infA = InfAOf(kernel);
        Assert.Equal(["MA2600039", "MA2600040", "SC-1"], infA.Rows.Select(r => r.ListedNo));
        Assert.Null(infA.Omitted);
    }

    [Fact]
    public void AP11_a_credit_memo_with_an_issued_number_cannot_be_marked()
    {
        // [SCENARIO] AP11.
        var kernel = KmdKernel(Case(sc1: SalesCredit("SI-2", Nov(30)) with { IssuedNo = "MA2600050" }));

        var error = AssertRefused(kernel, Mark("SC-1"), SalesErrors.InternalCorrectionIssuedElsewhere, "creditMemoNo", ("document", "SC-1"), ("issuedNo", "MA2600050"));

        Assert.Equal(NotIssued, error.Rule);
        Assert.Null(InfAOf(kernel).Omitted);
    }

    [Fact]
    public void AP12_a_pending_automatic_send_does_not_block_the_mark_and_the_later_automatic_send_is_refused()
    {
        // [SCENARIO] AP12 (review M1): automatic sending on when SI-2 posts, off when SC-1 posts; the worker has not sent
        // SI-2 yet (a buyer who is not a receiver leaves the marker pending for ever).
        var kernel = IssuingKernel(
            IssuingModules(),
            Sale(CustomerD, Nov(2), Services(1m, 900.00m)),
            EInvoicingSetUp(autoSend: true),
            Sale(CustomerC, Nov(3), Services(1m, 3000.00m)),
            EInvoicingSetUp(autoSend: false),
            SalesCredit("SI-2", Nov(30)),
            Issued(CustomerC, Nov(3), "MA2600040", Services(1m, 3000.00m)));
        Assert.Contains(kernel.Log, e => e.Event is EInvoiceAutoSendRequested { DocumentNo: "SI-2" });
        Assert.DoesNotContain(kernel.Log, e => e.Event is EInvoiceAutoSendRequested { DocumentNo: "SC-1" });

        var simulated = Simulate(kernel, Mark("SC-1"));
        var marked = Run(kernel, Mark("SC-1"));
        Assert.Equal(Json(new SalesInternalCorrectionMarked("SC-1", "SI-2", 1)), Json(Assert.Single(marked.Events, e => e.Event is SalesInternalCorrectionMarked).Event));
        Assert.Equal(Json(simulated.Events), Json(marked.Events));
        AssertPairOmitted(kernel);

        // The worker's automatic send of SI-2: e-invoice.send with the id derived from the posting, as the worker's actor.
        var posting = Assert.Single(kernel.Log, e => e.Event is SalesInvoicePosted { No: "SI-2" });
        var worker = TestContexts.Default with { Actor = EInvoiceOutboundWorker.Actor, Provenance = null };
        var autoSend = new SendEInvoice(EInvoiceOutboundWorker.AutoSendCommandId(TestContexts.Default.Tenant, posting), EInvoiceDocumentTypes.SalesInvoice, "SI-2");
        var log = kernel.Log.Count;
        var refused = Try(kernel, autoSend, worker);

        var error = Assert.Single(refused.Errors);
        Assert.Equal((EInvoiceErrors.InternalCorrectionMarked, "documentNo"), (error.Code, error.Field));
        Assert.Equal(("SI-2", "SC-1"), (error.Args?.GetValueOrDefault("documentNo"), error.Args?.GetValueOrDefault("creditMemoNo")));
        Assert.Equal(log, kernel.Log.Count);
        Assert.DoesNotContain(kernel.Log, e => e.Event is EInvoiceSendRequested);
        AssertPairOmitted(kernel);
    }

    [Fact]
    public void AP13_an_e_invoice_in_progress_or_sent_blocks_the_mark_a_failed_one_does_not()
    {
        // [SCENARIO] AP13.
        const string Sc = EInvoiceDocumentTypes.SalesCreditMemo;
        var kernel = IssuingKernel(IssuingModules(), [EInvoicingSetUp(autoSend: false), .. NovemberCase(marked: false)]);

        Run(kernel, new SendEInvoice(Id(), Sc, "SC-1"));
        var inProgress = AssertRefused(kernel, Mark("SC-1"), EInvoiceErrors.InternalCorrectionEInvoiced, "creditMemoNo", ("document", "SC-1"));
        Assert.Equal(NotEInvoiced, inProgress.Rule);

        Run(kernel, new RecordEInvoiceSendFailure(Id(), Sc, "SC-1", 1, EInvoiceErrors.ChannelRejected, "No."));
        Assert.Contains(Run(kernel, Mark("SC-1")).Events, e => e.Event is SalesInternalCorrectionMarked);
        AssertPairOmitted(kernel);

        Run(kernel, Unmark("SC-1"));
        Run(kernel, new SendEInvoice(Id(), Sc, "SC-1", "Again, the operator was down."));
        Run(kernel, new RecordEInvoiceSent(Id(), Sc, "SC-1", 2, new string('b', 64), 10, "SC-1.xml", "msg-2"));

        AssertRefused(kernel, Mark("SC-1"), EInvoiceErrors.InternalCorrectionEInvoiced, "creditMemoNo", ("document", "SC-1"));
        AssertPairListed(kernel);
    }

    [Fact]
    public void AP14_an_email_from_New_Day_does_not_block_the_mark()
    {
        // [SCENARIO] AP14 (decision 3: email is not checked; the person asserts it).
        var kernel = IssuingKernel(IssuingModules(), [.. NovemberCase(marked: false), Rendered("SI-2", DocumentTypes.SalesInvoice)]);
        var email = new SendDocumentEmail(Id(), DocumentTypes.SalesInvoice, "SI-2", "arved@acme.ee");
        Run(kernel, email);
        Run(kernel, new RecordEmailSent(Id(), email.CommandId, "smtp"));

        Assert.Contains(Run(kernel, Mark("SC-1")).Events, e => e.Event is SalesInternalCorrectionMarked);

        AssertPairOmitted(kernel);
    }

    [Fact]
    public void AP15_nothing_is_inferred_an_unmarked_pair_never_sent_is_listed()
    {
        // [SCENARIO] AP15.
        var kernel = IssuingKernel(
            IssuingModules(),
            [.. NovemberCase(marked: false), Rendered("SI-2", DocumentTypes.SalesInvoice), Rendered("SC-1", DocumentTypes.SalesCreditMemo)]);
        Assert.Contains(kernel.Log, e => e.Event is DocumentIssued { DocumentNo: "SI-2" });
        Assert.Contains(kernel.Log, e => e.Event is DocumentIssued { DocumentNo: "SC-1" });

        AssertPairListed(kernel);
    }

    [Theory]
    [InlineData(1000.00)]
    [InlineData(3000.00)]
    public void AP16_a_standalone_credit_memo_cannot_be_marked_partial_or_not(decimal amount)
    {
        // [SCENARIO] AP16: instead of SC-1, a standalone credit memo to C naming SI-2.
        var kernel = PairsKernel(Case(sc1: new PostStandaloneSalesCreditMemo(Id(), CustomerC, Nov(20), "SI-2", [Services(1m, amount)])));

        var error = AssertRefused(kernel, Mark("SC-1"), SalesErrors.InternalCorrectionStandalone, "creditMemoNo", ("no", "SC-1"));

        Assert.Equal(OfInvoice, error.Rule);
        AssertListsAll(Live(kernel, PairsReturnModule.Code, November), Live(kernel, Test, November));
        Assert.Contains(Annex(Live(kernel, PairsReturnModule.Code, November), PairsReturnModule.SalesAnnex).Rows, r => r.DocumentNo == "SC-1" && r.Base == -amount);
    }

    [Fact]
    public void AP17_a_standalone_credit_memo_and_its_reversal_stay_listed_and_cannot_be_marked()
    {
        // [SCENARIO] AP17 (decision 10).
        var kernel = PairsKernel(
        [
            .. Case(sc1: new PostStandaloneSalesCreditMemo(Id(), CustomerC, Nov(20), "OLD-1", [Services(1m, 1500.00m)])),
            new ReverseSalesCreditMemo(Id(), "SC-1", Nov(25)),
        ]);

        AssertListsAll(Live(kernel, PairsReturnModule.Code, November), Live(kernel, Test, November));
        Assert.Contains(Annex(Live(kernel, PairsReturnModule.Code, November), PairsReturnModule.SalesAnnex).Rows, r => r.DocumentNo == "SC-1");

        AssertRefused(kernel, Mark("SC-1"), SalesErrors.InternalCorrectionStandalone, "creditMemoNo", ("no", "SC-1"));
    }

    [Fact]
    public void AP18_without_a_credit_memo_nothing_is_left_out()
    {
        // [SCENARIO] AP18.
        var kernel = PairsKernel(
            Sale(CustomerD, Nov(2), Services(1m, 900.00m)),
            Sale(CustomerC, Nov(3), Services(1m, 3000.00m)),
            Issued(CustomerC, Nov(3), "MA2600040", Services(1m, 3000.00m)));

        AssertListsAll(Live(kernel, PairsReturnModule.Code, November), Live(kernel, Test, November));
        Assert.Equal(2, Annex(Live(kernel, PairsReturnModule.Code, November), PairsReturnModule.SalesAnnex).Rows.Count(r => r.PartyName == "Acme OÜ"));
    }

    [Fact]
    public void AP19_unmarking_brings_the_rows_back()
    {
        // [SCENARIO] AP19.
        var kernel = KmdKernel(NovemberCase());
        AssertPairOmitted(kernel);

        Run(kernel, Unmark("SC-1"));

        AssertPairListed(kernel);
    }

    // --- Purchases ----------------------------------------------------------------------------------------------------

    /// <summary>E's invoice E-501 dated 3 Nov, 1 × 1500.00 to 4000 (PI-1).</summary>
    private static PostPurchaseInvoice E501() => Purchase(VendorE, "E-501", Nov(3), Nov(3), Bought(1m, 1500.00m));

    /// <summary>E-501 entered again, to 4100 (PI-2): P26, a credited invoice frees the vendor's number.</summary>
    private static PostPurchaseInvoice E501Again() => Purchase(VendorE, "E-501", Nov(3), Nov(3), Bought(1m, 1500.00m, "4100"));

    [Fact]
    public void AP36_a_purchase_credit_memo_without_the_vendors_number_is_marked_and_unmarked()
    {
        // [SCENARIO] AP36.
        var kernel = KmdKernel(E501(), PurchaseCredit("PI-1", Nov(20)));
        var stream = PurchaseStreams.CreditMemo(Company, "PC-1");
        var journal = kernel.Journal.Count;

        var simulated = Simulate(kernel, MarkPurchase("PC-1"));
        var marked = Run(kernel, MarkPurchase("PC-1"));
        Assert.Equal(Json(new PurchaseInternalCorrectionMarked("PC-1", "PI-1", 1)), Json(OneIn<PurchaseInternalCorrectionMarked>(marked, stream)));
        Assert.Equal(Json(simulated.Events), Json(marked.Events));

        var unmarked = Run(kernel, UnmarkPurchase("PC-1"));
        Assert.Equal(Json(new PurchaseInternalCorrectionUnmarked("PC-1", "PI-1", 2)), Json(OneIn<PurchaseInternalCorrectionUnmarked>(unmarked, stream)));
        Assert.Equal(journal, kernel.Journal.Count);
    }

    [Fact]
    public void AP31_a_purchase_credit_memo_with_the_vendors_number_cannot_be_marked()
    {
        // [SCENARIO] AP31.
        var kernel = KmdKernel(E501(), PurchaseCredit("PI-1", Nov(20), vendorCreditMemoNo: "KR-9"), E501Again());

        AssertRefused(kernel, MarkPurchase("PC-1"), PurchaseErrors.InternalCorrectionVendorCreditMemo, "creditMemoNo", ("no", "PC-1"), ("vendorCreditMemoNo", "KR-9"));

        var infB = Annex(Live(kernel, Kmd, November), InfB);
        Assert.Equal(["PC-1", "PI-1", "PI-2"], infB.Rows.Select(r => r.DocumentNo).Order(StringComparer.Ordinal));
        Assert.Null(infB.Omitted);
    }

    [Fact]
    public void AP32_a_standalone_purchase_credit_memo_or_a_missing_one_cannot_be_marked()
    {
        // [SCENARIO] AP32: the vendor's credit note KR-10 for E-501, entered as a standalone credit memo (PC-1).
        var kernel = KmdKernel(
            E501(),
            new PostStandalonePurchaseCreditMemo(Id(), VendorE, "KR-10", Nov(20), Nov(20), [Bought(1m, 1500.00m)], "E-501"));

        var error = AssertRefused(kernel, MarkPurchase("PC-1"), PurchaseErrors.InternalCorrectionStandalone, "creditMemoNo", ("no", "PC-1"));
        Assert.Equal(OfInvoice, error.Rule);

        AssertRefused(kernel, MarkPurchase("PC-9"), PurchaseErrors.CreditMemoNotFound, "creditMemoNo");
    }
}
