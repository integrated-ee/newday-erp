using System.Collections.Concurrent;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Orders.Tests.PriceRules;

/// <summary>One call of a toy price provider: the provider, the request, the answer before it and its answer (null when it threw).</summary>
public sealed record PriceAsk(string Provider, object Request, object Previous, object? Result);

/// <summary>Counts and records every call of the providers of <see cref="PriceToys"/> (G-TOY-PRICE's spy).</summary>
public sealed class PriceSpy
{
    private readonly ConcurrentQueue<PriceAsk> _asks = new();

    /// <summary>Every call, in call order.</summary>
    public IReadOnlyList<PriceAsk> Asks => [.. _asks];

    /// <summary>Calls of one provider (both slots for <c>toy.list-price</c>).</summary>
    public int this[string provider] => _asks.Count(a => a.Provider == provider);

    /// <summary>Calls of every toy provider together.</summary>
    public int AllCalls => _asks.Count;

    /// <summary>The sales requests one provider was asked.</summary>
    public IReadOnlyList<SalesPriceRequest> SalesRequests(string provider) =>
        [.. _asks.Where(a => a.Provider == provider).Select(a => a.Request).OfType<SalesPriceRequest>()];

    /// <summary>The purchase requests one provider was asked.</summary>
    public IReadOnlyList<PurchasePriceRequest> PurchaseRequests(string provider) =>
        [.. _asks.Where(a => a.Provider == provider).Select(a => a.Request).OfType<PurchasePriceRequest>()];

    public void Hit(PriceAsk ask) => _asks.Enqueue(ask);

    public void Reset() => _asks.Clear();
}

/// <summary><c>toy.set-price</c>: saves <c>toy-price/{company}:{item}</c> (G-TOY-PRICE's price records).</summary>
[ContractName("toy.set-price")]
public sealed record SetToyPrice(Guid CommandId, string ItemNo, decimal Price, string Currency) : Command(CommandId);

/// <summary>The state of <c>toy-price/{company}:{item}</c>.</summary>
public sealed record ToyPrice(decimal Price, string Currency);

/// <summary>
/// G-TOY-PRICE of docs/specs/price-rules.md: the test module <c>toy.prices</c> with the rule providers the scenarios
/// name. Each records its calls in a <see cref="PriceSpy"/>. <c>toy.list-price</c> is registered on both slots, one
/// registration per slot with the same name.
/// </summary>
public sealed class PriceToys(PriceSpy spy) : IModule
{
    public const string ModuleName = "toy.prices";

    public const string PriceCategory = "toy-price";

    /// <summary>The text <c>toy.throws</c> throws; it must never reach a refusal (RBE8).</summary>
    public const string ThrowSecret = "secret price provider detail 7f3a";

    public const string ListPrice = "toy.list-price";
    public const string QuantityBreak = "toy.quantity-break";
    public const string None = "toy.none";
    public const string Negative = "toy.negative";
    public const string SevenDecimals = "toy.seven-decimals";
    public const string Throws = "toy.throws";
    public const string Markup = "toy.markup";
    public const string Pass = "toy.pass";
    public const string Zero = "toy.zero";

    /// <summary>The sales providers, by name, with their English titles.</summary>
    public static readonly (string Name, string Title)[] SalesProviders =
    [
        (ListPrice, "Toy list price"), (QuantityBreak, "Toy quantity break"), (None, "Toy none"), (Negative, "Toy negative"),
        (SevenDecimals, "Toy seven decimals"), (Throws, "Toy throws"),
    ];

    /// <summary>The purchase providers, by name, with their English titles.</summary>
    public static readonly (string Name, string Title)[] PurchaseProviders =
    [
        (ListPrice, "Toy list price"), (Markup, "Toy markup"), (Pass, "Toy pass"), (Zero, "Toy zero"),
    ];

    public static StreamId PriceOf(CompanyId company, string item) => StreamId.For(PriceCategory, company.Value.ToString("D") + ":" + item);

    public static decimal Round6(decimal value) => decimal.Round(value, 6, MidpointRounding.AwayFromZero);

    public string Name => ModuleName;

    private static RuleProviderDefinition Def(string name, string title) =>
        new(name, ModuleTexts.Of(title, title), ModuleTexts.Of(title + ".", title + "."));

    private static string TitleOf(string name, (string Name, string Title)[] list) => list.Single(p => p.Name == name).Title;

    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder
            .Record<ToyPrice>(PriceCategory)
            .Handle<SetToyPrice>((c, reads) => Decision.Save(PriceOf(reads.Context.Company, c.ItemNo), new ToyPrice(c.Price, c.Currency)))

