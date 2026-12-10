using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Ledger;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using W = NewDay.Modules.Manufacturing.Tests.ProductionWeb.ProductionWebKit;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>Fixed overhead at normal capacity and abnormal loss (section 7c): MF242–MF246, MF248, MF249.</summary>
public sealed class FixedOverheadAbnormalLossTests
{
    private const string WorkCenterDimension = "WORKCENTER";
    private const string OhAssy = "OH-ASSY";

    private static SetOverheadRule FixedOhCnc(DimensionValueRef? filter = null) =>
        new SetOverheadRule(Id(), OhCnc, Oct(1), OverheadBasis.WorkCenterHour, 20.00m, OverheadAbsorption, WorkCenterCode: Cnc).AsFixed(100m, [Depreciation], filter);

    private static PostJournal Expense(DateOnly date, decimal amount) =>
        new(Id(), date, "Depreciation", [new JournalLineInput(Depreciation, amount), new JournalLineInput(RetainedEarnings, -amount)]);

    private static SettleFixedOverhead Settle(DateOnly period, decimal actual) => new(Id(), OhCnc, period, actual);

    /// <summary>K gets a routing with CNC 6 h per unit, so K orders absorb OH-CNC.</summary>
    private static Command[] KWithCnc() =>
    [
        Routing(K, V1Code, Oct(1), 1m, new RoutingOperation(10, Cnc, "Machining", RunHours: 6m)), CertifyRouting(K, V1Code),
    ];

    private static string KOrder(ManufacturingHarness h, decimal quantity, DateOnly date, decimal hours)
    {
        var order = OrderNo(h.Run(CreateOrder(K, quantity, date)));
        h.Run(Release(order, date));
        h.Run(Time(order, date, Op(10, hours)));
        return order;
    }

    private static Task<List<System.Text.Json.Nodes.JsonObject>> Absorption(ManufacturingHarness h, DateOnly from, DateOnly to) =>
        W.RowsAsync(h.Kernel, ProductionReadNames.Absorption, new DateOnly(2027, 1, 2), W.Request(ranges: ("period", from, to)), bounded: false);

