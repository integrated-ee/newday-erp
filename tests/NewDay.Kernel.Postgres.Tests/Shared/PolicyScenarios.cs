using System.Globalization;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/slice-4/policy-engine.md PE1–PE38: the policy record, the ladder and consequence classes, on both
/// kernels. Every run is simulated first; the simulation must return the same decision and steps and write nothing
/// (PE31, design rule 3).
/// </summary>
public abstract class PolicyScenarios(IKernelFactory factory, PolicyClock clock)
{
    private static PolicyRule[] OneRule(string? condition, string command = "pay-test.pay") =>
        [Rule("r", ActorKind.Agent, command, AutonomyLevel.AutoRunWithNotice, condition)];

    /// <summary>Simulates, checks nothing changed and the decision and steps agree, then executes.</summary>
    private static async Task<ExecutionResult> RunAsync(IKernelUnderTest kernel, CommandContext context, params Command[] commands)
    {
        var plan = CommandPlan.Of(commands);
        var before = await Canon.StateAsync(kernel);
        var simulated = await kernel.Kernel.SimulateAsync(context, plan, Ct);
        Assert.Equal(before, await Canon.StateAsync(kernel));
        var executed = await kernel.Kernel.ExecuteAsync(context, plan, Ct);
        Assert.Equal(Decision(executed.Policy), Decision(simulated.Policy));
        Assert.Equal(Canon.Steps(executed), Canon.Steps(simulated));
        return executed;
    }

    private async Task<IKernelUnderTest> StartAsync()
    {
        clock.Now = At;
        return await factory.StartPolicyKernelAsync();
    }

    private static async Task AssertNothingPaidAsync(IKernelUnderTest kernel)
    {
        Assert.Empty(await kernel.EventsOfAsync<Paid>());
        Assert.Equal(0L, await kernel.LastSequenceAsync(Ctx.Company, PayTestModule.ReceiptSeries));
    }

    // --- The policy record (PE1–PE13) ---------------------------------------------------------------------------------

    [Fact]
    public async Task PE1_PE2_a_person_saves_the_rules_as_versions_of_the_company_policy_record()
    {
        // [SCENARIO] PE1, PE2
        await using var kernel = await StartAsync();
        var rule = Rule("bot-pay", ActorKind.Agent, "pay-test.pay", AutonomyLevel.AutoRunWithNotice, "payload.amount < 2000.0");

        var first = await RunAsync(kernel, Ann, new UpdatePolicy(Id(), [rule]));

        Assert.True(first.Committed, Canon.Json(first.Errors));
        Assert.Empty(first.Events);
        var saved = Assert.Single(first.Records);
        Assert.Equal(Policies.Record(Ctx.Company), saved.Record);
        Assert.Equal(1L, saved.Version);
        Assert.Equal(Canon.Json(new PolicyState([rule])), Canon.Json(saved.State));
        Assert.Equal("policy/" + Ctx.Company, Policies.Record(Ctx.Company).ToString());

        var second = await RunAsync(kernel, Ann, new UpdatePolicy(Id(), []));

        Assert.True(second.Committed, Canon.Json(second.Errors));
        Assert.Equal(2L, (await kernel.LoadAsync(Policies.Record(Ctx.Company))).Version);
        Assert.Equal(Canon.Json(new PolicyState([])), Canon.Json(await kernel.StateAsync<PolicyState>(Policies.Record(Ctx.Company))));
        if (kernel is InMemoryUnderTest memory)
        {
            var versions = memory.Inner.RecordVersions.Where(v => v.Record == Policies.Record(Ctx.Company)).OrderBy(v => v.Version).ToArray();
            Assert.Equal(new long[] { 1, 2 }, versions.Select(v => v.Version));
            Assert.Equal(Canon.Json(new PolicyState([rule])), Canon.Json(versions[0].State));
        }
    }

    public static TheoryData<string> NonPersons => ["agent", "plugin", "system"];

    [Theory]
    [MemberData(nameof(NonPersons))]
    public async Task PE3_only_a_person_changes_the_policy(string who)
    {
        // [SCENARIO] PE3
        await using var kernel = await StartAsync();
        var context = who switch { "agent" => Bot, "plugin" => Plug, _ => Sys };

        var result = await RunAsync(kernel, context, new UpdatePolicy(Id(), []));

        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal((PolicyErrorCodes.PersonRequired, "person-required"), (error.Code, error.Rule));
        Assert.Null(await kernel.StateAsync<PolicyState>(Policies.Record(Ctx.Company)));
    }

    [Theory]
    [InlineData(20)]
    [InlineData(null)]
    public async Task PE4_changing_the_policy_needs_a_recent_sign_in(int? minutesAgo)
    {
        // [SCENARIO] PE4
        await using var kernel = await StartAsync();
        var ann = Ann with { SignedInAt = minutesAgo is { } m ? At.AddMinutes(-m) : null };

        var result = await RunAsync(kernel, ann, new UpdatePolicy(Id(), []));

        Assert.False(result.Committed);
        Assert.Equal(KernelErrorCodes.RecentSignInRequired, Assert.Single(result.Errors).Code);
        Assert.Null(await kernel.StateAsync<PolicyState>(Policies.Record(Ctx.Company)));
    }

    public static TheoryData<string, string, string> InvalidRuleSets => new()
    {
        // case, expected code, expected field
        { "code-blank-and-upper", PolicyErrorCodes.RuleCodeInvalid, "rules[1].code" },
        { "code-duplicate", PolicyErrorCodes.RuleDuplicate, "rules[1].code" },
        { "actor-system", PolicyErrorCodes.ActorKindInvalid, "rules[0].actorKind" },
        { "command-unknown", PolicyErrorCodes.CommandUnknown, "rules[0].command" },
        { "module-unknown", PolicyErrorCodes.CommandUnknown, "rules[0].command" },
        { "exempt-update", PolicyErrorCodes.CommandExempt, "rules[0].command" },
        { "exempt-approve", PolicyErrorCodes.CommandExempt, "rules[0].command" },
        { "exempt-reject", PolicyErrorCodes.CommandExempt, "rules[0].command" },
        { "exempt-dismiss", PolicyErrorCodes.CommandExempt, "rules[0].command" },
        { "condition-on-star", PolicyErrorCodes.ConditionNeedsCommand, "rules[0].condition" },
        { "condition-on-prefix", PolicyErrorCodes.ConditionNeedsCommand, "rules[0].condition" },
        { "condition-unknown-field", PolicyErrorCodes.ConditionInvalid, "rules[0].condition" },
        { "condition-not-boolean", PolicyErrorCodes.ConditionInvalid, "rules[0].condition" },
        { "condition-syntax", PolicyErrorCodes.ConditionInvalid, "rules[0].condition" },
        { "condition-type-mismatch", PolicyErrorCodes.ConditionInvalid, "rules[0].condition" },
    };

