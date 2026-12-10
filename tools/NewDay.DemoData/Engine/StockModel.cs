using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Orders;
using NewDay.Modules.Planning;

namespace NewDay.DemoData;

/// <summary>One row of the quantity model: an item at a location, in a bin, of a lot (null when none).</summary>
internal readonly record struct StockKey(string Item, string Location, string? Bin, string? Lot);

/// <summary>One movement line an outbound pick gives: a bin and lot, the quantity, and the serials taken.</summary>
internal sealed record StockPick(string? Bin, string? Lot, decimal Quantity, IReadOnlyList<string> Serials);

/// <summary>
/// The engine's quantity model (docs/specs/demo-data.md 4.6, decision 27): on hand per item, location, bin and lot, with
/// the serials of each row, changed only by the committed results of the engine's own plans (their
/// <c>stock.movement-posted</c> events, signed quantities), applied in engine order. The engine never reads stock to
/// decide: every outbound line is picked from this model by one fixed rule, and checked against it before its plan is sent.
/// </summary>
internal sealed class StockModel
{
    /// <summary>The bin returns go to at <c>MAIN</c>; it sorts last when picking (4.6).</summary>
    public const string ReturnsBin = "RET";

    /// <summary>The rows other than 0, per item and location (a row that reaches 0 is dropped).</summary>
    private readonly Dictionary<(string Item, string Location), Dictionary<StockKey, decimal>> _onHand = [];
    private readonly Dictionary<StockKey, SortedSet<string>> _serials = [];
    private readonly Dictionary<(string Item, string Lot), DateOnly?> _expiry = [];
    private readonly Dictionary<(string Order, int Line), (string Item, string Location)> _orderLines = [];
    private readonly Dictionary<(string Receipt, int Line), (string Item, string Location)> _receiptLines = [];
    private readonly FifoCostModel _costs = new();

    /// <summary>The open reservations of production orders (D3, 4b.7): per order and component line, item, location and quantity.</summary>
    private readonly Dictionary<(string Order, int Line), (string Item, string Location, decimal Quantity)> _reservations = [];
    private readonly Dictionary<(string Item, string Location), decimal> _reserved = [];

    /// <summary>The items made at a location by the planning parameters committed (D3, 4b.6): replenishment production.</summary>
    private readonly Dictionary<string, SortedSet<string>> _madeAt = new(StringComparer.Ordinal);

    /// <summary>Replays the FIFO cost layers of an item as the kernel's costing does, for the price-difference rule (DTE41).</summary>
    public void TrackFifo(string item) => _costs.Track(item);

    /// <summary>True when the costing pass is certain to post a <c>CA</c> line for the FIFO item at the location in the month (DTE41).</summary>
    public bool Adjusted(string item, string location, DateOnly month) => _costs.Adjusted(item, location, month);

    /// <summary>
    /// True when shipping the item now in <paramref name="picks"/> (one stock line each, in order), after a price difference of
    /// <paramref name="delta"/> a unit on receipt <paramref name="receiptNo"/>, would cost a line off its provisional (DTE41).
    /// </summary>
    public bool WouldAdjust(string item, string location, IReadOnlyList<decimal> picks, string receiptNo, decimal delta) =>
        _costs.WouldAdjust(item, location, picks, receiptNo, delta);

    /// <summary>The rows with a quantity other than 0.</summary>
    public IEnumerable<KeyValuePair<StockKey, decimal>> Rows => _onHand.Values.SelectMany(rows => rows);

    /// <summary>The rows of an item at a location with a quantity other than 0.</summary>
    public IEnumerable<KeyValuePair<StockKey, decimal>> RowsOf(string item, string location) =>
        _onHand.TryGetValue((item, location), out var rows) ? rows : [];

    /// <summary>The serials on hand in a row, ordinal.</summary>
    public IReadOnlyCollection<string> SerialsOf(StockKey key) => _serials.TryGetValue(key, out var set) ? set : [];

    /// <summary>The quantity on hand of an item at a location (every bin and lot).</summary>
    public decimal OnHand(string item, string location) => RowsOf(item, location).Sum(r => r.Value);

    /// <summary>The quantity of one row.</summary>
    public decimal OnHand(StockKey key) => _onHand.TryGetValue((key.Item, key.Location), out var rows) ? rows.GetValueOrDefault(key) : 0m;

