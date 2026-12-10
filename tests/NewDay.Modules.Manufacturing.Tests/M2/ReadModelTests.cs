using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using ProductionWebKit = NewDay.Modules.Manufacturing.Tests.ProductionWeb.ProductionWebKit;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>The production reads (section 12): MF175, MF176, MF178, MF180–MF183.</summary>
public sealed class ReadModelTests
{
    [Fact]
    public async Task MF175_the_production_order_record_shows_components_operations_outputs_and_WIP()
    {
        // [SCENARIO] MF175
        var h = NewHarness();
        var docs = GMo1(h);

        // production-web.md (#517) reshapes the production-order view: it is read by wire name (Tests that change).
        var view = await ProductionWebKit.RecordAsync(h.Kernel, ProductionReadNames.Order, docs.Order, Dec(1));

        Assert.Equal((docs.Order, T, "released"), (ProductionWebKit.Txt(view, "no"), ProductionWebKit.Txt(view, "itemNo"), ProductionWebKit.Txt(view, "status")));
        Assert.Equal(
            new[] { (B, 40m, 42m, 168.00m), (Sw, 160m, 160m, 16.00m), (R, 5m, 5m, 40.00m) },
            ProductionWebKit.Arr(view, "components").Select(c => (ProductionWebKit.Txt(c, "itemNo"), ProductionWebKit.Num(c, "expectedQuantity"), ProductionWebKit.Num(c, "consumedQuantity"), ProductionWebKit.Num(c, "value"))).ToArray());
        Assert.Equal(
            new[] { ("10", Cnc, 3.0m, 3.5m), ("20", Assy, 5.0m, 5.5m) },
            ProductionWebKit.Arr(view, "operations").Select(o => (o["operationNo"]!.ToJsonString(), ProductionWebKit.Txt(o, "workCenterCode"), ProductionWebKit.Num(o, "expectedHours"), ProductionWebKit.Num(o, "actualHours"))).ToArray());
        // The outputs grid is the plan per output line (spec "Lines", PW20); the lot is in produced, the cost in
        // costByElement and the variances in the record's variances grid.
        var output = Assert.Single(ProductionWebKit.Arr(view, "outputs"));
        Assert.Equal((T, "main", 10m, 10m), (ProductionWebKit.Txt(output, "itemNo"), ProductionWebKit.Txt(output, "role"), ProductionWebKit.Num(output, "plannedQuantity"), ProductionWebKit.Num(output, "outputQuantity")));
        var produced = Assert.Single(ProductionWebKit.Arr(view, "produced"));
        Assert.Equal((T, "T-1", 10m), (ProductionWebKit.Txt(produced, "itemNo"), ProductionWebKit.Txt(produced, "lot"), ProductionWebKit.Num(produced, "quantity")));
        Assert.Equal(761.33m, ProductionWebKit.Arr(view, "costByElement").Sum(e => ProductionWebKit.Num(e, "attributed")));
        Assert.Equal(
            new[] { 8.00m, 2.00m, 11.00m, 30.00m, 0m, 25.00m, 10.63m, 0m },
            new[] { "material-usage", "material-cost", "labour-rate", "labour-efficiency", "machine-rate", "machine-efficiency", "overhead", "subcontracting" }
                .Select(t => ProductionWebKit.Num(Assert.Single(ProductionWebKit.Arr(view, "variances"), v => ProductionWebKit.Txt(v, "type") == t), "amount")).ToArray());
        // The old element view's 0 is now Σ costByElement.remaining; wip is the ledger side, as production.wip (86.63 before
        // November's variances are settled, PW20).
        Assert.Equal(0m, ProductionWebKit.Arr(view, "costByElement").Sum(e => ProductionWebKit.Num(e, "remaining")));
        Assert.Equal(86.63m, ProductionWebKit.Num(view, "wip"));
        Assert.Equal(
            new[] { docs.Consumption, docs.Time, docs.Output },
            (await ProductionWebKit.RowsAsync(h.Kernel, "production.posting-list", Dec(1), ProductionWebKit.Request(ProductionWebKit.Filters(("orderNo", docs.Order)), sort: "postingDate"))).Select(r => ProductionWebKit.Txt(r, "no")).ToArray());
    }

    [Fact]
    public async Task MF176_the_wip_read_totals_equal_the_ledger_per_order_and_overall()
    {
        // [SCENARIO] MF176
        var h = NewHarness(MTolerances());
        var v = GV(h, throughStep: 9);
        var k = GK(h, secondOutput: false);

        var rows = await All<ProductionWipRow>(h.Kernel, ProductionReadNames.Wip, limit: 200);

        foreach (var order in new[] { v.Order, k.Order })
        {
            Assert.Equal(WipOf(h.Kernel, order), Assert.Single(rows, r => r.OrderNo == order).Wip);
        }

        Assert.Equal(Balance(h.Kernel, Wip), rows.Sum(r => r.Wip));
        Assert.Equal(1320.01m + 30.00m, rows.Sum(r => r.Wip));
    }

