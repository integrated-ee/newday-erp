using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.ChangingReturnsModule;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.NeutralBooks;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.ReconciliationKit;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.ReconciliationReturnsModule;

namespace NewDay.Modules.TaxReturns.Tests.Reconciliation;

/// <summary>
/// SRE10 of docs/specs/standard-reports.md: the VAT reconciliation over a range in which the return's period length changes,
/// off a period boundary and on one. No later period is left out, no day is in two periods, the periods do not depend on
/// where the range starts, and each is one that <c>get_tax_period</c> answers.
/// </summary>
public sealed class RangePeriodLengthTests
{
    private static DateOnly Date(string date) => DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// A sale in each month from June to November, of 100.00 to 600.00 (tax 24.00, 48.00, 72.00, 96.00, 120.00 and 144.00), and
    /// 5.00 on the output tax account on 20 November that no document carries.
    /// </summary>
    private static Task<InMemoryKernel> BooksAsync() => KernelAsync(
        new ChangingReturnsModule(),
        Sold(Day(6, 5), 100m), Sold(Day(7, 5), 200m), Sold(Day(8, 5), 300m), Sold(Day(9, 5), 400m), Sold(Day(10, 5), 500m), Sold(Day(11, 5), 600m), OutputEntry(Day(11, 20), 5m));

    private static string Open(DateOnly start, DateOnly end) => Rendered.Period(start, end, TaxPeriodStatus.Open, TaxReturnNextStep.File);

    /// <summary>The check of a period in which every booked cent is in the ledger, but for <paramref name="stray"/>.</summary>
    private static string Out(decimal booked, int documents, decimal stray = 0m) =>
        Rendered.Check(ReconciliationReturnsModule.Out, booked, null, booked, booked + stray, 0m, stray, 0.01m * documents, stray == 0m);

    private static string OutTotal(decimal booked, decimal ledger) => Rendered.Total(ReconciliationReturnsModule.Out, booked, 0m, booked, ledger);

    private static string OutRow(decimal opening, decimal movement, decimal closing, decimal ledger, decimal taxDateDifference) =>
        Rendered.Accounts(ReconciliationReturnsModule.Out, OutAccounts, -1m, opening, movement, 0m, closing, ledger, taxDateDifference);

    [Fact]
    public async Task SRE10a_months_then_quarters_from_a_day_inside_a_quarter_keep_the_october_quarter_and_its_difference()
    {
        // [SCENARIO] SRE10a: monthly, and quarterly from 1 August. August and September start no quarter and are no months of
        // the version in force, so their 72.00 and 96.00 are in no period: they show as the tax date difference.
        var kernel = await BooksAsync();

        var june = await ReadAsync(kernel, OffBoundary, Day(6, 1), Day(12, 31));
        var august = await ReadAsync(kernel, OffBoundary, Day(8, 1), Day(12, 31));

        Assert.Equal(
            [
                Open(Day(6, 1), Day(6, 30)), Out(24m, 1),
                Open(Day(7, 1), Day(7, 31)), Out(48m, 1),
                Open(Day(10, 1), Day(12, 31)), Out(264m, 2, stray: 5m),
                OutTotal(336m, 341m),
                OutRow(0m, 509m, 509m, 341m, 168m),
                Rendered.Reconciles(false),
            ],
            Rendered.Of(june));
        Assert.Equal(
            [
                Open(Day(10, 1), Day(12, 31)), Out(264m, 2, stray: 5m),
                OutTotal(264m, 269m),
                OutRow(240m, 269m, 509m, 269m, 0m),
                Rendered.Reconciles(false),
            ],
            Rendered.Of(august));
    }

    [Fact]
    public async Task SRE10b_months_then_quarters_from_a_quarters_first_day_have_no_gap()
    {
        // [SCENARIO] SRE10b: monthly, and quarterly from 1 July.
        var report = await ReadAsync(await BooksAsync(), OnBoundary, Day(6, 1), Day(12, 31));

        Assert.Equal(
            [
                Open(Day(6, 1), Day(6, 30)), Out(24m, 1),
                Open(Day(7, 1), Day(9, 30)), Out(216m, 3),
                Open(Day(10, 1), Day(12, 31)), Out(264m, 2, stray: 5m),
                OutTotal(504m, 509m),
                OutRow(0m, 509m, 509m, 509m, 0m),
                Rendered.Reconciles(false),
            ],
            Rendered.Of(report));
    }