    /// <summary>A lot's expiry date (null when it has none or is unknown).</summary>
    private DateOnly? Expiry(string item, string lot) => _expiry.GetValueOrDefault((item, lot));

    /// <summary>
    /// Takes a committed plan's result: its stock movements, the order and receipt lines outbound lines refer to, the
    /// production orders' reservations, and the items its commands made production items at a location.
    /// </summary>
    public void Take(ExecutionResult result)
    {
        foreach (var step in result.Steps)
        {
            if (step.Command is SetItemPlanningParameters { Replenishment: PlanningReplenishment.Production } p)
            {
                (_madeAt.TryGetValue(p.LocationCode, out var set) ? set : _madeAt[p.LocationCode] = new SortedSet<string>(StringComparer.Ordinal)).Add(p.ItemNo);
            }
        }

        Take(result.Events.Select(e => e.Event));
    }

    /// <summary>The items with planning parameters at the location whose replenishment is production, ordinal (4b.6, DME4).</summary>
    public IReadOnlyCollection<string> MadeAt(string location) => _madeAt.TryGetValue(location, out var set) ? set : [];

    /// <summary>What production orders hold reserved of an item at a location (4b.7).</summary>
    public decimal Reserved(string item, string location) => _reserved.GetValueOrDefault((item, location));

    /// <summary>A production order's open reservation of a component line (4b.7): what release reserved, less what it consumed.</summary>
    public decimal ReservedFor(string order, int line) => _reservations.TryGetValue((order, line), out var r) ? r.Quantity : 0m;

    /// <summary>On hand less every production order's reservation: what a consumption may take besides its own reservation.</summary>
    public decimal Free(string item, string location) => OnHand(item, location) - Reserved(item, location);

    private void Reserve((string Order, int Line) key, string item, string location, decimal quantity)
    {
        var before = _reservations.TryGetValue(key, out var r) ? r.Quantity : 0m;
        if (quantity <= 0m)
        {
            _reservations.Remove(key);
        }
        else
        {
            _reservations[key] = (item, location, quantity);
        }

        _reserved[(item, location)] = _reserved.GetValueOrDefault((item, location)) - before + Math.Max(0m, quantity);
    }

    /// <summary>Takes committed events in order (V15 rebuilds the model from the log of the engine's plans).</summary>
    public void Take(IEnumerable<Event> events)
    {
        foreach (var e in events)
        {
            switch (e)
            {
                case StockMovementPosted moved:
                    foreach (var line in moved.Lines)
                    {
                        Move(new StockKey(moved.ItemNo, moved.LocationCode, line.Bin, line.Lot), line.Quantity, line.Serials, line.LotExpiry);
                    }

                    _costs.Take(moved);

                    break;
                case SalesOrderCreated order:
                    foreach (var line in order.Lines)
                    {
                        _orderLines[(order.No, line.LineNo)] = (line.ItemNo, line.LocationCode);
                    }

                    break;
                case PurchaseReceiptPosted receipt:
                    foreach (var line in receipt.Lines)
                    {
                        _receiptLines[(receipt.No, line.LineNo)] = (line.ItemNo, line.LocationCode);
                    }

                    break;
                case ProductionMaterialReserved reserved:
                    // The line's reservation in all (manufacturing.md, Material reservations): release sets it.
                    Reserve((reserved.OrderNo, reserved.ComponentLineNo), reserved.ItemNo, reserved.LocationCode, reserved.Quantity);
                    break;
                case ProductionReservationReleased released:
                    if (_reservations.TryGetValue((released.OrderNo, released.ComponentLineNo), out var held))
                    {
                        Reserve((released.OrderNo, released.ComponentLineNo), held.Item, held.Location, 0m);
                    }

                    break;
                case ProductionPosted { Kind: ProductionPostingKind.Consumption } consumed:
                    // Released by use (I-M8): each line lowers its component line's reservation by what it consumed; a
                    // reversal gives nothing back.
                    foreach (var line in consumed.Lines.Where(l => l.ComponentLineNo is not null))
                    {
                        var key = (consumed.OrderNo, line.ComponentLineNo!.Value);
                        if (_reservations.TryGetValue(key, out var r))
                        {
                            Reserve(key, r.Item, r.Location, Math.Max(0m, r.Quantity - line.Quantity));
                        }
                    }

                    break;
                default:
                    break;
            }
        }
    }

