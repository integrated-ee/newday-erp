using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel.Testing;
using static NewDay.Kernel.Tests.PersonOnly.PersonOnlyKit;

namespace NewDay.Kernel.Tests.PersonOnly;

/// <summary>
/// Issue #859 (decided on #194; ADR 0063): what holds for a command only a person signed in now may run, whatever the
/// route, proven against the real command of a shipped module. Each of the seven commands of #859 has one sealed class
/// deriving from this one in its module's test project (this file is shared as source, like the toy modules); it names the
/// refusal the command keeps and builds a company in which nothing but the person check stands between the command and a
/// commit. In every scenario simulate must give the same answer as execute, and a refused plan writes nothing at all.
/// A command that also needs a recent sign-in (step-up) gets step-up's refusals for a person and for a follow-up, because
/// that check comes first (ADR 0063, "after the step-up rule"); its own code is then for whoever is not a person.
/// </summary>
public abstract class SignedInPersonOnlyCommandTests
{
    /// <summary>The refusal the command keeps from its module's former check.</summary>
    protected abstract KeptRefusal Kept { get; }

    /// <summary>True when the command is <see cref="RequiresRecentSignInAttribute"/> too.</summary>
    protected virtual bool StepUp => false;

    /// <summary>A company in which the command commits when the world's person, signed in now, sends it.</summary>
    /// <param name="more">Modules the scenarios add to the command's own.</param>
    /// <param name="clock">The kernel's clock, at <see cref="PersonOnlyKit.Now"/>.</param>
    protected abstract PersonOnlyWorld World(IModule[] more, TimeProvider clock);

    /// <summary>
    /// The company of the scenarios in which the command comes through another command (a schedule, a follow-up, an
    /// approval). The same company, except for <c>company.unarchive</c>: an archived company refuses those others.
    /// </summary>
    protected virtual PersonOnlyWorld WorldForOtherCommands(IModule[] more, TimeProvider clock) => World(more, clock);

    /// <summary>What a person whose sign-in time is not known gets.</summary>
    private KeptRefusal WithoutSignIn => StepUp ? new KeptRefusal(KernelErrorCodes.RecentSignInRequired, "recent-sign-in") : Kept;

    /// <summary>What a plan with the command as a sync reactor's follow-up gets, whoever submitted it.</summary>
    private KeptRefusal AsFollowUp => StepUp
        ? new KeptRefusal(KernelErrorCodes.StepUpInFollowUp, "step-up-not-follow-up")
        : new KeptRefusal(KernelErrorCodes.PersonOnlyInFollowUp, RequiresSignedInPersonAttribute.FollowUpRule);

    private PersonOnlyWorld World() => World([], new PersonOnlyClock());

    private PersonOnlyWorld WorldWithSchedules(PersonOnlyClock clock) => WorldForOtherCommands([new SchedulerModule(), new AskingModule()], clock);

    /// <summary>
    /// Asserts that a derived class's command for a record that does not exist is refused to an agent with the kept refusal:
    /// the check comes before the command's own look-ups, so an agent cannot use the command to find out what exists.
    /// </summary>
    protected void AssertAnAgentIsRefusedBeforeAnythingIsLookedUp(Func<Guid, Command> forAnUnknownRecord)
    {
        ArgumentNullException.ThrowIfNull(forAnUnknownRecord);
        var world = World();

        // Control: the record does not exist, and a signed-in person is told so.
        var reached = world.Kernel.Execute(SignedIn(world.Person), CommandPlan.Of(forAnUnknownRecord(Id())));
        Assert.False(reached.Committed);
        Assert.DoesNotContain(reached.Errors, e => e.Code == Kept.Code);

        AssertRefused(world.Kernel, NotAPerson("agent-for-person-with-sign-in-time", world.Person), Kept, forAnUnknownRecord(Id()));
    }

