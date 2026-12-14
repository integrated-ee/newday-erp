using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// Spec services *Invariants* for #297: "Capacity is the calendar's working hours" and "The month window". Random
/// calendars (working weekdays, hours per day, set EE or none, company days off around the two months) and random
/// todays are put on one resource's calendar with <c>calendar.update</c>, and the record is read through the resource
/// record read as the read surface runs it. The oracle counts days on its own and takes the holidays from
/// <see cref="EstonianHolidays.For"/>, not from the slot.
/// </summary>
public sealed class ResourceCapacityPropertyTests
{
    private const string Prop = "PROP";

    private static readonly Guid R8 = new("00000000-0000-4000-8000-0000000000a8");

    private static readonly decimal[] HoursPool = [0.25m, 1m, 4m, 7.5m, 8m, 12.75m, 24m];

    private static readonly DayOfWeek[] AllDays = Enum.GetValues<DayOfWeek>();

    private sealed record CalendarSample(IReadOnlyList<DayOfWeek> WorkingDays, decimal HoursPerDay, bool WithSet, DateOnly Today, IReadOnlyList<int> DayOffOffsets)
    {
        public override string ToString() => FormattableString.Invariant(
            $"today {Today:yyyy-MM-dd}, days [{string.Join(",", WorkingDays)}], {HoursPerDay} h, set {(WithSet ? "EE" : "none")}, offsets [{string.Join(",", DayOffOffsets)}]");
    }

    /// <summary>A non-empty set of weekdays, each once.</summary>
    private static readonly Gen<DayOfWeek[]> WorkingDaysGen =
        Gen.Bool.Array[7].Where(flags => flags.Any(f => f)).Select(flags => AllDays.Where((_, i) => flags[i]).ToArray());

    /// <summary>A today in the years EE answers, so that next month exists and is answered too (≤ 9998).</summary>
    private static readonly Gen<DateOnly> TodayGen =
        Gen.Frequency(
            (3, Gen.Int[new DateOnly(2020, 1, 1).DayNumber, new DateOnly(2035, 12, 31).DayNumber]),
            (1, Gen.Int[new DateOnly(EstonianHolidays.FirstYear, 1, 1).DayNumber, new DateOnly(9998, 12, 31).DayNumber]))
        .Select(DateOnly.FromDayNumber);

    private static readonly Gen<CalendarSample> SampleGen =
        Gen.Select(WorkingDaysGen, Gen.OneOf(HoursPool), Gen.Bool, TodayGen, Gen.Int[-3, 64].Array[0, 6],
            (days, hours, withSet, today, offsets) => new CalendarSample(days, hours, withSet, today, offsets));

    private static DateOnly FirstOfMonth(DateOnly day) => new(day.Year, day.Month, 1);

    private static DateOnly LastOfMonth(DateOnly day) => new(day.Year, day.Month, DateTime.DaysInMonth(day.Year, day.Month));

    private static InMemoryKernel NewPropertyKernel() =>
        NewKernel(
            new CreateCalendar(Id(), Prop, "Property calendar", MondayToFriday, 8m, EstonianHolidays.SetCode),
            new CreateResource(Id(), R8, "Property person", 30.00m, 80.00m, Prop));

