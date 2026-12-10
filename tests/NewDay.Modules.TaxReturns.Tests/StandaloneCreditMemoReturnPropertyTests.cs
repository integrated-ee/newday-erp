using System.Text.Json.Nodes;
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
/// docs/specs/standalone-credit-memos.md invariant "the VAT return equals the tax documents" (#405), over random sales
/// and purchase invoices, standalone sales and purchase credit memos (STANDARD, REDUCED-9, reverse charge, exempt) and
/// their reversals in November and December 2026, on the core test definition. For each period: each lines box equals
/// the sum of the matching tax lines read straight from the posted events (invoices positive, credit memos negative,
/// reversals positive), and the return agrees with the books: <c>P-TAX</c> equals the movement of 1310 and <c>S-TAX</c>
/// minus the movement of 2410 whose tax date is in the period. <see cref="KernelProperties.Check"/> adds simulate =
/// execute, refusals change nothing, balanced entries and replay = state.
/// </summary>
public sealed class StandaloneCreditMemoReturnPropertyTests
{
    private static readonly DateOnly First = new(2026, 11, 1);

    private static readonly DateOnly[] Periods = [November, December];

    private static readonly Guid[] Customers = [CustomerC, CustomerD];

    private static readonly Guid[] Vendors = [VendorV, VendorW, VendorZ];

    private static readonly decimal[] Prices = [0.15m, 0.50m, 99.99m, 216.20m, 1234.56m];

    private static readonly string[] PurchaseCategories = [EstonianTaxCategories.Standard, EstonianTaxCategories.ReverseChargePurchase, EstonianTaxCategories.Exempt];

    private static readonly string?[] SalesCategories = [null, EstonianTaxCategories.Standard, EstonianTaxCategories.Reduced9, EstonianTaxCategories.Exempt];

    private static readonly Gen<PurchaseLine> PurchaseLineGen =
        Gen.Select(Gen.Int[1, 3], Gen.OneOf(Prices), Gen.OneOf(PurchaseCategories), (q, p, c) => Bought(q, p, "4100", c));

    private static readonly Gen<SalesLine> SalesLineGen =
        Gen.Select(Gen.Int[1, 3], Gen.OneOf(Prices), Gen.OneOf(SalesCategories), (q, p, c) => Services(q, p, c));

