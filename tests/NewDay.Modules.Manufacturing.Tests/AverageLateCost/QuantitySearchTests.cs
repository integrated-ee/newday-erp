using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using Npgsql;
using static NewDay.Modules.Manufacturing.Tests.AverageLateCost.AverageLateCostKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReversalAfterLateCost.LateCostBackPostgresTests;

namespace NewDay.Modules.Manufacturing.Tests.AverageLateCost;

/// <summary>
/// COST136 (review of #923): lines costed before #923 do not say what was on hand after them. The search for it, forward to a line that
/// does or to the pool, stays within a batch's 500 lines like the pass it is for, however many old lines there are.
/// </summary>
public sealed class QuantitySearchTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    /// <summary>
    /// SHOP has 1 WIDGET of its own before 2 come from PLANT, so what was on hand before the transfer is asked for. Then 1,201 lines: 400 in, 300 out,
    /// 400 in, 101 out.
    /// </summary>
    /// <param name="last">The lines of the last issue.</param>
    private static Command[] Old(int last = 101) =>
    [
        .. Widgets(), StockIn(Nov(27), Shop, RLine(W, 1m, 8.00m)), Move(Plant, Shop, Nov(28), 2m),
        StockIn(Nov(29), Shop, [.. Enumerable.Repeat(RLine(W, 1m, 8.00m), 400)]), StockOut(Nov(29), Shop, [.. Enumerable.Repeat(ILine(W, 1m), 300)]),
        StockIn(Nov(30), Shop, [.. Enumerable.Repeat(RLine(W, 1m, 8.00m), 400)]), StockOut(Nov(30), Shop, [.. Enumerable.Repeat(ILine(W, 1m), last)]),
    ];

    private static void Forget(InMemoryKernel kernel)
    {
        for (long version = 1; kernel.State<StockMovementRow>(InventoryStreams.Movement(Company, W, Shop, version)) is { } movement; version++)
        {
            for (var line = 1; line <= movement.Lines.Count; line++)
            {
                var name = InventoryStreams.CostMovement(Company, W, Shop, version, line);
                kernel.SeedRecord(name, kernel.State<CostMovementRow>(name)! with { OnHand = null });
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void COST136_a_late_cost_in_old_books_reads_no_more_than_a_batch_at_a_time(int after)
    {
        // [SCENARIO] COST136: the old lines are the last ones, or new ones follow (the search ends at the first of them).
        string[] Booked(bool old)
        {
            var h = NewHarness(Old());
            if (old)
            {
                Forget(h.Kernel);
            }

            for (var i = 0; i < after; i++)
            {
                h.Run(StockIn(Dec(1), Shop, RLine(W, 1m, 8.00m)));
            }

            foreach (var (invoice, amount) in new[] { ("F-1", 600.00m), ("F-2", 60.00m) })
            {
                h.StopCosting();
                h.Run(Freight(Dec(5), invoice, amount));
                h.Run(new AdjustCost(Id(), W, Plant));
                var batches = 0;
                do
                {
                    Assert.InRange(PageKit.Names(h.RunSimulated(new AdjustCost(Id(), W, Shop))).Count, 1, 1_600);
                    Assert.InRange(++batches, 1, 20);
                }
                while (h.Kernel.State<CostState>(InventoryStreams.Cost(Company, W, Shop))!.Forwarding.Count > 0);
                h.StartCosting();
            }

            var (quantity, value) = PoolAsync(h.Kernel, W, Shop).GetAwaiter().GetResult();
            Assert.Equal((402m + after, StockBalance(h.Kernel, InventoryAccount, W, Shop)), (quantity, value));
            return Balances(JournalOf(h));
        }

        Assert.Equal(Booked(old: false), Booked(old: true));
    }

    [Theory]
    [InlineData(101)]
    [InlineData(399)]
    public async Task COST136_the_costing_service_ends_a_search_that_takes_several_batches(int last)
    {
        // [SCENARIO] COST136, by the service. While it searches, the item waits at the same line from one page to the next. The ids of the pages
        // still differ: a page with the id of the one before is taken for that one sent again, and changes nothing. With 399 there are 1,500
        // lines from the transfer on: the third batch ends as the search does, and the item waits at that line once more, with the quantity.
        var h = NewHarness(Old(last));
        Forget(h.Kernel);
        h.StopCosting();
        h.Run(Freight(Dec(5), "F-1", 600.00m));
        var sent = 0;
        var service = new CostingWorker(h.Kernel, h.Kernel, TestContexts.Default.Tenant)
        {
            BeforeStep = _ => ++sent <= 40 ? Task.CompletedTask : throw new InvalidOperationException("The costing service does not end."),
        };
        for (var i = 0; i < h.Kernel.Log.Count; i++)
        {
            await service.HandleAsync(h.Kernel.Log[i], Ct);
        }

        Assert.Empty(h.Kernel.State<CostState>(InventoryStreams.Cost(Company, W, Shop))!.Forwarding);
        Assert.Equal((503m - last, StockBalance(h.Kernel, InventoryAccount, W, Shop)), await PoolAsync(h.Kernel, W, Shop));
    }

    [Fact]
    public async Task On_PostgreSQL_COST136_a_low_limit_of_names_does_not_stop_the_item()
    {
        // [SCENARIO] COST136 on PostgreSQL. Searching all 1,201 lines and taking 500 of them again in one plan needs about 2,300 names.
        var database = await postgres.CreateDatabaseAsync();
        await using (var server = await Server.StartAsync(database))
        {
            await server.RunAsync([.. Givens(), .. GStockM2(), .. Old()]);
        }

        await using (var source = NpgsqlDataSource.Create(database))
        await using (var strip = source.CreateCommand("UPDATE stream SET state = state - 'onHand' WHERE state ? 'onHand'"))
        {
            Assert.True(await strip.ExecuteNonQueryAsync(Ct) > 1_200);
        }

        var context = TestContexts.Default;
        await using var limited = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions { Time = new FixedClock(ClockNow), MaxPlanFootprint = 1_600 }, Ct);
        async Task RunAsync(Command command)
        {
            var result = await limited.ExecuteAsync(context, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        }

        await RunAsync(Freight(Dec(5), "F-1", 600.00m));
        await RunAsync(new AdjustCost(Id(), W, Plant));
        CostState? state;
        var batches = 0;
        do
        {
            await RunAsync(new AdjustCost(Id(), W, Shop));
            state = await limited.ReadCommittedAsync(context, r => r.Get<CostState>(InventoryStreams.Cost(context.Company, W, Shop)), Ct);
            Assert.InRange(++batches, 1, 20);
        }
        while (state!.Forwarding.Count > 0);

        var journal = (await limited.ReadJournalAsync(Ct)).Select(e => e.Entry).ToArray();
        Assert.Equal((402m, Sum(journal, InventoryAccount, new StockRef(W, Shop))), (state.PoolQuantity, state.PoolValue));
    }
}
