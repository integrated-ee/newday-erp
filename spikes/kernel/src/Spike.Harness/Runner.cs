using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Spike.Model;

namespace Spike.Harness;

public sealed record RunResult(
    string Path,
    WorkloadSpec Workload,
    TimeSpan Elapsed,
    RunMetrics Metrics,
    PathMetrics PathMetrics,
    IReadOnlyList<StreamStats> Streams,
    IReadOnlyDictionary<FaultKind, int> FaultsInjected,
    Summary LockWaitingSessions,
    RunLedger Ledger,
    VerificationReport Verification);

public static class WorkloadRunner
{
    /// <summary>Most attempts per command: the first, a resubmit after an injected failure, and one more to resolve an unknown outcome.</summary>
    public const int MaxAttempts = 3;

    public static Task<RunResult> RunAsync(
        Func<IPostingPath> createPath, string connectionString, WorkloadSpec spec, int seed = 42, CancellationToken ct = default) =>
        RunAsync(createPath, connectionString, spec, seed, networkFaults: true, ct);

    /// <param name="networkFaults">False runs a fault workload without the TCP fault proxy, for a server that requires TLS.</param>
    public static async Task<RunResult> RunAsync(
        Func<IPostingPath> createPath, string connectionString, WorkloadSpec spec, int seed, bool networkFaults, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(createPath);
        ArgumentNullException.ThrowIfNull(spec);
        Pacer.UseHighResolutionTimer();
        // Every writer awaits I/O on the thread pool; start with enough threads that pool ramp-up
        // never shows up as latency on small machines (CI runners, the Azure load generator).
        ThreadPool.GetMinThreads(out var minWorkers, out var minIo);
        ThreadPool.SetMinThreads(Math.Max(minWorkers, spec.Streams.Sum(st => st.Writers) * 2 + 8), minIo);
        var seedData = SeedData.Create(seed);
        if (spec.HotItemOpeningQuantity is { } hot) seedData = seedData with { HotItemOpeningQuantity = hot };

        // The proxy needs plaintext. Against a server that requires TLS (Azure) the caller turns network
        // faults off, and only constraint-violation and backend-kill faults are injected.
        await using var proxy = spec.UsesNetworkFaults && networkFaults ? NetworkFaultProxy.Start(connectionString) : null;
        var faults = spec.UsesNetworkFaults ? new RandomFaultInjector(spec.FaultRate, spec.ReplyLostRate, seed, network: proxy is not null) : null;
        var pathMetrics = new PathMetrics();
        var metrics = new RunMetrics();
        var records = new ConcurrentDictionary<Guid, CommandRecord>();
        var streams = spec.Streams.Select(s => new StreamStats(s.Name, s.Primary, s.Planned) { MinCommittedFraction = s.MinCommittedFraction }).ToList();

        await using var path = createPath();
        var context = new RunContext((IFaultInjector?)faults ?? NoFaults.Instance, pathMetrics, proxy);
        await path.InitializeAsync(proxy?.Proxied(connectionString) ?? connectionString, seedData, context, ct).ConfigureAwait(false);

        using var stopBackground = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var lockWaits = new SampleSet();
        var sampler = LockWaitSampler.RunAsync(connectionString, lockWaits, stopBackground.Token);
        var clock = Stopwatch.StartNew();
        var primary = new List<Task>();
        var background = new List<Task>();
        for (var s = 0; s < spec.Streams.Count; s++)
        {
            for (var w = 0; w < spec.Streams[s].Writers; w++)
            {
                var (streamIndex, ctx) = (s, new WriterContext(new Random(Seeds.For(seed, s, w)), w, seedData));
                var token = spec.Streams[s].Primary ? ct : stopBackground.Token;
                var task = Task.Run(() => WriterLoop(streamIndex, ctx, token), CancellationToken.None);
                (spec.Streams[s].Primary ? primary : background).Add(task);
            }
        }

        await Task.WhenAll(primary).ConfigureAwait(false);
        var elapsed = clock.Elapsed;
        await stopBackground.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(background).ConfigureAwait(false);
        await sampler.ConfigureAwait(false);

        var ledger = new RunLedger(records);
        var pathReport = await path.VerifyAsync(ledger, ct).ConfigureAwait(false);
        var verification = new VerificationReport([.. HarnessChecks.Evaluate(spec, ledger, streams, metrics), .. pathReport.Checks]);
        return new RunResult(path.Name, spec, elapsed, metrics, pathMetrics, streams,
            faults?.InjectedByKind ?? new Dictionary<FaultKind, int>(), lockWaits.Summarize(), ledger, verification);

        async Task WriterLoop(int streamIndex, WriterContext ctx, CancellationToken token)
        {
            var stream = spec.Streams[streamIndex];
            var stats = streams[streamIndex];
            var start = stream.Offset(ctx.Writer);
            var previousEnd = TimeSpan.Zero;
            for (long seq = 0; stream.PlannedPerWriter is not { } planned || seq < planned; seq++)
            {
                if (token.IsCancellationRequested) return;
                var intended = clock.Elapsed;
                if (stream.RatePerWriter is { } rate)
                {
                    intended = start + TimeSpan.FromSeconds(seq / rate);
                    try { await Pacer.WaitUntilAsync(clock, intended, token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                }

                var sent = clock.Elapsed;
                // Late because the previous command overran: that is backlog, measured from the intended time.
                // Otherwise any lateness is timer slop: excluded from latency, reported as send lateness.
                var queued = previousEnd > intended;
                if (stream.RatePerWriter is not null && !queued) metrics.SendLateness.Add((sent - intended).TotalMilliseconds);

                ctx.Sequence = seq;
                var command = stream.Next(ctx);
                var attempts = new List<CommandOutcome>();
                do
                {
                    faults?.StartAttempt(command.CommandId, attempts.Count);
                    var attemptSent = clock.Elapsed;
                    var outcome = await Execute(command).ConfigureAwait(false);
                    metrics.RecordAttempt(outcome, (clock.Elapsed - attemptSent).TotalMilliseconds, isResubmit: attempts.Count > 0);
                    attempts.Add(outcome);
                } while (ShouldResubmit(attempts));

                var end = clock.Elapsed;
                previousEnd = end;
                var record = new CommandRecord(command, stream.Name, ctx.Writer, seq, attempts);
                records.TryAdd(command.CommandId, record);
                metrics.RecordCommand(record, (end - sent).TotalMilliseconds, (end - (queued ? intended : sent)).TotalMilliseconds, end.TotalSeconds);
                stats.Record(record.Status, sent, end);
            }
        }

        bool ShouldResubmit(List<CommandOutcome> attempts)
        {
            if (attempts.Count >= MaxAttempts) return false;
            var last = attempts[^1];
            // A client that does not know whether its command committed must find out: always resubmit.
            if (last.Status == OutcomeStatus.Unknown) return true;
            // An injected pre-commit failure is resubmitted once, when the workload asks for it.
            return spec.ResubmitFailures && last is { Status: OutcomeStatus.Failed, IsInjected: true }
                && attempts.Count(a => a is { Status: OutcomeStatus.Failed, IsInjected: true }) == 1;
        }

        async Task<CommandOutcome> Execute(Command command)
        {
            try
            {
                return await path.ExecuteAsync(command, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
#pragma warning disable CA1031 // A path that throws is recorded as a failed command; the run goes on.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                return CommandOutcome.Failed("exception:" + ex.GetType().Name);
            }
        }
    }
}

/// <summary>
/// Waits until an intended send time. Task.Delay on Windows wakes on the 15.6 ms system tick, so
/// the process asks for 1 ms timer resolution and the last ~2 ms are spent yielding.
/// </summary>
public static class Pacer
{
    private static int _initialized;

    /// <summary>
    /// Asks for a 1 ms timer. Windows 11 ignores that request from a process without a visible
    /// window (power throttling), which left paced sends 5–15 ms late when the runner ran headless,
    /// so the process first opts out of timer-resolution throttling.
    /// </summary>
    public static void UseHighResolutionTimer()
    {
        if (Interlocked.Exchange(ref _initialized, 1) != 0 || !OperatingSystem.IsWindows()) return;
        var state = new PowerThrottlingState { Version = 1, ControlMask = IgnoreTimerResolution, StateMask = 0 };
        _ = SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, ref state, (uint)Marshal.SizeOf<PowerThrottlingState>());
        _ = TimeBeginPeriod(1);
    }

    private const int ProcessPowerThrottling = 4;
    private const uint IgnoreTimerResolution = 0x4;   // PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    /// <summary>
    /// Waits until <paramref name="target"/> on <paramref name="clock"/>. No spinning: a spin loop
    /// holds a thread-pool thread per writer and starves the pool on small machines, which made
    /// wake-ups arrive up to a second late on 2-core Linux runners. With a 1 ms timer (Windows after
    /// <see cref="UseHighResolutionTimer"/>; Linux by default) Task.Delay is accurate to about 1-2 ms,
    /// and the runner reports any lateness separately from latency.
    /// </summary>
    public static async Task WaitUntilAsync(Stopwatch clock, TimeSpan target, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var wait = target - clock.Elapsed;
        if (wait > TimeSpan.Zero) await Task.Delay(wait, ct).ConfigureAwait(false);
    }

#pragma warning disable SYSLIB1054 // LibraryImport would need unsafe code enabled for one blittable call.
    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint TimeBeginPeriod(uint periodMs);

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessInformation(IntPtr process, int informationClass, ref PowerThrottlingState information, uint size);

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetCurrentProcess();
#pragma warning restore SYSLIB1054
}

/// <summary>Checks the harness can make from outside, the same for every path.</summary>
public static class HarnessChecks
{
    public static IReadOnlyList<Check> Evaluate(WorkloadSpec spec, RunLedger ledger, IReadOnlyList<StreamStats> streams, RunMetrics metrics)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(streams);
        ArgumentNullException.ThrowIfNull(metrics);
        var checks = new List<Check>();

        // A real connection loss during COMMIT can happen anywhere and is resolved by resubmitting.
        bool Expected(string code) => code == CommandOutcome.CommitOutcomeUnknown
            || spec.ExpectedErrors.Any(e => e.EndsWith(':') ? code.StartsWith(e, StringComparison.Ordinal) : code == e);
        var unexpected = metrics.AttemptErrors.Where(e => !Expected(e.Key)).OrderBy(e => e.Key, StringComparer.Ordinal).ToList();
        var allowed = spec.ExpectedErrors.Count == 0 ? "none" : string.Join(", ", spec.ExpectedErrors);
        checks.Add(new("Only expected errors occurred", unexpected.Count == 0,
            unexpected.Count == 0
                ? $"allowed: {allowed}; seen: {Describe(metrics.AttemptErrors)}"
                : $"unexpected: {Describe(unexpected)} (allowed: {allowed})"));

        var shortfalls = new List<string>();
        foreach (var s in streams)
        {
            var target = s.Planned ?? s.Issued;
            var needed = (long)Math.Ceiling(s.MinCommittedFraction * target);
            var ok = s.Committed >= needed && (s.Planned is null || s.Issued == s.Planned) && (!s.Primary || target > 0);
            if (!ok) shortfalls.Add(string.Create(CultureInfo.InvariantCulture,
                $"{s.Name}: {s.Committed} committed of {s.Issued} issued, {s.Planned?.ToString(CultureInfo.InvariantCulture) ?? "open-ended"} planned, needed {needed}"));
        }
        checks.Add(new("Enough commands committed", shortfalls.Count == 0,
            shortfalls.Count == 0
                ? string.Join("; ", streams.Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.Name} {s.Committed}/{s.Planned ?? s.Issued} (min {s.MinCommittedFraction:P0})")))
                : string.Join("; ", shortfalls)));

        if (spec.UsesNetworkFaults)
        {
            // Injected pre-commit faults happen before COMMIT, so a resubmit must never find the command committed.
            // Only the attempt right after the fault is judged: a later attempt may rightly be a
            // Duplicate (e.g. fault, then a commit whose reply is lost, then a resubmit that finds it).
            var afterFault = ledger.Commands.Values.SelectMany(r => r.ResubmitsAfterPreCommitFault).ToList();
            var found = afterFault.Count(a => a.Duplicate);
            checks.Add(new("Injected pre-commit faults never committed", found == 0,
                $"{afterFault.Count} resubmits right after an injected pre-commit fault, {found} found the command already committed"));

            // A lost reply hides a successful commit, so the attempt right after it must find it.
            var afterLost = ledger.Commands.Values.SelectMany(r => r.ResubmitsAfterLostReply).ToList();
            var notFound = afterLost.Count(a => a?.Duplicate != true);
            checks.Add(new("Lost commit replies resolved as duplicates", notFound == 0,
                $"{afterLost.Count} commit replies lost, {notFound} not followed by a resubmit that found the commit"));
        }
        return checks;
    }

    private static string Describe(IEnumerable<KeyValuePair<string, long>> errors)
    {
        var list = errors.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => $"{e.Key} {e.Value}").ToList();
        return list.Count == 0 ? "none" : string.Join(", ", list);
    }
}
