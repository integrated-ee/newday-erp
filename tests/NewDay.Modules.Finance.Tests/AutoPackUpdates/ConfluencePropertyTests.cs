using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.XlCompany;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// docs/specs/auto-pack-updates.md AP31 and the properties AP-P2 and AP-P3 on the toy pack (#505): for every company state
/// of <see cref="XlTenantChanges"/> (all 32 combinations, exhaustively), the automatic additions followed by a person's
/// full apply end in the same final state as the full apply alone; and the additions simulate exactly as they commit,
/// writing nothing when simulated. The shipped-pack version of AP-P3 is in the EE tests (EstonianAutoUpdatePropertyTests).
/// </summary>
public sealed class ConfluencePropertyTests
{
    public static TheoryData<string> States() => new(XlTenantChanges.All().Select(c => c.ToString()));

    private static XlTenantChanges Parse(string text) => XlTenantChanges.All().Single(c => c.ToString() == text);

    [Theory]
    [MemberData(nameof(States))]
    public void AP31_AP_P3_additions_then_a_full_apply_equal_a_full_apply_alone(string state)
    {
        var changes = Parse(state);
        var (alone, _) = OnV1(changes);
        var aloneMark = PackFinalState.Mark.Of(alone);
        var full = Run(alone, Xl.Person, CommandPlan.Of(new ApplyCountryPack(Guid.NewGuid(), Xl.Code)));
        Assert.True(full.Committed, KernelJson.Canonical(full.Errors));

        var (twoParts, _) = OnV1(changes);
        var twoMark = PackFinalState.Mark.Of(twoParts);
        var additions = Run(twoParts, Xl.System(), Xl.Additions());
        Assert.True(additions.Committed, "The additions must commit for " + state + ": " + KernelJson.Canonical(additions.Errors));
        if (Xl.Applied(twoParts)!.Version < 2)
        {
            var rest = Run(twoParts, Xl.Person, CommandPlan.Of(new ApplyCountryPack(Guid.NewGuid(), Xl.Code)));
            Assert.True(rest.Committed, KernelJson.Canonical(rest.Errors));
        }

        PackFinalState.AssertSame(alone, aloneMark, twoParts, twoMark, state);
        Assert.Equal(2, Xl.Applied(twoParts)!.Version);
    }

    [Theory]
    [MemberData(nameof(States))]
    public void AP_P2_the_additions_simulate_as_they_commit_and_the_simulation_writes_nothing(string state)
    {
        // XlCompany.Run simulates first, asserts the log did not move, then executes and compares step by step.
        var (kernel, _) = OnV1(Parse(state));
        var streams = KernelJson.Canonical(kernel.Streams().Keys.Select(k => k.ToString()).Order(StringComparer.Ordinal).ToArray());

        var simulated = kernel.Simulate(Xl.System(), Xl.Additions());

        Assert.Equal(streams, KernelJson.Canonical(kernel.Streams().Keys.Select(k => k.ToString()).Order(StringComparer.Ordinal).ToArray()));
        Assert.True(simulated.Succeeded, KernelJson.Canonical(simulated.Errors));
        Assert.False(simulated.Committed);
        Assert.Null(Xl.Applied(kernel)!.Auto);
        Assert.True(Run(kernel, Xl.System(), Xl.Additions()).Committed);
    }

    [Theory]
    [MemberData(nameof(States))]
    public void Every_step_command_id_is_committed_at_most_once_over_additions_and_a_full_apply(string state)
    {
        var (kernel, _) = OnV1(Parse(state));
        var mark = kernel.Audit.Count;

        Assert.True(Run(kernel, Xl.System(), Xl.Additions()).Committed, state);
        if (Xl.Applied(kernel)!.Version < 2)
        {
            Assert.True(Run(kernel, Xl.Person, CommandPlan.Of(new ApplyCountryPack(Guid.NewGuid(), Xl.Code))).Committed, state);
        }

        var ids = kernel.Audit.Skip(mark).Select(a => a.CommandId).ToHashSet();
        Assert.Equal(2, Xl.Applied(kernel)!.Version);
        foreach (var step in Xl.V2().Steps)
        {
            var auto = ids.Contains(SetupPacks.AutoStepCommandId(TestContexts.Default.Tenant, C1, Xl.Code, 2, step.Key));
            var manual = ids.Contains(SetupPacks.StepCommandId(TestContexts.Default.Tenant, C1, Xl.Code, 2, step.Key));
            Assert.False(auto && manual, $"{state}: {step.Key} ran on both paths.");
        }
    }
}
