using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.TaxReturns.Tests.Reconciliation;
using NewDay.Modules.TaxReturns.Tests.VatReturnsWeb;
using static NewDay.Modules.TaxReturns.Tests.Estonia.Reconciliation.VatData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;
using static NewDay.Modules.TaxReturns.Tests.VatReturnsWeb.VatReturnsWebTestData;

namespace NewDay.Modules.TaxReturns.Tests.Estonia.Reconciliation;

/// <summary>
/// SRE9 of docs/specs/standard-reports.md on the November test data of slice-3 tax returns (KMD box 4 897.00): a filed
/// return that no longer matches the books does not reconcile, although each of its checks does, and the answer says why.
/// </summary>
public sealed class VatReconciliationAmendmentTests
{
    /// <summary>SI-9: customer C, dated 28 November, posted 10 December, 500.00 + 120.00.</summary>
    private static Command Si9() => SaleDated(CustomerC, Dec(10), Nov(28), Services(1m, 500.00m));

    /// <summary>SI-10: customer C, dated 27 November, posted 11 December, 100.00 + 24.00.</summary>
    private static Command Si10() => SaleDated(CustomerC, Dec(11), Nov(27), Services(1m, 100.00m));

    private static Task<VatReconciliationReport> ReadAsync(InMemoryKernel kernel, string returnCode = Kmd) =>
        VatReturnsWebTestData.Reader(kernel).ReconciliationAsync(returnCode, November, Nov(30), Ct);

    /// <summary>November's period with its two checks: every booked cent is declared and in the ledger; input VAT is 609.60 throughout.</summary>
    private static string[] Period(TaxPeriodStatus status, TaxReturnNextStep next, decimal output, decimal filed, decimal allowance) =>
    [
        Rendered.Period(November, Nov(30), status, next),
        Rendered.Check(Output, output, filed, output, output, 0.00m, 0.00m, allowance, true),
        Rendered.Check(Input, 609.60m, 609.60m, 609.60m, 609.60m, 0.00m, 0.00m, 0.06m, true),
    ];

    private static string[] Periods(VatReconciliationReport report) => [.. report.Periods.SelectMany(Rendered.Of)];

    private static string[] Verdict(VatReconciliationReport report) =>
        [Rendered.Reconciles(report.Reconciles), .. report.Warnings.SelectMany(w => new[] { Rendered.Of(w), Rendered.Details(w) })];

    /// <summary>The report does not reconcile, for one reason: <paramref name="count"/> documents came late into November.</summary>
    private static string[] Late(int count) => [Rendered.Reconciles(false), Rendered.AmendmentPending(0), Rendered.LateDocuments(Kmd, November, count)];

    [Fact]
    public async Task SRE9a_SRE9b_a_filed_november_reconciles_until_a_sale_comes_late_and_again_once_it_is_amended()
    {
        // [SCENARIO] SRE9a, SRE9b.
        var kernel = KmdNovember(File(Kmd, November));

        var filed = await ReadAsync(kernel);
        Run(kernel, Si9());
        var late = await ReadAsync(kernel);
        Run(kernel, Amend(Kmd, November));
        var amended = await ReadAsync(kernel);
        Run(kernel, Si10());
        var lateAgain = await ReadAsync(kernel);

        Assert.Equal(Period(TaxPeriodStatus.Filed, TaxReturnNextStep.None, 897.00m, 897.00m, 0.10m), Periods(filed));
        Assert.Equal([Rendered.Reconciles(true)], Verdict(filed));

        Assert.Equal(Period(TaxPeriodStatus.Filed, TaxReturnNextStep.Amend, 1017.00m, 897.00m, 0.11m), Periods(late));
        Assert.Equal(Late(1), Verdict(late));

        Assert.Equal(Period(TaxPeriodStatus.Amended, TaxReturnNextStep.None, 1017.00m, 1017.00m, 0.11m), Periods(amended));
        Assert.Equal([Rendered.Reconciles(true)], Verdict(amended));

        Assert.Equal(Period(TaxPeriodStatus.Amended, TaxReturnNextStep.Amend, 1041.00m, 1017.00m, 0.12m), Periods(lateAgain));
        Assert.Equal(Late(1), Verdict(lateAgain));
    }

    [Fact]
    public async Task SRE9c_a_sale_that_comes_late_while_the_filing_waits_for_its_answer_counts_although_the_next_step_is_none()
    {
        // [SCENARIO] SRE9c: nothing can be amended before the answer, so the period page's next step is none.
        var kernel = KmdNovember(File(Kmd, November, KmdReturn.ChannelCode));

        var waiting = await ReadAsync(kernel);
        Run(kernel, Si9());
        var late = await ReadAsync(kernel);

        Assert.Equal([Rendered.Reconciles(true)], Verdict(waiting));
        Assert.Equal(Period(TaxPeriodStatus.Filed, TaxReturnNextStep.None, 1017.00m, 897.00m, 0.11m), Periods(late));
        Assert.Equal(Late(1), Verdict(late));
    }

    [Fact]
    public async Task SRE9d_a_late_sale_without_vat_changes_no_check_and_still_needs_an_amendment()
    {
        // [SCENARIO] SRE9d: goods to customer X outside the EU, at 0 %. Boxes 3 and 3.2 change, box 4 does not, so a report that
        // compared only `filed` with `declared` would say that it reconciles.
        var kernel = KmdNovember(File(Kmd, November));
        Run(kernel, SaleDated(CustomerX, Dec(10), Nov(28), Goods(1m, 700.00m)));

        var report = await ReadAsync(kernel);

        Assert.Equal(Period(TaxPeriodStatus.Filed, TaxReturnNextStep.Amend, 897.00m, 897.00m, 0.10m), Periods(report));
        Assert.Equal(Late(1), Verdict(report));
    }

    [Fact]
    public async Task SRE9f_a_return_without_checks_has_its_periods_and_says_that_nothing_was_compared()
    {
        // [SCENARIO] SRE9f: VD has no settlement setup.
        var report = await ReadAsync(KmdNovember(), VdReturn.Code);

        Assert.Equal(
            [Rendered.Period(November, Nov(30), TaxPeriodStatus.Open, TaxReturnNextStep.File), Rendered.Reconciles(false), Rendered.NoChecks],
            Rendered.Of(report));
    }
}
