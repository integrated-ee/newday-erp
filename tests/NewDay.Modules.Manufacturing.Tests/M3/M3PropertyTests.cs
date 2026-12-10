using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// The M3 invariants over generated histories (CLAUDE.md "Invariants", spec sections 13 and 15):
/// P1 a co-product order's joint cost is allocated to the cent by the cumulative rule, whatever the method, batches,
///   quantities, by-product value and how the outputs are split over postings (MF120, MF131, MF136);
/// P2 a landed-cost charge through the multi-stage chain ends wholly in COGS and inventory, 4020 nets 0, WIP is 0, the
///   layers carry what is left, timing does not matter, and a credit memo takes back exactly its part (MF123–MF126, MF137);
/// P3 under late-cost rule 2, average histories with receipts, issues, transfers, shipments, invoices and charges keep
///   every entry balanced, each stream's 1500 equal to its pool, every row on rule 2, timing-independent values, and
///   rerunning or replaying changes nothing (MF117, MF134, MF168, MF279, erratum E29);
/// P4 a standard co-product order's variances add up to the joint actual minus the standard credit (MF130).
/// Each property runs a scripted history first that reaches every case it names (as R9, #502), so its coverage does not
/// depend on the random seed.
/// </summary>
public sealed class M3PropertyTests
{
    private const int Iterations = 8;

    private const decimal SortRate = 43.00m;

    private static readonly decimal[] RatioWeights = [5m, 4m, 3m, 2m, 1m];

    // --- P1: the joint cost is allocated to the cent ---------------------------------------------------------------------

    /// <summary>A generated co-product order.</summary>
    /// <param name="Method">0 sales value, 1 physical, 2 ratio.</param>
    /// <param name="Batches">1–3.</param>
    /// <param name="Tenths">Each grade's output as tenths of its planned quantity (5–15).</param>
    /// <param name="Bark">BARK's fixed value per t (0–20).</param>
    /// <param name="Mix">MIX bundles of lot M-1 consumed (1–10).</param>
    /// <param name="Hours">SORT hours (0–15, capped at 5 per batch).</param>
    /// <param name="Split">The grades output in the first posting (1–5); the rest and BARK in the second.</param>
    private sealed record JointCase(int Method, int Batches, int[] Tenths, int Bark, int Mix, int Hours, int Split)
    {
        public override string ToString() => $"m{Method} b{Batches} [{string.Join(",", Tenths)}] bark{Bark} mix{Mix} h{Hours} s{Split}";
    }

    private static readonly Gen<JointCase> JointCases =
        Gen.Select(Gen.Select(Gen.Int[0, 2], Gen.Int[1, 3], Gen.Int[5, 15].Array[5]), Gen.Select(Gen.Int[0, 20], Gen.Int[1, 10], Gen.Int[0, 15], Gen.Int[1, 5]))
            .Select(x => new JointCase(x.Item1.Item1, x.Item1.Item2, x.Item1.Item3, x.Item2.Item1, x.Item2.Item2, Math.Min(x.Item2.Item3, 5 * x.Item1.Item2), x.Item2.Item4));

