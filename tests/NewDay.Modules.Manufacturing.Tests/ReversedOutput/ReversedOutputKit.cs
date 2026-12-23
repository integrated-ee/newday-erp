using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Manufacturing.Tests.CloseFootprint.CloseKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.ReversedOutput;

/// <summary>
/// Shared kit of #910: what the reversal of an actual-cost output leaves on its order, and where it goes at the close. A KIT
/// (PRODUCTS, FIFO) is made of FIFO screws alone, bought at 0.10 before every history, so an order costs what its screws cost.
/// Nothing else is in stock: 1520, 1530, 4000, 4059 and 4440 hold only what the history posts.
/// </summary>
internal static class ReversedOutputKit
{
    /// <summary>A FIFO screw. The givens' SCREW is average: a late cost would not reach the orders that took it.</summary>
    public const string ScrewF = "SCREW-F";

    /// <summary>The screws bought: 10,000 on one receipt line, 1,000.00.</summary>
    public const decimal Bought = 1000.00m;

    /// <summary>The receipt of the screws, which late costs are charged on.</summary>
    public const string ScrewReceipt = "GR-1";

    /// <summary>
    /// The items, the screws, the carrier V4 and late-cost rule 2 (a late cost follows the goods into the orders). KIT's BOM V2
    /// takes 10 screws and tolerates any number, so no history has an abnormal quantity (section 7c).
    /// </summary>
    public static Command[] KitGivens() =>
    [
        CreateV4(),
        LateCostRule(2, Nov(1)),
        Item(ScrewF, "Screw, FIFO", "PCS", Goods, CostingMethod.Fifo),
        Bom(K, "V2", Nov(1), Line(ScrewF, 10m).WithAbnormalTolerance(10000m)), Certify(K, "V2"),
        Po(V1, Nov(1), Plant, PoLine(ScrewF, 10000m, 0.10m)),
        IssuePo("PO-1"),
        Receive("PO-1", Nov(1), RcLine(1, 10000m)),
    ];

    public static ManufacturingHarness Harness(params Command[] more) => EmptyHarness([.. KitGivens(), .. more]);

    // --- commands ---------------------------------------------------------------------------------------------------------

    /// <summary>A released KIT order from 2 Nov that took <paramref name="screws"/> screws at 0.10 on 2 Nov.</summary>
    public static string KitOrder(ManufacturingHarness h, decimal kits, decimal screws, string location = Plant)
    {
        var order = OrderNo(h.Run(CreateOrder(K, kits, Nov(2), location: location)));
        h.Run(Release(order, Nov(2)));
        h.Run(Consume(order, Nov(2), new ProductionConsumptionLine(screws, ComponentLineNo: 1, LocationCode: Plant)));
        return order;
    }

    public static string Out(ManufacturingHarness h, string order, DateOnly date, decimal kits) => PostingNo(h.Run(Output(order, date, kits)));

    public static PostStockIssue IssueKits(DateOnly date, decimal kits, string location = Plant) => StockOut(date, location, ILine(K, kits));

    /// <summary>Freight on the screws' receipt that adds <paramref name="perHundred"/> to every 100 of them.</summary>
    public static PostPurchaseInvoice LateCost(DateOnly date, decimal perHundred, string no = "V4-1") =>
        ChargeInvoice(V4, no, date, ScrewReceipt, 1, perHundred * 100m);

    /// <summary>Kits from a vendor: GRNI, not the adjustment account (example C).</summary>
    public static void BuyKits(ManufacturingHarness h, DateOnly date, decimal kits, decimal price)
    {
        var po = No(h.Run(Po(V1, date, Plant, PoLine(K, kits, price))), "PO");
        h.Run(IssuePo(po));
        h.Run(Receive(po, date, RcLine(1, kits)));
    }

    // --- the ruling's examples, before the close --------------------------------------------------------------------------

    /// <summary>An order with a reversed output and what the tests act on.</summary>
    public sealed record Case(string Order, string Reversed);

    /// <summary>Example A, the issue's steps: 2 kits for 10.00; 1 out, issued; 1 out; the first reversed, which takes the second.</summary>
    public static Case ExampleA(ManufacturingHarness h) => OwnOutput(h, 2m, 1m, 1m);

    /// <summary>Example B: 10 kits for 10.00; 4 out, issued; 6 out; the first reversed, which takes 4 of the 6.</summary>
    public static Case ExampleB(ManufacturingHarness h) => OwnOutput(h, 10m, 4m, 6m);

