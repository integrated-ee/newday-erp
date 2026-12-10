using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// The settlement of standard co-product orders (re-review of PR #520; errata E53–E55): the per-item variance lines and
/// the WIP line of one settlement agree, a reversed co-product's settled variance is taken back on its own group's
/// accounts, a co-product first posted in a later month itemizes on its group's accounts, and cents that move between
/// co-products while the per-type totals stay still are posted too. GRADE-B is in GOODS, whose manufacturing setup has
/// its own variance accounts (415x against PRODUCTS' 405x).
/// </summary>
public sealed class CoProductSettlementTests
{
    private static readonly (VarianceType Type, string Products, string Goods)[] Accounts =
    [
        (VarianceType.MaterialUsage, MaterialUsage, "4151"),
        (VarianceType.MaterialCost, MaterialCost, "4152"),
        (VarianceType.LabourRate, LabourRate, "4153"),
        (VarianceType.LabourEfficiency, LabourEfficiency, "4154"),
        (VarianceType.MachineRate, MachineRate, "4155"),
        (VarianceType.MachineEfficiency, MachineEfficiency, "4156"),
        (VarianceType.Overhead, OverheadVariance, "4157"),
        (VarianceType.Subcontracting, SubcontractingVariance, "4158"),
    ];

    private const string GoodsCostDifference = "4159";

    /// <summary>The GOODS accounts 4151–4159 and GOODS' manufacturing setup on them.</summary>
    private static Command[] GoodsSetup() =>
    [
        .. Accounts.Select(a => (Command)Account(a.Goods, "Hälve (kaubad) " + a.Goods)),
        Account(GoodsCostDifference, "Kuluvahe (kaubad)"),
        new SetManufacturingPostingSetup(Id(), Goods, Wip, "4151", "4152", "4153", "4154", "4155", "4156", "4157", "4158", GoodsCostDifference, AbnormalLoss),
    ];

    private static ManufacturingHarness Harness(params Command[] more) =>
        TimberHarness(new TimberBom(GradesMethod: CostingMethod.Standard, MixTolerance: 100m, SortTolerance: 100m, GradeBGroup: Goods), [.. GoodsSetup(), .. more]);

    private static bool IsGoods(string item) => item == GradeB;

