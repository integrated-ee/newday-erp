using NewDay.Kernel;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.PriceRules.PriceKit;
using static NewDay.Modules.Orders.Tests.SalesOrdersTestData;

namespace NewDay.Modules.Orders.Tests.PriceRules;

/// <summary>
/// docs/specs/price-rules.md §3 "A bound provider" on G-PRICE with G-TOY-PRICE: PR10–PR12 and PR16–PR23 (PR13–PR15 bind
/// Planning's <c>planning.sourcing-price</c> and are in NewDay.Modules.Planning.Tests). Spy counts are of the execute run
/// (<see cref="PriceKit.Both"/> resets the spy after simulating).
/// </summary>
public sealed class PriceBoundTests
{
    private static readonly string ToyPriceW = PriceToys.PriceOf(A, W).ToString();

    // ==== PR10, PR11 =======================================================================================================

    [Fact]
    public void PR10_a_bound_list_price_prices_a_line_without_one_and_marks_it_and_the_decided_command_carries_both()
    {
        // [SCENARIO] PR10
        var w = Pr10();
        var command = SalesOrder(Nov(12), SLine(W, 8m));

        var result = Commit(w, command);

        Assert.Equal(["1 WIDGET 8x20=160 toy.list-price"], SalesLines(result).Select(Text));
        Assert.Equal((20.000000m, 160.00m), (SalesLines(result)[0].UnitPrice, SalesLines(result)[0].Amount));
        Assert.Equal(160.00m, Assert.Single(result.Events.Select(e => e.Event).OfType<SalesOrderCreated>()).NetTotal);

        // The decided command (step and audit record) carries the filled price and the marker.
        foreach (var decided in new[] { result.Steps[0].Command, AuditOf(w.Kernel, command.CommandId).Command })
        {
            var line = Assert.Single(Assert.IsType<CreateSalesOrder>(decided).Lines);
            Assert.Equal(20.000000m, PendingPrice.UnitPriceOf(line));
            Assert.Equal(PriceToys.ListPrice, PendingPrice.PriceRuleOf(line));
        }

        Assert.Contains(BindingOf(A, SalesSlot) + "@1", Reads(result));
        Assert.Contains(ToyPriceW + "@1", Reads(result));
        Assert.Equal(1, w.Spy[PriceToys.ListPrice]);
    }

    [Fact]
    public void PR10_the_request_carries_the_order_and_line_values_and_the_base_currency()
    {
        // Model, "Request members" for a create: the customer, the trimmed item, the header location, the dates, the currencies.
        var w = Pr10();

        Commit(w, CreateSoIn("EUR", C1, Nov(12), Main, [SLine(W, 8m)]) with { RequestedDate = Nov(20) });

        var request = Assert.Single(w.Spy.SalesRequests(PriceToys.ListPrice));
        Assert.Equal(new SalesPriceRequest(A, C1, W, 8m, Main, Nov(12), Nov(20), "EUR", "EUR"), request);
    }

    [Fact]
    public void PR11_only_the_line_without_a_price_is_asked_the_explicit_one_keeps_its_price_and_no_marker()
    {
        // [SCENARIO] PR11
        var w = Pr10();

        var result = Commit(w, SalesOrder(Nov(12), SLine(W, 8m), SLine(W, 2m, 19.00m)));

        Assert.Equal(["1 WIDGET 8x20=160 toy.list-price", "2 WIDGET 2x19=38 -"], SalesLines(result).Select(Text));
        Assert.Equal(1, w.Spy[PriceToys.ListPrice]);
    }

    // ==== PR12 =============================================================================================================

    [Fact]
    public void PR12_a_quantity_break_provider_prices_by_the_line_quantity()
    {
        // [SCENARIO] PR12
        var w = Toys();
        Bind(w, SalesSlot, PriceToys.QuantityBreak);

        var hundred = Commit(w, SalesOrder(Nov(12), SLine(W, 100m)));
        var ninetyNine = Commit(w, SalesOrder(Nov(12), SLine(W, 99m)));

        Assert.Equal(["1 WIDGET 100x18=1800 toy.quantity-break"], SalesLines(hundred).Select(Text));
        Assert.Equal(["1 WIDGET 99x20=1980 toy.quantity-break"], SalesLines(ninetyNine).Select(Text));
    }

    // ==== PR16, PR17 =======================================================================================================

