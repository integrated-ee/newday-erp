using System.Runtime.CompilerServices;
using NewDay.Kernel;

namespace NewDay.Modules.Inventory;

/// <summary>The trace read of Inventory (docs/specs/manufacturing.md, "Lot traceability (M5)", I-M6).</summary>
public static class InventoryTraceReadNames
{
    /// <summary>
    /// <c>lot.trace</c> (<c>?itemNo&amp;lot|serial&amp;direction=forward|backward&amp;maxDepth&amp;includeReversed&amp;limit&amp;after</c>):
    /// a depth-first walk over the trace edges, paged with a stack cursor.
    /// </summary>
    public const string Trace = "lot.trace";
}

/// <summary>The trace rows of Inventory (docs/specs/manufacturing.md, "Lot traceability (M5)").</summary>
public static class InventoryTraceStreams
{
    /// <summary>
    /// The category of the trace edge rows <c>inventory.trace-edge/{company}:{item}:{node}:{in|out}:{order|doc}:{target}</c>:
    /// a synchronous projection of the stock movements, written in the posting's own commit, one row per node (an item with
    /// a lot, a serial, or an order's untracked component or output), direction and target (the production order of a
    /// consumption or output, the document of every other kind; erratum E68).
    /// </summary>
    public const string EdgeCategory = "inventory.trace-edge";

    /// <summary>The list index of the edges: per node and direction, and per production order and direction.</summary>
    internal const string EdgeIndex = "inventory.trace-edges";

    /// <summary>
    /// The category of the trace degree rows (erratum E71): <c>inventory.trace-degree/{company}:n:{c|o}:{node}</c> says
    /// whether a node was consumed into (<c>c</c>) or output by (<c>o</c>) more than one production order, and
    /// <c>{company}:o:{c|o}:{order}</c> whether an order consumed or output more than one tracked node. A node reached
    /// through one order with one such counterpart can be reached only once in a trace, so the cursor need not carry it.
    /// </summary>
    public const string DegreeCategory = "inventory.trace-degree";
}

/// <summary>
/// What a trace edge records (wire values kebab-case: <c>purchase-receipt</c>, <c>stock-receipt</c>, …). The first six are
/// <b>in</b> edges (where a lot came from), the rest <b>out</b> edges (where it went). Transfers and bin moves keep the lot
/// and make no edge.
/// </summary>
public enum TraceEdgeKind
{
    /// <summary>In: a purchase receipt (party: the vendor).</summary>
    PurchaseReceipt,

    /// <summary>In: a stock receipt (no party).</summary>
    StockReceipt,

    /// <summary>In: an opening receipt (<c>stock.post-receipt</c> with <c>opening</c>).</summary>
    OpeningReceipt,

    /// <summary>In: a count surplus.</summary>
    CountSurplus,

    /// <summary>In: a sales return (party: the customer).</summary>
    SalesReturn,

    /// <summary>In: a production output (target: the production order).</summary>
    Output,

    /// <summary>Out: a sales shipment (party: the customer).</summary>
    Shipment,

    /// <summary>Out: a purchase return (party: the vendor).</summary>
    PurchaseReturn,

    /// <summary>Out: a stock issue.</summary>
    Issue,

    /// <summary>Out: a count shortage.</summary>
    CountShortage,

    /// <summary>Out: a production consumption (target: the production order).</summary>
    Consumption,
}

