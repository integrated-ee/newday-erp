using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Manufacturing.Tests.CycData;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.AverageLateCost;

/// <summary>
/// Shared kit of #923 (docs/specs/costing.md, erratum of the decision lead, 22 Dec 2026): a late cost that reaches an average item by
/// a notice counts from the movement it names, as if the goods had arrived with it. The amounts are the ruling's worked cases.
/// </summary>
internal static class AverageLateCostKit
{
    public const string Store = "STORE";
    public const string Mo1 = "MO-1";
    public const string Receipt = "GR-5";
    public const string Coat = "COAT-F";

    /// <summary>
    /// Freight is 10.00 on the 10 WIDGET of GR-5 (8.00 each, at PLANT), 2 of which are moved to SHOP on 28 Nov: 2.00 is for them.
    /// </summary>
    /// <param name="Givens">Set up on top of <see cref="Widgets"/>.</param>
    /// <param name="Bookings">What the case books, in order. The commands name their documents.</param>
    /// <param name="Stock">What each location's stock account holds at the end: quantity and value.</param>
    /// <param name="Accounts">What the bookings leave on other accounts, 0 included.</param>
    public sealed record Case(Command[] Givens, Command[] Bookings, (string Item, string Location, decimal Quantity, decimal Value)[] Stock, (string Account, decimal Amount)[] Accounts);

    public static readonly string[] Names =
    [
        "1 one issued", "2 other stock there", "3 both issued", "4 one moved on", "5 one consumed", "6 issue reversed, then freight", "6 freight, then issue reversed",
        "7 transfer reversed, then freight", "7 freight, then transfer reversed", "8 freight credited", "9 rule 1", "10 returned output reversed",
    ];

    public static TheoryData<string> Cases => [.. Names];

    /// <summary>WIDGET 10 at 8.00 received at PLANT on 2 Nov (GR-5), and MO-1, an order at SHOP.</summary>
    public static Command[] Widgets(int rule = 2) =>
    [
        CreateV4(), LateCostRule(rule, Nov(1)), new CreateLocation(Id(), Store, "Store"),
        Po(V1, Nov(2), Plant, PoLine(W, 10m, 8.00m)), IssuePo("PO-4"), Receive("PO-4", Nov(2), RcLine(1, 10m)),
        CreateOrder(K, 10m, Nov(2), location: Shop), Release(Mo1, Nov(2)),
    ];

    public static PostStockTransfer Move(string from, string to, DateOnly date, decimal quantity, string item = W) => new(Id(), date, from, to, [new StockTransferLine(item, quantity)]);

    public static PostStockIssue Issue(DateOnly date, decimal quantity, string location = Shop, string item = W) => StockOut(date, location, ILine(item, quantity));

    public static ReverseStockDocument Undo(string document, DateOnly date) => new(Id(), document, date);

    public static PostPurchaseInvoice Freight(DateOnly date, string invoice = "F-1", decimal amount = 10.00m) => ChargeInvoice(V4, invoice, date, Receipt, 1, amount);

    public static PostStandalonePurchaseCreditMemo FreightCredit(DateOnly date, string memo = "C-1", decimal amount = 10.00m) => ChargeCredit(V4, memo, date, Receipt, 1, amount);