    private static void RunJoint(JointCase c, int[] covered)
    {
        var allocation = (TimberAllocation)c.Method;
        var variant = new TimberBom(
            Allocation: allocation,
            Weights: allocation == TimberAllocation.Ratio ? RatioWeights : null,
            BarkValue: c.Bark,
            MixTolerance: 100m,
            SortTolerance: 100m);
        var h = TimberHarness(variant);
        Timber(h, throughStep: 1);
        var order = OrderNo(h.Run(CoOrder(GradeA, c.Batches, Nov(2))));
        h.Run(Release(order, Nov(2)));
        h.Run(Consume(order, Nov(3), Comp(1, c.Mix, lot: "M-1")));
        if (c.Hours > 0)
        {
            h.Run(Time(order, Nov(4), Op(10, c.Hours)));
        }

        var quantities = GradeQuantities.Select((q, i) => q * c.Batches * c.Tenths[i] / 10m).ToArray();
        var lines = quantities.Select((q, i) => OutLine(i + 1, q, $"{Grades[i]}-{i}")).ToArray();
        var bark = OutLine(6, 1.0m * c.Batches);
        h.Run(OutputLines(order, Nov(5), lines[..c.Split]));
        h.Run(OutputLines(order, Nov(6), [.. lines[c.Split..], bark]));
        h.Run(CloseOrder(order, Nov(10)));

        var weights = quantities.Select((q, i) => q * (allocation switch
        {
            TimberAllocation.SalesValue => GradePrices[i],
            TimberAllocation.Physical => 1m,
            _ => RatioWeights[i],
        })).ToArray();
        var charged = 300.00m * c.Mix + SortRate * c.Hours;
        var barkValue = Round2(c.Bark * 1.0m * c.Batches);
        var cost = CostOf(h.Kernel, order)!;
        Assert.Equal(charged, cost.Charged);
        Assert.Equal(Cumulative(charged - barkValue, weights), GradeTotals(h.Kernel, order));
        // Each line's total is split by element after the total (MF95, MF120; erratum E35), so an element's sum over the
        // five lines may differ from its pool by at most a cent per line; the totals above are exact.
        var material = Grades.Sum(g => LineOf(h.Kernel, order, g).Attributed.Material);
        var labour = Grades.Sum(g => LineOf(h.Kernel, order, g).Attributed.Labour);
        Assert.True(Math.Abs(material - (300.00m * c.Mix - barkValue)) <= 0.05m, $"material {material} against its pool {300.00m * c.Mix - barkValue}");
        Assert.True(Math.Abs(labour - SortRate * c.Hours) <= 0.05m, $"labour {labour} against its pool {SortRate * c.Hours}");
        Assert.Equal(charged - barkValue, material + labour);
        Assert.Equal((0m, 0m), (WipOf(h.Kernel, order), cost.AbnormalLoss));
        Assert.All(Grades, g => Assert.Equal(LineOf(h.Kernel, order, g).Attributed.Total, StockBalance(h.Kernel, FinishedGoods, g, Plant)));
        Assert.Equal(barkValue, StockBalance(h.Kernel, InventoryAccount, Bark, Plant));
        EveryEntryBalances(h.Kernel);
        ReplayAssert.RebuildsIdenticalState(h.Kernel);
        covered[c.Method]++;
        covered[3 + (c.Split == 5 ? 1 : 0)]++;
        if (c.Tenths.Any(t => t > 10))
        {
            covered[5]++;
        }
    }

    [Fact]
    public void P1_property_the_joint_cost_is_allocated_to_the_cent()
    {
        // covered: 0–2 the methods, 3 a split before E, 4 all grades first, 5 an over-output.
        var covered = new int[6];
        JointCase[] scripted =
        [
            new(0, 1, [10, 10, 10, 10, 10], 20, 10, 5, 5),
            new(1, 2, [12, 8, 10, 15, 5], 0, 7, 9, 2),
            new(2, 3, [5, 15, 11, 9, 10], 13, 3, 15, 4),
        ];
        foreach (var c in scripted)
        {
            RunJoint(c, covered);
        }

        Assert.All(covered, n => Assert.True(n > 0, $"The scripted cases must reach every case: {string.Join(",", covered)}"));

        JointCases.Sample(c => RunJoint(c, covered), iter: Iterations, threads: 1, print: c => c.ToString());
    }

    // --- P2: a charge through the chain ------------------------------------------------------------------------------------

    private static decimal SinceOn(InMemoryKernel kernel, long after, params string[] accounts) =>
        kernel.Journal.Where(e => e.Sequence > after).SelectMany(e => e.Entry.Lines)
            .Where(l => l.Ledger is null && accounts.Contains(l.Account)).Sum(l => l.Amount.Amount);

    private static void ChainHolds(ManufacturingHarness h, TimberDocs docs, long before, decimal net)
    {
        Assert.Equal(net, SinceOn(h.Kernel, before, Cogs, FinishedGoods, InventoryAccount));
        Assert.Equal(0m, Balance(h.Kernel, PriceDifference, Vendor(V4)));
        Assert.Equal((0m, 0m), (WipOf(h.Kernel, docs.Mo20), WipOf(h.Kernel, docs.Mo21!)));
        var grades = Cumulative(3195.00m + net, [800m, 900m, 800m, 750m, 300m]);
        Assert.Equal(grades, GradeTotals(h.Kernel, docs.Mo20));
        Assert.Equal(grades[1] + 90.00m, OutputLine(h.Kernel, docs.Mo21!).Attributed.Total);
        foreach (var item in Grades.Append(Pb))
        {
            InventoryEqualsTheLayers(h.Kernel, item, Plant, FinishedGoods);
        }

        Assert.Equal(0m, Assert.Single(LayersOf(h.Kernel, Mix, Plant)).RevaluationLeft);
        EveryEntryBalances(h.Kernel);
    }