/// <summary>
/// A row of <c>lot.trace</c>: one edge of the walk. The row's node (<see cref="ItemNo"/> with <see cref="Lot"/> or
/// <see cref="Serial"/>) is the node the edge belongs to: the consumed lot of a consumption, the output lot of an output,
/// the shipped lot of a shipment. Forward, a consumption row's children are the order's outputs and an output row's
/// children are its node's out edges; backward, an output row's children are the order's consumptions and a consumption
/// row's children are its node's in edges. The last three members are the read's filters only (always null on a row).
/// </summary>
/// <param name="Id">Unique within one trace, stable across pages and page sizes: the row's number in the walk.</param>
/// <param name="ParentId">The parent row's id; null at depth 1.</param>
/// <param name="Depth">From 1 (the start node's own edges) to <c>maxDepth</c>.</param>
/// <param name="Kind">The edge kind.</param>
/// <param name="DocumentNo">The document of a receipt, issue, count, shipment or return; for production rows the production order (E68).</param>
/// <param name="FirstDate">The first movement's posting date.</param>
/// <param name="LastDate">The last movement's posting date, a reversal included (erratum E72).</param>
/// <param name="ItemNo">The node's item.</param>
/// <param name="Lot">The node's lot, or null.</param>
/// <param name="Serial">The node's serial, or null.</param>
/// <param name="Quantity">The edge's net quantity (0 only with <c>includeReversed</c>).</param>
/// <param name="PartyKind">The party's kind (<c>vendor</c>, <c>customer</c>) of a receipt, shipment or return, or null.</param>
/// <param name="PartyId">The party's id, as on the journal line's <c>PartyRef</c>, or null.</param>
/// <param name="PartyName">The party's name, or null.</param>
/// <param name="ProductionOrderNo">The production order of a consumption or output, or null.</param>
/// <param name="Untracked">An untracked component or output of an order: one edge per item, a leaf.</param>
/// <param name="Cycle">The node is already on the current path: listed, not expanded (MF221).</param>
/// <param name="Repeat">The node was expanded earlier in this trace, on another branch: listed, not expanded (MF156).</param>
/// <param name="Reversed">The edge's net quantity is 0 after reversals; listed only with <c>includeReversed</c> (MF153).</param>
/// <param name="Direction">The filter <c>direction</c> (<c>forward</c>, the default, or <c>backward</c>); null on a row.</param>
/// <param name="MaxDepth">The filter <c>maxDepth</c> (1–20, default 10); null on a row.</param>
/// <param name="IncludeReversed">The filter <c>includeReversed</c> (<c>true</c> or <c>false</c>); null on a row.</param>
[Label("en", "Trace lot"), Label("et", "Jälgi partiid")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record LotTraceRow(
    [Hidden] string Id,
    [Hidden, Label("en", "Parent row"), Label("et", "Ülemrida")] string? ParentId,
    [Label("en", "Depth"), Label("et", "Tase")] int Depth,
    [Label("en", "Kind"), Label("et", "Liik"),
     Option("purchase-receipt", "en", "Purchase receipt"), Option("purchase-receipt", "et", "Ostu vastuvõtt"),
     Option("stock-receipt", "en", "Stock receipt"), Option("stock-receipt", "et", "Laosissetulek"),
     Option("opening-receipt", "en", "Opening receipt"), Option("opening-receipt", "et", "Algsaldo sissetulek"),
     Option("count-surplus", "en", "Count surplus"), Option("count-surplus", "et", "Inventuuri ülejääk"),
     Option("sales-return", "en", "Sales return"), Option("sales-return", "et", "Müügitagastus"),
     Option("output", "en", "Output"), Option("output", "et", "Toodang"),
     Option("shipment", "en", "Shipment"), Option("shipment", "et", "Saadetis"),
     Option("purchase-return", "en", "Purchase return"), Option("purchase-return", "et", "Ostutagastus"),
     Option("issue", "en", "Issue"), Option("issue", "et", "Laoväljaminek"),
     Option("count-shortage", "en", "Count shortage"), Option("count-shortage", "et", "Inventuuri puudujääk"),
     Option("consumption", "en", "Consumption"), Option("consumption", "et", "Kulu")] TraceEdgeKind Kind,
    [Label("en", "Document no."), Label("et", "Dokumendi nr")] string? DocumentNo,
    [Label("en", "First date"), Label("et", "Esimene kuupäev")] DateOnly FirstDate,
    [Label("en", "Last date"), Label("et", "Viimane kuupäev")] DateOnly LastDate,
    [Label("en", "Item no."), Label("et", "Kauba nr"), Filter] string ItemNo,
    [Label("en", "Lot"), Label("et", "Partii"), Filter] string? Lot,
    [Label("en", "Serial no."), Label("et", "Seerianumber"), Filter] string? Serial,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Hidden, Label("en", "Party kind"), Label("et", "Osapoole liik")] string? PartyKind,
    [Label("en", "Party"), Label("et", "Osapool")] string? PartyId,
    [Label("en", "Party name"), Label("et", "Osapoole nimi")] string? PartyName,
    [Label("en", "Production order"), Label("et", "Tootmistellimus")] string? ProductionOrderNo,
    [Label("en", "Untracked"), Label("et", "Jälgimata")] bool Untracked,
    [Label("en", "Cycle"), Label("et", "Tsükkel")] bool Cycle,
    [Label("en", "Repeat"), Label("et", "Kordus")] bool Repeat,
    [Label("en", "Reversed"), Label("et", "Tühistatud")] bool Reversed,
    [Hidden, Label("en", "Direction"), Label("et", "Suund"), Filter] string? Direction = null,
    [Hidden, Label("en", "Maximum depth"), Label("et", "Suurim tase"), Filter] string? MaxDepth = null,
    [Hidden, Label("en", "Include reversed"), Label("et", "Koos tühistatutega"), Filter] string? IncludeReversed = null);

