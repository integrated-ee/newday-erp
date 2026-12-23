using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.ForwardingPages;

/// <summary>
/// #1005: a late cost on a FIFO layer goes on to everything that took goods from it (its takes), 1,000 takes per batch
/// (docs/specs/manufacturing.md, *Forwarding is paged*): however many layers the batch reaches and wherever the goods went. One
/// command may touch 5,000 names. A batch that needs more is refused at every event, so the item is never costed again and its
/// month does not close. The PostgreSQL half needs Docker.
/// </summary>
public sealed class ManyTakesTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private const string Long = "LONG";
    private const string Gadget = "GADGET";

    /// <summary>GADGET (FIFO, actual cost) is made of 1 LONG.</summary>
    private static Command[] MadeOfLong => GadgetOf(CostingMethod.Fifo);

    private static Command[] GadgetOf(CostingMethod method) => [Item(Gadget, "Gadget", "PCS", Products, method), Bom(Gadget, V1Code, Nov(1), Line(Long, 1m)), Certify(Gadget, V1Code)];

    private static readonly CommandContext Ctx = TestContexts.Default;

    /// <summary>A company on one of the kernels. Its costing services run when a test starts them.</summary>
    private sealed record World(
        IKernel Kernel,
        ICommittedReads Reads,
        Func<Task<IReadOnlyList<RecordedEvent>>> Log,
        Func<Task<IReadOnlyDictionary<StreamId, StreamSnapshot>>> Streams,
        Func<Task<JournalEntry[]>> Journal) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Kernel is IAsyncDisposable kernel ? kernel.DisposeAsync() : ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData(4, 500, false)]
    [InlineData(6, 500, false)]
    [InlineData(3, 1000, false)]
    [InlineData(3, 2000, false)]
    [InlineData(6, 500, true)]
    public async Task Freight_on_several_lines_of_a_receipt_reaches_every_issue(int lines, int issues, bool postgreSql)
    {
        // [SCENARIO] #1005. Each receipt line is a layer and is issued on lines of 1. One invoice brings freight for all of them: that is
        // one movement, so no one can cost it in parts.
        await using var world = await CompanyAsync(postgreSql, Received(lines, issues, Issued(Plant, lines * issues)));
        await ServeAsync(world);
        var expense = await BalanceAsync(world, Adjustment);

        await RunAsync(world, Freight(lines, issues));
        await ServeAsync(world);

        await AssertSharesAsync(world, Plant, lines * Late(issues), lines * issues);
        Assert.Equal((lines * Late(issues), 0m), (await BalanceAsync(world, Adjustment) - expense, await OnHandAsync(world, Plant)));
        await AssertDoneAsync(world);
    }

    [Fact]
    public async Task Pages_of_several_layers_that_wait_at_once_are_passed_on()
    {
        // [SCENARIO] #1005 with #976. A person costs three late costs one by one, and each leaves a page of 1,000. A page goes on with
        // every layer that waits.
        await using var world = await CompanyAsync(false, Received(3, 2000, Issued(Plant, 6000)));
        await ServeAsync(world);
        var expense = await BalanceAsync(world, Adjustment);
        foreach (var line in new[] { 1, 2, 3 })
        {
            await RunAsync(world, ChargeInvoice(V4, $"F-{line}", Nov(10), "GR-5", line, Late(2000)));
            var version = (await world.Streams())[InventoryStreams.Stock(Company, Long, Plant)].Version;
            await RunAsync(world, new AdjustCost(Id(), Long, Plant, version, version));
        }

        Assert.Equal(3, ((CostState)(await world.Streams())[InventoryStreams.Cost(Company, Long, Plant)].State!).Forwarding.Count);
        await ServeAsync(world);

        await AssertSharesAsync(world, Plant, 3 * Late(2000), 6000);
        Assert.Equal((3 * Late(2000), 0m), (await BalanceAsync(world, Adjustment) - expense, await OnHandAsync(world, Plant)));
        await AssertDoneAsync(world);
    }

    [Fact]
    public async Task Freight_on_a_receipt_that_a_thousand_orders_used_reaches_every_order()
    {
        // [SCENARIO] #1005. A small part: each order takes 1 of the receipt with a document of its own, and gets a notice of its own.
        await using var world = await CompanyAsync(false, Received(1, 1000, MadeOfLong));
        for (var i = 0; i < 1000; i++)
        {
            var order = OrderNo(await RunAsync(world, CreateOrder(Gadget, 1m, Nov(3))));
            await RunAsync(world, Release(order, Nov(3)));
            await RunAsync(world, Consume(order, Nov(4), Comp(1, 1m)));
        }

        await ServeAsync(world);
        await RunAsync(world, Freight(1, 1000));
        await ServeAsync(world);

        await AssertSharesAsync(world, Plant, Late(1000), 1000);
        Assert.Equal((2000m + Late(1000), 0m), (await BalanceAsync(world, Wip), await OnHandAsync(world, Plant)));
        var orders = (await world.Streams()).Values.Select(s => s.State).OfType<ProductionCostState>().ToArray();
        Assert.Equal((1000, 2000m + Late(1000)), (orders.Length, orders.Sum(o => o.Charged)));
        await AssertDoneAsync(world);
    }

    [Fact]
    public async Task Freight_on_a_receipt_that_one_order_took_piece_by_piece_reaches_the_order()
    {
        // [SCENARIO] #1005. One order takes 3,000 on lines of 1. The item passes the freight on in three pages and sends the order a notice
        // of 1,000 lines with each. The order gets the three together.
        await using var world = await CompanyAsync(false, Received(1, 3000, MadeOfLong));
        var order = OrderNo(await RunAsync(world, CreateOrder(Gadget, 3000m, Nov(3))));
        await RunAsync(world, Release(order, Nov(3)));
        for (var i = 0; i < 6; i++)
        {
            await RunAsync(world, Consume(order, Nov(4), [.. Enumerable.Repeat(Comp(1, 1m), 500)]));
        }

        await ServeAsync(world);
        await RunAsync(world, Freight(1, 3000));
        await ServeAsync(world);

        await AssertSharesAsync(world, Plant, Late(3000), 3000);
        Assert.Equal((6000m + Late(3000), 0m), (await BalanceAsync(world, Wip), await OnHandAsync(world, Plant)));
        Assert.Equal(6000m + Late(3000), Assert.Single((await world.Streams()).Values.Select(s => s.State).OfType<ProductionCostState>()).Charged);
        await AssertDoneAsync(world);
    }

    [Fact]
    public async Task Freight_on_a_material_reaches_what_was_issued_of_every_order_that_used_it()
    {
        // [SCENARIO] #1005. 100 orders made 30 each, and all of it is issued on lines of 1. Every order sends the item a notice of the same
        // date, and the item applies them in one batch.
        await using var world = await CompanyAsync(false, Received(1, 3000, MadeOfLong));
        for (var i = 0; i < 100; i++)
        {
            var order = OrderNo(await RunAsync(world, CreateOrder(Gadget, 30m, Nov(3))));
            await RunAsync(world, Release(order, Nov(3)));
            await RunAsync(world, Consume(order, Nov(4), Comp(1, 30m)));
            await RunAsync(world, Output(order, Nov(4), 30m));
        }

        foreach (var issue in Issued(Plant, 3000, item: Gadget))
        {
            await RunAsync(world, issue);
        }

        await ServeAsync(world);
        var expense = await BalanceAsync(world, Adjustment);

        await RunAsync(world, Freight(1, 3000));
        await ServeAsync(world);

        await AssertSharesAsync(world, Plant, Late(3000), 100);
        await AssertSharesAsync(world, Plant, Late(3000), 3000, Gadget);
        Assert.Equal(
            (Late(3000), 0m, 0m, 0m),
            (await BalanceAsync(world, Adjustment) - expense, await OnHandAsync(world, Plant), await BalanceAsync(world, Wip), await BalanceAsync(world, FinishedGoods)));
        await AssertDoneAsync(world, Gadget);
    }

    [Theory]
    [InlineData(CostingMethod.Fifo, false)]
    [InlineData(CostingMethod.Fifo, true)]
    [InlineData(CostingMethod.Average, true)]
    public async Task Freight_on_the_material_of_3000_single_pieces_reaches_each_of_them(CostingMethod method, bool issued)
    {
        // [SCENARIO] #1005. One order makes 3,000 and puts them out on lines of 1. The freight on its material changes the cost of every
        // piece, and the order tells the item so with a line for each.
        await using var world = await PiecesAsync(method, issued);
        await ServeAsync(world);
        var expense = await BalanceAsync(world, Adjustment);

        await RunAsync(world, Freight(1, 3000));
        await ServeAsync(world);

        await AssertPiecesAsync(world, method, issued, expense);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Freight_on_a_receipt_that_was_moved_on_many_lines_follows_the_goods(bool issued)
    {
        // [SCENARIO] #1005. 3,000 go from PLANT to SHOP on lines of 1, each a layer there, and stay or are issued on lines of 1. PLANT passes
        // the freight on in three pages and sends SHOP a notice with each. SHOP gets the three together.
        Command[] moved = [.. Enumerable.Repeat(0, 6).Select(_ => new PostStockTransfer(Id(), Nov(3), Plant, Shop, [.. Enumerable.Repeat(new StockTransferLine(Long, 1m), 500)]))];
        await using var world = await CompanyAsync(false, Received(1, 3000, [.. moved, .. issued ? Issued(Shop, 3000) : []]));
        await ServeAsync(world);
        var expense = await BalanceAsync(world, Adjustment);

        await RunAsync(world, Freight(1, 3000));
        await ServeAsync(world);

        await AssertSharesAsync(world, Plant, Late(3000), 3000);
        await AssertSharesAsync(world, Shop, Late(3000), issued ? 3000 : 0);
        Assert.Equal(
            (issued ? Late(3000) : 0m, 0m, issued ? 0m : 6000m + Late(3000)),
            (await BalanceAsync(world, Adjustment) - expense, await OnHandAsync(world, Plant), await OnHandAsync(world, Shop)));
        await AssertDoneAsync(world);
    }

    [Fact]
    public async Task Freight_on_goods_that_came_back_and_were_issued_again_reaches_the_second_issue()
    {
        // [SCENARIO] #1005. 1,000 are issued on lines of 1, both issues are reversed, so each piece is a layer of its own, and they are
        // issued again.
        await using var world = await CompanyAsync(
            false,
            Received(1, 1000, [.. Issued(Plant, 1000), new ReverseStockDocument(Id(), "ST-3", Nov(6)), new ReverseStockDocument(Id(), "ST-4", Nov(6)), .. Issued(Plant, 1000, day: 7)]));
        await ServeAsync(world);
        var expense = await BalanceAsync(world, Adjustment);

        await RunAsync(world, Freight(1, 1000));
        await ServeAsync(world);

        // The receipt's takes have the freight, and so have those of the layers the goods came back as.
        await AssertSharesAsync(world, Plant, 2 * Late(1000), 2000);
        Assert.Equal((Late(1000), 0m), (await BalanceAsync(world, Adjustment) - expense, await OnHandAsync(world, Plant)));
        await AssertDoneAsync(world);
    }

    /// <summary>An order that made 3,000 GADGET of 3,000 LONG and put them out on lines of 1. They are still there, or issued on lines of 1.</summary>
    private async Task<World> PiecesAsync(CostingMethod method, bool issued)
    {
        var world = await CompanyAsync(false, Received(1, 3000, GadgetOf(method)));
        var order = OrderNo(await RunAsync(world, CreateOrder(Gadget, 3000m, Nov(3))));
        await RunAsync(world, Release(order, Nov(3)));
        await RunAsync(world, Consume(order, Nov(4), Comp(1, 3000m)));
        for (var i = 0; i < 6; i++)
        {
            await RunAsync(world, OutputLines(order, Nov(4), [.. Enumerable.Repeat(new ProductionOutputLine(1m), 500)]));
        }

        foreach (var issue in issued ? Issued(Plant, 3000, item: Gadget) : [])
        {
            await RunAsync(world, issue);
        }

        return world;
    }

    /// <summary>The 30.07 of freight went through the order to every piece, and on with those that were issued.</summary>
    private static async Task AssertPiecesAsync(World world, CostingMethod method, bool issued, decimal expense)
    {
        await AssertSharesAsync(world, Plant, Late(3000), 1);
        if (method == CostingMethod.Fifo)
        {
            await AssertSharesAsync(world, Plant, Late(3000), issued ? 3000 : 0, Gadget);
        }

        Assert.Equal(
            (issued ? Late(3000) : 0m, 0m, 0m, issued ? 0m : 6000m + Late(3000)),
            (await BalanceAsync(world, Adjustment) - expense, await OnHandAsync(world, Plant), await BalanceAsync(world, Wip), await BalanceAsync(world, FinishedGoods)));
        await AssertDoneAsync(world, Gadget);
    }

    /// <summary>What a layer of <paramref name="pieces"/> gets: 0.01 for each, and 0.07 more, which only some of them get.</summary>
    private static decimal Late(int pieces) => (pieces * 0.01m) + 0.07m;

    /// <summary>LONG (FIFO, late-cost rule 2) at 2.00: GR-5 brings <paramref name="lines"/> lines of <paramref name="pieces"/> to PLANT.</summary>
    private static Command[] Received(int lines, int pieces, Command[] then) =>
    [
        CreateV4(), LateCostRule(2, Nov(1)), Item(Long, "Many takes", "PCS", Goods, CostingMethod.Fifo),
        Po(V1, Nov(2), Plant, [.. Enumerable.Repeat(PoLine(Long, pieces, 2.00m), lines)]), IssuePo("PO-4"),
        Receive("PO-4", Nov(2), [.. Enumerable.Range(1, lines).Select(l => RcLine(l, pieces))]),
        .. then,
    ];

    /// <summary>Issues of 500 lines of 1.</summary>
    private static Command[] Issued(string location, int pieces, int day = 5, string item = Long) =>
        [.. Enumerable.Repeat(0, pieces / 500).Select(_ => StockOut(Nov(day), location, [.. Enumerable.Repeat(ILine(item, 1m), 500)]))];

    /// <summary>One freight invoice of 10 Nov with a line for each line of GR-5.</summary>
    private static PostPurchaseInvoice Freight(int lines, int pieces) => new(
        Id(), V4, "F-1", Nov(10), Nov(10), [.. Enumerable.Range(1, lines).Select(l => new PurchaseLine("Freight", 1m, Late(pieces), Account: null).WithCharge("GR-5", l))]);

    private async Task<World> CompanyAsync(bool postgreSql, Command[] goods)
    {
        World world;
        if (postgreSql)
        {
            var kernel = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), TestModules(), new PostgresKernelOptions { Time = new FixedClock(ClockNow) }, Ct);
            world = new World(
                kernel, kernel, () => kernel.ReadLogAsync(Ct), () => kernel.StreamsAsync(Ct), async () => [.. (await kernel.ReadJournalAsync(Ct)).Select(e => e.Entry)]);
        }
        else
        {
            var kernel = ClockedKernel([]);
            world = new World(
                kernel, kernel, () => Task.FromResult(kernel.Log), () => Task.FromResult(kernel.Streams()), () => Task.FromResult(kernel.Journal.Select(e => e.Entry).ToArray()));
        }

        foreach (var command in (Command[])[.. Givens(), .. GStockM2(), .. goods])
        {
            await RunAsync(world, command);
        }

        return world;
    }

    private static async Task<ExecutionResult> RunAsync(World world, Command command)
    {
        var result = await world.Kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        return result;
    }

    /// <summary>
    /// Both costing services, started now: they read every event, also those of their own batches. None of the batches is refused, and
    /// none passes a late cost on to more than 1,000 takes.
    /// </summary>
    private static async Task ServeAsync(World world)
    {
        var (costing, production) = (new CostingWorker(world.Kernel, world.Reads, Ctx.Tenant), new ProductionCostingWorker(world.Kernel, world.Reads, Ctx.Tenant));
        var sent = new List<(string Of, CostBatchOutcome Outcome, string? Error)>();
        var delivered = 0;
        for (var log = await world.Log(); delivered < log.Count; log = await world.Log())
        {
            for (; delivered < log.Count; delivered++)
            {
                sent.AddRange((await costing.HandleAsync(log[delivered], Ct)).Select(a => ($"{a.ItemNo} at {a.LocationCode}", a.Outcome, a.Error?.Code)));
                sent.AddRange((await production.HandleAsync(log[delivered], Ct)).Select(a => (a.OrderNo, a.Outcome, a.Error?.Code)));
            }
        }

        var refused = sent.Where(a => a.Outcome == CostBatchOutcome.Refused).Select(a => $"{a.Of}: {a.Error}").ToArray();
        Assert.True(refused.Length == 0, $"{refused.Length} of {sent.Count} batches are refused ({string.Join(", ", refused.Distinct())}).");
        Assert.DoesNotContain((await world.Log()).Select(e => e.Event).OfType<CostApplied>().Select(a => a.Shares.Count), takes => takes > 1000);
    }

    /// <summary>
    /// The item's layers at the location got <paramref name="late"/> in all, and each of their <paramref name="takes"/> takes has its part
    /// of its layer's R: round(R × T_j / in) − round(R × T_(j−1) / in), whatever page it came with.
    /// </summary>
    private static async Task AssertSharesAsync(World world, string location, decimal late, int takes, string item = Long)
    {
        var states = (await world.Streams()).Values.Select(s => s.State).ToArray();
        var layers = states.OfType<CostLayerState>().Where(l => l.ItemNo == item && l.LocationCode == location).ToDictionary(l => (l.Version, l.Line));
        var taken = states.OfType<CostTakeState>().Where(t => t.ItemNo == item && t.LocationCode == location).ToArray();
        Assert.Equal((late, takes), (layers.Values.Sum(l => l.Revaluation), taken.Length));
        foreach (var take in taken)
        {
            var layer = layers[(take.LayerVersion, take.LayerLine)];
            var share = Round2(layer.Revaluation * take.Cumulative / layer.QuantityIn) - Round2(layer.Revaluation * (take.Cumulative - take.Quantity) / layer.QuantityIn);
            Assert.Equal((take.LayerVersion, take.LayerLine, take.N, share), (take.LayerVersion, take.LayerLine, take.N, take.ShareForwarded));
        }
    }

    /// <summary>Nothing is left to cost: services started again post nothing, <c>cost.adjust</c> finds nothing and November closes.</summary>
    private static async Task AssertDoneAsync(World world, string item = Long)
    {
        var (events, entries) = ((await world.Log()).Count, (await world.Journal()).Length);
        await ServeAsync(world);
        Assert.Equal((events, entries), ((await world.Log()).Count, (await world.Journal()).Length));
        foreach (var location in new[] { Plant, Shop })
        {
            var last = await world.Kernel.ExecuteAsync(Ctx, CommandPlan.Of(new AdjustCost(Id(), item, location)), Ct);
            Assert.Equal(InventoryErrors.CostUpToDate, Assert.Single(last.Errors).Code);
        }

        var closed = await world.Kernel.ExecuteAsync(Ctx, CommandPlan.Of(new ClosePeriod(Id(), Nov(1))), Ct);
        Assert.True(closed.Committed, Json(closed.Errors));
    }

    private static Task<decimal> OnHandAsync(World world, string location) => BalanceAsync(world, InventoryAccount, new StockRef(Long, location));

    private static async Task<decimal> BalanceAsync(World world, string account, StockRef? stock = null) =>
        (await world.Journal()).SelectMany(e => e.Lines).Where(l => l.Ledger is null && l.Account == account && (stock is null || l.Stock == stock)).Sum(l => l.Amount.Amount);
}
