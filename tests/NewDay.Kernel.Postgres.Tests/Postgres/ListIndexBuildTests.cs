using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// A list index registered on a database that already has states (one from before schema 4, or a module that adds an
/// index later) is built once from the stored states on first use, then kept by the commits (ADR 0015).
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class ListIndexBuildTests(PostgresServer server)
{
    private static Guid Id() => Guid.NewGuid();

    [Fact]
    public async Task An_index_added_to_a_database_with_states_lists_them_on_first_use_and_follows_later_commits()
    {
        var connectionString = await server.CreateDatabaseAsync();
        await using (var before = await PostgresKernel.CreateAsync(connectionString, [new ToyModule(), new ToyCreditModule()], cancellationToken: Ct))
        {
            var opened = await before.ExecuteAsync(Ctx, CommandPlan.Of(new OpenAccount(Id(), "A", "Zoe"), new OpenAccount(Id(), "B", "adam")), Ct);
            Assert.True(opened.Committed);
        }

        await using var after = await PostgresKernel.CreateAsync(connectionString, ToyListModule.WithToys(), cancellationToken: Ct);
        var built = await after.ListIndexAsync(Ctx.Tenant, new ListIndexRead(ToyListModule.AccountsByHolder, "all", 10), Ct);
        Assert.Equal(["ADAM", "ZOE"], built.Select(r => r.SortKey));

        Assert.True((await after.ExecuteAsync(Ctx, CommandPlan.Of(new OpenAccount(Id(), "C", "Mia")), Ct)).Committed);
        await using var again = await PostgresKernel.CreateAsync(connectionString, ToyListModule.WithToys(), cancellationToken: Ct);
        var listed = await again.ListIndexAsync(Ctx.Tenant, new ListIndexRead(ToyListModule.AccountsByHolder, "all", 10), Ct);
        Assert.Equal(["ADAM", "MIA", "ZOE"], listed.Select(r => r.SortKey));
    }
}
