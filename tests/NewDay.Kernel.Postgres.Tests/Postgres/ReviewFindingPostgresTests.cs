using NewDay.Kernel.Tests.Toy;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.ToyTagsModule;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Kernel part 2 review findings on PostgreSQL: blind folds into one sync row by concurrent plans both
/// commit without a rerun; a failing read model fold is recorded instead of thrown and cleared by a
/// fixed definition; a projector of an older build leaves a newer model alone.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class ReviewFindingPostgresTests(PostgresServer server) : IAsyncDisposable
{
    private readonly Interference _interference = new();
    private PostgresKernel? _kernel;
    private PostgresKernel? _other;

    private static Guid Id() => Guid.NewGuid();

    public async ValueTask DisposeAsync()
    {
        if (_kernel is not null)
        {
            await _kernel.DisposeAsync();
        }

        if (_other is not null)
        {
            await _other.DisposeAsync();
        }
    }

    /// <summary>The kernel under test (with the hook) and another kernel on the same database.</summary>
    private async Task<(PostgresKernel Kernel, PostgresKernel Other)> StartPairAsync()
    {
        var connectionString = await server.CreateDatabaseAsync();
        _other = await PostgresKernel.CreateAsync(connectionString, [new ToyTagsModule()], null, Ct);
        _kernel = await PostgresKernel.CreateAsync(connectionString, [new ToyTagsModule()], new PostgresKernelOptions { Hooks = _interference.Hooks }, Ct);
        return (_kernel, _other);
    }

    private Task<ExecutionResult> ExecuteInterferedAsync(PostgresKernel kernel, Command command, Func<CancellationToken, Task> between)
    {
        _interference.Target = command.CommandId;
        _interference.Action = between;
        return kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
    }

    // ---- 2. blind folds ------------------------------------------------------------------------------

    [Fact]
    public async Task Two_concurrent_plans_folding_blindly_into_one_row_both_commit_without_a_rerun()
    {
        // [SCENARIO] #28 review: a counter many commands fold into (credit used by many invoice lines,
        // stock movements) is the hottest row there is; commands that only add to it decided nothing on
        // it, so a concurrent fold must not cost a rerun. Both commit; the row has both events folded.
        var (kernel, other) = await StartPairAsync();
        await other.GivenAsync(new ApplyTag(Id(), "S0", "x"));
        var reruns = kernel.Reruns;

        var result = await ExecuteInterferedAsync(kernel, new ApplyTag(Id(), "S1", "x"), ct => other.GivenAsync(new ApplyTag(Id(), "S2", "x")));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal([0], _interference.Attempts);
        Assert.Equal(reruns, kernel.Reruns);
        Assert.Equal(new StreamSnapshot(new ToyTagCount(3), 3), await kernel.LoadAsync(Count("x"), Ct));
        Assert.Equal(3, (await kernel.ReadLogAsync(Ct)).Count(e => e.Event is TagApplied { Tag: "x" }));
        Assert.Equal(Canon.Streams(await kernel.StreamsAsync(Ct)), Canon.Streams(await kernel.ReplayAsync(Ct)));
    }

    [Fact]
    public async Task A_plan_that_read_the_row_still_reruns_when_a_concurrent_fold_changed_it()
    {
        // [SCENARIO] #28 review, control: dropping blind folds from the read set must not drop real reads.
        // Our check decided on count 1; a concurrent apply makes it 2 before we commit; we must rerun and
        // record 2.
        var (kernel, other) = await StartPairAsync();
        await other.GivenAsync(new ApplyTag(Id(), "S0", "x"));
        var reruns = kernel.Reruns;

        var result = await ExecuteInterferedAsync(kernel, new CheckTag(Id(), "S1", "x"), ct => other.GivenAsync(new ApplyTag(Id(), "S2", "x")));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.True(kernel.Reruns > reruns, "A read row that changed before phase 2 must rerun the plan.");
        Assert.Equal(new TagChecked("S1", "x", 2), Assert.Single(result.Events).Event);
    }

    // ---- 3. failing folds on PostgreSQL ------------------------------------------------------------

    [Fact]
    public async Task A_failing_fold_is_recorded_not_thrown_stays_on_every_catch_up_and_a_fixed_definition_clears_it()
    {
        // [SCENARIO] #28 review: a projector loop must not die on one model's bug. The failing batch rolls
        // back, the error is stored, the model stays at the event before on every catch-up while others go
        // on; a projector with the fixed fold (same name and version) folds past it and clears the error,
        // ending with the rows of the fixed fold over the whole log.
        await using var kernel = (PostgresUnderTest)await new PostgresKernelFactory(server).StartAsync([new ToyModule(), new ToyBalancesModule(), new ToyFragileModule(new FragileSwitch())]);
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"), new Deposit(Id(), "A", 1m));
        await kernel.Inner.ReadModels.CatchUpAsync(Ct);
        var lastGood = (await kernel.LogAsync()).Max(e => e.Position);
        await kernel.GivenAsync(new Deposit(Id(), "A", ToyFragileModule.Unlucky), new Deposit(Id(), "A", 2m));

        await kernel.Inner.ReadModels.CatchUpAsync(Ct);
        await kernel.Inner.ReadModels.CatchUpAsync(Ct);
        await kernel.Inner.ReadModels.CatchUpAsync(ToyFragileModule.Model, Ct);

        var stalled = await kernel.Inner.ReadModels.StatusAsync(ToyFragileModule.Model, Ct);
        var log = await kernel.LogAsync();
        Assert.Equal(lastGood, stalled.Position);
        Assert.NotNull(stalled.Error);
        Assert.Equal(new ToyBalanceRow(1m, 1), await kernel.Inner.ReadModels.GetAsync<ToyBalanceRow>(ToyFragileModule.Model, "A", Ct));
        Assert.Equal(new ReadModelStatus(ToyBalancesModule.Model, 1, log.Max(e => e.Position)), await kernel.Inner.ReadModels.StatusAsync(ToyBalancesModule.Model, Ct));

        var fixedCatalog = ModuleCatalog.Build([new ToyModule(), new ToyBalancesModule(), new ToyFragileModule()]);
        await using var dataSource = NpgsqlDataSource.Create(kernel.ConnectionString);
        var fixedProjector = new ReadModelProjector(dataSource, fixedCatalog);

        await fixedProjector.CatchUpAsync(Ct);

        Assert.Equal(new ReadModelStatus(ToyFragileModule.Model, 1, log.Max(e => e.Position)), await fixedProjector.StatusAsync(ToyFragileModule.Model, Ct));
        Assert.Equal(new ToyBalanceRow(16m, 3), await fixedProjector.GetAsync<ToyBalanceRow>(ToyFragileModule.Model, "A", Ct));
        Assert.Equal(
            PartTwoCanon.Rows(KernelRebuild.ReadModel(fixedCatalog, ToyFragileModule.Model, log)),
            PartTwoCanon.Rows(await fixedProjector.AllRowsAsync<ToyBalanceRow>(ToyFragileModule.Model)));
    }

    // ---- 4. an older projector -------------------------------------------------------------------------

    [Fact]
    public async Task A_projector_with_a_lower_version_leaves_the_model_alone_and_refuses_a_targeted_catch_up()
    {
        // [SCENARIO] #28 review: during a rolling deployment the old build's projector still runs. It must
        // not rebuild a model the new build already rebuilt (the two would flip-flop the rows), nor fold
        // new events with the old definition: the catch-up of all models skips it, a catch-up of just
        // that model throws InvalidOperationException; rows and version stay. The new projector carries on.
        await using var kernel = (PostgresUnderTest)await new PostgresKernelFactory(server).StartAsync([new ToyModule(), new ToyBalancesModule(version: 2, keepZeroRows: true)]);
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"), new Deposit(Id(), "A", 5m), new OpenAccount(Id(), "B", "Bob"), new Transfer(Id(), "A", "B", 5m));
        await kernel.Inner.ReadModels.CatchUpAsync(Ct);
        var rows = PartTwoCanon.Rows(await kernel.Inner.ReadModels.AllRowsAsync<ToyBalanceRow>(ToyBalancesModule.Model));
        var status = await kernel.Inner.ReadModels.StatusAsync(ToyBalancesModule.Model, Ct);
        Assert.Equal(2, status.Version);
        await kernel.GivenAsync(new Deposit(Id(), "B", 1m));

        await using var dataSource = NpgsqlDataSource.Create(kernel.ConnectionString);
        var older = new ReadModelProjector(dataSource, ModuleCatalog.Build([new ToyModule(), new ToyBalancesModule(version: 1)]));
        var applied = await older.CatchUpAsync(Ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => older.CatchUpAsync(ToyBalancesModule.Model, Ct));

        Assert.Equal(rows, PartTwoCanon.Rows(await kernel.Inner.ReadModels.AllRowsAsync<ToyBalanceRow>(ToyBalancesModule.Model)));
        Assert.Equal(status, await kernel.Inner.ReadModels.StatusAsync(ToyBalancesModule.Model, Ct));

        Assert.Equal(1, await kernel.Inner.ReadModels.CatchUpAsync(Ct));
        var log = await kernel.LogAsync();
        Assert.Equal(PartTwoCanon.Rows(KernelRebuild.ReadModel(kernel.Catalog, ToyBalancesModule.Model, log)), PartTwoCanon.Rows(await kernel.Inner.ReadModels.AllRowsAsync<ToyBalanceRow>(ToyBalancesModule.Model)));
        Assert.Equal(new ReadModelStatus(ToyBalancesModule.Model, 2, log.Max(e => e.Position)), await kernel.Inner.ReadModels.StatusAsync(ToyBalancesModule.Model, Ct));

        // CatchUpAsync returns "the number of events applied, summed over the models": a skipped model applied none.
        Assert.Equal(0, applied);
    }
}
