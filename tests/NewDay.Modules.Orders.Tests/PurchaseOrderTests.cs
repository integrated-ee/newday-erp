using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Orders.Tests.OrdersTestData;

namespace NewDay.Modules.Orders.Tests;

/// <summary>docs/specs/orders.md §2 Purchase orders (O1): OR10–OR22.</summary>
public sealed class PurchaseOrderTests
{
    private static StreamId Po(string no) => OrderStreams.PurchaseOrder(Company, no);

    private static PurchaseOrderLineView LineOf(PurchaseOrderView view, int lineNo) => Assert.Single(view.Lines, l => l.LineNo == lineNo);

    // --- OR10 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR10_creating_an_order_draws_PO_1_writes_version_1_as_a_draft_and_posts_nothing()
    {
        var result = Given().When(Or10());
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var kernel = result.Kernel;

        Assert.Equal("PO-1", No(result.Executed));
        Assert.Equal(Company.Value.ToString("D") + ":PO-1", Po("PO-1").Key);
        var created = Assert.IsType<PurchaseOrderCreated>(Assert.Single(result.Executed.Events, e => e.Stream == Po("PO-1")).Event);
        Assert.Equal(("PO-1", V1, Nov(1), "EUR", 165.00m), (created.No, created.VendorId, created.OrderDate, created.Currency, created.NetTotal));
        Assert.Equal(
            new[] { (1, W, Main, 10m, 12.500000m, 125.00m, "Widget"), (2, W, Shop, 4m, 10.000000m, 40.00m, "Widget") },
            created.Lines.Select(l => (l.LineNo, l.ItemNo, l.LocationCode, l.Quantity, l.UnitPrice, l.Amount, l.Description)));
        Assert.Equal(1L, kernel.Load(Po("PO-1")).Version);

        Assert.Empty(result.Executed.JournalEntries);
        Assert.Empty(Emitted<StockMovementPosted>(result.Executed));

        var view = await OrderView(kernel, "PO-1");
        Assert.Equal((PurchaseOrderStatus.Draft, "EUR", 165.00m), (view.Status, view.Currency, view.NetTotal));
        Assert.Equal(DeptOf("OPS"), LineOf(view, 2).Dimensions);
        Assert.True(LineOf(view, 1).Dimensions is null || LineOf(view, 1).Dimensions!.Count == 0);

        var row = Assert.Single(await All<PurchaseOrderListRow>(kernel, OrderReadNames.PurchaseOrderList));
        Assert.Equal(("PO-1", V1, PurchaseOrderStatus.Draft, 165.00m, "EUR"), (row.No, row.VendorId, row.Status, row.NetTotal, row.Currency));
    }

    // --- OR11 ---------------------------------------------------------------------------------------------------------

    public static TheoryData<string, string, string> Or11Cases() => new()
    {
        { "unknown-vendor", "vendor.not-found", "vendorId" },
        { "blocked-vendor", "vendor.blocked", "vendorId" },
        { "no-lines", "purchase.order-no-lines", "lines" },
        { "501-lines", "purchase.order-too-many-lines", "lines" },
        { "unknown-item", "item.not-found", "lines[0].itemNo" },
        { "blocked-item", "item.blocked", "lines[0].itemNo" },
        { "quantity-0", "purchase.order-quantity-invalid", "lines[0].quantity" },
        { "serial-1.5", "purchase.order-quantity-invalid", "lines[0].quantity" },
        { "quantity-7-decimals", "purchase.order-quantity-invalid", "lines[0].quantity" },
        { "price-negative", "purchase.order-unit-price-invalid", "lines[0].unitPrice" },
        { "price-7-decimals", "purchase.order-unit-price-invalid", "lines[0].unitPrice" },
        { "unknown-location", "location.not-found", "lines[0].locationCode" },
        { "unknown-currency", "currency.not-found", "currency" },
    };