    /// <summary>Two outputs, all of the first issued, and the first reversed: FIFO takes its kits from the second.</summary>
    public static Case OwnOutput(ManufacturingHarness h, decimal planned, decimal first, decimal second)
    {
        var order = KitOrder(h, planned, 100m);
        var reversed = Out(h, order, Nov(3), first);
        h.Run(IssueKits(Nov(4), first));
        Out(h, order, Nov(5), second);
        h.Run(ReversePosting(reversed, Nov(6)));
        return new Case(order, reversed);
    }

    /// <summary>Example C up to the reversal: 10 kits for 10.00; 4 out, issued; 4 bought for 8.00; the output reversed, which takes those.</summary>
    public static Case BoughtKits(ManufacturingHarness h)
    {
        var order = KitOrder(h, 10m, 100m);
        var reversed = Out(h, order, Nov(3), 4m);
        h.Run(IssueKits(Nov(4), 4m));
        BuyKits(h, Nov(5), 4m, 2.00m);
        h.Run(ReversePosting(reversed, Nov(6)));
        return new Case(order, reversed);
    }

    /// <summary>
    /// Two orders of the same kit that take from each other: MO-1 is 2 for 10.00, MO-2 is 2 for 16.00. Each puts out 1 and both
    /// are issued; MO-2 puts out its second and MO-1's first is reversed from it; MO-1 puts out its second and MO-2's first is
    /// reversed from it.
    /// </summary>
    public static (string Mo1, string Mo2) TwoOrders(ManufacturingHarness h)
    {
        var mo1 = KitOrder(h, 2m, 100m);
        var mo2 = KitOrder(h, 2m, 160m);
        var first1 = Out(h, mo1, Nov(3), 1m);
        var first2 = Out(h, mo2, Nov(3), 1m);
        h.Run(IssueKits(Nov(4), 2m));
        Out(h, mo2, Nov(5), 1m);
        h.Run(ReversePosting(first1, Nov(6)));
        Out(h, mo1, Nov(7), 1m);
        h.Run(ReversePosting(first2, Nov(8)));
        return (mo1, mo2);
    }

    // --- reading ----------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The ruling's columns. <c>1500</c> counts what the orders took: the balance less what was bought and charged on the screws.
    /// </summary>
    public sealed record Balances(decimal Taken1500, decimal Wip1520, decimal Kits1530, decimal Issues4000, decimal CostDifference4059, decimal AbnormalLoss4440 = 0m);

    public static Balances Of(ManufacturingHarness h, decimal late = 0m) => Of(h.Kernel.Journal.Select(e => e.Entry), late);

    /// <param name="entries">The journal.</param>
    /// <param name="late">What every 100 screws cost more, by charges on the receipt.</param>
    public static Balances Of(IEnumerable<JournalEntry> entries, decimal late = 0m)
    {
        var lines = entries.SelectMany(e => e.Lines).Where(l => l.Ledger is null).ToArray();
        decimal Sum(string account) => lines.Where(l => l.Account == account).Sum(l => l.Amount.Amount);
        return new(Sum(InventoryAccount) - Bought - (late * 100m), Sum(Wip), Sum(FinishedGoods), Sum(Adjustment), Sum(CostDifference), Sum(AbnormalLoss));
    }

    /// <summary>What the entries dated <paramref name="date"/> post to <paramref name="account"/> for the order.</summary>
    public static decimal On(ManufacturingHarness h, DateOnly date, string account, string order) =>
        h.Kernel.Journal.Select(e => e.Entry).Where(e => e.PostingDate == date).SelectMany(e => e.Lines)
            .Where(l => l.Ledger is null && l.Account == account && l.CostObject == ProductionRef(order)).Sum(l => l.Amount.Amount);

    /// <summary>What a stock line really cost: its cost-line row.</summary>
    public static decimal ActualOf(IReadOnlyDictionary<StreamId, StreamSnapshot> streams, StockLineRef line) =>
        streams.Values.Select(s => s.State).OfType<CostLineState>().Single(c => c.Stream == $"stock:{line.ItemNo}:{line.LocationCode}" && c.Version == line.Version && c.Line == line.Line).Actual.Total;

    // --- the workers by hand ----------------------------------------------------------------------------------------------

