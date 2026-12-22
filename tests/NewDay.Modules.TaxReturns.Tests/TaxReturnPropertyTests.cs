using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests;

/// <summary>
/// The invariants of spec slice-3/tax-returns over random sales and purchase documents, credit memos, filings and
/// amendments across October–December 2026 (CsCheck, in memory). <see cref="KernelProperties.Check"/> already proves
/// simulate equals execute for every command (vat.* included), that refusals change nothing, that every entry balances
/// and that replay rebuilds every stream (tax periods included); the checks here are the return ones:
/// the return equals the sum of the tax lines per box, replay gives the same return, amending twice changes nothing.
/// </summary>
public sealed class TaxReturnPropertyTests
{
    private static readonly DateOnly First = new(2026, 10, 20);

    private static readonly DateOnly[] Periods = [October, November, December];

    private static readonly Guid[] Customers = [CustomerC, CustomerD, CustomerN, CustomerX];

    private static readonly Guid[] Vendors = [VendorV, VendorW, VendorZ];

    private static readonly decimal[] Prices = [0.15m, 0.50m, 99.99m, 100.00m, 1000.00m, 1234.56m];

    private static readonly string?[] SalesCategories = [null, null, EstonianTaxCategories.Standard, EstonianTaxCategories.Reduced9, EstonianTaxCategories.Exempt, EstonianTaxCategories.Zero];

    private static readonly string?[] PurchaseCategories = [null, EstonianTaxCategories.Standard, EstonianTaxCategories.ReverseChargePurchase, EstonianTaxCategories.ReverseChargeEuGoods];

    private static readonly string[] VendorNumbers = ["A-1", "A-2", "A-3", "B-1", "B-2", "B-3", "C-1", "C-2"];

    private static readonly Gen<SalesLine> SalesLineGen =
        Gen.Select(Gen.Int[1, 3], Gen.OneOf(Prices), Gen.Bool, Gen.OneOf(SalesCategories), (q, p, goods, category) =>
            goods ? Goods(q, p, category) : Services(q, p, category));

