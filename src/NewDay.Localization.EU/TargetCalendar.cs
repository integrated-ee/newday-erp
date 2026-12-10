namespace NewDay.Localization.EU;

/// <summary>
/// The TARGET closing days, on which the ECB publishes no reference rates (spec X45), as a rule table:
/// fixed dates (1 January, 1 May, 25 and 26 December) and days relative to Easter Sunday (Good Friday −2,
/// Easter Monday +1), with Easter computed by the Gregorian computus. Weekends are not closing days;
/// the ECB simply publishes Monday to Friday.
/// </summary>
public static class TargetCalendar
{
    /// <summary>The weekdays the ECB publishes on.</summary>
    public static IReadOnlyList<DayOfWeek> PublishingDays { get; } =
        [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday];

    /// <summary>The rules, as data.</summary>
    public static IReadOnlyList<TargetClosingRule> Rules { get; } =
    [
        TargetClosingRule.Fixed(1, 1, "New Year's Day"),
        TargetClosingRule.FromEaster(-2, "Good Friday"),
        TargetClosingRule.FromEaster(1, "Easter Monday"),
        TargetClosingRule.Fixed(5, 1, "Labour Day"),
        TargetClosingRule.Fixed(12, 25, "Christmas Day"),
        TargetClosingRule.Fixed(12, 26, "Christmas Holiday"),
    ];

    /// <summary>Easter Sunday of a year (Gregorian).</summary>
    /// <param name="year">The year.</param>
    public static DateOnly EasterSunday(int year)
    {
        // The anonymous Gregorian algorithm (Meeus/Jones/Butcher).
        var a = year % 19;
        var b = year / 100;
        var c = year % 100;
        var d = b / 4;
        var e = b % 4;
        var f = (b + 8) / 25;
        var g = (b - f + 1) / 3;
        var h = ((19 * a) + b - d - g + 15) % 30;
        var i = c / 4;
        var k = c % 4;
        var l = (32 + (2 * e) + (2 * i) - h - k) % 7;
        var m = (a + (11 * h) + (22 * l)) / 451;
        var month = (h + l - (7 * m) + 114) / 31;
        var day = ((h + l - (7 * m) + 114) % 31) + 1;
        return new DateOnly(year, month, day);
    }

    /// <summary>The closing days of a year, in date order.</summary>
    /// <param name="year">The year.</param>
    public static IReadOnlyList<DateOnly> ClosingDays(int year)
    {
        var easter = EasterSunday(year);
        return Rules
            .Select(r => r.EasterOffset is { } offset ? easter.AddDays(offset) : new DateOnly(year, r.Month!.Value, r.Day!.Value))
            .Distinct()
            .Order()
            .ToArray();
    }

    /// <summary>True when the ECB publishes reference rates on <paramref name="date"/>: a weekday that is not a closing day.</summary>
    /// <param name="date">The date.</param>
    public static bool Publishes(DateOnly date) =>
        PublishingDays.Contains(date.DayOfWeek) && !ClosingDays(date.Year).Contains(date);
}

/// <summary>One rule of <see cref="TargetCalendar.Rules"/>: a fixed date, or a day offset from Easter Sunday.</summary>
/// <param name="Month">The month of a fixed date; null for an Easter rule.</param>
/// <param name="Day">The day of a fixed date; null for an Easter rule.</param>
/// <param name="EasterOffset">Days from Easter Sunday; null for a fixed date.</param>
/// <param name="Name">The day's name in English.</param>
public sealed record TargetClosingRule(int? Month, int? Day, int? EasterOffset, string Name)
{
    /// <summary>A fixed date every year.</summary>
    /// <param name="month">The month.</param>
    /// <param name="day">The day.</param>
    /// <param name="name">The name.</param>
    public static TargetClosingRule Fixed(int month, int day, string name) => new(month, day, null, name);

    /// <summary>A day relative to Easter Sunday.</summary>
    /// <param name="offset">Days from Easter Sunday.</param>
    /// <param name="name">The name.</param>
    public static TargetClosingRule FromEaster(int offset, string name) => new(null, null, offset, name);
}
