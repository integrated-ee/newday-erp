using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// G-V, Villem's case (section 8, "A worked example"): five machines built over four months, each with its own controller,
/// sold as they are finished. MF91–MF96, MF177, MF179, MF185. M's BOM and routing V2 carry the abnormal-loss tolerances of
/// choice C8.
/// </summary>
public sealed class VillemCaseTests
{
    private static readonly string[] Serials = ["SN-1", "SN-2", "SN-3", "SN-4", "SN-5"];

    private static readonly string[] VarianceAccounts = [MaterialUsage, MaterialCost, LabourRate, LabourEfficiency, MachineRate, MachineEfficiency, OverheadVariance, SubcontractingVariance, CostDifference];

    private static ManufacturingHarness Harness() => NewHarness(MTolerances());

    private static decimal[] UnitValues(InMemoryKernel kernel, string order, params string[] serials) =>
        [.. serials.Select(s => OutputLine(kernel, order, s).Attributed.Total)];

    internal static bool HasNumber(string text, decimal value) =>
        text.Contains(value.ToString("0.00", CultureInfo.InvariantCulture), StringComparison.Ordinal)
        || text.Contains(value.ToString("#,##0.00", CultureInfo.InvariantCulture), StringComparison.Ordinal);

    [Fact]
    public async Task MF91_November_closes_with_the_unattributed_shared_cost_in_WIP()
    {
        // [SCENARIO] MF91
        var h = Harness();
        var docs = GV(h, throughStep: 5);

        Assert.Equal(1280.01m, WipOf(h.Kernel, docs.Order));
        var row = Assert.Single(await All<ProductionWipRow>(h.Kernel, ProductionReadNames.Wip), r => r.OrderNo == docs.Order);
        Assert.Equal((1800.01m, 520.00m, 1280.01m, false), (row.Charged, row.Attributed, row.Wip, row.CostPending));
        Assert.Equal(520.00m, Cogs1(h.Kernel));

        Assert.Single(Emitted<PeriodClosed>(h.Run(new ClosePeriod(Id(), Nov1))));
    }

