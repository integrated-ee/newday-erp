using CsCheck;
using NewDay.Kernel;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.AverageLateCost.AverageLateCostKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.AverageLateCost;

/// <summary>
/// #923 on random histories of an average item: moved between three locations and back, issued, shipped, consumed, brought back whole
/// or in part, with more receipts anywhere, freight on any of them, credits and changes of the costing method in between; item costing stops and starts anywhere. The same bookings in the
/// same order give the same balances to the cent, however fast costing ran.
/// </summary>
public sealed class AverageLateCostPropertyTests(ITestOutputHelper output)
{
    private const int Histories = 60;

    /// <summary>What a history contains is chance: another <see cref="Histories"/> follow while too few have a case, up to this many in all.</summary>
    private const int MostHistories = 240;

    /// <summary>Several late costs, each rounded at each movement on the way: how far a location can be from its units' exact cost.</summary>
    private const decimal Cents = 0.10m;

    internal enum Op
    {
        ToShop,
        ToStore,
        ToPlant,
        Issue,
        Ship,
        Consume,
        PlantIssue,
        PartOfShipment,
        Undo,

        /// <summary>More WIDGET received at any of the three locations, at another price.</summary>
        Receive,

        /// <summary>A late cost on one of the receipts, most often the first.</summary>
        Freight,
        Credit,

        /// <summary>The item becomes FIFO. The change needs settled costs, so costing starts first.</summary>
        ToFifo,

        /// <summary>The same, and the change is reversed at once: goods that left before it can come back after it.</summary>
        ToFifoAndBack,
        Stop,
        Start,
    }

    internal sealed record Step(Op Op, int Pick);

    /// <param name="OtherStock">SHOP has 5 WIDGET at 3.00 of its own, so its average is not PLANT's.</param>
    internal sealed record History(bool OtherStock, Step[] Steps);

    private static Gen<Step[]> Some(int from, int to, params (int, Op)[] ops) => Gen.Select(Gen.Frequency(ops), Gen.Int[0, 999], (op, pick) => new Step(op, pick)).Array[from, to];

    private static readonly (int, Op)[] Any =
        [(4, Op.ToShop), (2, Op.ToStore), (1, Op.ToPlant), (3, Op.Issue), (2, Op.Ship), (2, Op.Consume), (1, Op.PlantIssue), (2, Op.PartOfShipment), (4, Op.Undo), (2, Op.Receive), (4, Op.Freight), (1, Op.Credit), (1, Op.ToFifo), (2, Op.ToFifoAndBack), (3, Op.Stop), (3, Op.Start)];

    /// <summary>
    /// The dangerous part: goods move to SHOP, some of them leave and a late cost arrives, all while costing is stopped (or, one time in
    /// four, stopped only after the move). The notice is then there before the leaving is costed. What the steps between do is random.
    /// </summary>
    private static readonly Gen<Step[]> Dangerous = Gen.Select(
        Gen.Int[0, 999].Array[3],
        Some(0, 2, (2, Op.ToShop), (1, Op.PlantIssue), (1, Op.Undo), (1, Op.Receive)),
        Some(1, 3, (3, Op.Issue), (2, Op.Ship), (2, Op.Consume), (2, Op.ToStore)),
        Some(0, 2, (2, Op.Undo), (2, Op.PartOfShipment), (1, Op.ToShop), (1, Op.Credit), (1, Op.Freight), (1, Op.ToFifoAndBack)),
        (picks, before, leave, after) => (Step[])[new(picks[2] % 4 == 0 ? Op.Start : Op.Stop, 0), new(Op.ToShop, picks[0]), .. before, new(Op.Stop, 0), .. leave, new(Op.Freight, picks[1]), .. after]);

    internal static readonly Gen<History> AnyHistory = Gen.Select(
        Gen.Frequency((2, false), (1, true)),
        Gen.Frequency((1, Some(3, 8, Any)), (2, Dangerous)).Array[2, 3],
        (other, parts) => new History(other, [.. parts.SelectMany(p => p)]));

