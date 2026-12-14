using System.Text.Json.Serialization;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Scheduling.SchedulingKit;

namespace NewDay.Kernel.Tests.Scheduling;

/// <summary>A command whose member has another JSON name than its C# name.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Reference">Sent as <c>ref</c>.</param>
[ContractName("renamed.ping")]
public sealed record Ping(Guid CommandId, [property: JsonPropertyName("ref")] string Reference) : Command(CommandId);

/// <summary>A ping was handled.</summary>
/// <param name="Reference">The reference.</param>
[ContractName("renamed.pinged")]
public sealed record Pinged(string Reference) : Event;

/// <summary>The pings stream state.</summary>
/// <param name="Count">How many pings.</param>
public sealed record PingCount(int Count);

/// <summary>A module with a renamed member, to check required members by their JSON name.</summary>
public sealed class RenamedModule : IModule
{
    public string Name => "renamed";

    public void Register(IModuleBuilder builder) => builder
        .Event<Pinged>()
        .Projection<PingCount>("renamed.pings", (s, _) => new PingCount((s?.Count ?? 0) + 1))
        .Handle<Ping>((c, _) => Decision.Emit(StreamId.For("renamed.pings", c.CommandId), new Pinged(c.Reference)));
}

/// <summary>
/// Findings of the second review of PR #226: two workers whose clocks straddle an occurrence (X22, X70), required
/// members by JSON name and value (X8), a malformed Missed range, and the run list across schedules (X65).
/// </summary>
public sealed class ScheduleReviewTests
{
    private static readonly Recurrence Hourly = new("0 * * * *", "UTC");

    private static IEnumerable<DateTimeOffset> Covered(ScheduleRunRecorded run) =>
        run.Outcome == ScheduleRunOutcome.Missed
            ? Enumerable.Range(0, run.Count).Select(h => run.Occurrence.AddHours(h))
            : [run.Occurrence];

    // --- Major 1: two workers whose clocks straddle an occurrence ------------------------------------------------------

    [Fact]
    public async Task X22_two_workers_whose_clocks_straddle_an_occurrence_lose_none_and_repeat_none()
    {
        // [SCENARIO] Worker A's clock says 14:30 (11:00–13:00 skipped, 14:00 due); worker B's says 15:05 (11:00–14:00
        // skipped, 15:00 due). B reads the run stream before A records anything, A records Missed 11–13 and starts 14:00,
        // then B tries Missed 11–14 under the same record id. B must not go on to run 15:00 past A's 14:00: it waits for
        // its next tick. Every hour from 11:00 to 15:00 is then accounted for exactly once.
        var kit = new SchedulingKit().Given(new OpenAccount(Guid.NewGuid(), "A1", "A1"), NewSchedule(recurrence: Hourly));
        var clockA = new ManualClock(Monday10.AddHours(4).AddMinutes(30));
        var clockB = new ManualClock(Monday10.AddHours(5).AddMinutes(5));
        var gateA = new GateBeforeRun(kit.Kernel);
        var staleB = new GateAfterRunRead(kit.Kernel);
        var runnerA = new ScheduleRunner(gateA, kit.Catalog, kit.Kernel, kit.Kernel, kit.Principals, clockA);
        var runnerB = new ScheduleRunner(kit.Kernel, kit.Catalog, staleB, kit.Kernel, kit.Principals, clockB);
        var ct = TestContext.Current.CancellationToken;

        var b = runnerB.RunDueAsync(Tenant, ct);
        await staleB.Read.Task.WaitAsync(ct);
        var a = runnerA.RunDueAsync(Tenant, ct);
        await gateA.Blocked.Task.WaitAsync(ct);
        staleB.Go.SetResult();
        await b;
        gateA.Release.SetResult();
        await a;
        await new ScheduleRunner(kit.Kernel, kit.Catalog, kit.Kernel, kit.Kernel, kit.Principals, clockB).RunDueAsync(Tenant, ct);

        var runs = kit.Runs();
        Assert.Equal(Enumerable.Range(1, 5).Select(h => Monday10.AddHours(h)).ToArray(), runs.SelectMany(Covered).ToArray());
        var succeeded = runs.Count(r => r.Outcome == ScheduleRunOutcome.Succeeded);
        Assert.Equal(2, succeeded);
        Assert.Equal(succeeded * 10m, kit.Balance());
        Assert.DoesNotContain(runs, r => r.Outcome == ScheduleRunOutcome.Refused);
        ReplayAssert.RebuildsIdenticalState(kit.Kernel);
    }

    // --- Minor 3: required members by JSON name, and not null -----------------------------------------------------------

    [Fact]
    public void X8_an_explicit_null_does_not_give_a_required_member() =>
        Scenario.For(new ToyModule(), new SchedulerModule())
            .When(NewSchedule([new ScheduledStep("toy.deposit", Json("""{"accountNo":"A1","amount":null}"""))]))
            .ThenRefused(ScheduleErrorCodes.StepInvalid, "steps[0].arguments");

