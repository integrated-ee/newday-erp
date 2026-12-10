using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Ledger.Tests.YearEnd.YearEndBooks;

namespace NewDay.Modules.Ledger.Tests.YearEnd;

/// <summary>
/// docs/specs/year-end-close.md §4 (increment B), YE40–YE44: a closed year takes no posting, its periods cannot be reopened
/// except by <c>year-end.reopen</c>'s own plan (the ledger validator on <c>period.reopen</c>), corrections post in the first
/// open period, and late cost goes to the next year.
/// </summary>
public sealed class ClosedYearTests
{
    private static PostJournal Journal(DateOnly date, string debit, string credit, decimal amount) =>
        new(Id(), date, "Correction", [new JournalLineInput(debit, amount), new JournalLineInput(credit, -amount)]);

    [Theory]
    [InlineData(12, 20)]
    [InlineData(3, 2)]
    public void YE40_postings_dated_in_the_closed_year_are_refused_period_closed_with_the_first_open_date(int month, int day)
    {
        // [SCENARIO] YE40: journal.post on 20 Dec 2026; a posting on 2 Mar 2026 (the spec's sales.post-invoice: the rule is
        // the kernel's period check, so a general journal proves it on this chart without a sales setup).
        var books = Closed();

        var outcome = books.When(Journal(D(month, day), Purchases, Bank, 10.00m));

        var error = Assert.Single(outcome.Errors, e => e.Code == PeriodErrorCodes.Closed);
        Assert.Equal(D(month, day).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), error.Args!["date"]);
        Assert.Equal("2027-01-01", error.Args["firstOpen"]);
    }

    [Theory]
    [InlineData(12)]
    [InlineData(3)]
    public void YE41_reopening_a_period_of_a_closed_year_is_refused_by_the_ledger_validator(int month)
    {
        // [SCENARIO] YE41: period.reopen 2026-12-01 and 2026-03-01.
        var books = Closed();

        var outcome = books.When(Reopen(month));

        var error = Assert.Single(outcome.Errors, e => e.Code == YearEndErrors.YearClosed);
        AssertError(error, YearEndErrors.YearClosed, "start", "year-open", "year-end.reopen", Year2026(("year", "2026-01-01")));
        Assert.Equal(PeriodStatus.Closed, books.PeriodStatusOf(MonthStart(month)));
    }

    [Fact]
    public void YE41_the_validator_refuses_in_simulation_too()
    {
        var books = Closed();

        var simulated = books.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(Reopen(12)));

        Assert.Contains(simulated.Errors, e => e.Code == YearEndErrors.YearClosed);
    }

    [Fact]
    public void YE41_a_period_reopen_inside_any_plan_is_refused_unless_year_end_reopened_came_first()
    {
        // decision 13 / validators: "the reopen plan's own period.reopen passes, because year-end.reopened came first". A
        // plan that reopens December first and then the year is refused at its first step.
        var books = Closed();

        var outcome = books.WhenPlan(new CommandPlan(Guid.NewGuid(), [Reopen(12), ReopenYear()]));

        Assert.False(outcome.Committed);
        Assert.Contains(outcome.Errors, e => e.Code == YearEndErrors.YearClosed);
        Assert.Equal(YearEndStatus.Closed, books.Status(Y2026));
    }

    [Fact]
    public void YE42_a_correction_of_a_closed_year_posts_on_the_first_open_date_and_leaves_2026_unchanged()
    {
        // [SCENARIO] YE42: GJ-1 posted 15 Nov 2026 (the spec's GJ-5); YE10; journal.reverse GJ-1. The reversal cannot be
        // dated in 2026 (period.closed, first open 1 Jan 2027) and posts on 1 Jan 2027.
        var books = Givens(closeThrough: 10);
        books.Given(Journal(D(11, 15), Purchases, Bank, 20.00m));
        books.Given(Close(11));
        books.Given(CloseYear());
        var before2026 = books.LedgerBalances(Y2026, Dec31);

        var inClosed = books.When(new ReverseJournal(Id(), "GJ-1", D(12, 20)));
        Assert.Equal("2027-01-01", Assert.Single(inClosed.Errors, e => e.Code == PeriodErrorCodes.Closed).Args!["firstOpen"]);

        var outcome = books.When(new ReverseJournal(Id(), "GJ-1", Y2027));

        Assert.True(outcome.Committed, Json(outcome.Errors));
        Assert.Equal(Y2027, Assert.Single(outcome.Executed.JournalEntries).PostingDate);
        Assert.Equal(before2026, books.LedgerBalances(Y2026, Dec31));
    }

    [Fact]
    public void YE43_late_cost_after_the_close_is_dated_on_the_first_open_day_of_2027()
    {
        // [SCENARIO] YE43 at the seam: a cost correction of a movement dated 20 Dec 2026 posts on
        // PeriodCalendar.EntryDate(calendar, 20 Dec, "cost.adjust") (costing COST21, decision 19). After the close that is
        // 1 Jan 2027; before it, 20 Dec itself.
        var books = Givens();
        var calendarBefore = books.Kernel.State<PeriodCalendar>(Periods.Calendar(Company));
        Assert.Equal(D(12, 20), PeriodCalendar.EntryDate(calendarBefore, D(12, 20), "cost.adjust"));

        books.Given(CloseYear());

        var calendar = books.Kernel.State<PeriodCalendar>(Periods.Calendar(Company));
        Assert.Equal(Y2027, PeriodCalendar.EntryDate(calendar, D(12, 20), "cost.adjust"));
    }

    [Fact]
    public void YE44_periods_of_an_open_year_after_a_closed_one_close_and_reopen_freely()
    {
        // [SCENARIO] YE44: the validator refuses only periods of closed years.
        var books = Closed();
        books.Given(Close(1, 2027));

        var outcome = books.When(Reopen(1, 2027));

        Assert.True(outcome.Committed, Json(outcome.Errors));
        Assert.Equal(PeriodStatus.Open, books.PeriodStatusOf(MonthStart(1, 2027)));
    }
}
