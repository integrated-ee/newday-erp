using CsCheck;
using NewDay.Kernel;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.AverageLateCost.AverageLateCostKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.MethodChangeLateCost.MethodChangeKit;
using static NewDay.Modules.Manufacturing.Tests.MethodChangeLateCost.MethodChangeOracle;

namespace NewDay.Modules.Manufacturing.Tests.MethodChangeLateCost;

/// <summary>
/// #932 on random histories of an average item that becomes FIFO on 1 Jan: moved, issued, shipped, consumed and brought back before
/// and after the change, with other goods between, and freight and credits anywhere. Item costing stops and starts at random.
/// </summary>
public sealed class MethodChangePropertyTests(ITestOutputHelper output)
{
    private const int Histories = 60;

    /// <summary>One late cost is rounded once at each movement it passes: the most a balance is away from the exact amount.</summary>
    private const decimal Cents = 0.08m;

    internal enum Op
    {
        ToShop,
        ToStore,
        Issue,
        PlantIssue,
        Ship,
        Consume,
        Receive,
        PlantReceive,

        /// <summary>Goods that went to an account come back.</summary>
        Back,

        /// <summary>A transfer is sent back.</summary>
        MoveBack,
        Freight,
        Credit,
        Stop,
        Start,
    }

    internal sealed record Step(Op Op, int Pick);

    /// <param name="FifoOpening">The change opens at the FIFO value instead of the carrying amount.</param>
    /// <param name="Before">What is booked in December.</param>
    /// <param name="After">What is booked from 2 January.</param>
    internal sealed record History(bool FifoOpening, Step[] Before, Step[] After);

    private static Gen<Step[]> Some(int from, int to, params (int, Op)[] ops) => Gen.Select(Gen.Frequency(ops), Gen.Int[0, 999], (op, pick) => new Step(op, pick)).Array[from, to];

    private static readonly (int, Op)[] Any =
    [
        (4, Op.ToShop), (2, Op.ToStore), (3, Op.Issue), (3, Op.PlantIssue), (2, Op.Ship), (2, Op.Consume), (1, Op.Receive), (1, Op.PlantReceive), (3, Op.Back), (3, Op.MoveBack),
        (2, Op.Freight), (1, Op.Credit), (2, Op.Stop), (2, Op.Start),
    ];

    /// <summary>Cases 11 and 12 in every form: other goods at PLANT, two transfers to SHOP, several takings of both, some of them brought back.</summary>
    private static readonly Gen<Step[]> TwoTransfers = Gen.Select(
        Some(0, 1, (1, Op.PlantReceive)),
        Some(1, 3, (2, Op.PlantIssue), (3, Op.ToShop)),
        Some(2, 2, (1, Op.ToShop)),
        Some(2, 4, (3, Op.Issue), (2, Op.Consume), (2, Op.Ship), (1, Op.ToShop), (1, Op.ToStore)),
        Some(1, 3, (5, Op.Back), (1, Op.MoveBack), (2, Op.Issue)),
        (other, first, two, leave, back) => (Step[])[.. other, .. first, .. two, .. leave, .. back]);

    internal static readonly Gen<History> AnyHistory = Gen.Select(
        Gen.Bool, Gen.Frequency((3, Some(2, 8, Any)), (2, TwoTransfers)), Some(0, 5, Any), Gen.Int[0, 999], Some(0, 4, Any),
        (fifo, before, after, freight, last) => new History(fifo, before, [.. after, new Step(Op.Freight, freight), .. last]));

    internal static string Text(History x) =>
        $"fifo opening {x.FifoOpening}: " + string.Join(" ", x.Before.Select(s => $"{s.Op}:{s.Pick}")) + " | " + string.Join(" ", x.After.Select(s => $"{s.Op}:{s.Pick}"));

    /// <summary>What a company booked: its commands in order, each with what it means for the oracle; null commands are the worker's stops and starts.</summary>
    /// <param name="Command">The command, or null.</param>
    /// <param name="Starts">For a null command: costing starts (or stops).</param>
    /// <param name="Meaning">What it books for WIDGET, if anything.</param>
    /// <param name="Freight">The freight it books or credits, by number.</param>
    internal sealed record Line(Command? Command, bool Starts = false, Booking? Meaning = null, int? Freight = null);