    [Fact]
    public void MF92_later_shared_cost_revalues_the_sold_units_layer_and_forwards_it_to_COGS()
    {
        // [SCENARIO] MF92
        var h = Harness();
        var docs = GV(h, throughStep: 5);
        var after = LastSequence(h.Kernel);

        GV(h, throughStep: 6, docs: docs, fromStep: 6);

        // MO-10: 1530 +120.00 / 1520 −120.00; MACHINE/PLANT forwards SN-1's R +120.00 to its shipment: 4010 +120.00, 1530 −120.00.
        Assert.Equal(Sorted([L(Cogs, 120.00m, party: Customer(C1)), L(Wip, -120.00m)]), CaNetSince(h.Kernel, after));
        var lines = CaEntries(h.Kernel).Where(e => e.Sequence > after).SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null).ToArray();
        Assert.Contains(lines, l => l.Account == FinishedGoods && l.Amount.Amount == 120.00m && l.Stock == new StockRef(M, Plant));
        Assert.Contains(lines, l => l.Account == FinishedGoods && l.Amount.Amount == -120.00m && l.Stock == new StockRef(M, Plant));
        Assert.All(CaEntries(h.Kernel).Where(e => e.Sequence > after), e => Assert.Equal(Dec(10), e.Entry.PostingDate));
        Assert.Equal(640.00m, Cogs1(h.Kernel));
        var layer = Layer(h.Kernel, M, Plant, docs.OutputVersions["SN-1"])!;
        Assert.Equal((120.00m, 0m), (layer.Revaluation, layer.RevaluationLeft));
    }

    [Fact]
    public void MF93_the_end_state_every_unit_carries_its_own_cost_plus_an_equal_share()
    {
        // [SCENARIO] MF93
        var h = Harness();
        var docs = GV(h);

        Assert.Equal(new[] { 850.00m, 900.00m, 850.01m, 950.00m, 850.00m }, UnitValues(h.Kernel, docs.Order, Serials));
        Assert.Equal(850.00m + 900.00m + 850.01m, Cogs1(h.Kernel));
        Assert.Equal(950.00m + 850.00m, StockBalance(h.Kernel, FinishedGoods, M, Plant));
        Assert.Equal(4400.01m, UnitValues(h.Kernel, docs.Order, Serials).Sum());
        Assert.Equal(4400.01m, CostOf(h.Kernel, docs.Order)!.Charged);
        Assert.Equal(0m, WipOf(h.Kernel, docs.Order));
        Assert.Equal(0m, CostOf(h.Kernel, docs.Order)!.AbnormalLoss);
    }

    [Fact]
    public void MF94_workers_stopped_from_step_6_to_16_reach_the_same_cents_with_fewer_entries()
    {
        // [SCENARIO] MF94
        var running = Harness();
        var a = GV(running);

        var stopped = Harness();
        var b = GV(stopped, throughStep: 5);
        stopped.Stop();
        GV(stopped, throughStep: 16, docs: b, fromStep: 6);
        stopped.Start();
        GV(stopped, throughStep: 17, docs: b, fromStep: 17);

        Assert.Equal(UnitValues(running.Kernel, a.Order, Serials), UnitValues(stopped.Kernel, b.Order, Serials));
        Assert.Equal(Cogs1(running.Kernel), Cogs1(stopped.Kernel));
        Assert.Equal(running.Values(), stopped.Values());
        Assert.True(CaEntries(stopped.Kernel).Length < CaEntries(running.Kernel).Length, "Batched costing makes fewer CA entries.");
    }

    [Fact]
    public void MF95_equivalent_units_share_total_first_then_split_by_element()
    {
        // [SCENARIO] MF95
        var h = Harness();
        var progress = new Dictionary<int, (DateOnly, decimal)> { [4] = (Nov(20), 0.25m), [8] = (Dec(15), 0.5m), [12] = (Jan(25), 0.5m) };

        var docs = GV(h, throughStep: 4, sharing: ProductionSharing.EquivalentUnits, progress: progress);
        var sn1 = OutputLine(h.Kernel, docs.Order, "SN-1");
        Assert.Equal((800.01m, 500.01m, 300.00m), (sn1.Shared.Total, sn1.Shared.Material, sn1.Shared.Labour));

        GV(h, throughStep: 8, sharing: ProductionSharing.EquivalentUnits, docs: docs, fromStep: 5, progress: progress);
        sn1 = OutputLine(h.Kernel, docs.Order, "SN-1");
        var sn2 = OutputLine(h.Kernel, docs.Order, "SN-2");
        Assert.Equal((628.57m, 285.72m, 342.85m), (sn1.Shared.Total, sn1.Shared.Material, sn1.Shared.Labour));
        Assert.Equal((628.58m, 285.72m, 342.86m), (sn2.Shared.Total, sn2.Shared.Material, sn2.Shared.Labour));

        GV(h, throughStep: 12, sharing: ProductionSharing.EquivalentUnits, docs: docs, fromStep: 9, progress: progress);
        var shares = new[] { "SN-1", "SN-2", "SN-3", "SN-4" }.Select(s => OutputLine(h.Kernel, docs.Order, s).Shared).ToArray();
        Assert.Equal(new[] { 622.22m, 622.23m, 622.22m, 622.23m }, shares.Select(s => s.Total).ToArray());
        Assert.Equal(new[] { 222.22m, 222.23m, 222.22m, 222.23m }, shares.Select(s => s.Material).ToArray());
        Assert.All(shares, s => Assert.Equal(400.00m, s.Labour));
        Assert.Equal(311.11m, CostOf(h.Kernel, docs.Order)!.SharedPool.Total - shares.Sum(s => s.Total));

        GV(h, sharing: ProductionSharing.EquivalentUnits, docs: docs, fromStep: 13, progress: progress);
        Assert.Equal(new[] { 850.00m, 900.00m, 850.01m, 950.00m, 850.00m }, UnitValues(h.Kernel, docs.Order, Serials));
    }

    [Fact]
    public async Task MF96_a_standard_machine_goes_in_at_820_and_the_variance_is_settled_per_period()
    {
        // [SCENARIO] MF96
        var h = Harness();
        decimal VarianceNet(ExecutionResult r) => NetOf(r, VarianceAccounts).Sum(l => l.Amount);

        var docs = GV(h, throughStep: 4, item: Ms);
        var row = Assert.Single(await All<ProductionUnitCostRow>(h.Kernel, ProductionReadNames.UnitCosts, F(("orderNo", docs.Order))));
        Assert.Equal((520.00m, 820.00m, -300.00m), (row.Attributed, row.Standard, row.Variance));
        Assert.Equal(new[] { (VarianceType.LabourEfficiency, -300.00m) }, row.Variances!.Where(v => v.Amount != 0m).Select(v => (v.Type, v.Amount)).ToArray());

        GV(h, throughStep: 5, item: Ms, docs: docs, fromStep: 5);
        var november = h.Run(SettleVariances(docs.Order, Nov1));
        Assert.Equal(-300.00m, VarianceNet(november));
        Assert.All(november.JournalEntries, e => Assert.Equal(Nov(30), e.PostingDate));

        GV(h, throughStep: 9, item: Ms, docs: docs, fromStep: 6);
        var december = h.Run(SettleVariances(docs.Order, Dec1));
        Assert.Equal(120.00m - 130.00m, VarianceNet(december));
        Assert.All(december.JournalEntries, e => Assert.Equal(Dec(31), e.PostingDate));

        GV(h, throughStep: 12, item: Ms, docs: docs, fromStep: 10);
        var january = h.Run(SettleVariances(docs.Order, new DateOnly(2027, 1, 1)));
        Assert.Equal(120.00m + 120.00m - 59.99m + 40.00m, VarianceNet(january));
        Assert.All(january.JournalEntries, e => Assert.Equal(Jan(31), e.PostingDate));

        GV(h, item: Ms, docs: docs, fromStep: 13);

        var units = Serials.Select(s => OutputLine(h.Kernel, docs.Order, s)).ToArray();
        Assert.Equal(new[] { 30.00m, 80.00m, 30.01m, 130.00m, 30.00m }, units.Select(u => u.Variances.Sum(v => v.Amount)).ToArray());
        Assert.Equal(50.00m, Variance(units[1], VarianceType.MaterialCost));
        Assert.Equal(30.00m, Variance(units[1], VarianceType.LabourEfficiency));
        Assert.Equal(300.01m, VarianceAccounts.Sum(a => Balance(h.Kernel, a)));
        Assert.Equal(3 * 820.00m, Cogs1(h.Kernel));
        Assert.Equal(2 * 820.00m, StockBalance(h.Kernel, FinishedGoods, Ms, Plant));
        Assert.Equal(0m, WipOf(h.Kernel, docs.Order));
        // The February settlement came with the close (at once), dated 28 Feb.
        Assert.Contains(CaEntries(h.Kernel), e => e.Entry.PostingDate == Feb(28) && e.Entry.Lines.Any(l => VarianceAccounts.Contains(l.Account)));
    }

    [Fact]
    public async Task MF177_unit_costs_after_step_12()
    {
        // [SCENARIO] MF177
        var h = Harness();
        var docs = GV(h, throughStep: 12);

        var rows = (await All<ProductionUnitCostRow>(h.Kernel, ProductionReadNames.UnitCosts, F(("orderNo", docs.Order)))).OrderBy(r => r.Serial, StringComparer.Ordinal).ToArray();

        Assert.Equal(
            new[]
            {
                ("SN-1", 200.00m, 560.00m, 760.00m, false), ("SN-2", 250.00m, 560.00m, 810.00m, false),
                ("SN-3", 200.00m, 560.01m, 760.01m, true), ("SN-4", 300.00m, 560.00m, 860.00m, true),
            },
            rows.Select(r => (r.Serial!, r.Direct, r.Shared, r.Attributed, r.OnHand)).ToArray());
        Assert.Equal((docs.Shipments["SN-1"], (Guid?)C1), (rows[0].ShipmentNo, rows[0].CustomerId));
        Assert.Equal((docs.Shipments["SN-2"], (Guid?)C1), (rows[1].ShipmentNo, rows[1].CustomerId));
        Assert.Null(rows[2].ShipmentNo);
        Assert.Equal(560.00m, WipOf(h.Kernel, docs.Order));
    }

    [Fact]
    public async Task MF179_explain_of_the_forwarded_COGS_line_names_the_revaluation_and_the_take()
    {
        // [SCENARIO] MF179
        var h = Harness();
        var docs = GV(h, throughStep: 6);
        var entry = CaEntries(h.Kernel).Single(e => e.Entry.Lines.Any(l => l.Ledger is null && l.Account == Cogs && l.Amount.Amount == 120.00m));
        var index = entry.Entry.Lines.Select((l, i) => (l, i)).Single(x => x.l.Ledger is null && x.l.Account == Cogs).i;

        var explanation = await h.Kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new JournalLineTarget(entry.Sequence, index)), Ct);

        var line = Assert.Single(Assert.Single(explanation!.Entries).Lines);
        var text = string.Join(" | ", line.Facts.Select(f => f.Value));
        Assert.Contains(docs.Order, text, StringComparison.Ordinal);
        Assert.Contains("SN-1", text, StringComparison.Ordinal);
        Assert.Contains(docs.Shipments["SN-1"], text, StringComparison.Ordinal);
        Assert.True(HasNumber(text, 1600.01m) && HasNumber(text, 2200.01m), $"The facts name the shared pool before and after: {text}");
        Assert.All(line.Facts, f => Assert.False(string.IsNullOrWhiteSpace(f.Label)));
    }

    [Fact]
    public async Task MF185_cogs_adjustments_flag_earlier_sales_and_the_income_statement_can_split_them()
    {
        // [SCENARIO] MF185
        var h = Harness();
        var docs = GV(h, throughStep: 9);

        var rows = await All<CogsAdjustmentRow>(h.Kernel, InventoryM2ReadNames.CogsAdjustments, F(("from", "2026-12-01"), ("to", "2026-12-31")));

        var earlier = Assert.Single(rows, r => r.EarlierSale);
        Assert.Equal((120.00m, Cogs, docs.Shipments["SN-1"], Nov(25), (Guid?)C1, M), (earlier.Amount, earlier.Account, earlier.ShipmentNo, earlier.ShipmentDate, earlier.CustomerId, earlier.ItemNo));
        Assert.DoesNotContain(rows, r => !r.EarlierSale && r.ShipmentNo == docs.Shipments["SN-1"]);
        var decemberCogs = h.Kernel.Journal.Where(e => e.Entry.PostingDate >= Dec(1) && e.Entry.PostingDate <= Dec(31)).SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && l.Account == Cogs).ToArray();
        Assert.Equal(690.00m + 120.00m, decemberCogs.Sum(l => l.Amount.Amount));
        Assert.Equal(120.00m, decemberCogs.Where(l => l.EarlierSale).Sum(l => l.Amount.Amount));
        Assert.Equal(690.00m, decemberCogs.Where(l => !l.EarlierSale).Sum(l => l.Amount.Amount));
    }
}
