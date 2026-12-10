namespace NewDay.Kernel.Postgres.Tests;

/// <summary>#26 the pure period rules both kernels and modules use: Find, Check, FirstOpenOnOrAfter and the calendar fold.</summary>
public sealed class PeriodCalendarTests
{
    private const string Post = "ledger-test.post-document";
    private const string Other = "ledger-test.post-split";

    private static readonly DateOnly Sep1 = new(2026, 9, 1);
    private static readonly DateOnly Sep30 = new(2026, 9, 30);
    private static readonly DateOnly Oct1 = new(2026, 10, 1);
    private static readonly DateOnly Oct15 = new(2026, 10, 15);
    private static readonly DateOnly Oct31 = new(2026, 10, 31);
    private static readonly DateOnly Nov1 = new(2026, 11, 1);
    private static readonly DateOnly Nov30 = new(2026, 11, 30);
    private static readonly DateOnly Jan1 = new(2027, 1, 1);
    private static readonly DateOnly Jan31 = new(2027, 1, 31);

    private static AccountingPeriod Period(DateOnly start, DateOnly end, PeriodStatus status, params string[] allowed) => new(start, end, status, allowed);

    /// <summary>September closed, October soft-closed for <see cref="Post"/>, November open, December missing, January open.</summary>
    private static PeriodCalendar Calendar() => new(
    [
        Period(Sep1, Sep30, PeriodStatus.Closed),
        Period(Oct1, Oct31, PeriodStatus.SoftClosed, Post),
        Period(Nov1, Nov30, PeriodStatus.Open),
        Period(Jan1, Jan31, PeriodStatus.Open),
    ]);

    [Fact]
    public void Find_returns_the_period_covering_a_date_with_both_ends_inclusive()
    {
        // [SCENARIO] Start and End are both inclusive (AccountingPeriod docs): the first and the last
        // day belong to the period, the day after does not.
        var calendar = Calendar();

        Assert.Equal(Nov1, calendar.Find(Nov1)?.Start);
        Assert.Equal(Nov1, calendar.Find(Nov30)?.Start);
        Assert.Equal(Oct1, calendar.Find(Oct31)?.Start);
        Assert.Null(calendar.Find(new DateOnly(2026, 12, 1)));
        Assert.Null(calendar.Find(new DateOnly(2026, 8, 31)));
    }

    [Fact]
    public void A_null_calendar_allows_everything()
    {
        // [SCENARIO] A company with no periods has no period restriction.
        Assert.Equal(new PeriodVerdict(true, null, null, null, null), PeriodCalendar.Check(null, Oct15, Post));
    }

    [Fact]
    public void A_date_in_an_open_period_is_allowed()
    {
        // [SCENARIO] FirstOpenOnOrAfter is null when allowed (PeriodVerdict docs).
        Assert.Equal(new PeriodVerdict(true, PeriodStatus.Open, Nov1, Nov30, null), PeriodCalendar.Check(Calendar(), Nov1.AddDays(4), Other));
    }

    [Fact]
    public void A_date_in_a_closed_period_is_refused_and_points_to_the_next_open_period_skipping_soft_closed_ones()
    {
        // [SCENARIO] September is closed; October after it is only soft-closed, which is not open, so
        // the first open date is 1 November.
        Assert.Equal(
            new PeriodVerdict(false, PeriodStatus.Closed, Sep1, Sep30, Nov1),
            PeriodCalendar.Check(Calendar(), new DateOnly(2026, 9, 20), Post));
    }

    [Fact]
    public void A_soft_closed_period_allows_only_listed_commands()
    {
        // [SCENARIO] Soft close lets the listed adjustment command post and refuses the rest.
        Assert.Equal(new PeriodVerdict(true, PeriodStatus.SoftClosed, Oct1, Oct31, null), PeriodCalendar.Check(Calendar(), Oct15, Post));
        Assert.Equal(new PeriodVerdict(false, PeriodStatus.SoftClosed, Oct1, Oct31, Nov1), PeriodCalendar.Check(Calendar(), Oct15, Other));
    }

