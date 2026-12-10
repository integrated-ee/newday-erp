using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.History.HistoryTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.Estonia.History;

/// <summary>
/// The coordinator's rulings on the #495 code review's minor findings (spec docs/specs/vat-returns-history.md decisions
/// 13, 16, 17 and 19 as amended), with Old OÜ (legacy first period 2025-07-01, today 4 Dec 2026) and Demo OÜ:
/// <list type="number">
/// <item>a first period more than 5 years after the return's latest version is refused (command and read);</item>
/// <item>no <c>vat.before-first-period</c> for a migrated history (posting month itself before the first period, unfiled);</item>
/// <item>simulating <c>vat.file-return</c> / <c>vat.amend-return</c> carries the preview's <c>vat.before-first-period</c> warnings;</item>
/// <item>the close warning is keyed by document kind and number;</item>
/// <item>a purchase credit memo reversal nets in the index as a sales one does (VH77d pattern);</item>
/// <item>VD (no nil returns) hides only periods that were due (VH76 is updated in <see cref="EstonianFirstPeriodTests"/>);</item>
/// <item>the home figure is null when the effective first period is later than the current period.</item>
/// </list>
/// </summary>
public sealed class ReviewRulingTests
{
    private static readonly DateOnly Legacy = M(2025, 7);
    private static readonly DateOnly June20 = D(2025, 6, 20);
    private static readonly DateOnly November = M(2026, 11);
    private static readonly DateOnly December = M(2026, 12);
    private static readonly DateOnly January = M(2027, 1);

    private static DateOnly P(string date) => DateOnly.Parse(date, CultureInfo.InvariantCulture);

    // ---------------------------------------------------------------- 1. Far future

    [Theory]
    [InlineData(KmdReturn.Code, "9999-12-01")]
    [InlineData(KmdReturn.Code, "2030-08-01")] // KMD6 from 2025-07-01 + 5 years + 1 month
    [InlineData(VdReturn.Code, "9999-12-01")]
    [InlineData(VdReturn.Code, "2029-02-01")] // VD from 2024-01-01 + 5 years + 1 month
    public async Task A_first_period_more_than_five_years_after_the_latest_version_is_refused_by_the_command_and_the_read(string code, string date)
    {
        var kernel = OldKernel();
        var before = Snapshot(kernel);

        var executed = Try(kernel, SetFirst(code, P(date)));
        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(SetFirst(code, P(date))));
        var read = await Assert.ThrowsAsync<TaxReturnReadException>(() => ReaderAt(kernel, Dec4).FirstPeriodChangeAsync(code, P(date), Ct));

        foreach (var result in new[] { executed, simulated })
        {
            var error = Assert.Single(result.Errors);
            Assert.Equal((TaxReturnErrors.PeriodStartInvalid, "firstPeriod"), (error.Code, error.Field));
            Assert.False(result.Committed);
        }