    /// <summary>
    /// The bookings of a history. Quantities stay within what is on hand by the bookings alone, and document numbers come from the
    /// company that books them, so every company gets the same ones.
    /// </summary>
    internal static (ManufacturingHarness H, List<Line> Lines) Book(History x)
    {
        var h = NewHarness(Widgets());
        List<Line> lines = [];
        List<Booking> bookings = [new Booking(What.Receipt, Plant, 10m)];
        Dictionary<int, (Op Op, string No)> documents = [];
        List<(int Number, decimal Amount)> freights = [];
        var onHand = new Dictionary<string, decimal> { [Plant] = 10m, [Shop] = 0m, [Store] = 0m };
        var (today, orders, invoices) = (Dec(1), 0, 0);

        void Add(Booking booking, Op op, params Command[] commands)
        {
            ExecutionResult? result = null;
            foreach (var command in commands)
            {
                result = h.Run(command);
                lines.Add(new Line(command, Meaning: command == commands[^1] ? booking : null));
            }

            if (op is not (Op.Back or Op.MoveBack))
            {
                documents[bookings.Count] = (op, No(result!, op switch { Op.Ship => "SH", Op.Consume => "MP", _ => "ST" }));
            }

            bookings.Add(booking);
        }

        void Go(Step step)
        {
            if (step.Op is Op.Stop or Op.Start)
            {
                lines.Add(new Line(null, step.Op == Op.Start));
                return;
            }

            today = today.AddDays(1);
            decimal Units(string location) => Math.Min((step.Pick % 4) + 1m, onHand[location]);
            switch (step.Op)
            {
                case Op.ToShop or Op.ToStore:
                    var (from, to) = step.Op == Op.ToShop ? (Plant, Shop) : (Shop, Store);
                    if (Units(from) is > 0m and var moved)
                    {
                        (onHand[from], onHand[to]) = (onHand[from] - moved, onHand[to] + moved);
                        Add(new(What.Move, from, moved, to), step.Op, Move(from, to, today, moved));
                    }

                    break;
                case Op.Issue or Op.PlantIssue or Op.Consume or Op.Ship:
                    var at = step.Op == Op.PlantIssue ? Plant : Shop;
                    if (Units(at) is not (> 0m and var taken))
                    {
                        break;
                    }

                    onHand[at] -= taken;
                    var account = step.Op switch { Op.Ship => Cogs, Op.Consume => Wip, _ => Adjustment };
                    var order = step.Op == Op.Ship ? $"SO-{++orders}" : "";
                    Add(
                        new(What.Take, at, taken, account),
                        step.Op,
                        step.Op switch
                        {
                            Op.Ship =>
                            [
                                new CreateSalesOrder(Id(), C1, today, Shop, [new SalesOrderLineInput(W, taken, 100.00m)]), new ReleaseSalesOrder(Id(), order),
                                new PostSalesShipment(Id(), order, today, [new SalesShipmentLineInput(1, taken)]),
                            ],
                            Op.Consume => [Consume(Mo1, today, Unplanned(W, taken))],
                            _ => [Issue(today, taken, at)],
                        });
                    break;
                case Op.Receive or Op.PlantReceive:
                    var place = step.Op == Op.Receive ? Shop : Plant;
                    onHand[place] += 3m;
                    Add(new(What.Other, place, 3m), step.Op, StockIn(today, place, RLine(W, 3m, 5.00m)));
                    break;
                case Op.Back or Op.MoveBack:
                    var wanted = step.Op == Op.Back ? What.Take : What.Move;
                    int[] open = [.. documents.Keys.Where(i => bookings[i].What == wanted && bookings.All(b => b.Of != i) && (wanted == What.Take || onHand[bookings[i].To] >= bookings[i].Quantity))];
                    if (open.Length == 0)
                    {
                        break;
                    }

                    var undone = open[step.Pick % open.Length];
                    var (op, no) = documents[undone];
                    var was = bookings[undone];
                    onHand[was.At] += was.Quantity;
                    if (wanted == What.Move)
                    {
                        onHand[was.To] -= was.Quantity;
                    }

                    Add(new(What.Undo, Of: undone), step.Op, op switch { Op.Ship => new ReverseSalesShipment(Id(), no, today), Op.Consume => ReversePosting(no, today), _ => Undo(no, today) });
                    break;
                case Op.Freight:
                    freights.Add((++invoices, ((step.Pick % 997) + 1) / 100m));
                    Late(freights[^1].Number, Freight(today, $"F-{invoices}", freights[^1].Amount));
                    break;
                case Op.Credit when freights.Count > 0:
                    var credited = freights[step.Pick % freights.Count];
                    freights.Remove(credited);
                    Late(credited.Number, FreightCredit(today, $"C-{credited.Number}", credited.Amount));
                    break;
            }
        }

        void Late(int number, Command command)
        {
            h.Run(command);
            lines.Add(new Line(command, Freight: number));
        }

        foreach (var step in x.Before)
        {
            Go(step);
        }

        today = Jan1;
        var change = ToFifo(Jan1, x.FifoOpening ? OpeningValueBasis.Fifo : OpeningValueBasis.Carrying);
        lines.Add(new Line(null, Starts: true));
        lines.Add(new Line(change, Meaning: new(What.Change)));
        h.Run(change);
        bookings.Add(new(What.Change));
        foreach (var step in x.After)
        {
            Go(step);
        }

        return (h, lines);
    }

