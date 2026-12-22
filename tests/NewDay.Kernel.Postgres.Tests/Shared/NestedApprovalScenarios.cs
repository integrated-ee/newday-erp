using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/slice-4/policy-engine.md decision 16, PE80–PE91 (#921): an approval whose plan itself approves another
/// approval, on both kernels. The person who approves now answers for everything that will run: four-eyes, the recent
/// sign-in and the person-only commands are decided for them at every level, an inner approval that cannot be approved
/// refuses the whole plan, and simulate answers as execute does. Their scopes and roles are the gateway's part
/// (<c>NestedApprovalSurfaceTests</c> in Contracts.Tests).
/// </summary>
public abstract class NestedApprovalScenarios(IKernelFactory factory, PolicyClock clock)
{
    private static readonly CommandContext Dora = Ann with { Actor = new Actor("dora", ActorKind.Person) };

    /// <summary>Everything the tests wrap or propose waits for approval, whoever asks; the memo is what makes a wrapper wait.</summary>
    private async Task<IKernelUnderTest> StartAsync()
    {
        clock.Now = At;
        var kernel = await factory.StartAsync(new PayTestModule(), new MemoTestModule(), new PersonOnlyTestModule());
        await kernel.GivenAsync(ReceiptSeries());
        await kernel.SetPolicyAsync(
            [.. from kind in new[] { ActorKind.Person, ActorKind.Agent }
                from command in new[] { "pay-test.pay", "pay-test.sensitive", "memo-test.write", "person-only-test.file", "schedule.create" }
                select Rule($"{kind}-{command}".ToLowerInvariant().Replace('.', '-'), kind, command, AutonomyLevel.ApprovalRequired)]);
        return kernel;
    }

    private static WriteMemo Memo(string key) => new(Id(), key, "memo " + key);

    private static async Task<Guid> AskAsync(IKernelUnderTest kernel, CommandContext who, params Command[] commands)
    {
        var asked = await kernel.Kernel.ExecuteAsync(who, new CommandPlan(Id(), commands), Ct);
        Assert.False(asked.Committed);
        return asked.Policy?.ApprovalId ?? throw new Xunit.Sdk.XunitException($"Given: {who.Actor.Id}'s plan must wait for approval, got {Canon.Json(asked.Errors)}.");
    }

    /// <summary>A plan by <paramref name="who"/> that approves <paramref name="inner"/> and writes a memo, waiting for approval itself.</summary>
    private static Task<Guid> WrapAsync(IKernelUnderTest kernel, CommandContext who, Guid inner, string memo) =>
        AskAsync(kernel, who, new ApproveApproval(Id(), inner), Memo(memo));

    private static Task<ExecutionResult> ApproveAsync(IKernelUnderTest kernel, CommandContext who, Guid approval) =>
        kernel.Kernel.ExecuteAsync(who, CommandPlan.Of(new ApproveApproval(Id(), approval)), Ct);

    private static async Task<ApprovalStatus> StatusAsync(IKernelUnderTest kernel, Guid approval) =>
        (await kernel.StateAsync<ApprovalState>(Approvals.Stream(Ctx.Company, approval)))?.Status ?? throw new Xunit.Sdk.XunitException("No such approval.");

    /// <summary>Approving is refused with one error in simulate and execute alike, and nothing at all is written.</summary>
    private static async Task<TypedError> RefusedAsync(IKernelUnderTest kernel, CommandContext who, Guid approval)
    {
        var before = await Canon.StateAsync(kernel);
        var plan = CommandPlan.Of(new ApproveApproval(Id(), approval));

        var simulated = await kernel.Kernel.SimulateAsync(who, plan, Ct);
        var executed = await kernel.Kernel.ExecuteAsync(who, plan, Ct);

        Assert.False(executed.Committed);
        Assert.False(simulated.Succeeded);
        var error = Assert.Single(executed.Errors);
        Assert.Equal(Canon.Json(executed.Errors), Canon.Json(simulated.Errors));
        Assert.Equal(before, await Canon.StateAsync(kernel));
        Assert.Equal(ApprovalStatus.Pending, await StatusAsync(kernel, approval));
        return error;
    }

    private static void IsSelfApproval(TypedError error) =>
        Assert.Equal((ApprovalErrorCodes.SelfApproval, "four-eyes", "approvalId"), (error.Code, error.Rule, error.Field));

    [Fact]
    public async Task PE80_an_approval_inside_an_approval_runs_with_it_once_and_the_audit_names_everyone()
    {
        // [SCENARIO] PE80, [INVARIANT] PE-P2: Bot (for Ann) asks to pay; Ben's plan approves that and writes a memo; Cy approves Ben's plan.
        await using var kernel = await StartAsync();
        var pay = PayA(10m);
        var inner = await AskAsync(kernel, Bot, pay);
        var approveInner = new ApproveApproval(Id(), inner);
        var memo = Memo("m");
        var outer = await AskAsync(kernel, Ben, approveInner, memo);
        Assert.Equal(ApprovalStatus.Pending, await StatusAsync(kernel, inner));
        var approveOuter = CommandPlan.Of(new ApproveApproval(Id(), outer));

        var simulated = await kernel.Kernel.SimulateAsync(Cy, approveOuter, Ct);
        var executed = await kernel.Kernel.ExecuteAsync(Cy, approveOuter, Ct);

        Assert.True(executed.Committed && executed.Succeeded, Canon.Json(executed.Errors));
        Assert.Equal(
            Canon.Json(new Event[] { new ApprovalApproved(outer, CyActor), new ApprovalApproved(inner, BenActor), new Paid("A", 10m, "R-1", null), new MemoWritten("m", memo.Text) }),
            Canon.Json(executed.Events.Select(e => e.Event).ToArray()));
        Assert.Equal(Canon.Json(executed.Events.Select(e => e.Event).ToArray()), Canon.Json(simulated.Events.Select(e => e.Event).ToArray()));
        Assert.Equal((ApprovalStatus.Approved, ApprovalStatus.Approved), (await StatusAsync(kernel, outer), await StatusAsync(kernel, inner)));

        // Ben's approval of the payment is his (the event says so); the audit names Cy, who approved now, on everything that ran.
        var paid = Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [pay.CommandId], Ct));
        Assert.Equal((BotActor, (Actor?)AnnActor, (Actor?)CyActor), (paid.Actor, paid.OnBehalfOf, Assert.Single(paid.PolicyDecisions).Approver));
        var approved = Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [approveInner.CommandId], Ct));
        Assert.Equal((BenActor, (Actor?)CyActor), (approved.Actor, Assert.Single(approved.PolicyDecisions).Approver));

        // Neither can run again.
        Assert.Equal(ApprovalErrorCodes.NotPending, Assert.Single((await ApproveAsync(kernel, Dora, inner)).Errors).Code);
        Assert.Equal(ApprovalErrorCodes.NotPending, Assert.Single((await ApproveAsync(kernel, Dora, outer)).Errors).Code);
        Assert.Single(await kernel.EventsOfAsync<Paid>());
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 3)]
    [InlineData(true, 3)]
    public async Task PE81_nobody_approves_through_a_wrapper_what_they_or_their_agent_asked_for(bool byAgent, int wrappers)
    {
        // [SCENARIO] PE81: Ann, or Bot for Ann, asks to pay; others wrap it; Ann, who asked for none of the wrappers, approves the
        // outermost. She would be approving her own payment.
        await using var kernel = await StartAsync();
        var inner = await AskAsync(kernel, byAgent ? Bot : Ann, PayA(10m));
        var outer = inner;
        for (var i = 1; i <= wrappers; i++)
        {
            // Each wrapper is another person: nobody may wrap a plan around their own (PE82).
            outer = await WrapAsync(kernel, Ann with { Actor = new Actor("wrapper-" + i, ActorKind.Person) }, outer, "m" + i);
        }

        IsSelfApproval(await RefusedAsync(kernel, Ann, outer));

        // Control: a person who asked for nothing in it can.
        var approved = await ApproveAsync(kernel, Dora, outer);
        Assert.True(approved.Committed, Canon.Json(approved.Errors));
        Assert.Single(await kernel.EventsOfAsync<Paid>());
    }

    [Fact]
    public async Task PE82_nobody_approves_a_wrapper_around_their_own_wrapper()
    {
        // [SCENARIO] PE82: Ben asked for the middle level only; he may approve neither it nor what contains it.
        await using var kernel = await StartAsync();
        var inner = await AskAsync(kernel, Bot, PayA(10m));
        var middle = await WrapAsync(kernel, Ben, inner, "m1");
        var outer = await WrapAsync(kernel, Cy, middle, "m2");

        IsSelfApproval(await RefusedAsync(kernel, Ben, middle));
        IsSelfApproval(await RefusedAsync(kernel, Ben, outer));

        Assert.True((await ApproveAsync(kernel, Dora, outer)).Committed);
    }

    [Fact]
    public async Task PE82_nobody_wraps_a_plan_around_their_own_wrapper()
    {
        // [SCENARIO] PE82, asked for instead of approved: Ben wraps, Cy wraps Ben's plan, and Ben's plan around Cy's would approve his own.
        await using var kernel = await StartAsync();
        var inner = await AskAsync(kernel, Bot, PayA(10m));
        var first = await WrapAsync(kernel, Ben, inner, "m1");
        var second = await WrapAsync(kernel, Cy, first, "m2");
        var before = await Canon.StateAsync(kernel);
        var plan = new CommandPlan(Id(), [new ApproveApproval(Id(), second), Memo("m3")]);

        var simulated = await kernel.Kernel.SimulateAsync(Ben, plan, Ct);
        var asked = await kernel.Kernel.ExecuteAsync(Ben, plan, Ct);

        Assert.False(asked.Committed);
        IsSelfApproval(Assert.Single(asked.Errors));
        Assert.Equal(Canon.Json(asked.Errors), Canon.Json(simulated.Errors));
        Assert.Null(asked.Policy?.ApprovalId);
        Assert.Equal(before, await Canon.StateAsync(kernel));

        // Control: Dora's plan around Cy's waits as usual.
        _ = await WrapAsync(kernel, Dora, second, "m4");
    }

    [Fact]
    public async Task PE83_a_second_inner_approval_is_checked_as_the_first()
    {
        // [SCENARIO] PE83: Ann's own request is the second of the two the plan approves.
        await using var kernel = await StartAsync();
        var first = await AskAsync(kernel, Bot2, PayA(1m));
        var second = await AskAsync(kernel, Ann, PayA(2m, "B"));
        var outer = await AskAsync(kernel, Cy, new ApproveApproval(Id(), first), new ApproveApproval(Id(), second), Memo("m"));

        IsSelfApproval(await RefusedAsync(kernel, Ann, outer));
        Assert.Equal((ApprovalStatus.Pending, ApprovalStatus.Pending), (await StatusAsync(kernel, first), await StatusAsync(kernel, second)));
        Assert.True((await ApproveAsync(kernel, Dora, outer)).Committed);
    }

    [Fact]
    public async Task PE84_a_step_up_command_in_an_inner_approval_needs_the_recent_sign_in_of_the_person_approving_now()
    {
        // [SCENARIO] PE84 (PE46 through a wrapper)
        await using var kernel = await StartAsync();
        var inner = await AskAsync(kernel, Bot, new DoSensitiveThing(Id(), "s"));
        var outer = await WrapAsync(kernel, Ben, inner, "m");

        var error = await RefusedAsync(kernel, Cy with { SignedInAt = At.AddMinutes(-20) }, outer);

        Assert.Equal(KernelErrorCodes.RecentSignInRequired, error.Code);
        var fresh = await ApproveAsync(kernel, Cy, outer);
        Assert.True(fresh.Committed, Canon.Json(fresh.Errors));
        Assert.NotNull(await kernel.StateAsync<SensitiveDone>(PayTestModule.Sensitive("s")));
    }

    [Theory]
    [InlineData("rejected")]
    [InlineData("approved")]
    public async Task PE85_an_inner_approval_answered_meanwhile_refuses_the_whole_plan(string answer)
    {
        // [SCENARIO] PE85
        await using var kernel = await StartAsync();
        var inner = await AskAsync(kernel, Bot, PayA(10m));
        var outer = await WrapAsync(kernel, Ben, inner, "m");
        var decided = answer == "approved"
            ? await ApproveAsync(kernel, Cy, inner)
            : await kernel.Kernel.ExecuteAsync(Cy, CommandPlan.Of(new RejectApproval(Id(), inner, RejectionReason.Incorrect)), Ct);
        Assert.True(decided.Committed, Canon.Json(decided.Errors));

        var error = await RefusedAsync(kernel, Dora, outer);

        Assert.Equal((ApprovalErrorCodes.NotPending, "approvalId", answer), (error.Code, error.Field, error.Args?["status"]));
        Assert.Equal(answer == "approved" ? 1 : 0, (await kernel.EventsOfAsync<Paid>()).Count);
        Assert.Empty(await kernel.EventsOfAsync<MemoWritten>());
    }

    [Fact]
    public async Task PE86_a_plan_that_approves_a_missing_approval_or_one_twice_is_refused_when_asked_for()
    {
        // [SCENARIO] PE86: so neither a missing inner approval nor a cycle (an approval cannot exist before it is asked for) is
        // ever stored through the kernel. The plan id is the caller's, so a plan can name its own approval's id in advance.
        await using var kernel = await StartAsync();
        var inner = await AskAsync(kernel, Bot, PayA(10m));
        var planId = Id();
        CommandPlan[] plans =
        [
            new CommandPlan(Id(), [new ApproveApproval(Id(), Id()), Memo("a")]),
            new CommandPlan(planId, [new ApproveApproval(Id(), Approvals.Id(Ctx.Tenant, Ctx.Company, planId)), Memo("b")]),
            new CommandPlan(Id(), [new ApproveApproval(Id(), inner), new ApproveApproval(Id(), inner), Memo("c")]),
        ];
        string[] codes = [ApprovalErrorCodes.NotFound, ApprovalErrorCodes.NotFound, ApprovalErrorCodes.NotPending];

        foreach (var (plan, code) in plans.Zip(codes))
        {
            var asked = await kernel.Kernel.ExecuteAsync(Ben, plan, Ct);

            Assert.False(asked.Committed);
            Assert.Equal((code, "approvalId"), (Assert.Single(asked.Errors).Code, asked.Errors[0].Field));
            Assert.Null(asked.Policy?.ApprovalId);
        }

        Assert.Single(await kernel.EventsOfAsync<ApprovalRequested>());
    }

    [Fact]
    public async Task PE87_the_inner_commands_run_within_the_scopes_of_everyone_who_agreed()
    {
        // [SCENARIO] PE87 (PE62 through wrappers): a schedule keeps only what the tokens of the asker, of both wrappers and of the
        // person approving now all allow.
        await using var kernel = await StartAsync();
        var arguments = System.Text.Json.JsonElement.Parse("""{"account":"A","amount":10}""");
        var create = new CreateSchedule(Id(), "nightly-pay", "Nightly pay", [new ScheduledStep("pay-test.pay", arguments)], new Recurrence("0 17 * * 1-5", "Europe/Berlin"));
        var inner = await AskAsync(kernel, Bot with { Scopes = ["schedule.write", "a", "b", "c", "e"] }, create);
        var outer = await WrapAsync(kernel, Ben with { Scopes = ["schedule.write", "a", "b", "d", "e"] }, inner, "m");
        outer = await WrapAsync(kernel, Dora with { Scopes = ["schedule.write", "a", "b", "c", "d"] }, outer, "n");

        var approved = await ApproveAsync(kernel, Cy with { Scopes = ["schedule.write", "a", "c", "d", "e"] }, outer);

        Assert.True(approved.Committed, Canon.Json(approved.Errors));
        Assert.Equal(["a", "schedule.write"], (await kernel.StateAsync<ScheduleState>(Schedules.Record(Ctx.Company, "nightly-pay")))!.Scopes!);
    }

    // --- Commands only a person signed in now may run (#813, #859), through a nested approval ------------------------------------------

    [Theory]
    [InlineData("agent")]
    [InlineData("agent-with-sign-in-time")]
    [InlineData("plugin")]
    [InlineData("system")]
    public async Task PE88_nobody_but_a_person_wraps_an_approval(string who)
    {
        // [SCENARIO] PE88: the plan is decided when it is asked for, so an agent's wrapper is refused then and never waits for a
        // person who might approve it without looking inside.
        await using var kernel = await StartAsync();
        var inner = await AskAsync(kernel, Ann, new FileThing(Id(), "f"));
        var context = who switch { "agent" => Bot2, "agent-with-sign-in-time" => Bot2 with { SignedInAt = At }, "plugin" => Plug, _ => Sys };
        var plan = new CommandPlan(Id(), [new ApproveApproval(Id(), inner), Memo("m")]);

        var simulated = await kernel.Kernel.SimulateAsync(context, plan, Ct);
        var executed = await kernel.Kernel.ExecuteAsync(context, plan, Ct);

        Assert.False(executed.Committed);
        Assert.Equal((ApprovalErrorCodes.PersonRequired, "person-required"), (Assert.Single(executed.Errors).Code, executed.Errors[0].Rule));
        Assert.Equal(Canon.Json(executed.Errors), Canon.Json(simulated.Errors));
        Assert.Null(executed.Policy?.ApprovalId);
        Assert.Equal(ApprovalStatus.Pending, await StatusAsync(kernel, inner));
        Assert.Single(await kernel.EventsOfAsync<ApprovalRequested>());
        Assert.Null(await kernel.StateAsync<PersonOnlyThingDone>(PersonOnlyTestModule.Thing("f")));
    }

    [Fact]
    public async Task PE89_a_person_only_command_in_an_inner_approval_needs_everyone_signed_in()
    {
        // [SCENARIO] PE89: asked for by Ann, wrapped by Ben, approved by Cy, each a person signed in. Without a known sign-in time
        // Ben cannot even ask, and Cy is refused with the command's own code.
        await using var kernel = await StartAsync();
        var inner = await AskAsync(kernel, Ann, new FileThing(Id(), "f"));
        var unsigned = await kernel.Kernel.ExecuteAsync(Ben with { SignedInAt = null }, new CommandPlan(Id(), [new ApproveApproval(Id(), inner), Memo("x")]), Ct);
        Assert.Equal(PersonOnlyTestModule.PersonRequired, Assert.Single(unsigned.Errors).Code);
        Assert.Null(unsigned.Policy?.ApprovalId);
        var outer = await WrapAsync(kernel, Ben, inner, "m");

        var error = await RefusedAsync(kernel, Cy with { SignedInAt = null }, outer);

        Assert.Equal((PersonOnlyTestModule.PersonRequired, PersonOnlyTestModule.PersonRule), (error.Code, error.Rule));
        Assert.Null(await kernel.StateAsync<PersonOnlyThingDone>(PersonOnlyTestModule.Thing("f")));

        var approved = await ApproveAsync(kernel, Cy, outer);
        Assert.True(approved.Committed, Canon.Json(approved.Errors));
        Assert.NotNull(await kernel.StateAsync<PersonOnlyThingDone>(PersonOnlyTestModule.Thing("f")));
    }
}

