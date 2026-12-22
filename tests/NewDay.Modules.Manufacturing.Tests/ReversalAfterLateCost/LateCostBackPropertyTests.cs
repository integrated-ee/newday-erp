using CsCheck;
using NewDay.Kernel;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReversalAfterLateCost.LateCostBackKit;

namespace NewDay.Modules.Manufacturing.Tests.ReversalAfterLateCost;

/// <summary>
/// #911 on random histories: goods are issued, shipped, consumed and transferred, and brought back whole or in part; late costs arrive
/// anywhere among these bookings. The same bookings with every late cost at the end give the same balances. Reversed outputs are
/// left out (#910).
/// </summary>
public sealed class LateCostBackPropertyTests(ITestOutputHelper output)
{
    /// <summary>The histories of one round.</summary>
    private const int Histories = 60;

    /// <summary>
    /// The histories in which goods must come back after a late cost. Which do is chance, about 2 in 5, so now and then a round has too
    /// few. Then another round follows (#997).
    /// </summary>
    private const int Wanted = 15;

    /// <summary>The most rounds. Chance alone does not need more: if they are not enough, the histories no longer bring goods back.</summary>
    private const int MostRounds = 4;

    /// <summary>
    /// A FIFO item's share stays apart from what the goods cost at first (R), so its cents do not depend on the order. An average
    /// item has one pool, and a transfer that was reversed comes back at one amount, so there cents can.
    /// </summary>
    private const decimal Cents = 0.05m;

    private enum Op
    {
        Issue,
        Ship,
        Consume,
        Transfer,
        PartOfShipment,
        Back,
        Boxes,
        LateCost,
    }

    /// <summary><c>Pick</c> chooses the document to bring back or the amount; <c>Item</c> is PASTE, KIT or WIDGET.</summary>
    private sealed record Step(Op Op, string Item, int Pick);

    private static Gen<Step[]> Steps(int transfers, params string[] items) => Gen.Select(
        Gen.Frequency((3, Op.Issue), (3, Op.Ship), (3, Op.Consume), (transfers, Op.Transfer), (3, Op.PartOfShipment), (7, Op.Back), (1, Op.Boxes), (7, Op.LateCost)),
        Gen.Int[0, items.Length - 1],
        Gen.Int[0, 999],
        (op, item, pick) => new Step(op, items[item], pick)).Array[6, 16];

    /// <summary>PASTE and WIDGET bought on GR-5, KIT 7 of MO-1's 10; MO-2 makes boxes and can consume all of them.</summary>
    private sealed class Books(bool lateCostsLast)
    {
        private readonly List<(string No, string Item, Op Op)> _documents = [];
        private readonly List<string> _shipments = [];
        private readonly List<(string Item, int Pick)> _waiting = [];
        private DateOnly _today = Nov(29);
        private int _invoices;

        public ManufacturingHarness H { get; } = Begin();

        /// <summary>A late cost that was there when goods of its item came back later.</summary>
        public bool Reached { get; private set; }

        /// <summary>What MO-2 holds: its consumptions that were not reversed, and its outputs.</summary>
        public int OnTheOrder { get; private set; }

        private readonly HashSet<string> _late = [];

        private static ManufacturingHarness Begin() => Company(
            [
                CreateV4(), LateCostRule(2, Nov(1)), Item(Paste, "Paste", "PCS", Goods, CostingMethod.Fifo),
                Po(V1, Nov(2), Plant, PoLine(Paste, 10m, 2.00m), PoLine(W, 10m, 2.00m)), IssuePo("PO-4"), Receive("PO-4", Nov(2), RcLine(1, 10m), RcLine(2, 10m)),
                .. Kits(),
            ],
            Output(Mo1, Nov(28), 3m));

        public void Apply(Step step)
        {
            _today = _today.AddDays(1);
            var quantity = (step.Pick % 3) + 1m;
            switch (step.Op)
            {
                case Op.Issue:
                    Keep(step, "ST", StockOut(_today, Plant, ILine(step.Item, quantity)));
                    break;
                case Op.Transfer:
                    Keep(step, "ST", new PostStockTransfer(Id(), _today, Plant, Shop, [new StockTransferLine(step.Item, quantity)]));
                    break;
                case Op.Consume:
                    OnTheOrder += Keep(step, "MP", M2Data.Consume(Mo2, _today, step.Item == K ? Comp(1, quantity) : Unplanned(step.Item, quantity))) is null ? 0 : 1;
                    break;
                case Op.Boxes:
                    OnTheOrder += H.Execute(Output(Mo2, _today, 1m)).Committed ? 1 : 0;
                    break;
                case Op.Ship:
                    var order = No(H.Run(new CreateSalesOrder(Id(), C1, _today, Plant, [new SalesOrderLineInput(step.Item, quantity, 100.00m)])), "SO");
                    H.Run(new ReleaseSalesOrder(Id(), order));
                    if (Keep(step, "SH", new PostSalesShipment(Id(), order, _today, [new SalesShipmentLineInput(1, quantity)])) is { } shipment)
                    {
                        _shipments.Add(shipment);
                    }

                    break;
                case Op.PartOfShipment when _shipments.Count > 0:
                    var from = _shipments[step.Pick % _shipments.Count];
                    var item = _documents.First(d => d.No == from).Item;
                    Reached |= Keep(step with { Item = item }, "SRT", new PostSalesReturnReceipt(Id(), C1, _today, [new SalesReturnReceiptLineInput(from, 1, 1m)])) is not null && _late.Contains(item);
                    break;
                case Op.Back when _documents.Count > 0:
                    Back(_documents[step.Pick % _documents.Count]);
                    break;
                case Op.LateCost when lateCostsLast:
                    _waiting.Add((step.Item, step.Pick));
                    break;
                case Op.LateCost:
                    Late(step.Item, step.Pick);
                    break;
            }
        }

