using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// Standard co-products (section 13, MF130; erratum E26 for the co-product roll-up) and the order-level usage and
/// efficiency variances the Model names for them. The grades are standard from STD-2026, activated on 1 Nov.
/// </summary>
public sealed class StandardCoProductTests
{
    private static readonly TimberBom StandardGrades = new(GradesMethod: CostingMethod.Standard);

    private static readonly decimal[] PerUnit = [360.000000m, 270.000000m, 180.000000m, 135.000000m, 45.000000m];

    private static decimal SumOf(ProductionOutputCost line, VarianceType type) => Variance(line, type);

    private static decimal AllVariances(InMemoryKernel kernel, string order) =>
        Grades.Sum(g => LineOf(kernel, order, g).Variances.Sum(v => v.Amount));

    [Fact]
    public void MF130_the_co_product_roll_up_writes_every_grades_standard()
    {
        // [SCENARIO] MF130, the givens (erratum E26): joint 3,000.00 + 215.00 − 20.00 = 3,195.00 by sales value.
        var h = TimberHarness(StandardGrades);

        Assert.Equal(PerUnit, Grades.Select(g => Entry(h.Kernel, g, Std2026).Elements.Total).ToArray());
        // Only material and labour: MIX is material, SORT labour (how the per-unit split rounds is question Q3 of #516).
        Assert.All(Grades, g =>
        {
            var elements = Entry(h.Kernel, g, Std2026).Elements;
            Assert.Equal(elements.Total, elements.Material + elements.Labour);
            Assert.True(elements.Material > 0m && elements.Labour > 0m, $"{g}: {elements}");
        });
        Assert.All(Grades, g => Assert.Equal(StandardCostSource.RollUp, Entry(h.Kernel, g, Std2026).Source));
        Assert.All(Grades, g => Assert.Equal(Std2026, Standard(h.Kernel, g)!.ActiveVersion));
    }

    [Fact]
    public void MF130_MF120_posts_every_grade_at_standard_with_no_variance()
    {
        // [SCENARIO] MF130, "MF120 posts every grade at standard; variances 0.00"
        var h = TimberHarness(StandardGrades);
        var docs = Timber(h, throughStep: 2);

        Assert.Equal(
            Sorted([
                L(FinishedGoods, 720.00m, GradeA, Plant), L(FinishedGoods, 810.00m, GradeB, Plant), L(FinishedGoods, 720.00m, GradeC, Plant),
                L(FinishedGoods, 675.00m, GradeD, Plant), L(FinishedGoods, 270.00m, GradeE, Plant), L(InventoryAccount, 20.00m, Bark, Plant),
                L(Wip, -3215.00m),
            ]),
            NetOf(docs.Output20Result!));
        Assert.All(Grades, g => Assert.All(LineOf(h.Kernel, docs.Mo20, g).Variances, v => Assert.Equal(0m, v.Amount)));
        Assert.Equal(0m, WipOf(h.Kernel, docs.Mo20));
        for (var i = 0; i < Grades.Length; i++)
        {
            Assert.Equal((GradeQuantities[i], Round2(GradeQuantities[i] * PerUnit[i])), Position(h.Kernel, Grades[i], Plant));
        }
    }