    private static readonly Gen<Command> SaleGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Customers), Gen.Int[0, 40], SalesLineGen.Array[1, 2], (id, customer, day, lines) =>
            (Command)new PostSalesInvoice(id, customer, First.AddDays(day), lines));

    private static readonly Gen<Command> PurchaseGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Vendors), Gen.Int[1, 99], Gen.Int[0, 40], PurchaseLineGen.Array[1, 2], (id, vendor, no, day, lines) =>
            (Command)new PostPurchaseInvoice(id, vendor, FormattableString.Invariant($"P-{no}"), First.AddDays(day), First.AddDays(day), lines));

    private static readonly Gen<Command> PurchaseMemoGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Vendors), Gen.Int[1, 99], Gen.Int[0, 40], PurchaseLineGen.Array[1, 3], (id, vendor, no, day, lines) =>
            (Command)new PostStandalonePurchaseCreditMemo(id, vendor, FormattableString.Invariant($"CN-{no}"), First.AddDays(day), First.AddDays(day), lines, "OLD", null));

    private static readonly Gen<Command> SalesMemoGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Customers), Gen.Int[0, 40], SalesLineGen.Array[1, 2], (id, customer, day, lines) =>
            (Command)new PostStandaloneSalesCreditMemo(id, customer, First.AddDays(day), "2025-0142", lines));

    private static readonly Gen<Command> ReverseGen =
        Gen.Select(Gen.Guid, Gen.Bool, Gen.Int[1, 4], Gen.Int[0, 44], (id, sales, no, day) => sales
            ? (Command)new ReverseSalesCreditMemo(id, FormattableString.Invariant($"SC-{no}"), First.AddDays(day))
            : new ReversePurchaseCreditMemo(id, FormattableString.Invariant($"PC-{no}"), First.AddDays(day)));

    private static readonly Gen<Command> Commands = Gen.Frequency((2, SaleGen), (2, PurchaseGen), (3, PurchaseMemoGen), (3, SalesMemoGen), (2, ReverseGen));

    private static int memos;
    private static int reversals;

    [Fact]
    public void The_return_equals_the_tax_documents_and_the_books_with_standalone_credit_memos_and_reversals()
    {
        memos = 0;
        reversals = 0;

        KernelProperties.Check(() => CoreKernel(), Commands, Invariants, iterations: 40, maxLength: 12);

        Assert.True(memos > 0, "No standalone credit memo was posted in any sequence.");
        Assert.True(reversals > 0, "No standalone credit memo was reversed in any sequence.");
    }

    private sealed record OracleLine(bool Sales, TaxTreatment Treatment, DateOnly TaxDate, decimal Base, decimal Tax);

    private static void Invariants(InMemoryKernel kernel)
    {
        var lines = OracleLines(kernel);
        foreach (var period in Periods)
        {
            var end = period.AddMonths(1).AddDays(-1);
            var mine = lines.Where(l => l.TaxDate >= period && l.TaxDate <= end).ToArray();
            var taxReturn = Filed(Simulate(kernel, File(Test, period))).Return;

            decimal Sum(Func<OracleLine, bool> where, Func<OracleLine, decimal> measure) => mine.Where(where).Sum(measure);
            Assert.Equal(Sum(l => l.Sales && l.Treatment == TaxTreatment.Normal, l => l.Base), Box(taxReturn, "S-STD"));
            Assert.Equal(Sum(l => l.Sales && l.Treatment == TaxTreatment.Normal, l => l.Tax), Box(taxReturn, "S-TAX"));
            Assert.Equal(Sum(l => l.Sales && l.Treatment == TaxTreatment.Exempt, l => l.Base), Box(taxReturn, "S-EXEMPT"));
            Assert.Equal(Sum(l => !l.Sales && l.Treatment is TaxTreatment.Normal or TaxTreatment.ReverseCharge, l => l.Tax), Box(taxReturn, "P-TAX"));
            Assert.Equal(Sum(l => !l.Sales && l.Treatment == TaxTreatment.ReverseCharge, l => l.Base), Box(taxReturn, "P-RC"));

            // The return agrees with the books, by the tax date the journal line carries (its posting date when none).
            decimal Movement(string account) => kernel.Journal
                .SelectMany(e => e.Entry.Lines.Select(l => (Line: l, Date: l.TaxDate ?? e.Entry.PostingDate)))
                .Where(x => x.Line.Account == account && x.Date >= period && x.Date <= end)
                .Sum(x => x.Line.Amount.Amount);
            Assert.Equal(Movement(EstonianAccounts.VatDeductible), Box(taxReturn, "P-TAX"));
            Assert.Equal(-Movement(EstonianAccounts.VatPayable), Box(taxReturn, "S-TAX"));
        }
    }

    /// <summary>The posted tax lines, read straight from the events the posting modules wrote.</summary>
    private static List<OracleLine> OracleLines(InMemoryKernel kernel)
    {
        var lines = new List<OracleLine>();
        foreach (var e in kernel.Log.Select(r => r.Event))
        {
            switch (e)
            {
                case SalesInvoicePosted i:
                    lines.AddRange(i.TaxLines.Select(t => new OracleLine(true, t.Treatment, t.TaxDate, t.BaseAccounting, t.AmountAccounting)));
                    break;
                case SalesCreditMemoPosted m:
                    memos += m.InvoiceNo is null ? 1 : 0;
                    lines.AddRange(m.TaxLines.Select(t => new OracleLine(true, t.Treatment, t.TaxDate, -t.BaseAccounting, -t.AmountAccounting)));
                    break;
                case PurchaseInvoicePosted i:
                    lines.AddRange(i.TaxLines.Select(t => new OracleLine(false, t.Treatment, t.TaxDate, t.BaseAccounting, t.AmountAccounting)));
                    break;
                case PurchaseCreditMemoPosted m:
                    memos += m.InvoiceNo is null ? 1 : 0;
                    lines.AddRange(m.TaxLines.Select(t => new OracleLine(false, t.Treatment, t.TaxDate, -t.BaseAccounting, -t.AmountAccounting)));
                    break;
                default:
                    var contract = ContractNameAttribute.Of(e.GetType());
                    if (contract is "purchase.credit-memo-reversed" or "sales.credit-memo-reversed")
                    {
                        reversals++;
                        lines.AddRange(ReversalLines(e, contract == "sales.credit-memo-reversed"));
                    }

                    break;
            }
        }

        return lines;
    }

    /// <summary>A reversal's tax lines (its own event type comes with the implementation; read through its JSON): positive.</summary>
    private static IEnumerable<OracleLine> ReversalLines(Event reversal, bool sales)
    {
        var treatments = Enum.GetValues<TaxTreatment>().ToDictionary(t => Json(t).Trim('"'), t => t, StringComparer.Ordinal);
        foreach (var tax in JsonNode.Parse(Json(reversal))!["taxLines"]!.AsArray())
        {
            yield return new OracleLine(
                sales,
                treatments[(string)tax!["treatment"]!],
                DateOnly.Parse((string)tax["taxDate"]!, System.Globalization.CultureInfo.InvariantCulture),
                (decimal)tax["baseAccounting"]!,
                (decimal)tax["amountAccounting"]!);
        }
    }
}
