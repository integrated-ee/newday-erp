using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.CloseFootprint.CloseKit;
using static NewDay.Modules.Manufacturing.Tests.FixedOverheadPassKit;
using static NewDay.Modules.Manufacturing.Tests.ItemNotice.ItemNoticeKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.ItemNotice;

/// <summary>
/// #889 on random histories: receipts, issues, transfers both ways, output and consumption on three orders (the third consumes what
/// the others put out), late hours and freight, reversals; item costing stops and starts. However far it was behind, nothing
/// waits at the end, the periods close, and the amounts are those of a worker that was never behind.
/// </summary>
public sealed class ItemNoticePropertyTests(ITestOutputHelper output)
{
    private const int Histories = 40;

    /// <summary>
    /// Roundings: a share posted with its movement or later in a notice can fall a cent apart, without a dead end too. The most
    /// measured in 738 histories was 0.02; the shares themselves are 0.10 to 100.
    /// </summary>
    private const decimal Cents = 0.05m;

    private const string Box = "KIT-BOX";

    private enum Op
    {
        Receipt,
        Issue,
        ShopIssue,
        ToShop,
        ToPlant,
        ResinToShop,
        Output,
        Resin,
        Hours,
        Kits,
        LateHours,
        LateFreight,
        Reverse,
    }

    /// <summary><c>Days</c> moves the date first; <c>Pick</c> chooses the order, the document or the amount.</summary>
    private sealed record Step(Op Op, int Pick, int Days);

    /// <summary>What is costed at once, what item costing is behind with, late costs of an earlier date, and whether it then starts.</summary>
    private sealed record Round(Step[] Costed, Step[] Waiting, Step[] Late, bool Start);

    private static Gen<Step[]> Some(int from, int to, params (int, Op)[] ops) =>
        Gen.Select(Gen.Frequency(ops), Gen.Int[0, 999], Gen.Int[0, 9], (op, pick, days) => new Step(op, pick, days)).Array[from, to];

    /// <summary>Anything in any order. Few of these histories reach the state of #889.</summary>
    private static readonly Gen<Round> AnyRound = Gen.Select(
        Some(1, 4, (4, Op.Output), (2, Op.Resin), (2, Op.Hours), (1, Op.ToShop), (1, Op.Receipt), (1, Op.Kits), (1, Op.ResinToShop)),
        Some(2, 6, (5, Op.Output), (3, Op.Hours), (2, Op.Resin), (2, Op.Issue), (1, Op.ShopIssue), (2, Op.ToShop), (1, Op.ToPlant), (1, Op.Receipt), (2, Op.Kits), (1, Op.Reverse), (1, Op.ResinToShop)),
        Some(1, 3, (5, Op.LateHours), (2, Op.LateFreight)),
        Gen.Frequency((4, true), (1, false)),
        (costed, waiting, late, start) => new Round(costed, waiting, late, start));

    /// <summary>
    /// A round that leads towards the state of #889: while item costing is behind, one KIT order puts out and then gets hours, so a notice
    /// names an output that is not costed; then the other KIT order gets hours of an earlier date. What else moves before,
    /// between and after them, the amounts and the dates are random, so it does not always get there.
    /// </summary>
    private static readonly Gen<Round> TowardsTheState = Gen.Select(
        Some(0, 2, (3, Op.Output), (2, Op.Resin), (1, Op.Hours), (1, Op.ToShop), (1, Op.Receipt), (1, Op.Kits)),
        Some(0, 2, (3, Op.Issue), (2, Op.ToShop), (1, Op.ShopIssue), (1, Op.ToPlant), (1, Op.Receipt), (1, Op.Kits), (1, Op.ResinToShop)),
        Some(0, 2, (3, Op.Issue), (2, Op.ToShop), (1, Op.ShopIssue), (1, Op.Receipt), (1, Op.Kits), (1, Op.LateFreight)),
        Gen.Select(Gen.Int[0, 1], Gen.Int[0, 499], Gen.Int[0, 499]),
        Gen.Select(Gen.Int[1, 9], Gen.Int[0, 9]),
        Gen.Frequency((4, true), (1, false)),
        (costed, before, after, picks, days, start) =>
        {
            // Pick 0 and 1 put out on the two KIT orders; for hours an even and an odd Pick choose them.
            var (order, hours, late) = picks;
            return new Round(
                costed,
                [.. before, new Step(Op.Output, order, days.Item1), new Step(Op.Hours, HoursOn(order, hours), days.Item2), .. after],
                [new Step(Op.LateHours, HoursOn(1 - order, late), 0)],
                start);

            static int HoursOn(int order, int pick) => (2 * pick) + order;
        });

