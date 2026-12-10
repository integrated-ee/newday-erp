using NewDay.Kernel.Testing;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>One share of an allocation: an amount for a row key.</summary>
public sealed record ToyShare(string Key, decimal Amount);

/// <summary>Allocates amounts to several keys at once.</summary>
[ContractName("toy-split.allocate")]
public sealed record Allocate(Guid CommandId, IReadOnlyList<ToyShare> Shares) : Command(CommandId);

[ContractName("toy-split.allocated")]
public sealed record Allocated(IReadOnlyList<ToyShare> Shares) : Event;

/// <summary>Reads the total of one key and records it.</summary>
[ContractName("toy-split.check")]
public sealed record CheckTotal(Guid CommandId, string Key) : Command(CommandId);

[ContractName("toy-split.checked")]
public sealed record TotalChecked(string Key, decimal Total, int Allocations) : Event;

/// <summary>A row of <see cref="ToySplitModule.TotalCategory"/>: the total allocated to its key and how many allocations did.</summary>
public sealed record ToySplitTotal(decimal Total, int Allocations);

public sealed record ToySplitAllocation(int Shares);

/// <summary>
/// A synchronous projection where one event changes several rows (ADR 0018): an allocation adds each share to the row
/// of its key, and only its own key's shares.
/// </summary>
public sealed class ToySplitModule : IModule
{
    public const string TotalCategory = "toy-split.total";

    public const string AllocationCategory = "toy-split.allocation";

    public const string CheckCategory = "toy-split.checks";

    public string Name => "toy-split";

    public static StreamId Total(string key) => StreamId.For(TotalCategory, key);

    public void Register(IModuleBuilder builder) => builder
        .Event<Allocated>()
        .Event<TotalChecked>()
        .Projection<ToySplitAllocation>(AllocationCategory, (s, e) => e is Allocated a ? new ToySplitAllocation(a.Shares.Count) : s)
        .Projection<ToySplitAllocation>(CheckCategory, (s, _) => new ToySplitAllocation((s?.Shares ?? 0) + 1))
        .SyncProjectionByKeys<Allocated, ToySplitTotal>(
            TotalCategory,
            (_, e) => [.. e.Shares.Select(s => s.Key)],
            (key, row, e) => new ToySplitTotal((row?.Total ?? 0m) + e.Shares.Where(s => s.Key == key).Sum(s => s.Amount), (row?.Allocations ?? 0) + 1))
        .Handle<Allocate>((c, _) => Decision.Emit(StreamId.For(AllocationCategory, c.CommandId), new Allocated(c.Shares)))
        .Handle<CheckTotal>((c, reads) =>
        {
            var row = reads.Get<ToySplitTotal>(Total(c.Key));
            return Decision.Emit(StreamId.For(CheckCategory, c.Key), new TotalChecked(c.Key, row?.Total ?? 0m, row?.Allocations ?? 0));
        });
}

/// <summary>
/// ADR 0018 on both kernels: a synchronous projection keyed by several keys folds one event into each of its rows (each
/// with its own part), once per distinct key, in the commit, visible to a later step of the plan, and rebuilt
/// identically from the log.
/// </summary>
public abstract class MultiKeySyncProjectionScenarios(IKernelFactory factory)
{
    private static Guid Id() => Guid.NewGuid();

    [Fact]
    public async Task One_event_changes_every_row_it_names_with_its_own_part_once_per_key()
    {
        await using var kernel = await factory.StartAsync(new ToySplitModule());

        await kernel.GivenAsync(new Allocate(Id(), [new("a", 10m), new("b", 5m), new("a", 1m)]));
        await kernel.GivenAsync(new Allocate(Id(), [new("b", 2m)]), new Allocate(Id(), []));

        Assert.Equal(new StreamSnapshot(new ToySplitTotal(11m, 1), 1), await kernel.LoadAsync(ToySplitModule.Total("a")));
        Assert.Equal(new StreamSnapshot(new ToySplitTotal(7m, 2), 2), await kernel.LoadAsync(ToySplitModule.Total("b")));
        Assert.Equal(0, (await kernel.LoadAsync(ToySplitModule.Total("c"))).Version);
    }

    [Fact]
    public async Task A_later_step_of_the_plan_sees_every_row_and_the_rows_rebuild_from_the_log()
    {
        await using var kernel = await factory.StartAsync(new ToySplitModule());

        var simulated = await kernel.SimulateAsync(new Allocate(Id(), [new("a", 3m), new("b", 4m)]), new CheckTotal(Id(), "b"));
        var executed = await kernel.ExecuteAsync(new Allocate(Id(), [new("a", 3m), new("b", 4m)]), new CheckTotal(Id(), "b"));

        Assert.Equal(new TotalChecked("b", 4m, 1), Assert.Single(simulated.Steps[1].Events).Event);
        Assert.True(executed.Committed);
        Assert.Equal(new TotalChecked("b", 4m, 1), Assert.Single(executed.Steps[1].Events).Event);
        var streams = await kernel.StreamsAsync();
        Assert.Equal(Canon.Streams(streams), Canon.Streams(await kernel.ReplayAsync()));
        Assert.Equal(Canon.Streams(streams), Canon.Streams(KernelRebuild.Streams(kernel.Catalog, await kernel.LogAsync(), [])));
    }
}

public sealed class InMemoryMultiKeySyncProjectionScenarios() : MultiKeySyncProjectionScenarios(new InMemoryKernelFactory());

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresMultiKeySyncProjectionScenarios(PostgresServer server) : MultiKeySyncProjectionScenarios(new PostgresKernelFactory(server));
