using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace NewDay.Host;

/// <summary>The wait between the passes that a background service makes beside its events, as the configuration sets it.</summary>
public static class PassInterval
{
    /// <summary>
    /// The wait that <paramref name="key"/> sets: zero for no pass, or from 100 ms to one day. A longer or shorter one would end
    /// the passes, or keep them from starting, without a word: no timer takes 60 days, and that is what <c>60</c> means. A
    /// service reads it when the host makes it, so that a wrong one keeps the server from starting.
    /// </summary>
    /// <param name="configuration">The host's configuration.</param>
    /// <param name="key">The setting.</param>
    /// <param name="notSet">The wait when it is not set.</param>
    /// <exception cref="InvalidOperationException">The setting has another value; the message names it.</exception>
    public static TimeSpan Of(IConfiguration? configuration, string key, TimeSpan notSet)
    {
        if (configuration?[key] is not { Length: > 0 } text)
        {
            return notSet;
        }

        return TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var interval)
            && (interval == TimeSpan.Zero || (interval >= TimeSpan.FromMilliseconds(100) && interval <= TimeSpan.FromDays(1)))
            ? interval
            : throw new InvalidOperationException(
                $"{key} must be 0 for no pass, or a time from 00:00:00.100 to 1.00:00:00, for example 00:15:00 for 15 minutes, not '{text}'. A number alone counts days.");
    }
}
