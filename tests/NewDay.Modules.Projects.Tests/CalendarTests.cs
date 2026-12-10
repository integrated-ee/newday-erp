using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// Spec services §1 (J1–J5, #61): company calendars as versioned finance records, public holidays from the holiday set's
/// provider (Estonian holidays in Localization.EE), and working days and hours.
/// </summary>
public sealed class CalendarTests
{
    private static DateOnly[] Holidays2026 => [.. EstonianHolidays.For(2026).Select(h => h.Date)];

    /// <summary>Calendars are finance: these scenarios run without the projects module.</summary>
    private static IModule[] FinanceModules() => [new FinanceModule(), new SalesModule(), new NewDay.Localization.EU.EuLocalizationModule(), new EstonianLocalizationModule()];

    private static Scenario WithPack() => Scenario.For(FinanceModules()).GivenExecuted(NewCompany(), ApplyPack());

    private static CalendarState Standard(string? holidaySet = EstonianHolidays.SetCode, IReadOnlyList<DateOnly>? nonWorking = null) =>
        new(ProjectsTestData.Standard, "Standard week", MondayToFriday, 8m, holidaySet, nonWorking ?? [], 1);

    // --- J1, J2 --------------------------------------------------------------------------------------

    [Fact]
    public void J1_a_calendar_is_a_versioned_record_with_exactly_its_values_and_no_events()
    {
        var result = WithPack().When(NewCalendar());

        result.ThenNoEvents();
        var saved = Assert.Single(result.Executed.Records);
        Assert.Equal(FinanceStreams.Calendar(Company, ProjectsTestData.Standard), saved.Record);
        Assert.Equal(1L, saved.Version);
        Assert.Equal(Json(Standard()), Json(Calendar(result.Kernel)));
    }

    [Fact]
    public void J1_non_working_days_are_kept_in_date_order_each_once()
    {
        var result = WithPack().When(NewCalendar() with { NonWorkingDays = [Dec31, new DateOnly(2026, 12, 28), Dec31] });

        Assert.Equal([new DateOnly(2026, 12, 28), Dec31], Calendar(result.Kernel)!.NonWorkingDays);
    }

    [Fact]
    public void J2_every_calendar_error_of_one_command_comes_together()
    {
        var bad = new CreateCalendar(Id(), "std week", " ", [], 0m, "XX");

        var result = WithPack().When(bad);

        result.ThenRefused(FinanceErrors.CalendarCodeInvalid, "code")
            .ThenRefused(FinanceErrors.CalendarNameRequired, "name")
            .ThenRefused(FinanceErrors.CalendarWorkingDaysInvalid, "workingDays")
            .ThenRefused(FinanceErrors.CalendarHoursInvalid, "hoursPerDay")
            .ThenRefused(FinanceErrors.CalendarHolidaySetUnknown, "holidaySet");
    }

    [Theory]
    [InlineData("24.5")]
    [InlineData("7.555")]
    [InlineData("-8")]
    public void J2_hours_per_day_must_be_above_0_at_most_24_with_2_decimals(string hours) =>
        WithPack()
            .When(NewCalendar() with { HoursPerDay = decimal.Parse(hours, System.Globalization.CultureInfo.InvariantCulture) })
            .ThenRefused(FinanceErrors.CalendarHoursInvalid, "hoursPerDay");

    [Fact]
    public void J2_24_hours_and_7_5_hours_are_valid() =>
        WithPack().GivenExecuted(NewCalendar("DAY24") with { HoursPerDay = 24m }).When(NewCalendar("HALF") with { HoursPerDay = 7.5m }).ThenNoEvents();

    [Fact]
    public void J2_a_weekday_twice_is_refused() =>
        WithPack()
            .When(NewCalendar() with { WorkingDays = [DayOfWeek.Monday, DayOfWeek.Monday] })
            .ThenRefused(FinanceErrors.CalendarWorkingDaysInvalid, "workingDays");

    [Fact]
    public void J2_an_existing_code_is_refused_suggesting_calendar_update()
    {
        var result = WithPack().GivenExecuted(NewCalendar()).When(NewCalendar());

        result.ThenRefused(FinanceErrors.CalendarExists, "code");
        Assert.Equal("calendar.update", Error(result, FinanceErrors.CalendarExists).Suggestion?.Command);
    }

