using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ProductionWeb.ProductionWebKit;

namespace NewDay.Modules.Manufacturing.Tests.ProductionWeb;

/// <summary>
/// docs/specs/production-web.md (#517) section 9 on G-COIL: <c>stock.reservations</c> (PW85, PW86, PW90), the item's and
/// the location's related lists (PW85, PW91), the line and lot pickers of <i>Reserve material</i> (PW86), the shortage
/// notices on the record (PW88, PW89), <c>stock.lots</c> by location (PW91, PW93, PW95), the new <c>stock-lot</c> record
/// and <i>Correct dimensions</i> (PW92, PW93), and the other new lookups ("Lookups"). Rows read by wire name.
/// </summary>
public sealed class LotsReservationsTests
{
    private const string Order = "production-order";
    private const string Lot = "stock-lot";

    private static (ManufacturingHarness H, string Mo80) Mo80Released()
    {
        var h = CoilHarness();
        var order = OrderNo(h.Run(CreateOrder(Blank, 14m, Dec(2))));
        h.Run(Release(order, Dec(2)));
        return (h, order);
    }

    private static string WArg(JsonObject warning, string name) =>
        warning["args"]?[name] is JsonValue v ? (v.TryGetValue<string>(out var s) ? s : v.ToJsonString()) : throw new Xunit.Sdk.XunitException($"warning without arg {name}: {warning.ToJsonString()}");

    private static RelatedList RelatedOf(InMemoryKernel kernel, string entity, string query) =>
        Assert.Single(RecordOf(kernel, entity).Related, r => r.Query == query);

    private static async Task<List<JsonObject>> RelatedRowsAsync(InMemoryKernel kernel, RelatedList related, string id, DateOnly today) =>
        await RowsAsync(kernel, related.Query, today, Request(Filters((related.Filter, id))), bounded: false);

    // ==== PW85 ============================================================================================================

    [Fact]
    public async Task PW85_MO_80s_component_and_reservation_and_the_items_lots_reserved_for_production_and_orders()
    {
        // [SCENARIO] PW85: MO-80 components 1 COIL-2000 21 reserved 21 shortage 0; Reservations COIL-2000 PLANT MO-80 line
        // 1, no lot, 21. Item COIL-2000: Lots K-1 2000.000 / 2 / 60 / 1,884 / remaining 60 / on hand 60 / reserved 21 /
        // available 39; Reserved for production MO-80 21; Production orders MO-80; Lot attributes Width, Thickness, Length,
        // Weight and Quantity is length Yes.
        var (h, mo80) = Mo80Released();
        var today = Dec(2);

        var record = await RecordAsync(h.Kernel, Order, mo80, today);
        var component = Assert.Single(Arr(record, "components"));
        Assert.Equal((Coil2000, 21m, 21m, 0m), (Txt(component, "itemNo"), Num(component, "expectedQuantity"), Num(component, "reserved"), Num(component, "shortage")));

        var reservations = RelatedOf(h.Kernel, Order, InventoryM2ReadNames.Reservations);
        Assert.Equal(("reservations", "orderNo", "Reservations", "Reserveeringud"), (reservations.Id, reservations.Filter, reservations.Labels["en"], reservations.Labels["et"]));
        var reservation = Assert.Single(await RelatedRowsAsync(h.Kernel, reservations, mo80, today));
        Assert.Equal((Coil2000, Plant, mo80, "1", (string?)null, 21m), (Txt(reservation, "itemNo"), Txt(reservation, "locationCode"), Txt(reservation, "orderNo"), reservation["componentLineNo"]!.ToJsonString(), Opt(reservation, "lot"), Num(reservation, "quantity")));
        var query = QueryOf(h.Kernel.Catalog, InventoryM2ReadNames.Reservations);
        Assert.Equal((Order, "orderNo"), (query.Entity, query.OpenField));

        var item = await RecordAsync(h.Kernel, "item", Coil2000, today);
        Assert.Equal(["width", "thickness", "length", "weight"], Arr2(item, "lotAttributes"));
        Assert.True(Bool(item, "lengthIsQuantity"));

        var lots = RelatedOf(h.Kernel, "item", InventoryM2ReadNames.Lots);
        Assert.Equal(("itemNo", "Lots", "Partiid"), (lots.Filter, lots.Labels["en"], lots.Labels["et"]));
        var k1 = Assert.Single(await RelatedRowsAsync(h.Kernel, lots, Coil2000, today));
        Assert.Equal(
            ("K-1", 2000.000m, 2m, 60m, 1884m, 60m, 60m, 21m, 39m),
            (Txt(k1, "lot"), Num(k1, "width"), Num(k1, "thickness"), Num(k1, "length"), Num(k1, "weight"), Num(k1, "remainingLength"), Num(k1, "onHand"), Num(k1, "reserved"), Num(k1, "available")));

        var forProduction = Assert.Single(RecordOf(h.Kernel, "item").Related, r => r.Query == InventoryM2ReadNames.Reservations);
        Assert.Equal(("itemNo", "Reserved for production", "Tootmiseks reserveeritud"), (forProduction.Filter, forProduction.Labels["en"], forProduction.Labels["et"]));
        var reserved = Assert.Single(await RelatedRowsAsync(h.Kernel, forProduction, Coil2000, today));
        Assert.Equal((mo80, 21m), (Txt(reserved, "orderNo"), Num(reserved, "quantity")));

        var orders = Assert.Single(RecordOf(h.Kernel, "item").Related, r => r.Query == "production.order-list");
        Assert.Equal(("itemNo", "Production orders", "Tootmistellimused"), (orders.Filter, orders.Labels["en"], orders.Labels["et"]));
        // Production orders lists the orders that make the item (production.order-list by itemNo), so MO-80 is under its
        // output item and COIL-2000, its component, has none (erratum PW-E15); the column is orderNo.
        Assert.Equal([mo80], Col(await RelatedRowsAsync(h.Kernel, orders, Blank, today), "orderNo"));
        Assert.Empty(await RelatedRowsAsync(h.Kernel, orders, Coil2000, today));
        Assert.Empty(await RelatedRowsAsync(h.Kernel, orders, Coil1000, today));
    }

