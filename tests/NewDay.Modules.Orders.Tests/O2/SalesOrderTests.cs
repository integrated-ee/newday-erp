using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Sales;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.SalesOrdersTestData;

namespace NewDay.Modules.Orders.Tests;

/// <summary>
/// docs/specs/orders.md §6 Sales orders (O2): OR100–OR102, OR106, OR107, and the rules "as on the purchase side, with
/// shipments in place of receipts" for change, cancel, close and reopen (the codes listed under *Sales orders (O2)*).
/// </summary>
public sealed class SalesOrderTests
{
    // --- OR100 --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR100_creating_a_sales_order_draws_SO_1_writes_a_draft_with_the_items_group_and_posts_nothing()
    {
        var result = GivenSales(St1()).When(Or100());
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var kernel = result.Kernel;

        Assert.Equal("SO-1", No(result.Executed));
        Assert.Equal(Company.Value.ToString("D") + ":SO-1", So("SO-1").Key);
        var created = Assert.IsType<SalesOrderCreated>(Assert.Single(result.Executed.Events, e => e.Stream == So("SO-1")).Event);
        Assert.Equal(("SO-1", C1, Nov(3), "EUR", 160.00m), (created.No, created.CustomerId, created.OrderDate, created.Currency, created.NetTotal));
        var line = Assert.Single(created.Lines);
        Assert.Equal((1, W, Main, 8m, 20.000000m, 160.00m, "Widget", Goods),
            (line.LineNo, line.ItemNo, line.LocationCode, line.Quantity, line.UnitPrice, line.Amount, line.Description, line.ProductGroup));
        Assert.Equal(1L, kernel.Load(So("SO-1")).Version);

        Assert.Empty(result.Executed.JournalEntries);
        Assert.Empty(Emitted<StockMovementPosted>(result.Executed));
        Assert.Equal((10m, 125.00m), Position(kernel, W, Main));

        var view = await SalesOrderOf(kernel, "SO-1");
        Assert.Equal((SalesOrderStatus.Draft, "EUR", 160.00m, C1), (view.Status, view.Currency, view.NetTotal, view.CustomerId));
        Assert.Equal(SalesDept, SoLineOf(view, 1).Dimensions);
        Assert.Equal((8m, 0m, 8m), (SoLineOf(view, 1).Quantity, SoLineOf(view, 1).Shipped, SoLineOf(view, 1).Outstanding));

        var row = Assert.Single(await All<SalesOrderListRow>(kernel, OrderReadNames.SalesOrderList));
        Assert.Equal(("SO-1", C1, SalesOrderStatus.Draft, 160.00m, "EUR"), (row.No, row.CustomerId, row.Status, row.NetTotal, row.Currency));
    }

    [Fact]
    public void OR100_amounts_round_per_line_at_the_currency_and_order_numbers_are_drawn_at_creation()
    {
        var kernel = NewSalesKernel();

        var first = Run(kernel, CreateSo(C1, Nov(3), Main, SoLine(W, 3m, 3.333333m), SoLine(W, 1m, 0.125m)));
        var created = Assert.Single(Emitted<SalesOrderCreated>(first));
        Assert.Equal(new[] { 10.00m, 0.13m }, created.Lines.Select(l => l.Amount));
        Assert.Equal(10.13m, created.NetTotal);
        Assert.Equal("SO-1", No(first));

        Run(kernel, CancelSo("SO-1"));
        Assert.Equal("SO-2", No(Run(kernel, Or100())));
    }

    // --- OR101 --------------------------------------------------------------------------------------------------------

    public static TheoryData<string, string, string> Or101Cases() => new()
    {
        { "unknown-customer", "customer.not-found", "customerId" },
        { "blocked-customer", "customer.blocked", "customerId" },
        { "no-lines", "sales.order-no-lines", "lines" },
        { "501-lines", "sales.order-too-many-lines", "lines" },
        { "unknown-item", "item.not-found", "lines[0].itemNo" },
        { "blocked-item", "item.blocked", "lines[0].itemNo" },
        { "quantity-0", "sales.order-quantity-invalid", "lines[0].quantity" },
        { "serial-1.5", "sales.order-quantity-invalid", "lines[0].quantity" },
        { "price-negative", "sales.order-unit-price-invalid", "lines[0].unitPrice" },
        { "price-7-decimals", "sales.order-unit-price-invalid", "lines[0].unitPrice" },
        { "no-price", "sales.order-unit-price-required", "lines[0].unitPrice" }, // price-rules.md (#549): refused by the handler, no longer by the schema
        { "unknown-location", "location.not-found", "lines[0].locationCode" },
        { "unknown-currency", "currency.not-found", "currency" },
    };

