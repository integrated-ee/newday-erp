using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Orders.Tests.NumberingRules.NumberingKit;
using static NewDay.Modules.Orders.Tests.NumberingRules.NumberingPersonKit;
using static NewDay.Modules.Orders.Tests.OrdersTestData;

namespace NewDay.Modules.Orders.Tests.NumberingRules;

/// <summary>
/// docs/specs/reservation-due-date-numbering-rules.md section 9, "Numbering: who may define series" (decision 26, Villem
/// 9 Dec 2026, #549), on the in-memory kernel: RDN97–RDN104, RDN103b and RDN103c. Only a person commits a define whose
/// code contains "." or whose <c>lastSequence</c> is above 0; an agent or a plugin is refused <c>number-series.needs-person</c>
/// on every path the kernel decides (submitted, in a plan, as a sync-reactor follow-up, run by an approval as the requester,
/// as a schedule occurrence), while its simulation is the person's plus a warning. RDN96 and the REST/MCP transport of
/// RDN97 and RDN102 are NumberingDefineContractTests and NumberingDefineHostTests; RDN105 is the web's; RDN215 is
/// <see cref="NumberingPersonPropertyTests"/>.
/// <para>
/// P (AsP), G, the plugin and the system are <see cref="NumberingPersonKit"/>'s. The spec's RDN103 has P approve G's proposal, but
/// the person an agent acts for may not approve its request (policy-engine PE59, <c>approval.self-approval</c>), so a second
/// person Q approves here (open question in the test author's report).
/// </para>
/// </summary>
public sealed class NumberingPersonTests
{
    // ==== RDN97 ===============================================================================================================

    [Fact]
    public void RDN97_an_agent_defines_a_base_starting_at_one_exactly_as_the_person_and_the_audit_names_both()
    {
        // [SCENARIO] RDN97: G executes number-series.define RC, prefix RC-, width 0, lastSequence 0.
        var byAgent = PersonWorld();
        var byPerson = PersonWorld();
        var define = DefineFrom("RC", "RC-", 0);

        var agent = byAgent.Kernel.Execute(G, CommandPlan.Of(define));
        var person = byPerson.Kernel.Execute(AsP, CommandPlan.Of(define));

        Assert.True(agent.Committed && agent.Succeeded, Json(agent.Errors));
        Assert.True(person.Committed, Json(person.Errors));
        Assert.Equal(Outcome(person), Outcome(agent));
        Assert.Equal(new NumberSeriesDefined("RC", "RC-", 0, 0), Assert.Single(agent.Events).Event);
        Assert.Equal(Entries(Prefixes(byPerson)), Entries(Prefixes(byAgent)));
        Assert.Equal("RC|RC-|Base", Entries(Prefixes(byAgent))[^1]);
        Assert.DoesNotContain(agent.Warnings, x => x.Code == NeedsPerson);
        var audit = Assert.Single(byAgent.Kernel.Audit, a => a.CommandId == define.CommandId);
        Assert.Equal((G.Actor, (Actor?)AsP.Actor), (audit.Actor, audit.OnBehalfOf));
        Assert.Equal("RC-1", DrawFrom(byAgent, "RC"));
    }

    [Fact]
    public void RDN97_the_agents_simulation_of_a_plain_define_is_the_persons_without_the_warning()
    {
        // Decision 26: "A plain define is the agent's" - the rule gives null, so there is nothing to warn about.
        var w = PersonWorld();
        var define = DefineFrom("RC", "RC-", 0);

        var person = w.Kernel.Simulate(AsP, CommandPlan.Of(define));
        var agent = w.Kernel.Simulate(G, CommandPlan.Of(define));

        Assert.Equal(Shape(person), Shape(agent));
        Assert.Equal(WarningCodes(Assert.Single(person.Steps)), WarningCodes(Assert.Single(agent.Steps)));
        Assert.DoesNotContain(NeedsPerson, WarningCodes(agent.Steps[0]));
    }

    // ==== RDN98, RDN99 ========================================================================================================

    [Fact]
    public void RDN98_an_agent_defining_a_family_member_is_refused_needs_person_on_code()
    {
        // [SCENARIO] RDN98: G executes SI.2026, prefix SI-2026-, width 0.
        var w = PersonWorld();
        var footprint = Footprint(w.Kernel);
        var prefixes = Entries(Prefixes(w));

        var result = w.Kernel.Execute(G, CommandPlan.Of(DefineFrom("SI.2026", "SI-2026-", 0)));

        AssertNeedsPerson(w, result, "code", footprint, prefixes);
        Assert.Null(Definition(w, "SI.2026"));
        Assert.Equal(0L, w.Kernel.LastSequence(Company, "SI.2026"));
    }

