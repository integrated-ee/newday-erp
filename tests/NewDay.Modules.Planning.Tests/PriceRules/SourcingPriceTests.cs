using NewDay.Kernel;
using NewDay.Modules.Orders;
using NewDay.Modules.Orders.Tests.PriceRules;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.PriceRules.PriceKit;
using static NewDay.Modules.Planning.Tests.PriceRules.PlanningPriceKit;

namespace NewDay.Modules.Planning.Tests.PriceRules;

/// <summary>
/// docs/specs/price-rules.md, the named provider <c>planning.sourcing-price</c> (Model, <i>planning.sourcing-price
/// (Planning)</i>; decisions 2 and 9): PR13–PR15, PR48, PR49, the catalog half of PR1 for Planning, and the blocked
/// version. G-PRICE with Planning installed (<see cref="PlanningPriceKit"/>); P binds <c>purchase.price</c> to it. The
/// orders are hand-made <c>purchase.create-order</c> commands (no acceptance).
/// </summary>
public sealed class SourcingPriceTests
{
    /// <summary>PR13's given: G-PRICE with Planning, <c>purchase.price</c> bound to <c>planning.sourcing-price</c>.</summary>
    private static PriceWorld Pr13(params Command[] more)
    {
        var w = PlanningWorld(toys: false, more);
        Bind(w, PurchaseSlot, SourcingPrice);
        return w;
    }

    private static string Sourcing(string item, Guid vendor, long version) => $"{PlanningStreams.Sourcing(A, item, vendor)}@{version}";

    private static PurchaseOrderLine OnlyLine(ExecutionResult result) => Assert.Single(PurchaseLines(result));

    // ==== the catalog ===================================================================================================

    [Fact]
    public void PR1_planning_registers_sourcing_price_on_purchase_price_and_nothing_on_sales_price()
    {
        // [SCENARIO] PR1 (catalog, Planning half): purchase.price lists planning.sourcing-price (module planning);
        // sales.price lists none. It is a named provider, not the default (no binding: the built-in answers, PR3).
        var catalog = ModuleCatalog.Build(PriceModules(new PriceSpy(), toys: false, PlanningModules()));

        var purchase = catalog.DescribeSlot(PurchaseSlot);
        var sales = catalog.DescribeSlot(SalesSlot);
        Assert.NotNull(purchase);
        Assert.NotNull(sales);
        Assert.Equal([SourcingPrice], purchase.RuleProviders);
        Assert.Empty(sales.RuleProviders);
        var rule = Assert.Single(catalog.DecisionRules, r => r.Point.Code == PurchaseSlot);
        var provider = Assert.Single(rule.Providers);
        Assert.Equal((PlanningModule.ModuleName, SourcingPrice), (provider.Module, provider.Definition.Name));
        Assert.Equal("Sourcing price", provider.Definition.Title["en"]);
        Assert.Equal("Hankeallika hind", provider.Definition.Title["et"]);
        Assert.Equal(
            "The vendor's sourcing price valid on the order date, converted to the order currency; otherwise the built-in price.",
            provider.Definition.Description["en"]);
        Assert.Equal(
            "Tellimuse kuupäeval kehtiv hankija hankeallika hind tellimuse valuutas; muul juhul sisseehitatud reegli hind.",
            provider.Definition.Description["et"]);
    }

    [Fact]
    public void PR3_with_Planning_installed_and_no_binding_a_hand_made_order_still_takes_the_stock_cost()
    {
        // Planning installed changes nothing for an unbound company: sourcing (11.80) is not the default; the built-in
        // gives the stock cost, and the order reads no sourcing.
        var w = PlanningWorld(toys: false);

        var result = Commit(w, PurchaseOrder(Nov(12), V1, null, PLine(W, 5m)));

        Assert.Equal("1 WIDGET 5x12.7=63.5 -", Text(OnlyLine(result)));
        Assert.DoesNotContain(ReadStreams(result), s => s.StartsWith("planning-sourcing/", StringComparison.Ordinal));
        Assert.Contains($"{BindingOf(A, PurchaseSlot)}@0", Reads(result));
    }

    // ==== PR13–PR15 ======================================================================================================

    [Fact]
    public void PR13_the_sourcing_version_valid_on_the_order_date_prices_the_line()
    {
        // [SCENARIO] PR13
        var w = Pr13();

        var on12 = Commit(w, PurchaseOrder(Nov(12), V1, null, PLine(W, 5m)));
        var on21 = Commit(w, PurchaseOrder(Nov(21), V1, null, PLine(W, 5m)));

        var line12 = OnlyLine(on12);
        Assert.Equal((11.800000m, 59.00m, SourcingPrice), (line12.UnitPrice, line12.Amount, PendingPrice.PriceRuleOf(line12)));
        var line21 = OnlyLine(on21);
        Assert.Equal((12.100000m, 60.50m, SourcingPrice), (line21.UnitPrice, line21.Amount, PendingPrice.PriceRuleOf(line21)));
        Assert.Contains(Sourcing(W, V1, 2), Reads(on12));
        Assert.Contains($"{BindingOf(A, PurchaseSlot)}@1", Reads(on12));
        Assert.Contains(Sourcing(W, V1, 2), Reads(on21));
    }

