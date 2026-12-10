using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.EInvoicing;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.AnnexInternalPairs.InternalPairsTestData;
using static NewDay.Modules.TaxReturns.Tests.IssuedNumbers.IssuedNumbersTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.AnnexInternalPairs;

/// <summary>
/// docs/specs/annex-internal-pairs.md, invariant "Only marked internal pairs are left out, and they change nothing but
/// the annex rows": every sequence starts with an anchor (a November sale to C, D, F or P, credited by SC-1 on 29 Nov,
/// SC-1 marked), then random sales (C, D, F, P; one or two rates; EUR or USD; some issued elsewhere), credit memos of
/// them (some issued elsewhere), standalone credit memos, marks and unmarks, purchases from V and E and their credit
/// memos (some with the vendor's number), purchase marks and unmarks, and e-invoice sends with and without a recorded
/// failure, dated 25 Oct – 5 Dec. November's PAIRS return is compared with TEST on the same books against an oracle
/// over the event log. Simulate equals execute, refusals change nothing and replay rebuilds the state
/// (<see cref="KernelProperties"/>).
/// </summary>
public sealed class InternalPairsPropertyTests
{
    private static readonly DateOnly First = Oct(25);

    private static readonly decimal[] Amounts = [400.00m, 900.00m, 1500.00m, 3000.00m];

    private static readonly Guid[] Customers = [CustomerC, CustomerD, CustomerF, CustomerP];

    private static readonly Guid[] Vendors = [VendorV, VendorE];

    private static readonly Gen<int> Pool = Gen.Int[0, 999_999];

    private static readonly Gen<int> Day = Gen.Int[0, 41];

    private static int runs;

    private static int omitting;

    private static int withPendingAutoSend;

    private static Event[] EventsOf(InMemoryKernel kernel) => [.. kernel.Log.Select(e => e.Event)];

    /// <summary>A number from a large pool: repeats are rare, and a repeat is a refusal the kernel checks too.</summary>
    private static string Unique(string prefix, int n) => prefix + n.ToString("000000", System.Globalization.CultureInfo.InvariantCulture);

    private static string No(string prefix, int n) => FormattableString.Invariant($"{prefix}-{n}");

    private static SalesLine[] Lines(int amount, bool twoRates) =>
        twoRates
            ? [Services(1m, Amounts[amount], EstonianTaxCategories.Standard), Services(1m, 100.00m, EstonianTaxCategories.Reduced9, "Books")]
            : [Services(1m, Amounts[amount], EstonianTaxCategories.Standard)];

    private static readonly Gen<Command[]> Anchor =
        Gen.Select(Gen.Int[0, Customers.Length - 1], Gen.Int[1, 28], Gen.Int[0, Amounts.Length - 1], Gen.Bool, (c, d, a, two) => new Command[]
        {
            Sale(Customers[c], Nov(d), Lines(a, two)),
            SalesCredit("SI-1", Nov(29)),
            Mark("SC-1"),
        });

    private static readonly Gen<Command> SaleGen =
        Gen.Select(Gen.Int[0, Customers.Length - 1], Day, Gen.Int[0, Amounts.Length - 1], Gen.Int[0, 3], Gen.Int[0, 3], Gen.Bool, Pool, (c, d, a, issued, usd, two, n) =>
            (Command)(Sale(Customers[c], First.AddDays(d), Lines(a, two)) with
            {
                IssuedNo = issued == 0 ? Unique("MA", n) : null,
                Currency = usd == 0 ? "USD" : null,
            }));

    private static readonly Gen<Command> SalesCreditGen =
        Gen.Select(Gen.Int[1, 6], Day, Gen.Int[0, 3], Pool, (no, d, issued, n) =>
            (Command)(SalesCredit(No("SI", no), First.AddDays(d)) with { IssuedNo = issued == 0 ? Unique("MC", n) : null }));

