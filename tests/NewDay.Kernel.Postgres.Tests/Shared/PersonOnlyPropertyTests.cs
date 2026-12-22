using CsCheck;
using NewDay.Kernel.Testing;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PersonOnlyTestModule;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Issue #813 as properties, on both kernels, for random submitters (person, agent with and without a person it acts
/// for, plugin, system), sign-in times (none, now, 20 minutes ago, 2 hours ago), commands (declared with a code, declared
/// with the kernel's default, ordinary), routes (submitted, or a follow-up at depth 1 or 2) and an optional ordinary step
/// before it. The expected outcome is computed here from the orchestrator's definition alone: a declared command runs only
/// as a submitted step of a person whose sign-in time is known. Invariants: simulate decides exactly as commit; a refused
/// plan writes nothing; replaying the log rebuilds the same state.
/// </summary>
public abstract class PersonOnlyProperties(IKernelFactory factory, PolicyClock clock, long iterations)
{
    /// <summary>One attempt: who (0–4), sign-in (0 none, 1 now, 2 20 min ago, 3 2 h ago), what (0 file, 1 default, 2 ordinary), depth (0 submitted), a preceding ordinary step.</summary>
    private sealed record Attempt(int Who, int SignIn, int What, int Depth, bool Preceding);

    private static readonly Gen<Attempt> GenAttempt =
        Gen.Select(Gen.Int[0, 4], Gen.Int[0, 3], Gen.Int[0, 2], Gen.Int[0, 2], Gen.Bool)
            .Select(t => new Attempt(t.Item1, t.Item2, t.Item3, t.Item4, t.Item5));

    private static CommandContext Context(Attempt a)
    {
        DateTimeOffset? signedIn = a.SignIn switch
        {
            0 => null,
            1 => At,
            2 => At.AddMinutes(-20),
            _ => At.AddHours(-2),
        };
        var context = a.Who switch
        {
            0 => TestContexts.Default,
            1 => TestContexts.AgentForUser with { OnBehalfOf = null },
            2 => TestContexts.AgentForUser,
            3 => Ctx with { Actor = new Actor("plugin-1", ActorKind.Plugin), OnBehalfOf = null },
            _ => Ctx with { Actor = new Actor("system", ActorKind.System), OnBehalfOf = null, Provenance = null },
        };
        return context with { SignedInAt = signedIn };
    }

    private static string Then(Attempt a) => a.What switch
    {
        0 => Follow.File,
        1 => Follow.Default,
        _ => Follow.Ordinary,
    };

    private static Command Make(Attempt a, string key) => a.Depth > 0
        ? new TriggerThing(Id(), key, a.Depth, Then(a))
        : a.What switch
        {
            0 => new FileThing(Id(), key),
            1 => new DefaultThing(Id(), key),
            _ => new OrdinaryThing(Id(), key),
        };

    /// <summary>The oracle: null when the plan commits, else the one error's code and (for a submitted step) rule.</summary>
    private static (string Code, string? Rule)? Expected(Attempt a)
    {
        if (a.What == 2)
        {
            return null;
        }

        if (a.Depth > 0)
        {
            return (KernelErrorCodes.PersonOnlyInFollowUp, null);
        }

        if (a.Who == 0 && a.SignIn != 0)
        {
            return null;
        }

        return a.What == 0 ? (PersonRequired, PersonRule) : (KernelErrorCodes.SignedInPersonRequired, RequiresSignedInPersonAttribute.DefaultRule);
    }

    [Fact]
    public Task Only_a_submitted_step_of_a_person_signed_in_now_runs_a_declared_command_and_simulate_decides_as_commit() =>
        GenAttempt.Array[1, 6].SampleAsync(
            async attempts =>
            {
                // [INVARIANT] Simulate equals commit; a refused plan writes nothing; replay equals state.
                clock.Now = At;
                await using var kernel = await factory.StartAsync(new PersonOnlyTestModule());
                for (var i = 0; i < attempts.Length; i++)
                {
                    var a = attempts[i];
                    var key = "k" + i;
                    var commands = a.Preceding ? new[] { new OrdinaryThing(Id(), key + "-pre"), Make(a, key) } : new[] { Make(a, key) };
                    var context = Context(a);
                    var plan = CommandPlan.Of(commands);
                    var what = $"attempt {i}: {a} as {context.Actor.Kind} signed in {context.SignedInAt?.ToString("O") ?? "never"}";
                    var before = await Canon.StateAsync(kernel);

                    var simulated = await kernel.Kernel.SimulateAsync(context, plan, Ct);
                    Assert.True(before == await Canon.StateAsync(kernel), $"{what}: the simulation wrote something.");
                    var executed = await kernel.Kernel.ExecuteAsync(context, plan, Ct);

                    Assert.True(Canon.Steps(executed) == Canon.Steps(simulated), $"{what}: simulate {Canon.Steps(simulated)}, execute {Canon.Steps(executed)}");
                    var expected = Expected(a);
                    if (expected is null)
                    {
                        Assert.True(executed.Committed && executed.Succeeded, $"{what}: expected a commit, got {Canon.Json(executed.Errors)}");
                        var target = a.Depth > 0 ? FollowUpKey(key) : key;
                        Assert.True(await kernel.StateAsync<PersonOnlyThingDone>(Thing(target)) is not null, $"{what}: {target} was not written.");
                    }
                    else
                    {
                        Assert.False(executed.Committed, $"{what}: expected {expected.Value.Code}, but it committed.");
                        var error = Assert.Single(executed.Errors);
                        Assert.True(error.Code == expected.Value.Code, $"{what}: expected {expected.Value.Code}, got {Canon.Json(executed.Errors)}");
                        Assert.True(expected.Value.Rule is null || error.Rule == expected.Value.Rule, $"{what}: expected rule {expected.Value.Rule}, got {error.Rule}");
                        Assert.True(before == await Canon.StateAsync(kernel), $"{what}: the refused plan wrote something.");
                    }
                }

                Assert.Equal(Canon.Streams(await kernel.StreamsAsync()), Canon.Streams(await kernel.ReplayAsync()));
            },
            iter: iterations,
            threads: 1);
}

public sealed class InMemoryPersonOnlyProperties() : PersonOnlyProperties(Build(out var clock), clock, 100)
{
    private static InMemoryKernelFactory Build(out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new InMemoryKernelFactory(clock);
    }
}

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresPersonOnlyProperties(PostgresServer server) : PersonOnlyProperties(Build(server, out var clock), clock, 6)
{
    private static PostgresKernelFactory Build(PostgresServer server, out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new PostgresKernelFactory(server, new PostgresKernelOptions { Time = clock });
    }
}