    private static string[] Arr2(JsonObject row, string member) =>
        row[member] is JsonArray a ? [.. a.Select(n => n!.GetValue<string>())] : throw new Xunit.Sdk.XunitException($"No array '{member}': {row.ToJsonString()}");

    // ==== PW86, PW87, PW90 ================================================================================================

    [Fact]
    public async Task PW86_the_line_picker_and_the_lot_picker_offer_what_the_line_may_reserve_and_the_reservation_names_the_lot()
    {
        // [SCENARIO] PW86: the line picker offers 1 · COIL-2000 (21 · PLANT, language-neutral #535); the lot picker K-1
        // (60 · 2000 mm: available 39 plus the line's own 21). Execute: Reservations shows K-1 21.
        var (h, mo80) = Mo80Released();
        var today = Dec(2);

        Assert.Empty(await LookupAsync(h.Kernel, "production-component-line", "", today));
        var line = Assert.Single(await LookupAsync(h.Kernel, "production-component-line", "", today, Filters(("orderNo", mo80))));
        Assert.Equal(new LookupOption("1", $"1 · {Coil2000}", $"21 · {Plant}"), line);

        Assert.Empty(await LookupAsync(h.Kernel, "production-component-lot", "", today, Filters(("orderNo", mo80))));
        var lot = Assert.Single(await LookupAsync(h.Kernel, "production-component-lot", "", today, Filters(("orderNo", mo80), ("componentLineNo", "1"))));
        Assert.Equal(new LookupOption("K-1", "K-1", "60 · 2000 mm"), lot);

        var record = await RecordAsync(h.Kernel, Order, mo80, today);
        var action = ActionOf(h.Kernel, Order, "production.reserve", "Reserve material");
        var body = Prefill(action, mo80, record, today);
        body["componentLineNo"] = 1;
        body["lot"] = "K-1";
        body["quantity"] = 21m;
        h.RunSimulated(CommandFrom(h.Kernel, "production.reserve", body));

        var row = Assert.Single(await RowsAsync(h.Kernel, InventoryM2ReadNames.Reservations, today, Request(Filters(("orderNo", mo80))), bounded: false));
        Assert.Equal(("K-1", 21m), (Opt(row, "lot"), Num(row, "quantity")));

        // After the lot reservation the line may still reserve all of K-1: available 39 plus its own 21.
        var again = Assert.Single(await LookupAsync(h.Kernel, "production-component-lot", "", today, Filters(("orderNo", mo80), ("componentLineNo", "1"))));
        Assert.Equal("60 · 2000 mm", again.Detail);
    }