    private static readonly Gen<Command> StandaloneGen =
        Gen.Select(Gen.Int[0, Customers.Length - 1], Day, Gen.Int[1, 6], Gen.Int[0, Amounts.Length - 1], (c, d, no, a) =>
            (Command)new PostStandaloneSalesCreditMemo(Id(), Customers[c], First.AddDays(d), No("SI", no), [Services(1m, Amounts[a], EstonianTaxCategories.Standard)]));

    private static readonly Gen<Command> MarkGen = Gen.Int[1, 6].Select(no => (Command)Mark(No("SC", no)));

    private static readonly Gen<Command> UnmarkGen = Gen.Int[1, 6].Select(no => (Command)Unmark(No("SC", no)));

    private static readonly Gen<Command> PurchaseGen =
        Gen.Select(Gen.Int[0, Vendors.Length - 1], Day, Gen.Int[0, Amounts.Length - 1], Pool, (v, d, a, n) =>
            (Command)Purchase(Vendors[v], Unique("X-", n), First.AddDays(d), First.AddDays(d), Bought(1m, Amounts[a])));

    private static readonly Gen<Command> PurchaseCreditGen =
        Gen.Select(Gen.Int[1, 5], Day, Gen.Int[0, 2], Pool, (no, d, numbered, n) =>
            (Command)PurchaseCredit(No("PI", no), First.AddDays(d), vendorCreditMemoNo: numbered == 0 ? Unique("KR-", n) : null));

    private static readonly Gen<Command> MarkPurchaseGen = Gen.Int[1, 5].Select(no => (Command)MarkPurchase(No("PC", no)));

    private static readonly Gen<Command> UnmarkPurchaseGen = Gen.Int[1, 5].Select(no => (Command)UnmarkPurchase(No("PC", no)));

    private static readonly Gen<Command> SendGen =
        Gen.Select(Gen.Bool, Gen.Int[1, 5], Gen.Bool, (invoice, no, reason) =>
            (Command)new SendEInvoice(
                Id(),
                invoice ? EInvoiceDocumentTypes.SalesInvoice : EInvoiceDocumentTypes.SalesCreditMemo,
                No(invoice ? "SI" : "SC", no),
                reason ? "Again." : null));

    private static readonly Gen<Command> FailGen =
        Gen.Select(Gen.Bool, Gen.Int[1, 5], Gen.Int[1, 2], (invoice, no, attempt) =>
            (Command)new RecordEInvoiceSendFailure(
                Id(),
                invoice ? EInvoiceDocumentTypes.SalesInvoice : EInvoiceDocumentTypes.SalesCreditMemo,
                No(invoice ? "SI" : "SC", no),
                attempt,
                EInvoiceErrors.ChannelRejected,
                "No."));

    /// <summary>Automatic sending switched on or off: postings in between carry the marker (review M1: it does not block a mark).</summary>
    private static readonly Gen<Command> AutoSendGen = Gen.Bool.Select(on => (Command)EInvoicingSetUp(autoSend: on));

    private static readonly Gen<Command> Commands = Gen.Frequency(
        (1, AutoSendGen),
        (5, SaleGen),
        (4, SalesCreditGen),
        (1, StandaloneGen),
        (3, MarkGen),
        (1, UnmarkGen),
        (3, PurchaseGen),
        (3, PurchaseCreditGen),
        (2, MarkPurchaseGen),
        (1, UnmarkPurchaseGen),
        (2, SendGen),
        (1, FailGen));

    private static readonly Gen<Command[][]> Sequences =
        from anchor in Anchor
        from rest in KernelProperties.Sequences(Commands, maxLength: 16, maxPlanSize: 1)
        select (Command[][])[.. anchor.Select(c => new[] { c }), .. rest];

