using NewDay.Kernel;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.PriceRules.PriceKit;

namespace NewDay.Modules.Orders.Tests.PriceRules;

/// <summary>
/// The test's own model of docs/specs/price-rules.md for one company on G-PRICE with G-TOY-PRICE: the bindings, the toy
/// price records, the stock costs and rates of the givens, and the orders as committed. <see cref="Expect"/> says, from
/// the spec alone, what an order command must decide: each line's price, amount and marker (cases a, b, c of <i>Model</i>),
/// or the refusal (decision 8), and which rule streams its read set must hold (PR106). The property tests compare the
/// kernel with it (PR100–PR103, PR106).
/// </summary>
public sealed class PriceModel
{
    /// <summary>A line as the model keeps it.</summary>
    public sealed record Line(int LineNo, string Item, string Location, decimal Quantity, decimal Price, string? Marker);

    /// <summary>An order as the model keeps it.</summary>
    public sealed record Order(string No, bool Sales, Guid Party, DateOnly Date, string Currency, IReadOnlyList<Line> Lines);

    /// <summary>A line of a command as the generator built it.</summary>
    public sealed record Given(int? LineNo, string Item, string? Location, decimal Quantity, decimal? Price, string? Marker);

    /// <summary>What a command must decide.</summary>
    /// <param name="Lines">The committed lines as <c>lineNo item quantity×price=amount marker</c>, or null for a refusal.</param>
    /// <param name="Refusal">The expected codes (with field) of the refusal; empty for a commit.</param>
    /// <param name="Asked">The items of the lines the rule must be asked for, in line order.</param>
    /// <param name="KernelRefusal">The kernel code of a provider failure, or null.</param>
    public sealed record Expectation(string[]? Lines, string[] Refusal, string[] Asked, string? KernelRefusal, string? Bound);