    // --- Sent directly ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(3 * 24 * 60)]
    public void A_person_signed_in_runs_it_however_long_ago_unless_it_is_a_step_up_command(int minutesAgo)
    {
        // [SCENARIO] Allowed for a signed-in person. The declaration has no window: a sign-in three days ago is known. The
        // step-up commands keep their own 15 minutes, no more and no less.
        var world = World();
        var context = SignedIn(world.Person, TimeSpan.FromMinutes(minutesAgo));
        var command = world.Make(Id());
        if (StepUp && minutesAgo > 15)
        {
            AssertRefused(world.Kernel, context, WithoutSignIn, command);
            return;
        }

        AssertCommits(world.Kernel, context, command);

        var audit = Assert.Single(world.Kernel.Audit, a => a.CommandId == command.CommandId);
        Assert.Equal((new Actor(world.Person, ActorKind.Person), null), (audit.Actor, audit.OnBehalfOf));
    }

    [Theory]
    [InlineData("agent")]
    [InlineData("agent-for-person-with-sign-in-time")]
    [InlineData("plugin")]
    [InlineData("plugin-with-sign-in-time")]
    [InlineData("system")]
    public void Whoever_is_not_a_person_gets_the_commands_own_refusal(string who)
    {
        // [SCENARIO] Refused for an agent and a plugin, also with a sign-in time and also for the very person who may do it.
        var world = World();

        AssertRefused(world.Kernel, NotAPerson(who, world.Person), Kept, world.Make(Id()));
    }

    [Fact]
    public void A_person_whose_sign_in_time_is_not_known_is_refused_and_can_send_the_same_command_once_signed_in()
    {
        // [SCENARIO] Refused for a person without a known sign-in time (the hole of #813 the module's check left open). The
        // refusal is not kept under the command's id: signed in, the person sends the very same command and it commits.
        var world = World();
        var command = world.Make(Id());

        AssertRefused(world.Kernel, WithoutSignInTime(world.Person), WithoutSignIn, command);

        AssertCommits(world.Kernel, SignedIn(world.Person), command);
    }

    [Fact]
    public void A_retry_of_the_committed_command_returns_its_stored_result_without_a_sign_in_time()
    {
        // [INVARIANT] Idempotent retries: a retry is not a new decision, so it needs no new sign-in.
        var clock = new PersonOnlyClock();
        var world = World([], clock);
        var command = world.Make(Id());
        var first = Commit(world.Kernel, SignedIn(world.Person), command);
        var before = Snapshot(world.Kernel);

        clock.Now = Now.AddHours(3);
        var retry = world.Kernel.Execute(WithoutSignInTime(world.Person), CommandPlan.Of(command));

        Assert.True(retry.Duplicate && retry.Committed, KernelJson.Canonical(retry.Errors));
        Assert.Equal(Steps(first), Steps(retry));
        Assert.Equal(before, Snapshot(world.Kernel));
    }

    // --- Schedules ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_schedule_with_it_cannot_be_created_even_by_a_signed_in_person()
    {
        // [SCENARIO] Refused for a schedule step: nobody is signed in when a schedule runs.
        var world = WorldWithSchedules(new PersonOnlyClock());

        AssertNotSchedulable(world, new CreateSchedule(Id(), "nightly", "Nightly", [StepOf(world.Make(Id()))], EveryNoon, Reason: "test"), "steps[0].command");

        Assert.Null(world.Kernel.State<ScheduleState>(Schedules.Record(Company, "nightly")));
    }

    [Fact]
    public void A_schedule_cannot_be_changed_to_run_it()
    {
        var world = WorldWithSchedules(new PersonOnlyClock());
        var ordinary = StepOf(new Ask(Id()));
        Commit(world.Kernel, SignedIn(world.Person), new CreateSchedule(Id(), "nightly", "Nightly", [ordinary], EveryNoon, Reason: "test"));

        AssertNotSchedulable(world, new UpdateSchedule(Id(), "nightly", "Nightly", [ordinary, StepOf(world.Make(Id()))], EveryNoon, Reason: "test"), "steps[1].command");
    }