    /// <summary>The same bookings in another company, which stops costing where the history says (or never).</summary>
    private static ManufacturingHarness Again(IEnumerable<Line> lines, bool stops)
    {
        var h = NewHarness(Widgets());
        foreach (var line in lines)
        {
            if (line.Command is { } command)
            {
                h.Run(command);
            }
            else if (stops && line.Starts)
            {
                h.StartCosting();
            }
            else if (stops)
            {
                h.StopCosting();
            }
        }

        h.StartCosting();
        return h;
    }

    /// <summary>The balances the oracle knows. COGS has the cost of shipped goods that are not invoiced yet with it.</summary>
    private static Dictionary<string, decimal> Amounts(ManufacturingHarness h) => new[] { Plant, Shop, Store }.Select(l => (Key: l, Value: StockBalance(h.Kernel, InventoryAccount, W, l)))
        .Concat(new[] { Adjustment, Cogs, Wip, PriceDifference, Equity }.Select(a => (Key: a, Value: Balance(h.Kernel, a) + (a == Cogs ? Balance(h.Kernel, ShippedNotInvoiced) : 0m)))).ToDictionary(p => p.Key, p => p.Value);

    /// <summary>The last freight after the change (or before it) that was not credited, or -1.</summary>
    private static int LastFreight(List<Line> lines, bool afterChange = true)
    {
        var change = lines.FindIndex(l => l.Meaning?.What == What.Change);
        return lines.FindLastIndex(l => l.Command is NewDay.Modules.Purchasing.PostPurchaseInvoice && lines.Count(o => o.Freight == l.Freight) == 1 && lines.IndexOf(l) > change == afterChange);
    }

    /// <summary>What the freight at <paramref name="place"/> added to each balance is what the rule says. Returns what went to accounts.</summary>
    private static decimal AssertTheRule(ManufacturingHarness with, List<Line> lines, int place, bool fifoOpening)
    {
        var all = Meanings(lines);
        var amount = ((NewDay.Modules.Purchasing.PostPurchaseInvoice)lines[place].Command!).Lines.Single().UnitPrice;
        var expected = Spread(all, amount, 1 + lines.Take(place).Count(l => l.Meaning is not null), fifoOpening);
        Assert.InRange(expected.Values.Sum(), amount - 0.0001m, amount + 0.0001m);
        var (now, without) = (Amounts(with), Amounts(Again(lines.Where((_, i) => i != place), stops: false)));
        Assert.All(now.Keys, k => Assert.True(
            Math.Abs(now[k] - without[k] - expected.GetValueOrDefault(k)) <= Cents, $"{k}: the freight of {amount} added {now[k] - without[k]}, by the rule {expected.GetValueOrDefault(k):0.0000}."));
        return expected.GetValueOrDefault(Adjustment) + expected.GetValueOrDefault(Cogs) + expected.GetValueOrDefault(Wip);
    }

    private static Booking[] Meanings(List<Line> lines) => [new(What.Receipt, Plant, 10m), .. lines.Select(l => l.Meaning).OfType<Booking>()];

    /// <summary>The mixes with a ruling of their own (cases 11 to 13): goods back before a change at the FIFO value, two transfers to one location before it, a transfer sent back.</summary>
    private static (bool Back, bool Two, bool Sent) Mixes(Booking[] all, bool fifo)
    {
        var before = all[..Array.FindIndex(all, b => b.What == What.Change)];
        return (
            fifo && before.Any(b => b.What == What.Undo && all[b.Of].What == What.Take),
            fifo && before.Where(b => b.What == What.Move).GroupBy(b => b.To).Any(g => g.Count() > 1),
            all.Any(b => b.What == What.Undo && all[b.Of].What == What.Move));
    }

