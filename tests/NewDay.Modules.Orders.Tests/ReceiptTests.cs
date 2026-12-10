using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Orders.Tests.OrdersTestData;

namespace NewDay.Modules.Orders.Tests;

/// <summary>
/// docs/specs/orders.md §3 Purchase receipts (O1): OR30–OR39 (OR40, the opening receipt, is in
/// <see cref="PostingSetupTests"/>), and the inventory changes I1–I3 and I8 as they show on an order receipt.
/// </summary>
public sealed class ReceiptTests
{
    private static StreamId Pr(string no) => OrderStreams.PurchaseReceipt(Company, no);

    private static StreamId Po(string no) => OrderStreams.PurchaseOrder(Company, no);

    // --- OR30 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR30_a_receipt_posts_PR_1_its_three_events_the_movement_rows_and_the_entry_at_the_order_price()
    {
        var result = Given(GPo()).When(Or30());
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var kernel = result.Kernel;
        Assert.Equal("GR-1", No(result.Executed));
        Assert.Equal(Company.Value.ToString("D") + ":GR-1", Pr("GR-1").Key);

        // (1) purchase.receipt-posted in the receipt stream.
        var posted = Assert.IsType<PurchaseReceiptPosted>(Assert.Single(result.Executed.Events, e => e.Stream == Pr("GR-1")).Event);
        Assert.Equal(("GR-1", "PO-1", V1, Nov(2), "DN-501", false), (posted.No, posted.OrderNo, posted.VendorId, posted.PostingDate, posted.VendorDeliveryNote, posted.Opening));
        var line = Assert.Single(posted.Lines);
        Assert.Equal((1, 1, W, Main, (string?)A01, 6m), (line.LineNo, line.OrderLineNo, line.ItemNo, line.LocationCode, line.Bin, line.Quantity));
        Assert.Equal((12.500000m, "EUR", 1m, 75.00m, 75.00m), (line.UnitPrice, line.Currency, line.Rate, line.SourceValue, line.Value));

        // (2) purchase.order-received in the order stream.
        var received = Assert.IsType<PurchaseOrderReceived>(Assert.Single(result.Executed.Events, e => e.Stream == Po("PO-1")).Event);
        Assert.Equal(("PO-1", "GR-1"), (received.OrderNo, received.ReceiptNo));
        Assert.Equal(new[] { (1, 6m) }, received.Lines.Select(l => (l.LineNo, l.Quantity)));

        // (3) stock.movement-posted, version 1 of W/MAIN, and the rows an inventory posting writes.
        var stock = InventoryStreams.Stock(Company, W, Main);
        var movement = Assert.IsType<StockMovementPosted>(Assert.Single(result.Executed.Events, e => e.Stream == stock).Event);
        Assert.Equal(("GR-1", StockMovementKind.PurchaseReceipt, Nov(2), 1L, true, true),
            (movement.DocumentNo, movement.Kind, movement.PostingDate, movement.Version, movement.FirstOfStream, movement.FirstOfItem));
        var row = Movement(kernel, W, Main, 1);
        Assert.NotNull(row);
        Assert.Equal(("GR-1", StockMovementKind.PurchaseReceipt), (row.DocumentNo, row.Kind));
        var rowLine = Assert.Single(row.Lines);
        Assert.Equal(((string?)A01, 6m, 75.00m, StockValuation.Stated), (rowLine.Bin, rowLine.Quantity, rowLine.Value, rowLine.Valuation));
        Assert.Equal(Party(V1), rowLine.Party);
        Assert.Equal(Grni, rowLine.OffsetAccount);

        // A stated line's cost-adjustment offset is the inventory adjustment account (decision 7, C1; see open questions).
        Assert.Equal(Adjustment, rowLine.AdjustmentAccount);
        Assert.NotNull(kernel.State<ItemMovedRow>(InventoryStreams.ItemMoved(Company, W)));
        Assert.Contains(kernel.State<StockDirectoryRow>(InventoryStreams.Directory(Company))!.Entries, e => e.ItemNo == W && e.LocationCode == Main);
        Assert.Equal((6m, 75.00m), Position(kernel, W, Main));

        // Entry GR-1, 2 Nov.
        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal(("GR-1", Nov(2)), (entry.DocumentNo, entry.PostingDate));
        AssertLines(entry, L(InventoryAccount, 75.00m, W, Main), L(Grni, -75.00m));
        var inv = Assert.Single(entry.Lines, l => l.Account == InventoryAccount);
        Assert.Equal(("GR-1 Widget", Dimensions.None, (PartyRef?)null), (inv.Description, inv.Dimensions, inv.Party));
        var grni = Assert.Single(entry.Lines, l => l.Account == Grni);
        Assert.Equal(("GR-1 " + GrniName, (PartyRef?)Party(V1), (StockRef?)null), (grni.Description, grni.Party, grni.Stock));

        // The order line and the read model.
        var order = await OrderView(kernel, "PO-1");
        var l1 = Assert.Single(order.Lines, l => l.LineNo == 1);
        Assert.Equal((6m, 4m, FulfilmentStatus.Partial), (l1.Received, l1.Outstanding, l1.ReceiptStatus));
        Assert.Equal(FulfilmentStatus.Partial, order.ReceiptStatus);
        Assert.Contains("GR-1", order.Receipts);

        var rni = Assert.Single(await NotInvoiced(kernel));
        Assert.Equal((V1, "GR-1", 1, "PO-1", W, 6m, 75.00m, 12.500000m, "EUR"),
            (rni.VendorId, rni.ReceiptNo, rni.ReceiptLineNo, rni.OrderNo, rni.ItemNo, rni.Quantity, rni.Value, rni.UnitPrice, rni.Currency));
    }