    [Fact]
    public void PR13_the_decided_command_carries_the_price_and_the_marker()
    {
        var w = Pr13();
        var order = PurchaseOrder(Nov(12), V1, null, PLine(W, 5m));

        Commit(w, order);

        var decided = Assert.IsType<CreatePurchaseOrder>(AuditOf(w.Kernel, order.CommandId).Command);
        var line = Assert.Single(decided.Lines);
        Assert.Equal((11.800000m, SourcingPrice), (line.UnitPrice, PendingPrice.PriceRuleOf(line)));
    }

    [Fact]
    public void PR14_an_item_without_sourcing_passes_the_built_in_answer_through_with_the_providers_marker()
    {
        // [SCENARIO] PR14
        var w = Pr13();

        var result = Commit(w, PurchaseOrder(Nov(12), V1, null, PLine(K, 2m)));

        var line = OnlyLine(result);
        Assert.Equal((7.500000m, 15.00m, SourcingPrice), (line.UnitPrice, line.Amount, PendingPrice.PriceRuleOf(line)));
        Assert.Contains(Sourcing(K, V1, 0), Reads(result));
    }

    [Fact]
    public void PR15_no_sourcing_and_no_stock_is_refused_naming_the_rule()
    {
        // [SCENARIO] PR15
        var w = Pr13();

        var result = Refused(w, PurchaseOrder(Nov(12), V1, null, PLine(K, 2m, location: Shop)));

        AssertPriceRequired(result, PurchasePriceRequired, 0, K, Shop, SourcingPrice);
        Assert.Single(result.Errors);
    }

    // ==== PR48, PR49: currencies ========================================================================================

    [Theory]
    [InlineData("V2", "USD", "13", "65")]
    [InlineData("V2", "EUR", "11.7", "58.5")]
    [InlineData("V1", "USD", "13.111111", "65.56")]
    public void PR48_the_sourcing_price_is_converted_from_the_versions_currency_to_the_orders(string vendor, string currency, string price, string amount)
    {
        // [SCENARIO] PR48: V2 USD 13.00 as is; V2 EUR 13.00 × 0.900000; V1 USD 11.80 ÷ 0.900000 (round6). The provider prices
        // the vendor on the order, whichever planning would choose.
        var w = Pr13();
        var vendorId = vendor == "V1" ? V1 : V2;

        var result = Commit(w, PurchaseOrder(Nov(12), vendorId, currency, PLine(W, 5m)));

        Assert.Equal($"1 WIDGET 5x{price}={amount} {SourcingPrice}", Text(OnlyLine(result)));
        Assert.Contains(Sourcing(W, vendorId, vendor == "V1" ? 2 : 1), Reads(result));
    }

    [Fact]
    public void PR49_without_a_rate_on_the_order_date_the_provider_answers_previous_the_built_in_price()
    {
        // [SCENARIO] PR49: 5 Nov, V2 in EUR: the version is 13.00 USD, and USD has no rate before 10 Nov.
        var w = Pr13();

        var result = Commit(w, PurchaseOrder(Nov(5), V2, "EUR", PLine(W, 5m)));

        Assert.Equal($"1 WIDGET 5x12.7=63.5 {SourcingPrice}", Text(OnlyLine(result)));
    }

    [Fact]
    public void A_version_valid_later_than_the_order_date_is_not_used()
    {
        // Version: the latest ValidFrom <= OrderDate. On 31 Oct no version of W/V1 is valid yet: previous (12.70).
        var w = Pr13();

        var result = Commit(w, PurchaseOrder(new DateOnly(2026, 10, 31), V1, null, PLine(W, 5m)));

        Assert.Equal($"1 WIDGET 5x12.7=63.5 {SourcingPrice}", Text(OnlyLine(result)));
    }

    [Fact]
    public void A_blocked_version_answers_previous_and_a_later_unblocked_one_still_prices()
    {
        // "When there is no version, or that version is blocked, the answer is previous." A blocked 9.99 version from 25 Nov
        // (versions are appended in date order) is the one valid on 26 Nov, so the built-in 12.70 answers, not 9.99 and not
        // the earlier 12.10; on 21 Nov the 20 Nov version (12.10) is still the valid one.
        var w = Pr13(new SetSourcing(Id(), W, V1, Nov(25), 9.99m, "EUR", Blocked: true));

        var on26 = Commit(w, PurchaseOrder(Nov(26), V1, null, PLine(W, 5m)));
        var on21 = Commit(w, PurchaseOrder(Nov(21), V1, null, PLine(W, 5m)));

        Assert.Equal($"1 WIDGET 5x12.7=63.5 {SourcingPrice}", Text(OnlyLine(on26)));
        Assert.Equal($"1 WIDGET 5x12.1=60.5 {SourcingPrice}", Text(OnlyLine(on21)));
        Assert.Contains(Sourcing(W, V1, 3), Reads(on26));
    }

    [Fact]
    public void An_explicit_price_wins_over_the_sourcing_provider_and_reads_no_sourcing()
    {
        var w = Pr13();

        var result = Commit(w, PurchaseOrder(Nov(12), V1, null, PLine(W, 5m, 9.00m)));

        Assert.Equal("1 WIDGET 5x9=45 -", Text(OnlyLine(result)));
        Assert.DoesNotContain(ReadStreams(result), s => s.StartsWith("planning-sourcing/", StringComparison.Ordinal));
        Assert.DoesNotContain(ReadStreams(result), s => s == BindingOf(A, PurchaseSlot));
    }
}