    /// <summary>
    /// The bookings of a history. They depend on what was committed before, never on costing, so two companies get the same ones.
    /// </summary>
    internal sealed class Bookings
    {
        private readonly List<(string No, Op Op)> _documents = [];
        private readonly List<string> _shipments = [];
        private readonly List<(string Receipt, string Location, decimal Amount)> _freights = [];
        private readonly List<(string No, string Location)> _receipts = [(Receipt, Plant)];
        private readonly Dictionary<string, decimal> _onHand;
        private DateOnly _today = Nov(27);
        private readonly Dictionary<string, DateOnly> _last = new() { [Plant] = Nov(27), [Shop] = Nov(27), [Store] = Nov(27) };
        private string _receiving = Plant;
        private DateOnly _left = DateOnly.MinValue;
        private int _invoices;
        private bool _stopped;
        private DateOnly _moved = DateOnly.MaxValue;
        private Op _undone;
        private bool _fifo;

        public Bookings(bool otherStock) => _onHand = new() { [Plant] = 10m, [Shop] = otherStock ? 5m : 0m, [Store] = 0m };

        /// <summary>While costing was stopped, goods moved to SHOP, some left SHOP after that, and then a late cost came.</summary>
        public bool Reached { get; private set; }

        /// <summary>A transfer was sent back. If some of its goods had left meanwhile, those that stay do not cost the same as the others.</summary>
        public bool TransferUndone { get; private set; }

        /// <summary>How often the costing method changed.</summary>
        public int MethodChanges { get; private set; }

        public decimal FreightTotal => _freights.Sum(f => f.Amount);

        public int Receipts => _receipts.Count;

        /// <summary>A late cost came on a receipt that is not the first.</summary>
        public bool OtherFreight { get; private set; }

        public static Command[] Givens(bool otherStock) => [.. Widgets(), .. otherStock ? [StockIn(Nov(3), Shop, RLine(W, 5m, 3.00m))] : (Command[])[]];

        public static bool Starts(Step step) => step.Op is Op.Start or Op.ToFifo or Op.ToFifoAndBack;

        /// <summary>What the step books: each command, and what its commit means. Quantities stay within what is on hand.</summary>
        public Command[] Of(Step step)
        {
            if (Starts(step))
            {
                _stopped = false;
                (_moved, _left) = (DateOnly.MaxValue, DateOnly.MinValue);
            }

            switch (step.Op)
            {
                case Op.Stop:
                    _stopped = true;
                    return [];
                case Op.Start:
                    return [];
                case Op.ToFifo or Op.ToFifoAndBack when _fifo:
                    return [];
                case Op.ToFifo or Op.ToFifoAndBack:
                    _today = _today.AddDays(1);
                    _fifo = step.Op == Op.ToFifo;
                    MethodChanges++;
                    var change = new ChangeCostingMethod(Id(), W, _today, CostingMethod.Fifo);
                    return _fifo ? [change] : [change, new ReverseCostingMethodChange(Id(), W, _today)];
                case Op.Freight:
                    var amount = ((step.Pick % 997) + 1) / 100m;
                    var (receipt, at) = step.Pick % 3 == 0 ? _receipts[step.Pick / 3 % _receipts.Count] : _receipts[0];
                    _freights.Add((receipt, at, amount));
                    OtherFreight |= receipt != Receipt;
                    Reached |= _stopped && _moved < _left && at == Plant;
                    return [ChargeInvoice(V4, $"F-{++_invoices}", _last[at], receipt, 1, amount)];
                case Op.Credit when _freights.Count > 0:
                    var credited = _freights[step.Pick % _freights.Count];
                    _freights.Remove(credited);
                    return [ChargeCredit(V4, $"C-{++_invoices}", _last[credited.Location], credited.Receipt, 1, credited.Amount)];
                case Op.Credit:
                    return [];
            }

            _today = _today.AddDays(1);
            switch (step.Op)
            {
                case Op.Receive:
                    // Widgets() made PO-4 for the first receipt.
                    _receiving = new[] { Plant, Shop, Store }[step.Pick % 3];
                    var purchase = $"PO-{_receipts.Count + 4}";
                    var pieces = (step.Pick / 3 % 6) + 1m;
                    return [Po(V1, _today, _receiving, PoLine(W, pieces, ((step.Pick % 700) + 300) / 100m)), IssuePo(purchase), Receive(purchase, _today, RcLine(1, pieces))];
                case Op.ToShop:
                    return Moved(Plant, Shop, step);
                case Op.ToStore:
                    return Moved(Shop, Store, step);
                case Op.ToPlant:
                    return Moved(Shop, Plant, step);
                case Op.Issue or Op.PlantIssue when Take(step.Op == Op.Issue ? Shop : Plant, step) is > 0m and var quantity:
                    return [Issue(_today, quantity, step.Op == Op.Issue ? Shop : Plant)];
                case Op.Consume when Take(Shop, step) is > 0m and var quantity:
                    return [Consume(Mo1, _today, Unplanned(W, quantity))];
                case Op.Ship when Take(Shop, step) is > 0m and var quantity:
                    var order = $"SO-{_shipments.Count + 1}";
                    return
                    [
                        new CreateSalesOrder(Id(), C1, _today, Shop, [new SalesOrderLineInput(W, quantity, 100.00m)]), new ReleaseSalesOrder(Id(), order),
                        new PostSalesShipment(Id(), order, _today, [new SalesShipmentLineInput(1, quantity)]),
                    ];
                case Op.PartOfShipment when _shipments.Count > 0:
                    return [new PostSalesReturnReceipt(Id(), C1, _today, [new SalesReturnReceiptLineInput(_shipments[step.Pick % _shipments.Count], 1, 1m)])];
                case Op.Undo when _documents.Count > 0:
                    var (no, op) = _documents[step.Pick % _documents.Count];
                    _undone = op;
                    return
                    [
                        op switch
                        {
                            Op.Ship => new ReverseSalesShipment(Id(), no, _today),
                            Op.PartOfShipment => new ReverseSalesReturnReceipt(Id(), no, _today),
                            Op.Consume => ReversePosting(no, _today),
                            _ => Undo(no, _today),
                        },
                    ];
                default:
                    return [];
            }
        }

