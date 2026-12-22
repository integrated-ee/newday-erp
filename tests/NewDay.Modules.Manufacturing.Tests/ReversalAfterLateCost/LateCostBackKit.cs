using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.ReversalAfterLateCost;

/// <summary>
/// Shared kit of #911 (docs/specs/costing.md, erratum of 22 Dec 2026): goods that come back by a reversal come back at the cost
/// they were taken at plus everything forwarded to them later. The oracle is the same company whose late costs all come after
/// the reversals (MF83), which was right before #911 except for average items (COST87, COST88).
/// <para>The commands name their documents, so a history is the same on both kernels.</para>
/// </summary>
internal static class LateCostBackKit
{
    public const string Box = "KIT-BOX";
    public const string Mo1 = "MO-1";
    public const string Mo2 = "MO-2";

    /// <summary>The receipt whose lines the freight is charged on.</summary>
    private const string Receipt = "GR-5";

    /// <summary>The lines of <see cref="Receipt"/>: 10 PASTE (FIFO), 10 WIDGET (average), 2 CONTROLLER (specific), 10 BOARD (standard), 2.00 each.</summary>
    private static readonly string[] Bought = [Paste, W, Ctrl, B];

    // --- bought goods and freight ---------------------------------------------------------------------------------------------

    /// <summary>On top of G-STOCK: late-cost rule 2, GR-5 on 2 Nov, and MO-1, an order that can consume any of it.</summary>
    public static Command[] BoughtGoods() =>
    [
        CreateV4(), LateCostRule(2, Nov(1)), Item(Paste, "Paste", "PCS", Goods, CostingMethod.Fifo),
        Po(V1, Nov(2), Plant, PoLine(Paste, 10m, 2.00m), PoLine(W, 10m, 2.00m), PoLine(Ctrl, 2m, 2.00m), PoLine(B, 10m, 2.00m)), IssuePo("PO-4"),
        Receive("PO-4", Nov(2), RcLine(1, 10m), RcLine(2, 10m), new PurchaseReceiptLineInput(3, 2m, Serials: ["S-1", "S-2"]), RcLine(4, 10m)),
        CreateOrder(K, 10m, Nov(2)), Release(Mo1, Nov(2)),
    ];

    /// <summary>Freight on the item's line of GR-5.</summary>
    public static PostPurchaseInvoice Freight(string item, string invoice, DateOnly date, decimal amount = 5.00m) =>
        ChargeInvoice(V4, invoice, date, Receipt, Array.IndexOf(Bought, item) + 1, amount);

    /// <summary>The carrier credits that freight.</summary>
    public static PostStandalonePurchaseCreditMemo FreightCredit(string item, string memo, DateOnly date, decimal amount = 5.00m) =>
        ChargeCredit(V4, memo, date, Receipt, Array.IndexOf(Bought, item) + 1, amount);

    /// <summary>Goods taken on 5 Nov, and the one command that brings them back on 12 Nov.</summary>
    /// <param name="Take">4 of the item (CONTROLLER: S-1).</param>
    /// <param name="Back">Brings all of it back, or for a customer return 1 of 4.</param>
    public sealed record Taken(Command[] Take, Command Back);

    public static Taken Of(string item, string path)
    {
        IReadOnlyList<string>? serials = item == Ctrl ? ["S-1"] : null;
        var quantity = serials is null ? 4m : 1m;
        var (on, back) = (Nov(5), Nov(12));
        Command[] ship =
        [
            new CreateSalesOrder(Id(), C1, on, Plant, [new SalesOrderLineInput(item, quantity, 100.00m)]), new ReleaseSalesOrder(Id(), "SO-1"),
            new PostSalesShipment(Id(), "SO-1", on, [new SalesShipmentLineInput(1, quantity, Serials: serials)]),
        ];
        return path switch
        {
            "issue" => new([StockOut(on, Plant, new StockIssueLine(item, quantity, Serials: serials))], new ReverseStockDocument(Id(), "ST-3", back)),
            "count" => new([new PostStockCount(Id(), on, Plant, on, [Members.Jaan], "Spot count", [new StockCountLine(item, 6m)])], new ReverseStockDocument(Id(), "ST-3", back)),
            "transfer" => new([new PostStockTransfer(Id(), on, Plant, Shop, [new StockTransferLine(item, quantity, Serials: serials)])], new ReverseStockDocument(Id(), "ST-3", back)),
            "consumption" => new([Consume(Mo1, on, new ProductionConsumptionLine(quantity, ItemNo: item, Serials: serials))], ReversePosting("MP-1", back)),
            "purchase return" => new(
                [new PostPurchaseReturnShipment(Id(), V1, on, [new PurchaseReturnShipmentLineInput(Receipt, Array.IndexOf(Bought, item) + 1, quantity, Serials: serials)])],
                new ReversePurchaseReturnShipment(Id(), "PRT-1", back)),
            "shipment" => new(ship, new ReverseSalesShipment(Id(), "SH-1", back)),
            "customer return" => new(ship, new PostSalesReturnReceipt(Id(), C1, back, [new SalesReturnReceiptLineInput("SH-1", 1, 1m, Serials: serials)])),
            _ => throw new ArgumentOutOfRangeException(nameof(path), path, null),
        };
    }