        Assert.Equal((TaxReturnErrors.PeriodStartInvalid, "firstPeriod"), (read.Error.Code, read.Error.Field));
        Assert.Equal(before, Snapshot(kernel));
    }

    [Theory]
    [InlineData(KmdReturn.Code, "2030-07-01")]
    [InlineData(VdReturn.Code, "2029-01-01")]
    public async Task A_first_period_exactly_five_years_after_the_latest_version_is_allowed(string code, string date)
    {
        var kernel = OldKernel();

        var change = await ReaderAt(kernel, Dec4).FirstPeriodChangeAsync(code, P(date), Ct);
        var result = Run(kernel, SetFirst(code, P(date)));

        Assert.Equal(P(date), change.Proposed);
        Assert.Equal(Json(new TaxFirstPeriodSet(code, P(date), Legacy, TaxFirstPeriodSources.Person)), Json(Assert.Single(FirstPeriodSets(result)).Event));
    }

    // ---------------------------------------------------------------- 2. Migrated history

    private static PostPurchaseInvoice MarchPurchase() => Purchase(VendorV, "A-0328", D(2024, 3, 28), D(2024, 4, 3), Bought(1m, 100.00m));

    [Fact]
    public void A_late_line_whose_posting_month_is_itself_before_the_first_period_and_unfiled_warns_nowhere()
    {
        // Ruling 2: Old OÜ, first period 2025-07; dated 28 Mar 2024, posted 3 Apr 2024.
        var kernel = OldKernel();

        Run(kernel, MarchPurchase());

        Assert.Empty(BeforeFirst(Detail(kernel, Kmd, M(2024, 4)).Preview.Warnings, Kmd));
        Assert.Empty(BeforeFirst(Close(kernel, M(2024, 4)), Kmd));
    }

    [Fact]
    public void The_same_line_warns_when_the_posting_month_has_its_own_filing()
    {
        // Control for ruling 2: April 2024 filed by a person (VH71), so it is no longer "nothing filed in New Day".
        var kernel = OldKernel();
        Run(kernel, File(Kmd, M(2024, 4)));

        var purchase = Posted(Run(kernel, MarchPurchase()));

        var warning = Assert.Single(BeforeFirst(Detail(kernel, Kmd, M(2024, 4)).Preview.Warnings, Kmd));
        Assert.Equal(BeforeFirstArgs(Kmd, purchase.No, D(2024, 3, 28), Legacy), SortedArgs(warning));
    }

    // ---------------------------------------------------------------- 3. The simulation is the preview

    private static string[] WarningArgs(IEnumerable<TypedError> warnings) =>
        [.. BeforeFirst(warnings, Kmd).Select(SortedArgs).Order(StringComparer.Ordinal)];

    [Fact]
    public void Simulating_the_filing_and_the_amendment_carries_the_previews_before_first_period_warnings()
    {
        // Ruling 3: a forgotten sale and a forgotten reverse charge dated June 2025, posted in November 2026.
        var kernel = OldKernel();
        Run(kernel, SaleDated(CustomerC, D(2026, 11, 20), June20, Services(1m, 500.00m)));
        Run(kernel, Purchase(VendorW, "IE-95", June20, D(2026, 11, 20), Bought(1m, 100.00m, "4100", EstonianTaxCategories.ReverseChargePurchase, description: "Hosting")));

        var preview = WarningArgs(Detail(kernel, Kmd, November).Preview.Warnings);
        var file = Simulate(kernel, File(Kmd, November));

        Assert.Equal(2, preview.Length);
        Assert.Equal(preview, WarningArgs(file.Warnings));

        Run(kernel, File(Kmd, November));
        Run(kernel, SaleDated(CustomerC, D(2026, 11, 25), D(2026, 11, 25), Services(1m, 50.00m)));
        var afterFiling = WarningArgs(Detail(kernel, Kmd, November).Preview.Warnings);
        var amend = Simulate(kernel, Amend(Kmd, November));

        Assert.Equal(preview, afterFiling);
        Assert.Equal(afterFiling, WarningArgs(amend.Warnings));
    }

    // ---------------------------------------------------------------- 4. Close-warning key

    [Fact]
    public void Two_late_documents_with_the_same_number_but_different_kinds_give_two_close_warnings()
    {
        // Ruling 4: the purchase series is given the sales prefix, so a sales invoice and a purchase invoice are both SI-500.
        var kernel = OldKernel();
        NextNumber(kernel, EstonianNumberSeries.PurchaseInvoice, "SI-", 500);
        var purchase = Posted(Run(kernel, Purchase(VendorW, "IE-96", June20, D(2026, 11, 20), Bought(1m, 100.00m, "4100", EstonianTaxCategories.ReverseChargePurchase, description: "Hosting"))));
        var sale = Posted(PostSi(kernel, 500, SaleDated(CustomerC, D(2026, 11, 20), June20, Services(1m, 500.00m))));
        Assert.Equal(("SI-500", "SI-500"), (purchase.No, sale.No));

        var warnings = BeforeFirst(Close(kernel, November), Kmd);

        Assert.Equal(2, warnings.Length);
        Assert.All(warnings, w => Assert.Equal("SI-500", w.Args!["documentNo"]));
        Assert.Equal(2, BeforeFirst(Detail(kernel, Kmd, November).Preview.Warnings, Kmd).Length);
    }

    // ---------------------------------------------------------------- 5. Purchase credit memo reversal

    private static PostStandalonePurchaseCreditMemo LateRcCredit() =>
        new(Id(), VendorW, "IE-CR-9", June20, Dec4, [Bought(1m, 100.00m, "4100", EstonianTaxCategories.ReverseChargePurchase, description: "Hosting")]);

    [Fact]
    public void A_purchase_credit_memo_reversed_in_the_same_month_nets_out_of_the_index()
    {
        // Ruling 5 (VH77d (a) pattern) with a reverse-charge purchase credit memo dated June 2025, posted 4 Dec 2026.
        var kernel = OldKernel();
        var credit = Posted(Run(kernel, LateRcCredit()));
        var before = Assert.Single(LateLines(kernel, December)!.Lines);
        Assert.Equal((TaxLateLineKinds.ReverseCharge, credit.No, June20, -100.00m), (before.Kind, before.DocumentNo, before.TaxDate, before.Base));
        Assert.Equal(credit.No, Assert.Single(BeforeFirst(Detail(kernel, Kmd, December, D(2026, 12, 20)).Preview.Warnings, Kmd)).Args!["documentNo"]);

        Run(kernel, new ReversePurchaseCreditMemo(Id(), credit.No, D(2026, 12, 10)));

        var lines = LateLines(kernel, December)!.Lines;
        var reversal = Assert.Single(lines, l => l.Reverses is not null);
        Assert.Equal((credit, June20, 100.00m), (reversal.Reverses!, reversal.TaxDate, reversal.Base));
        Assert.Equal(0.00m, lines.Sum(l => l.Base));
        Assert.Empty(BeforeFirst(Detail(kernel, Kmd, December, D(2026, 12, 20)).Preview.Warnings, Kmd));
    }

    [Fact]
    public void A_purchase_credit_memo_reversed_in_a_later_month_warns_there_naming_the_reversal()
    {
        // Ruling 5 (VH77d (b) pattern).
        var kernel = OldKernel();
        var credit = Posted(Run(kernel, LateRcCredit()));
        var decemberIndex = Json(LateLines(kernel, December));

        var reversed = Run(kernel, new ReversePurchaseCreditMemo(Id(), credit.No, D(2027, 1, 5)));
        var reversalNo = TaxReturnLines.DocumentOf(OneEvent<PurchaseCreditMemoReversed>(reversed))!.No;

        Assert.Equal(decemberIndex, Json(LateLines(kernel, December)));
        Assert.Equal(credit.No, Assert.Single(BeforeFirst(Detail(kernel, Kmd, December, D(2026, 12, 20)).Preview.Warnings, Kmd)).Args!["documentNo"]);
        var row = Assert.Single(LateLines(kernel, January)!.Lines);
        Assert.Equal((reversalNo, credit, June20, 100.00m), (row.DocumentNo, row.Reverses!, row.TaxDate, row.Base));
        var warning = Assert.Single(BeforeFirst(Detail(kernel, Kmd, January, D(2027, 1, 20)).Preview.Warnings, Kmd));
        Assert.Equal(BeforeFirstArgs(Kmd, reversalNo, June20, Legacy, reverses: credit.No), SortedArgs(warning));
    }

    // ---------------------------------------------------------------- 6. VD hidden periods

    [Fact]
    public async Task VD_hides_only_the_months_that_were_due_never_empty_months()
    {
        // Ruling 6: Demo OÜ (first period 2024-01) with one EU sale, in March 2024; VD has no nil returns.
        var kernel = DemoKernel(Sale(CustomerN, D(2024, 3, 12), Services(1m, 100.00m)));

        var change = await ReaderAt(kernel, Dec4).FirstPeriodChangeAsync(Vd, M(2024, 12), Ct);
        var result = Run(kernel, SetFirst(Vd, M(2024, 12)));

        Assert.Equal([M(2024, 3)], change.Hidden);
        Assert.Equal([M(2024, 3)], DatesIn(OneWarning(result.Warnings, TaxReturnErrors.FirstPeriodHidesPeriods).Args!["periods"]));
    }

    // ---------------------------------------------------------------- 7. Home figure

    [Fact]
    public void With_every_first_period_after_the_current_period_there_is_no_period_to_file()
    {
        // Ruling 7: Old OÜ, KMD November 2026 is due until KMD and VD start in January 2027.
        var kernel = OldKernel();
        Assert.NotNull(Wait(ReaderAt(kernel, Dec4).PeriodToFileAsync(Dec4, Ct)));

        Run(kernel, SetFirst(Kmd, January));
        Run(kernel, SetFirst(Vd, January));

        Assert.Null(Wait(ReaderAt(kernel, Dec4).PeriodToFileAsync(Dec4, Ct)));
    }
}
