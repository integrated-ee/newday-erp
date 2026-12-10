using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.SalesOrdersTestData;

namespace NewDay.Modules.Orders.Tests;

/// <summary>
/// docs/specs/orders.md §6 Shipments (O2): OR103–OR105, OR108–OR110, the inventory changes I2–I4 as they show on a
/// shipment (kind <c>shipment</c>, party, the COGS account as cost-adjustment offset), and I3 for shipments.
/// </summary>
public sealed class ShipmentTests
{
    // --- OR103 --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR103_a_shipment_posts_SH_1_its_events_the_outbound_movement_and_the_SNI_entry_at_the_average_cost()
    {
        var result = GivenSales(GS()).When(Or103());
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var kernel = result.Kernel;
        Assert.Equal("SH-1", No(result.Executed));
        Assert.Equal(Company.Value.ToString("D") + ":SH-1", Sh("SH-1").Key);

        // sales.shipment-posted in the shipment stream.
        var posted = Assert.IsType<SalesShipmentPosted>(Assert.Single(result.Executed.Events, e => e.Stream == Sh("SH-1")).Event);
        Assert.Equal(("SH-1", "SO-1", C1, Nov(5)), (posted.No, posted.OrderNo, posted.CustomerId, posted.PostingDate));
        var line = Assert.Single(posted.Lines);
        Assert.Equal((1, 1, W, Main, (string?)A01, 5m, 62.50m), (line.LineNo, line.OrderLineNo, line.ItemNo, line.LocationCode, line.Bin, line.Quantity, line.Value));

        // sales.order-shipped in the order stream.
        var shipped = Assert.IsType<SalesOrderShipped>(Assert.Single(result.Executed.Events, e => e.Stream == So("SO-1")).Event);
        Assert.Equal(("SO-1", "SH-1"), (shipped.OrderNo, shipped.ShipmentNo));
        Assert.Equal(new[] { (1, 5m) }, shipped.Lines.Select(l => (l.LineNo, l.Quantity)));

        // W/MAIN version 2: kind shipment, A-01 −5, −62.50 = round(125.00 × 5 / 10, 2), outbound, party C1, DEPT SALES, adjustment 4010.
        var stock = InventoryStreams.Stock(Company, W, Main);
        var movement = Assert.IsType<StockMovementPosted>(Assert.Single(result.Executed.Events, e => e.Stream == stock).Event);
        Assert.Equal(("SH-1", StockMovementKind.Shipment, Nov(5), 2L), (movement.DocumentNo, movement.Kind, movement.PostingDate, movement.Version));
        var row = Movement(kernel, W, Main, 2);
        Assert.NotNull(row);
        Assert.Equal(("SH-1", StockMovementKind.Shipment), (row.DocumentNo, row.Kind));
        var rowLine = Assert.Single(row.Lines);
        Assert.Equal(((string?)A01, -5m, -62.50m, StockValuation.Outbound), (rowLine.Bin, rowLine.Quantity, rowLine.Value, rowLine.Valuation));
        Assert.Equal(CustomerParty(C1), rowLine.Party);
        Assert.Equal(Sni, rowLine.OffsetAccount);
        Assert.Equal(Cogs, rowLine.AdjustmentAccount);
        Assert.NotNull(rowLine.OffsetDimensions);
        Assert.Equal(DimensionSets.IdOf(SalesDept), rowLine.OffsetDimensions.DimensionSetId);
        Assert.Equal((5m, 62.50m), Position(kernel, W, Main));

        // Entry SH-1, 5 Nov.
        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal(("SH-1", Nov(5)), (entry.DocumentNo, entry.PostingDate));
        AssertLines(entry, L(Sni, 62.50m), L(InventoryAccount, -62.50m, W, Main));
        var sni = Assert.Single(entry.Lines, l => l.Account == Sni);
        Assert.Equal(("SH-1 " + SniName, (PartyRef?)CustomerParty(C1), (StockRef?)null), (sni.Description, sni.Party, sni.Stock));
        Assert.Equal(DimensionSets.IdOf(SalesDept), sni.Dimensions.DimensionSetId);
        var inv = Assert.Single(entry.Lines, l => l.Account == InventoryAccount);
        Assert.Equal((Dimensions.None, (PartyRef?)null), (inv.Dimensions, inv.Party));
        Assert.StartsWith("SH-1 ", inv.Description, StringComparison.Ordinal);

        // The order line (the back order) and the read model.
        var order = await SalesOrderOf(kernel, "SO-1");
        var l1 = SoLineOf(order, 1);
        Assert.Equal((5m, 3m, 0m), (l1.Shipped, l1.Outstanding, l1.Invoiced));
        Assert.Equal(FulfilmentStatus.Partial, order.ShipmentStatus);
        Assert.Contains("SH-1", order.Shipments);

        var sni1 = Assert.Single(await ShippedNotInvoiced(kernel));
        Assert.Equal((C1, "SH-1", 1, "SO-1", W, 5m, 62.50m), (sni1.CustomerId, sni1.ShipmentNo, sni1.ShipmentLineNo, sni1.OrderNo, sni1.ItemNo, sni1.Quantity, sni1.Value));
        Assert.Equal(62.50m, Balance(kernel, Sni));
        Assert.Equal(62.50m, Balance(kernel, Sni, CustomerParty(C1)));
    }