    private static (ManufacturingHarness H, TimberDocs Docs, long Before) Charge(int cents, bool stop)
    {
        var h = TimberHarness();
        var docs = Timber(h);
        var before = LastSequence(h.Kernel);
        if (stop)
        {
            h.Stop();
        }

        h.Run(ChargeInvoice(V4, "V4-P", Nov(20), docs.Gr20, 1, cents / 100m));
        h.Start();
        return (h, docs, before);
    }

    private static void RunChain(int cents, int creditCents, bool stop)
    {
        var (h, docs, before) = Charge(cents, stop);
        ChainHolds(h, docs, before, cents / 100m);
        if (stop)
        {
            Assert.Equal(Charge(cents, stop: false).H.Values(), h.Values());
        }

        if (creditCents > 0)
        {
            h.Run(ChargeCredit(V4, "V4-PC", Nov(25), docs.Gr20, 1, creditCents / 100m));
            ChainHolds(h, docs, before, (cents - creditCents) / 100m);
        }

        h.Redeliver(freshWorkers: true);
        ChainHolds(h, docs, before, (cents - creditCents) / 100m);
    }

    [Fact]
    public void P2_property_a_charge_through_the_chain_ends_in_COGS_and_inventory()
    {
        // Scripted first: MF123's 355.00 with the workers running and a partial credit; an odd amount with the workers
        // stopped and the whole charge credited.
        RunChain(35500, 10000, stop: false);
        RunChain(1, 1, stop: true);

        Gen.Select(Gen.Int[1, 100000], Gen.Int[0, 100], Gen.Bool)
            .Sample(
                x => RunChain(x.Item1, x.Item1 * x.Item2 / 100, x.Item3),
                iter: Iterations,
                threads: 1,
                print: x => $"{x.Item1} cents, credit {x.Item2}%, stop {x.Item3}");
    }

    // --- P3: rule 2 on average streams --------------------------------------------------------------------------------------

    private enum Kind
    {
        Receive,
        Issue,
        Transfer,
        Ship,
        Invoice,
        Charge,
        Toggle,
        Consume,
    }

    private sealed class GlueHistory(ManufacturingHarness h, bool honourStops)
    {
        private readonly List<(string Receipt, decimal Quantity, bool Invoiced)> _receipts = [];
        private int _day;
        private int _documents;
        private string _kitOrder = "";
        private decimal _kitPlanned;
        private decimal _kitConsumed;

        public ManufacturingHarness H { get; } = h;

        public int[] Committed { get; } = new int[Enum.GetValues<Kind>().Length];

        private DateOnly Next() => Dec(1).AddDays(_day++);

        private decimal OnHand(string location) => Position(H.Kernel, Glue, location).Quantity;

        /// <summary>On hand less what GLUE-KIT's order has reserved (I-M8: other outbounds may not take reserved stock).</summary>
        private decimal Available(string location) => OnHand(location) - (Stock(H.Kernel, Glue, location)?.Reserved ?? 0m);

        public void Apply((int Kind, int Size, int Pick) step)
        {
            var date = Next();
            var kind = (Kind)step.Kind;
            switch (kind)
            {
                case Kind.Receive:
                {
                    var po = No(H.Run(Po(V1, date, Plant, PoLine(Glue, step.Size, 1.00m))), "PO");
                    H.Run(IssuePo(po));
                    _receipts.Add((No(H.Run(Receive(po, date, RcLine(1, step.Size))), "GR"), step.Size, false));
                    break;
                }

                case Kind.Issue when Available(Plant) > 0m:
                    H.Run(StockOut(date, Plant, ILine(Glue, Math.Min(step.Size, Available(Plant)))));
                    break;
                case Kind.Transfer when Available(Plant) > 0m:
                    H.Run(new PostStockTransfer(Id(), date, Plant, Shop, [new StockTransferLine(Glue, Math.Min(step.Size, Available(Plant)))]));
                    break;
                case Kind.Ship:
                {
                    var location = step.Pick % 2 == 0 ? Shop : Plant;
                    if (Available(location) <= 0m)
                    {
                        return;
                    }

                    ShipLot(H, C1, Glue, Math.Min(step.Size, Available(location)), null, date, location);
                    break;
                }

                case Kind.Invoice when _receipts.Any(r => !r.Invoiced):
                {
                    var open = _receipts.Where(r => !r.Invoiced).ToArray();
                    var r = open[step.Pick % open.Length];
                    H.Run(MatchInvoice(V1, $"G-{++_documents}", date, r.Receipt, 1, r.Quantity, 1.00m + (step.Pick + 1) / 100m));
                    _receipts[_receipts.IndexOf(r)] = r with { Invoiced = true };
                    break;
                }

                case Kind.Charge when _receipts.Count > 0:
                {
                    var r = _receipts[step.Pick % _receipts.Count];
                    H.Run(ChargeInvoice(V4, $"F-{++_documents}", date, r.Receipt, 1, step.Size + (step.Pick / 100m)));
                    break;
                }

                case Kind.Toggle when honourStops:
                    if (H.CostingStopped)
                    {
                        H.Start();
                    }
                    else
                    {
                        H.Stop();
                    }

                    break;
                case Kind.Consume when OnHand(Plant) > 0m:
                {
                    if (_kitOrder.Length == 0)
                    {
                        _kitPlanned = 100m;
                        _kitOrder = OrderNo(H.Run(CreateOrder(GlueKit, _kitPlanned, Dec(1))));
                        H.Run(Release(_kitOrder, Dec(1)));
                    }

                    var quantity = Math.Min(Math.Min(step.Size, OnHand(Plant)), _kitPlanned - _kitConsumed);
                    if (quantity <= 0m)
                    {
                        return;
                    }

                    H.Run(Consume(_kitOrder, date, Comp(1, quantity)));
                    _kitConsumed += quantity;
                    break;
                }

                default:
                    return;
            }

            Committed[step.Kind]++;
        }
    }