    /// <summary>G-STOCK takes ST-1 and ST-2, so the first stock document here is ST-3.</summary>
    public static Case Of(string name)
    {
        var move = Move(Plant, Shop, Nov(28), 2m);
        return name switch
        {
            "1 one issued" => new([], [move, Issue(Dec(5), 1m), Freight(Nov(30))], [(W, Plant, 8m, 72.00m), (W, Shop, 1m, 9.00m)], [(Adjustment, 9.00m), (PriceDifference, 0m)]),
            "2 other stock there" => new(
                [StockIn(Nov(3), Shop, RLine(W, 10m, 8.00m))], [move, Issue(Dec(5), 6m), Freight(Nov(30))],
                [(W, Plant, 8m, 72.00m), (W, Shop, 6m, 49.00m)], [(Adjustment, 49.00m), (PriceDifference, 0m)]),
            "3 both issued" => new([], [move, Issue(Dec(5), 2m), Freight(Nov(30))], [(W, Plant, 8m, 72.00m), (W, Shop, 0m, 0m)], [(Adjustment, 18.00m), (PriceDifference, 0m)]),
            "4 one moved on" => new(
                [], [move, Move(Shop, Store, Dec(5), 1m), Freight(Nov(30))],
                [(W, Plant, 8m, 72.00m), (W, Shop, 1m, 9.00m), (W, Store, 1m, 9.00m)], [(PriceDifference, 0m)]),
            "5 one consumed" => new(
                [], [move, Consume(Mo1, Dec(5), Unplanned(W, 1m)), Freight(Nov(30))],
                [(W, Plant, 8m, 72.00m), (W, Shop, 1m, 9.00m)], [(Wip, 9.00m), (PriceDifference, 0m)]),
            "6 issue reversed, then freight" => new(
                [], [move, Issue(Dec(5), 1m), Undo("ST-4", Dec(8)), Freight(Nov(30))], [(W, Plant, 8m, 72.00m), (W, Shop, 2m, 18.00m)], [(Adjustment, 0m), (PriceDifference, 0m)]),
            "6 freight, then issue reversed" => new(
                [], [move, Issue(Dec(5), 1m), Freight(Nov(30)), Undo("ST-4", Dec(8))], [(W, Plant, 8m, 72.00m), (W, Shop, 2m, 18.00m)], [(Adjustment, 0m), (PriceDifference, 0m)]),
            "7 transfer reversed, then freight" => new([], [move, Undo("ST-3", Dec(8)), Freight(Dec(9))], [(W, Plant, 10m, 90.00m), (W, Shop, 0m, 0m)], [(PriceDifference, 0m)]),
            "7 freight, then transfer reversed" => new([], [move, Freight(Nov(30)), Undo("ST-3", Dec(8))], [(W, Plant, 10m, 90.00m), (W, Shop, 0m, 0m)], [(PriceDifference, 0m)]),
            "8 freight credited" => new(
                [], [move, Issue(Dec(5), 1m), Freight(Nov(30)), FreightCredit(Dec(12))], [(W, Plant, 8m, 64.00m), (W, Shop, 1m, 8.00m)], [(Adjustment, 8.00m), (PriceDifference, 0m)]),
            "9 rule 1" => new([], [move, Issue(Dec(5), 1m), Freight(Nov(30))], [(W, Plant, 8m, 72.00m), (W, Shop, 1m, 8.00m)], [(Adjustment, 8.00m), (PriceDifference, 2.00m)]),

            // SPENT is average and in no cycle: COAT-F uses 10 SOLVENT per batch and gives back 4 SPENT at SOLVENT's 1.00 each. SHOP
            // has 4 SPENT moved in at 1.00 each, and 5.00 of freight on the 10 received is 2.00 for them. The reversal takes the
            // last 4 at 5.00; they were posted at 4.00, so the order keeps the 1.00 (#910: its reversal difference).
            "10 returned output reversed" => new(
                [
                    Item(Solvent, "Solvent", "L", Goods, CostingMethod.Average), Item(Spent, "Spent solvent", "L", Goods, CostingMethod.Average), Item(Coat, "Coat", "PCS", Products, CostingMethod.Fifo),
                    CoBom(Coat, V1Code, Oct(1), [Line(Solvent, 10m)], [new BomOutput(Coat, 1m), ReturnedOutput(Spent, 4m, Solvent, null)], new BomAllocation(AllocationMethod.Physical)), Certify(Coat, V1Code),
                    Po(V1, Nov(3), Plant, PoLine(Spent, 10m, 1.00m)), IssuePo("PO-5"), Receive("PO-5", Nov(3), RcLine(1, 10m)), StockIn(Nov(3), Shop, RLine(Solvent, 10m, 1.00m)),
                    new CreateProductionOrder(Id(), Coat, Shop, Nov(20), 0m).WithBatches(1m), Release("MO-2", Nov(20)), Consume("MO-2", Nov(27), Comp(1, 10m)),
                ],
                [
                    Move(Plant, Shop, Nov(28), 4m, Spent), OutputLines("MO-2", Dec(1), OutLine(2, 4m)), Issue(Dec(5), 4m, item: Spent), ReversePosting("MP-2", Dec(8)),
                    ChargeInvoice(V4, "F-1", Nov(30), "GR-6", 1, 5.00m),
                ],
                [(Spent, Plant, 6m, 9.00m), (Spent, Shop, 0m, 0m)], [(Adjustment, 5.00m), (Wip, 1.00m), (PriceDifference, 0m)]),
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
        };
    }

    public static Command[] GivensOf(string name) => [.. Widgets(name == "9 rule 1" ? 1 : 2), .. Of(name).Givens];

    /// <summary>
    /// The books of COST108, written before the fix with costing that kept up: 2 WIDGET moved to SHOP, 1 issued; 2 moved to STORE, both
    /// issued; then freight of 10.00, 2.00 for each pair. SHOP is left with 1 piece at 10.00 (1.00 too much) and STORE with 2.00 and
    /// no stock. Then a second freight of 10.00 that nothing has costed.
    /// </summary>
    public static Command[] BooksOfBefore() =>
    [
        .. Widgets(), Move(Plant, Shop, Nov(28), 2m), Move(Plant, Store, Nov(28), 2m), Issue(Dec(5), 1m), Issue(Dec(5), 2m, Store), Freight(Nov(30)),
    ];

    public static Command NotCostedBefore() => Freight(Dec(9), "F-2");

    // --- running ------------------------------------------------------------------------------------------------------------------

    public static void Post(ManufacturingHarness h, params IEnumerable<Command> commands)
    {
        foreach (var command in commands)
        {
            h.Run(command);
        }
    }

    // --- reading ------------------------------------------------------------------------------------------------------------------

    public static IEnumerable<JournalEntry> JournalOf(ManufacturingHarness h) => h.Kernel.Journal.Select(e => e.Entry);

