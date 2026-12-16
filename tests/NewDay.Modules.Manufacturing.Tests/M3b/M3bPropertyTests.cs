using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.CycData;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// The M3b invariant "Cycle settlements are exact" (CLAUDE.md "Invariants", spec "Invariants (property-tested)") over
/// generated histories:
/// P1 rings of 1–4 average members through 0–3 recovery stages with returned outputs and by-products, items named in a
///   random order, BOMs certified in a random order, the workers stopped or running: the settled unit costs equal an
///   independent exact solve of the spec's system (so the solution does not depend on member order or naming), every
///   line's cents follow the rounding order, each stream closes at round(c × Q) with its rest within max(1, n) cents, every
///   cycle order's WIP is 0, every cent of cost is accounted for, simulate equals commit, a rerun is up to date and replay
///   rebuilds identical state; with by-product credits larger than the cost, the refusal is <c>cost.cycle-negative-cost</c>
///   and the fallback never refuses, floors nothing here and settles at the fixed values' exact solution;
/// P2 settling the periods of a cycle in order, or settling an earlier one again (after a late cost) and then the later
///   one, gives the same values as one pass, and a later period waits for the earlier one;
/// P3 the cycles of graphs made of co-product BOMs with returned outputs do not depend on the certification order and
///   equal Tarjan's components of the edges (input → co-product, returned component → returned output; by-products none).
/// Each property runs scripted cases first that reach every case it names, so coverage does not depend on the seed.
/// </summary>
public sealed class M3bPropertyTests
{
    private const int Iterations = 5;

    private static readonly string[] Pool = ["RA", "RB", "RC", "RD"];

    private const string Product = "RP";

    private const string ByProduct = "RW";

    // --- P1: rings ---------------------------------------------------------------------------------------------------------

    /// <summary>A generated ring.</summary>
    /// <param name="N">Members, 1–4 (1: a member returned from itself).</param>
    /// <param name="Names">Pool indexes for positions 0–3 (a permutation).</param>
    /// <param name="B1">The first product order's batches (1–3).</param>
    /// <param name="B2">The second product order's batches wished (0–3, capped by stock).</param>
    /// <param name="Extra">Litres received beyond the first order's need (0–30).</param>
    /// <param name="PriceCents">The receipt's unit cost in cents (50–300).</param>
    /// <param name="ByProductCents">The last stage's by-product value per unit in cents: 0 none, else 10, 100 or 2000.</param>
    /// <param name="Ship">Products sold from the first order (0–B1).</param>
    /// <param name="CertReverse">Certify the BOMs in reverse order.</param>
    /// <param name="StopWorkers">Both workers stopped during the history.</param>
    private sealed record RingCase(int N, int[] Names, int B1, int B2, int Extra, int PriceCents, int ByProductCents, int Ship, bool CertReverse, bool StopWorkers)
    {
        public override string ToString() => $"n{N} [{string.Join(",", Names)}] b{B1}/{B2} e{Extra} p{PriceCents} f{ByProductCents} s{Ship} r{CertReverse} w{StopWorkers}";
    }

    private static readonly int[][] Permutations =
        [.. new[] { 0, 1, 2, 3 }.SelectMany(a => new[] { 0, 1, 2, 3 }.Where(b => b != a).SelectMany(b => new[] { 0, 1, 2, 3 }.Where(c => c != a && c != b).Select(c => new[] { a, b, c, 6 - a - b - c })))];

    private static readonly int[] ByProductValues = [0, 10, 100, 2000];

    private static readonly Gen<RingCase> RingCases =
        Gen.Select(Gen.Select(Gen.Int[1, 4], Gen.Int[0, 23], Gen.Int[1, 3], Gen.Int[0, 3], Gen.Int[0, 30]), Gen.Select(Gen.Int[50, 300], Gen.Int[0, 3], Gen.Int[0, 3], Gen.Bool, Gen.Bool))
            .Select(x => new RingCase(
                x.Item1.Item1,
                Permutations[x.Item1.Item2],
                x.Item1.Item3,
                x.Item1.Item4,
                x.Item1.Item5,
                x.Item2.Item1,
                x.Item1.Item1 >= 2 ? ByProductValues[x.Item2.Item2] : 0,
                Math.Min(x.Item2.Item3, x.Item1.Item3),
                x.Item2.Item4,
                x.Item2.Item5));

