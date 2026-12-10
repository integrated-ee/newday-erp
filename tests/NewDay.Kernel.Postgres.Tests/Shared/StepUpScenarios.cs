using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>A step-up command of the test module: marked <see cref="RequiresRecentSignInAttribute"/>.</summary>
[ContractName("step-up-test.sensitive")]
[RequiresRecentSignIn]
public sealed record DoSensitive(Guid CommandId, string Key) : Command(CommandId);

/// <summary>An ordinary command of the test module.</summary>
[ContractName("step-up-test.ordinary")]
public sealed record DoOrdinary(Guid CommandId, string Key) : Command(CommandId);

/// <summary>An ordinary command whose event a sync reactor answers with <see cref="DoSensitive"/> (spec bank B93).</summary>
[ContractName("step-up-test.trigger")]
public sealed record TriggerSensitive(Guid CommandId, string Key) : Command(CommandId);

[ContractName("step-up-test.done")]
public sealed record Done(string Key, string What) : Event;

/// <summary>
/// The step-up test module: each command appends one <see cref="Done"/> to <c>step-up-test.thing/{key}</c>; the handler
/// accepts every actor, so a refusal can only come from the kernel's step-up check.
/// </summary>
public sealed class StepUpModule : IModule, ISyncReactor<Done>
{
    public const string Category = "step-up-test.thing";

    public string Name => "step-up-test";

    public static StreamId Thing(string key) => StreamId.For(Category, key);

    public void Register(IModuleBuilder builder) => builder
        .Event<Done>()
        .Projection<Done>(Category, (_, e) => e as Done)
        .Handle<DoSensitive>((c, _) => Decision.Emit(Thing(c.Key), new Done(c.Key, "sensitive")))
        .Handle<DoOrdinary>((c, _) => Decision.Emit(Thing(c.Key), new Done(c.Key, "ordinary")))
        .Handle<TriggerSensitive>((c, _) => Decision.Emit(Thing(c.Key), new Done(c.Key, "trigger")))
        .React(this);

    public IEnumerable<Command> React(Done @event, IReadContext reads) =>
        @event.What == "trigger"
            ? [new DoSensitive(DerivedIds.For(reads.Context.Tenant, "step-up-test", @event.Key), @event.Key + "-follow-up")]
            : [];
}

/// <summary>A clock fixed at <see cref="StepUpScenarios.At"/> that a test can move.</summary>
public sealed class StepUpClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = StepUpScenarios.At;

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>
/// Spec docs/specs/slice-3/bank.md open question 8, B60, B92, B93 (step-up), on both kernels: a person may run a command
/// marked <see cref="RequiresRecentSignInAttribute"/> only within 15 minutes of signing in by the kernel's clock; a
/// non-person is left to the command's own rules; simulation shows the same refusal; a retry of a committed command is
/// a duplicate whatever the time; and such a command never runs as a sync reactor's follow-up.
/// </summary>
public abstract class StepUpScenarios(IKernelFactory factory, StepUpClock clock)
{
    public static readonly DateTimeOffset At = new(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);

    private static Guid Id() => Guid.NewGuid();

    private static CommandContext Person(TimeSpan? signedInAgo) =>
        Ctx with { Actor = new Actor("test-user", ActorKind.Person), SignedInAt = signedInAgo is { } ago ? At - ago : null };

    private static async Task<(ExecutionResult Simulated, ExecutionResult Executed)> RunAsync(IKernelUnderTest kernel, CommandContext context, Command command)
    {
        var simulated = await kernel.Kernel.SimulateAsync(context, CommandPlan.Of(command), Ct);
        var executed = await kernel.ExecuteAsync(context, command);
        return (simulated, executed);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(60)]
    [InlineData(15 * 60)]
    public async Task A_person_signed_in_within_15_minutes_runs_a_step_up_command(int secondsAgo)
    {
        clock.Now = At;
        await using var kernel = await factory.StartAsync(new StepUpModule());

        var (simulated, executed) = await RunAsync(kernel, Person(TimeSpan.FromSeconds(secondsAgo)), new DoSensitive(Id(), "a"));

        Assert.True(simulated.Succeeded, Canon.Json(simulated.Errors));
        Assert.True(executed.Committed, Canon.Json(executed.Errors));
        Assert.NotNull(await kernel.StateAsync<Done>(StepUpModule.Thing("a")));
    }

    [Theory]
    [InlineData(15 * 60 + 1)]
    [InlineData(3600)]
    public async Task A_person_signed_in_longer_ago_is_refused_by_simulate_and_execute_and_nothing_is_written(int secondsAgo)
    {
        // [SCENARIO] B60, B92
        clock.Now = At;
        await using var kernel = await factory.StartAsync(new StepUpModule());
        var before = await Canon.StateAsync(kernel);

        var (simulated, executed) = await RunAsync(kernel, Person(TimeSpan.FromSeconds(secondsAgo)), new DoSensitive(Id(), "a"));

        Assert.False(executed.Committed);
        var error = Assert.Single(executed.Errors);
        Assert.Equal((KernelErrorCodes.RecentSignInRequired, "recent-sign-in"), (error.Code, error.Rule));
        Assert.Equal(Canon.Json(executed.Errors), Canon.Json(simulated.Errors));
        Assert.Equal(before, await Canon.StateAsync(kernel));
    }

