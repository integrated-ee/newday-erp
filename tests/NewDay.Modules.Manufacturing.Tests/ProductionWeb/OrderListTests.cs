using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing.Tests.OperationsWeb;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ProductionWeb.ProductionWebKit;

namespace NewDay.Modules.Manufacturing.Tests.ProductionWeb;

/// <summary>
/// docs/specs/production-web.md (#517) section 2: the production order list on G-LIST (PW10, PW14, PW15) and the amended
/// order-list behaviour of manufacturing.md "Read models" (newest first in number order, <c>startDate</c> as a range,
/// description and output read when the page is read). PW11's refusals are REST (NewDay.Contracts.Tests
/// ProductionWebRestTests). Item descriptions are those of the test kit: TABLE-P is "Table, painted" there (the spec's
/// table says "Painted table"; erratum PW-E2).
/// </summary>
public sealed class OrderListTests
{
    private static readonly DateOnly Today = Nov(20);

    private const string List = "production.order-list";

    /// <summary>G-LIST's orders by number (MO-1 … MO-6), built with commands in the spec's order.</summary>
    internal sealed record GList(ManufacturingHarness H, string[] No);

    /// <summary>
    /// G-LIST: create MO-1 TABLE 10 (2 Nov), MO-2 KIT 10 (2 Nov), MO-3 MACHINE 2 (3 Nov), MO-4 TABLE 10 (25 Nov, due 30 Nov),
    /// MO-5 TABLE 10 (4 Nov), MO-6 TABLE-P 5 (5 Nov); release MO-1, MO-2, MO-3, MO-5; post G-K's consumption and first
    /// output on MO-2 (output 4), then G-MO1 on MO-1; close MO-5 (reason "stop", the default context's); cancel MO-6.
    /// </summary>
    internal static GList BuildGList(params Command[] more)
    {
        var h = NewHarness(more);
        string[] no =
        [
            OrderNo(h.Run(CreateOrder(T, 10m, Nov(2)))),
            OrderNo(h.Run(CreateOrder(K, 10m, Nov(2)))),
            OrderNo(h.Run(CreateOrder(M, 2m, Nov(3)))),
            OrderNo(h.Run(new CreateProductionOrder(Id(), T, Plant, Nov(25), 10m, DueDate: Nov(30)))),
            OrderNo(h.Run(CreateOrder(T, 10m, Nov(4)))),
            OrderNo(h.Run(CreateOrder(Tp, 5m, Nov(5)))),
        ];
        Assert.Equal(["MO-1", "MO-2", "MO-3", "MO-4", "MO-5", "MO-6"], no);
        h.Run(Release(no[0], Nov(2)));
        h.Run(Release(no[1], Nov(2)));
        h.Run(Release(no[2], Nov(3)));
        h.Run(Release(no[4], Nov(4)));
        // MO-2's postings first: G-K's consumption is dated 2 Nov and G-MO1's 3 Nov, and stock refuses a backdated movement
        // on SCREW (stock.backdated), so the two givens are posted in date order (erratum PW-E1).
        h.Run(Consume(no[1], Nov(2), Comp(1, 100m), Comp(2, 5m, lot: "L-R1")));
        h.Run(Output(no[1], Nov(3), 4m));
        h.Run(Consume(no[0], Nov(3), Comp(1, 42m), Comp(2, 160m), Comp(3, 5m, lot: "L-R1")));
        h.Run(Time(no[0], Nov(4), Op(10, 3.5m), Op(20, 5.5m)));
        h.Run(Output(no[0], Nov(5), 10m, lot: "T-1"));
        h.Run(CloseOrder(no[4], Nov(6)));
        h.Run(new CancelProductionOrder(Id(), no[5]));
        return new GList(h, no);
    }

    private static (string No, string Item, string Description, string Location, string Status, string Start, string? Due, decimal Quantity, decimal Output) Shape(JsonObject r) =>
        (Txt(r, "orderNo"), Txt(r, "itemNo"), Txt(r, "description"), Txt(r, "locationCode"), Txt(r, "status"), Txt(r, "startDate"), Opt(r, "dueDate"), Num(r, "quantity"), Num(r, "outputQuantity"));

