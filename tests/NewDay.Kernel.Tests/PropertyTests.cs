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

    [Theory]
    [InlineData("read")]
    [InlineData("record")]
    [InlineData("warning")]
    public void The_property_helper_catches_a_command_that_commits_something_else_than_it_simulated(string what)
    {
        // Everything a step says must be the same in both: a lost comparison would let a difference reach a commit unseen.
        var failure = Assert.ThrowsAny<Exception>(() => Check(what));

        Assert.Contains("Simulate and execute disagree", failure.ToString(), StringComparison.Ordinal);
        Check("nothing"); // the control: without the difference the same module passes

        static void Check(string what) =>
            KernelProperties.Check(() => new InMemoryKernel(new FickleModule(what)), Gen.Guid.Select(id => (Command)new Decide(id)), iterations: 5, maxLength: 3);
    }

    [Fact]
    public void The_property_helper_runs_each_plan_as_the_caller_it_is_given()
    {
        // The caller is asked before each plan, with the kernel as it is then: the person until something committed, the
        // agent from then on.
        var byAgents = 0;
        KernelProperties.CheckSequences(
            NewKernel,
            KernelProperties.Sequences(ToyCommands, maxPlanSize: 1),
            kernel =>
            {
                Assert.Equal(kernel.Audit.Select((_, i) => i == 0 ? TestContexts.Default.Actor : TestContexts.AgentForUser.Actor), kernel.Audit.Select(a => a.Actor));
                byAgents += Math.Max(0, kernel.Audit.Count - 1);
            },
            iterations: 50,
            context: kernel => kernel.Audit.Count == 0 ? TestContexts.Default : TestContexts.AgentForUser);

        Assert.True(byAgents > 0, "Some sequence must commit a second plan, or the caller never changed.");
    }

    /// <summary>A buggy module: when it decides a command again (execute after simulate), it reads, saves or warns something else.</summary>
    private sealed class FickleModule(string what) : IModule
    {
        private readonly HashSet<Guid> _decided = [];

        public string Name => "fickle";

        public void Register(IModuleBuilder builder) => builder
            .Record<CountState>(Name)
            .Handle<Decide>((c, reads) =>
            {
                var differs = _decided.Add(c.CommandId) ? null : what;
                if (differs == "read")
                {
                    _ = reads.Get<CountState>(StreamId.For(Name, "another"));
                }

                var decision = Decision.Save(StreamId.For(Name, c.CommandId.ToString("D")), new CountState(differs == "record" ? 2 : 1));
                return differs == "warning" ? decision.AndWarn(new TypedError("fickle.warning", "Only when it commits.")) : decision;
            });
    }

    [ContractName("fickle.decide")]
    private sealed record Decide(Guid CommandId) : Command(CommandId);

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
