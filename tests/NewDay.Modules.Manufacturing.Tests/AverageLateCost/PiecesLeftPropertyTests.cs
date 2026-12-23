using CsCheck;
using NewDay.Kernel;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.AverageLateCost.AverageLateCostKit;
using static NewDay.Modules.Manufacturing.Tests.AverageLateCost.PiecesLeftKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.AverageLateCost;

/// <summary>
/// COST148 (docs/specs/costing.md, erratum of the decision lead, 23 Dec 2026, #1069): the rule for the pieces a receipt has left, counted a second time from the documents
/// and compared with what costing gave each line. SHOP receives, issues, ships, gets goods from PLANT and sends some back, customers return
/// a part, and any of it is reversed. Each receipt then gets a late cost of 1.00 a piece, so a line's share is its number of pieces.
/// </summary>
public sealed class PiecesLeftPropertyTests(ITestOutputHelper output)
{
    private const int Histories = 200;

    private enum Op
    {
        /// <summary>A purchase receipt at SHOP; it gets a late cost at the end.</summary>
        Receive,

        /// <summary>A stock receipt at SHOP.</summary>
        In,
        MoveIn,
        MoveOut,
        Issue,
        Ship,

        /// <summary>A customer returns a part of a shipment.</summary>
        Return,

        /// <summary>One of the documents is reversed, a purchase receipt excepted.</summary>
        Undo,
    }

    private sealed record Step(Op Op, int Quantity, int Pick);

    /// <summary>A movement at SHOP. The first one is number 1, as its version.</summary>
    /// <param name="No">Its document.</param>
    /// <param name="Op">What it is; a reversal has <see cref="Op.Undo"/>.</param>
    /// <param name="Quantity">Signed.</param>
    /// <param name="Of">What it reverses, or the shipment whose goods were returned.</param>
    private sealed record Booking(int Number, string No, Op Op, decimal Quantity, Booking? Of)
    {
        /// <summary>The issue, shipment or transfer out whose goods this brings back or, as the reversal of a return, takes out again.</summary>
        public Booking? Taking => Of is null ? null : Of.Op == Op.Return ? Of.Of : Of.Op is Op.Issue or Op.Ship or Op.MoveOut ? Of : null;

        /// <summary>Goods that left and were not there before: a taking, or a stock receipt reversed (decision 26).</summary>
        public bool Takes => Op is Op.Issue or Op.Ship or Op.MoveOut || Of?.Op == Op.In;
    }

    private static readonly Gen<Step> AnyStep = Gen.Select(
        Gen.Frequency((3, Op.Receive), (1, Op.In), (4, Op.MoveIn), (1, Op.MoveOut), (4, Op.Issue), (3, Op.Ship), (3, Op.Return), (6, Op.Undo)), Gen.Int[1, 4], Gen.Int[0, 999],
        (op, quantity, pick) => new Step(op, quantity, pick));

    private static readonly Gen<Step[]> AnyHistory = AnyStep.Array[8, 20];

