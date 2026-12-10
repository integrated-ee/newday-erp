using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec services J51 on PostgreSQL (kernel migration 5, ADR 0017): a command retried in a new plan returns the follow-up
/// steps its sync reactors added, as in memory, and a multi-event synchronous projection folds the appended stream's
/// state before and after each event to the same row as the in-memory kernel.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class FollowUpRetryPostgresTests(PostgresServer server)
{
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
    public async Task A_command_retried_in_a_new_plan_returns_its_follow_up_steps_too()
    {
        await using var kernel = await PostgresKernel.CreateAsync(await server.CreateDatabaseAsync(), [new ToyModule(), new BonusModule()], null, Ct);
        var a = new OpenAccount(Guid.NewGuid(), "A", "Ann");
        var b = new OpenAccount(Guid.NewGuid(), "B", "Bob");
        var first = await kernel.ExecuteAsync(Ctx, new CommandPlan(Guid.NewGuid(), [a, b]), Ct);
        Assert.True(first.Committed, KernelJson.Canonical(first.Errors));

        var retryB = await kernel.ExecuteAsync(Ctx, new CommandPlan(Guid.NewGuid(), [b]), Ct);
        var retryBoth = await kernel.ExecuteAsync(Ctx, new CommandPlan(Guid.NewGuid(), [a, b]), Ct);

        Assert.True(retryB.Duplicate && retryBoth.Duplicate);
        Assert.Equal([b.CommandId, first.Steps[3].Command.CommandId], retryB.Steps.Select(s => s.Command.CommandId).ToArray());
        Assert.Equal(first.Steps.Select(s => s.Command.CommandId), retryBoth.Steps.Select(s => s.Command.CommandId));
        Assert.Equal(KernelJson.Canonical(first.Steps[3].Events), KernelJson.Canonical(retryB.Steps[1].Events));
    }

    [Fact]
    public async Task A_multi_event_projection_folds_the_same_row_as_in_memory()
    {
        Command[] script =
        [
            new OpenAccount(Guid.NewGuid(), "A", "Ann"),
            new OpenAccount(Guid.NewGuid(), "B", "Bob"),
            new Deposit(Guid.NewGuid(), "A", 100m),
            new Transfer(Guid.NewGuid(), "A", "B", 30m),
        ];
        await using var kernel = await PostgresKernel.CreateAsync(await server.CreateDatabaseAsync(), [new ToyModule(), new TotalsModule()], null, Ct);
        var memory = new NewDay.Kernel.Testing.InMemoryKernel(new ToyModule(), new TotalsModule());
        foreach (var command in script)
        {
            Assert.True((await kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct)).Committed);
            Assert.True(memory.Execute(Ctx, CommandPlan.Of(command)).Committed);
        }

        var row = await kernel.GetStateAsync(Ctx.Tenant, TotalsModule.Row, Ct);
        Assert.Equal(KernelJson.Canonical(memory.State<Totals>(TotalsModule.Row)), KernelJson.Canonical(row?.State));
        Assert.Equal(100m, ((Totals)row!.State!).Balance);
    }

    [Fact]
    public async Task A_multi_event_projection_registered_on_a_database_with_history_is_folded_from_the_log_with_the_stream_states()
    {
        // [SCENARIO] Review of #271 with ADR 0017: a category registered later (as projects.position on a database that
        // already had entries) is folded from the log on first use; its fold must get each stream's state before and
        // after every event, rebuilt from the log, or the totals would come out as zeros.
        Command[] history =
        [
            new OpenAccount(Guid.NewGuid(), "A", "Ann"),
            new OpenAccount(Guid.NewGuid(), "B", "Bob"),
            new Deposit(Guid.NewGuid(), "A", 100m),
            new Transfer(Guid.NewGuid(), "A", "B", 30m),
        ];
        var connectionString = await server.CreateDatabaseAsync();
        await using (var before = await PostgresKernel.CreateAsync(connectionString, [new ToyModule()], null, Ct))
        {
            foreach (var command in history)
            {
                Assert.True((await before.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct)).Committed);
            }
        }

        var reference = new NewDay.Kernel.Testing.InMemoryKernel(new ToyModule(), new TotalsModule());
        foreach (var command in history)
        {
            Assert.True(reference.Execute(Ctx, CommandPlan.Of(command)).Committed);
        }

        await using var after = await PostgresKernel.CreateAsync(connectionString, [new ToyModule(), new TotalsModule()], null, Ct);

        var row = await after.GetStateAsync(Ctx.Tenant, TotalsModule.Row, Ct);
        Assert.Equal(KernelJson.Canonical(reference.State<Totals>(TotalsModule.Row)), KernelJson.Canonical(row?.State));
        Assert.Equal(100m, ((Totals)row!.State!).Balance);
        Assert.True((await after.ExecuteAsync(Ctx, CommandPlan.Of(new Deposit(Guid.NewGuid(), "B", 5m)), Ct)).Committed);
        Assert.Equal(105m, ((Totals)(await after.GetStateAsync(Ctx.Tenant, TotalsModule.Row, Ct))!.State!).Balance);
    }
}