    // --- books of before the fix --------------------------------------------------------------------------------------------------

    /// <summary>
    /// What the fixture's books hold (COST91), all but the last costed by the code before #911: on 5 Nov 4 PASTE are issued (ST-3),
    /// 4 WIDGET shipped (SH-1), 2 PASTE consumed by MO-1 (MP-1) and S-1 issued (ST-4); 5.00 of freight on each item; all of
    /// it reversed on 12 Nov.
    /// </summary>
    public static Command[] BooksOfBefore() =>
    [
        .. BoughtGoods(), .. Of(Paste, "issue").Take, .. Of(W, "shipment").Take, Consume(Mo1, Nov(5), Unplanned(Paste, 2m)), .. Of(Ctrl, "issue").Take,
        Freight(Paste, "F-1", Nov(10)), Freight(W, "F-2", Nov(10)), Freight(Ctrl, "F-3", Nov(10)),
        new ReverseStockDocument(Id(), "ST-3", Nov(12)), new ReverseSalesShipment(Id(), "SH-1", Nov(12)), ReversePosting("MP-1", Nov(12)),
    ];

    /// <summary>The last: S-1 comes back while item costing is behind, so the new code costs it.</summary>
    public static ReverseStockDocument NotCostedBefore() => new(Id(), "ST-4", Nov(12));

    // --- kits and their order's late cost ---------------------------------------------------------------------------------------

    /// <summary>
    /// On top of G-STOCK, all costed: MO-1 (KIT 10) and MO-2 (KIT-BOX 10) released 20 Nov; on 28 Nov MO-1 consumes SCREW 40
    /// (MP-1) and puts out KIT 4 (MP-2, 1.60).
    /// </summary>
    public static Command[] Kits() =>
    [
        Item(Box, "Kit box", "PCS", Products, CostingMethod.Fifo), Bom(Box, V1Code, Oct(1), Line(K, 1m), Line(R, 0.5m)), Certify(Box, V1Code),
        CreateOrder(K, 10m, Nov(20)), Release(Mo1, Nov(20)), CreateOrder(Box, 10m, Nov(20)), Release(Mo2, Nov(20)),
        Consume(Mo1, Nov(28), Comp(1, 40m)), Output(Mo1, Nov(28), 4m),
    ];

    /// <summary>SCREW 10 (1.00) more on MO-1: +0.40 for the 4 KIT, 0.10 each.</summary>
    public static PostProductionConsumption LateScrew(DateOnly date) => Consume(Mo1, date, Comp(1, 10m));

    /// <summary>KIT 2 (0.80) taken on <paramref name="on"/>, and what brings them back.</summary>
    public static Taken KitsTaken(string path, DateOnly on, DateOnly back) => path switch
    {
        "issue" => new([StockOut(on, Plant, ILine(K, 2m))], new ReverseStockDocument(Id(), "ST-3", back)),
        "shipment" => new(
            [
                new CreateSalesOrder(Id(), C1, on, Plant, [new SalesOrderLineInput(K, 2m, 100.00m)]), new ReleaseSalesOrder(Id(), "SO-1"),
                new PostSalesShipment(Id(), "SO-1", on, [new SalesShipmentLineInput(1, 2m)]),
            ],
            new ReverseSalesShipment(Id(), "SH-1", back)),
        "consumption" => new([Consume(Mo2, on, Comp(1, 2m))], ReversePosting("MP-3", back)),
        _ => throw new ArgumentOutOfRangeException(nameof(path), path, null),
    };

    // --- running ----------------------------------------------------------------------------------------------------------------

    /// <summary>A company that ran the commands with both workers never behind.</summary>
    public static ManufacturingHarness Company(Command[] givens, params IEnumerable<Command> commands)
    {
        var h = NewHarness(givens);
        Post(h, commands);
        return h;
    }

