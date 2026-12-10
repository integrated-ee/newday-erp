using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// An independent recosting from the stock movement rows, written from the valuation table of docs/specs/costing.md
/// (Model, "Actual cost of a movement line"), and an independent fold of the <c>cost.applied</c> events. Neither uses the
/// module's costing code: they are what "replaying costs gives the same result to the cent" and "replaying events rebuilds
/// identical state" are checked against. Movements from orders (<c>revalue</c>) are out of their scope.
/// </summary>
public static class CostOracle
{
    /// <summary>A layer as the oracle keeps it.</summary>
    public sealed class Layer(long version, int line, decimal quantityIn, decimal valueIn)
    {
        public long Version { get; } = version;

        public int Line { get; } = line;

        public decimal QuantityIn { get; } = quantityIn;

        public decimal QuantityLeft { get; set; } = quantityIn;

        public decimal ValueLeft { get; set; } = valueIn;
    }

    /// <summary>One item and location as the oracle costs it.</summary>
    public sealed class CostTrack(string item, string location, bool average, IReadOnlyList<StockMovementRow> rows)
    {
        public string Item { get; } = item;

        public string Location { get; } = location;

        public bool Average { get; } = average;

        public IReadOnlyList<StockMovementRow> Rows { get; } = rows;

        public long Position { get; set; }

        public decimal PoolQuantity { get; set; }

        public decimal PoolValue { get; set; }

        public List<Layer> Layers { get; } = [];

        public decimal AdjustmentTotal { get; set; }
    }

    /// <summary>The oracle's cost of one line.</summary>
    public sealed record LineCost(decimal Provisional, decimal Actual, decimal Adjustment, (long Version, int Line, decimal Quantity, decimal Value)[] Takes);

    public static decimal Round(decimal amount) => decimal.Round(amount, 2, MidpointRounding.AwayFromZero);

    /// <summary>The partial-take rule: round(left value × taken / left quantity); the take that empties gets what is left.</summary>
    public static decimal Take(decimal leftValue, decimal leftQuantity, decimal taken) =>
        taken == leftQuantity ? leftValue : Round(leftValue * taken / leftQuantity);

    /// <summary>
    /// Recosts every item and location of the company's directory from version 1, in one pass per stream; a stream waits
    /// at a cross-stream <c>follows</c> line until its source is costed, and the pass repeats until nothing moves.
    /// </summary>
    public static (Dictionary<(string Item, string Location, long Version, int Line), LineCost> Lines, Dictionary<(string Item, string Location), CostTrack> Streams) Recost(InMemoryKernel kernel, CompanyId company)
    {
        var directory = kernel.State<StockDirectoryRow>(InventoryStreams.Directory(company))?.Entries ?? [];
        var streams = directory.ToDictionary(
            e => (e.ItemNo, e.LocationCode),
            e =>
            {
                var version = kernel.Load(InventoryStreams.Stock(company, e.ItemNo, e.LocationCode)).Version;
                var rows = Enumerable.Range(1, (int)version).Select(v => kernel.State<StockMovementRow>(InventoryStreams.Movement(company, e.ItemNo, e.LocationCode, v))!).ToArray();
                var average = kernel.State<ItemState>(InventoryStreams.Item(company, e.ItemNo))!.CostingMethod == CostingMethod.Average;
                return new CostTrack(e.ItemNo, e.LocationCode, average, rows);
            });
        var lines = new Dictionary<(string, string, long, int), LineCost>();
        bool moved;
        do
        {
            moved = false;
            foreach (var stream in streams.Values)
            {
                while (stream.Position < stream.Rows.Count)
                {
                    var row = stream.Rows[(int)stream.Position];
                    if (row.Lines.Any(l => l.Valuation == StockValuation.Follows && l.Paired is { } p && !lines.ContainsKey((p.ItemNo, p.LocationCode, p.Version, p.Line))))
                    {
                        break;
                    }

                    for (var i = 0; i < row.Lines.Count; i++)
                    {
                        lines[(stream.Item, stream.Location, row.Version, i + 1)] = CostLine(stream, row, i + 1, row.Lines[i], lines);
                    }

                    stream.Position++;
                    moved = true;
                }
            }
        }
        while (moved);

        return (lines, streams.ToDictionary(s => s.Key, s => s.Value));
    }