    [Theory]
    [MemberData(nameof(Or101Cases))]
    public void OR101_an_invalid_sales_order_is_refused_on_its_field_and_draws_no_number(string @case, string code, string field)
    {
        var kernel = NewSalesKernel(
            new UpdateCustomer(Id(), C2, Blocked: true),
            new CreateItem(Id(), "OLD", "Old widget", "PCS", Goods, Blocked: true));
        var ok = SoLine(W, 1m, 1m);
        var command = @case switch
        {
            "unknown-customer" => CreateSo(Guid.NewGuid(), Nov(3), Main, ok),
            "blocked-customer" => CreateSo(C2, Nov(3), Main, ok),
            "no-lines" => CreateSo(C1, Nov(3), Main),
            "501-lines" => CreateSo(C1, Nov(3), Main, [.. Enumerable.Range(0, 501).Select(_ => ok)]),
            "unknown-item" => CreateSo(C1, Nov(3), Main, SoLine("NOPE", 1m, 1m)),
            "blocked-item" => CreateSo(C1, Nov(3), Main, SoLine("OLD", 1m, 1m)),
            "quantity-0" => CreateSo(C1, Nov(3), Main, SoLine(W, 0m, 1m)),
            "serial-1.5" => CreateSo(C1, Nov(3), Main, SoLine(S, 1.5m, 1m)),
            "price-negative" => CreateSo(C1, Nov(3), Main, SoLine(W, 1m, -1m)),
            "price-7-decimals" => CreateSo(C1, Nov(3), Main, SoLine(W, 1m, 1.0000001m)),
            "no-price" => CreateSo(C1, Nov(3), Main, PriceRules.PendingPrice.SoLine(W, 1m, null)),
            "unknown-location" => CreateSo(C1, Nov(3), Main, SoLine(W, 1m, 1m, "NOWHERE")),
            _ => CreateSoIn("XXX", C1, Nov(3), Main, ok),
        };

        var result = Refuse(kernel, command);

        Error(result, code, field);
        Assert.Equal(0L, kernel.LastSequence(Company, SalesOrderSeries));
    }

    [Fact]
    public void OR101_exactly_500_lines_and_a_zero_price_are_allowed()
    {
        var kernel = NewSalesKernel();
        Run(kernel, CreateSo(C1, Nov(3), Main, [.. Enumerable.Range(0, 500).Select(_ => SoLine(W, 1m, 0m))]));
    }

    // --- OR102 --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR102_release_then_release_again_is_refused_a_change_shows_changed_since_release_until_released_again()
    {
        var kernel = NewSalesKernel(St1(), Or100());

        var released = Run(kernel, Release("SO-1"));
        var e = Assert.Single(Emitted<SalesOrderReleased>(released));
        Assert.Equal(("SO-1", 2L), (e.OrderNo, e.ReleasedVersion));
        Assert.Empty(released.Numbers);
        Assert.Empty(released.JournalEntries);
        Assert.Equal(2L, kernel.Load(So("SO-1")).Version);
        var view = await SalesOrderOf(kernel, "SO-1");
        Assert.Equal((SalesOrderStatus.Released, (long?)2L, false), (view.Status, view.ReleasedVersion, view.ChangedSinceRelease));

        Error(Refuse(kernel, Release("SO-1")), "sales.order-already-released", "orderNo");

        var changed = RunSimulated(kernel, ChangeSo("SO-1", SoLine(W, 9m, 20.00m, dimensions: SalesDept, lineNo: 1)));
        Assert.Single(Emitted<SalesOrderChanged>(changed));
        Assert.Equal(3L, kernel.Load(So("SO-1")).Version);
        view = await SalesOrderOf(kernel, "SO-1");
        Assert.Equal((SalesOrderStatus.Released, true, 180.00m, 9m), (view.Status, view.ChangedSinceRelease, view.NetTotal, SoLineOf(view, 1).Quantity));

        var again = Run(kernel, Release("SO-1"));
        Assert.Equal(4L, Assert.Single(Emitted<SalesOrderReleased>(again)).ReleasedVersion);
        view = await SalesOrderOf(kernel, "SO-1");
        Assert.Equal((false, (long?)4L), (view.ChangedSinceRelease, view.ReleasedVersion));
    }

