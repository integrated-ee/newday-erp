using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;
using static NewDay.Modules.TaxReturns.Tests.VatReturnsWeb.VatReturnsWebTestData;

namespace NewDay.Modules.TaxReturns.Tests.VatReturnsWeb;

/// <summary>
/// The invariants of spec docs/specs/vat-returns-web.md over random sales (domestic, EU, export), purchases (late ones
/// included), credit memos, KMD and VD filings and amendments, and stray postings on 2410, October–December 2026
/// (CsCheck, in memory; <see cref="KernelProperties.Check"/> adds simulate = execute, refusals change nothing, balanced
/// entries and replay):
/// <list type="bullet">
/// <item>the preview writes nothing and equals what simulating its next command returns (preview = simulate = commit);</item>
/// <item>VD's goods equal KMD 3.1.1 and goods + services equal KMD 3.1; buyer amounts equal their sources and the boxes;</item>
/// <item>every KMD check reconciles with the booked tax, and the ledger differs from it exactly by the stray postings of the month;</item>
/// <item>the periods listed are consecutive months, newest first, ending with the current period.</item>
/// </list>
/// </summary>
public sealed class VatReturnsPropertyTests
{
    private static readonly DateOnly First = new(2026, 10, 20);

    private static readonly DateOnly[] Periods = [October, November, December];

    private static readonly string[] Returns = [Kmd, VdReturn.Code];

    private static readonly Guid[] Customers = [CustomerC, CustomerD, CustomerN, CustomerX, CustomerM, CustomerN2];

    private static readonly Guid[] Vendors = [VendorV, VendorW, VendorZ];

    private static readonly decimal[] Prices = [0.10m, 0.15m, 99.99m, 100.00m, 1234.56m];

    private static readonly string?[] SalesCategories = [null, null, EstonianTaxCategories.Standard, EstonianTaxCategories.Reduced9, EstonianTaxCategories.Exempt];

    private static readonly string?[] PurchaseCategories = [null, EstonianTaxCategories.Standard, EstonianTaxCategories.Exempt, EstonianTaxCategories.ReverseChargePurchase, EstonianTaxCategories.ReverseChargeEuGoods];

    private static readonly Gen<SalesLine> SalesLineGen =
        Gen.Select(Gen.Int[1, 3], Gen.OneOf(Prices), Gen.Bool, Gen.OneOf(SalesCategories), (q, p, goods, category) =>
            goods ? Goods(q, p, category) : Services(q, p, category));

