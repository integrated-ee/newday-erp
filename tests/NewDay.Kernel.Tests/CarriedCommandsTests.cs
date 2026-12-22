using System.Text.Json;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;

namespace NewDay.Kernel.Tests;

/// <summary>
/// Spec docs/specs/slice-2/identity.md, I61: <see cref="CarriedCommands"/> names every command an approval or a schedule carries, one
/// step of it, or a command itself, and says so when it cannot tell.
/// </summary>
public sealed class CarriedCommandsTests
{
    private static readonly Recurrence Mornings = new("0 6 * * *", "Europe/Berlin");

    private static readonly JsonElement NoArguments = JsonElement.Parse("{}");

    /// <summary>The commands that save a schedule's steps, as a caller sends them, with these steps.</summary>
    public static TheoryData<string> ScheduleCommands() => ["schedule.create", "schedule.update"];

    [Fact]
    public void I61_an_approval_carries_its_steps_and_its_follow_ups()
    {
        // [SCENARIO] I61
        Assert.Equal(["toy.deposit", "toy.open-account", "toy.set-fee"], Names(Approval([Step("toy.deposit"), Step("toy.open-account")], [Step("toy.set-fee")])));
        Assert.Equal(["toy.deposit"], Names(Approval([Step("toy.deposit"), Step("toy.deposit")], [])));
        Assert.Equal(["toy.deposit"], Names(Approval([Step("toy.deposit")], followUps: null)));
        Assert.Empty(Names(Approval([], [])));
    }

    [Fact]
    public void I61_a_schedule_carries_its_steps_as_its_state_and_as_its_view()
    {
        // [SCENARIO] I61
        ScheduledStep[] steps = [new("toy.deposit", NoArguments), new("toy.set-fee", NoArguments)];

        Assert.Equal(["toy.deposit", "toy.set-fee"], Names(new ScheduleState("s", "S", steps, Mornings, true, TestContexts.Default.Actor, null)));
        Assert.Equal(["toy.deposit", "toy.set-fee"], Names(View(new ScheduleStepView("toy.deposit", "{}"), new ScheduleStepView("toy.set-fee", "{}"))));
    }

    [Theory]
    [MemberData(nameof(ScheduleCommands))]
    public void I61_a_held_schedule_command_carries_the_steps_of_the_schedule_it_saves(string command)
    {
        // [SCENARIO] I61: as a step of the plan and as a follow-up, stored as the kernel stores a command.
        var held = ScheduleStep(command, [new("toy.deposit", NoArguments), new("toy.set-fee", NoArguments)]);

        Assert.Equal([command, "toy.deposit", "toy.open-account", "toy.set-fee"], Names(Approval([Step("toy.open-account"), held], [])));
        Assert.Equal([command, "toy.deposit", "toy.open-account", "toy.set-fee"], Names(Approval([Step("toy.open-account")], [held])));
    }

    [Fact]
    public void I61_one_step_and_a_command_count_themselves()
    {
        // [SCENARIO] I61: a step or a follow-up that is shown by itself, and the command of a plan as it ran.
        ScheduledStep[] steps = [new("toy.deposit", NoArguments)];

        Assert.Equal(["toy.deposit"], Names(Step("toy.deposit")));
        Assert.Equal(["schedule.create", "toy.deposit"], Names(ScheduleStep("schedule.create", steps)));
        Assert.Equal(["toy.note"], Names(new ToyNote(Guid.NewGuid(), "A note")));
        Assert.Equal(["quality.create-inspection"], Names(new PartnerCommand(Guid.NewGuid(), "quality.create-inspection", NoArguments)));
        Assert.Equal(["schedule.create", "toy.deposit"], Names(new CreateSchedule(Guid.NewGuid(), "s", "S", steps, Mornings)));
        Assert.Equal(["schedule.update", "toy.deposit"], Names(new UpdateSchedule(Guid.NewGuid(), "s", "S", steps, Mornings)));
    }

