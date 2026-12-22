using NewDay.Kernel.Testing;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PersonOnlyTestModule;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Issue #813, the orchestrator's scenarios (comment on #813, logged on #194), on both kernels: a command declared
/// <see cref="RequiresSignedInPersonAttribute"/> runs only for a person signed in now (<c>Actor.Kind == Person</c>,
/// <c>SignedInAt</c> known, the step not a follow-up). Any other step is refused with the command's own code and rule (the
/// kernel's <c>kernel.signed-in-person-required</c> when it names none), a follow-up at any depth with
/// <c>kernel.person-only-in-follow-up</c>; in simulate as in execute, after the step-up check and before the reason checks
/// and the hooks; nothing of the plan is written. A retry of a committed command returns the stored result. Approvals: an
/// agent (or anyone not signed in now) asking is refused at ask time and nothing is stored; a signed-in person's request
/// is stored with the flag "asked for by a signed-in person" and runs when a second signed-in person approves it.
/// Times are fixed: the clock is <see cref="PolicyKit.At"/>.
/// </summary>
public abstract class PersonOnlyCommandScenarios(IKernelFactory factory, PolicyClock clock)
{
    private static CommandContext SignedIn(TimeSpan ago) => TestContexts.SignedIn(At - ago);

    /// <summary>The contexts of every route that is not a person signed in now, by name (theory data must be text).</summary>
    private static CommandContext NotSignedInPerson(string who) => who switch
    {
        "person-without-sign-in" => TestContexts.Default,
        "agent" => TestContexts.AgentForUser with { OnBehalfOf = null },
        "agent-for-person" => TestContexts.AgentForUser,
        "agent-with-sign-in-time" => TestContexts.AgentForUser with { SignedInAt = At },
        "plugin" => Ctx with { Actor = new Actor("plugin-1", ActorKind.Plugin), OnBehalfOf = null },
        "plugin-with-sign-in-time" => Ctx with { Actor = new Actor("plugin-1", ActorKind.Plugin), OnBehalfOf = null, SignedInAt = At },
        "system" => Ctx with { Actor = new Actor("system", ActorKind.System), OnBehalfOf = null, Provenance = null },
        "system-with-sign-in-time" => Ctx with { Actor = new Actor("system", ActorKind.System), OnBehalfOf = null, Provenance = null, SignedInAt = At },
        _ => throw new ArgumentOutOfRangeException(nameof(who), who, "Unknown route."),
    };

    private async Task<IKernelUnderTest> StartAsync()
    {
        clock.Now = At;
        return await factory.StartAsync(new PersonOnlyTestModule());
    }

    private static async Task<(ExecutionResult Simulated, ExecutionResult Executed)> RunAsync(IKernelUnderTest kernel, CommandContext context, params Command[] commands)
    {
        var plan = CommandPlan.Of(commands);
        var simulated = await kernel.Kernel.SimulateAsync(context, plan, Ct);
        var executed = await kernel.Kernel.ExecuteAsync(context, plan, Ct);
        return (simulated, executed);
    }

    /// <summary>
    /// Simulates and executes <paramref name="commands"/> as one plan and asserts both refuse it with exactly one error of
    /// <paramref name="code"/> (and <paramref name="rule"/>, when given), the same errors in both, and that nothing was
    /// written: no event, entry, number, stream or audit record.
    /// </summary>
    private static async Task<TypedError> AssertRefusedAsync(IKernelUnderTest kernel, CommandContext context, string code, string? rule, params Command[] commands)
    {
        var before = await Canon.StateAsync(kernel);

        var (simulated, executed) = await RunAsync(kernel, context, commands);

        Assert.False(simulated.Succeeded, "Simulate refuses too (it is not a warning): " + Canon.Json(simulated.Warnings));
        Assert.False(executed.Committed);
        var error = Assert.Single(executed.Errors);
        Assert.Equal(code, error.Code);
        if (rule is not null)
        {
            Assert.Equal(rule, error.Rule);
        }

        // The kernel's refusals carry no args and suggest nothing: signing in is not a command.
        Assert.Empty(error.Args ?? new Dictionary<string, string>());
        Assert.Null(error.Suggestion);
        Assert.Equal(Canon.Json(executed.Errors), Canon.Json(simulated.Errors));
        Assert.Equal(before, await Canon.StateAsync(kernel));
        Assert.Empty(await kernel.History.FindAuditAsync(Ctx.Tenant, [.. commands.Select(c => c.CommandId)], Ct));
        return error;
    }

