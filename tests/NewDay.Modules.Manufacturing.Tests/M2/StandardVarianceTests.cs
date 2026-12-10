using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>Standard outputs: variances shown per output line and settled per period (section 9): MF85–MF89.</summary>
public sealed class StandardVarianceTests
{
    private static readonly VarianceType[] Types = Enum.GetValues<VarianceType>();

    private static (string Account, decimal Amount, string? Stock, string? Party)[] Mf87Lines(decimal overhead = 10.63m, decimal materialCost = 2.00m) =>
        Sorted([L(MaterialUsage, 8.00m), L(MaterialCost, materialCost), L(LabourRate, 11.00m), L(LabourEfficiency, 30.00m), L(MachineEfficiency, 25.00m), L(OverheadVariance, overhead), L(Wip, -(8.00m + materialCost + 11.00m + 30.00m + 25.00m + overhead))]);

    private static readonly string[] VarianceAccounts = [MaterialUsage, MaterialCost, LabourRate, LabourEfficiency, MachineRate, MachineEfficiency, OverheadVariance, SubcontractingVariance, CostDifference, Wip];

    [Fact]
    public async Task MF85_the_output_line_carries_the_actual_the_standard_and_the_variance_nothing_posted_yet()
    {
        // [SCENARIO] MF85
        var h = NewHarness();
        var docs = GMo1(h);

        var row = Assert.Single(await All<ProductionUnitCostRow>(h.Kernel, ProductionReadNames.UnitCosts, F(("orderNo", docs.Order))));

        Assert.Equal((761.33m, 674.70m, 86.63m), (row.Attributed, row.Standard, row.Variance));
        Assert.Equal(86.63m, row.Variances!.Sum(v => v.Amount));
        var line = OutputLine(h.Kernel, docs.Order);
        Assert.Equal(new CostElements(224.00m, 11.33m, 281.00m, 175.00m, 70.00m), line.Attributed);
        Assert.Equal(new CostElements(214.00m, 10.70m, 240.00m, 150.00m, 60.00m), line.StandardCredit);
        // Nothing is posted yet: no line on a variance account; WIP still holds the difference.
        Assert.DoesNotContain(PrimaryLines(h.Kernel), l => l.Account != Wip && VarianceAccounts.Contains(l.Account));
        Assert.Equal(86.63m, WipOf(h.Kernel, docs.Order));
    }

    [Fact]
    public void MF86_the_variance_split_by_type()
    {
        // [SCENARIO] MF86
        var h = NewHarness();
        var docs = GMo1(h);

        var line = OutputLine(h.Kernel, docs.Order);

        Assert.Equal(
            new[] { 8.00m, 2.00m, 11.00m, 30.00m, 0m, 25.00m, 10.63m, 0m },
            Types.Select(t => Variance(line, t)).ToArray());
        Assert.Equal(line.Attributed.Total - line.StandardCredit!.Total, line.Variances.Sum(v => v.Amount));
    }

    [Fact]
    public void MF87_the_period_settlement_posts_the_variances_at_the_periods_last_day_once()
    {
        // [SCENARIO] MF87
        var h = NewHarness();
        var docs = GMo1(h);

        var result = h.RunSimulated(SettleVariances(docs.Order, Nov1));

        Assert.Equal(Mf87Lines(), NetOf(result));
        Assert.All(result.JournalEntries, e => Assert.Equal(Nov(30), e.PostingDate));
        Assert.All(result.JournalEntries, e => Assert.StartsWith("CA-", e.DocumentNo, StringComparison.Ordinal));
        Assert.DoesNotContain(result.JournalEntries.SelectMany(e => e.Lines), l => l.Account == MachineRate);
        Assert.All(result.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null), l => Assert.Equal(ProductionRef(docs.Order), l.CostObject));
        var settled = Assert.Single(Emitted<ProductionVariancesSettled>(result));
        Assert.Equal((docs.Order, Nov1), (settled.OrderNo, settled.Period));
        Assert.Equal(0m, WipOf(h.Kernel, docs.Order));

        var again = h.Refuse(SettleVariances(docs.Order, Nov1));
        Assert.Contains(again.Errors, e => e.Code == "production.cost-up-to-date");
    }

    [Fact]
    public void MF88_the_output_takes_the_standard_active_on_its_date_and_the_variance_is_settled_in_its_period()
    {
        // [SCENARIO] MF88
        var h = NewHarness();
        var docs = GMo1(h, output: false);
        foreach (var command in new Command[]
        {
            CostVersion(Std2027, Dec(1)), Set(Std2027, B, 4.20m), Set(Std2027, Sw, 0.10m), Set(Std2027, R, 7.60m),
            Set(Std2027, T, Table2027), Activate(B, Std2027, Dec(1)), Activate(T, Std2027, Dec(1)),
        })
        {
            h.Run(command);
        }

        var output = h.Run(Output(docs.Order, Dec(2), 10m, lot: "T-1"));

        Assert.Equal(Sorted([L(FinishedGoods, 683.10m, T, Plant), L(Wip, -683.10m)]), NetOf(output));
        var line = OutputLine(h.Kernel, docs.Order);
        Assert.Equal((222.00m, 11.10m), (line.StandardCredit!.Material, line.StandardCredit.MaterialOverhead));
        Assert.Equal(new[] { 8.00m, -6.00m, 11.00m, 30.00m, 0m, 25.00m, 10.23m, 0m }, Types.Select(t => Variance(line, t)).ToArray());

        var journal = h.Kernel.Journal.Count;
        h.Execute(SettleVariances(docs.Order, Nov1));
        Assert.Equal(journal, h.Kernel.Journal.Count);

        var december = h.Run(SettleVariances(docs.Order, Dec1));
        Assert.Equal(Mf87Lines(overhead: 10.23m, materialCost: -6.00m), NetOf(december));
        Assert.Equal(-78.23m, NetOf(december).Single(l => l.Account == Wip).Amount);
        Assert.All(december.JournalEntries, e => Assert.Equal(Dec(31), e.PostingDate));
        Assert.Equal(0m, WipOf(h.Kernel, docs.Order));
    }

    [Fact]
    public void MF89_an_unplanned_component_is_material_cost_variance()
    {
        // [SCENARIO] MF89
        var h = NewHarness(StockIn(Nov(1), Plant, RLine(W, 10m, 12.50m)));
        var order = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        h.Run(Consume(order, Nov(3), Comp(1, 42m), Comp(2, 160m), Comp(3, 5m, lot: "L-R1"), Unplanned(W, 1m)));
        h.Run(Time(order, Nov(4), Op(10, 3.5m), Op(20, 5.5m)));

        h.Run(Output(order, Nov(5), 10m, lot: "T-4"));

        var line = OutputLine(h.Kernel, order);
        Assert.Equal(14.50m, Variance(line, VarianceType.MaterialCost));
        Assert.Equal(8.00m, Variance(line, VarianceType.MaterialUsage));
        // Total 86.63 + 12.50; the material overhead is not charged on an unplanned component (choice C3).
        Assert.Equal(10.63m, Variance(line, VarianceType.Overhead));
        Assert.Equal(99.13m, line.Variances.Sum(v => v.Amount));
        Assert.Equal(line.Attributed.Total - 674.70m, line.Variances.Sum(v => v.Amount));
    }
}