    [Fact]
    public void A_paused_schedule_saved_before_the_change_cannot_be_resumed()
    {
        // Resuming would make it run as the person who resumes it.
        var world = WorldWithSchedules(new PersonOnlyClock());
        world.Kernel.SeedRecord(Schedules.Record(Company, "old"), OldSchedule(world, enabled: false));

        AssertNotSchedulable(world, new ResumeSchedule(Id(), "old"), "steps[0].command");

        Assert.False(world.Kernel.State<ScheduleState>(Schedules.Record(Company, "old"))!.Enabled);
    }

    [Fact]
    public async Task A_schedule_saved_before_the_change_is_refused_when_it_runs_and_the_occurrence_is_recorded_refused()
    {
        // [SCENARIO] An old schedule's step never runs, even when the principal check says its person is signed in; the
        // principal is not asked for the command at all.
        var clock = new PersonOnlyClock();
        var world = WorldWithSchedules(clock);
        var command = NameOf(world.Make(Id()));
        world.Kernel.SeedRecord(Schedules.Record(Company, "old"), OldSchedule(world, enabled: true));
        var events = world.Kernel.Log.Count;
        var principals = new SignedInPrincipals();

        clock.Now = Now.AddHours(2).AddSeconds(30);
        var report = Assert.Single(await RunDueAsync(world.Kernel, principals, clock));

        Assert.Equal((ScheduleRunOutcome.Refused, Now.AddHours(2)), (report.Outcome, report.Occurrence));
        var error = Assert.Single(report.Errors);
        Assert.Equal((ScheduleErrorCodes.CommandNotSchedulable, "steps[0].command", RequiresSignedInPersonAttribute.DefaultRule), (error.Code, error.Field, error.Rule));
        Assert.DoesNotContain(command, principals.Asked);
        Assert.DoesNotContain(world.Kernel.Audit, a => a.CommandName == command); // not every command writes an event
        var recorded = Assert.IsType<ScheduleRunRecorded>(Assert.Single(world.Kernel.Log.Skip(events)).Event);
        Assert.Equal(ScheduleRunOutcome.Refused, recorded.Outcome);
        Assert.Equal((ScheduleErrorCodes.CommandNotSchedulable, RequiresSignedInPersonAttribute.DefaultRule), (Assert.Single(recorded.Errors).Code, Assert.Single(recorded.Errors).Rule));
    }

    private static ScheduleState OldSchedule(PersonOnlyWorld world, bool enabled) =>
        new("old", "Saved before #859", [StepOf(world.Make(Id()))], EveryNoon, enabled, new Actor(world.Person, ActorKind.Person), null, Reason: "test");

    private static void AssertNotSchedulable(PersonOnlyWorld world, Command save, string field)
    {
        var (simulated, executed) = Refuse(world.Kernel, SignedIn(world.Person), save);
        foreach (var errors in new[] { simulated.Errors, executed.Errors })
        {
            var error = Assert.Single(errors);
            Assert.Equal((ScheduleErrorCodes.CommandNotSchedulable, field, RequiresSignedInPersonAttribute.DefaultRule), (error.Code, error.Field, error.Rule));
        }
    }

    // --- Follow-ups --------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("person")]
    [InlineData("agent-for-person-with-sign-in-time")]
    [InlineData("system")]
    public void As_a_sync_reactors_follow_up_it_refuses_the_whole_plan_whoever_submitted_it(string who)
    {
        // [SCENARIO] Refused for a sync reactor's follow-up: the person is signed in, but asked for something else. The
        // command they did ask for is not written either.
        var asking = new AskingModule();
        var world = WorldForOtherCommands([asking], new PersonOnlyClock());
        asking.Answer = world.Make;
        var context = who == "person" ? SignedIn(world.Person) : NotAPerson(who, world.Person);

        AssertRefused(world.Kernel, context, AsFollowUp, new Ask(Id()));

        // Control: without the follow-up the same plan commits.
        asking.Answer = null;
        Commit(world.Kernel, context, new Ask(Id()));
    }

