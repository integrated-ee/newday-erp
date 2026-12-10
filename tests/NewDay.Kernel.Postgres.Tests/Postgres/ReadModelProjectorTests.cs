using NewDay.Kernel.Tests.Toy;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.ToyBalancesModule;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// #28 read models on PostgreSQL: they lag the commit until a catch-up, every event takes effect once
/// even with several projectors and small batches, a new version of a read model's definition rebuilds
/// its rows, and RebuildProjectionsAsync rewrites the stream table to identical rows.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class ReadModelProjectorTests(PostgresServer server)
{
    private static Guid Id() => Guid.NewGuid();

    private async Task<PostgresUnderTest> StartAsync(params IModule[] modules) =>
        (PostgresUnderTest)await new PostgresKernelFactory(server).StartAsync(modules.Length == 0 ? PartTwoModules.All() : modules);

    /// <summary>A, B, C open; A 10, B 20, C 5; C transfers 5 to A (C goes to zero).</summary>
    private static Task GivenBalancesAsync(PostgresUnderTest kernel) => kernel.GivenAsync(
        new OpenAccount(Id(), "A", "A"),
        new OpenAccount(Id(), "B", "B"),
        new OpenAccount(Id(), "C", "C"),
        new Deposit(Id(), "A", 10m),
        new Deposit(Id(), "B", 20m),
        new Deposit(Id(), "C", 5m),
        new Transfer(Id(), "C", "A", 5m));

    private static async Task<string> ReferenceAsync(PostgresUnderTest kernel, ModuleCatalog catalog) =>
        PartTwoCanon.Rows(KernelRebuild.ReadModel(catalog, Model, await kernel.LogAsync()));

    [Fact]
    public async Task Before_its_first_run_a_read_model_is_at_version_0_position_0_and_rows_lag_until_a_catch_up()
    {
        // [SCENARIO] #28: read models are asynchronous: a commit does not write them. Before the first
        // catch-up the status is version 0, position 0 and there are no rows; after it, the rows are there
        // and the first catch-up reports one application per committed event (one model installed).
        await using var kernel = await StartAsync();
        var store = kernel.Inner.ReadModels;
        Assert.Equal(new ReadModelStatus(Model, 0, 0), await store.StatusAsync(Model, Ct));

        await GivenBalancesAsync(kernel);
        Assert.Null(await store.GetAsync<ToyBalanceRow>(Model, "A", Ct));
        Assert.Empty(await store.ListAsync<ToyBalanceRow>(Model, cancellationToken: Ct));

        var applied = await store.CatchUpAsync(Ct);

        var log = await kernel.LogAsync();
        Assert.Equal(log.Count, applied);
        Assert.Equal(new ToyBalanceRow(15m, 2), await store.GetAsync<ToyBalanceRow>(Model, "A", Ct));
        Assert.Equal(new ReadModelStatus(Model, 1, log.Max(e => e.Position)), await store.StatusAsync(Model, Ct));
    }

    [Fact]
    public async Task Catching_up_twice_and_per_model_apply_each_event_once()
    {
        // [SCENARIO] #28: a projector that runs again (a restart, a second poll) must not apply an event
        // twice: the second catch-up applies 0 and the counter row equals the log length; the per-model
        // overload picks up only the new events.
        await using var kernel = await StartAsync();
        await GivenBalancesAsync(kernel);
        var store = kernel.Inner.ReadModels;

        await store.CatchUpAsync(Ct);
        Assert.Equal(0, await store.CatchUpAsync(Ct));
        Assert.Equal(0, await store.CatchUpAsync(Model, Ct));

        await kernel.GivenAsync(new Deposit(Id(), "B", 1m));
        Assert.Equal(1, await store.CatchUpAsync(Model, Ct));
        Assert.Equal(0, await store.CatchUpAsync(Ct));

        var log = await kernel.LogAsync();
        Assert.Equal(new ToyBalanceRow(0m, log.Count), await store.GetAsync<ToyBalanceRow>(Model, CounterKey, Ct));
        Assert.Equal(await ReferenceAsync(kernel, kernel.Catalog), PartTwoCanon.Rows(await store.AllRowsAsync<ToyBalanceRow>(Model)));
    }

    [Fact]
    public async Task Two_projectors_catching_up_at_once_and_a_small_batch_size_still_apply_each_event_once()
    {
        // [SCENARIO] #28: two app servers may each run a projector; they must serialise per model, so
        // racing catch-ups apply every event exactly once in total. A projector with a batch of 2 folds
        // the same log over several transactions and must reach the same rows.
        await using var kernel = await StartAsync();
        await GivenBalancesAsync(kernel);
        await using var dataSource = NpgsqlDataSource.Create(kernel.ConnectionString);
        var second = new ReadModelProjector(dataSource, kernel.Catalog, batchSize: 2);

        var applied = await Task.WhenAll(kernel.Inner.ReadModels.CatchUpAsync(Ct), second.CatchUpAsync(Ct));

        var log = await kernel.LogAsync();
        Assert.Equal(log.Count, applied.Sum());
        Assert.Equal(new ToyBalanceRow(0m, log.Count), await second.GetAsync<ToyBalanceRow>(Model, CounterKey, Ct));
        Assert.Equal(await ReferenceAsync(kernel, kernel.Catalog), PartTwoCanon.Rows(await second.AllRowsAsync<ToyBalanceRow>(Model)));

        await kernel.GivenAsync(new Deposit(Id(), "A", 1m), new Deposit(Id(), "B", 1m), new Deposit(Id(), "C", 1m));
        Assert.Equal(3, await second.CatchUpAsync(Ct));
        Assert.Equal(await ReferenceAsync(kernel, kernel.Catalog), PartTwoCanon.Rows(await kernel.Inner.ReadModels.AllRowsAsync<ToyBalanceRow>(Model)));
    }

    [Fact]
    public async Task A_higher_version_of_the_definition_rebuilds_the_rows_on_the_next_catch_up_and_reports_the_new_version()
    {
        // [SCENARIO] #28: when a module changes its fold it raises the version, and the rows must be
        // rebuilt rather than mixed: version 2 keeps zero-balance rows, so C (deleted by version 1) must
        // reappear at 0 after the upgrade, every row must equal the version 2 fold of the whole log, and
        // the status must say version 2 (version 1 until the upgraded projector ran).
        await using var kernel = await StartAsync(new ToyModule(), new ToyBalancesModule());
        await GivenBalancesAsync(kernel);
        await kernel.Inner.ReadModels.CatchUpAsync(Ct);
        Assert.Null(await kernel.Inner.ReadModels.GetAsync<ToyBalanceRow>(Model, "C", Ct));

        var upgraded = ModuleCatalog.Build([new ToyModule(), new ToyBalancesModule(version: 2, keepZeroRows: true)]);
        await using var dataSource = NpgsqlDataSource.Create(kernel.ConnectionString);
        var projector = new ReadModelProjector(dataSource, upgraded);
        Assert.Equal(1, (await projector.StatusAsync(Model, Ct)).Version);

        await projector.CatchUpAsync(Ct);

        var log = await kernel.LogAsync();
        Assert.Equal(new ToyBalanceRow(0m, 2), await projector.GetAsync<ToyBalanceRow>(Model, "C", Ct));
        Assert.Equal(await ReferenceAsync(kernel, upgraded), PartTwoCanon.Rows(await projector.AllRowsAsync<ToyBalanceRow>(Model)));
        Assert.Equal(new ToyBalanceRow(0m, log.Count), await projector.GetAsync<ToyBalanceRow>(Model, CounterKey, Ct));
        Assert.Equal(new ReadModelStatus(Model, 2, log.Max(e => e.Position)), await projector.StatusAsync(Model, Ct));

        await kernel.GivenAsync(new Deposit(Id(), "C", 3m));
        Assert.Equal(1, await projector.CatchUpAsync(Ct));
        Assert.Equal(await ReferenceAsync(kernel, upgraded), PartTwoCanon.Rows(await projector.AllRowsAsync<ToyBalanceRow>(Model)));
    }

    [Fact]
    public async Task RebuildProjectionsAsync_rewrites_the_stream_table_to_identical_rows()
    {
        // [SCENARIO] K10 on PostgreSQL: the deployment step that rebuilds every projection row from the
        // event log and the record change log (event streams, sync rows, current record versions) must
        // leave exactly the rows the commits wrote, and report one row written per stream.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(ToyInvoiceSeries());
        await GivenBalancesAsync(kernel);
        await kernel.GivenAsync(
            new IssueInvoice(Id(), "A", 400m),
            new IssueInvoice(Id(), "B", 100m),
            new CheckCredit(Id(), "A"),
            new CreateToyCustomer(Id(), "K1", "Acme", null, 14),
            new ExtendPaymentDays(Id(), "K1", 5),
            new RestoreRecordVersion(Id(), "toy-customer/K1", 1));
        var before = await kernel.StreamsAsync();

        var written = await kernel.Inner.RebuildProjectionsAsync(Ct);

        Assert.Equal(Canon.Streams(before), Canon.Streams(await kernel.StreamsAsync()));
        Assert.Equal(before.Count, written);
        Assert.Equal(new StreamSnapshot(new ToyCustomer("Acme", null, 14), 3), (await kernel.StreamsAsync())[ToyCustomerModule.Customer("K1")]);
        Assert.Equal(Canon.Streams(before), Canon.Streams(await kernel.ReplayAsync()));
    }
}
