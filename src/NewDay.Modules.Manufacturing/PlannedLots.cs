using NewDay.Kernel;
using NewDay.Modules.Inventory;

namespace NewDay.Modules.Manufacturing;

/// <summary>
/// The planned lots of a production order (docs/specs/planning.md "Changes to other specs", manufacturing.md P3): checked by
/// <c>production.create-order</c>, kept, trimmed or dropped by <c>production.change-order</c>, and reserved first by release
/// and reopen. Pure.
/// </summary>
internal static class PlannedLots
{
    /// <summary>The longest <c>sourceRef</c> (erratum PE33).</summary>
    public const int MaxSourceRef = 50;

    /// <summary>
    /// The refusals of <paramref name="lots"/> against the order's <paramref name="components"/>: each lot must be of an existing
    /// component line, have stock of the line's item at the line's location, a quantity above 0 with at most 6 decimals, and
    /// a line's planned lots may add up to at most its expected quantity (counted in order, so the entry that goes over is
    /// named). Empty when they are valid.
    /// </summary>
    public static IReadOnlyList<TypedError> Check(CompanyId company, IReadOnlyList<ProductionPlannedLot>? lots, IReadOnlyList<ProductionComponent> components, IReadContext reads)
    {
        var errors = new List<TypedError>();
        var sums = new Dictionary<int, decimal>();
        for (var i = 0; i < (lots?.Count ?? 0); i++)
        {
            var planned = lots![i];
            var line = planned is null ? null : components.FirstOrDefault(c => c.LineNo == planned.ComponentLineNo);
            var valid = planned is not null && line is not null && !string.IsNullOrWhiteSpace(planned.Lot) && ManufacturingRules.Positive6(planned.Quantity);
            if (valid)
            {
                var stock = reads.Get<StockState>(InventoryStreams.Stock(company, line!.ItemNo, line.LocationCode));
                valid = stock is not null && stock.Buckets.Where(b => b.Lot == planned!.Lot).Sum(b => b.Quantity) > 0m;
            }

            if (valid)
            {
                var sum = sums.GetValueOrDefault(planned!.ComponentLineNo) + planned.Quantity;
                sums[planned.ComponentLineNo] = sum;
                valid = sum <= line!.ExpectedQuantity;
            }

            if (!valid)
            {
                errors.Add(new TypedError(
                    ProductionErrors.PlannedLotInvalid,
                    $"Lot {planned?.Lot} cannot be planned for component line {planned?.ComponentLineNo}: it is not of the line's item, has no stock at its location, or the line's planned lots exceed its expected quantity.",
                    $"plannedLots[{i}].lot",
                    "planned-lot-in-stock-within-expected",
                    new SuggestedCommand("stock.lots", "Find the lots in stock of the line's item at its location."),
                    ErrorArgs.Of(("lot", planned?.Lot), ("line", planned is null ? null : ManufacturingRules.Number(planned.ComponentLineNo)))));
            }
        }

        return errors;
    }

    /// <summary>
    /// The planned lots after a change to <paramref name="components"/>: a line that keeps its number and item keeps its
    /// lots, trimmed from the last backwards to the new expected quantity; a removed line, or one whose item changed, drops
    /// them.
    /// </summary>
    public static IReadOnlyList<ProductionPlannedLot> Kept(IReadOnlyList<ProductionPlannedLot> lots, IReadOnlyList<ProductionComponent> before, IReadOnlyList<ProductionComponent> components)
    {
        if (lots.Count == 0)
        {
            return lots;
        }

        var kept = new List<ProductionPlannedLot>();
        foreach (var group in lots.GroupBy(l => l.ComponentLineNo))
        {
            var line = components.FirstOrDefault(c => c.LineNo == group.Key);
            var was = before.FirstOrDefault(c => c.LineNo == group.Key);
            if (line is null || was is null || !string.Equals(line.ItemNo, was.ItemNo, StringComparison.Ordinal))
            {
                continue;
            }

            var list = group.ToList();
            var excess = list.Sum(l => l.Quantity) - line.ExpectedQuantity;
            for (var i = list.Count - 1; i >= 0 && excess > 0m; i--)
            {
                var cut = Math.Min(excess, list[i].Quantity);
                excess -= cut;
                list[i] = list[i] with { Quantity = list[i].Quantity - cut };
            }

            kept.AddRange(list.Where(l => l.Quantity > 0m));
        }

        return kept;
    }
}
