using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReversalAfterLateCost.LateCostBackOldBooksTests;

namespace NewDay.Modules.Manufacturing.Tests.ForwardingByHand;

/// <summary>
/// #976: a late cost on a FIFO layer with more than 1,000 takes is passed on in pages (docs/specs/manufacturing.md, *Forwarding is
/// paged*). A <c>cost.adjust</c> given by hand, with versions or with sources, while a page still waits must not lose the rest: every
/// take gets its share, whoever sends the next batch. The PostgreSQL half needs Docker.
/// </summary>
public sealed class ForwardingByHandTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private const string Long = "LONG";
    private const int Takes = 1200;

    private static readonly CommandContext Ctx = TestContexts.Default;

    public enum ByHand
    {
        /// <summary>Versions: an issue, at the receipt's location.</summary>
        Issue,

        /// <summary>Versions: a late cost on another layer, at the receipt's location (there it is a movement).</summary>
        LateCost,

        /// <summary>Versions: an issue, at a location that got the goods by a transfer.</summary>
        IssueAfterTransfer,

        /// <summary>Sources: the notice of a late cost on another layer, at such a location.</summary>
        Notice,
    }

    /// <summary>A kernel of either kind, without a costing worker.</summary>
    /// <param name="Execute">Runs one command, whatever the outcome.</param>
    /// <param name="Streams">Every stream.</param>
    /// <param name="Journal">Every entry.</param>
    private sealed record World(
        Func<Command, Task<ExecutionResult>> Execute, Func<Task<IReadOnlyDictionary<StreamId, StreamSnapshot>>> Streams, Func<Task<JournalEntry[]>> Journal);

    [Theory]
    [InlineData(ByHand.Issue, true)]
    [InlineData(ByHand.LateCost, true)]
    [InlineData(ByHand.IssueAfterTransfer, true)]
    [InlineData(ByHand.Notice, true)]
    [InlineData(ByHand.Issue, false)]
    [InlineData(ByHand.LateCost, false)]
    [InlineData(ByHand.IssueAfterTransfer, false)]
    [InlineData(ByHand.Notice, false)]
    public async Task A_cost_adjust_by_hand_keeps_the_late_cost_that_still_waits(ByHand what, bool given)
    {
        // [SCENARIO] #976 in memory. Without the batch given by hand, cost.adjust picks the work itself: that never lost anything.
        var h = NewHarness(Goods(what));
        h.StopCosting();
        await ScenarioAsync(
            what,
            new World(
                c => Task.FromResult(h.Execute(c)),
                () => Task.FromResult<IReadOnlyDictionary<StreamId, StreamSnapshot>>(h.Kernel.Streams().ToDictionary(s => s.Key, s => s.Value)),
                () => Task.FromResult(h.Kernel.Journal.Select(e => e.Entry).ToArray())),
            given);
        ReplayAssert.RebuildsIdenticalState(h.Kernel);
    }

    [Theory]
    [InlineData(ByHand.Issue)]
    [InlineData(ByHand.LateCost)]
    [InlineData(ByHand.IssueAfterTransfer)]
    [InlineData(ByHand.Notice)]
    public async Task On_PostgreSQL_a_cost_adjust_by_hand_keeps_the_late_cost_that_still_waits(ByHand what)
    {
        // [SCENARIO] #976 on PostgreSQL.
        await using var kernel = await PostgresKernel.CreateAsync(
            await postgres.CreateDatabaseAsync(), TestModules(), new PostgresKernelOptions { Time = new FixedClock(ClockNow) }, Ct);
        foreach (var command in (Command[])[.. Givens(), .. GStockM2(), .. Goods(what)])
        {
            var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        }

        await CostAsync(kernel);
        await ScenarioAsync(
            what,
            new World(
                async c => await kernel.ExecuteAsync(Ctx, CommandPlan.Of(c), Ct),
                async () => await kernel.StreamsAsync(Ct),
                async () => [.. (await kernel.ReadJournalAsync(Ct)).Select(e => e.Entry)]));
    }

    [Theory]
    [InlineData(ByHand.LateCost, false)]
    [InlineData(ByHand.Notice, false)]
    [InlineData(ByHand.LateCost, true)]
    [InlineData(ByHand.Notice, true)]
    public async Task A_batch_by_hand_that_leaves_a_page_of_its_own_keeps_the_one_that_waits(ByHand what, bool service)
    {
        // [SCENARIO] #976 in memory. The rest is passed on by the next batch given by hand, or by the costing service.
        var h = NewHarness(TwoLongLayers(what));
        h.StopCosting();
        var world = Of(h);
        var issued = await TwoPagesAsync(what, world);
        if (service)
        {
            h.StartCosting();
        }
        else
        {
            await RunAsync(world, new AdjustCost(Id(), Long, Moved(what) ? Shop : Plant));
        }

        await AssertPassedOnAsync(what, world, issued);
        ReplayAssert.RebuildsIdenticalState(h.Kernel);
    }

    [Theory]
    [InlineData(ByHand.LateCost)]
    [InlineData(ByHand.Notice)]
    public async Task On_PostgreSQL_a_batch_by_hand_that_leaves_a_page_of_its_own_keeps_the_one_that_waits(ByHand what)
    {
        // [SCENARIO] #976 on PostgreSQL. The costing service passes on the rest.
        await using var kernel = await PostgresKernel.CreateAsync(
            await postgres.CreateDatabaseAsync(), TestModules(), new PostgresKernelOptions { Time = new FixedClock(ClockNow) }, Ct);
        foreach (var command in (Command[])[.. Givens(), .. GStockM2(), .. TwoLongLayers(what)])
        {
            var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        }

        await CostAsync(kernel);
        var world = Of(kernel);
        var issued = await TwoPagesAsync(what, world);
        await CostAsync(kernel);
        await AssertPassedOnAsync(what, world, issued);
    }

    [Fact]
    public void What_is_left_of_a_late_cost_is_not_dated_before_it()
    {
        // [SCENARIO] #976: the 1,200 KIT of MO-1 are issued one by one. SCREW of 10 Dec adds 12.00, 0.01 for each, and 200 wait for
        // theirs. The batch given by hand then brings 12.00 of freight on MO-1's RESIN, dated 30 Nov. In November the 1,000 get
        // their part of the freight; the 200 get both in one amount, so in December.
        var h = NewHarness(
        [
            CreateV4(), LateCostRule(2, Nov(1)), CreateOrder(K, Takes, Nov(20)), Release("MO-1", Nov(20)),
            Consume("MO-1", Nov(25), Comp(2, 5m, lot: "L-R1")), Output("MO-1", Nov(25), Takes),
            .. Enumerable.Range(0, 3).Select(_ => StockOut(Nov(26), Plant, [.. Enumerable.Repeat(ILine(K, 1m), Takes / 3)])),
        ]);
        h.StopCosting();
        var before = h.Kernel.Journal.Count;
        h.Run(Consume("MO-1", Dec(10), Comp(1, 120m)));
        h.Run(new AdjustCost(Id(), K, Plant));
        Assert.Equal(Dec(10), Assert.Single(h.Kernel.State<CostState>(InventoryStreams.Cost(Company, K, Plant))!.Forwarding).Date);

        h.Run(ChargeInvoice(V4, "F-1", Nov(30), "GR-2", 1, 24.00m));
        h.Run(new AdjustCost(Id(), R, Plant));
        var newest = h.Kernel.State<CostInboxState>(InventoryM2Streams.CostInbox(Company, InventoryM2Streams.StockTarget(K, Plant)))!.Counter;
        h.Run(new AdjustCost(Id(), K, Plant, Sources: new CostNoticeRun(newest, newest)));
        h.Run(new AdjustCost(Id(), K, Plant));

        (DateOnly, decimal)[] expected = [(Nov(30), 10.00m), (Dec(10), 14.00m)];
        Assert.Equal(expected, h.Kernel.Journal.Skip(before)
            .SelectMany(e => e.Entry.Lines.Where(l => l.Ledger is null && l.Account == Adjustment).Select(l => (Date: e.Entry.PostingDate, l.Amount.Amount)))
            .GroupBy(l => l.Date).OrderBy(g => g.Key).Select(g => (g.Key, g.Sum(l => l.Amount))).ToArray());
    }

    private static bool Moved(ByHand what) => what is ByHand.IssueAfterTransfer or ByHand.Notice;

    /// <summary>
    /// Late-cost rule 2. LONG (FIFO): GR-5 brings 1,200 and 10 to PLANT at 2.00, two layers; both are moved to SHOP or stay. The 1,200
    /// are issued on lines of 1, so their layer has 1,200 takes. All of it is costed.
    /// </summary>
    private static Command[] Goods(ByHand what)
    {
        var location = Moved(what) ? Shop : Plant;
        Command[] transfers = Moved(what)
            ? [new PostStockTransfer(Id(), Nov(3), Plant, Shop, [new StockTransferLine(Long, Takes)]), new PostStockTransfer(Id(), Nov(3), Plant, Shop, [new StockTransferLine(Long, 10m)])]
            : [];
        return
        [
            CreateV4(), LateCostRule(2, Nov(1)), Item(Long, "Many takes", "PCS", ManufacturingTestData.Goods, CostingMethod.Fifo),
            Po(V1, Nov(2), Plant, PoLine(Long, Takes, 2.00m), PoLine(Long, 10m, 2.00m)), IssuePo("PO-4"), Receive("PO-4", Nov(2), RcLine(1, Takes), RcLine(2, 10m)),
            .. transfers, .. Enumerable.Range(0, 3).Select(_ => StockOut(Nov(5), location, [.. Enumerable.Repeat(ILine(Long, 1m), Takes / 3)])),
        ];
    }

    private static async Task ScenarioAsync(ByHand what, World world, bool given = true)
    {
        // Freight of 12.00 on the 1,200 is 0.01 for each take. By hand: after the first batch at the location 200 takes still wait.
        // Then the batch given by hand, with only its own version or notice; then cost.adjust until nothing is left.
        var location = Moved(what) ? Shop : Plant;
        var issued = await BalanceAsync(world, Adjustment);
        await RunAsync(world, Freight("F-1", Nov(10), 1, 12.00m));
        await RunAsync(world, new AdjustCost(Id(), Long, Plant));
        if (Moved(what))
        {
            await RunAsync(world, new AdjustCost(Id(), Long, Shop));
        }

        Assert.Equal((1000, 1), (await SharedAsync(world, location), (await StateAsync<CostState>(world, InventoryStreams.Cost(Company, Long, location))).Forwarding.Count));

        await RunAsync(world, what is ByHand.Issue or ByHand.IssueAfterTransfer ? StockOut(Nov(12), location, ILine(Long, 1m)) : Freight("F-2", Nov(12), 2, 10.00m));
        if (what == ByHand.Notice)
        {
            await RunAsync(world, new AdjustCost(Id(), Long, Plant));
        }

        AdjustCost byHand;
        if (what == ByHand.Notice)
        {
            // F-1's notice is applied; F-2's is the newest.
            var newest = (await StateAsync<CostInboxState>(world, InventoryM2Streams.CostInbox(Company, InventoryM2Streams.StockTarget(Long, Shop)))).Counter;
            byHand = new AdjustCost(Id(), Long, location, Sources: new CostNoticeRun(newest, newest));
        }
        else
        {
            var version = (await world.Streams())[InventoryStreams.Stock(Company, Long, location)].Version;
            byHand = new AdjustCost(Id(), Long, location, version, version);
        }

        if (given)
        {
            await RunAsync(world, byHand);
        }

        var waiting = (await StateAsync<CostState>(world, InventoryStreams.Cost(Company, Long, location))).Forwarding.Count;
        var shared = await SharedAsync(world, location);
        Assert.True(shared == Takes || waiting > 0, $"{Takes - shared} takes have no share of the late cost, and nothing waits any more.");

        for (var batches = 0; ; batches++)
        {
            Assert.True(batches < 10, "cost.adjust does not end.");
            var next = await world.Execute(new AdjustCost(Id(), Long, location));
            if (!next.Committed)
            {
                Assert.Equal(InventoryErrors.CostUpToDate, Assert.Single(next.Errors).Code);
                break;
            }

            await AssertStockAsync(world);
        }

        Assert.Equal(Takes, await SharedAsync(world, location));
        var (expense, stock) = what is ByHand.Issue or ByHand.IssueAfterTransfer ? (14.00m, 18.00m) : (12.00m, 30.00m);
        Assert.Equal((expense, stock), (await BalanceAsync(world, Adjustment) - issued, await BalanceAsync(world, InventoryAccount, new StockRef(Long, location))));
        var layers = (await world.Streams()).Values.Select(x => x.State).OfType<CostLayerState>().Where(l => l.ItemNo == Long && l.LocationCode == location);
        Assert.Equal(stock, layers.Sum(l => l.BaseLeft + l.RevaluationLeft));

        // Twice changes nothing.
        var entries = (await world.Journal()).Length;
        var again = await world.Execute(byHand with { CommandId = Id() });
        Assert.False(again.Committed, "The batch given by hand was applied twice.");
        Assert.Equal((entries, Takes), ((await world.Journal()).Length, await SharedAsync(world, location)));
    }

    /// <summary>As <see cref="Goods"/>, but the second layer has 1,200 too, and they are issued on lines of 1 as well.</summary>
    private static Command[] TwoLongLayers(ByHand what)
    {
        var location = Moved(what) ? Shop : Plant;
        Command[] transfers = Moved(what)
            ? [new PostStockTransfer(Id(), Nov(3), Plant, Shop, [new StockTransferLine(Long, Takes)]), new PostStockTransfer(Id(), Nov(3), Plant, Shop, [new StockTransferLine(Long, Takes)])]
            : [];
        return
        [
            CreateV4(), LateCostRule(2, Nov(1)), Item(Long, "Many takes", "PCS", ManufacturingTestData.Goods, CostingMethod.Fifo),
            Po(V1, Nov(2), Plant, PoLine(Long, Takes, 2.00m), PoLine(Long, Takes, 2.00m)), IssuePo("PO-4"), Receive("PO-4", Nov(2), RcLine(1, Takes), RcLine(2, Takes)),
            .. transfers, .. Enumerable.Range(0, 6).Select(_ => StockOut(Nov(5), location, [.. Enumerable.Repeat(ILine(Long, 1m), Takes / 3)])),
        ];
    }

    /// <summary>
    /// Freight of 12.00 on each layer, 0.01 for each take. 200 takes of the first wait when the batch given by hand brings the second,
    /// which leaves 200 of its own. Returns what the issues had cost before.
    /// </summary>
    private static async Task<decimal> TwoPagesAsync(ByHand what, World world)
    {
        var location = Moved(what) ? Shop : Plant;
        var issued = await BalanceAsync(world, Adjustment);
        await RunAsync(world, Freight("F-1", Nov(10), 1, 12.00m));
        await RunAsync(world, new AdjustCost(Id(), Long, Plant));
        if (Moved(what))
        {
            await RunAsync(world, new AdjustCost(Id(), Long, Shop));
        }

        await AssertLayersAsync(world, location, (1000, Nov(10)), (0, null));
        await RunAsync(world, Freight("F-2", Nov(12), 2, 12.00m));
        AdjustCost byHand;
        if (Moved(what))
        {
            await RunAsync(world, new AdjustCost(Id(), Long, Plant));
            var newest = (await StateAsync<CostInboxState>(world, InventoryM2Streams.CostInbox(Company, InventoryM2Streams.StockTarget(Long, Shop)))).Counter;
            byHand = new AdjustCost(Id(), Long, location, Sources: new CostNoticeRun(newest, newest));
        }
        else
        {
            var version = (await world.Streams())[InventoryStreams.Stock(Company, Long, location)].Version;
            byHand = new AdjustCost(Id(), Long, location, version, version);
        }

        await RunAsync(world, byHand);
        await AssertLayersAsync(world, location, (1000, Nov(10)), (1000, Nov(12)));

        // Twice changes nothing: both wait on.
        var entries = (await world.Journal()).Length;
        var again = await world.Execute(byHand with { CommandId = Id() });
        Assert.False(again.Committed, "The batch given by hand was applied twice.");
        Assert.Equal(InventoryErrors.CostStaleBatch, Assert.Single(again.Errors).Code);
        Assert.Equal(entries, (await world.Journal()).Length);
        await AssertLayersAsync(world, location, (1000, Nov(10)), (1000, Nov(12)));
        return issued;
    }

    /// <summary>Every take of both layers has its share, the freight is an expense in full and nothing is left to cost.</summary>
    private static async Task AssertPassedOnAsync(ByHand what, World world, decimal issued)
    {
        var location = Moved(what) ? Shop : Plant;
        await AssertLayersAsync(world, location, (Takes, null), (Takes, null));
        await AssertStockAsync(world);
        Assert.Equal((24.00m, 0m), (await BalanceAsync(world, Adjustment) - issued, await BalanceAsync(world, InventoryAccount, new StockRef(Long, location))));
        Assert.Equal(InventoryErrors.CostUpToDate, Assert.Single((await world.Execute(new AdjustCost(Id(), Long, location))).Errors).Code);
    }

    /// <summary>The layers of LONG, oldest first: how many of the takes have their 0.01, and the date of the late cost the rest waits for.</summary>
    private static async Task AssertLayersAsync(World world, string location, params (int Shared, DateOnly? Waits)[] expected)
    {
        var waits = (await StateAsync<CostState>(world, InventoryStreams.Cost(Company, Long, location))).Forwarding.ToDictionary(f => (f.Version, f.Line), f => (DateOnly?)f.Date);
        var layers = (await world.Streams()).Values.Select(s => s.State).OfType<CostTakeState>().Where(t => t.ItemNo == Long && t.LocationCode == location)
            .GroupBy(t => (t.LayerVersion, t.LayerLine)).OrderBy(g => g.Key);
        Assert.Equal(expected, layers.Select(g => (g.Count(t => t.ShareForwarded == 0.01m), waits.GetValueOrDefault(g.Key))).ToArray());
    }

    private static World Of(ManufacturingHarness h) => new(
        c => Task.FromResult(h.Execute(c)),
        () => Task.FromResult<IReadOnlyDictionary<StreamId, StreamSnapshot>>(h.Kernel.Streams().ToDictionary(s => s.Key, s => s.Value)),
        () => Task.FromResult(h.Kernel.Journal.Select(e => e.Entry).ToArray()));

    private static World Of(PostgresKernel kernel) => new(
        async c => await kernel.ExecuteAsync(Ctx, CommandPlan.Of(c), Ct),
        async () => await kernel.StreamsAsync(Ct),
        async () => [.. (await kernel.ReadJournalAsync(Ct)).Select(e => e.Entry)]);

    private static PostPurchaseInvoice Freight(string invoice, DateOnly date, int line, decimal amount) => ChargeInvoice(V4, invoice, date, "GR-5", line, amount);

    /// <summary>Commits the command and checks the stock value after it.</summary>
    private static async Task RunAsync(World world, Command command)
    {
        var result = await world.Execute(command);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        await AssertStockAsync(world);
    }

    /// <summary>
    /// The value on hand (what was posted plus the adjustments) is what the inventory account holds, at both locations. The sender of a
    /// notice posts the amount to the other location's account at once, so what a notice that is not applied yet brings counts too.
    /// </summary>
    private static async Task AssertStockAsync(World world)
    {
        var streams = await world.Streams();
        foreach (var location in new[] { Plant, Shop })
        {
            var posted = streams.TryGetValue(InventoryStreams.Stock(Company, Long, location), out var s) ? ((StockState)s.State!).Value : 0m;
            var adjusted = streams.TryGetValue(InventoryStreams.Cost(Company, Long, location), out var c) ? ((CostState)c.State!).AdjustmentTotal : 0m;
            var target = InventoryM2Streams.StockTarget(Long, location);
            var applied = streams.TryGetValue(InventoryM2Streams.CostInbox(Company, target), out var i) ? ((CostInboxState)i.State!).Applied : 0;
            var coming = streams.Values.Select(x => x.State).OfType<CostNoticeState>().Where(n => n.Target == target && n.N > applied).Sum(n => n.Lines.Sum(l => l.Delta.Total));
            Assert.Equal((location, posted + adjusted + coming), (location, await BalanceAsync(world, InventoryAccount, new StockRef(Long, location))));
        }
    }

    /// <summary>How many of the 1,200 takes have their 0.01.</summary>
    private static async Task<int> SharedAsync(World world, string location)
    {
        var takes = (await world.Streams()).Values.Select(s => s.State).OfType<CostTakeState>().Where(t => t.ItemNo == Long && t.LocationCode == location).ToArray();
        var first = takes.Where(t => t.LayerVersion == takes.Min(x => x.LayerVersion)).ToArray();
        var many = first.Where(t => t.LayerLine == first.Min(x => x.LayerLine)).ToArray();
        Assert.Equal(Takes, many.Length);
        return many.Count(t => t.ShareForwarded == 0.01m);
    }

    private static async Task<T> StateAsync<T>(World world, StreamId stream) => (T)(object)(await world.Streams())[stream].State!;

    private static async Task<decimal> BalanceAsync(World world, string account, StockRef? stock = null) =>
        (await world.Journal()).SelectMany(e => e.Lines).Where(l => l.Ledger is null && l.Account == account && (stock is null || l.Stock == stock)).Sum(l => l.Amount.Amount);
}