    // --- The positive case -----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0)]
    [InlineData(20)]
    [InlineData(120)]
    public async Task A_person_signed_in_runs_a_declared_command_in_simulate_and_execute(int minutesAgo)
    {
        // [SCENARIO] "A person signed in now": a known sign-in time is enough. There is no 15-minute window (that is
        // step-up's, a different rule), so a sign-in 20 minutes or 2 hours ago runs too.
        await using var kernel = await StartAsync();
        var context = SignedIn(TimeSpan.FromMinutes(minutesAgo));
        var before = await Canon.StateAsync(kernel);

        var simulated = await kernel.Kernel.SimulateAsync(context, CommandPlan.Of(new FileThing(Id(), "s")), Ct);
        Assert.True(simulated.Succeeded, Canon.Json(simulated.Errors));
        Assert.Equal(Canon.Json(new PersonOnlyThingDone("s", Follow.File, 0, "")), Canon.Json(Assert.Single(simulated.Events).Event));
        Assert.Equal(before, await Canon.StateAsync(kernel));

        var executed = await kernel.Kernel.ExecuteAsync(context, CommandPlan.Of(new FileThing(Id(), "e")), Ct);
        Assert.True(executed.Committed && executed.Succeeded, Canon.Json(executed.Errors));
        Assert.Equal(new PersonOnlyThingDone("e", Follow.File, 0, ""), await kernel.StateAsync<PersonOnlyThingDone>(Thing("e")));
    }

    [Fact]
    public async Task A_person_signed_in_runs_a_command_declared_with_the_kernels_default()
    {
        await using var kernel = await StartAsync();

        var (simulated, executed) = await RunAsync(kernel, SignedIn(TimeSpan.FromMinutes(1)), new DefaultThing(Id(), "d"));

        Assert.True(simulated.Succeeded, Canon.Json(simulated.Errors));
        Assert.True(executed.Committed, Canon.Json(executed.Errors));
        Assert.Equal(new PersonOnlyThingDone("d", Follow.Default, 0, ""), await kernel.StateAsync<PersonOnlyThingDone>(Thing("d")));
    }

    [Fact]
    public async Task A_signed_in_persons_plan_with_an_ordinary_and_a_declared_step_commits_both()
    {
        await using var kernel = await StartAsync();

        var (_, executed) = await RunAsync(kernel, SignedIn(TimeSpan.Zero), new OrdinaryThing(Id(), "o"), new FileThing(Id(), "f"));

        Assert.True(executed.Committed, Canon.Json(executed.Errors));
        Assert.NotNull(await kernel.StateAsync<PersonOnlyThingDone>(Thing("o")));
        Assert.NotNull(await kernel.StateAsync<PersonOnlyThingDone>(Thing("f")));
    }

    // --- Every other route is refused with the command's own code --------------------------------------------------------

    [Theory]
    [InlineData("person-without-sign-in")]
    [InlineData("agent")]
    [InlineData("agent-for-person")]
    [InlineData("agent-with-sign-in-time")]
    [InlineData("plugin")]
    [InlineData("plugin-with-sign-in-time")]
    [InlineData("system")]
    [InlineData("system-with-sign-in-time")]
    public async Task Whoever_is_not_a_person_signed_in_now_is_refused_with_the_commands_own_code(string who)
    {
        // [SCENARIO] Routes agent (also on behalf of a person), plugin, system, and a person whose sign-in time is not
        // known. A sign-in time on a non-person changes nothing: the actor must be a person.
        await using var kernel = await StartAsync();

        await AssertRefusedAsync(kernel, NotSignedInPerson(who), PersonRequired, PersonRule, new FileThing(Id(), "x"));
    }

