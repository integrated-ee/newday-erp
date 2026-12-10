namespace NewDay.Host.TaxFiling;

/// <summary>
/// The tax filing worker's settings (spec slice-3/tax-returns §4). The worker itself is the tax returns module's server
/// edge (<c>TaxFilingServer</c>, reached through <see cref="IHostedModule"/>), so the host names no module.
/// </summary>
public static class TaxFilingHosting
{
    /// <summary>Configuration key of the filing worker's wait between empty polls (a <see cref="TimeSpan"/>; default 2 s).</summary>
    public const string PollIntervalKey = "TaxFiling:PollInterval";

    /// <summary>
    /// The pause after the worker failed <paramref name="failures"/> times in a row: the poll interval times the
    /// failures, at most a minute.
    /// </summary>
    /// <param name="interval">The poll interval.</param>
    /// <param name="failures">Failures in a row, from 1.</param>
    public static TimeSpan Backoff(TimeSpan interval, int failures) =>
        TimeSpan.FromTicks(Math.Min(Math.Max(interval.Ticks, 1) * Math.Clamp(failures, 1, 1000), TimeSpan.FromMinutes(1).Ticks));
}
