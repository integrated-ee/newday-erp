using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.ToyBalancesModule;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// #28 asynchronous read models on both kernels: rows folded from committed events (in memory at once,
/// on PostgreSQL after a catch-up), deletes, ordinal paging, status, errors for unknown models and row
/// types, exactly-once application and identical rebuilds (K10).
/// </summary>
public abstract class ReadModelScenarios(IKernelFactory factory)
{
    private static Guid Id() => Guid.NewGuid();

    /// <summary>
    /// Accounts B, a, C, Z1 and D with deposits 10, 20, 30, 40 and 5, then D transfers its 5 to B, so D
    /// reaches zero. Keys chosen so ordinal order (B, C, Z1, a, ~events) differs from a culture-aware
    /// order (a before B).
    /// </summary>
    private async Task<IKernelUnderTest> StartWithBalancesAsync()
    {
        var kernel = await factory.StartAsync(PartTwoModules.All());
        await kernel.GivenAsync(
            new OpenAccount(Id(), "B", "B"),
            new OpenAccount(Id(), "a", "a"),
            new OpenAccount(Id(), "C", "C"),
            new OpenAccount(Id(), "Z1", "Z1"),
            new OpenAccount(Id(), "D", "D"),
            new Deposit(Id(), "B", 10m),
            new Deposit(Id(), "a", 20m),
            new Deposit(Id(), "C", 30m),
            new Deposit(Id(), "Z1", 40m),
            new Deposit(Id(), "D", 5m),
            new Transfer(Id(), "D", "B", 5m));
        return kernel;
    }

    [Fact]
    public async Task Rows_follow_the_commits_and_a_row_folded_to_zero_is_deleted()
    {
        // [SCENARIO] #28: views and lists read these rows. After the commits (and, on PostgreSQL, a
        // catch-up) every account's balance and movement count is there; D went to zero and its fold
        // deleted the row; the counter row saw every committed event exactly once (12: 5 opens, 5
        // deposits, the transfer's withdrawal and deposit).
        await using var kernel = await StartWithBalancesAsync();
        await kernel.CatchUpReadModelsAsync();
        var store = kernel.ReadModels();
        var log = await kernel.LogAsync();

        Assert.Equal(new ToyBalanceRow(15m, 2), await store.GetAsync<ToyBalanceRow>(Model, "B", Ct));
        Assert.Equal(new ToyBalanceRow(20m, 1), await store.GetAsync<ToyBalanceRow>(Model, "a", Ct));
        Assert.Equal(new ToyBalanceRow(30m, 1), await store.GetAsync<ToyBalanceRow>(Model, "C", Ct));
        Assert.Equal(new ToyBalanceRow(40m, 1), await store.GetAsync<ToyBalanceRow>(Model, "Z1", Ct));
        Assert.Null(await store.GetAsync<ToyBalanceRow>(Model, "D", Ct));
        Assert.Null(await store.GetAsync<ToyBalanceRow>(Model, "NOBODY", Ct));
        Assert.Equal(12, log.Count);
        Assert.Equal(new ToyBalanceRow(0m, 12), await store.GetAsync<ToyBalanceRow>(Model, CounterKey, Ct));
    }

    [Fact]
    public async Task List_pages_in_ordinal_key_order_with_after_exclusive_and_limit()
    {
        // [SCENARIO] #28: lists page with a keyset (after, limit). The order must be ordinal on every
        // kernel, not the database's collation, or a page boundary would skip or repeat rows ("a" sorts
        // after "Z1" ordinally, before "B" in most collations).
        await using var kernel = await StartWithBalancesAsync();
        await kernel.CatchUpReadModelsAsync();
        var store = kernel.ReadModels();

        var first = await store.ListAsync<ToyBalanceRow>(Model, null, 2, Ct);
        var second = await store.ListAsync<ToyBalanceRow>(Model, first[^1].Key, 2, Ct);
        var third = await store.ListAsync<ToyBalanceRow>(Model, second[^1].Key, 2, Ct);
        var past = await store.ListAsync<ToyBalanceRow>(Model, third[^1].Key, 2, Ct);
        var between = await store.ListAsync<ToyBalanceRow>(Model, "B0", 1, Ct);
        var all = await store.ListAsync<ToyBalanceRow>(Model, cancellationToken: Ct);

        Assert.Equal(["B", "C"], first.Select(r => r.Key));
        Assert.Equal(["Z1", "a"], second.Select(r => r.Key));
        Assert.Equal([CounterKey], third.Select(r => r.Key));
        Assert.Empty(past);
        Assert.Equal(["C"], between.Select(r => r.Key));
        Assert.Equal(["B", "C", "Z1", "a", CounterKey], all.Select(r => r.Key));
        Assert.Equal(new ReadModelRow<ToyBalanceRow>("Z1", new ToyBalanceRow(40m, 1)), second[0]);
        Assert.Equal([.. all.Select(r => r.Key).Order(StringComparer.Ordinal)], all.Select(r => r.Key));
    }