    [Theory]
    [InlineData("person-without-sign-in")]
    [InlineData("agent-for-person")]
    [InlineData("plugin")]
    [InlineData("system")]
    public async Task A_command_declared_without_a_code_is_refused_with_the_kernels_default(string who)
    {
        // [SCENARIO] "kernel default kernel.signed-in-person-required".
        await using var kernel = await StartAsync();

        await AssertRefusedAsync(
            kernel, NotSignedInPerson(who), KernelErrorCodes.SignedInPersonRequired, RequiresSignedInPersonAttribute.DefaultRule, new DefaultThing(Id(), "x"));
    }

    [Fact]
    public async Task A_refused_declared_step_refuses_its_whole_plan()
    {
        // The ordinary first step is not written either: a plan commits together or not at all.
        await using var kernel = await StartAsync();

        await AssertRefusedAsync(kernel, TestContexts.AgentForUser, PersonRequired, PersonRule, new OrdinaryThing(Id(), "o"), new FileThing(Id(), "f"));

        Assert.Null(await kernel.StateAsync<PersonOnlyThingDone>(Thing("o")));
    }

    [Theory]
    [InlineData("person-without-sign-in")]
    [InlineData("agent-for-person")]
    [InlineData("plugin")]
    [InlineData("system")]
    public async Task Commands_that_are_not_declared_are_never_checked(string who)
    {
        await using var kernel = await StartAsync();

        var (simulated, executed) = await RunAsync(kernel, NotSignedInPerson(who), new OrdinaryThing(Id(), "o"));

        Assert.True(simulated.Succeeded, Canon.Json(simulated.Errors));
        Assert.True(executed.Committed, Canon.Json(executed.Errors));
    }

    // --- Where the check sits: after step-up, before the reason checks and the hooks ---------------------------------------

    [Fact]
    public async Task The_check_runs_before_the_steps_hooks()
    {
        // The handler of person-only-test.refused refuses every call; an agent never reaches it.
        await using var kernel = await StartAsync();

        await AssertRefusedAsync(kernel, TestContexts.AgentForUser, PersonRequired, PersonRule, new RefusedThing(Id(), "r"));

        // Control: a signed-in person passes the check and the handler answers.
        var reached = await kernel.Kernel.ExecuteAsync(SignedIn(TimeSpan.Zero), CommandPlan.Of(new RefusedThing(Id(), "r")), Ct);
        Assert.Equal(HandlerRefused, Assert.Single(reached.Errors).Code);
    }

    [Theory]
    [InlineData(null, KernelErrorCodes.RecentSignInRequired)]
    [InlineData(20, KernelErrorCodes.RecentSignInRequired)]
    public async Task The_check_runs_after_step_up_so_a_person_gets_the_step_up_refusal(int? minutesAgo, string code)
    {
        // [SCENARIO] Order "after step-up": year-end.hard-close is both; a person without a recent sign-in is told to sign
        // in again, not that only a person may do it.
        await using var kernel = await StartAsync();
        var context = minutesAgo is { } ago ? SignedIn(TimeSpan.FromMinutes(ago)) : TestContexts.Default;

        await AssertRefusedAsync(kernel, context, code, "recent-sign-in", new FinalThing(Id(), "h"));
    }