    private static PolicyRule[] InvalidRules(string @case) => @case switch
    {
        "code-blank-and-upper" => [Rule("ok", ActorKind.Agent, "*", AutonomyLevel.SuggestOnly), Rule("Bad Code", ActorKind.Agent, "pay-test.pay", AutonomyLevel.SuggestOnly)],
        "code-duplicate" => [Rule("a", ActorKind.Agent, "*", AutonomyLevel.SuggestOnly), Rule("a", ActorKind.Plugin, "*", AutonomyLevel.SuggestOnly)],
        "actor-system" => [Rule("s", ActorKind.System, "*", AutonomyLevel.SuggestOnly)],
        "command-unknown" => [Rule("u", ActorKind.Agent, "pay-test.nope", AutonomyLevel.SuggestOnly)],
        "module-unknown" => [Rule("u", ActorKind.Agent, "nope.*", AutonomyLevel.SuggestOnly)],
        "exempt-update" => [Rule("e", ActorKind.Person, "policy.update", AutonomyLevel.SuggestOnly)],
        "exempt-approve" => [Rule("e", ActorKind.Person, "approval.approve", AutonomyLevel.SuggestOnly)],
        "exempt-reject" => [Rule("e", ActorKind.Person, "approval.reject", AutonomyLevel.SuggestOnly)],
        "exempt-dismiss" => [Rule("e", ActorKind.Person, "notice.dismiss", AutonomyLevel.SuggestOnly)],
        "condition-on-star" => OneRule("actor.id == 'agent-1'", "*"),
        "condition-on-prefix" => OneRule("actor.id == 'agent-1'", "pay-test.*"),
        "condition-unknown-field" => OneRule("payload.amont < 2000.0"),
        "condition-not-boolean" => OneRule("payload.amount + 1.0"),
        "condition-syntax" => OneRule("payload.amount <"),
        "condition-type-mismatch" => OneRule("payload.account < 2000.0"),
        _ => throw new ArgumentOutOfRangeException(nameof(@case)),
    };