    /// <summary>The ring's BOM groups (save, certify, routing, certify routing), in position order.</summary>
    private static List<Command[]> RingBoms(RingCase c, string[] names)
    {
        var returned = c.N >= 2 ? names[1] : names[0];
        var groups = new List<Command[]>
        {
            new Command[]
            {
                CoBom(Product, V1Code, Oct(1), [Line(names[0], 10m)], [new BomOutput(Product, 1m), ReturnedOutput(returned, 8m, names[0], 2.00m)], new BomAllocation(AllocationMethod.Physical)),
                Certify(Product, V1Code),
                Routing(Product, V1Code, Oct(1), 1m, new RoutingOperation(10, Coat, "Coating", RunHours: 0.5m)),
                CertifyRouting(Product, V1Code),
            },
        };
        for (var j = 1; j < c.N; j++)
        {
            var target = names[(j + 1) % c.N];
            var last = j == c.N - 1;
            Command bom = last && c.ByProductCents > 0
                ? CoBom(target, V1Code, Oct(1), [Line(names[j], 1m)], [new BomOutput(target, 1m).WithProvisionalUnitCost(2.00m), new BomOutput(ByProduct, 1m, BomOutputRole.ByProduct, FixedValue: c.ByProductCents / 100m)], new BomAllocation(AllocationMethod.Physical))
                : Bom(target, V1Code, Oct(1), Line(names[j], 1m)).WithProvisionalUnitCost(2.00m);
            groups.Add([bom, Certify(target, V1Code), Routing(target, V1Code, Oct(1), 1m, new RoutingOperation(10, Rec, "Recovery", RunHours: 0.0125m)), CertifyRouting(target, V1Code)]);
        }

        if (c.CertReverse)
        {
            groups.Reverse();
        }

        return groups;
    }

    /// <summary>The documents of a ring history.</summary>
    private sealed record RingDocs(string P1, string? P2, string[] Stages, int B2);

    private static RingDocs RunRing(ManufacturingHarness h, RingCase c, string[] names)
    {
        var q = c.B1;
        var receipt = 10 * q + c.Extra;
        var b2 = Math.Min(c.B2, (c.Extra + 8 * q) / 10);
        if (c.StopWorkers)
        {
            h.Stop();
        }

        h.Run(StockIn(Dec(1), Plant, RLine(names[0], receipt, c.PriceCents / 100m)));
        var p1 = OrderNo(h.Run(CoOrder(Product, q, Dec(2))));
        h.Run(Release(p1, Dec(2)));
        h.Run(Consume(p1, Dec(2), Comp(1, 10m * q)));
        h.Run(Time(p1, Dec(2), Op(10, 0.5m * q)));
        h.Run(OutputLines(p1, Dec(3), OutLine(1, q), OutLine(2, 8m * q)));
        var stages = new string[c.N];
        for (var j = 1; j < c.N; j++)
        {
            var target = names[(j + 1) % c.N];
            var coProduct = j == c.N - 1 && c.ByProductCents > 0;
            var date = Dec(3 + j);
            var order = OrderNo(h.Run(coProduct ? CoOrder(target, 8m * q, date) : CreateOrder(target, 8m * q, date)));
            h.Run(Release(order, date));
            h.Run(Consume(order, date, Comp(1, 8m * q)));
            h.Run(Time(order, date, Op(10, 0.1m * q)));
            h.Run(coProduct ? OutputLines(order, date, OutLine(1, 8m * q), OutLine(2, 8m * q)) : Output(order, date, 8m * q));
            stages[j] = order;
        }

        string? p2 = null;
        if (b2 > 0)
        {
            p2 = OrderNo(h.Run(CoOrder(Product, b2, Dec(10))));
            h.Run(Release(p2, Dec(10)));
            h.Run(Consume(p2, Dec(10), Comp(1, 10m * b2)));
            h.Run(Time(p2, Dec(10), Op(10, 0.5m * b2)));
            h.Run(OutputLines(p2, Dec(11), OutLine(1, b2), OutLine(2, 8m * b2)));
        }

        if (c.Ship > 0)
        {
            Sell(h, Product, c.Ship, Dec(15));
        }

        if (c.StopWorkers)
        {
            h.Start();
        }

        return new RingDocs(p1, p2, stages, b2);
    }

