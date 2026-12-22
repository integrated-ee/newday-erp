using Npgsql;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory.Tests.A2;
using static NewDay.Modules.Inventory.Tests.B.CostingTestData;
using static NewDay.Modules.Inventory.Tests.B.CostPendingOpenSetKit;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// #771 on PostgreSQL (Testcontainers; needs Docker): a costed item and location that gets a posting between the close's
/// phases makes the close rerun and block (the open set is in its read set); the inventory rows the commits wrote (the
/// open set among them, ADR 0045) are what a rebuild and a replay give, and a database written without them gets them
/// before its first command; both kernels give the same refusal, inventory reads and rows; and a company with hundreds of
/// costed items and locations closes under a small footprint limit.
/// </summary>
public sealed class CostPendingOpenSetPostgresTests(InventoryPostgres postgres) : IClassFixture<InventoryPostgres>
{
    private static readonly CommandContext Ctx = InventoryA2TestData.AnnaPosts;

    private static readonly DateTimeOffset At = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static PostgresKernelOptions Options(int? maxPlanFootprint = null, KernelTestHooks? hooks = null) => new()
    {
        Time = new FixedClock(At),
        MaxPlanFootprint = maxPlanFootprint ?? CommandPlan.DefaultMaxPlanFootprint,
        Hooks = hooks,
    };

    private static async Task<ExecutionResult> OkAsync(IKernel kernel, Command command, CommandContext? context = null)
    {
        var result = await kernel.ExecuteAsync(context ?? Ctx, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        return result;
    }

    private static async Task GivenAsync(IKernel kernel, IEnumerable<Command> commands)
    {
        foreach (var command in commands)
        {
            await OkAsync(kernel, command);
        }
    }

    private static ClosePeriod CloseNovember() => new(Id(), Nov(1));

    // ---- concurrency: the open set is in the close's read set -------------------------------------------------------

    [Fact]
    public async Task A_costed_item_and_location_that_gets_a_posting_between_the_phases_makes_the_close_rerun_and_block()
    {
        // [SCENARIO] COST50 / "Concurrency" for a pair that leaves the open set and comes back: FILTER:SHOP is costed
        // through 2 (G10), so phase 1 decides to commit; between the phases another app server posts an issue on 29 Nov
        // (version 3). The close reruns and is refused with FILTER:SHOP from 29 Nov, word for word.
        var attempts = new List<int>();
        PostgresKernel? other = null;
        var close = CloseNovember();
        var hooks = new KernelTestHooks
        {
            BetweenPhases = async (plan, attempt, ct) =>
            {
                if (plan.PlanId == close.CommandId)
                {
                    attempts.Add(attempt);
                    if (attempt == 0)
                    {
                        Assert.True((await other!.ExecuteAsync(Ctx, CommandPlan.Of(IssueF(Nov(29), 1m)), ct)).Committed);
                    }
                }
            },
        };
        var database = await postgres.CreateDatabaseAsync();
        await using var pg = await PostgresKernel.CreateAsync(database, CostingModules(), Options(hooks: hooks), Ct);
        await GivenAsync(pg, [.. CostingGivens(), .. G10(), Adjust(F, Shop, toVersion: 1), Adjust(F, Shop, toVersion: 2)]);
        await using var second = await PostgresKernel.CreateAsync(database, CostingModules(), Options(), Ct);
        other = second;
        var reruns = pg.Reruns;

        var result = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(close), Ct);

        Assert.False(result.Committed);
        Assert.Equal(0, attempts[0]);
        Assert.True(pg.Reruns > reruns, "FILTER:SHOP became pending between the phases, so the close must be decided again.");
        Assert.Equal(Json(Refusal(Nov(1), Nov(30), Pending(F, Shop, Nov(29), 3))), Json(result.Errors));
    }

    // ---- the rows: commit, rebuild, replay, deployment, both kernels --------------------------------------------------

