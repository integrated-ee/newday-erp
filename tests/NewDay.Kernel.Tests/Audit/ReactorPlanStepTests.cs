using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Toy.ToyModule;

namespace NewDay.Kernel.Tests.Audit;

/// <summary>
/// Spec kernel-ids-audit §2 (#252 review m2): a synchronous reactor runs after its step's events are folded in and its
/// reads are recorded on that step, so a reactor's read of a stream its own step appended to names that step as
/// <see cref="VersionRead.PlanStep"/> and observes the step's events; the read set keeps the committed version.
/// </summary>
public sealed class ReactorPlanStepTests
{
    /// <summary>On every opened account, reads it and deposits a welcome bonus in the same plan.</summary>
    private sealed class ReadingBonusModule : IModule
    {
        public string Name => "toy-reading-bonus";

        public void Register(IModuleBuilder builder) => builder.React(new ReadAndGive());

        private sealed class ReadAndGive : ISyncReactor<AccountOpened>
        {
            public IEnumerable<Command> React(AccountOpened @event, IReadContext reads) =>
                reads.Get<ToyAccount>(Account(@event.AccountNo)) is null
                    ? throw new InvalidOperationException("The reactor must see the account its step opened.")
                    : [new Deposit(DerivedIds.For(reads.Context.Tenant, "test-reading-bonus", @event.AccountNo), @event.AccountNo, 5m)];
        }
    }

    [Fact]
    public void A_reactor_read_of_its_own_steps_stream_names_that_step()
    {
        var kernel = new InMemoryKernel(new ToyModule(), new ReadingBonusModule());
        var open = new OpenAccount(Guid.NewGuid(), "B", "Bob");

        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(open));

        Assert.True(result.Committed, KernelJson.Canonical(result.Errors));
        Assert.Equal(2, result.Steps.Count);
        var reactorRead = Assert.Single(result.Steps[0].Reads.OfType<VersionRead>(), r => r.Stream == Account("B") && r.PlanStep is not null);
        Assert.Equal((0L, 1L, (int?)0), (reactorRead.Version, reactorRead.ObservedVersion, reactorRead.PlanStep));
        Assert.Contains(
            new AuditRead(AuditReadKind.Version, Account("B"), 1, PlanStep: 0),
            Assert.Single(kernel.Audit, a => a.CommandId == open.CommandId).Reads);

        // The follow-up deposit (step 1) observed B as step 0 left it.
        var depositRead = Assert.Single(result.Steps[1].Reads.OfType<VersionRead>(), r => r.Stream == Account("B"));
        Assert.Equal((0L, 1L, (int?)0), (depositRead.Version, depositRead.ObservedVersion, depositRead.PlanStep));
    }
}