    [Fact]
    public async Task PW86_ruling_a_reservation_without_a_lot_reduces_no_lot_and_another_orders_lot_reservation_does()
    {
        // [SCENARIO] PW86, orchestrator ruling (erratum PW-E13): the lot picker shows on hand per lot less that lot's own
        // reservations. Another order's reservation without a lot is item-level and reduces no lot; once that order
        // reserves K-1, MO-80's picker shows K-1 with what is left (60 − 21 = 39).
        var (h, mo80) = Mo80Released();
        var today = Dec(2);
        var mo81 = OrderNo(h.Run(CreateOrder(Blank, 14m, Dec(2))));
        h.Run(Release(mo81, Dec(2)));
        var generic = Assert.Single(await RowsAsync(h.Kernel, InventoryM2ReadNames.Reservations, today, Request(Filters(("orderNo", mo81))), bounded: false));
        Assert.Equal(((string?)null, 21m), (Opt(generic, "lot"), Num(generic, "quantity")));

        var lotFilters = Filters(("orderNo", mo80), ("componentLineNo", "1"));
        Assert.Equal("60 · 2000 mm", Assert.Single(await LookupAsync(h.Kernel, "production-component-lot", "", today, lotFilters)).Detail);

        var record = await RecordAsync(h.Kernel, Order, mo81, today);
        var body = Prefill(ActionOf(h.Kernel, Order, "production.reserve", "Reserve material"), mo81, record, today);
        body["componentLineNo"] = 1;
        body["lot"] = "K-1";
        body["quantity"] = 21m;
        h.Run(CommandFrom(h.Kernel, "production.reserve", body));

        Assert.Equal("39 · 2000 mm", Assert.Single(await LookupAsync(h.Kernel, "production-component-lot", "", today, lotFilters)).Detail);
    }

    [Fact]
    public async Task PW87_reserving_more_than_open_is_refused_over_expected_on_quantity()
    {
        // [SCENARIO] PW87: Reserve material line 1 quantity 25 → reservation.over-expected on quantity (args open 21).
        var (h, mo80) = Mo80Released();
        var record = await RecordAsync(h.Kernel, Order, mo80, Dec(2));
        var body = Prefill(ActionOf(h.Kernel, Order, "production.reserve", "Reserve material"), mo80, record, Dec(2));
        body["componentLineNo"] = 1;
        body["quantity"] = 25m;

        var error = Error(h.Refuse(CommandFrom(h.Kernel, "production.reserve", body)), "reservation.over-expected");
        Assert.Equal(("quantity", "21"), (error.Field, Arg(error, "open")));
    }

    [Fact]
    public async Task PW90_releasing_the_reservation_shows_the_shortage_notice_and_hides_release_reservation()
    {
        // [SCENARIO] PW90: Release reservation, line 1 → reserved 0, shortage 21, the notice shows; Release reservation no
        // longer offered.
        var (h, mo80) = Mo80Released();
        h.Run(new ReserveProductionMaterial(Id(), mo80, 1, 21m, Lot: "K-1"));
        var before = await RecordAsync(h.Kernel, Order, mo80, Dec(2));
        Assert.Contains("Release reservation", OfferedLabels(h.Kernel, Order, before));
        Assert.Empty(Arr(before, "warnings"));

        var action = ActionOf(h.Kernel, Order, "production.release-reservation", "Release reservation");
        var body = Prefill(action, mo80, before, Dec(2));
        body["componentLineNo"] = 1;
        h.RunSimulated(CommandFrom(h.Kernel, "production.release-reservation", body));

        var after = await RecordAsync(h.Kernel, Order, mo80, Dec(2));
        var component = Assert.Single(Arr(after, "components"));
        Assert.Equal((0m, 21m), (Num(component, "reserved"), Num(component, "shortage")));
        var warning = Assert.Single(Arr(after, "warnings"));
        Assert.Equal(("reservation.short", "1", Coil2000, 21m), (Txt(warning, "code"), WArg(warning, "line"), WArg(warning, "item"), Num(WArg(warning, "shortage"))));
        Assert.DoesNotContain("Release reservation", OfferedLabels(h.Kernel, Order, after));
        Assert.Contains("Reserve material", OfferedLabels(h.Kernel, Order, after));
        Assert.Empty(await RowsAsync(h.Kernel, InventoryM2ReadNames.Reservations, Dec(2), Request(Filters(("orderNo", mo80))), bounded: false));
    }