    [Fact]
    public async Task PW10_the_order_list_newest_first_with_description_location_due_date_and_output()
    {
        // [SCENARIO] PW10 (the unfiltered list)
        var g = BuildGList();

        var rows = await RowsAsync(g.H.Kernel, List, Today);

        Assert.Equal(
            [
                ("MO-6", Tp, "Table, painted", Plant, "cancelled", "2026-11-05", (string?)null, 5m, 0m),
                ("MO-5", T, "Table", Plant, "closed", "2026-11-04", null, 10m, 0m),
                ("MO-4", T, "Table", Plant, "draft", "2026-11-25", "2026-11-30", 10m, 0m),
                ("MO-3", M, "Machine", Plant, "released", "2026-11-03", null, 2m, 0m),
                ("MO-2", K, "Kit", Plant, "released", "2026-11-02", null, 10m, 4m),
                ("MO-1", T, "Table", Plant, "released", "2026-11-02", null, 10m, 10m),
            ],
            rows.Select(Shape));
    }

    [Fact]
    public async Task PW10_status_item_search_start_date_range_and_the_exact_reverse()
    {
        // [SCENARIO] PW10 (?status=draft; ?itemNo=TABLE; ?q=kit; ?startDateFrom=2026-11-04&startDateTo=2026-11-30; ?sort=orderNo)
        var g = BuildGList();
        var k = g.H.Kernel;

        Assert.Equal(["MO-4"], Col(await RowsAsync(k, List, Today, Request(Filters(("status", "draft")))), "orderNo"));
        Assert.Equal(["MO-5", "MO-4", "MO-1"], Col(await RowsAsync(k, List, Today, Request(Filters(("itemNo", T)))), "orderNo"));
        Assert.Equal(["MO-2"], Col(await RowsAsync(k, List, Today, Request(q: "kit"), bounded: false), "orderNo"));
        Assert.Equal(["MO-6", "MO-5", "MO-4"], Col(await RowsAsync(k, List, Today, Request(ranges: ("startDate", Nov(4), Nov(30))), bounded: false), "orderNo"));
        Assert.Equal(["MO-1", "MO-2", "MO-3", "MO-4", "MO-5", "MO-6"], Col(await RowsAsync(k, List, Today, Request(sort: "orderNo")), "orderNo"));
        Assert.Equal(["MO-6", "MO-5", "MO-4", "MO-3", "MO-2", "MO-1"], Col(await RowsAsync(k, List, Today, Request(sort: "-orderNo")), "orderNo"));
    }

    [Fact]
    public async Task PW10_status_and_item_combined_reads_the_item_partition_and_checks_the_status()
    {
        // [SCENARIO] PW10 / "The lists": the status-and-item combination (as shipped).
        var g = BuildGList();

        Assert.Equal(["MO-1"], Col(await RowsAsync(g.H.Kernel, List, Today, Request(Filters(("itemNo", T), ("status", "released")))), "orderNo"));
        Assert.Equal(["MO-6"], Col(await RowsAsync(g.H.Kernel, List, Today, Request(Filters(("status", "cancelled")))), "orderNo"));
        Assert.Equal(["MO-5"], Col(await RowsAsync(g.H.Kernel, List, Today, Request(Filters(("locationCode", Plant), ("status", "closed"))), bounded: false), "orderNo"));
    }

    [Fact]
    public async Task PW10_newest_first_is_number_order_not_text_order()
    {
        // [SCENARIO] PW10, decision 3 ("in number order"): MO-10 … MO-12 come before MO-9, and the reverse puts MO-9 before MO-10.
        var h = NewHarness();
        for (var i = 0; i < 12; i++)
        {
            h.Run(CreateOrder(T, 1m, Nov(2)));
        }

        var rows = Col(await RowsAsync(h.Kernel, List, Today, Request(limit: 5)), "orderNo");
        Assert.Equal(["MO-12", "MO-11", "MO-10", "MO-9", "MO-8", "MO-7", "MO-6", "MO-5", "MO-4", "MO-3", "MO-2", "MO-1"], rows);
        var ascending = Col(await RowsAsync(h.Kernel, List, Today, Request(sort: "orderNo", limit: 5)), "orderNo");
        Assert.Equal(rows.Reverse(), ascending);
    }

