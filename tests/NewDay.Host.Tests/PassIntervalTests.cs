using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace NewDay.Host.Tests;

/// <summary>MF373 to the tick (docs/specs/manufacturing.md, A1, "The host"; #951): what <see cref="PassInterval"/> takes, and the wait it gives.</summary>
public sealed class PassIntervalTests
{
    private const string Key = "Some:Wait";
    private static readonly TimeSpan NotSet = TimeSpan.FromMinutes(7);
    private static readonly TimeSpan Shortest = TimeSpan.FromMinutes(2);

    [Theory]
    [InlineData("0", "00:00:00")]
    [InlineData("00:00:00.100", "00:00:00.100")]
    [InlineData("00:15:00", "00:15:00")]
    [InlineData("1", "1.00:00:00")]
    [InlineData("1.00:00:00", "1.00:00:00")]
    public void A_pass_is_turned_off_or_waits_from_100_ms_to_a_day(string value, string wait) =>
        Assert.Equal(Time(wait), PassInterval.OrOff(Setting(value), Key, NotSet));

    [Theory]
    [InlineData("0", "00:00:00")]
    [InlineData("00:00:00.0000001", "00:00:00.0000001")]
    [InlineData("00:00:02", "00:00:02")]
    [InlineData("1.00:00:00", "1.00:00:00")]
    public void A_poll_waits_up_to_a_day(string value, string wait) =>
        Assert.Equal(Time(wait), PassInterval.Of(Setting(value), Key, NotSet));

    [Theory]
    [InlineData("0", "00:02:00")]
    [InlineData("00:01:59.9999999", "00:02:00")]
    [InlineData("00:02:00.0000001", "00:02:00.0000001")]
    [InlineData("1.00:00:00", "1.00:00:00")]
    public void A_poll_waits_at_least_as_long_as_its_service_has_to(string value, string wait) =>
        Assert.Equal(Time(wait), PassInterval.Of(Setting(value), Key, NotSet, atLeast: Shortest));

    [Theory]
    [InlineData("0", 1)]
    [InlineData("1", 1)]
    [InlineData("2", 2)]
    [InlineData("24", 24)]
    public void A_whole_number_counts_its_unit_from_one_to_a_day(string value, int hours) =>
        Assert.Equal(TimeSpan.FromHours(hours), PassInterval.Of(Setting(value), Key, 5, TimeSpan.FromHours(1)));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void Without_a_value_the_wait_is_the_one_of_the_service(string? value)
    {
        foreach (var configuration in new[] { null, Setting(value) })
        {
            Assert.Equal(NotSet, PassInterval.OrOff(configuration, Key, NotSet));
            Assert.Equal(NotSet, PassInterval.Of(configuration, Key, NotSet, atLeast: Shortest));
            Assert.Equal(TimeSpan.FromHours(5), PassInterval.Of(configuration, Key, 5, TimeSpan.FromHours(1)));
        }
    }

    /// <summary>60 is 60 days. A day is 1.00:00:00 and cannot be written as 24 hours.</summary>
    [Theory]
    [InlineData("60")]
    [InlineData("24:00:00")]
    [InlineData("1.00:00:00.0000001")]
    [InlineData("-00:00:00.0000001")]
    [InlineData("soon")]
    public void A_longer_or_a_negative_wait_and_what_is_no_time_are_refused(string value)
    {
        AssertRefused(value, c => PassInterval.OrOff(c, Key, NotSet));
        AssertRefused(value, c => PassInterval.Of(c, Key, NotSet));
        AssertRefused(value, c => PassInterval.Of(c, Key, NotSet, atLeast: Shortest));
    }

    [Theory]
    [InlineData("00:00:00.0000001")]
    [InlineData("00:00:00.0999999")]
    public void A_pass_after_less_than_100_ms_is_refused(string value) => AssertRefused(value, c => PassInterval.OrOff(c, Key, NotSet));

    [Theory]
    [InlineData("25")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("01:00:00")]
    [InlineData("99999999999")]
    public void A_whole_number_of_more_than_a_day_and_what_is_no_whole_number_are_refused(string value) =>
        AssertRefused(value, c => PassInterval.Of(c, Key, 5, TimeSpan.FromHours(1)));

    private static void AssertRefused(string value, Func<IConfiguration, TimeSpan> read)
    {
        var refused = Assert.Throws<InvalidOperationException>(() => read(Setting(value)));

        Assert.StartsWith($"{Key} must be ", refused.Message, StringComparison.Ordinal);
        Assert.Contains($"'{value}'", refused.Message, StringComparison.Ordinal);
    }

    private static IConfiguration Setting(string? value) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [Key] = value }).Build();

    private static TimeSpan Time(string text) => TimeSpan.Parse(text, CultureInfo.InvariantCulture);
}