    // ==== PW88, PW89 ======================================================================================================

    [Fact]
    public async Task PW88_PW114_the_reservation_short_warning_on_the_record_suggests_Reserve_material()
    {
        // [SCENARIO] PW88 / PW114 at the server (review): MO-86's record carries reservation.short on its hidden warnings
        // member with the suggested next command production.reserve (ReserveProductionMaterial), which the web shows as a
        // button when /me/commands lists it.
        var h = CoilHarness();
        var mo85 = OrderNo(h.Run(CreateOrder(BlankB, 10m, Dec(2))));
        var mo86 = OrderNo(h.Run(CreateOrder(BlankB, 10m, Dec(2))));
        h.Run(Release(mo85, Dec(2)));
        h.Run(Release(mo86, Dec(2)));

        var record = await RecordAsync(h.Kernel, Order, mo86, Dec(2));
        var warning = Assert.Single(Arr(record, "warnings"));
        Assert.Equal("reservation.short", Txt(warning, "code"));
        Assert.Equal(ContractNameAttribute.Of(typeof(ReserveProductionMaterial)), warning["suggestion"]?["command"]?.GetValue<string>());
        Assert.Equal("production.reserve", warning["suggestion"]!["command"]!.GetValue<string>());
        Assert.Empty(Arr(await RecordAsync(h.Kernel, Order, mo85, Dec(2)), "warnings"));
    }


    [Fact]
    public async Task PW88_PW89_the_second_release_is_short_and_a_count_shortfall_cuts_the_newest_reservation_first()
    {
        // [SCENARIO] PW88 (MF240): MO-85 then MO-86 released → MO-86 notice "Line 1 is short of 28 COIL-1000.", shortage 28,
        // reserved 2. PW89 (MF241's count): MO-85 reserved 22 shortage 8; MO-86 reserved 0 shortage 30.
        var h = CoilHarness();
        var mo85 = OrderNo(h.Run(CreateOrder(BlankB, 10m, Dec(2))));
        var mo86 = OrderNo(h.Run(CreateOrder(BlankB, 10m, Dec(2))));
        h.Run(Release(mo85, Dec(2)));
        h.Run(Release(mo86, Dec(2)));

        async Task<(decimal Reserved, decimal Shortage, string Notices)> Read(string order)
        {
            var r = await RecordAsync(h.Kernel, Order, order, Dec(5));
            var c = Assert.Single(Arr(r, "components"));
            return (Num(c, "reserved"), Num(c, "shortage"), string.Join(" | ", Arr(r, "warnings").Select(w => $"{Txt(w, "code")}:{WArg(w, "line")}:{WArg(w, "item")}:{Num(WArg(w, "shortage"))}")));
        }

        var (r86, s86, n86) = await Read(mo86);
        Assert.Equal((2m, 28m), (r86, s86));
        Assert.Equal($"reservation.short:1:{Coil1000}:28", n86);
        Assert.Equal("", (await Read(mo85)).Notices);

        h.Run(new PostStockCount(Id(), Dec(4), Plant, Dec(4), [Members.Jaan], "count", [new StockCountLine(Coil1000, 20m, Lot: "K-2"), new StockCountLine(Coil1000, 2m, Lot: "K-4")]));

        var a85 = await Read(mo85);
        var a86 = await Read(mo86);
        Assert.Equal((22m, 8m, $"reservation.short:1:{Coil1000}:8"), (a85.Reserved, a85.Shortage, a85.Notices));
        Assert.Equal((0m, 30m, $"reservation.short:1:{Coil1000}:30"), (a86.Reserved, a86.Shortage, a86.Notices));
    }

    // ==== PW91, PW93, PW95: stock.lots ====================================================================================