    /// <summary>
    /// FILTER:SHOP costed through 3 then pending from 2 Dec (version 4); FILTER:MAIN costed through 2 then pending from
    /// 29 Nov (version 3); WIDGET:MAIN costed. The close of November is refused for FILTER:MAIN alone.
    /// </summary>
    private static Command[] History() =>
    [
        .. G10(), Adjust(F, Shop, toVersion: 1), Adjust(F, Shop, toVersion: 2),
        IssueF(Nov(28), 15m), Adjust(F, Shop),
        .. G40Main(), Adjust(F, Main, toVersion: 1), Adjust(F, Main, toVersion: 2),
        Receipt(Nov(2), Main, RLine(W, 10m, 12.50m, A01)), Adjust(W, Main),
        Receipt(Nov(29), Main, RLine(F, 1m, 1.00m, A01)),
        IssueF(December(2), 1m),
    ];

    private static TypedError[] HistoryRefusal() => Refusal(Nov(1), Nov(30), Pending(F, Main, Nov(29), 3));

    private static TypedError[] HistoryDecember() => [Pending(F, Main, Nov(29), 3), Pending(F, Shop, December(2), 4)];

    private static readonly string[] Categories = InventorySyncCategories(ModuleCatalog.Build(CostingModules()));

    [Fact]
    public async Task The_inventory_rows_the_commits_wrote_are_what_a_rebuild_and_a_replay_give()
    {
        // [INVARIANT] ADR 0045 / period-close PC83 for the inventory rows, the open set among them, whatever it is called.
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), CostingModules(), Options(), Ct);
        await GivenAsync(pg, [.. CostingGivens(), .. History()]);
        var written = SyncRows(await pg.StreamsAsync(Ct), Categories);

        _ = await pg.RebuildProjectionsAsync(Ct);

        Assert.Equal(written, SyncRows(await pg.StreamsAsync(Ct), Categories));
        Assert.Equal(written, SyncRows(await pg.ReplayAsync(Ct), Categories));
        var preview = await pg.SimulateAsync(TestContexts.Default, CommandPlan.Of(CloseNovember()), Ct);
        Assert.Equal(Json(HistoryRefusal()), Json(preview.Errors));
        Assert.Equal(Json(HistoryDecember()), Json(await SlotAsync(pg, December(1), December(31))));
    }

    public enum Written
    {
        /// <summary>The rows are missing and <c>sync_projection</c> does not list their categories.</summary>
        NotListed,

        /// <summary>The rows are missing and their categories are marked for a refold.</summary>
        MarkedForRefold,
    }

    [Theory]
    [InlineData(Written.NotListed)]
    [InlineData(Written.MarkedForRefold)]
    public async Task A_database_written_without_the_inventory_rows_gets_them_before_its_first_command_and_the_close_sees_every_pending_pair(Written lacking)
    {
        // [SCENARIO] Deployment (period-close decision 21, PC83): a database written before the open set existed has none
        // of its rows; the kernel builds them before its first command, identical to what the commits wrote, and the close
        // of November is refused for FILTER:MAIN as before.
        var database = await postgres.CreateDatabaseAsync();
        string written;
        await using (var before = await PostgresKernel.CreateAsync(database, CostingModules(), Options(), Ct))
        {
            await GivenAsync(before, [.. CostingGivens(), .. History()]);
            written = SyncRows(await before.StreamsAsync(Ct), Categories);
        }

        await using (var db = NpgsqlDataSource.Create(database))
        {
            await using var remove = db.CreateCommand("DELETE FROM stream WHERE category = ANY($1)");
            remove.Parameters.Add(new NpgsqlParameter { Value = Categories });
            Assert.True(await remove.ExecuteNonQueryAsync(Ct) > 0);
            await using var mark = db.CreateCommand(lacking == Written.NotListed
                ? "DELETE FROM sync_projection WHERE category = ANY($1)"
                : "INSERT INTO sync_projection (category, built_at) SELECT unnest($1::text[]), '-infinity' ON CONFLICT (category) DO UPDATE SET built_at = '-infinity'");
            mark.Parameters.Add(new NpgsqlParameter { Value = Categories });
            _ = await mark.ExecuteNonQueryAsync(Ct);
        }

        await using var after = await PostgresKernel.CreateAsync(database, CostingModules(), Options(), Ct);
        var preview = await after.SimulateAsync(TestContexts.Default, CommandPlan.Of(CloseNovember()), Ct);

        Assert.Equal(written, SyncRows(await after.StreamsAsync(Ct), Categories));
        Assert.Equal(Json(HistoryRefusal()), Json(preview.Errors));
        var refused = await after.ExecuteAsync(TestContexts.Default, CommandPlan.Of(CloseNovember()), Ct);
        Assert.Equal(Json(HistoryRefusal()), Json(refused.Errors));
    }

    [Fact]
    public async Task Postgres_and_in_memory_give_the_same_refusal_inventory_reads_and_rows()
    {
        // [INVARIANT] Both kernels: the same commands give the same refusal, the same blockers for December, the same
        // inventory streams read by the close and the same inventory rows.
        Command[] commands = [.. CostingGivens(), .. History()];
        var memory = new InMemoryKernel(ModuleCatalog.Build(CostingModules()), new FixedClock(At));
        await GivenAsync(memory, commands);
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), CostingModules(), Options(), Ct);
        await GivenAsync(pg, commands);
        var close = CloseNovember();

        var inMemory = memory.Simulate(TestContexts.Default, CommandPlan.Of(close));
        var onPostgres = await pg.SimulateAsync(TestContexts.Default, CommandPlan.Of(close), Ct);

        Assert.Equal(Json(HistoryRefusal()), Json(inMemory.Errors));
        Assert.Equal(Json(inMemory.Errors), Json(onPostgres.Errors));
        Assert.Equal(InventoryReads(inMemory), InventoryReads(onPostgres));
        Assert.Equal(Json(HistoryDecember()), Json(await SlotAsync(memory, December(1), December(31))));
        Assert.Equal(Json(HistoryDecember()), Json(await SlotAsync(pg, December(1), December(31))));
        Assert.Equal(SyncRows(memory.Streams(), Categories), SyncRows(await pg.StreamsAsync(Ct), Categories));
    }

    // ---- the footprint ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_company_with_hundreds_of_costed_items_and_locations_closes_under_a_small_footprint_limit()
    {
        // [SCENARIO] #771: 100 items received at SHOP and at MAIN and costed (200 pairs). A kernel limited to 406 names
        // previews the close of November without a refusal: exactly 256 inventory.cost-posted rows and, as MF333 counts,
        // at most 150 other names. A posting on 29 Nov makes I-001:SHOP pending and the close is refused with cost.pending,
        // not kernel.plan-too-large; once costed the close commits. Before #771 the preview read three names per pair ever,
        // 600, and was refused kernel.plan-too-large.
        var database = await postgres.CreateDatabaseAsync();
        var nos = ItemNos(100);
        await using (var pg = await PostgresKernel.CreateAsync(database, CostingModules(), Options(), Ct))
        {
            await GivenAsync(pg, [.. CostingGivens(), .. nos.Select(no => (Command)Item(no, "Part " + no, "PCS"))]);
            await OkAsync(pg, Receipt(Nov(2), Shop, [.. nos.Select(no => RLine(no, 1m, 1.00m))]));
            await OkAsync(pg, Receipt(Nov(2), Main, [.. nos.Select(no => RLine(no, 1m, 1.00m, A01))]));
            await GivenAsync(pg, nos.SelectMany(no => new Command[] { Adjust(no, Shop), Adjust(no, Main) }));
        }

        await using var limited = await PostgresKernel.CreateAsync(database, CostingModules(), Options(maxPlanFootprint: 150 + 256), Ct);
        var preview = await limited.SimulateAsync(TestContexts.Default, CommandPlan.Of(CloseNovember()), Ct);
        Assert.True(preview.Succeeded, $"The preview must not be refused: {Json(preview.Errors)}");
        var posted = Names(preview).Count(n => n.Category == CostCloseRows.PostedCategory);
        var others = Names(preview).Count - posted;
        Assert.Equal(256, posted);
        Assert.True(others <= 150, $"The close touched {others} names beside {posted} {CostCloseRows.PostedCategory} rows.");

        await OkAsync(limited, Issue(Nov(29), Shop, ILine(nos[0], 1m)));
        var refused = await limited.ExecuteAsync(TestContexts.Default, CommandPlan.Of(CloseNovember()), Ct);
        Assert.Equal(Json(Refusal(Nov(1), Nov(30), Pending(nos[0], Shop, Nov(29), 2))), Json(refused.Errors));

        await OkAsync(limited, Adjust(nos[0], Shop));
        var closed = await OkAsync(limited, CloseNovember(), TestContexts.Default);
        Assert.Null(Assert.Single(Emitted<PeriodClosed>(closed)).Warnings);
    }
}
