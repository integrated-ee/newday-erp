using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.PriceRules.PriceKit;
using static NewDay.Modules.Orders.Tests.SalesOrdersTestData;

namespace NewDay.Modules.Orders.Tests.PriceRules;

/// <summary>
/// docs/specs/price-rules.md §4 "Refusals" (PR25–PR30), §5 "An uninstalled provider" (PR31, PR32; PR33–PR36 involve
/// a planning acceptance and are in NewDay.Modules.Planning.Tests) and PR58 (an agent may not bind). Every refusal is
/// simulated first and must write nothing and draw no number (<see cref="PriceKit.Refused"/>).
/// </summary>
public sealed class PriceRefusalTests
{
    /// <summary>G-PRICE with G-TOY-PRICE, <c>sales.price</c> bound to <paramref name="provider"/>, and the toy list price of W = 20.00 EUR.</summary>
    private static PriceWorld BoundTo(string provider)
    {
        var w = Toys();
        Bind(w, SalesSlot, provider);
        ToyPriceOf(w, W, 20.00m);
        return w;
    }

    private static CreateSalesOrder Pr10Order() => SalesOrder(Nov(12), SLine(W, 8m));

    [Fact]
    public void PR25_a_negative_answer_is_refused_rule_result_invalid_for_the_whole_command()
    {
        // [SCENARIO] PR25
        var w = BoundTo(PriceToys.Negative);

        var result = Refused(w, Pr10Order());

        var error = AssertRuleRefusal(result, RuleResultInvalid, SalesSlot, PriceToys.Negative);
        Assert.Equal("The unit price must be 0 or more.", ArgOf(error, "problem"));
        Assert.Equal("rule-result-valid", error.Rule);
        Assert.Equal("rule-binding.set", error.Suggestion?.Command);
        Assert.Equal(0L, w.Kernel.LastSequence(A, SalesOrderSeries));
    }

    [Fact]
    public void PR26_an_answer_with_seven_decimals_is_refused_and_never_rounded()
    {
        // [SCENARIO] PR26
        var w = BoundTo(PriceToys.SevenDecimals);

        var result = Refused(w, Pr10Order());

        var error = AssertRuleRefusal(result, RuleResultInvalid, SalesSlot, PriceToys.SevenDecimals);
        Assert.Equal("The unit price may have at most 6 decimals.", ArgOf(error, "problem"));
    }

    [Fact]
    public void PR27_a_provider_that_answers_null_leads_to_the_unit_price_refusal_naming_the_rule()
    {
        // [SCENARIO] PR27: null passes the check; the handler refuses with arg rule = the line's priceRule.
        var w = BoundTo(PriceToys.None);

        var result = Refused(w, Pr10Order());

        var error = AssertPriceRequired(result, SalesPriceRequired, 0, W, null, PriceToys.None);
        // Erratum PRE2: the sales text with the rule.
        Assert.Equal("Give a unit price for WIDGET: the price rule toy.none gave none.", error.Message);
        Assert.DoesNotContain(result.Errors, e => e.Code.StartsWith("kernel.", StringComparison.Ordinal));
    }

    [Fact]
    public void PR28_a_throwing_provider_is_refused_provider_failed_without_its_exception_text()
    {
        // [SCENARIO] PR28 (RBE8: the exception's text is not in the refusal)
        var w = BoundTo(PriceToys.Throws);

        var result = Refused(w, Pr10Order());

        var error = AssertRuleRefusal(result, RuleProviderFailed, SalesSlot, PriceToys.Throws);
        Assert.Equal("provider-total", error.Rule);
        Assert.DoesNotContain(PriceToys.ThrowSecret, Json(result.Errors), StringComparison.Ordinal);
        Assert.Equal(1, w.Spy[PriceToys.Throws]);
    }

    [Fact]
    public void PR29_one_invalid_line_refuses_the_whole_command_and_the_valid_line_is_not_committed()
    {
        // [SCENARIO] PR29: line 1 W is valid at 20.00; line 2 K answers −5 EUR.
        var w = BoundTo(PriceToys.ListPrice);
        ToyPriceOf(w, K, -5m);

        var result = Refused(w, SalesOrder(Nov(12), SLine(W, 8m), SLine(K, 1m)));

        var error = AssertRuleRefusal(result, RuleResultInvalid, SalesSlot, PriceToys.ListPrice);
        Assert.Equal("The unit price must be 0 or more.", ArgOf(error, "problem"));
        Assert.DoesNotContain(w.Kernel.Log, e => e.Event is SalesOrderCreated);
    }

    [Fact]
    public void PR30_a_zero_answer_is_a_valid_price()
    {
        // [SCENARIO] PR30
        var w = Toys();
        Bind(w, PurchaseSlot, PriceToys.Zero);

        var result = Commit(w, PurchaseOrder(Nov(12), lines: PLine(W, 5m)));

        Assert.Equal(["1 WIDGET 5x0=0 toy.zero"], PurchaseLines(result).Select(Text));
        Assert.Equal((0.000000m, 0.00m), (PurchaseLines(result)[0].UnitPrice, PurchaseLines(result)[0].Amount));
    }