    // --- OR31 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR31_GRNI_lines_group_per_dimension_set_and_the_order_is_fully_received()
    {
        var kernel = NewKernel([.. GPo(), Or30()]);

        var result = Run(kernel, Or31());

        Assert.Equal("GR-2", No(result));
        var entry = Assert.Single(result.JournalEntries);
        AssertLines(entry, L(InventoryAccount, 50.00m, W, Main), L(InventoryAccount, 40.00m, W, Shop), L(Grni, -50.00m), L(Grni, -40.00m));
        var grniLines = entry.Lines.Where(l => l.Account == Grni).ToArray();
        Assert.All(grniLines, l => Assert.Equal(Party(V1), l.Party));
        Assert.Equal(Dimensions.None.DimensionSetId, Assert.Single(grniLines, l => l.Amount.Amount == -50.00m).Dimensions.DimensionSetId);
        Assert.Equal(DimensionSets.IdOf(DeptOf("OPS")), Assert.Single(grniLines, l => l.Amount.Amount == -40.00m).Dimensions.DimensionSetId);
        Assert.All(entry.Lines.Where(l => l.Account == InventoryAccount), l => Assert.Equal(Dimensions.None, l.Dimensions));

        var order = await OrderView(kernel, "PO-1");
        Assert.Equal(FulfilmentStatus.Full, order.ReceiptStatus);
        Assert.All(order.Lines, l => Assert.Equal((0m, FulfilmentStatus.Full), (l.Outstanding, l.ReceiptStatus)));
        Assert.Equal(-165.00m, Balance(kernel, Grni));
        Assert.Equal(-165.00m, Balance(kernel, Grni, Party(V1)));
        Assert.Equal((10m, 125.00m), Position(kernel, W, Main));
        Assert.Equal((4m, 40.00m), Position(kernel, W, Shop));
    }

    // --- OR32 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR32_no_over_receipt_and_the_lines_of_one_receipt_add_up()
    {
        var full = NewKernel(GPr());
        var error = Error(Refuse(full, Receive("PO-1", Nov(5), RcLine(1, 1m, A01))), "purchase.over-receipt", "lines[0].quantity");
        Assert.Equal((10m, 10m, 1m), (NumberArg(error, "ordered"), NumberArg(error, "received"), NumberArg(error, "requested")));
        Assert.Equal("purchase.change-order", error.Suggestion?.Command);

        var partial = NewKernel([.. GPo(), Or30()]);
        var added = Error(Refuse(partial, Receive("PO-1", Nov(5), RcLine(2, 3m), RcLine(2, 3m))), "purchase.over-receipt", "lines[1].quantity");
        Assert.Equal((4m, 0m, 6m), (NumberArg(added, "ordered"), NumberArg(added, "received"), NumberArg(added, "requested")));
        Assert.DoesNotContain(Refuse(partial, Receive("PO-1", Nov(5), RcLine(2, 3m), RcLine(2, 3m))).Errors, e => e.Field == "lines[0].quantity");

        // Exactly the outstanding quantity is allowed.
        Run(partial, Receive("PO-1", Nov(5), RcLine(2, 2m), RcLine(2, 2m), RcLine(1, 4m, A02)));
    }

