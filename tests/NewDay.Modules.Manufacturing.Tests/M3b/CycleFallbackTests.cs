using NewDay.Kernel;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.CycData;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// Section 13c, the singular and negative cases and the total fallback <c>useFixedValues</c> (MF217, MF218, MF262, MF263,
/// MF265), with the <c>cost.cycle-unsettled</c> reasons and the <c>cost.cycles</c> statuses they leave.
/// </summary>
public sealed class CycleFallbackTests
{
    /// <summary>MF217's history: 100 % returned, MO-70 outputs S-7 before it consumes SP-7; optionally 1 h REC on MO-70.</summary>
    private static (ManufacturingHarness H, string Mo70, string Mo71) Mf217(bool recHour = false)
    {
        var h = CycHarness(new CycGivens(SpentPerBatch: 10m));
        var mo70 = OrderNo(h.Run(CreateOrder(Solvent, 100m, Dec(1))));
        h.Run(Release(mo70, Dec(1)));
        h.Run(Output(mo70, Dec(1), 100m, lot: "S-7"));
        var mo71 = OrderNo(h.Run(CoOrder(Coating, 10m, Dec(1))));
        h.Run(Release(mo71, Dec(1)));
        h.Run(Consume(mo71, Dec(2), Comp(1, 100m, lot: "S-7")));
        h.Run(OutputLines(mo71, Dec(3), OutLine(1, 10m), OutLine(2, 100m, "SP-7")));
        h.Run(Consume(mo70, Dec(4), Comp(1, 100m, lot: "SP-7")));
        if (recHour)
        {
            h.Run(Time(mo70, Dec(4), Op(10, 1m)));
        }

        Assert.Equal((200.00m, 200.00m, 0.00m), (OutputValue(h.Kernel, mo70, Solvent), OutputValue(h.Kernel, mo71, Spent), OutputValue(h.Kernel, mo71, Coating)));
        return (h, mo70, mo71);
    }

    private static string[] Items(TypedError error) =>
        [.. Arg(error, "items").Split((char[])[',', ' ', '[', ']', '"'], StringSplitOptions.RemoveEmptyEntries)];

    [Fact]
    public async Task MF217_no_cost_leaves_the_cycle_so_the_system_is_singular_and_the_close_is_blocked()
    {
        // [SCENARIO] MF217
        var (h, _, _) = Mf217();

        var error = Refused(h, Solvent, Dec26, "cost.cycle-singular");

        Assert.Equal("cycleKey", error.Field);
        Assert.Equal(new[] { Solvent, Spent }, Items(error));
        Assert.Equal(Dec26, Arg(error, "period"));
        Assert.Equal("cost.settle-cycle", error.Suggestion?.Command);
        Assert.Null(CycleOf(h.Kernel, Solvent, Dec26));
        Assert.Equal(CycleStatus.Singular, Assert.Single(await Cycles(h.Kernel, Dec26)).Status);

        h.Run(new ClosePeriod(Id(), Nov(1)));
        var blocker = CycleBlocker(h.Refuse(new ClosePeriod(Id(), Dec(1))));
        Assert.Equal("singular", Arg(blocker, "reason"));
        Assert.Equal(Dec26, Arg(blocker, "period"));
        Assert.Equal(Solvent, (await CycleBlockerAsync(h.Kernel, Dec(1))).Subject);
    }

    [Fact]
    public async Task MF217_with_fixed_values_nothing_changes_the_basis_is_fixed_and_the_close_commits()
    {
        // [SCENARIO] MF217 (useFixedValues: true): S-7 at BOM SOLVENT's 2.00, the returned SP-7 at the SPENT line's 2.00.
        var (h, mo70, mo71) = Mf217();

        var result = SettleSimulated(h, Solvent, Dec26, useFixedValues: true);

        NothingPosted(result);
        var cycle = CycleOf(h.Kernel, Solvent, Dec26)!;
        Assert.Equal((CycleBasis.Fixed, (CycleFixedReason?)CycleFixedReason.Singular), (cycle.Basis, cycle.FixedReason));
        Assert.Equal(new[] { "2/1", "2/1" }, cycle.Solution.Select(s => s.UnitCostFraction).ToArray());
        Assert.Equal((200.00m, 200.00m), (OutputValue(h.Kernel, mo70, Solvent), OutputValue(h.Kernel, mo71, Spent)));
        var row = Assert.Single(await Cycles(h.Kernel, Dec26));
        Assert.Equal((CycleStatus.Settled, (CycleBasis?)CycleBasis.Fixed), (row.Status, row.Basis));
        CloseThrough(h, Dec(1));
    }