    private static decimal WipLine(ExecutionResult result, string order) =>
        result.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null && l.Account == Wip && l.CostObject == ProductionRef(order)).Sum(l => l.Amount.Amount);

    [Fact]
    public async Task MF242_under_normal_capacity_with_F_actual_above_budget_nothing_posts_and_the_volume_variance_shows()
    {
        // [SCENARIO] MF242
        var h = NewHarness(FixedOhCnc());
        GMo1(h);
        h.Run(Expense(Nov(15), 2000.00m));

        var actual = Assert.Single(await All<FixedOverheadActualRow>(h.Kernel, ProductionReadNames.FixedOverheadActual, F(("ruleCode", OhCnc), ("period", "2026-11"))));
        Assert.Equal(2000.00m, actual.Amount);

        var result = h.RunSimulated(Settle(Nov1, 2000.00m));

        var settled = Assert.Single(Emitted<FixedOverheadSettled>(result));
        Assert.Equal((3.5m, 100m, 2000.00m, 70.00m, 0m), (settled.Hours, settled.NormalCapacityHours, settled.ActualFixedOverhead, settled.Absorbed, settled.Excess));
        Assert.Empty(result.JournalEntries);
        // production-web.md (#517): from / to became the period range, one row per month, with the settlement state (the
        // settlement above committed: RunSimulated simulates, then executes).
        var row = Assert.Single(await Absorption(h, Nov1, Nov(30)), r => W.Opt(r, "ruleCode") == OhCnc);
        Assert.Equal((3.5m, (decimal?)100m, (decimal?)2000.00m, (decimal?)1930.00m, "settled"), (W.Num(row, "hours"), W.NumOpt(row, "normalCapacityHours"), W.NumOpt(row, "actualFixedOverhead"), W.NumOpt(row, "volumeVariance"), W.Opt(row, "settlement")));
        // The volume variance stays in the P&L: 4300 less what 4430 absorbed.
        // (4430 also holds MOH-T's 11.33 from MP-1, which is not this rule's.)
        Assert.Equal(1930.00m, Balance(h.Kernel, Depreciation) + Balance(h.Kernel, OverheadAbsorption) + 11.33m);
        Assert.Contains(h.Refuse(Settle(Nov1, 2000.00m)).Errors, e => e.Code == "production.cost-up-to-date");

        h.Run(new CreateDimension(Id(), WorkCenterDimension, "Work center"));
        h.Run(new CreateDimensionValue(Id(), WorkCenterDimension, Cnc, "CNC"));
        h.Run(new CreateDimensionValue(Id(), WorkCenterDimension, Assy, "Assembly"));
        var ohAssy = new SetOverheadRule(Id(), OhAssy, Oct(1), OverheadBasis.WorkCenterHour, 5.00m, OverheadAbsorption, WorkCenterCode: Assy).AsFixed(50m, [Depreciation], new DimensionValueRef(WorkCenterDimension, Assy));

        var overlap = Error(h.Refuse(ohAssy), "overhead-rule.expense-accounts-invalid");
        Assert.Equal("expenseAccounts", overlap.Field);
        Assert.Equal(OhCnc, Arg(overlap, "rule"));

        h.Run(FixedOhCnc(new DimensionValueRef(WorkCenterDimension, Cnc)));
        h.Run(ohAssy with { CommandId = Id() });
    }

    private static (ManufacturingHarness H, string Mo90, string Mo91) December(decimal mo91Quantity = 12m)
    {
        var h = NewHarness([FixedOhCnc(), .. KWithCnc()]);
        var mo90 = KOrder(h, 10m, Dec(5), 60m);
        var mo91 = KOrder(h, mo91Quantity, Dec(6), 65m);
        h.Run(Output(mo90, Dec(20), 10m));
        return (h, mo90, mo91);
    }

    [Fact]
    public void MF243_above_normal_capacity_the_excess_is_taken_back_from_the_orders_by_hours()
    {
        // [SCENARIO] MF243
        var (h, mo90, mo91) = December();
        h.Run(Expense(Dec(15), 2000.00m));
        var output = StockBalance(h.Kernel, FinishedGoods, K, Plant);

        var result = h.RunSimulated(Settle(Dec1, 2000.00m));

        var settled = Assert.Single(Emitted<FixedOverheadSettled>(result));
        Assert.Equal((125m, 2000.00m, 500.00m), (settled.Hours, settled.Absorbed, settled.Excess));
        Assert.Equal(new[] { (mo90, 240.00m), (mo91, 260.00m) }, settled.Reductions.Select(r => (r.OrderNo, r.Amount)).ToArray());
        Assert.Equal((-240.00m, -260.00m), (WipLine(result, mo90), WipLine(result, mo91)));
        Assert.Equal(Sorted([L(Wip, -500.00m), L(OverheadAbsorption, 500.00m)]), NetOf(result));
        Assert.All(result.JournalEntries, e => Assert.Equal(Dec(31), e.PostingDate));
        Assert.StartsWith("CA-", settled.DocumentNo, StringComparison.Ordinal);
        // The worker lowers MO-90's output by its 240.00.
        Assert.Equal(output - 240.00m, StockBalance(h.Kernel, FinishedGoods, K, Plant));
        Assert.Equal(0m, WipOf(h.Kernel, mo90));
        // Absorbed for December: 125 h × 20.00 = 2,500.00 less the excess = 2,000.00 = F_actual.
        Assert.Equal(-2000.00m, Balance(h.Kernel, OverheadAbsorption));
    }

    [Fact]
    public void MF244_new_hours_after_the_settlement_make_it_stale_and_the_rerun_posts_the_difference()
    {
        // [SCENARIO] MF244
        var (h, mo90, mo91) = December();
        h.Run(Expense(Dec(15), 2000.00m));
        h.Run(Settle(Dec1, 2000.00m));
        h.Run(Time(mo91, Dec(30), Op(10, 5m)));
        h.Run(new ClosePeriod(Id(), Nov1));

        var result = h.Refuse(new ClosePeriod(Id(), Dec1));
        Assert.Equal(PeriodErrorCodes.CloseBlocked, result.Errors[0].Code);
        var blocker = Assert.Single(result.Errors, e => e.Code == "production.overhead-unsettled");
        Assert.Equal((OhCnc, "2026-12"), (Arg(blocker, "rule"), Arg(blocker, "period")));

        var rerun = h.Run(Settle(Dec1, 2000.00m));

        var settled = Assert.Single(Emitted<FixedOverheadSettled>(rerun));
        Assert.Equal((130m, 2000.00m, 600.00m), (settled.Hours, settled.Absorbed, settled.Excess));
        Assert.Equal(new[] { (mo90, 276.92m), (mo91, 323.08m) }, settled.Reductions.Select(r => (r.OrderNo, r.Amount)).ToArray());
        Assert.Equal((-36.92m, -63.08m), (WipLine(rerun, mo90), WipLine(rerun, mo91)));
        Assert.Equal(Sorted([L(Wip, -100.00m), L(OverheadAbsorption, 100.00m)]), NetOf(rerun));
    }

    [Fact]
    public async Task MF248_the_units_carry_the_actual_fixed_overhead_and_a_later_expense_reruns_the_settlement()
    {
        // [SCENARIO] MF248
        var (h, mo90, mo91) = December();
        h.Run(Expense(Dec(15), 1800.00m));

        var result = h.Run(Settle(Dec1, 1800.00m));

        var settled = Assert.Single(Emitted<FixedOverheadSettled>(result));
        Assert.Equal((1800.00m, 1800.00m, 700.00m), (settled.ActualFixedOverhead, settled.Absorbed, settled.Excess));
        Assert.Equal((-336.00m, -364.00m), (WipLine(result, mo90), WipLine(result, mo91)));
        Assert.Equal(Sorted([L(Wip, -700.00m), L(OverheadAbsorption, 700.00m)]), NetOf(result));

        h.StopProduction();
        h.Run(Expense(Dec(20), 100.00m));
        var row = Assert.Single(await Absorption(h, Dec1, Dec(31)), r => W.Opt(r, "ruleCode") == OhCnc);
        // The hidden warnings member stays for REST and MCP; the settlement state says the same (production-web.md).
        Assert.Contains(row["warnings"]!.AsArray(), w => w!["code"]!.GetValue<string>() == "production.overhead-actual-changed");
        Assert.Equal("actual-changed", W.Opt(row, "settlement"));

        h.StartProduction();
        var last = h.Kernel.Log.Select(e => e.Event).OfType<FixedOverheadSettled>().Last();
        Assert.Equal((1900.00m, 1900.00m, 600.00m), (last.ActualFixedOverhead, last.Absorbed, last.Excess));
        Assert.Equal(-1900.00m, Balance(h.Kernel, OverheadAbsorption));
        // Excess 600.00 by hours: MO-90 round(600.00 × 60 / 125) = 288.00, MO-91 312.00.
        Assert.Equal(new[] { (mo90, 288.00m), (mo91, 312.00m) }, last.Reductions.Select(r => (r.OrderNo, r.Amount)).ToArray());
    }

    [Fact]
    public void MF249_under_normal_capacity_with_F_actual_below_budget_the_rate_falls()
    {
        // [SCENARIO] MF249
        var h = NewHarness([FixedOhCnc(), .. KWithCnc()]);
        var mo92 = KOrder(h, 9m, Jan(5), 50m);
        var mo93 = KOrder(h, 5m, Jan(6), 30m);

        var result = h.RunSimulated(Settle(new DateOnly(2027, 1, 1), 1500.00m));

        var settled = Assert.Single(Emitted<FixedOverheadSettled>(result));
        Assert.Equal((80m, 1200.00m, 400.00m), (settled.Hours, settled.Absorbed, settled.Excess));
        Assert.Equal((-250.00m, -150.00m), (WipLine(result, mo92), WipLine(result, mo93)));
        Assert.Equal(Sorted([L(Wip, -400.00m), L(OverheadAbsorption, 400.00m)]), NetOf(result));
        Assert.All(result.JournalEntries, e => Assert.Equal(Jan(31), e.PostingDate));

        var other = NewHarness([FixedOhCnc(), .. KWithCnc()]);
        KOrder(other, 9m, Jan(5), 50m);
        KOrder(other, 5m, Jan(6), 30m);
        var high = other.Run(Settle(new DateOnly(2027, 1, 1), 2000.00m));
        Assert.Equal((1600.00m, 0m), (Assert.Single(Emitted<FixedOverheadSettled>(high)).Absorbed, Assert.Single(Emitted<FixedOverheadSettled>(high)).Excess));
        Assert.Empty(high.JournalEntries);
    }

    private static string GkWithScrew(ManufacturingHarness h, decimal screw)
    {
        var order = OrderNo(h.Run(CreateOrder(K, 10m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        h.Run(Consume(order, Nov(2), Comp(1, screw), Comp(2, 5m, lot: "L-R1")));
        h.Run(Output(order, Nov(3), 4m));
        h.Run(Output(order, Nov(4), 6m));
        return order;
    }

    [Fact]
    public void MF245_consumption_within_the_allowance_is_unit_cost()
    {
        // [SCENARIO] MF245
        var h = NewHarness(KTolerances(10m));
        var order = GkWithScrew(h, 105m);

        var cost = CostOf(h.Kernel, order)!;
        Assert.Equal(0m, cost.AbnormalLoss);
        Assert.Equal(new[] { 20.20m, 30.30m }, cost.Outputs.Select(o => o.Attributed.Total).ToArray());
        Assert.Equal(0m, Balance(h.Kernel, AbnormalLoss));
        Assert.Equal(50.50m, StockBalance(h.Kernel, FinishedGoods, K, Plant));
    }

    [Fact]
    public void MF246_consumption_above_the_allowance_is_expensed_as_abnormal_loss()
    {
        // [SCENARIO] MF246
        var h = NewHarness(KTolerances(10m));
        var order = GkWithScrew(h, 130m);

        var cost = CostOf(h.Kernel, order)!;
        Assert.Equal(2.00m, cost.AbnormalLoss);
        Assert.Equal(new[] { 20.40m, 30.60m }, cost.Outputs.Select(o => o.Attributed.Total).ToArray());
        Assert.Equal(2.00m, Balance(h.Kernel, AbnormalLoss));
        var abnormal = PrimaryLines(h.Kernel).Where(l => l.Account == AbnormalLoss).ToArray();
        Assert.All(abnormal, l => Assert.Equal(ProductionRef(order), l.CostObject));
        Assert.Equal(51.00m, StockBalance(h.Kernel, FinishedGoods, K, Plant));
        Assert.Equal(0m, WipOf(h.Kernel, order));
        Assert.Equal(cost.Charged, cost.Outputs.Sum(o => o.Attributed.Total) + cost.AbnormalLoss + WipOf(h.Kernel, order));
    }
}
