using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// Creates a company calendar (spec services J1–J2): the working weekdays, the hours of a working day, the public
/// holidays of a holiday set and the company's own non-working days. Resources plan and capacity against it; due
/// dates and MRP will too. A versioned record (<see cref="FinanceStreams.Calendar"/>), version 1, no events.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">1–20 characters: uppercase letters, digits, '.', '-' or '_'; unique per company.</param>
/// <param name="Name">The calendar's name; required.</param>
/// <param name="WorkingDays">The working weekdays; at least one, each once.</param>
/// <param name="HoursPerDay">Hours of a working day: more than 0, at most 24, at most 2 decimals.</param>
/// <param name="HolidaySet">
/// The holiday set whose public holidays are non-working days, e.g. the code a country pack answers on
/// <see cref="WorkingCalendars.PublicHolidays"/>; null for none. A set no installed provider knows is refused.
/// </param>
/// <param name="NonWorkingDays">The company's own non-working days (e.g. a company day off); null or empty for none.</param>
[ContractName("calendar.create")]
[Keywords("en", "new calendar")]
[Keywords("et", "uus kalender")]
[Label("en", "Create calendar")]
[Label("et", "Loo kalender")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CreateCalendar(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "Working days"), Label("et", "Tööpäevad")] IReadOnlyList<DayOfWeek> WorkingDays,
    [Label("en", "Hours per day"), Label("et", "Tunde päevas"), Scale(2)] decimal HoursPerDay,
    [Label("en", "Holiday set"), Label("et", "Pühade komplekt")] string? HolidaySet = null,
    [Label("en", "Non-working days"), Label("et", "Puhkepäevad")] IReadOnlyList<DateOnly>? NonWorkingDays = null) : Command(CommandId);

/// <summary>
/// Changes a company calendar (spec services J5). A member left out (or null) keeps its value, except
/// <paramref name="HolidaySet"/>, which an explicit null clears; a list given replaces the stored one (an empty list of
/// non-working days clears them). An update that changes nothing saves nothing.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">The calendar.</param>
/// <param name="Name">The new name; null keeps it.</param>
/// <param name="WorkingDays">The new working weekdays; null keeps them.</param>
/// <param name="HoursPerDay">The new hours per working day; null keeps them.</param>
/// <param name="HolidaySet">Left out keeps the set; null clears it; a value sets it.</param>
/// <param name="NonWorkingDays">The new non-working days; null keeps them, empty clears them.</param>
/// <param name="ExpectedVersion">The version the caller looked at; null skips the check.</param>
[ContractName("calendar.update")]
[Label("en", "Change calendar")]
[Label("et", "Muuda kalendrit")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record UpdateCalendar(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood"), Reference(FinanceReadNames.Calendar)] string Code,
    [Label("en", "Name"), Label("et", "Nimi")] string? Name = null,
    [Label("en", "Working days"), Label("et", "Tööpäevad")] IReadOnlyList<DayOfWeek>? WorkingDays = null,
    [Label("en", "Hours per day"), Label("et", "Tunde päevas"), Scale(2)] decimal? HoursPerDay = null,
    [Label("en", "Holiday set"), Label("et", "Pühade komplekt")] Optional<string?>? HolidaySet = null,
    [Label("en", "Non-working days"), Label("et", "Puhkepäevad")] IReadOnlyList<DateOnly>? NonWorkingDays = null,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long? ExpectedVersion = null) : Command(CommandId);

/// <summary>A company calendar (record <see cref="FinanceStreams.Calendar"/>).</summary>
/// <param name="Code">The code.</param>
/// <param name="Name">The name.</param>
/// <param name="WorkingDays">The working weekdays, Monday first.</param>
/// <param name="HoursPerDay">Hours of a working day.</param>
/// <param name="HolidaySet">The holiday set, or null.</param>
/// <param name="NonWorkingDays">The company's own non-working days, in date order, each once.</param>
/// <param name="Version">The record version, from 1.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CalendarState(
    string Code,
    string Name,
    IReadOnlyList<DayOfWeek> WorkingDays,
    decimal HoursPerDay,
    string? HolidaySet,
    IReadOnlyList<DateOnly> NonWorkingDays,
    long Version);

/// <summary>A question to <see cref="WorkingCalendars.PublicHolidays"/>: the public holidays of a set in a year.</summary>
/// <param name="HolidaySet">The holiday set, e.g. a country pack's code.</param>
/// <param name="Year">The calendar year.</param>
public sealed record PublicHolidayRequest(string HolidaySet, int Year);

/// <summary>A public holiday.</summary>
/// <param name="Date">The day.</param>
/// <param name="Name">Its name in the pack's language.</param>
public sealed record PublicHoliday(DateOnly Date, string Name);

/// <summary>
/// Working days and hours of company calendars (spec services J4, J10). The core knows no holidays: they come from the
/// chained slot <see cref="PublicHolidays"/>, which a localization module answers for its holiday set.
/// </summary>
public static class WorkingCalendars
{
    /// <summary>
    /// The slot <c>finance.public-holidays</c>: for a holiday set and a year, the public holidays in date order, or null
    /// when no installed module knows the set or the provider has no data for that year (spec services open question 24).
    /// Each provider answers its own set and passes others on. Handlers read null as no holidays
    /// (<see cref="Holidays"/>); a read that must not show a figure without them uses <see cref="TryHolidays"/>.
    /// </summary>
    public static readonly ProviderSlot<PublicHolidayRequest, IReadOnlyList<PublicHoliday>?> PublicHolidays =
        ProviderSlot.Chained<PublicHolidayRequest, IReadOnlyList<PublicHoliday>?>("finance.public-holidays", _ => null);