    /// <summary>
    /// The spec's system for the ring, written independently: per position i, Q_i c_i = K_i + terms. With
    /// <paramref name="fixedValues"/> every cycle output is at 2.00 (the fallback), which removes the production terms.
    /// </summary>
    private static (Q[,] M, Q[] K, decimal[] Quantity) RingSystem(RingCase c, int b2, bool fixedValues)
    {
        var n = c.N;
        var q = c.B1;
        var m = new Q[n, n];
        var k = new Q[n];
        for (var i = 0; i < n; i++)
        {
            k[i] = Q.Zero;
            for (var j = 0; j < n; j++)
            {
                m[i, j] = Q.Zero;
            }
        }

        var receipt = 10 * q + c.Extra;
        var hours = Q.Of(3m * q);
        var byProduct = Q.Of(Round2(8m * q * c.ByProductCents / 100m));
        var two = Q.Of(2.00m);
        var quantity = new decimal[n];
        k[0] = Q.Of(receipt * (c.PriceCents / 100m));
        if (n == 1)
        {
            quantity[0] = receipt + 8 * q + 8 * b2;
            m[0, 0] = Q.Of(quantity[0]);
            if (fixedValues)
            {
                k[0] = k[0] + Q.Of(8m * q) * two + Q.Of(8m * b2) * two;
            }
            else
            {
                m[0, 0] = m[0, 0] - Q.Of(8m * q + 8m * b2);
            }

            return (m, k, quantity);
        }

        quantity[0] = receipt + 8 * q;
        m[0, 0] = Q.Of(quantity[0]);
        quantity[1] = 8 * q + 8 * b2;
        m[1, 1] = Q.Of(quantity[1]);
        for (var i = 2; i < n; i++)
        {
            quantity[i] = 8 * q;
            m[i, i] = Q.Of(quantity[i]);
        }

        if (fixedValues)
        {
            k[0] = k[0] + Q.Of(8m * q) * two;
            k[1] = Q.Of(quantity[1]) * two;
            for (var i = 2; i < n; i++)
            {
                k[i] = Q.Of(8m * q) * two;
            }

            return (m, k, quantity);
        }

        m[0, n - 1] = m[0, n - 1] - Q.Of(8m * q);
        k[0] = k[0] + hours - byProduct;
        m[1, 0] = m[1, 0] - Q.Of(quantity[1]);
        for (var i = 2; i < n; i++)
        {
            m[i, i - 1] = m[i, i - 1] - Q.Of(8m * q);
            k[i] = hours;
        }

        return (m, k, quantity);
    }