    private static readonly Gen<Round[]> Rounds = Gen.Frequency((1, AnyRound), (1, TowardsTheState)).Array[1, 3];

    /// <summary>Two KIT orders with CNC hours and an order of boxes that consume KIT, all at actual cost.</summary>
    private sealed class Company(bool stops)
    {
        private static readonly (string No, string Item)[] Orders = [("MO-1", K), ("MO-2", K), ("MO-3", Box)];

        private readonly List<(string No, bool Production)> _documents = [];
        private readonly Dictionary<string, DateOnly> _last = Orders.ToDictionary(o => o.No, _ => Nov(3));
        private DateOnly _today = Nov(20);
        private int _invoices;

        public ManufacturingHarness H { get; } = Begin();

        /// <summary>How often item costing was about to start on an item and location in the state of #889.</summary>
        public int Reached { get; private set; }

        private static ManufacturingHarness Begin()
        {
            var h = NewHarness(
            [
                CreateV4(), LateCostRule(2, Nov(1)), .. KWithCnc(),
                Item(Box, "Kit box", "PCS", Products, CostingMethod.Fifo), Bom(Box, V1Code, Oct(1), Line(K, 1m), Line(R, 0.5m)), Certify(Box, V1Code),
            ]);
            foreach (var (no, item) in Orders)
            {
                Post(h, CreateOrder(item, 12m, Nov(3)), Release(no, Nov(3)));
            }

            // Two kits of each order, costed: a late cost has something to go to.
            Post(h, Time("MO-1", Nov(3), Op(10, 5m)), M2Data.Output("MO-1", Nov(3), 2m), Time("MO-2", Nov(3), Op(10, 7m)), M2Data.Output("MO-2", Nov(3), 2m));
            return h;

            static ProductionTimeLine Op(int no, decimal hours) => M2Data.Op(no, hours);
        }

        public void Apply(Round round)
        {
            Array.ForEach(round.Costed, Apply);
            if (stops)
            {
                H.StopCosting();
            }

            Array.ForEach(round.Waiting, Apply);
            Array.ForEach(round.Late, Apply);
            if (stops && round.Start)
            {
                Start();
            }
        }

        private void Apply(Step step)
        {
            _today = _today.AddDays(step.Days);
            var kit = Orders[step.Pick % 2].No;
            var any = Orders[step.Pick % 3];
            var quantity = (step.Pick % 3) + 1m;
            switch (step.Op)
            {
                case Op.Receipt:
                    Stock(StockIn(_today, Plant, RLine(K, quantity, 7.77m)));
                    break;
                case Op.Issue:
                    Stock(StockOut(_today, Plant, ILine(K, quantity)));
                    break;
                case Op.ShopIssue:
                    Stock(StockOut(_today, Shop, ILine(K, 1m)));
                    break;
                case Op.ToShop:
                    Stock(new PostStockTransfer(Id(), _today, Plant, Shop, [new StockTransferLine(K, quantity)]));
                    break;
                case Op.ToPlant:
                    Stock(new PostStockTransfer(Id(), _today, Shop, Plant, [new StockTransferLine(K, 1m)]));
                    break;
                case Op.ResinToShop:
                    Stock(new PostStockTransfer(Id(), _today, Plant, Shop, [new StockTransferLine(R, 0.5m, Lot: "L-R1")]));
                    break;
                case Op.Output:
                    Produce(any.No, _today, M2Data.Output(any.No, _today, quantity));
                    break;
                case Op.Resin:
                    Produce(any.No, _today, Consume(any.No, _today, Comp(2, 0.5m, lot: "L-R1")));
                    break;
                case Op.Kits:
                    Produce("MO-3", _today, Consume("MO-3", _today, Comp(1, quantity)));
                    break;
                case Op.Hours:
                    Produce(kit, _today, Time(kit, _today, M2Data.Op(10, quantity)));
                    break;
                case Op.LateHours:
                    // Hours move no stock, so they can be dated on the order's own last day, long before the stock's.
                    Produce(kit, _last[kit], Time(kit, _last[kit], M2Data.Op(10, quantity)));
                    break;
                case Op.LateFreight:
                    H.Execute(ChargeInvoice(V4, $"V4-{++_invoices}", Nov(30), "GR-2", 1, 7.00m * quantity));
                    break;
                case Op.Reverse when _documents.Count > 0:
                    var (no, production) = _documents[^((step.Pick % Math.Min(5, _documents.Count)) + 1)];
                    H.Execute(production ? ReversePosting(no, _today) : new ReverseStockDocument(Id(), no, _today));
                    break;
            }
        }

