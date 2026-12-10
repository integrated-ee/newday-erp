using System.Globalization;
using NewDay.Kernel.Tests.Toy;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// #28 second review on PostgreSQL: a failing fold stops its model at the event before the failing one
/// whatever the batch boundaries, exactly as the in-memory kernel does; and an older projector cannot
/// rebuild (downgrade) a model a newer definition built.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class ReadModelFailureBatchTests(PostgresServer server)
{
    private static Guid Id() => Guid.NewGuid();

    private static IModule[] Modules() => [new ToyModule(), new ToyBalancesModule(), new ToyFragileModule(new FragileSwitch())];

    /// <summary>Open A, deposit 5, deposit 13 (the fragile fold throws), deposit 2: four plans, no catch-up in between.</summary>
    private static Task GivenUnluckyDepositsAsync(IKernelUnderTest kernel) => kernel.GivenAsync(
        new OpenAccount(Id(), "A", "Alice"),
        new Deposit(Id(), "A", 5m),
        new Deposit(Id(), "A", ToyFragileModule.Unlucky),
        new Deposit(Id(), "A", 2m));

    private static long PositionOf(IReadOnlyList<RecordedEvent> log, decimal amount) =>
        Assert.Single(log, e => e.Event is Deposited d && d.Amount == amount).Position;

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(500)]
    public async Task A_failing_fold_stops_at_the_event_before_even_inside_one_batch(int batchSize)
    {
        // [SCENARIO] #28 second review: the 5 and the 13 may arrive in one batch (sizes 3 and 500) or
        // apart (1 and 2). Either way the fragile model must keep the 5 (position, row, counter) and stop
        // just before the 13, with an error naming it; rolling the whole batch back would lose good events
        // and make the position depend on batch sizes. The healthy model folds everything.
        await using var kernel = (PostgresUnderTest)await new PostgresKernelFactory(server).StartAsync(Modules());
        await GivenUnluckyDepositsAsync(kernel);
        await using var dataSource = NpgsqlDataSource.Create(kernel.ConnectionString);
        var projector = new ReadModelProjector(dataSource, kernel.Catalog, batchSize: batchSize);

        await projector.CatchUpAsync(Ct);
        await projector.CatchUpAsync(Ct);

        var log = await kernel.LogAsync();
        var status = await projector.StatusAsync(ToyFragileModule.Model, Ct);
        Assert.Equal(PositionOf(log, 5m), status.Position);
        Assert.False(string.IsNullOrWhiteSpace(status.Error), "The stalled model must say why.");
        var failing = PositionOf(log, ToyFragileModule.Unlucky);
        Assert.True(
            status.Error!.Contains(failing.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
                || status.Error.Contains("toy.deposited", StringComparison.Ordinal),
            $"The error must name the failing event (position {failing} or toy.deposited), but was: {status.Error}");
        Assert.Equal(new ToyBalanceRow(5m, 1), await projector.GetAsync<ToyBalanceRow>(ToyFragileModule.Model, "A", Ct));
        Assert.Equal(new ToyBalanceRow(0m, 2), await projector.GetAsync<ToyBalanceRow>(ToyFragileModule.Model, ToyBalancesModule.CounterKey, Ct));
        Assert.Equal(new ReadModelStatus(ToyBalancesModule.Model, 1, log.Max(e => e.Position)), await projector.StatusAsync(ToyBalancesModule.Model, Ct));
        Assert.Equal(new ToyBalanceRow(20m, 3), await projector.GetAsync<ToyBalanceRow>(ToyBalancesModule.Model, "A", Ct));
    }

    [Fact]
    public async Task A_stalled_model_has_the_same_rows_position_and_error_on_both_kernels()
    {
        // [SCENARIO] #28 second review, parity: module authors see a failing fold first in the in-memory
        // kernel; production must show them the same thing (rows, stop position, error) for the same commits.
        await using var memory = await new InMemoryKernelFactory().StartAsync(Modules());
        await using var postgres = await new PostgresKernelFactory(server).StartAsync(Modules());
        await GivenUnluckyDepositsAsync(memory);
        await GivenUnluckyDepositsAsync(postgres);
        await postgres.CatchUpReadModelsAsync();

        Assert.Equal(await memory.ReadModels().StatusAsync(ToyFragileModule.Model, Ct), await postgres.ReadModels().StatusAsync(ToyFragileModule.Model, Ct));
        Assert.Equal(
            PartTwoCanon.Rows(await memory.ReadModels().AllRowsAsync<ToyBalanceRow>(ToyFragileModule.Model)),
            PartTwoCanon.Rows(await postgres.ReadModels().AllRowsAsync<ToyBalanceRow>(ToyFragileModule.Model)));
        Assert.Equal(
            PartTwoCanon.Rows(await memory.ReadModels().AllRowsAsync<ToyBalanceRow>(ToyBalancesModule.Model)),
            PartTwoCanon.Rows(await postgres.ReadModels().AllRowsAsync<ToyBalanceRow>(ToyBalancesModule.Model)));
    }

    [Fact]
    public async Task RebuildAsync_from_a_projector_with_a_lower_version_throws_and_leaves_the_model_alone()
    {
        // [SCENARIO] #28 second review: an explicit rebuild by an older build during a deployment would
        // overwrite the newer definition's rows with the old fold; it must be refused
        // (InvalidOperationException) and leave rows and version as the newer build left them.
        await using var kernel = (PostgresUnderTest)await new PostgresKernelFactory(server).StartAsync([new ToyModule(), new ToyBalancesModule(version: 2, keepZeroRows: true)]);
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"), new Deposit(Id(), "A", 5m), new OpenAccount(Id(), "B", "Bob"), new Transfer(Id(), "A", "B", 5m));
        await kernel.Inner.ReadModels.CatchUpAsync(Ct);
        var rows = PartTwoCanon.Rows(await kernel.Inner.ReadModels.AllRowsAsync<ToyBalanceRow>(ToyBalancesModule.Model));
        var status = await kernel.Inner.ReadModels.StatusAsync(ToyBalancesModule.Model, Ct);
        await using var dataSource = NpgsqlDataSource.Create(kernel.ConnectionString);
        var older = new ReadModelProjector(dataSource, ModuleCatalog.Build([new ToyModule(), new ToyBalancesModule(version: 1)]));

        await Assert.ThrowsAsync<InvalidOperationException>(() => older.RebuildAsync(ToyBalancesModule.Model, Ct));

        Assert.Equal(2, status.Version);
        Assert.Equal(rows, PartTwoCanon.Rows(await kernel.Inner.ReadModels.AllRowsAsync<ToyBalanceRow>(ToyBalancesModule.Model)));
        Assert.Equal(status, await kernel.Inner.ReadModels.StatusAsync(ToyBalancesModule.Model, Ct));
        Assert.Equal(new ToyBalanceRow(0m, 2), await kernel.Inner.ReadModels.GetAsync<ToyBalanceRow>(ToyBalancesModule.Model, "A", Ct));
    }
}