    [Fact]
    public async Task OR103_the_stock_ledger_shows_the_shipment_with_its_kind_and_number()
    {
        var kernel = NewSalesKernel([.. GS(), Or103()]);

        var rows = await All<StockLedgerRow>(kernel, InventoryReadNames.Ledger, Filter(("itemNo", W), ("locationCode", Main)));

        Assert.Equal(new[] { ("SH-1", StockMovementKind.Shipment, -5m, -62.50m), ("ST-1", StockMovementKind.Receipt, 10m, 125.00m) },
            rows.Select(r => (r.DocumentNo, r.Kind, r.Quantity, r.Value)));
    }

    [Fact]
    public async Task OR103_SNI_lines_group_per_dimension_set_and_a_full_shipment_closes_the_back_order()
    {
        var kernel = NewSalesKernel(
            St1(),
            CreateSo(C1, Nov(3), Main, SoLine(W, 2m, 20.00m, dimensions: SalesDept), SoLine(W, 3m, 20.00m, dimensions: DeptOf("OPS"))),
            Release("SO-1"));

        var result = Run(kernel, Ship("SO-1", Nov(5), ShLine(1, 2m, A01), ShLine(2, 3m, A01)));

        var entry = Assert.Single(result.JournalEntries);
        AssertLines(entry, L(Sni, 25.00m), L(Sni, 37.50m), L(InventoryAccount, -62.50m, W, Main));
        var sniLines = entry.Lines.Where(l => l.Account == Sni).ToArray();
        Assert.Equal(DimensionSets.IdOf(SalesDept), Assert.Single(sniLines, l => l.Amount.Amount == 25.00m).Dimensions.DimensionSetId);
        Assert.Equal(DimensionSets.IdOf(DeptOf("OPS")), Assert.Single(sniLines, l => l.Amount.Amount == 37.50m).Dimensions.DimensionSetId);

        // The shipment's lines are numbered 1, 2 in command order, and their values add up to the stock taken.
        var posted = Assert.Single(Emitted<SalesShipmentPosted>(result));
        Assert.Equal(new[] { (1, 1, 2m), (2, 2, 3m) }, posted.Lines.Select(l => (l.LineNo, l.OrderLineNo, l.Quantity)));
        Assert.Equal(62.50m, posted.Lines.Sum(l => l.Value));

        var order = await SalesOrderOf(kernel, "SO-1");
        Assert.Equal(FulfilmentStatus.Full, order.ShipmentStatus);
        Assert.All(order.Lines, l => Assert.Equal(0m, l.Outstanding));
    }

    // --- OR104 --------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR104_no_over_shipment_and_the_lines_of_one_shipment_add_up()
    {
        var kernel = NewSalesKernel([.. GS(), Or103()]);

        var error = Error(Refuse(kernel, Ship("SO-1", Nov(6), ShLine(1, 4m, A01))), "sales.over-shipment", "lines[0].quantity");
        Assert.Equal((8m, 5m, 4m, 3m), (NumberArg(error, "ordered"), NumberArg(error, "shipped"), NumberArg(error, "requested"), NumberArg(error, "outstanding")));
        Assert.Equal("sales.change-order", error.Suggestion?.Command);

        var added = Refuse(kernel, Ship("SO-1", Nov(6), ShLine(1, 2m, A01), ShLine(1, 2m, A01)));
        var second = Error(added, "sales.over-shipment", "lines[1].quantity");
        Assert.Equal((8m, 5m, 4m, 3m), (NumberArg(second, "ordered"), NumberArg(second, "shipped"), NumberArg(second, "requested"), NumberArg(second, "outstanding")));
        Assert.DoesNotContain(added.Errors, e => e.Field == "lines[0].quantity");

        // Exactly the outstanding quantity is allowed.
        Run(kernel, Ship("SO-1", Nov(6), ShLine(1, 1m, A01), ShLine(1, 2m, A01)));
        Assert.Equal((2m, 25.00m), Position(kernel, W, Main));
    }

