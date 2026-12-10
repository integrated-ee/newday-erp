using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>
/// Spec docs/specs/slice-4/reporting.md R28 and R79 (review of #88: these answered 500): dates before 1900, a null
/// dimension filter and a bucket bound past 36,500 days are typed refusals, never an exception from date arithmetic.
/// </summary>
public sealed class BadInputTests
{
    private static readonly DateTimeOffset KnownAt = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    private static async Task<TypedErrorView> Refused<T>(Task<T> read, string code)
    {
        var refused = await Assert.ThrowsAsync<ReportException>(() => read);
        var error = SingleError(refused, code);
        return new(error.Code, error.Field);
    }

    private sealed record TypedErrorView(string Code, string? Field);

    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(1899, 12, 31)]
    public async Task R28_a_period_starting_before_1900_is_refused(int year, int month, int day)
    {
        var reports = Reports(WithEntries());
        var from = new DateOnly(year, month, day);

        Assert.Equal("from", (await Refused(reports.RunAsync(StandardReports.TrialBalance, Period(from, D(3, 31), KnownAt), Ct), ReportingErrors.PeriodInvalid)).Field);
        Assert.Equal("from", (await Refused(reports.GlDetailAsync(new GlDetailRequest(from, D(3, 31), KnownAt: KnownAt), Ct), ReportingErrors.PeriodInvalid)).Field);
        Assert.Equal("to", (await Refused(reports.RunAsync(StandardReports.BalanceSheet, Period(null, from, KnownAt), Ct), ReportingErrors.PeriodInvalid)).Field);
    }

    [Fact]
    public async Task R28_a_period_from_1_January_1900_is_fine()
    {
        var tb = await Run(WithEntries(), StandardReports.TrialBalance, Period(new DateOnly(1900, 1, 1), D(3, 31), KnownAt));
        Assert.Equal(1240.00m, Amount(tb, "ACCOUNTS:1200", "CLOSING"));
        Assert.Equal(0m, Amount(tb, "ACCOUNTS:1200", "OPENING"));
    }

    [Fact]
    public async Task R28_a_null_dimension_filter_is_refused_with_its_index()
    {
        var reports = Reports(WithEntries());
        var parameters = new ReportParameters(D(3, 1), D(3, 31), KnownAt, [new DimensionFilter("DEPT", "ADMIN"), null!]);

        Assert.Equal("dimensions[1]", (await Refused(reports.RunAsync(StandardReports.TrialBalance, parameters, Ct), ReportingErrors.DimensionNotFound)).Field);
        Assert.Equal("dimensions[1]", (await Refused(reports.PreviewAsync(Pl(), parameters, Ct), ReportingErrors.DimensionNotFound)).Field);
        Assert.Equal(
            "dimensions[0]",
            (await Refused(reports.GlDetailAsync(new GlDetailRequest(D(3, 1), D(3, 31), KnownAt: KnownAt, Dimensions: [null!]), Ct), ReportingErrors.DimensionNotFound)).Field);
    }

    [Fact]
    public async Task R79_a_bucket_bound_past_36500_days_is_refused_and_36500_is_fine()
    {
        var kernel = AgedTestData.NewKernel();
        var reports = AgedTestData.Reports(kernel);

        foreach (var buckets in new[] { new[] { 30, int.MaxValue }, [36_501] })
        {
            var refused = await Refused(reports.AgedAsync(new AgedRequest(AgedKind.Receivables, AgedTestData.Nov(30), buckets), Ct), ReportingErrors.BucketsInvalid);
            Assert.Equal("buckets", refused.Field);
        }

        var wide = await reports.AgedAsync(new AgedRequest(AgedKind.Receivables, AgedTestData.Nov(30), [30, 36_500]), Ct);
        Assert.Equal(["not-due", "1-30", "31-36500", "over-36500"], wide.Buckets.Select(b => b.Code));
    }

    [Fact]
    public async Task R79_an_as_of_date_before_1900_is_refused()
    {
        var reports = AgedTestData.Reports(AgedTestData.NewKernel());
        var refused = await Refused(reports.AgedAsync(new AgedRequest(AgedKind.Receivables, new DateOnly(1, 1, 1)), Ct), ReportingErrors.PeriodInvalid);
        Assert.Equal("asOf", refused.Field);
    }
}