    [Fact]
    public async Task PW91_the_lots_of_a_location_by_item_then_width_then_lot_open_the_stock_lot_record()
    {
        // [SCENARIO] PW91: PLANT's Lots: COIL-1000 K-2 (1000, 30), COIL-1000 K-4 (1000, 2), COIL-1250 K-3 (1250, 24),
        // COIL-2000 K-1 (2000, 60); activating K-2 opens stock-lot/COIL-1000:K-2. G-STOCK's RESIN lots follow the coils (item
        // order). The location record's related list Lots reads stock.lots by locationCode.
        var h = CoilHarness();

        var related = RelatedOf(h.Kernel, "location", InventoryM2ReadNames.Lots);
        Assert.Equal(("locationCode", "Lots", "Partiid"), (related.Filter, related.Labels["en"], related.Labels["et"]));

        var rows = await RowsAsync(h.Kernel, InventoryM2ReadNames.Lots, Dec(2), Request(Filters(("locationCode", Plant)), limit: 2));
        Assert.Equal(
            [(Coil1000, "K-2", 1000m, 30m), (Coil1000, "K-4", 1000m, 2m), (Coil1250, "K-3", 1250m, 24m), (Coil2000, "K-1", 2000m, 60m)],
            rows.Take(4).Select(r => (Txt(r, "itemNo"), Txt(r, "lot"), Num(r, "width"), Num(r, "onHand"))));
        Assert.All(rows, r => Assert.Equal(Plant, Txt(r, "locationCode")));
        Assert.All(rows.Skip(4), r => Assert.Equal(R, Txt(r, "itemNo")));
        Assert.Equal($"{Coil1000}:K-2", Txt(rows[0], "lotId"));

        var query = QueryOf(h.Kernel.Catalog, InventoryM2ReadNames.Lots);
        Assert.Equal((Lot, "lotId"), (query.Entity, query.OpenField));
        Assert.Empty(await RowsAsync(h.Kernel, InventoryM2ReadNames.Lots, Dec(2), Request(Filters(("locationCode", "NOWHERE")))));
    }

    [Fact]
    public async Task PW93_a_width_correction_moves_the_lot_in_the_item_and_the_location_partitions_in_the_same_commit()
    {
        // [SCENARIO] PW93 (MF231): Correct dimensions on K-2, width 1010 → COIL-1000's Lots list K-4 (1000) before K-2
        // (1010); the location partition too.
        var h = CoilHarness();
        var record = await RecordAsync(h.Kernel, Lot, $"{Coil1000}:K-2", Dec(2));
        var body = Prefill(ActionOf(h.Kernel, Lot, "lot.correct-attributes", "Correct dimensions"), $"{Coil1000}:K-2", record, Dec(2));
        body["attributes"]!["width"] = 1010m;

        h.Run(CommandFrom(h.Kernel, "lot.correct-attributes", body));

        Assert.Equal(
            [("K-4", 1000m), ("K-2", 1010m)],
            (await RowsAsync(h.Kernel, InventoryM2ReadNames.Lots, Dec(2), Request(Filters(("itemNo", Coil1000))))).Select(r => (Txt(r, "lot"), Num(r, "width"))));
        Assert.Equal(
            ["K-4", "K-2"],
            (await RowsAsync(h.Kernel, InventoryM2ReadNames.Lots, Dec(2), Request(Filters(("locationCode", Plant))))).Where(r => Txt(r, "itemNo") == Coil1000).Select(r => Txt(r, "lot")));
    }

    [Fact]
    public async Task PW95_stock_lots_needs_an_item_or_a_location_and_both_read_the_item_partition()
    {
        // [SCENARIO] PW95: neither itemNo nor locationCode → query.parameter-required, field itemNo; locationCode=PLANT and
        // itemNo=COIL-2000 → K-1 only.
        var h = CoilHarness();

        var error = await RefusedAsync(h.Kernel, InventoryM2ReadNames.Lots, Request(), Dec(2));
        Assert.Equal(("query.parameter-required", "itemNo"), (error.Code, error.Field));

        var rows = await RowsAsync(h.Kernel, InventoryM2ReadNames.Lots, Dec(2), Request(Filters(("locationCode", Plant), ("itemNo", Coil2000))));
        Assert.Equal(["K-1"], Col(rows, "lot"));
    }

    // ==== PW92: the stock-lot record ======================================================================================

