using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing.Tests.ReversalAfterLateCost;
using static NewDay.Modules.Manufacturing.Tests.AverageLateCost.AverageLateCostKit;
using static NewDay.Modules.Manufacturing.Tests.AverageLateCost.AverageLateCostPropertyTests;
using static NewDay.Modules.Manufacturing.Tests.CycData;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.ForwardingPages;

/// <summary>
/// #943 on short histories. The costing's test option gives a batch <see cref="Names"/> names to pass late costs on within, so that a few
/// lines need several batches, as thousands do in the product (docs/specs/manufacturing.md, *Forwarding is paged*). An average item's late
/// cost waits with what it is shared out over so far, and nothing booked later is costed until it is done. One test needs Docker.
/// </summary>
public sealed class ShortPagesTests(ManufacturingPostgres postgres, ITestOutputHelper output) : IClassFixture<ManufacturingPostgres>
{
    /// <summary>With fewer a batch could end before its first line, so that no batch gets further.</summary>
    private const int Names = 8;

    private const int Histories = 60;

    private static IModule[] Modules(int names = Names) => [.. TestModules().Select(m => m is InventoryModule ? new InventoryModule(new CostingOptions { PageBudget = names }) : m)];

    /// <summary>A company in memory with the short pages, on the M1 givens.</summary>
    internal static ManufacturingHarness Company(params IEnumerable<Command> goods)
    {
        var h = new ManufacturingHarness(ClockedKernel(Givens(), Modules()), ManufacturingTestData.Company);
        Post(h, goods);
        return h;
    }

    [Fact]
    public async Task Property_short_pages_give_every_line_the_same_cost_as_long_ones()
    {
        // [PROPERTY] #943, on the histories of #923. One company gets each late cost through in one batch, the other in many short ones. Every
        // balance and the cost of every line are the same to the cent. Nothing waits, a replay rebuilds the state and every event again
        // changes nothing.
        var (shared, ended, passed) = (0, 0, 0);
        await AnyHistory.SampleAsync(
            async history =>
            {
                foreach (var stops in new[] { false, true })
                {
                    var (whole, _) = Run(history, stops);
                    var (paged, _) = Run(history, stops, company: goods => Company([.. GStockM2(), .. goods]));

                    Assert.Equal(Balances(JournalOf(whole)), Balances(JournalOf(paged)));
                    Assert.Equal(LineCosts(whole.Kernel), LineCosts(paged.Kernel));
                    await AssertSettledAsync(paged, (W, Plant), (W, Shop), (W, Store));

                    var waiting = Batches(paged.Kernel).SelectMany(b => b.Forwarding).ToArray();
                    shared += waiting.Any(f => f.Sharing is { Returned: false }) ? 1 : 0;
                    ended += waiting.Any(f => f.Sharing is { Returned: true }) ? 1 : 0;
                    passed += waiting.Any(f => f.Sharing is null) ? 1 : 0;
                }
            },
            iter: Histories,
            threads: 1,
            print: Text);

        output.WriteLine($"Of {2 * Histories} companies {shared} had a late cost wait while it was shared out over what left, {ended} over what customers returned, and {passed} a pass or a layer.");
        Assert.True(shared >= Histories && passed >= Histories / 2, $"Only {shared} companies had a late cost wait in a location's own receipts, and {passed} elsewhere.");
    }

