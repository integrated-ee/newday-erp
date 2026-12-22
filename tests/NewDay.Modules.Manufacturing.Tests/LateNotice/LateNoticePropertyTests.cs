using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.CloseFootprint.CloseKit;
using static NewDay.Modules.Manufacturing.Tests.LateNotice.LateNoticeKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.NotCosted.NotCostedKit;

namespace NewDay.Modules.Manufacturing.Tests.LateNotice;

/// <summary>
/// #879 on random histories: how far the production costing worker is behind when late costs of an earlier month arrive
/// changes no balance, and no period by more than the roundings of #894. The histories of #809 reach the state only rarely
/// (seed e16796-38oO6); these are made to reach it.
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
    /// <param name="Waiting">
    /// Dated a month after those that are costed, so that a cost taken in the wrong order shows in another period. They often end,
    /// for each order, with resin from the shop, which sends a notice that names it.
    /// </param>
    private sealed record Round(Step[] Costed, Step[] Waiting, Step[] Invoices, bool Start);

    private static Gen<Step[]> Some(int from, int to, params (int, Op)[] ops) =>
        Gen.Select(Gen.Frequency(ops), Gen.Int[0, 999], Gen.Int[1, 3], (op, pick, days) => new Step(op, pick, days)).Array[from, to];

    private static readonly Gen<Round[]> Rounds = Gen.Select(
        Some(1, 4, (4, Op.Resin), (1, Op.ShopResin), (1, Op.Screws), (4, Op.Output)),
        Some(1, 3, (1, Op.Resin), (4, Op.ShopResin), (1, Op.Screws), (1, Op.Output), (4, Op.Reverse)),
        Some(1, 2, (1, Op.Freight), (3, Op.LateFreight), (2, Op.LatePrice)),
        Gen.Frequency((2, new Step[] { new(Op.ShopResin, 0, 1), new(Op.ShopResin, 1, 1) }), (1, [])),
        Gen.Frequency((5, true), (1, false)),
        (costed, waiting, invoices, last, start) => new Round(costed, [waiting[0] with { Days = 31 }, .. waiting[1..], .. last], invoices, start)).Array[1, 3];

    /// <summary>A company with a KIT order (actual cost) and a TABLE order (standard cost), resin at two locations.</summary>
    private sealed class Company(bool stops)
    {
        private static readonly (string No, string Item, int Resin)[] Orders = [("MO-1", K, 2), ("MO-2", T, 3)];

        private readonly List<string> _postings = [];
        private readonly HashSet<string> _kits = [];
        private DateOnly _today = Dec(1);
        private int _invoices;
        private int _reversedKits;
        private bool _stayedBehind;

        public ManufacturingHarness H { get; } = Begin();

        /// <summary>How often the worker was about to start on an order in the state of #879.</summary>
        public int Reached { get; private set; }

        /// <summary>
        /// Whether, each time the worker started, the decision of #879 put every posting that waited before the late costs: a
        /// notice sent before the first late cost named the last of them. Then the order is that of a worker never behind.
        /// </summary>
        public bool PostingsWentFirst { get; private set; } = true;

        /// <summary>Whether one backlog reversed two outputs of the KIT order, the one at actual cost.</summary>
        public bool TwoOutputsReversed { get; private set; }

        /// <summary>The notices the orders got back from the items they put out.</summary>
        public int Returned => Orders.Sum(o => Enumerable.Range(1, (int)NoticesSent(H, o.No)).Count(n => NoticeOf(H, o.No, n).Source.StartsWith($"stock:{o.Item}:", StringComparison.Ordinal)));

        private static ManufacturingHarness Begin()
        {
            var h = NewHarness(CreateV4(), LateCostRule(2, Nov(1)), new PostStockTransfer(Id(), Nov(2), Plant, Shop, [new StockTransferLine(R, 6m, Lot: "L-R1")]));
            foreach (var (no, item, _) in Orders)
            {
                Post(h, CreateOrder(item, 3m, Dec(1)), Release(no, Dec(1)));
            }

            return h;
        }

        public void Apply(Round round)
        {
            // On top of an older backlog the late costs of the last round come before the postings of this one.
            PostingsWentFirst &= !_stayedBehind;
            Array.ForEach(round.Costed, Apply);
            if (stops)
            {
                H.StopProduction();
            }

            _reversedKits = 0;
            Array.ForEach(round.Waiting, Apply);
            TwoOutputsReversed |= _reversedKits > 1;
            Array.ForEach(round.Invoices, Apply);
            if (stops && round.Start)
            {
                Start();
            }

            _stayedBehind = !round.Start;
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
                    if (Posting(M2Data.Output(no, _today, 1m, lot: item == T ? "T-1" : null)) is { } kit && item == K)
                    {
                        _kits.Add(kit);
                    }

                    break;
                case Op.Reverse when _postings.Count > 0:
                    var posting = _postings[^((step.Pick % Math.Min(3, _postings.Count)) + 1)];
                    _reversedKits += H.Execute(ReversePosting(posting, _today)).Committed && _kits.Contains(posting) ? 1 : 0;
                    break;
                case Op.Freight:
                    H.Execute(ChargeInvoice(V4, $"V4-{++_invoices}", _today, "GR-2", 1, 10.00m * ((step.Pick % 9) + 1)));
                    break;
                case Op.LateFreight:
                    H.Execute(ChargeInvoice(V4, $"V4-{++_invoices}", Nov(30), "GR-2", 1, 10.00m * ((step.Pick % 9) + 1)));
                    break;
                case Op.LatePrice:
                    H.Execute(MatchInvoice(V1, $"R-{++_invoices}", Nov(30), "GR-2", 1, 1m, 8.00m + (((step.Pick % 9) + 1) * 0.25m)));
                    break;
            }
        }

        /// <summary>The worker is given its backlog. Before that, by hand, an order in the state gets #814's refusal.</summary>
        private void Start()
        {
            var orders = Orders.Select(o => FactsOf(H, o.No)).ToArray();
            PostingsWentFirst &= orders.All(PostingsGoFirst);
            foreach (var order in orders.Where(IsTheState))
            {
                Reached++;
                var next = order.Notices.MinBy(n => n.N)!;
                AssertRefused(H, Notices(order.Order.No, next.N, next.N), [.. NotCostedOf(order, next).Select(r => r.DocumentNo!)], next.N);
            }

            CatchUp(H);
        }

        private static bool PostingsGoFirst(OrderFacts order) =>
            order.Rows.Count == 0 || order.Notices.Count == 0
            || order.Notices.OrderBy(n => n.N).Select(n => NotCostedOf(order, n)).TakeWhile(named => named.Length > 0).Any(named => named.Any(r => r.Version == order.Rows[^1].Version));

        /// <summary>The worker catches up, the orders are closed, and the pass after June settles the variances.</summary>
        public void Finish()
        {
            Start();
            Assert.All(Orders, o => Assert.Null(FactsOf(H, o.No).PendingDate));
            EveryInboxIsCaughtUp(H.Kernel);
            Post(H, [.. Orders.Select(o => CloseOrder(o.No, _today))]);
            H.SettleEndedPeriods(new DateOnly(2027, 7, 1));
        }

        /// <summary>The document no., or null when the posting is refused: the random step does not fit.</summary>
        private string? Posting(Command command)
        {
            if (H.Execute(command) is not { Committed: true } posted)
            {
                return null;
            }

            _postings.Add(PostingNo(posted));
            return _postings[^1];
        }
    }

    [Fact]
    public void Property_a_worker_that_was_behind_ends_with_the_amounts_of_one_that_never_was()
    {
        // [PROPERTY] #879 (with MF76, MF94 and MF114): random histories, each run by a company whose production worker stops and
        // starts and by one whose worker never stops. The worker never throws; every notice is applied; after the orders' close
        // and the period-end pass work in progress, stock value and variances are the same to the cent; every entry balances;
        // the replay rebuilds identical state; and delivering every event again to new workers changes nothing.
        //
        // By period and account the bound is a cent per returned notice, not equality, because of #894: after an output has been
        // reversed its item sends what the order's costing changes back to the order in a notice. A worker that was behind gets
        // it later in the inbox, so the shares are rounded once in another place, and a cent may land in another period.
        //
        // In two kinds of history more than such a cent moves, before the fix of #879 as after it. There only totals are compared:
        // - A late cost goes before a posting that waited, because no notice names that posting (erratum E14). If the posting
        //   reverses an output, the output's whole share of the late cost lands in another period.
        // - One backlog reverses two outputs of an order at actual cost. What the first sends back is shared with the second,
        //   which is reversed too, and is taken back in the period of the second reversal.
        var (compared, reached) = (0, 0);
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

                AssertSameBalances(never.H, company.H);
                if (company is { PostingsWentFirst: true, TwoOutputsReversed: false })
                {
                    AssertSamePeriods(never.H, company.H, 0.01m * company.Returned);
                    compared++;
                    reached += company.Reached > 0 ? 1 : 0;
                }

                var before = Everything(company.H.Kernel);
                company.H.Redeliver(freshWorkers: true);
                Assert.Equal(before, Everything(company.H.Kernel));
            },
            iter: Histories,
            threads: 1,
            print: rounds => string.Join("\n", rounds.Select(r => Json(r))));

        output.WriteLine($"{compared} of {Histories} histories were compared by period; {reached} of them reached the state.");
        Assert.True(reached >= Histories / 10, $"Only {reached} of {Histories} histories reached the state of #879 and were compared by period.");
    }
}
