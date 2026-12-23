using System.Collections.Concurrent;
using NewDay.Host;
using NewDay.Kernel;

namespace NewDay.Modules.Documents;

/// <summary>
/// How the render subscriber treats failures, so one bad document never blocks the event log (a poison event).
/// A transient failure (the renderer or the database cannot be reached, a conflict, a timeout of the connection)
/// is retried until it passes, since nothing could render anyway. The renderer refusing the document (any answer with
/// an error: a 4xx, 500, a conversion timeout) is retried once and then recorded, so one stuck event holds the
/// subscriber (every tenant) for about a minute at most. Any other failure, a database error that does not pass included
/// (<see cref="SubscriberFailures.Passes"/>, #964), is retried up to <see cref="MaxAttempts"/>
/// times with backoff. A recorded failure (<see cref="DocumentRenderWorker.GiveUpAsync"/>) lets the subscriber move on. When
/// that cannot be recorded, nothing could be for another document either, and nobody would see that this one has no PDF: the
/// event comes again, and each time has one attempt.
/// Attempts are counted per event in memory: after a restart an event gets its attempts again.
/// </summary>
/// <param name="maxAttempts">Attempts per event before giving up on an unexpected failure; at least 1.</param>
/// <param name="isTransient">Recognises further transient failures; may be null.</param>
public sealed class RenderRetries(int maxAttempts = RenderRetries.DefaultMaxAttempts, Func<Exception, bool>? isTransient = null)
{
    /// <summary>Attempts per event when the renderer answers with an error.</summary>
    public const int RendererAttempts = 2;

    /// <summary>The default number of attempts per event.</summary>
    public const int DefaultMaxAttempts = 5;

    private readonly ConcurrentDictionary<(StreamId Stream, long Version), int> _failures = new();

    /// <summary>Attempts per event before giving up.</summary>
    public int MaxAttempts { get; } = maxAttempts >= 1 ? maxAttempts : throw new ArgumentOutOfRangeException(nameof(maxAttempts));

    /// <summary>The wait before the next attempt after <paramref name="failures"/> failures in a row: doubling from <paramref name="first"/>, at most a minute.</summary>
    /// <param name="first">The first wait.</param>
    /// <param name="failures">Failures in a row, from 1.</param>
    public static TimeSpan Backoff(TimeSpan first, int failures)
    {
        var factor = Math.Pow(2, Math.Clamp(failures - 1, 0, 16));
        var wait = TimeSpan.FromTicks((long)Math.Min(first.Ticks * factor, TimeSpan.FromMinutes(1).Ticks));
        return wait < first ? first : wait;
    }

    /// <summary>True for a failure that passes by itself: retried without giving up.</summary>
    /// <param name="exception">The failure.</param>
    public bool IsTransient(Exception exception) => exception switch
    {
        PdfRendererUnavailableException unavailable => unavailable.IsConnectionFailure,
        IOException or System.Net.Sockets.SocketException or HttpRequestException => true,
        _ when RendererFailureIn(exception) is { } inside => inside.IsConnectionFailure,
        _ when SubscriberFailures.Passes(exception) => true,
        _ when exception.InnerException is { } inner && !ReferenceEquals(inner, exception) && IsTransient(inner) => true,
        _ => isTransient?.Invoke(exception) ?? false,
    };

    /// <summary>The renderer's own failure inside another one: it knows better than its cause whether to wait.</summary>
    private static PdfRendererUnavailableException? RendererFailureIn(Exception exception)
    {
        var inner = exception.InnerException;
        while (inner is not (null or PdfRendererUnavailableException))
        {
            inner = inner.InnerException;
        }

        return (PdfRendererUnavailableException?)inner;
    }

    /// <summary>
    /// Handles one event with the worker. Rethrows a failure that is to be retried (the subscriber delivers the event
    /// again); after the last attempt records it and returns the outcome instead.
    /// </summary>
    /// <param name="worker">The worker of the event's tenant.</param>
    /// <param name="recorded">The event.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<RenderOutcome> HandleAsync(DocumentRenderWorker worker, RecordedEvent recorded, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(worker);
        ArgumentNullException.ThrowIfNull(recorded);
        var key = (recorded.Stream, recorded.Version);
        try
        {
            var outcome = await worker.HandleAsync(recorded, cancellationToken).ConfigureAwait(false);
            _failures.TryRemove(key, out _);
            return outcome;
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            if (IsTransient(e))
            {
                throw;
            }

            var limit = e is PdfRendererUnavailableException ? Math.Min(RendererAttempts, MaxAttempts) : MaxAttempts;
            var failures = _failures.AddOrUpdate(key, 1, (_, n) => n + 1);
            if (failures < limit)
            {
                throw;
            }

            var outcome = await worker.GiveUpAsync(recorded, e, cancellationToken).ConfigureAwait(false);
            _failures.TryRemove(key, out _);
            return outcome;
        }
    }
}
