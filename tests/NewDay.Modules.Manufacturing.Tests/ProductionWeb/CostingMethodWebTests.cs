using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ProductionWeb.ProductionWebKit;

namespace NewDay.Modules.Manufacturing.Tests.ProductionWeb;

/// <summary>
/// docs/specs/production-web.md (#517) section 10: the <c>item</c> record's <i>Change costing method</i> and <i>Reverse
/// costing method change</i> actions with <c>methodChangedOn</c> (PW100–PW105), run as the web runs them (prefill over the
/// record, the person's edits, simulate, execute). The test kit has no WIDGET; KIT is its FIFO item (erratum PW-E6).
/// </summary>
public sealed class CostingMethodWebTests
{
    private const string Item = "item";
    private const string Change = "item.change-costing-method";
    private const string Reverse = "item.reverse-costing-method-change";
    private static readonly DateOnly Jan1 = new(2027, 1, 1);

    private static ManufacturingHarness Glue() => NewHarness(
        ManufacturingTestData.Item(M2Data.Glue, "Glue", "KG", Goods, CostingMethod.Average),
        StockIn(Nov(1), Plant, RLine(M2Data.Glue, 100m, 1.00m)),
        StockIn(Dec(1), Plant, RLine(M2Data.Glue, 100m, 2.00m)),
        StockOut(Dec(10), Plant, ILine(M2Data.Glue, 100m)));

    private static async Task<string[]> OfferedOn(ManufacturingHarness h, string item, DateOnly today) =>
        [.. Offered(h.Kernel, Item, await RecordAsync(h.Kernel, Item, item, today)).Select(a => a.Command).Where(c => c is Change or Reverse)];

    [Fact]
    public async Task PW100_an_average_item_offers_the_change_a_fifo_item_does_not_and_neither_offers_the_reversal()
    {
        // [SCENARIO] PW100: SW (average) offers Change costing method; WIDGET (fifo; KIT here) does not. Neither offers Reverse.
        var h = NewHarness();

        Assert.Equal([Change], await OfferedOn(h, Sw, Nov(6)));
        Assert.Empty(await OfferedOn(h, K, Nov(6)));

        var change = ActionOf(h.Kernel, Item, Change, "Change costing method");
        Assert.Equal(("Muuda kulumeetodit", "$self", "$today", "=fifo"), (change.Labels!["et"], change.Prefill["itemNo"], change.Prefill["postingDate"], change.Prefill["to"]));
        Assert.Equal(("costingMethod", "average"), (change.WhenField, change.WhenEquals));
        var reverse = ActionOf(h.Kernel, Item, Reverse, "Reverse costing method change");
        Assert.Equal(("Tühista kulumeetodi muutus", "$self", "$today", "methodChangedOn"), (reverse.Labels!["et"], reverse.Prefill["itemNo"], reverse.Prefill["postingDate"], reverse.WhenPresentField));
        Assert.Null(Opt(await RecordAsync(h.Kernel, Item, Sw, Nov(6)), "methodChangedOn"));
    }

    [Fact]
    public async Task PW101_PW102_change_GLUE_to_fifo_with_the_fifo_opening_value_then_reverse_it()
    {
        // [SCENARIO] PW101: prefill itemNo GLUE, to fifo, posting date 1.1.2027; the effect read GLUE PLANT 100, carrying
        // 150.00, FIFO 200.00, difference 50.00 for the form's date; preview 1500 +50.00 (GLUE/PLANT), 2900 −50.00;
        // afterwards costing method fifo, changed on 1.1.2027, Reverse offered, Change gone. PW102: reverse → 1500 −50.00,
        // 2900 +50.00; average, no changed-on, Change offered again.
        var h = Glue();
        var record = await RecordAsync(h.Kernel, Item, M2Data.Glue, Jan1);

        var body = Prefill(ActionOf(h.Kernel, Item, Change, "Change costing method"), M2Data.Glue, record, Jan1);
        Assert.Equal((M2Data.Glue, "2027-01-01", "fifo"), (Txt(body, "itemNo"), Txt(body, "postingDate"), Txt(body, "to")));

        var effect = await RowsAsync(h.Kernel, InventoryM2ReadNames.CostingMethodChangeEffect, Jan1, Request(Filters(("itemNo", M2Data.Glue), ("date", Txt(body, "postingDate")))), bounded: false);
        Assert.Equal([(Plant, 100m, 150.00m, 200.00m, 50.00m)], effect.Select(r => (Txt(r, "locationCode"), Num(r, "quantity"), Num(r, "carrying"), Num(r, "fifoValue"), Num(r, "difference"))));

        body["openingValue"] = "fifo";
        body["restatementAccount"] = RetainedEarnings;
        var change = h.RunSimulated(CommandFrom(h.Kernel, Change, body));
        Assert.Equal(Sorted([L(InventoryAccount, 50.00m, M2Data.Glue, Plant), L(RetainedEarnings, -50.00m)]), NetOf(change));

        var changed = await RecordAsync(h.Kernel, Item, M2Data.Glue, Jan1);
        Assert.Equal(("fifo", "2027-01-01"), (Txt(changed, "costingMethod"), Txt(changed, "methodChangedOn")));
        Assert.Equal([Reverse], await OfferedOn(h, M2Data.Glue, Jan1));

        var reverseBody = Prefill(ActionOf(h.Kernel, Item, Reverse, "Reverse costing method change"), M2Data.Glue, changed, Jan1);
        var reversed = h.RunSimulated(CommandFrom(h.Kernel, Reverse, reverseBody));
        Assert.Equal(Sorted([L(InventoryAccount, -50.00m, M2Data.Glue, Plant), L(RetainedEarnings, 50.00m)]), NetOf(reversed));

        var back = await RecordAsync(h.Kernel, Item, M2Data.Glue, Jan1);
        Assert.Equal("average", Txt(back, "costingMethod"));
        Assert.Null(Opt(back, "methodChangedOn"));
        Assert.Equal([Change], await OfferedOn(h, M2Data.Glue, Jan1));
    }