    [Theory]
    [MemberData(nameof(Or11Cases))]
    public void OR11_an_invalid_order_is_refused_on_its_field_and_draws_no_number(string @case, string code, string field)
    {
        var kernel = NewKernel(
            new UpdateVendor(Id(), V2, Blocked: true),
            new CreateItem(Id(), "OLD", "Old widget", "PCS", Goods, Blocked: true));
        var ok = PoLine(W, 1m, 1m);
        var command = @case switch
        {
            "unknown-vendor" => CreatePo(Guid.NewGuid(), Nov(1), Main, ok),
            "blocked-vendor" => CreatePo(V2, Nov(1), Main, ok),
            "no-lines" => CreatePo(V1, Nov(1), Main),
            "501-lines" => CreatePo(V1, Nov(1), Main, [.. Enumerable.Range(0, 501).Select(_ => ok)]),
            "unknown-item" => CreatePo(V1, Nov(1), Main, PoLine("NOPE", 1m, 1m)),
            "blocked-item" => CreatePo(V1, Nov(1), Main, PoLine("OLD", 1m, 1m)),
            "quantity-0" => CreatePo(V1, Nov(1), Main, PoLine(W, 0m, 1m)),
            "serial-1.5" => CreatePo(V1, Nov(1), Main, PoLine(S, 1.5m, 1m)),
            "quantity-7-decimals" => CreatePo(V1, Nov(1), Main, PoLine(W, 1.0000001m, 1m)),
            "price-negative" => CreatePo(V1, Nov(1), Main, PoLine(W, 1m, -1m)),
            "price-7-decimals" => CreatePo(V1, Nov(1), Main, PoLine(W, 1m, 1.0000001m)),
            "unknown-location" => CreatePo(V1, Nov(1), Main, PoLine(W, 1m, 1m, "NOWHERE")),
            _ => CreatePoIn("XXX", V1, Nov(1), Main, ok),
        };

        var result = Refuse(kernel, command);

        Error(result, code, field);
        Assert.Equal(0L, kernel.LastSequence(Company, OrderSeries));
    }

    // --- OR12 ---------------------------------------------------------------------------------------------------------

    private static PostStockReceipt Inv21() =>
        new(Id(), Nov(2), Main, [new StockReceiptLine(W, 10m, 12.50m, A01, OffsetAccount: OpeningBalances), new StockReceiptLine(W, 5m, 13.10m, A02, OffsetAccount: OpeningBalances)]);