    [Fact]
    public async Task Movements_given_by_hand_wait_until_a_late_cost_is_shared_out()
    {
        // [SCENARIO] #943. 10 WIDGET at 8.00, 6 issued one by one, then freight of 10.00, and 2 more issued on its day. Someone costs the freight
        // and then the last issue. What that one costs depends on how much of the freight stays, so each cost.adjust goes on with the
        // freight, says so, and leaves the issue. Meanwhile the month does not close.
        var h = Company([.. GStockM2(), .. Widgets(), .. Enumerable.Repeat(0, 6).Select(_ => Issue(Nov(5), 1m, Plant))]);
        var expense = Sum(JournalOf(h), Adjustment);
        h.StopCosting();
        h.Run(Freight(Nov(10)));
        h.Run(Issue(Nov(10), 2m, Plant));

        h.RunSimulated(new AdjustCost(Id(), W, Plant, 8, 8));
        var waited = 0;
        for (var result = Last(); result.Warnings.Count > 0; result = Last())
        {
            var warning = Assert.Single(result.Warnings);
            Assert.Equal((InventoryErrors.CostLateCostFirst, "fromVersion", W, Plant, "9"), (warning.Code, warning.Field, Arg(warning, "item"), Arg(warning, "location"), Arg(warning, "version")));
            Assert.Null(ShippedWarnings.Violation(warning, ShippedWarnings.All));
            Assert.Equal(8, Cost(h, W, Plant).Position);
            if (Cost(h, W, Plant).Forwarding.Count > 0)
            {
                var pending = Error(h.Refuse(new ClosePeriod(Id(), Nov(1))), InventoryErrors.CostPending);
                Assert.Equal((W, Plant), (Arg(pending, "item"), Arg(pending, "location")));
                waited++;
            }
        }

        Assert.InRange(waited, 1, 5);
        Assert.Equal(9, Cost(h, W, Plant).Position);
        Assert.Equal((2m, 18.00m), await PoolAsync(h.Kernel, W, Plant));
        Assert.Equal(6.00m + 18.00m, Sum(JournalOf(h), Adjustment) - expense);
        var entries = h.Kernel.Journal.Count;
        h.StartCosting();
        Assert.Equal(entries, h.Kernel.Journal.Count);
        await AssertSettledAsync(h, (W, Plant));

        ExecutionResult Last()
        {
            var command = new AdjustCost(Id(), W, Plant, 9, 9);
            var simulated = h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
            var result = h.RunSimulated(command);
            Assert.Equal(Json(simulated.Warnings), Json(result.Warnings));
            return result;
        }
    }

    [Fact]
    public async Task Notices_given_by_hand_are_applied_while_a_late_cost_is_shared_out()
    {
        // [SCENARIO] #943. SHOP received 10 WIDGET of its own, got 2 from PLANT and issued 6 one by one. Freight comes for both receipts. The one
        // for SHOP's own is shared out in several batches, and between two of them someone applies the notice that PLANT's sends. That
        // notice changes only the late part of SHOP's pool, so the balances are those of a company that costs each freight at once.
        Command[] goods =
        [
            .. Widgets(), Po(V1, Nov(3), Shop, PoLine(W, 10m, 8.00m)), IssuePo("PO-5"), Receive("PO-5", Nov(3), RcLine(1, 10m)),
            Move(Plant, Shop, Nov(4), 2m), .. Enumerable.Repeat(0, 6).Select(_ => Issue(Nov(5), 1m)),
        ];
        Command[] freights = [ChargeInvoice(V4, "F-1", Nov(10), "GR-6", 1, 10.01m), Freight(Nov(11), "F-2", 10.03m)];
        var h = Company([.. GStockM2(), .. goods]);
        h.StopCosting();
        Post(h, freights);
        h.Run(new AdjustCost(Id(), W, Shop));
        do
        {
            h.Run(new AdjustCost(Id(), W, Plant));
        }
        while (Cost(h, W, Plant).Forwarding.Count > 0);

        var inbox = InventoryM2Streams.CostInbox(ManufacturingTestData.Company, InventoryM2Streams.StockTarget(W, Shop));
        var last = h.Kernel.State<CostInboxState>(inbox)!.Counter;
        h.RunSimulated(new AdjustCost(Id(), W, Shop, Sources: new CostNoticeRun(last, last)));
        Assert.Equal(last, h.Kernel.State<CostInboxState>(inbox)!.Applied);
        Assert.Contains(Cost(h, W, Shop).Forwarding, f => f.Sharing is not null);

        // What a batch shares out and what it passes on of the notice count together.
        h.StartCosting();
        var names = h.Kernel.Log.Where(e => e.Event is CostApplied { LocationCode: Shop, Lines.Count: 0 }).Select(e => PageKit.AuditNames(h.Kernel, e.CommandId).Count).ToArray();
        Assert.False(CountingReads.Mutant is 100 or 115, $"MEASURED names of SHOP's batches ({CountingReads.Mutant}): {string.Join(", ", names)}.");
        Assert.True(names.Max() <= 30, $"The names of the batches: {string.Join(", ", names)}.");
        Assert.Equal(Balances(JournalOf(NewHarness([.. goods, .. freights]))), Balances(JournalOf(h)));
        await AssertSettledAsync(h, (W, Plant), (W, Shop));
    }