    // --- OR105 --------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR105_a_draft_order_cannot_be_shipped_release_it_first()
    {
        var kernel = NewSalesKernel(St1(), Or100());
        var error = Error(Refuse(kernel, Or103()), "sales.order-not-released", "orderNo");
        Assert.Equal("sales.release-order", error.Suggestion?.Command);
    }

    [Fact]
    public void OR105_stock_goes_no_lower_than_the_bin_holds()
    {
        var kernel = NewSalesKernel(GS());
        var error = Error(Refuse(kernel, Ship("SO-1", Nov(5), ShLine(1, 3m, A02))), "stock.insufficient", "lines[0].quantity");
        Assert.Equal((A02, 0m, 3m), (Arg(error, "bin"), NumberArg(error, "available"), NumberArg(error, "requested")));
        Assert.Equal(0L, kernel.LastSequence(Company, ShipmentSeries));
        Assert.Equal(1L, StockVersion(kernel, W, Main));
    }

    public static TheoryData<string, string, string?> LineRuleCases() => new()
    {
        { "line-9", "sales.order-line-not-found", "lines[0].orderLineNo" },
        { "quantity-0", "stock.quantity-invalid", "lines[0].quantity" },
        { "no-bin", "stock.bin-required", "lines[0].bin" },
        { "bin-z9", "bin.not-found", null },
        { "31-oct", "period.closed", "postingDate" },
        { "backdated", "stock.backdated", "postingDate" },
        { "blocked-item", "item.blocked", "lines[0].orderLineNo" },
    };

    [Theory]
    [MemberData(nameof(LineRuleCases))]
    public void OR105_order_and_inventory_line_rules_refuse_the_shipment_and_nothing_is_posted(string @case, string code, string? field)
    {
        // ST-1 is the W/MAIN movement on 2 Nov, so a 1 Nov shipment is backdated.
        var kernel = NewSalesKernel([.. GS(), .. @case == "blocked-item" ? new Command[] { new UpdateItem(Id(), W, Blocked: true) } : []]);
        var command = @case switch
        {
            "line-9" => Ship("SO-1", Nov(5), ShLine(9, 1m, A01)),
            "quantity-0" => Ship("SO-1", Nov(5), ShLine(1, 0m, A01)),
            "no-bin" => Ship("SO-1", Nov(5), ShLine(1, 1m)),
            "bin-z9" => Ship("SO-1", Nov(5), ShLine(1, 1m, "Z-9")),
            "31-oct" => Ship("SO-1", Oct31, ShLine(1, 1m, A01)),
            "backdated" => Ship("SO-1", Nov(1), ShLine(1, 1m, A01)),
            _ => Or103(),
        };

        var error = field is null ? Error(Refuse(kernel, command), code) : Error(Refuse(kernel, command), code, field);

        if (code == "stock.backdated")
        {
            Assert.Equal("2026-11-02", Arg(error, "lastDate"));
        }

        if (code == "item.blocked")
        {
            Assert.Equal(W, Arg(error, "item"));
        }

        Assert.Equal(0L, kernel.LastSequence(Company, ShipmentSeries));
        Assert.Equal(1L, StockVersion(kernel, W, Main));
    }

    [Fact]
    public void A_shipment_needs_the_order_setup_of_the_items_group()
    {
        // As OR5 on the purchase side: no order setup for SPARES.
        var kernel = NewSalesKernel(
            new CreateProductPostingGroup(Id(), "SPARES", "Spare parts"),
            new CreateAccount(Id(), "1540", "Spare parts stock", AccountCategory.Asset, DirectPosting: false),
            new SetInventoryPostingSetup(Id(), "SPARES", "1540", Adjustment),
            Item("X", "Spare part X", "PCS", group: "SPARES"),
            StockIn(Nov(2), Shop, "X", 2m, 5.00m),
            CreateSo(C1, Nov(3), Shop, SoLine("X", 1m, 9.00m)),
            Release("SO-1"));

        var error = Error(Refuse(kernel, Ship("SO-1", Nov(5), ShLine(1, 1m))), "order.setup-missing", "lines[0].orderLineNo");
        Assert.Equal("SPARES", Arg(error, "productGroup"));
        Assert.Equal("order.set-posting-setup", error.Suggestion?.Command);
    }