/// <summary>
/// A trace edge row (<see cref="InventoryTraceStreams.EdgeCategory"/>): one node's movements in one direction towards one
/// target, netted. The node is <see cref="ItemNo"/> with <see cref="Lot"/> or <see cref="Serial"/>; neither for an
/// untracked component or output of a production order.
/// </summary>
/// <param name="ItemNo">The node's item.</param>
/// <param name="Lot">The node's lot, or null.</param>
/// <param name="Serial">The node's serial, or null.</param>
/// <param name="In">True for an in edge (where the node came from), false for an out edge (where it went).</param>
/// <param name="Kind">The edge kind, from the first movement.</param>
/// <param name="DocumentNo">The first movement's document number; for production edges the production order (E68).</param>
/// <param name="ProductionOrderNo">The production order of a consumption or output edge, else null.</param>
/// <param name="Quantity">The net quantity: what moved less what was reversed.</param>
/// <param name="FirstDate">The earliest posting date of a movement of the edge.</param>
/// <param name="LastDate">The latest posting date of a movement of the edge, a reversal included.</param>
/// <param name="PartyKind">The party's kind, or null.</param>
/// <param name="PartyId">The party's id, or null.</param>
public sealed record TraceEdgeRow(
    string ItemNo,
    string? Lot,
    string? Serial,
    bool In,
    TraceEdgeKind Kind,
    string DocumentNo,
    string? ProductionOrderNo,
    decimal Quantity,
    DateOnly FirstDate,
    DateOnly LastDate,
    string? PartyKind,
    string? PartyId)
{
    /// <summary>True for an untracked component or output of an order.</summary>
    public bool Untracked => Lot is null && Serial is null;
}

/// <summary>
/// A trace degree row (<see cref="InventoryTraceStreams.DegreeCategory"/>): the first production counterpart (an order of
/// a node, a tracked node of an order) and whether there is another. Reversals count (an over-count is safe).
/// </summary>
/// <param name="First">The first counterpart.</param>
/// <param name="Many">True when there is a second, different counterpart.</param>
public sealed record TraceDegreeRow(string First, bool Many);