    [Fact]
    public void X8_a_required_member_is_given_under_its_json_name()
    {
        Scenario.For(new RenamedModule(), new SchedulerModule())
            .When(NewSchedule([new ScheduledStep("renamed.ping", Json("""{"ref":"x"}"""))]))
            .ThenNoEvents();
        Scenario.For(new RenamedModule(), new SchedulerModule())
            .When(NewSchedule([new ScheduledStep("renamed.ping", Json("""{"ref":null}"""))]))
            .ThenRefused(ScheduleErrorCodes.StepInvalid, "steps[0].arguments");
    }

    // --- Minor 7: a malformed Missed range ---------------------------------------------------------------------------------

    [Fact]
    public void Record_run_refuses_a_missed_range_that_ends_before_it_starts_as_invalid_arguments() =>
        Scenario.For(new ToyModule(), new SchedulerModule())
            .GivenExecuted(NewSchedule())
            .When(new RecordScheduleRun(Guid.NewGuid(), Code, Nov(10, 16), ScheduleRunOutcome.Missed, null, [], 2, Nov(9, 16)))
            .ThenRefused(ScheduleErrorCodes.InvalidArguments, "through");

    // --- Minor 6: the run list across schedules ----------------------------------------------------------------------------

    [Fact]
    public async Task X65_the_unfiltered_run_list_merges_the_newest_runs_of_every_schedule()
    {
        // [SCENARIO] A busy schedule has more than 5000 runs; a quiet one ran last. Its run is the newest and comes first.
        var kit = new SchedulingKit().Given(NewSchedule(code: "busy", recurrence: new Recurrence("* * * * *", "UTC")), NewSchedule(code: "quiet"));
        var system = new CommandContext(Tenant, Company, ScheduleRunner.SystemActor);
        var refusal = ScheduleRunError.Of(new TypedError("toy.account-not-found", "No account."));
        for (var i = 0; i < 5_050; i++)
        {
            Assert.True(kit.Kernel.Execute(system, CommandPlan.Of(new RecordScheduleRun(Guid.NewGuid(), "busy", Monday10.AddMinutes(1 + i), ScheduleRunOutcome.Refused, null, [refusal]))).Succeeded);
        }

        var latest = Monday10.AddDays(10);
        Assert.True(kit.Kernel.Execute(system, CommandPlan.Of(new RecordScheduleRun(Guid.NewGuid(), "quiet", latest, ScheduleRunOutcome.Missed, null, [], 3, latest.AddDays(2)))).Succeeded);

        var query = Assert.Single(kit.Catalog.Queries, q => q.Name == ScheduleReadNames.RunList);
        var page = await query.Read(new ReadScope(Tenant, Company, kit.Kernel, kit.Kernel, kit.Kernel.Explainer()), new QueryRequest(new Dictionary<string, string>(), null, 100), TestContext.Current.CancellationToken);
        var rows = page.Rows.Cast<ScheduleRunRow>().ToArray();

        Assert.Equal(100, rows.Length);
        Assert.Equal(("quiet", latest, "missed", 3, (DateTimeOffset?)latest.AddDays(2)), (rows[0].Schedule, rows[0].Occurrence, rows[0].Outcome, rows[0].Count, rows[0].Through));
        Assert.Equal(Monday10.AddMinutes(5_050), rows[1].Occurrence);
        Assert.Equal((1, (DateTimeOffset?)null), (rows[1].Count, rows[1].Through));
    }

    /// <summary>Blocks an occurrence's run plan (one ending with a Succeeded record) until released.</summary>
    private sealed class GateBeforeRun(IKernel inner) : IKernel
    {
        public TaskCompletionSource Blocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
            inner.SimulateAsync(context, plan, cancellationToken);

        public async Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default)
        {
            if (plan.Commands[^1] is RecordScheduleRun { Outcome: ScheduleRunOutcome.Succeeded } && Blocked.TrySetResult())
            {
                await Release.Task.WaitAsync(cancellationToken);
            }

            return await inner.ExecuteAsync(context, plan, cancellationToken);
        }
    }

    /// <summary>Returns the run stream as read, but only after the test says go (the reader's view goes stale meanwhile).</summary>
    private sealed class GateAfterRunRead(InMemoryKernel inner) : IStateStore
    {
        public TaskCompletionSource Read { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Go { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<StateRow?> GetStateAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default)
        {
            var row = await inner.GetStateAsync(tenant, stream, cancellationToken);
            if (stream.Category == Schedules.RunCategory && Read.TrySetResult())
            {
                await Go.Task.WaitAsync(cancellationToken);
            }

            return row;
        }

        public Task<IReadOnlyList<StateRow>> ListStatesAsync(TenantId tenant, string category, string keyPrefix, string? after, int limit, CancellationToken cancellationToken = default) =>
            inner.ListStatesAsync(tenant, category, keyPrefix, after, limit, cancellationToken);
    }
}