    [Fact]
    public async Task SRE10c_quarters_then_months_from_a_day_inside_a_quarter_count_no_day_twice()
    {
        // [SCENARIO] SRE10c: quarterly, and monthly from 1 August. The July quarter runs to its end, so August and September are
        // in it, not months of their own, also when the range starts on 1 August: the quarter then starts before it.
        var kernel = await BooksAsync();

        var june = await ReadAsync(kernel, Shorter, Day(6, 1), Day(12, 31));
        var august = await ReadAsync(kernel, Shorter, Day(8, 1), Day(12, 31));

        string[] months = [Open(Day(10, 1), Day(10, 31)), Out(120m, 1), Open(Day(11, 1), Day(11, 30)), Out(144m, 1, stray: 5m), Open(Day(12, 1), Day(12, 31)), Out(0m, 0)];
        Assert.Equal(
            [Open(Day(7, 1), Day(9, 30)), Out(216m, 3), .. months, OutTotal(480m, 485m), OutRow(24m, 485m, 509m, 485m, 0m), Rendered.Reconciles(false)],
            Rendered.Of(june));
        Assert.Equal(
            [.. months, OutTotal(264m, 269m), OutRow(240m, 269m, 509m, 269m, 0m), Rendered.Reconciles(false)],
            Rendered.Of(august));
    }

    [Theory]
    [InlineData(OffBoundary, "2026-01-01 2026-02-01 2026-03-01 2026-04-01 2026-05-01 2026-06-01 2026-07-01 2026-10-01 2027-01-01 2027-04-01")]
    [InlineData(OnBoundary, "2026-01-01 2026-02-01 2026-03-01 2026-04-01 2026-05-01 2026-06-01 2026-07-01 2026-10-01 2027-01-01 2027-04-01")]
    [InlineData(Shorter, "2026-01-01 2026-04-01 2026-07-01 2026-10-01 2026-11-01 2026-12-01 2027-01-01 2027-02-01 2027-03-01 2027-04-01 2027-05-01 2027-06-01")]
    public async Task SRE10_every_range_has_the_returns_periods_that_start_in_it_each_as_its_page_shows_it(string returnCode, string starts)
    {
        var kernel = await BooksAsync();
        var periods = starts.Split(' ').Select(Date).ToArray();
        var end = Day(6, 30, 2027);

        var whole = await ReadAsync(kernel, returnCode, periods[0], end);

        Assert.Equal(periods, Starts(whole));
        Assert.All(whole.Periods.Zip(whole.Periods.Skip(1)), p => Assert.True(p.First.End < p.Second.Start, $"{p.First.Start:yyyy-MM-dd} ends on {p.First.End:yyyy-MM-dd}, in the next period."));
        Assert.Equal(await PagesAsync(Reader(kernel), whole), whole.Periods.SelectMany(Rendered.Of));

        // The periods are the return's, whichever month the range starts in.
        for (var from = periods[0]; from <= periods[^1]; from = from.AddMonths(1))
        {
            Assert.Equal(periods.Where(p => p >= from), Starts(await ReadAsync(kernel, returnCode, from, end)));
        }
    }

    [Fact]
    public async Task SRE10_a_range_between_the_last_month_and_the_first_quarter_has_no_period()
    {
        var report = await ReadAsync(await BooksAsync(), OffBoundary, Day(8, 1), Day(9, 30));

        Assert.Equal([Rendered.Reconciles(false), Rendered.NoPeriod], Rendered.Of(report));
    }

    [Fact]
    public async Task SRE10_the_limit_counts_the_periods_of_both_lengths()
    {
        // Seven months of 2026, its last quarter, and the four quarters of each of 2027 to 2030: 24 periods.
        var kernel = await BooksAsync();

        var report = await ReadAsync(kernel, OffBoundary, Day(1, 1), Day(12, 31, 2030));
        var refused = await RefusedAsync(() => ReadAsync(kernel, OffBoundary, Day(1, 1), Day(1, 1, 2031)));

        Assert.Equal((24, Day(10, 1, 2030)), (report.Periods.Count, report.Periods[^1].Start));
        Assert.Equal(("vat.reconciliation-range-too-long", "24"), (refused.Code, refused.Args?.GetValueOrDefault("max")));
    }
}