    private static readonly Gen<Command> SaleGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Customers), Gen.Int[0, 51], Gen.Int[0, 20], SalesLineGen.Array[1, 3], (id, customer, day, back, lines) =>
            (Command)new PostSalesInvoice(id, customer, First.AddDays(day), lines, DocumentDate: First.AddDays(Math.Max(0, day - back))));

    private static readonly Gen<Command> PurchaseGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Vendors), Gen.Int[1, 99], Gen.Int[0, 51], Gen.Int[0, 25], Gen.OneOf(PurchaseCategories), Gen.OneOf(Prices), (id, vendor, no, day, back, category, price) =>
            (Command)new PostPurchaseInvoice(id, vendor, FormattableString.Invariant($"X-{no}"), First.AddDays(Math.Max(0, day - back)), First.AddDays(day),
                [Bought(1m, price, "4100", category, category is null ? EstonianPostingGroups.Services : null)]));

    private static readonly Gen<Command> CreditGen =
        Gen.Select(Gen.Guid, Gen.Bool, Gen.Int[1, 6], Gen.Int[0, 51], (id, sales, no, day) => sales
            ? (Command)new PostSalesCreditMemo(id, FormattableString.Invariant($"SI-{no}"), First.AddDays(day))
            : new PostPurchaseCreditMemo(id, FormattableString.Invariant($"PI-{no}"), First.AddDays(day)));

    /// <summary>
    /// The confirm keys of every party these sequences use, in both KMD annexes. Amended by
    /// docs/specs/issued-numbers-and-annex-warnings.md (#410, open question 9): X (registration C-4471901) and parties
    /// without a matching registry code now need their omission from INF A / INF B confirmed (IN31, IN36); a random filing
    /// confirms every party it could leave out, so the sequences still file as before. A key no warning has is ignored
    /// and not recorded (IN39).
    /// </summary>
    /// <remarks>
    /// The key is the partner key (#409 review m2): <c>{annex}:r:{kind}:{lowest partner id}</c> for a party with a registration
    /// number, else <c>{annex}:p:{kind}:{id}</c>. Both forms are listed for every party, so whichever partner a filing
    /// leaves out is confirmed.
    /// </remarks>
    private static readonly string[] EveryConfirmKey =
    [
        .. Customers.Select(c => FormattableString.Invariant($"{KmdReturn.SalesAnnex}:p:customer:{c:D}")),
        .. Vendors.Select(v => FormattableString.Invariant($"{KmdReturn.PurchasesAnnex}:p:vendor:{v:D}")),
        .. Customers.Select(c => FormattableString.Invariant($"{KmdReturn.SalesAnnex}:r:customer:{c:D}")),
        .. Vendors.Select(v => FormattableString.Invariant($"{KmdReturn.PurchasesAnnex}:r:vendor:{v:D}")),
    ];

    private static readonly Gen<Command> FilingGen =
        Gen.Select(Gen.Guid, Gen.Bool, Gen.OneOf(Returns), Gen.OneOf(Periods), (id, amend, code, period) => amend
            ? (Command)new AmendTaxReturn(id, code, period, ConfirmedWarnings: EveryConfirmKey)
            : new FileTaxReturn(id, code, period, ConfirmedWarnings: EveryConfirmKey));

    private static readonly Gen<Command> StrayGen =
        Gen.Select(Gen.Guid, Gen.Int[0, 51], Gen.OneOf(1.00m, 50.00m, -7.77m), (id, day, amount) =>
            (Command)new PostStrayEntry(id, First.AddDays(day), "STRAY", [new StrayLine(EstonianAccounts.VatPayable, -amount), new StrayLine(EstonianAccounts.Bank, amount)]));

    private static readonly Gen<Command> Commands = Gen.Frequency((5, SaleGen), (3, PurchaseGen), (1, CreditGen), (3, FilingGen), (1, StrayGen));

    /// <summary>The late sale is one of goods to an EU customer, which both returns report.</summary>
    private static readonly Gen<Command[]> Amendment = Gen.Select(Gen.OneOf(Returns), Gen.OneOf(Periods), (code, period) => (Command[])
    [
        File(code, period) with { ConfirmedWarnings = EveryConfirmKey },
        Sale(CustomerN, period.AddDays(24), Goods(1m, 100.00m)),
        Amend(code, period) with { ConfirmedWarnings = EveryConfirmKey },
    ]);

    [Fact]
    public void The_preview_equals_the_simulation_VD_equals_the_KMD_EU_boxes_and_the_books_reconcile_but_for_stray_postings() =>
        CheckWithFilings(() => EstonianKernel(EuCustomers()), Commands, Amendment, Invariants, iterations: 25, maxLength: 12);

    private static T Wait<T>(Task<T> task) => task.GetAwaiter().GetResult();

    private static void Invariants(InMemoryKernel kernel)
    {
        var log = kernel.Log.Count;
        var states = StatesJson(kernel);
        var reader = Reader(kernel, Today);

        foreach (var period in Periods)
        {
            var details = Returns.ToDictionary(code => code, code => Wait(reader.PeriodAsync(code, period, Ct)));

            // [INVARIANT] Preview equals simulate equals commit.
            foreach (var (code, detail) in details)
            {
                PreviewEqualsSimulation(kernel, code, period, detail);
            }

            // [INVARIANT] VD equals the KMD EU boxes; buyer amounts equal their sources; the boxes equal the buyer rows.
            var kmd = details[Kmd].Preview.Return;
            var vd = details[VdReturn.Code].Preview.Return;
            Assert.Equal(Box(kmd, "3.1.1"), Box(vd, VdReturn.Goods));
            Assert.Equal(Box(kmd, "3.1"), Box(vd, VdReturn.Goods) + Box(vd, VdReturn.Services));
            var rows = Annex(vd, VdReturn.BuyersAnnex).PartyRows ?? [];
            foreach (var column in new[] { VdReturn.Goods, VdReturn.Triangular, VdReturn.Services })
            {
                Assert.Equal(Box(vd, column), rows.Sum(r => r.Amounts.Single(a => a.Column == column).Amount));
            }

            Assert.All(rows.SelectMany(r => r.Amounts), a => Assert.Equal(a.Amount, a.Sources.Sum(s => s.Amount)));
            Assert.All(rows, r => Assert.Contains(r.Amounts, a => a.Amount != 0m));

            // [INVARIANT] The books reconcile, but for the stray postings of the month (2410, sign −1).
            var end = period.AddMonths(1).AddDays(-1);
            var stray = -kernel.Journal.Where(e => e.Entry.DocumentNo == "STRAY" && e.Entry.PostingDate >= period && e.Entry.PostingDate <= end)
                .SelectMany(e => e.Entry.Lines).Where(l => l.Account == EstonianAccounts.VatPayable).Sum(l => l.Amount.Amount);
            foreach (var check in details[Kmd].Preview.Reconciliation)
            {
                Assert.True(Math.Abs(check.Declared - check.Booked) <= check.Allowance, $"{period:yyyy-MM} {check.Code}: declared {check.Declared}, booked {check.Booked}, allowance {check.Allowance}.");
                var expected = check.Code == "output-vat" ? stray : 0m;
                Assert.True(check.Ledger - check.Booked == expected, $"{period:yyyy-MM} {check.Code}: ledger {check.Ledger} − booked {check.Booked} must be the stray {expected}.");
            }
        }

        // [INVARIANT] The periods listed are consecutive months, newest first, the current one first.
        var kmdPeriods = Wait(reader.PeriodsAsync(Ct)).Where(r => r.ReturnCode == Kmd).Select(r => r.Start).ToArray();
        Assert.Equal(January2027, kmdPeriods[0]);
        Assert.All(kmdPeriods.Zip(kmdPeriods.Skip(1)), p => Assert.Equal(p.First.AddMonths(-1), p.Second));

        // [INVARIANT] Reads write nothing.
        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(states, StatesJson(kernel));
    }

    /// <summary>
    /// The confirm keys of the preview's <c>vat.annex-identifier-missing</c> warnings, in order; null when there are none.
    /// Amended by docs/specs/issued-numbers-and-annex-warnings.md (#410, open question 9): filing without them is refused
    /// (IN31), so the preview is compared with the simulation of the filing that confirms exactly them (IN32).
    /// </summary>
    private static string[]? KeysOf(TaxReturnPreview preview)
    {
        var keys = preview.Warnings.Where(w => w.Code == TaxReturnErrors.AnnexIdentifierMissing).Select(w => w.Args!["confirmKey"]).ToArray();
        return keys.Length == 0 ? null : keys;
    }

    private static void PreviewEqualsSimulation(InMemoryKernel kernel, string code, DateOnly period, TaxPeriodDetail detail)
    {
        var preview = detail.Preview;
        var keys = KeysOf(preview);
        switch (preview.Next)
        {
            case TaxReturnNextStep.File:
                var fileResult = Simulate(kernel, File(code, period) with { ConfirmedWarnings = keys });
                var filed = fileResult.Events.Select(e => e.Event).OfType<TaxReturnFiled>().SingleOrDefault();
                if (preview.Errors.Count > 0)
                {
                    // The preview names what filing is refused with.
                    Assert.Null(filed);
                    Assert.All(preview.Errors, e => Assert.Contains(fileResult.Errors, r => r.Code == e.Code));
                    return;
                }

                Assert.NotNull(filed);
                Assert.Equal(Json(filed!.Return), Json(preview.Return));
                Assert.Equal(Json(filed.File), Json(preview.File));
                Assert.Equal(Json(keys), Json(filed.ConfirmedWarnings));

                // [INVARIANT] Filing with the preview's hash commits (review m4), on a copy so the other checks see the books as they are.
                var fileCopy = kernel.Replay();
                Assert.True(
                    Try(fileCopy, File(code, period, expectedHash: preview.File!.Hash) with { ConfirmedWarnings = keys }).Succeeded,
                    $"{code} {period:yyyy-MM}: vat.file-return with the preview's hash must commit.");
                break;
            case TaxReturnNextStep.Amend:
                // [INVARIANT] Soundness (review m3): a filed period whose return changed has late documents that explain it.
                if (preview.Difference is { } changed && (changed.Boxes.Count > 0 || changed.Annexes.Count > 0))
                {
                    Assert.True(detail.LateDocuments.Count > 0, $"{code} {period:yyyy-MM}: the return differs from the filing but no late document is listed.");
                }

                var amendResult = Simulate(kernel, Amend(code, period) with { ConfirmedWarnings = keys });
                var amended = amendResult.Events.Select(e => e.Event).OfType<TaxReturnAmended>().SingleOrDefault();
                if (preview.Errors.Count > 0)
                {
                    Assert.Null(amended);
                    Assert.All(preview.Errors, e => Assert.Contains(amendResult.Errors, r => r.Code == e.Code));
                    return;
                }

                if (amended is null)
                {
                    Assert.Empty(preview.Difference!.Boxes);
                    Assert.Empty(preview.Difference.Annexes);
                    return;
                }

                Assert.Equal(Json(amended.Return), Json(preview.Return));
                Assert.Equal(Json(amended.File), Json(preview.File));
                Assert.Equal(Json(amended.Difference), Json(preview.Difference));
                Assert.Equal(Json(keys), Json(amended.ConfirmedWarnings));

                var amendCopy = kernel.Replay();
                Assert.True(
                    Try(amendCopy, Amend(code, period, expectedHash: preview.File!.Hash) with { ConfirmedWarnings = keys }).Succeeded,
                    $"{code} {period:yyyy-MM}: vat.amend-return with the preview's hash must commit.");
                break;
            default:
                if (detail.Status != TaxPeriodStatus.Open && !detail.FilingPending)
                {
                    // Filed and unchanged: the same boxes and the same file (sources may name documents that net to nothing).
                    var counting = Period(kernel, code, period)!.Filings.Last(f => f.Status is TaxFilingStatus.FiledByHand or TaxFilingStatus.Accepted);
                    Assert.Equal(Json(counting.Return.Boxes.Select(b => (b.Code, b.Amount))), Json(preview.Return.Boxes.Select(b => (b.Code, b.Amount))));
                    Assert.Equal(counting.File.Hash, preview.File!.Hash);
                    Assert.Empty(detail.LateDocuments);
                    Assert.Empty(preview.Difference!.Boxes);
                    Assert.Empty(preview.Difference.Annexes);
                }

                break;
        }
    }
}