    [Fact]
    public async Task MF178_explain_of_the_labour_rate_variance_line()
    {
        // [SCENARIO] MF178
        var h = NewHarness();
        var docs = GMo1(h);
        h.Run(SettleVariances(docs.Order, Nov1));
        var entry = CaEntries(h.Kernel).Single(e => e.Entry.Lines.Any(l => l.Ledger is null && l.Account == LabourRate));
        var index = entry.Entry.Lines.Select((l, i) => (l, i)).Single(x => x.l.Ledger is null && x.l.Account == LabourRate).i;
        Assert.Equal(11.00m, entry.Entry.Lines[index].Amount.Amount);

        var explanation = await h.Kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new JournalLineTarget(entry.Sequence, index)), Ct);

        var line = Assert.Single(Assert.Single(explanation!.Entries).Lines);
        var text = string.Join(" | ", line.Facts.Select(f => f.Value));
        foreach (var token in new[] { docs.Order, docs.Output!, Assy, "5.5", "32.00", "30.00", Std2026 })
        {
            Assert.Contains(token, text, StringComparison.Ordinal);
        }

        Assert.All(line.Facts, f => Assert.False(string.IsNullOrWhiteSpace(f.Label)));
    }

    [Fact]
    public async Task MF180_version_items_show_current_and_new_standard_and_the_revaluation()
    {
        // [SCENARIO] MF180
        var h = NewHarness();
        GMo1(h);
        h.Run(CostVersion(Std2027, Dec(1)));
        h.Run(Set(Std2027, B, 4.20m));

        var rows = await All<StandardCostVersionItemRow>(h.Kernel, InventoryM2ReadNames.StandardCostVersionItems, F(("versionCode", Std2027)));

        var b = Assert.Single(rows, r => r.ItemNo == B);
        Assert.Equal((4.00m, 4.20m, 11.60m), (b.CurrentStandard, b.NewStandard, b.Revaluation));
        Assert.Equal(new[] { (Plant, 58m, 11.60m) }, b.Locations.Select(l => (l.LocationCode, l.Quantity, l.Revaluation)).ToArray());
    }

    [Fact]
    public async Task MF181_order_list_and_wip_pages_read_O_page_states()
    {
        // [SCENARIO] MF181 (scaled to 200 orders; the probe bounds the states read per page of 50)
        var h = NewHarness();
        for (var i = 0; i < 200; i++)
        {
            var order = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));
            h.Run(Release(order, Nov(2)));
        }

        Assert.Equal(200, (await All<ProductionOrderListRow>(h.Kernel, ProductionReadNames.OrderList)).Count);
        Assert.Equal(200, (await All<ProductionWipRow>(h.Kernel, ProductionReadNames.Wip)).Count);
    }

    [Fact]
    public async Task MF182_the_order_genealogy_lists_input_and_output_lots()
    {
        // [SCENARIO] MF182 (G-TRACE's MO-6: TP 5 from T-1)
        var h = NewHarness();
        GMo1(h);
        var mo6 = OrderNo(h.Run(CreateOrder(Tp, 5m, Nov(6))));
        h.Run(Release(mo6, Nov(6)));
        h.Run(Consume(mo6, Nov(7), Comp(1, 5m, lot: "T-1")));
        h.Run(Output(mo6, Nov(8), 5m, lot: "TP-1"));

        // The reshaped view (production-web.md): inputs and produced, read by wire name.
        var view = await ProductionWebKit.RecordAsync(h.Kernel, ProductionReadNames.Order, mo6, Dec(1));

        Assert.Equal(new[] { (T, (string?)"T-1", 5m) }, ProductionWebKit.Arr(view, "inputs").Select(i => (ProductionWebKit.Txt(i, "itemNo"), ProductionWebKit.Opt(i, "lot"), ProductionWebKit.Num(i, "quantity"))).ToArray());
        Assert.Equal(new[] { (Tp, (string?)"TP-1", 5m) }, ProductionWebKit.Arr(view, "produced").Select(o => (ProductionWebKit.Txt(o, "itemNo"), ProductionWebKit.Opt(o, "lot"), ProductionWebKit.Num(o, "quantity"))).ToArray());
    }

    [Fact]
    public async Task MF183_absorption_per_work_center()
    {
        // [SCENARIO] MF183
        var h = NewHarness();
        GMo1(h);

        // production-web.md: from / to became the period range; one row per month.
        var rows = await ProductionWebKit.RowsAsync(h.Kernel, ProductionReadNames.Absorption, Dec(1), ProductionWebKit.Request(ranges: ("period", Nov(1), Nov(30))), bounded: false);

        var cnc = Assert.Single(rows, r => ProductionWebKit.Opt(r, "workCenterCode") == Cnc && ProductionWebKit.Opt(r, "ruleCode") is null);
        Assert.Equal((3.5m, 105.00m, 175.00m, 70.00m), (ProductionWebKit.Num(cnc, "hours"), ProductionWebKit.Num(cnc, "labour"), ProductionWebKit.Num(cnc, "machine"), ProductionWebKit.Num(cnc, "overhead")));
        var assy = Assert.Single(rows, r => ProductionWebKit.Opt(r, "workCenterCode") == Assy && ProductionWebKit.Opt(r, "ruleCode") is null);
        Assert.Equal((5.5m, 176.00m, 0m, 0m), (ProductionWebKit.Num(assy, "hours"), ProductionWebKit.Num(assy, "labour"), ProductionWebKit.Num(assy, "machine"), ProductionWebKit.Num(assy, "overhead")));
    }
}