    [Fact]
    public void RDN99_a_continued_base_is_refused_on_lastSequence_and_a_continued_member_on_code()
    {
        // [SCENARIO] RDN99: RC with lastSequence 41; then SI.2026 with lastSequence 5 (the member is named first).
        var w = PersonWorld();
        var footprint = Footprint(w.Kernel);
        var prefixes = Entries(Prefixes(w));

        var continued = w.Kernel.Execute(G, CommandPlan.Of(DefineFrom("RC", "RC-", 41)));
        AssertNeedsPerson(w, continued, "lastSequence", footprint, prefixes);
        var member = w.Kernel.Execute(G, CommandPlan.Of(DefineFrom("SI.2026", "SI-2026-", 5)));
        AssertNeedsPerson(w, member, "code", footprint, prefixes);

        Assert.Null(Definition(w, "RC"));
        Assert.Null(Definition(w, "SI.2026"));
    }

    [Fact]
    public void RDN98_a_retry_of_the_refused_define_by_the_agent_is_refused_again_and_still_writes_nothing()
    {
        // Edge (idempotent retries): a refusal stores nothing, so the same command id is decided again, the same way.
        var w = PersonWorld();
        var footprint = Footprint(w.Kernel);
        var prefixes = Entries(Prefixes(w));
        var define = DefineFrom("SI.2026", "SI-2026-", 0);

        AssertNeedsPerson(w, w.Kernel.Execute(G, CommandPlan.Of(define)), "code", footprint, prefixes);
        var retry = w.Kernel.Execute(G, CommandPlan.Of(define));

        Assert.False(retry.Duplicate);
        AssertNeedsPerson(w, retry, "code", footprint, prefixes);
        var byPerson = w.Kernel.Execute(AsP, CommandPlan.Of(define));
        Assert.True(byPerson.Committed, Json(byPerson.Errors));
    }

    // ==== RDN100 ==============================================================================================================

    public static TheoryData<string, string, long, string> RefusedOnExecute => new()
    {
        { "SI.2026", "SI-2026-", 0, "code" }, // RDN98
        { "RC", "RC-", 41, "lastSequence" }, // RDN99
        { "SI.2026", "SI-2026-", 5, "code" }, // RDN99
    };

    [Theory]
    [MemberData(nameof(RefusedOnExecute))]
    public void RDN100_the_agents_simulation_is_the_persons_with_the_warning_last_and_writes_nothing(string code, string prefix, long lastSequence, string field)
    {
        // [SCENARIO] RDN100: each simulation succeeds with exactly the events, read set and records of P's simulation and
        // writes nothing; step 0's warnings end with number-series.needs-person; P's carry no such warning.
        var w = PersonWorld();
        var footprint = Footprint(w.Kernel);
        var define = DefineFrom(code, prefix, lastSequence);

        var person = w.Kernel.Simulate(AsP, CommandPlan.Of(define));
        var agent = w.Kernel.Simulate(G, CommandPlan.Of(define));

        Assert.Equal(footprint, Footprint(w.Kernel));
        Assert.True(agent.Succeeded, Json(agent.Errors));
        Assert.False(agent.Committed);
        Assert.Equal(Shape(person), Shape(agent));
        Assert.Equal(new NumberSeriesDefined(code, prefix, 0, lastSequence), Assert.Single(agent.Events).Event);
        AssertWarnedAfter(Assert.Single(person.Steps), Assert.Single(agent.Steps), field);
    }