            // sales.price
            .Rule(PendingPrice.SalesPrice, Def(ListPrice, TitleOf(ListPrice, SalesProviders)), new Sales(spy, ListPrice, (r, p, reads) =>
                List(r.Company, r.ItemNo, r.OrderDate, r.Currency, reads) is { } price ? new SalesPriceAnswer(price) : p))
            .Rule(PendingPrice.SalesPrice, Def(QuantityBreak, TitleOf(QuantityBreak, SalesProviders)), new Sales(spy, QuantityBreak, (r, _, _) =>
                new SalesPriceAnswer(r.Quantity >= 100m ? 18.00m : 20.00m)))
            .Rule(PendingPrice.SalesPrice, Def(None, TitleOf(None, SalesProviders)), new Sales(spy, None, (_, _, _) => new SalesPriceAnswer(null)))
            .Rule(PendingPrice.SalesPrice, Def(Negative, TitleOf(Negative, SalesProviders)), new Sales(spy, Negative, (_, _, _) => new SalesPriceAnswer(-1m)))
            .Rule(PendingPrice.SalesPrice, Def(SevenDecimals, TitleOf(SevenDecimals, SalesProviders)), new Sales(spy, SevenDecimals, (_, _, _) => new SalesPriceAnswer(20.1234567m)))
            .Rule(PendingPrice.SalesPrice, Def(Throws, TitleOf(Throws, SalesProviders)), new Sales(spy, Throws, (_, _, _) => throw new InvalidOperationException(ThrowSecret)))

            // purchase.price
            .Rule(PendingPrice.PurchasePrice, Def(ListPrice, TitleOf(ListPrice, PurchaseProviders)), new Purchase(spy, ListPrice, (r, p, reads) =>
                List(r.Company, r.ItemNo, r.OrderDate, r.Currency, reads) is { } price ? new PurchasePriceAnswer(price) : p))
            .Rule(PendingPrice.PurchasePrice, Def(Markup, TitleOf(Markup, PurchaseProviders)), new Purchase(spy, Markup, (_, p, _) =>
                p.UnitPrice is { } previous ? new PurchasePriceAnswer(Round6(previous * 1.1m)) : p))
            .Rule(PendingPrice.PurchasePrice, Def(Pass, TitleOf(Pass, PurchaseProviders)), new Purchase(spy, Pass, (_, p, _) => p))
            .Rule(PendingPrice.PurchasePrice, Def(Zero, TitleOf(Zero, PurchaseProviders)), new Purchase(spy, Zero, (_, _, _) => new PurchasePriceAnswer(0m)));
    }

    /// <summary>
    /// <c>toy.list-price</c>: the item's toy price record; none → null (the caller answers <c>previous</c>). The record's
    /// currency equal to the order's → its price; otherwise round6(price × r_list ÷ r_order) with
    /// <see cref="ExchangeRates.Lookup"/>, and a failed lookup → null.
    /// </summary>
    private static decimal? List(CompanyId company, string item, DateOnly date, string currency, IReadContext reads)
    {
        if (reads.Get<ToyPrice>(PriceOf(company, item)) is not { } record)
        {
            return null;
        }

        if (string.Equals(record.Currency, currency, StringComparison.Ordinal))
        {
            return record.Price;
        }

        var list = ExchangeRates.Lookup(company, record.Currency, date, null, reads);
        var order = ExchangeRates.Lookup(company, currency, date, null, reads);
        return list.Found && order.Found && order.Rate != 0m ? Round6(record.Price * list.Rate / order.Rate) : null;
    }

    private sealed class Sales(PriceSpy spy, string name, Func<SalesPriceRequest, SalesPriceAnswer, IReadContext, SalesPriceAnswer> answer)
        : IChainedProvider<SalesPriceRequest, SalesPriceAnswer>
    {
        public SalesPriceAnswer Provide(SalesPriceRequest request, SalesPriceAnswer previous, IReadContext reads)
        {
            SalesPriceAnswer? result = null;
            try
            {
                result = answer(request, previous, reads);
                return result;
            }
            finally
            {
                spy.Hit(new PriceAsk(name, request, previous, result));
            }
        }
    }

    private sealed class Purchase(PriceSpy spy, string name, Func<PurchasePriceRequest, PurchasePriceAnswer, IReadContext, PurchasePriceAnswer> answer)
        : IChainedProvider<PurchasePriceRequest, PurchasePriceAnswer>
    {
        public PurchasePriceAnswer Provide(PurchasePriceRequest request, PurchasePriceAnswer previous, IReadContext reads)
        {
            PurchasePriceAnswer? result = null;
            try
            {
                result = answer(request, previous, reads);
                return result;
            }
            finally
            {
                spy.Hit(new PriceAsk(name, request, previous, result));
            }
        }
    }
}