    [Theory]
    [MemberData(nameof(InvalidRuleSets))]
    public async Task PE5_to_PE10_an_invalid_rule_is_refused_on_its_field_and_nothing_is_saved(string @case, string code, string field)
    {
        // [SCENARIO] PE5, PE6, PE7, PE8, PE9, PE10
        await using var kernel = await StartAsync();

        var result = await RunAsync(kernel, Ann, new UpdatePolicy(Id(), InvalidRules(@case)));

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == code && e.Field == field);
        Assert.Null(await kernel.StateAsync<PolicyState>(Policies.Record(Ctx.Company)));
    }

    [Fact]
    public async Task PE7_patterns_that_name_installed_commands_are_accepted()
    {
        // [SCENARIO] PE7: "*", a module prefix and an exact command of another module.
        await using var kernel = await StartAsync();

        var result = await RunAsync(kernel, Ann, new UpdatePolicy(Id(),
        [
            Rule("all", ActorKind.Agent, "*", AutonomyLevel.SuggestOnly),
            Rule("pay", ActorKind.Agent, "pay-test.*", AutonomyLevel.ApprovalRequired),
            Rule("memo", ActorKind.Plugin, "memo-test.write", AutonomyLevel.AutoRunSilent),
            Rule("one-bot", ActorKind.Agent, "memo-test.write", AutonomyLevel.AutoRunWithNotice, actorId: "agent-1"),
        ]));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(4, (await kernel.StateAsync<PolicyState>(Policies.Record(Ctx.Company)))!.Rules.Count);
    }

    [Theory]
    [InlineData("payload.amount < 2000.0 && actor.id == 'agent-1'")]
    [InlineData("payload.reference == null")]
    [InlineData("'email' in sources")]
    [InlineData("actor.kind == 'agent' && payload.account == 'A'")]
    public async Task PE11_well_typed_conditions_are_saved(string condition)
    {
        // [SCENARIO] PE11
        await using var kernel = await StartAsync();

        var result = await RunAsync(kernel, Ann, new UpdatePolicy(Id(), OneRule(condition)));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(condition, Assert.Single((await kernel.StateAsync<PolicyState>(Policies.Record(Ctx.Company)))!.Rules).Condition);
    }

    [Theory]
    [InlineData("person")]
    [InlineData("agent")]
    public async Task PE12_the_generic_restore_cannot_set_the_policy_back(string who)
    {
        // [SCENARIO] PE12: a restore would skip the person-only and step-up checks.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("all", ActorKind.Agent, "*", AutonomyLevel.SuggestOnly));
        await kernel.SetPolicyAsync();

        var result = await RunAsync(kernel, who == "person" ? Ann : Bot, new RestoreRecordVersion(Id(), Policies.Record(Ctx.Company).ToString(), 1));

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == PolicyErrorCodes.RestoreThroughUpdate);
        Assert.Equal(2L, (await kernel.LoadAsync(Policies.Record(Ctx.Company))).Version);
        Assert.Empty((await kernel.StateAsync<PolicyState>(Policies.Record(Ctx.Company)))!.Rules);
    }

    [Fact]
    public async Task PE13_simulating_a_policy_update_previews_the_record_and_saves_nothing()
    {
        // [SCENARIO] PE13
        await using var kernel = await StartAsync();
        var rule = Rule("all", ActorKind.Agent, "*", AutonomyLevel.SuggestOnly);

        var simulated = await kernel.Kernel.SimulateAsync(Ann, CommandPlan.Of(new UpdatePolicy(Id(), [rule])), Ct);

        Assert.True(simulated.Succeeded, Canon.Json(simulated.Errors));
        Assert.Equal(Canon.Json(new PolicyState([rule])), Canon.Json(Assert.Single(simulated.Records).State));
        Assert.Null(await kernel.StateAsync<PolicyState>(Policies.Record(Ctx.Company)));
        Assert.Equal(0L, (await kernel.LoadAsync(Policies.Record(Ctx.Company))).Version);
    }

    // --- Applying the ladder (PE14–PE32) ------------------------------------------------------------------------------

    [Fact]
    public async Task PE14_without_a_policy_record_an_agent_runs_as_today()
    {
        // [SCENARIO] PE14 (regression: no record, no change)
        await using var kernel = await StartAsync();

        var result = await RunAsync(kernel, Bot, PayA(5000.00m));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Null(result.Policy);
        Assert.Equal("R-1", ((Paid)Assert.Single(result.Events).Event).Receipt);
        Assert.Empty(await kernel.EventsOfAsync<ApprovalRequested>());
        Assert.Empty(await kernel.EventsOfAsync<NoticeRaised>());
    }

    [Fact]
    public async Task PE15_a_record_whose_rules_do_not_match_changes_nothing()
    {
        // [SCENARIO] PE15
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("memo", ActorKind.Agent, "memo-test.write", AutonomyLevel.SuggestOnly));

        var result = await RunAsync(kernel, Bot, PayA(10m));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Null(result.Policy);
    }

    [Fact]
    public async Task PE16_auto_run_silent_commits_and_records_the_decision()
    {
        // [SCENARIO] PE16
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("silent", ActorKind.Agent, "pay-test.pay", AutonomyLevel.AutoRunSilent));
        var pay = PayA(10m);

        var result = await RunAsync(kernel, Bot, pay);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(Decision(new PolicyDecision(AutonomyLevel.AutoRunSilent, "silent", 1, false, null, null)), Decision(result.Policy));
        Assert.Single(await kernel.EventsOfAsync<Paid>());
        Assert.Empty(await kernel.EventsOfAsync<NoticeRaised>());
        var audit = Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [pay.CommandId], Ct));
        var decision = Assert.Single(audit.PolicyDecisions);
        Assert.Equal(("silent", PolicyOutcome.Allow, (Actor?)null), (decision.Policy, decision.Outcome, decision.Approver));
    }

    [Fact]
    public async Task PE17_auto_run_with_notice_commits_and_raises_an_open_notice()
    {
        // [SCENARIO] PE17
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("notice", ActorKind.Agent, "pay-test.pay", AutonomyLevel.AutoRunWithNotice));
        var pay = PayA(10m);
        var noticeId = Notices.Id(Ctx.Tenant, Ctx.Company, pay.CommandId);

        var result = await RunAsync(kernel, Bot, pay);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(Decision(new PolicyDecision(AutonomyLevel.AutoRunWithNotice, "notice", 1, false, null, noticeId)), Decision(result.Policy));
        Assert.Single(await kernel.EventsOfAsync<Paid>());
        var raised = Assert.Single(await kernel.EventsOfAsync<NoticeRaised>());
        Assert.Equal(Notices.Stream(Ctx.Company, noticeId), raised.Stream);
        Assert.Equal(
            Canon.Json(new NoticeRaised(noticeId, pay.CommandId, ["pay-test.pay"], BotActor, AnnActor, "notice")),
            Canon.Json(raised.Event));
        var notice = await kernel.StateAsync<NoticeState>(Notices.Stream(Ctx.Company, noticeId));
        Assert.True(notice is { Open: true, DismissedBy: null }, Canon.Json(notice));
    }

    [Fact]
    public async Task PE18_suggest_only_refuses_and_carries_the_proposal_without_drawing_a_number()
    {
        // [SCENARIO] PE18
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("suggest", ActorKind.Agent, "pay-test.pay", AutonomyLevel.SuggestOnly));
        var before = await Canon.StateAsync(kernel);

        var result = await RunAsync(kernel, Bot, PayA(10m));

        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal((PolicyErrorCodes.SuggestOnly, "suggest"), (error.Code, error.Rule));
        Assert.Equal("pay-test.pay", error.Args?["command"]);
        Assert.Empty(result.Events);
        Assert.NotNull(result.Policy);
        Assert.Equal(AutonomyLevel.SuggestOnly, result.Policy.Level);
        var proposed = Assert.Single(result.Policy.Proposal);
        Assert.Equal(Canon.Json(new Paid("A", 10m, "R-1", null)), Canon.Json(Assert.Single(proposed.Events).Event));
        Assert.Equal("R-1", Assert.Single(proposed.Numbers).Value);
        Assert.Equal(before, await Canon.StateAsync(kernel));
    }

    [Fact]
    public async Task PE19_approval_required_stores_the_plan_as_a_pending_approval_and_commits_nothing_of_it()
    {
        // [SCENARIO] PE19
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("approve", ActorKind.Agent, "pay-test.pay", AutonomyLevel.ApprovalRequired));
        var pay = PayA(10m);
        var bot = Bot.From("event", "pay rent");
        var approvalId = Approvals.Id(Ctx.Tenant, Ctx.Company, pay.CommandId);

        var result = await RunAsync(kernel, bot, pay);

        Assert.False(result.Committed);
        Assert.True(result.Succeeded, Canon.Json(result.Errors));
        Assert.Equal(Decision(new PolicyDecision(AutonomyLevel.ApprovalRequired, "approve", 1, false, approvalId, null)), Decision(result.Policy));
        Assert.Equal(Canon.Json(new Paid("A", 10m, "R-1", null)), Canon.Json(Assert.Single(result.Events).Event));
        Assert.Equal("R-1", Assert.Single(result.Numbers).Value);
        await AssertNothingPaidAsync(kernel);

        var requested = Assert.Single(await kernel.EventsOfAsync<ApprovalRequested>());
        Assert.Equal(Approvals.Stream(Ctx.Company, approvalId), requested.Stream);
        var state = await kernel.StateAsync<ApprovalState>(Approvals.Stream(Ctx.Company, approvalId));
        Assert.NotNull(state);
        Assert.Equal(ApprovalStatus.Pending, state.Status);
        Assert.Equal((approvalId, pay.CommandId, BotActor, (Actor?)AnnActor), (state.ApprovalId, state.PlanId, state.RequestedBy, state.OnBehalfOf));
        Assert.Equal("pay rent", state.Provenance?.Reason);
        Assert.Equal(("approve", AutonomyLevel.ApprovalRequired), (state.Decision.Rule, state.Decision.Level));
        var step = Assert.Single(state.Steps);
        Assert.Equal("pay-test.pay", step.Command);
        Assert.Equal(pay.CommandId, step.Input.GetProperty("commandId").GetGuid());
        Assert.Equal(10m, step.Input.GetProperty("amount").GetDecimal());
        Assert.Equal("A", step.Input.GetProperty("account").GetString());

        // The request has its own audit record: the kernel's approval.request, by the agent.
        var audit = Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [requested.CommandId], Ct));
        Assert.Equal(("approval.request", BotActor), (audit.CommandName, audit.Actor));
        Assert.Empty(await kernel.History.FindAuditAsync(Ctx.Tenant, [pay.CommandId], Ct));
    }

    [Fact]
    public async Task PE20_a_false_condition_falls_through_to_a_less_specific_rule()
    {
        // [SCENARIO] PE20: 1,999.99 auto-runs with notice, 2,000.00 is only a suggestion.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(
            Rule("small", ActorKind.Agent, "pay-test.pay", AutonomyLevel.AutoRunWithNotice, "payload.amount < 2000.0"),
            Rule("all", ActorKind.Agent, "*", AutonomyLevel.SuggestOnly));

        var small = await RunAsync(kernel, Bot, PayA(1999.99m));
        var large = await RunAsync(kernel, Bot, PayA(2000.00m));

        Assert.True(small.Committed, Canon.Json(small.Errors));
        Assert.Equal((AutonomyLevel.AutoRunWithNotice, "small"), (small.Policy?.Level, small.Policy?.Rule));
        Assert.False(large.Committed);
        Assert.Equal((PolicyErrorCodes.SuggestOnly, "all"), (Assert.Single(large.Errors).Code, large.Errors[0].Rule));
        Assert.Equal(new[] { 1999.99m }, (await kernel.EventsOfAsync<Paid>()).Select(e => ((Paid)e.Event).Amount));
    }

    [Fact]
    public async Task PE21_an_exact_command_beats_a_module_prefix_which_beats_star()
    {
        // [SCENARIO] PE21
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(
            Rule("all", ActorKind.Agent, "*", AutonomyLevel.SuggestOnly),
            Rule("module", ActorKind.Agent, "pay-test.*", AutonomyLevel.ApprovalRequired),
            Rule("exact", ActorKind.Agent, "pay-test.pay", AutonomyLevel.AutoRunSilent));

        var pay = await RunAsync(kernel, Bot, PayA(10m));
        var note = await RunAsync(kernel, Bot, new WriteNote(Id(), "n", "hello"));
        var memo = await RunAsync(kernel, Bot, new WriteMemo(Id(), "m", "hello"));

        Assert.Equal((AutonomyLevel.AutoRunSilent, "exact", true), (pay.Policy?.Level, pay.Policy?.Rule, pay.Committed));
        Assert.Equal((AutonomyLevel.ApprovalRequired, "module", false), (note.Policy?.Level, note.Policy?.Rule, note.Committed));
        Assert.Equal((AutonomyLevel.SuggestOnly, "all", false), (memo.Policy?.Level, memo.Policy?.Rule, memo.Committed));
    }

    [Fact]
    public async Task PE22_command_specificity_counts_before_an_actor_id()
    {
        // [SCENARIO] PE22
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(
            Rule("pay-silent", ActorKind.Agent, "pay-test.pay", AutonomyLevel.AutoRunSilent),
            Rule("bot-all", ActorKind.Agent, "*", AutonomyLevel.ApprovalRequired, actorId: "agent-1"));

        var botPay = await RunAsync(kernel, Bot, PayA(10m));
        var bot2Pay = await RunAsync(kernel, Bot2, PayA(11m));
        var botNote = await RunAsync(kernel, Bot, new WriteNote(Id(), "n", "x"));
        var bot2Note = await RunAsync(kernel, Bot2, new WriteNote(Id(), "n2", "x"));

        Assert.Equal((AutonomyLevel.AutoRunSilent, "pay-silent"), (botPay.Policy?.Level, botPay.Policy?.Rule));
        Assert.Equal((AutonomyLevel.AutoRunSilent, "pay-silent"), (bot2Pay.Policy?.Level, bot2Pay.Policy?.Rule));
        Assert.Equal((AutonomyLevel.ApprovalRequired, "bot-all"), (botNote.Policy?.Level, botNote.Policy?.Rule));
        Assert.True(bot2Note.Committed, Canon.Json(bot2Note.Errors));
        Assert.Null(bot2Note.Policy);
    }

    [Fact]
    public async Task PE22_an_actor_id_beats_the_actor_kind_at_the_same_command()
    {
        // [SCENARIO] PE22 (decision 4): same command specificity, the rule naming the agent wins even though it is less
        // restrictive.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(
            Rule("agents", ActorKind.Agent, "pay-test.pay", AutonomyLevel.SuggestOnly),
            Rule("trusted-bot", ActorKind.Agent, "pay-test.pay", AutonomyLevel.AutoRunSilent, actorId: "agent-1"));

        var bot = await RunAsync(kernel, Bot, PayA(10m));
        var bot2 = await RunAsync(kernel, Bot2, PayA(10m));

        Assert.Equal((AutonomyLevel.AutoRunSilent, "trusted-bot", true), (bot.Policy?.Level, bot.Policy?.Rule, bot.Committed));
        Assert.Equal((AutonomyLevel.SuggestOnly, "agents", false), (bot2.Policy?.Level, bot2.Policy?.Rule, bot2.Committed));
    }

    [Fact]
    public async Task PE23_among_equally_specific_rules_the_most_restrictive_wins()
    {
        // [SCENARIO] PE23 (rule order must not matter: the restrictive one is listed first here and last below)
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(
            Rule("y", ActorKind.Agent, "pay-test.pay", AutonomyLevel.ApprovalRequired),
            Rule("x", ActorKind.Agent, "pay-test.pay", AutonomyLevel.AutoRunWithNotice));
        var first = await RunAsync(kernel, Bot, PayA(10m));
        await kernel.SetPolicyAsync(
            Rule("x", ActorKind.Agent, "pay-test.pay", AutonomyLevel.AutoRunWithNotice),
            Rule("y", ActorKind.Agent, "pay-test.pay", AutonomyLevel.ApprovalRequired));
        var second = await RunAsync(kernel, Bot, PayA(10m));

        Assert.Equal((AutonomyLevel.ApprovalRequired, "y"), (first.Policy?.Level, first.Policy?.Rule));
        Assert.Equal((AutonomyLevel.ApprovalRequired, "y", 2L), (second.Policy?.Level, second.Policy?.Rule, second.Policy?.PolicyVersion));
        await AssertNothingPaidAsync(kernel);
    }

    [Fact]
    public async Task PE24_rules_apply_to_their_actor_kind_only_and_never_to_the_system()
    {
        // [SCENARIO] PE24
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("agents", ActorKind.Agent, "pay-test.pay", AutonomyLevel.SuggestOnly));

        foreach (var context in new[] { Ann, Plug, Sys })
        {
            var result = await RunAsync(kernel, context, PayA(10m));
            Assert.True(result.Committed, $"{context.Actor.Kind}: {Canon.Json(result.Errors)}");
            Assert.Null(result.Policy);
        }

        await kernel.SetPolicyAsync(
            Rule("plugins", ActorKind.Plugin, "pay-test.pay", AutonomyLevel.SuggestOnly),
            Rule("people", ActorKind.Person, "pay-test.pay", AutonomyLevel.ApprovalRequired),
            Rule("never", ActorKind.Agent, "*", AutonomyLevel.SuggestOnly));
        var plug = await RunAsync(kernel, Plug, PayA(10m));
        var ann = await RunAsync(kernel, Ann, PayA(10m));
        var sys = await RunAsync(kernel, Sys, PayA(10m));

        Assert.Equal((PolicyErrorCodes.SuggestOnly, "plugins"), (Assert.Single(plug.Errors).Code, plug.Errors[0].Rule));
        Assert.Equal((AutonomyLevel.ApprovalRequired, "people", false), (ann.Policy?.Level, ann.Policy?.Rule, ann.Committed));
        Assert.True(sys.Committed, Canon.Json(sys.Errors));
        Assert.Null(sys.Policy);
        Assert.Equal(4, (await kernel.EventsOfAsync<Paid>()).Count);
    }

    [Fact]
    public async Task PE25_a_plan_takes_its_most_restrictive_command_and_is_decided_as_a_whole()
    {
        // [SCENARIO] PE25
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(
            Rule("pay", ActorKind.Agent, "pay-test.pay", AutonomyLevel.AutoRunSilent),
            Rule("note", ActorKind.Agent, "pay-test.note", AutonomyLevel.SuggestOnly),
            Rule("memo", ActorKind.Agent, "memo-test.write", AutonomyLevel.ApprovalRequired));
        var note = new WriteNote(Id(), "n", "x");

        var refused = await RunAsync(kernel, Bot, PayA(10m), note);

        Assert.False(refused.Committed);
        var error = Assert.Single(refused.Errors);
        Assert.Equal((PolicyErrorCodes.SuggestOnly, "note", "pay-test.note"), (error.Code, error.Rule, error.Args?["command"]));
        Assert.Equal(note.CommandId, Assert.Single(refused.Steps).Command.CommandId);
        Assert.Equal(2, refused.Policy?.Proposal.Count);
        await AssertNothingPaidAsync(kernel);
        Assert.Null(await kernel.StateAsync<NoteWritten>(PayTestModule.Note("n")));

        var pay = PayA(20m);
        var memo = new WriteMemo(Id(), "m", "x");
        var pending = await RunAsync(kernel, Bot, pay, memo);

        Assert.Equal((AutonomyLevel.ApprovalRequired, "memo", false), (pending.Policy?.Level, pending.Policy?.Rule, pending.Committed));
        var state = await kernel.StateAsync<ApprovalState>(Approvals.Stream(Ctx.Company, pending.Policy!.ApprovalId!.Value));
        Assert.Equal(new[] { "pay-test.pay", "memo-test.write" }, state!.Steps.Select(s => s.Command));
        Assert.Equal(new[] { pay.CommandId, memo.CommandId }, state.Steps.Select(s => s.Input.GetProperty("commandId").GetGuid()));
        Assert.Single(await kernel.EventsOfAsync<ApprovalRequested>());
        await AssertNothingPaidAsync(kernel);
        Assert.Null(await kernel.StateAsync<MemoWritten>(MemoTestModule.Memo("m")));
    }

    [Fact]
    public async Task PE26_a_condition_that_fails_while_evaluated_denies()
    {
        // [SCENARIO] PE26: startsWith on a null reference.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("ref-inv", ActorKind.Agent, "pay-test.pay", AutonomyLevel.AutoRunSilent, "payload.reference.startsWith('INV')"));
        var before = await Canon.StateAsync(kernel);

        var result = await RunAsync(kernel, Bot, PayA(10m, reference: null));

        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal((PolicyErrorCodes.ConditionFailed, "ref-inv"), (error.Code, error.Rule));
        Assert.Equal(before, await Canon.StateAsync(kernel));

        var matching = await RunAsync(kernel, Bot, PayA(10m, reference: "INV-7"));
        Assert.True(matching.Committed, Canon.Json(matching.Errors));
        Assert.Equal("ref-inv", matching.Policy?.Rule);
    }

    [Fact]
    public async Task PE27_a_policy_applies_to_its_own_company_only()
    {
        // [SCENARIO] PE27
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("all", ActorKind.Agent, "*", AutonomyLevel.SuggestOnly));
        var other = OtherCompany();
        await kernel.GivenAsync(other, ReceiptSeries());

        var result = await RunAsync(kernel, Bot with { Company = other.Company }, PayA(10m));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Null(result.Policy);
    }

    [Fact]
    public async Task PE28_governance_commands_are_never_checked_so_a_lockout_can_be_undone()
    {
        // [SCENARIO] PE28
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("lockout", ActorKind.Person, "*", AutonomyLevel.SuggestOnly));
        Assert.False((await RunAsync(kernel, Ann, PayA(10m))).Committed);

        var undo = await RunAsync(kernel, Ann, new UpdatePolicy(Id(), []));
        var pay = await RunAsync(kernel, Ann, PayA(10m));

        Assert.True(undo.Committed, Canon.Json(undo.Errors));
        Assert.Null(undo.Policy);
        Assert.True(pay.Committed, Canon.Json(pay.Errors));
    }

    [Fact]
    public async Task PE29_a_proposal_its_own_rules_refuse_is_not_stored_for_approval()
    {
        // [SCENARIO] PE29
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("approve", ActorKind.Agent, "pay-test.pay", AutonomyLevel.ApprovalRequired));

        var result = await RunAsync(kernel, Bot, PayA(-5.00m));

        Assert.False(result.Committed);
        Assert.Equal(PayTestModule.AmountNotPositive, Assert.Single(result.Errors).Code);
        Assert.Equal(AutonomyLevel.ApprovalRequired, result.Policy?.Level);
        Assert.Null(result.Policy?.ApprovalId);
        Assert.Empty(await kernel.EventsOfAsync<ApprovalRequested>());
    }

    [Fact]
    public async Task PE30_a_retry_of_a_pending_plan_stores_nothing_new()
    {
        // [SCENARIO] PE30
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("approve", ActorKind.Agent, "pay-test.pay", AutonomyLevel.ApprovalRequired));
        var pay = PayA(10m);
        var first = await RunAsync(kernel, Bot, pay);

        var retry = await kernel.Kernel.ExecuteAsync(Bot, CommandPlan.Of(pay), Ct);

        Assert.False(retry.Committed);
        Assert.Equal(first.Policy?.ApprovalId, retry.Policy?.ApprovalId);
        Assert.Equal(AutonomyLevel.ApprovalRequired, retry.Policy?.Level);
        Assert.Single(await kernel.EventsOfAsync<ApprovalRequested>());
        await AssertNothingPaidAsync(kernel);
    }

    [Fact]
    public async Task PE32_condition_literals_are_read_with_a_decimal_point_whatever_the_culture()
    {
        // [SCENARIO] PE32 (spike Q7 known gap: Cel.NET read 2000.5 in the current culture)
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("et-EE");
        try
        {
            await using var kernel = await StartAsync();
            await kernel.SetPolicyAsync(Rule("small", ActorKind.Agent, "pay-test.pay", AutonomyLevel.AutoRunWithNotice, "payload.amount < 2000.5"));

            var below = await RunAsync(kernel, Bot, PayA(2000.25m));
            var above = await RunAsync(kernel, Bot, PayA(2000.75m));

            Assert.Equal((AutonomyLevel.AutoRunWithNotice, true), (below.Policy?.Level, below.Committed));
            Assert.True(above.Committed, Canon.Json(above.Errors));
            Assert.Null(above.Policy);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    // --- Consequence classes (PE33–PE37) ------------------------------------------------------------------------------

    [Theory]
    [InlineData("email")]
    [InlineData("e-invoice")]
    [InlineData("file")]
    public async Task PE33_a_document_sourced_bank_change_by_an_agent_never_auto_runs(string kind)
    {
        // [SCENARIO] PE33
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("silent", ActorKind.Agent, "pay-test.change-bank", AutonomyLevel.AutoRunSilent));
        var change = new ChangeBank(Id(), "V", "EE382200221020145685");

        var result = await RunAsync(kernel, Bot.From(kind), change);

        Assert.False(result.Committed);
        Assert.Equal((AutonomyLevel.ApprovalRequired, true), (result.Policy?.Level, result.Policy?.ConsequenceClass));
        Assert.Equal(Approvals.Id(Ctx.Tenant, Ctx.Company, change.CommandId), result.Policy?.ApprovalId);
        Assert.Null(await kernel.StateAsync<BankChanged>(PayTestModule.Party("V")));
    }

    [Theory]
    [InlineData("agent")]
    [InlineData("system")]
    [InlineData("plugin")]
    public async Task PE34_consequence_classes_apply_without_any_policy_record(string who)
    {
        // [SCENARIO] PE34
        await using var kernel = await StartAsync();
        var context = (who switch { "agent" => Bot, "system" => Sys, _ => Plug }).From("email");

        var result = await RunAsync(kernel, context, new ChangeBank(Id(), "V", "EE382200221020145685"));

        Assert.False(result.Committed);
        Assert.Equal((AutonomyLevel.ApprovalRequired, true, Policies.ConsequenceClassRule), (result.Policy?.Level, result.Policy?.ConsequenceClass, result.Policy?.Rule));
        Assert.Single(await kernel.EventsOfAsync<ApprovalRequested>());
        Assert.Null(await kernel.StateAsync<BankChanged>(PayTestModule.Party("V")));
    }

    [Theory]
    [InlineData("agent", null)]
    [InlineData("agent", "event")]
    [InlineData("agent", "schedule")]
    [InlineData("plugin", null)]
    [InlineData("plugin", "event")]
    public async Task PE35_an_absent_or_unvouched_provenance_counts_as_a_document_for_agents_and_plugins(string who, string? kind)
    {
        // [SCENARIO] PE35 (review, 2 Dec: fail closed). Even a rule that would auto-run it.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(
            Rule("silent", ActorKind.Agent, "pay-test.change-bank", AutonomyLevel.AutoRunSilent),
            Rule("plug-silent", ActorKind.Plugin, "pay-test.change-bank", AutonomyLevel.AutoRunSilent));
        var actor = who == "agent" ? Bot : Plug;
        // No source: an agent gives only its reason (unvouched; since #368 an agent always gives one), a plugin nothing.
        var context = kind is null ? (who == "agent" ? actor with { Provenance = new Provenance(NewDay.Kernel.Testing.TestContexts.Reason) } : actor with { Provenance = null }) : actor.From(kind);

        var result = await RunAsync(kernel, context, new ChangeBank(Id(), "V", "EE382200221020145685"));

        Assert.False(result.Committed);
        Assert.Equal((AutonomyLevel.ApprovalRequired, true), (result.Policy?.Level, result.Policy?.ConsequenceClass));
        Assert.NotNull(result.Policy?.ApprovalId);
        Assert.Null(await kernel.StateAsync<BankChanged>(PayTestModule.Party("V")));
    }

    [Theory]
    [InlineData("event")]
    [InlineData("schedule")]
    public async Task PE35_a_vouched_non_document_provenance_lets_the_policy_decide_as_usual(string kind)
    {
        // [SCENARIO] PE35: only the kernel or a trusted in-process worker vouches.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("silent", ActorKind.Agent, "pay-test.change-bank", AutonomyLevel.AutoRunSilent));

        var result = await RunAsync(kernel, Bot.Vouched(kind), new ChangeBank(Id(), "V", "EE382200221020145685"));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal((AutonomyLevel.AutoRunSilent, false), (result.Policy?.Level, result.Policy?.ConsequenceClass));
    }

    [Fact]
    public async Task PE35_a_vouched_provenance_that_names_a_document_still_waits()
    {
        // [SCENARIO] PE35: vouching says the sources are real, not that a document is safe.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("silent", ActorKind.Agent, "pay-test.change-bank", AutonomyLevel.AutoRunSilent));

        var result = await RunAsync(kernel, Bot.Vouched("email"), new ChangeBank(Id(), "V", "EE382200221020145685"));

        Assert.False(result.Committed);
        Assert.Equal((AutonomyLevel.ApprovalRequired, true), (result.Policy?.Level, result.Policy?.ConsequenceClass));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("event")]
    public async Task PE35_the_system_is_raised_only_by_a_document_source(string? kind)
    {
        // [SCENARIO] PE35: the system is the kernel's own work (decision 7); without a document it runs.
        await using var kernel = await StartAsync();
        var context = kind is null ? Sys with { Provenance = null } : Sys.From(kind);

        var result = await RunAsync(kernel, context, new ChangeBank(Id(), "V", "EE382200221020145685"));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Null(result.Policy);
    }

    [Fact]
    public async Task PE35_an_unmarked_command_with_a_document_source_is_not_raised()
    {
        // [SCENARIO] PE35: only marked commands are consequence-class changes.
        await using var kernel = await StartAsync();

        var result = await RunAsync(kernel, Bot.From("email"), PayA(10m));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Null(result.Policy);
    }

    [Fact]
    public async Task PE36_a_persons_own_document_sourced_change_is_their_decision()
    {
        // [SCENARIO] PE36
        await using var kernel = await StartAsync();

        var result = await RunAsync(kernel, Ann.From("email"), new ChangeBank(Id(), "V", "EE382200221020145685"));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Null(result.Policy);
        Assert.NotNull(await kernel.StateAsync<BankChanged>(PayTestModule.Party("V")));
    }

    [Fact]
    public async Task PE37_suggest_only_stays_suggest_only_for_a_consequence_class_change()
    {
        // [SCENARIO] PE37
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("suggest", ActorKind.Agent, "pay-test.change-bank", AutonomyLevel.SuggestOnly));

        var result = await RunAsync(kernel, Bot.From("email"), new ChangeBank(Id(), "V", "EE382200221020145685"));

        Assert.False(result.Committed);
        Assert.Equal(PolicyErrorCodes.SuggestOnly, Assert.Single(result.Errors).Code);
        Assert.Equal(AutonomyLevel.SuggestOnly, result.Policy?.Level);
        Assert.Empty(await kernel.EventsOfAsync<ApprovalRequested>());
    }

    // --- Review findings, 2 Dec (PE60, PE61, PE63) --------------------------------------------------------------------

    [Fact]
    public async Task PE60_a_pending_plan_id_with_other_commands_or_another_actor_is_a_reused_id()
    {
        // [SCENARIO] PE60
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("approve", ActorKind.Agent, "pay-test.pay", AutonomyLevel.ApprovalRequired));
        var pay = PayA(10m);
        var first = await kernel.Kernel.ExecuteAsync(Bot, CommandPlan.Of(pay), Ct);
        Assert.NotNull(first.Policy?.ApprovalId);

        var otherAmount = await kernel.Kernel.ExecuteAsync(Bot, CommandPlan.Of(pay with { Amount = 9000m }), Ct);
        var otherActor = await kernel.Kernel.ExecuteAsync(Bot2, CommandPlan.Of(pay), Ct);
        var simulatedOtherActor = await kernel.Kernel.SimulateAsync(Bot2, CommandPlan.Of(pay), Ct);

        Assert.Equal(KernelErrorCodes.CommandIdReused, Assert.Single(otherAmount.Errors).Code);
        Assert.Equal(KernelErrorCodes.CommandIdReused, Assert.Single(otherActor.Errors).Code);
        Assert.Equal(KernelErrorCodes.CommandIdReused, Assert.Single(simulatedOtherActor.Errors).Code);
        Assert.False(otherAmount.Committed || otherActor.Committed);
        Assert.Single(await kernel.EventsOfAsync<ApprovalRequested>());
        var state = await kernel.StateAsync<ApprovalState>(Approvals.Stream(Ctx.Company, first.Policy!.ApprovalId!.Value));
        Assert.Equal((ApprovalStatus.Pending, BotActor, 10m), (state!.Status, state.RequestedBy, Assert.Single(state.Steps).Input.GetProperty("amount").GetDecimal()));

        // The same plan by the same actor is still the pending one (PE30).
        var same = await kernel.Kernel.ExecuteAsync(Bot, CommandPlan.Of(pay), Ct);
        Assert.Equal(first.Policy.ApprovalId, same.Policy?.ApprovalId);
    }

    [Fact]
    public async Task PE61_a_command_id_waits_in_one_approval_at_most()
    {
        // [SCENARIO] PE61: refused when the second plan is submitted, never a failure at the second approve.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("approve", ActorKind.Agent, "*", AutonomyLevel.ApprovalRequired));
        var pay = PayA(10m);
        var first = await kernel.Kernel.ExecuteAsync(Bot, CommandPlan.Of(pay), Ct);
        var firstApproval = first.Policy?.ApprovalId ?? throw new InvalidOperationException(Canon.Json(first.Errors));
        var second = new CommandPlan(Id(), [pay, new WriteMemo(Id(), "m", "x")]);
        var before = await Canon.StateAsync(kernel);

        var simulated = await kernel.Kernel.SimulateAsync(Bot, second, Ct);
        var executed = await kernel.Kernel.ExecuteAsync(Bot, second, Ct);

        Assert.False(executed.Committed);
        var error = Assert.Single(executed.Errors);
        Assert.Equal((ApprovalErrorCodes.CommandAlreadyPending, "commandId", firstApproval.ToString("D")), (error.Code, error.Field, error.Args?["approvalId"]));
        Assert.Equal(Canon.Json(executed.Errors), Canon.Json(simulated.Errors));
        Assert.Null(executed.Policy?.ApprovalId);
        Assert.Equal(before, await Canon.StateAsync(kernel));

        // The first approval still runs, once.
        var approved = await kernel.Kernel.ExecuteAsync(Cy, CommandPlan.Of(new ApproveApproval(Id(), firstApproval)), Ct);
        Assert.True(approved.Committed, Canon.Json(approved.Errors));
        Assert.Single(await kernel.EventsOfAsync<Paid>());
    }

    public static TheoryData<string, string> CostlyConditions => new()
    {
        { "payload.reference.matches('^INV')", "no-regex" },
        { "matches(payload.account, '^A')", "no-regex" },
        { "sources.all(s, s == 'event')", "no-comprehensions" },
        { "sources.exists(s, s == 'email')", "no-comprehensions" },
        { "sources.exists_one(s, s == 'email')", "no-comprehensions" },
        { "sources.map(s, s + 'x').size() > 0", "no-comprehensions" },
        { "sources.filter(s, s == 'email').size() == 0", "no-comprehensions" },
        { "payload.amount < 2000.0" + string.Concat(Enumerable.Repeat(" && payload.amount > 1.0", 45)), "max-length" },
    };

    [Theory]
    [MemberData(nameof(CostlyConditions))]
    public async Task PE63_conditions_with_comprehensions_regular_expressions_or_over_1000_characters_are_refused(string condition, string rule)
    {
        // [SCENARIO] PE63 (review, 2 Dec: bounded cost). The long one is otherwise well typed.
        Assert.True(rule != "max-length" || condition.Length > 1000, "The long condition must be over 1,000 characters.");
        await using var kernel = await StartAsync();

        var result = await RunAsync(kernel, Ann, new UpdatePolicy(Id(), OneRule(condition)));

        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal((PolicyErrorCodes.ConditionNotAllowed, "rules[0].condition", rule), (error.Code, error.Field, error.Rule));
        Assert.Null(await kernel.StateAsync<PolicyState>(Policies.Record(Ctx.Company)));
    }

    [Fact]
    public async Task PE63_a_condition_of_exactly_1000_characters_is_allowed()
    {
        await using var kernel = await StartAsync();
        var condition = "payload.amount < 2000.0" + string.Concat(Enumerable.Repeat(" && payload.amount > 1.0", 45));
        condition = condition[..1000].TrimEnd();
        condition = condition[..condition.LastIndexOf(" &&", StringComparison.Ordinal)];
        condition += new string(' ', 1000 - condition.Length);
        Assert.Equal(1000, condition.Length);

        var result = await RunAsync(kernel, Ann, new UpdatePolicy(Id(), OneRule(condition)));

        Assert.True(result.Committed, Canon.Json(result.Errors));
    }

    [Theory]
    [InlineData("agent", null)]
    [InlineData("agent", "event")]
    [InlineData("plugin", null)]
    public async Task PE35b_a_change_without_bank_account_data_is_raised_only_by_a_document_source(string who, string? kind)
    {
        // [SCENARIO] PE35b (decision 7 b): agents keep creating and updating parties over MCP.
        await using var kernel = await StartAsync();
        var actor = who == "agent" ? Bot : Plug;
        // No source: an agent gives only its reason (unvouched; since #368 an agent always gives one), a plugin nothing.
        var context = kind is null ? (who == "agent" ? actor with { Provenance = new Provenance(NewDay.Kernel.Testing.TestContexts.Reason) } : actor with { Provenance = null }) : actor.From(kind);

        var result = await RunAsync(kernel, context, new ChangeAddress(Id(), "V", "Riia 1, Tartu"));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Null(result.Policy);
        Assert.NotNull(await kernel.StateAsync<AddressChanged>(PayTestModule.Address("V")));
    }

    [Theory]
    [InlineData("email")]
    [InlineData("e-invoice")]
    [InlineData("file")]
    public async Task PE35b_a_document_sourced_address_change_by_an_agent_waits(string kind)
    {
        // [SCENARIO] PE35b, with a document source.
        await using var kernel = await StartAsync();

        var result = await RunAsync(kernel, Bot.From(kind), new ChangeAddress(Id(), "V", "Riia 1, Tartu"));

        Assert.False(result.Committed);
        Assert.Equal((AutonomyLevel.ApprovalRequired, true), (result.Policy?.Level, result.Policy?.ConsequenceClass));
        Assert.Null(await kernel.StateAsync<AddressChanged>(PayTestModule.Address("V")));
    }
}

public sealed class InMemoryPolicyScenarios() : PolicyScenarios(Build(out var clock), clock)
{
    private static InMemoryKernelFactory Build(out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new InMemoryKernelFactory(clock);
    }
}

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresPolicyScenarios(PostgresServer server) : PolicyScenarios(Build(server, out var clock), clock)
{
    private static PostgresKernelFactory Build(PostgresServer server, out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new PostgresKernelFactory(server, new PostgresKernelOptions { Time = clock });
    }
}
