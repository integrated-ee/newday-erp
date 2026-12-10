using System.Globalization;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.ToyTagsModule;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Kernel part 2 review findings on both kernels: invalid sync projection keys are typed refusals,
/// blind folds do not enter the read set, and a read model whose fold throws stalls only itself.
/// </summary>
public abstract class ReviewFindingScenarios(IKernelFactory factory)
{
    private static Guid Id() => Guid.NewGuid();

    private Task<IKernelUnderTest> StartAsync() => factory.StartAsync(PartTwoModules.All().Append(new ToyTagsModule()).ToArray());

    private static Task<string> StateAsync(IKernelUnderTest kernel) => PartTwoCanon.StateAsync(kernel);

    private static void AssertInvalidKey(ExecutionResult result)
    {
        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal((KernelErrorCodes.InvalidProjectionKey, "projection-key-valid"), (error.Code, error.Rule));
    }

    // ---- 1. invalid projection keys ----------------------------------------------------------------

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a/b")]
    public async Task An_event_keying_a_sync_row_with_an_invalid_key_is_refused_on_simulate_and_execute_and_writes_nothing(string tag)
    {
        // [SCENARIO] #28 review: a key function maps event data (here a caller's tag, elsewhere a document
        // number from another module) to a row key. A key that cannot be a stream key must not crash the
        // kernel or the caller's request: the step is refused kernel.invalid-projection-key (rule
        // projection-key-valid) in simulate and execute alike, and the plan, its valid first step
        // included, writes nothing.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(new ApplyTag(Id(), "S1", "x"));
        var before = await StateAsync(kernel);
        Command[] plan = [new ApplyTag(Id(), "S1", "x"), new ApplyTag(Id(), "S1", tag)];

        var simulated = await kernel.SimulateAsync(plan);
        var executed = await kernel.ExecuteAsync(plan);

        AssertInvalidKey(simulated);
        AssertInvalidKey(executed);
        Assert.True(simulated.Steps[0].Succeeded && simulated.Steps[1].Errors.Count == 1, "The refusal must be the second step's.");
        Assert.Equal(PartTwoCanon.Steps(simulated), PartTwoCanon.Steps(executed));
        Assert.Equal(before, await StateAsync(kernel));
        Assert.Equal(new StreamSnapshot(new ToyTagCount(1), 1), await kernel.LoadAsync(Count("x")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("a/b")]
    public async Task A_sync_reactor_follow_up_whose_event_has_an_invalid_key_refuses_the_whole_plan(string tag)
    {
        // [SCENARIO] #28 review: the bad key can come from a follow-up step a sync reactor added, which
        // the caller never wrote; it is refused the same way and the request itself rolls back too.
        await using var kernel = await StartAsync();
        var before = await StateAsync(kernel);

        var simulated = await kernel.SimulateAsync(new RequestTag(Id(), "S1", tag));
        var executed = await kernel.ExecuteAsync(new RequestTag(Id(), "S1", tag));

        AssertInvalidKey(simulated);
        AssertInvalidKey(executed);
        Assert.Equal(before, await StateAsync(kernel));
        Assert.Equal(0, (await kernel.LoadAsync(Source("S1"))).Version);
    }

    [Fact]
    public async Task A_valid_follow_up_folds_and_a_null_key_still_just_skips()
    {
        // [SCENARIO] #28 review, control: the check must not catch valid keys or the null key, which
        // means "this event does not touch the projection".
        await using var kernel = await StartAsync();

        var requested = await kernel.ExecuteAsync(new RequestTag(Id(), "S1", "y"));
        var skipped = await kernel.ExecuteAsync(new ApplyTag(Id(), "S1", SkippedTag));

        Assert.True(requested.Committed, Canon.Json(requested.Errors));
        Assert.Equal(2, requested.Steps.Count);
        Assert.Equal(new StreamSnapshot(new ToyTagCount(1), 1), await kernel.LoadAsync(Count("y")));
        Assert.True(skipped.Committed, Canon.Json(skipped.Errors));
        Assert.Equal(0, (await kernel.LoadAsync(Count(SkippedTag))).Version);
        Assert.Equal(3, (await kernel.LoadAsync(Source("S1"))).Version);
    }

    // ---- 2. blind folds are not reads ----------------------------------------------------------------

    [Fact]
    public async Task A_row_a_step_folds_into_without_reading_it_is_not_in_its_read_set_but_a_row_it_read_is()
    {
        // [SCENARIO] #28 review: a read-set entry means "decided on this"; a blind fold decided nothing
        // on the row, so recording it would make every concurrent writer of a hot counter rerun. An
        // invoice reads its account's credit row (validation) but only blindly folds into the large
        // invoice counter; a tag apply folds blindly; a tag check reads.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(ToyInvoiceSeries(), new OpenAccount(Id(), "A", "Alice"), new ApplyTag(Id(), "S0", "x"));

        var invoice = Assert.Single((await kernel.ExecuteAsync(new IssueInvoice(Id(), "A", 400m))).Steps);
        var apply = Assert.Single((await kernel.ExecuteAsync(new ApplyTag(Id(), "S1", "x"))).Steps);
        var check = Assert.Single((await kernel.ExecuteAsync(new CheckTag(Id(), "S2", "x"))).Steps);

        Assert.True(invoice.Succeeded && apply.Succeeded && check.Succeeded);
        Assert.Contains(invoice.Reads, r => r.Stream == ToyCreditModule.Used("A"));
        Assert.DoesNotContain(invoice.Reads, r => r.Stream == ToyCreditModule.Large);
        Assert.DoesNotContain(apply.Reads, r => r.Stream == Count("x"));
        Assert.Contains(check.Reads, r => r is VersionRead { Version: 2 } v && v.Stream == Count("x"));
        Assert.Equal(new TagChecked("S2", "x", 2), Assert.Single(check.Events).Event);
        Assert.Equal(new StreamSnapshot(new ToyLargeInvoices(1, 400m), 1), await kernel.LoadAsync(ToyCreditModule.Large));
    }

    // ---- 3. a read model fold that throws ------------------------------------------------------------

    [Fact]
    public async Task A_read_model_fold_that_throws_stalls_only_that_model_and_the_plan_still_commits_completely()
    {
        // [SCENARIO] #28 review: a read model is a view, never a reason to lose a commit. The plan
        // "create customer, deposit 13" commits in full (events, record version, audit) and a retry is a
        // duplicate. The fragile model stops at the event before the 13 (position, rows as of then, an
        // error naming the event); the balances model goes on, later commits included; catching up does
        // not throw.
        var fragile = new FragileSwitch();
        await using var kernel = await factory.StartAsync([.. PartTwoModules.All(), new ToyFragileModule(fragile)]);
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"), new Deposit(Id(), "A", 1m));
        await kernel.CatchUpReadModelsAsync();
        var lastGood = (await kernel.LogAsync()).Max(e => e.Position);
        var create = new CreateToyCustomer(Id(), "K1", "Acme", null, 14);
        var unlucky = new Deposit(Id(), "A", ToyFragileModule.Unlucky);
        var plan = new CommandPlan(Id(), [create, unlucky]);

        var result = await kernel.ExecuteAsync(plan);
        await kernel.CatchUpReadModelsAsync();
        await kernel.GivenAsync(new Deposit(Id(), "A", 2m));
        await kernel.CatchUpReadModelsAsync();

        Assert.True(result.Committed, Canon.Json(result.Errors));
        var log = await kernel.LogAsync();
        var failing = Assert.Single(log, e => e.CommandId == unlucky.CommandId);
        Assert.Single(await kernel.RecordVersionsAsync(ToyCustomerModule.Customer("K1")));
        Assert.Equal(2, (await kernel.History.FindAuditAsync(Ctx.Tenant, [create.CommandId, unlucky.CommandId], Ct)).Count);
        Assert.True((await kernel.ExecuteAsync(plan)).Duplicate, "A retry of the committed plan must be a duplicate.");

        var store = kernel.ReadModels();
        var status = await store.StatusAsync(ToyFragileModule.Model, Ct);
        Assert.Equal((ToyFragileModule.Model, 1, lastGood), (status.Name, status.Version, status.Position));
        Assert.False(string.IsNullOrWhiteSpace(status.Error), "The stalled model must say why.");
        Assert.True(
            status.Error!.Contains(failing.Position.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
                || status.Error.Contains("toy.deposited", StringComparison.Ordinal),
            $"The error must name the failing event (position {failing.Position} or toy.deposited), but was: {status.Error}");
        Assert.Equal(new ToyBalanceRow(1m, 1), await store.GetAsync<ToyBalanceRow>(ToyFragileModule.Model, "A", Ct));
        Assert.Equal(new ToyBalanceRow(0m, 2), await store.GetAsync<ToyBalanceRow>(ToyFragileModule.Model, ToyBalancesModule.CounterKey, Ct));

        Assert.Equal(new ReadModelStatus(ToyBalancesModule.Model, 1, log.Max(e => e.Position)), await store.StatusAsync(ToyBalancesModule.Model, Ct));
        Assert.Equal(new ToyBalanceRow(16m, 3), await store.GetAsync<ToyBalanceRow>(ToyBalancesModule.Model, "A", Ct));
        Assert.Equal(PartTwoCanon.Rows(KernelRebuild.ReadModel(kernel.Catalog, ToyBalancesModule.Model, log)), PartTwoCanon.Rows(await store.AllRowsAsync<ToyBalanceRow>(ToyBalancesModule.Model)));
    }
}

public sealed class InMemoryReviewFindingScenarios() : ReviewFindingScenarios(new InMemoryKernelFactory());

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresReviewFindingScenarios(PostgresServer server) : ReviewFindingScenarios(new PostgresKernelFactory(server));

/// <summary>#28 review, in-memory kernel: rebuilding a stalled read model records the error again while the fold still throws, and clears it once the fold is fixed.</summary>
public sealed class InMemoryReadModelFailureTests
{
    [Fact]
    public async Task RebuildReadModel_records_the_error_again_while_the_fold_throws_and_clears_it_once_fixed()
    {
        // [SCENARIO] #28 review: after a module ships a fixed fold, a rebuild is how the model gets going
        // again; until then a rebuild must stop at the same event with the error, not hide it.
        var fragile = new FragileSwitch();
        var kernel = new InMemoryKernel([.. PartTwoModules.All(), new ToyFragileModule(fragile)]);
        await kernel.GivenAsync(new OpenAccount(Guid.NewGuid(), "A", "Alice"), new Deposit(Guid.NewGuid(), "A", 1m));
        var lastGood = kernel.Log.Max(e => e.Position);
        await kernel.GivenAsync(new Deposit(Guid.NewGuid(), "A", ToyFragileModule.Unlucky), new Deposit(Guid.NewGuid(), "A", 2m));

        kernel.RebuildReadModel(ToyFragileModule.Model);
        var stillBroken = await kernel.StatusAsync(ToyFragileModule.Model, Ct);

        Assert.Equal(lastGood, stillBroken.Position);
        Assert.NotNull(stillBroken.Error);
        Assert.Equal(new ToyBalanceRow(1m, 1), await kernel.GetAsync<ToyBalanceRow>(ToyFragileModule.Model, "A", Ct));

        fragile.Broken = false;
        kernel.RebuildReadModel(ToyFragileModule.Model);
        var fixedStatus = await kernel.StatusAsync(ToyFragileModule.Model, Ct);

        Assert.Equal(new ReadModelStatus(ToyFragileModule.Model, 1, kernel.Log.Max(e => e.Position)), fixedStatus);
        Assert.Equal(new ToyBalanceRow(16m, 3), await kernel.GetAsync<ToyBalanceRow>(ToyFragileModule.Model, "A", Ct));
        Assert.Equal(
            PartTwoCanon.Rows(KernelRebuild.ReadModel(kernel.Catalog, ToyFragileModule.Model, kernel.Log)),
            PartTwoCanon.Rows(await kernel.AllRowsAsync<ToyBalanceRow>(ToyFragileModule.Model)));
    }
}
