using System.Globalization;
using System.Text.Json;
using Npgsql;
using Spike.Model;
using Spike.Paths.OwnTables;

namespace Spike.Paths.Costing;

public enum CostingMode
{
    /// <summary>
    /// The costing split of the design doc: a shipment posts its quantity at a provisional cost (the
    /// moving average of the stock row) under the item/location lock; the costing worker assigns
    /// FIFO layers afterwards and appends the adjustment. The worker writes only costing rows (the
    /// adjustment to the value on hand is kept in the cost state), so it never takes the stock lock.
    /// </summary>
    Deferred,

    /// <summary>
    /// The split, but the worker also moves the stock row's value by each adjustment, so it takes the
    /// item/location lock that shipments take.
    /// </summary>
    DeferredOnStockRow,

    /// <summary>For comparison: no split. A shipment consumes FIFO layers and posts their actual cost when it posts.</summary>
    Inline,
}

// Event payloads of the costing variants. Movements go on the item/location's stock stream; the
// costing engine's work goes on its cost stream.
internal sealed record GoodsShipped(Guid ItemId, Guid LocationId, decimal Quantity, decimal Value, DateOnly PostingDate, IReadOnlyList<JournalLine> Lines);
internal sealed record GoodsReceived(Guid ItemId, Guid LocationId, decimal Quantity, decimal Value, DateOnly PostingDate, IReadOnlyList<JournalLine> Lines);
internal sealed record CostApplied(
    Guid ItemId, Guid LocationId, long FromVersion, long ToVersion,
    IReadOnlyList<CostLayer> NewLayers, IReadOnlyList<LayerTake> Takes, IReadOnlyList<OutboundCost> Outbound,
    decimal StockValueChange, IReadOnlyList<JournalLine> Lines);
internal sealed record PeriodClosed(DateOnly PeriodStart);

/// <summary>A stock movement: quantity and value change by the given amounts; the version must be the next one.</summary>
internal sealed record MoveStock(Guid ItemId, Guid LocationId, decimal Quantity, decimal Value, long Version) : ProjectionWrite
{
    // Relative, so a cost adjustment that changed the value since phase 1 is kept, not overwritten.
    public override NpgsqlBatchCommand ToCommand() => Sql.Command(
        "UPDATE stock SET quantity = quantity + $3, value = value + $4, version = $5 WHERE item_id = $1 AND location_id = $2 AND version = $5 - 1",
        ItemId, LocationId, Quantity, Value, Version);
}

/// <summary>A cost adjustment's change to the value of stock on hand. Not a movement, so no version.</summary>
internal sealed record AddStockValue(Guid ItemId, Guid LocationId, decimal Value) : ProjectionWrite
{
    public override NpgsqlBatchCommand ToCommand() => Sql.Command(
        "UPDATE stock SET value = value + $3 WHERE item_id = $1 AND location_id = $2", ItemId, LocationId, Value);
}

/// <summary>
/// Moves costing on. <see cref="ValueAdjustment"/> is added to the adjustment the cost state keeps of
/// the value on hand, when the stock row itself is not adjusted.
/// </summary>
internal sealed record SetCostState(Guid ItemId, Guid LocationId, long AppliedVersion, long NextLayer, long Version, decimal ValueAdjustment) : ProjectionWrite
{
    public override NpgsqlBatchCommand ToCommand() => Sql.Command("""
        UPDATE cost_state SET applied_version = $3, next_layer = $4, version = $5, value_adjustment = value_adjustment + $6
        WHERE item_id = $1 AND location_id = $2 AND version = $5 - 1
        """, ItemId, LocationId, AppliedVersion, NextLayer, Version, ValueAdjustment);
}

internal sealed record InsertLayers(Guid ItemId, Guid LocationId, IReadOnlyList<CostLayer> Layers) : ProjectionWrite
{
    public override int ExpectedRows => Layers.Count;

    public override NpgsqlBatchCommand ToCommand() => Sql.Command("""
        INSERT INTO cost_layer SELECT $1, $2, n, q, v, rq, rv, s
        FROM unnest($3::bigint[], $4::numeric[], $5::numeric[], $6::numeric[], $7::numeric[], $8::bigint[]) AS x(n, q, v, rq, rv, s)
        """, ItemId, LocationId,
        Layers.Select(l => l.LayerNo).ToArray(), Layers.Select(l => l.Quantity).ToArray(), Layers.Select(l => l.Value).ToArray(),
        Layers.Select(l => l.RemainingQuantity).ToArray(), Layers.Select(l => l.RemainingValue).ToArray(), Layers.Select(l => l.SourceVersion).ToArray());
}

