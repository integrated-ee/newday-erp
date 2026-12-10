namespace NewDay.Modules.Inventory;

/// <summary>
/// A lot's unit cost (docs/specs/inventory.md, <c>stock.lots</c> <c>unitCost</c>; docs/specs/planning.md P2): for an item
/// whose stock keeps units (specific costing), the lot's own layer value ÷ its quantity; otherwise the stock's value ÷
/// quantity; round6, and null with nothing on hand. Shared by <c>stock.lots</c> and the material plan.
/// </summary>
public static class LotCosts
{
    /// <summary>The unit cost of <paramref name="lot"/> in <paramref name="stock"/>, or null.</summary>
    public static decimal? UnitCost(StockState? stock, string lot)
    {
        if (stock?.Units is { } units)
        {
            return units.FirstOrDefault(u => u.Key == lot) is { Quantity: > 0m } unit
                ? decimal.Round(unit.Value / unit.Quantity, 6, MidpointRounding.AwayFromZero)
                : null;
        }

        return stock is { Quantity: > 0m } s ? decimal.Round(s.Value / s.Quantity, 6, MidpointRounding.AwayFromZero) : null;
    }
}
