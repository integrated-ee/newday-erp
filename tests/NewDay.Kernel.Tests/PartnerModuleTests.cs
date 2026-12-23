using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;

namespace NewDay.Kernel.Tests;

/// <summary>
/// Spec docs/specs/wasm-plugin-host.md erratum #1012, WPH44: the kernel lets a partner's module (<see cref="IPartnerModule"/>) write only
/// events and records it declares itself, also when it declares none. Every plan is simulated and executed, and the two are compared.
/// </summary>
public sealed class PartnerModuleTests
{
    /// <summary>The stream of the guest's own; the guest declares no event for it.</summary>
    private static readonly StreamId Log = StreamId.For("acme.guest.log", "all");

    private static readonly StreamId Flags = StreamId.For("toy-policy.flags", "all");

    private static readonly LargeDepositFlagged Flagged = new("A1", 10m);

    private static ScenarioResult Deposit(IModule module) =>
        Scenario.For(new ToyModule(), new ToyPolicyModule(), new ToyTallyModule(), module)
            .Given(ToyModule.Account("A1"), new AccountOpened("A1", "Alice"))
            .When(new Deposit(Guid.NewGuid(), "A1", 10m));

    /// <summary>The rule by which the kernel refuses what a partner's module adds; the same from a module of ours, which is trusted, commits.</summary>
    private static string? RefusedFromAPartner(Contribution contribution, string names)
    {
        Assert.True(Deposit(new Ours(contribution)).Executed.Committed);
        var refused = Deposit(new Partners(contribution)).ThenRefused(KernelErrorCodes.ReservedStream);

        var error = Assert.Single(refused.Executed.Errors);
        Assert.Contains("'acme.guest'", error.Message, StringComparison.Ordinal);
        Assert.Contains($"'{names}'", error.Message, StringComparison.Ordinal);
        Assert.Equal(0m, refused.Kernel.State<ToyAccount>(ToyModule.Account("A1"))!.Balance);
        return error.Rule;
    }

    [Fact]
    public void WPH44_a_partners_module_writes_into_no_category_of_another_module()
    {
        // [SCENARIO] WPH44: an event and a record.
        Assert.Equal("partner-owns-category", RefusedFromAPartner(Contribution.None with { Events = [new EmittedEvent(Flags, Flagged)] }, Flags.Category));
        Assert.Equal("partner-owns-category", RefusedFromAPartner(Contribution.None with { Records = [new RecordWrite(ToyTallyModule.Tally, new ToyTally(7, 7m))] }, ToyTallyModule.Category));
    }

    [Fact]
    public void WPH44_it_writes_no_event_of_another_module_into_its_own_stream()
    {
        // [SCENARIO] WPH44
        Assert.Equal("partner-owns-event", RefusedFromAPartner(Contribution.None with { Events = [new EmittedEvent(Log, Flagged)] }, "toy-policy.large-deposit-flagged"));
    }

    private class Ours(Contribution contribution) : IModule
    {
        public string Name => "acme.guest";

        public void Register(IModuleBuilder builder) => builder
            .Projection<ToyTally>(Log.Category, (state, _) => state ?? new ToyTally(1, 1m))
            .Contribute(new OnDeposit(contribution));
    }

    private sealed class Partners(Contribution contribution) : Ours(contribution), IPartnerModule;

    private sealed class OnDeposit(Contribution contribution) : IContributor<Deposit>
    {
        public Contribution Contribute(Deposit command, Decision decision, IReadContext reads) => contribution;
    }
}