    // --- Approvals ---------------------------------------------------------------------------------------------------------

    /// <summary>A company whose policy asks a second person to approve the command, for persons and agents alike.</summary>
    private PersonOnlyWorld WorldWithApprovals()
    {
        var world = WorldForOtherCommands([], new PersonOnlyClock());
        var command = NameOf(world.Make(Id()));
        Commit(world.Kernel, SignedIn("policy-owner"), new UpdatePolicy(Id(),
        [
            new PolicyRule("persons", ActorKind.Person, command, AutonomyLevel.ApprovalRequired),
            new PolicyRule("agents", ActorKind.Agent, command, AutonomyLevel.ApprovalRequired),
        ]));
        return world;
    }

    /// <summary>The world's person, signed in now, asks; returns the command and the pending approval.</summary>
    private static (Command Command, Guid Approval) AskForApproval(PersonOnlyWorld world)
    {
        var command = world.Make(Id());
        var asked = world.Kernel.Execute(SignedIn(world.Person), CommandPlan.Of(command));
        Assert.False(asked.Committed);
        var approval = asked.Policy?.ApprovalId;
        Assert.True(approval is not null, "Given: the signed-in person's request must wait for approval, but got " + KernelJson.Canonical(asked.Errors));
        Assert.DoesNotContain(world.Kernel.Audit, a => a.CommandId == command.CommandId);
        return (command, approval!.Value);
    }

    private static ApprovalStatus? StatusOf(PersonOnlyWorld world, Guid approval) =>
        world.Kernel.State<ApprovalState>(Approvals.Stream(Company, approval))?.Status;

    [Fact]
    public void A_signed_in_persons_request_runs_when_a_second_signed_in_person_approves_it()
    {
        // [SCENARIO] Allowed through an approval. The command runs as the person who asked, with its own id.
        var world = WorldWithApprovals();
        var (command, approval) = AskForApproval(world);
        var requested = Assert.Single(world.Kernel.Log.Select(e => e.Event).OfType<ApprovalRequested>());
        Assert.True(requested.RequestedBySignedInPerson, "The request says a signed-in person asked.");

        var approved = AssertCommits(world.Kernel, SignedIn("approver"), new ApproveApproval(Id(), approval));

        Assert.Contains(approved.Steps, s => s.Command.CommandId == command.CommandId);
        Assert.Equal(new Actor(world.Person, ActorKind.Person), Assert.Single(world.Kernel.Audit, a => a.CommandId == command.CommandId).Actor);
        Assert.Equal(ApprovalStatus.Approved, StatusOf(world, approval));
    }

    [Fact]
    public void An_approver_whose_sign_in_time_is_not_known_is_refused_and_the_approval_stays_pending()
    {
        // [SCENARIO] Refused for an approval given by a person without a sign-in time; a signed-in person can still approve.
        var world = WorldWithApprovals();
        var (command, approval) = AskForApproval(world);

        AssertRefused(world.Kernel, WithoutSignInTime("approver"), WithoutSignIn, new ApproveApproval(Id(), approval));

        Assert.Equal(ApprovalStatus.Pending, StatusOf(world, approval));
        Commit(world.Kernel, SignedIn("approver"), new ApproveApproval(Id(), approval));
        Assert.Single(world.Kernel.Audit, a => a.CommandId == command.CommandId);
    }