    [Fact]
    public void Property_a_late_cost_before_a_carrying_change_goes_where_the_same_oracle_says()
    {
        // [PROPERTY] COST133: #923's rule and the change's layer, by the same oracle. It held before #932, so it also checks the oracle.
        var (known, left, sent) = (0, 0, 0);
        AnyHistory.Sample(
            history =>
            {
                var (h, lines) = Book(history with { FifoOpening = false, Before = [.. history.Before, .. history.After.Where(s => s.Op == Op.Freight).Take(1)] });
                if (LastFreight(lines, afterChange: false) is >= 0 and var place)
                {
                    known++;
                    left += AssertTheRule(h, lines, place, fifoOpening: false) > 0m ? 1 : 0;
                    sent += Mixes(Meanings(lines), fifo: false).Sent ? 1 : 0;
                }
            },
            iter: Histories,
            threads: 1,
            print: Text);
        var text = $"The rule was calculated in {known} of {Histories} histories; in {left} of them goods had left, in {sent} a transfer was sent back.";
        output.WriteLine(text);
        Assert.True(known >= Histories / 3 && left >= Histories / 6 && sent >= Histories / 20, text);
    }

    [Fact]
    public async Task Property_a_late_cost_after_the_change_goes_where_the_rule_says_however_fast_costing_ran()
    {
        // [PROPERTY] COST133. For every history:
        // (1) every balance equals that of a worker that kept up, to the cent; nothing waits, cost.layers is the stock account, quantity
        //     0 has value 0, a replay rebuilds the state, and every event again changes nothing;
        // (2) the last freight after the change adds to each location and account what the oracle, written from the rule, says;
        // (3) a carrying change: booked just before the change or just after it, the same freight gives the same balances apart from
        //     some cents.
        var (known, swapped, left, back, two, sent) = (0, 0, 0, 0, 0, 0);
        await AnyHistory.SampleAsync(
            async history =>
            {
                var (never, lines) = Book(history);
                var stopping = Again(lines, stops: true);
                Assert.Equal(Balances(JournalOf(never)), Balances(JournalOf(stopping)));
                await AssertSettledAsync(never, (W, Plant), (W, Shop), (W, Store));
                await AssertSettledAsync(stopping, (W, Plant), (W, Shop), (W, Store));

                var last = LastFreight(lines);
                if (last < 0)
                {
                    return;
                }

                known++;
                left += AssertTheRule(never, lines, last, history.FifoOpening) > 0m ? 1 : 0;
                var mixes = Mixes(Meanings(lines), history.FifoOpening);
                (back, two, sent) = (back + (mixes.Back ? 1 : 0), two + (mixes.Two ? 1 : 0), sent + (mixes.Sent ? 1 : 0));

                if (!history.FifoOpening)
                {
                    swapped++;
                    var change = lines.FindIndex(l => l.Meaning?.What == What.Change);
                    var invoice = (NewDay.Modules.Purchasing.PostPurchaseInvoice)lines[last].Command!;
                    Dictionary<string, decimal> At(int place, DateOnly date)
                    {
                        List<Line> moved = [.. lines];
                        moved.RemoveAt(last);
                        moved.Insert(place, new Line(Freight(date, invoice.VendorInvoiceNo, invoice.Lines.Single().UnitPrice)));
                        return Amounts(Again(moved, stops: false));
                    }

                    var (before, after) = (At(change, Dec(31)), At(change + 1, Jan1));
                    Assert.All(before.Keys, k => Assert.True(Math.Abs(before[k] - after[k]) <= Cents, $"{k}: {before[k]} with the freight just before the change, {after[k]} just after it."));
                }
            },
            iter: Histories,
            threads: 1,
            print: Text);

        var text = $"Of {Histories} histories the rule was calculated in {known}, in {left} of them goods had left; the freight was moved before the change in {swapped}. "
            + $"With a FIFO opening goods had come back before it in {back} and two transfers went to one location in {two}; in {sent} a transfer was sent back.";
        output.WriteLine(text);
        Assert.True(back > 0 && two >= Histories / 20 && sent >= Histories / 20, text);
        Assert.True(known >= Histories / 2, $"The rule was calculated in only {known} of {Histories} histories.");
        Assert.True(left >= Histories / 6, $"Goods had left in only {left} of {Histories} histories.");
        Assert.True(swapped >= Histories / 6, $"Only {swapped} of {Histories} histories had a carrying change and a freight after it.");
    }
}
