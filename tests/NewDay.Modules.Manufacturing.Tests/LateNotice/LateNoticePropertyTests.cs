using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.LateNotice.LateNoticeKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.NotCosted.NotCostedKit;

namespace NewDay.Modules.Manufacturing.Tests.LateNotice;

/// <summary>
/// #879 on random histories: how far the production costing worker is behind when late costs of an earlier month arrive
/// changes no amount. The histories of #809 reach the state only rarely (seed e16796-38oO6); these are made to reach it.
/// </summary>
public sealed class LateNoticePropertyTests(ITestOutputHelper output)
{
    private const int Histories = 50;

    private enum Op
    {
        Resin,
        ShopResin,
        Screws,
        Output,
        Reverse,
        Freight,
        LateFreight,
        LatePrice,
    }

    /// <summary><c>Days</c> moves the date first; <c>Pick</c> chooses the order, the posting or the amount.</summary>
    private sealed record Step(Op Op, int Pick, int Days);

    /// <summary>Postings the worker costs, postings it is behind with, invoices, and whether it then starts or stays behind.</summary>
    private sealed record Round(Step[] Costed, Step[] Waiting, Step[] Invoices, bool Start);

    private static Gen<Step[]> Some(int from, int to, params (int, Op)[] ops) =>
        Gen.Select(Gen.Frequency(ops), Gen.Int[0, 999], Gen.Int[1, 3], (op, pick, days) => new Step(op, pick, days)).Array[from, to];

    private static readonly Gen<Round[]> Rounds = Gen.Select(
        Some(1, 4, (4, Op.Resin), (1, Op.ShopResin), (1, Op.Screws), (4, Op.Output)),
        Some(1, 3, (1, Op.Resin), (4, Op.ShopResin), (1, Op.Screws), (1, Op.Output), (4, Op.Reverse)),
        Some(1, 2, (1, Op.Freight), (3, Op.LateFreight), (2, Op.LatePrice)),
        Gen.Frequency((3, true), (1, false)),
        (costed, waiting, invoices, start) => new Round(costed, waiting, invoices, start)).Array[1, 4];

    /// <summary>A company with a KIT order (actual cost) and a TABLE order (standard cost), resin at two locations.</summary>
    private sealed class Company(bool stops)
    {
        private static readonly (string No, string Item, int Resin)[] Orders = [("MO-1", K, 2), ("MO-2", T, 3)];

        private readonly List<string> _postings = [];
        private DateOnly _today = Dec(1);
        private int _invoices;

        public ManufacturingHarness H { get; } = Begin();

        /// <summary>How often the worker was about to start on an order in the state of #879.</summary>
        public int Reached { get; private set; }

        private static ManufacturingHarness Begin()
        {
            var h = NewHarness(CreateV4(), LateCostRule(2, Nov(1)), new PostStockTransfer(Id(), Nov(2), Plant, Shop, [new StockTransferLine(R, 4m, Lot: "L-R1")]));
            foreach (var (no, item, _) in Orders)
            {
                Post(h, CreateOrder(item, 30m, Dec(1)), Release(no, Dec(1)));
            }

            return h;
        }

        public void Apply(Round round)
        {
            Array.ForEach(round.Costed, Apply);
            if (stops)
            {
                H.StopProduction();
            }

            Array.ForEach(round.Waiting, Apply);
            Array.ForEach(round.Invoices, Apply);
            if (stops && round.Start)
            {
                Start();
            }
        }

        private void Apply(Step step)
        {
            _today = _today.AddDays(step.Days);
            var (no, item, resin) = Orders[step.Pick % Orders.Length];
            switch (step.Op)
            {
                case Op.Resin:
                    Posting(Consume(no, _today, Comp(resin, 0.5m, lot: "L-R1")));
                    break;
                case Op.ShopResin:
                    Posting(Consume(no, _today, new ProductionConsumptionLine(0.5m, ComponentLineNo: resin, LocationCode: Shop, Lot: "L-R1")));
                    break;
                case Op.Screws:
                    Posting(Consume(no, _today, Comp(resin - 1, 10m)));
                    break;
                case Op.Output:
                    Posting(M2Data.Output(no, _today, 1m, lot: item == T ? "T-1" : null));
                    break;
                case Op.Reverse when _postings.Count > 0:
                    H.Execute(ReversePosting(_postings[^((step.Pick % Math.Min(3, _postings.Count)) + 1)], _today));
                    break;
                case Op.Freight:
                    H.Execute(ChargeInvoice(V4, $"V4-{++_invoices}", _today, "GR-2", 1, 1.00m + (step.Pick % 9)));
                    break;
                case Op.LateFreight:
                    H.Execute(ChargeInvoice(V4, $"V4-{++_invoices}", Nov(30), "GR-2", 1, 1.00m + (step.Pick % 9)));
                    break;
                case Op.LatePrice:
                    H.Execute(MatchInvoice(V1, $"R-{++_invoices}", Nov(30), "GR-2", 1, 1m, 8.00m + (((step.Pick % 9) + 1) * 0.25m)));
                    break;
            }
        }

        /// <summary>The worker is given its backlog. Before that, by hand, an order in the state gets #814's refusal.</summary>
        private void Start()
        {
            foreach (var order in Orders.Select(o => FactsOf(H, o.No)).Where(IsTheState))
            {
                Reached++;
                var next = order.Notices.MinBy(n => n.N)!;
                AssertRefused(H, Notices(order.Order.No, next.N, next.N), [.. NotCostedOf(order, next).Select(r => r.DocumentNo!)], next.N);
            }

            CatchUp(H);
        }

        /// <summary>The worker catches up, the orders are closed, and the pass after February settles the variances.</summary>
        public void Finish()
        {
            Start();
            Assert.All(Orders, o => Assert.Null(FactsOf(H, o.No).PendingDate));
            EveryInboxIsCaughtUp(H.Kernel);
            Post(H, [.. Orders.Select(o => CloseOrder(o.No, _today))]);
            H.SettleEndedPeriods(new DateOnly(2027, 5, 1));
        }

        private void Posting(Command command)
        {
            if (H.Execute(command) is { Committed: true } posted)
            {
                _postings.Add(PostingNo(posted));
            }
        }
    }

    [Fact]
    public void Property_a_worker_that_was_behind_ends_with_the_amounts_of_one_that_never_was()
    {
        // [PROPERTY] #879 (with MF76, MF94 and MF114): random histories, each run by a company whose production worker stops and
        // starts and by one whose worker never stops. The worker never throws; every notice is applied; after the orders' close
        // and the period-end pass work in progress, stock value and variances are the same to the cent; every entry balances;
        // the replay rebuilds identical state; and delivering every event again to new workers changes nothing.
        var (histories, reached) = (0, 0);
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

                AssertSameAmounts(never.H, company.H);
                var before = Everything(company.H.Kernel);
                company.H.Redeliver(freshWorkers: true);
                Assert.Equal(before, Everything(company.H.Kernel));
                histories += company.Reached > 0 ? 1 : 0;
                reached += company.Reached;
            },
            iter: Histories,
            threads: 1,
            print: rounds => string.Join("\n", rounds.Select(r => Json(r))));

        output.WriteLine($"{histories} of {Histories} histories reached the state, {reached} times in all.");
        Assert.True(histories >= Histories / 10, $"Only {histories} of {Histories} histories reached the state of #879.");
    }
}
