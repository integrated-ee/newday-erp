using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Npgsql;
using Spike.Harness;
using Spike.Model;

namespace Spike.Paths.Costing;

/// <summary>
/// Checks of the costing invariants, run once the costing worker has caught up. They read the
/// stored layers and consumptions and compare them with the movements in the events, which the
/// costing engine never writes.
/// </summary>
internal static class CostingChecks
{
    public const string Inventory = "Inventory account = value on hand = value of the open FIFO layers";
    public const string Consumption = "FIFO layers consumed = shipped quantity, oldest layer first";
    public const string Replay = "Replaying the movements from the events in one pass gives the same costs to the cent";
    public const string CostEvents = "Replaying the costing events rebuilds the cost layers and the cost state";

    private sealed record Key(Guid Item, Guid Location);

    private sealed class Store
    {
        public Dictionary<Key, List<CostLayer>> Layers { get; } = [];
        public Dictionary<Key, List<LayerTake>> Takes { get; } = [];
        public Dictionary<Key, List<StockMovement>> Movements { get; } = [];
        public Dictionary<Key, (decimal Quantity, decimal Value)> Stock { get; } = [];
        public Dictionary<Key, (long Version, long Applied, long NextLayer, decimal ValueAdjustment)> CostState { get; } = [];
        public Dictionary<Key, List<CostApplied>> CostEvents { get; } = [];
        public decimal InventoryAccount { get; set; }
    }

