using NewDay.Kernel;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.PriceRules.PriceKit;

namespace NewDay.Modules.Orders.Tests.PriceRules;

/// <summary>
/// docs/specs/price-rules.md "Model, The slots": the two decision rules Orders declares (decision 1, PR1 on the catalog),
/// their records (decisions 5–7), the built-in rules (decisions 2 and 3) and the check (both slots), pure, through
/// <c>OrderSlots.SalesPrice</c> and <c>OrderSlots.PurchasePrice</c>. The System page and the generated contracts (PR1,
/// PR2) are in NewDay.Contracts.Tests (PriceRulesContractTests).
/// </summary>
public sealed class PriceSlotTests
{
    private static readonly Guid Customer = Guid.NewGuid();

    private static SalesPriceRequest Sales(decimal quantity = 8m, string currency = "EUR") =>
        new(A, Customer, W, quantity, Main, Nov(12), null, currency, "EUR");

    private static PurchasePriceRequest Purchase(decimal? cost, decimal? inCurrency, string currency = "EUR") =>
        new(A, V1, W, 5m, Main, Nov(12), null, currency, "EUR", cost, inCurrency);

    // ==== the slots ====================================================================================================

    [Fact]
    public void PR1_both_slots_are_chained_and_named_as_the_spec()
    {
        Assert.Equal((SalesSlot, SlotMode.Chained), (PendingPrice.SalesPrice.Name, PendingPrice.SalesPrice.Mode));
        Assert.Equal((PurchaseSlot, SlotMode.Chained), (PendingPrice.PurchasePrice.Name, PendingPrice.PurchasePrice.Mode));
    }

    [Theory]
    [InlineData(SalesSlot)]
    [InlineData(PurchaseSlot)]
    public void PR1_orders_declares_each_slot_a_decision_rule_with_contract_named_records(string slot)
    {
        // [SCENARIO] PR1 (catalog half): module orders; G-PRICE has no binding record, so it is answered by the built-in rule.
        var catalog = ModuleCatalog.Build(TestModules());

        var described = catalog.DescribeSlot(slot);
        Assert.NotNull(described);
        Assert.Equal((SlotMode.Chained, true), (described.Mode, described.IsRule));
        Assert.Empty(described.RuleProviders);
        var declared = Assert.Single(catalog.DecisionRules, r => r.Point.Code == slot);
        Assert.Equal(OrdersModule.ModuleName, declared.Module);
        Assert.Equal(slot + "-request", ContractNameAttribute.Of(declared.RequestType));
        Assert.Equal(slot + "-result", ContractNameAttribute.Of(declared.ResultType));
    }