    [Fact]
    public async Task PW103_a_movement_since_the_change_refuses_the_reversal_on_itemNo_and_the_record_still_offers_it()
    {
        // [SCENARIO] PW103: PW101, then an issue of GLUE 1 → Reverse refused item.moved-since-method-change (itemNo). The
        // record offers what the server then judges (methodChangedOn is still present).
        var h = Glue();
        h.Run(new ChangeCostingMethod(Id(), M2Data.Glue, Jan1, CostingMethod.Fifo, OpeningValueBasis.Fifo, RetainedEarnings));
        h.Run(StockOut(Jan1, Plant, ILine(M2Data.Glue, 1m)));

        var record = await RecordAsync(h.Kernel, Item, M2Data.Glue, Jan1);
        Assert.Equal("2027-01-01", Txt(record, "methodChangedOn"));
        var body = Prefill(ActionOf(h.Kernel, Item, Reverse, "Reverse costing method change"), M2Data.Glue, record, Jan1);

        var error = Error(h.Refuse(CommandFrom(h.Kernel, Reverse, body)), "item.moved-since-method-change");
        Assert.Equal("itemNo", error.Field);
    }

    [Fact]
    public async Task PW104_the_restatement_refusals_land_on_their_fields_and_the_effect_reads_any_date()
    {
        // [SCENARIO] PW104 (MF69): 15 Dec 2026 → item.restatement-date-invalid on postingDate; 1 Jan 2027 without the
        // account → item.restatement-account-required; 4000 → item.restatement-account-invalid, both on
        // restatementAccount. The effect panel still shows for 15 Dec (it reads whatever date is given).
        var h = Glue();
        var record = await RecordAsync(h.Kernel, Item, M2Data.Glue, Dec(15));
        var body = Prefill(ActionOf(h.Kernel, Item, Change, "Change costing method"), M2Data.Glue, record, Dec(15));
        body["openingValue"] = "fifo";
        body["restatementAccount"] = RetainedEarnings;

        Assert.Equal("postingDate", Error(h.Refuse(CommandFrom(h.Kernel, Change, body)), "item.restatement-date-invalid").Field);
        Assert.NotEmpty(await RowsAsync(h.Kernel, InventoryM2ReadNames.CostingMethodChangeEffect, Dec(15), Request(Filters(("itemNo", M2Data.Glue), ("date", "2026-12-15"))), bounded: false));

        body["postingDate"] = "2027-01-01";
        body.Remove("restatementAccount");
        Assert.Equal("restatementAccount", Error(h.Refuse(CommandFrom(h.Kernel, Change, body)), "item.restatement-account-required").Field);
        body["restatementAccount"] = Adjustment;
        Assert.Equal("restatementAccount", Error(h.Refuse(CommandFrom(h.Kernel, Change, body)), "item.restatement-account-invalid").Field);
    }

    [Fact]
    public async Task PW105_a_pending_shipment_refuses_the_change_cost_pending_and_the_item_stays_average()
    {
        // [SCENARIO] PW105 (MF272): a pending SW shipment → Change costing method refused cost.pending; SW stays average and
        // still offers the change.
        var h = NewHarness();
        h.Run(StockIn(Nov(5), Shop, RLine(Sw, 10m, 0.10m)));
        h.StopCosting();
        var so = No(h.Run(new CreateSalesOrder(Id(), C1, Nov(6), Shop, [new SalesOrderLineInput(Sw, 10m, 100.00m)])), "SO");
        h.Run(new ReleaseSalesOrder(Id(), so));
        h.Run(new PostSalesShipment(Id(), so, Nov(6), [new SalesShipmentLineInput(1, 10m)]));

        var record = await RecordAsync(h.Kernel, Item, Sw, Nov(7));
        var body = Prefill(ActionOf(h.Kernel, Item, Change, "Change costing method"), Sw, record, Nov(7));

        Error(h.Refuse(CommandFrom(h.Kernel, Change, body)), "cost.pending");
        var after = await RecordAsync(h.Kernel, Item, Sw, Nov(7));
        Assert.Equal("average", Txt(after, "costingMethod"));
        Assert.Equal([Change], await OfferedOn(h, Sw, Nov(7)));
    }

    [Fact]
    public async Task The_item_record_shows_lot_attributes_quantity_is_length_and_edit_prefills_lot_attributes()
    {
        // [SCENARIO] "item record" (Tests that change): lotAttributes, lengthIsQuantity; Edit's prefill gains lotAttributes.
        var h = CoilHarness();
        var record = await RecordAsync(h.Kernel, Item, Coil1250, Dec(2));
        Assert.True(Bool(record, "lengthIsQuantity"));

        var edit = Assert.Single(RecordOf(h.Kernel, Item).Actions, a => a.Command == "item.update");
        Assert.Equal("lotAttributes", edit.Prefill["lotAttributes"]);
        var body = Prefill(edit, Coil1250, record, Dec(2));
        Assert.Equal("[\"width\",\"thickness\",\"length\",\"weight\"]", body["lotAttributes"]!.ToJsonString());

        var board = await RecordAsync(h.Kernel, Item, B, Dec(2));
        Assert.False(Bool(board, "lengthIsQuantity"));
        Assert.Equal("[]", board["lotAttributes"]?.ToJsonString() ?? "[]");
    }
}
