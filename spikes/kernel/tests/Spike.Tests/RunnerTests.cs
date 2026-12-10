using System.Collections.Concurrent;
using Spike.Harness;
using Spike.Model;

namespace Spike.Tests;

/// <summary>An in-memory path that answers each attempt with <paramref name="respond"/>(command, attempt number).</summary>
internal sealed class FakePath(Func<Command, int, CommandOutcome> respond) : IPostingPath
{
    private readonly ConcurrentDictionary<Guid, int> _attempts = new();
    public string Name => "fake";
    public Task InitializeAsync(string connectionString, SeedData seed, RunContext context, CancellationToken ct) => Task.CompletedTask;
    public Task<CommandOutcome> ExecuteAsync(Command command, CancellationToken ct) =>
        Task.FromResult(respond(command, _attempts.AddOrUpdate(command.CommandId, 0, (_, n) => n + 1)));
    public Task<VerificationReport> VerifyAsync(RunLedger ledger, CancellationToken ct) => Task.FromResult(new VerificationReport([]));
    public ValueTask DisposeAsync() => default;
}

/// <summary>Runner mechanics and harness-level checks, without a database.</summary>
public class RunnerTests
{
    private const string NoServer = "Host=127.0.0.1;Port=1;Timeout=1";

    private static Task<RunResult> Run(Func<Command, int, CommandOutcome> respond, string workload = "smoke", TimeSpan? duration = null) =>
        WorkloadRunner.RunAsync(() => new FakePath(respond), NoServer, Workloads.Get(workload, duration));

    private static Check CheckNamed(RunResult r, string name) => r.Verification.Checks.Single(c => c.Name == name);

    [Fact]
    public async Task A_paced_stream_issues_exactly_its_planned_count()
    {
        var r = await Run((_, _) => CommandOutcome.Ok(0), duration: TimeSpan.FromSeconds(3));
        var s = Assert.Single(r.Streams);
        Assert.Equal(30, s.Planned);
        Assert.Equal(30, s.Issued);
        Assert.Equal(30, s.Committed);
        Assert.True(r.Verification.AllPassed, Report.ToText(r));
    }

    // Asserts wall-clock bounds (service max under 600 ms), so it runs on demand only.
    [Fact]
    [Trait("Category", "Timing")]
    public async Task A_slow_system_runs_past_its_duration_and_latency_shows_the_queueing()
    {
        // 2 writers × 5/s for 1 s, but each command takes 400 ms: the backlog must show.
        var r = await WorkloadRunner.RunAsync(() => new SlowPath(TimeSpan.FromMilliseconds(400)), NoServer, Workloads.Get("smoke", TimeSpan.FromSeconds(1)));
        Assert.Equal(10, r.Streams[0].Issued);
        Assert.True(r.Elapsed > TimeSpan.FromSeconds(1.8), $"elapsed {r.Elapsed}");
        var service = r.Metrics.CommittedService.Summarize();
        var queued = r.Metrics.CommittedWithQueueing.Summarize();
        Assert.InRange(service.Max, 390, 600);
        Assert.True(queued.Max > 1_000, $"max incl. queueing {queued.Max} ms");
    }

    [Fact]
    public async Task An_unknown_outcome_is_resubmitted_and_resolved()
    {
        var r = await Run((c, n) => c is PostPayment && n == 0 ? CommandOutcome.Unknown(CommandOutcome.CommitOutcomeUnknown) : n == 0 ? CommandOutcome.Ok(0) : CommandOutcome.Dup());
        var payments = r.Ledger.Commands.Values.Where(c => c.Command is PostPayment).ToList();
        Assert.NotEmpty(payments);
        Assert.All(payments, p => Assert.Equal(CommandStatus.Committed, p.Status));
        Assert.All(payments, p => Assert.Equal(2, p.Attempts.Count));
        Assert.Equal(payments.Count, r.Metrics.ResubmitDuplicates);
        Assert.True(r.Verification.AllPassed, Report.ToText(r));
    }

