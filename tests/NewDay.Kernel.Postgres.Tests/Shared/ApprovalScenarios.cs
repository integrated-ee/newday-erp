using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/slice-4/policy-engine.md PE40–PE52: approving, rejecting and retrying pending approvals, and
/// dismissing notices, on both kernels.
/// </summary>
public abstract class ApprovalScenarios(IKernelFactory factory, PolicyClock clock)
{
    private async Task<IKernelUnderTest> StartAsync()
    {
        clock.Now = At;
        return await factory.StartPolicyKernelAsync();
    }

    /// <summary>PE19: rule <c>approve</c> and Bot's pending payment of 10.00 from A, provenance "pay rent".</summary>
    private async Task<(IKernelUnderTest Kernel, Pay Pay, Guid ApprovalId)> PendingAsync(ActorKind ruleKind = ActorKind.Agent, CommandContext? requester = null)
    {
        var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("approve", ruleKind, "pay-test.pay", AutonomyLevel.ApprovalRequired));
        var pay = PayA(10m);
        var result = await kernel.Kernel.ExecuteAsync(requester ?? Bot.From("event", "pay rent"), CommandPlan.Of(pay), Ct);
        Assert.True(result.Policy?.ApprovalId is not null && !result.Committed, $"Given: the payment must wait for approval, got {Canon.Json(result.Errors)}.");
        return (kernel, pay, result.Policy!.ApprovalId!.Value);
    }

    private static Task<ExecutionResult> ApproveAsync(IKernelUnderTest kernel, CommandContext approver, Guid approvalId) =>
        kernel.Kernel.ExecuteAsync(approver, CommandPlan.Of(new ApproveApproval(Id(), approvalId)), Ct);

    private static Task<ExecutionResult> RejectAsync(IKernelUnderTest kernel, CommandContext who, Guid approvalId, RejectionReason reason = RejectionReason.Incorrect, string? note = null) =>
        kernel.Kernel.ExecuteAsync(who, CommandPlan.Of(new RejectApproval(Id(), approvalId, reason, note)), Ct);

    private static async Task<ApprovalState> ApprovalAsync(IKernelUnderTest kernel, Guid approvalId) =>
        await kernel.StateAsync<ApprovalState>(Approvals.Stream(Ctx.Company, approvalId)) ?? throw new InvalidOperationException("No approval.");

    private static async Task<Paid[]> PaidAsync(IKernelUnderTest kernel) =>
        [.. (await kernel.EventsOfAsync<Paid>()).Select(e => (Paid)e.Event)];

    [Fact]
    public async Task PE40_a_person_approves_and_the_stored_command_runs_once_as_the_agent_for_its_person_with_the_approver_recorded()
    {
        // [SCENARIO] PE40
        var (kernel, pay, approvalId) = await PendingAsync();
        await using var _ = kernel;
        var approve = new ApproveApproval(Id(), approvalId);

        var result = await kernel.Kernel.ExecuteAsync(Ben, CommandPlan.Of(approve), Ct);

        Assert.True(result.Committed && result.Succeeded, Canon.Json(result.Errors));
        Assert.Equal(
            Canon.Json(new Event[] { new ApprovalApproved(approvalId, BenActor), new Paid("A", 10m, "R-1", null) }),
            Canon.Json(result.Events.Select(e => e.Event).ToArray()));
        Assert.Equal(new[] { approve.CommandId, pay.CommandId }, result.Steps.Select(s => s.Command.CommandId));
        var state = await ApprovalAsync(kernel, approvalId);
        Assert.Equal((ApprovalStatus.Approved, (Actor?)BenActor), (state.Status, state.DecidedBy));
        Assert.Single(await PaidAsync(kernel));
        Assert.Equal(1L, await kernel.LastSequenceAsync(Ctx.Company, PayTestModule.ReceiptSeries));

        var audit = Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [pay.CommandId], Ct));
        Assert.Equal((BotActor, (Actor?)AnnActor, "pay rent"), (audit.Actor, audit.OnBehalfOf, audit.Provenance.Reason));
        Assert.Equal("event", Assert.Single(audit.Provenance.Sources).Kind);
        var decision = Assert.Single(audit.PolicyDecisions);
        Assert.Equal(("approve", PolicyOutcome.RequireApproval, (Actor?)BenActor), (decision.Policy, decision.Outcome, decision.Approver));
        var approveAudit = Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [approve.CommandId], Ct));
        Assert.Equal(("approval.approve", BenActor), (approveAudit.CommandName, approveAudit.Actor));
    }

    [Theory]
    [InlineData("agent-1")]
    [InlineData("agent-2")]
    public async Task PE41_an_agent_cannot_approve(string agent)
    {
        // [SCENARIO] PE41: neither the requesting agent nor another one.
        var (kernel, _, approvalId) = await PendingAsync();
        await using var _k = kernel;

        var result = await ApproveAsync(kernel, agent == "agent-1" ? Bot : Bot2, approvalId);

        Assert.False(result.Committed);
        Assert.Equal((ApprovalErrorCodes.PersonRequired, "person-required"), (Assert.Single(result.Errors).Code, result.Errors[0].Rule));
        Assert.Equal(ApprovalStatus.Pending, (await ApprovalAsync(kernel, approvalId)).Status);
        Assert.Empty(await PaidAsync(kernel));
    }

    [Fact]
    public async Task PE42_a_person_cannot_approve_their_own_request_but_another_person_can()
    {
        // [SCENARIO] PE42
        var (kernel, pay, approvalId) = await PendingAsync(ActorKind.Person, Ann);
        await using var _ = kernel;

        var own = await ApproveAsync(kernel, Ann, approvalId);
        var other = await ApproveAsync(kernel, Ben, approvalId);

        Assert.False(own.Committed);
        Assert.Equal((ApprovalErrorCodes.SelfApproval, "four-eyes"), (Assert.Single(own.Errors).Code, own.Errors[0].Rule));
        Assert.True(other.Committed, Canon.Json(other.Errors));
        var audit = Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [pay.CommandId], Ct));
        Assert.Equal((AnnActor, (Actor?)null, (Actor?)BenActor), (audit.Actor, audit.OnBehalfOf, Assert.Single(audit.PolicyDecisions).Approver));
    }

    [Fact]
    public async Task PE43_approving_an_unknown_approval_is_refused_on_its_id()
    {
        // [SCENARIO] PE43
        await using var kernel = await StartAsync();

        var result = await ApproveAsync(kernel, Ann, Guid.NewGuid());

        Assert.Equal((ApprovalErrorCodes.NotFound, "approvalId"), (Assert.Single(result.Errors).Code, result.Errors[0].Field));
    }

    [Fact]
    public async Task PE44_an_approval_runs_once()
    {
        // [SCENARIO] PE44
        var (kernel, _, approvalId) = await PendingAsync();
        await using var _k = kernel;
        Assert.True((await ApproveAsync(kernel, Cy, approvalId)).Committed);

        var again = await ApproveAsync(kernel, Ben, approvalId);

        Assert.False(again.Committed);
        var error = Assert.Single(again.Errors);
        Assert.Equal((ApprovalErrorCodes.NotPending, "approvalId", "approved"), (error.Code, error.Field, error.Args?["status"]));
        Assert.Single(await PaidAsync(kernel));
        Assert.Equal(1L, await kernel.LastSequenceAsync(Ctx.Company, PayTestModule.ReceiptSeries));
    }

    [Fact]
    public async Task PE45_an_approval_is_decided_on_todays_state_and_stays_pending_when_refused()
    {
        // [SCENARIO] PE45
        var (kernel, _, approvalId) = await PendingAsync();
        await using var _k = kernel;
        await kernel.GivenAsync(Ann, new BlockAccount(Id(), "A"));

        var result = await ApproveAsync(kernel, Ben, approvalId);

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == PayTestModule.AccountIsBlocked);
        Assert.Equal(ApprovalStatus.Pending, (await ApprovalAsync(kernel, approvalId)).Status);
        Assert.Empty(await PaidAsync(kernel));
        Assert.Empty(await kernel.EventsOfAsync<ApprovalApproved>());
        Assert.Equal(0L, await kernel.LastSequenceAsync(Ctx.Company, PayTestModule.ReceiptSeries));
    }

    [Fact]
    public async Task PE46_approving_a_step_up_command_needs_the_approvers_recent_sign_in()
    {
        // [SCENARIO] PE46: the agent runs no step-up check itself, so the approver's sign-in is the one that counts.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("approve", ActorKind.Agent, "pay-test.sensitive", AutonomyLevel.ApprovalRequired));
        var proposed = await kernel.Kernel.ExecuteAsync(Bot, CommandPlan.Of(new DoSensitiveThing(Id(), "s")), Ct);
        var approvalId = proposed.Policy?.ApprovalId ?? throw new InvalidOperationException(Canon.Json(proposed.Errors));

        var stale = await ApproveAsync(kernel, Ben with { SignedInAt = At.AddMinutes(-20) }, approvalId);
        var fresh = await ApproveAsync(kernel, Ben, approvalId);

        Assert.Equal(KernelErrorCodes.RecentSignInRequired, Assert.Single(stale.Errors).Code);
        Assert.True(fresh.Committed, Canon.Json(fresh.Errors));
        Assert.NotNull(await kernel.StateAsync<SensitiveDone>(PayTestModule.Sensitive("s")));
    }

    [Fact]
    public async Task PE47_a_rejected_approval_never_runs()
    {
        // [SCENARIO] PE47
        var (kernel, _, approvalId) = await PendingAsync();
        await using var _k = kernel;

        var rejected = await RejectAsync(kernel, Ann, approvalId, RejectionReason.Incorrect, "wrong account");
        var approved = await ApproveAsync(kernel, Ben, approvalId);

        Assert.True(rejected.Committed, Canon.Json(rejected.Errors));
        Assert.Equal(
            Canon.Json(new ApprovalRejected(approvalId, AnnActor, RejectionReason.Incorrect, "wrong account")),
            Canon.Json(Assert.Single(rejected.Events).Event));
        Assert.Equal((ApprovalErrorCodes.NotPending, "rejected"), (Assert.Single(approved.Errors).Code, approved.Errors[0].Args?["status"]));
        var state = await ApprovalAsync(kernel, approvalId);
        Assert.Equal((ApprovalStatus.Rejected, (Actor?)AnnActor, (RejectionReason?)RejectionReason.Incorrect), (state.Status, state.DecidedBy, state.Reason));
        Assert.Empty(await PaidAsync(kernel));
    }

    [Fact]
    public async Task PE47_the_requesting_person_may_withdraw_by_rejecting()
    {
        // [SCENARIO] PE47 (decision 9)
        var (kernel, _, approvalId) = await PendingAsync(ActorKind.Person, Ann);
        await using var _k = kernel;

        var result = await RejectAsync(kernel, Ann, approvalId, RejectionReason.NotNeeded);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(ApprovalStatus.Rejected, (await ApprovalAsync(kernel, approvalId)).Status);
    }

    [Theory]
    [InlineData("agent", null, ApprovalErrorCodes.PersonRequired, null)]
    [InlineData("other-without-note", null, ApprovalErrorCodes.NoteRequired, "note")]
    [InlineData("other-blank-note", "   ", ApprovalErrorCodes.NoteRequired, "note")]
    [InlineData("note-501", null, ApprovalErrorCodes.NoteTooLong, "note")]
    public async Task PE48_a_rejection_needs_a_person_and_a_valid_note(string @case, string? note, string code, string? field)
    {
        // [SCENARIO] PE48
        var (kernel, _, approvalId) = await PendingAsync();
        await using var _k = kernel;
        var (who, reason, text) = @case switch
        {
            "agent" => (Bot, RejectionReason.Incorrect, note),
            "note-501" => (Ann, RejectionReason.Incorrect, new string('x', 501)),
            _ => (Ann, RejectionReason.Other, note),
        };

        var result = await RejectAsync(kernel, who, approvalId, reason, text);

        Assert.False(result.Committed);
        Assert.Equal((code, field), (Assert.Single(result.Errors).Code, result.Errors[0].Field));
        Assert.Equal(ApprovalStatus.Pending, (await ApprovalAsync(kernel, approvalId)).Status);
    }

    [Fact]
    public async Task PE48_a_note_of_500_characters_is_accepted()
    {
        var (kernel, _, approvalId) = await PendingAsync();
        await using var _k = kernel;

        var result = await RejectAsync(kernel, Ann, approvalId, RejectionReason.Other, new string('x', 500));

        Assert.True(result.Committed, Canon.Json(result.Errors));
    }

    [Fact]
    public async Task PE49_after_approval_a_retry_of_the_original_plan_returns_its_committed_steps()
    {
        // [SCENARIO] PE49
        var (kernel, pay, approvalId) = await PendingAsync();
        await using var _k = kernel;
        Assert.True((await ApproveAsync(kernel, Ben, approvalId)).Committed);

        var retry = await kernel.Kernel.ExecuteAsync(Bot, CommandPlan.Of(pay), Ct);

        Assert.True(retry.Committed && retry.Duplicate, Canon.Json(retry.Errors));
        Assert.Equal(Canon.Json(new Paid("A", 10m, "R-1", null)), Canon.Json(Assert.Single(retry.Events).Event));
        Assert.Single(await PaidAsync(kernel));
        Assert.Single(await kernel.EventsOfAsync<ApprovalRequested>());
    }

    [Fact]
    public async Task PE49_after_rejection_a_retry_of_the_original_plan_is_refused_with_the_reason()
    {
        // [SCENARIO] PE49
        var (kernel, pay, approvalId) = await PendingAsync();
        await using var _k = kernel;
        Assert.True((await RejectAsync(kernel, Ann, approvalId, RejectionReason.Incorrect)).Committed);

        var retry = await kernel.Kernel.ExecuteAsync(Bot, CommandPlan.Of(pay), Ct);

        Assert.False(retry.Committed);
        var error = Assert.Single(retry.Errors);
        Assert.Equal((ApprovalErrorCodes.Rejected, "incorrect"), (error.Code, error.Args?["reason"]));
        Assert.Empty(await PaidAsync(kernel));
        Assert.Single(await kernel.EventsOfAsync<ApprovalRequested>());
    }

    [Fact]
    public async Task PE50_an_approval_draws_its_number_when_it_runs_so_the_series_stays_gapless()
    {
        // [SCENARIO] PE50: the proposal previewed R-1; Ann's own payment took it; the approval gets R-2.
        var (kernel, _, approvalId) = await PendingAsync();
        await using var _k = kernel;
        var direct = await kernel.Kernel.ExecuteAsync(Ann, CommandPlan.Of(PayA(5m, "B")), Ct);
        Assert.Equal("R-1", Assert.Single(direct.Numbers).Value);

        var approved = await ApproveAsync(kernel, Ben, approvalId);

        Assert.True(approved.Committed, Canon.Json(approved.Errors));
        Assert.Equal("R-2", Assert.Single(approved.Numbers).Value);
        Assert.Equal(new[] { "R-1", "R-2" }, (await PaidAsync(kernel)).Select(p => p.Receipt));
        Assert.Equal(2L, await kernel.LastSequenceAsync(Ctx.Company, PayTestModule.ReceiptSeries));
    }

    [Fact]
    public async Task PE51_simulating_an_approval_previews_the_stored_commands_and_writes_nothing()
    {
        // [SCENARIO] PE51
        var (kernel, _, approvalId) = await PendingAsync();
        await using var _k = kernel;
        var before = await Canon.StateAsync(kernel);

        var simulated = await kernel.Kernel.SimulateAsync(Ben, CommandPlan.Of(new ApproveApproval(Id(), approvalId)), Ct);

        Assert.True(simulated.Succeeded, Canon.Json(simulated.Errors));
        Assert.False(simulated.Committed);
        Assert.Contains(simulated.Events, e => e.Event is Paid { Receipt: "R-1", Amount: 10m });
        Assert.Contains(simulated.Events, e => e.Event is ApprovalApproved);
        Assert.Equal(before, await Canon.StateAsync(kernel));
        Assert.Equal(ApprovalStatus.Pending, (await ApprovalAsync(kernel, approvalId)).Status);
    }

    [Fact]
    public async Task PE52_a_person_dismisses_an_open_notice_once()
    {
        // [SCENARIO] PE52
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("notice", ActorKind.Agent, "pay-test.pay", AutonomyLevel.AutoRunWithNotice));
        var ran = await kernel.Kernel.ExecuteAsync(Bot, CommandPlan.Of(PayA(10m)), Ct);
        var noticeId = ran.Policy?.NoticeId ?? throw new InvalidOperationException(Canon.Json(ran.Errors));

        var byAgent = await kernel.Kernel.ExecuteAsync(Bot, CommandPlan.Of(new DismissNotice(Id(), noticeId)), Ct);
        var unknown = await kernel.Kernel.ExecuteAsync(Ann, CommandPlan.Of(new DismissNotice(Id(), Guid.NewGuid())), Ct);
        var dismissed = await kernel.Kernel.ExecuteAsync(Ann, CommandPlan.Of(new DismissNotice(Id(), noticeId)), Ct);
        var again = await kernel.Kernel.ExecuteAsync(Ben, CommandPlan.Of(new DismissNotice(Id(), noticeId)), Ct);

        Assert.Equal(NoticeErrorCodes.PersonRequired, Assert.Single(byAgent.Errors).Code);
        Assert.Equal((NoticeErrorCodes.NotFound, "noticeId"), (Assert.Single(unknown.Errors).Code, unknown.Errors[0].Field));
        Assert.True(dismissed.Committed, Canon.Json(dismissed.Errors));
        Assert.Equal(Canon.Json(new NoticeDismissed(noticeId, AnnActor)), Canon.Json(Assert.Single(dismissed.Events).Event));
        Assert.Equal((NoticeErrorCodes.NotOpen, "noticeId"), (Assert.Single(again.Errors).Code, again.Errors[0].Field));
        var notice = await kernel.StateAsync<NoticeState>(Notices.Stream(Ctx.Company, noticeId));
        Assert.True(notice is { Open: false } && notice.DismissedBy == AnnActor, Canon.Json(notice));
    }

    [Fact]
    public async Task PE_P4_replaying_the_log_rebuilds_approval_and_notice_state()
    {
        // [INVARIANT] PE-P4 on both kernels: approved, rejected and pending approvals and an open and a dismissed notice.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(
            Rule("approve", ActorKind.Agent, "pay-test.pay", AutonomyLevel.ApprovalRequired),
            Rule("notice", ActorKind.Agent, "pay-test.note", AutonomyLevel.AutoRunWithNotice));
        var ids = new List<Guid>();
        for (var i = 1; i <= 3; i++)
        {
            ids.Add((await kernel.Kernel.ExecuteAsync(Bot, CommandPlan.Of(PayA(i)), Ct)).Policy!.ApprovalId!.Value);
        }

        Assert.True((await ApproveAsync(kernel, Ben, ids[0])).Committed);
        Assert.True((await RejectAsync(kernel, Ann, ids[1], RejectionReason.Duplicate)).Committed);
        var n1 = (await kernel.Kernel.ExecuteAsync(Bot, CommandPlan.Of(new WriteNote(Id(), "a", "x")), Ct)).Policy!.NoticeId!.Value;
        _ = await kernel.Kernel.ExecuteAsync(Bot, CommandPlan.Of(new WriteNote(Id(), "b", "y")), Ct);
        Assert.True((await kernel.Kernel.ExecuteAsync(Ann, CommandPlan.Of(new DismissNotice(Id(), n1)), Ct)).Committed);

        var kept = await kernel.StreamsAsync();
        var replayed = await kernel.ReplayAsync();

        string Of(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) => Canon.Streams(
            streams.Where(s => s.Key.Category is Approvals.Category or Notices.Category).ToDictionary(s => s.Key, s => s.Value));
        Assert.Equal(5, kept.Count(s => s.Key.Category is Approvals.Category or Notices.Category));
        Assert.Equal(Of(kept), Of(replayed));
    }

    // --- Review findings, 2 Dec (PE59, PE62) --------------------------------------------------------------------------

    [Fact]
    public async Task PE59_the_person_an_agent_works_for_cannot_approve_its_request()
    {
        // [SCENARIO] PE59: Bot works for Ann; Ann approving would be approving her own work through her own agent.
        var (kernel, _, approvalId) = await PendingAsync();
        await using var _k = kernel;

        var result = await ApproveAsync(kernel, Ann, approvalId);
        var simulated = await kernel.Kernel.SimulateAsync(Ann, CommandPlan.Of(new ApproveApproval(Id(), approvalId)), Ct);

        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal((ApprovalErrorCodes.SelfApproval, "four-eyes"), (error.Code, error.Rule));
        Assert.Equal(ApprovalErrorCodes.SelfApproval, Assert.Single(simulated.Errors).Code);
        Assert.Equal(ApprovalStatus.Pending, (await ApprovalAsync(kernel, approvalId)).Status);
        Assert.Empty(await PaidAsync(kernel));
    }

    [Fact]
    public async Task PE62_approved_commands_run_with_the_intersection_of_both_peoples_scopes()
    {
        // [SCENARIO] PE62: a schedule saved in an approved plan may never run more than both the agent's token and the
        // approver's token allow; the requester's scopes travel in approval.requested.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("schedules", ActorKind.Agent, "schedule.create", AutonomyLevel.ApprovalRequired));
        var bot = Bot with { Scopes = ["schedule.write", "pay.write", "extra.a"] };
        var ben = Ben with { Scopes = ["extra.b", "pay.write", "schedule.write"] };
        var arguments = System.Text.Json.JsonElement.Parse("""{"account":"A","amount":10}""");
        var create = new CreateSchedule(Id(), "nightly-pay", "Nightly pay", [new ScheduledStep("pay-test.pay", arguments)], new Recurrence("0 17 * * 1-5", "Europe/Berlin"));

        var proposed = await kernel.Kernel.ExecuteAsync(bot, CommandPlan.Of(create), Ct);
        var approvalId = proposed.Policy?.ApprovalId ?? throw new InvalidOperationException(Canon.Json(proposed.Errors));
        Assert.Equal(new[] { "extra.a", "pay.write", "schedule.write" }, (await ApprovalAsync(kernel, approvalId)).Scopes);
        var approved = await ApproveAsync(kernel, ben, approvalId);

        Assert.True(approved.Committed, Canon.Json(approved.Errors));
        var schedule = await kernel.StateAsync<ScheduleState>(Schedules.Record(Ctx.Company, "nightly-pay"));
        Assert.NotNull(schedule);
        Assert.Equal(new[] { "pay.write", "schedule.write" }, schedule.Scopes);
        Assert.Equal((BotActor, (Actor?)AnnActor), (schedule.RunAs, schedule.RunAsOnBehalfOf));
    }

    [Fact]
    public async Task PE62_an_approver_without_a_token_sets_no_ceiling_of_their_own()
    {
        // [SCENARIO] PE62: null scopes (an in-process caller) mean no ceiling from that side.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("schedules", ActorKind.Agent, "schedule.create", AutonomyLevel.ApprovalRequired));
        var arguments = System.Text.Json.JsonElement.Parse("""{"account":"A","amount":10}""");
        var create = new CreateSchedule(Id(), "nightly-pay", "Nightly pay", [new ScheduledStep("pay-test.pay", arguments)], new Recurrence("0 17 * * 1-5", "Europe/Berlin"));
        var proposed = await kernel.Kernel.ExecuteAsync(Bot with { Scopes = ["schedule.write", "pay.write"] }, CommandPlan.Of(create), Ct);

        var approved = await ApproveAsync(kernel, Ben with { Scopes = null }, proposed.Policy!.ApprovalId!.Value);

        Assert.True(approved.Committed, Canon.Json(approved.Errors));
        Assert.Equal(new[] { "pay.write", "schedule.write" }, (await kernel.StateAsync<ScheduleState>(Schedules.Record(Ctx.Company, "nightly-pay")))!.Scopes);
    }
}

public sealed class InMemoryApprovalScenarios() : ApprovalScenarios(Build(out var clock), clock)
{
    private static InMemoryKernelFactory Build(out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new InMemoryKernelFactory(clock);
    }
}

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresApprovalScenarios(PostgresServer server) : ApprovalScenarios(Build(server, out var clock), clock)
{
    private static PostgresKernelFactory Build(PostgresServer server, out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new PostgresKernelFactory(server, new PostgresKernelOptions { Time = clock });
    }
}