    // --- OR108 --------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR108_a_serial_ships_at_its_average_value_and_cannot_ship_twice()
    {
        var kernel = NewSalesKernel(
            [.. GS(),
            StockIn(Nov(2), Main, S, 2m, 350.00m, A02, ["SN-1", "SN-2"]),
            CreateSo(C1, Nov(3), Main, SoLine(S, 1m, 500.00m)),
            Release("SO-2"),
            CreateSo(C2, Nov(3), Main, SoLine(S, 1m, 500.00m)),
            Release("SO-3")]);

        var result = Run(kernel, Ship("SO-2", Nov(5), ShLine(1, 1m, A02, serials: ["SN-2"])));

        Assert.Equal(350.00m, Assert.Single(Assert.Single(Emitted<SalesShipmentPosted>(result)).Lines).Value);
        Assert.False(kernel.State<StockSerialState>(InventoryStreams.Serial(Company, S, "SN-2"))!.InStock);
        Assert.True(kernel.State<StockSerialState>(InventoryStreams.Serial(Company, S, "SN-1"))!.InStock);
        Assert.Equal((1m, 350.00m), Position(kernel, S, Main));

        Error(Refuse(kernel, Ship("SO-3", Nov(6), ShLine(1, 1m, A02, serials: ["SN-2"]))), "stock.serial-not-in-stock", "lines[0].serials[0]");
        Error(Refuse(kernel, Ship("SO-3", Nov(6), ShLine(1, 1m, A02))), "stock.serial-count-mismatch", "lines[0].serials");
        Run(kernel, Ship("SO-3", Nov(6), ShLine(1, 1m, A02, serials: ["SN-1"])));
    }

    // --- OR109 --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR109_reversing_a_shipment_brings_the_stock_back_at_its_own_value_clears_its_SNI_keeps_its_number_and_reopens_outstanding()
    {
        var result = GivenSales([.. GS(), Or103()]).When(ReverseShipment("SH-1", Nov(6)));
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var kernel = result.Kernel;

        Assert.Empty(result.Executed.Numbers);
        var reversed = Assert.IsType<SalesShipmentReversed>(Assert.Single(result.Executed.Events, e => e.Stream == Sh("SH-1")).Event);
        Assert.Equal(("SH-1", Nov(6)), (reversed.ShipmentNo, reversed.PostingDate));
        var orderEvent = Assert.IsType<SalesOrderShipmentReversed>(Assert.Single(result.Executed.Events, e => e.Stream == So("SO-1")).Event);
        Assert.Equal(("SO-1", "SH-1"), (orderEvent.OrderNo, orderEvent.ShipmentNo));
        Assert.Equal(new[] { (1, 5m) }, orderEvent.Lines.Select(l => (l.LineNo, Math.Abs(l.Quantity))));

        // W/MAIN version 3: A-01 +5 at 62.50, follows version 2 line 1, kind reversal, document SH-1.
        var row = Movement(kernel, W, Main, 3);
        Assert.NotNull(row);
        Assert.Equal((StockMovementKind.Reversal, "SH-1", Nov(6)), (row.Kind, row.DocumentNo, row.PostingDate));
        var back = Assert.Single(row.Lines);
        Assert.Equal(((string?)A01, 5m, 62.50m, StockValuation.Follows), (back.Bin, back.Quantity, back.Value, back.Valuation));
        Assert.Equal(new StockLineRef(W, Main, 2, 1), back.Paired);

        // Entry SH-1 dated 6 Nov: 1500 +62.50, 1510 −62.50 (C1, DEPT SALES).
        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal(("SH-1", Nov(6)), (entry.DocumentNo, entry.PostingDate));
        AssertLines(entry, L(InventoryAccount, 62.50m, W, Main), L(Sni, -62.50m));
        var sni = Assert.Single(entry.Lines, l => l.Account == Sni);
        Assert.Equal(CustomerParty(C1), sni.Party);
        Assert.Equal(DimensionSets.IdOf(SalesDept), sni.Dimensions.DimensionSetId);

        var line = SoLineOf(await SalesOrderOf(kernel, "SO-1"), 1);
        Assert.Equal((0m, 8m), (line.Shipped, line.Outstanding));
        Assert.Equal(Nov(6), (await ShipmentOf(kernel, "SH-1")).ReversedOn);
        Assert.Empty(await ShippedNotInvoiced(kernel));
        Assert.Equal(0.00m, Balance(kernel, Sni));
        Assert.Equal((10m, 125.00m), Position(kernel, W, Main));
        Assert.Equal(125.00m, StockBalance(kernel, W, Main));
    }