    [Fact]
    public async Task A_step_up_and_declared_command_refuses_an_agent_with_its_own_code_and_runs_for_a_recent_person()
    {
        // Step-up leaves non-persons to the command's rules; the person-only check is that rule.
        await using var kernel = await StartAsync();

        await AssertRefusedAsync(kernel, TestContexts.AgentForUser with { SignedInAt = At }, PersonRequired, PersonRule, new FinalThing(Id(), "h"));

        var executed = await kernel.Kernel.ExecuteAsync(SignedIn(TimeSpan.FromMinutes(1)), CommandPlan.Of(new FinalThing(Id(), "h")), Ct);
        Assert.True(executed.Committed, Canon.Json(executed.Errors));
    }

    [Fact]
    public async Task The_check_runs_before_the_reason_check()
    {
        // [SCENARIO] Order "before reason checks": a person without a sign-in time and without a reason is told that only a
        // signed-in person may do it, not to give a reason.
        await using var kernel = await StartAsync();

        await AssertRefusedAsync(kernel, TestContexts.WithoutReason(), PersonRequired, PersonRule, new ReasonedThing(Id(), "r"));

        // Control: the reason check is there, after the person-only check, for a signed-in person without a reason.
        var executed = await kernel.Kernel.ExecuteAsync(TestContexts.WithoutReason(SignedIn(TimeSpan.Zero)), CommandPlan.Of(new ReasonedThing(Id(), "r")), Ct);
        Assert.Equal(KernelErrorCodes.ReasonRequired, Assert.Single(executed.Errors).Code);
    }

    // --- Follow-ups ------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task A_declared_follow_up_at_any_depth_refuses_a_signed_in_persons_whole_plan(int depth)
    {
        // [SCENARIO] Reactor follow-up inside a person's plan: the person signed in a moment ago, but did not ask for the
        // follow-up. The whole plan is refused and nothing of it is written.
        await using var kernel = await StartAsync();

        await AssertRefusedAsync(kernel, SignedIn(TimeSpan.Zero), KernelErrorCodes.PersonOnlyInFollowUp, null, new TriggerThing(Id(), "t", depth, Follow.File));

        Assert.Null(await kernel.StateAsync<PersonOnlyThingDone>(Thing("t")));
    }

    [Fact]
    public async Task A_follow_up_declared_without_a_code_is_refused_as_a_follow_up_too()
    {
        await using var kernel = await StartAsync();

        await AssertRefusedAsync(kernel, SignedIn(TimeSpan.Zero), KernelErrorCodes.PersonOnlyInFollowUp, null, new TriggerThing(Id(), "t", 1, Follow.Default));
    }

    [Theory]
    [InlineData("agent-for-person")]
    [InlineData("plugin")]
    [InlineData("system")]
    public async Task A_declared_follow_up_is_refused_as_a_follow_up_whoever_submitted_the_plan(string who)
    {
        // "A follow-up at any depth -> kernel.person-only-in-follow-up"; the command's own code is for submitted steps.
        await using var kernel = await StartAsync();

        await AssertRefusedAsync(kernel, NotSignedInPerson(who), KernelErrorCodes.PersonOnlyInFollowUp, null, new TriggerThing(Id(), "t", 2, Follow.File));
    }

    [Fact]
    public async Task An_ordinary_follow_up_of_the_same_trigger_commits()
    {
        // Control: the refusals above are due to the declaration, not to the reactor chain.
        await using var kernel = await StartAsync();

        var (simulated, executed) = await RunAsync(kernel, SignedIn(TimeSpan.Zero), new TriggerThing(Id(), "t", 2, Follow.Ordinary));

        Assert.True(simulated.Succeeded, Canon.Json(simulated.Errors));
        Assert.True(executed.Committed, Canon.Json(executed.Errors));
        Assert.Equal(new PersonOnlyThingDone(FollowUpKey("t"), Follow.Ordinary, 0, ""), await kernel.StateAsync<PersonOnlyThingDone>(Thing(FollowUpKey("t"))));
    }