    private static void RunRingCase(RingCase c, int[] covered)
    {
        var names = c.Names.Select(i => Pool[i]).ToArray();
        var members = names.Take(c.N).Order(StringComparer.Ordinal).ToArray();
        var key = members[0];
        Command[] givens =
        [
            new CreateWorkCenter(Id(), Coat, "Coating", Rates: [Rate(Oct(1), 30.00m)]),
            new CreateWorkCenter(Id(), Rec, "Recovery", Rates: [Rate(Oct(1), 30.00m)]),
            .. names.Take(c.N).Select(i => Item(i, "Ring " + i, "L", Goods, CostingMethod.Average)),
            Item(Product, "Product", "PCS", Products, CostingMethod.Fifo),
            Item(ByProduct, "By-product", "L", Goods, CostingMethod.Fifo),
            .. RingBoms(c, names).SelectMany(g => g),
        ];
        var h = EmptyHarness(givens);
        var k = h.Kernel;

        // The graph: one cycle keyed by the lowest member, whatever the naming and certification order.
        foreach (var member in members)
        {
            Assert.Equal(Json(new ProductionCycle(key, members, Oct(1))), Json(GraphRow(k, member)!.Cycle));
        }

        Assert.Null(GraphRow(k, Product)!.Cycle);
        var docs = RunRing(h, c, names);
        var q = c.B1;
        var b2 = docs.B2;
        var hoursCost = 15m * (q + b2) + 3m * q * (c.N - 1);
        var received = c.PriceCents / 100m * (10 * q + c.Extra);
        var inflow = received + hoursCost;
        Assert.Equal(-hoursCost, Balance(k, AppliedLabour));

        var (m, kk, quantity) = RingSystem(c, b2, fixedValues: false);
        var solved = Q.Solve(m, kk);
        Assert.NotNull(solved);
        var negative = solved.Any(x => x.Sign < 0);
        Q[] expected;
        if (negative)
        {
            var error = Refused(h, key, Dec26, "cost.cycle-negative-cost");
            var item = Arg(error, "item");
            var index = Array.IndexOf(names, item);
            Assert.True(index >= 0 && index < c.N && solved[index].Sign < 0, $"{item} is not a stream with a negative unit cost: {c}");
            Assert.Equal(solved[index].Round(6), Num(Arg(error, "unitCost")));
            var (fm, fk, _) = RingSystem(c, b2, fixedValues: true);
            expected = Q.Solve(fm, fk)!;
            SettleSimulated(h, key, Dec26, useFixedValues: true);
            var cycle = CycleOf(k, key, Dec26)!;
            Assert.Equal((CycleBasis.Fixed, (CycleFixedReason?)CycleFixedReason.Negative), (cycle.Basis, cycle.FixedReason));
            covered[4]++;
        }
        else
        {
            expected = solved;
            SettleSimulated(h, key, Dec26);
            Assert.Equal(CycleBasis.Solved, CycleOf(k, key, Dec26)!.Basis);
            AssertRingCents(k, c, names, docs, expected, quantity);
            covered[5]++;
        }

        // Per member stream: c_s exact, closing round(c × Q_close) on the ledger and on the row, no negative unit cost.
        for (var i = 0; i < c.N; i++)
        {
            var row = CycleStreamOf(k, names[i], Plant, Dec26);
            Assert.True(row is not null, $"{names[i]} has no cost-cycle-stream row: {c}");
            Assert.Equal(expected[i].ToString(), row.UnitCostFraction);
            Assert.Equal(expected[i].Round(6), row.UnitCost);
            Assert.True(row.UnitCost >= 0m, $"{names[i]} settled negative: {c}");
            Assert.Equal(quantity[i], row.Quantity);
            var closing = Position(k, names[i], Plant).Quantity;
            Assert.Equal((expected[i] * Q.Of(closing)).Round(), row.ClosingValue);
            Assert.Equal(row.ClosingValue, Inv(k, names[i]));
            Assert.Equal(row.ClosingValue, CostStateOf(k, names[i], Plant)!.PoolValue);
        }

        // Every cycle order's WIP is 0; every cent of cost is accounted for.
        foreach (var order in new[] { docs.P1, docs.P2 }.Concat(docs.Stages).OfType<string>())
        {
            Assert.Equal(0.00m, WipOf(k, order));
        }

        var members1500 = names.Take(c.N).Sum(i => Inv(k, i));
        Assert.Equal(
            inflow,
            members1500 + StockBalance(k, FinishedGoods, Product, Plant) + StockBalance(k, InventoryAccount, ByProduct, Plant) + Balance(k, Cogs)
                + (Balance(k, Adjustment) + received) + Balance(k, CostDifference) + Balance(k, Wip)); // without StockIn's own 4000 offset
        InventoryEqualsTheLayers(k, Product, Plant, FinishedGoods);
        EveryEntryBalances(k);

        // A rerun is up to date; replay rebuilds identical state.
        Refused(h, key, Dec26, "cost.cycle-up-to-date");
        ReplayAssert.RebuildsIdenticalState(k);
        covered[c.N - 1]++;
        if (c.CertReverse || c.StopWorkers)
        {
            covered[6]++;
        }
    }