internal sealed record UpdateLayers(Guid ItemId, Guid LocationId, IReadOnlyList<CostLayer> Layers) : ProjectionWrite
{
    public override int ExpectedRows => Layers.Count;

    public override NpgsqlBatchCommand ToCommand() => Sql.Command("""
        UPDATE cost_layer l SET remaining_quantity = x.rq, remaining_value = x.rv
        FROM unnest($3::bigint[], $4::numeric[], $5::numeric[]) AS x(n, rq, rv)
        WHERE l.item_id = $1 AND l.location_id = $2 AND l.layer_no = x.n
        """, ItemId, LocationId,
        Layers.Select(l => l.LayerNo).ToArray(), Layers.Select(l => l.RemainingQuantity).ToArray(), Layers.Select(l => l.RemainingValue).ToArray());
}

internal sealed record InsertTakes(Guid ItemId, Guid LocationId, IReadOnlyList<LayerTake> Takes, Guid CommandId) : ProjectionWrite
{
    public override int ExpectedRows => Takes.Count;

    public override NpgsqlBatchCommand ToCommand() => Sql.Command("""
        INSERT INTO cost_consumption SELECT $1, $2, m, n, q, v, $7
        FROM unnest($3::bigint[], $4::bigint[], $5::numeric[], $6::numeric[]) AS x(m, n, q, v)
        """, ItemId, LocationId,
        Takes.Select(t => t.MovementVersion).ToArray(), Takes.Select(t => t.LayerNo).ToArray(),
        Takes.Select(t => t.Quantity).ToArray(), Takes.Select(t => t.Value).ToArray(), CommandId);
}

internal sealed record MarkPeriodClosed(DateOnly Start) : ProjectionWrite
{
    public override NpgsqlBatchCommand ToCommand() => Sql.Command("UPDATE period SET closed = true WHERE start_date = $1 AND NOT closed", Start);
}

/// <summary>A cost state row as phase 1 or 2 read it, with its open layers in FIFO order.</summary>
internal sealed record CostStateRow(long Version, long AppliedVersion, long NextLayer, IReadOnlyList<CostLayer> Open);

internal static class CostingSnapshot
{
    public static IReadOnlyList<(DateOnly Start, bool Closed)> Periods(this Snapshot s) =>
        ParsePeriods(Row(s, RowKind.Periods, _ => true)?[0] as string);

    public static IReadOnlyList<(DateOnly Start, bool Closed)> ParsePeriods(string? token) =>
        string.IsNullOrEmpty(token)
            ? []
            : token.Split(',').Select(p => p.Split('=')).Select(p => (DateOnly.ParseExact(p[0], "yyyy-MM-dd", CultureInfo.InvariantCulture), p[1] == "closed")).ToList();

    /// <summary>The stock row, read with a version token or a version-and-value token.</summary>
    public static (decimal Quantity, decimal Value, long Version) StockRow(this Snapshot s, Guid item, Guid location)
    {
        if (s.Results.FirstOrDefault(r => r.Read.Kind == RowKind.StockWithValue && r.Read.Id == item && r.Read.Location == location) is { Row: { } row })
            return ((decimal)row[1]!, (decimal)row[2]!, (long)row[3]!);
        return s.Stock(item, location);
    }

    public static long CostPending(this Snapshot s) => (long)(Row(s, RowKind.CostPending, _ => true)?[0] ?? 0L);

    public static CostStateRow CostState(this Snapshot s, Guid item, Guid location)
    {
        var row = Row(s, RowKind.CostState, r => r.Id == item && r.Location == location)
                  ?? throw new InvalidOperationException($"No cost state for {item}/{location}");
        using var json = JsonDocument.Parse((string)row[3]!);
        var open = json.RootElement.EnumerateArray().Select(a => new CostLayer(
            a[0].GetInt64(), a[1].GetDecimal(), a[2].GetDecimal(), a[3].GetDecimal(), a[4].GetDecimal(), a[5].GetInt64())).ToList();
        return new CostStateRow((long)row[0]!, (long)row[1]!, (long)row[2]!, open);
    }