    private void Move(StockKey key, decimal quantity, IReadOnlyList<string>? serials, DateOnly? expiry)
    {
        var rows = _onHand.TryGetValue((key.Item, key.Location), out var found) ? found : _onHand[(key.Item, key.Location)] = [];
        var now = rows.GetValueOrDefault(key) + quantity;
        if (now == 0m)
        {
            rows.Remove(key);
        }
        else
        {
            rows[key] = now;
        }

        if (key.Lot is { } lot && expiry is not null)
        {
            _expiry[(key.Item, lot)] = expiry;
        }
        else if (key.Lot is { } plain)
        {
            _expiry.TryAdd((key.Item, plain), null);
        }

        if (serials is null or { Count: 0 } || quantity == 0m)
        {
            return;
        }

        var set = _serials.TryGetValue(key, out var s) ? s : _serials[key] = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var serial in serials)
        {
            if (quantity > 0m)
            {
                set.Add(serial);
            }
            else
            {
                set.Remove(serial);
            }
        }

        if (set.Count == 0)
        {
            _serials.Remove(key);
        }
    }

    /// <summary>
    /// The rows of an item at a location in the picking order of 4.6: lots by expiry date (none last), then lot code
    /// ordinal; within a lot the bins ordinal with <c>RET</c> last.
    /// </summary>
    public IEnumerable<KeyValuePair<StockKey, decimal>> InPickOrder(string item, string location) => RowsOf(item, location)
        .OrderBy(r => r.Key.Lot is null ? 1 : 0)
        .ThenBy(r => r.Key.Lot is { } lot && Expiry(item, lot) is not null ? 0 : 1)
        .ThenBy(r => r.Key.Lot is { } l && Expiry(item, l) is { } e ? e.DayNumber : 0)
        .ThenBy(r => r.Key.Lot, StringComparer.Ordinal)
        .ThenBy(r => r.Key.Bin == ReturnsBin ? 1 : 0)
        .ThenBy(r => r.Key.Bin, StringComparer.Ordinal);

    /// <summary>
    /// The picking rule of 4.6 (<see cref="InPickOrder"/>); serials ordinal. One line per bin and lot, with its serials.
    /// Takes at most what is on hand (less <paramref name="taken"/> and <paramref name="takenSerials"/>, what earlier lines
    /// of the same plan take); the caller compares the total.
    /// </summary>
    public IReadOnlyList<StockPick> Pick(string item, string location, decimal quantity, IReadOnlyDictionary<StockKey, decimal>? taken = null, IReadOnlySet<string>? takenSerials = null)
    {
        var rows = InPickOrder(item, location)
            .Select(r => (r.Key, Left: r.Value - (taken?.GetValueOrDefault(r.Key) ?? 0m)))
            .Where(r => r.Left > 0m)
            .ToArray();
        var serialItem = rows.Any(r => SerialsOf(r.Key).Count > 0);
        var picks = new List<StockPick>();
        var left = quantity;
        if (serialItem)
        {
            // Serials ordinal across the rows of a lot; each serial lies in one bin.
            var units = rows
                .SelectMany(r => SerialsOf(r.Key).Where(s => takenSerials?.Contains(s) != true).Take((int)r.Left).Select(s => (r.Key, Serial: s)))
                .OrderBy(u => u.Key.Lot is { } lot && Expiry(item, lot) is { } e ? e.DayNumber : int.MaxValue)
                .ThenBy(u => u.Key.Lot, StringComparer.Ordinal)
                .ThenBy(u => u.Serial, StringComparer.Ordinal)
                .Take((int)Math.Min(left, int.MaxValue))
                .ToArray();
            foreach (var group in units.GroupBy(u => u.Key))
            {
                picks.Add(new StockPick(group.Key.Bin, group.Key.Lot, group.Count(), [.. group.Select(u => u.Serial)]));
            }

            return picks;
        }

        foreach (var (key, available) in rows)
        {
            if (left <= 0m)
            {
                break;
            }

            var take = Math.Min(left, available);
            picks.Add(new StockPick(key.Bin, key.Lot, take, []));
            left -= take;
        }

        return picks;
    }

    /// <summary>
    /// The guard of 4.6: every outbound line of the plan's commands against the model, less what earlier lines of the same
    /// plan take (inbound lines do not count until the plan commits). <c>demo.insufficient-stock</c> for the first line
    /// above what is available; null when every line is covered.
    /// </summary>
    public TypedError? Check(IReadOnlyList<Command> commands)
    {
        var taken = new Dictionary<StockKey, decimal>();
        foreach (var command in commands)
        {
            foreach (var (item, location, bin, lot, quantity) in Outbound(command))
            {
                var rows = RowsOf(item, location).Where(r => (bin is null || r.Key.Bin == bin) && (lot is null || r.Key.Lot == lot)).ToArray();
                var available = rows.Sum(r => r.Value - taken.GetValueOrDefault(r.Key));
                if (quantity > available)
                {
                    return Insufficient(item, location, bin, lot, quantity, available);
                }

                var left = quantity;
                foreach (var (key, onHand) in rows.OrderBy(r => r.Key.Bin == ReturnsBin ? 1 : 0).ThenBy(r => r.Key.Bin, StringComparer.Ordinal).ThenBy(r => r.Key.Lot, StringComparer.Ordinal))
                {
                    var take = Math.Min(left, onHand - taken.GetValueOrDefault(key));
                    if (take <= 0m)
                    {
                        continue;
                    }

                    taken[key] = taken.GetValueOrDefault(key) + take;
                    left -= take;
                    if (left == 0m)
                    {
                        break;
                    }
                }
            }
        }

        return null;
    }

    /// <summary>The outbound lines of a command: item, location, bin and lot as the line names them, and the quantity.</summary>
    private IEnumerable<(string Item, string Location, string? Bin, string? Lot, decimal Quantity)> Outbound(Command command)
    {
        switch (command)
        {
            case PostStockIssue issue:
                foreach (var l in issue.Lines)
                {
                    yield return (l.ItemNo, issue.LocationCode, l.Bin, l.Lot, l.Quantity);
                }

                break;
            case PostStockTransfer transfer:
                foreach (var l in transfer.Lines)
                {
                    yield return (l.ItemNo, transfer.FromLocationCode, l.FromBin, l.Lot, l.Quantity);
                }

                break;
            case MoveStockBins move:
                foreach (var l in move.Lines)
                {
                    yield return (l.ItemNo, move.LocationCode, l.FromBin, l.Lot, l.Quantity);
                }

                break;
            case PostStockCount count:
                foreach (var l in count.Lines)
                {
                    var book = l.Serial is { } serial
                        ? (SerialsOf(new StockKey(l.ItemNo, count.LocationCode, l.Bin, l.Lot)).Contains(serial) ? 1m : 0m)
                        : OnHand(new StockKey(l.ItemNo, count.LocationCode, l.Bin, l.Lot));
                    if (l.CountedQuantity < book)
                    {
                        yield return (l.ItemNo, count.LocationCode, l.Bin, l.Lot, book - l.CountedQuantity);
                    }
                }

                break;
            case PostSalesShipment shipment:
                foreach (var l in shipment.Lines)
                {
                    if (_orderLines.TryGetValue((shipment.OrderNo, l.OrderLineNo), out var line))
                    {
                        yield return (line.Item, line.Location, l.Bin, l.Lot, l.Quantity);
                    }
                }

                break;
            case PostPurchaseReturnShipment ret:
                foreach (var l in ret.Lines)
                {
                    if (_receiptLines.TryGetValue((l.ReceiptNo, l.ReceiptLineNo), out var line))
                    {
                        yield return (line.Item, line.Location, l.Bin, l.Lot, l.Quantity);
                    }
                }

                break;
            default:
                break;
        }
    }

    private static TypedError Insufficient(string item, string location, string? bin, string? lot, decimal requested, decimal available) => new(
        "demo.insufficient-stock",
        "A module planned to take more stock than the engine's model holds; nothing was sent.",
        rule: "model-covers-outbound",
        args: new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["item"] = item,
            ["location"] = location,
            ["bin"] = bin ?? string.Empty,
            ["lot"] = lot ?? string.Empty,
            ["requested"] = requested.ToString(CultureInfo.InvariantCulture),
            ["available"] = Math.Max(available, 0m).ToString(CultureInfo.InvariantCulture),
        });
}
