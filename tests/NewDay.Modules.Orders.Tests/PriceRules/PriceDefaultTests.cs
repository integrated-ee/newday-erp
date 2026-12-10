using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.PriceRules.PriceKit;
using static NewDay.Modules.Orders.Tests.SalesOrdersTestData;

namespace NewDay.Modules.Orders.Tests.PriceRules;

/// <summary>
/// docs/specs/price-rules.md §2 "The defaults unchanged": PR3 (a sample of the orders scenarios with no binding record:
/// the same outcomes, every marker null, the binding read only when a line asked), PR4–PR9. Every command is simulated
/// first and must agree with execute (<see cref="PriceKit.Both"/>).
/// </summary>
public sealed class PriceDefaultTests
{
    private static readonly string StockWMain = InventoryStreams.Stock(A, W, Main).ToString();

    // ==== PR3 ==============================================================================================================

    [Fact]
    public void PR3_unbound_orders_with_prices_keep_todays_lines_with_no_marker_and_no_binding_read()
    {
        // [SCENARIO] PR3: OR10 and OR100 as in their scenarios; every line's priceRule is null and no line asked a rule.
        var w = Plain();

        var po = Commit(w, Or10());
        Assert.Equal(["1 WIDGET 10x12.5=125 -", "2 WIDGET 4x10=40 -"], PurchaseLines(po).Select(Text));
        Assert.DoesNotContain(ReadStreams(po), s => s.StartsWith(RuleBindings.Category + "/", StringComparison.Ordinal) && !s.EndsWith(":" + KernelSlots.SeriesChoice.Name, StringComparison.Ordinal)); // #549 RDN80: numbering reads its own binding

        var so = Commit(w, Or100());
        Assert.Equal(["1 WIDGET 8x20=160 -"], SalesLines(so).Select(Text));
        Assert.DoesNotContain(ReadStreams(so), s => s.StartsWith(RuleBindings.Category + "/", StringComparison.Ordinal) && !s.EndsWith(":" + KernelSlots.SeriesChoice.Name, StringComparison.Ordinal)); // #549 RDN80: numbering reads its own binding
    }

    [Fact]
    public void PR3_an_unbound_change_keeps_markers_null_and_reads_no_binding()
    {
        // [SCENARIO] PR3 with OR14's change of PO-1 (lines replaced, kept and added, all with prices).
        var w = Plain(Or10(), Issue("PO-1"));

        var changed = Commit(w, Change("PO-1", PoLine(W, 12m, 12.00m, lineNo: 1), PoLine(W, 4m, 10.00m, Shop, DeptOf("OPS"), lineNo: 2), PoLine(W, 3m, 11.00m)));

        Assert.Equal(["1 WIDGET 12x12=144 -", "2 WIDGET 4x10=40 -", "3 WIDGET 3x11=33 -"], PurchaseLines(changed).Select(Text));
        Assert.DoesNotContain(ReadStreams(changed), s => s.StartsWith(RuleBindings.Category + "/", StringComparison.Ordinal));
    }

    // ==== PR4 ==============================================================================================================

    [Fact]
    public void PR4_unbound_a_purchase_line_without_a_price_takes_the_stock_cost_with_no_marker_and_reads_the_binding_at_0()
    {
        // [SCENARIO] PR4: G-TOY-PRICE installed, no binding: the built-in rule answers and no toy provider runs.
        var w = Toys();

        var result = Commit(w, PurchaseOrder(Nov(12), lines: PLine(W, 5m)));

        Assert.Equal(["1 WIDGET 5x12.7=63.5 -"], PurchaseLines(result).Select(Text));
        Assert.Equal(12.700000m, PurchaseLines(result)[0].UnitPrice);
        Assert.Contains(StockWMain, ReadStreams(result));
        Assert.Contains(BindingOf(A, PurchaseSlot) + "@0", Reads(result));
        Assert.Equal(0, w.Spy.AllCalls);
    }