    [Fact]
    public void RDN100_simulating_SI_2026_gives_RDN70s_events_reads_and_record()
    {
        // [SCENARIO] RDN100 "(for SI.2026, RDN70's)": the definition stream at version 0 and the prefixes record are read, and
        // the record gains the member, in the agent's simulation too.
        var w = PersonWorld();
        var version = w.Kernel.Load(PendingNumbering.PrefixesOf(Company)).Version;

        var agent = w.Kernel.Simulate(G, CommandPlan.Of(DefineFrom("SI.2026", "SI-2026-", 0)));

        var defined = Assert.Single(agent.Events);
        Assert.Equal(NumberSeries.Definition(Company, "SI.2026"), defined.Stream);
        Assert.Equal(new NumberSeriesDefined("SI.2026", "SI-2026-", 0, 0), defined.Event);
        Assert.Contains(NumberSeries.Definition(Company, "SI.2026") + "@0", Reads(agent));
        Assert.Contains(PendingNumbering.PrefixesOf(Company) + "@" + version, Reads(agent));
        var record = Assert.Single(agent.Records, r => r.Record == PendingNumbering.PrefixesOf(Company));
        Assert.Contains("SI.2026|SI-2026-|Member", Entries((NumberSeriesPrefixesState)record.State));
        Assert.DoesNotContain("SI.2026|SI-2026-|Member", Entries(Prefixes(w)));
    }

    public static TheoryData<string, string, string> RefusedBySimulation => new()
    {
        { "SI.SHOP", "SI-", PendingNumbering.PrefixCollides }, // RDN71
        { "SI.", "ZZ-", NumberSeriesErrorCodes.InvalidCode }, // RDN72
    };

    [Theory]
    [MemberData(nameof(RefusedBySimulation))]
    public void RDN100_a_define_the_persons_simulation_refuses_is_refused_alike_for_the_agent_and_its_step_still_warns(string code, string prefix, string handlerCode)
    {
        // [SCENARIO] RDN100: "A command P's simulation refuses is refused with the same error in G's simulation, and the
        // refused step still carries the warning ... G's execution of either is refused number-series.needs-person."
        var w = PersonWorld();
        var footprint = Footprint(w.Kernel);
        var prefixes = Entries(Prefixes(w));
        var define = DefineFrom(code, prefix, 0);

        var person = w.Kernel.Simulate(AsP, CommandPlan.Of(define));
        var agent = w.Kernel.Simulate(G, CommandPlan.Of(define));
        var executed = w.Kernel.Execute(G, CommandPlan.Of(define));

        Assert.Equal(handlerCode, Assert.Single(person.Errors).Code);
        Assert.Equal(Json(person.Errors), Json(agent.Errors));
        Assert.Equal(Shape(person), Shape(agent));
        AssertWarnedAfter(Assert.Single(person.Steps), Assert.Single(agent.Steps), "code");
        AssertNeedsPerson(w, executed, "code", footprint, prefixes);
    }

    // ==== RDN101 ==============================================================================================================

    [Fact]
    public void RDN101_the_person_commits_the_member_and_the_continued_base()
    {
        // [SCENARIO] RDN101: P's commit as RDN70: SI.2026 defined; RC's first draw is RC-42. Simulate equals execute (Commit).
        var w = PersonWorld();

        var member = Commit(w, DefineFrom("SI.2026", "SI-2026-", 0), AsP);
        Commit(w, DefineFrom("RC", "RC-", 41), AsP);

        Assert.Equal(new NumberSeriesDefined("SI.2026", "SI-2026-", 0, 0), Assert.Single(member.Events).Event);
        Assert.Equal("SI.2026|SI-2026-|Member", Entries(Prefixes(w))[^2]);
        Assert.Equal("RC-42", DrawFrom(w, "RC"));
        Assert.DoesNotContain(member.Warnings, x => x.Code == NeedsPerson);
    }

    [Fact]
    public void RDN101_the_person_commits_a_continued_member()
    {
        // [SCENARIO] RDN101 with RDN99's second command (SI.2026, lastSequence 5), in its own G-NUM world because RDN98's
        // SI.2026 would make it number-series.exists.
        var w = PersonWorld();

        Commit(w, DefineFrom("SI.2026", "SI-2026-", 5), AsP);

        Assert.Equal("SI-2026-6", DrawFrom(w, "SI.2026"));
    }

    [Fact]
    public void RDN101_a_plugin_defining_a_member_is_refused_on_code()
    {
        // [SCENARIO] RDN101: a plugin actor executes SI.2027 (prefix SI-2027-).
        var w = PersonWorld();
        var footprint = Footprint(w.Kernel);
        var prefixes = Entries(Prefixes(w));

        var result = w.Kernel.Execute(Plugin, CommandPlan.Of(DefineFrom("SI.2027", "SI-2027-", 0)));

        AssertNeedsPerson(w, result, "code", footprint, prefixes);
        Assert.Null(Definition(w, "SI.2027"));
    }