    [Fact]
    public void Decision_7_a_provider_without_a_rate_answers_previous_never_a_guess()
    {
        // Decision 7: toy.list-price's record is in USD; on 5 Nov there is no USD rate, so it answers previous, which on
        // purchase.price is the built-in stock cost (EUR order, no rate needed), still marked with the bound provider.
        var w = Toys();
        Bind(w, PurchaseSlot, PriceToys.ListPrice);
        ToyPriceOf(w, W, 11.00m, Usd);

        var result = Commit(w, PurchaseOrder(Nov(5), lines: PLine(W, 5m)));

        Assert.Equal(["1 WIDGET 5x12.7=63.5 toy.list-price"], PurchaseLines(result).Select(Text));
    }

    // ==== PR31, PR32 =======================================================================================================

    /// <summary>PR10's state on a kernel whose catalog was rebuilt without <c>toy.prices</c>.</summary>
    private static PriceWorld Uninstalled()
    {
        var w = Pr10();
        var kernel = w.Kernel.Replay(ModuleCatalog.Build(PriceModules(w.Spy, toys: false)));
        return new PriceWorld(kernel, w.Spy);
    }

    [Fact]
    public void PR31_a_binding_to_an_uninstalled_provider_refuses_a_line_without_a_price_and_never_falls_back()
    {
        // [SCENARIO] PR31, first order.
        var w = Uninstalled();

        var result = Refused(w, Pr10Order());

        var error = AssertRuleRefusal(result, RuleProviderMissing, SalesSlot, PriceToys.ListPrice);
        Assert.Equal("bound-provider-installed", error.Rule);
        Assert.Equal("rule-binding.set", error.Suggestion?.Command);
        Assert.DoesNotContain(result.Errors, e => e.Code == SalesPriceRequired);
    }

    [Fact]
    public void PR31_an_order_whose_lines_all_have_prices_still_commits()
    {
        // [SCENARIO] PR31, second order: the rule is not asked, so the missing provider does not block it.
        var w = Uninstalled();

        var result = Commit(w, SalesOrder(Nov(12), SLine(W, 8m, 20.00m)));

        Assert.Equal(["1 WIDGET 8x20=160 -"], SalesLines(result).Select(Text));
        Assert.DoesNotContain(ReadStreams(result), s => s.StartsWith(RuleBindings.Category + "/", StringComparison.Ordinal) && !s.EndsWith(":" + KernelSlots.SeriesChoice.Name, StringComparison.Ordinal)); // #549 RDN80: numbering reads its own binding
    }

    [Fact]
    public void PR32_binding_back_to_built_in_commits_and_the_order_is_refused_without_a_rule_arg()
    {
        // [SCENARIO] PR32
        var w = Uninstalled();
        Commit(w, new SetRuleBinding(Id(), SalesSlot, RuleBindings.BuiltIn));

        var result = Refused(w, Pr10Order());

        AssertPriceRequired(result, SalesPriceRequired, 0, W, null, rule: null);
        Assert.Contains(BindingOf(A, SalesSlot) + "@2", Reads(result));
    }

    [Fact]
    public void Decision_9_a_built_in_binding_is_no_marker()
    {
        // "When the company's binding names a provider other than built-in": a built-in binding prices like no binding.
        // Binding built-in with no record saves nothing (rule-bindings decision 5), so the read stays at version 0; a
        // binding set to a provider and back to built-in is version 2, and still gives no marker.
        var w = Toys();
        Bind(w, PurchaseSlot, RuleBindings.BuiltIn);

        var result = Commit(w, PurchaseOrder(Nov(12), lines: PLine(W, 5m)));

        Assert.Equal(["1 WIDGET 5x12.7=63.5 -"], PurchaseLines(result).Select(Text));
        Assert.Contains(BindingOf(A, PurchaseSlot) + "@0", Reads(result));
        Assert.Equal(0, w.Spy.AllCalls);

        Bind(w, PurchaseSlot, PriceToys.Markup);
        Bind(w, PurchaseSlot, RuleBindings.BuiltIn);

        var back = Commit(w, PurchaseOrder(Nov(12), lines: PLine(W, 5m)));

        Assert.Equal(["1 WIDGET 5x12.7=63.5 -"], PurchaseLines(back).Select(Text));
        Assert.Contains(BindingOf(A, PurchaseSlot) + "@2", Reads(back));
        Assert.Equal(0, w.Spy.AllCalls);
    }

    // ==== PR58 =============================================================================================================

    [Fact]
    public void PR58_an_agent_may_not_bind_a_price_rule()
    {
        // [SCENARIO] PR58 (RB30)
        var w = Toys();

        var result = Refused(w, new SetRuleBinding(Id(), SalesSlot, PriceToys.ListPrice), TestContexts.AgentForUser);

        Assert.Contains(result.Errors, e => e.Code == RuleBindingErrorCodes.NeedsPerson);
        Assert.Equal(0L, w.Kernel.Load(RuleBindings.RecordOf(A, SalesSlot)).Version);
    }
}