    // --- OR33 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR33_a_draft_order_cannot_be_received_issue_it_first()
    {
        var kernel = NewKernel(Or10());
        var error = Error(Refuse(kernel, Receive("PO-1", Nov(2), RcLine(1, 1m, A01))), "purchase.order-not-issued", "orderNo");
        Assert.Equal("purchase.issue-order", error.Suggestion?.Command);
    }

    // --- OR34 ---------------------------------------------------------------------------------------------------------

    public static TheoryData<string, string, string?> Or34Cases() => new()
    {
        { "order-99", "purchase.order-not-found", "orderNo" },
        { "line-9", "purchase.order-line-not-found", "lines[0].orderLineNo" },
        { "quantity-0", "stock.quantity-invalid", "lines[0].quantity" },
        { "no-bin", "stock.bin-required", "lines[0].bin" },
        { "bin-z9", "bin.not-found", null },
        { "31-oct", "period.closed", "postingDate" },
        { "backdated", "stock.backdated", "postingDate" },
    };

    [Theory]
    [MemberData(nameof(Or34Cases))]
    public void OR34_order_and_inventory_line_rules_refuse_the_receipt_and_nothing_is_posted(string @case, string code, string? field)
    {
        // A W/MAIN movement on 2 Nov (a stock receipt against opening balances) makes a 1 Nov receipt backdated.
        var kernel = NewKernel([.. GPo(), new PostStockReceipt(Id(), Nov(2), Main, [new StockReceiptLine(W, 1m, 1m, A02, OffsetAccount: OpeningBalances)])]);
        var command = @case switch
        {
            "order-99" => Receive("PO-99", Nov(3), RcLine(1, 1m, A01)),
            "line-9" => Receive("PO-1", Nov(3), RcLine(9, 1m, A01)),
            "quantity-0" => Receive("PO-1", Nov(3), RcLine(1, 0m, A01)),
            "no-bin" => Receive("PO-1", Nov(3), RcLine(1, 1m)),
            "bin-z9" => Receive("PO-1", Nov(3), RcLine(1, 1m, "Z-9")),
            "31-oct" => Receive("PO-1", Oct31, RcLine(1, 1m, A01)),
            _ => Receive("PO-1", Nov(1), RcLine(1, 1m, A01)),
        };

        var result = Refuse(kernel, command);

        var error = field is null ? Error(result, code) : Error(result, code, field);
        if (code == "stock.backdated")
        {
            Assert.Equal("2026-11-02", Arg(error, "lastDate"));
        }

        Assert.Equal(0L, kernel.LastSequence(Company, ReceiptSeries));
        Assert.Equal(1L, StockVersion(kernel, W, Main));
    }

    // --- OR35 ---------------------------------------------------------------------------------------------------------

    private static Command[] Po2() =>
    [
        .. GPo(),
        CreatePo(V1, Nov(1), Main, PoLine(S, 2m, 350.00m), PoLine(P, 20m, 4.20m)),
        Issue("PO-2"),
        CreatePo(V1, Nov(1), Main, PoLine(S, 4m, 350.00m), PoLine(P, 40m, 4.20m)),
        Issue("PO-3"),
    ];

    [Fact]
    public void OR35_serials_and_lots_follow_the_inventory_rules()
    {
        var kernel = NewKernel(Po2());

        var result = Run(kernel, Receive("PO-2", Nov(3),
            RcLine(1, 2m, A02, serials: ["SN-1", "SN-2"]),
            RcLine(2, 20m, A01, lot: "L-1", lotExpiry: new DateOnly(2027, 6, 30))));

        var posted = Assert.Single(Emitted<PurchaseReceiptPosted>(result));
        Assert.Equal(new[] { 700.00m, 84.00m }, posted.Lines.Select(l => l.Value));
        foreach (var sn in new[] { "SN-1", "SN-2" })
        {
            var serial = kernel.State<StockSerialState>(InventoryStreams.Serial(Company, S, sn));
            Assert.NotNull(serial);
            Assert.Equal((true, (string?)Main, (string?)A02), (serial.InStock, serial.LocationCode, serial.Bin));
        }

        var lot = kernel.State<StockLotState>(InventoryStreams.Lot(Company, P, "L-1"));
        Assert.NotNull(lot);
        Assert.Equal((DateOnly?)new DateOnly(2027, 6, 30), lot.Expiry);

        Error(Refuse(kernel, Receive("PO-3", Nov(4), RcLine(1, 1m, A02, serials: ["SN-1"]))), "stock.serial-in-stock", "lines[0].serials[0]");
        Error(Refuse(kernel, Receive("PO-3", Nov(4), RcLine(1, 2m, A02, serials: ["SN-3"]))), "stock.serial-count-mismatch", "lines[0].serials");
        Error(Refuse(kernel, Receive("PO-3", Nov(4), RcLine(1, 1m, A02, serials: ["SN-3"]), RcLine(2, 1m, A01))), "stock.lot-required", "lines[1].lot");
    }

