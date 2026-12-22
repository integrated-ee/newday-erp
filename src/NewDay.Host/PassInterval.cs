using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace NewDay.Host;

/// <summary>
/// How long a background service waits between its passes or polls, as the configuration sets it: one day at most. No timer takes
/// 60 days, which is what <c>60</c> means, so such a wait stopped the server after its start or ended the work, sometimes without
/// a word. A service reads its waits when the host makes it, so that a wrong one keeps the server from starting (#924, #951).
/// </summary>
public static class PassInterval
{
    private static readonly TimeSpan Longest = TimeSpan.FromDays(1);

    /// <summary>The wait between passes that can be turned off: zero for no pass, or from 100 ms to one day.</summary>
    /// <param name="configuration">The host's configuration.</param>
    /// <param name="key">The setting.</param>
    /// <param name="notSet">The wait when it is not set.</param>
    /// <exception cref="InvalidOperationException">The setting has another value; the message names both.</exception>
    public static TimeSpan OrOff(IConfiguration? configuration, string key, TimeSpan notSet)
    {
        if (TextOf(configuration, key) is not { } text)
        {
            return notSet;
        }

        return TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var wait)
            && (wait == TimeSpan.Zero || (wait >= TimeSpan.FromMilliseconds(100) && wait <= Longest))
            ? wait
            : throw new InvalidOperationException(
                $"{key} must be 0 for no pass, or a time from 00:00:00.100 to 1.00:00:00, for example 00:15:00 for 15 minutes, not '{text}'. A number alone counts days.");
    }

    /// <summary>The wait between polls, which nothing turns off: from zero, which is no wait, to one day.</summary>
    /// <param name="configuration">The host's configuration.</param>
    /// <param name="key">The setting.</param>
    /// <param name="notSet">The wait when it is not set.</param>
    /// <param name="atLeast">The shortest wait of this service; a shorter one counts as that.</param>
    /// <exception cref="InvalidOperationException">The setting is longer, negative or no time; the message names it and its value.</exception>
    public static TimeSpan Of(IConfiguration? configuration, string key, TimeSpan notSet, TimeSpan atLeast = default)
    {
        if (TextOf(configuration, key) is not { } text)
        {
            return notSet;
        }

        if (!TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var wait) || wait < TimeSpan.Zero || wait > Longest)
        {
            throw new InvalidOperationException(
                $"{key} must be a time from 00:00:00 to 1.00:00:00, for example 00:00:02 for 2 seconds, not '{text}'. A number alone counts days.");
        }

        return wait < atLeast ? atLeast : wait;
    }

    /// <summary>The wait of a setting that is a whole number of seconds or hours: up to one day. Zero counts as one.</summary>
    /// <param name="configuration">The host's configuration.</param>
    /// <param name="key">The setting.</param>
    /// <param name="notSet">The number when it is not set.</param>
    /// <param name="unit">What the number counts.</param>
    /// <exception cref="InvalidOperationException">The setting is more than a day, negative or no whole number; the message names it and its value.</exception>
    public static TimeSpan Of(IConfiguration? configuration, string key, int notSet, TimeSpan unit)
    {
        if (TextOf(configuration, key) is not { } text)
        {
            return notSet * unit;
        }

        var most = (int)(Longest / unit);
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) && number >= 0 && number <= most
            ? Math.Max(1, number) * unit
            : throw new InvalidOperationException(
                string.Create(CultureInfo.InvariantCulture, $"{key} must be a whole number from 0 to {most}, which is one day, not '{text}'."));
    }

    private static string? TextOf(IConfiguration? configuration, string key) =>
        configuration?[key] is { } text && !string.IsNullOrWhiteSpace(text) ? text : null;
}