    [Fact]
    public void I61_what_asks_for_an_approval_carries_its_commands_and_what_decides_one_carries_none()
    {
        // [SCENARIO] I61: the kernel's own request and its event hold them as the approval does; a decision only names the approval.
        var asked = Approval([Step("toy.deposit")], [Step("toy.set-fee")]);
        var actor = TestContexts.Default.Actor;

        Assert.Equal(
            ["approval.request", "toy.deposit", "toy.set-fee"],
            Names(new RequestApproval(Guid.NewGuid(), asked.ApprovalId, asked.PlanId, asked.Steps, actor, null, null, null, asked.Decision, FollowUps: asked.FollowUps)));
        Assert.Equal(
            ["toy.deposit", "toy.set-fee"],
            Names(new ApprovalRequested(asked.ApprovalId, asked.PlanId, asked.Steps, actor, null, null, null, asked.Decision, FollowUps: asked.FollowUps)));
        Assert.Equal(["approval.approve"], Names(new ApproveApproval(Guid.NewGuid(), asked.ApprovalId)));
        Assert.Empty(Names(new ApprovalApproved(asked.ApprovalId, actor)));
        Assert.Empty(Names(new ApprovalRejected(asked.ApprovalId, actor, RejectionReason.Other, "Not now")));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[null]")]
    [InlineData("""[{"arguments":{}}]""")]
    [InlineData("""[{"command":null,"arguments":{}}]""")]
    [InlineData("""[{"command":"toy.deposit","arguments":{},"since":2027}]""")]
    [InlineData("\"toy.deposit\"")]
    public void I61_a_stored_schedule_command_that_does_not_read_is_not_taken_for_one_that_carries_nothing(string steps)
    {
        // [SCENARIO] I61: whoever asks refuses then. The same command with steps that read is the control.
        foreach (var command in new[] { "schedule.create", "schedule.update" })
        {
            Assert.Equal([command, "toy.deposit"], Names(Approval([Stored(command, """[{"command":"toy.deposit","arguments":{}}]""")], [])));
            Assert.Null(CarriedCommands.Of(Approval([Step("toy.deposit"), Stored(command, steps)], [])));
            Assert.Null(CarriedCommands.Of(Approval([Step("toy.deposit")], [Stored(command, steps)])));
        }
    }

    [Fact]
    public void I61_what_carries_commands_in_a_way_nobody_knows_cannot_be_told()
    {
        // [SCENARIO] I61: another type, a missing step list, a step without a command, a command without a name.
        Assert.Null(CarriedCommands.Of(new { Steps = new[] { "toy.deposit" } }));
        Assert.Null(CarriedCommands.Of(Approval(null!, [])));
        Assert.Null(CarriedCommands.Of(Approval([null!], [])));
        Assert.Null(CarriedCommands.Of(Approval([Step("toy.deposit")], [new ProposedStep(null!, NoArguments)])));
        Assert.Null(CarriedCommands.Of(Approval([new ProposedStep("schedule.create", default)], [])));
        Assert.Null(CarriedCommands.Of(Approval([new ProposedStep("schedule.create", JsonElement.Parse("null"))], [])));
        Assert.Null(CarriedCommands.Of(View(new ScheduleStepView("schedule.create", "{}"))));
        Assert.Null(CarriedCommands.Of(new ProposedStep(null!, NoArguments)));
        Assert.Null(CarriedCommands.Of(Stored("schedule.update", "null")));
        Assert.Null(CarriedCommands.Of(new CreateSchedule(Guid.NewGuid(), "s", "S", null!, Mornings)));
        Assert.Null(CarriedCommands.Of(new Nameless(Guid.NewGuid())));
        Assert.Throws<ArgumentNullException>(() => CarriedCommands.Of(null!));
    }

    [Fact]
    public void I61_approvals_and_schedules_carry_commands_and_runs_do_not()
    {
        // [SCENARIO] I61
        Assert.True(CarriedCommands.AreIn(Approvals.Category));
        Assert.True(CarriedCommands.AreIn(Schedules.Category));
        Assert.False(CarriedCommands.AreIn(Schedules.RunCategory));
        Assert.False(CarriedCommands.AreIn("toy.account"));
    }

    /// <summary>A command nobody gave a contract name.</summary>
    private sealed record Nameless(Guid CommandId) : Command(CommandId);

    private static IReadOnlyList<string> Names(object shown) =>
        [.. (CarriedCommands.Of(shown) ?? throw new Xunit.Sdk.XunitException("What it carries must be known.")).Order(StringComparer.Ordinal)];

    private static ProposedStep Step(string command) => new(command, NoArguments);

    /// <summary>A stored schedule command that reads, but for the JSON of its steps.</summary>
    private static ProposedStep Stored(string command, string steps) => new(command, JsonElement.Parse(
        """{"commandId":"00000000-0000-4000-8000-000000000001","code":"s","name":"S","steps":STEPS,"recurrence":{"cron":"0 6 * * *"}}""".Replace("STEPS", steps, StringComparison.Ordinal)));

    private static ProposedStep ScheduleStep(string command, IReadOnlyList<ScheduledStep> steps)
    {
        Command held = command == "schedule.create"
            ? new CreateSchedule(Guid.NewGuid(), "s", "S", steps, Mornings)
            : new UpdateSchedule(Guid.NewGuid(), "s", "S", steps, Mornings);
        return new ProposedStep(command, JsonSerializer.SerializeToElement(held, held.GetType(), KernelJson.Options));
    }

    private static ScheduleView View(params ScheduleStepView[] steps) =>
        new("s", "S", steps, "0 6 * * *", "Europe/Berlin", true, "p", null, null, null, null);

    private static ApprovalState Approval(IReadOnlyList<ProposedStep> steps, IReadOnlyList<ProposedStep>? followUps) => new(
        Guid.NewGuid(), Guid.NewGuid(), steps, TestContexts.Default.Actor, null, null, null,
        new PolicyDecision(AutonomyLevel.ApprovalRequired, null, null, false, null, null),
        ApprovalStatus.Pending, null, null, null, FollowUps: followUps);
}