    // --- OR36, OR37 ---------------------------------------------------------------------------------------------------

    [Fact]
    public void OR36_a_foreign_currency_receipt_is_valued_at_the_posting_dates_rate_and_GRNI_carries_the_source_amount()
    {
        var kernel = NewKernel(UsdOrder(), Issue("PO-1"));

        var result = Run(kernel, Receive("PO-1", Nov(10), RcLine(1, 10m)));

        var line = Assert.Single(Assert.Single(Emitted<PurchaseReceiptPosted>(result)).Lines);
        Assert.Equal((3.000000m, Usd, 0.900000m, 30.00m, 27.00m), (line.UnitPrice, line.Currency, line.Rate, line.SourceValue, line.Value));
        var entry = Assert.Single(result.JournalEntries);
        AssertLines(entry, L(InventoryAccount, 27.00m, W, Shop), L(Grni, -27.00m));
        var grni = Assert.Single(entry.Lines, l => l.Account == Grni);
        Assert.Equal(Party(V2), grni.Party);
        Assert.NotNull(grni.SourceAmount);
        Assert.Equal((-30.00m, Usd), (grni.SourceAmount.Value.Amount, grni.SourceAmount.Value.Currency.Code));
    }

    [Fact]
    public void OR37_without_a_rate_on_or_before_the_posting_date_the_receipt_is_refused()
    {
        var kernel = NewKernel(UsdOrder(), Issue("PO-1"));
        var error = Error(Refuse(kernel, Receive("PO-1", Nov(9), RcLine(1, 10m))), "currency.no-rate", "postingDate");
        Assert.Equal(Usd, Arg(error, "currency"));
    }

    // --- OR38 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR38_simulate_shows_the_events_the_entry_and_the_preview_and_a_retry_is_a_duplicate()
    {
        var kernel = NewKernel(GPo());
        var command = Or30();
        var log = kernel.Log.Count;

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Equal("GR-1", No(simulated));
        Assert.Single(Emitted<PurchaseReceiptPosted>(simulated));
        Assert.Single(Emitted<PurchaseOrderReceived>(simulated));
        Assert.Single(Emitted<StockMovementPosted>(simulated));
        AssertLines(Assert.Single(simulated.JournalEntries), L(InventoryAccount, 75.00m, W, Main), L(Grni, -75.00m));
        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(0L, StockVersion(kernel, W, Main));
        Assert.Null(Movement(kernel, W, Main, 1));
        Assert.Equal(0L, kernel.LastSequence(Company, ReceiptSeries));

        var executed = Run(kernel, command);
        Assert.Equal(Describe(simulated), Describe(executed));

        var retry = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
        Assert.True(retry.Duplicate);
        Assert.Equal(1L, kernel.LastSequence(Company, ReceiptSeries));
        Assert.Equal(1L, StockVersion(kernel, W, Main));
        Assert.Single(Entries(kernel, "GR-1"));
    }

    // --- OR39 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR39_a_blocked_item_is_not_received_until_unblocked()
    {
        var kernel = NewKernel([.. GPo(), new UpdateItem(Id(), W, Blocked: true)]);

        var error = Error(Refuse(kernel, Or30()), "item.blocked", "lines[0].orderLineNo");
        Assert.Equal(W, Arg(error, "item"));

        Run(kernel, new UpdateItem(Id(), W, Blocked: false));
        Run(kernel, Or30());
    }

    // --- I3: an order document is not a stock document ------------------------------------------------------------------

    [Fact]
    public async Task I3_stock_reverse_of_a_receipt_is_refused_pointing_to_the_owning_command_and_stock_documents_do_not_list_it()
    {
        var kernel = NewKernel([.. GPo(), Or30()]);

        var error = Error(Refuse(kernel, new ReverseStockDocument(Id(), "GR-1", Nov(3))), "stock.reverse-through-source");
        Assert.Equal("purchase.reverse-receipt", error.Suggestion?.Command);

        Assert.DoesNotContain(await All<StockDocumentListRow>(kernel, InventoryReadNames.StockDocumentList), r => r.No == "GR-1");
    }
}
