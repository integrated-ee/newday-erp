using static NewDay.Kernel.Postgres.Tests.FollowUpPolicyKit;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/reactor-follow-up-policy.md (#562) FP1–FP54 on both kernels: policy rules and consequence classes
/// judge sync-reactor follow-ups at any depth, a governance command is never a follow-up, an approval stores the
/// follow-ups the approver saw and runs only those, and a follow-up is audited with the nearest reason. Every run goes
/// through <see cref="RunAsync"/>: simulated first, writing nothing, with the same decision (<c>FollowUp</c> included)
/// and steps as the execution (FP50, design rule 3).
/// </summary>
public abstract class FollowUpPolicyScenarios(IKernelFactory factory, PolicyClock clock)
{
    private const string Pay = "pay-test.pay";
    private const string BatchName = "pay-test.batch";
    private const string RelayName = "pay-test.relay";

    private static readonly PolicyRule FuApprove = Rule("fu-approve", ActorKind.Agent, Pay, AutonomyLevel.ApprovalRequired, "payload.amount >= 1000.0");

    private static readonly PolicyRule FuSuggest = Rule("fu-suggest", ActorKind.Agent, Pay, AutonomyLevel.SuggestOnly);

    private static readonly PolicyRule BApprove = Rule("b-approve", ActorKind.Agent, BatchName, AutonomyLevel.ApprovalRequired);

    private async Task<IKernelUnderTest> StartAsync()
    {
        clock.Now = At;
        return await factory.StartFollowUpKernelAsync();
    }

    /// <summary>Simulates, checks nothing was written and that decision and steps agree with the execution (FP50), then executes.</summary>
    private static async Task<ExecutionResult> RunAsync(IKernelUnderTest kernel, CommandContext context, params Command[] commands)
    {
        var plan = CommandPlan.Of(commands);
        var before = await kernel.WrittenAsync();
        var simulated = await kernel.Kernel.SimulateAsync(context, plan, Ct);
        Assert.Equal(before, await kernel.WrittenAsync());
        var executed = await kernel.Kernel.ExecuteAsync(context, plan, Ct);
        Assert.Equal(FullDecision(executed.Policy), FullDecision(simulated.Policy));
        Assert.Equal(Canon.Steps(executed), Canon.Steps(simulated));
        return executed;
    }

    /// <summary>FP4: rule fu-approve and Bot's batch [A 10.00, B 1500.00] waiting for approval.</summary>
    private static async Task<(PayBatch Batch, Guid ApprovalId, ExecutionResult Result)> Fp4Async(IKernelUnderTest kernel, params PolicyRule[] moreRules)
    {
        await kernel.SetPolicyAsync([FuApprove, .. moreRules]);
        var batch = Batch(E("A", 10m), E("B", 1500m));
        var result = await RunAsync(kernel, Bot, batch);
        Assert.True(result.Policy?.ApprovalId is not null && !result.Committed, $"Given FP4: the batch must wait for approval, got {Canon.Json(result.Errors)}.");
        return (batch, result.Policy!.ApprovalId!.Value, result);
    }

    private static async Task AssertNothingPaidAsync(IKernelUnderTest kernel)
    {
        Assert.Empty(await kernel.EventsOfAsync<Paid>());
        Assert.Equal(0L, await kernel.LastSequenceAsync(Ctx.Company, PayTestModule.ReceiptSeries));
    }

    private static async Task<AuditRecord> AuditAsync(IKernelUnderTest kernel, Guid commandId) =>
        Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [commandId], Ct));

    // --- 1. Rules on follow-ups (FP1–FP18) ----------------------------------------------------------------------------

    [Fact]
    public async Task FP1_without_a_policy_record_a_batch_commits_as_today_and_reads_no_policy_state()
    {
        // [SCENARIO] FP1, [INVARIANT] FP-P4 (no level, no change: no policy or approval read)
        await using var kernel = await StartAsync();
        var batch = Batch(E("A", 10m), E("B", 20m));

        var result = await RunAsync(kernel, Bot, batch);

        Assert.True(result.Committed && result.Succeeded, Canon.Json(result.Errors));
        Assert.Null(result.Policy);
        Assert.Equal(
            Canon.Json(new Event[] { new BatchRequested(batch.CommandId, batch.Entries, false, null), new Paid("A", 10m, "R-1", null), new Paid("B", 20m, "R-2", null) }),
            Canon.Json(result.Events.Select(e => e.Event).ToArray()));
        Assert.Equal(new[] { batch.CommandId, PayId(batch, 0), PayId(batch, 1) }, result.Steps.Select(s => s.Command.CommandId));
        var read = result.Steps.SelectMany(s => s.Reads).Select(r => r.Stream).ToArray();
        Assert.DoesNotContain(Policies.Record(Ctx.Company), read);
        Assert.DoesNotContain(read, s => s.Category is Approvals.Category or PendingCommandCategory);
    }

    [Fact]
    public async Task FP2_an_auto_run_silent_rule_on_the_follow_up_names_the_first_matching_follow_up_and_audits_each_payment()
    {
        // [SCENARIO] FP2, FP50
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("fu-silent", ActorKind.Agent, Pay, AutonomyLevel.AutoRunSilent));
        var batch = Batch(E("A", 10m), E("B", 20m));

        var result = await RunAsync(kernel, Bot, batch);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(
            FullDecision(Expected(AutonomyLevel.AutoRunSilent, "fu-silent", 1, false, null, null, new PolicyFollowUp(Pay, PayId(batch, 0), BatchName))),
            FullDecision(result.Policy));
        foreach (var id in new[] { PayId(batch, 0), PayId(batch, 1) })
        {
            var decision = Assert.Single((await AuditAsync(kernel, id)).PolicyDecisions);
            Assert.Equal(("fu-silent", PolicyOutcome.Allow, (Actor?)null), (decision.Policy, decision.Outcome, decision.Approver));
        }

        Assert.Empty((await AuditAsync(kernel, batch.CommandId)).PolicyDecisions);
    }

    [Fact]
    public async Task FP3_an_auto_run_with_notice_rule_on_the_follow_up_raises_a_notice_listing_the_submitted_command()
    {
        // [SCENARIO] FP3, FP50
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("fu-notice", ActorKind.Agent, Pay, AutonomyLevel.AutoRunWithNotice));
        var batch = Batch(E("A", 10m), E("B", 20m));
        var noticeId = Notices.Id(Ctx.Tenant, Ctx.Company, batch.CommandId);

        var result = await RunAsync(kernel, Bot, batch);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(
            FullDecision(Expected(AutonomyLevel.AutoRunWithNotice, "fu-notice", 1, false, null, noticeId, new PolicyFollowUp(Pay, PayId(batch, 0), BatchName))),
            FullDecision(result.Policy));
        var raised = Assert.Single(await kernel.EventsOfAsync<NoticeRaised>());
        Assert.Equal(
            Canon.Json(new NoticeRaised(noticeId, batch.CommandId, [BatchName], BotActor, AnnActor, "fu-notice")),
            Canon.Json(raised.Event));
    }

    [Fact]
    public async Task FP4_a_follow_up_that_needs_approval_holds_the_whole_plan_and_the_approval_stores_the_decided_follow_ups()
    {
        // [SCENARIO] FP4, FP50
        await using var kernel = await StartAsync();

        var (batch, approvalId, result) = await Fp4Async(kernel);

        Assert.False(result.Committed);
        Assert.True(result.Succeeded, Canon.Json(result.Errors));
        Assert.Equal(ApprovalOf(batch.CommandId), approvalId);
        var followUp = new PolicyFollowUp(Pay, PayId(batch, 1), BatchName);
        Assert.Equal(FullDecision(Expected(AutonomyLevel.ApprovalRequired, "fu-approve", 1, false, approvalId, null, followUp)), FullDecision(result.Policy));
        Assert.Equal(new[] { batch.CommandId, PayId(batch, 0), PayId(batch, 1) }, result.Steps.Select(s => s.Command.CommandId));
        Assert.Equal(new[] { "R-1", "R-2" }, result.Numbers.Select(n => n.Value));
        await AssertNothingPaidAsync(kernel);

        var requested = (ApprovalRequested)Assert.Single(await kernel.EventsOfAsync<ApprovalRequested>()).Event;
        var step = Assert.Single(requested.Steps);
        Assert.Equal((BatchName, batch.CommandId), (step.Command, step.Input.GetProperty("commandId").GetGuid()));
        Assert.NotNull(requested.FollowUps);
        Assert.Equal(2, requested.FollowUps.Count);
        AssertPayment(requested.FollowUps[0], PayId(batch, 0), "A", 10m);
        AssertPayment(requested.FollowUps[1], PayId(batch, 1), "B", 1500m);
        Assert.Equal(("fu-approve", followUp), (requested.Decision.Rule, requested.Decision.FollowUp));

        var state = await kernel.ApprovalAsync(approvalId);
        Assert.Equal(ApprovalStatus.Pending, state.Status);
        Assert.Equal(Canon.Json(requested.FollowUps), Canon.Json(state.FollowUps));
    }

    [Fact]
    public async Task FP5_a_condition_false_for_every_follow_up_leaves_no_decision()
    {
        // [SCENARIO] FP5
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(FuApprove);

        var result = await RunAsync(kernel, Bot, Batch(E("A", 10m), E("B", 20m)));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Null(result.Policy);
        Assert.Equal(2, (await kernel.PaidAsync()).Length);
    }

    [Fact]
    public async Task FP6_a_suggest_only_follow_up_refuses_the_root_on_the_follow_ups_step_and_carries_the_whole_proposal()
    {
        // [SCENARIO] FP6, FP50
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(FuSuggest);
        var batch = Batch(E("A", 10m));
        var before = await kernel.WrittenAsync();

        var result = await RunAsync(kernel, Bot, batch);

        var (error, stepId) = SingleError(result);
        Assert.Equal((PolicyErrorCodes.SuggestOnly, "fu-suggest"), (error.Code, error.Rule));
        Assert.Equal((Pay, BatchName), (Arg(error, "command"), Arg(error, "followUpOf")));
        Assert.Equal(PayId(batch, 0), stepId);
        Assert.Equal(before, await kernel.WrittenAsync());
        Assert.Equal(AutonomyLevel.SuggestOnly, result.Policy?.Level);
        Assert.Equal(new PolicyFollowUp(Pay, PayId(batch, 0), BatchName), result.Policy?.FollowUp);
        Assert.Equal(new[] { batch.CommandId, PayId(batch, 0) }, result.Policy!.Proposal.Select(s => s.Command.CommandId));
        Assert.Equal("R-1", Assert.Single(result.Policy.Proposal[1].Numbers).Value);
    }

    [Fact]
    public async Task FP7_a_persons_rule_on_the_follow_up_holds_the_persons_batch_and_the_approval_audits_both()
    {
        // [SCENARIO] FP7
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("p-approve", ActorKind.Person, Pay, AutonomyLevel.ApprovalRequired));
        var batch = Batch(E("A", 10m));

        var proposed = await RunAsync(kernel, Ann, batch);
        Assert.False(proposed.Committed);
        Assert.Equal(new PolicyFollowUp(Pay, PayId(batch, 0), BatchName), proposed.Policy?.FollowUp);
        var approvalId = proposed.Policy?.ApprovalId ?? throw new InvalidOperationException(Canon.Json(proposed.Errors));

        var approved = await kernel.ApproveAsync(Ben, approvalId);

        Assert.True(approved.Committed, Canon.Json(approved.Errors));
        foreach (var id in new[] { batch.CommandId, PayId(batch, 0) })
        {
            var audit = await AuditAsync(kernel, id);
            Assert.Equal((AnnActor, (Actor?)null), (audit.Actor, audit.OnBehalfOf));
            var decision = Assert.Single(audit.PolicyDecisions);
            Assert.Equal(("p-approve", PolicyOutcome.RequireApproval, (Actor?)BenActor), (decision.Policy, decision.Outcome, decision.Approver));
        }
    }

    [Fact]
    public async Task FP8_a_follow_up_condition_that_cannot_be_evaluated_refuses_the_root()
    {
        // [SCENARIO] FP8
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("fu-ref", ActorKind.Agent, Pay, AutonomyLevel.ApprovalRequired, "payload.reference.startsWith('INV')"));
        var batch = Batch(E("A", 10m));
        var before = await kernel.WrittenAsync();

        var result = await RunAsync(kernel, Bot, batch);

        var (error, stepId) = SingleError(result);
        Assert.Equal((PolicyErrorCodes.ConditionFailed, "fu-ref", BatchName), (error.Code, error.Rule, Arg(error, "followUpOf")));
        Assert.Equal(PayId(batch, 0), stepId);
        Assert.Null(result.Policy);
        Assert.Equal(before, await kernel.WrittenAsync());
    }

    [Fact]
    public async Task FP8b_the_condition_sees_the_reactor_output_not_the_defaulted_command()
    {
        // [SCENARIO] FP8b (decision 3, M3)
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(Ann, new SetDefaultReference(Id(), "A", "INV-1"));
        await kernel.SetPolicyAsync(Rule("fu-ref", ActorKind.Agent, Pay, AutonomyLevel.ApprovalRequired, "payload.reference.startsWith('INV')"));
        var batch = Batch(E("A", 10m));

        var result = await RunAsync(kernel, Bot, batch);

        var (error, _) = SingleError(result);
        Assert.Equal((PolicyErrorCodes.ConditionFailed, "fu-ref"), (error.Code, error.Rule));
        Assert.Null(result.Policy);
        Assert.Empty(await kernel.EventsOfAsync<ApprovalRequested>());
    }

    [Fact]
    public async Task FP8b_control_the_defaulter_fills_the_reference_the_follow_up_runs_with()
    {
        // [SCENARIO] FP8b control: without the rule the payment commits with the defaulted reference, so FP8b's refusal
        // comes from judging the reactor output, not from a defaulter that never ran.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(Ann, new SetDefaultReference(Id(), "A", "INV-1"));

        var result = await RunAsync(kernel, Bot, Batch(E("A", 10m)));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal("INV-1", Assert.Single(await kernel.PaidAsync()).Reference);
    }

    [Fact]
    public async Task FP9_a_stricter_follow_up_rule_sets_the_level_and_is_named()
    {
        // [SCENARIO] FP9
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(
            Rule("b-notice", ActorKind.Agent, BatchName, AutonomyLevel.AutoRunWithNotice),
            Rule("p-approve", ActorKind.Agent, Pay, AutonomyLevel.ApprovalRequired));
        var batch = Batch(E("A", 10m));

        var result = await RunAsync(kernel, Bot, batch);

        Assert.False(result.Committed);
        Assert.Equal((AutonomyLevel.ApprovalRequired, "p-approve"), (result.Policy?.Level, result.Policy?.Rule));
        Assert.Equal(new PolicyFollowUp(Pay, PayId(batch, 0), BatchName), result.Policy?.FollowUp);
        Assert.Empty(await kernel.EventsOfAsync<NoticeRaised>());
    }

    [Fact]
    public async Task FP10_on_a_tie_the_submitted_command_names_the_decision()
    {
        // [SCENARIO] FP10 (decision 6)
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(BApprove, Rule("p-approve", ActorKind.Agent, Pay, AutonomyLevel.ApprovalRequired));
        var batch = Batch(E("A", 10m));

        var result = await RunAsync(kernel, Bot, batch);

        Assert.Equal(
            FullDecision(Expected(AutonomyLevel.ApprovalRequired, "b-approve", 1, false, ApprovalOf(batch.CommandId), null, null)),
            FullDecision(result.Policy));
    }

    [Fact]
    public async Task FP11_a_catch_all_reaches_a_follow_up_that_no_exception_names()
    {
        // [SCENARIO] FP11
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(
            Rule("all", ActorKind.Agent, "*", AutonomyLevel.SuggestOnly),
            Rule("b-ok", ActorKind.Agent, BatchName, AutonomyLevel.AutoRunSilent));
        var batch = Batch(E("A", 10m));

        var result = await RunAsync(kernel, Bot, batch);

        var (error, stepId) = SingleError(result);
        Assert.Equal((PolicyErrorCodes.SuggestOnly, "all"), (error.Code, error.Rule));
        Assert.Equal((Pay, BatchName), (Arg(error, "command"), Arg(error, "followUpOf")));
        Assert.Equal(PayId(batch, 0), stepId);
        await AssertNothingPaidAsync(kernel);
    }

    [Fact]
    public async Task FP12_rules_never_match_the_systems_follow_ups()
    {
        // [SCENARIO] FP12
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("sys", ActorKind.Agent, Pay, AutonomyLevel.SuggestOnly));

        var result = await RunAsync(kernel, Sys, Batch(E("A", 10m)));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Null(result.Policy);
    }

    [Fact]
    public async Task FP13_a_consequence_class_follow_up_of_an_agents_document_sourced_plan_waits_but_a_persons_does_not()
    {
        // [SCENARIO] FP13, FP50 (decision 10)
        await using var kernel = await StartAsync();
        var botBatch = new PayBatch(Id(), [E("A", 10m)], ChangeBankIban: TestIban);

        var bot = await RunAsync(kernel, Bot.From("email"), botBatch);

        Assert.False(bot.Committed);
        Assert.Equal((AutonomyLevel.ApprovalRequired, true), (bot.Policy?.Level, bot.Policy?.ConsequenceClass));
        Assert.Equal(ApprovalOf(botBatch.CommandId), bot.Policy?.ApprovalId);
        Assert.Equal(new PolicyFollowUp("pay-test.change-bank", PayFollowUps.BankChangeId(Ctx.Tenant, botBatch.CommandId), BatchName), bot.Policy?.FollowUp);
        Assert.Null(await kernel.StateAsync<BankChanged>(PayTestModule.Party("A")));
        await AssertNothingPaidAsync(kernel);

        var annBatch = new PayBatch(Id(), [E("A", 10m)], ChangeBankIban: TestIban);
        var ann = await RunAsync(kernel, Ann.From("email"), annBatch);

        Assert.True(ann.Committed, Canon.Json(ann.Errors));
        Assert.Null(ann.Policy);
        Assert.Equal(TestIban, (await kernel.StateAsync<BankChanged>(PayTestModule.Party("A")))?.Iban);
    }

    [Fact]
    public async Task FP14_a_bank_change_follow_up_of_an_agent_without_a_source_fails_closed()
    {
        // [SCENARIO] FP14 (rule a, as PE35)
        await using var kernel = await StartAsync();
        var batch = new PayBatch(Id(), [E("A", 10m)], ChangeBankIban: TestIban);

        var result = await RunAsync(kernel, Bot with { Provenance = new Provenance(NewDay.Kernel.Testing.TestContexts.Reason) }, batch);

        Assert.False(result.Committed);
        Assert.Equal((AutonomyLevel.ApprovalRequired, true), (result.Policy?.Level, result.Policy?.ConsequenceClass));
        Assert.Equal("pay-test.change-bank", result.Policy?.FollowUp?.Command);
        Assert.NotNull(result.Policy?.ApprovalId);
    }

    [Fact]
    public async Task FP15_an_approval_required_proposal_refused_by_its_own_rules_is_not_stored()
    {
        // [SCENARIO] FP15 (as PE29)
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(FuApprove);
        var batch = Batch(E("A", 1500m), E("B", -5m));

        var result = await RunAsync(kernel, Bot, batch);

        var (error, stepId) = SingleError(result);
        Assert.Equal(PayTestModule.AmountNotPositive, error.Code);
        Assert.Equal(PayId(batch, 1), stepId);
        Assert.Equal(
            FullDecision(Expected(AutonomyLevel.ApprovalRequired, "fu-approve", 1, false, null, null, new PolicyFollowUp(Pay, PayId(batch, 0), BatchName))),
            FullDecision(result.Policy));
        Assert.Empty(await kernel.EventsOfAsync<ApprovalRequested>());
    }

    [Fact]
    public async Task FP16_a_follow_ups_policy_refusal_comes_before_the_plans_own_refusal()
    {
        // [SCENARIO] FP16
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(FuSuggest);
        var batch = Batch(E("A", 10m), E("B", -5m));

        var result = await RunAsync(kernel, Bot, batch);

        Assert.False(result.Committed);
        var error = Assert.Single(StepOf(result, PayId(batch, 0)).Errors);
        Assert.Equal((PolicyErrorCodes.SuggestOnly, "fu-suggest", Pay, BatchName), (error.Code, error.Rule, Arg(error, "command"), Arg(error, "followUpOf")));
        Assert.Equal(PolicyErrorCodes.SuggestOnly, result.Errors[0].Code);
        await AssertNothingPaidAsync(kernel);
    }

    [Fact]
    public async Task FP17_a_condition_failure_on_a_later_refused_step_comes_before_a_stricter_level()
    {
        // [SCENARIO] FP17 (decision 4: condition failures in final-plan order before levels; the refused step is judged)
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(FuSuggest, Rule("fu-ref2", ActorKind.Agent, Pay, AutonomyLevel.ApprovalRequired, "payload.reference.startsWith('INV')"));
        var batch = Batch(E("A", 10m, "INV-1"), E("B", -5m));

        var result = await RunAsync(kernel, Bot, batch);

        Assert.False(result.Committed);
        Assert.DoesNotContain(result.Errors, e => e.Code == PolicyErrorCodes.SuggestOnly);
        var error = Assert.Single(result.Errors, e => e.Code == PolicyErrorCodes.ConditionFailed);
        Assert.Equal(("fu-ref2", BatchName), (error.Rule, Arg(error, "followUpOf")));
        Assert.Contains(error, StepOf(result, PayId(batch, 1)).Errors);
        Assert.Null(result.Policy);
        await AssertNothingPaidAsync(kernel);
    }

    [Fact]
    public async Task FP18_a_reactor_that_returns_approval_approve_is_refused_and_the_approval_is_unchanged()
    {
        // [SCENARIO] FP18, FP50 (decision 2)
        await using var kernel = await StartAsync();
        var (_, approvalId, _) = await Fp4Async(kernel);
        var escalate = new Escalate(Id(), approvalId);
        var before = await kernel.WrittenAsync();

        var result = await RunAsync(kernel, Ben, escalate);

        var (error, stepId) = SingleError(result);
        Assert.Equal((GovernanceNotFollowUp, GovernanceNotFollowUpRule, "approval.approve"), (error.Code, error.Rule, Arg(error, "command")));
        Assert.Equal(PayFollowUps.EscalationFollowUpId(Ctx.Tenant, escalate.CommandId), stepId);
        Assert.IsType<ApproveApproval>(StepOf(result, stepId).Command);
        Assert.Equal(before, await kernel.WrittenAsync());
        Assert.Equal(ApprovalStatus.Pending, (await kernel.ApprovalAsync(approvalId)).Status);
        await AssertNothingPaidAsync(kernel);
    }

    [Theory]
    [InlineData("reject", "approval.reject")]
    [InlineData("policy", "policy.update")]
    [InlineData("dismiss", "notice.dismiss")]
    [InlineData("request", "approval.request")]
    public async Task FP18_no_governance_command_runs_as_a_follow_up(string kind, string command)
    {
        // [SCENARIO] FP18 for each governance command of decision 1 (decision 2): refused on its step, nothing written.
        await using var kernel = await StartAsync();
        var (_, approvalId, _) = await Fp4Async(kernel);
        var escalate = new Escalate(Id(), approvalId, kind);
        var before = await kernel.WrittenAsync();

        var result = await RunAsync(kernel, Ben, escalate);

        var (error, stepId) = SingleError(result);
        Assert.Equal((GovernanceNotFollowUp, GovernanceNotFollowUpRule, command), (error.Code, error.Rule, Arg(error, "command")));
        Assert.Equal(PayFollowUps.EscalationFollowUpId(Ctx.Tenant, escalate.CommandId), stepId);
        Assert.Equal(before, await kernel.WrittenAsync());
        Assert.Equal(ApprovalStatus.Pending, (await kernel.ApprovalAsync(approvalId)).Status);
        Assert.Equal(1L, (await kernel.LoadAsync(Policies.Record(Ctx.Company))).Version);
    }

    [Fact]
    public async Task FP19b_a_submitted_command_the_refused_plan_never_reaches_is_still_judged_suggest_only()
    {
        // [SCENARIO] FP19b (FPE8; decisions 6 and 9): the pay is refused by its own rules, the note after it never
        // runs, and the note's suggest-only rule still refuses the plan first.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("note-suggest", ActorKind.Agent, "pay-test.note", AutonomyLevel.SuggestOnly));
        var pay = PayA(-5.00m);
        var note = new WriteNote(Id(), "n", "x");
        var before = await kernel.WrittenAsync();

        var result = await RunAsync(kernel, Bot, pay, note);

        Assert.False(result.Committed);
        var error = result.Errors[0];
        Assert.Equal((PolicyErrorCodes.SuggestOnly, "note-suggest", "pay-test.note"), (error.Code, error.Rule, Arg(error, "command")));
        Assert.Null(Arg(error, "followUpOf"));
        Assert.Contains(error, StepOf(result, note.CommandId).Errors);
        Assert.Equal((AutonomyLevel.SuggestOnly, "note-suggest"), (result.Policy?.Level, result.Policy?.Rule));
        Assert.Null(result.Policy?.FollowUp);
        Assert.Equal(before, await kernel.WrittenAsync());
        await AssertNothingPaidAsync(kernel);
        Assert.Null(await kernel.StateAsync<NoteWritten>(PayTestModule.Note("n")));
    }

    [Fact]
    public async Task FP19b_a_submitted_command_the_refused_plan_never_reaches_still_sets_the_approval_decision()
    {
        // [SCENARIO] FP19b, second case (FPE8; decisions 6 and 9, as PE29): the plan's own refusal is returned with
        // Policy = the unreached note's approval-required decision, without an approval id. No approval is stored.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("note-approve", ActorKind.Agent, "pay-test.note", AutonomyLevel.ApprovalRequired));
        var pay = PayA(-5.00m);
        var note = new WriteNote(Id(), "n", "x");
        var before = await kernel.WrittenAsync();

        var result = await RunAsync(kernel, Bot, pay, note);

        var (error, stepId) = SingleError(result);
        Assert.Equal((PayTestModule.AmountNotPositive, pay.CommandId), (error.Code, stepId));
        Assert.Equal(
            FullDecision(Expected(AutonomyLevel.ApprovalRequired, "note-approve", 1, false, null, null, null)),
            FullDecision(result.Policy));
        Assert.Empty(await kernel.EventsOfAsync<ApprovalRequested>());
        Assert.Equal(before, await kernel.WrittenAsync());
        await AssertNothingPaidAsync(kernel);
        Assert.Null(await kernel.StateAsync<NoteWritten>(PayTestModule.Note("n")));
    }

    // --- 2. Recursion (FP20–FP21)-------------------------------------------------------------------------------------

    [Fact]
    public async Task FP20_a_depth_two_follow_up_names_the_submitted_root_and_every_depth_is_stored()
    {
        // [SCENARIO] FP20, FP50 (decision 12)
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("p-approve", ActorKind.Agent, Pay, AutonomyLevel.ApprovalRequired));
        var relay = new Relay(Id(), "A", 10m);
        var batchId = RelayBatch(relay);

        var result = await RunAsync(kernel, Bot, relay);

        Assert.False(result.Committed);
        Assert.Equal(AutonomyLevel.ApprovalRequired, result.Policy?.Level);
        Assert.Equal(new PolicyFollowUp(Pay, PayId(batchId, 0), RelayName), result.Policy?.FollowUp);
        var requested = (ApprovalRequested)Assert.Single(await kernel.EventsOfAsync<ApprovalRequested>()).Event;
        Assert.Equal(RelayName, Assert.Single(requested.Steps).Command);
        Assert.NotNull(requested.FollowUps);
        Assert.Equal(new[] { BatchName, Pay }, requested.FollowUps.Select(f => f.Command));
        Assert.Equal(batchId, requested.FollowUps[0].Input.GetProperty("commandId").GetGuid());
        AssertPayment(requested.FollowUps[1], PayId(batchId, 0), "A", 10m);
    }

    [Fact]
    public async Task FP21_a_suggest_only_intermediate_follow_up_refuses_the_root()
    {
        // [SCENARIO] FP21
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("b-suggest", ActorKind.Agent, BatchName, AutonomyLevel.SuggestOnly));
        var relay = new Relay(Id(), "A", 10m);
        var before = await kernel.WrittenAsync();

        var result = await RunAsync(kernel, Bot, relay);

        var (error, stepId) = SingleError(result);
        Assert.Equal((PolicyErrorCodes.SuggestOnly, "b-suggest"), (error.Code, error.Rule));
        Assert.Equal((BatchName, RelayName), (Arg(error, "command"), Arg(error, "followUpOf")));
        Assert.Equal(RelayBatch(relay), stepId);
        Assert.Equal(before, await kernel.WrittenAsync());
    }

    // --- 3. Approving and re-running (FP30–FP39d) ---------------------------------------------------------------------

    [Fact]
    public async Task FP30_an_approval_runs_the_stored_batch_and_its_stored_follow_ups_with_the_approver_audited()
    {
        // [SCENARIO] FP30, [INVARIANT] FP-P2
        await using var kernel = await StartAsync();
        var (batch, approvalId, _) = await Fp4Async(kernel);
        var approve = new ApproveApproval(Id(), approvalId);

        var result = await kernel.Kernel.ExecuteAsync(Ben, CommandPlan.Of(approve), Ct);

        Assert.True(result.Committed && result.Succeeded, Canon.Json(result.Errors));
        Assert.Equal(
            Canon.Json(new Event[]
            {
                new ApprovalApproved(approvalId, BenActor),
                new BatchRequested(batch.CommandId, batch.Entries, false, null),
                new Paid("A", 10m, "R-1", null),
                new Paid("B", 1500m, "R-2", null),
            }),
            Canon.Json(result.Events.Select(e => e.Event).ToArray()));
        Assert.Equal(new[] { approve.CommandId, batch.CommandId, PayId(batch, 0), PayId(batch, 1) }, result.Steps.Select(s => s.Command.CommandId));
        foreach (var id in new[] { batch.CommandId, PayId(batch, 0), PayId(batch, 1) })
        {
            var audit = await AuditAsync(kernel, id);
            Assert.Equal((BotActor, (Actor?)AnnActor), (audit.Actor, audit.OnBehalfOf));
            var decision = Assert.Single(audit.PolicyDecisions);
            Assert.Equal(("fu-approve", PolicyOutcome.RequireApproval, (Actor?)BenActor), (decision.Policy, decision.Outcome, decision.Approver));
        }

        Assert.Equal(ApprovalStatus.Approved, (await kernel.ApprovalAsync(approvalId)).Status);
    }

    [Fact]
    public async Task FP31_a_follow_up_that_now_pays_another_account_makes_the_approval_stale_and_a_new_plan_shows_the_new_one()
    {
        // [SCENARIO] FP31, FP51 (simulate refuses the same and writes nothing)
        await using var kernel = await StartAsync();
        var (batch, approvalId, _) = await Fp4Async(kernel);
        await kernel.GivenAsync(Ann, new SetForward(Id(), "B", "C"));

        var before = await kernel.WrittenAsync();
        var simulated = await kernel.Kernel.SimulateAsync(Ben, CommandPlan.Of(new ApproveApproval(Id(), approvalId)), Ct);
        Assert.Equal(FollowUpsChanged, Assert.Single(simulated.Errors).Code);
        Assert.Equal(before, await kernel.WrittenAsync());

        var result = await kernel.ApproveAsync(Ben, approvalId);

        await AssertFollowUpsChangedAsync(kernel, result, approvalId, "changed");
        await AssertNothingPaidAsync(kernel);
        var reject = await kernel.Kernel.ExecuteAsync(Ben, CommandPlan.Of(new RejectApproval(Id(), approvalId, RejectionReason.NotNeeded)), Ct);
        Assert.True(reject.Committed, Canon.Json(reject.Errors));

        var again = new PayBatch(Id(), batch.Entries);
        var renewed = await RunAsync(kernel, Bot, again);

        var newApproval = renewed.Policy?.ApprovalId ?? throw new InvalidOperationException(Canon.Json(renewed.Errors));
        Assert.NotEqual(approvalId, newApproval);
        var state = await kernel.ApprovalAsync(newApproval);
        Assert.NotNull(state.FollowUps);
        AssertPayment(state.FollowUps[1], PayId(again, 1), "C", 1500m);
    }

    [Fact]
    public async Task FP31b_a_changed_default_on_a_follow_up_makes_the_approval_stale()
    {
        // [SCENARIO] FP31b (decision 8: decided commands are compared, after defaulters)
        await using var kernel = await StartAsync();
        var (_, approvalId, _) = await Fp4Async(kernel);
        await kernel.GivenAsync(Ann, new SetDefaultReference(Id(), "B", "INV-9"));

        var result = await kernel.ApproveAsync(Ben, approvalId);

        await AssertFollowUpsChangedAsync(kernel, result, approvalId, "changed");
        await AssertNothingPaidAsync(kernel);
    }

    [Fact]
    public async Task FP31c_a_given_reference_is_not_defaulted_so_the_approval_commits_with_it()
    {
        // [SCENARIO] FP31c
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(BApprove);
        var batch = Batch(E("A", 10m, "R"));
        var approvalId = (await RunAsync(kernel, Bot, batch)).Policy?.ApprovalId ?? throw new InvalidOperationException("Given: approval.");
        AssertPayment(Assert.Single((await kernel.ApprovalAsync(approvalId)).FollowUps!), PayId(batch, 0), "A", 10m, "R");
        await kernel.GivenAsync(Ann, new SetDefaultReference(Id(), "A", "INV-5"));

        var result = await kernel.ApproveAsync(Ben, approvalId);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(Canon.Json(new Paid("A", 10m, "R-1", "R")), Canon.Json(Assert.Single(await kernel.PaidAsync())));
    }

    [Fact]
    public async Task FP31c_a_changed_default_of_a_submitted_command_is_not_compared()
    {
        // [SCENARIO] FP31c, decision 8: "a changed default of a submitted command is not compared" (policy-engine decision 8).
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("p-approve", ActorKind.Agent, Pay, AutonomyLevel.ApprovalRequired));
        var pay = PayA(10m);
        var approvalId = (await RunAsync(kernel, Bot, pay)).Policy?.ApprovalId ?? throw new InvalidOperationException("Given: approval.");
        Assert.Empty((await kernel.ApprovalAsync(approvalId)).FollowUps!);
        await kernel.GivenAsync(Ann, new SetDefaultReference(Id(), "A", "INV-5"));

        var result = await kernel.ApproveAsync(Ben, approvalId);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(Canon.Json(new Paid("A", 10m, "R-1", "INV-5")), Canon.Json(Assert.Single(await kernel.PaidAsync())));
    }

    [Fact]
    public async Task FP32_follow_ups_are_compared_by_content_not_by_the_versions_read()
    {
        // [SCENARIO] FP32
        await using var kernel = await StartAsync();
        var (batch, approvalId, _) = await Fp4Async(kernel);
        await kernel.GivenAsync(Ann, new SetForward(Id(), "B", "C"));
        await kernel.GivenAsync(Ann, new SetForward(Id(), "B", null));

        var result = await kernel.ApproveAsync(Ben, approvalId);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(
            Canon.Json(new[] { new Paid("A", 10m, "R-1", null), new Paid("B", 1500m, "R-2", null) }),
            Canon.Json(await kernel.PaidAsync()));
        Assert.Equal(new[] { PayId(batch, 0), PayId(batch, 1) }, (await kernel.EventsOfAsync<Paid>()).Select(e => e.CommandId));
    }

    [Fact]
    public async Task FP33_the_comparison_applies_whatever_caused_the_approval()
    {
        // [SCENARIO] FP33
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(BApprove);
        var batch = Batch(E("A", 10m));
        var approvalId = (await RunAsync(kernel, Bot, batch)).Policy?.ApprovalId ?? throw new InvalidOperationException("Given: approval.");
        AssertPayment(Assert.Single((await kernel.ApprovalAsync(approvalId)).FollowUps!), PayId(batch, 0), "A", 10m);
        await kernel.GivenAsync(Ann, new SetForward(Id(), "A", "C"));

        var result = await kernel.ApproveAsync(Ben, approvalId);

        await AssertFollowUpsChangedAsync(kernel, result, approvalId, "changed");
        await AssertNothingPaidAsync(kernel);
    }

    [Fact]
    public async Task FP34b_an_approval_stored_with_no_follow_ups_is_stale_when_one_appears()
    {
        // [SCENARIO] FP34b (decision 7: followUps is [] when there are none; decision 8: [] is compared like any list)
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(BApprove);
        await kernel.GivenAsync(Ann, new SetHold(Id(), "A", true));
        var batch = Batch(E("A", 10m));
        var approvalId = (await RunAsync(kernel, Bot, batch)).Policy?.ApprovalId ?? throw new InvalidOperationException("Given: approval.");
        var requested = (ApprovalRequested)Assert.Single(await kernel.EventsOfAsync<ApprovalRequested>()).Event;
        Assert.NotNull(requested.FollowUps);
        Assert.Empty(requested.FollowUps);
        await kernel.GivenAsync(Ann, new SetHold(Id(), "A", false));

        var result = await kernel.ApproveAsync(Ben, approvalId);

        await AssertFollowUpsChangedAsync(kernel, result, approvalId, "added");
        await AssertNothingPaidAsync(kernel);
    }

    [Fact]
    public async Task FP34c_a_stored_follow_up_no_longer_derived_is_removed()
    {
        // [SCENARIO] FP34c
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(BApprove);
        var batch = Batch(E("A", 10m), E("B", 20m));
        var approvalId = (await RunAsync(kernel, Bot, batch)).Policy?.ApprovalId ?? throw new InvalidOperationException("Given: approval.");
        Assert.Equal(2, (await kernel.ApprovalAsync(approvalId)).FollowUps?.Count);
        await kernel.GivenAsync(Ann, new SetHold(Id(), "B", true));

        var result = await kernel.ApproveAsync(Ben, approvalId);

        await AssertFollowUpsChangedAsync(kernel, result, approvalId, "removed");
        await AssertNothingPaidAsync(kernel);
    }

    [Fact]
    public async Task FP35_approval_run_steps_are_not_judged_again_after_a_policy_change()
    {
        // [SCENARIO] FP35 (decision 1)
        await using var kernel = await StartAsync();
        var (_, approvalId, _) = await Fp4Async(kernel);
        await kernel.SetPolicyAsync(FuSuggest);

        var result = await kernel.ApproveAsync(Ben, approvalId);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(new[] { 10m, 1500m }, (await kernel.PaidAsync()).Select(p => p.Amount));
    }

    [Fact]
    public async Task FP36_a_retry_of_a_plan_held_by_a_follow_up_returns_the_same_approval_and_stores_nothing()
    {
        // [SCENARIO] FP36
        await using var kernel = await StartAsync();
        var (batch, approvalId, first) = await Fp4Async(kernel);

        var retry = await kernel.Kernel.ExecuteAsync(Bot, CommandPlan.Of(batch), Ct);

        Assert.False(retry.Committed);
        Assert.Equal(approvalId, retry.Policy?.ApprovalId);
        Assert.Equal(new PolicyFollowUp(Pay, PayId(batch, 1), BatchName), retry.Policy?.FollowUp);
        Assert.Equal(Canon.Steps(first), Canon.Steps(retry));
        Assert.Single(await kernel.EventsOfAsync<ApprovalRequested>());
        Assert.Equal(ApprovalStatus.Pending, (await kernel.ApprovalAsync(approvalId)).Status);
        await AssertNothingPaidAsync(kernel);
    }

    [Fact]
    public async Task FP36b_without_a_policy_record_a_follow_up_level_still_reads_the_approval_so_a_retry_stores_nothing()
    {
        // [SCENARIO] FP36b (decision 4, Reads)
        await using var kernel = await StartAsync();
        var batch = new PayBatch(Id(), [E("A", 10m)], ChangeBankIban: TestIban);
        var bot = Bot.From("email");
        var approvalStream = Approvals.Stream(Ctx.Company, ApprovalOf(batch.CommandId));

        var first = await RunAsync(kernel, bot, batch);
        var retry = await kernel.Kernel.ExecuteAsync(bot, CommandPlan.Of(batch), Ct);

        Assert.Equal(ApprovalOf(batch.CommandId), first.Policy?.ApprovalId);
        Assert.Contains(first.Steps[0].Reads, r => r.Stream == approvalStream);
        Assert.Contains(first.Steps[0].Reads, r => r.Stream == StreamId.For(PendingCommandCategory, $"{Ctx.Company}:{batch.CommandId:D}"));
        Assert.False(retry.Committed);
        Assert.Equal(first.Policy?.ApprovalId, retry.Policy?.ApprovalId);
        Assert.Contains(retry.Steps.SelectMany(s => s.Reads), r => r.Stream == approvalStream);
        Assert.Single(await kernel.EventsOfAsync<ApprovalRequested>());
        Assert.Equal(ApprovalStatus.Pending, (await kernel.ApprovalAsync(ApprovalOf(batch.CommandId))).Status);
    }

    [Fact]
    public async Task FP37_four_eyes_is_unchanged_by_a_follow_up()
    {
        // [SCENARIO] FP37
        await using var kernel = await StartAsync();
        var (_, approvalId, _) = await Fp4Async(kernel);

        var result = await kernel.ApproveAsync(Ann, approvalId);

        var (error, _) = SingleError(result);
        Assert.Equal(ApprovalErrorCodes.SelfApproval, error.Code);
        Assert.Equal(ApprovalStatus.Pending, (await kernel.ApprovalAsync(approvalId)).Status);
        await AssertNothingPaidAsync(kernel);
    }

    [Fact]
    public async Task FP38_an_approved_depth_two_plan_runs_every_stored_step_with_the_approver_audited()
    {
        // [SCENARIO] FP38
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(FuApprove);
        var relay = new Relay(Id(), "B", 1500m);
        var batchId = RelayBatch(relay);
        var approvalId = (await RunAsync(kernel, Bot, relay)).Policy?.ApprovalId ?? throw new InvalidOperationException("Given: approval.");
        var approve = new ApproveApproval(Id(), approvalId);

        var result = await kernel.Kernel.ExecuteAsync(Ben, CommandPlan.Of(approve), Ct);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(new[] { approve.CommandId, relay.CommandId, batchId, PayId(batchId, 0) }, result.Steps.Select(s => s.Command.CommandId));
        Assert.IsType<ApprovalApproved>(result.Events[0].Event);
        foreach (var id in new[] { relay.CommandId, batchId, PayId(batchId, 0) })
        {
            Assert.Equal(BenActor, Assert.Single((await AuditAsync(kernel, id)).PolicyDecisions).Approver);
        }
    }

    [Fact]
    public async Task FP39_an_approvers_plan_judges_its_own_commands_but_not_the_approval_run_steps()
    {
        // [SCENARIO] FP39 (decision 1, M5)
        await using var kernel = await StartAsync();
        var (batch, approvalId, _) = await Fp4Async(kernel);
        await kernel.SetPolicyAsync(
            FuApprove,
            Rule("ben-pay", ActorKind.Person, Pay, AutonomyLevel.SuggestOnly),
            Rule("ben-note", ActorKind.Person, "pay-test.note", AutonomyLevel.AutoRunWithNotice));
        var note = new WriteNote(Id(), "n", "approved");

        var result = await kernel.Kernel.ExecuteAsync(Ben, CommandPlan.Of(new ApproveApproval(Id(), approvalId), note), Ct);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(
            Canon.Json(new Event[]
            {
                new ApprovalApproved(approvalId, BenActor),
                new BatchRequested(batch.CommandId, batch.Entries, false, null),
                new Paid("A", 10m, "R-1", null),
                new Paid("B", 1500m, "R-2", null),
                new NoteWritten("n", "approved"),
            }),
            Canon.Json(result.Events.Select(e => e.Event).Where(e => e is ApprovalApproved or BatchRequested or Paid or NoteWritten).ToArray()));
        Assert.Equal((AutonomyLevel.AutoRunWithNotice, "ben-note"), (result.Policy?.Level, result.Policy?.Rule));
        Assert.Null(result.Policy?.FollowUp);
        Assert.Equal("ben-note", ((NoticeRaised)Assert.Single(await kernel.EventsOfAsync<NoticeRaised>()).Event).Rule);
    }

    [Fact]
    public async Task FP39b_the_comparison_is_per_approval_and_refuses_the_second_approve_step()
    {
        // [SCENARIO] FP39b
        await using var kernel = await StartAsync();
        var (_, first, _) = await Fp4Async(kernel);
        var second = (await RunAsync(kernel, Bot, Batch(E("D", 1500m)))).Policy?.ApprovalId ?? throw new InvalidOperationException("Given: P2.");
        await kernel.GivenAsync(Ann, new SetForward(Id(), "D", "E"));
        var approveSecond = new ApproveApproval(Id(), second);

        var result = await kernel.Kernel.ExecuteAsync(Ben, CommandPlan.Of(new ApproveApproval(Id(), first), approveSecond), Ct);

        var (error, stepId) = SingleError(result);
        Assert.Equal((FollowUpsChanged, "approvalId", "changed"), (error.Code, error.Field, Arg(error, "change")));
        Assert.Equal(approveSecond.CommandId, stepId);
        Assert.Equal(ApprovalStatus.Pending, (await kernel.ApprovalAsync(first)).Status);
        Assert.Equal(ApprovalStatus.Pending, (await kernel.ApprovalAsync(second)).Status);
        await AssertNothingPaidAsync(kernel);
    }

    [Fact]
    public async Task FP39c_a_follow_up_id_an_earlier_approval_committed_is_a_reused_id_and_the_second_approval_stays_pending()
    {
        // [SCENARIO] FP39c (decision 5): two relays whose batches derive from one key, so both approvals store the same
        // follow-up ids; neither is indexed.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(FuApprove);
        var one = new Relay(Id(), "B", 1500m, BatchKey: "same");
        var two = new Relay(Id(), "B", 1500m, BatchKey: "same");
        var batchId = RelayBatch(one);
        Assert.Equal(batchId, RelayBatch(two));
        var firstApproval = (await RunAsync(kernel, Bot, one)).Policy?.ApprovalId ?? throw new InvalidOperationException("Given: approval one.");
        var secondApproval = (await RunAsync(kernel, Bot, two)).Policy?.ApprovalId ?? throw new InvalidOperationException("Given: approval two.");
        Assert.Equal(
            Canon.Json((await kernel.ApprovalAsync(firstApproval)).FollowUps),
            Canon.Json((await kernel.ApprovalAsync(secondApproval)).FollowUps));

        var first = await kernel.ApproveAsync(Ben, firstApproval);
        var second = await kernel.ApproveAsync(Ben, secondApproval);

        Assert.True(first.Committed, Canon.Json(first.Errors));
        var (error, stepId) = SingleError(second);
        Assert.Equal((KernelErrorCodes.CommandIdReused, "commandId"), (error.Code, error.Field));
        Assert.Equal(batchId, stepId);
        Assert.Equal(ApprovalStatus.Pending, (await kernel.ApprovalAsync(secondApproval)).Status);
        Assert.Single(await kernel.PaidAsync());
        Assert.DoesNotContain(await kernel.LogAsync(), e => e.CommandId == two.CommandId);
    }

    [Fact]
    public async Task FP39d_a_proposal_whose_approval_run_would_exceed_the_step_cap_is_refused_when_requested()
    {
        // [SCENARIO] FP39d (decision 7, minor 9) at the default cap: the batch and its payments fill the cap exactly, so
        // running the approval would take one step more.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(FuApprove);
        var entries = Enumerable.Range(0, CommandPlan.DefaultMaxSteps - 1).Select(i => E("A", i == 0 ? 1500m : 1m)).ToArray();

        var result = await RunAsync(kernel, Bot, Batch(entries));

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == KernelErrorCodes.InvalidPlan);
        Assert.Null(result.Policy?.ApprovalId);
        Assert.Empty(await kernel.EventsOfAsync<ApprovalRequested>());
        await AssertNothingPaidAsync(kernel);
    }

    [Fact]
    public async Task FP39d_a_proposal_one_step_below_the_cap_is_stored()
    {
        // [SCENARIO] FP39d boundary: steps plus one equal the cap, so the approval can run and is stored.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(FuApprove);
        var entries = Enumerable.Range(0, CommandPlan.DefaultMaxSteps - 2).Select(i => E("A", i == 0 ? 1500m : 1m)).ToArray();

        var result = await RunAsync(kernel, Bot, Batch(entries));

        Assert.True(result.Succeeded, Canon.Json(result.Errors));
        Assert.NotNull(result.Policy?.ApprovalId);
        Assert.Equal(CommandPlan.DefaultMaxSteps - 2, (await kernel.ApprovalAsync(result.Policy!.ApprovalId!.Value)).FollowUps?.Count);
    }

    // --- 4. Reasons (FP40–FP45) ---------------------------------------------------------------------------------------

    [Fact]
    public async Task FP40_a_marked_follow_up_is_not_refused_for_a_missing_reason()
    {
        // [SCENARIO] FP40 (PV48 unchanged)
        await using var kernel = await StartAsync();
        var batch = new PayBatch(Id(), [E("A", 10m)], Correct: true);

        var result = await RunAsync(kernel, AnnNoReason, batch);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Null((await AuditAsync(kernel, PayFollowUps.CorrectionId(Ctx.Tenant, batch.CommandId))).Provenance.Reason);
    }

    [Fact]
    public async Task FP41_a_marked_follow_up_is_audited_with_the_plans_reason()
    {
        // [SCENARIO] FP41
        await using var kernel = await StartAsync();
        var batch = new PayBatch(Id(), [E("A", 10m)], Correct: true);

        var result = await RunAsync(kernel, Ann with { Provenance = new Provenance("month end") }, batch);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal("month end", (await AuditAsync(kernel, PayFollowUps.CorrectionId(Ctx.Tenant, batch.CommandId))).Provenance.Reason);
    }

    [Fact]
    public async Task FP42_a_depth_two_marked_follow_up_is_audited_with_the_nearest_ancestors_reason_member()
    {
        // [SCENARIO] FP42 (decision 11: extends YE50 and YEE26 to every depth)
        await using var kernel = await StartAsync();
        var relay = new Relay(Id(), "A", 10m, Correct: true, Reason: "duplicate");

        var result = await RunAsync(kernel, AnnNoReason, relay);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        var correction = PayFollowUps.CorrectionId(Ctx.Tenant, RelayBatch(relay));
        Assert.Contains(result.Steps, s => s.Command.CommandId == correction);
        Assert.Equal("duplicate", (await AuditAsync(kernel, correction)).Provenance.Reason);
    }

    [Fact]
    public async Task FP43_the_plans_reason_wins_over_an_ancestors_reason_member()
    {
        // [SCENARIO] FP43 (PV46)
        await using var kernel = await StartAsync();
        var relay = new Relay(Id(), "A", 10m, Correct: true, Reason: "duplicate");

        var result = await RunAsync(kernel, Ann with { Provenance = new Provenance("month end") }, relay);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal("month end", (await AuditAsync(kernel, PayFollowUps.CorrectionId(Ctx.Tenant, RelayBatch(relay)))).Provenance.Reason);
    }

    [Fact]
    public async Task FP45_simulate_warns_no_missing_reason_for_a_follow_up()
    {
        // [SCENARIO] FP45
        await using var kernel = await StartAsync();
        var plan = CommandPlan.Of(new PayBatch(Id(), [E("A", 10m)], Correct: true));

        var simulated = await kernel.Kernel.SimulateAsync(AnnNoReason, plan, Ct);
        var executed = await kernel.Kernel.ExecuteAsync(AnnNoReason, plan, Ct);

        Assert.True(simulated.Succeeded, Canon.Json(simulated.Errors));
        Assert.DoesNotContain(simulated.Warnings, w => w.Code == KernelErrorCodes.ReasonRequired);
        Assert.Equal(Canon.Steps(executed), Canon.Steps(simulated));
        Assert.Contains(simulated.Steps, s => s.Command is CorrectBatch);
    }

    // --- 5. Replay (FP54) ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task FP54_replaying_the_log_rebuilds_the_approvals_follow_ups()
    {
        // [SCENARIO] FP54, [INVARIANT] FP-P6: one approved (FP30) and one pending approval.
        await using var kernel = await StartAsync();
        var (_, approved, _) = await Fp4Async(kernel);
        var pending = (await RunAsync(kernel, Bot, Batch(E("C", 2000m), E("D", 5m)))).Policy?.ApprovalId ?? throw new InvalidOperationException("Given: pending.");
        Assert.True((await kernel.ApproveAsync(Ben, approved)).Committed);

        var live = await kernel.StreamsAsync();
        var replayed = await kernel.ReplayAsync();

        foreach (var id in new[] { approved, pending })
        {
            var stream = Approvals.Stream(Ctx.Company, id);
            Assert.Equal(Canon.Json(live[stream].State), Canon.Json(replayed[stream].State));
            var state = Assert.IsType<ApprovalState>(replayed[stream].State);
            Assert.Equal(2, state.FollowUps?.Count);
        }

        Assert.Equal(
            Canon.Streams(live.Where(s => s.Key.Category.StartsWith("pay-test.", StringComparison.Ordinal) || s.Key.Category == Approvals.Category).ToDictionary(s => s.Key, s => s.Value)),
            Canon.Streams(replayed.Where(s => s.Key.Category.StartsWith("pay-test.", StringComparison.Ordinal) || s.Key.Category == Approvals.Category).ToDictionary(s => s.Key, s => s.Value)));
    }
}

