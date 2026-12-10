using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>A row that lists every toy customer save in the order it was folded.</summary>
/// <param name="Saves">The saves as <c>{customer}:{name}</c>, in fold order.</param>
public sealed record ToyCustomerLog(IReadOnlyList<string> Saves);

/// <summary>
/// A record projection over <see cref="ToyCustomerModule"/> whose rows depend on the order they are folded in: one row
/// <c>toy-customer-log/all</c> appends each save. Folded in commit order it lists the saves as they committed; folded per
/// record (all of one customer, then the next) it lists them in another order.
/// </summary>
public sealed class ToyCustomerLogModule : IModule
{
    public const string Category = "toy-customer-log";

    public static readonly StreamId Row = StreamId.For(Category, "all");

    public string Name => "toy-customer-log";

    public void Register(IModuleBuilder builder) => builder.RecordProjection<ToyCustomer, ToyCustomerLog>(
        Category,
        ToyCustomerModule.Category,
        (_, _, _) => ["all"],
        (_, row, record, _, after) => new ToyCustomerLog([.. row?.Saves ?? [], record.Key + ":" + after.Name]));
}

/// <summary>
/// Spec <c>docs/specs/slice-4/parties.md</c> P57 and P58 (review of #248, ADR 0023): a record projection is folded in
/// commit order live, by <see cref="PostgresKernel.RebuildProjectionsAsync"/> and by the first start of a kernel that
/// registers it on a database whose records were saved before; each gives the rows a kernel that had it from the start
/// holds.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class RecordProjectionOrderTests(PostgresServer server)
{
    private static Guid Id() => Guid.NewGuid();

    /// <summary>Saves of customers B, A, B, C, A: commit order differs from record order.</summary>
    private static Command[] History() =>
    [
        new CreateToyCustomer(Id(), "B", "b1", null, 14),
        new CreateToyCustomer(Id(), "A", "a1", null, 14),
        new UpdateToyCustomer(Id(), "B", "b2", null, 14),
        new CreateToyCustomer(Id(), "C", "c1", null, 14),
        new UpdateToyCustomer(Id(), "A", "a2", null, 14),
    ];

    private static readonly string[] CommitOrder = ["B:b1", "A:a1", "B:b2", "C:c1", "A:a2"];

    private static async Task<(long Version, string Saves)> RowAsync(PostgresKernel kernel)
    {
        var row = await kernel.GetStateAsync(Ctx.Tenant, ToyCustomerLogModule.Row, Ct);
        Assert.NotNull(row);
        return (row.Version, string.Join(",", Assert.IsType<ToyCustomerLog>(row.State).Saves));
    }

    private static async Task ExecuteAsync(IKernel kernel, Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, "Test setup must commit; got " + KernelJson.Canonical(result.Errors));
        }
    }

    [Fact]
    public async Task P57_live_rows_and_a_rebuild_fold_record_saves_in_commit_order()
    {
        var connectionString = await server.CreateDatabaseAsync();
        await using var kernel = await PostgresKernel.CreateAsync(connectionString, [new ToyModule(), new ToyCustomerModule(), new ToyCustomerLogModule()], cancellationToken: Ct);
        await ExecuteAsync(kernel, History());

        var live = await RowAsync(kernel);
        await kernel.RebuildProjectionsAsync(Ct);
        var rebuilt = await RowAsync(kernel);

        Assert.Equal((5L, string.Join(",", CommitOrder)), live);
        Assert.Equal(live, rebuilt);
    }

    [Fact]
    public async Task P57_the_in_memory_kernel_and_its_replay_fold_in_commit_order_too()
    {
        var memory = new InMemoryKernel(new ToyModule(), new ToyCustomerModule(), new ToyCustomerLogModule());
        await ExecuteAsync(memory, History());

        Assert.Equal(CommitOrder, memory.State<ToyCustomerLog>(ToyCustomerLogModule.Row)!.Saves);
        Assert.Equal(CommitOrder, memory.Replay().State<ToyCustomerLog>(ToyCustomerLogModule.Row)!.Saves);
        Assert.Equal(5L, memory.Replay().Load(ToyCustomerLogModule.Row).Version);
    }

    [Fact]
    public async Task P58_the_first_start_with_a_record_projection_folds_the_records_saved_before_in_commit_order()
    {
        var connectionString = await server.CreateDatabaseAsync();
        await using (var before = await PostgresKernel.CreateAsync(connectionString, [new ToyModule(), new ToyCustomerModule()], cancellationToken: Ct))
        {
            await ExecuteAsync(before, History());
        }

        await using var after = await PostgresKernel.CreateAsync(connectionString, [new ToyModule(), new ToyCustomerModule(), new ToyCustomerLogModule()], cancellationToken: Ct);
        var folded = await RowAsync(after);
        await ExecuteAsync(after, [new UpdateToyCustomer(Id(), "C", "c2", null, 14)]);
        var next = await RowAsync(after);

        Assert.Equal((5L, string.Join(",", CommitOrder)), folded);
        Assert.Equal((6L, string.Join(",", CommitOrder) + ",C:c2"), next);
    }
}