    /// <summary>
    /// Works off everything that waits with the commands a person or an agent sends, both workers stopped. Each is simulated
    /// first: the simulation writes nothing and gives what the commit gives, its entries included. Fails past
    /// <see cref="ByHandBound"/> commands. Returns what the commits posted.
    /// </summary>
    public static List<ExecutionResult> RestByHand(ManufacturingHarness h)
    {
        Assert.True(h.CostingStopped && h.ProductionStopped);
        var done = new List<ExecutionResult>();
        while (NextByHand(h) is { } command)
        {
            Assert.True(done.Count < ByHandBound, $"Still not at rest after {ByHandBound} cost commands (#910).");
            done.Add(h.RunSimulated(command));
        }

        return done;
    }

    /// <summary>Example A needs four commands and the two orders' two closes eight.</summary>
    public const int ByHandBound = 40;

    /// <summary>The next cost command that would commit: an order's or an item's own rows, or its next notice; null at rest.</summary>
    private static Command? NextByHand(ManufacturingHarness h)
    {
        var streams = h.Kernel.Streams();
        var inboxes = streams.Values.Select(s => s.State).OfType<CostInboxState>().ToDictionary(i => i.Target, StringComparer.Ordinal);
        IEnumerable<Command> Candidates()
        {
            foreach (var order in streams.Values.Select(s => s.State).OfType<ProductionOrderState>().Select(o => o.No).Order(StringComparer.Ordinal))
            {
                yield return new AdjustProductionCost(Id(), order);
                if (Next(InventoryM2Streams.ProductionTarget(order)) is { } run)
                {
                    yield return new AdjustProductionCost(Id(), order, Sources: run);
                }
            }

            foreach (var item in new[] { ScrewF, K })
            {
                yield return new AdjustCost(Id(), item, Plant);
                if (Next(InventoryM2Streams.StockTarget(item, Plant)) is { } run)
                {
                    yield return new AdjustCost(Id(), item, Plant, Sources: run);
                }
            }
        }

        CostNoticeRun? Next(string target) => inboxes.TryGetValue(target, out var i) && i.Applied < i.Counter ? new CostNoticeRun(i.Applied + 1, i.Applied + 1) : null;

        return Candidates().FirstOrDefault(c => h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(c)).Succeeded);
    }

    // --- what must hold after every history ---------------------------------------------------------------------------------

    /// <summary>
    /// Every entry sums to zero, 1530 and 1500 equal their layers, every inbox is empty, every closed order has 0.00 in WIP, and the
    /// WIP reconciliation shows no difference.
    /// </summary>
    public static async Task AssertAtRestAsync(ManufacturingHarness h)
    {
        EveryEntryBalances(h.Kernel);
        EveryInboxIsCaughtUp(h.Kernel);
        foreach (var location in new[] { Plant, Shop })
        {
            InventoryEqualsTheLayers(h.Kernel, K, location, FinishedGoods);
            InventoryEqualsTheLayers(h.Kernel, ScrewF, location, InventoryAccount);
        }

        foreach (var order in new Scan(h.Kernel.Streams()).Orders)
        {
            Assert.Null(order.PendingDate);
            if (order.Order.Status == ProductionOrderStatus.Closed)
            {
                Assert.True(WipOf(h.Kernel, order.Order.No) == 0m, $"{order.Order.No} is closed with {WipOf(h.Kernel, order.Order.No)} in WIP.");
            }
        }

        Assert.All(await All<WipReconciliationRow>(h.Kernel, ProductionReadNames.WipReconciliation), r => Assert.Equal(0m, r.Difference));
    }

    /// <summary>
    /// Runs <paramref name="act"/> and what follows from it: by the workers, or by hand with each cost command simulated first.
    /// </summary>
    public static void Then(ManufacturingHarness h, bool byHand, Action act)
    {
        if (!byHand)
        {
            act();
            return;
        }

        h.Stop();
        act();
        Assert.NotEmpty(RestByHand(h));
        h.Start();
    }

    /// <summary>Every event again, to the same workers and to new ones: nothing is posted and no value changes.</summary>
    public static void AssertASecondRunPostsNothing(ManufacturingHarness h)
    {
        var (footprint, values) = (Footprint(h.Kernel), h.Values());
        h.Redeliver();
        h.Redeliver(freshWorkers: true);
        Assert.Equal(footprint, Footprint(h.Kernel));
        Assert.Equal(values, h.Values());
    }
}
