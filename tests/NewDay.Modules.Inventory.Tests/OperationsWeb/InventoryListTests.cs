using System.Globalization;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Inventory.Tests.A2.InventoryA2TestData;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;
using static NewDay.Modules.Inventory.Tests.OperationsWeb.OperationsWebReads;

namespace NewDay.Modules.Inventory.Tests.OperationsWeb;

/// <summary>
/// docs/specs/operations-web.md (#504) section 2 on the Inventory module's reads: the item, location, stock document,
/// on-hand, position, stock ledger and inventory posting setup lists with search, the default order and its reverse,
/// filters and date ranges (OW10, OW12–OW14, OW16, OW18, OW19, OW20), the paging bounds (OW23, OW91), tenancy (OW90),
/// replay = state and simulate writes no index entry (OW92, OW93). Rows are read as JSON by their wire names.
/// </summary>
public sealed class InventoryListTests
{
    private const string F = "FILTER";

    private static CreateItem Filter() => new(Id(), F, "Filter", "PCS", Goods, ItemTracking.None, CostingMethod.Fifo);

    // ---- OW10, OW11, OW12: items ------------------------------------------------------------------------------------

    private static InMemoryKernel Ow10Kernel() => NewKernel(Filter(), new UpdateItem(Id(), S, Blocked: true));

    [Fact]
    public async Task OW10_item_list_in_number_order_with_search_filters_and_the_exact_reverse()
    {
        // [SCENARIO] OW10
        var kernel = Ow10Kernel();

        Assert.Equal([F, P, S, W], Col(await RowsAsync(kernel, "item.list"), "no"));
        Assert.Equal([P], Col(await RowsAsync(kernel, "item.list", Request(q: "paint"), bounded: false), "no"));
        Assert.Equal([P], Col(await RowsAsync(kernel, "item.list", Request(Filters(("tracking", "lot"))), bounded: false), "no"));
        Assert.Equal([S], Col(await RowsAsync(kernel, "item.list", Request(Filters(("blocked", "true"))), bounded: false), "no"));
        Assert.Equal([F], Col(await RowsAsync(kernel, "item.list", Request(Filters(("costingMethod", "fifo"))), bounded: false), "no"));
        Assert.Equal([W, S, P, F], Col(await RowsAsync(kernel, "item.list", Request(sort: "-no")), "no"));
        Assert.Equal([W, S, P, F], Col(await RowsAsync(kernel, "item.list", Request(sort: "-no", limit: 1)), "no"));
    }

    [Fact]
    public async Task OW10_productGroup_is_a_filter_of_the_item_list()
    {
        var kernel = NewKernel(Filter(), new CreateProductPostingGroup(Id(), "SPARES", "Spare parts"), new CreateItem(Id(), "BOLT", "Bolt", "PCS", "SPARES"));

        Assert.Equal(["BOLT"], Col(await RowsAsync(kernel, "item.list", Request(Filters(("productGroup", "SPARES"))), bounded: false), "no"));
    }

    [Fact]
    public async Task OW12_an_edited_description_shows_on_the_record_and_the_list()
    {
        // [SCENARIO] OW12: item.update from the record's Edit; the list reads the new description.
        var kernel = NewKernel();
        Run(kernel, new UpdateItem(Id(), W, Description: "Widget, blue"));

        Assert.Equal("Widget, blue", Txt(await RecordAsync(kernel, "item", W), "description"));
        Assert.Equal("Widget, blue", Txt((await RowsAsync(kernel, "item.list")).Single(r => Txt(r, "no") == W), "description"));
        Assert.Equal([W], Col(await RowsAsync(kernel, "item.list", Request(q: "blue"), bounded: false), "no"));
    }

