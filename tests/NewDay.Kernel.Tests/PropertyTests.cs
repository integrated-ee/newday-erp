using CsCheck;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Toy.ToyModule;

namespace NewDay.Kernel.Tests;

/// <summary>Random command sequences over the toy module keep the ledger and replay invariants.</summary>
public sealed class PropertyTests
{
    private static readonly string[] Accounts = ["A", "B", "C"];

    /// <summary>Commands over a small key space, so they often touch the same accounts and sometimes fail.</summary>
    private static readonly Gen<Command> ToyCommands = Gen.OneOf<Command>(
        Gen.Select(Gen.Guid, Gen.OneOf(Accounts), (id, a) => (Command)new OpenAccount(id, a, "Name " + a)),
        Gen.Select(Gen.Guid, Gen.OneOf(Accounts), Gen.Int[1, 50_000], (id, a, cents) => (Command)new Deposit(id, a, cents / 100m)),
        Gen.Select(Gen.Guid, Gen.OneOf(Accounts), Gen.OneOf(Accounts), Gen.Int[1, 50_000], (id, f, t, cents) => (Command)new Transfer(id, f, t, cents / 100m)),
        Gen.Select(Gen.Guid, Gen.OneOf(Accounts), Gen.Int[1, 50_000], (id, a, cents) => (Command)new IssueInvoice(id, a, cents / 100m)),
        Gen.Select(Gen.Guid, Gen.Int[0, 300], (id, cents) => (Command)new SetFee(id, cents / 100m)));

    private static InMemoryKernel NewKernel() =>
        new InMemoryKernel(new ToyModule(), new ToyPolicyModule())
            .DefineNumberSeries(new NumberSeriesDefinition(InvoiceSeries, "SI-", 0));

    [Fact]
    public void Any_command_sequence_keeps_the_ledger_balanced_replayable_and_simulatable() =>
        KernelProperties.Check(NewKernel, ToyCommands, invariant: kernel =>
        {
            // Customer deposits on the ledger equal the sum of account balances (like "inventory = stock on hand").
            var deposits = -LedgerAssert.TrialBalance(kernel).GetValueOrDefault("2000");
            var balances = Accounts.Sum(a => kernel.State<ToyAccount>(Account(a))?.Balance ?? 0m);
            Assert.Equal(balances, deposits);

            // Invoice numbers are gapless: 1..n.
            var numbers = kernel.Log.Select(e => e.Event).OfType<InvoiceIssued>().Select(i => i.InvoiceNo).ToArray();
            Assert.Equal(Enumerable.Range(1, numbers.Length).Select(n => "SI-" + n), numbers);
        });

    [Fact]
    public void The_property_helper_catches_a_projection_that_does_not_replay()
    {
        var failure = Assert.ThrowsAny<Exception>(() =>
            KernelProperties.Check(() => new InMemoryKernel(new ToyModule(), new ForgetfulModule()), ToyCommands, iterations: 50));

        Assert.Contains("Replaying", failure.ToString(), StringComparison.Ordinal);
    }

    /// <summary>A buggy module: its projection depends on mutable outside state, so a replay differs.</summary>
    private sealed class ForgetfulModule : IModule
    {
        private int _applied;

        public string Name => "forgetful";

        public void Register(IModuleBuilder builder) => builder
            .Event<Counted>()
            .Projection<CountState>("forgetful", (_, _) => new CountState(++_applied))
            .Contribute(new CountDeposits());

        private sealed class CountDeposits : IContributor<Deposit>
        {
            public Contribution Contribute(Deposit command, Decision decision, IReadContext reads) =>
                Contribution.None with { Events = [new EmittedEvent(StreamId.For("forgetful", "all"), new Counted())] };
        }
    }

    [ContractName("forgetful.counted")]
    private sealed record Counted : Event;

    private sealed record CountState(int Applied);
}