    [Theory]
    [InlineData("agent-for-person-with-sign-in-time")]
    [InlineData("person-without-sign-in-time")]
    public void Whoever_may_not_run_it_may_not_ask_for_its_approval_either(string who)
    {
        // Refused at ask time: no approval is stored that a person could later approve by mistake.
        var world = WorldWithApprovals();
        var agent = who != "person-without-sign-in-time";
        var context = agent ? NotAPerson(who, world.Person) : WithoutSignInTime(world.Person);

        var (simulated, executed) = AssertRefused(world.Kernel, context, agent ? Kept : WithoutSignIn, world.Make(Id()));

        Assert.Null(executed.Policy?.ApprovalId);
        Assert.Null(simulated.Policy?.ApprovalId);
        Assert.DoesNotContain(world.Kernel.Log, e => e.Event is ApprovalRequested);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public void An_approval_stored_before_the_change_runs_it_only_when_a_signed_in_person_had_asked(bool? askedBySignedInPerson)
    {
        // Approvals of these commands can be pending when the change is deployed. Before #813 nobody recorded who asked (null);
        // since then a person without a sign-in time could still ask (false). A signed-in approver does not repair either:
        // reject it, and a signed-in person asks again (ADR 0063).
        var source = WorldWithApprovals();
        var (command, approval) = AskForApproval(source);
        var requested = Assert.Single(source.Kernel.Log.Select(e => e.Event).OfType<ApprovalRequested>());
        var world = WorldWithApprovals();
        world.Kernel.Seed(Approvals.Stream(Company, approval), requested with { RequestedBySignedInPerson = askedBySignedInPerson });

        AssertRefused(world.Kernel, SignedIn("approver"), Kept, new ApproveApproval(Id(), approval));

        Assert.Equal(ApprovalStatus.Pending, StatusOf(world, approval));
        Commit(world.Kernel, SignedIn("approver"), new RejectApproval(Id(), approval, RejectionReason.NotNeeded));
        Assert.DoesNotContain(world.Kernel.Audit, a => a.CommandId == command.CommandId);
        var (again, second) = AskForApproval(world);
        Commit(world.Kernel, SignedIn("approver"), new ApproveApproval(Id(), second));
        Assert.Single(world.Kernel.Audit, a => a.CommandId == again.CommandId);
    }

    // --- The invariant over every caller, sign-in and route ------------------------------------------------------------------

    private static readonly string[] Everybody = ["person", "agent", "agent-for-person-with-sign-in-time", "plugin", "system"];

    private static readonly TimeSpan?[] SignIns =
        [null, TimeSpan.Zero, TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(15) + TimeSpan.FromSeconds(1), TimeSpan.FromHours(5), TimeSpan.FromDays(40)];

    /// <summary>The answer the decision gives, computed here from its text alone; null when the command runs.</summary>
    private KeptRefusal? Expected(bool person, TimeSpan? signedInAgo, bool followUp)
    {
        if (followUp)
        {
            return AsFollowUp;
        }

        if (!person)
        {
            return Kept;
        }

        var signedIn = StepUp ? signedInAgo <= TimeSpan.FromMinutes(15) : signedInAgo is not null;
        return signedIn ? null : WithoutSignIn;
    }

    [Fact]
    public void Only_a_signed_in_persons_own_step_ever_runs_it_simulate_decides_as_commit_and_replay_gives_the_same_state()
    {
        // [INVARIANT] The callers, sign-in ages and routes are few, so all combinations run instead of a random sample. All
        // refusals happen to one kernel, one after another; each commit happens to a replay of it, so the command still runs
        // after everything that was refused before, and simulating or refusing it never changed what a replay rebuilds.
        var asking = new AskingModule();
        var direct = World();
        var other = WorldForOtherCommands([asking], new PersonOnlyClock());
        asking.Answer = other.Make;
        var commits = 0;
        foreach (var who in Everybody)
        {
            foreach (var signedInAgo in SignIns)
            {
                foreach (var followUp in new[] { false, true })
                {
                    var world = followUp ? other : direct;
                    var command = followUp ? new Ask(Id()) : world.Make(Id());
                    var context = (who == "person" ? WithoutSignInTime(world.Person) : NotAPerson(who, world.Person)) with
                    {
                        SignedInAt = signedInAgo is { } ago ? Now - ago : null,
                    };
                    if (Expected(who == "person", signedInAgo, followUp) is { } refusal)
                    {
                        AssertRefused(world.Kernel, context, refusal, command);
                        continue;
                    }

                    commits++;
                    AssertCommits(world.Kernel.Replay(), context, command);
                }
            }
        }

        Assert.Equal(StepUp ? 2 : SignIns.Length - 1, commits);
    }
}

/// <summary>The refusal a command keeps from its module's former check: its code, its rule and, when the old refusal named one, its field.</summary>
/// <param name="Code">The error code.</param>
/// <param name="Rule">The rule.</param>
/// <param name="Field">The field, or null when the refusal names none.</param>
public sealed record KeptRefusal(string Code, string Rule, string? Field = null);

/// <summary>A company in which nothing but the person check stands between a command and its commit.</summary>
/// <param name="Kernel">The kernel.</param>
/// <param name="Make">The command, with the given command id.</param>
/// <param name="Person">The id of the person who may run it (the four-eyes rules of a vendor's bank account leave others out).</param>
public sealed record PersonOnlyWorld(InMemoryKernel Kernel, Func<Guid, Command> Make, string Person);

/// <summary>The kernel's clock of the person-only scenarios, moved by hand.</summary>
public sealed class PersonOnlyClock : TimeProvider
{
    /// <summary>The current instant; <see cref="PersonOnlyKit.Now"/> at first.</summary>
    public DateTimeOffset Now { get; set; } = PersonOnlyKit.Now;

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Callers, plans and assertions of the person-only scenarios (#859).</summary>
public static class PersonOnlyKit
{
    /// <summary>When every scenario happens: Friday 20 Nov 2026, 10:00 UTC.</summary>
    public static DateTimeOffset Now { get; } = new(2026, 11, 20, 10, 0, 0, TimeSpan.Zero);

    /// <summary>12:00 UTC every day: two hours after <see cref="Now"/>.</summary>
    public static Recurrence EveryNoon { get; } = new("0 12 * * *", "UTC");

    /// <summary>The company of the default test context.</summary>
    public static CompanyId Company => TestContexts.Default.Company;

    /// <summary>A new id.</summary>
    public static Guid Id() => Guid.NewGuid();

    /// <summary>A person who signed in <paramref name="ago"/> before <see cref="Now"/> (just now unless given).</summary>
    public static CommandContext SignedIn(string person, TimeSpan ago = default) => WithoutSignInTime(person) with { SignedInAt = Now - ago };

    /// <summary>A person whose sign-in time is not known, as a schedule's run or a token without <c>auth_time</c> gives.</summary>
    public static CommandContext WithoutSignInTime(string person) => TestContexts.Default with { Actor = new Actor(person, ActorKind.Person) };

    /// <summary>A caller that is not a person, by name (theory data must be text); the agent may act for <paramref name="person"/>.</summary>
    public static CommandContext NotAPerson(string who, string person) => who switch
    {
        "agent" => TestContexts.AgentForUser with { OnBehalfOf = null },
        "agent-for-person-with-sign-in-time" => TestContexts.AgentForUser with { OnBehalfOf = new Actor(person, ActorKind.Person), SignedInAt = Now },
        "plugin" => TestContexts.Default with { Actor = new Actor("plugin-1", ActorKind.Plugin) },
        "plugin-with-sign-in-time" => TestContexts.Default with { Actor = new Actor("plugin-1", ActorKind.Plugin), SignedInAt = Now },
        "system" => TestContexts.Default with { Actor = new Actor("system", ActorKind.System), Provenance = null },
        _ => throw new ArgumentOutOfRangeException(nameof(who), who, "Unknown caller."),
    };

    /// <summary>Everything the kernel holds, as text: the same before and after means nothing was written.</summary>
    public static string Snapshot(InMemoryKernel kernel)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        return KernelJson.Canonical(new
        {
            streams = kernel.Streams().Select(s => new { stream = s.Key.ToString(), version = s.Value.Version, state = s.Value.State }).ToArray(),
            numbers = kernel.NumberSeries().OrderBy(n => n.Key, StringComparer.Ordinal).Select(n => $"{n.Key}#{n.Value}").ToArray(),
            events = kernel.Log.Count,
            journal = kernel.Journal.Count,
            records = kernel.RecordVersions.Count,
            audit = kernel.Audit.Count,
        });
    }

    /// <summary>What every step of a result decided, as text, for comparing simulate with execute and a retry with its original.</summary>
    public static string Steps(ExecutionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return KernelJson.Canonical(result.Steps.Select(s => new
        {
            command = s.Command,
            events = s.Events,
            journal = s.JournalEntries,
            numbers = s.Numbers,
            records = s.Records,
            errors = s.Errors,
        }).ToArray());
    }

    /// <summary>Executes a given; it must commit.</summary>
    public static ExecutionResult Commit(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        var result = kernel.Execute(context, CommandPlan.Of(commands));
        Assert.True(result.Committed && result.Succeeded, $"{Names(commands)} by {context?.Actor} must commit, but got {KernelJson.Canonical(result.Errors)}");
        return result;
    }

    /// <summary>Simulates and executes the plan: both accept it, with the same steps, the simulation writes nothing, and a replay rebuilds the state.</summary>
    public static ExecutionResult AssertCommits(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        var plan = CommandPlan.Of(commands);
        var before = Snapshot(kernel);

        var simulated = kernel.Simulate(context, plan);
        Assert.True(simulated.Succeeded, $"Simulating {Names(commands)} by {Describe(context)} must succeed, but got {KernelJson.Canonical(simulated.Errors)}");
        Assert.True(before == Snapshot(kernel), $"Simulating {Names(commands)} wrote something.");
        var executed = kernel.Execute(context, plan);

        Assert.True(executed.Committed && executed.Succeeded, $"{Names(commands)} by {Describe(context)} must commit, but got {KernelJson.Canonical(executed.Errors)}");
        Assert.Equal(Steps(simulated), Steps(executed));
        ReplayAssert.RebuildsIdenticalState(kernel);
        return executed;
    }

    /// <summary>
    /// Simulates and executes the plan: both refuse it with exactly the expected refusal, which carries no arguments and
    /// suggests nothing (signing in is not a command), and nothing at all is written.
    /// </summary>
    public static (ExecutionResult Simulated, ExecutionResult Executed) AssertRefused(InMemoryKernel kernel, CommandContext context, KeptRefusal expected, params Command[] commands)
    {
        var results = Refuse(kernel, context, commands);
        foreach (var result in new[] { results.Simulated, results.Executed })
        {
            var error = Assert.Single(result.Errors);
            Assert.True(
                expected == new KeptRefusal(error.Code, error.Rule ?? "", error.Field),
                $"{Names(commands)} by {Describe(context)}: expected {expected}, but got {KernelJson.Canonical(result.Errors)}");
            Assert.Empty(error.Args ?? new Dictionary<string, string>());
            Assert.Null(error.Suggestion);
        }

        return results;
    }

    /// <summary>Simulates and executes the plan: both refuse it, with the same errors, and nothing at all is written.</summary>
    public static (ExecutionResult Simulated, ExecutionResult Executed) Refuse(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        var plan = CommandPlan.Of(commands);
        var before = Snapshot(kernel);

        var simulated = kernel.Simulate(context, plan);
        Assert.True(before == Snapshot(kernel), $"Simulating {Names(commands)} wrote something.");
        var executed = kernel.Execute(context, plan);

        Assert.False(executed.Committed, $"{Names(commands)} by {Describe(context)} must be refused, but it committed.");
        Assert.False(executed.Succeeded, $"{Names(commands)} by {Describe(context)} must be refused, but it waits for approval {executed.Policy?.ApprovalId}.");
        Assert.False(simulated.Succeeded, $"Simulating {Names(commands)} by {Describe(context)} must be refused as executing it is.");
        Assert.Equal(KernelJson.Canonical(executed.Errors), KernelJson.Canonical(simulated.Errors));
        Assert.True(before == Snapshot(kernel), $"{Names(commands)} by {Describe(context)} was refused but wrote something.");
        return (simulated, executed);
    }

    /// <summary>A command's contract name.</summary>
    public static string NameOf(Command command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return ContractNameAttribute.Of(command.GetType()) ?? throw new InvalidOperationException($"{command.GetType().Name} has no contract name.");
    }

    /// <summary>A command as a schedule's step: its contract name and its members without the command id.</summary>
    public static ScheduledStep StepOf(Command command)
    {
        ArgumentNullException.ThrowIfNull(command);
        var arguments = JsonNode.Parse(KernelJson.Canonical(command))!.AsObject();
        arguments.Remove("commandId");
        return new ScheduledStep(NameOf(command), JsonSerializer.SerializeToElement(arguments));
    }

    /// <summary>Runs the schedules that are due by the clock.</summary>
    public static Task<IReadOnlyList<ScheduleRunReport>> RunDueAsync(InMemoryKernel kernel, ISchedulePrincipals principals, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        return new ScheduleRunner(kernel, kernel.Catalog, kernel, kernel, principals, clock).RunDueAsync(TestContexts.Default.Tenant, TestContext.Current.CancellationToken);
    }

    private static string Names(Command[] commands) => string.Join(" + ", commands.Select(NameOf));

    private static string Describe(CommandContext context) => $"{context.Actor} signed in {context.SignedInAt?.ToString("O") ?? "at an unknown time"}";
}

/// <summary>Allows every principal and says its person signed in just now, whatever command is asked for; records the commands.</summary>
public sealed class SignedInPrincipals : ISchedulePrincipals
{
    private readonly List<string> _asked = [];

