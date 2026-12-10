using System.Globalization;
using CsCheck;
using NewDay.Kernel;

namespace NewDay.Kernel.Tests;

/// <summary>
/// Spec company-time-zone Z17 and the invariant "today never depends on the machine's local zone": the company's
/// "today" is the calendar date of the instant in the company's IANA zone; without a usable zone it is the UTC date.
/// </summary>
public sealed class CompanyTimeTests
{
    private static DateTimeOffset At(string utc) => DateTimeOffset.Parse(utc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

    private static DateOnly Day(string iso) => DateOnly.ParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Theory]
    // [SCENARIO] Z17, the issue's own case: 23:30 UTC on 9 Nov is already 10 Nov in Tallinn (UTC+2 in winter).
    [InlineData("2026-11-09T23:30:00Z", "Europe/Tallinn", "2026-11-10")]
    [InlineData("2026-11-09T23:30:00Z", "UTC", "2026-11-09")]
    [InlineData("2026-11-09T23:30:00Z", "America/Los_Angeles", "2026-11-09")]
    [InlineData("2026-11-09T23:30:00Z", "Asia/Tokyo", "2026-11-10")]
    [InlineData("2026-11-10T07:30:00Z", "America/Los_Angeles", "2026-11-09")]
    // The Tallinn day boundary itself.
    [InlineData("2026-11-09T21:59:59Z", "Europe/Tallinn", "2026-11-09")]
    [InlineData("2026-11-09T22:00:00Z", "Europe/Tallinn", "2026-11-10")]
    // Summer time: Tallinn is UTC+3, so the boundary is 21:00 UTC.
    [InlineData("2026-07-01T20:59:59Z", "Europe/Tallinn", "2026-07-01")]
    [InlineData("2026-07-01T21:00:00Z", "Europe/Tallinn", "2026-07-02")]
    // The night the clocks go back (25 Oct 2026, 04:00 EEST -> 03:00 EET).
    [InlineData("2026-10-24T21:30:00Z", "Europe/Tallinn", "2026-10-25")]
    [InlineData("2026-10-25T21:59:00Z", "Europe/Tallinn", "2026-10-25")]
    [InlineData("2026-10-25T22:00:00Z", "Europe/Tallinn", "2026-10-26")]
    // The year end and a leap day.
    [InlineData("2026-12-31T22:30:00Z", "Europe/Tallinn", "2027-01-01")]
    [InlineData("2028-02-28T22:30:00Z", "Europe/Tallinn", "2028-02-29")]
    // A zone ahead of UTC by more than a day's half, and an Etc zone (Etc/GMT-2 is UTC+2).
    [InlineData("2026-11-09T11:30:00Z", "Pacific/Auckland", "2026-11-10")]
    [InlineData("2026-11-09T22:30:00Z", "Etc/GMT-2", "2026-11-10")]
    public void Z17_today_is_the_date_in_the_company_zone(string instant, string zone, string expected) =>
        Assert.Equal(Day(expected), CompanyTime.Today(At(instant), zone));

    [Theory]
    // [SCENARIO] Z17, open question 4: without a usable zone the server's today is the UTC date, never the host's local date.
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Mars/Olympus")]
    [InlineData("+02:00")]
    public void Z17_without_a_usable_zone_today_is_the_UTC_date(string? zone)
    {
        Assert.Equal(Day("2026-11-09"), CompanyTime.Today(At("2026-11-09T23:30:00Z"), zone));
        Assert.Equal(Day("2026-11-10"), CompanyTime.Today(At("2026-11-10T00:30:00Z"), zone));
    }

    [Fact]
    public void Today_reads_the_instant_not_its_offset()
    {
        // The same instant written with a +02:00 or a -08:00 offset is the same company day: an implementation that
        // takes DateTimeOffset.Date (the offset's own date) fails here.
        var tallinnWritten = new DateTimeOffset(2026, 11, 10, 1, 30, 0, TimeSpan.FromHours(2));
        var losAngelesWritten = new DateTimeOffset(2026, 11, 9, 15, 30, 0, TimeSpan.FromHours(-8));

        Assert.Equal(Day("2026-11-09"), CompanyTime.Today(tallinnWritten, "UTC"));
        Assert.Equal(Day("2026-11-10"), CompanyTime.Today(losAngelesWritten, "Europe/Tallinn"));
        Assert.Equal(Day("2026-11-09"), CompanyTime.Today(losAngelesWritten, null));
    }

    [Fact]
    public void The_fallback_zone_is_UTC() =>
        Assert.Equal("UTC", CompanyTime.FallbackTimeZone);

    [Theory]
    [InlineData("Europe/Tallinn")]
    [InlineData("Europe/Helsinki")]
    [InlineData("America/New_York")]
    [InlineData("UTC")]
    [InlineData("Etc/GMT-2")]
    [InlineData("Asia/Kolkata")]
    public void An_IANA_zone_is_a_time_zone(string zone) =>
        Assert.True(CompanyTime.IsTimeZone(zone));

    [Theory]
    // Z5/Z10: unknown names, Windows ids, offsets and blanks are not IANA zones.
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("Mars/Olympus")]
    [InlineData("FLE Standard Time")]
    [InlineData("+02:00")]
    [InlineData("Tallinn")]
    public void Anything_else_is_not(string? zone) =>
        Assert.False(CompanyTime.IsTimeZone(zone));

    [Fact]
    public void Today_equals_the_zone_conversion_for_every_instant_and_zone()
    {
        // [INVARIANT] For random instants (2000-2050) and zones, today is the date of the instant converted into the
        // zone, and the UTC date for no zone; the machine's own zone plays no part.
        string[] zones = ["Europe/Tallinn", "America/Los_Angeles", "Pacific/Auckland", "Asia/Kolkata", "UTC", "Pacific/Kiritimati", "Pacific/Pago_Pago", "America/St_Johns"];
        var start = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        var end = new DateTimeOffset(2050, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();

        Gen.Select(Gen.Long[start, end], Gen.OneOf(zones), Gen.Int[-14, 14]).Sample((seconds, zone, offsetHours) =>
        {
            var instant = DateTimeOffset.FromUnixTimeSeconds(seconds).ToOffset(TimeSpan.FromHours(offsetHours));
            var expected = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, TimeZoneInfo.FindSystemTimeZoneById(zone)).DateTime);
            Assert.Equal(expected, CompanyTime.Today(instant, zone));
            Assert.Equal(DateOnly.FromDateTime(instant.UtcDateTime), CompanyTime.Today(instant, null));
        }, iter: 2000);
    }
}