    [Fact]
    public async Task OR102_a_change_replaces_keeps_and_adds_lines_and_a_removed_line_number_is_never_reused()
    {
        var kernel = NewSalesKernel([.. GS()]);

        Run(kernel, ChangeSo("SO-1", SoLine(W, 8m, 20.00m, dimensions: SalesDept, lineNo: 1), SoLine(W, 2m, 15.00m, Shop)));
        Run(kernel, ChangeSo("SO-1", SoLine(W, 8m, 20.00m, dimensions: SalesDept, lineNo: 1)));
        Run(kernel, ChangeSo("SO-1", SoLine(W, 8m, 20.00m, dimensions: SalesDept, lineNo: 1), SoLine(W, 1m, 1.00m)));

        var view = await SalesOrderOf(kernel, "SO-1");
        Assert.Equal(new[] { (1, 8m, 160.00m), (3, 1m, 1.00m) }, view.Lines.Select(l => (l.LineNo, l.Quantity, l.Amount)));
        Assert.Equal(161.00m, view.NetTotal);
    }

    [Fact]
    public async Task OR102_the_order_record_lists_every_version_with_its_command_total_and_actor()
    {
        var kernel = NewSalesKernel([.. GS(), ChangeSo("SO-1", SoLine(W, 9m, 20.00m, dimensions: SalesDept, lineNo: 1))]);

        var view = await SalesOrderOf(kernel, "SO-1");

        Assert.Equal((3L, (long?)2L, true), (view.Version, view.ReleasedVersion, view.ChangedSinceRelease));
        Assert.Equal(new[] { 1L, 2L, 3L }, view.Versions.Select(v => v.Version));
        Assert.Equal(new[] { "sales.create-order", "sales.release-order", "sales.change-order" }, view.Versions.Select(v => v.Command));
        Assert.Equal(new[] { 160.00m, 160.00m, 180.00m }, view.Versions.Select(v => v.NetTotal));
        Assert.All(view.Versions, v => Assert.Equal(TestContexts.Default.Actor, v.Actor));
    }

    // --- change rules (as on the purchase side, OR15/OR16 twins) ----------------------------------------------------

    public static TheoryData<string, string, string> ChangeCases() => new()
    {
        { "quantity-4", "sales.order-quantity-below-shipped", "lines[0].quantity" },
        { "item", "sales.order-line-locked", "lines[0].itemNo" },
        { "location", "sales.order-line-locked", "lines[0].locationCode" },
        { "left-out", "sales.order-line-has-shipments", "lines" },
        { "customer", "sales.order-customer-locked", "customerId" },
        { "currency", "sales.order-currency-locked", "currency" },
    };

    [Theory]
    [MemberData(nameof(ChangeCases))]
    public void What_was_shipped_locks_the_line_and_the_header(string @case, string code, string field)
    {
        var kernel = NewSalesKernel([.. GS(), Or103()]);
        var command = @case switch
        {
            "quantity-4" => ChangeSo("SO-1", SoLine(W, 4m, 20.00m, dimensions: SalesDept, lineNo: 1)),
            "item" => ChangeSo("SO-1", SoLine(S, 8m, 20.00m, dimensions: SalesDept, lineNo: 1)),
            "location" => ChangeSo("SO-1", SoLine(W, 8m, 20.00m, Shop, SalesDept, lineNo: 1)),
            "left-out" => ChangeSo("SO-1", SoLine(W, 1m, 20.00m)),
            "customer" => ChangeSo("SO-1", SoLine(W, 8m, 20.00m, dimensions: SalesDept, lineNo: 1)) with { CustomerId = C2 },
            _ => ChangeSo("SO-1", SoLine(W, 8m, 20.00m, dimensions: SalesDept, lineNo: 1)) with { Currency = Usd },
        };

        var error = Error(Refuse(kernel, command), code, field);

        if (code == "sales.order-quantity-below-shipped")
        {
            Assert.Equal(5m, NumberArg(error, "shipped"));
        }

        if (code == "sales.order-line-has-shipments")
        {
            Assert.Equal(1m, NumberArg(error, "lineNo"));
        }
    }