    [Fact]
    public void RDN101_a_plugins_simulation_is_the_persons_with_the_warning()
    {
        // RDN215: "A simulation by any actor gives exactly P's simulation, plus the warning".
        var w = PersonWorld();
        var define = DefineFrom("SI.2027", "SI-2027-", 0);

        var person = w.Kernel.Simulate(AsP, CommandPlan.Of(define));
        var plugin = w.Kernel.Simulate(Plugin, CommandPlan.Of(define));

        Assert.Equal(Shape(person), Shape(plugin));
        AssertWarnedAfter(Assert.Single(person.Steps), Assert.Single(plugin.Steps), "code");
    }

    [Fact]
    public void RDN101_the_system_defines_a_continued_member_without_any_check()
    {
        // [SCENARIO] RDN101: a system actor executes TS.1 (prefix TS1-) with lastSequence 9: defined. System actors are not checked.
        var w = PersonWorld();

        var result = Commit(w, DefineFrom("TS.1", "TS1-", 9), Sys);

        Assert.Equal(new NumberSeriesDefined("TS.1", "TS1-", 0, 9), Assert.Single(result.Events).Event);
        Assert.DoesNotContain(result.Warnings, x => x.Code == NeedsPerson);
        Assert.Equal("TS.1|TS1-|Member", Entries(Prefixes(w))[^1]);
        Assert.Equal("TS1-10", DrawFrom(w, "TS.1"));
    }

    // ==== RDN102 ==============================================================================================================

    [Fact]
    public void RDN102_an_agents_plan_is_refused_at_the_member_step_and_the_plain_step_before_it_is_not_written()
    {
        // [SCENARIO] RDN102: G runs a plan [RC prefix RC- lastSequence 0, then SI.2026 prefix SI-2026-]: refused at step 1;
        // RC is not defined either (one plan, one transaction).
        var w = PersonWorld();
        var footprint = Footprint(w.Kernel);
        var prefixes = Entries(Prefixes(w));
        var plan = CommandPlan.Of(DefineFrom("RC", "RC-", 0), DefineFrom("SI.2026", "SI-2026-", 0));

        var result = w.Kernel.Execute(G, plan);

        var refused = AssertNeedsPerson(w, result, "code", footprint, prefixes);
        Assert.Equal(2, result.Steps.Count);
        Assert.Same(result.Steps[1], refused);
        Assert.Empty(result.Steps[0].Errors);
        Assert.Null(Definition(w, "RC"));
        Assert.Null(Definition(w, "SI.2026"));
    }

    [Fact]
    public void RDN102_the_agents_simulated_plan_succeeds_as_the_persons_with_the_warning_on_step_1_only()
    {
        // [SCENARIO] RDN102: "Simulated, the plan succeeds with the warning on step 1 only".
        var w = PersonWorld();
        var footprint = Footprint(w.Kernel);
        var plan = CommandPlan.Of(DefineFrom("RC", "RC-", 0), DefineFrom("SI.2026", "SI-2026-", 0));

        var person = w.Kernel.Simulate(AsP, plan);
        var agent = w.Kernel.Simulate(G, plan);

        Assert.Equal(footprint, Footprint(w.Kernel));
        Assert.True(agent.Succeeded, Json(agent.Errors));
        Assert.Equal(Shape(person), Shape(agent));
        Assert.Equal(2, agent.Steps.Count);
        Assert.Equal(WarningCodes(person.Steps[0]), WarningCodes(agent.Steps[0]));
        Assert.DoesNotContain(NeedsPerson, WarningCodes(agent.Steps[0]));
        AssertWarnedAfter(person.Steps[1], agent.Steps[1], "code");
    }

    [Fact]
    public void RDN102_the_member_first_refuses_at_step_0_before_the_plain_step_runs()
    {
        // Edge: execute refuses the step before any hook runs, so a refusal at step 0 leaves step 1 unrun.
        var w = PersonWorld();
        var footprint = Footprint(w.Kernel);
        var prefixes = Entries(Prefixes(w));

        var result = w.Kernel.Execute(G, CommandPlan.Of(DefineFrom("SI.2026", "SI-2026-", 0), DefineFrom("RC", "RC-", 0)));

        var refused = AssertNeedsPerson(w, result, "code", footprint, prefixes);
        Assert.Same(Assert.Single(result.Steps), refused);
    }

    // ==== RDN103 ==============================================================================================================

