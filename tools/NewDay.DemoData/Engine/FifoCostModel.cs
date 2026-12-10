using NewDay.Modules.Inventory;

namespace NewDay.DemoData;

/// <summary>
/// A replay of the kernel's FIFO costing (<c>CostAdjustment</c>, docs/specs/demo-data.md DTE41) over the committed
/// <c>stock.movement-posted</c> events of the engine's own plans, for the items it tracks: a layer per inbound line, takes
/// oldest first at round(left value × taken ÷ left quantity) and the rest of a layer on its last take, a <c>fixed</c> line
/// (a purchase return) first from its own receipt line's layer, a <c>follows</c> line at the actual cost of the line it
/// follows (a sales return its shipment's share, a transfer-in its transfer-out), and a <c>revalue</c> line (a price
/// difference) added to its receipt line's layer as round(difference × left ÷ in), or its posted share when it states no
/// difference. Alongside, the stream's quantity and value as the stock state sums them, from which the kernel values an
/// outbound line provisionally: round(value × quantity ÷ on hand), all of it for the last unit.
/// </summary>
/// <remarks>
/// What it leaves out, as the trading scenario never posts it: late-cost rule 2 and landed costs (which forward a share to
/// the takes), specific items, standard cost, method changes, and a fixed line reversing a <c>follows</c> line. A line it
/// cannot place (a <c>follows</c> line whose source it has not seen) opens its layer at the posted value. Since the kernel
/// rounds to the cent like this model, it treats an adjustment as certain only from <see cref="Sure"/>, a margin against
/// any cent it might place differently.
/// </remarks>
internal sealed class FifoCostModel
{
    /// <summary>The smallest gap between a shipment line's provisional and actual cost counted as a sure <c>CA</c> line.</summary>
    public const decimal Sure = 0.05m;