    // ---- OW13: locations ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OW13_locations_in_code_order_with_bins_required_and_the_record_lists_its_bins()
    {
        // [SCENARIO] OW13
        var kernel = NewKernel(new UpdateLocation(Id(), Shop, Blocked: true));

        var rows = await RowsAsync(kernel, "location.list");
        Assert.Equal([(Main, true, false), (Shop, false, true)], rows.Select(r => (Txt(r, "code"), Bool(r, "binsRequired"), Bool(r, "blocked"))));
        Assert.Equal([Shop], Col(await RowsAsync(kernel, "location.list", Request(Filters(("blocked", "true"))), bounded: false), "code"));
        Assert.Equal([Main], Col(await RowsAsync(kernel, "location.list", Request(q: "main"), bounded: false), "code"));
        Assert.Equal([Shop, Main], Col(await RowsAsync(kernel, "location.list", Request(sort: "-code")), "code"));

        var main = await RecordAsync(kernel, "location", Main);
        Assert.Equal([A01, A02], main["bins"]!.AsArray().Select(b => Txt(b!.AsObject(), "code")));
    }

    // ---- OW14, OW15: stock documents ------------------------------------------------------------------------------------

    /// <summary>
    /// OW14's documents in a numbering the kernel can post (a SHOP issue needs SHOP stock first): a MAIN receipt (1 Nov), a
    /// SHOP receipt (2 Nov), a SHOP issue (5 Nov, reversed on 11 Nov), a transfer MAIN → SHOP (10 Nov), a bin move at MAIN
    /// (10 Nov), then receipts on 12 Nov until ST-10 and ST-11 exist (so "st-1" is a prefix of more than one number).
    /// </summary>
    private sealed record Ow14(InMemoryKernel Kernel, string MainReceipt, string ShopReceipt, string Issue, string Transfer, string BinMove, string[] Later);

    private static Ow14 Ow14Kernel()
    {
        var kernel = NewKernel();
        string Post(Command c) => Assert.Single(Run(kernel, c).Numbers, n => n.Series == Series).Value;
        var mainReceipt = Post(Receipt(Nov(1), Main, RLine(W, 10m, 12.50m, A01)));
        var shopReceipt = Post(Receipt(Nov(2), Shop, RLine(W, 5m, 10.00m)));
        var issue = Post(Issue(Nov(5), Shop, ILine(W, 1m)));
        var transfer = Post(Transfer(Nov(10), Main, Shop, TLine(W, 2m, fromBin: A01)));
        var move = Post(Move(Nov(10), Main, MLine(W, 1m, A01, A02)));
        var later = new List<string>();
        while (later.Count < 6)
        {
            later.Add(Post(Receipt(Nov(12), Main, RLine(W, 1m, 12.50m, A01))));
        }

        Run(kernel, Reverse(issue, Nov(11)));
        return new Ow14(kernel, mainReceipt, shopReceipt, issue, transfer, move, [.. later]);
    }

    private static int Number(string no) => int.Parse(no[(no.LastIndexOf('-') + 1)..], CultureInfo.InvariantCulture);