    [Fact]
    public async Task PW92_the_stock_lot_record_and_correct_dimensions_keep_a_version_history()
    {
        // [SCENARIO] PW92: stock-lot/COIL-1250:K-3: COIL-1250, K-3, width 1250, thickness 2, length 24, weight 471, remaining
        // 24, on hand 24 at PLANT. Correct dimensions prefills itemNo, lot and attributes; weight 468 → after execute 468;
        // History (each correction a version). TitleField lot.
        var h = CoilHarness();
        var id = $"{Coil1250}:K-3";

        var record = await RecordAsync(h.Kernel, Lot, id, Dec(2));
        Assert.Equal(
            (Coil1250, "K-3", 1250m, 2m, 24m, 471m, 24m, 24m, true, "true"),
            (Txt(record, "itemNo"), Txt(record, "lot"), Num(record, "width"), Num(record, "thickness"), Num(record, "length"), Num(record, "weight"), Num(record, "remainingLength"), Num(record, "onHand"), Bool(record, "lengthIsQuantity"), Txt(record, "hasAttributes")));
        Assert.Equal([(Plant, 24m)], Arr(record, "locations").Select(l => (Txt(l, "locationCode"), Num(l, "quantity"))));

        var definition = RecordOf(h.Kernel, Lot);
        Assert.Equal(("lot", true), (definition.TitleField, definition.History));

        var action = ActionOf(h.Kernel, Lot, "lot.correct-attributes", "Correct dimensions");
        Assert.Equal("Paranda mõõtmeid", action.Labels!["et"]);
        Assert.Equal(("itemNo", "lot", "attributes"), (action.Prefill["itemNo"], action.Prefill["lot"], action.Prefill["attributes"]));
        Assert.True(Holds(action, record));

        var body = Prefill(action, id, record, Dec(2));
        Assert.Equal((Coil1250, "K-3"), (Txt(body, "itemNo"), Txt(body, "lot")));
        var attributes = body["attributes"]!.AsObject();
        Assert.Equal((1250m, 2m, 24m, 471m), (Num(attributes, "width"), Num(attributes, "thickness"), Num(attributes, "length"), Num(attributes, "weight")));
        attributes["weight"] = 468m;

        var result = h.RunSimulated(CommandFrom(h.Kernel, "lot.correct-attributes", body));
        var corrected = Assert.Single(Emitted<LotAttributesCorrected>(result));
        Assert.Equal((1250m, 2m, 24m, 468m), (corrected.Attributes.Width, corrected.Attributes.Thickness, corrected.Attributes.Length, corrected.Attributes.Weight));

        var after = await RecordAsync(h.Kernel, Lot, id, Dec(2));
        Assert.Equal((468m, 1250m), (Num(after, "weight"), Num(after, "width")));
    }

    [Fact]
    public async Task PW92_a_lot_without_attributes_offers_no_correction_and_missing_or_foreign_ids_are_null()
    {
        // [SCENARIO] stock-lot: hasAttributes "true" only when the item has lot attributes; id {itemNo}:{lot} split at the
        // first ':'; a lot that does not exist is "This record does not exist".
        var h = CoilHarness();

        var resin = await RecordAsync(h.Kernel, Lot, $"{R}:L-R1", Dec(2));
        Assert.Equal((R, "L-R1"), (Txt(resin, "itemNo"), Txt(resin, "lot")));
        Assert.NotEqual("true", Opt(resin, "hasAttributes"));
        Assert.DoesNotContain("lot.correct-attributes", Offered(h.Kernel, Lot, resin).Select(a => a.Command));

        Assert.Null(await RecordOrNullAsync(h.Kernel, Lot, $"{Coil1250}:K-99", Dec(2)));
        Assert.Null(await RecordOrNullAsync(h.Kernel, Lot, $"{Coil1250}", Dec(2)));
        Assert.Null(await RecordOrNullAsync(h.Kernel, Lot, $"{Coil1250}:K-3", Dec(2), company: new CompanyId(Guid.NewGuid())));
    }

    // ==== the other lookups ===============================================================================================

