using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// docs/specs/year-end-close.md decision 12 (review M6), increment B (#71): <c>FiscalYears.Containing(reads, company,
/// date)</c> is finance's pure lookup of the fiscal year that contains a date. The ledger finds the previous year with
/// <c>start − 1</c>, the next with <c>end + 1</c>, and checks that <c>start</c> is a year's first day by comparing it with
/// the result's start, so it never computes <c>start.Year ± 1</c>. These tests pin the lookup on calendar and offset years,
/// on the edges of a year, before the first year and after the last.
/// </summary>
public sealed class FiscalYearContainingTests
{
    private static InMemoryKernel Kernel(DateOnly firstYearStart, params DateOnly[] moreYears)
    {
        var kernel = new InMemoryKernel(new FinanceModule(), new MadeUpCountries());
        var created = kernel.Execute(TestContexts.Default, CommandPlan.Of(new CreateCompany(Id(), Company.Value, "Demo Ltd", "12345678", "EUR", Country, firstYearStart)));
        Assert.True(created.Committed, KernelJson.Canonical(created.Errors));
        foreach (var start in moreYears)
        {
            var opened = kernel.Execute(TestContexts.Default, CommandPlan.Of(new OpenFiscalYear(Id(), start)));
            Assert.True(opened.Committed, KernelJson.Canonical(opened.Errors));
        }

        return kernel;
    }

    private static FiscalYearState? Containing(InMemoryKernel kernel, DateOnly date) =>
        kernel.ReadCommittedAsync(TestContexts.Default, reads => FiscalYears.Containing(reads, Company, date), TestContext.Current.CancellationToken).GetAwaiter().GetResult();

    [Theory]
    [InlineData("2026-01-01")]
    [InlineData("2026-06-15")]
    [InlineData("2026-12-31")]
    public void A_date_inside_a_calendar_year_gives_that_year(string date)
    {
        var kernel = Kernel(new DateOnly(2026, 1, 1), new DateOnly(2027, 1, 1));

        Assert.Equal(new FiscalYearState(new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31)), Containing(kernel, Day(date)));
    }

    [Fact]
    public void The_day_after_a_year_end_is_in_the_next_year_and_the_day_before_a_start_in_the_previous()
    {
        // The ledger's neighbour lookups: end + 1 and start − 1.
        var kernel = Kernel(new DateOnly(2026, 1, 1), new DateOnly(2027, 1, 1), new DateOnly(2025, 1, 1));

        Assert.Equal(new FiscalYearState(new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31)), Containing(kernel, new DateOnly(2026, 12, 31).AddDays(1)));
        Assert.Equal(new FiscalYearState(new DateOnly(2025, 1, 1), new DateOnly(2025, 12, 31)), Containing(kernel, new DateOnly(2026, 1, 1).AddDays(-1)));
    }

    [Theory]
    [InlineData("2025-12-31")] // before the first year: no year (YE10's "no 2025 unless stated")
    [InlineData("2028-01-01")] // after the last opened year
    [InlineData("2030-01-01")] // YE26: far outside
    public void A_date_outside_every_opened_year_gives_null(string date)
    {
        var kernel = Kernel(new DateOnly(2026, 1, 1), new DateOnly(2027, 1, 1));

        Assert.Null(Containing(kernel, Day(date)));
    }

    [Fact]
    public void An_offset_fiscal_year_is_found_from_any_of_its_days_and_its_start_is_not_a_calendar_year_start()
    {
        // A company whose first year starts 1 Jul 2025: 2025-07-01 … 2026-06-30. A wrong lookup by start.Year would put
        // 1 Feb 2026 in a year starting 2026.
        var kernel = Kernel(new DateOnly(2025, 7, 1), new DateOnly(2026, 7, 1));
        var first = new FiscalYearState(new DateOnly(2025, 7, 1), new DateOnly(2026, 6, 30));

        Assert.Equal(first, Containing(kernel, new DateOnly(2026, 2, 1)));
        Assert.Equal(first, Containing(kernel, new DateOnly(2026, 6, 30)));
        Assert.Equal(new FiscalYearState(new DateOnly(2026, 7, 1), new DateOnly(2027, 6, 30)), Containing(kernel, new DateOnly(2026, 7, 1)));
        Assert.Null(Containing(kernel, new DateOnly(2025, 6, 30)));
    }

    [Fact]
    public void A_date_that_is_not_a_year_start_still_finds_its_year_so_the_caller_can_tell_the_difference()
    {
        // YE26: year-end.close start 2026-02-01 is refused year-not-found because Containing(2026-02-01).Start is
        // 2026-01-01, not 2026-02-01.
        var kernel = Kernel(new DateOnly(2026, 1, 1));

        var year = Containing(kernel, new DateOnly(2026, 2, 1));

        Assert.NotNull(year);
        Assert.NotEqual(new DateOnly(2026, 2, 1), year.Start);
        Assert.Equal(new DateOnly(2026, 1, 1), year.Start);
    }
}