    private static readonly Command[] GlueGivens =
    [
        LateCostRule(2, Nov(1)),
        Item(Glue, "Glue", "KG", Goods, CostingMethod.Average),
        Item(GlueKit, "Glue kit", "PCS", Products, CostingMethod.Fifo),
        Bom(GlueKit, V1Code, Oct(1), Line(Glue, 1m)),
        Certify(GlueKit, V1Code),
    ];

    private static GlueHistory RunGlue((int, int, int)[] steps, bool honourStops)
    {
        var history = new GlueHistory(NewHarness([.. GlueGivens, CreateV4()]), honourStops);
        foreach (var step in steps)
        {
            history.Apply(step);
        }

        history.H.Start();
        return history;
    }

    private static void GlueHolds(GlueHistory history)
    {
        var kernel = history.H.Kernel;
        EveryEntryBalances(kernel);
        EveryInboxIsCaughtUp(kernel);
        foreach (var location in new[] { Plant, Shop })
        {
            // The pool (CostState) carries what the cost worker forwarded; the stock stream keeps provisional values
            // (cost.adjust never writes stock, MF165; erratum E34), so only its quantity is compared.
            var quantity = Position(kernel, Glue, location).Quantity;
            var pool = CostStateOf(kernel, Glue, location);
            Assert.Equal(pool?.PoolValue ?? 0m, StockBalance(kernel, InventoryAccount, Glue, location));
            Assert.Equal(quantity, pool?.PoolQuantity ?? 0m);
        }

        foreach (var location in new[] { Plant, Shop })
        {
            for (var v = 1L; v <= StockVersion(kernel, Glue, location); v++)
            {
                var row = Movement(kernel, Glue, location, v)!;
                if (row.Kind == StockMovementKind.PriceDifference || row.Kind == M3PendingMembers.LandedCost)
                {
                    Assert.Equal(2, row.RuleOf());
                }
            }
        }
    }

    private static void RunGlueProperty((int, int, int)[] steps, int[] committed)
    {
        var running = RunGlue(steps, honourStops: false);
        GlueHolds(running);
        var stopping = RunGlue(steps, honourStops: true);
        GlueHolds(stopping);
        Assert.Equal(running.H.Values(), stopping.H.Values());

        var values = running.H.Values();
        running.H.Redeliver(freshWorkers: true);
        Assert.Equal(values, running.H.Values());
        ReplayAssert.RebuildsIdenticalState(running.H.Kernel);
        for (var k = 0; k < committed.Length; k++)
        {
            committed[k] += running.Committed[k];
        }
    }