        private void Produce(string order, DateOnly date, Command command)
        {
            if (H.Execute(command) is { Committed: true } posted)
            {
                _last[order] = date;
                _documents.Add((PostingNo(posted), true));
            }
        }

        private void Stock(Command command)
        {
            if (H.Execute(command) is { Committed: true } posted)
            {
                _documents.Add((No(posted, "ST"), false));
            }
        }

        /// <summary>Item costing is given its backlog. Before that, by hand, a notice that waits is refused.</summary>
        private void Start()
        {
            foreach (var f in AllFacts(H.Kernel.Streams()).Where(f => f.IsStuck))
            {
                Reached++;
                AssertNoticeTooEarly(AssertRefused(H, Notices(f.Item, f.Location, f.Notices[0].N, f.Waiting!.N)), f.Item, f.Location, f.WaitsFor(f.Waiting));
            }

            H.StartCosting();
        }

        /// <summary>Item costing catches up: nothing waits, and what the accounts hold of KIT and boxes is what their layers hold.</summary>
        public void Finish()
        {
            Start();
            AssertCaughtUp(H);
            foreach (var (item, location) in new[] { (K, Plant), (K, Shop), (Box, Plant) })
            {
                var layers = Enumerable.Range(1, (int)StockVersion(H.Kernel, item, location)).Select(v => Layer(H.Kernel, item, location, v)).OfType<CostLayerState>();
                Assert.Equal(StockBalance(H.Kernel, FinishedGoods, item, location), layers.Sum(l => l.BaseLeft + l.RevaluationLeft));
            }
        }
    }

    [Fact]
    public void Property_item_costing_that_was_behind_ends_with_nothing_pending_and_the_amounts_of_one_that_never_was()
    {
        // [PROPERTY] #889 (costing.md, erratum of 22 Dec 2026, point 6; MF76, MF114): each history is run by a company whose item
        // costing stops and starts and by one where it never stops. Always: nothing is pending, stock value equals the layers,
        // every entry sums to zero, a replay rebuilds the state, every event again to new workers changes nothing, and the
        // months close.
        //
        // The amounts are compared to some cents, except in three kinds of history that differ without a dead end too:
        // - Goods that an outbound movement took were brought back. A share of a late cost that had reached the movement stays
        //   behind, so even the balances depend on what came first. Then no amounts are compared.
        // - A notice of a later date was applied before a movement that waited ("notices first" because of a notice sent after
        //   it), so the movement took its share in its own month. Then only balances are compared.
        // - An output or a receipt was reversed (#894). Then only balances are compared.
        var (reached, balances, months, reachedByMonth) = (0, 0, 0, 0);
        Rounds.Sample(
            rounds =>
            {
                var (never, company) = (new Company(stops: false), new Company(stops: true));
                foreach (var round in rounds)
                {
                    never.Apply(round);
                    company.Apply(round);
                }

                never.Finish();
                company.Finish();
                reached += company.Reached > 0 ? 1 : 0;

                var kernel = company.H.Kernel;
                if (!BroughtBack(kernel))
                {
                    balances++;
                    Assert.InRange(LargestBalanceDifference(never.H, company.H), 0m, Cents);
                    if (!InboundReversed(kernel) && !Overtaken(kernel))
                    {
                        months++;
                        reachedByMonth += company.Reached > 0 ? 1 : 0;
                        Assert.InRange(LargestMonthDifference(never.H, company.H), 0m, Cents);
                    }
                }

                EveryEntryBalances(kernel);
                ReplayAssert.RebuildsIdenticalState(kernel);
                var before = Everything(kernel);
                company.H.Redeliver(freshWorkers: true);
                Assert.Equal(before, Everything(kernel));
                Array.ForEach(Months, m => Close(company.H, m));
            },
            iter: Histories,
            threads: 1,
            print: rounds => string.Join("\n", rounds.Select(r => Json(r))));

        output.WriteLine($"{reached} of {Histories} histories reached the state; balances were compared in {balances}, months in {months}, {reachedByMonth} of them in the state.");
        Assert.True(reached >= Histories / 3, $"Only {reached} of {Histories} histories reached the state of #889.");
        Assert.True(reachedByMonth >= Histories / 5, $"Only {reachedByMonth} of the histories in the state of #889 were compared by month.");
    }
}
