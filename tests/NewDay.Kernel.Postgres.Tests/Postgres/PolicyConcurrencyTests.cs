using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/slice-4/policy-engine.md PE53–PE55 on PostgreSQL: two app servers (two kernels on one database)
/// deciding the same approval at once commit it once; a policy change between the phases of an agent's command reruns
/// it under the new policy.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class PolicyConcurrencyTests(PostgresServer server) : IAsyncDisposable
{
    private const int Rounds = 8;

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

    /// <summary>Two kernels on one new database: the first with the between-phases hook. The receipt series is defined.</summary>
    private async Task<(PostgresKernel Kernel, PostgresKernel Other)> StartAsync()
    {
        _clock.Now = At;
        var connectionString = await server.CreateDatabaseAsync();
        IModule[] modules = [new PayTestModule(), new MemoTestModule()];
        var kernel = await PostgresKernel.CreateAsync(connectionString, modules, new PostgresKernelOptions { Time = _clock, Hooks = _interference.Hooks }, Ct);
        _kernels.Add(kernel);
        var other = await PostgresKernel.CreateAsync(connectionString, modules, new PostgresKernelOptions { Time = _clock }, Ct);
        _kernels.Add(other);
        await kernel.GivenAsync(ReceiptSeries());
        return (kernel, other);
    }

    private static async Task SetPolicyAsync(PostgresKernel kernel, params PolicyRule[] rules)
    {
        var result = await kernel.ExecuteAsync(Ann, CommandPlan.Of(new UpdatePolicy(Id(), rules)), Ct);
        Assert.True(result.Committed, Canon.Json(result.Errors));
    }

    private static async Task<Guid> ProposeAsync(PostgresKernel kernel, decimal amount)
    {
        var result = await kernel.ExecuteAsync(Bot, CommandPlan.Of(PayA(amount)), Ct);
        return result.Policy?.ApprovalId ?? throw new InvalidOperationException($"Given: a pending approval, got {Canon.Json(result.Errors)}.");
    }

    private static Task<ExecutionResult> DecideAsync(PostgresKernel kernel, CommandContext who, Command command) =>
        Task.Run(() => kernel.ExecuteAsync(who, CommandPlan.Of(command), Ct), Ct);

    [Fact]
    public async Task PE53_two_approvers_approving_at_once_commit_the_approval_once()
    {
        // [SCENARIO] PE53, [INVARIANT] PE-P2 under concurrency: each round, Cy on one app server and Ben on the other (Ann may not: Bot works for her)
        // approve the same pending payment at the same moment.
        var (kernel, other) = await StartAsync();
        await SetPolicyAsync(kernel, Rule("approve", ActorKind.Agent, "pay-test.pay", AutonomyLevel.ApprovalRequired));

        for (var round = 1; round <= Rounds; round++)
        {
            var approvalId = await ProposeAsync(kernel, round);

            var results = await Task.WhenAll(
                DecideAsync(kernel, Cy, new ApproveApproval(Id(), approvalId)),
                DecideAsync(other, Ben, new ApproveApproval(Id(), approvalId)));

            var winners = results.Where(r => r.Committed && r.Succeeded && !r.Duplicate).ToArray();
            Assert.Single(winners);
            var loser = Assert.Single(results, r => !(r.Committed && r.Succeeded && !r.Duplicate));
            Assert.Contains(loser.Errors, e => e.Code == ApprovalErrorCodes.NotPending);
            var state = await kernel.StateAsync<ApprovalState>(Approvals.Stream(Ctx.Company, approvalId), Ct);
            Assert.Equal(ApprovalStatus.Approved, state?.Status);
        }

        var log = await kernel.ReadLogAsync(Ct);
        var paid = log.Where(e => e.Event is Paid).Select(e => (Paid)e.Event).ToArray();
        Assert.Equal(Enumerable.Range(1, Rounds).Select(i => (decimal)i), paid.Select(p => p.Amount).Order());
        Assert.Equal(Enumerable.Range(1, Rounds).Select(i => $"R-{i}"), paid.Select(p => p.Receipt).OrderBy(r => int.Parse(r[2..], System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Equal(Rounds, log.Count(e => e.Event is ApprovalApproved));
        Assert.Equal((long)Rounds, await kernel.LastSequenceAsync(Ctx.Company, PayTestModule.ReceiptSeries, Ct));
    }

    [Fact]
    public async Task PE54_approve_and_reject_at_once_one_wins_and_the_state_agrees()
    {
        // [SCENARIO] PE54
        var (kernel, other) = await StartAsync();
        await SetPolicyAsync(kernel, Rule("approve", ActorKind.Agent, "pay-test.pay", AutonomyLevel.ApprovalRequired));

        for (var round = 1; round <= Rounds; round++)
        {
            var approvalId = await ProposeAsync(kernel, round);

            var results = await Task.WhenAll(
                DecideAsync(kernel, Cy, new ApproveApproval(Id(), approvalId)),
                DecideAsync(other, Ben, new RejectApproval(Id(), approvalId, RejectionReason.Suspicious)));

            Assert.Single(results, r => r.Committed && r.Succeeded);
            var state = await kernel.StateAsync<ApprovalState>(Approvals.Stream(Ctx.Company, approvalId), Ct);
            var paidNow = (await kernel.ReadLogAsync(Ct)).Count(e => e.Event is Paid { } p && p.Amount == round);
            Assert.True(
                (state?.Status == ApprovalStatus.Approved && results[0].Committed && paidNow == 1)
                || (state?.Status == ApprovalStatus.Rejected && results[1].Committed && paidNow == 0),
                $"Round {round}: status {state?.Status}, approve committed {results[0].Committed}, reject committed {results[1].Committed}, paid {paidNow}.");
        }
    }

    [Fact]
    public async Task PE55_a_policy_change_between_the_phases_reruns_the_agents_command_under_the_new_policy()
    {
        // [SCENARIO] PE55: decided as auto-run silent on the snapshot; the owner demotes the agent before phase 2.
        var (kernel, other) = await StartAsync();
        await SetPolicyAsync(kernel, Rule("pay", ActorKind.Agent, "pay-test.pay", AutonomyLevel.AutoRunSilent));
        var pay = PayA(10m);
        _interference.Target = pay.CommandId;
        _interference.Action = ct => SetPolicyAsync(other, Rule("pay", ActorKind.Agent, "pay-test.pay", AutonomyLevel.ApprovalRequired));

        var result = await kernel.ExecuteAsync(Bot, CommandPlan.Of(pay), Ct);

        Assert.True(_interference.Attempts.Count >= 2, $"The plan must be decided again; attempts: {string.Join(",", _interference.Attempts)}.");
        Assert.False(result.Committed);
        Assert.Equal((AutonomyLevel.ApprovalRequired, 2L), (result.Policy?.Level, result.Policy?.PolicyVersion));
        var log = await kernel.ReadLogAsync(Ct);
        Assert.DoesNotContain(log, e => e.Event is Paid);
        Assert.Single(log, e => e.Event is ApprovalRequested);
    }

    [Fact]
    public async Task PE71_concurrent_notices_in_one_company_commit_without_reruns_and_without_a_hot_row()
    {
        // [SCENARIO] PE71 (re-review, 2 Dec): each open item is its own list index entry, so 40 notices of one company
        // committing at once on two app servers never conflict through the queue: every plan commits on its first
        // attempt, and no stream or projection row is written by more than a few of them.
        const int Notes = 40;
        _clock.Now = At;
        var attempts = new System.Collections.Concurrent.ConcurrentBag<int>();
        var hooks = new KernelTestHooks
        {
            BetweenPhases = (_, attempt, _) => { attempts.Add(attempt); return Task.CompletedTask; },
            BeforeCommit = (_, attempt, _) => { attempts.Add(attempt); return Task.CompletedTask; },
        };
        var connectionString = await server.CreateDatabaseAsync();
        IModule[] modules = [new PayTestModule(), new MemoTestModule(), new PolicyModule()];
        var one = await PostgresKernel.CreateAsync(connectionString, modules, new PostgresKernelOptions { Time = _clock, Hooks = hooks }, Ct);
        _kernels.Add(one);
        var two = await PostgresKernel.CreateAsync(connectionString, modules, new PostgresKernelOptions { Time = _clock, Hooks = hooks }, Ct);
        _kernels.Add(two);
        await SetPolicyAsync(one, Rule("notes", ActorKind.Agent, "pay-test.note", AutonomyLevel.AutoRunWithNotice));
        var before = await one.StreamsAsync(Ct);
        attempts.Clear();

        var results = await Task.WhenAll(Enumerable.Range(0, Notes).Select(i =>
            DecideAsync(i % 2 == 0 ? one : two, Bot, new WriteNote(Id(), $"note-{i}", "x"))));

        Assert.All(results, r => Assert.True(r.Committed && r.Policy?.NoticeId is not null, Canon.Json(r.Errors)));
        Assert.True(attempts.All(a => a == 0), $"Some plans were decided again: attempts [{string.Join(",", attempts.Where(a => a > 0))}].");
        var after = await one.StreamsAsync(Ct);
        var grown = after
            .Select(s => (s.Key, Grew: s.Value.Version - (before.TryGetValue(s.Key, out var b) ? b.Version : 0)))
            .Where(s => s.Grew > 2)
            .ToArray();
        Assert.True(grown.Length == 0, "Rows written by many notices (a hot spot): " + string.Join(", ", grown.Select(g => $"{g.Key}+{g.Grew}")));
        Assert.Equal(Notes, (await one.ReadLogAsync(Ct)).Count(e => e.Event is NoticeRaised));
    }
}
