using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using Npgsql;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReversalAfterLateCost.LateCostBackKit;
using static NewDay.Modules.Manufacturing.Tests.ReversalAfterLateCost.LateCostBackOldBooksTests;

namespace NewDay.Modules.Manufacturing.Tests.ReversalAfterLateCost;

/// <summary>
/// Found in the second review of #911 (COST95): what a late cost on an average item reads does not grow with the movements booked
/// between the receipt and the charge. The bound is the plan footprint: with a limit of <see cref="Names"/> distinct names a
/// <c>cost.adjust</c> that read the <see cref="Movements"/> movements would be refused <c>kernel.plan-too-large</c>. Needs Docker.
/// </summary>
public sealed class LateCostReadBoundTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private const int Names = 150;
    private const int Movements = 200;

    private static readonly CommandContext Ctx = TestContexts.Default;

    [Fact]
    public async Task COST95_in_new_books_a_late_cost_does_not_read_past_the_goods_it_is_for()
    {
        // [SCENARIO] COST95. All 10 WIDGET go to SHOP and stay there: the normal state of a transfer, not a trace of old books.
        var database = await postgres.CreateDatabaseAsync();
        await using (var kernel = await OpenAsync(database))
        {
            await RunAsync(kernel, [.. Givens(), .. GStockM2(), .. BoughtGoods(), new PostStockTransfer(Id(), Nov(5), Plant, Shop, [new StockTransferLine(W, 10m)])]);
            await ReceiveAsync(kernel);
            Assert.Equal(1, await ListedFromAsync(kernel));
        }

        await using var limited = await OpenAsync(database, Names);
        await RunAsync(limited, [Freight(W, "F-1", Nov(10))]);
        await RunAsync(limited, [Freight(W, "F-2", Nov(10))]);
        Assert.Equal(30.00m, await StockAsync(limited, Shop));
        Assert.Equal(Movements * 2.00m, await StockAsync(limited, Plant));
    }

    [Fact]
    public async Task COST95_in_old_books_the_movements_costed_since_the_upgrade_are_not_read()
    {
        // [SCENARIO] COST95. COST93's books: all 10 WIDGET to SHOP and back before the fix; after it they are issued, and 200
        // movements follow.
        var database = await LoadAsync(postgres);
        long first;
        await using (var kernel = await OpenAsync(database))
        {
            await CostAsync(kernel);
            Assert.Null(await ListedFromAsync(kernel));
            first = (await CostStateAsync(kernel))!.Position + 1;
            await RunAsync(kernel, [StockOut(Nov(8), Plant, ILine(W, 10m))]);
            await ReceiveAsync(kernel);
            Assert.Equal(first, await ListedFromAsync(kernel));
        }

        await using var limited = await OpenAsync(database, Names);
        await RunAsync(limited, [Freight(W, "F-1", Nov(10))]);
        await RunAsync(limited, [Freight(W, "F-2", Nov(10))]);
        Assert.Equal((Movements * 2.00m, 0m, 30.00m), await BooksAsync(limited));
        Assert.True(await ListedFromAsync(limited) < first);
    }

    [Fact]
    public async Task COST95_a_long_history_of_before_the_fix_is_read_once()
    {
        // [SCENARIO] COST95. The 200 movements are made old: what #911 records about them is taken out of the cost stream's
        // state, so cost.adjust sees the books as main wrote them. The first late cost has to read them, and the limit refuses it (the named limit); with
        // the limit raised it commits, and the next one commits under the old limit.
        var database = await LoadAsync(postgres);
        await using (var kernel = await OpenAsync(database))
        {
            await CostAsync(kernel);
            await RunAsync(kernel, [StockOut(Nov(8), Plant, ILine(W, 10m))]);
            await ReceiveAsync(kernel);
        }

        await using (var source = NpgsqlDataSource.Create(database))
        await using (var old = source.CreateCommand("UPDATE stream SET state = state - 'backListedFrom' WHERE state ? 'backListedFrom'"))
        {
            Assert.Equal(1, await old.ExecuteNonQueryAsync(Ct));
        }

        await using (var limited = await OpenAsync(database, Names))
        {
            Assert.Null(await ListedFromAsync(limited));
            await PostAsync(limited, Freight(W, "F-1", Nov(10)));
            var refused = await limited.ExecuteAsync(Ctx, CommandPlan.Of(new AdjustCost(Id(), W, Plant)), Ct);
            Assert.Contains(refused.Errors, e => e.Code == KernelErrorCodes.PlanTooLarge);
        }

        await using (var raised = await OpenAsync(database))
        {
            await RunAsync(raised, [new AdjustCost(Id(), W, Plant)]);
            Assert.Equal((Movements * 2.00m, 0m, 25.00m), await BooksAsync(raised));
        }

        await using var again = await OpenAsync(database, Names);
        await RunAsync(again, [Freight(W, "F-2", Nov(10))]);
        Assert.Equal((Movements * 2.00m, 0m, 30.00m), await BooksAsync(again));
    }

    /// <summary>200 receipts of 1 WIDGET at 2.00, each its own movement, on the days before the charge.</summary>
    private static Task ReceiveAsync(PostgresKernel kernel) =>
        RunAsync(kernel, [.. Enumerable.Range(0, Movements).Select(_ => StockIn(Nov(9), Plant, RLine(W, 1m, 2.00m)))]);

    private static Task<PostgresKernel> OpenAsync(string database, int names = CommandPlan.DefaultMaxPlanFootprint) =>
        PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions { Time = new FixedClock(ClockNow), MaxPlanFootprint = names }, Ct);

    private static async Task RunAsync(PostgresKernel kernel, IEnumerable<Command> commands)
    {
        foreach (var command in commands)
        {
            await PostAsync(kernel, command);
        }

        await CostAsync(kernel);

        // The worker leaves a refused cost.adjust pending without a word, and the balances alone may not show it.
        foreach (var location in new[] { Plant, Shop })
        {
            var up = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(new AdjustCost(Id(), W, location)), Ct);
            Assert.Equal(InventoryErrors.CostUpToDate, Assert.Single(up.Errors).Code);
        }
    }

    private static async Task PostAsync(PostgresKernel kernel, Command command)
    {
        var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
    }

    private static Task<CostState?> CostStateAsync(PostgresKernel kernel) =>
        kernel.ReadCommittedAsync(Ctx, r => r.Get<CostState>(InventoryStreams.Cost(Ctx.Company, W, Plant)), Ct);

    private static async Task<long?> ListedFromAsync(PostgresKernel kernel) => (await CostStateAsync(kernel))!.BackListedFrom;

    /// <summary>WIDGET at PLANT and at SHOP, and what the 10 that were issued cost.</summary>
    private static async Task<(decimal Plant, decimal Shop, decimal Issued)> BooksAsync(PostgresKernel kernel) =>
    (
        await StockAsync(kernel, Plant), await StockAsync(kernel, Shop),
        (await kernel.ReadJournalAsync(Ct)).Where(e => e.Entry.Lines.Any(l => l.Stock == new StockRef(W, Plant) && l.Amount.Amount < 0m))
            .SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && l.Account == Adjustment).Sum(l => l.Amount.Amount)
    );

    private static async Task<decimal> StockAsync(PostgresKernel kernel, string location) =>
        (await kernel.ReadJournalAsync(Ct)).SelectMany(e => e.Entry.Lines)
            .Where(l => l.Ledger is null && l.Account == InventoryAccount && l.Stock == new StockRef(W, location)).Sum(l => l.Amount.Amount);
}
