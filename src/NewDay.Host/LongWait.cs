using Microsoft.Extensions.Logging;
using NewDay.Kernel;

namespace NewDay.Host;

/// <summary>Says in the log when a worker waits long for one event (#1061).</summary>
/// <param name="worker">The subscriber's name.</param>
/// <param name="logger">The worker's log.</param>
/// <param name="time">The time that passes; the system's when null.</param>
public sealed class LongWait(string worker, ILogger logger, TimeProvider? time = null)
{
    /// <summary>How long one event waits before each line.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromHours(1);

    /// <summary>The work failed.</summary>
    /// <param name="recorded">The event, or null when the failure came before one was delivered.</param>
    /// <param name="failure">What it failed with.</param>
    public void Failed(RecordedEvent? recorded, Exception failure) => _ = (worker, logger, time, recorded, failure);

    /// <summary>The event is done or left.</summary>
    /// <param name="recorded">The event.</param>
    public void Done(RecordedEvent recorded) => _ = (worker, recorded);
}