    [Fact]
    public void MF217_with_one_hour_of_recovery_the_fallback_sends_the_pool_left_to_the_cost_difference_account()
    {
        // [SCENARIO] MF217 (1 h REC, 30.00, on MO-70): still singular; with fixed values the 30.00 goes to 4059 on 31 Dec.
        var (h, mo70, _) = Mf217(recHour: true);
        Refused(h, Solvent, Dec26, "cost.cycle-singular");

        var result = SettleSimulated(h, Solvent, Dec26, useFixedValues: true);

        Assert.All(result.JournalEntries, e => Assert.Equal(Dec(31), e.PostingDate));
        var lines = result.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null).ToArray();
        Assert.Equal(30.00m, lines.Where(l => l.Account == CostDifference).Sum(l => l.Amount.Amount));
        Assert.Equal(N((Wip, mo70, -30.00m)), NetByRef(result, Wip));
        Assert.Equal(0.00m, WipOf(h.Kernel, mo70));
        Assert.Equal(200.00m, OutputValue(h.Kernel, mo70, Solvent));
    }

    [Fact]
    public async Task A_persons_fallback_on_a_regular_system_is_fixed_for_reason_requested()
    {
        // Erratum E62: G-CYC is regular and non-negative (MF212 solves 23/10), but a person runs the fallback. S-2 at BOM
        // SOLVENT's 2.00 and SP-1, SP-2 at the SPENT line's 2.00 give 180 c_S = 200.00 + 160.00 and 144 c_SP = 160.00 +
        // 128.00, so c = 2.00 and no member line changes; MO-51's pool 160.00 + 30.00 − 160.00 = 30.00 goes to 4059.
        var h = CycHarness();
        var docs = Cyc(h);

        var result = SettleSimulated(h, Solvent, Dec26, useFixedValues: true);

        var cycle = CycleOf(h.Kernel, Solvent, Dec26)!;
        Assert.Equal((CycleBasis.Fixed, (CycleFixedReason?)CycleFixedReason.Requested), (cycle.Basis, cycle.FixedReason));
        Assert.Equal(new[] { "2/1", "2/1" }, cycle.Solution.Select(s => s.UnitCostFraction).ToArray());
        Assert.Equal(N((Wip, docs.Mo51, -30.00m)), NetByRef(result, Wip));
        Assert.Equal(30.00m, result.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null && l.Account == CostDifference).Sum(l => l.Amount.Amount));
        Assert.Equal((160.00m, 160.00m, 128.00m), (OutputValue(h.Kernel, docs.Mo51, Solvent), OutputValue(h.Kernel, docs.Mo50, Spent), OutputValue(h.Kernel, docs.Mo52, Spent)));
        Assert.Equal(0.00m, WipOf(h.Kernel, docs.Mo51));
        var row = Assert.Single(await Cycles(h.Kernel, Dec26));
        Assert.Equal((CycleStatus.Settled, (CycleBasis?)CycleBasis.Fixed), (row.Status, row.Basis));
    }

    [Theory]
    [InlineData(null, "5/2", 200.00, 160.00, 70.00)]
    [InlineData(2.00, "2/1", 160.00, 128.00, 30.00)]
    public void The_outputs_provisional_unit_cost_wins_and_the_versions_is_the_default(double? spentLine, string spentFraction, double sp1, double sp2, double toCostDifference)
    {
        // Erratum E64: BOM COATING carries provisionalUnitCost 2.50 on the version. Without the SPENT line's own value the
        // fallback takes the version's 2.50: SP-1 200.00, SP-2 160.00, 144 c_SP = 360.00 gives 5/2, MO-51's pool
        // 200.00 + 30.00 − 160.00 = 70.00 goes to 4059. With the line's 2.00 the line wins: 2/1, 160.00, 128.00, 30.00.
        var h = CycHarness(new CycGivens(SpentProvisional: (decimal?)spentLine, CoatingVersionProvisional: 2.50m));
        var docs = Cyc(h);

        var result = SettleSimulated(h, Solvent, Dec26, useFixedValues: true);

        var spent = Assert.Single(CycleOf(h.Kernel, Solvent, Dec26)!.Solution, s => s.ItemNo == Spent);
        Assert.Equal(spentFraction, spent.UnitCostFraction);
        Assert.Equal(((decimal)sp1, (decimal)sp2), (OutputValue(h.Kernel, docs.Mo50, Spent), OutputValue(h.Kernel, docs.Mo52, Spent)));
        Assert.Equal((decimal)toCostDifference, result.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null && l.Account == CostDifference).Sum(l => l.Amount.Amount));
        Assert.Equal(160.00m, OutputValue(h.Kernel, docs.Mo51, Solvent));
    }

    [Fact]
    public async Task MF218_by_product_credits_larger_than_the_cost_make_the_unit_cost_negative()
    {
        // [SCENARIO] MF218: MO-51 also outputs WATER 1 at 300.00; 180 c = 200.00 + 80 c − 270.00 gives c = −0.70.
        var h = CycHarness(new CycGivens(WaterByProduct: true));
        var docs = Cyc(h, new CycRun(Mo51Batches: true));
        Assert.Equal((160.00m, 300.00m, -270.00m), (OutputValue(h.Kernel, docs.Mo51, Solvent), OutputValue(h.Kernel, docs.Mo51, Water), WipOf(h.Kernel, docs.Mo51)));

        var error = Refused(h, Solvent, Dec26, "cost.cycle-negative-cost");

        Assert.Equal("cycleKey", error.Field);
        Assert.Equal((Solvent, Plant), (Arg(error, "item"), Arg(error, "location")));
        Assert.Equal(-0.700000m, Num(Arg(error, "unitCost")));
        Assert.Equal("cost.settle-cycle", error.Suggestion?.Command);
        Assert.Equal(CycleStatus.Negative, Assert.Single(await Cycles(h.Kernel, Dec26)).Status);
        h.Run(new ClosePeriod(Id(), Nov(1)));
        Assert.Equal("negative", Arg(CycleBlocker(h.Refuse(new ClosePeriod(Id(), Dec(1)))), "reason"));
    }

    [Fact]
    public void MF218_with_fixed_values_the_unit_costs_stay_provisional_and_the_negative_pool_goes_to_4059()
    {
        // [SCENARIO] MF218 (useFixedValues: true): 180 c_S = 360.00, 144 c_SP = 288.00; MO-51's −270.00 to 4059 on 31 Dec.
        var h = CycHarness(new CycGivens(WaterByProduct: true));
        var docs = Cyc(h, new CycRun(Mo51Batches: true));

        var result = SettleSimulated(h, Solvent, Dec26, useFixedValues: true);

        Assert.Equal(N((Wip, docs.Mo51, 270.00m)), NetByRef(result, Wip, InventoryAccount));
        Assert.Equal(-270.00m, result.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null && l.Account == CostDifference).Sum(l => l.Amount.Amount));
        Assert.All(result.JournalEntries, e => Assert.Equal(Dec(31), e.PostingDate));
        var cycle = CycleOf(h.Kernel, Solvent, Dec26)!;
        Assert.Equal((CycleBasis.Fixed, (CycleFixedReason?)CycleFixedReason.Negative), (cycle.Basis, cycle.FixedReason));
        Assert.Equal(new[] { "2/1", "2/1" }, cycle.Solution.Select(s => s.UnitCostFraction).ToArray());
        Assert.Equal(0.00m, WipOf(h.Kernel, docs.Mo51));
        Assert.Equal((160.00m, 128.00m), (OutputValue(h.Kernel, docs.Mo50, Spent), OutputValue(h.Kernel, docs.Mo52, Spent)));
        Assert.Equal(128.00m, Inv(h.Kernel, Spent));
    }

    [Fact]
    public void MF218_without_the_SPENT_lines_provisional_unit_cost_the_fallback_refuses_fixed_value_missing()
    {
        // [SCENARIO] MF218: the fallback's only refusal.
        var h = CycHarness(new CycGivens(WaterByProduct: true, SpentProvisional: null));
        Cyc(h, new CycRun(Mo51Batches: true));

        var error = Refused(h, Solvent, Dec26, "cost.cycle-fixed-value-missing", useFixedValues: true);

        Assert.Equal("cycleKey", error.Field);
        Assert.Equal((Spent, Plant), (Arg(error, "item"), Arg(error, "location")));
        Assert.Equal("bom.save-version", error.Suggestion?.Command);
    }

    [Fact]
    public async Task MF262_an_unsettled_earlier_period_is_refused_and_the_fallback_returns_to_solved_once_it_is_settled()
    {
        // [SCENARIO] MF262: steps 1–2 in November, steps 3–5 in December; November open and not settled.
        var reference = CycHarness();
        Cyc(reference, new CycRun(StepsOneTwoInNovember: true));
        reference.Run(Settle(Solvent, Nov26));
        reference.Run(Settle(Solvent, Dec26));

        var h = CycHarness();
        Cyc(h, new CycRun(StepsOneTwoInNovember: true));

        var error = Refused(h, Solvent, Dec26, "cost.cycle-previous-unsettled");
        Assert.Equal("period", error.Field);
        Assert.Equal(Nov26, Arg(error, "period"));
        Assert.Equal("cost.settle-cycle", error.Suggestion?.Command);
        Assert.Contains(await Cycles(h.Kernel, Dec26), r => r.CycleKey == Solvent && r.Status == CycleStatus.Previous);

        SettleSimulated(h, Solvent, Dec26, useFixedValues: true);
        var fixedRun = CycleOf(h.Kernel, Solvent, Dec26)!;
        Assert.Equal((CycleBasis.Fixed, (CycleFixedReason?)CycleFixedReason.Previous), (fixedRun.Basis, fixedRun.FixedReason));

        // The worker on 1 Jan: November first, which makes December stale; December returns to solved.
        h.Today = Jan(1);
        h.Quiesce();

        Assert.Equal(CycleBasis.Solved, CycleOf(h.Kernel, Solvent, Nov26)!.Basis);
        var december = CycleOf(h.Kernel, Solvent, Dec26)!;
        Assert.Equal((CycleBasis.Solved, (CycleFixedReason?)null), (december.Basis, december.FixedReason));
        Assert.Equal(reference.Values(), h.Values());
        var attempts = h.CycleAttempts.Where(a => a.Outcome == CostBatchOutcome.Committed).Select(a => a.Period).ToArray();
        Assert.Equal(Nov26, attempts[0]);
    }

    [Fact]
    public void MF263_a_credit_bigger_than_the_stream_is_negative_and_the_fallback_floors_it_at_zero()
    {
        // [SCENARIO] MF263: MF219 settled (c 2.48), December closed; 3 Jan GR-54 SOLVENT 1 l × 0.50; 8 Jan V4 credits the 18.00.
        var h = CycHarness();
        var docs = Cyc(h);
        h.Run(Settle(Solvent, Dec26));
        h.Run(ChargeInvoice(V4, "V4-50", Dec(20), docs.Gr50, 1, 18.00m));
        h.Run(Settle(Solvent, Dec26));
        Assert.Equal("62/25", CycleStreamOf(h.Kernel, Solvent, Plant, Dec26)!.UnitCostFraction);
        CloseThrough(h, Dec(1));
        var po = No(h.Run(Po(V1, Jan(3), Plant, PoLine(Solvent, 1m, 0.50m))), "PO");
        h.Run(IssuePo(po));
        h.Run(Receive(po, Jan(3), RcLine(1, 1m, "S-6")));

        h.Run(ChargeCredit(V4, "V4-CM1", Jan(8), docs.Gr50, 1, 18.00m));

        // The credit's provisional share round(−18.00 × 1 / 100) = −0.18.
        Assert.Equal(-17.82m, Balance(h.Kernel, PriceDifference, Vendor(V4)));
        Assert.Equal(0.32m, Inv(h.Kernel, Solvent));

        var error = Refused(h, Solvent, Jan27, "cost.cycle-negative-cost");
        Assert.Equal((Solvent, Plant), (Arg(error, "item"), Arg(error, "location")));
        Assert.Equal(-17.500000m, Num(Arg(error, "unitCost")));

        var result = SettleSimulated(h, Solvent, Jan27, useFixedValues: true);

        var lines = result.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null).ToArray();
        Assert.Equal(17.82m, lines.Where(l => l.Account == PriceDifference && l.Party == Vendor(V4)).Sum(l => l.Amount.Amount));
        Assert.Equal(-0.32m, lines.Where(l => l.Account == InventoryAccount && l.Stock == new StockRef(Solvent, Plant)).Sum(l => l.Amount.Amount));
        Assert.Equal(-17.50m, lines.Where(l => l.Account == Adjustment).Sum(l => l.Amount.Amount));
        Assert.All(result.JournalEntries, e => Assert.Equal(Jan(31), e.PostingDate));
        Assert.Equal((0.00m, 0.00m), (Inv(h.Kernel, Solvent), Balance(h.Kernel, PriceDifference, Vendor(V4))));
        var solvent = CycleStreamOf(h.Kernel, Solvent, Plant, Jan27)!;
        Assert.Equal(("0/1", 0m, true, 0.00m), (solvent.UnitCostFraction, solvent.UnitCost, solvent.Floored, solvent.ClosingValue));
        Assert.Equal("62/25", CycleStreamOf(h.Kernel, Spent, Plant, Jan27)!.UnitCostFraction);
        var cycle = CycleOf(h.Kernel, Solvent, Jan27)!;
        Assert.Equal((CycleBasis.Fixed, (CycleFixedReason?)CycleFixedReason.Negative), (cycle.Basis, cycle.FixedReason));
        EveryEntryBalances(h.Kernel);
    }

    [Fact]
    public void MF265_a_stale_fixed_settlement_is_rerun_on_the_fixed_basis_until_a_person_switches_it()
    {
        // [SCENARIO] MF265
        var (h, mo70, mo71) = Mf217();
        h.Run(Settle(Solvent, Dec26, useFixedValues: true));
        var fingerprint = CycleOf(h.Kernel, Solvent, Dec26)!.Fingerprint;
        h.Today = Jan(1);

        h.Run(Time(mo71, Dec(20), Op(10, 1m)));

        var cycle = CycleOf(h.Kernel, Solvent, Dec26)!;
        Assert.NotEqual(fingerprint, cycle.Fingerprint);
        Assert.Equal((CycleBasis.Fixed, (CycleFixedReason?)CycleFixedReason.Singular), (cycle.Basis, cycle.FixedReason));
        Assert.Equal((200.00m, 200.00m), (OutputValue(h.Kernel, mo70, Solvent), OutputValue(h.Kernel, mo71, Spent)));
        Assert.Equal(30.00m, OutputValue(h.Kernel, mo71, Coating));
        Assert.Equal(0.00m, Balance(h.Kernel, CostDifference));
        Assert.Equal(0.00m, WipOf(h.Kernel, mo71));

        Refused(h, Solvent, Dec26, "cost.cycle-singular", useFixedValues: false);

        Assert.Equal(CycleBasis.Fixed, CycleOf(h.Kernel, Solvent, Dec26)!.Basis);
    }
}