    [Fact]
    public async Task Lookups_production_order_posting_rule_operation_and_output_line_with_their_details()
    {
        // [SCENARIO] "Lookups" (#535 language-neutral details): production-order {item} · {qty} · {location};
        // production-posting {order} · {date}; overhead-rule {rate} / h | % | rate; production-operation {expected} h;
        // production-output-line {output} / {planned}; the line lookups match the number exactly (q "1" is not 10).
        var h = NewHarness();
        var m = GMo1(h);

        var order = Assert.Single(await LookupAsync(h.Kernel, "production-order", m.Order.ToLowerInvariant(), Dec(1)), o => o.Id == m.Order);
        Assert.Equal((m.Order, $"{T} · 10 · {Plant}"), (order.Label, order.Detail));

        var posting = Assert.Single(await LookupAsync(h.Kernel, "production-posting", m.Consumption, Dec(1)));
        Assert.Equal((m.Consumption, m.Consumption, $"{m.Order} · 3.11.2026"), (posting.Id, posting.Label, posting.Detail));

        var rules = await LookupAsync(h.Kernel, "overhead-rule", "", Dec(1));
        Assert.Equal([MohT, OhCnc], rules.Select(r => r.Id).Order(StringComparer.Ordinal));
        Assert.Equal("20 / h", Assert.Single(rules, r => r.Id == OhCnc).Detail);

        var operations = await LookupAsync(h.Kernel, "production-operation", "", Dec(1), Filters(("orderNo", m.Order)));
        Assert.Equal(
            [new LookupOption("10", $"10 · {Cnc}", "3.0 h"), new LookupOption("20", $"20 · {Assy}", "5.0 h")],
            operations);
        Assert.Equal(["10"], (await LookupAsync(h.Kernel, "production-operation", "10", Dec(1), Filters(("orderNo", m.Order)))).Select(o => o.Id));
        Assert.Empty(await LookupAsync(h.Kernel, "production-operation", "1", Dec(1), Filters(("orderNo", m.Order))));
        Assert.Equal(["20"], (await LookupAsync(h.Kernel, "production-operation", "as", Dec(1), Filters(("orderNo", m.Order)))).Select(o => o.Id));

        var output = Assert.Single(await LookupAsync(h.Kernel, "production-output-line", "", Dec(1), Filters(("orderNo", m.Order))));
        Assert.Equal(new LookupOption("1", $"1 · {T}", "10 / 10"), output);

        var components = await LookupAsync(h.Kernel, "production-component-line", "", Dec(1), Filters(("orderNo", m.Order)));
        Assert.Equal(["1", "2", "3"], components.Select(c => c.Id));
        Assert.Equal(["2"], (await LookupAsync(h.Kernel, "production-component-line", "scr", Dec(1), Filters(("orderNo", m.Order)))).Select(c => c.Id));
        Assert.Empty(await LookupAsync(h.Kernel, "production-component-line", "", Dec(1), Filters(("orderNo", "MO-99"))));
    }

    [Fact]
    public async Task Issue535_stock_lot_record_does_not_double_unescape_percent_in_lot_id()
    {
        // A lot literally named "A%20B" must resolve to "A%20B" rather than being double-unescaped to "A B",
        // while a lot named "A/B" requested as "A%2FB" (as ASP.NET Core leaves %2F encoded) still resolves.
        var h = NewHarness(
            StockIn(Nov(1), Plant, RLine(R, 5m, 10m, lot: "A%20B")),
            StockIn(Nov(1), Plant, RLine(R, 3m, 10m, lot: "A B")),
            StockIn(Nov(1), Plant, RLine(R, 2m, 10m, lot: "A/B")));

        var literalPercent = await RecordAsync(h.Kernel, Lot, $"{R}:A%20B", Dec(1));
        Assert.Equal("A%20B", Txt(literalPercent, "lot"));
        Assert.Equal(5m, Num(literalPercent, "onHand"));

        var literalSpace = await RecordAsync(h.Kernel, Lot, $"{R}:A B", Dec(1));
        Assert.Equal("A B", Txt(literalSpace, "lot"));
        Assert.Equal(3m, Num(literalSpace, "onHand"));

        var encodedSlash = await RecordAsync(h.Kernel, Lot, $"{R}:A%2FB", Dec(1));
        Assert.Equal("A/B", Txt(encodedSlash, "lot"));
        Assert.Equal(2m, Num(encodedSlash, "onHand"));
    }
}
