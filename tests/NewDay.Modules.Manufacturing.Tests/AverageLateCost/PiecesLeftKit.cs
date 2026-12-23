using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing.Tests.ForwardingPages;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.AverageLateCost.AverageLateCostKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.AverageLateCost;

/// <summary>
/// The cases of COST144 (docs/specs/costing.md, erratum of the decision lead, 23 Dec 2026, #1069): a receipt of an average item has no more pieces left
/// than its location has on hand. A transfer or a customer's return is reversed after some of its goods left, so it takes pieces of the receipt.
/// </summary>
internal static class PiecesLeftKit
{
    /// <summary>The receipt that the late cost is for. GR-5 is the one of the givens.</summary>
    public const string Second = "GR-6";

    public static readonly string[] Names =
    [
        "1 transfer reversed, no stock left", "2 then more received", "3 transfer reversed, one piece left", "4 transfer reversed, then the issue",
        "5 the issue reversed, then the transfer", "6 issued after the receipt", "7 return reversed, no stock left", "8 one of two returns reversed, no stock left",
        "9 one of two returns reversed, two pieces left", "10 two shipments", "11 shipped after the receipt", "12 two lines received",
    ];

    /// <summary>What a case leaves on the stock accounts of PLANT and SHOP, and what it books on three others.</summary>
    /// <param name="Plant">1500 at PLANT.</param>
    /// <param name="Shop">1500 at SHOP.</param>
    /// <param name="Shipped">1510, shipped not invoiced: the cost at which goods were shipped. No case has a sales invoice.</param>
    /// <param name="Cogs">4010, cost of goods sold: the shipped goods' part of a late cost.</param>
    /// <param name="Adjusted">4000, the item's adjustment account.</param>
    public sealed record Amounts(decimal Plant, decimal Shop, decimal Shipped, decimal Cogs, decimal Adjusted);

    /// <param name="Givens">WIDGET received at PLANT on 2 Nov as GR-5.</param>
    /// <param name="Bookings">The bookings, the late cost among them.</param>
    /// <param name="Result">What they leave.</param>
    public sealed record Case(Command[] Givens, Command[] Bookings, Amounts Result);