    [Fact]
    public void OR12_a_line_without_a_price_takes_the_locations_unit_cost_and_the_simulation_shows_it()
    {
        var result = Given(Inv21()).When(CreatePo(V1, Nov(3), Main, PoLine(W, 5m, null)));
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));

        var line = Assert.Single(Assert.Single(Emitted<PurchaseOrderCreated>(result.Executed)).Lines);
        Assert.Equal((12.700000m, 63.50m), (line.UnitPrice, line.Amount));
        var simulated = Assert.Single(Assert.Single(Emitted<PurchaseOrderCreated>(result.Simulated)).Lines);
        Assert.Equal(12.700000m, simulated.UnitPrice);
    }

    [Fact]
    public void OR12_without_stock_at_the_line_location_the_price_is_required()
    {
        var kernel = NewKernel(Inv21());
        var error = Error(Refuse(kernel, CreatePo(V1, Nov(3), Main, PoLine(W, 5m, null, Shop))), "purchase.unit-price-required", "lines[0].unitPrice");
        Assert.Equal((W, Shop), (Arg(error, "item"), Arg(error, "location")));
    }

    [Fact]
    public void OR12_the_default_is_converted_to_the_order_currency_at_the_order_dates_rate()
    {
        // 12.700000 EUR at 0.900000 EUR per USD = 14.111111 USD (6 decimals).
        var kernel = NewKernel(Inv21());
        var result = Run(kernel, CreatePoIn(Usd, V2, Nov(10), Main, PoLine(W, 3m, null)));
        var line = Assert.Single(Assert.Single(Emitted<PurchaseOrderCreated>(result)).Lines);
        Assert.Equal((14.111111m, 42.33m), (line.UnitPrice, line.Amount));
    }

    // --- OR13 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR13_issuing_sets_issued_with_the_issued_version_and_issuing_again_unchanged_is_refused()
    {
        var kernel = NewKernel(Or10());

        var issued = Run(kernel, Issue("PO-1"));
        var e = Assert.Single(Emitted<PurchaseOrderIssued>(issued));
        Assert.Equal(("PO-1", 2L), (e.OrderNo, e.IssuedVersion));
        Assert.Equal(2L, kernel.Load(Po("PO-1")).Version);
        Assert.Empty(issued.Numbers);
        var view = await OrderView(kernel, "PO-1");
        Assert.Equal((PurchaseOrderStatus.Issued, (long?)2L, false), (view.Status, view.IssuedVersion, view.ChangedSinceIssue));

        Error(Refuse(kernel, Issue("PO-1")), "purchase.order-already-issued", "orderNo");
    }

    // --- OR14 ---------------------------------------------------------------------------------------------------------

    private static ChangePurchaseOrder Or14() =>
        Change("PO-1", PoLine(W, 12m, 12.00m, lineNo: 1), PoLine(W, 4m, 10.00m, Shop, DeptOf("OPS"), lineNo: 2), PoLine(W, 3m, 11.00m));

    [Fact]
    public async Task OR14_a_change_replaces_keeps_and_adds_lines_and_shows_changed_since_issue_until_issued_again()
    {
        var kernel = NewKernel(GPo());

        var changed = RunSimulated(kernel, Or14());
        Assert.Single(Emitted<PurchaseOrderChanged>(changed));
        Assert.Empty(changed.Numbers);
        Assert.Equal(3L, kernel.Load(Po("PO-1")).Version);

        var view = await OrderView(kernel, "PO-1");
        Assert.Equal(new[] { (1, 12m, 12.000000m, 144.00m), (2, 4m, 10.000000m, 40.00m), (3, 3m, 11.000000m, 33.00m) },
            view.Lines.Select(l => (l.LineNo, l.Quantity, l.UnitPrice, l.Amount)));
        Assert.Equal((217.00m, PurchaseOrderStatus.Issued, true), (view.NetTotal, view.Status, view.ChangedSinceIssue));

        Run(kernel, Issue("PO-1"));
        view = await OrderView(kernel, "PO-1");
        Assert.Equal((false, (long?)4L), (view.ChangedSinceIssue, view.IssuedVersion));
    }

    [Fact]
    public async Task OR14_a_removed_line_number_is_never_reused()
    {
        var kernel = NewKernel(GPo());
        Run(kernel, Change("PO-1", PoLine(W, 10m, 12.50m, lineNo: 1)));
        Run(kernel, Change("PO-1", PoLine(W, 10m, 12.50m, lineNo: 1), PoLine(W, 1m, 1.00m)));

        var view = await OrderView(kernel, "PO-1");
        Assert.Equal(new[] { 1, 3 }, view.Lines.Select(l => l.LineNo));
    }

    // --- OR15 ---------------------------------------------------------------------------------------------------------

    public static TheoryData<string, string, string> Or15Cases() => new()
    {
        { "quantity-5", "purchase.order-quantity-below-received", "lines[0].quantity" },
        { "item", "purchase.order-line-locked", "lines[0].itemNo" },
        { "location", "purchase.order-line-locked", "lines[0].locationCode" },
        { "left-out", "purchase.order-line-has-receipts", "lines" },
        { "vendor", "purchase.order-vendor-locked", "vendorId" },
        { "currency", "purchase.order-currency-locked", "currency" },
    };

    [Theory]
    [MemberData(nameof(Or15Cases))]
    public void OR15_what_was_received_locks_the_line_and_the_header(string @case, string code, string field)
    {
        var kernel = NewKernel([.. GPo(), Or30()]);
        var line2 = PoLine(W, 4m, 10.00m, Shop, DeptOf("OPS"), lineNo: 2);
        var command = @case switch
        {
            "quantity-5" => Change("PO-1", PoLine(W, 5m, 12.50m, lineNo: 1), line2),
            "item" => Change("PO-1", PoLine(S, 10m, 12.50m, lineNo: 1), line2),
            "location" => Change("PO-1", PoLine(W, 10m, 12.50m, Shop, lineNo: 1), line2),
            "left-out" => Change("PO-1", line2),
            "vendor" => Change("PO-1", PoLine(W, 10m, 12.50m, lineNo: 1), line2) with { VendorId = V2 },
            _ => Change("PO-1", PoLine(W, 10m, 12.50m, lineNo: 1), line2) with { Currency = Usd },
        };

        var error = Error(Refuse(kernel, command), code, field);

        if (code == "purchase.order-quantity-below-received")
        {
            Assert.Equal(6m, NumberArg(error, "received"));
        }

        if (code == "purchase.order-line-has-receipts")
        {
            Assert.Equal(1m, NumberArg(error, "lineNo"));
        }
    }

    [Fact]
    public async Task OR15_a_price_change_applies_to_later_receipts_only()
    {
        var kernel = NewKernel([.. GPo(), Or30()]);
        var line2 = PoLine(W, 4m, 10.00m, Shop, DeptOf("OPS"), lineNo: 2);

        Run(kernel, Change("PO-1", PoLine(W, 6m, 13.00m, lineNo: 1), line2));
        var pr1 = await ReceiptView(kernel, "GR-1");
        Assert.Equal(75.00m, Assert.Single(pr1.Lines).Value);
        Assert.Equal(75.00m, StockBalance(kernel, W, Main));

        Run(kernel, Change("PO-1", PoLine(W, 8m, 13.00m, lineNo: 1), line2));
        Run(kernel, Issue("PO-1"));
        var later = Run(kernel, Receive("PO-1", Nov(3), RcLine(1, 2m, A01)));
        Assert.Equal("GR-2", No(later));
        var line = Assert.Single((await ReceiptView(kernel, "GR-2")).Lines);
        Assert.Equal((13.000000m, 26.00m), (line.UnitPrice, line.Value));
        Assert.Equal(75.00m, Assert.Single((await ReceiptView(kernel, "GR-1")).Lines).Value);
    }

    [Fact]
    public void OR15_quantity_equal_to_received_is_allowed()
    {
        var kernel = NewKernel([.. GPo(), Or30()]);
        Run(kernel, Change("PO-1", PoLine(W, 6m, 12.50m, lineNo: 1), PoLine(W, 4m, 10.00m, Shop, DeptOf("OPS"), lineNo: 2)));
    }

    // --- OR16 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR16_a_stale_expected_version_is_refused_with_the_current_version()
    {
        var kernel = NewKernel(GPo());
        var change = Change("PO-1", PoLine(W, 10m, 12.50m, lineNo: 1), PoLine(W, 4m, 10.00m, Shop, DeptOf("OPS"), lineNo: 2)) with { ExpectedVersion = 1 };

        var error = Error(Refuse(kernel, change), "purchase.order-version-conflict", "expectedVersion");
        Assert.Equal(2m, NumberArg(error, "version"));

        Run(kernel, change with { CommandId = Id(), ExpectedVersion = 2 });
    }

    // --- OR17, OR18 ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR17_a_cancelled_order_is_final()
    {
        var kernel = NewKernel(GPo());

        Error(Refuse(kernel, new CancelPurchaseOrder(Id(), "PO-1"), TestContexts.WithoutReason()), "kernel.reason-required");

        var cancelled = Run(kernel, new CancelPurchaseOrder(Id(), "PO-1"));
        Assert.Single(Emitted<PurchaseOrderCancelled>(cancelled));
        Assert.Equal(PurchaseOrderStatus.Cancelled, (await OrderView(kernel, "PO-1")).Status);

        Error(Refuse(kernel, Receive("PO-1", Nov(2), RcLine(1, 1m, A01))), "purchase.order-cancelled", "orderNo");
        Error(Refuse(kernel, Change("PO-1", PoLine(W, 1m, 1m, lineNo: 1))), "purchase.order-cancelled", "orderNo");
        Error(Refuse(kernel, Issue("PO-1")), "purchase.order-cancelled", "orderNo");
        Error(Refuse(kernel, new ClosePurchaseOrder(Id(), "PO-1")), "purchase.order-cancelled", "orderNo");
        Error(Refuse(kernel, new ReopenPurchaseOrder(Id(), "PO-1")), "purchase.order-cancelled", "orderNo");
    }

    [Fact]
    public void OR18_an_order_with_receipts_cannot_be_cancelled_close_it_instead()
    {
        var kernel = NewKernel([.. GPo(), Or30()]);
        var error = Error(Refuse(kernel, new CancelPurchaseOrder(Id(), "PO-1")), "purchase.order-has-receipts", "orderNo");
        Assert.Equal("purchase.close-order", error.Suggestion?.Command);
    }

    [Fact]
    public void OR18_an_order_whose_only_receipt_was_reversed_still_cannot_be_cancelled()
    {
        // "Allowed only when nothing was ever received."
        var kernel = NewKernel([.. GPo(), Or30(), ReverseReceipt("GR-1", Nov(3))]);
        Error(Refuse(kernel, new CancelPurchaseOrder(Id(), "PO-1")), "purchase.order-has-receipts", "orderNo");
    }

    // --- OR19, OR20 ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR19_closing_zeroes_outstanding_into_closed_quantity_refuses_receipts_and_invoicing_continues()
    {
        var kernel = NewKernel([.. GPo(), Or30()]);

        var closed = Run(kernel, new ClosePurchaseOrder(Id(), "PO-1"));
        Assert.Single(Emitted<PurchaseOrderClosed>(closed));
        var view = await OrderView(kernel, "PO-1");
        Assert.Equal(PurchaseOrderStatus.Closed, view.Status);
        Assert.Equal((0m, 4m, 6m), (LineOf(view, 1).Outstanding, LineOf(view, 1).ClosedQuantity, LineOf(view, 1).Received));
        Assert.Equal((0m, 4m), (LineOf(view, 2).Outstanding, LineOf(view, 2).ClosedQuantity));
        Assert.DoesNotContain(await All<OpenPurchaseOrderLineRow>(kernel, OrderReadNames.OpenOrderLines), r => r.OrderNo == "PO-1");

        var refused = Error(Refuse(kernel, Receive("PO-1", Nov(3), RcLine(1, 1m, A01))), "purchase.order-closed", "orderNo");
        Assert.Equal("purchase.reopen-order", refused.Suggestion?.Command);
        Error(Refuse(kernel, Change("PO-1", PoLine(W, 10m, 12.50m, lineNo: 1), PoLine(W, 4m, 10.00m, Shop, DeptOf("OPS"), lineNo: 2))), "purchase.order-closed", "orderNo");

        Run(kernel, Invoice(V1, "A-77", Nov(5), Matched("GR-1", 1, 6m, 13.00m)));
        Assert.Equal(6m, LineOf(await OrderView(kernel, "PO-1"), 1).Invoiced);
    }

    [Fact]
    public async Task OR20_reopening_a_closed_order_issues_it_again_with_its_outstanding_quantity()
    {
        var kernel = NewKernel([.. GPo(), Or30(), new ClosePurchaseOrder(Id(), "PO-1")]);

        var reopened = Run(kernel, new ReopenPurchaseOrder(Id(), "PO-1"));
        Assert.Single(Emitted<PurchaseOrderReopened>(reopened));
        var view = await OrderView(kernel, "PO-1");
        Assert.Equal(PurchaseOrderStatus.Issued, view.Status);
        Assert.Equal((4m, 0m), (LineOf(view, 1).Outstanding, LineOf(view, 1).ClosedQuantity));

        Run(kernel, Receive("PO-1", Nov(3), RcLine(1, 4m, A01)));
        Assert.Equal(0m, LineOf(await OrderView(kernel, "PO-1"), 1).Outstanding);

        // Reopen takes a closed order back; on an issued order it is refused (the spec names no code).
        Assert.Contains(Refuse(kernel, new ReopenPurchaseOrder(Id(), "PO-1")).Errors, e => e.Field == "orderNo");
    }

    // --- OR21 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR21_the_order_record_lists_every_version_with_its_lines_total_command_and_actor()
    {
        var kernel = NewKernel([.. GPo(), Or14()]);

        var view = await OrderView(kernel, "PO-1");

        Assert.Equal((3L, (long?)2L, true), (view.Version, view.IssuedVersion, view.ChangedSinceIssue));
        Assert.Equal(new[] { 1L, 2L, 3L }, view.Versions.Select(v => v.Version));
        Assert.Equal(new[] { "purchase.create-order", "purchase.issue-order", "purchase.change-order" }, view.Versions.Select(v => v.Command));
        Assert.Equal(new[] { 165.00m, 165.00m, 217.00m }, view.Versions.Select(v => v.NetTotal));
        Assert.Equal(new[] { 2, 2, 3 }, view.Versions.Select(v => v.Lines.Count));
        Assert.All(view.Versions, v => Assert.Equal(TestContexts.Default.Actor, v.Actor));
    }

    // --- OR22 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR22_simulate_previews_PO_1_and_writes_nothing_and_a_retry_is_a_duplicate()
    {
        var kernel = NewKernel();
        var command = Or10();
        var log = kernel.Log.Count;

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Equal("PO-1", No(simulated));
        Assert.Single(Emitted<PurchaseOrderCreated>(simulated));
        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(0L, kernel.LastSequence(Company, OrderSeries));
        Assert.Equal(0L, kernel.Load(Po("PO-1")).Version);

        var executed = Run(kernel, command);
        Assert.Equal("PO-1", No(executed));
        Assert.Equal(Describe(simulated), Describe(executed));
        var after = kernel.Log.Count;

        var retry = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
        Assert.True(retry.Duplicate);
        Assert.Equal(after, kernel.Log.Count);
        Assert.Equal(1L, kernel.LastSequence(Company, OrderSeries));
        Assert.Equal(1L, kernel.Load(Po("PO-1")).Version);
    }

    [Fact]
    public void OR22_order_numbers_are_drawn_at_creation_one_per_order()
    {
        var kernel = NewKernel();
        Assert.Equal("PO-1", No(Run(kernel, Or10())));
        Assert.Equal("PO-2", No(Run(kernel, Or10())));
        Run(kernel, new CancelPurchaseOrder(Id(), "PO-2"));
        Assert.Equal("PO-3", No(Run(kernel, Or10())));
    }
}