    [Fact]
    public async Task PW12_a_new_order_executed_from_the_list_is_MO_7_draft_and_first_on_the_list()
    {
        // [SCENARIO] PW12 (the list after execute; the form itself is the generated form of production.create-order)
        var g = BuildGList();

        var created = g.H.RunSimulated(new CreateProductionOrder(Id(), T, Plant, Nov(20), 10m));

        Assert.Equal("MO-7", OrderNo(created));
        var first = (await RowsAsync(g.H.Kernel, List, Today, Request(limit: 1)))[0];
        Assert.Equal(("MO-7", "draft", "2026-11-20"), (Txt(first, "orderNo"), Txt(first, "status"), Txt(first, "startDate")));
        Assert.Equal("MO-1", Txt(await RecordAsync(g.H.Kernel, "production-order", "MO-1", Today), "no"));
    }

    [Fact]
    public async Task PW14_the_description_is_read_when_the_page_is_read()
    {
        // [SCENARIO] PW14: TABLE renamed "Dining table"; no index key holds a description, so the list shows the new name
        // at once, also on the replay.
        var g = BuildGList();
        g.H.Run(new UpdateItem(Id(), T, Description: "Dining table"));

        var rows = await RowsAsync(g.H.Kernel, List, Today);

        Assert.Equal("Dining table", Txt(rows.Single(r => Txt(r, "orderNo") == "MO-1"), "description"));
        Assert.Equal("Kit", Txt(rows.Single(r => Txt(r, "orderNo") == "MO-2"), "description"));
        Assert.Equal(["MO-5", "MO-4", "MO-1"], Col(await RowsAsync(g.H.Kernel, List, Today, Request(q: "dining"), bounded: false), "orderNo"));
    }

    [Fact]
    public async Task PW15_pages_read_O_page_with_one_item_read_per_distinct_item_and_the_search_finds_each_Zeta_order_once()
    {
        // [SCENARIO] PW15 at a test size: 600 orders of 6 items (the spec's 10,000 of 40 scale down), 3 of item ZETA among
        // them; pages of 100, the first, middle and last; status and item partitions; the search through its cursors.
        var h = NewHarness(
            Item("ZETA", "Zeta frame", "PCS", Products, CostingMethod.Fifo),
            Bom("ZETA", V1Code, Oct(1), Line(B, 1m)),
            Certify("ZETA", V1Code));
        string[] items = [T, K, M, Tp, Ms, T];
        for (var i = 0; i < 600; i++)
        {
            var item = i is 16 or 303 or 584 ? "ZETA" : items[i % items.Length];
            var no = OrderNo(h.Run(CreateOrder(item, 1m, Nov(2))));
            if (i % 3 == 0)
            {
                h.Run(Release(no, Nov(2)));
            }
        }

        var all = await RowsAsync(h.Kernel, List, Today, Request(limit: 100));
        Assert.Equal(600, all.Count);
        Assert.Equal(600, all.Select(r => Txt(r, "orderNo")).Distinct().Count());
        Assert.Equal("MO-600", Txt(all[0], "orderNo"));
        Assert.Equal("MO-1", Txt(all[^1], "orderNo"));

        // At most one item read per distinct item on a page (a per-read cache, OW39a).
        var store = new RecordingStateStore(h.Kernel);
        var page = await PageAsync(h.Kernel, List, Request(limit: 100), Today, store);
        var distinct = page.Rows.Select(WireJson).Select(r => Txt(r, "itemNo")).Distinct().Count();
        var itemReads = store.Reads.Count(s => s.Category == InventoryStreams.ItemCategory);
        Assert.True(itemReads <= distinct, $"read {itemReads} items for {distinct} distinct items on the page");

        Assert.Equal(200, (await RowsAsync(h.Kernel, List, Today, Request(Filters(("status", "released")), limit: 100))).Count);
        Assert.Equal(200, (await RowsAsync(h.Kernel, List, Today, Request(Filters(("itemNo", T)), limit: 100))).Count);
        Assert.Equal(["MO-585", "MO-304", "MO-17"], Col(await RowsAsync(h.Kernel, List, Today, Request(q: "zeta", limit: 100), bounded: false), "orderNo"));
    }
}
