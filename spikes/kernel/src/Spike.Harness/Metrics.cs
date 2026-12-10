using System.Collections.Concurrent;
using Npgsql;

namespace Spike.Harness;

public static class Percentiles
{
    /// <summary>Nearest-rank percentile of an ascending-sorted array. <paramref name="p"/> in 0..100.</summary>
    public static double Of(double[] sorted, double p)
    {
        ArgumentNullException.ThrowIfNull(sorted);
        if (sorted.Length == 0) return double.NaN;
        var rank = (int)Math.Ceiling(p / 100.0 * sorted.Length);
        return sorted[Math.Clamp(rank - 1, 0, sorted.Length - 1)];
    }
}

/// <summary>Thread-safe store of samples (milliseconds unless stated otherwise).</summary>
public sealed class SampleSet
{
    private readonly ConcurrentQueue<double> _samples = new();
    public void Add(double value) => _samples.Enqueue(value);
    public int Count => _samples.Count;

    public Summary Summarize()
    {
        var a = _samples.ToArray();
        Array.Sort(a);
        return new Summary(a.Length, a.Length == 0 ? double.NaN : a.Average(),
            Percentiles.Of(a, 50), Percentiles.Of(a, 95), Percentiles.Of(a, 99), a.Length == 0 ? double.NaN : a[^1]);
    }
}

public sealed record Summary(int Count, double Mean, double P50, double P95, double P99, double Max);

/// <summary>What a posting path reports about its own work. See <see cref="IPostingPath"/> for how.</summary>
public sealed class PathMetrics
{
    private long _retries;
    public long Retries => Interlocked.Read(ref _retries);
    /// <summary>Wall time of the statement that writes the contended stock row, including any wait for its row lock.</summary>
    public SampleSet HotRowStatementMs { get; } = new();
    public SampleSet SubscriberLagMs { get; } = new();
    public void RecordRetry() => Interlocked.Increment(ref _retries);
}

/// <summary>Per-command latencies of one command kind.</summary>
public sealed class KindLatency
{
    public SampleSet Service { get; } = new();
    public SampleSet WithQueueing { get; } = new();
}

/// <summary>
/// What the harness measures from outside. Two latencies per command:
/// <b>service</b> runs from the moment the first attempt was sent to the final reply;
/// <b>incl. queueing</b> starts at the intended send time instead when the writer was late
/// because its previous command overran, so a system that falls behind shows the backlog.
/// Timer slop (waking late from a wait) is in neither: it is reported as send lateness.
/// </summary>
public sealed class RunMetrics
{
    private readonly ConcurrentDictionary<string, KindLatency> _byKind = new();
    private readonly ConcurrentDictionary<string, long> _attemptErrors = new();
    private readonly ConcurrentDictionary<long, long> _commitsPerSecond = new();
    private long _attempts, _resubmits, _resubmitDuplicates, _commandsWithPathRetries;

    /// <summary>Committed commands, send of the first attempt to the final reply.</summary>
    public SampleSet CommittedService { get; } = new();
    /// <summary>Committed commands, including time queued behind the writer's previous command.</summary>
    public SampleSet CommittedWithQueueing { get; } = new();
    /// <summary>Every attempt whatever its outcome (failed, give-ups, duplicates), send to reply.</summary>
    public SampleSet AllAttempts { get; } = new();
    /// <summary>Failed attempts only, send to reply.</summary>
    public SampleSet FailedAttempts { get; } = new();
    /// <summary>Paced sends that did not have to queue: how late the send was against its intended time.</summary>
    public SampleSet SendLateness { get; } = new();

    public long Attempts => Interlocked.Read(ref _attempts);
    public long Resubmits => Interlocked.Read(ref _resubmits);
    /// <summary>Resubmits the path answered with <see cref="OutcomeStatus.Duplicate"/>.</summary>
    public long ResubmitDuplicates => Interlocked.Read(ref _resubmitDuplicates);
    /// <summary>Commands whose path needed at least one internal retry in any attempt.</summary>
    public long CommandsWithPathRetries => Interlocked.Read(ref _commandsWithPathRetries);
    /// <summary>Error codes of every failed or unknown attempt, including first attempts later resubmitted.</summary>
    public IReadOnlyDictionary<string, long> AttemptErrors => _attemptErrors;

