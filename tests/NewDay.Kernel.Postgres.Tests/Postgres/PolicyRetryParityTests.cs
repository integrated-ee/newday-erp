using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/slice-4/policy-engine.md decision 10 (retries) and 12 (every decision visible): a retried plan that
/// opened a notice or an approval returns exactly what the first execution returned (steps, events and decision, no
/// hidden kernel events), and the in-memory and PostgreSQL kernels return the same.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class PolicyRetryParityTests(PostgresServer server)
{
    private static readonly Guid PayId = new("0b7f0e3a-6d4c-4c47-9d0a-1f2e3d4c5b6a");

    private static readonly Guid NoteId = new("5a1d2c3b-4e5f-4a6b-8c7d-9e0f1a2b3c4d");

    /// <summary>The steps and the decision (without the proposal) of a result, as canonical JSON.</summary>
    private static string Shape(ExecutionResult result) => Canon.Json(new
    {
        Steps = Canon.Steps(result),
        Decision = Decision(result.Policy),
        result.Committed,
        Events = result.Events.Select(e => new { Stream = e.Stream.ToString(), e.Event }).ToArray(),
    });

    /// <summary>On one kernel: the first and the retried result of a notice plan and of an approval plan.</summary>
    private static async Task<(ExecutionResult NoticeFirst, ExecutionResult NoticeRetry, ExecutionResult ApprovalFirst, ExecutionResult ApprovalRetry)> RunAsync(IKernelFactory factory, PolicyClock clock)
    {
        clock.Now = At;
        await using var kernel = await factory.StartPolicyKernelAsync();
        await kernel.SetPolicyAsync(
            Rule("notes", ActorKind.Agent, "pay-test.note", AutonomyLevel.AutoRunWithNotice),
            Rule("pays", ActorKind.Agent, "pay-test.pay", AutonomyLevel.ApprovalRequired));
        var note = CommandPlan.Of(new WriteNote(NoteId, "n", "x"));
        var pay = CommandPlan.Of(new Pay(PayId, "A", 10m));

        var noticeFirst = await kernel.Kernel.ExecuteAsync(Bot, note, Ct);
        var noticeRetry = await kernel.Kernel.ExecuteAsync(Bot, note, Ct);
        var approvalFirst = await kernel.Kernel.ExecuteAsync(Bot, pay, Ct);
        var approvalRetry = await kernel.Kernel.ExecuteAsync(Bot, pay, Ct);
        return (noticeFirst, noticeRetry, approvalFirst, approvalRetry);
    }

    [Fact]
    public async Task A_retried_notice_or_approval_plan_returns_the_first_result_on_both_kernels_and_they_agree()
    {
        // [SCENARIO] PE30 and PE17 retries, kernel parity (re-review, 2 Dec: a retried notice plan on PostgreSQL also
        // returned the kernel's hidden queue event).
        var memoryClock = new PolicyClock();
        var postgresClock = new PolicyClock();
        var memory = await RunAsync(new InMemoryKernelFactory(memoryClock), memoryClock);
        var postgres = await RunAsync(new PostgresKernelFactory(server, new PostgresKernelOptions { Time = postgresClock }), postgresClock);

        foreach (var (name, result) in new[] { ("in-memory", memory), ("PostgreSQL", postgres) })
        {
            Assert.True(result.NoticeFirst.Committed && result.NoticeFirst.Policy?.NoticeId is not null, $"{name}: {Canon.Json(result.NoticeFirst.Errors)}");
            Assert.True(result.NoticeRetry.Committed, $"{name}: {Canon.Json(result.NoticeRetry.Errors)}");
            Assert.False(result.ApprovalFirst.Committed || result.ApprovalRetry.Committed, name);
            Assert.NotNull(result.ApprovalFirst.Policy?.ApprovalId);
            Assert.True(Shape(result.NoticeFirst) == Shape(result.NoticeRetry), $"{name} notice plan:\nfirst: {Shape(result.NoticeFirst)}\nretry: {Shape(result.NoticeRetry)}");
            Assert.True(Shape(result.ApprovalFirst) == Shape(result.ApprovalRetry), $"{name} approval plan:\nfirst: {Shape(result.ApprovalFirst)}\nretry: {Shape(result.ApprovalRetry)}");
        }

        Assert.Equal(Shape(memory.NoticeFirst), Shape(postgres.NoticeFirst));
        Assert.Equal(Shape(memory.NoticeRetry), Shape(postgres.NoticeRetry));
        Assert.Equal(Shape(memory.ApprovalFirst), Shape(postgres.ApprovalFirst));
        Assert.Equal(Shape(memory.ApprovalRetry), Shape(postgres.ApprovalRetry));
    }
}
