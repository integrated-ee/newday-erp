using Npgsql;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Inventory.Tests.B.CostCloseRowsKit;
using static NewDay.Modules.Manufacturing.Tests.CloseFootprint.CostCloseRowsNoticeTests;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.CloseFootprint;

/// <summary>
/// #771 on PostgreSQL (Testcontainers; needs Docker) for the items and locations a cost notice makes pending: the rows are
/// the in-memory kernel's, a rebuild, a replay and the first start after the upgrade give the same ones, and two batches that
/// notify two items at the same time both end up in the company's one row.
/// </summary>
public sealed class CostCloseRowsNoticePostgresTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private static readonly CommandContext Ctx = TestContexts.Default;

    private static Task<PostgresKernel> StartAsync(string database, KernelTestHooks? hooks = null) =>
        PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions { Time = new FixedClock(ClockNow), Hooks = hooks }, Ct);

    private static async Task<ExecutionResult> OkAsync(PostgresKernel pg, Command command, CommandContext? context = null)
    {
        var result = await pg.ExecuteAsync(context ?? Ctx, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        return result;
    }

    /// <summary>What an in-memory company committed, run again in the same order with the same ids and actors.</summary>
    private static async Task RepeatAsync(PostgresKernel pg, InMemoryKernel company)
    {
        foreach (var audit in company.Audit.DistinctBy(a => a.PlanId))
        {
            await OkAsync(pg, audit.Command, new CommandContext(audit.Tenant, audit.Company, audit.Actor, audit.CorrelationId, audit.OnBehalfOf, audit.Provenance));
        }
    }

    /// <summary>
    /// November and December closed, then in January: KIT:PLANT with an issue and a notice left, KIT:SHOP with a notice only,
    /// SCREW:PLANT with an issue; everything else costed.
    /// </summary>
    private static InMemoryKernel ThreePending()
    {
        var (h, first, second) = TwoOrders();
        var n = NextNotice(h, Plant);
        h.Run(new ClosePeriod(Id(), Nov(1)));
        h.Run(new ClosePeriod(Id(), Dec(1)));
        LateScrews(h, first, Jan(10));
        LateResin(h, second, Jan(8));
        h.Run(new AdjustCost(Id(), K, Plant, Sources: new CostNoticeRun(n, n)));
        h.Run(StockOut(Jan(12), Plant, ILine(K, 1m)));
        h.Run(StockOut(Jan(13), Plant, ILine(Sw, 1m)));
        var screws = StockVersion(h.Kernel, Sw, Plant);
        Assert.Equal(["KIT:PLANT 0/4 notice", "KIT:SHOP 0/0 notice", $"SCREW:PLANT {screws - 1}/{screws}"], Left(Company, h.Kernel.Streams()));
        return h.Kernel;
    }

    [Fact]
    public async Task The_rows_are_the_in_memory_ones_after_the_commits_a_rebuild_and_the_first_start_of_an_upgraded_database()
    {
        // [INVARIANT] ADR 0017, 0023 and 0045; [SCENARIO] the upgrade: a database written before #771 has every other row and
        // none of these categories, and its first close is refused as before.
        var memory = ThreePending();
        var expected = Text(memory.Streams());
        var blockers = Blockers(AssertTheRowsAreTheScan(Company, memory.Streams(), memory.Log), Jan(31));
        Assert.Equal(3, blockers.Length);
        var database = await postgres.CreateDatabaseAsync();
        await using (var pg = await StartAsync(database))
        {
            await RepeatAsync(pg, memory);
            Assert.Equal(expected, Text(await pg.StreamsAsync(Ct)));
            Assert.Equal(blockers, await BlockersAsync(pg, Company, Jan(1), Jan(31)));
            _ = await pg.RebuildProjectionsAsync(Ct);
            Assert.Equal(expected, Text(await pg.StreamsAsync(Ct)));
            Assert.Equal(expected, Text(await pg.ReplayAsync(Ct)));
        }

        await using (var db = NpgsqlDataSource.Create(database))
        {
            foreach (var (table, rows) in new[] { ("stream", memory.Streams().Count(s => Categories.Contains(s.Key.Category))), ("sync_projection", Categories.Length) })
            {
                await using var remove = db.CreateCommand($"DELETE FROM {table} WHERE category = ANY($1)");
                remove.Parameters.Add(new NpgsqlParameter { Value = Categories });
                Assert.Equal(rows, await remove.ExecuteNonQueryAsync(Ct));
            }
        }

        await using var after = await StartAsync(database);
        var close = await after.ExecuteAsync(Ctx, CommandPlan.Of(new ClosePeriod(Id(), Jan(1))), Ct);

        Assert.False(close.Committed);
        Assert.Equal(["KIT:PLANT", "KIT:SHOP", "SCREW:PLANT"], close.Errors.Where(e => e.Code == InventoryErrors.CostPending).Select(e => e.Args!["item"] + ":" + e.Args["location"]));
        Assert.Equal(blockers, await BlockersAsync(after, Company, Jan(1), Jan(31)));
        Assert.Equal(expected, Text(await after.StreamsAsync(Ct)));

        // The rows go on from there.
        foreach (var (item, location) in new[] { (Sw, Plant), (K, Plant), (K, Plant), (K, Shop) })
        {
            await OkAsync(after, new AdjustCost(Id(), item, location));
        }

        var left = AssertTheRowsAreTheScan(Company, await after.StreamsAsync(Ct), await after.ReadLogAsync(Ct));
        Assert.Equal(Blockers(left, Jan(31)), await BlockersAsync(after, Company, Jan(1), Jan(31)));
        Assert.Equal(Text(await after.ReplayAsync(Ct)), Text(await after.StreamsAsync(Ct)));
    }

    [Fact]
    public async Task Two_batches_that_notify_two_items_at_the_same_time_are_both_listed()
    {
        // [SCENARIO] Late costs of a kit's order and of a machine's order. The kit's batch is decided; the machine's commits on
        // another app server before it takes its locks. Each sends its finished item a first notice, so both write the
        // company's one row of notices.
        var (h, kits, _) = TwoOrders();
        h.Start();
        var machines = OrderNo(h.Run(CreateOrder(M, 1m, Nov(2))));
        h.Run(Release(machines, Nov(2)));
        h.Run(Consume(machines, Nov(3), Comp(1, 2m), Comp(2, 1m, serial: "C-1")));
        h.Run(Time(machines, Nov(3), Op(10, 14m)));
        h.Run(OutputSerial(machines, Nov(4), "SN-1"));
        h.Stop();
        h.Run(Consume(kits, Nov(10), Comp(1, 10m)));
        h.Run(new AdjustCost(Id(), Sw, Plant));
        h.Run(Time(machines, Nov(10), Op(10, 1m)));
        Assert.DoesNotContain(Left(Company, h.Kernel.Streams()), l => l.EndsWith("notice", StringComparison.Ordinal));
        var database = await postgres.CreateDatabaseAsync();
        await using var other = await StartAsync(database);
        await RepeatAsync(other, h.Kernel);
        var batch = new AdjustProductionCost(Id(), kits);
        var met = 0;
        await using var pg = await StartAsync(database, new KernelTestHooks
        {
            BetweenPhases = async (plan, attempt, _) =>
            {
                if (plan.PlanId == batch.CommandId && attempt == 0)
                {
                    met++;
                    await OkAsync(other, new AdjustProductionCost(Id(), machines));
                    Assert.Equal(["MACHINE:PLANT 1/1 notice"], Left(Company, await other.StreamsAsync(Ct)));
                }
            },
        });

        await OkAsync(pg, batch);

        Assert.Equal(1, met);
        Assert.Equal(["KIT:PLANT 3/3 notice", "MACHINE:PLANT 1/1 notice"], Left(Company, await pg.StreamsAsync(Ct)));
        var scan = AssertTheRowsAreTheScan(Company, await pg.StreamsAsync(Ct), await pg.ReadLogAsync(Ct));
        Assert.Equal(Blockers(scan, Nov(30)), await BlockersAsync(pg, Company, Nov(1), Nov(30)));
        Assert.Equal(Text(await pg.ReplayAsync(Ct)), Text(await pg.StreamsAsync(Ct)));
    }
}
