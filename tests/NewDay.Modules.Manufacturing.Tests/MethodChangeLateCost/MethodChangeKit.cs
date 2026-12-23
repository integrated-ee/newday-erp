using NewDay.Kernel;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.AverageLateCost.AverageLateCostKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.MethodChangeLateCost;

/// <summary>
/// Shared kit of #932 (docs/specs/costing.md, erratum of the decision lead, 22 Dec 2026): a late cost for goods booked before a
/// change of the costing method is shared as for an average item up to the change; the part of the goods on hand then goes to the
/// layer the change opened. The amounts are the ruling's worked cases.
/// </summary>
internal static class MethodChangeKit
{
    public const string Equity = "2900";

    /// <summary>What shipped goods cost until they are invoiced. A late cost of theirs goes to the cost of goods sold.</summary>
    public const string ShippedNotInvoiced = "1510";

    public static readonly DateOnly Jan1 = new(2027, 1, 1);

    public static readonly string[] Names =
    [
        "1 nothing else", "2 one issued before the change", "2 one issued after the change", "3 two issued at PLANT, then freight", "3 freight, then two issued at PLANT",
        "4 sent back, then freight", "4 freight, then sent back", "5 freight credited", "6 rule 1, two issued, then freight", "6 rule 1, freight, then two issued", "6 rule 1, price difference",
        "7 other stock, issued before and after", "8 issue reversed, then freight", "8 freight, then issue reversed",
        "9 carrying", "9 fifo", "10 carrying", "10 fifo",
        "11 fifo, some came back before the change", "12 fifo, two transfers", "13 sent back after some were issued, then freight", "13 freight, then sent back after some were issued",
    ];

    public static ChangeCostingMethod ToFifo(DateOnly date, OpeningValueBasis basis = OpeningValueBasis.Carrying, string item = W) =>
        new(Id(), item, date, CostingMethod.Fifo, basis, basis == OpeningValueBasis.Fifo ? Equity : null);

    public static ReverseCostingMethodChange ChangeBack(DateOnly date) => new(Id(), W, date);

    /// <summary>The goods invoice of the 10 WIDGET of GR-5 at 9.00 instead of 8.00: a price difference of 10.00.</summary>
    public static Command PriceDifferenceOf10(DateOnly date) => MatchInvoice(V1, "V1-9", date, Receipt, 1, 10m, 9.00m);