    [Fact]
    public async Task A_quantity_equal_to_shipped_is_allowed_and_leaves_nothing_outstanding()
    {
        var kernel = NewSalesKernel([.. GS(), Or103()]);

        Run(kernel, ChangeSo("SO-1", SoLine(W, 5m, 21.00m, dimensions: SalesDept, lineNo: 1)));

        var line = SoLineOf(await SalesOrderOf(kernel, "SO-1"), 1);
        Assert.Equal((5m, 5m, 0m, 21.000000m), (line.Quantity, line.Shipped, line.Outstanding, line.UnitPrice));
        Error(Refuse(kernel, Ship("SO-1", Nov(6), ShLine(1, 1m, A01))), "sales.over-shipment", "lines[0].quantity");
    }

    [Fact]
    public void A_stale_expected_version_is_refused_with_the_current_version()
    {
        var kernel = NewSalesKernel(GS());
        var change = ChangeSo("SO-1", SoLine(W, 8m, 20.00m, dimensions: SalesDept, lineNo: 1)) with { ExpectedVersion = 1 };

        var error = Error(Refuse(kernel, change), "sales.order-version-conflict", "expectedVersion");
        Assert.Equal(2m, NumberArg(error, "version"));

        Run(kernel, change with { CommandId = Id(), ExpectedVersion = 2 });
    }

    // --- cancel (OR107 first half), close (OR106, OR107), reopen ----------------------------------------------------

    [Fact]
    public async Task A_cancelled_sales_order_is_final()
    {
        var kernel = NewSalesKernel(GS());

        Error(Refuse(kernel, CancelSo("SO-1"), TestContexts.WithoutReason()), "kernel.reason-required");

        var cancelled = Run(kernel, CancelSo("SO-1"));
        Assert.Single(Emitted<SalesOrderCancelled>(cancelled));
        Assert.Equal(SalesOrderStatus.Cancelled, (await SalesOrderOf(kernel, "SO-1")).Status);

        Error(Refuse(kernel, Ship("SO-1", Nov(5), ShLine(1, 1m, A01))), "sales.order-cancelled", "orderNo");
        Error(Refuse(kernel, ChangeSo("SO-1", SoLine(W, 1m, 1m, lineNo: 1))), "sales.order-cancelled", "orderNo");
        Error(Refuse(kernel, Release("SO-1")), "sales.order-cancelled", "orderNo");
        Error(Refuse(kernel, CloseSo("SO-1")), "sales.order-cancelled", "orderNo");
        Error(Refuse(kernel, ReopenSo("SO-1")), "sales.order-cancelled", "orderNo");
        Assert.Empty(await All<OpenSalesOrderLineRow>(kernel, OrderReadNames.SalesOpenOrderLines));
    }

    [Fact]
    public void A_draft_can_be_cancelled()
    {
        var kernel = NewSalesKernel(St1(), Or100());
        Run(kernel, CancelSo("SO-1"));
    }

    [Fact]
    public async Task OR106_a_closed_order_with_nothing_shipped_refuses_shipments_until_reopened()
    {
        var kernel = NewSalesKernel([.. GS()]);

        Error(Refuse(kernel, CloseSo("SO-1"), TestContexts.WithoutReason()), "kernel.reason-required");
        var closed = Run(kernel, CloseSo("SO-1"));
        Assert.Single(Emitted<SalesOrderClosed>(closed));
        var view = await SalesOrderOf(kernel, "SO-1");
        Assert.Equal((SalesOrderStatus.Closed, 0m, 8m), (view.Status, SoLineOf(view, 1).Outstanding, SoLineOf(view, 1).ClosedQuantity));

        var refused = Error(Refuse(kernel, Or103()), "sales.order-closed", "orderNo");
        Assert.Equal("sales.reopen-order", refused.Suggestion?.Command);
        Error(Refuse(kernel, ChangeSo("SO-1", SoLine(W, 8m, 20.00m, dimensions: SalesDept, lineNo: 1))), "sales.order-closed", "orderNo");

        var reopened = Run(kernel, ReopenSo("SO-1"));
        Assert.Single(Emitted<SalesOrderReopened>(reopened));
        view = await SalesOrderOf(kernel, "SO-1");
        Assert.Equal((SalesOrderStatus.Released, 8m, 0m), (view.Status, SoLineOf(view, 1).Outstanding, SoLineOf(view, 1).ClosedQuantity));
        Run(kernel, Or103());
    }