    private static void SetPolicy(NumWorld w, AutonomyLevel level, string rule)
    {
        var result = w.Kernel.Execute(AsP with { SignedInAt = w.Kernel.UtcNow }, CommandPlan.Of(new UpdatePolicy(Id(), [new PolicyRule(rule, ActorKind.Agent, "number-series.*", level)])));
        Assert.True(result.Committed && result.Succeeded, $"Given policy.update must commit, but got {Json(result.Errors)}");
    }

    private static int ApprovalsRequested(NumWorld w) => w.Kernel.Log.Count(e => e.Event is ApprovalRequested);

    private static ApprovalState Approval(NumWorld w, Guid approvalId) =>
        w.Kernel.State<ApprovalState>(Approvals.Stream(Company, approvalId)) ?? throw new Xunit.Sdk.XunitException("No approval " + approvalId);

    private static ExecutionResult Approve(NumWorld w, Guid approvalId) =>
        w.Kernel.Execute(Q(w.Kernel.UtcNow), CommandPlan.Of(new ApproveApproval(Id(), approvalId)));

    [Fact]
    public void RDN103_a_a_plain_define_waits_for_approval_and_is_defined_when_a_person_approves()
    {
        // [SCENARIO] RDN103 (a): RC waits for approval and is defined when approved (it runs as G, allowed).
        var w = PersonWorld();
        SetPolicy(w, AutonomyLevel.ApprovalRequired, "define-approval");
        var define = DefineFrom("RC", "RC-", 0);

        var held = w.Kernel.Execute(G, CommandPlan.Of(define));
        Assert.False(held.Committed);
        Assert.True(held.Succeeded, Json(held.Errors));
        Assert.Equal(AutonomyLevel.ApprovalRequired, held.Policy?.Level);
        Assert.Null(Definition(w, "RC"));
        var approved = Approve(w, held.Policy!.ApprovalId!.Value);

        Assert.True(approved.Committed && approved.Succeeded, Json(approved.Errors));
        Assert.Equal(new NumberSeriesState("RC", "RC-", 0), Definition(w, "RC"));
        Assert.Equal(ApprovalStatus.Approved, Approval(w, held.Policy.ApprovalId.Value).Status);
        var audit = Assert.Single(w.Kernel.Audit, a => a.CommandId == define.CommandId);
        Assert.Equal(G.Actor, audit.Actor);
    }

    [Fact]
    public void RDN103_b_a_member_define_under_approval_is_refused_at_submission_and_never_waits()
    {
        // [SCENARIO] RDN103 (b): refused number-series.needs-person at submission; no approval and no pending command stored.
        var w = PersonWorld();
        SetPolicy(w, AutonomyLevel.ApprovalRequired, "define-approval");
        var footprint = Footprint(w.Kernel);
        var prefixes = Entries(Prefixes(w));
        var approvals = ApprovalsRequested(w);

        var result = w.Kernel.Execute(G, CommandPlan.Of(DefineFrom("SI.2026", "SI-2026-", 0)));

        AssertNeedsPerson(w, result, "code", footprint, prefixes);
        Assert.Null(result.Policy?.ApprovalId);
        Assert.Equal(approvals, ApprovalsRequested(w));
    }

    [Fact]
    public void RDN103_c_the_agents_simulation_under_approval_shows_the_approval_and_the_warning()
    {
        // [SCENARIO] RDN103 (c): the simulation shows the approval it would request, and step 0 carries the warning.
        var w = PersonWorld();
        SetPolicy(w, AutonomyLevel.ApprovalRequired, "define-approval");
        var footprint = Footprint(w.Kernel);

        var simulated = w.Kernel.Simulate(G, CommandPlan.Of(DefineFrom("SI.2026", "SI-2026-", 0)));

        Assert.Equal(footprint, Footprint(w.Kernel));
        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Equal((AutonomyLevel.ApprovalRequired, "define-approval"), (simulated.Policy?.Level, simulated.Policy?.Rule));
        var warning = Assert.Single(simulated.Steps).Warnings[^1];
        Assert.Equal((NeedsPerson, "code", PersonRequiredRule), (warning.Code, warning.Field, warning.Rule));
    }