    /// <summary>The case <paramref name="name"/>.</summary>
    /// <param name="name">One of <see cref="Names"/>.</param>
    /// <param name="first">True: the late cost is booked before the (first) reversal. False: last.</param>
    /// <param name="oneDay">True: everything is booked on 5 Dec, so that costing takes several movements in one batch. False: a day each from 28 Nov.</param>
    /// <param name="odd">True: every price and late cost has a few cents more, so that they do not divide evenly. The case has no result then.</param>
    public static Case Of(string name, bool first, bool oneDay, bool odd = false)
    {
        var story = new Story(first, oneDay, odd);
        return name.Split(' ')[0] switch
        {
            "1" => story.Move(2m).Issue(1m).Receive(1m, 5.00m).LateCost(1.00m).Undo("ST-3").Case(Bought(10m, 8.00m), new(78.00m, 0m, 0m, 0m, 8.00m)),
            "2" => story.Move(2m).Issue(1m).Receive(1m, 5.00m).LateCost(1.00m).Undo("ST-3").Receive(5m, 5.00m).Case(Bought(10m, 8.00m), new(78.00m, 25.00m, 0m, 0m, 8.00m)),
            "3" => story.Move(4m).Issue(4m).Receive(5m, 5.00m).LateCost(5.00m).Undo("ST-3")
                .Case(Bought(10m, 5.00m), first ? new(50.00m, 10.00m, 0m, 0m, 20.00m) : new(54.00m, 6.00m, 0m, 0m, 20.00m)),
            "4" => story.Move(5m).Issue(1m).Receive(1m, 5.00m).LateCost(1.00m).Undo("ST-3").Undo("ST-4").Case(Bought(10m, 8.00m), new(78.00m, 8.00m, 0m, 0m, 0m)),
            "5" => story.Move(2m).Issue(2m).Receive(1m, 5.00m).LateCost(1.00m).Undo("ST-4").Undo("ST-3").Case(Bought(10m, 8.00m), new(80.00m, 6.00m, 0m, 0m, 0m)),
            "6" => story.Move(2m).Receive(1m, 5.00m).Issue(1m).LateCost(1.00m).Undo("ST-3").Undo("ST-4").Case(Bought(10m, 8.00m), new(78.00m, 8.00m, 0m, 0m, 0m)),
            "7" => story.Ship(1m).Return("SH-1", 1m).Issue(1m, Plant).Receive(1m, 5.00m, Plant).LateCost(1.00m).UndoReturn("SRT-1").Case(Bought(1m, 8.00m), new(0m, 0m, 8.00m, 0m, 6.00m)),
            "8" => story.Ship(5m).Return("SH-1", 2m).Return("SH-1", 1m).Issue(3m, Plant).Receive(2m, 5.00m, Plant).LateCost(2.00m).UndoReturn("SRT-1")
                .Case(Bought(5m, 8.00m), new(0m, 0m, 32.00m, 0m, 20.00m)),
            "9" => story.Ship(5m).Return("SH-1", 2m).Return("SH-1", 1m).Issue(3m, Plant).Receive(4m, 8.00m, Plant).LateCost(4.00m).UndoReturn("SRT-1")
                .Case(Bought(5m, 8.00m), first ? new(20.00m, 0m, 32.00m, 0m, 24.00m) : new(18.00m, 0m, 32.00m, 0m, 26.00m)),
            "10" => story.Ship(3m).Return("SH-1", 1m).Issue(1m, Plant).Receive(4m, 8.00m, Plant).Ship(2m).Return("SH-2", 2m).LateCost(4.00m).UndoReturn("SRT-1").UndoReturn("SRT-2")
                .Case(Bought(3m, 8.00m), first ? new(10.00m, 0m, 40.00m, 2.00m, 8.00m) : new(9.00m, 0m, 40.00m, 2.00m, 9.00m)),
            "11" => story.Ship(4m).Return("SH-1", 4m).LateCost(10.00m, Receipt).UndoReturn("SRT-1").Case(Bought(10m, 8.00m), new(54.00m, 0m, 32.00m, 4.00m, 0m)),
            "12" => story.Move(2m).Issue(2m).Receive(1m, 8.00m, more: 2m).LateCost(1.00m).Undo("ST-3").Case(Bought(10m, 8.00m), new(80.00m, 9.00m, 0m, 0m, 16.00m)),
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
        };
    }

    /// <summary>WIDGET received at PLANT on 2 Nov (GR-5), late-cost rule 2.</summary>
    public static Command[] Bought(decimal quantity, decimal price) =>
        [CreateV4(), LateCostRule(2, Nov(1)), Po(V1, Nov(2), Plant, PoLine(W, quantity, price)), IssuePo("PO-4"), Receive("PO-4", Nov(2), RcLine(1, quantity))];

    /// <summary>The locations where a case has WIDGET.</summary>
    public static (string Item, string Location)[] Places(Case x) => x.Bookings.OfType<PostStockTransfer>().Any() ? [(W, Plant), (W, Shop)] : [(W, Plant)];

    /// <summary>What the accounts hold after a case, less what they held before it.</summary>
    public static Amounts AmountsOf(IReadOnlyCollection<JournalEntry> before, IReadOnlyCollection<JournalEntry> after) => new(
        Sum(after, InventoryAccount, new StockRef(W, Plant)), Sum(after, InventoryAccount, new StockRef(W, Shop)),
        Sum(after, Sni) - Sum(before, Sni), Sum(after, Cogs) - Sum(before, Cogs), Sum(after, Adjustment) - Sum(before, Adjustment));

    /// <summary>What the bookings between two journals put on the accounts of a case.</summary>
    public static Amounts SpreadOf(IReadOnlyCollection<JournalEntry> before, IReadOnlyCollection<JournalEntry> after)
    {
        decimal On(string account, StockRef? stock = null) => stock is null ? Sum(after, account) - Sum(before, account) : Sum(after, account, stock) - Sum(before, account, stock);
        return new(On(InventoryAccount, new StockRef(W, Plant)), On(InventoryAccount, new StockRef(W, Shop)), On(Sni), On(Cogs), On(Adjustment));
    }

