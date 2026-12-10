namespace Spike.Model;

/// <summary>
/// An inbound quantity and its cost, and how much of it is still on hand. Created from the
/// movement with stock stream version <see cref="SourceVersion"/>; layer numbers grow per item
/// and location, so they are FIFO order.
/// </summary>
public sealed record CostLayer(long LayerNo, decimal Quantity, decimal Value, decimal RemainingQuantity, decimal RemainingValue, long SourceVersion);

/// <summary>Quantity and value an outbound movement took from one layer.</summary>
public sealed record LayerTake(long MovementVersion, long LayerNo, decimal Quantity, decimal Value);

/// <summary>An outbound movement's provisional value (what it posted at) and its actual FIFO cost.</summary>
public sealed record OutboundCost(long MovementVersion, decimal Quantity, decimal Provisional, decimal Actual)
{
    public decimal Adjustment => Actual - Provisional;
}

/// <summary>
/// What costing a run of movements did: the final state of every layer it created or consumed
/// (<see cref="NewLayers"/> were created in this run), what each outbound movement took, and its cost.
/// </summary>
public sealed record FifoResult(
    IReadOnlyList<CostLayer> NewLayers,
    IReadOnlyList<CostLayer> ChangedLayers,
    IReadOnlyList<LayerTake> Takes,
    IReadOnlyList<OutboundCost> Outbound,
    long NextLayerNo)
{
    /// <summary>Total cost to add to cost of goods sold (and take off inventory).</summary>
    public decimal NetAdjustment => Outbound.Sum(o => o.Adjustment);
}

/// <summary>How the value of a partial take from a layer is computed.</summary>
public enum TakeValuation
{
    /// <summary>
    /// The layer's remaining value × taken / remaining quantity, rounded to the cent; the last take
    /// gets exactly what is left. Depends only on the layer's state, so any split into batches
    /// gives the same cents.
    /// </summary>
    Prorate,

    /// <summary>
    /// Wrong on purpose (tests only): taken × a unit cost the batch derives once from each open
    /// layer when it starts. The cents then depend on where batches split.
    /// </summary>
    BatchUnitCost,
}

/// <summary>A movement the costing engine cannot cost (a bug upstream: posting allowed negative stock).</summary>
public sealed class CostingException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// The FIFO costing engine. Pure: open layers and movements in, layer changes and costs out. The
/// same function runs at posting (FIFO decided under the lock), in the costing worker (the split),
/// and in the replay check that recomputes every cost from the events in one pass.
/// </summary>
public static class Fifo
{
    /// <param name="openLayers">Layers with quantity left, in FIFO order (oldest first).</param>
    /// <param name="nextLayerNo">The number the next inbound movement's layer gets.</param>
    /// <param name="movements">Consecutive movements in stock stream order.</param>
    /// <param name="valuation">Always <see cref="TakeValuation.Prorate"/> outside tests.</param>
    public static FifoResult Apply(IReadOnlyList<CostLayer> openLayers, long nextLayerNo, IReadOnlyList<StockMovement> movements,
        TakeValuation valuation = TakeValuation.Prorate)
    {
        ArgumentNullException.ThrowIfNull(openLayers);
        ArgumentNullException.ThrowIfNull(movements);
        var layers = openLayers.Select(l => new Working(l, false, Unit(l))).ToList();
        var takes = new List<LayerTake>();
        var outbound = new List<OutboundCost>();
        foreach (var m in movements)
        {
            if (m.Quantity <= 0) throw new CostingException("cost.bad-movement", $"Movement v{m.Version} has quantity {m.Quantity}");
            if (m.Inbound)
            {
                var layer = new CostLayer(nextLayerNo++, m.Quantity, m.Value, m.Quantity, m.Value, m.Version);
                layers.Add(new Working(layer, true, Unit(layer)) { Touched = true });
                continue;
            }
            var need = m.Quantity;
            decimal actual = 0;
            foreach (var w in layers)
            {
                if (need == 0) break;
                if (w.Layer.RemainingQuantity == 0) continue;
                var take = Math.Min(need, w.Layer.RemainingQuantity);
                var value = take == w.Layer.RemainingQuantity
                    ? w.Layer.RemainingValue
                    : valuation == TakeValuation.Prorate
                        ? Posting.Round(w.Layer.RemainingValue * take / w.Layer.RemainingQuantity)
                        : Posting.Round(take * w.BatchUnit);
                w.Layer = w.Layer with { RemainingQuantity = w.Layer.RemainingQuantity - take, RemainingValue = w.Layer.RemainingValue - value };
                w.Touched = true;
                takes.Add(new LayerTake(m.Version, w.Layer.LayerNo, take, value));
                actual += value;
                need -= take;
            }
            if (need > 0)
                throw new CostingException("cost.layers-exhausted", $"Movement v{m.Version} ships {m.Quantity}, layers hold {m.Quantity - need}");
            outbound.Add(new OutboundCost(m.Version, m.Quantity, m.Value, actual));
        }
        return new FifoResult(
            layers.Where(w => w.IsNew).Select(w => w.Layer).ToList(),
            layers.Where(w => w.Touched && !w.IsNew).Select(w => w.Layer).ToList(),
            takes, outbound, nextLayerNo);
    }

    private static decimal Unit(CostLayer l) => l.RemainingQuantity == 0 ? 0 : Math.Round(l.RemainingValue / l.RemainingQuantity, 6);

    private sealed class Working(CostLayer layer, bool isNew, decimal batchUnit)
    {
        public CostLayer Layer { get; set; } = layer;
        public bool IsNew { get; } = isNew;
        public decimal BatchUnit { get; } = batchUnit;
        public bool Touched { get; set; }
    }
}

/// <summary>Monthly accounting periods and where a posting dated in one of them lands.</summary>
public static class Periods
{
    public static DateOnly StartOf(DateOnly date) => new(date.Year, date.Month, 1);

    /// <summary>
    /// The date a cost adjustment of a movement dated <paramref name="date"/> posts on: that date if
    /// its period is open, otherwise the first day of the first open period after it. Null when
    /// there is none.
    /// </summary>
    public static DateOnly? AdjustmentDate(DateOnly date, IReadOnlyList<(DateOnly Start, bool Closed)> periods)
    {
        ArgumentNullException.ThrowIfNull(periods);
        var start = StartOf(date);
        if (periods.Any(p => p.Start == start && !p.Closed)) return date;
        var next = periods.Where(p => p.Start > start && !p.Closed).OrderBy(p => p.Start).ToList();
        return next.Count == 0 ? null : next[0].Start;
    }

    /// <summary>True if the period that contains <paramref name="date"/> exists and is open.</summary>
    public static bool IsOpen(DateOnly date, IReadOnlyList<(DateOnly Start, bool Closed)> periods)
    {
        ArgumentNullException.ThrowIfNull(periods);
        var start = StartOf(date);
        return periods.Any(p => p.Start == start && !p.Closed);
    }
}