    [Fact]
    public void MF130_the_charge_becomes_material_cost_variance_and_the_grades_stay_at_standard()
    {
        // [SCENARIO] MF130, "MF120 then MF123"
        var h = TimberHarness(StandardGrades);
        var docs = Timber(h);
        var stock = Grades.Append(Pb).Select(i => StockBalance(h.Kernel, FinishedGoods, i, Plant)).ToArray();
        var mo21 = CostOf(h.Kernel, docs.Mo21!)!.Charged;
        var cogs = Balance(h.Kernel, Cogs);

        h.Run(ChargeInvoice(V4, "V4-21", Nov(20), docs.Gr20, 1, 355.00m));

        Assert.Equal(new[] { 80.00m, 90.00m, 80.00m, 75.00m, 30.00m }, Grades.Select(g => SumOf(LineOf(h.Kernel, docs.Mo20, g), VarianceType.MaterialCost)).ToArray());
        Assert.Equal(stock, Grades.Append(Pb).Select(i => StockBalance(h.Kernel, FinishedGoods, i, Plant)).ToArray());
        // GRADE-B's consumption in MO-21 stays at standard (no R in standard streams); nothing reaches COGS.
        Assert.Equal(mo21, CostOf(h.Kernel, docs.Mo21!)!.Charged);
        Assert.Equal(cogs, Balance(h.Kernel, Cogs));
        Assert.Equal(355.00m, WipOf(h.Kernel, docs.Mo20));
        // Σ variances = joint actual 3,570.00 − Σ standard × output 3,195.00 − BARK 20.00.
        Assert.Equal(3570.00m - 3195.00m - 20.00m, AllVariances(h.Kernel, docs.Mo20));

        var settlement = h.RunSimulated(SettleVariances(docs.Mo20, Nov1));

        var lines = settlement.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null).ToArray();
        Assert.Equal(new[] { 30.00m, 75.00m, 80.00m, 80.00m, 90.00m }, lines.Where(l => l.Account == MaterialCost).Select(l => l.Amount.Amount).Order().ToArray());
        Assert.Equal(-355.00m, lines.Where(l => l.Account == Wip && l.CostObject == ProductionRef(docs.Mo20)).Sum(l => l.Amount.Amount));
        Assert.Equal(new[] { Wip, MaterialCost }, lines.Select(l => l.Account).Distinct().Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(0m, WipOf(h.Kernel, docs.Mo20));
    }

    [Fact]
    public void Order_level_labour_efficiency_is_shared_like_the_joint_cost()
    {
        // The Model: usage and efficiency of a co-product order are order-level, shared to the lines as the joint cost.
        // SORT 10 h instead of 5: 5 h × 43.00 = 215.00 more, by sales value. SORT's tolerance 100% keeps the 5 h normal.
        var h = TimberHarness(StandardGrades with { SortTolerance = 100m });
        var docs = Timber(h, throughStep: 2, new TimberRun(SortHours: 10m));

        var efficiency = Grades.Select(g => SumOf(LineOf(h.Kernel, docs.Mo20, g), VarianceType.LabourEfficiency)).ToArray();
        Assert.Equal(new[] { 48.45m, 54.51m, 48.45m, 45.42m, 18.17m }, efficiency);
        Assert.Equal(Cumulative(215.00m, [800m, 900m, 800m, 750m, 300m]), efficiency);
        Assert.All(Grades, g => Assert.True(Math.Abs(SumOf(LineOf(h.Kernel, docs.Mo20, g), VarianceType.LabourRate)) <= 0.01m));
        Assert.Equal(215.00m, AllVariances(h.Kernel, docs.Mo20));
        Assert.Equal(215.00m, WipOf(h.Kernel, docs.Mo20));
    }

    [Fact]
    public void Order_level_material_usage_is_shared_like_the_joint_cost()
    {
        // MIX 11 instead of 10 (lot M-2 at 280.00 for the extra bundle): usage 1 × 300.000000 = 300.00 and material
        // cost −20.00, each shared by sales value. MIX's tolerance 10% keeps the eleventh bundle normal.
        var h = TimberHarness(StandardGrades with { MixTolerance = 10m });
        var docs = Timber(h, throughStep: 1, new TimberRun(WithM2: true));
        var order = OrderNo(h.Run(CoOrder(GradeA, 1m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        h.Run(Consume(order, Nov(3), Comp(1, 10m, lot: "M-1"), Comp(1, 1m, lot: "M-2")));
        h.Run(Time(order, Nov(4), Op(10, 5m)));
        h.Run(OutputLines(order, Nov(5), OutLine(1, 2.0m, "A-1"), OutLine(2, 3.0m, "B-1"), OutLine(3, 4.0m, "C-1"), OutLine(4, 5.0m, "D-1"), OutLine(5, 6.0m, "E-1"), OutLine(6, 1.0m)));

        var usage = Grades.Select(g => SumOf(LineOf(h.Kernel, order, g), VarianceType.MaterialUsage)).ToArray();
        Assert.Equal(Cumulative(300.00m, [800m, 900m, 800m, 750m, 300m]), usage);
        Assert.Equal(-20.00m, Grades.Sum(g => SumOf(LineOf(h.Kernel, order, g), VarianceType.MaterialCost)));
        Assert.Equal(280.00m, AllVariances(h.Kernel, order));
        Assert.NotNull(docs.GrM2);
    }
}