    private static async Task<ResourceView> ReadAsync(InMemoryKernel kernel, DateOnly today)
    {
        var reader = Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == ProjectReadNames.Resource);
        var scope = new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel, new ExplainService(kernel.Catalog, kernel)) { Today = today, Committed = kernel };
        var snapshot = await reader.Read(scope, R8.ToString("D"), Ct);
        Assert.NotNull(snapshot);
        return Assert.IsType<ResourceView>(snapshot.Values);
    }

    /// <summary>The month row the spec defines, counted day by day.</summary>
    private static (DateOnly From, DateOnly To, int Days, int Holidays, int DaysOff, decimal Hours) Oracle(
        DateOnly month, IReadOnlyCollection<DayOfWeek> workingDays, decimal hoursPerDay, bool withSet, IReadOnlyCollection<DateOnly> daysOff)
    {
        var from = FirstOfMonth(month);
        var to = LastOfMonth(month);
        var holidays = withSet ? EstonianHolidays.For(from.Year).Select(h => h.Date).ToHashSet() : [];
        int days = 0, publicHolidays = 0, companyDaysOff = 0;
        for (var day = from; day <= to; day = day.AddDays(1))
        {
            if (!workingDays.Contains(day.DayOfWeek))
            {
                continue;
            }

            if (holidays.Contains(day))
            {
                publicHolidays++;
            }
            else if (daysOff.Contains(day))
            {
                companyDaysOff++;
            }
            else
            {
                days++;
            }
        }

        return (from, to, days, publicHolidays, companyDaysOff, hoursPerDay * days);
    }

    [Fact]
    public async Task Capacity_is_the_calendars_working_hours_for_any_calendar_and_any_today()
    {
        // [PROPERTY] Spec invariant "Capacity is the calendar's working hours (#297)": each of the two rows has hours =
        // WorkingCalendars.WorkingHours over its month with the set's holidays = hours per day × workingDays, and
        // workingDays + publicHolidays + companyDaysOff = the month's working weekdays. Two reads of the same state at the
        // same today give the same rows.
        var kernel = NewPropertyKernel();

        await SampleGen.SampleAsync(
            async sample =>
            {
                var first = FirstOfMonth(sample.Today);
                var daysOff = sample.DayOffOffsets.Select(first.AddDays).Distinct().Order().ToArray();
                Run(kernel, new UpdateCalendar(
                    Id(),
                    Prop,
                    WorkingDays: sample.WorkingDays,
                    HoursPerDay: sample.HoursPerDay,
                    HolidaySet: Optional.Of(sample.WithSet ? EstonianHolidays.SetCode : null),
                    NonWorkingDays: daysOff));
                var calendar = Calendar(kernel, Prop)!;

                var view = await ReadAsync(kernel, sample.Today);
                var again = await ReadAsync(kernel, sample.Today);

                Assert.Null(view.CapacityProblem);
                Assert.Equal(sample.WithSet ? EstonianHolidays.SetCode : null, view.HolidaySet);
                Assert.NotNull(view.Capacity);
                Assert.Equal(2, view.Capacity.Count);
                Assert.Equal(Json(view.Capacity), Json(again.Capacity));

                var months = new[] { sample.Today, LastOfMonth(sample.Today).AddDays(1) };
                for (var i = 0; i < 2; i++)
                {
                    var row = view.Capacity[i];
                    var expected = Oracle(months[i], sample.WorkingDays, sample.HoursPerDay, sample.WithSet, daysOff);
                    Assert.Equal(expected, (row.From, row.To, row.WorkingDays, row.PublicHolidays, row.CompanyDaysOff, row.Hours));

                    var holidays = sample.WithSet ? EstonianHolidays.For(row.From.Year).Select(h => h.Date).ToArray() : [];
                    Assert.Equal(WorkingCalendars.WorkingHours(calendar, holidays, row.From, row.To), row.Hours);
                    Assert.Equal(calendar.HoursPerDay * row.WorkingDays, row.Hours);

                    var workingWeekdays = 0;
                    for (var day = row.From; day <= row.To; day = day.AddDays(1))
                    {
                        workingWeekdays += sample.WorkingDays.Contains(day.DayOfWeek) ? 1 : 0;
                    }

                    Assert.Equal(workingWeekdays, row.WorkingDays + row.PublicHolidays + row.CompanyDaysOff);
                }
            },
            iter: 150,
            threads: 1,
            print: s => s.ToString());
    }

    [Fact]
    public async Task The_month_window_is_this_month_and_the_next_for_any_today()
    {
        // [PROPERTY] Spec invariant "The month window (#297)": row 1 runs from the first to the last day of today's month;
        // row 2 starts the day after row 1 ends and runs to the last day of that month. December into January of the next
        // year, February with 28 or 29 days, 30- and 31-day months. A calendar without a set needs no slot, so any year
        // up to 9998 is read.
        var kernel = NewPropertyKernel();
        Run(kernel, new UpdateCalendar(Id(), Prop, HolidaySet: Optional.Of((string?)null)));

        var edges = Gen.OneOf(
            Gen.Int[1, 9998].Select(y => new DateOnly(y, 12, 31)),
            Gen.Int[1, 9998].Select(y => new DateOnly(y, 1, 31)),
            Gen.Int[1, 9998].Select(y => new DateOnly(y, 2, DateTime.DaysInMonth(y, 2))),
            Gen.Int[1, 9998].Select(y => new DateOnly(y, 3, 1)));
        var todays = Gen.Frequency(
            (3, Gen.Int[DateOnly.MinValue.DayNumber, new DateOnly(9998, 12, 31).DayNumber].Select(DateOnly.FromDayNumber)),
            (1, edges));

        await todays.SampleAsync(
            async today =>
            {
                var view = await ReadAsync(kernel, today);

                Assert.Null(view.CapacityProblem);
                Assert.NotNull(view.Capacity);
                Assert.Equal(2, view.Capacity.Count);
                var (first, second) = (view.Capacity[0], view.Capacity[1]);
                Assert.Equal(new DateOnly(today.Year, today.Month, 1), first.From);
                Assert.Equal(new DateOnly(today.Year, today.Month, DateTime.DaysInMonth(today.Year, today.Month)), first.To);
                Assert.Equal(first.To.AddDays(1), second.From);
                Assert.Equal(1, second.From.Day);
                Assert.Equal(today.Month == 12 ? (today.Year + 1, 1) : (today.Year, today.Month + 1), (second.From.Year, second.From.Month));
                Assert.Equal(new DateOnly(second.From.Year, second.From.Month, DateTime.DaysInMonth(second.From.Year, second.From.Month)), second.To);
            },
            iter: 300,
            threads: 1);
    }

    [Theory]
    [InlineData("2028-02-10", "2028-02-29", "2028-03-31")]
    [InlineData("2027-02-10", "2027-02-28", "2027-03-31")]
    [InlineData("2028-01-31", "2028-01-31", "2028-02-29")]
    [InlineData("2027-04-30", "2027-04-30", "2027-05-31")]
    [InlineData("9998-12-31", "9998-12-31", "9999-01-31")]
    public async Task The_month_window_at_its_edges(string today, string firstTo, string secondTo)
    {
        // The invariant's named cases: leap and common February (as this month and as next month), 30- and 31-day months,
        // and December 9998 into January 9999.
        var kernel = NewPropertyKernel();
        Run(kernel, new UpdateCalendar(Id(), Prop, HolidaySet: Optional.Of((string?)null)));

        var view = await ReadAsync(kernel, Day(today));

        Assert.Equal([Day(firstTo), Day(secondTo)], view.Capacity!.Select(r => r.To).ToArray());
        Assert.Equal(Day(firstTo).AddDays(1), view.Capacity![1].From);
    }
}