public sealed class InMemoryNestedApprovalScenarios() : NestedApprovalScenarios(Build(out var clock), clock)
{
    private static InMemoryKernelFactory Build(out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new InMemoryKernelFactory(clock);
    }
}

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresNestedApprovalScenarios(PostgresServer server) : NestedApprovalScenarios(Build(server, out var clock), clock)
{
    private static PostgresKernelFactory Build(PostgresServer server, out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new PostgresKernelFactory(server, new PostgresKernelOptions { Time = clock });
    }
}

/// <summary>
/// PE90, PE91: nested approvals the kernel never stores itself (PE86) but a damaged or older log could hold, on the in-memory
/// kernel, the only one that can seed an event as stored: a cycle, a missing inner approval, and an inner approval from before
/// the flag "asked for by a signed-in person".
/// </summary>
public sealed class InMemorySeededNestedApprovalTests
{
    private static async Task<(InMemoryUnderTest Kernel, ApprovalRequested Template)> StartAsync(Command command, string contract)
    {
        var kernel = (InMemoryUnderTest)await new InMemoryKernelFactory(new PolicyClock()).StartAsync(new PayTestModule(), new MemoTestModule(), new PersonOnlyTestModule());
        await kernel.GivenAsync(ReceiptSeries());
        await kernel.SetPolicyAsync(Rule("wait", ActorKind.Person, contract, AutonomyLevel.ApprovalRequired));
        var asked = await kernel.Kernel.ExecuteAsync(Ann, CommandPlan.Of(command), Ct);
        Assert.NotNull(asked.Policy?.ApprovalId);
        return (kernel, (ApprovalRequested)Assert.Single(await kernel.EventsOfAsync<ApprovalRequested>()).Event);
    }