    private static object?[]? Row(Snapshot s, RowKind kind, Func<Read, bool> match) =>
        s.Results.FirstOrDefault(r => r.Read.Kind == kind && match(r.Read)) is { } found
            ? found.Row
            : throw new InvalidOperationException($"The handler read a {kind} row its plan does not declare");
}

/// <summary>
/// Handlers of the costing variants. Inventory commands (shipments, receipts), the costing
/// worker's <see cref="ApplyCost"/> and <see cref="ClosePeriod"/> are handled here; everything else
/// by the own-tables <see cref="Handlers"/>. Pure, like them.
/// </summary>
internal sealed class CostingHandlers(CostingMode mode, Sabotage sabotage) : ICommandHandlers
{
    public IReadOnlyList<Read> Plan(Command command, IReadOnlyList<Location> locations) => command switch
    {
        PostShipment c => Movement(c.ItemId, c.LocationId, usesValue: true),
        PostReceipt c => Movement(c.ItemId, c.LocationId, usesValue: false),
        ApplyCost c => [Read.CostState(c.ItemId, c.LocationId, forWrite: true), Read.Periods(forWrite: false)],
        ClosePeriod c => [Read.Periods(forWrite: true), Read.CostPending(c.PeriodStart.AddMonths(1).AddDays(-1))],
        RunCostAdjustment => throw new NotSupportedException("Revaluation at a unit cost is not modelled in the FIFO costing variants"),
        _ => Handlers.Plan(command, locations),
    };

    /// <summary>
    /// A movement writes its stock row and reads the periods; at posting under FIFO-inline it also
    /// consumes the layers. Where the worker changes the stock row's value, a changed value
    /// invalidates a shipment's provisional cost like a changed version does (a receipt does not
    /// use the value: its write is relative).
    /// </summary>
    private Read[] Movement(Guid item, Guid location, bool usesValue) => mode switch
    {
        CostingMode.Inline => [Read.Stock(item, location, forWrite: true), Read.CostState(item, location, forWrite: true), Read.Periods(forWrite: false)],
        CostingMode.DeferredOnStockRow when usesValue => [Read.StockWithValue(item, location, forWrite: true), Read.Periods(forWrite: false)],
        _ => [Read.Stock(item, location, forWrite: true), Read.Periods(forWrite: false)],
    };

    public IEnumerable<string> WriteOnlyLocks(Command command) => command switch
    {
        // Writes the stock row's value without reading it.
        ApplyCost c when mode == CostingMode.DeferredOnStockRow => [Streams.Stock(c.ItemId, c.LocationId)],
        _ => Handlers.WriteOnlyLocks(command),
    };

    public string? Series(Command command) => Handlers.Series(command);

    public Decision Decide(Command command, Snapshot snapshot) => command switch
    {
        PostShipment c => Ship(c, snapshot),
        PostReceipt c => Receive(c, snapshot),
        ApplyCost c => Apply(c, snapshot),
        ClosePeriod c => Close(c, snapshot),
        _ => Handlers.Decide(command, snapshot),
    };

    private Decision Ship(PostShipment c, Snapshot s)
    {
        if (!Periods.IsOpen(c.PostingDate, s.Periods())) return Decision.Refuse("period.closed");
        var (quantity, value, version) = s.StockRow(c.ItemId, c.LocationId);
        if (quantity < c.Quantity && !sabotage.HasFlag(Sabotage.ShipWithoutStockCheck)) return Decision.Refuse("stock.insufficient");
        var movement = new StockMovement(version + 1, false, c.Quantity, 0, c.PostingDate);

        var costing = mode == CostingMode.Inline ? CostAtPosting(c.CommandId, c.ItemId, c.LocationId, movement, s) : null;
        // Provisional cost: the moving average of the stock on hand. FIFO-inline posts the actual cost.
        var shipped = costing?.Outbound is [var o] ? o.Actual
            : c.Quantity >= quantity ? value
            : Posting.Round(value * c.Quantity / quantity);
        IReadOnlyList<JournalLine> lines = [new(Accounts.Cogs, shipped, Dimensions.None), new(Accounts.Inventory, -shipped, Dimensions.None)];
        return new(
            [new(Streams.Stock(c.ItemId, c.LocationId), version + 1, nameof(GoodsShipped),
                new GoodsShipped(c.ItemId, c.LocationId, c.Quantity, shipped, c.PostingDate, lines)), .. costing?.Events ?? []],
            [new MoveStock(c.ItemId, c.LocationId, -c.Quantity, -shipped, version + 1), .. costing?.Writes ?? []],
            lines, c.PostingDate);
    }

