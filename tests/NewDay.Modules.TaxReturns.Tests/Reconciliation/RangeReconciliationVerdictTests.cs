using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.NeutralBooks;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.ReconciliationKit;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.ReconciliationReturnsModule;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.Reconciliation;

/// <summary>
/// SRE9 of docs/specs/standard-reports.md, on a company without a country pack: when the report itself reconciles, and the
/// warning that names each reason no check's row shows. The cap, a range without a period and a return without a settlement
/// setup are in <see cref="RangeReconciliationTests"/>; the spec's own scenarios SRE9a–SRE9d and SRE9f are with the tests of the
/// localized return.
/// </summary>
public sealed class RangeReconciliationVerdictTests
{
    private static readonly DateOnly March = Day(3, 1);

    private static readonly DateOnly April = Day(4, 1);

    private static readonly DateOnly May = Day(5, 1);

    /// <summary>Whether the report reconciles, and its warnings; every check of every period must reconcile.</summary>
    private static string[] Verdict(VatReconciliationReport report)
    {
        Assert.All(report.Periods.SelectMany(p => p.Checks), c => Assert.True(c.Reconciles, Rendered.Of(c)));
        return [Rendered.Reconciles(report.Reconciles), .. report.Warnings.Select(Rendered.Of)];
    }

    private static string[] Details(VatReconciliationReport report) => [.. report.Warnings.Select(Rendered.Details)];

    [Fact]
    public async Task Each_filed_period_that_needs_an_amendment_is_named_by_its_place_in_the_answer_oldest_first()
    {
        // March and May are filed, and later documents are dated in them: one in March, two in May. April is open.
        var kernel = await KernelAsync(
            Sold(Day(3, 10), 1000m), Sold(Day(4, 10), 100m), Sold(Day(5, 10), 200m), File(Monthly, May), File(Monthly, March),
            Sold(Day(6, 8), 10m, Day(5, 28)), Sold(Day(6, 9), 20m, Day(3, 28)), Sold(Day(6, 10), 30m, Day(5, 29)));

        var all = await ReadAsync(kernel, Monthly, March, Day(5, 31));
        var fromApril = await ReadAsync(kernel, Monthly, April, Day(5, 31));
        var april = await ReadAsync(kernel, Monthly, April, Day(4, 30));

        Assert.Equal([Rendered.Reconciles(false), Rendered.AmendmentPending(0), Rendered.AmendmentPending(2)], Verdict(all));
        Assert.Equal([Rendered.LateDocuments(Monthly, March, 1), Rendered.LateDocuments(Monthly, May, 2)], Details(all));
        Assert.Equal([Rendered.Reconciles(false), Rendered.AmendmentPending(1)], Verdict(fromApril));
        Assert.Equal([Rendered.LateDocuments(Monthly, May, 2)], Details(fromApril));

        // A period outside the answer says nothing about it.
        Assert.Equal([Rendered.Reconciles(true)], Verdict(april));
    }

    [Fact]
    public async Task Another_returns_filing_of_the_same_month_does_not_count()
    {
        // The quarterly return is filed for January to March, the monthly one is not. A late sale of March needs an amendment
        // of the quarter only.
        var kernel = await KernelAsync(Sold(Day(3, 10), 1000m), File(Quarterly, Day(1, 1)), Sold(Day(4, 8), 100m, Day(3, 28)));

        Assert.Equal([Rendered.Reconciles(true)], Verdict(await ReadAsync(kernel, Monthly, March, Day(4, 30))));
        Assert.Equal([Rendered.Reconciles(false), Rendered.AmendmentPending(0)], Verdict(await ReadAsync(kernel, Quarterly, Day(1, 1), Day(3, 31))));
    }

    [Theory]
    [InlineData(TaxFilingOutcome.Accepted)]
    [InlineData(TaxFilingOutcome.Rejected)]
    public async Task A_late_sale_counts_while_the_filing_waits_and_afterwards_only_when_it_was_accepted(TaxFilingOutcome outcome)
    {
        // While the filing waits, the next step is none, but what was filed is not what the books declare. A refused filing
        // leaves the period open: nothing is filed, so there is nothing to amend.
        var kernel = await KernelAsync(Sold(Day(3, 10), 1000m), File(Monthly, March, Wire), Sold(Day(4, 8), 100m, Day(3, 28)));
        var accepted = outcome == TaxFilingOutcome.Accepted;

        var waiting = await ReadAsync(kernel, Monthly, March, Day(3, 31));
        await GivenAsync(kernel, Company, new RecordTaxFilingResult(Id(), Monthly, March, 1, outcome, accepted ? "R-1" : null, accepted ? null : ["refused"]));
        var answered = await ReadAsync(kernel, Monthly, March, Day(3, 31));

        Assert.Equal(Rendered.Period(March, Day(3, 31), TaxPeriodStatus.Filed, TaxReturnNextStep.None), Rendered.Of(waiting.Periods[0])[0]);
        Assert.Equal([Rendered.Reconciles(false), Rendered.AmendmentPending(0)], Verdict(waiting));
        Assert.Equal([Rendered.LateDocuments(Monthly, March, 1)], Details(waiting));
        Assert.Equal(
            Rendered.Period(March, Day(3, 31), accepted ? TaxPeriodStatus.Filed : TaxPeriodStatus.Open, accepted ? TaxReturnNextStep.Amend : TaxReturnNextStep.File),
            Rendered.Of(answered.Periods[0])[0]);
        Assert.Equal(accepted ? [Rendered.Reconciles(false), Rendered.AmendmentPending(0)] : [Rendered.Reconciles(true)], Verdict(answered));
    }

