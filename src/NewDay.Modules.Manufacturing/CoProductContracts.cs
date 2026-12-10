using NewDay.Kernel;
using NewDay.Modules.Inventory;

namespace NewDay.Modules.Manufacturing;

/// <summary>How a co-product BOM shares its joint cost. Wire values: <c>sales-value</c>, <c>physical</c>, <c>ratio</c>.</summary>
public enum AllocationMethod
{
    /// <summary>By sales value: the price per unit from the BOM's price list valid on the release date.</summary>
    SalesValue,

    /// <summary>By a physical measure: the output's weight per unit.</summary>
    Physical,

    /// <summary>By a fixed ratio: the output's weight per unit.</summary>
    Ratio,
}

/// <summary>A co-product's price in a price list version.</summary>
/// <param name="ItemNo">The co-product.</param>
/// <param name="Price">Its sales price per unit.</param>
public sealed record BomPrice(
    [Label("en", "Item"), Label("et", "Kaup"), Reference(InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Price"), Label("et", "Hind")] decimal Price);

/// <summary>A dated version of a co-product BOM's price list (versioned, the release date chooses it).</summary>
/// <param name="ValidFrom">The first day it applies to.</param>
/// <param name="Prices">The prices.</param>
public sealed record BomPriceListVersion(
    [Label("en", "Valid from"), Label("et", "Kehtib alates")] DateOnly ValidFrom,
    [Label("en", "Prices"), Label("et", "Hinnad")] IReadOnlyList<BomPrice> Prices);

/// <summary>An output's weight per unit in an order's allocation override.</summary>
/// <param name="ItemNo">The output item.</param>
/// <param name="Weight">Its weight per unit.</param>
public sealed record BomWeight(
    [Label("en", "Item"), Label("et", "Kaup"), Reference(InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Weight"), Label("et", "Kaal")] decimal Weight);

/// <summary>A co-product BOM's (or an order's) allocation.</summary>
/// <param name="Method">The method.</param>
/// <param name="PriceList">For sales value: the price list versions.</param>
/// <param name="Weights">For an order's physical or ratio override: the weights per output item.</param>
public sealed record BomAllocation(
    [Label("en", "Method"), Label("et", "Meetod")] AllocationMethod Method,
    [Label("en", "Price list"), Label("et", "Hinnakiri")] IReadOnlyList<BomPriceListVersion>? PriceList = null,
    [Label("en", "Weights"), Label("et", "Kaalud")] IReadOnlyList<BomWeight>? Weights = null);
