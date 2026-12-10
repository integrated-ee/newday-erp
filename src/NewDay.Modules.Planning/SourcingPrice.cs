using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Orders;

namespace NewDay.Modules.Planning;

/// <summary>
/// <c>planning.sourcing-price</c> (docs/specs/price-rules.md, <i>Model</i>): a named provider of Orders'
/// <see cref="OrderSlots.PurchasePrice"/> that a company binds to price purchase order lines from Planning's sourcing. The
/// version of <c>planning-sourcing/{company}:{item}:{vendor}</c> with the latest <c>validFrom</c> on or before the order
/// date gives the price, converted to the order currency (round6 of price × r_source ÷ r_order); no version, a blocked
/// one or a missing rate answers <c>previous</c> (the built-in stock cost). Not the default. Pure; its reads enter the
/// command's read set.
/// </summary>
internal sealed class SourcingPriceProvider : IChainedProvider<PurchasePriceRequest, PurchasePriceAnswer>
{
    /// <summary>The provider's name.</summary>
    public const string Name = "planning.sourcing-price";

    /// <summary>The provider's name, title and description (price-rules <i>Labels</i>).</summary>
    public static RuleProviderDefinition Definition { get; } = new(
        Name,
        ModuleTexts.Of("Sourcing price", "Hankeallika hind"),
        ModuleTexts.Of(
            "The vendor's sourcing price valid on the order date, converted to the order currency; otherwise the built-in price.",
            "Tellimuse kuupäeval kehtiv hankija hankeallika hind tellimuse valuutas; muul juhul sisseehitatud reegli hind."));

    public PurchasePriceAnswer Provide(PurchasePriceRequest request, PurchasePriceAnswer previous, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(reads);
        if (!PlanningHandlers.IsCode(request.ItemNo))
        {
            return previous;
        }

        var version = reads.Get<SourcingState>(PlanningStreams.Sourcing(request.Company, request.ItemNo, request.VendorId))?.Versions
            .Where(v => v.ValidFrom <= request.OrderDate)
            .OrderBy(v => v.ValidFrom)
            .LastOrDefault();
        if (version is null || version.Blocked)
        {
            return previous;
        }

        if (string.Equals(version.Currency, request.Currency, StringComparison.Ordinal))
        {
            return new PurchasePriceAnswer(version.UnitPrice);
        }

        var source = Rate(request.Company, version.Currency, request.OrderDate, reads);
        var order = Rate(request.Company, request.Currency, request.OrderDate, reads);
        return source is { } s && order is { } o && o != 0m
            ? new PurchasePriceAnswer(decimal.Round(version.UnitPrice * s / o, 6, MidpointRounding.AwayFromZero))
            : previous;
    }

    /// <summary>Base per unit of <paramref name="currency"/> on <paramref name="date"/> (1 for the base currency), or null.</summary>
    private static decimal? Rate(CompanyId company, string currency, DateOnly date, IReadContext reads)
    {
        var lookup = ExchangeRates.Lookup(company, currency, date, null, reads);
        return lookup.Found ? (lookup.IsBaseCurrency ? 1m : lookup.Rate) : null;
    }
}
