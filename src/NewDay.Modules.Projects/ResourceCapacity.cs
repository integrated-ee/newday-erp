using Microsoft.Extensions.Logging;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Projects;

/// <summary>
/// A resource's capacity this month and next as its record shows it (spec services §12, J81–J93), computed on every read
/// from the resource's calendar and the public holidays of the calendar's set (open question 21). Nothing is kept or
/// written: the figure is shown, never decided on (J92). The working-day rule lives in Finance
/// (<see cref="WorkingCalendars.TryHolidays"/>, <see cref="WorkingCalendars.WorkingDays"/>,
/// <see cref="WorkingCalendars.WorkingHours"/>); this class only picks the two months and counts what the rule took away.
/// </summary>
internal static partial class ResourceCapacity
{
    /// <summary>What the record shows: the rows (empty when there is a problem), the calendar's set and the problem.</summary>
    /// <param name="Rows">This month and next, or empty.</param>
    /// <param name="HolidaySet">The calendar's holiday set when the calendar was read, else null.</param>
    /// <param name="Problem">Why no capacity is shown, or null.</param>
    internal sealed record Answer(IReadOnlyList<ResourceCapacityView> Rows, string? HolidaySet, ResourceCapacityProblem? Problem);

    /// <summary>
    /// The capacity of <paramref name="resource"/> at the scope's today (§12 "How the read works"). With committed reads
    /// the calendar and its holidays come from one snapshot; without them the calendar comes from the scope's state and a
    /// calendar with a set cannot be answered. A failing provider or committed read is logged as a warning and answers
    /// <see cref="ResourceCapacityProblem.HolidaysUnavailable"/> (J93); cancellation is rethrown. In December 9999 only
    /// one row is returned (there is no next month).
    /// </summary>
    /// <param name="scope">The read scope.</param>
    /// <param name="resource">The resource, already read from the scope's state.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A failing holiday provider or committed read never fails the record read (J93, as Z26); cancellation is rethrown.")]
    public static async Task<Answer> ReadAsync(ReadScope scope, ResourceState resource, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(resource);
        var months = Months(scope.Today);
        var (from, to) = (months[0], LastDay(months[^1]));
        var stream = FinanceStreams.Calendar(scope.Company, resource.CalendarCode);

        var committed = scope.Committed
            ?? scope.State as ICommittedReads
            ?? scope.Services?.GetService(typeof(ICommittedReads)) as ICommittedReads;
        if (committed is null)
        {
            // §12 step 3: the slot cannot be asked, so only a calendar without a set is answered.
            if ((await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false))?.State is not CalendarState stored)
            {
                return new Answer([], null, ResourceCapacityProblem.CalendarNotFound);
            }

            return stored.HolidaySet is { } set
                ? new Answer([], set, ResourceCapacityProblem.HolidaysUnavailable)
                : new Answer(Rows(stored, [], months), null, null);
        }

        // Only the committed read (the calendar and the holiday provider) is guarded: a failure there is "holidays
        // unavailable" (J93); a bug in the arithmetic below fails the read instead of hiding behind that answer.
        CalendarState? calendar = null;
        IReadOnlyCollection<DateOnly>? holidays;
        try
        {
            holidays = await committed.ReadCommittedAsync(
                new CommandContext(scope.Tenant, scope.Company, new Actor("projects.read", ActorKind.System)),
                reads =>
                {
                    calendar = reads.Get<CalendarState>(stream);
                    return calendar is null ? null : WorkingCalendars.TryHolidays(calendar, from, to, reads);
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            if (scope.Services?.GetService(typeof(ILoggerFactory)) is ILoggerFactory factory)
            {
                LogHolidaysFailed(
                    factory.CreateLogger(typeof(ResourceCapacity).FullName!),
                    e,
                    resource.ResourceId,
                    resource.CalendarCode,
                    calendar is null ? "not read" : calendar.HolidaySet ?? "none");
            }

            return new Answer([], calendar?.HolidaySet, ResourceCapacityProblem.HolidaysUnavailable);
        }

        if (calendar is null)
        {
            return new Answer([], null, ResourceCapacityProblem.CalendarNotFound);
        }

        return holidays is null
            ? new Answer([], calendar.HolidaySet, ResourceCapacityProblem.HolidaysUnavailable)
            : new Answer(Rows(calendar, holidays, months), calendar.HolidaySet, null);
    }

    /// <summary>
    /// The first days of the month containing <paramref name="today"/> and of the next month (December's next month is
    /// January of the next year). In December of the last representable year there is no next month, so only one.
    /// In December 9999 only one row is returned.
    /// </summary>
    /// <param name="today">The read's today.</param>
    internal static DateOnly[] Months(DateOnly today)
    {
        var first = new DateOnly(today.Year, today.Month, 1);
        return first.Year == DateOnly.MaxValue.Year && first.Month == 12 ? [first] : [first, first.AddMonths(1)];
    }

    private static DateOnly LastDay(DateOnly first) => new(first.Year, first.Month, DateTime.DaysInMonth(first.Year, first.Month));

    private static ResourceCapacityView[] Rows(CalendarState calendar, IReadOnlyCollection<DateOnly> holidays, DateOnly[] months) =>
        [.. months.Select(m => Month(calendar, holidays, m))];

    /// <summary>
    /// One month's row: working days and hours by the finance rule; the public holidays and company days off it took away
    /// from the calendar's working weekdays (a day that is both counts once, as a public holiday).
    /// </summary>
    private static ResourceCapacityView Month(CalendarState calendar, IReadOnlyCollection<DateOnly> holidays, DateOnly from)
    {
        var to = LastDay(from);
        int publicHolidays = 0, companyDaysOff = 0;
        for (var day = from; day <= to; day = day.AddDays(1))
        {
            if (!calendar.WorkingDays.Contains(day.DayOfWeek))
            {
                continue;
            }

            if (holidays.Contains(day))
            {
                publicHolidays++;
            }
            else if (calendar.NonWorkingDays.Contains(day))
            {
                companyDaysOff++;
            }
        }

        return new ResourceCapacityView(
            from,
            to,
            WorkingCalendars.WorkingDays(calendar, holidays, from, to),
            publicHolidays,
            companyDaysOff,
            WorkingCalendars.WorkingHours(calendar, holidays, from, to));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The capacity of resource {Resource} is not shown: the public holidays of calendar {Calendar} (holiday set {HolidaySet}) could not be read.")]
    private static partial void LogHolidaysFailed(ILogger logger, Exception exception, Guid resource, string calendar, string holidaySet);
}
