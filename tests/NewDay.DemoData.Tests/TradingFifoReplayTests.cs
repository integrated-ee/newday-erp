using NewDay.Kernel;
using NewDay.Modules.Inventory;

namespace NewDay.DemoData.Tests;

/// <summary>
/// Erratum DTE41 (docs/specs/demo-data.md 4.12): the run replays the kernel's FIFO costing from the committed movements,
/// and the replay agrees with the kernel to the cent for what the trading scenario posts. The engine's replay is not
/// public, so this test writes the replay the spec describes (with the rules of docs/specs/costing.md, "What is valued,
/// and how" and "Movements from orders") as an independent oracle over the kernel's <c>stock.movement-posted</c> events,
/// and compares it with the kernel's own records: the provisional value on every outbound movement line and the actual
/// cost in every <c>cost.applied</c> line. Then it checks DTE41's observable consequence for the engine's decisions.
/// </summary>
[Collection(TradingRunGroup.Name)]
public sealed class TradingFifoReplayTests(TradingRunFixture fixture)
{
    private RecordedRun Run => fixture.Run.AssertComplete();

    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    [Fact]
    public void DTE41_the_spec_s_FIFO_replay_equals_the_kernel_to_the_cent_for_every_outbound_line_and_every_shipment_s_provisional_value()
    {
        var movements = Run.Kernel.Log.Select(e => e.Event).OfType<StockMovementPosted>()
            .Where(m => Trading.GroupOf(m.ItemNo).Method == "fifo")
            .ToArray();
        Assert.NotEmpty(movements);
        var kernelCost = Run.Kernel.Log.Select(e => e.Event).OfType<CostApplied>()
            .Where(c => Trading.GroupOf(c.ItemNo).Method == "fifo")
            .SelectMany(c => c.Lines.Select(l => (Key: (c.ItemNo, c.LocationCode, l.Version, l.Line), Line: l)))
            .ToDictionary(x => x.Key, x => x.Line);

        var checkedActual = 0;
        var checkedProvisional = 0;
        var shipments = 0;
        var mismatches = new List<string>();
        foreach (var stream in movements.GroupBy(m => (m.ItemNo, m.LocationCode)))
        {
            var replay = new FifoReplay();
            foreach (var movement in stream.OrderBy(m => m.Version))
            {
                for (var i = 0; i < movement.Lines.Count; i++)
                {
                    var line = movement.Lines[i];
                    var key = (stream.Key.ItemNo, stream.Key.LocationCode, movement.Version, i + 1);
                    var where = $"{key.ItemNo}/{key.LocationCode} v{movement.Version} line {i + 1} ({movement.Kind}, {movement.DocumentNo})";

                    // The provisional value of an outbound line: round(stream value × q ÷ on hand), the last unit exactly V.
                    if (line.Valuation == StockValuation.Outbound)
                    {
                        var provisional = replay.Provisional(-line.Quantity);
                        checkedProvisional++;
                        shipments += movement.Kind == StockMovementKind.Shipment ? 1 : 0;
                        if (provisional != Math.Abs(line.Value))
                        {
                            mismatches.Add($"{where}: provisional {Math.Abs(line.Value)}, the replay gives {provisional}");
                        }
                    }

                    var actual = replay.Apply(movement.Version, i + 1, line);
                    if (actual is { } a && kernelCost.TryGetValue(key, out var costed))
                    {
                        checkedActual++;
                        if (a != costed.Actual)
                        {
                            mismatches.Add($"{where}: actual {costed.Actual}, the replay gives {a}");
                        }
                    }
                }
            }
        }

        Assert.True(mismatches.Count == 0, string.Join(Environment.NewLine, mismatches));
        Assert.True(shipments > 0, "No FIFO shipment was replayed.");
        Assert.True(checkedProvisional >= shipments && checkedActual > checkedProvisional, $"{checkedActual} actual and {checkedProvisional} provisional values compared.");

        // Every outbound FIFO line was costed, so the comparison covered them all.
        var outbound = movements.SelectMany(m => m.Lines.Select((l, i) => (m, l, Line: i + 1))).Where(x => x.l.Valuation == StockValuation.Outbound).ToArray();
        Assert.All(outbound, x => Assert.True(kernelCost.ContainsKey((x.m.ItemNo, x.m.LocationCode, x.m.Version, x.Line)), $"{x.m.ItemNo} v{x.m.Version} line {x.Line} was never costed."));
    }