    /// <summary>The rounding order of the spec, computed from the exact solution: outbound lines cumulative per stream, then orders.</summary>
    private static void AssertRingCents(InMemoryKernel k, RingCase c, string[] names, RingDocs docs, Q[] cost, decimal[] quantity)
    {
        var q = c.B1;
        var b2 = docs.B2;
        var returned = c.N >= 2 ? names[1] : names[0];
        var cons1 = (cost[0] * Q.Of(10m * q)).Round();
        var cons2 = b2 > 0 ? (cost[0] * Q.Of(10m * q + 10m * b2)).Round() - cons1 : 0m;
        var ret1 = (Q.Of(cons1) * Q.Of(8m * q) / Q.Of(10m * q)).Round();
        var ret2 = b2 > 0 ? (Q.Of(cons2) * Q.Of(8m * b2) / Q.Of(10m * b2)).Round() : 0m;
        Assert.Equal(cons1, ConsumedValue(k, docs.P1, names[0]));
        Assert.Equal(ret1, OutputValue(k, docs.P1, returned));
        Assert.Equal(cons1 + 15m * q - ret1, OutputValue(k, docs.P1, Product));
        if (docs.P2 is { } p2)
        {
            Assert.Equal(cons2, ConsumedValue(k, p2, names[0]));
            Assert.Equal(ret2, OutputValue(k, p2, returned));
            Assert.Equal(cons2 + 15m * b2 - ret2, OutputValue(k, p2, Product));
        }

        var stageOut = new decimal[c.N];
        var stageCons = new decimal[c.N];
        for (var j = 1; j < c.N; j++)
        {
            var target = names[(j + 1) % c.N];
            stageCons[j] = (cost[j] * Q.Of(8m * q)).Round();
            var byProduct = j == c.N - 1 ? Round2(8m * q * c.ByProductCents / 100m) : 0m;
            stageOut[j] = stageCons[j] + 3m * q - byProduct;
            Assert.Equal(stageCons[j], ConsumedValue(k, docs.Stages[j], names[j]));
            Assert.Equal(stageOut[j], OutputValue(k, docs.Stages[j], target));
        }

        // Rests: start + inbound − outbound − closing, within max(1, n) cents for n inbound lines.
        var receipt = Round2((10 * q + c.Extra) * (c.PriceCents / 100m));
        for (var i = 0; i < c.N; i++)
        {
            decimal inbound;
            int lines;
            decimal outbound;
            if (i == 0)
            {
                inbound = receipt + (c.N >= 2 ? stageOut[c.N - 1] : ret1 + ret2);
                lines = 1 + (c.N >= 2 ? 1 : (b2 > 0 ? 2 : 1));
                outbound = cons1 + cons2;
            }
            else if (i == 1)
            {
                inbound = ret1 + ret2;
                lines = b2 > 0 ? 2 : 1;
                outbound = stageCons[1];
            }
            else
            {
                inbound = stageOut[i - 1];
                lines = 1;
                outbound = stageCons[i];
            }

            var closing = (cost[i] * Q.Of(Position(k, names[i], Plant).Quantity)).Round();
            var rest = inbound - outbound - closing;
            var row = CycleStreamOf(k, names[i], Plant, Dec26)!;
            Assert.Equal(rest, row.Rest);
            Assert.True(Math.Abs(rest) <= Math.Max(1, lines) * 0.01m, $"{names[i]} rest {rest} for {lines} inbound lines");
            Assert.Equal(quantity[i], row.Quantity);
        }
    }