    [Fact]
    public void J2_a_holiday_set_no_provider_knows_is_refused_but_no_set_at_all_is_fine()
    {
        WithPack().When(NewCalendar(holidaySet: "XX")).ThenRefused(FinanceErrors.CalendarHolidaySetUnknown, "holidaySet");
        WithPack().When(NewCalendar(holidaySet: null)).ThenNoEvents();
    }

    [Fact]
    public void J2_without_the_Estonian_module_the_set_EE_is_unknown()
    {
        // [SCENARIO] Country neutrality: the core knows no holiday set, so set "EE" exists only when Localization.EE answers it.
        Scenario.For(new FinanceModule())
            .GivenExecuted(NewCompany())
            .When(NewCalendar())
            .ThenRefused(FinanceErrors.CalendarHolidaySetUnknown, "holidaySet");
    }

    // --- J3 --------------------------------------------------------------------------------------

    [Fact]
    public void J3_the_Estonian_public_holidays_of_2026_in_date_order()
    {
        DateOnly[] expected =
        [
            new(2026, 1, 1), new(2026, 2, 24), new(2026, 4, 3), new(2026, 4, 5), new(2026, 5, 1), new(2026, 5, 24),
            new(2026, 6, 23), new(2026, 6, 24), new(2026, 8, 20), new(2026, 12, 24), new(2026, 12, 25), new(2026, 12, 26),
        ];

        var holidays = EstonianHolidays.For(2026);

        Assert.Equal(expected, holidays.Select(h => h.Date).ToArray());
        Assert.All(holidays, h => Assert.False(string.IsNullOrWhiteSpace(h.Name)));
    }

    [Fact]
    public void J3_the_movable_holidays_follow_Easter_in_2027()
    {
        var dates = EstonianHolidays.For(2027).Select(h => h.Date).ToArray();

        Assert.Equal(12, dates.Length);
        Assert.Contains(new DateOnly(2027, 3, 26), dates); // Good Friday
        Assert.Contains(new DateOnly(2027, 3, 28), dates); // Easter Sunday
        Assert.Contains(new DateOnly(2027, 5, 16), dates); // Pentecost
        Assert.DoesNotContain(new DateOnly(2027, 4, 3), dates);
        Assert.Contains(new DateOnly(2027, 2, 24), dates);
    }

    // --- J4 --------------------------------------------------------------------------------------

    [Fact]
    public void J4_November_2026_has_21_working_days_and_168_hours()
    {
        var from = new DateOnly(2026, 11, 1);
        var to = Nov30;

        Assert.Equal(21, WorkingCalendars.WorkingDays(Standard(), Holidays2026, from, to));
        Assert.Equal(168m, WorkingCalendars.WorkingHours(Standard(), Holidays2026, from, to));
    }

    [Fact]
    public void J4_December_2026_loses_24_and_25_December_but_not_the_Saturday_26th_twice()
    {
        // [SCENARIO] 23 weekdays; holidays 24 (Thu) and 25 (Fri) Dec are working weekdays, 26 Dec is a Saturday. A count
        // of weekdays minus holidays would give 20 days (160 h).
        var from = new DateOnly(2026, 12, 1);

        Assert.Equal(21, WorkingCalendars.WorkingDays(Standard(), Holidays2026, from, Dec31));
        Assert.Equal(168m, WorkingCalendars.WorkingHours(Standard(), Holidays2026, from, Dec31));
        Assert.Equal(184m, WorkingCalendars.WorkingHours(Standard(holidaySet: null), [], from, Dec31));
    }

    [Fact]
    public void J4_a_company_non_working_day_on_a_weekday_counts_once_and_one_on_a_Sunday_not_at_all()
    {
        var from = new DateOnly(2026, 12, 1);

        Assert.Equal(160m, WorkingCalendars.WorkingHours(Standard(nonWorking: [Dec31]), Holidays2026, from, Dec31));
        Assert.Equal(168m, WorkingCalendars.WorkingHours(Standard(nonWorking: [new DateOnly(2026, 12, 27)]), Holidays2026, from, Dec31));
        Assert.Equal(168m, WorkingCalendars.WorkingHours(Standard(nonWorking: [new DateOnly(2026, 12, 24)]), Holidays2026, from, Dec31));
    }