    private Decision Receive(PostReceipt c, Snapshot s)
    {
        if (!Periods.IsOpen(c.PostingDate, s.Periods())) return Decision.Refuse("period.closed");
        var (_, _, version) = s.StockRow(c.ItemId, c.LocationId);
        var lines = Posting.Receipt(c);
        if (sabotage.HasFlag(Sabotage.ReceiptCentOff))
            lines = [lines[0] with { Amount = lines[0].Amount + 0.01m }, lines[1] with { Amount = lines[1].Amount - 0.01m }];
        var value = lines[0].Amount;
        var costing = mode == CostingMode.Inline
            ? CostAtPosting(c.CommandId, c.ItemId, c.LocationId, new StockMovement(version + 1, true, c.Quantity, value, c.PostingDate), s)
            : null;
        return new(
            [new(Streams.Stock(c.ItemId, c.LocationId), version + 1, nameof(GoodsReceived),
                new GoodsReceived(c.ItemId, c.LocationId, c.Quantity, value, c.PostingDate, lines)), .. costing?.Events ?? []],
            [new MoveStock(c.ItemId, c.LocationId, c.Quantity, value, version + 1), .. costing?.Writes ?? []],
            lines, c.PostingDate);
    }

    private sealed record Costed(IReadOnlyList<NewEvent> Events, IReadOnlyList<ProjectionWrite> Writes, IReadOnlyList<OutboundCost> Outbound);

    /// <summary>FIFO-inline: the movement is costed in its own transaction, so it posts at actual cost and nothing is pending.</summary>
    private Costed CostAtPosting(Guid commandId, Guid item, Guid location, StockMovement movement, Snapshot s)
    {
        var state = s.CostState(item, location);
        var fifo = RunFifo(state, [movement]);
        // The shipment posts the actual cost itself, so the costing engine has nothing to adjust.
        var outbound = fifo.Outbound.Select(o => o with { Provisional = o.Actual }).ToList();
        var (events, writes) = CostingWork(commandId, item, location, state, movement.Version - 1, movement.Version, fifo, outbound, [], onStockRow: true);
        events = DropTakesIfBroken(events);
        return new(events, writes, outbound);
    }

    private FifoResult RunFifo(CostStateRow state, IReadOnlyList<StockMovement> movements) => Fifo.Apply(
        sabotage.HasFlag(Sabotage.ConsumeNewestFirst) ? state.Open.Reverse().ToList() : state.Open,
        state.NextLayer, movements,
        sabotage.HasFlag(Sabotage.BatchUnitCost) ? TakeValuation.BatchUnitCost : TakeValuation.Prorate);

    /// <summary>The costing worker's batch: cost the movements, record what each took, append the adjustment.</summary>
    private Decision Apply(ApplyCost c, Snapshot s)
    {
        var state = s.CostState(c.ItemId, c.LocationId);
        var guard = !sabotage.HasFlag(Sabotage.NoCostVersionGuard);
        if (guard && state.AppliedVersion != c.FromVersion) return Decision.Refuse("cost.stale-batch");
        if (c.Movements.Count == 0 || c.Movements.Where((m, i) => m.Version != c.FromVersion + 1 + i).Any()
            || c.Movements.Select(m => m.PostingDate).Distinct().Count() != 1)
            return Decision.Refuse("cost.bad-batch");
        if (Periods.AdjustmentDate(c.Movements[0].PostingDate, s.Periods()) is not { } date) return Decision.Refuse("period.none-open");

        var fifo = RunFifo(state, c.Movements);
        var net = fifo.NetAdjustment + (sabotage.HasFlag(Sabotage.AdjustmentCentOff) ? 0.01m : 0m);
        var lines = Posting.CostCorrection(net);
        var applied = guard ? c.ToVersion : Math.Max(state.AppliedVersion, c.ToVersion);
        var onStockRow = mode == CostingMode.DeferredOnStockRow;
        var (events, writes) = CostingWork(c.CommandId, c.ItemId, c.LocationId, state, c.FromVersion, applied, fifo, fifo.Outbound, lines, onStockRow);
        if (net != 0 && onStockRow) writes = [.. writes, new AddStockValue(c.ItemId, c.LocationId, -net)];
        return new(DropTakesIfBroken(events), writes, lines, date);
    }