    private static LineCost CostLine(CostTrack stream, StockMovementRow row, int lineNo, StockMovementLine line, Dictionary<(string, string, long, int), LineCost> costed)
    {
        var quantity = Math.Abs(line.Quantity);
        var provisional = Math.Abs(line.Value);
        switch (line.Valuation)
        {
            case StockValuation.Stated:
                Add(stream, row.Version, lineNo, quantity, provisional);
                return new LineCost(provisional, provisional, 0m, []);

            case StockValuation.Follows:
            {
                var source = line.Paired ?? throw new InvalidOperationException($"A follows line without its source: {stream.Item}/{stream.Location} v{row.Version}/{lineNo}.");
                var actual = costed[(source.ItemNo, source.LocationCode, source.Version, source.Line)].Actual;
                Add(stream, row.Version, lineNo, quantity, actual);
                return new LineCost(provisional, actual, actual - provisional, []);
            }

            case StockValuation.Outbound:
            case StockValuation.Fixed:
            {
                var takes = new List<(long, int, decimal, decimal)>();
                decimal actual;
                if (stream.Average)
                {
                    var capped = line.Valuation == StockValuation.Fixed && line.Paired is { } p && p.ItemNo == stream.Item && p.LocationCode == stream.Location
                        ? Math.Min(costed[(p.ItemNo, p.LocationCode, p.Version, p.Line)].Actual, stream.PoolValue)
                        : (decimal?)null;
                    actual = quantity == stream.PoolQuantity ? stream.PoolValue : capped ?? Round(stream.PoolValue * quantity / stream.PoolQuantity);
                    stream.PoolQuantity -= quantity;
                    stream.PoolValue -= actual;
                }
                else
                {
                    var need = quantity;
                    if (line.Valuation == StockValuation.Fixed && line.Paired is { } own && own.ItemNo == stream.Item && own.LocationCode == stream.Location
                        && stream.Layers.FirstOrDefault(l => l.Version == own.Version && l.Line == own.Line) is { } ownLayer)
                    {
                        need -= TakeFrom(stream, ownLayer, Math.Min(need, ownLayer.QuantityLeft), takes);
                    }

                    while (need > 0)
                    {
                        var oldest = stream.Layers.FirstOrDefault(l => l.QuantityLeft > 0)
                            ?? throw new InvalidOperationException(FormattableString.Invariant($"{stream.Item}/{stream.Location} v{row.Version}/{lineNo}: no layer left for {need}."));
                        need -= TakeFrom(stream, oldest, Math.Min(need, oldest.QuantityLeft), takes);
                    }

                    actual = takes.Sum(t => t.Item4);
                }

                return new LineCost(provisional, actual, provisional - actual, [.. takes]);
            }

            case StockValuation.None:
                return new LineCost(0m, 0m, 0m, []);

            default:
                throw new NotSupportedException($"The oracle does not cost {line.Valuation} lines.");
        }
    }

    private static void Add(CostTrack stream, long version, int line, decimal quantity, decimal value)
    {
        if (stream.Average)
        {
            stream.PoolQuantity += quantity;
            stream.PoolValue += value;
        }
        else
        {
            stream.Layers.Add(new Layer(version, line, quantity, value));
        }
    }

    private static decimal TakeFrom(CostTrack stream, Layer layer, decimal taken, List<(long, int, decimal, decimal)> takes)
    {
        var value = Take(layer.ValueLeft, layer.QuantityLeft, taken);
        layer.QuantityLeft -= taken;
        layer.ValueLeft -= value;
        takes.Add((layer.Version, layer.Line, taken, value));
        if (layer.QuantityLeft == 0)
        {
            stream.Layers.Remove(layer);
        }

        return taken;
    }