    [Fact]
    public void DTE41_every_FIFO_price_difference_follows_or_precedes_a_shipment_of_that_month_whose_actual_cost_differs_from_its_provisional()
    {
        // DTE41's decision: a difference only when a CA line that month is certain, by (a) a shipment earlier this month
        // costed at least EUR 0.05 off its provisional, or (b) the first shipment on the invoice's day, after it.
        var shipmentDates = Run.Kernel.Log.Select(e => e.Event).OfType<StockMovementPosted>()
            .Where(m => m.Kind == StockMovementKind.Shipment && Trading.GroupOf(m.ItemNo).Method == "fifo")
            .ToDictionary(m => (m.ItemNo, m.LocationCode, m.Version), m => m.PostingDate);
        var costedShipments = Run.Kernel.Log.Select(e => e.Event).OfType<CostApplied>()
            .SelectMany(c => c.Lines.Where(l => shipmentDates.ContainsKey((c.ItemNo, c.LocationCode, l.Version)))
                .Select(l => (Item: c.ItemNo, Date: shipmentDates[(c.ItemNo, c.LocationCode, l.Version)], Off: Math.Abs(l.Actual - l.Provisional))))
            .ToArray();

        var invoiceDate = Run.Events("purchase.invoice-posted").ToDictionary(i => i.Str("no"), i => i.Date("postingDate"), StringComparer.Ordinal);
        var differences = Run.Events("purchase.receipt-invoiced")
            .SelectMany(e => e.Arr("lines").Where(l => l.Dec("difference") != 0m && Trading.GroupOf(l.Str("itemNo")).Method == "fifo")
                .Select(l => (Item: l.Str("itemNo"), Date: invoiceDate[e.Str("invoiceNo")])))
            .Distinct()
            .ToArray();
        Assert.NotEmpty(differences);
        Assert.All(differences, d =>
        {
            var month = Demo.MonthStart(d.Date);
            var earlier = costedShipments.Any(s => s.Item == d.Item && s.Date >= month && s.Date <= d.Date && s.Off >= 0.05m);
            var sameDay = costedShipments.Any(s => s.Item == d.Item && s.Date == d.Date && s.Off > 0m);
            Assert.True(earlier || sameDay, $"FIFO item {d.Item} got a price difference on {d.Date} without a shipment that month costed off its provisional.");
        });
    }

    /// <summary>
    /// The FIFO cost state of one item and location, as docs/specs/costing.md defines it: open layers oldest first, the
    /// provisional value and quantity of the stock stream, and what is left to follow of each outbound line.
    /// </summary>
    private sealed class FifoReplay
    {
        private readonly List<Layer> _layers = [];
        private readonly Dictionary<(long Version, int Line), (decimal Quantity, decimal Actual)> _followable = [];
        private decimal _provisionalValue;
        private decimal _quantity;

        /// <summary>round(V × q ÷ Q) of the provisional value before the line; the last unit takes exactly V.</summary>
        public decimal Provisional(decimal q) => q == _quantity ? _provisionalValue : Round(_provisionalValue * q / _quantity);

        /// <summary>Applies one line; returns its actual cost as <see cref="CostAppliedLine.Actual"/> records it, or null for none.</summary>
        public decimal? Apply(long version, int line, StockMovementLine row)
        {
            _provisionalValue += row.Value;
            _quantity += row.Quantity;
            switch (row.Valuation)
            {
                case StockValuation.Stated:
                    _layers.Add(new Layer(version, line, row.Quantity, row.Value));
                    return Math.Abs(row.Value);

                case StockValuation.Outbound:
                {
                    var actual = Take(-row.Quantity, own: null);
                    _followable[(version, line)] = (-row.Quantity, actual);
                    return actual;
                }

                case StockValuation.Fixed:
                    return Take(-row.Quantity, own: row.Paired is { } p ? (p.Version, p.Line) : null);

                case StockValuation.Follows:
                {
                    var paired = row.Paired ?? throw new InvalidOperationException($"A follows line v{version} line {line} names no line.");
                    var (left, leftActual) = _followable[(paired.Version, paired.Line)];
                    var actual = row.Quantity == left ? leftActual : Round(leftActual * row.Quantity / left);
                    _followable[(paired.Version, paired.Line)] = (left - row.Quantity, leftActual - actual);
                    _layers.Add(new Layer(version, line, row.Quantity, actual));
                    return actual;
                }

                case StockValuation.Revalue:
                {
                    var paired = row.Paired ?? throw new InvalidOperationException($"A revalue line v{version} line {line} names no layer.");
                    var layer = _layers.SingleOrDefault(l => l.Version == paired.Version && l.Line == paired.Line);
                    if (layer is null || row.Difference is not { } d)
                    {
                        return layer is null ? 0m : row.Value;
                    }

                    var share = Math.Max(Round(d * layer.QuantityLeft / layer.QuantityIn), -layer.ValueLeft);
                    layer.ValueLeft += share;
                    return share;
                }

                default:
                    return null;
            }
        }

        private decimal Take(decimal quantity, (long Version, int Line)? own)
        {
            var order = _layers.Where(l => l.QuantityLeft > 0m).ToList();
            if (own is { } o && order.FirstOrDefault(l => l.Version == o.Version && l.Line == o.Line) is { } first)
            {
                order.Remove(first);
                order.Insert(0, first);
            }

            var need = quantity;
            var total = 0m;
            foreach (var layer in order)
            {
                if (need == 0m)
                {
                    break;
                }

                var taken = Math.Min(need, layer.QuantityLeft);
                var value = taken == layer.QuantityLeft ? layer.ValueLeft : Round(layer.ValueLeft * taken / layer.QuantityLeft);
                layer.QuantityLeft -= taken;
                layer.ValueLeft -= value;
                total += value;
                need -= taken;
            }

            if (need != 0m)
            {
                throw new InvalidOperationException($"The replay has no layer for {need} more units.");
            }

            _layers.RemoveAll(l => l.QuantityLeft == 0m);
            return total;
        }

        private sealed class Layer(long version, int line, decimal quantityIn, decimal valueIn)
        {
            public long Version { get; } = version;

            public int Line { get; } = line;

            public decimal QuantityIn { get; } = quantityIn;

            public decimal QuantityLeft { get; set; } = quantityIn;

            public decimal ValueLeft { get; set; } = valueIn;
        }
    }
}