    [Fact]
    public async Task A_follow_up_that_is_also_step_up_gets_the_step_up_follow_up_refusal()
    {
        // Order "after step-up": step-up's own follow-up refusal comes first.
        await using var kernel = await StartAsync();

        await AssertRefusedAsync(kernel, SignedIn(TimeSpan.Zero), KernelErrorCodes.StepUpInFollowUp, null, new TriggerThing(Id(), "t", 1, Follow.Final));
    }

    // --- Retries ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_retry_of_a_committed_declared_command_returns_the_stored_result_without_a_sign_in_time()
    {
        // [INVARIANT] Idempotent retries: a retry is not a new decision.
        await using var kernel = await StartAsync();
        var command = new FileThing(Id(), "f");
        var first = await kernel.Kernel.ExecuteAsync(SignedIn(TimeSpan.Zero), CommandPlan.Of(command), Ct);
        Assert.True(first.Committed, Canon.Json(first.Errors));

        clock.Now = At.AddHours(3);
        var retry = await kernel.Kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);

        Assert.True(retry.Duplicate && retry.Committed, Canon.Json(retry.Errors));
        Assert.Equal(Canon.Steps(first), Canon.Steps(retry));
        Assert.Single(await kernel.EventsOfAsync<PersonOnlyThingDone>());
    }

    // --- Approvals -------------------------------------------------------------------------------------------------------

    private static Task<ExecutionResult> ApproveAsync(IKernelUnderTest kernel, CommandContext approver, Guid approvalId) =>
        kernel.Kernel.ExecuteAsync(approver, CommandPlan.Of(new ApproveApproval(Id(), approvalId)), Ct);

    [Theory]
    [InlineData(ActorKind.Agent)]
    [InlineData(ActorKind.Person)]
    public async Task A_request_for_approval_by_whoever_is_not_signed_in_now_is_refused_at_ask_time_and_nothing_is_stored(ActorKind kind)
    {
        // [SCENARIO] "An agent asking is refused at ask time (no approval stored)"; so is a person without a sign-in time.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("approve", kind, "person-only-test.file", AutonomyLevel.ApprovalRequired));
        var asker = kind == ActorKind.Agent ? Bot : TestContexts.Default;
        var plan = CommandPlan.Of(new FileThing(Id(), "a"));

        var simulated = await kernel.Kernel.SimulateAsync(asker, plan, Ct);
        var executed = await kernel.Kernel.ExecuteAsync(asker, plan, Ct);

        Assert.False(executed.Committed);
        var error = Assert.Single(executed.Errors);
        Assert.Equal((PersonRequired, PersonRule), (error.Code, error.Rule));
        Assert.Equal(Canon.Json(executed.Errors), Canon.Json(simulated.Errors));
        Assert.Null(executed.Policy?.ApprovalId);
        Assert.Null(simulated.Policy?.ApprovalId);
        Assert.Empty(await kernel.EventsOfAsync<ApprovalRequested>());
        Assert.Null(await kernel.StateAsync<ApprovalState>(Approvals.Stream(Ctx.Company, Approvals.Id(Ctx.Tenant, Ctx.Company, plan.PlanId))));
        Assert.Null(await kernel.StateAsync<PersonOnlyThingDone>(Thing("a")));
    }

    [Fact]
    public async Task A_signed_in_persons_request_runs_when_a_second_signed_in_person_approves_it()
    {
        // [SCENARIO] "A signed-in person asking and a second signed-in person approving runs"; the request is stored with the
        // flag "asked for by a signed-in person".
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("approve", ActorKind.Person, "person-only-test.file", AutonomyLevel.ApprovalRequired));
        var file = new FileThing(Id(), "a");

        var asked = await kernel.Kernel.ExecuteAsync(Ann, CommandPlan.Of(file), Ct);

        Assert.False(asked.Committed);
        var approvalId = asked.Policy?.ApprovalId ?? throw new Xunit.Sdk.XunitException("The request must wait for approval: " + Canon.Json(asked.Errors));
        var requested = (ApprovalRequested)Assert.Single(await kernel.EventsOfAsync<ApprovalRequested>()).Event;
        Assert.True(requested.RequestedBySignedInPerson, "A signed-in person's request carries the flag.");
        Assert.Null(await kernel.StateAsync<PersonOnlyThingDone>(Thing("a")));

        var approved = await ApproveAsync(kernel, Ben, approvalId);

        Assert.True(approved.Committed && approved.Succeeded, Canon.Json(approved.Errors));
        Assert.Contains(approved.Steps, s => s.Command.CommandId == file.CommandId);
        Assert.Equal(new PersonOnlyThingDone("a", Follow.File, 0, ""), await kernel.StateAsync<PersonOnlyThingDone>(Thing("a")));
        Assert.Equal(ApprovalStatus.Approved, (await kernel.StateAsync<ApprovalState>(Approvals.Stream(Ctx.Company, approvalId)))?.Status);
    }

    [Fact]
    public async Task An_approver_without_a_sign_in_time_is_refused_with_the_commands_code_and_the_approval_stays_pending()
    {
        // [SCENARIO] The orchestrator's answer 3 on #813: a signed-in person asks; a person whose sign-in time is not known
        // approves. The declared command the approval runs is refused with its own code, in simulate and execute alike; the
        // approval stays pending and nothing is written. A person signed in can still approve it afterwards.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("approve", ActorKind.Person, "person-only-test.file", AutonomyLevel.ApprovalRequired));
        var asked = await kernel.Kernel.ExecuteAsync(Ann, CommandPlan.Of(new FileThing(Id(), "a")), Ct);
        var approvalId = asked.Policy?.ApprovalId ?? throw new Xunit.Sdk.XunitException("The request must wait for approval: " + Canon.Json(asked.Errors));
        var unsigned = Ben with { SignedInAt = null };
        var approve = CommandPlan.Of(new ApproveApproval(Id(), approvalId));

        var simulated = await kernel.Kernel.SimulateAsync(unsigned, approve, Ct);
        var executed = await kernel.Kernel.ExecuteAsync(unsigned, approve, Ct);

        Assert.False(executed.Committed);
        var error = Assert.Single(executed.Errors);
        Assert.Equal((PersonRequired, PersonRule), (error.Code, error.Rule));
        Assert.Equal(Canon.Json(executed.Errors), Canon.Json(simulated.Errors));
        Assert.Equal(ApprovalStatus.Pending, (await kernel.StateAsync<ApprovalState>(Approvals.Stream(Ctx.Company, approvalId)))?.Status);
        Assert.Empty(await kernel.EventsOfAsync<ApprovalApproved>());
        Assert.Null(await kernel.StateAsync<PersonOnlyThingDone>(Thing("a")));

        var approved = await ApproveAsync(kernel, Ben, approvalId);

        Assert.True(approved.Committed && approved.Succeeded, Canon.Json(approved.Errors));
        Assert.Equal(new PersonOnlyThingDone("a", Follow.File, 0, ""), await kernel.StateAsync<PersonOnlyThingDone>(Thing("a")));
    }

    [Fact]
    public async Task An_agents_request_for_an_ordinary_command_does_not_carry_the_flag()
    {
        // The flag says who asked; an agent never asks as a signed-in person.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("approve", ActorKind.Agent, "person-only-test.ordinary", AutonomyLevel.ApprovalRequired));

        var asked = await kernel.Kernel.ExecuteAsync(Bot with { SignedInAt = At }, CommandPlan.Of(new OrdinaryThing(Id(), "o")), Ct);

        Assert.NotNull(asked.Policy?.ApprovalId);
        var requested = (ApprovalRequested)Assert.Single(await kernel.EventsOfAsync<ApprovalRequested>()).Event;
        Assert.NotEqual(true, requested.RequestedBySignedInPerson);
    }
}

