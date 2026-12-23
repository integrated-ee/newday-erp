using CsCheck;
using NewDay.Kernel;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Manufacturing.Tests.AverageLateCost.AverageLateCostKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.ForwardingPages;

/// <summary>
/// #943 on random days of an average item where it is received. The histories of #923 (<see cref="ShortPagesTests"/>) have one movement a
/// day. Here several fall on one day, an invoice can have freight for two receipts, and while the costing service is stopped someone costs
/// by hand: the next batch, the next movements or the next notice.
/// </summary>
public sealed class SharedOutPropertyTests(ITestOutputHelper output)
{
    private const int Histories = 80;

    private enum Op
    {
        /// <summary>More WIDGET at another price, most often at PLANT.</summary>
        Receive,
        Freight,

        /// <summary>One invoice with freight for two receipts.</summary>
        TwoFreights,
        Credit,
        Issue,
        Move,
        Ship,

        /// <summary>A customer returns one piece.</summary>
        Return,
        Consume,

        /// <summary>One of the documents is reversed.</summary>
        Undo,
        NextDay,
        Stop,
        Start,
        ByHand,
    }

    private sealed record Step(Op Op, int Pick);

    private static readonly (int, Op)[] Goods =
        [(2, Op.Receive), (5, Op.Issue), (4, Op.Move), (4, Op.Ship), (3, Op.Return), (1, Op.Consume), (3, Op.Undo), (2, Op.NextDay)];

    /// <summary>The service stops, late costs come, goods move on their day or later, and someone costs by hand.</summary>
    private static readonly Gen<Step[]> Behind = Gen.Select(
        Some(1, 3, (3, Op.Freight), (3, Op.TwoFreights), (1, Op.Credit)),
        Some(1, 4, Goods),
        Some(3, 8, (1, Op.ByHand)),
        Some(0, 4, [.. Goods, (6, Op.ByHand), (3, Op.Start)]),
        (costs, goods, byHand, after) => (Step[])[new(Op.Stop, 0), .. costs, .. goods, .. byHand, .. after]);

    private static readonly Gen<Step[]> AnyDays = Gen.Select(Some(8, 14, Goods), Behind.Array[1, 3], (before, behind) => (Step[])[.. before, .. behind.SelectMany(b => b)]);

    private static Gen<Step[]> Some(int from, int to, params (int, Op)[] ops) => Gen.Select(Gen.Frequency(ops), Gen.Int[0, 999], (op, pick) => new Step(op, pick)).Array[from, to];

    /// <summary>One of two companies. What it books depends on quantities and documents, never on costs, so both book the same.</summary>
    /// <param name="h">The company.</param>
    /// <param name="stops">True: its costing service stops where the history says, and someone costs by hand meanwhile.</param>
    private sealed class Books(ManufacturingHarness h, bool stops)
    {
        private readonly List<(string No, Op Op)> _documents = [];
        private readonly List<string> _shipments = [];
        private readonly List<string> _receipts = [Receipt];
        private readonly List<(string Receipt, decimal Amount)> _freights = [];
        private DateOnly _today = Nov(27);
        private int _invoices;
        private bool _stopped;

        public ManufacturingHarness H => h;

        /// <summary>What was asked for and committed or not.</summary>
        public List<bool> Committed { get; } = [];

        /// <summary>How often someone who gave movements by hand was told that a late cost went first.</summary>
        public int Told { get; private set; }

        public List<Op> Undone { get; } = [];

