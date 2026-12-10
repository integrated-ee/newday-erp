using static NewDay.Kernel.Postgres.Tests.FollowUpPolicyKit;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/reactor-follow-up-policy.md FP52, FP53 and FP39d on PostgreSQL: a change to what a follow-up was
/// derived from, between the phases of a plan or while an approval runs, never lets a stale follow-up commit under an
/// approval (decision 13); and the step cap of decision 7 uses the kernel's configured plan limit.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class FollowUpPolicyConcurrencyTests(PostgresServer server) : IAsyncDisposable
{
    private const int Rounds = 6;

    private static readonly PolicyRule FuApprove = Rule("fu-approve", ActorKind.Agent, "pay-test.pay", AutonomyLevel.ApprovalRequired, "payload.amount >= 1000.0");

    private readonly Interference _interference = new();
    private readonly PolicyClock _clock = new();
    private readonly List<PostgresKernel> _kernels = [];

    public async ValueTask DisposeAsync()
    {
        foreach (var kernel in _kernels)
        {
            await kernel.DisposeAsync();
        }
    }

    /// <summary>Two kernels on one new database, the first with the between-phases hook; the receipt series is defined.</summary>
    private async Task<(PostgresKernel Kernel, PostgresKernel Other)> StartAsync(int maxSteps = CommandPlan.DefaultMaxSteps)
    {
        _clock.Now = At;
        var connectionString = await server.CreateDatabaseAsync();
        IModule[] modules = [new PayTestModule(followUps: true), new MemoTestModule()];
        var kernel = await PostgresKernel.CreateAsync(connectionString, modules, new PostgresKernelOptions { Time = _clock, Hooks = _interference.Hooks, MaxSteps = maxSteps }, Ct);
        _kernels.Add(kernel);
        var other = await PostgresKernel.CreateAsync(connectionString, modules, new PostgresKernelOptions { Time = _clock, MaxSteps = maxSteps }, Ct);
        _kernels.Add(other);
        await kernel.GivenAsync(ReceiptSeries());
        return (kernel, other);
    }

    private static async Task CommitAsync(IKernel kernel, CommandContext context, Command command)
    {
        var result = await kernel.ExecuteAsync(context, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed, Canon.Json(result.Errors));
    }

    [Fact]
    public async Task FP52_a_forward_set_between_the_phases_makes_the_plan_decide_again_and_store_the_new_follow_up()
    {
        // [SCENARIO] FP52 (decision 13 read sets, FPE1)
        var (kernel, other) = await StartAsync();
        await CommitAsync(kernel, Ann, new UpdatePolicy(Id(), [FuApprove]));
        var batch = Batch(E("A", 10m), E("B", 1500m));
        _interference.Target = batch.CommandId;
        _interference.Action = _ => CommitAsync(other, Ann, new SetForward(Id(), "B", "C"));

        var result = await kernel.ExecuteAsync(Bot, CommandPlan.Of(batch), Ct);

        // The forward was committed between the phases (the hook ran), after phase 1 had derived a payment to B; a stored
        // follow-up paying C is only possible if the plan was decided again on the new read (FPE1). Whether that happens
        // in phase 2 of the same attempt or in a new attempt is the kernel's choice.
        Assert.NotEmpty(_interference.Attempts);
        Assert.Equal("C", (await other.StateAsync<ForwardState>(PayFollowUps.Forward("B"), Ct))?.To);
        Assert.False(result.Committed);
        Assert.Equal(new PolicyFollowUp("pay-test.pay", PayId(batch, 1), "pay-test.batch"), result.Policy?.FollowUp);
        var log = await kernel.ReadLogAsync(Ct);
        var requested = (ApprovalRequested)Assert.Single(log, e => e.Event is ApprovalRequested).Event;
        Assert.NotNull(requested.FollowUps);
        AssertPayment(requested.FollowUps[1], PayId(batch, 1), "C", 1500m);
        Assert.Equal("C", ((Pay)result.Steps[2].Command).Account);
        Assert.DoesNotContain(log, e => e.Event is Paid);
    }

    [Fact]
    public async Task FP53_an_approval_racing_a_forward_never_commits_the_forwarded_payment()
    {
        // [SCENARIO] FP53, [INVARIANT] FP-P2 under concurrency: each round Ben approves on one app server while Ann sets
        // the forward of that round's account on the other.
        var (kernel, other) = await StartAsync();
        await CommitAsync(kernel, Ann, new UpdatePolicy(Id(), [FuApprove]));

        for (var round = 1; round <= Rounds; round++)
        {
            var from = $"B{round}";
            var to = $"C{round}";
            var batch = Batch(E($"A{round}", 10m), E(from, 1500m));
            var proposed = await kernel.ExecuteAsync(Bot, CommandPlan.Of(batch), Ct);
            var approvalId = proposed.Policy?.ApprovalId ?? throw new InvalidOperationException(Canon.Json(proposed.Errors));

            var results = await Task.WhenAll(
                Task.Run(() => kernel.ExecuteAsync(Ben, CommandPlan.Of(new ApproveApproval(Id(), approvalId)), Ct), Ct),
                Task.Run(() => other.ExecuteAsync(Ann, CommandPlan.Of(new SetForward(Id(), from, to)), Ct), Ct));

            Assert.True(results[1].Committed, Canon.Json(results[1].Errors));
            var paid = (await kernel.ReadLogAsync(Ct)).Where(e => e.Event is Paid).Select(e => (Paid)e.Event).ToArray();
            Assert.DoesNotContain(paid, p => p.Account == to);
            var state = await kernel.StateAsync<ApprovalState>(Approvals.Stream(Ctx.Company, approvalId), Ct);
            if (results[0].Committed)
            {
                Assert.Equal(ApprovalStatus.Approved, state?.Status);
                Assert.Contains(paid, p => p.Account == from && p.Amount == 1500m);
            }
            else
            {
                Assert.Contains(results[0].Errors, e => e.Code == FollowUpsChanged);
                Assert.Equal(ApprovalStatus.Pending, state?.Status);
                Assert.DoesNotContain(paid, p => p.Account == from);
            }
        }
    }

    [Fact]
    public async Task FP39d_at_a_configured_cap_of_ten_a_ten_step_proposal_is_refused_and_a_nine_step_one_is_stored()
    {
        // [SCENARIO] FP39d as written: the step cap at 10, Bot's batch with 9 entries (10 steps), one of 1500.00.
        var (kernel, _) = await StartAsync(maxSteps: 10);
        await CommitAsync(kernel, Ann, new UpdatePolicy(Id(), [FuApprove]));
        var ten = Batch([.. Enumerable.Range(0, 9).Select(i => E("A", i == 0 ? 1500m : 1m))]);
        var nine = Batch([.. Enumerable.Range(0, 8).Select(i => E("A", i == 0 ? 1500m : 1m))]);

        var simulated = await kernel.SimulateAsync(Bot, CommandPlan.Of(ten), Ct);
        var refused = await kernel.ExecuteAsync(Bot, CommandPlan.Of(ten), Ct);
        var stored = await kernel.ExecuteAsync(Bot, CommandPlan.Of(nine), Ct);

        Assert.Contains(simulated.Errors, e => e.Code == KernelErrorCodes.InvalidPlan);
        Assert.False(refused.Committed);
        Assert.Contains(refused.Errors, e => e.Code == KernelErrorCodes.InvalidPlan);
        Assert.Null(refused.Policy?.ApprovalId);
        Assert.True(stored.Succeeded, Canon.Json(stored.Errors));
        Assert.NotNull(stored.Policy?.ApprovalId);
        var log = await kernel.ReadLogAsync(Ct);
        var requested = (ApprovalRequested)Assert.Single(log, e => e.Event is ApprovalRequested).Event;
        Assert.Equal(nine.CommandId, requested.PlanId);
        Assert.DoesNotContain(log, e => e.Event is Paid);
    }
}
