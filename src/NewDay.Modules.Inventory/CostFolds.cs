using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Inventory;

/// <summary>
/// The folds of the cost streams and the cost movement rows (docs/specs/costing.md, "Events"). Pure: everything comes from
/// <c>cost.applied</c> alone, so replaying the events rebuilds identical state.
/// </summary>
internal static class CostFolds
{
    /// <summary>
    /// The cost state after a batch: the position, and per line the layers opened and taken (FIFO) or the pool (average).
    /// A line with neither takes nor a layer opened is an average line; a FIFO revalue line's take adds its value to its layer.
    /// </summary>
    public static CostState? Cost(CostState? state, Event e)
    {
        if (e is not CostApplied applied)
        {
            return state;
        }

        var layers = (state?.Layers ?? []).ToList();
        var poolQuantity = state?.PoolQuantity ?? 0m;
        var poolValue = state?.PoolValue ?? 0m;
        var total = state?.AdjustmentTotal ?? 0m;
        var followed = (state?.Followed ?? []).ToList();
        foreach (var line in applied.Lines)
        {
            total += line.Adjustment;
            if (line.Follow is { } follow)
            {
                var at = followed.FindIndex(f => f.Version == follow.Version && f.Line == follow.Line);
                var next = at < 0 ? follow : followed[at] with { Quantity = followed[at].Quantity + follow.Quantity, Actual = followed[at].Actual + follow.Actual, Share = follow.Share is { } share ? (followed[at].Share ?? 0m) + share : followed[at].Share };
                if (at >= 0)
                {
                    followed.RemoveAt(at);
                }

                if (next.Quantity != 0 || next.Actual != 0 || next.Share is not (null or 0m))
                {
                    followed.Add(next);
                }
            }

            var opened = applied.LayersOpened.Where(l => l.Version == line.Version && l.Line == line.Line).ToArray();
            if (line.Kind == StockValuation.MethodChange)
            {
                // Manufacturing I-M6: to FIFO the pool became the line's layer; reversed, the layers become the pool.
                if (opened.Length > 0)
                {
                    poolQuantity = 0m;
                    poolValue = 0m;
                }
                else
                {
                    poolQuantity += layers.Sum(l => l.QuantityLeft);
                    poolValue += layers.Sum(l => l.ValueLeft) + line.Actual;
                    layers.Clear();
                }
            }
            else if (line.Takes.Count > 0)
            {
                foreach (var take in line.Takes)
                {
                    var index = layers.FindIndex(l => l.Version == take.LayerVersion && l.Line == take.LayerLine);
                    if (index < 0)
                    {
                        continue;
                    }

                    var layer = layers[index];
                    layer = line.Kind == StockValuation.Revalue
                        ? layer with { ValueLeft = layer.ValueLeft + take.Value }
                        : layer with { QuantityLeft = layer.QuantityLeft - take.Quantity, ValueLeft = layer.ValueLeft - take.Value };
                    if (layer.QuantityLeft == 0)
                    {
                        layers.RemoveAt(index);
                    }
                    else
                    {
                        layers[index] = layer;
                    }
                }
            }
            else if (opened.Length == 0)
            {
                var quantity = Math.Abs(line.Quantity);
                switch (line.Kind)
                {
                    case StockValuation.Stated or StockValuation.Follows:
                        poolQuantity += quantity;
                        poolValue += line.Actual;
                        break;
                    case StockValuation.Outbound or StockValuation.Fixed:
                        poolQuantity -= quantity;
                        poolValue -= line.Actual;
                        break;
                    case StockValuation.Revalue:
                        poolValue += line.Actual;
                        break;
                }
            }

            layers.AddRange(opened);
        }

        foreach (var added in applied.LayerValues ?? [])
        {
            var at = layers.FindIndex(l => l.Version == added.LayerVersion && l.Line == added.LayerLine);
            if (at >= 0)
            {
                layers[at] = layers[at] with { ValueLeft = layers[at].ValueLeft + added.Value };
            }
        }

        total += applied.Revaluation;
        poolValue += applied.PoolRevaluation;
        var positionDate = applied.FromNotice is not null || applied.ToVersion < applied.FromVersion ? state?.PositionDate : applied.MovementDate;
        return new CostState(applied.ItemNo, applied.LocationCode, applied.ToVersion, positionDate, poolQuantity, poolValue, layers, total, followed.Count == 0 ? null : followed)
        {
            Forwarding = applied.Forwarding,
            PoolLate = applied.PoolLate is { } late ? (late == 0m ? null : late) : state?.PoolLate,
            BackListedFrom = applied.BackListedFrom ?? state?.BackListedFrom,
            LastTaking = applied.Lines.LastOrDefault(l => l.PreviousTaking is not null)?.Version ?? state?.LastTaking ?? (applied.TakingsFrom is null ? null : 0),
            TakingsFrom = applied.TakingsFrom ?? state?.TakingsFrom,
        };
    }

    /// <summary>The cost movement rows a batch writes: one per line, <c>{company}:{item}:{location}:{version}:{line}</c>.</summary>
    public static IReadOnlyList<string> MovementKeys(StreamId stream, CostApplied e) =>
        [.. e.Lines.Select(l => stream.Key + ":" + l.Version.ToString(CultureInfo.InvariantCulture) + ":" + l.Line.ToString(CultureInfo.InvariantCulture))];

    /// <summary>One line's cost movement row, written once.</summary>
    public static CostMovementRow? Movement(string key, CostMovementRow? row, CostApplied e)
    {
        if (row is not null)
        {
            return row;
        }

        var parts = key.Split(':');
        var version = long.Parse(parts[^2], CultureInfo.InvariantCulture);
        var number = int.Parse(parts[^1], CultureInfo.InvariantCulture);
        var line = e.Lines.First(l => l.Version == version && l.Line == number);
        return new CostMovementRow(e.ItemNo, e.LocationCode, line.Version, line.Line, line.Kind, line.Quantity, line.Provisional, line.Actual, line.Adjustment, line.Takes, e.FromVersion, e.ToVersion, line.DocumentNo) { Share = line.Share, Late = line.Late, PoolLate = line.PoolLate, OnHand = line.OnHand, PreviousTaking = line.PreviousTaking };
    }
}
