using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>Counts the toy customers of a directory group, so a test sees what a later step of a plan read.</summary>
[ContractName("toy-customer-directory.count")]
public sealed record CountToyCustomers(Guid CommandId, string Group) : Command(CommandId);

[ContractName("toy-customer-directory.counted")]
public sealed record ToyCustomersCounted(string Group, IReadOnlyList<string> Keys) : Event;

public sealed record ToyCustomerCount(int Counts);

/// <summary>A record directory over <see cref="ToyCustomerModule"/>'s customers, grouped by the first letter of the number.</summary>
public sealed class ToyCustomerDirectoryModule : IModule
{
    public const string Category = "toy-customer-directory";

    public const string CountCategory = "toy-customer-directory.counts";

    public string Name => "toy-customer-directory";

    public static StreamId Row(string group) => StreamId.For(Category, group);

    public void Register(IModuleBuilder builder) => builder
        .Event<ToyCustomersCounted>()
        .Projection<ToyCustomerCount>(CountCategory, (s, _) => new ToyCustomerCount((s?.Counts ?? 0) + 1))
        .RecordDirectory(Category, ToyCustomerModule.Category, record => record.Key[..1])
        .Handle<CountToyCustomers>((c, reads) => Decision.Emit(
            StreamId.For(CountCategory, c.Group),
            new ToyCustomersCounted(c.Group, reads.Get<RecordKeys>(Row(c.Group))?.Keys ?? [])));
}

/// <summary>
/// ADR 0022 on both kernels: a record directory lists the keys of a record category's records per group, in ordinal
/// order, written when a record's first version commits (an update does not touch it), visible to a later step of the
/// plan and in a simulation, and rebuilt identically from the records.
/// </summary>
public abstract class RecordDirectoryScenarios(IKernelFactory factory)
{
    private static Guid Id() => Guid.NewGuid();

    private static CreateToyCustomer Create(string no) => new(Id(), no, "Customer " + no, null, 14);

    [Fact]
    public async Task New_records_are_listed_per_group_in_ordinal_order_and_updates_leave_the_row_alone()
    {
        await using var kernel = await factory.StartAsync(new ToyCustomerModule(), new ToyCustomerDirectoryModule());

        await kernel.GivenAsync(Create("A2"), Create("B1"), Create("A10"), Create("A1"));
        await kernel.GivenAsync(new UpdateToyCustomer(Id(), "A2", "Renamed", null, 30));

        Assert.Equal(Canon.Json(new StreamSnapshot(new RecordKeys(["A1", "A10", "A2"]), 3)), Canon.Json(await kernel.LoadAsync(ToyCustomerDirectoryModule.Row("A"))));
        Assert.Equal(Canon.Json(new StreamSnapshot(new RecordKeys(["B1"]), 1)), Canon.Json(await kernel.LoadAsync(ToyCustomerDirectoryModule.Row("B"))));
        Assert.Equal(0, (await kernel.LoadAsync(ToyCustomerDirectoryModule.Row("C"))).Version);
    }

    [Fact]
    public async Task A_later_step_and_the_simulation_see_the_new_key_and_the_rows_rebuild_from_the_records()
    {
        await using var kernel = await factory.StartAsync(new ToyCustomerModule(), new ToyCustomerDirectoryModule());
        await kernel.GivenAsync(Create("C1"));

        var simulated = await kernel.SimulateAsync(Create("C2"), new CountToyCustomers(Id(), "C"));
        Assert.Equal(1, (await kernel.LoadAsync(ToyCustomerDirectoryModule.Row("C"))).Version);
        var executed = await kernel.ExecuteAsync(Create("C2"), new CountToyCustomers(Id(), "C"));

        Assert.Equal(Canon.Json(new ToyCustomersCounted("C", ["C1", "C2"])), Canon.Json(Assert.Single(simulated.Steps[1].Events).Event));
        Assert.True(executed.Committed);
        Assert.Equal(Canon.Json(new ToyCustomersCounted("C", ["C1", "C2"])), Canon.Json(Assert.Single(executed.Steps[1].Events).Event));
        var streams = await kernel.StreamsAsync();
        Assert.Equal(Canon.Streams(streams), Canon.Streams(await kernel.ReplayAsync()));
        var versions = new List<StoredRecordVersion>();
        foreach (var no in new[] { "C1", "C2" })
        {
            versions.AddRange(await kernel.RecordVersionsAsync(ToyCustomerModule.Customer(no)));
        }

        Assert.Equal(Canon.Streams(streams), Canon.Streams(KernelRebuild.Streams(kernel.Catalog, await kernel.LogAsync(), versions)));
    }

    [Fact]
    public void A_directory_of_a_category_that_is_not_a_record_category_is_refused()
    {
        var error = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([new ToyCustomerDirectoryModule()]));

        Assert.Contains("is not a record category", error.Message, StringComparison.Ordinal);
    }
}

public sealed class InMemoryRecordDirectoryScenarios() : RecordDirectoryScenarios(new InMemoryKernelFactory());

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresRecordDirectoryScenarios(PostgresServer server) : RecordDirectoryScenarios(new PostgresKernelFactory(server))
{
    [Fact]
    public async Task A_directory_registered_on_a_database_with_records_lists_them_and_later_records_join()
    {
        // ADR 0022: like a synchronous projection registered later, the first start with the directory builds its rows
        // from the records already saved.
        var connectionString = await server.CreateDatabaseAsync();
        await using (var before = await PostgresKernel.CreateAsync(connectionString, [new ToyCustomerModule()], cancellationToken: Ct))
        {
            foreach (var no in new[] { "D2", "D1", "E1" })
            {
                Assert.True((await before.ExecuteAsync(Ctx, CommandPlan.Of(new CreateToyCustomer(Guid.NewGuid(), no, "Customer " + no, null, 14)), Ct)).Committed);
            }
        }

        await using var after = await PostgresKernel.CreateAsync(connectionString, [new ToyCustomerModule(), new ToyCustomerDirectoryModule()], cancellationToken: Ct);

        Assert.Equal(Canon.Json(new StreamSnapshot(new RecordKeys(["D1", "D2"]), 2)), Canon.Json(await after.LoadAsync(ToyCustomerDirectoryModule.Row("D"), Ct)));
        Assert.True((await after.ExecuteAsync(Ctx, CommandPlan.Of(new CreateToyCustomer(Guid.NewGuid(), "D0", "Customer D0", null, 14)), Ct)).Committed);
        Assert.Equal(Canon.Json(new StreamSnapshot(new RecordKeys(["D0", "D1", "D2"]), 3)), Canon.Json(await after.LoadAsync(ToyCustomerDirectoryModule.Row("D"), Ct)));
    }
}