    [Fact]
    public void Only_marked_full_credit_pairs_of_one_period_are_left_out_and_nothing_else_changes()
    {
        runs = 0;
        omitting = 0;
        withPendingAutoSend = 0;

        KernelProperties.CheckSequences(
            () => CoreIssuingKernel(
                EInvoicingSetUp(autoSend: true),
                NewF(),
                new CreateCurrency(Id(), "USD", "US dollar", 2),
                new SetExchangeRate(Id(), "USD", Oct(1), 0.92m),
                new SetExchangeRate(Id(), "USD", Nov(20), 0.95m)),
            Sequences,
            Invariants,
            iterations: 80);

        // [INVARIANT] Omissions happen: at least a third of the runs reach a marked same-period pair.
        Assert.True(omitting * 3 >= runs, $"Only {omitting} of {runs} runs left a pair out.");

        // Review M1: some runs omit a pair whose document carries a pending automatic-send marker.
        Assert.True(withPendingAutoSend > 0, "No run omitted a pair with a pending automatic send.");
    }

    private static void Invariants(InMemoryKernel kernel)
    {
        var pairsReturn = Live(kernel, PairsReturnModule.Code, November);
        var testReturn = Live(kernel, Test, November);
        var expected = ExpectedPairs(kernel);
        runs++;
        if (expected.Count > 0)
        {
            omitting++;
        }

        // [INVARIANT] Boxes and sources equal; rows are TEST's minus exactly the oracle's pairs; omitted names exactly those
        // pairs, with TEST's rows where TEST lists the partner and null where it does not.
        AssertOmits(pairsReturn, testReturn, [.. expected]);

        var received = ReceivedDocuments(kernel);
        foreach (var omission in new[] { PairsReturnModule.SalesAnnex, PairsReturnModule.PurchasesAnnex }.SelectMany(a => Annex(pairsReturn, a).Omitted ?? []))
        {
            // [INVARIANT] The omitted rows sum to zero per party (base, tax, document net and total).
            foreach (var party in (omission.Rows ?? []).GroupBy(r => (r.PartyRegistrationNumber, r.PartyName)))
            {
                Assert.Equal(
                    (0.00m, 0.00m, 0.00m, 0.00m),
                    (party.Sum(r => r.Base), party.Sum(r => r.Tax), party.Sum(r => r.DocumentNet), party.Sum(r => r.DocumentTotal)));
            }

            // [INVARIANT] No omitted document has an issued number, an e-invoice sent or in progress, or a vendor number.
            Assert.All(omission.Documents, d => Assert.DoesNotContain(d, received));
        }

        if (EventsOf(kernel).OfType<EInvoiceAutoSendRequested>().Any(a => expected.Any(p => p.Invoice.No == a.DocumentNo || p.CreditMemo.No == a.DocumentNo)))
        {
            withPendingAutoSend++;
        }

        // [INVARIANT] No standalone credit memo is ever marked.
        var events = kernel.Log.Select(e => e.Event).ToArray();
        var standalone = events.OfType<SalesCreditMemoPosted>().Where(m => m.InvoiceNo is null).Select(m => m.No).ToHashSet();
        Assert.DoesNotContain(events.OfType<SalesInternalCorrectionMarked>(), m => standalone.Contains(m.CreditMemoNo));
        var standalonePurchase = events.OfType<PurchaseCreditMemoPosted>().Where(m => m.InvoiceNo is null).Select(m => m.No).ToHashSet();
        Assert.DoesNotContain(events.OfType<PurchaseInternalCorrectionMarked>(), m => standalonePurchase.Contains(m.CreditMemoNo));

        // [INVARIANT] Replay gives the same returns.
        var replayed = kernel.Replay();
        Assert.Equal(Json(pairsReturn), Json(Live(replayed, PairsReturnModule.Code, November)));
    }

