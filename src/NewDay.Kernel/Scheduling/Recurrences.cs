using System.Text.RegularExpressions;
using Cronos;

namespace NewDay.Kernel;

/// <summary>
/// Evaluates a <see cref="Recurrence"/>: a standard 5-field cron expression in an IANA time zone, with
/// cron's daylight-saving rules (spec X18–X19): a fixed time that occurs twice when the clock goes back
/// runs once, at the first; a fixed time skipped when the clock goes forward runs when the gap ends.
/// Pure (no clock): callers pass the instants. Used by the schedule handlers to validate and by the
/// <see cref="ScheduleRunner"/> to find due occurrences. Computed with Cronos (MIT).
/// </summary>
public static partial class Recurrences
{
    /// <summary>
    /// The problems of a recurrence: <see cref="ScheduleErrorCodes.InvalidRecurrence"/> on
    /// <c>{fieldPrefix}.cron</c> and <see cref="ScheduleErrorCodes.InvalidTimeZone"/> on
    /// <c>{fieldPrefix}.timeZone</c>; empty when valid.
    /// </summary>
    /// <param name="recurrence">The recurrence.</param>
    /// <param name="fieldPrefix">The JSON path of the recurrence in the command.</param>
    public static IReadOnlyList<TypedError> Validate(Recurrence recurrence, string fieldPrefix = "recurrence")
    {
        ArgumentNullException.ThrowIfNull(fieldPrefix);
        var errors = new List<TypedError>();
        if (recurrence is null)
        {
            errors.Add(new TypedError(ScheduleErrorCodes.InvalidRecurrence, "A schedule needs a recurrence.", fieldPrefix, "recurrence-valid"));
            return errors;
        }

        if (Parse(recurrence.Cron) is null)
        {
            errors.Add(new TypedError(
                ScheduleErrorCodes.InvalidRecurrence,
                $"'{recurrence.Cron}' is not a 5-field cron expression (minute hour day-of-month month day-of-week), e.g. '0 17 * * 1-5'.",
                fieldPrefix + ".cron",
                "cron-5-fields"));
        }

        if (Zone(recurrence.TimeZone) is null)
        {
            errors.Add(new TypedError(
                ScheduleErrorCodes.InvalidTimeZone,
                $"'{recurrence.TimeZone}' is not a known IANA time zone, e.g. 'Europe/Tallinn' or 'UTC'.",
                fieldPrefix + ".timeZone",
                "time-zone-known"));
        }

        return errors;
    }

    /// <summary>The occurrences after <paramref name="fromExclusive"/> up to and including <paramref name="toInclusive"/>, in order, as UTC instants.</summary>
    /// <param name="recurrence">A valid recurrence.</param>
    /// <param name="fromExclusive">The start, exclusive.</param>
    /// <param name="toInclusive">The end, inclusive.</param>
    /// <exception cref="ArgumentException">The recurrence is not valid.</exception>
    public static IReadOnlyList<DateTimeOffset> Between(Recurrence recurrence, DateTimeOffset fromExclusive, DateTimeOffset toInclusive)
    {
        var (cron, zone) = Resolve(recurrence);
        if (toInclusive <= fromExclusive)
        {
            return [];
        }

        // Occurrences are whole minutes; compare instants in UTC.
        return cron.GetOccurrences(fromExclusive.ToUniversalTime(), toInclusive.ToUniversalTime(), zone, fromInclusive: false, toInclusive: true)
            .Select(o => o.ToUniversalTime())
            .ToArray();
    }

    /// <summary>The date of an instant in the recurrence's time zone (the occurrence's local date).</summary>
    /// <param name="recurrence">A valid recurrence.</param>
    /// <param name="instant">The instant.</param>
    public static DateOnly LocalDate(Recurrence recurrence, DateTimeOffset instant)
    {
        ArgumentNullException.ThrowIfNull(recurrence);
        var zone = Zone(recurrence.TimeZone) ?? throw new ArgumentException($"Unknown time zone '{recurrence.TimeZone}'.", nameof(recurrence));
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, zone).DateTime);
    }

    private static (CronExpression Cron, TimeZoneInfo Zone) Resolve(Recurrence recurrence)
    {
        ArgumentNullException.ThrowIfNull(recurrence);
        var cron = Parse(recurrence.Cron) ?? throw new ArgumentException($"'{recurrence.Cron}' is not a 5-field cron expression.", nameof(recurrence));
        var zone = Zone(recurrence.TimeZone) ?? throw new ArgumentException($"Unknown time zone '{recurrence.TimeZone}'.", nameof(recurrence));
        return (cron, zone);
    }

    /// <summary>
    /// The parsed expression, or null. Exactly five fields; no macros (<c>@daily</c>) and no hash jitter
    /// (<c>H</c>), so an expression reads the same everywhere and every occurrence is deterministic.
    /// </summary>
    private static CronExpression? Parse(string? cron)
    {
        if (string.IsNullOrWhiteSpace(cron)
            || cron.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length != 5
            || cron.Contains('@', StringComparison.Ordinal)
            || HashJitter().IsMatch(cron))
        {
            return null;
        }

        return CronExpression.TryParse(cron, CronFormat.Standard, out var expression) ? expression : null;
    }

    /// <summary>
    /// The zone of an IANA id, or null: the same rule as a company's zone (<see cref="CompanyTime.Find"/>). Windows ids
    /// ("W. Europe Standard Time") are refused on every OS: .NET on Windows resolves them but a Linux server does not
    /// know them (spec X2).
    /// </summary>
    private static TimeZoneInfo? Zone(string? id) => CompanyTime.Find(id);

    /// <summary>An <c>H</c> on its own (hash jitter), not inside a name such as <c>THU</c>.</summary>
    [GeneratedRegex("(?<![A-Za-z])[Hh](?![A-Za-z])", RegexOptions.CultureInvariant)]
    private static partial Regex HashJitter();
}
