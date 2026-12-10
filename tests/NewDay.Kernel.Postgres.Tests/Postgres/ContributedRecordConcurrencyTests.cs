using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// #523 review finding M3 on PostgreSQL: a record a contributor saves (<see cref="Contribution.Records"/>) takes part in
/// two-phase validation like a handler's save. Two plans whose contributors save the same record conflict; the one
/// that loses reruns on the committed version, so no version is lost or written twice.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class ContributedRecordConcurrencyTests(PostgresServer server) : IAsyncDisposable
{
    private readonly Interference _interference = new();
    private PostgresKernel? _kernel;
    private PostgresKernel? _other;

    private static Guid Id() => Guid.NewGuid();

    private static IModule[] Modules() => [.. PartTwoModules.All(), new ToyTallyModule(), new ToyStampModule()];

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

    /// <summary>The kernel under test (with the hook) and another kernel on the same database, with accounts A and B open.</summary>
    private async Task<(PostgresKernel Kernel, PostgresKernel Other)> StartAsync()
    {
        var connectionString = await server.CreateDatabaseAsync();
        _other = await PostgresKernel.CreateAsync(connectionString, Modules(), null, Ct);
        _kernel = await PostgresKernel.CreateAsync(connectionString, Modules(), new PostgresKernelOptions { Hooks = _interference.Hooks }, Ct);
        await _other.GivenAsync(new OpenAccount(Id(), "A", "Alice"), new OpenAccount(Id(), "B", "Bob"));
        return (_kernel, _other);
    }

    private Task<ExecutionResult> ExecuteInterferedAsync(PostgresKernel kernel, Command command, Func<CancellationToken, Task> between)
    {
        _interference.Target = command.CommandId;
        _interference.Action = between;
        return kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
    }

    [Fact]
    public async Task Two_plans_contributing_the_same_record_conflict_and_the_loser_reruns_on_the_new_version()
    {
        // [SCENARIO] M3: our deposit's contributor reads the tally (empty) and decides version 1 = (1, 100). Before
        // we commit, another app server's deposit of 50 commits tally version 1 = (1, 50). Saving ours as decided
        // would either clash on version 1 or lose that deposit. The kernel must rerun ours and commit version 2 =
        // (2, 150), with the versions in commit order.
        var (kernel, other) = await StartAsync();
        var competing = new Deposit(Id(), "B", 50m);
        var ours = new Deposit(Id(), "A", 100m);
        var reruns = kernel.Reruns;

        var result = await ExecuteInterferedAsync(kernel, ours, ct => other.GivenAsync(competing));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.True(kernel.Reruns > reruns, "A contributed record changed between the phases must rerun the plan.");
        Assert.Equal([new SavedRecord(ToyTallyModule.Tally, 2, new ToyTally(2, 150m))], result.Records.Where(r => r.Record == ToyTallyModule.Tally));
        var versions = await kernel.ReadRecordVersionsAsync(Ctx.Tenant, ToyTallyModule.Tally, Ct);
        Assert.Equal([1L, 2L], versions.Select(v => v.Version));
        Assert.Equal([competing.CommandId, ours.CommandId], versions.Select(v => v.CommandId));
        Assert.Equal([new ToyTally(1, 50m), new ToyTally(2, 150m)], versions.Select(v => (ToyTally)v.State));
        Assert.Equal(new StreamSnapshot(new ToyTally(2, 150m), 2), await kernel.LoadAsync(ToyTallyModule.Tally, Ct));
    }

    [Fact]
    public async Task Two_plans_blindly_contributing_the_same_record_do_not_write_one_version_twice()
    {
        // [SCENARIO] M3: the stamp contributor saves without reading. Ours decides version 1 = "A"; the other server
        // commits version 1 = "B" in between. Ours must not fail with a duplicate version nor overwrite version 1:
        // it reruns and commits version 2 = "A".
        var (kernel, other) = await StartAsync();
        var competing = new Deposit(Id(), "B", 50m);
        var ours = new Deposit(Id(), "A", 100m);
        var reruns = kernel.Reruns;

        var result = await ExecuteInterferedAsync(kernel, ours, ct => other.GivenAsync(competing));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.True(kernel.Reruns > reruns, "A contributed record saved by another plan between the phases must rerun the plan.");
        Assert.Contains(new SavedRecord(ToyStampModule.Stamp, 2, new ToyStamp("A")), result.Records);
        var versions = await kernel.ReadRecordVersionsAsync(Ctx.Tenant, ToyStampModule.Stamp, Ct);
        Assert.Equal([1L, 2L], versions.Select(v => v.Version));
        Assert.Equal([competing.CommandId, ours.CommandId], versions.Select(v => v.CommandId));
        Assert.Equal(["B", "A"], versions.Select(v => ((ToyStamp)v.State).LastAccountNo));
    }

    [Fact]
    public async Task Simulate_on_postgres_previews_the_contributed_version_execute_commits()
    {
        // [INVARIANT] simulate equals commit, on PostgreSQL: with the tally at version 1, simulating a deposit
        // previews version 2 and saves nothing; executing it commits the same version and state.
        var (kernel, _) = await StartAsync();
        await kernel.GivenAsync(new Deposit(Id(), "A", 5m));
        var deposit = new Deposit(Id(), "A", 10m);

        var simulated = await kernel.SimulateAsync(Ctx, CommandPlan.Of(deposit), Ct);

        Assert.False(simulated.Committed);
        Assert.Contains(new SavedRecord(ToyTallyModule.Tally, 2, new ToyTally(2, 15m)), simulated.Records);
        Assert.Single(await kernel.ReadRecordVersionsAsync(Ctx.Tenant, ToyTallyModule.Tally, Ct));

        var executed = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(deposit), Ct);

        Assert.True(executed.Committed, Canon.Json(executed.Errors));
        Assert.Equal(Canon.Json(simulated.Records), Canon.Json(executed.Records));
    }
}
