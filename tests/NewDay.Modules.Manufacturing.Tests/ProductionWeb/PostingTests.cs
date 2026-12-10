using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ProductionWeb.ProductionWebKit;

namespace NewDay.Modules.Manufacturing.Tests.ProductionWeb;

/// <summary>
/// docs/specs/production-web.md (#517) section 4: the new <c>production.posting-list</c> (PW40, PW46) and
/// <c>production-posting</c> record (PW41), <i>Reverse</i> (PW42, PW43, PW44). PW45 is in OfferedActionsPropertyTests.
/// G-MO1 and G-K together are posted in date order, G-K first (erratum PW-E1), so their MP numbers are read from the
/// results: G-K's are the spec's MP-4 … MP-6 and G-MO1's the spec's MP-1 … MP-3.
/// </summary>
public sealed class PostingTests
{
    private const string List = "production.posting-list";

    private static (GKDocs K, GMo1Docs M, ManufacturingHarness H) Pw40()
    {
        var h = NewHarness();
        var k = GK(h);
        var m = GMo1(h);
        return (k, m, h);
    }

    [Fact]
    public async Task PW40_the_posting_list_newest_date_first_then_number_with_kind_order_and_value()
    {
        // [SCENARIO] PW40 (unfiltered): MP-3 output MO-1 674.70; MP-6 output MO-2 31.50; MP-2 time MO-1 526.00; MP-5 output
        // MO-2 21.00; MP-1 consumption MO-1 226.50; MP-4 consumption MO-2 52.50 (spec numbers; here G-K posted first).
        var (k, m, h) = Pw40();

        var rows = await RowsAsync(h.Kernel, List, Nov(20));

        Assert.Equal(
            [
                (m.Output!, "2026-11-05", "output", m.Order, 674.70m, false),
                (m.Time, "2026-11-04", "time", m.Order, 526.00m, false),
                (k.Output6!, "2026-11-04", "output", k.Order, 31.50m, false),
                (m.Consumption, "2026-11-03", "consumption", m.Order, 226.50m, false),
                (k.Output4, "2026-11-03", "output", k.Order, 21.00m, false),
                (k.Consumption, "2026-11-02", "consumption", k.Order, 52.50m, false),
            ],
            rows.Select(r => (Txt(r, "no"), Txt(r, "postingDate"), Txt(r, "kind"), Txt(r, "orderNo"), Num(r, "value"), Bool(r, "reversed"))));
    }

    [Fact]
    public async Task PW40_order_kind_item_partitions_the_date_range_and_the_search()
    {
        // [SCENARIO] PW40 (?orderNo=MO-2; ?kind=output; ?itemNo=RESIN; ?postingDateFrom=2026-11-04; ?q=mp-1)
        var (k, m, h) = Pw40();
        var today = Nov(20);

        Assert.Equal([k.Output6!, k.Output4, k.Consumption], Col(await RowsAsync(h.Kernel, List, today, Request(Filters(("orderNo", k.Order)))), "no"));
        Assert.Equal([m.Output!, k.Output6!, k.Output4], Col(await RowsAsync(h.Kernel, List, today, Request(Filters(("kind", "output")))), "no"));
        Assert.Equal([m.Consumption, k.Consumption], Col(await RowsAsync(h.Kernel, List, today, Request(Filters(("itemNo", R)))), "no"));
        Assert.Equal([m.Output!, m.Time, k.Output6!], Col(await RowsAsync(h.Kernel, List, today, Request(ranges: ("postingDate", Nov(4), null))), "no"));
        Assert.Equal(["MP-1"], Col(await RowsAsync(h.Kernel, List, today, Request(q: "mp-1"), bounded: false), "no"));
        Assert.Equal(
            [k.Consumption, k.Output4, m.Consumption, k.Output6!, m.Time, m.Output!],
            Col(await RowsAsync(h.Kernel, List, today, Request(sort: "postingDate")), "no"));
    }

