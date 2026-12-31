using static NewDay.Kernel.Postgres.Tests.FollowUpPolicyKit;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/agent-journals.md (#1105) on both kernels, with a test command of the class manual-journal: what the store and the
/// approval of a stored request must keep. Every scenario with the shipped commands is in <c>AgentJournalTests</c> (Ledger.Tests).
/// </summary>
public abstract class ManualJournalScenarios(IKernelFactory factory, PolicyClock clock)
{
    private async Task<IKernelUnderTest> StartAsync(params PolicyRule[] rules)
    {
        clock.Now = At;
        var kernel = await factory.StartAsync(new PayTestModule(), new MemoTestModule(), new ManualJournalTestModule());
        await kernel.GivenAsync(new DefineNumberSeries(Id(), ManualJournalTestModule.Series, "MJ-", 0, 0));
        if (rules.Length > 0)
        {
            await kernel.SetPolicyAsync(rules);
        }

        return kernel;
    }

    private static readonly PolicyRule HoldMemos = Rule("memos", ActorKind.Person, "memo-test.write", AutonomyLevel.ApprovalRequired);

    private static PostManual Manual(string text = "accrual") => new(Id(), text);

    private static WriteMemo Memo() => new(Id(), "m", "memo");

    private static async Task<Guid> WaitsAsync(IKernelUnderTest kernel, CommandContext who, params Command[] commands)
    {
        var plan = new CommandPlan(Id(), commands);
        var simulated = await kernel.Kernel.SimulateAsync(who, plan, Ct);
        var asked = await kernel.Kernel.ExecuteAsync(who, plan, Ct);
        Assert.True(!asked.Committed && asked.Policy?.ApprovalId is not null, $"{who.Actor.Id}'s plan must wait for approval, got committed {asked.Committed}, {Canon.Json(asked.Errors)}.");
        Assert.Equal(FullDecision(asked.Policy), FullDecision(simulated.Policy));
        return asked.Policy!.ApprovalId!.Value;
    }

    /// <summary>The flag as loaded from the store; absent means no.</summary>
    private static async Task<bool> FlagAsync(IKernelUnderTest kernel, Guid approval) => (await kernel.ApprovalAsync(approval)).OwnPersonMayApprove ?? false;

    private static async Task<TypedError> RefusedAsync(IKernelUnderTest kernel, CommandContext who, params Command[] commands)
    {
        var before = await Canon.StateAsync(kernel);
        var plan = new CommandPlan(Id(), commands);
        var simulated = await kernel.Kernel.SimulateAsync(who, plan, Ct);
        var executed = await kernel.Kernel.ExecuteAsync(who, plan, Ct);
        Assert.False(executed.Committed);
        Assert.Equal(Canon.Json(executed.Errors), Canon.Json(simulated.Errors));
        Assert.Equal(before, await Canon.StateAsync(kernel));
        return Assert.Single(executed.Errors);
    }

    private static Task<TypedError> CannotApproveAsync(IKernelUnderTest kernel, CommandContext who, Guid approval) =>
        RefusedAsync(kernel, who, new ApproveApproval(Id(), approval));

    private static void IsSelfApproval(TypedError error) => Assert.Equal((ApprovalErrorCodes.SelfApproval, "four-eyes"), (error.Code, error.Rule));

    private static async Task ApprovesAsync(IKernelUnderTest kernel, CommandContext who, Guid approval)
    {
        var approved = await kernel.ApproveAsync(who, approval);
        Assert.True(approved.Committed && approved.Succeeded, Canon.Json(approved.Errors));
    }

    [Fact]
    public async Task AJ1_AJ3_it_waits_and_the_agents_person_approves_what_the_store_kept()
    {
        // [SCENARIO] AJ1, AJ3, AJ8, [INVARIANT] replay: the flag is in the event and in the state, live and replayed.
        await using var kernel = await StartAsync();
        var command = Manual();
        var plan = CommandPlan.Of(command);

        var asked = await kernel.Kernel.ExecuteAsync(Bot, plan, Ct);

        Assert.False(asked.Committed);
        Assert.Equal((Policies.ConsequenceClassRule, true), (asked.Policy?.Rule, asked.Policy?.ConsequenceClass));
        var approval = Assert.NotNull(asked.Policy!.ApprovalId);
        Assert.True(((ApprovalRequested)Assert.Single(await kernel.EventsOfAsync<ApprovalRequested>()).Event).OwnPersonMayApprove);
        Assert.True(await FlagAsync(kernel, approval));
        var stream = Approvals.Stream(Ctx.Company, approval);
        Assert.Equal(Canon.Json(await kernel.ApprovalAsync(approval)), Canon.Json((await kernel.ReplayAsync())[stream].State));
        Assert.Empty(await kernel.EventsOfAsync<ManualPosted>());
        Assert.Equal(0L, await kernel.LastSequenceAsync(Ctx.Company, ManualJournalTestModule.Series));

        await ApprovesAsync(kernel, Ann, approval);

        Assert.Equal(new ManualPosted("MJ-1", "accrual"), Assert.Single(await kernel.EventsOfAsync<ManualPosted>()).Event);
        var audit = Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [command.CommandId], Ct));
        Assert.Equal((BotActor, (Actor?)AnnActor, (Actor?)AnnActor), (audit.Actor, audit.OnBehalfOf, Assert.Single(audit.PolicyDecisions).Approver));
        Assert.True((await kernel.Kernel.ExecuteAsync(Bot, plan, Ct)).Duplicate);
        Assert.Single(await kernel.EventsOfAsync<ManualPosted>());
    }

    [Fact]
    public async Task AJ5_AJ6_an_agent_and_a_person_without_a_known_sign_in_are_refused()
    {
        // [SCENARIO] AJ5, AJ6
        await using var kernel = await StartAsync();
        var approval = await WaitsAsync(kernel, Bot, Manual());

        Assert.Equal(ApprovalErrorCodes.PersonRequired, (await CannotApproveAsync(kernel, Bot, approval)).Code);
        var error = await CannotApproveAsync(kernel, Ann with { SignedInAt = null }, approval);
        Assert.Equal((KernelErrorCodes.SignedInPersonRequired, "signed-in-person"), (error.Code, error.Rule));
        await ApprovesAsync(kernel, Ann, approval);
    }

    [Fact]
    public async Task AJ13_AJ20_a_mixed_plan_and_a_rule_for_people_keep_four_eyes()
    {
        // [SCENARIO] AJ13, AJ20
        await using var kernel = await StartAsync();
        var mixed = await WaitsAsync(kernel, Bot, Manual(), Memo());
        await kernel.SetPolicyAsync(Rule("two", ActorKind.Person, "manual-test.post", AutonomyLevel.ApprovalRequired));
        var ruled = await WaitsAsync(kernel, Bot, Manual());

        foreach (var approval in new[] { mixed, ruled })
        {
            Assert.False(await FlagAsync(kernel, approval));
            IsSelfApproval(await CannotApproveAsync(kernel, Ann, approval));
            await ApprovesAsync(kernel, Ben, approval);
        }
    }

    [Fact]
    public async Task AJ22_the_flag_does_not_count_inside_another_persons_request()
    {
        // [SCENARIO] AJ22
        await using var kernel = await StartAsync(HoldMemos);
        var inner = await WaitsAsync(kernel, Bot, Manual());
        Assert.True(await FlagAsync(kernel, inner));
        var outer = await WaitsAsync(kernel, Ben, new ApproveApproval(Id(), inner), Memo());

        IsSelfApproval(await CannotApproveAsync(kernel, Ann, outer));

        await ApprovesAsync(kernel, Cy, outer);
        Assert.Single(await kernel.EventsOfAsync<ManualPosted>());
    }

    [Fact]
    public async Task AJ23_a_plan_that_would_wait_cannot_hold_the_approval_of_ones_own_agents_request()
    {
        // [SCENARIO] AJ23
        await using var kernel = await StartAsync(HoldMemos);
        var approval = await WaitsAsync(kernel, Bot, Manual());
        Assert.True(await FlagAsync(kernel, approval));

        IsSelfApproval(await RefusedAsync(kernel, Ann, new ApproveApproval(Id(), approval), Memo()));

        Assert.Single(await kernel.EventsOfAsync<ApprovalRequested>());
        await ApprovesAsync(kernel, Ann, approval);
    }

    [Fact]
    public async Task AJ27_an_agents_follow_up_waits_for_another_person_and_everybody_else_runs_at_once()
    {
        // [SCENARIO] AJ27
        await using var kernel = await StartAsync();
        var approval = await WaitsAsync(kernel, Bot, new TriggerManual(Id()));

        Assert.False(await FlagAsync(kernel, approval));
        IsSelfApproval(await CannotApproveAsync(kernel, Ann, approval));
        await ApprovesAsync(kernel, Ben, approval);

        await kernel.GivenAsync(Ann, new TriggerManual(Id()), Manual());
        await kernel.GivenAsync(Plug.From("file"), Manual());
        await kernel.GivenAsync(Sys, Manual());
        Assert.Equal(["MJ-1", "MJ-2", "MJ-3", "MJ-4", "MJ-5"], (await kernel.EventsOfAsync<ManualPosted>()).Select(e => ((ManualPosted)e.Event).No));
        Assert.Single(await kernel.EventsOfAsync<ApprovalRequested>());
    }

    [Theory]
    [InlineData("none")]
    [InlineData("event")]
    [InlineData("vouched")]
    [InlineData("email")]
    public async Task AJ1_the_class_does_not_look_at_the_sources(string sources)
    {
        // Decision 1: whatever its sources, a vouched provenance too.
        await using var kernel = await StartAsync();
        var bot = sources switch { "none" => Bot, "vouched" => Bot.Vouched("event"), _ => Bot.From(sources) };

        Assert.True(await FlagAsync(kernel, await WaitsAsync(kernel, bot, Manual())));
    }
}