    [Fact]
    public void PR4_unbound_without_stock_the_refusal_is_todays_with_no_rule_arg()
    {
        // [SCENARIO] PR4, second order: W at SHOP (no stock). Today's refusal, byte for byte (decision 8).
        var w = Toys();

        var result = Refused(w, PurchaseOrder(Nov(12), lines: PLine(W, 5m, location: Shop)));

        var error = AssertPriceRequired(result, PurchasePriceRequired, 0, W, Shop, rule: null);
        Assert.Equal("Give a unit price: WIDGET has no stock at SHOP to take the cost from.", error.Message);
        Assert.Equal(["item", "location"], error.Args!.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(0, w.Spy.AllCalls);
    }

    // ==== PR5 ==============================================================================================================

    [Fact]
    public void PR5_unbound_a_USD_purchase_order_converts_the_stock_cost_at_the_order_dates_rate()
    {
        // [SCENARIO] PR5: 12.700000 ÷ 0.900000 = 14.111111 (round6), amount 70.56 USD; the USD rate was read, as today.
        var w = Plain();

        var result = Commit(w, PurchaseOrder(Nov(12), V2, Usd, PLine(W, 5m)));

        Assert.Equal(["1 WIDGET 5x14.111111=70.56 -"], PurchaseLines(result).Select(Text));
        Assert.Equal("USD", Assert.Single(result.Events.Select(e => e.Event).OfType<PurchaseOrderCreated>()).Currency);
        Assert.Contains(FinanceStreams.Currency(A, Usd).ToString(), ReadStreams(result));
    }

    // ==== PR6 ==============================================================================================================

    [Fact]
    public void PR6_unbound_a_sales_line_without_a_price_is_refused_by_the_handler_with_the_new_code_and_no_number_is_drawn()
    {
        // [SCENARIO] PR6
        var w = Plain();

        var result = Refused(w, SalesOrder(Nov(12), SLine(W, 8m)));

        var error = AssertPriceRequired(result, SalesPriceRequired, 0, W, location: null, rule: null);
        Assert.Equal(["item"], error.Args!.Keys);
        // Erratum PRE2 (coordinator ruling): "Give a unit price for {item}[: the price rule {rule} gave none]."
        Assert.Equal("Give a unit price for WIDGET.", error.Message);
        Assert.Null(error.Suggestion);
        Assert.Equal(0L, w.Kernel.LastSequence(A, SalesOrderSeries));
    }

    [Fact]
    public void PR6_the_new_refusal_comes_before_the_price_check_which_applies_to_given_prices_only()
    {
        // Model, Handlers: unit-price-required runs before today's sales.order-unit-price-invalid.
        var w = Plain();

        var result = Refused(w, SalesOrder(Nov(12), SLine(W, 8m), SLine(W, 1m, -1m)));

        AssertPriceRequired(result, SalesPriceRequired, 0, W, null, null);
        ErrorOf(result, "sales.order-unit-price-invalid", "lines[1].unitPrice");
        Assert.DoesNotContain(result.Errors, e => e.Code == "sales.order-unit-price-invalid" && e.Field == "lines[0].unitPrice");
    }

    // ==== PR7 ==============================================================================================================

    [Fact]
    public void PR7_orders_whose_lines_all_have_prices_ask_no_rule_and_read_no_binding()
    {
        // [SCENARIO] PR7, with G-TOY-PRICE installed so a wrongly asked rule would show in the spy too.
        var w = Toys();

        var sales = Commit(w, Or100());
        var purchase = Commit(w, Or10());

        Assert.Equal("1 WIDGET 8x20=160 -", Text(Assert.Single(SalesLines(sales))));
        Assert.Equal(new[] { 12.500000m, 10.000000m }, PurchaseLines(purchase).Select(l => l.UnitPrice));
        foreach (var result in new[] { sales, purchase })
        {
            Assert.DoesNotContain(ReadStreams(result), s => s.StartsWith(RuleBindings.Category + "/", StringComparison.Ordinal) && !s.EndsWith(":" + KernelSlots.SeriesChoice.Name, StringComparison.Ordinal)); // #549 RDN80: numbering reads its own binding
        }

        Assert.Equal(0, w.Spy.AllCalls);
    }

    // ==== PR8 ==============================================================================================================

    [Fact]
    public void PR8_unbound_a_changed_sales_line_without_a_price_keeps_the_stored_price_and_asks_nothing()
    {
        // [SCENARIO] PR8: case (a), item, location and currency unchanged.
        var w = Toys(Or100());

        var result = Commit(w, ChangeSo("SO-1", SLine(W, 9m, lineNo: 1, dimensions: SalesDept)));

        Assert.Equal(["1 WIDGET 9x20=180 -"], SalesLines(result).Select(Text));
        Assert.Equal(20.000000m, SalesLines(result)[0].UnitPrice);
        Assert.Equal(2L, w.Kernel.Load(So("SO-1")).Version);
        Assert.DoesNotContain(ReadStreams(result), s => s.StartsWith(RuleBindings.Category + "/", StringComparison.Ordinal));
        Assert.Equal(0, w.Spy.AllCalls);
    }

    [Fact]
    public void PR8_a_stored_price_given_again_numerically_equal_is_case_a_too()
    {
        // Model, case (a): "no unitPrice, or one numerically equal to the stored price" (20.00 = 20.000000).
        var w = Plain(Or100());

        var result = Commit(w, ChangeSo("SO-1", SLine(W, 9m, 20.00m, lineNo: 1, dimensions: SalesDept)));

        Assert.Equal(["1 WIDGET 9x20=180 -"], SalesLines(result).Select(Text));
    }

    // ==== PR9 ==============================================================================================================

    [Fact]
    public void PR9_unbound_a_changed_sales_line_with_a_new_item_and_no_price_asks_the_rule_and_is_refused()
    {
        // [SCENARIO] PR9: the item changed, so case (a) does not apply; the built-in gives none.
        var w = Plain(Or100());

        var result = Refused(w, ChangeSo("SO-1", SLine(K, 8m, lineNo: 1)));

        AssertPriceRequired(result, SalesPriceRequired, 0, K, null, null);
        Assert.Contains(BindingOf(A, SalesSlot) + "@0", Reads(result));
        Assert.Equal(1L, w.Kernel.Load(So("SO-1")).Version);
    }

    [Fact]
    public void PR9_a_changed_location_also_asks_the_rule_for_a_sales_line()
    {
        // Decision 4: sales case (a) needs the item, its location and the order currency unchanged.
        var w = Plain(Or100());

        var result = Refused(w, ChangeSo("SO-1", SLine(W, 8m, location: Shop, lineNo: 1)));

        AssertPriceRequired(result, SalesPriceRequired, 0, W, null, null);
    }

    [Fact]
    public void Decision_4_an_unbound_purchase_change_keeps_the_stored_price_whatever_else_changed()
    {
        // Purchase case (a) "always, as today": a new location and item keep the stored 12.50.
        var w = Plain(Or10());

        var result = Commit(w, Change("PO-1", PLine(K, 10m, location: Shop, lineNo: 1), PLine(W, 4m, 10.00m, Shop, lineNo: 2)));

        Assert.Equal(["1 KNOB 10x12.5=125 -", "2 WIDGET 4x10=40 -"], PurchaseLines(result).Select(Text));
    }

    [Fact]
    public void Decision_4_a_line_the_handler_refuses_anyway_is_not_asked_and_keeps_todays_refusal()
    {
        // The rule is asked only for a line the handler can accept: a sales line with quantity 0 is left as it is.
        var w = Toys();
        Bind(w, SalesSlot, PriceToys.QuantityBreak);

        var result = Refused(w, SalesOrder(Nov(12), SLine(W, 0m)));

        ErrorOf(result, "sales.order-quantity-invalid", "lines[0].quantity");
        Assert.Equal(0, w.Spy.AllCalls);
    }

    [Fact]
    public void Decision_4_a_change_of_a_cancelled_order_asks_no_rule()
    {
        // On a change the order must exist and not be cancelled or closed before a rule is asked.
        var w = Toys(Or100(), CancelSo("SO-1"));
        Bind(w, SalesSlot, PriceToys.QuantityBreak);

        var result = Refused(w, ChangeSo("SO-1", SLine(W, 2m)));

        Assert.Contains(result.Errors, e => e.Field == "orderNo");
        Assert.Equal(0, w.Spy.AllCalls);
    }
}