public sealed class InMemoryPersonOnlyCommandScenarios() : PersonOnlyCommandScenarios(Build(out var clock), clock)
{
    private static InMemoryKernelFactory Build(out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new InMemoryKernelFactory(clock);
    }
}

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresPersonOnlyCommandScenarios(PostgresServer server) : PersonOnlyCommandScenarios(Build(server, out var clock), clock)
{
    private static PostgresKernelFactory Build(PostgresServer server, out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new PostgresKernelFactory(server, new PostgresKernelOptions { Time = clock });
    }
}

/// <summary>
/// Issue #813, approvals stored before the flag "asked for by a signed-in person" existed, on the in-memory kernel (the only
/// one that can seed an event as stored before a change): approving one refuses a declared command with the command's code
/// and leaves the approval pending; an ordinary command's old approval still runs.
/// </summary>
public sealed class InMemoryPersonOnlyLegacyApprovalTests
{
    /// <summary>Ann's pending request for <paramref name="command"/>, seeded into a fresh kernel without the flag.</summary>
    private static async Task<(InMemoryUnderTest Kernel, Guid ApprovalId)> LegacyApprovalAsync(Command command, string contract)
    {
        var clock = new PolicyClock();
        var rule = Rule("approve", ActorKind.Person, contract, AutonomyLevel.ApprovalRequired);
        await using var source = await new InMemoryKernelFactory(clock).StartAsync(new PersonOnlyTestModule());
        await source.SetPolicyAsync(rule);
        var asked = await source.Kernel.ExecuteAsync(Ann, CommandPlan.Of(command), Ct);
        var approvalId = asked.Policy?.ApprovalId ?? throw new Xunit.Sdk.XunitException("Given: Ann's request must wait for approval: " + Canon.Json(asked.Errors));
        var requested = (ApprovalRequested)Assert.Single(await source.EventsOfAsync<ApprovalRequested>()).Event;

        var target = (InMemoryUnderTest)await new InMemoryKernelFactory(clock).StartAsync(new PersonOnlyTestModule());
        await target.SetPolicyAsync(rule);
        target.Inner.Seed(Approvals.Stream(Ctx.Company, approvalId), requested with { RequestedBySignedInPerson = null });
        return (target, approvalId);
    }