    [Fact]
    public async Task A_person_without_a_known_sign_in_time_is_refused()
    {
        clock.Now = At;
        await using var kernel = await factory.StartAsync(new StepUpModule());

        var executed = await kernel.ExecuteAsync(Person(null), new DoSensitive(Id(), "a"));

        Assert.Contains(executed.Errors, e => e.Code == KernelErrorCodes.RecentSignInRequired);
    }

    [Fact]
    public async Task The_kernels_clock_decides_not_the_callers()
    {
        // Signed in at 10:00; at 10:10 it runs, at 10:16 the same sign-in is refused.
        clock.Now = At;
        await using var kernel = await factory.StartAsync(new StepUpModule());
        var person = Person(TimeSpan.Zero);

        clock.Now = At.AddMinutes(10);
        Assert.True((await kernel.ExecuteAsync(person, new DoSensitive(Id(), "a"))).Committed);
        clock.Now = At.AddMinutes(16);
        Assert.Contains((await kernel.ExecuteAsync(person, new DoSensitive(Id(), "b"))).Errors, e => e.Code == KernelErrorCodes.RecentSignInRequired);
    }

    [Fact]
    public async Task Ordinary_commands_are_never_checked()
    {
        clock.Now = At;
        await using var kernel = await factory.StartAsync(new StepUpModule());

        Assert.True((await kernel.ExecuteAsync(Person(null), new DoOrdinary(Id(), "a"))).Committed);
    }

    [Theory]
    [InlineData(ActorKind.Agent)]
    [InlineData(ActorKind.Plugin)]
    [InlineData(ActorKind.System)]
    public async Task Non_persons_are_left_to_the_commands_own_rules(ActorKind kind)
    {
        // Open question 8: the kernel checks persons only, so e.g. vendor.bank-account-change-needs-person stays the
        // error an agent gets; this test module's handler accepts everyone.
        clock.Now = At;
        await using var kernel = await factory.StartAsync(new StepUpModule());

        var result = await kernel.ExecuteAsync(Ctx with { Actor = new Actor("x", kind), SignedInAt = null }, new DoSensitive(Id(), "a"));

        Assert.True(result.Committed, Canon.Json(result.Errors));
    }

    [Fact]
    public async Task A_step_up_step_refuses_its_whole_plan()
    {
        clock.Now = At;
        await using var kernel = await factory.StartAsync(new StepUpModule());
        var before = await Canon.StateAsync(kernel);

        var result = await kernel.ExecuteAsync(Person(TimeSpan.FromMinutes(20)), new DoOrdinary(Id(), "a"), new DoSensitive(Id(), "b"));

        Assert.False(result.Committed);
        Assert.Equal(before, await Canon.StateAsync(kernel));
    }

    [Fact]
    public async Task A_retry_of_a_committed_step_up_command_is_a_duplicate_after_the_window()
    {
        // [INVARIANT] A retry is not a new decision.
        clock.Now = At;
        await using var kernel = await factory.StartAsync(new StepUpModule());
        var command = new DoSensitive(Id(), "a");
        var person = Person(TimeSpan.Zero);
        Assert.True((await kernel.ExecuteAsync(person, command)).Committed);

        clock.Now = At.AddHours(1);
        var retry = await kernel.ExecuteAsync(person, command);

        Assert.True(retry.Duplicate && retry.Committed, Canon.Json(retry.Errors));
    }

    [Fact]
    public async Task A_step_up_command_never_runs_as_a_sync_reactors_follow_up()
    {
        // [SCENARIO] B93 (#223 review item 1): the person signed in a moment ago, but did not ask for the follow-up.
        clock.Now = At;
        await using var kernel = await factory.StartAsync(new StepUpModule());
        var before = await Canon.StateAsync(kernel);

        var result = await kernel.ExecuteAsync(Person(TimeSpan.Zero), new TriggerSensitive(Id(), "a"));

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == KernelErrorCodes.StepUpInFollowUp);
        Assert.Equal(before, await Canon.StateAsync(kernel));
    }
}

public sealed class InMemoryStepUpScenarios() : StepUpScenarios(Build(out var clock), clock)
{
    private static InMemoryKernelFactory Build(out StepUpClock clock)
    {
        clock = new StepUpClock();
        return new InMemoryKernelFactory(clock);
    }
}

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresStepUpScenarios(PostgresServer server) : StepUpScenarios(Build(server, out var clock), clock)
{
    private static PostgresKernelFactory Build(PostgresServer server, out StepUpClock clock)
    {
        clock = new StepUpClock();
        return new PostgresKernelFactory(server, new PostgresKernelOptions { Time = clock });
    }
}
