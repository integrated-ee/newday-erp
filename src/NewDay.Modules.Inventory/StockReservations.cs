using NewDay.Kernel;

namespace NewDay.Modules.Inventory;

/// <summary>
/// Material reservations on stock streams (docs/specs/manufacturing.md, "Material reservations", I-M8), for the module
/// that owns the reserving lines (Manufacturing's component lines). One instance per command: it reads each stock stream
/// once (a version read, so reservation changes serialise like movements), keeps the changes made so far, and adds them to
/// the decision as <see cref="StockReservationChanged"/> events on the streams.
/// </summary>
/// <param name="company">The company.</param>
/// <param name="reads">The command's reads.</param>
public sealed class StockReservations(CompanyId company, IReadContext reads)
{
    private readonly Dictionary<(string Item, string Location), StockState?> _stocks = [];
    private readonly List<StockReservationChanged> _changes = [];

    /// <summary>The stock stream as this command sees it: the committed state with the changes made so far.</summary>
    /// <param name="item">The item.</param>
    /// <param name="location">The location.</param>
    public StockState? Stock(string item, string location)
    {
        if (!_stocks.TryGetValue((item, location), out var stock))
        {
            stock = reads.Get<StockState>(InventoryStreams.Stock(company, item, location));
            _stocks[(item, location)] = stock;
        }

        return stock;
    }

    /// <summary>A component line's reservation, by lot (null: no lot); empty when it has none.</summary>
    /// <param name="item">The item.</param>
    /// <param name="location">The location.</param>
    /// <param name="orderNo">The order.</param>
    /// <param name="lineNo">The component line.</param>
    public IReadOnlyList<LotReservation> Of(string item, string location, string orderNo, int lineNo) =>
        Stock(item, location)?.Reservations.FirstOrDefault(r => r.OrderNo == orderNo && r.ComponentLineNo == lineNo)?.Lots ?? [];

    /// <summary>
    /// What the component line could hold of the item at the location, or of one lot: on hand − reserved, plus what the
    /// line holds itself (of that lot, when a lot is named), at least 0.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="location">The location.</param>
    /// <param name="orderNo">The order.</param>
    /// <param name="lineNo">The component line.</param>
    /// <param name="lot">The lot, or null for any.</param>
    public decimal Available(string item, string location, string orderNo, int lineNo, string? lot)
    {
        var stock = Stock(item, location);
        if (stock is null)
        {
            return 0m;
        }

        var own = Of(item, location, orderNo, lineNo);
        var total = stock.Quantity - stock.Reserved + own.Sum(r => r.Quantity);
        if (lot is null)
        {
            return Math.Max(0m, total);
        }

        var onLot = stock.Buckets.Where(b => b.Lot == lot).Sum(b => b.Quantity);
        var lotAvailable = onLot - stock.ReservedByLot.Where(r => r.Lot == lot).Sum(r => r.Quantity) + own.Where(r => r.Lot == lot).Sum(r => r.Quantity);
        return Math.Max(0m, Math.Min(total, lotAvailable));
    }

    /// <summary>Sets the component line's reservation to <paramref name="lots"/> (empty or zero: none). No change when it already is.</summary>
    /// <param name="item">The item.</param>
    /// <param name="location">The location.</param>
    /// <param name="orderNo">The order.</param>
    /// <param name="lineNo">The component line.</param>
    /// <param name="lots">The reservation by lot (null: no lot).</param>
    public void Set(string item, string location, string orderNo, int lineNo, IReadOnlyList<LotReservation> lots)
    {
        var normal = Normal(lots);
        var current = Of(item, location, orderNo, lineNo);
        if (Same(current, normal))
        {
            return;
        }

        var stock = Stock(item, location) ?? new StockState(item, location, [], 0m, 0m, DateOnly.MinValue, 0);
        var existing = stock.Reservations.FirstOrDefault(r => r.OrderNo == orderNo && r.ComponentLineNo == lineNo);
        var change = new StockReservationChanged(item, location, orderNo, lineNo, normal, existing?.CreationSequence ?? stock.ReservationSequence + 1);
        _stocks[(item, location)] = InventoryFolds.Reserve(stock, change);
        _changes.Add(change);
    }

    /// <summary>
    /// Lowers the component line's reservation by a consumed quantity (I-M8, "released by use"): the part reserved for the
    /// consumed lot, then the part reserved for no lot, then the other lots in ordinal order.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="location">The location.</param>
    /// <param name="orderNo">The order.</param>
    /// <param name="lineNo">The component line.</param>
    /// <param name="lot">The consumed lot, or null.</param>
    /// <param name="quantity">The consumed quantity.</param>
    public void DrawDown(string item, string location, string orderNo, int lineNo, string? lot, decimal quantity)
    {
        var left = quantity;
        var lots = Of(item, location, orderNo, lineNo).ToDictionary(l => l.Lot ?? "", l => l.Quantity, StringComparer.Ordinal);
        var order = new List<string>();
        if (lot is not null && lots.ContainsKey(lot))
        {
            order.Add(lot);
        }

        if (lots.ContainsKey(""))
        {
            order.Add("");
        }

        order.AddRange(lots.Keys.Where(k => k.Length > 0 && k != lot).Order(StringComparer.Ordinal));
        foreach (var key in order)
        {
            var take = Math.Min(left, lots[key]);
            lots[key] -= take;
            left -= take;
        }

        Set(item, location, orderNo, lineNo, [.. lots.Select(l => new LotReservation(l.Key.Length == 0 ? null : l.Key, l.Value))]);
    }