    /// <summary>
    /// The oracle (decision 6), from the event log: a credit memo of an invoice (not standalone) whose latest mark event is
    /// a mark, and whose tax lines and whose invoice's tax lines all fall in November.
    /// </summary>
    private static HashSet<(TaxDocumentRef Invoice, TaxDocumentRef CreditMemo)> ExpectedPairs(InMemoryKernel kernel)
    {
        var events = kernel.Log.Select(e => e.Event).ToArray();
        static bool InNovember(IEnumerable<DateOnly> dates) => dates.All(d => d.Year == 2026 && d.Month == 11);

        var salesMarked = new Dictionary<string, bool>();
        var purchaseMarked = new Dictionary<string, bool>();
        foreach (var e in events)
        {
            switch (e)
            {
                case SalesInternalCorrectionMarked m: salesMarked[m.CreditMemoNo] = true; break;
                case SalesInternalCorrectionUnmarked u: salesMarked[u.CreditMemoNo] = false; break;
                case PurchaseInternalCorrectionMarked m: purchaseMarked[m.CreditMemoNo] = true; break;
                case PurchaseInternalCorrectionUnmarked u: purchaseMarked[u.CreditMemoNo] = false; break;
            }
        }

        var salesInvoices = events.OfType<SalesInvoicePosted>().ToDictionary(i => i.No);
        var purchaseInvoices = events.OfType<PurchaseInvoicePosted>().ToDictionary(i => i.No);
        var pairs = new HashSet<(TaxDocumentRef, TaxDocumentRef)>();

        foreach (var m in events.OfType<SalesCreditMemoPosted>().Where(m => m.InvoiceNo is not null && salesMarked.GetValueOrDefault(m.No)))
        {
            var i = salesInvoices[m.InvoiceNo!];
            if (InNovember(i.TaxLines.Select(t => t.TaxDate).Concat(m.TaxLines.Select(t => t.TaxDate))))
            {
                pairs.Add((SalesInvoice(i.No), SalesCreditMemo(m.No)));
            }
        }

        foreach (var m in events.OfType<PurchaseCreditMemoPosted>().Where(m => m.InvoiceNo is not null && purchaseMarked.GetValueOrDefault(m.No)))
        {
            var i = purchaseInvoices[m.InvoiceNo!];
            if (InNovember(i.TaxLines.Select(t => t.TaxDate).Concat(m.TaxLines.Select(t => t.TaxDate))))
            {
                pairs.Add((PurchaseInvoice(i.No), PurchaseCreditMemo(m.No)));
            }
        }

        return pairs;
    }

    /// <summary>
    /// The documents New Day's records prove the party received (decisions 3–5), from the event log: sales documents with
    /// an issued number or an e-invoice attempt that was sent or has not ended; purchase credit memos with the vendor's
    /// credit memo number.
    /// </summary>
    private static HashSet<TaxDocumentRef> ReceivedDocuments(InMemoryKernel kernel)
    {
        var events = kernel.Log.Select(e => e.Event).ToArray();
        var received = new HashSet<TaxDocumentRef>();
        received.UnionWith(events.OfType<SalesInvoicePosted>().Where(i => i.IssuedNo is not null).Select(i => SalesInvoice(i.No)));
        received.UnionWith(events.OfType<SalesCreditMemoPosted>().Where(m => m.IssuedNo is not null).Select(m => SalesCreditMemo(m.No)));
        received.UnionWith(events.OfType<PurchaseCreditMemoPosted>().Where(m => !string.IsNullOrWhiteSpace(m.VendorCreditMemoNo)).Select(m => PurchaseCreditMemo(m.No)));

        static TaxDocumentRef Ref(string type, string no) =>
            type == EInvoiceDocumentTypes.SalesInvoice ? SalesInvoice(no) : SalesCreditMemo(no);

        foreach (var attempt in events.OfType<EInvoiceSendRequested>())
        {
            var failed = events.OfType<EInvoiceSendFailed>().Any(f => f.DocumentType == attempt.DocumentType && f.DocumentNo == attempt.DocumentNo && f.Attempt == attempt.Attempt);
            if (!failed)
            {
                received.Add(Ref(attempt.DocumentType, attempt.DocumentNo));
            }
        }

        return received;
    }
}