    private static void Seed(InMemoryUnderTest kernel, ApprovalRequested template, Guid id, params Command[] commands) =>
        kernel.Inner.Seed(Approvals.Stream(Ctx.Company, id), template with
        {
            ApprovalId = id,
            PlanId = Id(),
            Steps = [.. commands.Select(c => new ProposedStep(ContractNameAttribute.Of(c.GetType())!, System.Text.Json.JsonElement.Parse(KernelJson.Canonical((object)c))))],
        });

    private static async Task RefusedAsync(InMemoryUnderTest kernel, Guid approval, string code, string? rule = null)
    {
        var before = await Canon.StateAsync(kernel);
        var plan = CommandPlan.Of(new ApproveApproval(Id(), approval));

        var simulated = await kernel.Kernel.SimulateAsync(Cy, plan, Ct);
        var executed = await kernel.Kernel.ExecuteAsync(Cy, plan, Ct);

        Assert.False(executed.Committed);
        var error = Assert.Single(executed.Errors);
        Assert.Equal(code, error.Code);
        Assert.True(rule is null || error.Rule == rule, error.Rule);
        Assert.Equal(Canon.Json(executed.Errors), Canon.Json(simulated.Errors));
        Assert.Equal(before, await Canon.StateAsync(kernel));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task PE90_a_cycle_is_a_typed_refusal(int length)
    {
        // [SCENARIO] PE90: approval 1 approves 2, ..., the last approves 1 again; length 1 approves itself.
        var (kernel, template) = await StartAsync(PayA(1m), "pay-test.pay");
        await using var _ = kernel;
        var ids = Enumerable.Range(0, length).Select(_ => Id()).ToArray();
        for (var i = 0; i < length; i++)
        {
            var asker = new Actor("asker-" + i, ActorKind.Person);
            Seed(kernel, template with { RequestedBy = asker, OnBehalfOf = null }, ids[i], new ApproveApproval(Id(), ids[(i + 1) % length]), PayA(5m + i));
        }

        // A kernel that followed the cycle for ever fails here instead of hanging the run.
        await Task.Run(() => RefusedAsync(kernel, ids[0], ApprovalErrorCodes.NotPending), Ct).WaitAsync(TimeSpan.FromSeconds(60), Ct);
    }

    [Fact]
    public async Task PE90_a_missing_inner_approval_is_a_typed_refusal()
    {
        // [SCENARIO] PE90
        var (kernel, template) = await StartAsync(PayA(1m), "pay-test.pay");
        await using var _ = kernel;
        var outer = Id();
        Seed(kernel, template, outer, PayA(5m), new ApproveApproval(Id(), Id()));

        await RefusedAsync(kernel, outer, ApprovalErrorCodes.NotFound);
    }

    [Fact]
    public async Task PE91_an_inner_approval_not_asked_for_by_a_signed_in_person_never_runs_a_person_only_command()
    {
        // [SCENARIO] PE91: the wrapper, asked for by a signed-in person, does not lend its flag to what it approves.
        var (kernel, template) = await StartAsync(new FileThing(Id(), "own"), "person-only-test.file");
        await using var _ = kernel;
        foreach (bool? flag in new bool?[] { null, false })
        {
            var (inner, outer) = (Id(), Id());
            Seed(kernel, template with { RequestedBySignedInPerson = flag, RequestedBy = BotActor, OnBehalfOf = AnnActor }, inner, new FileThing(Id(), "f"));
            Seed(kernel, template with { RequestedBy = BenActor, OnBehalfOf = null }, outer, new ApproveApproval(Id(), inner), new WriteMemo(Id(), "m", "x"));

            await RefusedAsync(kernel, outer, PersonOnlyTestModule.PersonRequired, PersonOnlyTestModule.PersonRule);
        }
    }
}
