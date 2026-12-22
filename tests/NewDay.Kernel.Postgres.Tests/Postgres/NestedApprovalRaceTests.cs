using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/slice-4/policy-engine.md decision 16, PE96 (#921): the inner approval is answered by one person while another
/// approves the plan around it. One of the two is first; the other is refused as if it had come later.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class NestedApprovalRaceTests(PostgresServer server)
{
    private static readonly CommandContext Dora = Ann with { Actor = new Actor("dora", ActorKind.Person) };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PE96_an_inner_approval_answered_meanwhile_is_decided_once(bool approveInner)
    {
        // [SCENARIO] PE96: in every round either the plan ran whole, or the other answer stands and nothing of the plan ran.
        var clock = new PolicyClock { Now = At };
        await using var kernel = await new PostgresKernelFactory(server, new PostgresKernelOptions { Time = clock }).StartAsync(new PayTestModule(), new MemoTestModule());
        await kernel.GivenAsync(ReceiptSeries());
        await kernel.SetPolicyAsync(
            Rule("pay", ActorKind.Agent, "pay-test.pay", AutonomyLevel.ApprovalRequired),
            Rule("memo", ActorKind.Person, "memo-test.write", AutonomyLevel.ApprovalRequired));

        var paid = 0;
        for (var round = 0; round < 15; round++)
        {
            var memo = "m" + round;
            var inner = await AskAsync(kernel, Bot, PayA(10m));
            var outer = await AskAsync(kernel, Ben, new ApproveApproval(Id(), inner), new WriteMemo(Id(), memo, "memo"));
            Command answer = approveInner ? new ApproveApproval(Id(), inner) : new RejectApproval(Id(), inner, RejectionReason.Suspicious);

            var results = await Task.WhenAll(
                Task.Run(() => kernel.Kernel.ExecuteAsync(Cy, CommandPlan.Of(new ApproveApproval(Id(), outer)), Ct), Ct),
                Task.Run(() => kernel.Kernel.ExecuteAsync(Dora, CommandPlan.Of(answer), Ct), Ct));

            var (whole, other) = (results[0], results[1]);
            Assert.True(whole.Committed ^ other.Committed, Canon.Json(results.SelectMany(r => r.Errors).ToArray()));
            var error = Assert.Single((whole.Committed ? other : whole).Errors);
            Assert.Equal((ApprovalErrorCodes.NotPending, "approvalId"), (error.Code, error.Field));
            Assert.Equal(whole.Committed ? ApprovalStatus.Approved : ApprovalStatus.Pending, await StatusAsync(kernel, outer));
            Assert.Equal(whole.Committed || approveInner ? ApprovalStatus.Approved : ApprovalStatus.Rejected, await StatusAsync(kernel, inner));
            Assert.Equal(whole.Committed ? 1 : 0, (await kernel.EventsOfAsync<MemoWritten>()).Count(m => m.Event is MemoWritten { Key: var key } && key == memo));
            paid += whole.Committed || approveInner ? 1 : 0;
            Assert.Equal(paid, (await kernel.EventsOfAsync<Paid>()).Count);
        }
    }

    private static async Task<Guid> AskAsync(IKernelUnderTest kernel, CommandContext who, params Command[] commands)
    {
        var asked = await kernel.Kernel.ExecuteAsync(who, new CommandPlan(Id(), commands), Ct);
        return asked.Policy?.ApprovalId ?? throw new Xunit.Sdk.XunitException(Canon.Json(asked.Errors));
    }

    private static async Task<ApprovalStatus?> StatusAsync(IKernelUnderTest kernel, Guid approval) =>
        (await kernel.StateAsync<ApprovalState>(Approvals.Stream(Ctx.Company, approval)))?.Status;
}