    [Fact]
    public void PR16_a_markup_provider_marks_up_the_built_in_answer_and_marks_the_line()
    {
        // [SCENARIO] PR16, first order: W 5 at MAIN: 12.700000 × 1.1 = 13.970000.
        var w = Toys();
        Bind(w, PurchaseSlot, PriceToys.Markup);

        var result = Commit(w, PurchaseOrder(Nov(12), lines: PLine(W, 5m)));

        Assert.Equal(["1 WIDGET 5x13.97=69.85 toy.markup"], PurchaseLines(result).Select(Text));
        Assert.Contains(BindingOf(A, PurchaseSlot) + "@1", Reads(result));
    }

    [Fact]
    public void PR16_the_purchase_request_carries_todays_stock_cost_figures_as_the_built_in_answer()
    {
        // Decisions 2 and 5: the defaulter computes the stock cost into the request; previous is the built-in answer.
        var w = Toys();
        Bind(w, PurchaseSlot, PriceToys.Markup);

        Commit(w, PurchaseOrder(Nov(12), lines: PLine(W, 5m)));

        var ask = Assert.Single(w.Spy.Asks);
        Assert.Equal(new PurchasePriceRequest(A, V1, W, 5m, Main, Nov(12), null, "EUR", "EUR", 12.700000m, 12.700000m), ask.Request);
        Assert.Equal(new PurchasePriceAnswer(12.700000m), ask.Previous);
    }

    [Fact]
    public void PR16_in_USD_the_request_has_the_base_cost_and_the_converted_cost()
    {
        var w = Toys();
        Bind(w, PurchaseSlot, PriceToys.Pass);

        var result = Commit(w, PurchaseOrder(Nov(12), V2, Usd, PLine(W, 5m)));

        var request = Assert.Single(w.Spy.PurchaseRequests(PriceToys.Pass));
        Assert.Equal((12.700000m, (decimal?)14.111111m, "USD", "EUR"), (request.StockUnitCost!.Value, request.StockUnitCostInCurrency, request.Currency, request.BaseCurrency));
        Assert.Equal(["1 WIDGET 5x14.111111=70.56 toy.pass"], PurchaseLines(result).Select(Text));
    }

    [Fact]
    public void PR16_without_stock_the_markup_gives_no_price_and_the_refusal_names_the_rule()
    {
        // [SCENARIO] PR16, second order: K 1 at SHOP has no stock, so previous is null and the refusal carries rule toy.markup.
        var w = Toys();
        Bind(w, PurchaseSlot, PriceToys.Markup);

        var result = Refused(w, PurchaseOrder(Nov(12), lines: PLine(K, 1m, location: Shop)));

        AssertPriceRequired(result, PurchasePriceRequired, 0, K, Shop, PriceToys.Markup);
        var request = Assert.Single(w.Spy.PurchaseRequests(PriceToys.Markup));
        Assert.Equal(((decimal?)null, (decimal?)null), (request.StockUnitCost, request.StockUnitCostInCurrency));
    }

    [Fact]
    public void PR17_the_marker_names_the_bound_provider_even_when_it_passed_the_built_in_answer_through()
    {
        // [SCENARIO] PR17
        var w = Toys();
        Bind(w, PurchaseSlot, PriceToys.Pass);

        var result = Commit(w, PurchaseOrder(Nov(12), lines: PLine(W, 5m)));

        Assert.Equal(["1 WIDGET 5x12.7=63.5 toy.pass"], PurchaseLines(result).Select(Text));
    }

    // ==== PR18, PR19 =======================================================================================================

    /// <summary>PR18's given: PR10 committed as SO-1, then <c>toy-price/{A}:WIDGET</c> = 21.00 (version 2).</summary>
    private static PriceWorld Pr18Given()
    {
        var w = Pr10();
        Commit(w, SalesOrder(Nov(12), SLine(W, 8m)));
        ToyPriceOf(w, W, 21.00m);
        return w;
    }

    [Fact]
    public void PR18_a_change_keeps_an_existing_lines_price_and_marker_and_prices_a_new_line_at_the_current_list()
    {
        // [SCENARIO] PR18
        var w = Pr18Given();

        var result = Commit(w, ChangeSo("SO-1", SLine(W, 9m, lineNo: 1), SLine(W, 2m)));

        Assert.Equal(["1 WIDGET 9x20=180 toy.list-price", "2 WIDGET 2x21=42 toy.list-price"], SalesLines(result).Select(Text));
        Assert.Equal(1, w.Spy[PriceToys.ListPrice]);
        Assert.Equal(2m, Assert.Single(w.Spy.SalesRequests(PriceToys.ListPrice)).Quantity);
    }

