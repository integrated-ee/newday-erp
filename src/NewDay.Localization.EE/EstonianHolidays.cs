using NewDay.Modules.Finance;

namespace NewDay.Localization.EE;

/// <summary>
/// The Estonian public holidays (Pühade ja tähtpäevade seadus §2; spec services J3), answered on the finance slot
/// <see cref="WorkingCalendars.PublicHolidays"/> for holiday set <see cref="SetCode"/>: the fixed days 1 Jan, 24 Feb,
/// 1 May, 23 and 24 Jun, 20 Aug, 24, 25 and 26 Dec, and Good Friday, Easter Sunday and Pentecost (Easter + 49) from
/// the Gregorian Easter.
/// </summary>
public static class EstonianHolidays
{
    /// <summary>The holiday set code a calendar names to get the Estonian public holidays.</summary>
    public const string SetCode = "EE";

    /// <summary>The first year the Gregorian Easter rule gives holidays for.</summary>
    public const int FirstYear = 1583;

    /// <summary>The last year <see cref="DateOnly"/> holds.</summary>
    public const int LastYear = 9999;

    /// <summary>
    /// The public holidays of <paramref name="year"/>, in date order, with their Estonian names; none for a year outside
    /// the Gregorian Easter rule's range (<see cref="FirstYear"/>–<see cref="LastYear"/>).
    /// </summary>
    /// <param name="year">The year.</param>
    public static IReadOnlyList<PublicHoliday> For(int year)
    {
        if (year is < FirstYear or > LastYear)
        {
            return [];
        }

        var easter = EasterSunday(year);
        PublicHoliday[] days =
        [
            new(new DateOnly(year, 1, 1), "uusaasta"),
            new(new DateOnly(year, 2, 24), "iseseisvuspäev"),
            new(easter.AddDays(-2), "suur reede"),
            new(easter, "ülestõusmispühade 1. püha"),
            new(new DateOnly(year, 5, 1), "kevadpüha"),
            new(easter.AddDays(49), "nelipühade 1. püha"),
            new(new DateOnly(year, 6, 23), "võidupüha"),
            new(new DateOnly(year, 6, 24), "jaanipäev"),
            new(new DateOnly(year, 8, 20), "taasiseseisvumispäev"),
            new(new DateOnly(year, 12, 24), "jõululaupäev"),
            new(new DateOnly(year, 12, 25), "esimene jõulupüha"),
            new(new DateOnly(year, 12, 26), "teine jõulupüha"),
        ];
        return [.. days.OrderBy(d => d.Date)];
    }

    /// <summary>Easter Sunday of the Gregorian calendar (the anonymous Gregorian algorithm, Meeus/Jones/Butcher).</summary>
    /// <param name="year">The year.</param>
    private static DateOnly EasterSunday(int year)
    {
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
}