    [Fact]
    public async Task OR109_the_reversal_follows_the_shipment_value_even_after_the_average_moved()
    {
        // A dearer receipt after the shipment changes the average; the reversal still brings back exactly 62.50.
        var kernel = NewSalesKernel([.. GS(), Or103(), StockIn(Nov(6), Main, W, 5m, 20.00m, A02)]);
        Assert.Equal((10m, 162.50m), Position(kernel, W, Main));

        var result = Run(kernel, ReverseShipment("SH-1", Nov(7)));

        AssertLines(Assert.Single(result.JournalEntries), L(InventoryAccount, 62.50m, W, Main), L(Sni, -62.50m));
        Assert.Equal((15m, 225.00m), Position(kernel, W, Main));
        Assert.Equal(0.00m, Balance(kernel, Sni));
        Assert.Equal(0m, SoLineOf(await SalesOrderOf(kernel, "SO-1"), 1).Shipped);
    }

    [Fact]
    public void OR109_reversal_refusals()
    {
        var kernel = NewSalesKernel([.. GS(), Or103(), ReverseShipment("SH-1", Nov(6)), Ship("SO-1", Nov(7), ShLine(1, 2m, A01))]);

        Error(Refuse(kernel, ReverseShipment("SH-1", Nov(8))), "sales.shipment-already-reversed", "shipmentNo");
        Error(Refuse(kernel, ReverseShipment("SH-99", Nov(8))), "sales.shipment-not-found", "shipmentNo");
        Error(Refuse(kernel, ReverseShipment("SH-2", Nov(6))), "sales.reverse-before-shipment", "postingDate");
        Error(Refuse(kernel, ReverseShipment("SH-2", Nov(8)), TestContexts.WithoutReason()), "kernel.reason-required");
    }

    // --- OR110 --------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR110_simulating_a_shipment_previews_SH_1_and_writes_nothing_and_a_retry_is_a_duplicate()
    {
        var kernel = NewSalesKernel(GS());
        var command = Or103();
        var log = kernel.Log.Count;

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Equal("SH-1", No(simulated));
        Assert.Single(Emitted<SalesShipmentPosted>(simulated));
        Assert.Single(Emitted<SalesOrderShipped>(simulated));
        Assert.Single(Emitted<StockMovementPosted>(simulated));
        AssertLines(Assert.Single(simulated.JournalEntries), L(Sni, 62.50m), L(InventoryAccount, -62.50m, W, Main));
        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(1L, StockVersion(kernel, W, Main));
        Assert.Null(Movement(kernel, W, Main, 2));
        Assert.Equal(0L, kernel.LastSequence(Company, ShipmentSeries));

        var executed = Run(kernel, command);
        Assert.Equal(Describe(simulated), Describe(executed));

        var retry = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
        Assert.True(retry.Duplicate);
        Assert.Equal(1L, kernel.LastSequence(Company, ShipmentSeries));
        Assert.Equal(2L, StockVersion(kernel, W, Main));
        Assert.Single(Entries(kernel, "SH-1"));
        Assert.Equal((5m, 62.50m), Position(kernel, W, Main));
    }

    [Fact]
    public void OR110_simulating_a_reversal_shows_what_execute_writes_and_writes_nothing()
    {
        var kernel = NewSalesKernel([.. GS(), Or103()]);
        var command = ReverseShipment("SH-1", Nov(6));
        var log = kernel.Log.Count;

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Single(Emitted<SalesShipmentReversed>(simulated));
        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(2L, StockVersion(kernel, W, Main));

        Assert.Equal(Describe(simulated), Describe(Run(kernel, command)));
    }

    // --- I3: a shipment is not a stock document --------------------------------------------------------------------

    [Fact]
    public async Task I3_stock_reverse_of_a_shipment_is_refused_pointing_to_the_owning_command_and_stock_documents_do_not_list_it()
    {
        var kernel = NewSalesKernel([.. GS(), Or103()]);

        var error = Error(Refuse(kernel, new ReverseStockDocument(Id(), "SH-1", Nov(6))), "stock.reverse-through-source");
        Assert.Equal("sales.reverse-shipment", error.Suggestion?.Command);

        Assert.DoesNotContain(await All<StockDocumentListRow>(kernel, InventoryReadNames.StockDocumentList), r => r.No == "SH-1");
    }
}