    private static readonly Gen<Command> SaleGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Customers), Gen.Int[0, 51], Gen.Int[0, 5], SalesLineGen.Array[1, 3], (id, customer, day, back, lines) =>
            (Command)new PostSalesInvoice(id, customer, First.AddDays(day), lines, DocumentDate: First.AddDays(Math.Max(0, day - back))));

    private static readonly Gen<PurchaseLine> PurchaseLineGen =
        Gen.Select(Gen.Int[1, 3], Gen.OneOf(Prices), Gen.Bool, Gen.OneOf(PurchaseCategories), (q, p, other, category) =>
            Bought(q, p, other ? "4100" : EstonianAccounts.Purchases, category, category is null ? EstonianPostingGroups.Services : null));

    private static readonly Gen<Command> PurchaseGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Vendors), Gen.OneOf(VendorNumbers), Gen.Int[0, 51], Gen.Int[0, 5], PurchaseLineGen.Array[1, 2], (id, vendor, number, day, back, lines) =>
            (Command)new PostPurchaseInvoice(id, vendor, number, First.AddDays(Math.Max(0, day - back)), First.AddDays(day), lines));

    private static readonly Gen<Command> CreditGen =
        Gen.Select(Gen.Guid, Gen.Bool, Gen.Int[1, 6], Gen.Int[0, 51], (id, sales, no, day) => sales
            ? (Command)new PostSalesCreditMemo(id, FormattableString.Invariant($"SI-{no}"), First.AddDays(day))
            : new PostPurchaseCreditMemo(id, FormattableString.Invariant($"PI-{no}"), First.AddDays(day)));

    private static readonly Gen<Command> FilingGen =
        Gen.Select(Gen.Guid, Gen.Bool, Gen.Bool, (id, amend, november) => amend
            ? (Command)new AmendTaxReturn(id, Test, november ? November : October)
            : new FileTaxReturn(id, Test, november ? November : October));

    private static readonly Gen<Command> Commands = Gen.Frequency((4, SaleGen), (3, PurchaseGen), (1, CreditGen), (2, FilingGen));

    private static readonly Gen<Command[]> Amendment = Gen.OneOf(Periods).Select(period =>
        (Command[])[File(Test, period), Sale(CustomerC, period.AddDays(24), Services(1m, 100.00m)), Amend(Test, period)]);

    [Fact]
    public void The_return_equals_the_sum_of_the_tax_lines_per_box_replays_identically_and_amending_twice_changes_nothing() =>
        CheckWithFilings(() => CoreKernel(), Commands, Amendment, Invariants, iterations: 40, maxLength: 12);

    private static void Invariants(InMemoryKernel kernel)
    {
        var live = Periods.ToDictionary(p => p, p => LiveReturn(kernel, p));

        foreach (var period in Periods)
        {
            // [INVARIANT] The return equals the sum of the tax lines per box, computed independently from the event log.
            var lines = OracleLines(kernel, period);
            var expected = Oracle(lines);
            foreach (var (code, amount) in expected)
            {
                Assert.True(Box(live[period], code) == amount, $"{period:yyyy-MM} box {code}: expected {amount}, the return says {Box(live[period], code)}.");
            }

            Assert.Equal(lines.Where(l => l.Sales).Sum(l => l.Base), Box(live[period], "S-STD") + Box(live[period], "S-ZERO") + Box(live[period], "S-EXEMPT"));
            Assert.Equal(Box(live[period], "S-TAX") - Box(live[period], "P-TAX"), Box(live[period], "PAYABLE") - Box(live[period], "REFUND"));

            // Every lines box of every return filed is explained by its sources.
            var filed = Period(kernel, Test, period)?.Filings.Select(f => f.Return) ?? [];
            foreach (var taxReturn in filed.Append(live[period]))
            {
                Assert.All(taxReturn.Boxes.Where(b => b.Code is not ("CHECK" or "CHECK9" or "PAYABLE" or "REFUND")), b => Assert.Equal(b.Amount, b.Sources.Sum(s => s.Amount)));
            }
        }

        // [INVARIANT] Replay gives the same return.
        var replayed = kernel.Replay();
        foreach (var period in Periods)
        {
            Assert.Equal(Json(live[period]), Json(LiveReturn(replayed, period)));
        }

        // [INVARIANT] Amending twice by the same difference changes nothing; after it the filing is the live return.
        foreach (var period in Periods.Where(p => Period(kernel, Test, p) is { Status: not TaxPeriodStatus.Open }))
        {
            Run(kernel, Amend(Test, period));
            var state = StatesJson(kernel);
            Assert.Empty(Run(kernel, Amend(Test, period)).Events);
            Assert.Equal(state, StatesJson(kernel));
            var counting = Period(kernel, Test, period)!.Filings.Last(f => f.Status is TaxFilingStatus.FiledByHand or TaxFilingStatus.Accepted or TaxFilingStatus.Pending);
            Assert.Equal(Json(live[period].Boxes.Select(b => (b.Code, b.Amount))), Json(counting.Return.Boxes.Select(b => (b.Code, b.Amount))));
            Assert.Empty(Period(kernel, Test, period)!.LateDocuments);

            // [INVARIANT] The annex is part of the return (#194 item 84, 82a): after amending, the counting filing's annex
            // rows are those of the period's tax lines as posted, so an annex-only difference is never left unfiled.
            var postedLines = kernel.Log.SelectMany(r => TaxReturnLines.From(r.Stream, r.Event));
            var annexes = TaxReturnCalculator.Calculate(TestReturnModule.Definition, period, postedLines, _ => null).Annexes;
            Assert.Equal(Json(annexes), Json(counting.Return.Annexes));
        }
    }

    /// <summary>
    /// The return as it stands now: the simulated original of an open period; for a filed one the simulated amendment, or
    /// (when nothing changed) the last counting filing.
    /// </summary>
    private static TaxReturn LiveReturn(InMemoryKernel kernel, DateOnly period)
    {
        if (Period(kernel, Test, period) is not { Status: not TaxPeriodStatus.Open } state)
        {
            return Filed(Simulate(kernel, File(Test, period))).Return;
        }

        var amended = Simulate(kernel, Amend(Test, period)).Events.Select(e => e.Event).OfType<TaxReturnAmended>().SingleOrDefault();
        return amended?.Return ?? state.Filings.Last(f => f.Status is TaxFilingStatus.FiledByHand or TaxFilingStatus.Accepted or TaxFilingStatus.Pending).Return;
    }

    private sealed record OracleLine(bool Sales, TaxTreatment Treatment, decimal Base, decimal Tax, bool EuParty);

    /// <summary>The posted tax lines of the period, read straight from the events the posting modules wrote.</summary>
    private static List<OracleLine> OracleLines(InMemoryKernel kernel, DateOnly period)
    {
        var end = period.AddMonths(1).AddDays(-1);
        var lines = new List<OracleLine>();
        foreach (var e in kernel.Log.Select(r => r.Event))
        {
            var (sales, sign, eu, taxLines) = e switch
            {
                SalesInvoicePosted i => (true, 1m, false, i.TaxLines.Select(t => (t.TaxDate, t.Treatment, t.BaseAccounting, t.AmountAccounting))),
                SalesCreditMemoPosted m => (true, -1m, false, m.TaxLines.Select(t => (t.TaxDate, t.Treatment, t.BaseAccounting, t.AmountAccounting))),
                PurchaseInvoicePosted i => (false, 1m, i.VendorId == VendorW, i.TaxLines.Select(t => (t.TaxDate, t.Treatment, t.BaseAccounting, t.AmountAccounting))),
                PurchaseCreditMemoPosted m => (false, -1m, m.VendorId == VendorW, m.TaxLines.Select(t => (t.TaxDate, t.Treatment, t.BaseAccounting, t.AmountAccounting))),
                _ => (false, 0m, false, []),
            };
            lines.AddRange(taxLines.Where(t => t.TaxDate >= period && t.TaxDate <= end).Select(t => new OracleLine(sales, t.Treatment, sign * t.BaseAccounting, sign * t.AmountAccounting, eu)));
        }

        return lines;
    }

    private static IReadOnlyList<(string Code, decimal Amount)> Oracle(List<OracleLine> lines)
    {
        decimal Sum(Func<OracleLine, bool> where, Func<OracleLine, decimal> measure) => lines.Where(where).Sum(measure);
        var sStd = Sum(l => l.Sales && l.Treatment == TaxTreatment.Normal, l => l.Base);
        var sTax = Sum(l => l.Sales && l.Treatment == TaxTreatment.Normal, l => l.Tax);
        var pTax = Sum(l => !l.Sales && l.Treatment is TaxTreatment.Normal or TaxTreatment.ReverseCharge, l => l.Tax);
        return
        [
            ("S-STD", sStd),
            ("S-TAX", sTax),
            ("S-ZERO", Sum(l => l.Sales && l.Treatment is TaxTreatment.ZeroRated or TaxTreatment.ReverseCharge or TaxTreatment.OutsideScope, l => l.Base)),
            ("S-EXEMPT", Sum(l => l.Sales && l.Treatment == TaxTreatment.Exempt, l => l.Base)),
            ("P-TAX", pTax),
            ("P-RC", Sum(l => !l.Sales && l.Treatment == TaxTreatment.ReverseCharge, l => l.Base)),
            ("P-RC-EU", Sum(l => !l.Sales && l.Treatment == TaxTreatment.ReverseCharge && l.EuParty, l => l.Base)),
            ("CHECK", decimal.Round(0.24m * sStd, 2, MidpointRounding.AwayFromZero)),
            ("CHECK9", decimal.Round(0.09m * sStd, 2, MidpointRounding.AwayFromZero)),
            ("PAYABLE", Math.Max(sTax - pTax, 0m)),
            ("REFUND", Math.Max(pTax - sTax, 0m)),
        ];
    }
}
