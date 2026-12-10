using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Spike.Harness;

public static class Report
{
    public static string ToText(RunResult r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var m = r.Metrics;
        var secs = r.Elapsed.TotalSeconds;
        var issued = r.Streams.Sum(s => s.Issued);
        var sb = new StringBuilder();
        void L(string s = "") => sb.AppendLine(s);
        string F(double v, string f = "0.0") => double.IsNaN(v) ? "-" : v.ToString(f, CultureInfo.InvariantCulture);
        string Row(string name, Summary s) => $"| {name} | {s.Count} | {F(s.P50)} | {F(s.P95)} | {F(s.P99)} | {F(s.Max)} |";

        L($"Path: {r.Path}   Workload: {r.Workload.Name}   Elapsed: {F(secs)} s (until the primary streams finished)");
        L($"  {r.Workload.Description}");
        L();
        L("| Stream | Planned | Issued | Committed | Failed | Unknown | Active (s) | Committed/s |");
        L("| --- | --- | --- | --- | --- | --- | --- | --- |");
        foreach (var s in r.Streams)
        {
            var active = s.Active.TotalSeconds;
            L($"| {s.Name}{(s.Primary ? "" : " (background)")} | {s.Planned?.ToString(CultureInfo.InvariantCulture) ?? "-"} | {s.Issued} | {s.Committed} | {s.Failed} | {s.Unknown} | {F(active)} | {F(active > 0 ? s.Committed / active : double.NaN)} |");
        }
        L();
        L("| Measure | Value |");
        L("| --- | --- |");
        L($"| Attempts | {m.Attempts} ({m.Resubmits} resubmits, {m.ResubmitDuplicates} of them found the command already committed) |");
        L($"| Attempt errors | {(m.AttemptErrors.Count == 0 ? "none" : string.Join(", ", m.AttemptErrors.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => $"{e.Key}: {e.Value}")))} |");
        if (r.FaultsInjected.Count > 0)
            L($"| Faults injected | {string.Join(", ", r.FaultsInjected.Select(f => $"{f.Key}: {f.Value}"))} |");
        L($"| Commands with path retries | {m.CommandsWithPathRetries} ({F(issued == 0 ? 0 : 100.0 * m.CommandsWithPathRetries / issued, "0.00")}% of {issued} issued) |");
        L($"| Path retries (total) | {r.PathMetrics.Retries} |");
        var late = m.SendLateness.Summarize();
        if (late.Count > 0) L($"| Pacing: send lateness p50 / p95 / max (ms) | {F(late.P50, "0.00")} / {F(late.P95, "0.00")} / {F(late.Max, "0.00")} |");
        var lw = r.LockWaitingSessions;
        if (lw.Count > 0)
            L($"| Sessions waiting on a lock (sampled every {LockWaitSampler.Interval.TotalMilliseconds} ms): mean / p95 / max | {F(lw.Mean, "0.00")} / {F(lw.P95, "0")} / {F(lw.Max, "0")} (≈ {F(lw.Mean * secs, "0.0")} session-s) |");
        var hot = r.PathMetrics.HotRowStatementMs.Summarize();
        if (hot.Count > 0) L($"| Hot-row statement time incl. lock wait, p95 / max (ms) | {F(hot.P95)} / {F(hot.Max)} |");
        var lag = r.PathMetrics.SubscriberLagMs.Summarize();
        if (lag.Count > 0) L($"| Subscriber lag p95 / max (ms) | {F(lag.P95)} / {F(lag.Max)} |");
        L();
        L("| Latency (ms) | Count | p50 | p95 | p99 | Max |");
        L("| --- | --- | --- | --- | --- | --- |");
        L(Row("Committed commands, service (send → final reply)", m.CommittedService.Summarize()));
        L(Row("Committed commands, incl. queueing", m.CommittedWithQueueing.Summarize()));
        L(Row("All attempts, any outcome", m.AllAttempts.Summarize()));
        var failed = m.FailedAttempts.Summarize();
        if (failed.Count > 0) L(Row("Failed attempts", failed));
        L();
        L("| Command (committed) | Count | p50 | p95 | p99 | p95 incl. queueing |");
        L("| --- | --- | --- | --- | --- | --- |");
        foreach (var (kind, (s, q)) in m.ByKind()) L($"| {kind} | {s.Count} | {F(s.P50)} | {F(s.P95)} | {F(s.P99)} | {F(q.P95)} |");
        L();
        var buckets = m.Throughput(secs > 120 ? 30 : 5, secs);
        if (buckets.Count > 1)
            L("Throughput per bucket (commits/s, all streams): " + string.Join("  ", buckets.Select(b => $"{b.StartSecond}s:{F(b.PerSecond)}")));
        L();
        L("Checks:");
        foreach (var c in r.Verification.Checks) L($"  [{(c.Passed ? "PASS" : "FAIL")}] {c.Name} — {c.Detail}");
        return sb.ToString();
    }

    public static string ToJson(RunResult r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var m = r.Metrics;
        return JsonSerializer.Serialize(new
        {
            path = r.Path,
            workload = r.Workload.Name,
            elapsedSeconds = r.Elapsed.TotalSeconds,
            streams = r.Streams.Select(s => new
            {
                s.Name, s.Primary, s.Planned, s.Issued, s.Committed, s.Failed, s.Unknown,
                activeSeconds = s.Active.TotalSeconds,
                committedPerSecond = s.Active.TotalSeconds > 0 ? s.Committed / s.Active.TotalSeconds : double.NaN,
            }),
            attempts = m.Attempts,
            resubmits = m.Resubmits,
            resubmitDuplicates = m.ResubmitDuplicates,
            attemptErrors = m.AttemptErrors,
            faultsInjected = r.FaultsInjected.ToDictionary(f => f.Key.ToString(), f => f.Value),
            latency = new
            {
                committedService = m.CommittedService.Summarize(),
                committedWithQueueing = m.CommittedWithQueueing.Summarize(),
                allAttempts = m.AllAttempts.Summarize(),
                failedAttempts = m.FailedAttempts.Summarize(),
            },
            sendLateness = m.SendLateness.Summarize(),
            byKind = m.ByKind().ToDictionary(k => k.Key, k => new { service = k.Value.Service, withQueueing = k.Value.WithQueueing }),
            commandsWithPathRetries = m.CommandsWithPathRetries,
            pathRetries = r.PathMetrics.Retries,
            lockWaitingSessions = r.LockWaitingSessions,
            hotRowStatement = r.PathMetrics.HotRowStatementMs.Summarize(),
            subscriberLag = r.PathMetrics.SubscriberLagMs.Summarize(),
            throughput = m.Throughput(5, r.Elapsed.TotalSeconds).Select(b => new { b.StartSecond, b.PerSecond }),
            checks = r.Verification.Checks,
            allChecksPassed = r.Verification.AllPassed,
        }, JsonOptions);
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };
}
