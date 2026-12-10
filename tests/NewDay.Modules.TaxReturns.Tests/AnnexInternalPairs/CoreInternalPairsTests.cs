using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.AnnexInternalPairs.InternalPairsTestData;
using static NewDay.Modules.TaxReturns.Tests.IssuedNumbers.IssuedNumbersTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.AnnexInternalPairs;

/// <summary>
/// docs/specs/annex-internal-pairs.md §3 (#435), on the core definitions only: PAIRS (annexes that leave marked pairs
/// out) against TEST (annexes that list them) on the same books. Givens unless a test says otherwise: C's SI-1 dated
/// 3 Nov (1 × 3000.00 STANDARD), SI-2 dated 5 Nov (1 × 1500.00, so C stays listed), SC-1 crediting SI-1 on 30 Nov, marked.
/// "Listed" is <see cref="InternalPairsTestData.AssertListsAll"/>; "omitted" is <see cref="InternalPairsTestData.AssertOmits"/>.
/// </summary>
public sealed class CoreInternalPairsTests
{
    private static readonly (TaxDocumentRef, TaxDocumentRef) Si1Sc1 = (SalesInvoice("SI-1"), SalesCreditMemo("SC-1"));

    private static PostSalesInvoice Si1(params SalesLine[] lines) =>
        Sale(CustomerC, Nov(3), lines.Length == 0 ? [Services(1m, 3000.00m, EstonianTaxCategories.Standard)] : lines);

    private static PostSalesInvoice Si2() => Sale(CustomerC, Nov(5), Services(1m, 1500.00m, EstonianTaxCategories.Standard));

    private static TaxReturn PairsOf(InMemoryKernel kernel, DateOnly start) => Live(kernel, PairsReturnModule.Code, start);

    private static TaxReturn TestOf(InMemoryKernel kernel, DateOnly start) => Live(kernel, Test, start);

    [Fact]
    public void AP28_a_marked_pair_is_omitted_and_nothing_else_changes()
    {
        // [SCENARIO] AP28: the rule itself, without any localization.
        var kernel = PairsKernel(Si1(), Si2(), SalesCredit("SI-1", Nov(30)), Mark("SC-1"));

        AssertOmits(PairsOf(kernel, November), TestOf(kernel, November), Si1Sc1);
        Assert.Equal(["SI-2"], Annex(PairsOf(kernel, November), PairsReturnModule.SalesAnnex).Rows.Select(r => r.DocumentNo));
        Assert.Equal(2, Assert.Single(Annex(PairsOf(kernel, November), PairsReturnModule.SalesAnnex).Omitted!).Rows!.Count);
    }

    [Fact]
    public void AP28_an_unmarked_pair_is_listed()
    {
        // [SCENARIO] AP28 (counterpart, AP15 on the core): nothing is inferred.
        var kernel = PairsKernel(Si1(), Si2(), SalesCredit("SI-1", Nov(30)));

        AssertListsAll(PairsOf(kernel, November), TestOf(kernel, November));
    }

    [Fact]
    public void AP21_an_invoice_and_its_marked_credit_memo_in_two_periods_are_listed_in_both()
    {
        // [SCENARIO] AP21: SI-1 dated 30 Nov, its credit memo dated 1 Dec, marked.
        var kernel = PairsKernel(
            Sale(CustomerC, Nov(30), Services(1m, 3000.00m, EstonianTaxCategories.Standard)),
            Si2(),
            SalesCredit("SI-1", Dec(1)),
            Mark("SC-1"));

        AssertListsAll(PairsOf(kernel, November), TestOf(kernel, November));
        AssertListsAll(PairsOf(kernel, December), TestOf(kernel, December));
        Assert.Contains(Annex(PairsOf(kernel, November), PairsReturnModule.SalesAnnex).Rows, r => r.DocumentNo == "SI-1");
    }

    [Fact]
    public void AP23_every_rate_of_a_multi_rate_pair_is_omitted()
    {
        // [SCENARIO] AP23: SI-1 at 24 % and 9 % (two rates, so code M on KMD), both documents' rows left out.
        var kernel = PairsKernel(
            Si1(Services(1m, 3000.00m, EstonianTaxCategories.Standard), Services(1m, 400.00m, EstonianTaxCategories.Reduced9)),
            Si2(),
            SalesCredit("SI-1", Nov(30)),
            Mark("SC-1"));

        AssertOmits(PairsOf(kernel, November), TestOf(kernel, November), Si1Sc1);
        var rows = Assert.Single(Annex(PairsOf(kernel, November), PairsReturnModule.SalesAnnex).Omitted!).Rows!;
        Assert.Equal(
            [("SC-1", -3000.00m), ("SC-1", -400.00m), ("SI-1", 400.00m), ("SI-1", 3000.00m)],
            rows.Select(r => (r.DocumentNo, r.Base)).OrderBy(r => r.DocumentNo, StringComparer.Ordinal).ThenBy(r => r.Base));
        Assert.Equal([(9m, "SC-1"), (9m, "SI-1"), (24m, "SC-1"), (24m, "SI-1")], rows.Select(r => (r.Rate!.Value, r.DocumentNo)).Order());

        // On KMD the same pair also disappears from INF-A, code M (two rates) included.
        var infA = Annex(Live(kernel, Kmd, November), InfA);
        Assert.DoesNotContain(infA.Rows, r => r.DocumentNo is "SI-1" or "SC-1");
        Assert.Equal(Json(new[] { new[] { SalesInvoice("SI-1"), SalesCreditMemo("SC-1") } }), Json(OmittedDocuments(infA)));
    }