    public Dictionary<string, string> Binding { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, long> BindingVersion { get; } = new(StringComparer.Ordinal) { [SalesSlot] = 0, [PurchaseSlot] = 0 };

    public Dictionary<string, (decimal Price, string Currency)> ToyPrices { get; } = new(StringComparer.Ordinal);

    public List<Order> Orders { get; } = [];

    /// <summary>The bound provider of a slot, or null for none or <c>built-in</c>.</summary>
    public string? Bound(string slot) => Binding.TryGetValue(slot, out var p) && p != RuleBindings.BuiltIn ? p : null;

    /// <summary>Base per unit of <paramref name="currency"/> on <paramref name="date"/> (the givens: USD 0.9 from 10 Nov, 0.92 from 20 Nov), or null.</summary>
    public static decimal? Rate(string currency, DateOnly date) => currency switch
    {
        "EUR" => 1m,
        Usd when date >= Nov(20) => 0.920000m,
        Usd when date >= Nov(10) => 0.900000m,
        _ => null,
    };

    /// <summary>The stock unit cost in the base currency at a location (W/MAIN 190.50 / 15, K/MAIN 30.00 / 4), or null.</summary>
    public static decimal? StockCost(string item, string location) => (item, location) switch
    {
        (W, Main) => 12.700000m,
        (K, Main) => 7.500000m,
        _ => null,
    };

    public static decimal Round6(decimal x) => decimal.Round(x, 6, MidpointRounding.AwayFromZero);

    public static decimal Round2(decimal x) => decimal.Round(x, 2, MidpointRounding.AwayFromZero);

    private static int Decimals(decimal value)
    {
        var n = value / 1.000000000000000000000000000000000m;
        return (decimal.GetBits(n)[3] >> 16) & 0xFF;
    }

    /// <summary>One provider answer: a price, none, or a kernel refusal code.</summary>
    private readonly record struct Answer(decimal? Price, string? Kernel);

    private decimal? ToyList(string item, DateOnly date, string currency)
    {
        if (!ToyPrices.TryGetValue(item, out var record))
        {
            return null;
        }

        if (record.Currency == currency)
        {
            return record.Price;
        }

        return Rate(record.Currency, date) is { } list && Rate(currency, date) is { } order ? Round6(record.Price * list / order) : null;
    }

    private static Answer Checked(decimal? price) =>
        price is { } p && (p < 0m || Decimals(p) > 6) ? new Answer(null, RuleResultInvalid) : new Answer(price, null);

    private Answer SalesAnswer(string? bound, string item, decimal quantity, DateOnly date, string currency) => bound switch
    {
        null => new Answer(null, null),
        PriceToys.ListPrice => Checked(ToyList(item, date, currency)),
        PriceToys.QuantityBreak => Checked(quantity >= 100m ? 18.00m : 20.00m),
        PriceToys.None => new Answer(null, null),
        PriceToys.Negative => Checked(-1m),
        PriceToys.SevenDecimals => Checked(20.1234567m),
        PriceToys.Throws => new Answer(null, RuleProviderFailed),
        _ => throw new InvalidOperationException(bound),
    };

    private Answer PurchaseAnswer(string? bound, string item, string location, DateOnly date, string currency)
    {
        // The built-in: the stock cost, converted at the order date's rate (no rate read without stock, decision 5).
        decimal? builtIn = StockCost(item, location) is { } cost
            ? currency == "EUR" ? cost : Rate(currency, date) is { } rate ? Round6(cost / rate) : null
            : null;
        return bound switch
        {
            null => new Answer(builtIn, null),
            PriceToys.ListPrice => Checked(ToyList(item, date, currency) ?? builtIn),
            PriceToys.Markup => Checked(builtIn is { } p ? Round6(p * 1.1m) : null),
            PriceToys.Pass => Checked(builtIn),
            PriceToys.Zero => Checked(0m),
            _ => throw new InvalidOperationException(bound),
        };
    }

    /// <summary>
    /// What an order command must decide. <paramref name="order"/> is the stored order for a change (null for a create);
    /// <paramref name="currency"/> the order currency after the command; <paramref name="date"/> the order date.
    /// </summary>
    public Expectation Expect(bool sales, Order? order, DateOnly date, string currency, IReadOnlyList<Given> lines, string header = Main)
    {
        var slot = sales ? SalesSlot : PurchaseSlot;
        var bound = Bound(slot);
        var asked = new List<string>();
        var result = new List<string>();
        var refusal = new List<string>();
        string? kernel = null;
        var next = order is null ? 1 : order.Lines.Count == 0 ? 1 : order.Lines.Max(l => l.LineNo) + 1;

        for (var i = 0; i < lines.Count; i++)
        {
            var g = lines[i];
            var location = g.Location ?? header;
            var stored = g.LineNo is { } no ? order?.Lines.SingleOrDefault(l => l.LineNo == no) : null;
            var lineNo = stored?.LineNo ?? next++;
            decimal? price;
            string? marker;

            var sameAsStored = stored is not null && (g.Price is null || g.Price.Value == stored.Price);
            var caseA = sameAsStored && (!sales || (stored!.Item == g.Item && stored.Location == location && order!.Currency == currency));
            if (caseA)
            {
                price = stored!.Price;
                marker = stored.Item == g.Item && order!.Currency == currency ? stored.Marker : null;
            }
            else if (g.Price is null)
            {
                asked.Add(g.Item);
                var answer = sales ? SalesAnswer(bound, g.Item, g.Quantity, date, currency) : PurchaseAnswer(bound, g.Item, location, date, currency);
                if (answer.Kernel is not null)
                {
                    kernel ??= answer.Kernel;
                    break;
                }

                price = answer.Price;
                marker = bound;
            }
            else
            {
                price = g.Price;
                marker = null;
            }

            if (price is null)
            {
                refusal.Add($"{(sales ? SalesPriceRequired : PurchasePriceRequired)} lines[{i}].unitPrice");
                continue;
            }

            result.Add($"{lineNo} {g.Item} {N(g.Quantity)}x{N(price.Value)}={N(Round2(g.Quantity * price.Value))} {marker ?? "-"}");
        }

        if (kernel is not null)
        {
            return new Expectation(null, [], [.. asked], kernel, bound);
        }

        return refusal.Count > 0 ? new Expectation(null, [.. refusal], [.. asked], null, bound) : new Expectation([.. result], [], [.. asked], null, bound);
    }

    /// <summary>Takes the committed order events of a result into the model.</summary>
    public void Take(ExecutionResult result)
    {
        foreach (var e in result.Events.Select(e => e.Event))
        {
            switch (e)
            {
                case SalesOrderCreated c:
                    Orders.Add(new Order(c.No, true, c.CustomerId, c.OrderDate, c.Currency, [.. c.Lines.Select(l => new Line(l.LineNo, l.ItemNo, l.LocationCode, l.Quantity, l.UnitPrice, PendingPrice.PriceRuleOf(l)))]));
                    break;
                case SalesOrderChanged c:
                    Replace(c.OrderNo, true, o => o with { Currency = c.Currency, Lines = [.. c.Lines.Select(l => new Line(l.LineNo, l.ItemNo, l.LocationCode, l.Quantity, l.UnitPrice, PendingPrice.PriceRuleOf(l)))] });
                    break;
                case PurchaseOrderCreated c:
                    Orders.Add(new Order(c.No, false, c.VendorId, c.OrderDate, c.Currency, [.. c.Lines.Select(l => new Line(l.LineNo, l.ItemNo, l.LocationCode, l.Quantity, l.UnitPrice, PendingPrice.PriceRuleOf(l)))]));
                    break;
                case PurchaseOrderChanged c:
                    Replace(c.OrderNo, false, o => o with { Currency = c.Currency, Lines = [.. c.Lines.Select(l => new Line(l.LineNo, l.ItemNo, l.LocationCode, l.Quantity, l.UnitPrice, PendingPrice.PriceRuleOf(l)))] });
                    break;
            }
        }
    }

    private void Replace(string no, bool sales, Func<Order, Order> change)
    {
        var index = Orders.FindIndex(o => o.No == no && o.Sales == sales);
        Orders[index] = change(Orders[index]);
    }
}