    [Fact]
    public async Task An_approval_stored_without_the_flag_does_not_run_a_declared_command()
    {
        // [SCENARIO] "A declared command's approval without it (old ones: null) is refused at approval with the command's code."
        var (kernel, approvalId) = await LegacyApprovalAsync(new FileThing(Id(), "old"), "person-only-test.file");
        await using var _ = kernel;
        var approve = CommandPlan.Of(new ApproveApproval(Id(), approvalId));

        var simulated = await kernel.Kernel.SimulateAsync(Ben, approve, Ct);
        var result = await kernel.Kernel.ExecuteAsync(Ben, approve, Ct);

        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal((PersonRequired, PersonRule), (error.Code, error.Rule));
        Assert.Equal(Canon.Json(result.Errors), Canon.Json(simulated.Errors));
        Assert.Equal(ApprovalStatus.Pending, (await kernel.StateAsync<ApprovalState>(Approvals.Stream(Ctx.Company, approvalId)))?.Status);
        Assert.Null(await kernel.StateAsync<PersonOnlyThingDone>(Thing("old")));
        Assert.Empty(await kernel.EventsOfAsync<ApprovalApproved>());
    }

    [Fact]
    public async Task An_approval_stored_without_the_flag_still_runs_an_ordinary_command()
    {
        // Control: the flag only matters for declared commands.
        var (kernel, approvalId) = await LegacyApprovalAsync(new OrdinaryThing(Id(), "old"), "person-only-test.ordinary");
        await using var _ = kernel;

        var result = await kernel.Kernel.ExecuteAsync(Ben, CommandPlan.Of(new ApproveApproval(Id(), approvalId)), Ct);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(new PersonOnlyThingDone("old", Follow.Ordinary, 0, ""), await kernel.StateAsync<PersonOnlyThingDone>(Thing("old")));
    }
}