/// <summary>
/// The trace edges (docs/specs/manufacturing.md, "Lot traceability (M5)", errata E68 and E69): a synchronous projection of
/// the stock movements with a lot or serial, and of a production order's untracked components and outputs. Pure.
/// <list type="bullet">
/// <item>In: purchase receipt, stock receipt, opening receipt (from <see cref="StockReceiptPosted"/>, which says which), count
/// surplus, sales return, output. Out: shipment, purchase return, issue, count shortage, consumption.</item>
/// <item>A reversal (which keeps its document's number) lowers the edge it reverses: an inbound line reversed takes from the
/// in edge, an outbound line reversed from the out edge. The reversal of a transfer or a bin move, known by having no offset
/// account, asks for no edge: there is none, and each it asked for would be a name of the plan (docs/specs/inventory.md,
/// "Reversal", erratum #922).</item>
/// <item>Transfers, bin moves, value-only movements and subcontract receipts (which move no stock) make no edge.</item>
/// </list>
/// </summary>
internal static class TraceEdges
{
    /// <summary>The order target of a consumption or output edge.</summary>
    private const string OrderTarget = "order";

    /// <summary>The document target of every other edge.</summary>
    private const string DocumentTarget = "doc";

    /// <summary>One movement's part of one edge.</summary>
    private sealed record Contribution(
        string Key, string ItemNo, string? Lot, string? Serial, bool In, TraceEdgeKind? Kind, string DocumentNo, string? Order, decimal Quantity, DateOnly Date, PartyRef? Party);

    /// <summary>The node part of a key or partition: <c>l</c> and the escaped lot, <c>s</c> and the escaped serial, or <c>u</c> (untracked).</summary>
    internal static string NodePart(string? lot, string? serial) =>
        serial is not null ? "s" + InventoryStreams.Escape(serial) : lot is not null ? "l" + InventoryStreams.Escape(lot) : "u";

    /// <summary>The node of an item and lot or serial: <c>{item}:{node part}</c>.</summary>
    internal static string Node(string item, string? lot, string? serial) => item + ":" + NodePart(lot, serial);

    /// <summary>The partition of a node's edges in one direction: <c>{company}|trace-node:{item}:{node}:{in|out}:{all|live}</c>.</summary>
    internal static string NodePartition(string company, string node, bool inbound, bool all) =>
        company + "|trace-node:" + node + ":" + (inbound ? "in" : "out") + ":" + (all ? "all" : "live");

    /// <summary>
    /// The partition of an order's edges: <c>in</c> its consumptions (what went into it), <c>out</c> its outputs (what came out),
    /// <c>{company}|trace-order:{order}:{in|out}:{all|live}</c>.
    /// </summary>
    internal static string OrderPartition(string company, string order, bool inbound, bool all) =>
        company + "|trace-order:" + order + ":" + (inbound ? "in" : "out") + ":" + (all ? "all" : "live");

    /// <summary>An event's contributions grouped by edge row, and its degree counterparts grouped by degree row.</summary>
    private sealed record Folded(string Company, Dictionary<string, List<Contribution>> Edges, Dictionary<string, List<string>> Degrees);

    /// <summary>
    /// The event's contributions, computed once per event and company (the fold asks per row): a memo of a pure function,
    /// so the fold of an event with many lines is linear, not quadratic.
    /// </summary>
    private static readonly ConditionalWeakTable<Event, Folded> FoldedEvents = [];

    private static Folded Fold(string company, Event e)
    {
        if (FoldedEvents.TryGetValue(e, out var cached) && cached.Company == company)
        {
            return cached;
        }

        var edges = new Dictionary<string, List<Contribution>>(StringComparer.Ordinal);
        var degrees = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var c in Contributions(company, e))
        {
            (edges.TryGetValue(c.Key, out var list) ? list : edges[c.Key] = []).Add(c);
            if (c.Order is { } order && c.Kind is TraceEdgeKind.Consumption or TraceEdgeKind.Output && (c.Lot is not null || c.Serial is not null))
            {
                var node = Node(c.ItemNo, c.Lot, c.Serial);
                var consumption = c.Kind == TraceEdgeKind.Consumption;
                Add(degrees, NodeDegreeKey(company, node, consumption), order);
                Add(degrees, OrderDegreeKey(company, order, consumption), node);
            }
        }

        var folded = new Folded(company, edges, degrees);
        FoldedEvents.AddOrUpdate(e, folded);
        return folded;

