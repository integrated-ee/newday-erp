using System.Collections.Concurrent;

namespace NewDay.Kernel;

/// <summary>Asks for the IANA time zone of a company (spec company-time-zone, slot <see cref="CompanyTime.Zone"/>).</summary>
/// <param name="Company">The company.</param>
public sealed record CompanyTimeZoneRequest(CompanyId Company);

/// <summary>
/// The company's time zone and "today" in it (spec company-time-zone, #225). Every "today" worked out for a company is
/// the date in the company's IANA zone, never the server clock's zone; a company without a zone uses the UTC date
/// (<see cref="FallbackTimeZone"/>). Handlers never read a clock: the date they need is in the command.
/// </summary>
public static class CompanyTime
{
    /// <summary>Zones found so far by id; only found zones are cached, so a zone the OS learns later is not refused for good.</summary>
    private static readonly ConcurrentDictionary<string, TimeZoneInfo> Zones = new(StringComparer.Ordinal);

    /// <summary>The zone "today" is worked out in when a company has none (or one the runtime does not know).</summary>
    public const string FallbackTimeZone = "UTC";

    /// <summary>
    /// The company's IANA time zone: chained, starting from null (no zone). Finance answers it from the company's
    /// state, so kernel parts (the scheduler's defaulter) and other modules learn the zone without depending on finance.
    /// </summary>
    public static readonly ProviderSlot<CompanyTimeZoneRequest, string?> Zone =
        ProviderSlot.Chained<CompanyTimeZoneRequest, string?>("company.time-zone", _ => null);

    /// <summary>
    /// The calendar date of <paramref name="now"/> in <paramref name="timeZone"/>; the UTC date when the zone is null,
    /// blank or not an IANA zone the runtime knows. Never depends on the machine's local zone.
    /// </summary>
    /// <param name="now">The instant.</param>
    /// <param name="timeZone">The company's IANA zone, or null.</param>
    public static DateOnly Today(DateTimeOffset now, string? timeZone) =>
        Find(timeZone) is { } zone
            ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime)
            : DateOnly.FromDateTime(now.UtcDateTime);

    /// <summary>
    /// True when <paramref name="timeZone"/> is an IANA time zone id the runtime's time zone database knows (the
    /// scheduler's rule for <c>recurrence.timeZone</c>): <c>Europe/Tallinn</c>, <c>UTC</c>, <c>Etc/GMT-2</c>; not a
    /// Windows id, an offset such as <c>+02:00</c>, a blank or an unknown name.
    /// </summary>
    /// <param name="timeZone">The id to check.</param>
    public static bool IsTimeZone(string? timeZone) => Find(timeZone) is not null;

    /// <summary>
    /// The runtime's zone of an IANA id, or null. Windows ids ("FLE Standard Time") are refused on every OS: .NET on
    /// Windows resolves them, a Linux server does not know them.
    /// </summary>
    /// <param name="timeZone">The id.</param>
    public static TimeZoneInfo? Find(string? timeZone)
    {
        if (string.IsNullOrWhiteSpace(timeZone))
        {
            return null;
        }

        if (Zones.TryGetValue(timeZone, out var cached))
        {
            return cached;
        }

        // HasIanaId needs no ICU mapping table: a Windows id resolved on Windows is not an IANA zone.
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone) || !zone.HasIanaId)
        {
            return null;
        }

        return Zones.GetOrAdd(timeZone, zone);
    }
}
