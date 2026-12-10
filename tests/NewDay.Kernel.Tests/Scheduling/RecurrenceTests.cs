namespace NewDay.Kernel.Tests.Scheduling;

/// <summary>
/// Spec X18–X19: a recurrence is a 5-field cron read in an IANA time zone, with cron's daylight-saving
/// behaviour. Pure: no clock.
/// </summary>
public sealed class RecurrenceTests
{
    private static DateTimeOffset Utc(int year, int month, int day, int hour, int minute = 0) => new(year, month, day, hour, minute, 0, TimeSpan.Zero);

    [Fact]
    public void X18_weekdays_at_17_berlin_skip_the_weekend_and_are_16_00Z_in_november()
    {
        // [SCENARIO] X18: Fri 6 Nov and Mon 9 Nov 2026, nothing on Sat 7 or Sun 8; Berlin is UTC+1 in November.
        var occurrences = Recurrences.Between(new Recurrence("0 17 * * 1-5", "Europe/Berlin"), Utc(2026, 11, 6, 0), Utc(2026, 11, 9, 23, 59));

        Assert.Equal([Utc(2026, 11, 6, 16), Utc(2026, 11, 9, 16)], occurrences);
    }

    [Fact]
    public void X18_the_same_local_time_is_an_hour_earlier_in_utc_in_summer()
    {
        // [SCENARIO] 16:30 in Tallinn is 13:30Z in July (UTC+3) and 14:30Z in November (UTC+2).
        var recurrence = new Recurrence("30 16 * * 1-5", "Europe/Tallinn");

        Assert.Equal([Utc(2026, 7, 1, 13, 30)], Recurrences.Between(recurrence, Utc(2026, 7, 1, 0), Utc(2026, 7, 1, 23, 59)));
        Assert.Equal([Utc(2026, 11, 9, 14, 30)], Recurrences.Between(recurrence, Utc(2026, 11, 9, 0), Utc(2026, 11, 9, 23, 59)));
    }

    [Fact]
    public void X18_the_start_is_exclusive_and_the_end_inclusive()
    {
        // [SCENARIO] The runner asks for occurrences after the last recorded one up to now: the last recorded
        // occurrence must not come back, and one exactly at now is due.
        var recurrence = new Recurrence("0 17 * * 1-5", "Europe/Berlin");

        Assert.Equal([Utc(2026, 11, 10, 16)], Recurrences.Between(recurrence, Utc(2026, 11, 9, 16), Utc(2026, 11, 10, 16)));
        Assert.Empty(Recurrences.Between(recurrence, Utc(2026, 11, 9, 16), Utc(2026, 11, 10, 15, 59)));
    }

    [Fact]
    public void X19_a_fixed_time_repeated_when_the_clock_goes_back_runs_once_at_the_first()
    {
        // [SCENARIO] X19: on 25 Oct 2026 Tallinn goes from 04:00 summer time back to 03:00, so 03:30 happens at
        // 00:30Z and again at 01:30Z. A daily job runs once, at the first (summer time).
        var occurrences = Recurrences.Between(new Recurrence("30 3 * * *", "Europe/Tallinn"), Utc(2026, 10, 24, 12), Utc(2026, 10, 26, 12));

        Assert.Equal([Utc(2026, 10, 25, 0, 30), Utc(2026, 10, 26, 1, 30)], occurrences);
    }

    [Fact]
    public void X19_a_fixed_time_skipped_when_the_clock_goes_forward_runs_when_the_gap_ends()
    {
        // [SCENARIO] X19: on 29 Mar 2026 Tallinn jumps from 03:00 to 04:00 at 01:00Z; 03:30 does not exist, and
        // the job runs at 04:00 summer time (01:00Z) rather than being skipped.
        var occurrences = Recurrences.Between(new Recurrence("30 3 * * *", "Europe/Tallinn"), Utc(2026, 3, 28, 12), Utc(2026, 3, 30, 12));

        Assert.Equal([Utc(2026, 3, 29, 1, 0), Utc(2026, 3, 30, 0, 30)], occurrences);
    }

    [Fact]
    public void Every_minute_gives_every_minute()
    {
        var occurrences = Recurrences.Between(new Recurrence("* * * * *", "UTC"), Utc(2026, 11, 9, 10), Utc(2026, 11, 9, 10, 3));

        Assert.Equal([Utc(2026, 11, 9, 10, 1), Utc(2026, 11, 9, 10, 2), Utc(2026, 11, 9, 10, 3)], occurrences);
    }

    [Fact]
    public void The_local_date_of_an_occurrence_is_read_in_the_schedules_zone()
    {
        // [SCENARIO] 23:30Z on 9 Nov is already 10 Nov in Tallinn: an import's rate date comes from the local date.
        var tallinn = new Recurrence("30 1 * * *", "Europe/Tallinn");

        Assert.Equal(new DateOnly(2026, 11, 10), Recurrences.LocalDate(tallinn, Utc(2026, 11, 9, 23, 30)));
        Assert.Equal(new DateOnly(2026, 11, 9), Recurrences.LocalDate(new Recurrence("30 1 * * *", "UTC"), Utc(2026, 11, 9, 23, 30)));
    }

    [Theory]
    [InlineData("0 17 * * 1-5", "Europe/Berlin")]
    [InlineData("*/15 * * * *", "UTC")]
    [InlineData("0 0 1 * *", "Europe/Tallinn")]
    public void Valid_recurrences_have_no_problems(string cron, string zone) =>
        Assert.Empty(Recurrences.Validate(new Recurrence(cron, zone)));

    [Fact]
    public void Problems_name_the_field_under_the_given_prefix()
    {
        var problems = Recurrences.Validate(new Recurrence("61 * * * *", "Mars/Base"), "steps[0].recurrence");

        Assert.Contains(problems, p => p.Code == ScheduleErrorCodes.InvalidRecurrence && p.Field == "steps[0].recurrence.cron");
        Assert.Contains(problems, p => p.Code == ScheduleErrorCodes.InvalidTimeZone && p.Field == "steps[0].recurrence.timeZone");
    }
}