    [Fact]
    public void P1_property_cycle_settlements_are_exact_balanced_idempotent_and_independent_of_member_order()
    {
        // covered: 0–3 rings of 1–4 members, 4 negative then fallback, 5 solved, 6 reversed certification or stopped workers.
        var covered = new int[7];
        RingCase[] scripted =
        [
            new(1, [0, 1, 2, 3], 2, 1, 5, 200, 0, 1, false, false),
            new(2, [1, 0, 2, 3], 1, 0, 30, 150, 10, 0, true, false),
            new(3, [3, 2, 1, 0], 3, 2, 0, 233, 100, 2, false, true),
            new(4, [2, 3, 0, 1], 1, 1, 7, 77, 0, 1, true, true),
            new(2, [0, 1, 2, 3], 1, 1, 0, 100, 2000, 0, false, false),
        ];
        foreach (var c in scripted)
        {
            RunRingCase(c, covered);
        }

        Assert.All(covered, n => Assert.True(n > 0, $"The scripted cases must reach every case: {string.Join(",", covered)}"));

        RingCases.Sample(c => RunRingCase(c, covered), iter: Iterations, threads: 1, print: c => c.ToString());
    }

    // --- P2: periods in order ------------------------------------------------------------------------------------------------

    /// <summary>A generated two-period history on G-CYC.</summary>
    /// <param name="Late">0: a charge on GR-50 dated 20 Dec; 1: a COAT hour on MO-52 dated 20 Dec; 2: a reversal of MO-51's time.</param>
    /// <param name="Amount">The charge in euros (1–50).</param>
    /// <param name="January">Litres received on 5 Jan (10–100), all consumed by a January COATING order in whole batches.</param>
    private sealed record PeriodCase(int Late, int Amount, int January)
    {
        public override string ToString() => $"late{Late} a{Amount} jan{January}";
    }

    private static readonly Gen<PeriodCase> PeriodCases =
        Gen.Select(Gen.Int[0, 2], Gen.Int[1, 50], Gen.Int[1, 10]).Select(x => new PeriodCase(x.Item1, x.Item2, x.Item3 * 10));

    private static void Late(ManufacturingHarness h, CycDocs docs, PeriodCase c)
    {
        switch (c.Late)
        {
            case 0:
                h.Run(ChargeInvoice(V4, "V4-" + Guid.NewGuid().ToString("N")[..8], Dec(20), docs.Gr50, 1, c.Amount));
                break;
            case 1:
                h.Run(Time(docs.Mo52, Dec(20), Op(10, 1m)));
                break;
            default:
                h.Run(ReversePosting(docs.Time51, Dec(20)));
                break;
        }
    }

    private static string January(ManufacturingHarness h, PeriodCase c)
    {
        var po = No(h.Run(Po(V1, Jan(5), Plant, PoLine(Solvent, c.January, 2.00m))), "PO");
        h.Run(IssuePo(po));
        h.Run(Receive(po, Jan(5), RcLine(1, c.January, "S-3")));
        var batches = c.January / 10m;
        var order = OrderNo(h.Run(CoOrder(Coating, batches, Jan(5))));
        h.Run(Release(order, Jan(5)));
        h.Run(Consume(order, Jan(6), Comp(1, c.January, lot: "S-3")));
        h.Run(Time(order, Jan(6), Op(10, 0.5m * batches)));
        h.Run(OutputLines(order, Jan(7), OutLine(1, batches), OutLine(2, 8m * batches, "SP-3")));
        return order;
    }