    public static void Post(ManufacturingHarness h, params IEnumerable<Command> commands)
    {
        foreach (var command in commands)
        {
            h.Run(command);
        }
    }

    // --- reading ----------------------------------------------------------------------------------------------------------------

    public static IEnumerable<JournalEntry> JournalOf(ManufacturingHarness h) => h.Kernel.Journal.Select(e => e.Entry);

    /// <summary>
    /// The balance of every primary account other than 0: work in progress by order, stock by item and location, the rest by party.
    /// </summary>
    public static string[] Balances(IEnumerable<JournalEntry> journal) => Texts(ByKey(journal, _ => ""));

    /// <summary>The same for each month.</summary>
    public static string[] Months(IEnumerable<JournalEntry> journal) => Texts(ByKey(journal, d => d.ToString("yyyy-MM ", CultureInfo.InvariantCulture)));

    private static string[] Texts(Dictionary<string, decimal> sums) =>
        [.. sums.Where(x => x.Value != 0m).Select(x => string.Create(CultureInfo.InvariantCulture, $"{x.Key} {x.Value:0.00}")).Order(StringComparer.Ordinal)];

    private static Dictionary<string, decimal> ByKey(IEnumerable<JournalEntry> journal, Func<DateOnly, string> period, Func<string, string>? account = null) =>
        journal.SelectMany(e => e.Lines.Where(l => l.Ledger is null).Select(l => (e.PostingDate, Line: l)))
            .GroupBy(x => string.Create(CultureInfo.InvariantCulture, $"{period(x.PostingDate)}{account?.Invoke(x.Line.Account) ?? x.Line.Account} {x.Line.CostObject?.Id} {(x.Line.Stock is { } s ? s.Item + "/" + s.Location : "")} {x.Line.Party}"))
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Line.Amount.Amount));

    /// <summary>
    /// The largest difference of a balance between the two companies, with its account. An average item's shipment that is not
    /// invoiced has a freight that was there before it in shipped not invoiced, one that came later in COGS: with
    /// <paramref name="sniIsCogs"/> the two are one account.
    /// </summary>
    public static (decimal Amount, string Account) LargestDifference(ManufacturingHarness expected, ManufacturingHarness actual, bool sniIsCogs = false)
    {
        var (e, a) = (Sums(expected), Sums(actual));
        return e.Keys.Union(a.Keys).Select(k => (Math.Abs(e.GetValueOrDefault(k) - a.GetValueOrDefault(k)), k)).Append((0m, "")).Max();

        Dictionary<string, decimal> Sums(ManufacturingHarness h) => ByKey(JournalOf(h), _ => "", account => sniIsCogs && account == Sni ? Cogs : account);
    }

    /// <summary>The primary lines of the CA entries after <paramref name="after"/>: date, account, amount, item and location, order.</summary>
    public static (DateOnly Date, string Account, decimal Amount, string? Stock, string? Order)[] CaLines(InMemoryKernel kernel, long after) =>
    [
        .. CaEntries(kernel).Where(e => e.Sequence > after).SelectMany(e => e.Entry.Lines.Where(l => l.Ledger is null)
            .Select(l => (e.Entry.PostingDate, l.Account, l.Amount.Amount, l.Stock is { } s ? s.Item + "/" + s.Location : null, l.CostObject?.Id))),
    ];

    /// <summary>The log, the journal, the numbers and every stream's state and version.</summary>
    public static string Everything(InMemoryKernel kernel) => Json(new
    {
        footprint = Footprint(kernel),
        streams = kernel.Streams().Select(s => new { stream = s.Key.ToString(), s.Value.Version, s.Value.State }).ToArray(),
    });

    /// <summary>
    /// True after any history: nothing waits, every entry sums to zero, a FIFO or specific item's account holds what its layers hold,
    /// a replay rebuilds the state, and every event given again to new workers changes nothing.
    /// </summary>
    public static void AssertSettled(ManufacturingHarness h)
    {
        EveryInboxIsCaughtUp(h.Kernel);
        EveryEntryBalances(h.Kernel);
        foreach (var (item, account) in new[] { (Paste, InventoryAccount), (Ctrl, InventoryAccount), (K, FinishedGoods), (Box, FinishedGoods) })
        {
            foreach (var location in new[] { Plant, Shop })
            {
                InventoryEqualsTheLayers(h.Kernel, item, location, account);
            }
        }

        ReplayAssert.RebuildsIdenticalState(h.Kernel);
        var before = Everything(h.Kernel);
        h.Redeliver(freshWorkers: true);
        Assert.Equal(before, Everything(h.Kernel));
    }
}