    [Fact]
    public async Task PW41_the_posting_record_shows_its_order_kind_date_status_and_lines_with_their_values()
    {
        // [SCENARIO] PW41 (G-MO1's MP-1): order MO-1, consumption, 3.11.2026, posted; lines 1 BOARD line 1 42 168.00; 2 SCREW
        // 2 160 16.00; 3 RESIN 3 5 L-R1 42.50; Journal on; Reverse offered.
        var h = NewHarness();
        var m = GMo1(h);

        var r = await RecordAsync(h.Kernel, "production-posting", m.Consumption, Nov(4));

        Assert.Equal((m.Consumption, m.Order, "consumption", "2026-11-03", "posted", (string?)null), (Txt(r, "no"), Txt(r, "orderNo"), Txt(r, "kind"), Txt(r, "postingDate"), Txt(r, "status"), Opt(r, "reversedOn")));
        Assert.Equal(
            [(1, (string?)B, 1, 42m, (string?)null, 168.00m), (2, Sw, 2, 160m, null, 16.00m), (3, R, 3, 5m, "L-R1", 42.50m)],
            Arr(r, "lines").Select(l => (l["line"]!.GetValue<int>(), l["itemNo"]?.GetValue<string>(), l["orderLine"]!.GetValue<int>(), Num(l, "quantity"), l["lot"]?.GetValue<string>(), Num(l, "value"))));
        Assert.Equal("true", Txt(r, "orderOpen"));
        var record = RecordOf(h.Kernel, "production-posting");
        Assert.True(record.Journal);
        Assert.Equal(("no", "no", "status"), (record.TitleField, record.NumberField, record.StatusField));
        Assert.Equal(["production.reverse-posting"], Offered(h.Kernel, "production-posting", r).Select(a => a.Command));

        var time = await RecordAsync(h.Kernel, "production-posting", m.Time, Nov(4));
        Assert.Equal([(10, 3.5m), (20, 5.5m)], Arr(time, "lines").Select(l => (l["orderLine"]!.GetValue<int>(), Num(l, "hours"))));
    }

    [Fact]
    public async Task PW42_reversing_MP_1_before_output_previews_MF97_and_leaves_the_reservations_at_0_with_three_short_warnings()
    {
        // [SCENARIO] PW42 (today 4 Nov, reason "wrong lot" through the context): prefilled MP-1 and 4.11.2026; preview 1520
        // −226.50, −11.33; 4430 +11.33; 1500 +168.00, +16.00, +42.50. Then reversed, reversed on 4.11.2026, no Reverse; listed
        // with ?reversed=true; MO-1's components consumed 0, reserved 0 (M2: a reversal does not restore reservations),
        // shortages 40, 160, 5 and three reservation.short notices; Reserve material reserves them again.
        var h = NewHarness();
        var m = GMo1(h, output: false);
        var record = await RecordAsync(h.Kernel, "production-posting", m.Consumption, Nov(4));
        var body = Prefill(Assert.Single(Offered(h.Kernel, "production-posting", record)), m.Consumption, record, Nov(4));
        Assert.Equal((m.Consumption, "2026-11-04"), (body["documentNo"]!.GetValue<string>(), body["postingDate"]!.GetValue<string>()));

        var result = h.RunSimulated(CommandFrom(h.Kernel, "production.reverse-posting", body));

        Assert.Equal(
            Sorted([L(Wip, -237.83m), L(InventoryAccount, 168.00m, B, Plant), L(InventoryAccount, 16.00m, Sw, Plant), L(InventoryAccount, 42.50m, R, Plant), L(OverheadAbsorption, 11.33m)]),
            NetOf(result));
        var reversed = await RecordAsync(h.Kernel, "production-posting", m.Consumption, Nov(4));
        Assert.Equal(("reversed", "2026-11-04"), (Txt(reversed, "status"), Opt(reversed, "reversedOn")));
        Assert.Empty(Offered(h.Kernel, "production-posting", reversed));
        Assert.Equal([m.Consumption], Col(await RowsAsync(h.Kernel, List, Nov(4), Request(Filters(("reversed", "true"))), bounded: false), "no"));
        Assert.True(Bool((await RowsAsync(h.Kernel, List, Nov(4), Request(Filters(("orderNo", m.Order))))).Single(r => Txt(r, "no") == m.Consumption), "reversed"));

        var order = await RecordAsync(h.Kernel, "production-order", m.Order, Nov(4));
        Assert.Equal(
            [(0m, 0m, 40m), (0m, 0m, 160m), (0m, 0m, 5m)],
            Arr(order, "components").Select(c => (Num(c, "consumedQuantity"), Num(c, "reserved"), Num(c, "shortage"))));
        var warnings = Arr(order, "warnings");
        Assert.Equal(["reservation.short", "reservation.short", "reservation.short"], warnings.Select(w => Txt(w, "code")));
        Assert.Equal(
            [("1", B, 40m), ("2", Sw, 160m), ("3", R, 5m)],
            warnings.Select(w => (WArg(w, "line"), WArg(w, "item"), Num(WArg(w, "shortage")))));

        h.Run(new ReserveProductionMaterial(Id(), m.Order, 1, 40m));
        var again = await RecordAsync(h.Kernel, "production-order", m.Order, Nov(4));
        Assert.Equal((40m, 0m), (Num(Arr(again, "components")[0], "reserved"), Num(Arr(again, "components")[0], "shortage")));
        Assert.Equal(2, Arr(again, "warnings").Length);
    }

