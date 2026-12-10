using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// #28 second review, both kernels: a read model row that cannot be stored (it cannot be written as
/// JSON, or does not survive a System.Text.Json round trip) is a failing fold like any other: the plan
/// commits, the model records an error and stays at the event before, nothing throws to the caller.
/// </summary>
public abstract class ReadModelRowFailureScenarios(IKernelFactory factory)
{
    private static Guid Id() => Guid.NewGuid();

    /// <summary>
    /// Opens A, then deposits 1 and 2 into A (catching up after each) with a simulation in between.
    /// Returns the position before the first deposit; asserts that nothing reached the caller.
    /// </summary>
    private static async Task<long> DepositAroundTheBrokenModelAsync(IKernelUnderTest kernel)
    {
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"));
        await kernel.CatchUpReadModelsAsync();
        var lastGood = (await kernel.LogAsync()).Max(e => e.Position);

        var first = await kernel.ExecuteAsync(new Deposit(Id(), "A", 1m));
        await kernel.CatchUpReadModelsAsync();
        var simulated = await kernel.SimulateAsync(new Deposit(Id(), "A", 5m));
        var second = await kernel.ExecuteAsync(new Deposit(Id(), "A", 2m));
        await kernel.CatchUpReadModelsAsync();

        Assert.True(first.Committed && second.Committed, "Read model failures must never refuse or roll back a commit.");
        Assert.True(simulated.Succeeded);
        return lastGood;
    }

    private static async Task AssertStalledAsync(IKernelUnderTest kernel, string model, long lastGood)
    {
        var status = await kernel.ReadModels().StatusAsync(model, Ct);
        Assert.True(status.Position == lastGood, $"{model} must stop at the event before the first deposit ({lastGood}), but is at {status.Position} (error: {status.Error ?? "none"}).");
        Assert.False(string.IsNullOrWhiteSpace(status.Error), $"{model} must record why it stopped.");
    }

    private static async Task AssertBalancesCompleteAsync(IKernelUnderTest kernel)
    {
        var log = await kernel.LogAsync();
        Assert.Equal(new ReadModelStatus(ToyBalancesModule.Model, 1, log.Max(e => e.Position)), await kernel.ReadModels().StatusAsync(ToyBalancesModule.Model, Ct));
        Assert.Equal(new ToyBalanceRow(3m, 2), await kernel.ReadModels().GetAsync<ToyBalanceRow>(ToyBalancesModule.Model, "A", Ct));
    }

    [Fact]
    public async Task A_row_that_cannot_be_written_as_json_stalls_its_model_and_never_fails_a_commit()
    {
        // [SCENARIO] #28 second review: a row whose serialization throws is a module bug in a view; it
        // must not roll back or refuse the commit (in memory the fold runs right after it) nor kill the
        // PostgreSQL projector. The model stops before the first deposit with an error; the healthy
        // balances model has everything.
        await using var kernel = await factory.StartAsync(new ToyModule(), new ToyBalancesModule(), new ToyExplodingModule());

        var lastGood = await DepositAroundTheBrokenModelAsync(kernel);

        await AssertStalledAsync(kernel, ToyExplodingModule.Model, lastGood);
        Assert.Null(await kernel.ReadModels().GetAsync<ExplodingRow>(ToyExplodingModule.Model, "A", Ct));
        await AssertBalancesCompleteAsync(kernel);
    }

    [Fact]
    public async Task A_row_that_does_not_survive_a_json_round_trip_stalls_its_model_on_both_kernels()
    {
        // [SCENARIO] #28 second review + parity: a row that is written but cannot be read back would only
        // fail when a view reads it. The in-memory kernel treats it as a failing fold so the module author
        // sees the bug in tests; production must agree (same stop position, an error), or the in-memory
        // test predicts a stall PostgreSQL never shows and views fail on read instead.
        await using var kernel = await factory.StartAsync(new ToyModule(), new ToyBalancesModule(), new ToyOneWayModule());

        var lastGood = await DepositAroundTheBrokenModelAsync(kernel);

        await AssertStalledAsync(kernel, ToyOneWayModule.Model, lastGood);
        await AssertBalancesCompleteAsync(kernel);
    }
}

public sealed class InMemoryReadModelRowFailureScenarios() : ReadModelRowFailureScenarios(new InMemoryKernelFactory());

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresReadModelRowFailureScenarios(PostgresServer server) : ReadModelRowFailureScenarios(new PostgresKernelFactory(server));