    private static void RunPeriodCase(PeriodCase c, int[] covered)
    {
        // One pass: the late cost before any settlement.
        var once = CycHarness(new CycGivens(CoatTolerance: 50m));
        var onceDocs = Cyc(once);
        Late(once, onceDocs, c);
        January(once, c);
        once.Run(Settle(Solvent, Dec26));
        once.Run(Settle(Solvent, Jan27));

        // In order, then December again after the late cost, then January again.
        var h = CycHarness(new CycGivens(CoatTolerance: 50m));
        var docs = Cyc(h);
        January(h, c);
        h.Run(Settle(Solvent, Dec26));
        h.Run(Settle(Solvent, Jan27));
        Late(h, docs, c);

        var error = Refused(h, Solvent, Jan27, "cost.cycle-previous-unsettled");
        Assert.Equal(Dec26, Arg(error, "period"));
        h.Run(Settle(Solvent, Dec26));
        h.Run(Settle(Solvent, Jan27));

        Assert.Equal(once.Values(), h.Values());

        // The stream rows without C3's scan marks, which differ by construction between the two orders (#788); every
        // other field equal.
        static CostCycleStreamState? WithoutMarks(CostCycleStreamState? row) =>
            row is null ? null : row with { ScanVersion = null, LaterVersions = null, ScanNotice = null, LaterNotices = null };
        foreach (var period in new[] { Dec26, Jan27 })
        {
            foreach (var item in new[] { Solvent, Spent })
            {
                Assert.Equal(Json(WithoutMarks(CycleStreamOf(once.Kernel, item, Plant, period))), Json(WithoutMarks(CycleStreamOf(h.Kernel, item, Plant, period))));
            }
        }

        Refused(h, Solvent, Dec26, "cost.cycle-up-to-date");
        Refused(h, Solvent, Jan27, "cost.cycle-up-to-date");
        EveryEntryBalances(h.Kernel);
        covered[c.Late]++;
    }

    [Fact]
    public void P2_property_settling_periods_in_order_or_again_after_a_late_cost_equals_one_pass()
    {
        var covered = new int[3];
        foreach (var c in new PeriodCase[] { new(0, 18, 100), new(1, 1, 30), new(2, 1, 50) })
        {
            RunPeriodCase(c, covered);
        }

        Assert.All(covered, n => Assert.True(n > 0, $"The scripted cases must reach every case: {string.Join(",", covered)}"));
        PeriodCases.Sample(c => RunPeriodCase(c, covered), iter: 3, threads: 1, print: c => c.ToString());
    }

    // --- P3: graphs with returned outputs -----------------------------------------------------------------------------------

    private static readonly string[] GraphItems = ["H1", "H2", "H3", "H4", "H5"];

    /// <summary>A co-product BOM of item <c>Item</c> with inputs and an optional returned output (of its first input) as item <c>Returned</c>.</summary>
    private sealed record GraphBom(int Item, int[] Inputs, int? Returned);

    private static readonly Gen<GraphBom[]> GraphCases =
        Gen.Select(Gen.Int[0, 4], Gen.Int[0, 4].Array[1, 2], Gen.Int[-1, 4])
            .Select(x => new GraphBom(x.Item1, [.. x.Item2.Distinct().Where(i => i != x.Item1).DefaultIfEmpty((x.Item1 + 1) % 5)], x.Item3 < 0 || x.Item3 == x.Item1 ? null : x.Item3))
            .Array[1, 6]
            .Select(boms => boms.GroupBy(b => b.Item).Select(g => g.First()).ToArray());

    private static Dictionary<string, string> GraphOf(GraphBom[] boms, bool reverse)
    {
        Command[] items = [.. GraphItems.Select(i => Item(i, "Graph " + i, "L", Goods, CostingMethod.Average))];
        var groups = boms.Select(b =>
        {
            var item = GraphItems[b.Item];
            BomOutput[] outputs = b.Returned is { } r
                ? [new BomOutput(item, 1m), new BomOutput(GraphItems[r], 1m, BomOutputRole.Returned, ReturnsComponent: GraphItems[b.Inputs[0]])]
                : [new BomOutput(item, 1m)];
            return new Command[]
            {
                CoBom(item, V1Code, Oct(1), [.. b.Inputs.Select(i => Line(GraphItems[i], 1m))], outputs, new BomAllocation(AllocationMethod.Physical)),
                Certify(item, V1Code),
            };
        }).ToList();
        if (reverse)
        {
            groups.Reverse();
        }

        var kernel = KernelWith(Books(), [.. items, .. groups.SelectMany(g => g)]);
        return GraphItems.ToDictionary(i => i, i => Json(GraphRow(kernel, i)?.Cycle), StringComparer.Ordinal);
    }

