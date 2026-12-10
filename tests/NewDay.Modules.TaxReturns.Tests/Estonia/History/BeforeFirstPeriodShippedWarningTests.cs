using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.TaxReturns.Tests.History.HistoryTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.Estonia.History;

/// <summary>
/// Spec <c>docs/specs/command-warnings.md</c> section 8 (erratum 27): <c>vat.file-return</c> and
/// <c>vat.amend-return</c> carry the preview's <c>vat.before-first-period</c> warnings (vat-returns-history.md decision
/// 16 and review ruling 3), so the code is a shipped warning and must be in <see cref="ShippedWarnings"/> with
/// <c>returnCode</c> (code), <c>documentNo</c> (number), <c>taxDate</c> (date), <c>firstPeriod</c> (date) and
/// <c>reverses</c> (number). Old OÜ (legacy first period 2025-07-01); everything late is posted in November 2026:
/// a reverse-charge purchase invoice (vendor's number IE-95, numbered IE/2026-95 by a vendor-style series prefix), and
/// the reversal of a reverse-charge purchase credit memo IE-CR-9 (posted in October), so one warning carries
/// <c>reverses</c>.
/// </summary>
public sealed class BeforeFirstPeriodShippedWarningTests
{
    private static readonly DateOnly Legacy = M(2025, 7);
    private static readonly DateOnly June20 = D(2025, 6, 20);
    private static readonly DateOnly November = M(2026, 11);

    private static (InMemoryKernel Kernel, TaxDocumentRef Purchase, TaxDocumentRef Credit, string ReversalNo) LateNovember()
    {
        var kernel = OldKernel();
        // documentNo names the posted document by its own series number (PI-1 by default), never by the vendor's invoice
        // number IE-95. To give the number kind a vendor-style form, the purchase series is given the prefix "IE/2026-".
        NextNumber(kernel, EstonianNumberSeries.PurchaseInvoice, "IE/2026-", 95);
        var purchase = Posted(Run(kernel, Purchase(VendorW, "IE-95", June20, D(2026, 11, 20), Bought(1m, 100.00m, "4100", EstonianTaxCategories.ReverseChargePurchase, description: "Hosting"))));
        var credit = Posted(Run(kernel, new PostStandalonePurchaseCreditMemo(
            Id(), VendorW, "IE-CR-9", June20, D(2026, 10, 15), [Bought(1m, 40.00m, "4100", EstonianTaxCategories.ReverseChargePurchase, description: "Hosting")])));
        Run(kernel, new ReversePurchaseCreditMemo(Id(), credit.No, D(2026, 11, 10)));
        var reversal = Assert.Single(LateLines(kernel, November)!.Lines, l => l.Reverses is not null);
        Assert.Equal(credit, reversal.Reverses);
        return (kernel, purchase, credit, reversal.DocumentNo);
    }

    private static string[] Expected(TaxDocumentRef purchase, TaxDocumentRef credit, string reversalNo) =>
    [
        .. new[]
        {
            BeforeFirstArgs(Kmd, purchase.No, June20, Legacy),
            BeforeFirstArgs(Kmd, reversalNo, June20, Legacy, reverses: credit.No),
        }.Order(StringComparer.Ordinal),
    ];

    private static string[] ArgsOf(IEnumerable<TypedError> warnings) => [.. BeforeFirst(warnings, Kmd).Select(SortedArgs).Order(StringComparer.Ordinal)];

    private static void AssertShipped(IEnumerable<TypedError> warnings)
    {
        foreach (var warning in BeforeFirst(warnings, Kmd))
        {
            Assert.Equal(("lines", TaxReturnErrors.BeforeFirstPeriod), (warning.Field, warning.Code));
            Assert.Null(ShippedWarnings.Violation(warning, ShippedWarnings.All)); // command-warnings.md section 8, erratum 27
        }
    }

    [Fact]
    public void Filing_November_warns_before_first_period_for_the_vendor_numbered_purchase_and_the_reversal_with_their_args_and_the_warnings_are_shipped()
    {
        // [SCENARIO] Erratum 27 (vat-returns-history.md decision 16, ruling 3): simulate and execute vat.file-return.
        var (kernel, purchase, credit, reversalNo) = LateNovember();
        Assert.Equal("IE/2026-95", purchase.No);
        Assert.Equal(credit.No, reversalNo); // a purchase credit memo's reversal is named by the credit memo's number
        var expected = Expected(purchase, credit, reversalNo);

        var simulated = Simulate(kernel, File(Kmd, November));
        var filed = Run(kernel, File(Kmd, November));

        foreach (var result in new[] { simulated, filed })
        {
            Assert.Equal(expected, ArgsOf(result.Warnings));
            AssertShipped(result.Warnings);
        }

        Assert.Equal(2, BeforeFirst(filed.Warnings, Kmd).Length);
        Assert.Contains(BeforeFirst(filed.Warnings, Kmd), w => w.Args!.GetValueOrDefault("reverses") == credit.No);
    }

    [Fact]
    public void Amending_November_carries_the_same_shipped_before_first_period_warnings()
    {
        // [SCENARIO] Erratum 27: vat.amend-return, simulated and executed after a change to the filed November.
        var (kernel, purchase, credit, reversalNo) = LateNovember();
        Run(kernel, File(Kmd, November));
        Run(kernel, Sale(CustomerC, D(2026, 11, 25), Services(1m, 50.00m)));
        var expected = Expected(purchase, credit, reversalNo);

        var simulated = Simulate(kernel, Amend(Kmd, November));
        var amended = Run(kernel, Amend(Kmd, November));

        foreach (var result in new[] { simulated, amended })
        {
            Assert.Equal(expected, ArgsOf(result.Warnings));
            AssertShipped(result.Warnings);
        }
    }
}