public sealed class InMemoryManualJournalScenarios() : ManualJournalScenarios(Build(out var clock), clock)
{
    private static InMemoryKernelFactory Build(out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new InMemoryKernelFactory(clock);
    }
}

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresManualJournalScenarios(PostgresServer server) : ManualJournalScenarios(Build(server, out var clock), clock)
{
    private static PostgresKernelFactory Build(PostgresServer server, out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new PostgresKernelFactory(server, new PostgresKernelOptions { Time = clock });
    }
}

/// <summary>
/// Decision 5 of docs/specs/agent-journals.md on a stored plan the kernel refuses to ask for (AJ23), so it can only come from an older or
/// damaged log: seeded, on the in-memory kernel, the only one that can seed an event as stored.
/// </summary>
public sealed class InMemorySeededManualJournalTests
{
    [Theory]
    [InlineData(false)] // The baseline: a payment, which never has the flag.
    [InlineData(true)]
    public async Task The_flag_does_not_count_for_a_stored_plan_of_the_agents_person_that_another_person_approves(bool journal)
    {
        // [SCENARIO] decision 5, AJ22 and AJ23 the other way round: Ann asked, Ben approves, and the inner step is still Ann's.
        await using var kernel = (InMemoryUnderTest)await new InMemoryKernelFactory(new PolicyClock()).StartAsync(new PayTestModule(), new MemoTestModule(), new ManualJournalTestModule());
        await kernel.GivenAsync(new DefineNumberSeries(Id(), ManualJournalTestModule.Series, "MJ-", 0, 0));
        await kernel.GivenAsync(ReceiptSeries());
        await kernel.SetPolicyAsync(
            Rule("memos", ActorKind.Person, "memo-test.write", AutonomyLevel.ApprovalRequired),
            Rule("pay", ActorKind.Agent, "pay-test.pay", AutonomyLevel.ApprovalRequired));
        var inner = await AskAsync(kernel, Bot, journal ? new PostManual(Id(), "accrual") : PayA(5m));
        Assert.Equal(journal, (await kernel.ApprovalAsync(inner)).OwnPersonMayApprove ?? false);
        var ofMemo = await AskAsync(kernel, Ann, new WriteMemo(Id(), "t", "template"));
        var template = (ApprovalRequested)Assert.Single(await kernel.EventsOfAsync<ApprovalRequested>(), e => e.Event is ApprovalRequested r && r.ApprovalId == ofMemo).Event;
        var (byAnn, byCy) = (Id(), Id());
        Seed(kernel, template, byAnn, new ApproveApproval(Id(), inner), new WriteMemo(Id(), "a", "memo"));
        Seed(kernel, template with { RequestedBy = Cy.Actor }, byCy, new ApproveApproval(Id(), inner), new WriteMemo(Id(), "c", "memo"));

        var before = await Canon.StateAsync(kernel);
        var plan = CommandPlan.Of(new ApproveApproval(Id(), byAnn));
        var simulated = await kernel.Kernel.SimulateAsync(Ben, plan, Ct);
        var executed = await kernel.Kernel.ExecuteAsync(Ben, plan, Ct);

        Assert.False(executed.Committed, "Ben approved Ann's plan, and it approved her own agent's request in her name.");
        var error = Assert.Single(executed.Errors);
        Assert.Equal((ApprovalErrorCodes.SelfApproval, "four-eyes"), (error.Code, error.Rule));
        Assert.Equal(Canon.Json(executed.Errors), Canon.Json(simulated.Errors));
        Assert.Equal(before, await Canon.StateAsync(kernel));

        // The same plan of a third person runs whole: only who asked made the difference.
        var control = await kernel.ApproveAsync(Ben, byCy);
        Assert.True(control.Committed && control.Succeeded, Canon.Json(control.Errors));
        Assert.Equal(ApprovalStatus.Approved, (await kernel.ApprovalAsync(inner)).Status);
        Assert.Equal(1, (await kernel.EventsOfAsync<ManualPosted>()).Count + (await kernel.EventsOfAsync<Paid>()).Count);
    }

    private static async Task<Guid> AskAsync(InMemoryUnderTest kernel, CommandContext who, Command command)
    {
        var asked = await kernel.Kernel.ExecuteAsync(who, CommandPlan.Of(command), Ct);
        return asked.Policy?.ApprovalId ?? throw new Xunit.Sdk.XunitException(Canon.Json(asked.Errors));
    }

    private static void Seed(InMemoryUnderTest kernel, ApprovalRequested template, Guid id, params Command[] commands) =>
        kernel.Inner.Seed(Approvals.Stream(Ctx.Company, id), template with
        {
            ApprovalId = id,
            PlanId = Id(),
            Steps = [.. commands.Select(c => new ProposedStep(ContractNameAttribute.Of(c.GetType())!, System.Text.Json.JsonElement.Parse(KernelJson.Canonical((object)c))))],
        });
}