    private readonly HashSet<string> _items = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Item, string Location), Stream> _streams = [];
    private readonly Dictionary<(string Item, string Location, long Version, int Line), (decimal Quantity, decimal Actual)> _lines = [];
    private readonly Dictionary<(string Item, string Location, long Version, int Line), (decimal Quantity, decimal Actual)> _followed = [];
    private readonly HashSet<(string Item, string Location, DateOnly Month)> _adjusted = [];

    public void Track(string item) => _items.Add(item);

    public bool Adjusted(string item, string location, DateOnly month) => _adjusted.Contains((item, location, Month(month)));

    /// <summary>Takes one committed movement of a tracked item, in commit order.</summary>
    public void Take(StockMovementPosted moved)
    {
        if (!_items.Contains(moved.ItemNo))
        {
            return;
        }

        var key = (moved.ItemNo, moved.LocationCode);
        var stream = _streams.TryGetValue(key, out var found) ? found : _streams[key] = new Stream();
        for (var i = 0; i < moved.Lines.Count; i++)
        {
            var line = moved.Lines[i];
            var no = i + 1;
            var self = (moved.ItemNo, moved.LocationCode, moved.Version, no);
            var quantity = Math.Abs(line.Quantity);
            stream.Quantity += line.Quantity;
            stream.Value += line.Value;
            switch (line.Valuation)
            {
                case StockValuation.Stated:
                    stream.Layers.Add(new Layer(moved.Version, no, moved.DocumentNo, quantity, Math.Abs(line.Value)));
                    _lines[self] = (quantity, Math.Abs(line.Value));
                    break;

                case StockValuation.Outbound:
                case StockValuation.Fixed:
                {
                    var own = line.Valuation == StockValuation.Fixed && line.Paired is { } p && p.ItemNo == moved.ItemNo && p.LocationCode == moved.LocationCode
                        ? stream.Layers.FirstOrDefault(l => l.Version == p.Version && l.Line == p.Line)
                        : null;
                    var actual = TakeFrom(stream.Layers, quantity, own);
                    _lines[self] = (quantity, actual);
                    if (moved.Kind == StockMovementKind.Shipment && Math.Abs(Math.Abs(line.Value) - actual) >= Sure)
                    {
                        _adjusted.Add((moved.ItemNo, moved.LocationCode, Month(moved.PostingDate)));
                    }

                    break;
                }

                case StockValuation.Follows:
                {
                    var actual = Follow(line, quantity, moved.ItemNo, moved.LocationCode);
                    stream.Layers.Add(new Layer(moved.Version, no, moved.DocumentNo, quantity, actual));
                    _lines[self] = (quantity, actual);
                    break;
                }

                case StockValuation.Revalue:
                    if (line.Paired is { } paired && stream.Layers.FirstOrDefault(l => l.Version == paired.Version && l.Line == paired.Line) is { } layer)
                    {
                        layer.ValueLeft += line.Difference is { } d ? Math.Max(Round(d * layer.QuantityLeft / layer.QuantityIn), -layer.ValueLeft) : line.Value;
                    }

                    break;

                default:
                    break;
            }
        }
    }

    /// <summary>
    /// True when the next shipment of the item, in <paramref name="picks"/> (one stock line each), after a price difference of
    /// <paramref name="delta"/> a unit on the layers of receipt <paramref name="receiptNo"/>, would cost a line at least
    /// <see cref="Sure"/> off its provisional.
    /// </summary>
    public bool WouldAdjust(string item, string location, IReadOnlyList<decimal> picks, string receiptNo, decimal delta)
    {
        if (!_streams.TryGetValue((item, location), out var found))
        {
            return false;
        }

        var layers = found.Layers.Select(l => l.Copy()).ToList();
        var quantity = found.Quantity;
        var value = found.Value;
        foreach (var layer in layers.Where(l => l.DocumentNo == receiptNo))
        {
            var share = Math.Max(Round(delta * layer.QuantityLeft), -layer.ValueLeft);
            layer.ValueLeft += share;
            value += share;
        }

        foreach (var pick in picks)
        {
            if (pick <= 0m || pick > quantity)
            {
                return false;
            }

            var provisional = pick == quantity ? value : Round(value * pick / quantity);
            var actual = TakeFrom(layers, pick, null);
            if (Math.Abs(provisional - actual) >= Sure)
            {
                return true;
            }

            quantity -= pick;
            value -= provisional;
        }

        return false;
    }

    private decimal Follow(StockMovementLine line, decimal quantity, string item, string location)
    {
        if (line.Paired is not { } source || !_lines.TryGetValue((source.ItemNo, source.LocationCode, source.Version, source.Line), out var followed))
        {
            return Math.Abs(line.Value);
        }

        if (source.ItemNo != item || source.LocationCode != location)
        {
            // Across streams (a transfer-in): the source line's actual cost.
            return followed.Actual;
        }

        // In the stream (a sales return): its share of what of the source line is not yet followed.
        var key = (source.ItemNo, source.LocationCode, source.Version, source.Line);
        var (doneQuantity, doneActual) = _followed.GetValueOrDefault(key);
        var leftQuantity = followed.Quantity - doneQuantity;
        var leftActual = followed.Actual - doneActual;
        var actual = quantity >= leftQuantity || leftQuantity <= 0m ? leftActual : Round(leftActual * quantity / leftQuantity);
        _followed[key] = (doneQuantity + quantity, doneActual + actual);
        return actual;
    }

    /// <summary>Takes from the layers, first from <paramref name="own"/> when given, then oldest first; the actual cost.</summary>
    private static decimal TakeFrom(List<Layer> layers, decimal quantity, Layer? own)
    {
        var actual = 0m;
        if (own is not null)
        {
            var taken = Math.Min(quantity, own.QuantityLeft);
            actual += TakeOne(layers, own, taken);
            quantity -= taken;
        }

        while (quantity > 0m && layers.Count > 0)
        {
            var oldest = layers[0];
            var taken = Math.Min(quantity, oldest.QuantityLeft);
            actual += TakeOne(layers, oldest, taken);
            quantity -= taken;
        }

        return actual;
    }

    private static decimal TakeOne(List<Layer> layers, Layer layer, decimal taken)
    {
        if (taken <= 0m)
        {
            return 0m;
        }

        var value = taken == layer.QuantityLeft ? layer.ValueLeft : Round(layer.ValueLeft * taken / layer.QuantityLeft);
        layer.QuantityLeft -= taken;
        layer.ValueLeft -= value;
        if (layer.QuantityLeft == 0m)
        {
            layers.Remove(layer);
        }

        return value;
    }

    private static decimal Round(decimal amount) => decimal.Round(amount, 2, MidpointRounding.AwayFromZero);

    private static DateOnly Month(DateOnly day) => new(day.Year, day.Month, 1);

    private sealed class Stream
    {
        public List<Layer> Layers { get; } = [];

        public decimal Quantity { get; set; }

        public decimal Value { get; set; }
    }

    private sealed class Layer(long version, int line, string documentNo, decimal quantityIn, decimal value)
    {
        public long Version { get; } = version;

        public int Line { get; } = line;

        public string DocumentNo { get; } = documentNo;

        public decimal QuantityIn { get; } = quantityIn;

        public decimal QuantityLeft { get; set; } = quantityIn;

        public decimal ValueLeft { get; set; } = value;

        public Layer Copy() => new(Version, Line, DocumentNo, QuantityIn, ValueLeft) { QuantityLeft = QuantityLeft };
    }
}