    /// <summary>
    /// True when <paramref name="date"/> is a working day of <paramref name="calendar"/>: a working weekday that is not
    /// one of <paramref name="holidays"/> (the calendar's set's public holidays) and not a company non-working day.
    /// </summary>
    /// <param name="calendar">The calendar.</param>
    /// <param name="holidays">The public holiday dates of the calendar's set (empty for none).</param>
    /// <param name="date">The day.</param>
    public static bool IsWorkingDay(CalendarState calendar, IReadOnlyCollection<DateOnly> holidays, DateOnly date)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        ArgumentNullException.ThrowIfNull(holidays);
        return calendar.WorkingDays.Contains(date.DayOfWeek) && !holidays.Contains(date) && !calendar.NonWorkingDays.Contains(date);
    }

    /// <summary>The number of working days from <paramref name="from"/> to <paramref name="to"/>, both included.</summary>
    /// <param name="calendar">The calendar.</param>
    /// <param name="holidays">The public holiday dates of the calendar's set.</param>
    /// <param name="from">The first day.</param>
    /// <param name="to">The last day.</param>
    public static int WorkingDays(CalendarState calendar, IReadOnlyCollection<DateOnly> holidays, DateOnly from, DateOnly to)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        ArgumentNullException.ThrowIfNull(holidays);
        var days = 0;
        for (var day = from; day <= to; day = day.AddDays(1))
        {
            if (IsWorkingDay(calendar, holidays, day))
            {
                days++;
            }
        }

        return days;
    }

    /// <summary>The working hours from <paramref name="from"/> to <paramref name="to"/>, both included: hours per day × working days.</summary>
    /// <param name="calendar">The calendar.</param>
    /// <param name="holidays">The public holiday dates of the calendar's set.</param>
    /// <param name="from">The first day.</param>
    /// <param name="to">The last day.</param>
    public static decimal WorkingHours(CalendarState calendar, IReadOnlyCollection<DateOnly> holidays, DateOnly from, DateOnly to)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        return calendar.HoursPerDay * WorkingDays(calendar, holidays, from, to);
    }

    /// <summary>
    /// The public holiday dates of <paramref name="calendar"/>'s holiday set from <paramref name="from"/> to
    /// <paramref name="to"/>, asked of the slot <see cref="PublicHolidays"/> year by year (spec services §12); empty for a
    /// calendar without a set; null when the slot answers null for any of those years.
    /// </summary>
    /// <param name="calendar">The calendar.</param>
    /// <param name="from">The first day.</param>
    /// <param name="to">The last day.</param>
    /// <param name="reads">The read context.</param>
    /// <remarks>
    /// Only dates from <paramref name="from"/> to <paramref name="to"/> are returned. Years before the Gregorian calendar
    /// (1583) are not asked and contribute no holidays, as in <see cref="Holidays"/>. Unlike <see cref="Holidays"/>, an
    /// unanswered year is not read as "no holidays": a figure that needs the holidays must not be shown without them
    /// (spec services open question 24).
    /// </remarks>
    public static IReadOnlyCollection<DateOnly>? TryHolidays(CalendarState calendar, DateOnly from, DateOnly to, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        ArgumentNullException.ThrowIfNull(reads);
        if (calendar.HolidaySet is not { } set || to < from)
        {
            return [];
        }

        var dates = new HashSet<DateOnly>();
        foreach (var (_, holidays) in AskYears(set, from, to, reads))
        {
            if (holidays is null)
            {
                return null;
            }

            foreach (var holiday in holidays)
            {
                if (holiday.Date >= from && holiday.Date <= to)
                {
                    dates.Add(holiday.Date);
                }
            }
        }

        return dates;
    }

    /// <summary>
    /// The public holiday dates of <paramref name="calendar"/>'s holiday set from <paramref name="from"/> to
    /// <paramref name="to"/>, asked of the slot <see cref="PublicHolidays"/> year by year; empty without a set or when no
    /// installed module knows it.
    /// </summary>
    /// <param name="calendar">The calendar.</param>
    /// <param name="from">The first day.</param>
    /// <param name="to">The last day.</param>
    /// <param name="reads">The read context.</param>
    public static IReadOnlyCollection<DateOnly> Holidays(CalendarState calendar, DateOnly from, DateOnly to, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        ArgumentNullException.ThrowIfNull(reads);
        if (calendar.HolidaySet is not { } set || to < from)
        {
            return [];
        }

        var dates = new HashSet<DateOnly>();
        foreach (var (_, holidays) in AskYears(set, from, to, reads))
        {
            foreach (var holiday in holidays ?? [])
            {
                dates.Add(holiday.Date);
            }
        }

        return dates;
    }

    /// <summary>
    /// Asks the slot <see cref="PublicHolidays"/> for <paramref name="set"/> for each year from <paramref name="from"/>
    /// to <paramref name="to"/>, in order, lazily (a caller that stops early asks no further year). Years before the
    /// Gregorian calendar (1583) have no public holidays a provider can compute; they are not asked.
    /// </summary>
    private static IEnumerable<(int Year, IReadOnlyList<PublicHoliday>? Holidays)> AskYears(string set, DateOnly from, DateOnly to, IReadContext reads)
    {
        for (var year = Math.Max(from.Year, 1583); year <= to.Year; year++)
        {
            yield return (year, reads.Provide(PublicHolidays, new PublicHolidayRequest(set, year)));
        }
    }
}