    [Fact]
    public async Task OW14_stock_documents_newest_first_with_kind_location_range_reversed_and_search()
    {
        // [SCENARIO] OW14
        var g = Ow14Kernel();
        var all = await RowsAsync(g.Kernel, "stock.document-list");

        var expected = all.OrderByDescending(r => DateOnly.Parse(Txt(r, "postingDate"), CultureInfo.InvariantCulture)).ThenByDescending(r => Number(Txt(r, "no"))).Select(r => Txt(r, "no"));
        Assert.Equal(expected, Col(all, "no"));
        Assert.All(g.Later.Concat([g.MainReceipt, g.ShopReceipt, g.Issue, g.Transfer, g.BinMove]), no => Assert.Contains(no, Col(all, "no")));
        Assert.Equal([g.Issue, g.ShopReceipt, g.MainReceipt], Col(all, "no").TakeLast(3));

        Assert.Equal([g.Transfer], Col(await RowsAsync(g.Kernel, "stock.document-list", Request(Filters(("kind", "transfer")))), "no"));
        Assert.Equal([g.BinMove], Col(await RowsAsync(g.Kernel, "stock.document-list", Request(Filters(("kind", "bin-move")))), "no"));

        // A transfer is listed under both of its locations.
        var atShop = Col(await RowsAsync(g.Kernel, "stock.document-list", Request(Filters(("locationCode", Shop)))), "no");
        Assert.Equal(all.Where(r => Txt(r, "locationCode") == Shop || Txt(r, "no") == g.Transfer).Select(r => Txt(r, "no")), atShop);
        Assert.Equal([g.Transfer, g.Issue, g.ShopReceipt], atShop.Where(no => no == g.Transfer || no == g.Issue || no == g.ShopReceipt));
        Assert.DoesNotContain(g.MainReceipt, atShop);
        Assert.Contains(g.Transfer, Col(await RowsAsync(g.Kernel, "stock.document-list", Request(Filters(("locationCode", Main)))), "no"));

        Assert.Equal([g.Issue], Col(await RowsAsync(g.Kernel, "stock.document-list", Request(ranges: ("postingDate", Nov(5), Nov(9)))), "no"));
        Assert.Equal(new[] { g.Transfer, g.BinMove }.OrderByDescending(Number), Col(await RowsAsync(g.Kernel, "stock.document-list", Request(ranges: ("postingDate", Nov(10), Nov(10)))), "no"));
        Assert.Equal([g.Issue], Col(await RowsAsync(g.Kernel, "stock.document-list", Request(Filters(("reversed", "true"))), bounded: false), "no"));
        Assert.True(Bool(all.Single(r => Txt(r, "no") == g.Issue), "reversed"));

        var st1 = Col(await RowsAsync(g.Kernel, "stock.document-list", Request(q: "st-1"), bounded: false), "no");
        Assert.Equal(Col(all, "no").Where(no => no == "ST-1" || no.StartsWith("ST-1", StringComparison.Ordinal)), st1);
        Assert.Contains("ST-1", st1);
        Assert.Contains("ST-10", st1);
        Assert.DoesNotContain("ST-2", st1);
    }

    [Fact]
    public async Task OW14_the_reverse_of_the_default_order_is_its_exact_reverse()
    {
        var g = Ow14Kernel();
        var forward = Col(await RowsAsync(g.Kernel, "stock.document-list"), "no");

        Assert.Equal(forward.Reverse(), Col(await RowsAsync(g.Kernel, "stock.document-list", Request(sort: "postingDate", limit: 3)), "no"));
    }

    [Fact]
    public async Task OW14_itemNo_is_a_partitioned_filter_of_the_document_list()
    {
        var g = Ow14Kernel();
        var paint = Assert.Single(Run(g.Kernel, Receipt(Nov(13), Shop, RLine(P, 1m, 1m, lot: "L1"))).Numbers).Value;

        Assert.Equal([paint], Col(await RowsAsync(g.Kernel, "stock.document-list", Request(Filters(("itemNo", P)))), "no"));
    }

    [Fact]
    public async Task OW15_a_posted_receipt_is_listed_first()
    {
        // [SCENARIO] OW15: posting the New stock receipt form lists the new document first.
        var g = Ow14Kernel();
        var no = Assert.Single(Run(g.Kernel, Receipt(Today, Main, RLine(W, 1m, 1m, A01))).Numbers).Value;

        Assert.Equal(no, Txt((await RowsAsync(g.Kernel, "stock.document-list", Request(limit: 1)))[0], "no"));
    }

    // ---- OW16: on hand ----------------------------------------------------------------------------------------------

    private static InMemoryKernel Ow16Kernel() => NewKernel(
        Receipt(Nov(2), Main, RLine(W, 10m, 12.50m, A01)),
        Receipt(Nov(2), Shop, RLine(P, 4m, 4.20m, lot: "L1", lotExpiry: new DateOnly(2026, 12, 31))),
        Receipt(Nov(2), Main, RLine(S, 2m, 350.00m, A02, serials: ["S-1", "S-2"])));