    [Fact]
    public void P3_property_rule_2_average_histories_stay_consistent()
    {
        var committed = new int[Enum.GetValues<Kind>().Length];

        // Scripted: MF279's shape (receive, transfer, ship SHOP out, invoice, charge), then an issue, a consumption, a
        // second receipt and invoices around a stop of the workers.
        (int, int, int)[] scripted =
        [
            ((int)Kind.Receive, 10, 0), ((int)Kind.Transfer, 6, 0), ((int)Kind.Ship, 6, 0), ((int)Kind.Toggle, 1, 0),
            ((int)Kind.Invoice, 1, 49), ((int)Kind.Charge, 7, 3), ((int)Kind.Toggle, 1, 0), ((int)Kind.Issue, 1, 0),
            ((int)Kind.Consume, 2, 0), ((int)Kind.Receive, 5, 0), ((int)Kind.Ship, 1, 1), ((int)Kind.Invoice, 1, 10),
        ];
        RunGlueProperty(scripted, committed);
        foreach (var kind in Enum.GetValues<Kind>().Where(k => k != Kind.Toggle))
        {
            Assert.True(committed[(int)kind] > 0, $"The scripted history must commit {kind}: {string.Join(",", committed)}");
        }

        Gen.Select(Gen.Int[0, Enum.GetValues<Kind>().Length - 1], Gen.Int[1, 8], Gen.Int[0, 99]).Array[4, 16].Sample(
            steps => RunGlueProperty(steps, committed),
            iter: Iterations,
            threads: 1,
            print: steps => string.Join(" ", steps.Select(s => s.ToString())));
    }

    // --- P4: standard co-product variances add up -----------------------------------------------------------------------------

    private static void RunStandard(int mix, int hours, int[] tenths)
    {
        var h = TimberHarness(new TimberBom(GradesMethod: CostingMethod.Standard, MixTolerance: 100m, SortTolerance: 100m));
        Timber(h, throughStep: 1, new TimberRun(WithM2: true));
        var order = OrderNo(h.Run(CoOrder(GradeA, 1m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        ProductionConsumptionLine[] consumed = mix <= 10 ? [Comp(1, mix, lot: "M-1")] : [Comp(1, 10m, lot: "M-1"), Comp(1, mix - 10, lot: "M-2")];
        h.Run(Consume(order, Nov(3), consumed));
        if (hours > 0)
        {
            h.Run(Time(order, Nov(4), Op(10, hours)));
        }

        var quantities = GradeQuantities.Select((q, i) => q * tenths[i] / 10m).ToArray();
        h.Run(OutputLines(order, Nov(5), [.. quantities.Select((q, i) => OutLine(i + 1, q, $"{Grades[i]}-S")), OutLine(6, 1.0m)]));
        var variances = VarianceAccounts();
        var before = variances.Sum(a => Balance(h.Kernel, a));

        h.Run(CloseOrder(order, Nov(10)));

        var standards = Grades.Select(g => Entry(h.Kernel, g, Std2026).Elements.Total).ToArray();
        var credit = quantities.Select((q, i) => Round2(q * standards[i])).Sum() + 20.00m;
        var charged = (mix <= 10 ? 300.00m * mix : 3000.00m + 280.00m * (mix - 10)) + SortRate * hours;
        var cost = CostOf(h.Kernel, order)!;
        Assert.Equal(charged, cost.Charged);
        var total = Grades.Sum(g => LineOf(h.Kernel, order, g).Variances.Sum(v => v.Amount));
        Assert.Equal(charged - credit, total);
        Assert.Equal(0m, cost.AbnormalLoss);
        Assert.Equal(0m, WipOf(h.Kernel, order));
        Assert.Equal(total, variances.Sum(a => Balance(h.Kernel, a)) - before);
        for (var i = 0; i < Grades.Length; i++)
        {
            Assert.Equal(Round2(quantities[i] * standards[i]), StockBalance(h.Kernel, FinishedGoods, Grades[i], Plant));
        }

        EveryEntryBalances(h.Kernel);
    }

    private static string[] VarianceAccounts() =>
        [MaterialUsage, MaterialCost, LabourRate, LabourEfficiency, MachineRate, MachineEfficiency, OverheadVariance, SubcontractingVariance, CostDifference];

    [Fact]
    public void P4_property_standard_co_product_variances_add_up()
    {
        // Scripted: MF130's order exactly (no variance), more MIX and hours, less of everything.
        RunStandard(10, 5, [10, 10, 10, 10, 10]);
        RunStandard(13, 9, [11, 9, 10, 12, 8]);
        RunStandard(6, 0, [5, 6, 7, 8, 9]);

        Gen.Select(Gen.Int[1, 20], Gen.Int[0, 10], Gen.Int[5, 15].Array[5]).Sample(
            x => RunStandard(x.Item1, x.Item2, x.Item3),
            iter: Iterations,
            threads: 1,
            print: x => $"mix {x.Item1}, hours {x.Item2}, [{string.Join(",", x.Item3)}]");
    }
}