    [Fact]
    public void PR19_the_stored_price_given_again_keeps_the_marker_and_a_different_price_clears_it()
    {
        // [SCENARIO] PR19
        var w = Pr18Given();
        Commit(w, ChangeSo("SO-1", SLine(W, 9m, lineNo: 1), SLine(W, 2m)));

        var same = Commit(w, ChangeSo("SO-1", SLine(W, 9m, 20.00m, lineNo: 1), SLine(W, 2m, lineNo: 2)));
        Assert.Equal("1 WIDGET 9x20=180 toy.list-price", Text(SalesLines(same)[0]));
        Assert.Equal(0, w.Spy.AllCalls);

        var other = Commit(w, ChangeSo("SO-1", SLine(W, 9m, 22.00m, lineNo: 1), SLine(W, 2m, lineNo: 2)));
        Assert.Equal("1 WIDGET 9x22=198 -", Text(SalesLines(other)[0]));
        Assert.Equal("2 WIDGET 2x21=42 toy.list-price", Text(SalesLines(other)[1]));
        Assert.Equal(0, w.Spy.AllCalls);
    }

    // ==== PR20 =============================================================================================================

    [Fact]
    public void PR20_an_explicit_price_wins_and_a_marker_the_caller_sends_is_overwritten()
    {
        // [SCENARIO] PR20
        var w = Pr10();

        var first = Commit(w, SalesOrder(Nov(12), SLine(W, 8m, 15.00m, priceRule: PriceToys.ListPrice)));
        Assert.Equal(["1 WIDGET 8x15=120 -"], SalesLines(first).Select(Text));
        Assert.Null(PendingPrice.PriceRuleOf(Assert.Single(Assert.IsType<CreateSalesOrder>(first.Steps[0].Command).Lines)));
        Assert.Equal(0, w.Spy.AllCalls);

        var second = Commit(w, SalesOrder(Nov(12), SLine(W, 8m, 20.00m, priceRule: "acme.other")));
        Assert.Equal(["1 WIDGET 8x20=160 -"], SalesLines(second).Select(Text));
        Assert.Equal(0, w.Spy.AllCalls);

        var third = Commit(w, SalesOrder(Nov(12), SLine(W, 8m, priceRule: "acme.other")));
        Assert.Equal(["1 WIDGET 8x20=160 toy.list-price"], SalesLines(third).Select(Text));
        Assert.Equal(1, w.Spy[PriceToys.ListPrice]);
    }

    [Fact]
    public void PR20_on_purchase_too_a_sent_marker_never_survives()
    {
        // Decision 9 on the purchase side: unbound, the built-in default carries no marker whatever was sent.
        var w = Toys();

        var priced = Commit(w, PurchaseOrder(Nov(12), lines: PLine(W, 5m, 11.00m, priceRule: "acme.other")));
        var defaulted = Commit(w, PurchaseOrder(Nov(12), lines: PLine(W, 5m, priceRule: PriceToys.Markup)));

        Assert.Equal(["1 WIDGET 5x11=55 -"], PurchaseLines(priced).Select(Text));
        Assert.Equal(["1 WIDGET 5x12.7=63.5 -"], PurchaseLines(defaulted).Select(Text));
        Assert.Equal(0, w.Spy.AllCalls);
    }

    // ==== PR21 =============================================================================================================

    [Fact]
    public void PR21_a_binding_in_company_A_does_not_price_an_order_in_company_B()
    {
        // [SCENARIO] PR21: both companies have the toy price record; only A binds.
        var w = Pr10();
        AddCompanyB(w);
        ToyPriceOf(w, W, 20.00m, context: InB);

        var result = Refused(w, SalesOrder(Nov(12), SLine(W, 8m)), InB);

        AssertPriceRequired(result, SalesPriceRequired, 0, W, null, rule: null);
        Assert.Equal(0, w.Spy.AllCalls);
        Assert.Contains(BindingOf(CompanyB, SalesSlot) + "@0", Reads(result));
    }

    // ==== PR22 =============================================================================================================

