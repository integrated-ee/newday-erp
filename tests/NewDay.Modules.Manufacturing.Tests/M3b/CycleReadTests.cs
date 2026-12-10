using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.CycData;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// The reads <c>cost.cycles</c> and <c>cost.cycle</c>, standard items cutting a loop (MF223) and explain of a cycle
/// settlement line (the <c>cost-cycle/…</c>, <c>cost-cycle-stream/…</c> and <c>cost-cycle-order/…</c> records it names).
/// </summary>
public sealed class CycleReadTests
{
    [Fact]
    public async Task Cost_cycles_shows_settled_then_stale_after_a_late_cost()
    {
        var h = CycHarness();
        var docs = Cyc(h);
        h.Run(Settle(Solvent, Dec26));

        var settled = Assert.Single(await Cycles(h.Kernel, Dec26));
        Assert.Equal((Solvent, CycleStatus.Settled, (CycleBasis?)CycleBasis.Solved), (settled.CycleKey, settled.Status, settled.Basis));
        Assert.Empty(await Cycles(h.Kernel, Nov26));

        h.Run(ChargeInvoice(V4, "V4-50", Dec(20), docs.Gr50, 1, 18.00m));

        Assert.Equal(CycleStatus.Stale, Assert.Single(await Cycles(h.Kernel, Dec26)).Status);
    }

    [Fact]
    public async Task Cost_cycle_shows_each_member_streams_equation_solution_and_settled_values()
    {
        // MF212 through the read: Q_SOLVENT = 180, K 200.00 plus MO-51's 80 × c_SPENT + 30.00; Q_SPENT = 144, K 0 plus
        // 80 × c_SOLVENT (MO-50) + 64 × c_SOLVENT (MO-52); both 23/10.
        var h = CycHarness();
        var docs = Cyc(h);
        h.Run(Settle(Solvent, Dec26));

        var rows = await CycleSystem(h.Kernel, Solvent, Dec26);

        var solvent = Assert.Single(rows, r => r.Kind == "stream" && r.ItemNo == Solvent);
        Assert.Equal((Plant, 180m, 200.00m, "23/10", 2.300000m, 0.00m, 0.00m, false), (solvent.LocationCode, solvent.Quantity, solvent.KnownValue, solvent.UnitCostFraction, solvent.UnitCost, solvent.StartValue, solvent.ClosingValue, solvent.DroppedOut));
        Assert.Contains(Spent, solvent.Terms, StringComparison.Ordinal);
        Assert.Contains(docs.Mo51, solvent.Terms, StringComparison.Ordinal);
        var spent = Assert.Single(rows, r => r.Kind == "stream" && r.ItemNo == Spent);
        Assert.Equal((144m, 0.00m, "23/10", 147.20m), (spent.Quantity, spent.KnownValue, spent.UnitCostFraction, spent.ClosingValue));
        Assert.Contains(docs.Mo50, spent.Terms, StringComparison.Ordinal);
        Assert.Contains(docs.Mo52, spent.Terms, StringComparison.Ordinal);
        var mo51 = Assert.Single(rows, r => r.Kind == "order" && r.OrderNo == docs.Mo51 && r.ItemNo == Solvent);
        Assert.Equal(214.00m, mo51.Value);
    }

    [Fact]
    public async Task MF223_a_standard_SOLVENT_cuts_the_loop_no_settlement_is_needed_and_the_read_shows_its_actual_cost()
    {
        // [SCENARIO] MF223
        var h = CycHarness(new CycGivens(SolventStandard: true));
        var docs = Cyc(h);
        var k = h.Kernel;

        AssertNetOn(k, docs.Gr50, [InventoryAccount], L(InventoryAccount, 220.00m, Solvent, Plant));
        Assert.Equal(-20.00m, Net(k, docs.Gr50, Ppv).Sum(l => l.Amount));
        Assert.Equal((220.00m, 176.00m, 194.00m), (ConsumedValue(k, docs.Mo50, Solvent), OutputValue(k, docs.Mo50, Spent), OutputValue(k, docs.Mo50, Coating)));
        Assert.Equal((176.00m, 206.00m), (ConsumedValue(k, docs.Mo51, Spent), CostOf(k, docs.Mo51)!.Charged));
        var output = Assert.Single(CostOf(k, docs.Mo51)!.Outputs, o => !o.Reversed);
        Assert.Equal(176.00m, output.StandardCredit?.Total);
        Assert.Equal(30.00m, output.Variances.Sum(v => v.Amount));
        Assert.Equal(0.00m, Inv(k, Solvent));
        Assert.Equal((176.00m, 140.80m, 155.20m), (ConsumedValue(k, docs.Mo52, Solvent), OutputValue(k, docs.Mo52, Spent), OutputValue(k, docs.Mo52, Coating)));
        Assert.Null(GraphRow(k, Solvent)!.Cycle);
        Assert.Null(GraphRow(k, Spent)!.Cycle);
        Assert.Empty(await Cycles(k, Dec26));

        var loop = Assert.Single(await CycleSystem(k, Solvent, Dec26), r => r.Kind == "loop");
        Assert.Equal((Solvent, 2.300000m, 2.200000m, 10.00m), (loop.ItemNo, loop.UnitCost, loop.StandardUnitCost, loop.Variance));
        Refused(h, Solvent, Dec26, "cost.cycle-not-found");

        h.Run(new ClosePeriod(Id(), Nov(1)));
        h.Run(SettleVariances(docs.Mo51, Dec(1)));
        var close = h.Run(new ClosePeriod(Id(), Dec(1)));
        Assert.DoesNotContain(close.Errors, e => e.Code == "cost.cycle-unsettled");
    }

    [Fact]
    public async Task Explain_of_a_settlement_line_names_the_cycle_the_period_the_unit_cost_and_the_quantity()
    {
        // "Read models", Explain: a cycle settlement line names the cycle, the period, c_s (fraction and round6) and the
        // line's quantity and cumulative position; a cycle output line also the order's cost terms.
        var h = CycHarness();
        var docs = Cyc(h);
        var result = h.Run(Settle(Solvent, Dec26));
        var documentNo = result.JournalEntries[0].DocumentNo;
        var entry = h.Kernel.Journal.Single(e => e.Entry.DocumentNo == documentNo);

        async Task<string> ExplainAsync(Func<JournalLine, bool> pick)
        {
            var index = entry.Entry.Lines.Select((l, i) => (l, i)).First(x => x.l.Ledger is null && pick(x.l)).i;
            var explanation = await h.Kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new JournalLineTarget(entry.Sequence, index)), Ct);
            var line = Assert.Single(Assert.Single(explanation!.Entries).Lines);
            Assert.All(line.Facts, f => Assert.False(string.IsNullOrWhiteSpace(f.Label)));
            return string.Join(" | ", line.Facts.Select(f => f.Value));
        }

        var spent = await ExplainAsync(l => l.Account == InventoryAccount && l.Stock == new StockRef(Spent, Plant));
        foreach (var token in new[] { Solvent, Dec26, "23/10", "2.300000", "80", "64" })
        {
            Assert.Contains(token, spent, StringComparison.Ordinal);
        }

        var output = await ExplainAsync(l => l.Account == Wip && l.CostObject == ProductionRef(docs.Mo51));
        foreach (var token in new[] { Solvent, Dec26, docs.Mo51, "30.00", "23/10" })
        {
            Assert.Contains(token, output, StringComparison.Ordinal);
        }
    }
}