        public void Play(Step step)
        {
            var pick = step.Pick;
            var at = pick % 3 == 0 ? Shop : Plant;
            switch (step.Op)
            {
                case Op.NextDay:
                    _today = _today.AddDays(1);
                    break;
                case Op.Stop when stops:
                    h.StopCosting();
                    _stopped = true;
                    break;
                case Op.Start when _stopped:
                    h.StartCosting();
                    _stopped = false;
                    break;
                case Op.ByHand when _stopped:
                    CostByHand(Plant, pick % 5);
                    CostByHand(Shop, pick / 5 % 5);
                    break;
                case Op.Receive:
                    var pieces = (pick / 3 % 6) + 2m;
                    var purchase = No(h.Run(Po(V1, _today, at, PoLine(W, pieces, ((pick % 700) + 300) / 100m))), "PO");
                    h.Run(IssuePo(purchase));
                    _receipts.Add(No(h.Run(Receive(purchase, _today, RcLine(1, pieces))), "GR"));
                    break;
                case Op.Freight or Op.TwoFreights:
                    var one = pick % _receipts.Count;
                    var other = step.Op == Op.TwoFreights ? pick / 7 % _receipts.Count : one;
                    var charges = new[] { one, other }.Distinct().Select((r, i) => (_receipts[r], ((pick * (i + 7) % 997) + 1) / 100m)).ToArray();
                    _freights.AddRange(charges);
                    h.Run(new PostPurchaseInvoice(
                        Id(), V4, $"F-{++_invoices}", _today, _today, [.. charges.Select(c => new PurchaseLine("Freight", 1m, c.Item2, Account: null).WithCharge(c.Item1, 1))]));
                    break;
                case Op.Credit when _freights.Count > 0:
                    var (receipt, amount) = _freights[pick % _freights.Count];
                    _freights.RemoveAt(pick % _freights.Count);
                    h.Run(ChargeCredit(V4, $"C-{++_invoices}", _today, receipt, 1, amount));
                    break;
                case Op.Issue when Quantities(at, pick) is { Length: > 0 } issued:
                    Book(step.Op, "ST", StockOut(_today, at, [.. issued.Select(q => ILine(W, q))]));
                    break;
                case Op.Move when Quantities(at, pick) is { Length: > 0 } moved:
                    Book(step.Op, "ST", new PostStockTransfer(Id(), _today, at, at == Plant ? Shop : Plant, [.. moved.Select(q => new StockTransferLine(W, q))]));
                    break;
                case Op.Ship when Quantities(at, pick) is { Length: > 0 } sold:
                    var order = No(h.Run(new CreateSalesOrder(Id(), C1, _today, at, [.. sold.Select(q => new SalesOrderLineInput(W, q, 100.00m))])), "SO");
                    h.Run(new ReleaseSalesOrder(Id(), order));
                    Book(step.Op, "SH", new PostSalesShipment(Id(), order, _today, [.. sold.Select((q, i) => new SalesShipmentLineInput(i + 1, q))]));
                    _shipments.Add(_documents[^1].No);
                    break;
                case Op.Return when _shipments.Count > 0:
                    Book(step.Op, "SRT", new PostSalesReturnReceipt(Id(), C1, _today, [new SalesReturnReceiptLineInput(_shipments[pick % _shipments.Count], 1, 1m)]));
                    break;
                case Op.Consume when Quantities(Shop, pick) is { Length: > 0 } used:
                    Book(step.Op, "MP", Consume(Mo1, _today, [.. used.Select(q => Unplanned(W, q))]));
                    break;
                case Op.Undo when _documents.Count > 0:
                    var (no, op) = _documents[pick % _documents.Count];
                    Committed.Add(h.Execute(op switch
                    {
                        Op.Ship => new ReverseSalesShipment(Id(), no, _today),
                        Op.Return => new ReverseSalesReturnReceipt(Id(), no, _today),
                        Op.Consume => ReversePosting(no, _today),
                        _ => Undo(no, _today),
                    }).Committed);
                    if (Committed[^1])
                    {
                        Undone.Add(op);
                    }

                    break;
            }
        }

        private void Book(Op op, string series, Command command)
        {
            var result = h.Execute(command);
            Committed.Add(result.Committed);
            if (result.Committed)
            {
                _documents.Add((No(result, series), op));
            }
        }

        /// <summary>One or two lines of at most 3 pieces each, if there are any.</summary>
        private decimal[] Quantities(string location, int pick)
        {
            var left = Position(h.Kernel, W, location).Quantity;
            var first = Math.Min((pick / 3 % 3) + 1m, left);
            var second = pick % 2 == 0 ? Math.Min((pick / 9 % 3) + 1m, left - first) : 0m;
            return [.. new[] { first, second }.Where(q => q > 0m)];
        }