    /// <summary>Adds the changes to the decision, in the order they were made.</summary>
    /// <param name="decision">The decision.</param>
    public Decision AddTo(Decision decision)
    {
        foreach (var change in _changes)
        {
            decision = decision.AndEmit(InventoryStreams.Stock(company, change.ItemNo, change.LocationCode), change);
        }

        _changes.Clear();
        return decision;
    }

    /// <summary>
    /// The reservation cuts a count makes when a stream's on hand falls below what is reserved (I-M8): per lot and in
    /// total, first the parts reserved for the counted lots, then those for no lot, then any other, each newest first by
    /// creation sequence, until reserved ≤ on hand. The events to append to the stream.
    /// </summary>
    /// <param name="stock">The stream before the count.</param>
    /// <param name="onHand">The quantity on hand after the count.</param>
    /// <param name="lotOnHand">The quantity of a lot on hand after the count.</param>
    /// <param name="counted">The lots the count named.</param>
    internal static IReadOnlyList<StockReservationChanged> Cuts(StockState stock, decimal onHand, Func<string, decimal> lotOnHand, IReadOnlyCollection<string> counted)
    {
        if (stock.Reservations.Count == 0)
        {
            return [];
        }

        var entries = stock.Reservations.ToDictionary(r => (r.OrderNo, r.ComponentLineNo), r => r.Lots.ToDictionary(l => l.Lot ?? "", l => l.Quantity, StringComparer.Ordinal));
        var newest = stock.Reservations.OrderByDescending(r => r.CreationSequence).Select(r => (r.OrderNo, r.ComponentLineNo)).ToArray();

        void Cut(decimal excess, Func<string, bool> part)
        {
            foreach (var key in newest)
            {
                foreach (var lot in entries[key].Keys.Where(part).Order(StringComparer.Ordinal).ToArray())
                {
                    if (excess <= 0m)
                    {
                        return;
                    }

                    var take = Math.Min(excess, entries[key][lot]);
                    entries[key][lot] -= take;
                    excess -= take;
                }
            }
        }

        decimal Reserved(Func<string, bool> part) => entries.Values.SelectMany(e => e).Where(p => part(p.Key)).Sum(p => p.Value);

        // Per lot: a lot reserved beyond what is left of it gives way first.
        foreach (var lot in entries.Values.SelectMany(e => e.Keys).Where(k => k.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray())
        {
            Cut(Reserved(k => k == lot) - lotOnHand(lot), k => k == lot);
        }

        // In total: the counted lots, then no lot, then any other.
        Cut(Reserved(_ => true) - onHand, k => k.Length > 0 && counted.Contains(k));
        Cut(Reserved(_ => true) - onHand, k => k.Length == 0);
        Cut(Reserved(_ => true) - onHand, _ => true);

        var changes = new List<StockReservationChanged>();
        foreach (var entry in stock.Reservations)
        {
            var lots = Normal([.. entries[(entry.OrderNo, entry.ComponentLineNo)].Select(l => new LotReservation(l.Key.Length == 0 ? null : l.Key, l.Value))]);
            if (!Same(entry.Lots, lots))
            {
                changes.Add(new StockReservationChanged(stock.ItemNo, stock.LocationCode, entry.OrderNo, entry.ComponentLineNo, lots, entry.CreationSequence));
            }
        }

        return changes;
    }

    /// <summary>
    /// True when two reservations hold the same quantities by lot, whatever their order: a reservation stored in the order
    /// before planning P3 (no lot first) is not changed only to reorder it.
    /// </summary>
    private static bool Same(IEnumerable<LotReservation> stored, IReadOnlyList<LotReservation> normal) => Normal(stored).SequenceEqual(normal);

    /// <summary>The lots with a quantity, by lot, then no lot (a planned lot is shown before the rest; docs/specs/planning.md P3).</summary>
    private static LotReservation[] Normal(IEnumerable<LotReservation> lots) =>
        [.. lots.GroupBy(l => l.Lot).Select(g => new LotReservation(g.Key, g.Sum(l => l.Quantity))).Where(l => l.Quantity > 0m).OrderBy(l => l.Lot is null ? 1 : 0).ThenBy(l => l.Lot ?? "", StringComparer.Ordinal)];
}