    [Fact]
    public void A_date_no_period_covers_is_refused_once_the_company_has_periods()
    {
        // [SCENARIO] December is missing: refused, no covering period, and the next open date is
        // 1 January. After January nothing is open, so there is no suggestion date.
        Assert.Equal(new PeriodVerdict(false, null, null, null, Jan1), PeriodCalendar.Check(Calendar(), new DateOnly(2026, 12, 10), Post));
        Assert.Equal(new PeriodVerdict(false, null, null, null, null), PeriodCalendar.Check(Calendar(), new DateOnly(2027, 2, 1), Post));
    }

    [Fact]
    public void FirstOpenOnOrAfter_is_the_date_itself_without_a_calendar_or_in_an_open_period()
    {
        // [SCENARIO] A reversal of an entry whose period is open posts on the original date.
        Assert.Equal(Oct15, PeriodCalendar.FirstOpenOnOrAfter(null, Oct15));
        Assert.Equal(Nov30, PeriodCalendar.FirstOpenOnOrAfter(Calendar(), Nov30));
    }

    [Fact]
    public void FirstOpenOnOrAfter_otherwise_is_the_start_of_the_next_open_period_or_null()
    {
        // [SCENARIO] "The reversal posts in the first open period": from closed September, from
        // soft-closed October and from uncovered December the next open start; after the last open
        // period, none.
        var calendar = Calendar();

        Assert.Equal(Nov1, PeriodCalendar.FirstOpenOnOrAfter(calendar, new DateOnly(2026, 9, 2)));
        Assert.Equal(Nov1, PeriodCalendar.FirstOpenOnOrAfter(calendar, Oct15));
        Assert.Equal(Jan1, PeriodCalendar.FirstOpenOnOrAfter(calendar, new DateOnly(2026, 12, 24)));
        Assert.Null(PeriodCalendar.FirstOpenOnOrAfter(calendar, new DateOnly(2027, 2, 1)));
        Assert.Equal(Sep1, PeriodCalendar.FirstOpenOnOrAfter(calendar with { Periods = [Period(Sep1, Sep30, PeriodStatus.Open)] }, new DateOnly(2026, 8, 1)));
    }

    [Fact]
    public void Apply_folds_period_events_into_a_calendar_ordered_by_start()
    {
        // [SCENARIO] The calendar projection: opened periods are kept ordered by start whatever the
        // order they were opened in; soft-close records the allowed commands; close and reopen clear them.
        PeriodCalendar? calendar = null;
        foreach (var e in new Event[]
        {
            new PeriodOpened(Nov1, Nov30),
            new PeriodOpened(Sep1, Sep30),
            new PeriodOpened(Oct1, Oct31),
            new PeriodSoftClosed(Oct1, [Post]),
            new PeriodSoftClosed(Sep1, [Post]),
            new PeriodClosed(Sep1),
            new PeriodClosed(Nov1),
            new PeriodReopened(Nov1),
        })
        {
            calendar = PeriodCalendar.Apply(calendar, e);
        }

        var expected = new PeriodCalendar(
        [
            Period(Sep1, Sep30, PeriodStatus.Closed),
            Period(Oct1, Oct31, PeriodStatus.SoftClosed, Post),
            Period(Nov1, Nov30, PeriodStatus.Open),
        ]);
        Assert.Equal(Canon.Json(expected), Canon.Json(calendar));
    }

    [Fact]
    public void Apply_ignores_events_that_are_not_period_events()
    {
        // [SCENARIO] Projections return the state unchanged for events they do not handle.
        var calendar = Calendar();

        Assert.Equal(Canon.Json(calendar), Canon.Json(PeriodCalendar.Apply(calendar, new DocumentPosted("D1", Oct15, 1m, null))));
        Assert.Null(PeriodCalendar.Apply(null, new DocumentPosted("D1", Oct15, 1m, null)));
    }
}
