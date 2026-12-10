using NewDay.Modules.Finance;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.PriceRules.PriceKit;

namespace NewDay.Modules.Orders.Tests.PriceRules;

/// <summary>
/// docs/specs/price-rules.md §7 "Multi-currency": PR45–PR47 (decision 7: the provider converts, the answer is in the
/// order currency, a failed lookup is <c>previous</c>, never a guess). PR48 and PR49 bind <c>planning.sourcing-price</c>
/// and are in NewDay.Modules.Planning.Tests.
/// </summary>
public sealed class PriceCurrencyTests
{
    [Fact]
    public void PR45_a_EUR_list_price_on_a_USD_order_is_converted_at_the_order_dates_rate()
    {
        // [SCENARIO] PR45: 20.00 × 1 ÷ 0.900000 = 22.222222 (round6), amount 177.78 USD.
        var w = Pr10();

        var result = Commit(w, SalesOrderIn(Usd, Nov(12), SLine(W, 8m)));

        Assert.Equal(["1 WIDGET 8x22.222222=177.78 toy.list-price"], SalesLines(result).Select(Text));
        Assert.Equal(Usd, Assert.Single(result.Events.Select(e => e.Event).OfType<SalesOrderCreated>()).Currency);
        Assert.Contains(FinanceStreams.Currency(A, Usd).ToString(), ReadStreams(result));
        Assert.Equal((Usd, "EUR"), (w.Spy.SalesRequests(PriceToys.ListPrice)[0].Currency, w.Spy.SalesRequests(PriceToys.ListPrice)[0].BaseCurrency));
    }

    [Fact]
    public void PR46_a_USD_list_price_on_a_EUR_order_uses_the_rate_valid_on_the_order_date()
    {
        // [SCENARIO] PR46: 25.00 × 0.920000 (from 20 Nov) = 23.000000, amount 184.00.
        var w = Toys();
        Bind(w, SalesSlot, PriceToys.ListPrice);
        ToyPriceOf(w, W, 25.00m, Usd);

        var result = Commit(w, SalesOrder(Nov(25), SLine(W, 8m)));

        Assert.Equal(["1 WIDGET 8x23=184 toy.list-price"], SalesLines(result).Select(Text));
    }

    [Fact]
    public void PR46_before_the_second_rate_the_first_applies()
    {
        // The same record on 12 Nov: 25.00 × 0.900000 = 22.500000, amount 180.00.
        var w = Toys();
        Bind(w, SalesSlot, PriceToys.ListPrice);
        ToyPriceOf(w, W, 25.00m, Usd);

        var result = Commit(w, SalesOrder(Nov(12), SLine(W, 8m)));

        Assert.Equal(["1 WIDGET 8x22.5=180 toy.list-price"], SalesLines(result).Select(Text));
    }

    [Fact]
    public void PR47_without_a_rate_the_provider_answers_previous_and_the_line_is_refused_naming_the_rule()
    {
        // [SCENARIO] PR47: dated 5 Nov, no USD rate before 10 Nov.
        var w = Toys();
        Bind(w, SalesSlot, PriceToys.ListPrice);
        ToyPriceOf(w, W, 25.00m, Usd);

        var result = Refused(w, SalesOrder(Nov(5), SLine(W, 8m)));

        AssertPriceRequired(result, SalesPriceRequired, 0, W, null, PriceToys.ListPrice);
        Assert.Equal(1, w.Spy[PriceToys.ListPrice]);
    }

    [Fact]
    public void Decision_7_the_request_currency_is_the_trimmed_order_currency_or_the_base_currency()
    {
        // Model, Request members: the currency "as the handler resolves it (given, trimmed; ... else the base currency)".
        var w = Pr10();

        Commit(w, SalesOrderIn(" USD ", Nov(12), SLine(W, 1m)));
        var given = Assert.Single(w.Spy.SalesRequests(PriceToys.ListPrice)).Currency;
        Commit(w, SalesOrder(Nov(12), SLine(W, 1m)));
        var left = Assert.Single(w.Spy.SalesRequests(PriceToys.ListPrice)).Currency;

        Assert.Equal((Usd, "EUR"), (given, left));
    }
}
