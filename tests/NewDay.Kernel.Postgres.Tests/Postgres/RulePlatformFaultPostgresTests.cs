using NewDay.Kernel.Tests.Toy;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// docs/specs/rule-bindings.md RB48 (#1044) on PostgreSQL: what the kernel itself does about a database error, running the
/// plan again after a conflict and refusing it when the lock table is full, it does the same when a decision rule meets it.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class RulePlatformFaultPostgresTests(PostgresServer server) : IAsyncDisposable
{
    private readonly Queue<Exception> _faults = new();
    private PostgresKernel? _kernel;

    public async ValueTask DisposeAsync()
    {
        if (_kernel is not null)
        {
            await _kernel.DisposeAsync();
        }
    }

    private async Task<PostgresKernel> StartAsync(FaultPlace place)
    {
        _kernel = await PostgresKernel.CreateAsync(
            await server.CreateDatabaseAsync(),
            RuleToys.Modules(new RuleSpy(), new FaultToyModule(place, () => _faults.TryDequeue(out var fault) ? fault : null)),
            null,
            Ct);
        var bound = await _kernel.ExecuteAsync(Ctx, CommandPlan.Of(new SetRuleBinding(Guid.NewGuid(), RuleToys.DiscountSlot, FaultToyModule.Provider)), Ct);
        Assert.True(bound.Committed, Canon.Json(bound.Errors));
        return _kernel;
    }

    private static PostgresException Postgres(string state, string? hint = null) => new("the database says no", "ERROR", "ERROR", state, hint: hint);

    [Theory]
    [InlineData(FaultPlace.Handler, PostgresErrorCodes.SerializationFailure)]
    [InlineData(FaultPlace.BoundProvider, PostgresErrorCodes.SerializationFailure)]
    [InlineData(FaultPlace.Refinement, PostgresErrorCodes.SerializationFailure)]
    [InlineData(FaultPlace.BoundProvider, PostgresErrorCodes.DeadlockDetected)]
    public async Task RB48_a_conflict_a_rule_meets_runs_the_plan_again_and_it_commits(FaultPlace place, string state)
    {
        // [SCENARIO] RB48
        var kernel = await StartAsync(place);
        var reruns = kernel.Reruns;
        _faults.Enqueue(Postgres(state));

        var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(new QuoteWithFault(Guid.NewGuid())), Ct);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(1, kernel.Reruns - reruns);
        Assert.Single((await kernel.ReadLogAsync(Ct)).Select(e => e.Event).OfType<FaultQuoted>());
    }

    [Theory]
    [InlineData(FaultPlace.Handler)]
    [InlineData(FaultPlace.BoundProvider)]
    [InlineData(FaultPlace.Refinement)]
    public async Task RB48_a_full_lock_table_a_rule_meets_is_refused_as_one(FaultPlace place)
    {
        // [SCENARIO] RB48: the kernel's own refusal, and the same plan commits when there is room again.
        var kernel = await StartAsync(place);
        var plan = CommandPlan.Of(new QuoteWithFault(Guid.NewGuid()));
        var full = Postgres(PostgresErrorCodes.OutOfMemory, "You might need to increase \"max_locks_per_transaction\".");
        _faults.Enqueue(full);
        _faults.Enqueue(full);

        var simulated = await kernel.SimulateAsync(Ctx, plan, Ct);
        var executed = await kernel.ExecuteAsync(Ctx, plan, Ct);
        var again = await kernel.ExecuteAsync(Ctx, plan, Ct);

        foreach (var refused in new[] { simulated, executed })
        {
            Assert.False(refused.Committed);
            Assert.Equal(KernelErrorCodes.LocksExhausted, Assert.Single(refused.Errors).Code);
        }

        Assert.True(again.Committed, Canon.Json(again.Errors));
    }
}
