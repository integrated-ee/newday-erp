using CsCheck;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Toy.FeatureToys;

namespace NewDay.Kernel.Tests;

/// <summary>
/// Spec docs/specs/slice-4/feature-flags.md, "Invariants": a flagged command never commits for a tenant without its
/// feature, checked against a model of the feature set over random plans; and the kernel's standard properties
/// (simulate equals execute, a refused plan changes nothing, replay, one audit record per committed step).
/// </summary>
public sealed class FeatureFlagPropertyTests
{
    private static readonly string[] Features = [Preview, Beta, RichNotes];

    private static readonly string[] Notes = ["n1", "n2"];

    private static readonly string[] Texts = ["a", "b", "c"];

    private static readonly Gen<Command> Commands = Gen.OneOf<Command>(
        Gen.Select(Gen.Guid, Gen.OneOf(Features), (id, f) => (Command)new EnableFeature(id, f)),
        Gen.Select(Gen.Guid, Gen.OneOf(Features), (id, f) => (Command)new DisableFeature(id, f)),
        Gen.Select(Gen.Guid, Gen.OneOf(Notes), Gen.OneOf(Texts), (id, n, t) => (Command)new PreviewNote(id, n, t)),
        Gen.Select(Gen.Guid, Gen.OneOf(Notes), Gen.OneOf(Texts), (id, n, t) => (Command)new PlainNote(id, n, t)),
        Gen.Select(Gen.Guid, Gen.OneOf(Texts), (id, t) => (Command)new BetaPing(id, t)));

    /// <summary>The feature set record of the test tenant (feature-set/{tenant:D}).</summary>
    private static readonly StreamId TenantSet = FeatureFlags.RecordOf(TestContexts.Default.Tenant);

    private static InMemoryKernel NewKernel() => new(new PreviewToyModule(), new BetaToyModule());

    [Fact]
    public void Random_plans_of_flags_and_flagged_commands_keep_the_kernel_invariants() =>
        KernelProperties.Check(NewKernel, Commands, invariant: kernel =>
        {
            // The record's last version is the state the kernel reads; it is always distinct and sorted.
            var enabled = kernel.State<FeatureSetState>(TenantSet)?.Enabled ?? [];
            Assert.Equal(enabled.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal), enabled);
        });

    [Fact]
    public void A_flagged_command_commits_exactly_when_its_feature_is_enabled_at_its_step() =>
        KernelProperties.Sequences(Commands, maxLength: 20).Sample(
            plans =>
            {
                var kernel = NewKernel();
                var model = new SortedSet<string>(StringComparer.Ordinal);
                foreach (var plan in plans)
                {
                    var commands = plan.DistinctBy(c => c.CommandId).ToArray();
                    var (expected, after) = Predict(model, commands);
                    var logBefore = kernel.Log.Count;

                    var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(commands));
                    var executed = kernel.Execute(TestContexts.Default, CommandPlan.Of(commands));

                    Assert.Equal(expected, simulated.Succeeded);
                    Assert.Equal(expected, executed.Succeeded);
                    if (expected)
                    {
                        model = after;
                        Assert.True(executed.Committed);
                    }
                    else
                    {
                        Assert.All(executed.Errors, e => Assert.Equal(FeatureErrorCodes.NotEnabled, e.Code));
                        Assert.Equal(logBefore, kernel.Log.Count);
                    }

                    Assert.Equal(model.ToArray(), (kernel.State<FeatureSetState>(TenantSet)?.Enabled ?? []).ToArray());
                }
            },
            iter: 200);

    /// <summary>
    /// What the plan should do on the model: every flagged step needs its feature in the set as the earlier steps left
    /// it; the set after the plan when it commits.
    /// </summary>
    private static (bool Commits, SortedSet<string> After) Predict(SortedSet<string> before, IReadOnlyList<Command> plan)
    {
        var set = new SortedSet<string>(before, StringComparer.Ordinal);
        foreach (var command in plan)
        {
            switch (command)
            {
                case EnableFeature e:
                    set.Add(e.Feature);
                    break;
                case DisableFeature d:
                    set.Remove(d.Feature);
                    break;
                case PreviewNote when !set.Contains(Preview):
                case BetaPing when !set.Contains(Beta):
                    return (false, before);
            }
        }

        return (true, set);
    }
}