    [Fact]
    public async Task Status_reports_the_registered_version_and_the_position_of_the_last_event_applied()
    {
        // [SCENARIO] #28: operations and the UI show whether a read model is current by comparing its
        // position with the log; after catching up it is the last committed event's position, and the
        // version is the one the module registered (1).
        await using var kernel = await StartWithBalancesAsync();
        await kernel.CatchUpReadModelsAsync();
        var log = await kernel.LogAsync();

        var status = await kernel.ReadModels().StatusAsync(Model, Ct);

        Assert.Equal(new ReadModelStatus(Model, 1, log.Max(e => e.Position)), status);

        await kernel.GivenAsync(new Deposit(Id(), "C", 1m));
        await kernel.CatchUpReadModelsAsync();
        var moved = await kernel.ReadModels().StatusAsync(Model, Ct);
        Assert.Equal((await kernel.LogAsync()).Max(e => e.Position), moved.Position);
        Assert.True(moved.Position > status.Position, "The position must move with the new event.");
    }

    [Fact]
    public async Task An_unknown_model_or_a_wrong_row_type_throws_InvalidOperationException()
    {
        // [SCENARIO] #28: reading a model that is not installed, or with a row type it does not hold, is
        // a programming error in the caller; it must fail loudly, not return null or empty pages.
        await using var kernel = await StartWithBalancesAsync();
        await kernel.CatchUpReadModelsAsync();
        var store = kernel.ReadModels();

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.GetAsync<ToyBalanceRow>("toy-balances.unknown", "B", Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ListAsync<ToyBalanceRow>("toy-balances.unknown", cancellationToken: Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.StatusAsync("toy-balances.unknown", Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.GetAsync<ToyAccount>(Model, "B", Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ListAsync<ToyAccount>(Model, cancellationToken: Ct));
    }

    [Fact]
    public async Task Catching_up_again_applies_nothing_twice_and_a_rebuild_gives_identical_rows()
    {
        // [SCENARIO] #28/K10: every event takes effect exactly once however often the projector runs;
        // and a rebuild from the log gives the same rows as live delivery, and the same as the reference
        // fold KernelRebuild.ReadModel.
        await using var kernel = await StartWithBalancesAsync();
        await kernel.CatchUpReadModelsAsync();
        var live = PartTwoCanon.Rows(await kernel.ReadModels().AllRowsAsync<ToyBalanceRow>(Model));

        Assert.Equal(0, await kernel.CatchUpReadModelsAsync());
        Assert.Equal(live, PartTwoCanon.Rows(await kernel.ReadModels().AllRowsAsync<ToyBalanceRow>(Model)));

        await kernel.RebuildReadModelAsync(Model);
        var rebuilt = PartTwoCanon.Rows(await kernel.ReadModels().AllRowsAsync<ToyBalanceRow>(Model));
        Assert.Equal(live, rebuilt);
        Assert.Equal(live, PartTwoCanon.Rows(KernelRebuild.ReadModel(kernel.Catalog, Model, await kernel.LogAsync())));
        Assert.Equal(1, (await kernel.ReadModels().StatusAsync(Model, Ct)).Version);
    }

    [Fact]
    public async Task Simulations_and_refused_plans_do_not_reach_the_read_model()
    {
        // [SCENARIO] #28/#30: read models fold committed events only; a simulated deposit or a refused
        // plan (deposit, then a transfer from an account that does not exist) changes no row.
        await using var kernel = await StartWithBalancesAsync();
        await kernel.CatchUpReadModelsAsync();
        var before = PartTwoCanon.Rows(await kernel.ReadModels().AllRowsAsync<ToyBalanceRow>(Model));

        await kernel.SimulateAsync(new Deposit(Id(), "B", 100m));
        var refused = await kernel.ExecuteAsync(new Deposit(Id(), "B", 100m), new Transfer(Id(), "NOBODY", "B", 1m));
        await kernel.CatchUpReadModelsAsync();

        Assert.False(refused.Committed);
        Assert.Equal(before, PartTwoCanon.Rows(await kernel.ReadModels().AllRowsAsync<ToyBalanceRow>(Model)));
    }
}

public sealed class InMemoryReadModelScenarios() : ReadModelScenarios(new InMemoryKernelFactory());

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresReadModelScenarios(PostgresServer server) : ReadModelScenarios(new PostgresKernelFactory(server));