    [Fact]
    public async Task OR107_an_order_with_shipments_cannot_be_cancelled_and_closing_it_moves_the_back_order_to_closed_quantity()
    {
        var kernel = NewSalesKernel([.. GS(), Or103()]);

        var cancel = Error(Refuse(kernel, CancelSo("SO-1")), "sales.order-has-shipments", "orderNo");
        Assert.Equal("sales.close-order", cancel.Suggestion?.Command);

        Run(kernel, CloseSo("SO-1"));
        var line = SoLineOf(await SalesOrderOf(kernel, "SO-1"), 1);
        Assert.Equal((5m, 0m, 3m), (line.Shipped, line.Outstanding, line.ClosedQuantity));
        Assert.Empty(await All<OpenSalesOrderLineRow>(kernel, OrderReadNames.SalesOpenOrderLines));

        // Invoicing of its shipments continues after the close.
        Run(kernel, Or120());
        Assert.Equal(5m, SoLineOf(await SalesOrderOf(kernel, "SO-1"), 1).Invoiced);
    }

    [Fact]
    public void An_order_whose_only_shipment_was_reversed_still_cannot_be_cancelled()
    {
        // As on the purchase side (#194, O1 question 14): "allowed only when nothing was ever shipped".
        var kernel = NewSalesKernel([.. GS(), Or103(), ReverseShipment("SH-1", Nov(6))]);
        Error(Refuse(kernel, CancelSo("SO-1")), "sales.order-has-shipments", "orderNo");
    }

    [Fact]
    public void A_draft_cannot_be_closed_and_an_order_that_is_not_closed_cannot_be_reopened()
    {
        // As on the purchase side (review M2 and #194 O1 question 13).
        var kernel = NewSalesKernel(St1(), Or100());
        var draft = Error(Refuse(kernel, CloseSo("SO-1")), "sales.order-not-released", "orderNo");
        Assert.Equal("sales.cancel-order", draft.Suggestion?.Command);

        Run(kernel, Release("SO-1"));
        Error(Refuse(kernel, ReopenSo("SO-1")), "sales.order-not-closed", "orderNo");
    }

    [Fact]
    public void Unknown_orders_are_refused_on_every_order_command()
    {
        var kernel = NewSalesKernel();
        Error(Refuse(kernel, Release("SO-99")), "sales.order-not-found", "orderNo");
        Error(Refuse(kernel, ChangeSo("SO-99", SoLine(W, 1m, 1m))), "sales.order-not-found", "orderNo");
        Error(Refuse(kernel, CancelSo("SO-99")), "sales.order-not-found", "orderNo");
        Error(Refuse(kernel, CloseSo("SO-99")), "sales.order-not-found", "orderNo");
        Error(Refuse(kernel, ReopenSo("SO-99")), "sales.order-not-found", "orderNo");
        Error(Refuse(kernel, Ship("SO-99", Nov(5), ShLine(1, 1m, A01))), "sales.order-not-found", "orderNo");
    }

    // --- simulate and retry (design rule 3) --------------------------------------------------------------------------

    [Fact]
    public void Simulating_create_previews_SO_1_and_writes_nothing_and_a_retry_is_a_duplicate()
    {
        var kernel = NewSalesKernel(St1());
        var command = Or100();
        var log = kernel.Log.Count;

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Equal("SO-1", No(simulated));
        Assert.Single(Emitted<SalesOrderCreated>(simulated));
        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(0L, kernel.LastSequence(Company, SalesOrderSeries));

        var executed = Run(kernel, command);
        Assert.Equal(Describe(simulated), Describe(executed));

        var retry = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
        Assert.True(retry.Duplicate);
        Assert.Equal(1L, kernel.LastSequence(Company, SalesOrderSeries));
        Assert.Equal(1L, kernel.Load(So("SO-1")).Version);
    }
}