    /// <summary>Tarjan over the edges input → co-product and returned component → returned output.</summary>
    private static Dictionary<string, string> GraphOracle(GraphBom[] boms)
    {
        var edges = new HashSet<(int From, int To)>();
        foreach (var b in boms)
        {
            foreach (var input in b.Inputs)
            {
                edges.Add((input, b.Item));
            }

            if (b.Returned is { } r)
            {
                edges.Add((b.Inputs[0], r));
            }
        }

        var n = GraphItems.Length;
        var index = Enumerable.Repeat(-1, n).ToArray();
        var low = new int[n];
        var onStack = new bool[n];
        var stack = new Stack<int>();
        var counter = 0;
        var result = GraphItems.ToDictionary(i => i, _ => Json(null), StringComparer.Ordinal);

        void Visit(int v)
        {
            index[v] = low[v] = counter++;
            stack.Push(v);
            onStack[v] = true;
            foreach (var w in edges.Where(e => e.From == v).Select(e => e.To).Order())
            {
                if (index[w] < 0)
                {
                    Visit(w);
                    low[v] = Math.Min(low[v], low[w]);
                }
                else if (onStack[w])
                {
                    low[v] = Math.Min(low[v], index[w]);
                }
            }

            if (low[v] != index[v])
            {
                return;
            }

            var component = new List<int>();
            int x;
            do
            {
                x = stack.Pop();
                onStack[x] = false;
                component.Add(x);
            }
            while (x != v);

            if (component.Count > 1 || edges.Contains((v, v)))
            {
                var members = component.Select(i => GraphItems[i]).Order(StringComparer.Ordinal).ToArray();
                foreach (var member in members)
                {
                    result[member] = Json(new ProductionCycle(members[0], members, Oct(1)));
                }
            }
        }

        for (var v = 0; v < n; v++)
        {
            if (index[v] < 0)
            {
                Visit(v);
            }
        }

        return result;
    }

    [Fact]
    public void P3_property_cycles_with_returned_outputs_are_Tarjans_components_whatever_the_certification_order()
    {
        // Scripted: a self-loop through a returned output (H1 in, H1 returned by BOM H2), a two-item loop closed by a
        // returned edge, and a by-product-free chain with no cycle.
        GraphBom[][] scripted =
        [
            [new GraphBom(1, [0], 0)],
            [new GraphBom(1, [0], 2), new GraphBom(0, [2], null)],
            [new GraphBom(1, [0], null), new GraphBom(2, [1], null)],
        ];
        var cycles = 0;
        foreach (var boms in scripted)
        {
            var oracle = GraphOracle(boms);
            Assert.Equal(oracle, GraphOf(boms, reverse: false));
            Assert.Equal(oracle, GraphOf(boms, reverse: true));
            cycles += oracle.Values.Count(v => v != Json(null));
        }

        Assert.True(cycles >= 3, "The scripted graphs must contain a self-loop and a two-item cycle.");
        GraphCases.Sample(
            boms =>
            {
                var oracle = GraphOracle(boms);
                Assert.Equal(oracle, GraphOf(boms, reverse: false));
                Assert.Equal(oracle, GraphOf(boms, reverse: true));
            },
            iter: 20,
            threads: 1,
            print: boms => string.Join("; ", boms.Select(b => $"{b.Item}<-[{string.Join(",", b.Inputs)}]{(b.Returned is { } r ? "+r" + r : "")}")));
    }
}
