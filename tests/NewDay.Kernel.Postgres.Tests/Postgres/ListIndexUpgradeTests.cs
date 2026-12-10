using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Review findings M2, M3, m1 and m5 on PR #271 (ADR 0015 items 2-4): what a database lacks against the catalog is
/// built once on first use, and kept by the commits afterwards. A synchronous projection registered on a database with
/// history is folded from the event log before the list indexes over it are built (or the list stays empty for the
/// history); an index whose definition version changed, or that was removed and registered again, is rebuilt (or it
/// lists stale or missing rows); two kernels starting together build once; and an entry that becomes invalid only
/// through a concurrent commit is refused, not a 500. Each test has its own database.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class ListIndexUpgradeTests(PostgresServer server)
{
    private static Guid Id() => Guid.NewGuid();

    private static async Task<IReadOnlyList<ListIndexRow>> ListAsync(PostgresKernel kernel, string index, string partition = "all") =>
        await ListIndexScenarios.AllAsync(kernel, index, partition, 3);

    private static (string SortKey, string Key)[] Keys(IEnumerable<ListIndexRow> rows) => [.. rows.Select(r => (r.SortKey, r.Row.Stream.Key))];

    private static async Task ExecuteAsync(PostgresKernel kernel, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, "Test setup must commit; got " + Canon.Json(result.Errors));
        }
    }

    private static async Task<object?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }

    // ---- M2: a synchronous projection registered on a database with history ---------------------------

    [Fact]
    public async Task M2_a_sync_projection_registered_later_is_folded_from_the_log_and_its_list_index_lists_the_history()
    {
        // [SCENARIO] Review M2: invoices were issued while no module folded credit used (as run history was recorded
        // before schedule.run-row existed). The first start with the credit module folds every row from the log, as a
        // reference kernel that had it from the start holds it, and the index over the rows lists them; a later
        // commit folds onto them.
        var connectionString = await server.CreateDatabaseAsync();
        Command[] history = [ToyInvoiceSeries(), new OpenAccount(Id(), "A", "Zoe"), new OpenAccount(Id(), "B", "adam"), new IssueInvoice(Id(), "A", 50m), new IssueInvoice(Id(), "B", 30m), new IssueInvoice(Id(), "B", 40m)];
        await using (var before = await PostgresKernel.CreateAsync(connectionString, [new ToyModule()], cancellationToken: Ct))
        {
            await ExecuteAsync(before, history);
        }

        var reference = new InMemoryKernel(ToyListModule.WithToys());
        await reference.GivenAsync(history);

        await using var after = await PostgresKernel.CreateAsync(connectionString, ToyListModule.WithToys(), cancellationToken: Ct);

        foreach (var account in new[] { "A", "B" })
        {
            Assert.Equal(reference.Load(ToyCreditModule.Used(account)), await after.LoadAsync(ToyCreditModule.Used(account), Ct));
        }

        Assert.Equal(reference.Load(ToyCreditModule.Large), await after.LoadAsync(ToyCreditModule.Large, Ct));
        Assert.Equal([(ToyListModule.UsedKey(50m), "A"), (ToyListModule.UsedKey(70m), "B")], Keys(await ListAsync(after, ToyListModule.CreditByUsed)));

        await ExecuteAsync(after, new IssueInvoice(Id(), "A", 100m));
        Assert.Equal([(ToyListModule.UsedKey(70m), "B"), (ToyListModule.UsedKey(150m), "A")], Keys(await ListAsync(after, ToyListModule.CreditByUsed)));
        Assert.Equal(2, (await after.LoadAsync(ToyCreditModule.Used("A"), Ct)).Version);
    }

    [Fact]
    public async Task M2_a_sync_projection_removed_and_registered_again_is_folded_again_with_what_was_committed_meanwhile()
    {
        // [SCENARIO] Review M2: while the credit module was not installed nobody folded the invoice issued meanwhile;
        // registering it again must fold it from the log rather than trust the rows of before.
        var connectionString = await server.CreateDatabaseAsync();
        await using (var first = await PostgresKernel.CreateAsync(connectionString, ToyListModule.WithToys(), cancellationToken: Ct))
        {
            await ExecuteAsync(first, ToyInvoiceSeries(), new OpenAccount(Id(), "A", "Zoe"), new IssueInvoice(Id(), "A", 50m));
        }

        await using (var without = await PostgresKernel.CreateAsync(connectionString, [new ToyModule()], cancellationToken: Ct))
        {
            await ExecuteAsync(without, new IssueInvoice(Id(), "A", 25m));
        }

        await using var again = await PostgresKernel.CreateAsync(connectionString, ToyListModule.WithToys(), cancellationToken: Ct);

        Assert.Equal(new ToyCreditUsed("A", 75m, 2), (await again.LoadAsync(ToyCreditModule.Used("A"), Ct)).State);
        Assert.Equal([(ToyListModule.UsedKey(75m), "A")], Keys(await ListAsync(again, ToyListModule.CreditByUsed)));
    }

    // ---- M3: definition versions; removed and re-added indexes ------------------------------------------

    [Fact]
    public async Task M3_an_index_at_another_definition_version_is_rebuilt_on_the_next_start_both_ways()
    {
        // [SCENARIO] Review M3: version 2 of the index lists items under other keys; a database built at version 1 must
        // list them by version 2 after the deploy (not keep version 1's keys next to version 2's new ones), and a
        // rollback to version 1 rebuilds again.
        var connectionString = await server.CreateDatabaseAsync();
        await using (var v1 = await PostgresKernel.CreateAsync(connectionString, [new VersionedItemsModule(), new VersionedIndexModule(1)], cancellationToken: Ct))
        {
            await ExecuteAsync(v1, new SaveVersionedItem(Id(), "k1", "Beta"), new SaveVersionedItem(Id(), "k2", "alpha"));
            Assert.Equal([("ALPHA", "k2"), ("BETA", "k1")], Keys(await ListAsync(v1, VersionedIndexModule.ByName)));
        }

        await using (var v2 = await PostgresKernel.CreateAsync(connectionString, [new VersionedItemsModule(), new VersionedIndexModule(2)], cancellationToken: Ct))
        {
            Assert.Equal([("v2:alpha", "k2"), ("v2:beta", "k1")], Keys(await ListAsync(v2, VersionedIndexModule.ByName)));
            await ExecuteAsync(v2, new SaveVersionedItem(Id(), "k3", "Gamma"));
            Assert.Equal(2, await ScalarAsync(connectionString, "SELECT version FROM list_index WHERE name = 'versioned-index.by-name'"));
        }

        await using var back = await PostgresKernel.CreateAsync(connectionString, [new VersionedItemsModule(), new VersionedIndexModule(1)], cancellationToken: Ct);
        Assert.Equal([("ALPHA", "k2"), ("BETA", "k1"), ("GAMMA", "k3")], Keys(await ListAsync(back, VersionedIndexModule.ByName)));
    }

    [Fact]
    public async Task M3_an_index_removed_and_registered_again_is_rebuilt_with_what_was_saved_meanwhile()
    {
        // [SCENARIO] Review M3: while no module registered the index no commit kept it; its entries and its record go
        // on the next start, and registering it again builds it from the stored states, the item saved meanwhile too.
        var connectionString = await server.CreateDatabaseAsync();
        await using (var first = await PostgresKernel.CreateAsync(connectionString, [new VersionedItemsModule(), new VersionedIndexModule(1)], cancellationToken: Ct))
        {
            await ExecuteAsync(first, new SaveVersionedItem(Id(), "k1", "Beta"));
        }

        await using (var without = await PostgresKernel.CreateAsync(connectionString, [new VersionedItemsModule()], cancellationToken: Ct))
        {
            await ExecuteAsync(without, new SaveVersionedItem(Id(), "k2", "Alpha"), new SaveVersionedItem(Id(), "k1", "Delta"));
            Assert.Equal(0L, await ScalarAsync(connectionString, "SELECT count(*) FROM list_index WHERE name = 'versioned-index.by-name'"));
            Assert.Equal(0L, await ScalarAsync(connectionString, "SELECT count(*) FROM list_index_entry WHERE index_name = 'versioned-index.by-name'"));
        }

        await using var again = await PostgresKernel.CreateAsync(connectionString, [new VersionedItemsModule(), new VersionedIndexModule(1)], cancellationToken: Ct);
        Assert.Equal([("ALPHA", "k2"), ("DELTA", "k1")], Keys(await ListAsync(again, VersionedIndexModule.ByName)));
    }

    [Fact]
    public void M3_a_list_index_version_below_1_is_a_catalog_problem()
    {
        var problem = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([new VersionedItemsModule(), new VersionedIndexModule(0)]));
        Assert.Contains("versioned-index.by-name", problem.Message, StringComparison.Ordinal);
    }

    // ---- a kernel that does not migrate, on an old schema ----------------------------------------------

    [Fact]
    public async Task A_kernel_with_MigrateOnFirstUse_off_on_a_schema_3_database_says_to_migrate_first()
    {
        // [SCENARIO] Re-review of PR #271: production runs the kernel as a role that may not migrate. On a database
        // still at schema 3 (the migration job not run) the first call must say so, not fail every call with
        // "relation list_index does not exist" from the first-use build.
        var connectionString = await server.CreateDatabaseAsync();
        await using (await PostgresKernel.CreateAsync(connectionString, [new ToyModule()], cancellationToken: Ct))
        {
        }

        await ScalarAsync(connectionString, """
            DROP TABLE list_index_entry; DROP TABLE list_index; DROP TABLE sync_projection;
            DELETE FROM kernel_schema_version; INSERT INTO kernel_schema_version (version) VALUES (3);
            """);
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await using var kernel = new PostgresKernel(dataSource, ModuleCatalog.Build([new ToyModule()]), new PostgresKernelOptions { MigrateOnFirstUse = false });

        foreach (var attempt in new[] { 1, 2 })
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => kernel.ExecuteAsync(Ctx, CommandPlan.Of(new OpenAccount(Id(), "A" + attempt, "Alice")), Ct));
            Assert.Contains("version 3", refused.Message, StringComparison.Ordinal);
            Assert.Contains("NewDay.Server migrate", refused.Message, StringComparison.Ordinal);
        }

        await KernelSchema.MigrateAsync(dataSource, Ct);
        Assert.True((await kernel.ExecuteAsync(Ctx, CommandPlan.Of(new OpenAccount(Id(), "A", "Alice")), Ct)).Committed);
    }

    [Fact]
    public async Task A_kernel_with_MigrateOnFirstUse_off_on_an_empty_database_says_to_migrate_first()
    {
        await using var dataSource = NpgsqlDataSource.Create(await server.CreateDatabaseAsync());
        await using var kernel = new PostgresKernel(dataSource, ModuleCatalog.Build([new ToyModule()]), new PostgresKernelOptions { MigrateOnFirstUse = false });

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => kernel.ExecuteAsync(Ctx, CommandPlan.Of(new OpenAccount(Id(), "A", "Alice")), Ct));

        Assert.Contains("version 0", refused.Message, StringComparison.Ordinal);
    }

    // ---- m1: two kernels starting together -------------------------------------------------------------

    [Fact]
    public async Task m1_kernels_starting_together_on_a_database_with_states_build_each_index_once()
    {
        // [SCENARIO] Review m1: app servers start at once after a deploy that adds list indexes only (the synchronous
        // projections are folded already, so each builder takes SHARE on stream). SHARE does not exclude itself, so
        // without the builders' advisory lock both build and the second's inserts collide with the first's entries.
        for (var round = 0; round < 3; round++)
        {
            var connectionString = await server.CreateDatabaseAsync();
            await using (var before = await PostgresKernel.CreateAsync(connectionString, [new ToyModule(), new ToyCreditModule()], cancellationToken: Ct))
            {
                var opens = Enumerable.Range(0, 300).Select(i => (Command)new OpenAccount(Id(), "A" + i.ToString("D3", System.Globalization.CultureInfo.InvariantCulture), "Holder " + i)).ToArray();
                foreach (var chunk in opens.Chunk(100))
                {
                    var opened = await before.ExecuteAsync(Ctx, new CommandPlan(Id(), chunk), Ct);
                    Assert.True(opened.Committed, Canon.Json(opened.Errors));
                }
            }

            var starting = Enumerable.Range(0, 4).Select(_ => PostgresKernel.CreateAsync(connectionString, ToyListModule.WithToys(), cancellationToken: Ct)).ToArray();
            var kernels = await Task.WhenAll(starting);
            try
            {
                foreach (var kernel in kernels)
                {
                    Assert.Equal(300, (await ListIndexScenarios.AllAsync(kernel, ToyListModule.AccountsByHolder, "all", 500)).Count);
                }
            }
            finally
            {
                foreach (var kernel in kernels)
                {
                    await kernel.DisposeAsync();
                }
            }
        }
    }

    // ---- m5: entries of rows folded at commit -----------------------------------------------------------

    [Fact]
    public async Task m5_an_entry_that_a_concurrent_commit_makes_invalid_is_refused_not_a_failed_commit()
    {
        // [SCENARIO] Review m5 with L8: phase 1 decides on a snapshot where the shared row has no tick (entry 00001,
        // valid); another app server ticks the row before phase 2, so the commit would fold it to two ticks, whose
        // entry is invalid. Nothing the plan read changed, yet the commit must refuse it kernel.invalid-index-key as
        // simulate on the new state would, not fail in the database.
        var connectionString = await server.CreateDatabaseAsync();
        var target = Id();
        await using var other = await PostgresKernel.CreateAsync(connectionString, [new TickModule()], cancellationToken: Ct);
        var hooks = new KernelTestHooks
        {
            BetweenPhases = async (plan, attempt, ct) =>
            {
                if (plan.PlanId == target && attempt == 0)
                {
                    await ExecuteAsync(other, new Tick(Id(), "t2", "r"));
                }
            },
        };
        await using var kernel = await PostgresKernel.CreateAsync(connectionString, [new TickModule()], new PostgresKernelOptions { Hooks = hooks }, Ct);

        var result = await kernel.ExecuteAsync(Ctx, new CommandPlan(target, [new Tick(Id(), "t1", "r")]), Ct);

        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal((KernelErrorCodes.InvalidIndexKey, "index-key-valid"), (error.Code, error.Rule));
        Assert.Equal(new TickRow(1), (await kernel.LoadAsync(TickModule.Row("r"), Ct)).State);
        Assert.Equal([("00001", "r")], Keys(await ListAsync(kernel, TickModule.Rows)));
    }

    [Fact]
    public async Task m5_the_entry_table_refuses_an_empty_partition_or_sort_key()
    {
        // [SCENARIO] Review m5: the last line of defence, should a path ever skip the check.
        var connectionString = await server.CreateDatabaseAsync();
        await using (await PostgresKernel.CreateAsync(connectionString, [new TickModule()], cancellationToken: Ct))
        {
        }

        foreach (var (partition, sortKey) in new[] { ("", "k"), ("p", "") })
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => ScalarAsync(
                connectionString,
                $"INSERT INTO list_index_entry (index_name, partition, sort_key, category, key) VALUES ('tick.rows', '{partition}', '{sortKey}', 'tick.row', 'r')"));
            Assert.Equal(PostgresErrorCodes.CheckViolation, refused.SqlState);
        }
    }
}