    [Fact]
    public void J4_working_days_and_hours_per_day_come_from_the_calendar()
    {
        // A four-day week of 10 h: Mondays to Thursdays of November 2026 are 17 days.
        var fourDays = new CalendarState("FOUR", "Four-day week", [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday], 10m, null, [], 1);

        Assert.Equal(17, WorkingCalendars.WorkingDays(fourDays, [], new DateOnly(2026, 11, 1), Nov30));
        Assert.Equal(170m, WorkingCalendars.WorkingHours(fourDays, [], new DateOnly(2026, 11, 1), Nov30));
    }

    [Fact]
    public void J4_single_days()
    {
        Assert.True(WorkingCalendars.IsWorkingDay(Standard(), Holidays2026, Nov2));
        Assert.False(WorkingCalendars.IsWorkingDay(Standard(), Holidays2026, new DateOnly(2026, 11, 7)));
        Assert.False(WorkingCalendars.IsWorkingDay(Standard(), Holidays2026, new DateOnly(2026, 12, 24)));
        Assert.True(WorkingCalendars.IsWorkingDay(Standard(holidaySet: null), [], new DateOnly(2026, 12, 24)));
        Assert.Equal(1, WorkingCalendars.WorkingDays(Standard(), Holidays2026, Nov2, Nov2));
        Assert.Equal(0m, WorkingCalendars.WorkingHours(Standard(), Holidays2026, new DateOnly(2026, 11, 7), new DateOnly(2026, 11, 8)));
    }

    // --- J5 --------------------------------------------------------------------------------------

    [Fact]
    public void J5_updates_make_versions_and_left_out_members_are_kept()
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(FinanceModules()));
        Given(kernel, TestContexts.Default, [NewCompany(), ApplyPack(), NewCalendar()]);

        var v2 = Run(kernel, new UpdateCalendar(Id(), ProjectsTestData.Standard, NonWorkingDays: [Dec31]));
        Assert.Equal(2L, Assert.Single(v2.Records).Version);
        Assert.Equal(Json(Standard(nonWorking: [Dec31]) with { Version = 2 }), Json(Calendar(kernel)));

        var v3 = Run(kernel, new UpdateCalendar(Id(), ProjectsTestData.Standard, HolidaySet: Optional.Clear<string?>()));
        Assert.Equal(3L, Assert.Single(v3.Records).Version);
        Assert.Equal(Json(Standard(holidaySet: null, nonWorking: [Dec31]) with { Version = 3 }), Json(Calendar(kernel)));

        var unchanged = Run(kernel, new UpdateCalendar(Id(), ProjectsTestData.Standard, Name: "Standard week", HoursPerDay: 8m));
        Assert.Empty(unchanged.Records);
        Assert.Equal(3L, Calendar(kernel)!.Version);
    }

    [Fact]
    public void J5_a_stale_expected_version_and_an_unknown_calendar_are_refused()
    {
        var stale = WithPack()
            .GivenExecuted(NewCalendar(), new UpdateCalendar(Id(), ProjectsTestData.Standard, Name: "Office week"))
            .When(new UpdateCalendar(Id(), ProjectsTestData.Standard, HoursPerDay: 7.5m, ExpectedVersion: 1));
        stale.ThenRefused(FinanceErrors.CalendarVersionConflict, "expectedVersion");

        var unknown = WithPack().When(new UpdateCalendar(Id(), "NONE", Name: "x"));
        unknown.ThenRefused(FinanceErrors.CalendarNotFound, "code");
        Assert.Equal("calendar.create", Error(unknown, FinanceErrors.CalendarNotFound).Suggestion?.Command);
    }

    [Fact]
    public void J5_an_update_is_checked_like_a_create()
    {
        WithPack().GivenExecuted(NewCalendar())
            .When(new UpdateCalendar(Id(), ProjectsTestData.Standard, HolidaySet: Optional.Of("XX")))
            .ThenRefused(FinanceErrors.CalendarHolidaySetUnknown, "holidaySet");
        WithPack().GivenExecuted(NewCalendar())
            .When(new UpdateCalendar(Id(), ProjectsTestData.Standard, WorkingDays: []))
            .ThenRefused(FinanceErrors.CalendarWorkingDaysInvalid, "workingDays");
    }
}