    [Fact]
    public async Task A_fault_then_a_lost_reply_then_a_duplicate_is_correct_and_passes()
    {
        // Attempt 1 hits a pre-commit fault, attempt 2 commits but loses its reply, attempt 3 finds it.
        static CommandOutcome Respond(Command c, int n) => (c, n) switch
        {
            (PostPayment, 0) => CommandOutcome.Failed(CommandOutcome.InjectedPrefix + FaultKind.BackendKill),
            (PostPayment, 1) => CommandOutcome.Unknown(CommandOutcome.InjectedPrefix + FaultKind.CommitReplyLost),
            (_, 0) => CommandOutcome.Ok(0),
            _ => CommandOutcome.Dup(),
        };
        var r = await Run(Respond, "faults", TimeSpan.FromSeconds(2));
        Assert.Contains(r.Ledger.Commands.Values, c => c.Attempts.Count == 3);
        Assert.True(CheckNamed(r, "Injected pre-commit faults never committed").Passed, Report.ToText(r));
        Assert.True(CheckNamed(r, "Lost commit replies resolved as duplicates").Passed, Report.ToText(r));
    }

    [Fact]
    public async Task A_duplicate_right_after_a_pre_commit_fault_fails()
    {
        static CommandOutcome Respond(Command c, int n) => (c, n) switch
        {
            (PostPayment, 0) => CommandOutcome.Failed(CommandOutcome.InjectedPrefix + FaultKind.BackendKill),
            (_, 0) => CommandOutcome.Ok(0),
            _ => CommandOutcome.Dup(),
        };
        var r = await Run(Respond, "faults", TimeSpan.FromSeconds(2));
        Assert.False(CheckNamed(r, "Injected pre-commit faults never committed").Passed);
    }

    [Fact]
    public async Task A_path_that_fails_everything_fails_the_harness_checks()
    {
        var r = await Run((_, _) => CommandOutcome.Failed("path.broken"));
        Assert.False(CheckNamed(r, "Only expected errors occurred").Passed);
        Assert.False(CheckNamed(r, "Enough commands committed").Passed);
    }

    [Fact]
    public async Task Expected_errors_pass_only_in_the_workload_that_expects_them()
    {
        static CommandOutcome RefuseSome(Command c, int n) => c.CommandId.ToByteArray()[0] < 40 ? CommandOutcome.Failed("stock.insufficient") : CommandOutcome.Ok(0);
        var hot = await Run(RefuseSome, "hot", TimeSpan.FromSeconds(1));
        var smoke = await Run(RefuseSome, "smoke", TimeSpan.FromSeconds(2));
        Assert.True(CheckNamed(hot, "Only expected errors occurred").Passed, Report.ToText(hot));
        Assert.False(CheckNamed(smoke, "Only expected errors occurred").Passed);
    }

    [Fact]
    public async Task Failed_attempts_are_in_the_all_attempts_latency()
    {
        var r = await Run((c, _) => c is PostPayment ? CommandOutcome.Failed("x") : CommandOutcome.Ok(0));
        var failed = r.Ledger.With(CommandStatus.Failed).Count();
        Assert.True(failed > 0);
        Assert.Equal(r.Metrics.Attempts, r.Metrics.AllAttempts.Count);
        Assert.Equal(failed, r.Metrics.FailedAttempts.Count);
        Assert.Equal(r.Ledger.Commands.Count - failed, r.Metrics.CommittedService.Count);
    }

    private sealed class SlowPath(TimeSpan delay) : IPostingPath
    {
        public string Name => "slow";
        public Task InitializeAsync(string connectionString, SeedData seed, RunContext context, CancellationToken ct) => Task.CompletedTask;
        public async Task<CommandOutcome> ExecuteAsync(Command command, CancellationToken ct)
        {
            await Task.Delay(delay, ct);
            return CommandOutcome.Ok(0);
        }
        public Task<VerificationReport> VerifyAsync(RunLedger ledger, CancellationToken ct) => Task.FromResult(new VerificationReport([]));
        public ValueTask DisposeAsync() => default;
    }
}