    /// <summary>The balance of a primary account, of one item and location or of all.</summary>
    public static decimal Sum(IEnumerable<JournalEntry> journal, string account, StockRef? stock = null) =>
        journal.SelectMany(e => e.Lines).Where(l => l.Ledger is null && l.Account == account && (stock is null || l.Stock == stock)).Sum(l => l.Amount.Amount);

    /// <summary>Every balance other than 0: work in progress by order, stock by item and location, the rest by party.</summary>
    public static string[] Balances(IEnumerable<JournalEntry> journal) =>
    [
        .. journal.SelectMany(e => e.Lines).Where(l => l.Ledger is null)
            .GroupBy(l => string.Create(CultureInfo.InvariantCulture, $"{l.Account} {l.CostObject?.Id} {(l.Stock is { } s ? s.Item + "/" + s.Location : "")} {l.Party}"))
            .Select(g => (g.Key, Amount: g.Sum(l => l.Amount.Amount))).Where(x => x.Amount != 0m)
            .Select(x => string.Create(CultureInfo.InvariantCulture, $"{x.Key} {x.Amount:0.00}")).Order(StringComparer.Ordinal),
    ];

    /// <summary>The primary lines of the CA entries after <paramref name="after"/>: date, account, amount, item and location.</summary>
    public static (DateOnly Date, string Account, decimal Amount, string? Stock)[] CaLines(InMemoryKernel kernel, long after) =>
    [
        .. CaEntries(kernel).Where(e => e.Sequence > after).SelectMany(e => e.Entry.Lines.Where(l => l.Ledger is null)
            .Select(l => (e.Entry.PostingDate, l.Account, l.Amount.Amount, l.Stock is { } s ? s.Item + "/" + s.Location : null))),
    ];

    /// <summary>The case's amounts, given what the accounts held before its bookings.</summary>
    public static void AssertCase(Case x, IReadOnlyCollection<JournalEntry> before, IReadOnlyCollection<JournalEntry> after)
    {
        Assert.Equal(x.Stock.Select(s => (s.Item, s.Location, s.Value)), x.Stock.Select(s => (s.Item, s.Location, Sum(after, InventoryAccount, new StockRef(s.Item, s.Location)))));
        Assert.Equal(x.Accounts, x.Accounts.Select(a => (a.Account, Sum(after, a.Account) - Sum(before, a.Account))));
    }

    /// <summary>
    /// What <c>cost.layers</c> shows an item has at a location: the quantity and the whole value, late costs included. An average item has
    /// one row, the pool, whose value holds them. An item changed to FIFO has a row for each open layer (goods that come back are a layer
    /// of their own), with the later costs beside the base value.
    /// </summary>
    public static async Task<(decimal Quantity, decimal Value)> PoolAsync(InMemoryKernel kernel, string item, string location)
    {
        var rows = await LayersAsync(kernel, item, location);
        Assert.True(rows.Count <= 1 || rows.All(r => r.DocumentNo is not null), $"{item}/{location} has a pool and {rows.Count - 1} other rows.");
        return (rows.Sum(r => r.QuantityLeft), rows.Sum(r => r.ValueLeft + (r.LaterCostsLeft ?? 0m)));
    }

    public static async Task<IReadOnlyList<CostLayerRow>> LayersAsync(InMemoryKernel kernel, string item, string location) =>
        [.. await All<CostLayerRow>(kernel, InventoryReadNames.CostLayers, F(("itemNo", item), ("locationCode", location)))];

    /// <summary>The log, the journal, the numbers and every stream's state and version.</summary>
    public static string Everything(InMemoryKernel kernel) => Json(new
    {
        footprint = Footprint(kernel),
        streams = kernel.Streams().Select(s => new { stream = s.Key.ToString(), s.Value.Version, s.Value.State }).ToArray(),
    });

    /// <summary>
    /// True after any history: nothing waits, every entry sums to zero, <c>cost.layers</c> shows what the stock account holds, quantity 0 has
    /// value 0, a replay rebuilds the state, and every event given again to new workers changes nothing.
    /// </summary>
    public static async Task AssertSettledAsync(ManufacturingHarness h, params (string Item, string Location)[] places)
    {
        EveryInboxIsCaughtUp(h.Kernel);
        EveryEntryBalances(h.Kernel);
        Assert.Empty(await All<CostPendingRow>(h.Kernel, InventoryReadNames.CostPending));
        foreach (var (item, location) in places)
        {
            var (quantity, value) = await PoolAsync(h.Kernel, item, location);
            Assert.Equal((item, location, Position(h.Kernel, item, location).Quantity, StockBalance(h.Kernel, InventoryAccount, item, location)), (item, location, quantity, value));
            Assert.True(quantity != 0m || value == 0m, $"{item}/{location} holds {value} without stock.");
        }

        ReplayAssert.RebuildsIdenticalState(h.Kernel);
        var before = Everything(h.Kernel);
        h.Redeliver(freshWorkers: true);
        Assert.Equal(before, Everything(h.Kernel));
    }
}