    /// <summary>
    /// Cases 1 to 8: 10 WIDGET received at PLANT at 8.00 (GR-5), 2 moved to SHOP on 28 Nov (ST-3) unless the case has no move, FIFO from
    /// 29 Nov (the change takes the next ST number), then freight of 10.00. Cases 9 and 10 are MF68's GLUE, bought instead of
    /// received, so that freight can name a receipt. Cases 11 to 13 are the orchestrator's rulings on returned goods, two transfers and a
    /// transfer sent back.
    /// </summary>
    public static Case Of(string name)
    {
        var move = Move(Plant, Shop, Nov(28), 2m);
        var change = ToFifo(Nov(29));
        var freight = Freight(Dec(5));
        (string, string, decimal, decimal)[] Stock(decimal pieces, decimal plant, decimal shopPieces, decimal shop) => [(W, Plant, pieces, plant), (W, Shop, shopPieces, shop)];
        return name switch
        {
            "1 nothing else" => new([], [move, change, freight], Stock(8m, 72.00m, 2m, 18.00m), [(Adjustment, 0m), (PriceDifference, 0m)]),
            "2 one issued before the change" => new([], [move, Issue(Nov(28), 1m), change, freight], Stock(8m, 72.00m, 1m, 9.00m), [(Adjustment, 9.00m), (PriceDifference, 0m)]),
            "2 one issued after the change" => new([], [move, change, Issue(Nov(30), 1m), freight], Stock(8m, 72.00m, 1m, 9.00m), [(Adjustment, 9.00m), (PriceDifference, 0m)]),
            "3 two issued at PLANT, then freight" => new([], [move, change, Issue(Nov(30), 2m, Plant), freight], Stock(6m, 54.00m, 2m, 18.00m), [(Adjustment, 18.00m), (PriceDifference, 0m)]),
            "3 freight, then two issued at PLANT" => new([], [move, change, freight, Issue(Dec(6), 2m, Plant)], Stock(6m, 54.00m, 2m, 18.00m), [(Adjustment, 18.00m), (PriceDifference, 0m)]),
            "4 sent back, then freight" => new([], [move, change, Undo("ST-3", Dec(1)), freight], Stock(10m, 90.00m, 0m, 0m), [(Adjustment, 0m), (PriceDifference, 0m)]),
            "4 freight, then sent back" => new([], [move, change, freight, Undo("ST-3", Dec(8))], Stock(10m, 90.00m, 0m, 0m), [(Adjustment, 0m), (PriceDifference, 0m)]),
            "5 freight credited" => new([], [move, change, Issue(Nov(30), 1m), freight, FreightCredit(Dec(12))], Stock(8m, 64.00m, 1m, 8.00m), [(Adjustment, 8.00m), (PriceDifference, 0m)]),
            "6 rule 1, two issued, then freight" => new([], [move, change, Issue(Nov(30), 2m, Plant), freight], Stock(6m, 54.00m, 2m, 16.00m), [(Adjustment, 18.00m), (PriceDifference, 2.00m)]),
            "6 rule 1, freight, then two issued" => new([], [move, change, freight, Issue(Dec(6), 2m, Plant)], Stock(6m, 54.00m, 2m, 16.00m), [(Adjustment, 18.00m), (PriceDifference, 2.00m)]),
            "6 rule 1, price difference" => new([], [move, change, Issue(Nov(30), 2m, Plant), PriceDifferenceOf10(Dec(5))], Stock(6m, 54.00m, 2m, 16.00m), [(Adjustment, 16.00m), (PriceDifference, 4.00m)]),
            "7 other stock, issued before and after" => new(
                [], [Issue(Nov(28), 5m, Plant), change, Issue(Nov(30), 5m, Plant), freight], [(W, Plant, 10m, 83.33m)], [(Adjustment, 86.67m), (PriceDifference, 0m)]),
            "8 issue reversed, then freight" => new([], [Issue(Nov(28), 4m, Plant), change, Undo("ST-3", Nov(30)), freight], [(W, Plant, 10m, 90.00m)], [(Adjustment, 0m), (PriceDifference, 0m)]),
            "8 freight, then issue reversed" => new([], [Issue(Nov(28), 4m, Plant), change, freight, Undo("ST-3", Dec(8))], [(W, Plant, 10m, 90.00m)], [(Adjustment, 0m), (PriceDifference, 0m)]),
            "9 carrying" => OfGlue("GR-6", OpeningValueBasis.Carrying, 150.00m, 160.00m, 0m),
            "9 fifo" => OfGlue("GR-6", OpeningValueBasis.Fifo, 210.00m, 150.00m, -50.00m),
            "10 carrying" => OfGlue("GR-5", OpeningValueBasis.Carrying, 150.00m, 160.00m, 0m),
            "10 fifo" => OfGlue("GR-5", OpeningValueBasis.Fifo, 200.00m, 160.00m, -50.00m),
            "11 fifo, some came back before the change" => new(
                [], [Issue(Dec(10), 4m, Plant), Issue(Dec(11), 3m, Plant), Undo("ST-3", Dec(12)), ToFifo(Jan1, OpeningValueBasis.Fifo), Freight(Jan(5))],
                [(W, Plant, 7m, 63.00m)], [(Adjustment, 27.00m), (Equity, 0m), (PriceDifference, 0m)]),

            // The freight is 1.00 a piece for the 8 moved first and 2.00 for the 4 moved then, of which 2 are the receipt's. All 8 have left,
            // with the consumption; of the 4, 2 are still there and 2 were issued.
            "12 fifo, two transfers" => new(
                [],
                [
                    Move(Plant, Shop, Dec(1), 8m), Move(Plant, Shop, Dec(2), 4m), Consume(Mo1, Dec(10), Unplanned(W, 8m)), Issue(Dec(11), 2m),
                    ToFifo(Jan1, OpeningValueBasis.Fifo), Freight(Jan(5)),
                ],
                [(W, Plant, 8m, 64.00m), (W, Shop, 2m, 17.00m)], [(Wip, 72.00m), (Adjustment, 17.00m), (Equity, 0m), (PriceDifference, 0m)]),

            // Of the 4 moved 3 are issued, at 9.00. The 4 that go back are the last of them and 3 others at 8.00, whose receipt is -24.00 on 4000.
            "13 sent back after some were issued, then freight" => SentBack(Undo("ST-3", Dec(4)), freight),
            "13 freight, then sent back after some were issued" => SentBack(freight, Undo("ST-3", Dec(8))),
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
        };

        Case SentBack(params Command[] last) => new(
            [], [Move(Plant, Shop, Nov(28), 4m), change, Issue(Nov(30), 3m), StockIn(Dec(1), Shop, RLine(W, 3m, 8.00m)), .. last],
            Stock(10m, 87.00m, 0m, 0m), [(Adjustment, 3.00m), (PriceDifference, 0m)]);
    }