    private IReadOnlyList<NewEvent> DropTakesIfBroken(IReadOnlyList<NewEvent> events) => sabotage.HasFlag(Sabotage.CostEventWithoutTakes)
        ? events.Select(e => e.Data is CostApplied a ? e with { Data = a with { Takes = [] } } : e).ToList()
        : events;

    /// <summary>
    /// The cost stream event and the cost state, layer and consumption writes for one costing result.
    /// The value on hand moves with the inventory account: on the stock row if <paramref name="onStockRow"/>,
    /// otherwise in the cost state's adjustment.
    /// </summary>
    private static (IReadOnlyList<NewEvent> Events, IReadOnlyList<ProjectionWrite> Writes) CostingWork(
        Guid commandId, Guid item, Guid location, CostStateRow state, long from, long applied, FifoResult fifo,
        IReadOnlyList<OutboundCost> outbound, IReadOnlyList<JournalLine> lines, bool onStockRow)
    {
        var version = state.Version + 1;
        var valueChange = lines.Where(l => l.Account == Accounts.Inventory).Sum(l => l.Amount);
        var events = new List<NewEvent>
        {
            new(Streams.Cost(item, location), version, nameof(CostApplied),
                new CostApplied(item, location, from, applied, fifo.NewLayers, fifo.Takes, outbound, onStockRow ? valueChange : 0, lines)),
        };
        var writes = new List<ProjectionWrite> { new SetCostState(item, location, applied, fifo.NextLayerNo, version, onStockRow ? 0 : valueChange) };
        if (fifo.NewLayers.Count > 0) writes.Add(new InsertLayers(item, location, fifo.NewLayers));
        if (fifo.ChangedLayers.Count > 0) writes.Add(new UpdateLayers(item, location, fifo.ChangedLayers));
        if (fifo.Takes.Count > 0) writes.Add(new InsertTakes(item, location, fifo.Takes, commandId));
        return (events, writes);
    }

    private static Decision Close(ClosePeriod c, Snapshot s)
    {
        var period = s.Periods().Where(p => p.Start == c.PeriodStart).ToList();
        if (period.Count == 0) return Decision.Refuse("period.not-found");
        if (period[0].Closed) return Decision.Refuse("period.closed");
        if (s.CostPending() > 0) return Decision.Refuse("period.cost-pending");
        return new([new(Streams.Period(c.PeriodStart), 1, nameof(PeriodClosed), new PeriodClosed(c.PeriodStart))],
            [new MarkPeriodClosed(c.PeriodStart)], [], c.PeriodStart);
    }

    /// <summary>Replays the costing variants' events for the subscriber.</summary>
    public static bool ApplyEvent(string type, string data, long version, ProjectionState state)
    {
        switch (type)
        {
            case nameof(GoodsShipped):
                var ship = JsonSerializer.Deserialize<GoodsShipped>(data, EventJson.Options)!;
                var s = state.Stock[(ship.ItemId, ship.LocationId)];
                state.Stock[(ship.ItemId, ship.LocationId)] = (s.Quantity - ship.Quantity, s.Value - ship.Value, version);
                state.Post(ship.Lines);
                return true;
            case nameof(GoodsReceived):
                var receipt = JsonSerializer.Deserialize<GoodsReceived>(data, EventJson.Options)!;
                var r = state.Stock[(receipt.ItemId, receipt.LocationId)];
                state.Stock[(receipt.ItemId, receipt.LocationId)] = (r.Quantity + receipt.Quantity, r.Value + receipt.Value, version);
                state.Post(receipt.Lines);
                return true;
            case nameof(CostApplied):
                var cost = JsonSerializer.Deserialize<CostApplied>(data, EventJson.Options)!;
                var c = state.Stock[(cost.ItemId, cost.LocationId)];
                state.Stock[(cost.ItemId, cost.LocationId)] = (c.Quantity, c.Value + cost.StockValueChange, c.Version);
                state.Post(cost.Lines);
                return true;
            case nameof(PeriodClosed):
                return true;
            default:
                return false;
        }
    }
}