    private static string WArg(JsonObject warning, string name) =>
        warning["args"]?[name] is JsonValue v ? (v.TryGetValue<string>(out var s) ? s : v.ToJsonString()) : throw new Xunit.Sdk.XunitException($"warning without arg {name}: {warning.ToJsonString()}");

    [Fact]
    public void PW43_a_reversed_posting_cannot_be_reversed_again_nor_before_its_own_date()
    {
        // [SCENARIO] PW43
        var h = NewHarness();
        var m = GMo1(h, output: false);
        h.Run(ReversePosting(m.Consumption, Nov(4)));

        Assert.Contains(h.Refuse(ReversePosting(m.Consumption, Nov(4))).Errors, e => e.Code == "production.posting-already-reversed");
        Error(h.Refuse(ReversePosting(m.Time, Nov(2))), "production.reverse-before-posting", "postingDate");
    }

    [Fact]
    public void PW44_reversing_the_output_of_a_shipped_serial_is_refused_stock_insufficient_on_documentNo()
    {
        // [SCENARIO] PW44 (MF79, SN-1 shipped to C1)
        var h = NewHarness(MTolerances());
        var v = GV(h, throughStep: 5);

        var error = Error(h.Refuse(ReversePosting(v.Postings[4], Nov(26))), "stock.insufficient", "documentNo");

        Assert.Equal("SN-1", Arg(error, "serial"));
    }

    [Fact]
    public async Task PW46_pages_of_the_posting_list_read_O_page_unfiltered_and_by_partition_and_range_and_scan_with_reversed_or_a_search()
    {
        // [SCENARIO] PW46 at a test size: 240 postings over 24 orders (the spec's 20,000 over 400 scale down), pages of 25.
        var h = NewHarness();
        var orders = new List<string>();
        for (var i = 0; i < 24; i++)
        {
            // One KIT reserves 10 SCREW, exactly the ten consumptions of 1 each below (100 KIT each would reserve all SCREW).
            var order = OrderNo(h.Run(CreateOrder(K, 1m, Nov(2))));
            h.Run(Release(order, Nov(2)));
            orders.Add(order);
        }

        var postings = new List<string>();
        for (var i = 0; i < 240; i++)
        {
            var date = Nov(3 + (i / 12));
            postings.Add(PostingNo(h.Run(Consume(orders[i % 24], date, Comp(1, 1m)))));
        }

        h.Run(ReversePosting(postings[^1], Nov(22)));

        var all = await RowsAsync(h.Kernel, List, Nov(25), Request(limit: 25));
        Assert.Equal(240, all.Count);
        Assert.Equal(240, all.Select(r => Txt(r, "no")).Distinct().Count());
        Assert.Equal(postings.AsEnumerable().Reverse(), Col(all, "no"));

        Assert.Equal(10, (await RowsAsync(h.Kernel, List, Nov(25), Request(Filters(("orderNo", orders[5])), limit: 3))).Count);
        Assert.Equal(240, (await RowsAsync(h.Kernel, List, Nov(25), Request(Filters(("kind", "consumption")), limit: 25))).Count);
        Assert.Equal(240, (await RowsAsync(h.Kernel, List, Nov(25), Request(Filters(("itemNo", Sw)), limit: 25))).Count);
        Assert.Equal(24, (await RowsAsync(h.Kernel, List, Nov(25), Request(limit: 7, ranges: ("postingDate", Nov(10), Nov(11))))).Count);
        Assert.Equal([postings[^1]], Col(await RowsAsync(h.Kernel, List, Nov(25), Request(Filters(("reversed", "true")), limit: 25), bounded: false), "no"));
        Assert.Equal(["MP-100"], Col(await RowsAsync(h.Kernel, List, Nov(25), Request(q: "mp-100", limit: 25), bounded: false), "no"));
    }
}