    [Fact]
    public void PR1_with_G_TOY_PRICE_the_catalog_lists_the_toy_providers_per_slot()
    {
        // G-TOY-PRICE: toy.list-price is registered on both slots, one name per slot.
        var catalog = ModuleCatalog.Build(PriceModules(new PriceSpy()));

        Assert.Equal(
            PriceToys.SalesProviders.Select(p => p.Name).Order(StringComparer.Ordinal),
            catalog.DescribeSlot(SalesSlot)!.RuleProviders.Order(StringComparer.Ordinal));
        Assert.Equal(
            PriceToys.PurchaseProviders.Select(p => p.Name).Order(StringComparer.Ordinal),
            catalog.DescribeSlot(PurchaseSlot)!.RuleProviders.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Decision_5_the_requests_carry_exactly_the_spec_members_and_nothing_personal()
    {
        // The customer's name, a unit or a cost on the sales side are not in the request.
        static string[] Members(Type t) => [.. t.GetProperties().Select(p => p.Name).Where(n => n != "EqualityContract").Order(StringComparer.Ordinal)];

        Assert.Equal(
            ["BaseCurrency", "Company", "Currency", "CustomerId", "ItemNo", "LocationCode", "OrderDate", "Quantity", "RequestedDate"],
            Members(typeof(SalesPriceRequest)));
        Assert.Equal(
            ["BaseCurrency", "Company", "Currency", "ExpectedDate", "ItemNo", "LocationCode", "OrderDate", "Quantity", "StockUnitCost", "StockUnitCostInCurrency", "VendorId"],
            Members(typeof(PurchasePriceRequest)));
        Assert.Equal(["UnitPrice"], Members(typeof(SalesPriceAnswer)));
        Assert.Equal(["UnitPrice"], Members(typeof(PurchasePriceAnswer)));
        Assert.True(typeof(IRuleRequest).IsAssignableFrom(typeof(SalesPriceRequest)));
        Assert.True(typeof(IRuleRequest).IsAssignableFrom(typeof(PurchasePriceRequest)));
    }

    // ==== the built-in rules ===========================================================================================

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public void Decision_3_the_built_in_sales_rule_gives_no_price(int quantity)
    {
        Assert.Null(PendingPrice.SalesPrice.Initial(Sales(quantity)).UnitPrice);
        Assert.Null(PendingPrice.SalesPrice.Initial(Sales(quantity, "USD")).UnitPrice);
    }

    [Theory]
    [InlineData("12.7", "12.7", "12.7")]
    [InlineData("12.7", "14.111111", "14.111111")]
    [InlineData("12.7", null, null)]
    [InlineData(null, null, null)]
    public void Decision_2_the_built_in_purchase_rule_is_the_stock_cost_in_the_order_currency(string? cost, string? inCurrency, string? expected)
    {
        // The defaulter computes the figures into the request; the built-in only passes StockUnitCostInCurrency through.
        var request = Purchase(cost is null ? null : Dec(cost), inCurrency is null ? null : Dec(inCurrency), inCurrency == "14.111111" ? "USD" : "EUR");

        Assert.Equal(expected is null ? null : Dec(expected), PendingPrice.PurchasePrice.Initial(request).UnitPrice);
    }

    [Fact]
    public void Decision_2_the_built_in_purchase_rule_ignores_the_base_currency_cost_when_no_rate_converted_it()
    {
        // A USD order without a rate: the cost is known in EUR, but the built-in answers no price (not the EUR figure).
        Assert.Null(PendingPrice.PurchasePrice.Initial(Purchase(12.700000m, null, "USD")).UnitPrice);
    }

    // ==== the check ====================================================================================================

    public static TheoryData<string?, string?> CheckCases() => new()
    {
        { null, null },
        { "0", null },
        { "20", null },
        { "20.123456", null },
        { "20.1000000", null }, // trailing zeros do not count
        { "20.000000000", null },
        { "-1", "The unit price must be 0 or more." },
        { "-0.000001", "The unit price must be 0 or more." },
        { "-1.1234567", "The unit price must be 0 or more." }, // the first failure is the problem
        { "20.1234567", "The unit price may have at most 6 decimals." },
        { "0.0000001", "The unit price may have at most 6 decimals." },
    };

    [Theory]
    [MemberData(nameof(CheckCases))]
    public void Check_sales_refuses_a_negative_price_then_more_than_6_decimals_and_passes_null(string? price, string? problem)
    {
        var answer = new SalesPriceAnswer(price is null ? null : Dec(price));
        Assert.Equal(problem, PendingPrice.SalesPrice.Check(Sales(), answer));
    }

    [Theory]
    [MemberData(nameof(CheckCases))]
    public void Check_purchase_is_the_same_check(string? price, string? problem)
    {
        var answer = new PurchasePriceAnswer(price is null ? null : Dec(price));
        Assert.Equal(problem, PendingPrice.PurchasePrice.Check(Purchase(12.7m, 12.7m), answer));
    }

    [Fact]
    public void Check_does_not_round_a_valid_answer()
    {
        // Decision 6: the check refuses, it never rounds; the slot has no hidden rounding a provider could rely on.
        Assert.NotNull(PendingPrice.SalesPrice.Check(Sales(), new SalesPriceAnswer(13.9700001m)));
        Assert.Null(PendingPrice.SalesPrice.Check(Sales(), new SalesPriceAnswer(13.970001m)));
    }
}