    [Fact]
    public void RDN103_d_an_approval_holding_a_member_define_requested_by_the_agent_is_refused_when_a_person_approves()
    {
        // [SCENARIO] RDN103 (d): an approval stored as a fixture, requested by G, holding SI.2026 (prefix SI-2026-); a person
        // runs approval.approve. The run is refused number-series.needs-person, checked as G (the requester), not as the
        // approving person; nothing of the run is written and SI.2026 is not defined.
        var w = PersonWorld();
        SetPolicy(w, AutonomyLevel.ApprovalRequired, "define-approval");
        var held = w.Kernel.Execute(G, CommandPlan.Of(DefineFrom("RC", "RC-", 0)));
        Assert.True(held.Policy?.ApprovalId is not null, "Given: a plain define must wait for approval, got " + Json(held.Errors));
        var template = (ApprovalRequested)Assert.Single(w.Kernel.Log, e => e.Event is ApprovalRequested r && r.ApprovalId == held.Policy!.ApprovalId).Event;
        var approvalId = Guid.NewGuid();
        var memberId = Guid.NewGuid();
        var input = JsonNode.Parse(template.Steps[0].Input.GetRawText())!.AsObject();
        Assert.True(input.ContainsKey("code") && input.ContainsKey("prefix") && input.ContainsKey("commandId"), "The stored step must be the define's contract JSON: " + input.ToJsonString());
        input["commandId"] = memberId;
        input["code"] = "SI.2026";
        input["prefix"] = "SI-2026-";
        var fixture = template with
        {
            ApprovalId = approvalId,
            PlanId = Guid.NewGuid(),
            Steps = [new ProposedStep("number-series.define", JsonSerializer.SerializeToElement(input))],
            Decision = template.Decision with { ApprovalId = approvalId },
            FollowUps = [],
            Facts = [],
        };
        Assert.Equal((G.Actor, (Actor?)AsP.Actor), (fixture.RequestedBy, fixture.OnBehalfOf));
        w.Kernel.Seed(Approvals.Stream(Company, approvalId), fixture);
        Assert.Equal(ApprovalStatus.Pending, Approval(w, approvalId).Status);
        var footprint = Footprint(w.Kernel);
        var prefixes = Entries(Prefixes(w));

        var result = Approve(w, approvalId);

        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal((NeedsPerson, "code", PersonRequiredRule), (error.Code, error.Field, error.Rule));
        Assert.Equal(footprint, Footprint(w.Kernel));
        Assert.Equal(prefixes, Entries(Prefixes(w)));
        Assert.Equal(ApprovalStatus.Pending, Approval(w, approvalId).Status);
        Assert.Null(Definition(w, "SI.2026"));
        Assert.DoesNotContain(w.Kernel.Audit, a => a.CommandId == memberId);
    }

    // ==== RDN103b (suggest only) ==============================================================================================

    [Fact]
    public void RDN103b_under_suggest_only_the_agents_member_define_gets_suggest_only_and_nothing_is_written()
    {
        // [SCENARIO] RDN103b: policy.suggest-only, as for every plan under that rule; nothing written.
        var w = PersonWorld();
        SetPolicy(w, AutonomyLevel.SuggestOnly, "suggest");
        var footprint = Footprint(w.Kernel);
        var prefixes = Entries(Prefixes(w));

        var member = w.Kernel.Execute(G, CommandPlan.Of(DefineFrom("SI.2026", "SI-2026-", 0)));
        var plain = w.Kernel.Execute(G, CommandPlan.Of(DefineFrom("RC", "RC-", 0)));

        foreach (var result in new[] { member, plain })
        {
            Assert.False(result.Committed);
            var error = Assert.Single(result.Errors);
            Assert.Equal((PolicyErrorCodes.SuggestOnly, "suggest"), (error.Code, error.Rule));
            Assert.Equal(AutonomyLevel.SuggestOnly, result.Policy?.Level);
        }

        Assert.Equal(footprint, Footprint(w.Kernel));
        Assert.Equal(prefixes, Entries(Prefixes(w)));
        Assert.Null(Definition(w, "SI.2026"));
    }

    // ==== RDN103c (schedules) =================================================================================================

    private static (NumWorld World, SeriesClock Clock) ScheduledWorld()
    {
        var clock = new SeriesClock(Monday10);
        return (PersonWorld(clock), clock);
    }

    private static CreateSchedule Schedule(string code, params ScheduledStep[] steps) =>
        new(Id(), code, "Series " + code, steps, WeekdaysAt17Berlin, Enabled: true, Reason: "Open the series for the year");