    [Fact]
    public async Task COST148_every_line_gets_the_pieces_that_the_rule_gives_it()
    {
        // [PROPERTY] COST148.
        var (transfers, returns, kept) = (0, 0, 0);
        await AnyHistory.SampleAsync(
            async steps =>
            {
                var h = NewHarness(Bought(1_000m, 8.00m));
                var bookings = Play(h, steps);
                Assert.Equal(bookings.Count, StockVersion(h.Kernel, W, Shop));
                var onHand = bookings.Sum(b => b.Quantity);
                foreach (var (receipt, i) in bookings.Where(b => b.Op == Op.Receive).Select((r, i) => (r, i)).ToArray())
                {
                    var log = h.Kernel.Log.Count;
                    h.Run(ChargeInvoice(V4, $"F-{i + 1}", Dec(20), receipt.No, 1, receipt.Quantity));

                    // What costing gave each line, and each account, of this late cost.
                    var batches = h.Kernel.Log.Skip(log).Select(e => e.Event).OfType<CostApplied>()
                        .Where(b => b.LocationCode == Shop && b.Shares.Any(s => s.LayerVersion == receipt.Number)).ToArray();
                    var given = batches.SelectMany(b => b.Shares).Where(s => s.LayerVersion == receipt.Number).GroupBy(s => s.Take.Version)
                        .Select(g => (Line: bookings[(int)g.Key - 1], Pieces: g.Sum(s => s.Amount))).OrderBy(g => g.Line.Number).ToArray();
                    var entries = CaEntries(h.Kernel).Where(e => batches.Any(b => b.DocumentNo == e.Entry.DocumentNo)).Select(e => e.Entry).ToArray();

                    Assert.Equal(Rule(bookings, receipt), given);
                    var stays = receipt.Quantity - given.Sum(g => g.Pieces);
                    Assert.InRange(stays, 0m, onHand);
                    if (EmptySince(bookings, receipt) is { } empty && !bookings.Any(b => b.Number > empty && b.Quantity > 0m && b.Taking?.Number > receipt.Number))
                    {
                        Assert.Equal(0m, stays);
                    }

                    // The shipments' part is cost of goods sold; the item's adjustment account has the issues', and that of goods sent back to a customer.
                    Assert.Equal(given.Where(g => g.Line.Op == Op.Ship).Sum(g => g.Pieces), Sum(entries, Cogs));
                    Assert.Equal(given.Where(g => g.Line.Op == Op.Issue || g.Line.Of?.Op is Op.In or Op.Return).Sum(g => g.Pieces), Sum(entries, Adjustment));

                    transfers += given.Any(g => g.Line.Of?.Op == Op.MoveIn) ? 1 : 0;
                    returns += given.Any(g => g.Line.Of?.Op == Op.Return) ? 1 : 0;
                    kept += stays > 0m ? 1 : 0;
                }

                await AssertSettledAsync(h, bookings.Count > 0 ? [(W, Plant), (W, Shop)] : [(W, Plant)]);
            },
            iter: Histories,
            threads: 1,
            print: steps => string.Join(" ", steps.Select(s => $"{s.Op}:{s.Quantity}:{s.Pick}")));

        var cases = $"In {Histories} histories {transfers} receipts gave pieces to a transfer that was reversed and {returns} to a customer's return that was reversed; {kept} kept a part of their late cost.";
        output.WriteLine(cases);
        Assert.False(CountingReads.Mutant == 100, $"MEASURED {cases}");
        Assert.True(transfers > 0 && returns > 0 && kept > 0, cases);
    }

    /// <summary>The pieces of a receipt that each later line gets, in the order of the bookings.</summary>
    private static (Booking Line, decimal Pieces)[] Rule(List<Booking> bookings, Booking receipt)
    {
        var pieces = new List<(Booking, decimal)>();
        var left = receipt.Quantity;
        var others = bookings.Where(b => b.Number < receipt.Number).Sum(b => b.Quantity);
        foreach (var b in bookings.Where(b => b.Number > receipt.Number))
        {
            decimal taken;
            if (b.Takes)
            {
                // Less what came back of it and is still here.
                taken = -b.Quantity - bookings.Where(back => back.Taking == b).Sum(back => back.Quantity);
            }
            else if (b.Taking?.Number > receipt.Number)
            {
                continue;
            }
            else
            {
                others += b.Quantity;
                taken = Math.Max(-others, 0m);
                others += taken;
            }

            taken = Math.Min(taken, left);
            left -= taken;
            if (taken > 0m)
            {
                pieces.Add((b, taken));
            }
        }

        return [.. pieces];
    }

    /// <summary>The last booking since the receipt that left SHOP without stock, or null.</summary>
    private static int? EmptySince(List<Booking> bookings, Booking receipt) =>
        bookings.Where(b => b.Number > receipt.Number && bookings.Take(b.Number).Sum(x => x.Quantity) == 0m).Select(b => (int?)b.Number).Max();