    [Fact]
    public void AP24_a_pair_in_a_foreign_currency_nets_to_zero_at_the_invoices_rate()
    {
        // [SCENARIO] AP24: USD 0.92 EUR from 1 Nov, 0.95 from 20 Nov; the credit memo uses the invoice's rate (V4, P45),
        // so the pair nets to zero in EUR (the 30 Nov rate would give 2850.00).
        var kernel = PairsKernel(
            new CreateCurrency(Id(), "USD", "US dollar", 2),
            new SetExchangeRate(Id(), "USD", Nov(1), 0.92m),
            new SetExchangeRate(Id(), "USD", Nov(20), 0.95m),
            Si1() with { Currency = "USD" },
            Si2(),
            SalesCredit("SI-1", Nov(30)),
            Mark("SC-1"));

        AssertOmits(PairsOf(kernel, November), TestOf(kernel, November), Si1Sc1);
        var rows = Assert.Single(Annex(PairsOf(kernel, November), PairsReturnModule.SalesAnnex).Omitted!).Rows!;
        Assert.Equal([2760.00m, -2760.00m], rows.Select(r => r.Base));
        Assert.Equal(
            (0.00m, 0.00m, 0.00m, 0.00m),
            (rows.Sum(r => r.Base), rows.Sum(r => r.Tax), rows.Sum(r => r.DocumentNet), rows.Sum(r => r.DocumentTotal)));
    }

    [Fact]
    public void AP25_a_standalone_credit_memo_of_the_invoice_stays_listed_beside_the_marked_full_one()
    {
        // [SCENARIO] AP25: SC-1 standalone naming SI-1 (1 × 1000.00, 20 Nov); SC-2 credits SI-1 in full (30 Nov), marked.
        // SI-2 is 2500.00 here, so C stays above the 1000.00 threshold with or without the pair (2500 − 1000 = 1500).
        var kernel = PairsKernel(
            Si1(),
            Sale(CustomerC, Nov(5), Services(1m, 2500.00m, EstonianTaxCategories.Standard)),
            new PostStandaloneSalesCreditMemo(Id(), CustomerC, Nov(20), "SI-1", [Services(1m, 1000.00m, EstonianTaxCategories.Standard)]),
            SalesCredit("SI-1", Nov(30)),
            Mark("SC-2"));

        AssertOmits(PairsOf(kernel, November), TestOf(kernel, November), (SalesInvoice("SI-1"), SalesCreditMemo("SC-2")));
        Assert.Equal(
            [("SC-1", -1000.00m), ("SI-2", 2500.00m)],
            Annex(PairsOf(kernel, November), PairsReturnModule.SalesAnnex).Rows.Select(r => (r.DocumentNo, r.Base)).OrderBy(r => r.DocumentNo, StringComparer.Ordinal));
    }

    [Fact]
    public void AP26_a_natural_persons_pair_keeps_document_references_only()
    {
        // [SCENARIO] AP26: SI-3 to P (a natural person, not listed), SC-2 credits it, marked; plus the givens.
        var kernel = PairsKernel(
            Si1(),
            Si2(),
            SalesCredit("SI-1", Nov(30)),
            Mark("SC-1"),
            Sale(CustomerP, Nov(3), Services(1m, 3000.00m, EstonianTaxCategories.Standard)),
            SalesCredit("SI-3", Nov(30)),
            Mark("SC-2"));

        AssertOmits(PairsOf(kernel, November), TestOf(kernel, November), Si1Sc1, (SalesInvoice("SI-3"), SalesCreditMemo("SC-2")));
        var omitted = Annex(PairsOf(kernel, November), PairsReturnModule.SalesAnnex).Omitted!;
        var p = Assert.Single(omitted, o => o.Documents[0].No == "SI-3");
        Assert.Null(p.Rows);
        Assert.DoesNotContain(Maasikas, Json(omitted));

        // The same on KMD: P is not listed on INF-A, so its omission keeps the two document references only.
        var infA = Annex(Live(kernel, Kmd, November), InfA);
        var kmdP = Assert.Single(infA.Omitted!, o => o.Documents[0].No == "SI-3");
        Assert.Equal(Json(new TaxReturnAnnexOmission(TaxReturnOmissionRules.InternalCorrection, [SalesInvoice("SI-3"), SalesCreditMemo("SC-2")], null)), Json(kmdP));
    }
}
