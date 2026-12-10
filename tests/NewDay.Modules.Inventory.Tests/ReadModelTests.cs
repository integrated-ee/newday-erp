using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests;

/// <summary>docs/specs/inventory.md §9 Read models and explain, part A1: INV90, INV91, INV93–INV96.</summary>
public sealed class ReadModelTests
{
    private static (string, string, string?, string?, string?, decimal) Key(StockOnHandRow r) =>
        (r.ItemNo, r.LocationCode, r.Bin, r.Lot, r.Serial, r.Quantity);

    [Fact]
    public async Task INV90_on_hand_is_sorted_by_item_location_bin_lot_serial_and_filters_give_subsets()
    {
        var kernel = NewKernel(Inv21(), Inv24(), Inv26());

        var all = await All<StockOnHandRow>(kernel, InventoryReadNames.OnHand);
        Assert.Equal(
            new (string, string, string?, string?, string?, decimal)[]
            {
                (P, Shop, null, "L-1", null, 20m),
                (S, Main, A02, null, "SN-1", 1m),
                (S, Main, A02, null, "SN-2", 1m),
                (W, Main, A01, null, null, 10m),
                (W, Main, A02, null, null, 5m),
            },
            all.Select(Key));
        var widget = Assert.Single(all, r => r.ItemNo == W && r.Bin == A01);
        Assert.Equal(("Widget", "PCS"), (widget.Description, widget.Unit));

        Assert.Equal(all.Where(r => r.ItemNo == W).Select(Key), (await All<StockOnHandRow>(kernel, InventoryReadNames.OnHand, Filter(("itemNo", W)))).Select(Key));
        Assert.Equal(all.Where(r => r.LocationCode == Shop).Select(Key), (await All<StockOnHandRow>(kernel, InventoryReadNames.OnHand, Filter(("locationCode", Shop)))).Select(Key));
        Assert.Equal(all.Where(r => r.Lot == "L-1").Select(Key), (await All<StockOnHandRow>(kernel, InventoryReadNames.OnHand, Filter(("lot", "L-1")))).Select(Key));
        Assert.Equal(all.Where(r => r.Serial == "SN-2").Select(Key), (await All<StockOnHandRow>(kernel, InventoryReadNames.OnHand, Filter(("serial", "SN-2")))).Select(Key));
        Assert.Equal(all.Where(r => r.Bin == A02).Select(Key), (await All<StockOnHandRow>(kernel, InventoryReadNames.OnHand, Filter(("bin", A02)))).Select(Key));

        // A page of 2 has a cursor; following it gives the rest with no repeats.
        var first = await Page(kernel, InventoryReadNames.OnHand, null, null, 2);
        Assert.Equal(2, first.Rows.Count);
        Assert.NotNull(first.Next);
        var paged = await All<StockOnHandRow>(kernel, InventoryReadNames.OnHand, limit: 2);
        Assert.Equal(all.Select(Key), paged.Select(Key));
    }

    [Fact]
    public async Task INV91_an_emptied_item_has_no_on_hand_rows_and_a_zero_position_with_no_unit_cost()
    {
        var kernel = NewKernel(Inv21(), Inv35(), Issue(Nov(6), Main, ILine(W, 6m, A01), ILine(W, 5m, A02)));

        Assert.Empty(await All<StockOnHandRow>(kernel, InventoryReadNames.OnHand, Filter(("itemNo", W))));
        var position = Assert.Single(await All<StockPositionRow>(kernel, InventoryReadNames.Position, Filter(("itemNo", W))));
        Assert.Equal((Main, 0m, 0.00m, (decimal?)null), (position.LocationCode, position.Quantity, position.Value, position.UnitCost));
    }

    [Fact]
    public async Task INV91_the_position_lists_each_item_and_location_of_the_directory_and_filters_by_location()
    {
        var kernel = NewKernel(Inv21(), Inv22());
        var rows = await All<StockPositionRow>(kernel, InventoryReadNames.Position, Filter(("itemNo", W)));
        Assert.Equal(new[] { (Main, 15m, 190.50m), (Shop, 3m, 10.00m) }, rows.Select(r => (r.LocationCode, r.Quantity, r.Value)).OrderBy(r => r.Item1, StringComparer.Ordinal));
        var shop = Assert.Single(await All<StockPositionRow>(kernel, InventoryReadNames.Position, Filter(("locationCode", Shop))));
        Assert.Equal(3.333333m, shop.UnitCost);
    }