    /// <summary>
    /// Replaying costs gives the same result to the cent: every stored cost movement row (actual, adjustment, takes) and
    /// every cost state (position, layers, pool, adjustment total) equals the oracle's recosting from the movement rows.
    /// Streams the worker has not reached are compared up to their position.
    /// </summary>
    public static void AssertStoredCostsEqualRecosting(InMemoryKernel kernel, CompanyId company)
    {
        var (lines, streams) = Recost(kernel, company);
        foreach (var stream in streams.Values)
        {
            var state = kernel.State<CostState>(InventoryStreams.Cost(company, stream.Item, stream.Location));
            var position = state?.Position ?? 0;
            for (var version = 1L; version <= position; version++)
            {
                var row = stream.Rows[(int)version - 1];
                for (var line = 1; line <= row.Lines.Count; line++)
                {
                    var stored = kernel.State<CostMovementRow>(InventoryStreams.CostMovement(company, stream.Item, stream.Location, version, line));
                    var expected = lines[(stream.Item, stream.Location, version, line)];
                    var where = FormattableString.Invariant($"{stream.Item}/{stream.Location} v{version}/{line}");
                    if (stored is null)
                    {
                        throw new ScenarioFailedException($"{where} is below the cost position but has no cost movement row.");
                    }

                    var storedTakes = stored.Takes.Select(t => (t.LayerVersion, t.LayerLine, t.Quantity, t.Value)).ToArray();
                    if (stored.Actual != expected.Actual || stored.Adjustment != expected.Adjustment || !storedTakes.SequenceEqual(expected.Takes))
                    {
                        throw new ScenarioFailedException(FormattableString.Invariant(
                            $"{where}: stored actual {stored.Actual}, adjustment {stored.Adjustment}, takes {Text(storedTakes)}; recosted {expected.Actual}, {expected.Adjustment}, {Text(expected.Takes)}."));
                    }
                }
            }

            if (position == stream.Rows.Count && state is not null)
            {
                var layers = state.Layers.Select(l => (l.Version, l.Line, l.QuantityLeft, l.ValueLeft)).ToArray();
                var oracleLayers = stream.Layers.Select(l => (l.Version, l.Line, l.QuantityLeft, l.ValueLeft)).ToArray();
                var adjustments = lines.Where(l => l.Key.Item1 == stream.Item && l.Key.Item2 == stream.Location).Sum(l => l.Value.Adjustment);
                var poolMatches = !stream.Average || (state.PoolQuantity == stream.PoolQuantity && state.PoolValue == stream.PoolValue);
                if (!layers.SequenceEqual(oracleLayers) || !poolMatches || state.AdjustmentTotal != adjustments)
                {
                    throw new ScenarioFailedException(FormattableString.Invariant(
                        $"{stream.Item}/{stream.Location}: stored layers {Text(layers)}, pool {state.PoolQuantity}/{state.PoolValue}, total {state.AdjustmentTotal}; recosted {Text(oracleLayers)}, pool {stream.PoolQuantity}/{stream.PoolValue}, total {adjustments}."));
                }
            }
        }
    }

    /// <summary>
    /// Replaying events rebuilds identical state, and FIFO order: folds the <c>cost.applied</c> events of every cost
    /// stream alone (no module code) and compares the result with the stored cost state and cost movement rows. On the way
    /// it checks the version guard (every batch starts at the position + 1), that every outbound take comes from the
    /// oldest layer with quantity left (a <c>fixed</c> line may take its own layer first), that no layer goes below zero,
    /// that the take emptying a layer gets exactly what was left, and that a layer at quantity 0 holds no value.
    /// </summary>
    public static void AssertEventsRebuildCostState(InMemoryKernel kernel, CompanyId company) =>
        AssertEventsRebuildCostState(kernel, company, kernel.Log.Where(e => e.Event is CostApplied).Select(e => (e.Stream, (CostApplied)e.Event)).ToArray());

