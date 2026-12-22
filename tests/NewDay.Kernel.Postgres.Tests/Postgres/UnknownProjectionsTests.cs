using NewDay.Kernel.Tests.Toy;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// #826: <see cref="PostgresKernelOptions.ForgettableProjections"/>. A kernel forgets the synchronous projection categories and
/// list indexes its catalog does not have, rows and all, because that is how a version retires one (ADR 0015 item 4). A run by
/// hand (<c>rebuild-projections</c>) may do that only to those it was told: with the image of an earlier version it would
/// otherwise delete what the running version keeps. It then refuses, names them and changes nothing, whether the later version
/// built them before this kernel's first use or after it. Each test has its own database.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class UnknownProjectionsTests(PostgresServer server)
{
    private static readonly string[] Credit = [ToyCreditModule.LargeCategory, ToyCreditModule.Category];

    private static readonly IModule[] Earlier = [new ToyModule(), new VersionedItemsModule()];

    private static readonly IModule[] Later = [new ToyModule(), new VersionedItemsModule(), new ToyCreditModule(), new VersionedIndexModule(1)];

    /// <summary>What the later version keeps and the earlier one does not know, in ordinal order.</summary>
    private static readonly string[] Unknown = [.. Credit.Append(VersionedIndexModule.ByName).Order(StringComparer.Ordinal)];

    private static async Task GivenAsync(PostgresKernel kernel, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit; got {Canon.Json(result.Errors)}");
        }
    }

    private static Command[] History() =>
        [ToyInvoiceSeries(), new OpenAccount(Guid.NewGuid(), "A", "Ann"), new IssueInvoice(Guid.NewGuid(), "A", 50m), new SaveVersionedItem(Guid.NewGuid(), "1", "Bolt")];

    /// <summary>A kernel as the mode makes one: it does not migrate, and it forgets nothing but <paramref name="forgettable"/>.</summary>
    private static PostgresKernel ByHand(NpgsqlDataSource database, IModule[] modules, params string[] forgettable) =>
        new(database, ModuleCatalog.Build(modules), new PostgresKernelOptions { MigrateOnFirstUse = false, ForgettableProjections = forgettable });

    [Fact]
    public async Task A_rebuild_by_an_earlier_version_refuses_names_what_it_does_not_know_and_changes_nothing()
    {
        var connectionString = await server.CreateDatabaseAsync();
        await using (var later = await PostgresKernel.CreateAsync(connectionString, Later, cancellationToken: Ct))
        {
            await GivenAsync(later, History());
        }

        var before = await DatabaseFingerprint.OfAsync(connectionString);
        await using var database = NpgsqlDataSource.Create(connectionString);
        await using var earlier = ByHand(database, Earlier);

        var refused = await Assert.ThrowsAsync<UnknownProjectionsException>(() => earlier.RebuildProjectionsAsync(Ct));

        Assert.Equal(Unknown, refused.Names);
        Assert.All(Unknown, name => Assert.Contains(name, refused.Message, StringComparison.Ordinal));
        // Any other first use refuses too, and again after the first refusal.
        Assert.Equal(Unknown, (await Assert.ThrowsAsync<UnknownProjectionsException>(() => earlier.StreamsAsync(Ct))).Names);
        Assert.Equal(before, await DatabaseFingerprint.OfAsync(connectionString));

        await using var again = await PostgresKernel.CreateAsync(connectionString, Later, cancellationToken: Ct);
        Assert.Equal(new ToyCreditUsed("A", 50m, 1), (await again.LoadAsync(ToyCreditModule.Used("A"), Ct)).State);
    }

    [Fact]
    public async Task A_rebuild_by_an_earlier_version_that_started_before_the_later_one_built_refuses_as_well()
    {
        // The earlier kernel's first use met only what it knows. The later version then starts and builds; the rebuild has to
        // look again.
        var connectionString = await server.CreateDatabaseAsync();
        await using (var first = await PostgresKernel.CreateAsync(connectionString, Earlier, cancellationToken: Ct))
        {
            await GivenAsync(first, History());
        }

        await using var database = NpgsqlDataSource.Create(connectionString);
        await using var earlier = ByHand(database, Earlier);
        _ = await earlier.StreamsAsync(Ct);
        await using var later = await PostgresKernel.CreateAsync(connectionString, Later, cancellationToken: Ct);
        var before = await DatabaseFingerprint.OfAsync(connectionString);

        var refused = await Assert.ThrowsAsync<UnknownProjectionsException>(() => earlier.RebuildProjectionsAsync(Ct));

        Assert.Equal(Unknown, refused.Names);
        Assert.Equal(before, await DatabaseFingerprint.OfAsync(connectionString));
        Assert.Equal(new ToyCreditUsed("A", 50m, 1), (await later.LoadAsync(ToyCreditModule.Used("A"), Ct)).State);
    }

    [Fact]
    public async Task A_version_that_retires_them_may_forget_those_it_names_and_only_when_it_names_all()
    {
        var connectionString = await server.CreateDatabaseAsync();
        await using (var later = await PostgresKernel.CreateAsync(connectionString, Later, cancellationToken: Ct))
        {
            await GivenAsync(later, History());
        }

        await using var database = NpgsqlDataSource.Create(connectionString);
        await using (var some = ByHand(database, Earlier, Credit))
        {
            Assert.Equal([VersionedIndexModule.ByName], (await Assert.ThrowsAsync<UnknownProjectionsException>(() => some.RebuildProjectionsAsync(Ct))).Names);
        }

        // A name nobody has is no reason to refuse: the setting may stay behind after its version.
        await using var all = ByHand(database, Earlier, [.. Unknown, "retired-long-ago.rows"]);
        _ = await all.RebuildProjectionsAsync(Ct);

        Assert.Equal(Canon.Streams(await all.ReplayAsync(Ct)), Canon.Streams(await all.StreamsAsync(Ct)));
        await using var command = database.CreateCommand(
            "SELECT (SELECT count(*) FROM sync_projection WHERE category = ANY($1)) + (SELECT count(*) FROM list_index WHERE name = ANY($1)) + (SELECT count(*) FROM stream WHERE category = ANY($1))");
        command.Parameters.Add(new NpgsqlParameter { Value = Unknown });
        Assert.Equal(0L, await command.ExecuteScalarAsync(Ct));
    }
}
