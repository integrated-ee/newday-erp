using NewDay.Localization.EE;

namespace NewDay.Modules.Projects.Tests;

/// <summary>Code review of the services stream (implementer's test): years outside the Gregorian Easter rule's range have no holidays instead of failing the command.</summary>
public sealed class HolidayRangeTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(1582)]
    public void A_year_before_the_Gregorian_calendar_has_no_Estonian_holidays(int year) => Assert.Empty(EstonianHolidays.For(year));

    [Fact]
    public void The_first_and_last_years_have_twelve() =>
        Assert.All(new[] { EstonianHolidays.FirstYear, EstonianHolidays.LastYear }, y => Assert.Equal(12, EstonianHolidays.For(y).Count));
}