    /// <summary>The same over given events (the sabotage tests doctor them).</summary>
    public static void AssertEventsRebuildCostState(InMemoryKernel kernel, CompanyId company, IReadOnlyList<(StreamId Stream, CostApplied Event)> events)
    {
        foreach (var group in events.GroupBy(e => e.Stream))
        {
            var first = group.First().Event;
            var average = kernel.State<ItemState>(InventoryStreams.Item(company, first.ItemNo))!.CostingMethod == CostingMethod.Average;
            var position = 0L;
            var layers = new List<Layer>();
            decimal poolQuantity = 0m, poolValue = 0m, total = 0m;
            foreach (var (_, applied) in group)
            {
                var where = FormattableString.Invariant($"{applied.ItemNo}/{applied.LocationCode} {applied.FromVersion}–{applied.ToVersion}");
                if (applied.FromVersion != position + 1 || applied.ToVersion < applied.FromVersion)
                {
                    throw new ScenarioFailedException(FormattableString.Invariant($"{where} does not start at position {position} + 1."));
                }

                position = applied.ToVersion;
                foreach (var line in applied.Lines)
                {
                    var lineWhere = FormattableString.Invariant($"{where} v{line.Version}/{line.Line}");
                    var outbound = line.Kind is StockValuation.Outbound or StockValuation.Fixed;
                    for (var t = 0; t < line.Takes.Count; t++)
                    {
                        var take = line.Takes[t];
                        var layer = layers.FirstOrDefault(l => l.Version == take.LayerVersion && l.Line == take.LayerLine)
                            ?? throw new ScenarioFailedException(FormattableString.Invariant($"{lineWhere} takes from layer {take.LayerVersion}/{take.LayerLine}, which is not open."));
                        var oldest = layers.First(l => l.QuantityLeft > 0);
                        var ownLayerFirst = line.Kind == StockValuation.Fixed && t == 0;
                        if (layer != oldest && !ownLayerFirst)
                        {
                            throw new ScenarioFailedException(FormattableString.Invariant($"{lineWhere} takes from layer {layer.Version}/{layer.Line} while the older {oldest.Version}/{oldest.Line} has {oldest.QuantityLeft} left (FIFO order)."));
                        }

                        if (take.Quantity <= 0 || take.Quantity > layer.QuantityLeft || take.Value < 0 || take.Value > layer.ValueLeft
                            || (take.Quantity == layer.QuantityLeft && take.Value != layer.ValueLeft))
                        {
                            throw new ScenarioFailedException(FormattableString.Invariant($"{lineWhere} takes {take.Quantity} / {take.Value} of layer {layer.Version}/{layer.Line} with {layer.QuantityLeft} / {layer.ValueLeft} left."));
                        }

                        layer.QuantityLeft -= take.Quantity;
                        layer.ValueLeft -= take.Value;
                        if (layer.QuantityLeft == 0)
                        {
                            layers.Remove(layer);
                        }
                    }

                    if (!average && outbound && line.Takes.Sum(t => t.Value) != line.Actual)
                    {
                        throw new ScenarioFailedException(FormattableString.Invariant($"{lineWhere}: actual {line.Actual} is not the sum of its takes {line.Takes.Sum(t => t.Value)}."));
                    }

                    if (!average && outbound && line.Takes.Sum(t => t.Quantity) != Math.Abs(line.Quantity))
                    {
                        throw new ScenarioFailedException(FormattableString.Invariant($"{lineWhere}: takes {line.Takes.Sum(t => t.Quantity)} units for a line of {line.Quantity}."));
                    }

                    foreach (var opened in applied.LayersOpened.Where(l => l.Version == line.Version && l.Line == line.Line))
                    {
                        layers.Add(new Layer(opened.Version, opened.Line, opened.QuantityIn, opened.ValueIn));
                    }

                    if (average)
                    {
                        var sign = line.Kind switch
                        {
                            StockValuation.Stated or StockValuation.Follows => 1,
                            StockValuation.Outbound or StockValuation.Fixed => -1,
                            _ => 0,
                        };
                        poolQuantity += sign * Math.Abs(line.Quantity);
                        poolValue += sign * line.Actual;
                    }

                    total += line.Adjustment;

                    var row = kernel.State<CostMovementRow>(InventoryStreams.CostMovement(company, applied.ItemNo, applied.LocationCode, line.Version, line.Line));
                    var rowTakes = row?.Takes.Select(x => (x.LayerVersion, x.LayerLine, x.Quantity, x.Value)).ToArray();
                    var lineTakes = line.Takes.Select(x => (x.LayerVersion, x.LayerLine, x.Quantity, x.Value)).ToArray();
                    if (row is null || row.Actual != line.Actual || row.Adjustment != line.Adjustment || row.Provisional != line.Provisional || row.Kind != line.Kind || !rowTakes!.SequenceEqual(lineTakes))
                    {
                        throw new ScenarioFailedException($"{lineWhere}: the cost movement row does not equal the event's line.");
                    }
                }
            }

            var state = kernel.State<CostState>(group.Key)
                ?? throw new ScenarioFailedException($"{group.Key} has cost.applied events but no state.");
            var stored = state.Layers.Select(l => (l.Version, l.Line, l.QuantityLeft, l.ValueLeft)).ToArray();
            var rebuilt = layers.Select(l => (l.Version, l.Line, l.QuantityLeft, l.ValueLeft)).ToArray();
            var poolMatches = !average || (state.PoolQuantity == poolQuantity && state.PoolValue == poolValue);
            if (state.Position != position || !stored.SequenceEqual(rebuilt) || !poolMatches || state.AdjustmentTotal != total)
            {
                throw new ScenarioFailedException(FormattableString.Invariant(
                    $"{group.Key}: stored position {state.Position}, layers {Text(stored)}, pool {state.PoolQuantity}/{state.PoolValue}, total {state.AdjustmentTotal}; from the events {position}, {Text(rebuilt)}, {poolQuantity}/{poolValue}, {total}."));
            }
        }
    }

    private static string Text(IEnumerable<(long, int, decimal, decimal)> items) =>
        "[" + string.Join(", ", items.Select(i => string.Create(CultureInfo.InvariantCulture, $"{i.Item1}/{i.Item2} {i.Item3}×{i.Item4}"))) + "]";
}