    [Fact]
    public async Task OW16_on_hand_in_item_location_bin_lot_serial_order_with_description_unit_and_search()
    {
        // [SCENARIO] OW16
        var kernel = Ow16Kernel();
        var rows = await RowsAsync(kernel, "stock.on-hand");

        Assert.Equal(
            [(P, Shop, null, "L1", "2026-12-31", null, 4m), (S, Main, A02, null, null, "S-1", 1m), (S, Main, A02, null, null, "S-2", 1m), (W, Main, A01, null, null, null, 10m)],
            rows.Select(r => (Txt(r, "itemNo"), Txt(r, "locationCode"), Opt(r, "bin"), Opt(r, "lot"), Opt(r, "lotExpiry"), Opt(r, "serial"), Num(r, "quantity"))));
        Assert.Equal(("Widget", "PCS"), (Txt(rows[3], "description"), Txt(rows[3], "unit")));

        Assert.Equal([P], Col(await RowsAsync(kernel, "stock.on-hand", Request(Filters(("itemNo", P)))), "itemNo"));
        var s2 = Assert.Single(await RowsAsync(kernel, "stock.on-hand", Request(q: "s-2"), bounded: false));
        Assert.Equal("S-2", Opt(s2, "serial"));
        Assert.Equal(["L1"], (await RowsAsync(kernel, "stock.on-hand", Request(q: "l1"), bounded: false)).Select(r => Opt(r, "lot")));
        Assert.Equal([W], Col(await RowsAsync(kernel, "stock.on-hand", Request(q: "widg"), bounded: false), "itemNo"));
    }

    // ---- OW18: stock value -------------------------------------------------------------------------------------------

    [Fact]
    public async Task OW18_the_position_has_description_and_unit_and_filters_by_cost_pending()
    {
        // [SCENARIO] OW18: WIDGET at MAIN 10 for 125.00 and at SHOP 4 for 50.00 costed; FILTER pending.
        var costing = global::NewDay.Modules.Inventory.Tests.B.CostingTestData.NewCosting(
            Receipt(Nov(2), Main, RLine(W, 10m, 12.50m, A01)),
            Receipt(Nov(2), Shop, RLine(W, 4m, 12.50m)));
        costing.Stop();
        costing.Run(Receipt(Nov(3), Main, RLine(F, 2m, 3.00m, A01)));

        var rows = await RowsAsync(costing.Kernel, "stock.position");
        Assert.Equal(
            [(F, "Filter", "PCS", Main, 2m, true), (W, "Widget", "PCS", Main, 10m, false), (W, "Widget", "PCS", Shop, 4m, false)],
            rows.Select(r => (Txt(r, "itemNo"), Txt(r, "description"), Txt(r, "unit"), Txt(r, "locationCode"), Num(r, "quantity"), Bool(r, "costPending"))));
        var widgetMain = rows[1];
        Assert.Equal((125.00m, 12.500000m), (Num(widgetMain, "value"), Num(widgetMain, "unitCost")));
        Assert.Equal((50.00m, 12.500000m), (Num(rows[2], "value"), Num(rows[2], "unitCost")));

        Assert.Equal([(W, Main), (W, Shop)], (await RowsAsync(costing.Kernel, "stock.position", Request(Filters(("itemNo", W))))).Select(r => (Txt(r, "itemNo"), Txt(r, "locationCode"))));
        Assert.Equal([F], Col(await RowsAsync(costing.Kernel, "stock.position", Request(Filters(("costPending", "true"))), bounded: false), "itemNo"));
        Assert.Equal([W], Col(await RowsAsync(costing.Kernel, "stock.position", Request(q: "widget"), bounded: false), "itemNo").Distinct());
    }

    // ---- OW19: stock ledger -----------------------------------------------------------------------------------------