public sealed class InMemoryFollowUpPolicyScenarios() : FollowUpPolicyScenarios(Build(out var clock), clock)
{
    private static InMemoryKernelFactory Build(out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new InMemoryKernelFactory(clock);
    }
}

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresFollowUpPolicyScenarios(PostgresServer server) : FollowUpPolicyScenarios(Build(server, out var clock), clock)
{
    private static PostgresKernelFactory Build(PostgresServer server, out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new PostgresKernelFactory(server, new PostgresKernelOptions { Time = clock });
    }
}

/// <summary>
/// FP34 on the in-memory kernel, the only one that can seed an event as stored before this change: an approval without
/// the <c>followUps</c> member runs its follow-ups as derived now, without comparison (decision 8).
/// </summary>
public sealed class InMemoryLegacyApprovalTests
{
    [Fact]
    public async Task FP34_an_approval_stored_before_this_change_runs_its_follow_ups_as_derived_now()
    {
        // [SCENARIO] FP34. Seeded from a real request whose followUps member is then removed; the follow-up has changed
        // since (A now forwards to C), which a comparison against [] or the original would refuse.
        var clock = new PolicyClock();
        var bApprove = Rule("b-approve", ActorKind.Agent, "pay-test.batch", AutonomyLevel.ApprovalRequired);
        await using var source = await new InMemoryKernelFactory(clock).StartFollowUpKernelAsync();
        await source.SetPolicyAsync(bApprove);
        var batch = Batch(E("A", 10m));
        var proposed = await source.Kernel.ExecuteAsync(Bot, CommandPlan.Of(batch), Ct);
        var approvalId = proposed.Policy?.ApprovalId ?? throw new InvalidOperationException(Canon.Json(proposed.Errors));
        var requested = (ApprovalRequested)Assert.Single(await source.EventsOfAsync<ApprovalRequested>()).Event;

        var target = (InMemoryUnderTest)await new InMemoryKernelFactory(clock).StartFollowUpKernelAsync();
        await using var _ = target;
        await target.SetPolicyAsync(bApprove);
        target.Inner.Seed(Approvals.Stream(Ctx.Company, approvalId), requested with { FollowUps = null });
        Assert.Null((await target.ApprovalAsync(approvalId)).FollowUps);
        await target.GivenAsync(Ann, new SetForward(Id(), "A", "C"));

        var result = await target.ApproveAsync(Ben, approvalId);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(Canon.Json(new Paid("C", 10m, "R-1", null)), Canon.Json(Assert.Single(await target.PaidAsync())));
        Assert.Equal(PayId(batch, 0), Assert.Single(await target.EventsOfAsync<Paid>()).CommandId);
    }
}