        static void Add(Dictionary<string, List<string>> map, string key, string counterpart) =>
            (map.TryGetValue(key, out var list) ? list : map[key] = []).Add(counterpart);
    }

    /// <summary>The degree row of a node's consumptions (<c>c</c>) or outputs (<c>o</c>): the orders it went into or came out of.</summary>
    internal static string NodeDegreeKey(string company, string node, bool consumption) => company + ":n:" + (consumption ? "c:" : "o:") + node;

    /// <summary>The degree row of an order's consumptions (<c>c</c>) or outputs (<c>o</c>): the tracked nodes.</summary>
    internal static string OrderDegreeKey(string company, string order, bool consumption) => company + ":o:" + (consumption ? "c:" : "o:") + order;

    /// <summary>The degree rows an event changes.</summary>
    public static IReadOnlyList<string> DegreeKeys(StreamId stream, Event e) => [.. Fold(InventoryStreams.CompanyOf(stream), e).Degrees.Keys];

    /// <summary>The fold of one degree row: the first counterpart, and whether another one came.</summary>
    public static TraceDegreeRow? ApplyDegree(string key, TraceDegreeRow? row, Event e)
    {
        var company = key[..key.IndexOf(':', StringComparison.Ordinal)];
        if (!Fold(company, e).Degrees.TryGetValue(key, out var counterparts))
        {
            return row;
        }

        foreach (var counterpart in counterparts)
        {
            row = row is null ? new TraceDegreeRow(counterpart, false)
                : row.Many || row.First == counterpart ? row
                : row with { Many = true };
        }

        return row;
    }

    /// <summary>The rows an event changes.</summary>
    public static IReadOnlyList<string> Keys(StreamId stream, Event e) => [.. Fold(InventoryStreams.CompanyOf(stream), e).Edges.Keys];

    /// <summary>The fold of one row: the event's contributions to it. A reversal never starts a row.</summary>
    public static TraceEdgeRow? Apply(string key, TraceEdgeRow? row, Event e)
    {
        var company = key[..key.IndexOf(':', StringComparison.Ordinal)];
        if (!Fold(company, e).Edges.TryGetValue(key, out var contributions))
        {
            return row;
        }

        foreach (var c in contributions)
        {
            if (row is null)
            {
                if (c.Kind is not { } kind)
                {
                    continue;
                }

                // E68: a production edge's target, and so its document, is the order.
                row = new TraceEdgeRow(c.ItemNo, c.Lot, c.Serial, c.In, kind, c.Order ?? c.DocumentNo, c.Order, c.Quantity, c.Date, c.Date, c.Party?.Kind, c.Party?.Id);
                continue;
            }

            row = row with
            {
                Quantity = row.Quantity + c.Quantity,
                FirstDate = c.Date < row.FirstDate ? c.Date : row.FirstDate,
                LastDate = c.Date > row.LastDate ? c.Date : row.LastDate,
                PartyKind = row.PartyKind ?? c.Party?.Kind,
                PartyId = row.PartyId ?? c.Party?.Id,
            };
        }

        return row;
    }

    /// <summary>The list index entries of an edge: its node's partitions (tracked nodes) and its order's (production edges).</summary>
    public static IReadOnlyList<ListIndexEntry> Entries(StreamId stream, TraceEdgeRow row)
    {
        var company = ListKeys.Company(stream);
        var sort = ListKeys.Date(row.FirstDate);
        var entries = new List<ListIndexEntry>(4);
        var sets = row.Quantity != 0m ? new[] { true, false } : [true];
        foreach (var all in sets)
        {
            if (!row.Untracked)
            {
                entries.Add(new ListIndexEntry(NodePartition(company, Node(row.ItemNo, row.Lot, row.Serial), row.In, all), sort));
            }

            if (row.ProductionOrderNo is { } order)
            {
                // A consumption (out of its node) goes into the order; an output (into its node) comes out of the order.
                entries.Add(new ListIndexEntry(OrderPartition(company, order, !row.In, all), sort));
            }
        }

        return entries;
    }

    private static IEnumerable<Contribution> Contributions(string company, Event e) => e switch
    {
        StockReceiptPosted r => ReceiptContributions(company, r),
        StockMovementPosted m => MovementContributions(company, m),
        _ => [],
    };

    /// <summary>A stock receipt's in edges: a stock receipt or an opening receipt, per line node.</summary>
    private static IEnumerable<Contribution> ReceiptContributions(string company, StockReceiptPosted r)
    {
        var kind = r.Opening ? TraceEdgeKind.OpeningReceipt : TraceEdgeKind.StockReceipt;
        foreach (var line in r.Lines)
        {
            foreach (var (lot, serial, quantity) in Nodes(line.Lot, line.Serials, line.Quantity, untracked: false))
            {
                yield return Make(company, line.ItemNo, lot, serial, true, kind, r.No, null, quantity, r.PostingDate, null);
            }
        }
    }

    /// <summary>A movement's contributions, by its kind; see <see cref="TraceEdges"/>.</summary>
    private static IEnumerable<Contribution> MovementContributions(string company, StockMovementPosted m)
    {
        foreach (var line in m.Lines)
        {
            if (line.Quantity == 0m)
            {
                continue;
            }

            // (direction, kind) of the line; a reversal's kind is the edge's it lowers, already on the row.
            (bool In, TraceEdgeKind? Kind)? edge = m.Kind switch
            {
                StockMovementKind.PurchaseReceipt => (true, TraceEdgeKind.PurchaseReceipt),
                StockMovementKind.SalesReturn => (true, TraceEdgeKind.SalesReturn),
                StockMovementKind.Output => (true, TraceEdgeKind.Output),
                StockMovementKind.Issue => (false, TraceEdgeKind.Issue),
                StockMovementKind.Shipment => (false, TraceEdgeKind.Shipment),
                StockMovementKind.PurchaseReturn => (false, TraceEdgeKind.PurchaseReturn),
                StockMovementKind.Consumption => (false, TraceEdgeKind.Consumption),
                StockMovementKind.Count => line.Quantity > 0m ? (true, TraceEdgeKind.CountSurplus) : (false, TraceEdgeKind.CountShortage),
                StockMovementKind.Reversal when line.OffsetAccount is not null => (line.Quantity < 0m, null),
                _ => null,
            };
            if (edge is not { } e)
            {
                continue;
            }

            var order = line.CostObject is { Kind: CostObjectKinds.ProductionOrder } cost ? cost.Id : null;
            foreach (var (lot, serial, quantity) in Nodes(line.Lot, line.Serials, line.Quantity, untracked: order is not null))
            {
                // In edges count what came in, out edges what went out: a reversal's line has the other sign.
                yield return Make(company, m.ItemNo, lot, serial, e.In, e.Kind, m.DocumentNo, order, e.In ? quantity : -quantity, m.PostingDate, line.Party);
            }
        }
    }

    /// <summary>The nodes of a line with their signed quantities: each serial (±1), else the lot, else an untracked node when allowed.</summary>
    private static IEnumerable<(string? Lot, string? Serial, decimal Quantity)> Nodes(string? lot, IReadOnlyList<string>? serials, decimal quantity, bool untracked)
    {
        if (serials is { Count: > 0 })
        {
            var each = quantity < 0m ? -1m : 1m;
            foreach (var serial in serials)
            {
                yield return (null, serial, each);
            }
        }
        else if (lot is not null || untracked)
        {
            yield return (lot, null, quantity);
        }
    }

    private static Contribution Make(
        string company, string item, string? lot, string? serial, bool inbound, TraceEdgeKind? kind, string document, string? order, decimal quantity, DateOnly date, PartyRef? party)
    {
        var key = string.Join(
            ':',
            company,
            item,
            NodePart(lot, serial),
            inbound ? "in" : "out",
            order is null ? DocumentTarget : OrderTarget,
            order ?? document);
        return new Contribution(key, item, lot, serial, inbound, kind, document, order, quantity, date, party);
    }
}