        /// <summary>The last command of the step was committed: its document, and what is on hand now.</summary>
        public void Committed(Step step, ExecutionResult result, Func<string, decimal> onHand)
        {
            if (step.Op is Op.Freight or Op.Credit or Op.ToFifo or Op.ToFifoAndBack)
            {
                return;
            }

            var before = _onHand.ToDictionary();
            foreach (var location in before.Keys)
            {
                _onHand[location] = onHand(location);
            }

            foreach (var location in before.Keys.Where(l => _onHand[l] != before[l]))
            {
                _last[location] = _today;
            }

            if (step.Op == Op.Receive)
            {
                _receipts.Add((No(result, "GR"), _receiving));
                return;
            }

            if (_stopped && step.Op == Op.ToShop && _moved == DateOnly.MaxValue)
            {
                _moved = _today;
            }

            if (_stopped && _onHand[Shop] < before[Shop])
            {
                _left = _today;
            }

            TransferUndone |= step.Op == Op.Undo && _undone is (Op.ToShop or Op.ToStore or Op.ToPlant);
            if (step.Op is not Op.Undo)
            {
                var no = No(result, step.Op switch { Op.Ship => "SH", Op.PartOfShipment => "SRT", Op.Consume => "MP", _ => "ST" });
                _documents.Add((no, step.Op));
                if (step.Op == Op.Ship)
                {
                    _shipments.Add(no);
                }
            }
        }

        private Command[] Moved(string from, string to, Step step) => Take(from, step) is > 0m and var quantity ? [Move(from, to, _today, quantity)] : [];

        private decimal Take(string location, Step step) => Math.Min((step.Pick % 4) + 1m, _onHand[location]);
    }