    public void RecordAttempt(CommandOutcome outcome, double serviceMs, bool isResubmit)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        Interlocked.Increment(ref _attempts);
        AllAttempts.Add(serviceMs);
        if (isResubmit)
        {
            Interlocked.Increment(ref _resubmits);
            if (outcome.Duplicate) Interlocked.Increment(ref _resubmitDuplicates);
        }
        if (!outcome.Committed)
        {
            if (outcome.Status == OutcomeStatus.Failed) FailedAttempts.Add(serviceMs);
            _attemptErrors.AddOrUpdate(outcome.ErrorCode ?? "unknown", 1, (_, v) => v + 1);
        }
    }

    public void RecordCommand(CommandRecord record, double serviceMs, double withQueueingMs, double endSeconds)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (record.Attempts.Any(a => a.Retries > 0)) Interlocked.Increment(ref _commandsWithPathRetries);
        if (record.Status != CommandStatus.Committed) return;
        CommittedService.Add(serviceMs);
        CommittedWithQueueing.Add(withQueueingMs);
        var k = _byKind.GetOrAdd(record.Command.Kind, _ => new KindLatency());
        k.Service.Add(serviceMs);
        k.WithQueueing.Add(withQueueingMs);
        _commitsPerSecond.AddOrUpdate((long)endSeconds, 1, (_, v) => v + 1);
    }

    public IReadOnlyDictionary<string, (Summary Service, Summary WithQueueing)> ByKind() =>
        _byKind.OrderBy(k => k.Key, StringComparer.Ordinal)
            .ToDictionary(k => k.Key, k => (k.Value.Service.Summarize(), k.Value.WithQueueing.Summarize()));

    /// <summary>
    /// Committed commands per second in consecutive buckets, to spot a growing backlog. The last
    /// bucket is divided by its actual length, not the full bucket length.
    /// </summary>
    public IReadOnlyList<(int StartSecond, double PerSecond)> Throughput(int bucketSeconds, double elapsedSeconds)
    {
        if (_commitsPerSecond.IsEmpty) return [];
        var end = Math.Max(elapsedSeconds, _commitsPerSecond.Keys.Max() + 1);
        var result = new List<(int, double)>();
        for (long s = 0; s < end; s += bucketSeconds)
        {
            long n = 0;
            for (var i = s; i < s + bucketSeconds; i++) n += _commitsPerSecond.GetValueOrDefault(i);
            var length = Math.Min(bucketSeconds, end - s);
            result.Add(((int)s, n / length));
        }
        return result;
    }
}

/// <summary>Counts per stream: what was planned, what was sent and how it ended.</summary>
public sealed class StreamStats(string name, bool primary, long? planned)
{
    private long _issued, _committed, _failed, _unknown;
    private long _firstSendTicks = long.MaxValue, _lastEndTicks;

    public string Name { get; } = name;
    public bool Primary { get; } = primary;
    /// <summary>Planned commands (rate × duration, or the fixed count); null for open-ended background streams.</summary>
    public long? Planned { get; } = planned;
    public double MinCommittedFraction { get; init; } = 1;
    public long Issued => Interlocked.Read(ref _issued);
    public long Committed => Interlocked.Read(ref _committed);
    public long Failed => Interlocked.Read(ref _failed);
    public long Unknown => Interlocked.Read(ref _unknown);
    /// <summary>From the stream's first send to its last reply.</summary>
    public TimeSpan Active => Issued == 0 ? TimeSpan.Zero : TimeSpan.FromTicks(Interlocked.Read(ref _lastEndTicks) - Interlocked.Read(ref _firstSendTicks));

    public void Record(CommandStatus status, TimeSpan firstSend, TimeSpan end)
    {
        Interlocked.Increment(ref _issued);
        if (status == CommandStatus.Committed) Interlocked.Increment(ref _committed);
        else if (status == CommandStatus.Unknown) Interlocked.Increment(ref _unknown);
        else Interlocked.Increment(ref _failed);
        long seen;
        while (firstSend.Ticks < (seen = Interlocked.Read(ref _firstSendTicks)) && Interlocked.CompareExchange(ref _firstSendTicks, firstSend.Ticks, seen) != seen) { }
        while (end.Ticks > (seen = Interlocked.Read(ref _lastEndTicks)) && Interlocked.CompareExchange(ref _lastEndTicks, end.Ticks, seen) != seen) { }
    }
}

/// <summary>
/// Samples, from outside the path, how many sessions in the run's database are waiting on a
/// heavyweight lock (row locks show up here). Path-independent, so it compares paths fairly.
/// </summary>
public static class LockWaitSampler
{
    public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(20);

    public static async Task RunAsync(string connectionString, SampleSet waitingSessions, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(waitingSessions);
        try
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using var cmd = new NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'", conn);
            using var timer = new PeriodicTimer(Interval);
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
                waitingSessions.Add((long)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (NpgsqlException) when (waitingSessions.Count == 0)
        {
            // No server to sample (tests with an in-memory path): the report omits the line.
        }
    }
}