    [Fact]
    public async Task RDN103c_an_occurrence_run_as_the_agent_that_defines_a_member_is_refused_and_recorded_as_refused()
    {
        // [SCENARIO] RDN103c: G saves an enabled schedule (run as G) whose step is number-series.define SI.2026; its
        // occurrence runs as the schedule's RunAs, not as the scheduler, so it is refused and recorded as refused.
        var (w, clock) = ScheduledWorld();
        var saved = w.Kernel.Execute(G, CommandPlan.Of(Schedule("open-si-2026", DefineStep("SI.2026", "SI-2026-"))));
        Assert.True(saved.Committed && saved.Succeeded, Json(saved.Errors));
        Assert.Equal(G.Actor, w.Kernel.State<ScheduleState>(Schedules.Record(Company, "open-si-2026"))?.RunAs);
        var prefixes = Entries(Prefixes(w));

        clock.Now = FirstOccurrence;
        var report = Assert.Single(await Runner(w, clock).RunDueAsync(G.Tenant, Ct));

        Assert.Equal(ScheduleRunOutcome.Refused, report.Outcome);
        var error = Assert.Single(report.Errors);
        Assert.Equal((NeedsPerson, "code", PersonRequiredRule), (error.Code, error.Field, error.Rule));
        var run = Assert.Single(Runs(w, "open-si-2026"));
        Assert.Equal(ScheduleRunOutcome.Refused, run.Outcome);
        Assert.Contains(run.Errors, e => e.Code == NeedsPerson && e.Field == "code");
        Assert.Null(Definition(w, "SI.2026"));
        Assert.Equal(prefixes, Entries(Prefixes(w)));
    }

    [Fact]
    public async Task RDN103c_an_occurrence_run_as_the_agent_that_defines_a_plain_base_commits()
    {
        // The other side of RDN103c: a schedule run as G is not refused as such; only the member is.
        var (w, clock) = ScheduledWorld();
        Assert.True(w.Kernel.Execute(G, CommandPlan.Of(Schedule("open-rc", DefineStep("RC", "RC-")))).Committed);

        clock.Now = FirstOccurrence;
        var report = Assert.Single(await Runner(w, clock).RunDueAsync(G.Tenant, Ct));

        Assert.Equal(ScheduleRunOutcome.Succeeded, report.Outcome);
        Assert.Equal(new NumberSeriesState("RC", "RC-", 0), Definition(w, "RC"));
    }

    [Fact]
    public async Task RDN103c_an_occurrence_run_as_the_person_defines_the_member()
    {
        // The other side of RDN103c: the same schedule saved by P runs as P and commits.
        var (w, clock) = ScheduledWorld();
        Assert.True(w.Kernel.Execute(AsP, CommandPlan.Of(Schedule("open-si-2026", DefineStep("SI.2026", "SI-2026-")))).Committed);

        clock.Now = FirstOccurrence;
        var report = Assert.Single(await Runner(w, clock).RunDueAsync(AsP.Tenant, Ct));

        Assert.Equal(ScheduleRunOutcome.Succeeded, report.Outcome);
        Assert.Equal(new NumberSeriesState("SI.2026", "SI-2026-", 0), Definition(w, "SI.2026"));
    }

    // ==== RDN104 ==============================================================================================================

    [Fact]
    public void RDN104_the_agents_follow_up_defines_are_checked_like_submitted_commands()
    {
        // [SCENARIO] RDN104: G executes toy.series-step (TP, TP-, 0), then (TP.1, TP1-, 0), then (TQ, TQ-, 3). The first commits;
        // the second and third are refused number-series.needs-person (fields code and lastSequence); nothing of either
        // plan is written.
        var w = PersonWorld();

        var plain = w.Kernel.Execute(G, CommandPlan.Of(new SeriesStep(Id(), "TP", "TP-", 0)));
        Assert.True(plain.Committed && plain.Succeeded, Json(plain.Errors));
        Assert.Equal(2, plain.Steps.Count);
        Assert.IsType<DefineNumberSeries>(plain.Steps[1].Command);
        Assert.Equal(new NumberSeriesState("TP", "TP-", 0), Definition(w, "TP"));

        var footprint = Footprint(w.Kernel);
        var prefixes = Entries(Prefixes(w));
        var memberStep = new SeriesStep(Id(), "TP.1", "TP1-", 0);
        var continuedStep = new SeriesStep(Id(), "TQ", "TQ-", 3);

        var member = w.Kernel.Execute(G, CommandPlan.Of(memberStep));
        AssertNeedsPerson(w, member, "code", footprint, prefixes);
        var continued = w.Kernel.Execute(G, CommandPlan.Of(continuedStep));
        AssertNeedsPerson(w, continued, "lastSequence", footprint, prefixes);

        Assert.Null(w.Kernel.State<SeriesStepped>(SeriesStepsToy.Step(memberStep.CommandId)));
        Assert.Null(w.Kernel.State<SeriesStepped>(SeriesStepsToy.Step(continuedStep.CommandId)));
        Assert.Null(Definition(w, "TP.1"));
        Assert.Null(Definition(w, "TQ"));
    }