    /// <summary>Each item's variance per type over its output lines that are not reversed.</summary>
    private static Dictionary<(string Item, VarianceType Type), decimal> VariancesOf(InMemoryKernel kernel, string order) =>
        CostOf(kernel, order)!.Outputs.Where(o => !o.Reversed)
            .SelectMany(o => o.Variances.Select(v => (o.ItemNo, v.Type, v.Amount)))
            .GroupBy(x => (x.ItemNo, x.Type))
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));

    private static decimal Get(Dictionary<(string Item, VarianceType Type), decimal> map, string item, VarianceType type) =>
        map.TryGetValue((item, type), out var v) ? v : 0m;

    /// <summary>
    /// What every co-product settlement must satisfy: its entry balances; per type, the item deltas add up to what it
    /// posted; each item's delta is on its own group's account for that type; WIP takes the opposite of the total; and
    /// each item's delta is that item's change since <paramref name="settled"/>. Returns the settlement event (or null
    /// when the settlement posted nothing).
    /// </summary>
    private static ProductionVariancesSettled? CheckSettlement(
        ManufacturingHarness h, string order, ExecutionResult result, Dictionary<(string Item, VarianceType Type), decimal> settled, Dictionary<(string Item, VarianceType Type), decimal> now)
    {
        foreach (var entry in result.JournalEntries)
        {
            Assert.Equal(0m, entry.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount));
        }

        var lines = result.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null).ToArray();
        var expected = now.Keys.Union(settled.Keys).Distinct()
            .Select(k => (k.Item, k.Type, Delta: Get(now, k.Item, k.Type) - Get(settled, k.Item, k.Type)))
            .Where(x => x.Delta != 0m)
            .ToArray();
        var settledEvent = Emitted<ProductionVariancesSettled>(result).SingleOrDefault();
        if (settledEvent is null)
        {
            Assert.Empty(expected);
            Assert.Empty(lines);
            return null;
        }

        var deltas = settledEvent.ItemDeltas;
        Assert.NotNull(deltas);
        foreach (var (type, products, goods) in Accounts)
        {
            var itemSum = deltas.Where(d => d.Type == type).Sum(d => d.Amount);
            Assert.Equal(settledEvent.Posted.Where(p => p.Type == type).Sum(p => p.Amount), itemSum);
            Assert.Equal(deltas.Where(d => d.Type == type && IsGoods(d.ItemNo)).Sum(d => d.Amount), lines.Where(l => l.Account == goods).Sum(l => l.Amount.Amount));
            Assert.Equal(deltas.Where(d => d.Type == type && !IsGoods(d.ItemNo)).Sum(d => d.Amount), lines.Where(l => l.Account == products).Sum(l => l.Amount.Amount));
        }

        Assert.Equal(-deltas.Sum(d => d.Amount), lines.Where(l => l.Account == Wip && l.CostObject == ProductionRef(order)).Sum(l => l.Amount.Amount));
        Assert.Equal(
            expected.OrderBy(x => x.Item, StringComparer.Ordinal).ThenBy(x => x.Type).Select(x => (x.Item, x.Type, x.Delta)).ToArray(),
            deltas.GroupBy(d => (d.ItemNo, d.Type)).Select(g => (Item: g.Key.ItemNo, Type: g.Key.Type, Delta: g.Sum(d => d.Amount))).Where(x => x.Delta != 0m)
                .OrderBy(x => x.Item, StringComparer.Ordinal).ThenBy(x => x.Type).ToArray());
        return settledEvent;
    }

    /// <summary>
    /// Settles <paramref name="period"/> (simulate equals commit) and checks it against the per-item change since the
    /// last settlement. A run with nothing to post may be refused as <c>production.cost-up-to-date</c>, but only then.
    /// </summary>
    private static ProductionVariancesSettled? Settle(ManufacturingHarness h, string order, DateOnly period, ref Dictionary<(string Item, VarianceType Type), decimal> settled)
    {
        var now = VariancesOf(h.Kernel, order);
        var command = SettleVariances(order, period);
        var simulated = h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
        if (!simulated.Succeeded && simulated.Errors.Count == 1 && simulated.Errors[0].Code == "production.cost-up-to-date")
        {
            var last = settled;
            Assert.All(now.Keys.Union(last.Keys), k => Assert.Equal(Get(last, k.Item, k.Type), Get(now, k.Item, k.Type)));
            return null;
        }

        var result = h.RunSimulated(command);
        var e = CheckSettlement(h, order, result, settled, now);
        settled = now;
        return e;
    }

    private static string StartTimberOrder(ManufacturingHarness h, decimal sortHours = 6m)
    {
        Timber(h, throughStep: 1);
        var order = OrderNo(h.Run(CoOrder(GradeA, 1m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        h.Run(Consume(order, Nov(3), Comp(1, 10m, lot: "M-1")));
        h.Run(Time(order, Nov(4), Op(10, sortHours)));
        return order;
    }

    private static decimal ItemTotal(ProductionVariancesSettled e, string item) => e.ItemDeltas!.Where(d => d.ItemNo == item).Sum(d => d.Amount);

    [Fact]
    public void Reversing_one_grade_in_a_later_month_takes_its_settled_variance_back_on_its_own_groups_accounts()
    {
        // Erratum E53, five co-products: B output on its own posting, the rest on another; November settled; every
        // output line of B reversed on 2 Dec; December's settlement balances, takes B's variance back on 415x, and the
        // other grades post only their own changes.
        var h = Harness();
        var order = StartTimberOrder(h);
        var b = PostingNo(h.Run(OutputLines(order, Nov(5), OutLine(2, 3.0m, "B-1"))));
        h.Run(OutputLines(order, Nov(5), OutLine(1, 2.0m, "A-1"), OutLine(3, 4.0m, "C-1"), OutLine(4, 5.0m, "D-1"), OutLine(5, 6.0m, "E-1"), OutLine(6, 1.0m)));
        var settled = new Dictionary<(string Item, VarianceType Type), decimal>();
        var november = Settle(h, order, Nov1, ref settled)!;
        var bNovember = ItemTotal(november, GradeB);
        Assert.NotEqual(0m, bNovember);

        h.Run(ReversePosting(b, Dec(2)));
        var december = Settle(h, order, Dec1, ref settled)!;

        Assert.Equal(-bNovember, ItemTotal(december, GradeB));
        Assert.All(Accounts, a => Assert.Equal(0m, Get(settled, GradeB, a.Type)));
    }

    [Fact]
    public void With_two_co_products_the_take_back_goes_to_the_reversed_co_products_group_account()
    {
        // Erratum E53, two co-products: a second co-product BOM of GRADE-C with GRADE-B (GOODS) by sales value; the
        // standards are STD-2026's (C 180.00, B 270.00 per m³). B on its own posting, reversed in December.
        var h = Harness(
            CoBom(GradeC, V1Code, Oct(1), [Line(Mix, 1m)], [new BomOutput(GradeC, 1m), new BomOutput(GradeB, 1m)],
                new BomAllocation(AllocationMethod.SalesValue, PriceList: [new BomPriceListVersion(Oct(1), [new BomPrice(GradeC, 200m), new BomPrice(GradeB, 300m)])])),
            Certify(GradeC, V1Code));
        Timber(h, throughStep: 1);
        var order = OrderNo(h.Run(CoOrder(GradeC, 1m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        h.Run(Consume(order, Nov(3), Comp(1, 1m, lot: "M-1")));
        var b = PostingNo(h.Run(OutputLines(order, Nov(5), OutLine(2, 1m, "B-9"))));
        h.Run(OutputLines(order, Nov(5), OutLine(1, 1m, "C-9")));
        var settled = new Dictionary<(string Item, VarianceType Type), decimal>();
        var november = Settle(h, order, Nov1, ref settled)!;
        var bNovember = ItemTotal(november, GradeB);
        Assert.NotEqual(0m, bNovember);

        h.Run(ReversePosting(b, Dec(2)));
        var result = h.RunSimulated(SettleVariances(order, Dec1));

        var lines = result.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null).ToArray();
        Assert.Equal(-bNovember, lines.Where(l => Accounts.Any(a => a.Goods == l.Account)).Sum(l => l.Amount.Amount));
        Assert.Equal(0m, lines.Where(l => Accounts.Any(a => a.Products == l.Account)).Sum(l => l.Amount.Amount));
        CheckSettlement(h, order, result, settled, VariancesOf(h.Kernel, order));
    }

    [Fact]
    public void A_co_product_first_posted_in_a_later_month_itemizes_on_its_groups_accounts()
    {
        // Erratum E54: November has only the primary output A; B (GOODS) and the rest post in December. December's
        // settlement itemizes: B's labour efficiency is on 4154, not 4054.
        var h = Harness();
        var order = StartTimberOrder(h);
        h.Run(OutputLines(order, Nov(5), OutLine(1, 2.0m, "A-1")));
        var settled = new Dictionary<(string Item, VarianceType Type), decimal>();
        var novemberResult = h.RunSimulated(SettleVariances(order, Nov1));
        // E54: a co-product order always itemizes, even with one output item so far; CheckSettlement requires ItemDeltas,
        // per type equal to Posted and to GRADE-A's change.
        var november = CheckSettlement(h, order, novemberResult, settled, VariancesOf(h.Kernel, order));
        Assert.NotNull(november);
        Assert.All(november.ItemDeltas!, d => Assert.Equal(GradeA, d.ItemNo));
        settled = VariancesOf(h.Kernel, order);

        h.Run(OutputLines(order, Dec(3), OutLine(2, 3.0m, "B-1"), OutLine(3, 4.0m, "C-1"), OutLine(4, 5.0m, "D-1"), OutLine(5, 6.0m, "E-1"), OutLine(6, 1.0m)));
        var bEfficiency = Get(VariancesOf(h.Kernel, order), GradeB, VarianceType.LabourEfficiency);
        Assert.NotEqual(0m, bEfficiency);
        var now = VariancesOf(h.Kernel, order);
        var result = h.RunSimulated(SettleVariances(order, Dec1));

        CheckSettlement(h, order, result, settled, now);
        var lines = result.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null).ToArray();
        Assert.Equal(bEfficiency, lines.Where(l => l.Account == "4154").Sum(l => l.Amount.Amount));
    }

    [Fact]
    public void Cents_that_move_between_co_products_are_posted_although_each_type_nets_to_zero()
    {
        // Erratum E55: B first on its own posting, the rest after it; in December B is reversed and output again (lot
        // B-2), so the cumulative order becomes A, C, D, E, B. The joint actual 3,238.00 (3,000.00 + 6 h × 43.00 −
        // 20.00) is re-shared over the new order: cents move between grades while each type's total stays the same (the
        // test checks that precondition on the order's cost before settling).
        var h = Harness();
        var order = StartTimberOrder(h);
        var b = PostingNo(h.Run(OutputLines(order, Nov(5), OutLine(2, 3.0m, "B-1"))));
        h.Run(OutputLines(order, Nov(5), OutLine(1, 2.0m, "A-1"), OutLine(3, 4.0m, "C-1"), OutLine(4, 5.0m, "D-1"), OutLine(5, 6.0m, "E-1"), OutLine(6, 1.0m)));
        var settled = new Dictionary<(string Item, VarianceType Type), decimal>();
        Settle(h, order, Nov1, ref settled);
        h.Run(ReversePosting(b, Dec(2)));
        h.Run(OutputLines(order, Dec(2), OutLine(2, 3.0m, "B-2")));
        var now = VariancesOf(h.Kernel, order);
        var moves = now.Keys.Union(settled.Keys).Distinct().Select(k => (k.Item, k.Type, Delta: Get(now, k.Item, k.Type) - Get(settled, k.Item, k.Type))).ToArray();
        Assert.True(moves.Any(m => m.Delta != 0m), "precondition: re-sharing the joint cost moves cents between grades");
        Assert.All(moves.GroupBy(m => m.Type), g => Assert.Equal(0m, g.Sum(m => m.Delta)));
        var result = h.RunSimulated(SettleVariances(order, Dec1));

        Assert.NotEmpty(result.JournalEntries);
        var december = CheckSettlement(h, order, result, settled, now)!;
        Assert.All(december.Posted, p => Assert.Equal(0m, p.Amount));
        Assert.Contains(december.ItemDeltas!, d => d.Amount != 0m);
    }

    // --- the property ------------------------------------------------------------------------------------------------------

    private enum Step
    {
        Output,
        Reverse,
        Settle,
        NextMonth,
    }

    private static void RunHistory((int Kind, int Pick)[] steps)
    {
        var h = Harness();
        var order = StartTimberOrder(h, sortHours: 7m);
        DateOnly[] months = [Nov(1), Dec(1), M2Data.Jan(1)];
        var month = 0;
        var day = 5;
        var lines = new List<(string Posting, int[] Lines)>();
        var output = new HashSet<int>();
        var lot = 0;
        var settled = new Dictionary<(string Item, VarianceType Type), decimal>();
        var settledMonth = -1;

        DateOnly Date()
        {
            // A change dated in a settled month makes its settlement stale: it is settled again (oldest first).
            settledMonth = Math.Min(settledMonth, month - 1);
            return months[month].AddDays(day++);
        }

        void SettleThrough(int last)
        {
            for (var m = settledMonth + 1; m <= last; m++)
            {
                Settle(h, order, months[m], ref settled);
            }

            settledMonth = Math.Max(settledMonth, last);
        }

        foreach (var (kind, pick) in steps)
        {
            switch ((Step)kind)
            {
                case Step.Output:
                {
                    var open = Enumerable.Range(1, 5).Where(l => !output.Contains(l)).ToArray();
                    if (open.Length == 0)
                    {
                        break;
                    }

                    var chosen = open.Where((_, i) => ((pick >> i) & 1) == 1).DefaultIfEmpty(open[pick % open.Length]).Distinct().ToArray();
                    var posting = PostingNo(h.Run(OutputLines(order, Date(), [.. chosen.Select(l => OutLine(l, GradeQuantities[l - 1], $"{Grades[l - 1]}-{++lot}"))])));
                    lines.Add((posting, chosen));
                    output.UnionWith(chosen);
                    break;
                }

                case Step.Reverse when lines.Count > 0:
                {
                    var (posting, reversed) = lines[pick % lines.Count];
                    h.Run(ReversePosting(posting, Date()));
                    lines.RemoveAll(x => x.Posting == posting);
                    output.ExceptWith(reversed);
                    break;
                }

                case Step.Settle:
                    SettleThrough(month);
                    break;
                case Step.NextMonth when month < months.Length - 1:
                    SettleThrough(month);
                    month++;
                    day = 2;
                    break;
            }
        }

        SettleThrough(month);
        var final = VariancesOf(h.Kernel, order);
        Assert.Equal(final.Where(kv => kv.Value != 0m).OrderBy(kv => kv.Key.Item, StringComparer.Ordinal).ThenBy(kv => kv.Key.Type).ToArray(),
            settled.Where(kv => kv.Value != 0m).OrderBy(kv => kv.Key.Item, StringComparer.Ordinal).ThenBy(kv => kv.Key.Type).ToArray());
        EveryEntryBalances(h.Kernel);
    }

    [Fact]
    public void Property_every_co_product_settlement_balances_and_its_item_deltas_match_its_lines()
    {
        // Scripted first: B alone then the rest, settle, next month, reverse B, output B again, settle, reverse the rest,
        // next month, output all.
        RunHistory(
        [
            ((int)Step.Output, 2), ((int)Step.Output, 31), ((int)Step.Settle, 0), ((int)Step.NextMonth, 0), ((int)Step.Reverse, 0),
            ((int)Step.Output, 2), ((int)Step.Settle, 0), ((int)Step.Reverse, 0), ((int)Step.NextMonth, 0), ((int)Step.Output, 31),
        ]);

        Gen.Select(Gen.Int[0, 3], Gen.Int[0, 31]).Array[3, 12].Sample(
            steps => RunHistory(steps),
            iter: 8,
            threads: 1,
            print: steps => string.Join(" ", steps.Select(s => $"{(Step)s.Item1}:{s.Item2}")));
    }
}
