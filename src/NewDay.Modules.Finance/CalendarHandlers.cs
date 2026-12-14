using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// Handlers of company calendars (spec services J1–J5). A calendar is a versioned record: every save is a new version
/// in the kernel's change log. The core knows no holidays: a holiday set is valid when an installed module answers
/// the slot <see cref="WorkingCalendars.PublicHolidays"/> for it.
/// </summary>
internal static class CalendarHandlers
{
    /// <summary>
    /// The year the holiday set check asks the slot about: a set is known when a provider answers it for this year. A
    /// provider may answer null for a year it has no data for (spec services open question 24), so a set answered only
    /// for other years is refused here, and a read that needs a later year shows its figure as unavailable.
    /// </summary>
    private const int ProbeYear = 2000;

    public static Decision Create(CreateCalendar c, IReadContext reads)
    {
        if (!Rules.CompanyExists(reads))
        {
            return Decision.Refuse(Rules.CompanyNotFound());
        }

        var errors = new List<TypedError>();
        if (!Rules.IsCode(c.Code))
        {
            errors.Add(new TypedError(
                FinanceErrors.CalendarCodeInvalid,
                $"'{c.Code}' is not a valid calendar code: 1–20 characters, A–Z, 0–9, '.', '-' or '_'.",
                "code",
                "code-format"));
        }

        CheckName(c.Name, errors);
        CheckWorkingDays(c.WorkingDays, errors);
        CheckHours(c.HoursPerDay, errors);
        CheckHolidaySet(c.HolidaySet, reads, errors);
        if (Rules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var stream = FinanceStreams.Calendar(reads.Context.Company, c.Code);
        if (reads.Get<CalendarState>(stream) is not null)
        {
            return Decision.Refuse(new TypedError(
                FinanceErrors.CalendarExists,
                $"Calendar {c.Code} already exists.",
                "code",
                "calendar-unique",
                new SuggestedCommand(Rules.Name<UpdateCalendar>(), "Change the existing calendar instead.")));
        }

        return Decision.Save(stream, new CalendarState(c.Code, c.Name, Weekdays(c.WorkingDays), c.HoursPerDay, c.HolidaySet, Days(c.NonWorkingDays), 1));
    }

    public static Decision Update(UpdateCalendar c, IReadContext reads)
    {
        if (!Rules.CompanyExists(reads))
        {
            return Decision.Refuse(Rules.CompanyNotFound());
        }

        var stream = Rules.IsCode(c.Code) ? FinanceStreams.Calendar(reads.Context.Company, c.Code) : default;
        var state = Rules.IsCode(c.Code) ? reads.Get<CalendarState>(stream) : null;
        if (state is null)
        {
            return Decision.Refuse(NotFound(c.Code, "code"));
        }

        var errors = new List<TypedError>();
        if (c.Name is not null)
        {
            CheckName(c.Name, errors);
        }

        if (c.WorkingDays is not null)
        {
            CheckWorkingDays(c.WorkingDays, errors);
        }

        if (c.HoursPerDay is { } hours)
        {
            CheckHours(hours, errors);
        }

        if (c.HolidaySet is { Value: { } set })
        {
            CheckHolidaySet(set, reads, errors);
        }

        if (c.ExpectedVersion is { } expected && expected != state.Version)
        {
            errors.Add(new TypedError(
                FinanceErrors.CalendarVersionConflict,
                string.Create(CultureInfo.InvariantCulture, $"Calendar {state.Code} is at version {state.Version}, not {expected}; reload it and apply the change again."),
                "expectedVersion",
                "version-current"));
        }

        if (Rules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var next = state with
        {
            Name = c.Name ?? state.Name,
            WorkingDays = c.WorkingDays is null ? state.WorkingDays : Weekdays(c.WorkingDays),
            HoursPerDay = c.HoursPerDay ?? state.HoursPerDay,
            HolidaySet = c.HolidaySet is null ? state.HolidaySet : c.HolidaySet.Value,
            NonWorkingDays = c.NonWorkingDays is null ? state.NonWorkingDays : Days(c.NonWorkingDays),
        };

        return Same(next, state) ? Decision.None : Decision.Save(stream, next with { Version = state.Version + 1 });
    }

    /// <summary>The refusal for a calendar the company does not have, suggesting <c>calendar.create</c>.</summary>
    /// <param name="code">The calendar code.</param>
    /// <param name="field">The field that named it.</param>
    internal static TypedError NotFound(string? code, string field) => new(
        FinanceErrors.CalendarNotFound,
        $"Calendar '{code}' does not exist.",
        field,
        "calendar-exists",
        new SuggestedCommand(Rules.Name<CreateCalendar>(), "Create the calendar first."));

    private static bool Same(CalendarState a, CalendarState b) =>
        a.Name == b.Name
        && a.WorkingDays.SequenceEqual(b.WorkingDays)
        && a.HoursPerDay == b.HoursPerDay
        && a.HolidaySet == b.HolidaySet
        && a.NonWorkingDays.SequenceEqual(b.NonWorkingDays);

    private static void CheckName(string? name, List<TypedError> errors)
    {
        if (Rules.IsBlank(name))
        {
            errors.Add(new TypedError(FinanceErrors.CalendarNameRequired, "The calendar needs a name.", "name", "name-required"));
        }
    }

    private static void CheckWorkingDays(IReadOnlyList<DayOfWeek>? days, List<TypedError> errors)
    {
        if (days is null || days.Count == 0 || days.Any(d => !Enum.IsDefined(d)) || days.Distinct().Count() != days.Count)
        {
            errors.Add(new TypedError(
                FinanceErrors.CalendarWorkingDaysInvalid,
                "A calendar needs at least one working weekday, each once.",
                "workingDays",
                "working-days-valid"));
        }
    }

    private static void CheckHours(decimal hours, List<TypedError> errors)
    {
        if (hours <= 0m || hours > 24m || decimal.Round(hours, 2) != hours)
        {
            errors.Add(new TypedError(
                FinanceErrors.CalendarHoursInvalid,
                "Hours per working day must be more than 0 and at most 24, with at most 2 decimals.",
                "hoursPerDay",
                "hours-per-day-valid"));
        }
    }

    private static void CheckHolidaySet(string? set, IReadContext reads, List<TypedError> errors)
    {
        if (set is null)
        {
            return;
        }

        if (Rules.IsBlank(set) || reads.Provide(WorkingCalendars.PublicHolidays, new PublicHolidayRequest(set, ProbeYear)) is null)
        {
            errors.Add(new TypedError(
                FinanceErrors.CalendarHolidaySetUnknown,
                $"No installed module knows the holiday set '{set}'.",
                "holidaySet",
                "holiday-set-known"));
        }
    }

    /// <summary>Working weekdays in calendar order, Monday first.</summary>
    private static DayOfWeek[] Weekdays(IReadOnlyList<DayOfWeek> days) => [.. days.Distinct().OrderBy(d => ((int)d + 6) % 7)];

    private static DateOnly[] Days(IReadOnlyList<DateOnly>? days) => days is null ? [] : [.. days.Distinct().Order()];
}