    [Fact]
    public void PR22_a_changed_item_asks_again_and_a_changed_currency_asks_every_line_again()
    {
        // [SCENARIO] PR22
        var w = Pr18Given();
        Commit(w, ChangeSo("SO-1", SLine(W, 9m, lineNo: 1), SLine(W, 2m)));
        ToyPriceOf(w, K, 9.00m);

        var item = Commit(w, ChangeSo("SO-1", SLine(K, 9m, lineNo: 1), SLine(W, 2m, lineNo: 2)));
        Assert.Equal(["1 KNOB 9x9=81 toy.list-price", "2 WIDGET 2x21=42 toy.list-price"], SalesLines(item).Select(Text));
        Assert.Equal([K], w.Spy.SalesRequests(PriceToys.ListPrice).Select(r => r.ItemNo));

        var currency = Commit(w, ChangeSo("SO-1", SLine(K, 9m, lineNo: 1), SLine(W, 2m, lineNo: 2)) with { Currency = Usd });
        Assert.Equal(["1 KNOB 9x10=90 toy.list-price", "2 WIDGET 2x23.333333=46.67 toy.list-price"], SalesLines(currency).Select(Text));
        Assert.Equal(2, w.Spy[PriceToys.ListPrice]);
        Assert.All(w.Spy.SalesRequests(PriceToys.ListPrice), r => Assert.Equal((Usd, "EUR"), (r.Currency, r.BaseCurrency)));
    }

    // ==== PR23 =============================================================================================================

    [Fact]
    public void PR23_a_purchase_line_keeps_its_price_when_its_item_changes_but_loses_its_marker_and_asks_nothing()
    {
        // [SCENARIO] PR23: PR16's PO-1 (W 5 × 13.970000, toy.markup); line 1 becomes K without a price.
        var w = Toys();
        Bind(w, PurchaseSlot, PriceToys.Markup);
        Commit(w, PurchaseOrder(Nov(12), lines: PLine(W, 5m)));

        var result = Commit(w, Change("PO-1", PLine(K, 5m, lineNo: 1)));

        Assert.Equal(["1 KNOB 5x13.97=69.85 -"], PurchaseLines(result).Select(Text));
        Assert.Equal(0, w.Spy.AllCalls);
    }

    [Fact]
    public void Decision_9_a_purchase_line_unchanged_keeps_its_marker_after_the_binding_changed()
    {
        // Known limits: a case (a) line keeps its stored marker after the binding changes, because it is not asked again.
        var w = Toys();
        Bind(w, PurchaseSlot, PriceToys.Markup);
        Commit(w, PurchaseOrder(Nov(12), lines: PLine(W, 5m)));
        Bind(w, PurchaseSlot, PriceToys.Pass);

        var result = Commit(w, Change("PO-1", PLine(W, 6m, lineNo: 1)));

        Assert.Equal(["1 WIDGET 6x13.97=83.82 toy.markup"], PurchaseLines(result).Select(Text));
        Assert.Equal(0, w.Spy.AllCalls);
    }

    [Fact]
    public void Decision_9_a_purchase_line_loses_its_marker_when_the_order_currency_changes()
    {
        // Model, case (a): the stored priceRule is cleared when the item or the order currency changed.
        var w = Toys();
        Bind(w, PurchaseSlot, PriceToys.Markup);
        Commit(w, PurchaseOrder(Nov(12), V2, lines: PLine(W, 5m)));

        var result = Commit(w, Change("PO-1", PLine(W, 5m, lineNo: 1)) with { Currency = Usd });

        Assert.Equal(["1 WIDGET 5x13.97=69.85 -"], PurchaseLines(result).Select(Text));
    }

    [Fact]
    public async Task Decision_9_the_read_rows_show_the_marker()
    {
        // Model: SalesOrderLineView and PurchaseOrderLineView gain PriceRule (null when unset).
        var w = Pr10();
        Commit(w, SalesOrder(Nov(12), SLine(W, 8m), SLine(W, 1m, 5.00m)));
        Bind(w, PurchaseSlot, PriceToys.Markup);
        Commit(w, PurchaseOrder(Nov(12), lines: PLine(W, 5m)));

        var sales = await SalesOrderOf(w.Kernel, "SO-1");
        var purchase = await OrderView(w.Kernel, "PO-1");

        Assert.Equal(new string?[] { PriceToys.ListPrice, null }, sales.Lines.OrderBy(l => l.LineNo).Select(l => PendingPrice.PriceRuleOf(l)));
        Assert.Equal(new string?[] { PriceToys.Markup }, purchase.Lines.Select(l => PendingPrice.PriceRuleOf(l)));
    }
}