    [Fact]
    public async Task INV93_a_page_of_the_stock_ledger_reads_O_page_states_with_10000_movements()
    {
        var kernel = NewKernel();
        for (var i = 0; i < 10_000; i++)
        {
            Run(kernel, Receipt(Nov(2), Main, RLine(W, 1m, 1m, A01)));
        }

        var filters = Filter(("itemNo", W), ("locationCode", Main));
        var store = new CountingStateStore(kernel);
        var page = await Assert.Single(kernel.Catalog.Queries, q => q.Name == InventoryReadNames.Ledger)
            .Read(Scope(kernel, store), new QueryRequest(filters, null, 50), Ct);

        Assert.Equal(50, page.Rows.Count);
        Assert.NotNull(page.Next);
        Assert.True(store.StatesRead <= PagedReadProbe.Bound(50), $"A page of 50 read {store.StatesRead} states.");
        Assert.Equal("ST-10000", Assert.IsType<StockLedgerRow>(page.Rows[0]).DocumentNo);
    }

    [Fact]
    public async Task INV94_explain_the_inventory_line_names_item_location_document_kind_command_and_agent()
    {
        var kernel = NewKernel();
        var receipt = Inv20();
        Run(kernel, receipt, TestContexts.AgentForUser);
        var entry = Assert.Single(Entries(kernel, "ST-1"));
        var index = entry.Entry.Lines.ToList().FindIndex(l => l.Account == InventoryAccount);

        var explanation = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new JournalLineTarget(entry.Sequence, index)), Ct);

        Assert.NotNull(explanation);
        var explained = Assert.Single(explanation.Entries);
        var line = Assert.Single(explained.Lines);
        string Fact(string code) => Assert.Single(line.Facts, f => f.Code == code).Value;
        Assert.Equal((W, Main, "ST-1", "receipt"), (Fact(InventoryLineFacts.Item), Fact(InventoryLineFacts.Location), Fact(InventoryLineFacts.Document), Fact(InventoryLineFacts.Kind)));
        Assert.All(line.Facts, f => Assert.False(string.IsNullOrWhiteSpace(f.Label)));
        Assert.Equal(("stock.post-receipt", receipt.CommandId), (explained.Command.CommandName, explained.Command.CommandId));
        Assert.Equal(TestContexts.AgentForUser.Actor, explained.Command.Actor);
        Assert.Equal(TestContexts.AgentForUser.OnBehalfOf, explained.Command.OnBehalfOf);
    }

    [Fact]
    public async Task INV94_the_balance_of_1500_explains_by_stock_reference_with_the_unreferenced_part_apart()
    {
        var kernel = NewKernel();
        Run(kernel, Inv20(), TestContexts.AgentForUser);

        var balances = await kernel.Explainer().StockBalancesAsync(TestContexts.Default, InventoryAccount, Ct);

        Assert.Equal(InventoryAccount, balances.Account);
        var byStock = Assert.Single(balances.ByStock);
        Assert.Equal((new StockRef(W, Main), 125.00m), (byStock.Stock, byStock.Amount));
        Assert.Equal(0.00m, balances.Unreferenced);

        var one = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new BalanceTarget(InventoryAccount, Stock: new StockRef(W, Main))), Ct);
        Assert.Equal(125.00m, one!.Amount);
        var none = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new BalanceTarget(InventoryAccount, Stock: new StockRef(W, Shop))), Ct);
        Assert.Equal(0m, none!.Amount);
    }

    [Fact]
    public async Task INV95_the_document_record_and_the_list_show_the_reversal()
    {
        var kernel = NewKernel(Inv20(), Reverse("ST-1", Nov(3)), Inv22());

        var view = await View<StockDocumentView>(kernel, InventoryReadNames.StockDocument, "ST-1");
        Assert.Equal(("ST-1", StockDocumentKind.Receipt, Nov(2), (string?)Main, (DateOnly?)Nov(3)), (view.No, view.Kind, view.PostingDate, view.LocationCode, view.ReversedOn));
        var line = Assert.Single(view.Lines);
        Assert.Equal((W, 10m, 125.00m), (line.ItemNo, line.Quantity, line.Value));

        var receipts = await All<StockDocumentListRow>(kernel, InventoryReadNames.StockDocumentList, Filter(("kind", "receipt")));
        Assert.Equal(new[] { ("ST-2", false), ("ST-1", true) }, receipts.Select(r => (r.No, r.Reversed)));
    }

    [Fact]
    public async Task INV95_the_document_list_filters_by_location_and_item()
    {
        var kernel = NewKernel(Inv20(), Inv22(), Inv24());
        Assert.Equal(new[] { "ST-1" }, (await All<StockDocumentListRow>(kernel, InventoryReadNames.StockDocumentList, Filter(("locationCode", Main)))).Select(r => r.No));
        Assert.Equal(new[] { "ST-3" }, (await All<StockDocumentListRow>(kernel, InventoryReadNames.StockDocumentList, Filter(("itemNo", P)))).Select(r => r.No));
    }

    [Fact]
    public async Task INV96_the_stock_ledger_sorts_by_series_sequence_not_text()
    {
        var kernel = NewKernel([.. Enumerable.Range(0, 12).Select(_ => Receipt(Nov(2), Shop, RLine(W, 1m, 1m)))]);

        var rows = await All<StockLedgerRow>(kernel, InventoryReadNames.Ledger, limit: 5);

        Assert.Equal(Enumerable.Range(1, 12).Reverse().Select(i => $"ST-{i}"), rows.Select(r => r.DocumentNo));
    }

    [Fact]
    public async Task The_stock_ledger_has_one_row_per_movement_line_with_signed_quantities_and_values_and_filters_by_document()
    {
        var kernel = NewKernel(Inv21(), Inv35());

        var rows = await All<StockLedgerRow>(kernel, InventoryReadNames.Ledger, Filter(("itemNo", W)));
        Assert.Equal(
            new[] { ("ST-1", StockMovementKind.Receipt, A01, 10m, 125.00m), ("ST-1", StockMovementKind.Receipt, A02, 5m, 65.50m), ("ST-2", StockMovementKind.Issue, A01, -4m, -50.80m) },
            rows.Select(r => (r.DocumentNo, r.Kind, r.Bin!, r.Quantity, r.Value)).Order());
        Assert.Equal("ST-2", rows[0].DocumentNo);
        Assert.Equal(new long[] { 2, 1, 1 }, rows.Select(r => r.Version));

        var st1 = await All<StockLedgerRow>(kernel, InventoryReadNames.Ledger, Filter(("documentNo", "ST-1")));
        Assert.Equal(2, st1.Count);
        Assert.All(st1, r => Assert.Equal("ST-1", r.DocumentNo));

        // operations-web.md decision 5 (#504): the hidden `from` filter became the posting date range postingDateFrom.
        var ledger = Assert.Single(kernel.Catalog.Queries, q => q.Name == InventoryReadNames.Ledger);
        var from = await ledger.Read(
            Scope(kernel),
            new QueryRequest(new Dictionary<string, string> { ["itemNo"] = W }, null, 50) { Ranges = new Dictionary<string, QueryRange> { ["postingDate"] = new(Nov(3), null) } },
            Ct);
        Assert.Equal("ST-2", Assert.IsType<StockLedgerRow>(Assert.Single(from.Rows)).DocumentNo);
    }

    [Fact]
    public async Task The_lot_lookup_lists_the_lots_of_an_item_on_hand()
    {
        var kernel = NewKernel(Inv24(), Receipt(Nov(3), Shop, RLine(P, 1m, 1m, lot: "L-2")), Issue(Nov(4), Shop, ILine(P, 1m, lot: "L-2")));
        var options = await Lookup(kernel, InventoryReadNames.Lot, "", Filter(("itemNo", P)));
        Assert.Equal(new[] { "L-1" }, options.Select(o => o.Id));
    }

    [Fact]
    public async Task The_stock_document_lookup_finds_a_document_by_number()
    {
        var kernel = NewKernel(Inv20(), Inv22());
        var options = await Lookup(kernel, InventoryReadNames.StockDocument, "ST-2");
        Assert.Equal("ST-2", Assert.Single(options).Id);
    }
}