    public static async Task<IReadOnlyList<Check>> RunAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        var store = await LoadAsync(conn, ct).ConfigureAwait(false);
        return [InventoryCheck(store), ConsumptionCheck(store), ReplayCheck(store), CostEventsCheck(store)];
    }

    /// <summary>
    /// Rebuilds every item/location's layers and cost state from its costing events alone (the
    /// opening layers are seed data) and compares them with the tables.
    /// </summary>
    private static Check CostEventsCheck(Store s)
    {
        int layerDifferences = 0, stateDifferences = 0;
        var examples = new List<string>();
        foreach (var (key, state) in s.CostState)
        {
            var stored = (s.Layers.GetValueOrDefault(key) ?? []).ToDictionary(l => l.LayerNo);
            var layers = stored.Values.Where(l => l.LayerNo == 0)
                .ToDictionary(l => l.LayerNo, l => l with { RemainingQuantity = l.Quantity, RemainingValue = l.Value });
            // The seed: costed up to the opening stock version 1, next layer 1, no adjustment.
            long version = 0, applied = 1, next = 1;
            decimal adjustment = 0;
            var events = s.CostEvents.GetValueOrDefault(key) ?? [];
            if (events.Count > 0) applied = events[^1].ToVersion;
            foreach (var e in events)
            {
                version++;
                foreach (var l in e.NewLayers)
                {
                    layers[l.LayerNo] = l with { RemainingQuantity = l.Quantity, RemainingValue = l.Value };
                    next = Math.Max(next, l.LayerNo + 1);
                }
                foreach (var t in e.Takes)
                    if (layers.TryGetValue(t.LayerNo, out var l))
                        layers[t.LayerNo] = l with { RemainingQuantity = l.RemainingQuantity - t.Quantity, RemainingValue = l.RemainingValue - t.Value };
                adjustment += e.Lines.Where(x => x.Account == Accounts.Inventory).Sum(x => x.Amount) - e.StockValueChange;
            }
            var diff = layers.Values.Except(stored.Values).Count() + stored.Values.Except(layers.Values).Count();
            layerDifferences += diff;
            var stateDiffers = (version, applied, next, adjustment) != (state.Version, state.Applied, state.NextLayer, state.ValueAdjustment);
            if (stateDiffers) stateDifferences++;
            if ((diff > 0 || stateDiffers) && examples.Count < 3)
                examples.Add($"{key.Item}/{key.Location}: rebuilt v{version} applied {applied} next {next} adj {adjustment}, stored v{state.Version} applied {state.Applied} next {state.NextLayer} adj {state.ValueAdjustment}, {diff} layers differ");
        }
        return new(CostEvents, layerDifferences + stateDifferences == 0,
            $"{s.CostEvents.Values.Sum(e => e.Count)} costing events over {s.CostState.Count} item/locations: {layerDifferences} layers and {stateDifferences} cost states differ"
            + (examples.Count > 0 ? " — e.g. " + string.Join("; ", examples) : ""));
    }

    private static Check InventoryCheck(Store s)
    {
        var layerValue = s.Layers.Values.SelectMany(l => l).Sum(l => l.RemainingValue);
        var stockValue = s.Stock.Values.Sum(v => v.Value);
        var keys = s.Stock.Keys.Union(s.Layers.Keys).ToList();
        var differ = keys.Count(k =>
        {
            var layers = s.Layers.GetValueOrDefault(k) ?? [];
            var stock = s.Stock.GetValueOrDefault(k);
            return stock.Quantity != layers.Sum(l => l.RemainingQuantity) || stock.Value != layers.Sum(l => l.RemainingValue);
        });
        return new(Inventory, s.InventoryAccount == stockValue && stockValue == layerValue && differ == 0,
            string.Create(CultureInfo.InvariantCulture,
                $"account {s.InventoryAccount:0.00}, on hand {stockValue:0.00}, open layers {layerValue:0.00}; {differ} of {keys.Count} item/locations where quantity or value on hand differs from its layers"));
    }

    /// <summary>
    /// Replays the stored consumptions against the movements, in stream order, without the costing
    /// engine: every outbound movement took exactly its quantity, from layers that existed, never
    /// more than they held, and never while an older layer still had some left.
    /// </summary>
    private static Check ConsumptionCheck(Store s)
    {
        int quantityMismatches = 0, notOutbound = 0, outOfOrder = 0, overConsumed = 0, remainingMismatches = 0, receiptsWithoutLayer = 0;
        var examples = new List<string>();
        void Example(string e)
        {
            if (examples.Count < 3) examples.Add(e);
        }
        foreach (var (key, movements) in s.Movements)
        {
            var layers = (s.Layers.GetValueOrDefault(key) ?? []).ToDictionary(l => l.LayerNo);
            var inbound = movements.Where(m => m.Inbound).Select(m => m.Version).ToHashSet();
            // Layers not created by a movement in the events (the opening layer) are there from the start.
            var remaining = layers.Values.Where(l => !inbound.Contains(l.SourceVersion)).ToDictionary(l => l.LayerNo, l => l.Quantity);
            var takes = (s.Takes.GetValueOrDefault(key) ?? []).GroupBy(t => t.MovementVersion).ToDictionary(g => g.Key, g => g.OrderBy(t => t.LayerNo).ToList());
            notOutbound += takes.Keys.Count(v => !movements.Any(m => m.Version == v && !m.Inbound));
            foreach (var m in movements.OrderBy(m => m.Version))
            {
                if (m.Inbound)
                {
                    if (layers.Values.FirstOrDefault(l => l.SourceVersion == m.Version) is { } created) remaining[created.LayerNo] = created.Quantity;
                    else receiptsWithoutLayer++;
                    continue;
                }
                var mine = takes.GetValueOrDefault(m.Version) ?? [];
                if (mine.Sum(t => t.Quantity) != m.Quantity)
                {
                    quantityMismatches++;
                    Example($"{key.Item}/{key.Location} v{m.Version} shipped {m.Quantity}, took {mine.Sum(t => t.Quantity)}");
                }
                foreach (var t in mine)
                {
                    if (!remaining.TryGetValue(t.LayerNo, out var left) || t.Quantity > left)
                    {
                        overConsumed++;
                        continue;
                    }
                    if (remaining.Any(r => r.Key < t.LayerNo && r.Value > 0))
                    {
                        outOfOrder++;
                        Example($"{key.Item}/{key.Location} v{m.Version} took layer {t.LayerNo} while an older one had stock left");
                    }
                    remaining[t.LayerNo] = left - t.Quantity;
                }
            }
            remainingMismatches += layers.Values.Count(l => remaining.GetValueOrDefault(l.LayerNo, l.Quantity) != l.RemainingQuantity);
        }
        var shipped = s.Movements.Values.SelectMany(m => m).Where(m => !m.Inbound).ToList();
        var bad = quantityMismatches + notOutbound + outOfOrder + overConsumed + remainingMismatches + receiptsWithoutLayer;
        return new(Consumption, bad == 0,
            string.Create(CultureInfo.InvariantCulture,
                $"{shipped.Count} shipments ({shipped.Sum(m => m.Quantity):0} units) against {s.Layers.Values.Sum(l => l.Count)} layers: "
                + $"{quantityMismatches} took other than their quantity, {outOfOrder} takes out of FIFO order, {overConsumed} from a layer without enough left, "
                + $"{notOutbound} consumptions not by a shipment, {receiptsWithoutLayer} receipts without a layer, {remainingMismatches} layers whose remaining quantity disagrees")
            + (examples.Count > 0 ? " — e.g. " + string.Join("; ", examples) : ""));
    }

    /// <summary>
    /// Costs every movement again from the opening layer in one pass (one batch per item and
    /// location, whatever the worker's batches were) and compares every take and every layer.
    /// </summary>
    private static Check ReplayCheck(Store s)
    {
        var time = Stopwatch.StartNew();
        int takeDifferences = 0, layerDifferences = 0, failed = 0;
        decimal costDifference = 0;
        var examples = new List<string>();
        foreach (var (key, movements) in s.Movements)
        {
            var stored = s.Layers.GetValueOrDefault(key) ?? [];
            var opening = stored.Where(l => l.LayerNo == 0).Select(l => l with { RemainingQuantity = l.Quantity, RemainingValue = l.Value }).ToList();
            FifoResult replay;
            try
            {
                replay = Fifo.Apply(opening, 1, movements.OrderBy(m => m.Version).ToList());
            }
            catch (CostingException e)
            {
                failed++;
                if (examples.Count < 3) examples.Add($"{key.Item}/{key.Location}: {e.Code}");
                continue;
            }
            var storedTakes = s.Takes.GetValueOrDefault(key) ?? [];
            takeDifferences += replay.Takes.Except(storedTakes).Count() + storedTakes.Except(replay.Takes).Count();
            costDifference += Math.Abs(replay.Takes.Sum(t => t.Value) - storedTakes.Sum(t => t.Value));
            var replayed = replay.NewLayers.Concat(replay.ChangedLayers).Concat(opening.Where(o => !replay.ChangedLayers.Any(c => c.LayerNo == o.LayerNo))).ToList();
            var diff = replayed.Except(stored).Count() + stored.Except(replayed).Count();
            layerDifferences += diff;
            if ((diff > 0 || replay.Takes.Except(storedTakes).Any()) && examples.Count < 3)
                examples.Add($"{key.Item}/{key.Location}: e.g. replayed {replay.Takes.Except(storedTakes).FirstOrDefault()?.ToString() ?? "-"}, stored {storedTakes.Except(replay.Takes).FirstOrDefault()?.ToString() ?? "-"}");
        }
        var count = s.Movements.Values.Sum(m => m.Count);
        var seconds = time.Elapsed.TotalSeconds;
        return new(Replay, takeDifferences + layerDifferences + failed == 0,
            string.Create(CultureInfo.InvariantCulture,
                $"{count} movements of {s.Movements.Count} item/locations recosted in {seconds * 1000:0} ms ({(seconds > 0 ? count / seconds : 0):0} movements/s): "
                + $"{takeDifferences} layer takes and {layerDifferences} layers differ, {costDifference:0.00} total cost difference, {failed} item/locations could not be costed")
            + (examples.Count > 0 ? " — " + string.Join("; ", examples) : ""));
    }

    /// <summary>Everything costing can change, as one string: equal before and after means nothing changed.</summary>
    public static async Task<string> FingerprintAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT concat_ws(' | ',
                'journal ' || (SELECT count(*) || ' lines, ' || coalesce(sum(abs(amount)), 0) FROM journal_line),
                'events ' || (SELECT count(*) FROM event),
                'commands ' || (SELECT count(*) FROM command_log),
                'consumptions ' || (SELECT count(*) || ', ' || coalesce(sum(quantity), 0) || ', ' || coalesce(sum(value), 0) FROM cost_consumption),
                'layers ' || (SELECT count(*) || ', ' || coalesce(sum(remaining_quantity), 0) || ', ' || coalesce(sum(remaining_value), 0) FROM cost_layer),
                'cost state ' || (SELECT sum(applied_version) || ', ' || sum(version) || ', ' || sum(next_layer) || ', ' || sum(value_adjustment) FROM cost_state),
                'stock ' || (SELECT sum(quantity) || ', ' || sum(value) || ', ' || sum(version) FROM stock))
            """, conn);
        return (string)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
    }

    /// <summary>Movements waiting for their cost, across all items and locations.</summary>
    public static async Task<long> PendingMovementsAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT coalesce(sum(movements), 0)::bigint FROM cost_pending", conn);
        return (long)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
    }

    private static async Task<Store> LoadAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        var s = new Store();
        static List<T> Of<T>(Dictionary<Key, List<T>> d, Key k) => d.TryGetValue(k, out var l) ? l : d[k] = [];
        await foreach (var r in Rows(conn, "SELECT item_id, location_id, layer_no, quantity, value, remaining_quantity, remaining_value, source_version FROM cost_layer", ct).ConfigureAwait(false))
            Of(s.Layers, new(r.GetGuid(0), r.GetGuid(1))).Add(new(r.GetInt64(2), r.GetDecimal(3), r.GetDecimal(4), r.GetDecimal(5), r.GetDecimal(6), r.GetInt64(7)));
        await foreach (var r in Rows(conn, "SELECT item_id, location_id, movement_version, layer_no, quantity, value FROM cost_consumption", ct).ConfigureAwait(false))
            Of(s.Takes, new(r.GetGuid(0), r.GetGuid(1))).Add(new(r.GetInt64(2), r.GetInt64(3), r.GetDecimal(4), r.GetDecimal(5)));
        await foreach (var r in Rows(conn, "SELECT stream_version, type, data::text, (data->>'itemId')::uuid, (data->>'locationId')::uuid FROM event WHERE type IN ('GoodsShipped', 'GoodsReceived')", ct).ConfigureAwait(false))
            Of(s.Movements, new(r.GetGuid(3), r.GetGuid(4))).Add(CostingWorker.ToMovement(r.GetInt64(0), r.GetString(1), r.GetString(2)));
        await foreach (var r in Rows(conn, "SELECT item_id, location_id, version, applied_version, next_layer, value_adjustment FROM cost_state", ct).ConfigureAwait(false))
            s.CostState[new(r.GetGuid(0), r.GetGuid(1))] = (r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.GetDecimal(5));
        await foreach (var r in Rows(conn, "SELECT data::text FROM event WHERE type = 'CostApplied' ORDER BY stream_id, stream_version", ct).ConfigureAwait(false))
        {
            var e = JsonSerializer.Deserialize<CostApplied>(r.GetString(0), OwnTables.EventJson.Options)!;
            Of(s.CostEvents, new(e.ItemId, e.LocationId)).Add(e);
        }
        // Value on hand: the stock row plus what adjustments kept in the cost state.
        await foreach (var r in Rows(conn, "SELECT item_id, location_id, s.quantity, s.value + c.value_adjustment FROM stock s JOIN cost_state c USING (item_id, location_id)", ct).ConfigureAwait(false))
            s.Stock[new(r.GetGuid(0), r.GetGuid(1))] = (r.GetDecimal(2), r.GetDecimal(3));
        await foreach (var r in Rows(conn, $"SELECT coalesce(sum(amount), 0) FROM journal_line WHERE account = '{Accounts.Inventory}'", ct).ConfigureAwait(false))
            s.InventoryAccount = r.GetDecimal(0);
        return s;
    }

    private static async IAsyncEnumerable<NpgsqlDataReader> Rows(NpgsqlConnection conn, string sql,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) yield return r;
    }
}