        public void Finish()
        {
            _today = _today.AddDays(1);
            _waiting.ForEach(l => Late(l.Item, l.Pick));
        }

        private string? Keep(Step step, string series, Command command)
        {
            if (H.Execute(command) is not { Committed: true } posted)
            {
                return null;
            }

            var no = No(posted, series);
            _documents.Add((no, step.Item, step.Op));
            return no;
        }

        /// <summary>Refused in both companies alike when it was reversed before, or when what a return brought is gone again.</summary>
        private void Back((string No, string Item, Op Op) document)
        {
            Command back = document.Op switch
            {
                Op.Ship => new ReverseSalesShipment(Id(), document.No, _today),
                Op.Consume => ReversePosting(document.No, _today),
                Op.PartOfShipment => new ReverseSalesReturnReceipt(Id(), document.No, _today),
                _ => new ReverseStockDocument(Id(), document.No, _today),
            };
            if (H.Execute(back).Committed)
            {
                Reached |= document.Op is Op.Issue or Op.Ship or Op.Consume && _late.Contains(document.Item);
                OnTheOrder -= document.Op == Op.Consume ? 1 : 0;
            }
        }

        private void Late(string item, int pick)
        {
            _late.Add(item);
            if (item == K)
            {
                H.Run(M2Data.Consume(Mo1, _today, Comp(1, (pick % 97) + 1m)));
            }
            else
            {
                H.Run(ChargeInvoice(V4, $"F-{++_invoices}", _today, "GR-5", item == Paste ? 1 : 2, ((pick % 997) + 1) / 100m));
            }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Property_the_balances_do_not_depend_on_when_the_late_costs_arrived(bool toTheCent)
    {
        // [PROPERTY] #911 (costing.md, erratum of 22 Dec 2026): each history is booked twice, with the late costs where they come and
        // with all of them last. Every balance is the same: stock by item and location, work in progress by order, the
        // issues' account, COGS. An order with nothing on it has no work in progress. In both companies nothing waits, stock
        // equals the layers, a replay rebuilds the state and every event again changes nothing.
        var (histories, reached, idle) = (0, 0, 0);
        void Round() => (toTheCent ? Steps(0, Paste, K) : Steps(2, Paste, K, W)).Sample(
            steps =>
            {
                var (last, mixed) = (new Books(lateCostsLast: true), new Books(lateCostsLast: false));
                foreach (var step in steps)
                {
                    last.Apply(step);
                    mixed.Apply(step);
                }

                last.Finish();
                mixed.Finish();
                Assert.Equal(last.OnTheOrder, mixed.OnTheOrder);
                histories++;
                reached += mixed.Reached ? 1 : 0;
                idle += mixed is { Reached: true, OnTheOrder: 0 } ? 1 : 0;

                if (mixed.OnTheOrder == 0)
                {
                    Assert.Equal((0m, 0m), (WipOf(last.H.Kernel, Mo2), WipOf(mixed.H.Kernel, Mo2)));
                }

                var (amount, account) = LargestDifference(last.H, mixed.H, sniIsCogs: !toTheCent);
                Assert.True(amount <= (toTheCent ? 0m : Cents), $"{account} differs by {amount}.");
                AssertSettled(last.H);
                AssertSettled(mixed.H);
            },
            iter: Histories,
            threads: 1,
            print: steps => string.Join("\n", steps.Select(s => $"{s.Op} {s.Item} {s.Pick}")));

        for (var round = 1; round <= MostRounds && reached < Wanted; round++)
        {
            Round();
        }

        output.WriteLine($"{reached} of {histories} histories brought goods back after a late cost; {idle} of them had nothing left on the order.");
        Assert.True(reached >= Wanted, $"Only {reached} of {histories} histories brought goods back after a late cost.");
    }
}