    [Fact]
    public async Task A_batch_ends_also_where_nothing_left()
    {
        // [SCENARIO] #943. 40 receipts of 1 came between the 10 with the freight and the first issue. They get nothing of it, but each is read.
        var h = Company([.. GStockM2(), .. Widgets(), .. Enumerable.Repeat(0, 40).Select(_ => StockIn(Nov(3), Plant, RLine(W, 1m, 8.00m))), Issue(Nov(5), 1m, Plant)]);

        h.Run(Freight(Nov(10)));

        Assert.Equal((49m, 401.00m), await PoolAsync(h.Kernel, W, Plant));
        var batches = h.Kernel.Log.Where(e => e.Event is CostApplied { Forwarding: [{ Sharing: not null }] }).Select(e => PageKit.AuditNames(h.Kernel, e.CommandId).Count).ToArray();
        Assert.True(batches.Length >= 5 && batches.Max() <= 30, $"The names of the batches: {string.Join(", ", batches)}.");
        await AssertSettledAsync(h, (W, Plant));
    }

    [Fact]
    public async Task The_settlement_of_a_new_member_waits_for_a_late_cost_that_is_shared_out()
    {
        // [SCENARIO] #943 with COST135. 100 SOLVENT at 2.00 came to L1, 8 lots of 5 were issued there, and freight of 10.00 is costed as far as one
        // batch goes. Then SOLVENT becomes a member of a cycle, and all of December is costed. L1 has nothing in December, but what it had on
        // 1 December is not known yet: 60 pieces with 0.10 of freight each.
        var h = Company([.. Givens13c(new CycGivens(WithSolventBom: false)), LateCostRule(2, Nov(1))]);
        var receipts = new Dictionary<string, string>();
        foreach (var location in new[] { L1, Plant })
        {
            var po = No(h.Run(Po(V1, Nov(2), location, PoLine(Solvent, 100m, 2.00m))), "PO");
            h.Run(IssuePo(po));
            receipts[location] = No(h.Run(Receive(po, Nov(2), RcLine(1, 100m, "S-1"))), "GR");
        }

        Post(h, Enumerable.Repeat(0, 8).Select(_ => StockOut(Nov(6), L1, ILine(Solvent, 5m, "S-1"))));
        h.StopCosting();
        h.Run(ChargeInvoice(V4, "F-1", Nov(10), receipts[L1], 1, 10.00m));
        h.Run(new AdjustCost(Id(), Solvent, L1));
        Assert.NotNull(Assert.Single(Cost(h, Solvent, L1).Forwarding).Sharing);

        var before = h.Kernel.Log.Count;
        Post(h, SolventBom(new CycGivens(SolventBomFrom: Dec(1))));
        var coating = OrderNo(h.Run(CoOrder(Coating, 8m, Dec(1))));
        Post(h, Release(coating, Dec(1)), Consume(coating, Dec(2), Comp(1, 80m, lot: "S-1")), OutputLines(coating, Dec(3), OutLine(1, 8m), OutLine(2, 64m, "SP-1")));
        var solvent = OrderNo(h.Run(CreateOrder(Solvent, 64m, Dec(3))));
        Post(h, Release(solvent, Dec(3)), Consume(solvent, Dec(4), Comp(1, 64m, lot: "SP-1")), Output(solvent, Dec(5), 64m, lot: "S-2"));
        for (var n = before; n < h.Kernel.Log.Count; n++)
        {
            await h.Costing.HandleAsync(h.Kernel.Log[n], Ct);
        }

        var pending = Error(h.Refuse(Settle(Solvent, Dec26)), CycleErrors.Pending);
        Assert.Equal(("cost.adjust", InventoryM2Streams.StockTarget(Solvent, L1)), (pending.Suggestion?.Command, Arg(pending, "stream")));

        h.StartCosting();
        h.Run(Settle(Solvent, Dec26));
        h.Quiesce();
        Assert.Equal((126.00m, 126.00m), (CycleStreamOf(h.Kernel, Solvent, L1, Dec26)!.StartValue, Inv(h.Kernel, Solvent, L1)));
        Assert.Equal(CycleStreamOf(h.Kernel, Solvent, Plant, Dec26)!.ClosingValue, Inv(h.Kernel, Solvent));
        EveryEntryBalances(h.Kernel);
        ReplayAssert.RebuildsIdenticalState(h.Kernel);
    }

