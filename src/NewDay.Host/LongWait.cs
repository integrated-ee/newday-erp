using System.Data.Common;
using Microsoft.Extensions.Logging;
using NewDay.Kernel;

namespace NewDay.Host;

/// <summary>
/// Says in the log when a worker waits long for one event (docs/specs/e-invoice-channel-seams.md, "The limit", #1061). A failure that
/// passes (<see cref="SubscriberFailures.Passes"/>) is waited for without a limit, and nothing behind the event is done for any tenant
/// meanwhile, so a person has to see it: one error for each hour that the same event waits.
/// <para>
/// A worker keeps one for as long as it runs, also over a lease that is lost and taken again. A restart begins the hour anew. Not for
/// two threads at once: a worker handles one event at a time.
/// </para>
/// </summary>
/// <param name="worker">The subscriber's name.</param>
/// <param name="logger">The worker's log.</param>
/// <param name="waitsFor">
/// The failures that the worker waits for without a limit; <see cref="SubscriberFailures.Passes"/> when null. Any other one is not
/// told and ends the hour: it uses up attempts, or the worker logs it as an error each time, or the other side asked for the wait.
/// </param>
/// <param name="time">The time that really passes; the system's when null.</param>
public sealed partial class LongWait(string worker, ILogger logger, Func<Exception, bool>? waitsFor = null, TimeProvider? time = null)
{
    /// <summary>How long one event waits before each line.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromHours(1);

    private readonly Func<Exception, bool> _waitsFor = waitsFor ?? SubscriberFailures.Passes;
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private RecordedEvent? _waiting;
    private long _since;
    private int _told;
    private bool _seen;

    /// <summary>
    /// The worker has the lease anew. Another instance may have done the event meanwhile, so it still waits only when it is delivered
    /// here again.
    /// </summary>
    public void LeaseTaken() => _seen = false;

    /// <summary>The work failed and comes again. Logs that when the same event has waited for another hour.</summary>
    /// <param name="recorded">The event; null when the failure came before one was delivered, so that the last one still waits.</param>
    /// <param name="failure">What it failed with. Only the types of the exceptions and the database's codes are logged.</param>
    public void Failed(RecordedEvent? recorded, Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        if (!_waitsFor(failure))
        {
            if (recorded is not null)
            {
                _waiting = null;
            }

            return;
        }

        if (recorded is not null)
        {
            _seen = true;
            if (!IsWaiting(recorded))
            {
                (_waiting, _since, _told) = (recorded, _time.GetTimestamp(), 0);
            }
        }

        if (!_seen || _waiting is not { } waiting)
        {
            return;
        }

        var hours = (int)(_time.GetElapsedTime(_since) / Every);
        if (hours > _told)
        {
            _told = hours;
            LogWaits(logger, worker, hours, waiting.ContractName, waiting.Position, waiting.CommandId, CauseOf(failure));
        }
    }

    /// <summary>The event is done, or left.</summary>
    /// <param name="recorded">The event.</param>
    public void Done(RecordedEvent recorded)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        if (IsWaiting(recorded))
        {
            _waiting = null;
        }
    }

    private bool IsWaiting(RecordedEvent recorded) => _waiting is { } waiting && waiting.Stream == recorded.Stream && waiting.Version == recorded.Version;

    /// <summary>The types of the failure and of those inside it. Their messages can hold anything, a customer's data included.</summary>
    private static string CauseOf(Exception failure)
    {
        var type = failure is DbException { SqlState: { } state } ? $"{failure.GetType().Name} {state}" : failure.GetType().Name;
        return failure switch
        {
            AggregateException { InnerExceptions.Count: > 0 } several => $"{type} ({string.Join(", ", several.InnerExceptions.Take(3).Select(CauseOf))})",
            { InnerException: { } inner } => $"{type} < {CauseOf(inner)}",
            _ => type,
        };
    }

    [LoggerMessage(EventId = 4641, Level = LogLevel.Error, Message = "The worker {Worker} has waited {Hours} h for one event, {ContractName} at log position {Position} (command {CommandId}). It does nothing else until that is done, for any tenant: {Cause}")]
    private static partial void LogWaits(ILogger logger, string worker, int hours, string contractName, long position, Guid commandId, string cause);
}