    [Fact]
    public void RDN104_the_agents_simulated_step_warns_on_the_follow_up_only()
    {
        // RDN104 with decision 26's simulate rule: the follow-up is checked like a submitted command, so its step warns.
        var w = PersonWorld();
        var step = new SeriesStep(Id(), "TP.1", "TP1-", 0);

        var person = w.Kernel.Simulate(AsP, CommandPlan.Of(step));
        var agent = w.Kernel.Simulate(G, CommandPlan.Of(step));

        Assert.True(agent.Succeeded, Json(agent.Errors));
        Assert.Equal(Shape(person), Shape(agent));
        Assert.Equal(2, agent.Steps.Count);
        Assert.DoesNotContain(NeedsPerson, WarningCodes(agent.Steps[0]));
        AssertWarnedAfter(person.Steps[1], agent.Steps[1], "code");
    }

    [Fact]
    public void RDN104_the_person_commits_both_steps()
    {
        // [SCENARIO] RDN104: "P executes the last two ... P: both commit."
        var w = PersonWorld();

        Commit(w, new SeriesStep(Id(), "TP.1", "TP1-", 0), AsP);
        Commit(w, new SeriesStep(Id(), "TQ", "TQ-", 3), AsP);

        Assert.Equal(new NumberSeriesState("TP.1", "TP1-", 0), Definition(w, "TP.1"));
        Assert.Equal("TQ-4", DrawFrom(w, "TQ"));
    }

    [Fact]
    public void RDN104_a_plugins_follow_up_member_define_is_refused_too()
    {
        // RDN215 "as sync-reactor follow-ups" for a plugin: the run context's actor is the plugin.
        var w = PersonWorld();
        var footprint = Footprint(w.Kernel);
        var prefixes = Entries(Prefixes(w));

        var result = w.Kernel.Execute(Plugin, CommandPlan.Of(new SeriesStep(Id(), "TP.1", "TP1-", 0)));

        AssertNeedsPerson(w, result, "code", footprint, prefixes);
    }

    [Fact]
    public void RDN104_the_estonian_pack_applied_by_the_agent_to_a_new_company_commits_as_before()
    {
        // [SCENARIO] RDN104, last: the pack's steps (RDN74) are bases with lastSequence 0, so the agent's follow-ups pass.
        var w = PersonWorld();
        Run(w.Kernel, NewCompany() with { CompanyId = CompanyB.Value }, InB);
        Index(w.Kernel, CompanyB);
        var agentInB = G with { Company = CompanyB };
        var pack = ApplyPack();

        var simulated = w.Kernel.Simulate(agentInB, CommandPlan.Of(pack));
        var executed = w.Kernel.Execute(agentInB, CommandPlan.Of(pack));

        Assert.True(executed.Committed && executed.Succeeded, Json(executed.Errors));
        Assert.Equal(Outcome(simulated), Outcome(executed));
        var defined = executed.Events.Select(e => e.Event).OfType<NumberSeriesDefined>().ToArray();
        Assert.NotEmpty(defined);
        Assert.All(defined, d => Assert.Equal(0L, d.LastSequence));
        Assert.All(defined, d => Assert.DoesNotContain('.', d.Code));
        Assert.DoesNotContain(simulated.Warnings, x => x.Code == NeedsPerson);
        Assert.DoesNotContain(executed.Warnings, x => x.Code == NeedsPerson);
        Assert.Equal(
            defined.Select(d => d.Code + "|" + d.Prefix + "|Base").Order(StringComparer.Ordinal),
            Entries(Prefixes(w, CompanyB)).Order(StringComparer.Ordinal));
    }
}
