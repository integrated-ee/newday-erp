using System.Globalization;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// Spec services §12 "The rule lives once, in Finance" (#297): <see cref="WorkingCalendars.TryHolidays"/> answers the
/// public holiday dates of the calendar's set from <c>from</c> to <c>to</c>, asked of the slot year by year; empty for a
/// calendar without a set; null when the slot answers null for any of those years. <see cref="WorkingCalendars.Holidays"/>
/// (an unanswered year is no holidays) stays as it is for handlers (open question 24). The finance core names no
/// country: a toy module answers set <c>T-{year}</c> for every year up to that year and null after, with three holidays a
/// year (1 Jan, a weekday in March that moves with the year, 24 Dec).
/// </summary>
public sealed class TryHolidaysTests
{
    private static readonly DayOfWeek[] Weekdays = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday];

    private static CalendarState Calendar(string? set) => new("WEEK", "Week", Weekdays, 8m, set, [], 1);

    /// <summary>The set answered for every year up to <paramref name="lastYear"/>.</summary>
    private static string Set(int lastYear) => "T-" + lastYear.ToString(CultureInfo.InvariantCulture);

    private static DateOnly[] ToyHolidays(int year) => [new(year, 1, 1), new(year, 3, 10 + (year % 7)), new(year, 12, 24)];

    private static readonly Lazy<InMemoryKernel> Kernel = new(() => new InMemoryKernel(ModuleCatalog.Build([new FinanceModule(), new ToyHolidayModule()])));

    private static IReadOnlyCollection<DateOnly>? Try(CalendarState calendar, DateOnly from, DateOnly to) =>
        Kernel.Value.ReadCommittedAsync(TestContexts.Default, reads => WorkingCalendars.TryHolidays(calendar, from, to, reads), TestContext.Current.CancellationToken).GetAwaiter().GetResult();

    private static IReadOnlyCollection<DateOnly> Holidays(CalendarState calendar, DateOnly from, DateOnly to) =>
        Kernel.Value.ReadCommittedAsync(TestContexts.Default, reads => WorkingCalendars.Holidays(calendar, from, to, reads), TestContext.Current.CancellationToken).GetAwaiter().GetResult();

    private static DateOnly[] InRange(IEnumerable<DateOnly> dates, DateOnly from, DateOnly to) => [.. dates.Where(d => d >= from && d <= to).Distinct().Order()];

    [Fact]
    public void A_calendar_without_a_set_has_no_holidays_and_that_is_an_answer_not_null()
    {
        // §12: "empty for a calendar without a set" — it needs no slot, so it is never unavailable.
        var holidays = Try(Calendar(null), Day("2026-12-01"), Day("2027-01-31"));

        Assert.NotNull(holidays);
        Assert.Empty(holidays);
    }

    [Fact]
    public void Both_years_answered_gives_the_holidays_of_the_range()
    {
        // December 2026 and January 2027 touch two years; both are answered by T-2027.
        var from = Day("2026-12-01");
        var to = Day("2027-01-31");

        var holidays = Try(Calendar(Set(2027)), from, to);

        Assert.NotNull(holidays);
        Assert.All(holidays, d => Assert.InRange(d, from, to));
        Assert.Equal([Day("2026-12-24"), Day("2027-01-01")], InRange(holidays, from, to));
        Assert.All(holidays, d => Assert.Contains(d, ToyHolidays(d.Year)));
    }

    [Fact]
    public void A_year_the_slot_does_not_answer_makes_the_answer_null()
    {
        // §12: "null when the slot answers null for any of those years": T-2026 does not answer 2027.
        Assert.Null(Try(Calendar(Set(2026)), Day("2026-12-01"), Day("2027-01-31")));
    }

    [Fact]
    public void A_range_inside_the_answered_years_is_answered_even_when_the_next_year_is_not()
    {
        // Only the years the range touches are asked: November–December 2026 with T-2026 is answered.
        var from = Day("2026-11-01");
        var to = Day("2026-12-31");

        var holidays = Try(Calendar(Set(2026)), from, to);

        Assert.NotNull(holidays);
        Assert.All(holidays, d => Assert.InRange(d, from, to));
        Assert.Equal([Day("2026-12-24")], InRange(holidays, from, to));
    }

    [Fact]
    public void A_set_no_installed_module_knows_is_null_while_Holidays_reads_it_as_none()
    {
        // Open question 24: TryHolidays says "not available"; Holidays keeps treating an unknown set as no holidays.
        var calendar = Calendar("NOBODY");
        var from = Day("2026-12-01");
        var to = Day("2027-01-31");

        Assert.Null(Try(calendar, from, to));
        Assert.Empty(Holidays(calendar, from, to));
    }

    [Fact]
    public void Holidays_stays_as_it_is_an_unanswered_year_is_no_holidays_for_handlers()
    {
        // Open question 24: WorkingCalendars.Holidays is unchanged: 2026 answered, 2027 not -> 2026's holidays, no null.
        var from = Day("2026-12-01");
        var to = Day("2027-01-31");

        Assert.Equal([Day("2026-12-24")], InRange(Holidays(Calendar(Set(2026)), from, to), from, to));
    }

    [Fact]
    public void TryHolidays_and_WorkingHours_give_the_calendars_hours()
    {
        // The read calls TryHolidays and then WorkingHours with its answer (§12): December 2026 has 23 weekdays, 24 Dec
        // (Thursday) is a toy holiday -> 22 days, 176 h.
        var calendar = Calendar(Set(2026));
        var from = Day("2026-12-01");
        var to = Day("2026-12-31");

        var holidays = Try(calendar, from, to);

        Assert.NotNull(holidays);
        Assert.All(holidays, d => Assert.InRange(d, from, to));
        Assert.Equal(22, WorkingCalendars.WorkingDays(calendar, holidays, from, to));
        Assert.Equal(176m, WorkingCalendars.WorkingHours(calendar, holidays, from, to));
    }

    [Fact]
    public void TryHolidays_is_null_exactly_when_a_touched_year_is_unanswered_and_otherwise_agrees_with_Holidays()
    {
        // [PROPERTY] For any range (up to three years) and any last answered year: null iff some year from from.Year to
        // to.Year is after the last answered year; otherwise the holidays in the range are those Holidays gives and the
        // toy module's dates, and every date returned is one of the set's holidays.
        var gen = Gen.Select(Gen.Int[new DateOnly(1990, 1, 1).DayNumber, new DateOnly(2040, 12, 31).DayNumber], Gen.Int[0, 1100], Gen.Int[1988, 2043], Gen.Bool);

        gen.Sample(
            (start, length, lastYear, withSet) =>
            {
                var from = DateOnly.FromDayNumber(start);
                var to = from.AddDays(length);
                var calendar = Calendar(withSet ? Set(lastYear) : null);

                var holidays = Try(calendar, from, to);

                if (!withSet)
                {
                    Assert.NotNull(holidays);
                    Assert.Empty(holidays);
                    return;
                }

                if (to.Year > lastYear)
                {
                    Assert.Null(holidays);
                    return;
                }

                Assert.NotNull(holidays);
                Assert.All(holidays, d => Assert.InRange(d, from, to));
                var expected = InRange(Enumerable.Range(from.Year, to.Year - from.Year + 1).SelectMany(ToyHolidays), from, to);
                Assert.Equal(expected, InRange(holidays, from, to));
                Assert.Equal(expected, InRange(Holidays(calendar, from, to), from, to));
                Assert.All(holidays, d => Assert.Contains(d, ToyHolidays(d.Year)));
            },
            iter: 300,
            threads: 1);
    }

    /// <summary>Answers set <c>T-{year}</c> for every year up to that year and null after; other sets pass on.</summary>
    private sealed class ToyHolidayModule : IModule
    {
        public string Name => "toyholidays";

        public void Register(IModuleBuilder builder) => builder.Provide(WorkingCalendars.PublicHolidays, new Provider());

        private sealed class Provider : IChainedProvider<PublicHolidayRequest, IReadOnlyList<PublicHoliday>?>
        {
            public IReadOnlyList<PublicHoliday>? Provide(PublicHolidayRequest request, IReadOnlyList<PublicHoliday>? previous, IReadContext reads)
            {
                if (!request.HolidaySet.StartsWith("T-", StringComparison.Ordinal) || !int.TryParse(request.HolidaySet.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out var lastYear))
                {
                    return previous;
                }

                return request.Year <= lastYear ? [.. ToyHolidays(request.Year).Select(d => new PublicHoliday(d, "Toy holiday"))] : null;
            }
        }
    }
}