    /// <summary>A company whose batches have only 8 names to pass late costs on, with G-STOCK and <paramref name="givens"/>.</summary>
    public static ManufacturingHarness Paged(params Command[] givens) => ShortPagesTests.Company([.. GStockM2(), .. givens]);

    /// <summary>The lines costed so far at a location are as the code before #923 wrote them.</summary>
    public static void Forget(InMemoryKernel kernel, string location)
    {
        for (var version = StockVersion(kernel, W, location); version > 0; version--)
        {
            for (var line = 1; line <= Movement(kernel, W, location, version)!.Lines.Count; line++)
            {
                var name = InventoryStreams.CostMovement(Company, W, location, version, line);
                kernel.SeedRecord(name, kernel.State<CostMovementRow>(name)! with { OnHand = null });
            }
        }
    }

    /// <summary>The bookings of a case, in order. G-STOCK takes ST-1 and ST-2, so the first stock document is ST-3.</summary>
    private sealed class Story(bool first, bool oneDay, bool odd)
    {
        private readonly List<Command> _bookings = [];
        private DateOnly _day = Nov(27);
        private Func<Command>? _last;
        private int _purchases = 4;
        private int _sales;

        public Story Move(decimal quantity) => Add(AverageLateCostKit.Move(Plant, Shop, Next(), quantity));

        public Story Issue(decimal quantity, string at = Shop) => Add(AverageLateCostKit.Issue(Next(), quantity, at));

        /// <summary>A purchase receipt; with <paramref name="more"/> it has a second line, and the late cost is for the first.</summary>
        public Story Receive(decimal quantity, decimal price, string at = Shop, decimal more = 0m)
        {
            var (day, order) = (Next(), $"PO-{++_purchases}");
            decimal[] lines = more > 0m ? [quantity, more] : [quantity];
            return Add(
                Po(V1, day, at, [.. lines.Select(q => PoLine(W, q, price + (odd ? 0.07m : 0m)))]), IssuePo(order),
                ManufacturingTestData.Receive(order, day, [.. lines.Select((q, i) => RcLine(i + 1, q))]));
        }

        public Story Ship(decimal quantity)
        {
            var (day, order) = (Next(), $"SO-{++_sales}");
            return Add(
                new CreateSalesOrder(Id(), C1, day, Plant, [new SalesOrderLineInput(W, quantity, 100.00m)]), new ReleaseSalesOrder(Id(), order),
                new PostSalesShipment(Id(), order, day, [new SalesShipmentLineInput(1, quantity)]));
        }

        public Story Return(string shipment, decimal quantity) => Add(new PostSalesReturnReceipt(Id(), C1, Next(), [new SalesReturnReceiptLineInput(shipment, 1, quantity)]));

        public Story Undo(string document) => Add(AverageLateCostKit.Undo(document, Next()));

        public Story UndoReturn(string document) => Add(new ReverseSalesReturnReceipt(Id(), document, Next()));

        /// <summary>The late cost: booked here, or at the end.</summary>
        public Story LateCost(decimal amount, string receipt = Second)
        {
            Command Book() => ChargeInvoice(V4, "F-1", Next(), receipt, 1, amount + (odd ? 0.11m : 0m));
            if (first)
            {
                return Add(Book());
            }

            _last = Book;
            return this;
        }

        /// <summary>The bookings so far, and the late cost if it comes last.</summary>
        public Case Case(Command[] givens, Amounts result)
        {
            if (_last is not null)
            {
                Add(_last());
            }

            return new Case(givens, [.. _bookings], result);
        }

        private DateOnly Next()
        {
            _day = oneDay ? Dec(5) : _day.AddDays(1);
            return _day;
        }

        private Story Add(params Command[] commands)
        {
            _bookings.AddRange(commands);
            return this;
        }
    }
}