    /// <summary>A company in memory that books the history, its item costing stopping where the history says or never.</summary>
    /// <param name="history">What it books.</param>
    /// <param name="stops">False: item costing is never behind.</param>
    /// <param name="log">Gets the committed commands, and null where costing stops (<c>false</c>) or starts (<c>true</c>).</param>
    /// <param name="company">Makes the company, given its goods; null for <see cref="NewHarness"/>.</param>
    internal static (ManufacturingHarness H, Bookings Bookings) Run(
        History history, bool stops, List<(Command? Command, bool Costing)>? log = null, Func<Command[], ManufacturingHarness>? company = null)
    {
        var bookings = new Bookings(history.OtherStock);
        var h = (company ?? NewHarness)(Bookings.Givens(history.OtherStock));
        foreach (var step in history.Steps)
        {
            if (stops && step.Op == Op.Stop)
            {
                h.StopCosting();
            }
            else if (stops && Bookings.Starts(step))
            {
                h.StartCosting();
            }

            if (step.Op == Op.Stop || Bookings.Starts(step))
            {
                log?.Add((null, Bookings.Starts(step)));
            }

            ExecutionResult? result = null;
            foreach (var command in bookings.Of(step))
            {
                result = h.Execute(command);
                if (result.Committed)
                {
                    log?.Add((command, false));
                }
            }

            if (result is { Committed: true })
            {
                bookings.Committed(step, result, location => Position(h.Kernel, W, location).Quantity);
            }
        }

        h.StartCosting();
        return (h, bookings);
    }

    internal static string Text(History history) => $"other stock {history.OtherStock}: " + string.Join(" ", history.Steps.Select(s => $"{s.Op}:{s.Pick}"));

    [Fact]
    public async Task Property_the_balances_do_not_depend_on_how_fast_costing_ran()
    {
        // [PROPERTY] #923, the invariant "replaying costs gives the same result to the cent": every balance equals that of a worker
        // that kept up. Quantity 0 has value 0, nothing waits, a replay rebuilds the state and every event again changes nothing.
        //
        // An amount that is known without costing: when all WIDGET came on one receipt and no transfer went back to PLANT or was
        // reversed, every piece costs the same, wherever it is: (80.00 + freight) / 10.
        var (reached, known, changed, other) = (0, 0, 0, 0);
        var tried = 0;
        bool Enough() => reached >= Histories / 3 && changed >= Histories / 10 && other >= Histories / 10 && known >= Histories / 20;
        while (tried < MostHistories && !Enough())
        {
            await AnyHistory.SampleAsync(
                async history =>
                {
                    var (never, bookings) = Run(history, stops: false);
                    var (stopping, _) = Run(history, stops: true);
                    reached += bookings.Reached ? 1 : 0;
                    changed += bookings.MethodChanges > 0 ? 1 : 0;
                    other += bookings.OtherFreight ? 1 : 0;

                    Assert.Equal(Balances(JournalOf(never)), Balances(JournalOf(stopping)));
                    await AssertSettledAsync(never, (W, Plant), (W, Shop), (W, Store));
                    await AssertSettledAsync(stopping, (W, Plant), (W, Shop), (W, Store));
                    if (!history.OtherStock && bookings.Receipts == 1 && !bookings.TransferUndone && bookings.MethodChanges == 0 && history.Steps.All(s => s.Op != Op.ToPlant))
                    {
                        known++;
                        foreach (var location in new[] { Plant, Shop, Store })
                        {
                            var (quantity, value) = await PoolAsync(stopping.Kernel, W, location);
                            var exact = quantity * (80.00m + bookings.FreightTotal) / 10m;
                            Assert.True(Math.Abs(value - exact) <= Cents, $"{quantity} at {location} hold {value}, not {exact}.");
                        }
                    }
                },
                iter: Histories,
                threads: 1,
                print: Text);
            tried += Histories;
        }

        output.WriteLine($"{reached} of {tried} histories were dangerous, {changed} changed the method; {other} had a late cost on a later receipt; in {known} the cost of a piece was known.");
        Assert.True(reached >= Histories / 3, $"Only {reached} of {tried} histories had goods leave and a late cost come while costing was behind.");
        Assert.True(changed >= Histories / 10, $"The costing method changed in only {changed} of {tried} histories.");
        Assert.True(other >= Histories / 10, $"Only {other} of {tried} histories had a late cost on a later receipt.");
        Assert.True(known >= Histories / 20, $"The cost of a piece was known in only {known} of {tried} histories.");
    }
}