    [Fact]
    public async Task Books_of_before_911_are_looked_through_in_several_batches()
    {
        // [SCENARIO] #943 with COST93, on its old books. They do not list what a reversal brought back with the line it undid. So before a line
        // that may have been undone gets its share, the movements are looked through for that, here in more than one batch. Those of WIDGET-2
        // are few, so a batch gets only 5 names.
        await using var kernel = await PostgresKernel.CreateAsync(await LateCostBackOldBooksTests.LoadAsync(postgres), Modules(5), new PostgresKernelOptions { Time = new FixedClock(ClockNow) }, Ct);
        await LateCostBackOldBooksTests.CostAsync(kernel);
        await RunAsync(ChargeInvoice(V4, "F-1", Nov(10), "GR-5", 2, 5.00m));
        await RunAsync(ChargeInvoice(V4, "F-2", Nov(10), "GR-6", 1, 5.00m));

        // As with one batch: what is at PLANT has its part, and 2.00 went with the 4 that the customer has.
        var lines = (await kernel.ReadJournalAsync(Ct)).SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null).ToArray();
        Assert.Equal((25.00m, 0m, 18.00m, 2.00m), (On(W, Plant), On(W, Shop), On("WIDGET-2", Plant), lines.Where(l => l.Account == Cogs).Sum(l => l.Amount.Amount)));
        var waiting = (await kernel.ReadLogAsync(Ct)).Select(e => e.Event).OfType<CostApplied>().SelectMany(b => b.Forwarding).ToArray();
        Assert.Contains(waiting, f => f.Sharing is { Listing: not null });
        Assert.Contains(waiting, f => f.Sharing is { Listing: null });

        decimal On(string item, string location) => lines.Where(l => l.Account == InventoryAccount && l.Stock == new StockRef(item, location)).Sum(l => l.Amount.Amount);

        async Task RunAsync(Command command)
        {
            var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed, Json(result.Errors));
            await LateCostBackOldBooksTests.CostAsync(kernel);
        }
    }

    [Fact]
    public void A_late_cost_that_waits_is_stored_as_before_unless_it_is_shared_out()
    {
        // [SCENARIO] #943. Every page written before reads back, and one of a layer or a pass is written the same.
        var page = new CostForwarding(7, 2, Nov(10));
        Assert.Equal("""{"version":7,"line":2,"date":"2026-11-10"}""", KernelJson.Serialize(page));
        Assert.Equal("""{"version":7,"line":2,"date":"2026-11-10","sharing":{"version":3,"line":1,"quantity":4}}""", KernelJson.Serialize(page with { Sharing = new CostSharing(3, 1, 4m) }));
        var last = page with { Sharing = new CostSharing(3, 1, 4m) { ReturnedFrom = 2, Returned = true, Listing = 5 } };
        Assert.Equal("""{"version":7,"line":2,"date":"2026-11-10","sharing":{"version":3,"line":1,"quantity":4,"returnedFrom":2,"returned":true,"listing":5}}""", KernelJson.Serialize(last));
    }

    private static CostState Cost(ManufacturingHarness h, string item, string location) => h.Kernel.State<CostState>(InventoryStreams.Cost(ManufacturingTestData.Company, item, location))!;

    private static IEnumerable<CostApplied> Batches(InMemoryKernel kernel) => kernel.Log.Select(e => e.Event).OfType<CostApplied>();

    /// <summary>What every line costs now, and what later costs gave its goods. A line that none changed has only its cost movement.</summary>
    internal static (string Line, decimal Cost, decimal Later)[] LineCosts(InMemoryKernel kernel)
    {
        var states = kernel.Streams().Values.Select(s => s.State).ToArray();
        var changed = states.OfType<CostLineState>().ToDictionary(l => (l.Stream, l.Version, l.Line));
        return
        [
            .. states.OfType<CostMovementRow>().OrderBy(r => r.ItemNo, StringComparer.Ordinal).ThenBy(r => r.LocationCode, StringComparer.Ordinal).ThenBy(r => r.Version).ThenBy(r => r.Line).Select(r =>
            {
                var line = changed.GetValueOrDefault((InventoryM2Streams.StockTarget(r.ItemNo, r.LocationCode), r.Version, r.Line));
                return ($"{r.ItemNo} at {r.LocationCode} {r.Version}/{r.Line}", line?.Actual.Total ?? r.Actual, line?.Later ?? 0m);
            }),
        ];
    }
}