    private static List<Booking> Play(ManufacturingHarness h, Step[] steps)
    {
        var bookings = new List<Booking>();
        var day = Nov(27);
        foreach (var step in steps)
        {
            day = step.Pick % 2 == 0 ? day.AddDays(1) : day;
            var onHand = bookings.Sum(b => b.Quantity);
            var leaving = Math.Min(step.Quantity, onHand);
            switch (step.Op)
            {
                case Op.Receive:
                    var order = No(h.Run(Po(V1, day, Shop, PoLine(W, step.Quantity, (step.Pick % 9) + 1m))), "PO");
                    h.Run(IssuePo(order));
                    Book(Op.Receive, step.Quantity, null, "GR", Receive(order, day, RcLine(1, step.Quantity)));
                    break;
                case Op.In:
                    Book(Op.In, step.Quantity, null, "ST", StockIn(day, Shop, RLine(W, step.Quantity, (step.Pick % 9) + 1m)));
                    break;
                case Op.MoveIn:
                    Book(Op.MoveIn, step.Quantity, null, "ST", Move(Plant, Shop, day, step.Quantity));
                    break;
                case Op.MoveOut when leaving > 0m:
                    Book(Op.MoveOut, -leaving, null, "ST", Move(Shop, Plant, day, leaving));
                    break;
                case Op.Issue when leaving > 0m:
                    Book(Op.Issue, -leaving, null, "ST", Issue(day, leaving));
                    break;
                case Op.Ship when leaving > 0m:
                    var sale = No(h.Run(new CreateSalesOrder(Id(), C1, day, Shop, [new SalesOrderLineInput(W, leaving, 100.00m)])), "SO");
                    h.Run(new ReleaseSalesOrder(Id(), sale));
                    Book(Op.Ship, -leaving, null, "SH", new PostSalesShipment(Id(), sale, day, [new SalesShipmentLineInput(1, leaving)]));
                    break;
                case Op.Return when bookings.Where(b => b.Op == Op.Ship && StillOut(b) > 0m).ToArray() is { Length: > 0 } shipped:
                    var shipment = shipped[step.Pick % shipped.Length];
                    var part = Math.Min(step.Quantity, StillOut(shipment));
                    Book(Op.Return, part, shipment, "SRT", new PostSalesReturnReceipt(Id(), C1, day, [new SalesReturnReceiptLineInput(shipment.No, 1, part)]));
                    break;
                case Op.Undo when bookings.Where(CanBeReversed).ToArray() is { Length: > 0 } booked:
                    var undone = booked[step.Pick % booked.Length];
                    Book(Op.Undo, -undone.Quantity, undone, null, undone.Op switch
                    {
                        Op.Ship => new ReverseSalesShipment(Id(), undone.No, day),
                        Op.Return => new ReverseSalesReturnReceipt(Id(), undone.No, day),
                        _ => Undo(undone.No, day),
                    });
                    break;
            }

            void Book(Op op, decimal quantity, Booking? of, string? series, Command command)
            {
                var result = h.Run(command);
                bookings.Add(new Booking(bookings.Count + 1, series is null ? of!.No : No(result, series), op, quantity, of));
            }

            bool CanBeReversed(Booking b) =>
                b.Op is not (Op.Undo or Op.Receive) && !bookings.Any(r => r.Op == Op.Undo && r.Of == b) && onHand >= b.Quantity && (b.Op != Op.Ship || StillOut(b) == -b.Quantity);
        }

        return bookings;

        decimal StillOut(Booking shipment) =>
            bookings.Any(r => r.Op == Op.Undo && r.Of == shipment) ? 0m : -shipment.Quantity - bookings.Where(b => b.Taking == shipment).Sum(b => b.Quantity);
    }
}