    [Fact]
    public async Task OW19_the_ledger_takes_a_posting_date_range_newest_first_and_each_line_names_its_documents_record()
    {
        // [SCENARIO] OW19 (the stock documents' part; the order documents are in the Orders tests): documentEntity is derived
        // from kind (receipt, issue, transfer-out/in, bin-move-out/in, reversal → stock-document).
        var g = Ow14Kernel();

        var all = await RowsAsync(g.Kernel, "stock.ledger", Request(Filters(("itemNo", W))));
        var from3 = await RowsAsync(g.Kernel, "stock.ledger", Request(Filters(("itemNo", W)), ranges: ("postingDate", Nov(3), null)));

        Assert.Equal(all.Where(r => string.CompareOrdinal(Txt(r, "postingDate"), "2026-11-03") >= 0).Select(r => r.ToJsonString()), from3.Select(r => r.ToJsonString()));
        Assert.DoesNotContain(g.MainReceipt, Col(from3, "documentNo"));
        Assert.Equal(from3.Select(r => Txt(r, "postingDate")).OrderDescending(StringComparer.Ordinal), Col(from3, "postingDate"));
        Assert.Contains(from3, r => Txt(r, "kind") == "transfer-in" && Txt(r, "documentNo") == g.Transfer);
        Assert.All(all, r => Assert.Equal("stock-document", Opt(r, "documentEntity")));

        var to5 = await RowsAsync(g.Kernel, "stock.ledger", Request(Filters(("itemNo", W)), ranges: ("postingDate", null, Nov(5))));
        Assert.Equal(new[] { g.MainReceipt, g.ShopReceipt, g.Issue }.Order(StringComparer.Ordinal), Col(to5, "documentNo").Distinct().Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(W)]
    public async Task OW19_M1_a_reversal_of_a_stock_document_links_to_that_stock_document(string? itemNo)
    {
        // Review of #512, M1: on the grid (unfiltered) and in the item's Stock ledger related list (itemNo), the reversal
        // row of the reversed issue opens the stock document it reverses, an existing record.
        var g = Ow14Kernel();

        var rows = await RowsAsync(g.Kernel, "stock.ledger", itemNo is null ? Request() : Request(Filters(("itemNo", itemNo))));
        var reversal = Assert.Single(rows, r => Txt(r, "kind") == "reversal");

        Assert.Equal(("stock-document", g.Issue), (Opt(reversal, "documentEntity"), Txt(reversal, "documentNo")));
        Assert.NotNull(await RecordOrNullAsync(g.Kernel, "stock-document", Txt(reversal, "documentNo")));
    }

    [Fact]
    public async Task OW19_the_ledger_range_combines_with_the_item_and_location_partition()
    {
        var g = Ow14Kernel();
        var rows = await RowsAsync(g.Kernel, "stock.ledger", Request(Filters(("itemNo", W), ("locationCode", Shop)), ranges: ("postingDate", Nov(10), Nov(10))));

        Assert.Equal([(g.Transfer, "transfer-in", 2m)], rows.Select(r => (Txt(r, "documentNo"), Txt(r, "kind"), Num(r, "quantity"))));
        Assert.Equal(["ST-1"], Col(await RowsAsync(g.Kernel, "stock.ledger", Request(q: "st-1", ranges: ("postingDate", Nov(1), Nov(1))), bounded: false), "documentNo").Distinct());
    }

    // ---- OW20: inventory posting setup --------------------------------------------------------------------------------

    [Fact]
    public async Task OW20_the_inventory_posting_setup_list_in_group_order_with_all_four_accounts()
    {
        // [SCENARIO] OW20: GOODS 1500 4000 — —; a group with all four accounts.
        var kernel = NewKernel(
            new CreateProductPostingGroup(Id(), "PARTS", "Parts"),
            new SetInventoryPostingSetup(Id(), Goods, InventoryAccount, Adjustment),
            new SetInventoryPostingSetup(Id(), "PARTS", InventoryAccount, Adjustment, OtherExpense, OtherExpense));

        var rows = await RowsAsync(kernel, "inventory-posting-setup.list");
        var groups = Col(rows, "productGroup");
        Assert.Equal(groups.Order(StringComparer.Ordinal), groups);
        var goods = rows.Single(r => Txt(r, "productGroup") == Goods);
        Assert.Equal((InventoryAccount, Adjustment, (string?)null, (string?)null), (Txt(goods, "inventoryAccount"), Txt(goods, "adjustmentAccount"), Opt(goods, "purchasePriceVarianceAccount"), Opt(goods, "standardRevaluationAccount")));
        var parts = rows.Single(r => Txt(r, "productGroup") == "PARTS");
        Assert.Equal((OtherExpense, OtherExpense), (Opt(parts, "purchasePriceVarianceAccount"), Opt(parts, "standardRevaluationAccount")));
        Assert.Equal(["PARTS"], Col(await RowsAsync(kernel, "inventory-posting-setup.list", Request(q: "par"), bounded: false), "productGroup"));
        Assert.Equal(groups.Reverse(), Col(await RowsAsync(kernel, "inventory-posting-setup.list", Request(sort: "-productGroup")), "productGroup"));

        var record = await RecordAsync(kernel, "inventory-posting-setup", "PARTS");
        Assert.Equal((OtherExpense, OtherExpense), (Opt(record, "purchasePriceVarianceAccount"), Opt(record, "standardRevaluationAccount")));
    }

    // ---- OW23, OW91: paging bounds ------------------------------------------------------------------------------------

    [Fact]
    public async Task OW23_every_page_of_every_inventory_list_reads_O_page_unfiltered_and_with_partitions_and_ranges()
    {
        // [SCENARIO] OW23 at a test size: 300 items, 1,200 documents (ledger lines and on-hand buckets), pages of 100.
        var kernel = NewKernel();
        for (var i = 1; i <= 297; i++)
        {
            Run(kernel, new CreateItem(Id(), $"I{i:D4}", $"Item {i}", "PCS", Goods));
        }

        for (var i = 0; i < 1_200; i++)
        {
            var item = $"I{(i % 297) + 1:D4}";
            var day = Nov(1 + (i / 60)); // dates never go back for an item (no backdating): 60 documents a day, 1–20 Nov
            Run(kernel, i % 2 == 0 ? Receipt(day, Main, RLine(item, 1m, 1m, i % 4 == 0 ? A01 : A02)) : Receipt(day, Shop, RLine(item, 1m, 1m)));
        }

        for (var i = 50; i <= 250; i += 50)
        {
            Run(kernel, new UpdateItem(Id(), $"I{i:D4}", Blocked: true));
        }

        Assert.Equal(300, (await RowsAsync(kernel, "item.list", Request(limit: 100))).Count);
        Assert.Equal(2, (await RowsAsync(kernel, "location.list", Request(limit: 100))).Count);
        Assert.Equal(1_200, (await RowsAsync(kernel, "stock.document-list", Request(limit: 100))).Count);
        Assert.Equal(600, (await RowsAsync(kernel, "stock.document-list", Request(Filters(("locationCode", Shop)), limit: 100))).Count);
        Assert.Equal(1_200, (await RowsAsync(kernel, "stock.document-list", Request(Filters(("kind", "receipt")), limit: 100))).Count);
        var byDate = await RowsAsync(kernel, "stock.document-list", Request(limit: 100, ranges: ("postingDate", Nov(5), Nov(9))));
        Assert.Equal(300, byDate.Count);
        Assert.Equal(1_200, (await RowsAsync(kernel, "stock.ledger", Request(limit: 100))).Count);
        Assert.Equal(300, (await RowsAsync(kernel, "stock.ledger", Request(limit: 100, ranges: ("postingDate", Nov(5), Nov(9))))).Count);
        Assert.Equal(600, (await RowsAsync(kernel, "stock.ledger", Request(Filters(("locationCode", Main)), limit: 100))).Count);
        Assert.NotEmpty(await RowsAsync(kernel, "stock.on-hand", Request(limit: 100)));
        Assert.NotEmpty(await RowsAsync(kernel, "stock.on-hand", Request(Filters(("locationCode", Shop)), limit: 100)));
        Assert.NotEmpty(await RowsAsync(kernel, "stock.position", Request(Filters(("locationCode", Main)), limit: 100)));

        // Scans: at most ScanBudget index rows a page, then an early page with a cursor; every match once.
        Assert.Equal(5, (await RowsAsync(kernel, "item.list", Request(Filters(("blocked", "true")), limit: 100), bounded: false)).Count);
        Assert.Empty(await RowsAsync(kernel, "stock.document-list", Request(Filters(("reversed", "true")), limit: 100), bounded: false));
        Assert.Equal(["I0297"], Col(await RowsAsync(kernel, "item.list", Request(q: "i0297", limit: 100), bounded: false), "no"));
    }

    [Fact]
    public async Task OW91_the_last_page_has_no_cursor_and_every_row_comes_once_in_order()
    {
        // [SCENARIO] OW91 (inventory posting setups) with 30 product groups and limit 7.
        var kernel = NewKernel();
        for (var i = 1; i <= 30; i++)
        {
            Run(kernel, new CreateProductPostingGroup(Id(), $"G{i:D2}", $"Group {i}"));
            Run(kernel, new SetInventoryPostingSetup(Id(), $"G{i:D2}", InventoryAccount, Adjustment));
        }

        var rows = Col(await RowsAsync(kernel, "inventory-posting-setup.list", Request(limit: 7)), "productGroup");
        Assert.Equal(rows.Distinct().Count(), rows.Length);
        Assert.Equal(rows.Order(StringComparer.Ordinal), rows);
        Assert.Contains("G30", rows);

        var last = await PageAsync(kernel, "inventory-posting-setup.list", Request(limit: 500));
        Assert.Null(last.Next);
    }

    // ---- OW90: tenancy ------------------------------------------------------------------------------------------------

    private static readonly CompanyId Teine = new(new Guid("00000000-0000-4000-8000-00000000504b"));

    private static CommandContext InTeine => TestContexts.Default with { Company = Teine };

    private static InMemoryKernel TwoCompanies()
    {
        var kernel = Ow16Kernel();
        Run(kernel, new CreateCompany(Id(), Teine.Value, "Teine OÜ", "87654321", "EUR", "EE", new DateOnly(2026, 1, 1)), InTeine);
        Run(kernel, ApplyPack(), InTeine);
        Run(kernel, new CreateItem(Id(), "WIDGET-2", "Widget two", "PCS", Goods), InTeine);
        Run(kernel, new CreateLocation(Id(), "TEINE", "Teine ladu"), InTeine);
        Run(kernel, Receipt(Nov(3), "TEINE", RLine("WIDGET-2", 1m, 1m)), InTeine);
        return kernel;
    }

    [Theory]
    [InlineData("item.list")]
    [InlineData("location.list")]
    [InlineData("stock.document-list")]
    [InlineData("stock.on-hand")]
    [InlineData("stock.position")]
    [InlineData("stock.ledger")]
    [InlineData("inventory-posting-setup.list")]
    public async Task OW90_a_list_never_shows_a_row_of_another_company(string query)
    {
        // [SCENARIO] OW90
        var kernel = TwoCompanies();

        var demo = await RowsAsync(kernel, query);
        Assert.DoesNotContain(demo, r => r.ToJsonString().Contains("WIDGET-2", StringComparison.Ordinal) || r.ToJsonString().Contains("TEINE", StringComparison.Ordinal));
        var teine = await RowsAsync(kernel, query, company: Teine);
        Assert.DoesNotContain(teine, r => r.ToJsonString().Contains("\"" + W + "\"", StringComparison.Ordinal));
        Assert.DoesNotContain(await RowsAsync(kernel, query, Request(q: "widget-2"), bounded: false), _ => true);
    }

    [Fact]
    public async Task OW90_another_companys_item_does_not_exist_here()
    {
        var kernel = TwoCompanies();

        Assert.Null(await RecordOrNullAsync(kernel, "item", "WIDGET-2"));
        Assert.NotNull(await RecordOrNullAsync(kernel, "item", "WIDGET-2", Teine));
    }

    // ---- OW92, OW93: replay and simulate --------------------------------------------------------------------------------

    private static readonly (string Query, IReadOnlyDictionary<string, string>? Filters)[] InventoryLists =
    [
        ("item.list", null), ("location.list", null), ("stock.document-list", null), ("stock.document-list", Filters(("locationCode", Shop))),
        ("stock.on-hand", null), ("stock.position", null), ("stock.ledger", null), ("stock.ledger", Filters(("itemNo", W))), ("inventory-posting-setup.list", null),
    ];

    private static readonly Gen<Command> StepGen = Gen.OneOf(
        Gen.Select(Gen.Int[1, 20], Gen.Int[1, 9], (day, q) => (Command)Receipt(Nov(day), Main, RLine(W, q, 2.50m, A01))),
        Gen.Select(Gen.Int[1, 20], Gen.Int[1, 9], (day, q) => (Command)Receipt(Nov(day), Shop, RLine(W, q, 3.00m))),
        Gen.Select(Gen.Int[1, 20], Gen.Int[1, 3], (day, q) => (Command)Issue(Nov(day), Shop, ILine(W, q))),
        Gen.Select(Gen.Int[1, 20], Gen.Int[1, 3], (day, q) => (Command)Transfer(Nov(day), Main, Shop, TLine(W, q, fromBin: A01))),
        Gen.Select(Gen.Int[1, 12], Gen.Int[13, 20], (n, day) => (Command)Reverse("ST-" + n.ToString(CultureInfo.InvariantCulture), Nov(day))),
        Gen.Int[0, 3].Select(i => (Command)new UpdateItem(Id(), W, Description: new[] { "Widget", "widget", "Õun", "Zeta" }[i])));

    [Fact]
    public void OW92_paging_every_inventory_list_returns_every_row_once_in_order_and_the_replay_pages_the_same()
    {
        // [SCENARIO] OW92 (property, as L26): random documents, reversals and renames; any page size.
        Gen.Select(StepGen.Array[1, 15], Gen.Int[1, 6], (steps, limit) => (steps, limit)).Sample(sample =>
        {
            var kernel = NewKernel();
            foreach (var step in sample.steps)
            {
                _ = kernel.Execute(TestContexts.Default, CommandPlan.Of(step));
            }

            var text = ListsTextAsync(kernel, sample.limit, InventoryLists).GetAwaiter().GetResult();
            var documents = RowsAsync(kernel, "stock.document-list", Request(limit: sample.limit)).GetAwaiter().GetResult();
            Assert.Equal(documents.Select(r => Txt(r, "no")).Distinct().Count(), documents.Count);
            Assert.Equal(text, ListsTextAsync(kernel.Replay(), sample.limit, InventoryLists).GetAwaiter().GetResult());
        }, iter: 40);
    }

    [Fact]
    public async Task OW93_a_simulated_receipt_transfer_and_reversal_write_no_list_entry()
    {
        // [SCENARIO] OW93 (L2): every list reads as before a simulation.
        var g = Ow14Kernel();
        var before = await ListsTextAsync(g.Kernel, 50, InventoryLists);

        _ = g.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(Receipt(Today, Shop, RLine(W, 3m, 1m))));
        _ = g.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(Transfer(Today, Main, Shop, TLine(W, 1m, fromBin: A01))));
        _ = g.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(Reverse(g.Transfer, Today)));
        _ = g.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(new UpdateItem(Id(), W, Description: "Simulated")));

        Assert.Equal(before, await ListsTextAsync(g.Kernel, 50, InventoryLists));
    }
}