        private void CostByHand(string location, int way)
        {
            var next = (h.Kernel.State<CostState>(InventoryStreams.Cost(Company, W, location))?.Position ?? 0) + 1;
            var notice = (h.Kernel.State<CostInboxState>(InventoryM2Streams.CostInbox(Company, InventoryM2Streams.StockTarget(W, location)))?.Applied ?? 0) + 1;
            var result = h.Execute(way switch
            {
                0 => new AdjustCost(Id(), W, location, next, next),
                1 => new AdjustCost(Id(), W, location, next),
                2 => new AdjustCost(Id(), W, location, Sources: new CostNoticeRun(notice, notice)),
                _ => new AdjustCost(Id(), W, location),
            });
            Told += result.Warnings.Any(w => w.Code == InventoryErrors.CostLateCostFirst) ? 1 : 0;
        }
    }

    [Fact]
    public async Task Property_short_pages_and_costing_by_hand_give_every_line_the_same_cost()
    {
        // [PROPERTY] #943. Every balance and the cost of every line are those of a company whose costing service never stops and passes each
        // late cost on at once. Nothing waits, a replay rebuilds the state, and every event again changes nothing.
        var (told, two, returned, notices) = (0, 0, 0, 0);
        var left = new List<string>();
        await AnyDays.SampleAsync(
            async steps =>
            {
                var (whole, paged) = (new Books(NewHarness(Widgets()), stops: false), new Books(ShortPagesTests.Company([.. GStockM2(), .. Widgets()]), stops: true));
                foreach (var step in steps)
                {
                    whole.Play(step);
                    paged.Play(step);
                }

                paged.H.StartCosting();
                Assert.Equal(whole.Committed, paged.Committed);
                Assert.Equal(Balances(JournalOf(whole.H)), Balances(JournalOf(paged.H)));
                Assert.Equal(ShortPagesTests.LineCosts(whole.H.Kernel), ShortPagesTests.LineCosts(paged.H.Kernel));
                await AssertSettledAsync(paged.H);
                foreach (var at in new[] { Plant, Shop })
                {
                    // Not whether 0 pieces have no value: when a transfer or a return is reversed, a late cost can stay behind, in both companies (#1069).
                    Assert.Equal((Position(paged.H.Kernel, W, at).Quantity, StockBalance(paged.H.Kernel, InventoryAccount, W, at)), await PoolAsync(paged.H.Kernel, W, at));
                    if (Position(paged.H.Kernel, W, at).Quantity == 0m && StockBalance(paged.H.Kernel, InventoryAccount, W, at) is var value and not 0m)
                    {
                        left.Add($"{at} {value}, undone: {string.Join(" ", paged.Undone)}");
                    }
                }

                var batches = paged.H.Kernel.Log.Select(e => e.Event).OfType<CostApplied>().Where(b => b.Forwarding.Any(f => f.Sharing is not null)).ToArray();
                told += paged.Told > 0 ? 1 : 0;
                two += batches.Any(b => b.Forwarding.Count(f => f.Sharing is not null) > 1) ? 1 : 0;
                returned += batches.Any(b => b.Forwarding.Any(f => f.Sharing is { Returned: true })) ? 1 : 0;
                notices += batches.Any(b => b.FromNotice > 0) ? 1 : 0;
            },
            iter: CountingReads.Mutant is >= 100 and < 110 ? 800 : Histories,
            threads: 1,
            print: steps => string.Join(" ", steps.Select(s => $"{s.Op}:{s.Pick}")));

        var cases = $"Of {Histories} histories, movements given by hand waited in {told}, two late costs of one invoice in {two}, a late cost over goods that customers returned in {returned}, and notices were applied by hand meanwhile in {notices}.";
        output.WriteLine(cases);
        Assert.False(CountingReads.Mutant is >= 100 and < 110, $"MEASURED {cases} Value without stock in {left.Count}: {string.Join("; ", left)}.");
        if (CountingReads.Mutant != 0)
        {
            return;
        }

        // Measured over 800 histories: 79, 18, 17 and 12 in 100. That one of the last three is missing in 80 happens about once in 40,000 runs.
        Assert.True(told >= Histories / 2 && two > 0 && returned > 0 && notices > 0, cases);
    }
}