    /// <summary>The contract names asked for, in order.</summary>
    public IReadOnlyList<string> Asked => _asked;

    /// <inheritdoc />
    public Task<AccessDecision> AuthorizeAsync(TenantId tenant, CompanyId company, Actor runAs, Actor? onBehalfOf, string contractName, CancellationToken cancellationToken = default)
    {
        _asked.Add(contractName);
        return Task.FromResult(AccessDecision.Allow(new CommandContext(tenant, company, runAs, OnBehalfOf: onBehalfOf, SignedInAt: Now)));
    }
}

/// <summary>An ordinary command anyone may run or schedule.</summary>
[ContractName("person-only-kit.ask")]
public sealed record Ask(Guid CommandId) : Command(CommandId);

/// <summary>Somebody asked.</summary>
[ContractName("person-only-kit.asked")]
public sealed record Asked(Guid CommandId) : Event;

/// <summary>The module of <see cref="Ask"/>, whose sync reactor answers it with <see cref="Answer"/>'s command.</summary>
public sealed class AskingModule : IModule, ISyncReactor<Asked>
{
    private const string Category = "person-only-kit.ask";

    /// <summary>Makes the follow-up with the id derived from the event; null for none.</summary>
    public Func<Guid, Command>? Answer { get; set; }

    /// <inheritdoc />
    public string Name => "person-only-kit";

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder
            .Event<Asked>()
            .Projection<Asked>(Category, (_, e) => e as Asked)
            .Handle<Ask>((c, _) => Decision.Emit(StreamId.For(Category, c.CommandId.ToString("D")), new Asked(c.CommandId)))
            .React(this);
    }

    /// <inheritdoc />
    public IEnumerable<Command> React(Asked @event, IReadContext reads) =>
        Answer is null ? [] : [Answer(DerivedIds.For(reads.Context.Tenant, "person-only-kit", @event.CommandId.ToString("D")))];
}