    private static Case OfGlue(string receipt, OpeningValueBasis basis, decimal stock, decimal issued, decimal equity) => new(
        [],
        [StockOut(Dec(10), Plant, ILine(Glue, 100m)), ToFifo(Jan1, basis, Glue), ChargeInvoice(V4, "F-1", Jan(5), receipt, 1, 10.00m)],
        [(Glue, Plant, 100m, stock)],
        [(Adjustment, issued), (Equity, equity), (PriceDifference, 0m)]);

    public static Command[] GivensOf(string name) => name switch
    {
        _ when name.StartsWith("9 ", StringComparison.Ordinal) || name.StartsWith("10 ", StringComparison.Ordinal) =>
        [
            CreateV4(), LateCostRule(2, Nov(1)), Item(Glue, "Glue", "KG", Goods, CostingMethod.Average),
            Po(V1, Nov(1), Plant, PoLine(Glue, 100m, 1.00m)), IssuePo("PO-4"), Receive("PO-4", Nov(1), RcLine(1, 100m)),
            Po(V1, Dec(1), Plant, PoLine(Glue, 100m, 2.00m)), IssuePo("PO-5"), Receive("PO-5", Dec(1), RcLine(1, 100m)),
        ],
        // PLANT has 10 more at 8.00 before the receipt; as a purchase receipt of its own it would take GR-5.
        _ when name.StartsWith("7 ", StringComparison.Ordinal) => [new PostStockReceipt(Id(), Nov(1), Shop, [RLine(W, 10m, 8.00m)]), Move(Shop, Plant, Nov(1), 10m), .. Widgets()],
        // PLANT gets 10 more at 8.00 after the receipt.
        _ when name.StartsWith("12 ", StringComparison.Ordinal) => [.. Widgets(), StockIn(Nov(3), Plant, RLine(W, 10m, 8.00m))],
        _ => Widgets(name.StartsWith("6 ", StringComparison.Ordinal) ? 1 : 2),
    };

    public static ManufacturingHarness Books(params IEnumerable<Command> commands)
    {
        var h = NewHarness();
        Post(h, commands);
        return h;
    }

    // --- every way of taking goods out ----------------------------------------------------------------------------------------------

    public static readonly string[] Ways = ["issue", "count", "shipment", "consumption", "transfer", "purchase return"];

    /// <summary>An order at PLANT beside MO-1 at SHOP, for the consumption there.</summary>
    public static Command[] OrderAtPlant() => [CreateOrder(K, 10m, Nov(2)), Release("MO-2", Nov(2))];

    /// <summary>Takes WIDGET out at a location that has <paramref name="onHand"/>.</summary>
    public static Command[] Take(string way, string location, decimal onHand, decimal quantity, DateOnly date) => way switch
    {
        "issue" => [Issue(date, quantity, location)],
        "count" => [new PostStockCount(Id(), date, location, date, [Members.Jaan], "Count", [new StockCountLine(W, onHand - quantity)])],
        "shipment" =>
        [
            new CreateSalesOrder(Id(), C1, date, location, [new SalesOrderLineInput(W, quantity, 100.00m)]), new ReleaseSalesOrder(Id(), "SO-1"),
            new PostSalesShipment(Id(), "SO-1", date, [new SalesShipmentLineInput(1, quantity)]),
        ],
        "consumption" => [Consume(location == Shop ? Mo1 : "MO-2", date, Unplanned(W, quantity))],
        "transfer" => [Move(location, Store, date, quantity)],
        "purchase return" => [new PostPurchaseReturnShipment(Id(), V1, date, [new PurchaseReturnShipmentLineInput(Receipt, 1, quantity)])],
        _ => throw new ArgumentOutOfRangeException(nameof(way), way, null),
    };

    /// <summary>Brings back what <paramref name="taken"/> took.</summary>
    public static Command Back(string way, ExecutionResult taken, DateOnly date) => way switch
    {
        "shipment" => new ReverseSalesShipment(Id(), No(taken, "SH"), date),
        "consumption" => ReversePosting(No(taken, "MP"), date),
        "purchase return" => new ReversePurchaseReturnShipment(Id(), taken.Numbers.Single().Value, date),
        _ => Undo(No(taken, "ST"), date),
    };

    /// <summary>What the taken goods cost where they went: an account, or STORE's stock. Null for a purchase return, whose vendor side is not #932's.</summary>
    public static decimal? CostOf(string way, IReadOnlyCollection<JournalEntry> journal, IReadOnlyCollection<JournalEntry> before) => way switch
    {
        "issue" or "count" => Sum(journal, Adjustment) - Sum(before, Adjustment),
        "shipment" => Sum(journal, Cogs) + Sum(journal, ShippedNotInvoiced) - Sum(before, Cogs) - Sum(before, ShippedNotInvoiced),
        "consumption" => Sum(journal, Wip) - Sum(before, Wip),
        "transfer" => Sum(journal, InventoryAccount, new StockRef(W, Store)),
        _ => null,
    };
}
