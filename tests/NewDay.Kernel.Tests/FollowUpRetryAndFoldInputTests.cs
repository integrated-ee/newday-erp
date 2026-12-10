using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Toy.ToyModule;

namespace NewDay.Kernel.Tests;

/// <summary>
/// Two kernel capabilities the services slice needs (spec services J31, J51; ADR 0017), on the in-memory kernel:
/// a synchronous projection folded from several event types whose fold sees the appended stream's state before and
/// after the event, and a command retried in a new plan returning the follow-up steps its sync reactors added.
/// </summary>
public sealed class FollowUpRetryAndFoldInputTests
{
    /// <summary>Gives a welcome bonus on every opened account, as a follow-up step of the same plan.</summary>
    private sealed class BonusModule : IModule
    {
        public string Name => "toy-bonus";

        public void Register(IModuleBuilder builder) => builder.React(new Give());

        private sealed class Give : ISyncReactor<AccountOpened>
        {
            public IEnumerable<Command> React(AccountOpened @event, IReadContext reads) =>
                [new Deposit(DerivedIds.For(reads.Context.Tenant, "test-bonus", @event.AccountNo), @event.AccountNo, 5m)];
        }
    }

    /// <summary>The total of all balances, folded from the accounts' states before and after each event.</summary>
    private sealed record Totals(decimal Balance, int Events);

    private sealed class TotalsModule : IModule
    {
        public static readonly StreamId Row = StreamId.For("toy.totals", "all");

        public string Name => "toy-totals";

        public void Register(IModuleBuilder builder) =>
            builder.SyncProjection<Totals>(
                "toy.totals",
                [typeof(AccountOpened), typeof(Deposited), typeof(Withdrawn)],
                (stream, _) => stream.Category == "toy.account" ? "all" : null,
                (row, input) => new Totals(
                    (row?.Balance ?? 0m) + ((input.After as ToyAccount)?.Balance ?? 0m) - ((input.Before as ToyAccount)?.Balance ?? 0m),
                    (row?.Events ?? 0) + 1));
    }

    [Fact]
    public void A_command_retried_in_a_new_plan_returns_its_follow_up_steps_too()
    {
        var kernel = new InMemoryKernel(new ToyModule(), new BonusModule());
        var open = new OpenAccount(Guid.NewGuid(), "B", "Bob");
        var first = kernel.Execute(TestContexts.Default, CommandPlan.Of(open));
        Assert.True(first.Committed, KernelJson.Canonical(first.Errors));
        var log = kernel.Log.Count;

        var retry = kernel.Execute(TestContexts.Default, new CommandPlan(Guid.NewGuid(), [open]));

        Assert.True(retry.Committed && retry.Duplicate);
        Assert.Equal(first.Steps.Select(s => s.Command.CommandId), retry.Steps.Select(s => s.Command.CommandId));
        Assert.Equal(2, retry.Steps.Count);
        Assert.Equal(log, kernel.Log.Count);
    }

    [Fact]
    public void Retrying_two_commands_returns_each_with_its_own_follow_ups_in_order()
    {
        var kernel = new InMemoryKernel(new ToyModule(), new BonusModule());
        var a = new OpenAccount(Guid.NewGuid(), "A", "Ann");
        var b = new OpenAccount(Guid.NewGuid(), "B", "Bob");
        var first = kernel.Execute(TestContexts.Default, new CommandPlan(Guid.NewGuid(), [a, b]));
        Assert.True(first.Committed, KernelJson.Canonical(first.Errors));

        var retryB = kernel.Execute(TestContexts.Default, new CommandPlan(Guid.NewGuid(), [b]));

        Assert.True(retryB.Duplicate);
        Assert.Equal([b.CommandId, first.Steps[3].Command.CommandId], retryB.Steps.Select(s => s.Command.CommandId).ToArray());
        Assert.IsType<Deposit>(retryB.Steps[1].Command);
    }

    [Fact]
    public void A_multi_event_projection_folds_the_streams_state_before_and_after_and_replays_alike()
    {
        var kernel = new InMemoryKernel(new ToyModule(), new TotalsModule());
        foreach (var command in new Command[]
        {
            new OpenAccount(Guid.NewGuid(), "A", "Ann"),
            new OpenAccount(Guid.NewGuid(), "B", "Bob"),
            new Deposit(Guid.NewGuid(), "A", 100m),
            new Deposit(Guid.NewGuid(), "B", 20m),
            new Transfer(Guid.NewGuid(), "A", "B", 30m),
        })
        {
            var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
            Assert.True(result.Committed, KernelJson.Canonical(result.Errors));
        }

        var totals = kernel.State<Totals>(TotalsModule.Row);
        Assert.NotNull(totals);
        Assert.Equal(120m, totals.Balance);
        Assert.Equal(kernel.Log.Count(e => e.Stream.Category == "toy.account"), totals.Events);
        ReplayAssert.RebuildsIdenticalState(kernel);
    }

    [Fact]
    public void A_multi_event_projection_must_name_concrete_events_once()
    {
        var problem = Assert.ThrowsAny<Exception>(() => ModuleCatalog.Build([new ToyModule(), new BadTotalsModule()]));
        Assert.Contains("toy.totals", problem.Message, StringComparison.Ordinal);
    }

    private sealed class BadTotalsModule : IModule
    {
        public string Name => "toy-bad-totals";

        public void Register(IModuleBuilder builder) =>
            builder.SyncProjection<Totals>("toy.totals", [typeof(Deposited), typeof(Deposited)], (_, _) => "all", (row, _) => row);
    }
}