    [Fact]
    public async Task A_late_sale_and_its_credit_memo_change_no_box_and_still_need_an_amendment()
    {
        // Both are posted in March after its filing. The return would be filed with the same figures, but without the two
        // documents: the period page asks for an amendment, so the report does not reconcile either.
        var kernel = await KernelAsync(Sold(Day(3, 10), 1000m), File(Monthly, March), Sold(Day(3, 28), 500m), new PostSalesCreditMemo(Id(), "SI-2", Day(3, 29)));

        var page = await Reader(kernel).PeriodAsync(Monthly, March, Ct);
        var report = await ReadAsync(kernel, Monthly, March, Day(3, 31));

        Assert.Equal((0, TaxReturnNextStep.Amend), (page.Preview.Difference!.Boxes.Count + page.Preview.Difference.Annexes.Count, page.Preview.Next));
        Assert.Equal([Rendered.Reconciles(false), Rendered.AmendmentPending(0)], Verdict(report));
        Assert.Equal([Rendered.LateDocuments(Monthly, March, 2)], Details(report));
    }

    [Theory]
    [InlineData(null, TaxReturnNextStep.Amend)]
    [InlineData(Wire, TaxReturnNextStep.None)] // the filing waits for its answer
    public async Task SRE9e_a_filed_return_that_would_be_filed_otherwise_now_does_not_reconcile_also_without_a_late_document(string? channel, TaxReturnNextStep next)
    {
        // [SCENARIO] SRE9e. The new rules fill a box that no check counts, so every check still shows filed as declared.
        var returns = new ChangingReturnsModule();
        var kernel = await ChangingReturnsModule.KernelAsync(returns, Sold(Day(3, 10), 1000m), File(ChangingReturnsModule.Rewritten, March, channel));
        Task<VatReconciliationReport> Read() => ReadAsync(kernel, ChangingReturnsModule.Rewritten, March, Day(3, 31));

        var asFiled = await Read();
        returns.Noted = true;
        var changed = await Read();
        await GivenAsync(kernel, Company, Sold(Day(4, 8), 100m, Day(3, 28)));
        var late = await Read();

        Assert.Equal([Rendered.Reconciles(true)], Verdict(asFiled));
        Assert.Equal(
            [Rendered.Period(March, Day(3, 31), TaxPeriodStatus.Filed, next), Rendered.Check(Out, 240m, 240m, 240m, 240m, 0m, 0m, 0.01m, true)],
            Rendered.Of(Assert.Single(changed.Periods)));
        Assert.Equal([Rendered.Reconciles(false), Rendered.FiledDiffers(0)], Verdict(changed));
        Assert.Equal([Rendered.OtherwiseNow(ChangingReturnsModule.Rewritten, March)], Details(changed));

        // With a late document too, the period has one warning, and it counts the documents.
        Assert.Equal([Rendered.Reconciles(false), Rendered.AmendmentPending(0)], Verdict(late));
        Assert.Equal([Rendered.LateDocuments(ChangingReturnsModule.Rewritten, March, 1)], Details(late));
    }

    [Fact]
    public async Task Over_the_cap_the_missing_ledger_is_named_before_the_amendment()
    {
        var kernel = await KernelAsync(Sold(Day(3, 10), 1000m), File(Monthly, March), Sold(Day(4, 8), 1000m, Day(3, 28)));

        var report = await Reader(kernel, new TaxReturnReadOptions { MaxLedgerLines = 1 }).ReconciliationAsync(Monthly, March, Day(3, 31), Ct);

        Assert.Equal(Rendered.Check(Out, 480m, 240m, 480m, null, 0m, null, 0.02m, true), Rendered.Of(Row(report, March, Out)));
        Assert.Equal([Rendered.Reconciles(false), Rendered.Unavailable, Rendered.AmendmentPending(0)], Verdict(report));
    }

    [Fact]
    public async Task A_return_without_checks_names_that_before_the_amendment()
    {
        var kernel = await KernelAsync(Sold(Day(3, 10), 1000m), File(Unchecked, March), Sold(Day(4, 8), 1000m, Day(3, 28)));

        var report = await ReadAsync(kernel, Unchecked, March, Day(4, 30));

        Assert.Equal(
            [
                Rendered.Period(March, Day(3, 31), TaxPeriodStatus.Filed, TaxReturnNextStep.Amend),
                Rendered.Period(April, Day(4, 30), TaxPeriodStatus.Open, TaxReturnNextStep.File),
                Rendered.Reconciles(false), Rendered.NoChecks, Rendered.AmendmentPending(0),
            ],
            Rendered.Of(report));
    }

    [Fact]
    public async Task A_settlement_setup_without_checks_compares_nothing()
    {
        var kernel = await ChangingReturnsModule.KernelAsync(new ChangingReturnsModule(), Sold(Day(3, 10), 1000m));

        var report = await ReadAsync(kernel, ChangingReturnsModule.Unreconciled, March, Day(3, 31));

        Assert.Equal([Rendered.Period(March, Day(3, 31), TaxPeriodStatus.Open, TaxReturnNextStep.File), Rendered.Reconciles(false), Rendered.NoChecks], Rendered.Of(report));
    }
}
