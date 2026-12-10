using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using NewDay.Kernel;

namespace NewDay.Modules.Inventory;

/// <summary>The error codes of <c>lot.trace</c> (docs/specs/manufacturing.md, "Lot traceability (M5)", MF157, erratum E72).</summary>
public static class InventoryTraceErrors
{
    /// <summary>The item is not tracked by lot or serial (or does not exist): field <c>itemNo</c>, arg <c>item</c>.</summary>
    [Text("en", "Item {item} is not tracked by lot or serial number, so it has no trace.")]
    [Text("et", "Kaupa {item} ei jälgita partii ega seerianumbri järgi, seega pole sellel jälgimisahelat.")]
    [NextStep("en", "Trace a lot or serial number of an item that is tracked by lot or serial number.")]
    [NextStep("et", "Jälgi partii või seerianumbri järgi jälgitava kauba partiid või seerianumbrit.")]
    public const string ItemNotTracked = "trace.item-not-tracked";

    /// <summary>
    /// The item has no such lot or serial (field <c>lot</c>, or <c>serial</c> when a serial was given), or neither was given
    /// (field <c>lot</c>): args <c>item</c>, <c>lot</c>.
    /// </summary>
    [Text("en", "Item {item} has no lot or serial number[ {lot}].")]
    [Text("et", "Kaubal {item} pole partiid ega seerianumbrit[ {lot}].")]
    [NextStep("en", "Give a lot or serial number the item has received.")]
    [NextStep("et", "Anna partii või seerianumber, mis kaubal on laos käinud.")]
    public const string LotNotFound = "trace.lot-not-found";

    /// <summary><c>maxDepth</c> is not a whole number from 1 to 20 (field <c>maxDepth</c>).</summary>
    [Text("en", "The trace depth must be a whole number from 1 to 20.")]
    [Text("et", "Jälgimise sügavus peab olema täisarv 1 kuni 20.")]
    public const string DepthInvalid = "trace.depth-invalid";

    /// <summary>The cursor is not one this trace gave (field <c>after</c>).</summary>
    [Text("en", "This page cursor does not belong to this trace.")]
    [Text("et", "See lehekursor ei kuulu sellele jälgimisele.")]
    [NextStep("en", "Read the trace again from its first page.")]
    [NextStep("et", "Loe jälgimist uuesti esimesest lehest.")]
    public const string CursorInvalid = "trace.cursor-invalid";

    /// <summary>
    /// The next page's cursor would pass the size limit (erratum E71), because the trace has expanded too many nodes that
    /// can be reached more than once (field <c>maxDepth</c>, arg <c>limit</c>, bytes).
    /// </summary>
    [Text("en", "The trace is too wide to page through: its cursor would pass {limit} bytes.")]
    [Text("et", "Jälgimine on lehitsemiseks liiga lai: selle kursor ületaks {limit} baiti.")]
    [NextStep("en", "Trace with a smaller maxDepth, or start from a lot or serial number further along the chain.")]
    [NextStep("et", "Jälgi väiksema sügavusega (maxDepth) või alusta ahelas edasisest partiist või seerianumbrist.")]
    public const string CursorTooLarge = "trace.cursor-too-large";
}

/// <summary>
/// <c>lot.trace</c> (docs/specs/manufacturing.md, "Lot traceability (M5)", decision 33, errata E66–E72): a depth-first walk
/// over the trace edges from one node (an item with a lot or a serial).
/// <list type="bullet">
/// <item><b>Forward</b> lists the node's out edges; a consumption expands to its order's outputs and an output to its
/// node's out edges. <b>Backward</b> mirrors it: in edges; an output expands to its order's consumptions and a consumption to
/// its node's in edges. Untracked, reversed, <c>cycle</c> and <c>repeat</c> rows are leaves, as is every other kind.</item>
/// <item>A node that would be expanded (forward an output, backward a consumption) is <c>cycle</c> when it is on the current
/// path (the start node or an ancestor's node), else <c>repeat</c> when it was expanded earlier in the trace.</item>
/// <item><b>Paging is O(page).</b> The cursor holds the stack (one frame per depth: the node or order it lists and the last
/// row taken from it), the number of rows so far (a row's id is its number in the walk, so ids are stable across pages and
/// page sizes) and the expanded nodes that can be reached again (erratum E71: so <c>repeat</c> marks do not depend on the
/// page size). A node can be reached again only when it came out of (forward) or went into (backward) more than one order,
/// or its order had more than one tracked counterpart (the trace degree rows); every other node is reached once, so it
/// never enters the cursor. Each frame reads its partition in chunks of 1, 2, 4, … rows (at most what the page still needs
/// plus one), and an expansion reads at most two degree rows (the order's once per page), so a page of n rows reads at most
/// 4×(n+1)+20+2×maxDepth states (MF155).</item>
/// <item><b>The cursor is checked, not trusted.</b> A frame's partition must be exactly the one rebuilt from the caller's
/// company, the request and the node or order it names, and only that rebuilt partition is read; the stack alternates node
/// and order frames from the start node with depths 1, 2, …, at most maxDepth, owner rows in walk order, each frame naming
/// a node or order of the caller's company; the row count is at most <see cref="int.MaxValue"/>; the expanded set is
/// distinct, in order and bounded (<see cref="MaxExpanded"/> nodes, <see cref="MaxExpandedLength"/> characters); the text
/// and its inflated body are size-capped. Anything else is <c>trace.cursor-invalid</c>; a cursor over 6 KB is not given
/// (<c>trace.cursor-too-large</c>).</item>
/// </list>
/// </summary>
internal static class LotTraceReads
{
    private const string Forward = "forward";
    private const string Backward = "backward";

    /// <summary>The default and the largest <c>maxDepth</c> (decision 33).</summary>
    public const int DefaultMaxDepth = 10;

    public const int MaxMaxDepth = 20;

    /// <summary>The largest cursor given, in characters (erratum E71: it travels in a URL).</summary>
    public const int MaxCursorLength = 6 * 1024;

    /// <summary>The most expanded nodes a cursor may carry (a real one stays under the 6 KB text cap).</summary>
    private const int MaxExpanded = 4096;

    /// <summary>The most characters the expanded nodes of a cursor may hold together.</summary>
    private const int MaxExpandedLength = 64 * 1024;

    /// <summary>The largest inflated cursor body read, in bytes.</summary>
    private const int MaxCursorBody = 256 * 1024;

    internal static IModuleBuilder Register(IModuleBuilder builder) => builder
        .ListIndex<TraceEdgeRow>(InventoryTraceStreams.EdgeIndex, InventoryTraceStreams.EdgeCategory, TraceEdges.Entries)
        .Query(QueryDefinition.For<LotTraceRow>(InventoryTraceReadNames.Trace, InventoryReadNames.Item, TraceAsync));

    /// <summary>The trace request, checked.</summary>
    private sealed record Request(string ItemNo, string? Lot, string? Serial, bool Forward, int MaxDepth, bool IncludeReversed)
    {
        public string StartNode => TraceEdges.Node(ItemNo, Serial is null ? Lot : null, Serial);
    }

    private static async Task<QueryPage> TraceAsync(ReadScope scope, QueryRequest query, CancellationToken ct)
    {
        var request = await CheckAsync(scope, query, ct).ConfigureAwait(false);
        var hash = Hash(request);
        var walk = query.After is null
            ? Walk.Start(scope, request, query.Limit)
            : Walk.Resume(scope, request, query.Limit, Decode(query.After, hash));

        var rows = new List<LotTraceRow>(Math.Min(query.Limit, 64));
        while (rows.Count < query.Limit && await walk.NextAsync(ct).ConfigureAwait(false) is { } row)
        {
            rows.Add(row);
        }

        string? next = null;
        if (rows.Count == query.Limit)
        {
            var state = walk.Snapshot();
            if (await walk.NextAsync(ct).ConfigureAwait(false) is not null)
            {
                next = Encode(state, hash);
            }
        }

        return new QueryPage([.. (await NamedAsync(scope, rows, ct).ConfigureAwait(false)).Cast<object>()], next);
    }

    // --- the request ---------------------------------------------------------------------------------------------------------

    private static async Task<Request> CheckAsync(ReadScope scope, QueryRequest query, CancellationToken ct)
    {
        var filters = query.Filters;
        var itemNo = filters.GetValueOrDefault("itemNo")?.Trim() ?? "";
        var lot = filters.GetValueOrDefault("lot") is { Length: > 0 } l ? l : null;
        var serial = filters.GetValueOrDefault("serial") is { Length: > 0 } s ? s : null;
        var direction = filters.GetValueOrDefault("direction") is { Length: > 0 } d ? d.Trim().ToLowerInvariant() : Forward;
        if (direction is not (Forward or Backward))
        {
            throw new QueryRefusedException(new TypedError(
                "query.parameter-invalid", "direction is forward or backward.", "direction", "trace-direction", args: ErrorArgs.Of(("value", direction))));
        }

        var maxDepth = DefaultMaxDepth;
        if (filters.GetValueOrDefault("maxDepth") is { Length: > 0 } depthText
            && (!int.TryParse(depthText, NumberStyles.Integer, CultureInfo.InvariantCulture, out maxDepth) || maxDepth < 1 || maxDepth > MaxMaxDepth))
        {
            throw new QueryRefusedException(new TypedError(
                InventoryTraceErrors.DepthInvalid, $"maxDepth is a whole number from 1 to {MaxMaxDepth}; {depthText} was given.", "maxDepth", "trace-depth"));
        }

        var includeReversed = filters.GetValueOrDefault("includeReversed") is { Length: > 0 } reversedText
            && (bool.TryParse(reversedText, out var parsed)
                ? parsed
                : throw new QueryRefusedException(new TypedError("query.parameter-invalid", "includeReversed is true or false.", "includeReversed", "trace-include-reversed")));

        var item = InventoryRules.IsCode(itemNo)
            ? (await scope.State.GetStateAsync(scope.Tenant, InventoryStreams.Item(scope.Company, itemNo), ct).ConfigureAwait(false))?.State as ItemState
            : null;
        if (item is null || item.Tracking == ItemTracking.None)
        {
            throw new QueryRefusedException(new TypedError(
                InventoryTraceErrors.ItemNotTracked,
                $"Item {itemNo} is not tracked by lot or serial number.",
                "itemNo",
                "trace-tracked-item",
                args: ErrorArgs.Of(("item", itemNo))));
        }

        // E72: a serial is checked on serial; a lot, or neither, on lot.
        var (field, value, stream) = serial is not null
            ? ("serial", serial, InventoryStreams.Serial(scope.Company, itemNo, serial))
            : ("lot", lot, lot is null ? (StreamId?)null : InventoryStreams.Lot(scope.Company, itemNo, lot));
        if (stream is not { } node || await scope.State.GetStateAsync(scope.Tenant, node, ct).ConfigureAwait(false) is not { State: not null })
        {
            throw new QueryRefusedException(new TypedError(
                InventoryTraceErrors.LotNotFound,
                value is null ? $"Trace a lot or serial number of {itemNo}: give lot or serial." : $"Item {itemNo} has no lot or serial number {value}.",
                field,
                "trace-known-node",
                args: value is null ? ErrorArgs.Of(("item", itemNo)) : ErrorArgs.Of(("item", itemNo), ("lot", value))));
        }

        return new Request(itemNo, serial is null ? lot : null, serial, direction == Forward, maxDepth, includeReversed);
    }

    // --- the walk ------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// One level of the walk: the node (even levels) or order (odd levels) it lists, the last row taken from it and the row it
    /// hangs under.
    /// </summary>
    private sealed class Frame(string id, string partition, ListIndexCursor? after, string? ownerId, string? ownerNode, int depth)
    {
        /// <summary>The node or order the frame lists.</summary>
        public string Id { get; } = id;

        public string Partition { get; } = partition;

        /// <summary>The last row taken; the next read starts after it.</summary>
        public ListIndexCursor? After { get; set; } = after;

        /// <summary>The id of the row whose children this frame lists; null for the start node's own edges.</summary>
        public string? OwnerId { get; } = ownerId;

        /// <summary>The node on the current path: a node frame's own, an order frame's the node frame's below it; null for the start node's frame.</summary>
        public string? OwnerNode { get; } = ownerNode;

        /// <summary>The depth of the rows this frame lists.</summary>
        public int Depth { get; } = depth;

        public Queue<ListIndexRow> Buffer { get; } = new();

        public bool Exhausted { get; set; }

        public int Reads { get; set; }
    }

    /// <summary>
    /// The cursor's frame: its partition, the last row taken (sort key, stream key), its owner row, the node on the path and its
    /// depth. Only the node or order is read back from <c>P</c>; every field is checked against what the walk would have made.
    /// </summary>
    private sealed record FrameState(string P, string? S, string? K, string? O, string? N, int D);

    /// <summary>The cursor: rows so far, the stack and the expanded nodes that can be reached again.</summary>
    private sealed record CursorState(long C, IReadOnlyList<FrameState> F, IReadOnlyList<string> X);

    private sealed class Walk
    {
        private readonly ReadScope _scope;
        private readonly Request _request;
        private readonly int _limit;
        private readonly string _company;
        private readonly List<Frame> _stack;
        private readonly HashSet<string> _expanded;
        private readonly Dictionary<string, TraceDegreeRow?> _degrees = new(StringComparer.Ordinal);
        private long _count;
        private int _emitted;

        private Walk(ReadScope scope, Request request, int limit, HashSet<string> expanded, long count)
        {
            _scope = scope;
            _request = request;
            _limit = limit;
            _company = ListKeys.Company(scope.Company);
            _stack = [];
            _expanded = expanded;
            _count = count;
        }

        public static Walk Start(ReadScope scope, Request request, int limit)
        {
            var walk = new Walk(scope, request, limit, new HashSet<string>(StringComparer.Ordinal), 0);
            walk._stack.Add(walk.NodeFrame(request.StartNode, null, null, null, 1));
            return walk;
        }

        /// <summary>The walk a cursor resumes; refused <see cref="InventoryTraceErrors.CursorInvalid"/> unless its shape is one this trace makes.</summary>
        public static Walk Resume(ReadScope scope, Request request, int limit, CursorState cursor)
        {
            var frames = cursor.F;
            if (cursor.C < frames.Count - 1 || cursor.C > int.MaxValue || frames.Count < 1 || frames.Count > request.MaxDepth || !ExpandedIsValid(cursor.X))
            {
                throw CursorInvalid();
            }

            var walk = new Walk(scope, request, limit, new HashSet<string>(cursor.X, StringComparer.Ordinal), cursor.C);
            long previousOwner = 0;
            for (var i = 0; i < frames.Count; i++)
            {
                var f = frames[i];
                var isNode = i % 2 == 0;
                if (f is null || f.D != i + 1 || (f.S is null) != (f.K is null) || walk.IdOf(f.P, isNode) is not { } id)
                {
                    throw CursorInvalid();
                }

                var after = f.S is null ? null : new ListIndexCursor(f.S, f.K!);
                if (i == 0)
                {
                    if (id != request.StartNode || f.O is not null || f.N is not null)
                    {
                        throw CursorInvalid();
                    }

                    walk._stack.Add(walk.NodeFrame(id, after, null, null, 1));
                    continue;
                }

                // The owner is a row taken earlier on the path: ids grow with depth and none is past the rows so far. The
                // node on the path is the frame's own (a node frame) or the node frame's below it (an order frame).
                var ownerNode = isNode ? id : walk._stack[i - 1].Id;
                if (!long.TryParse(f.O, NumberStyles.None, CultureInfo.InvariantCulture, out var owner) || owner <= previousOwner || owner > cursor.C
                    || f.N != ownerNode)
                {
                    throw CursorInvalid();
                }

                previousOwner = owner;
                walk._stack.Add(isNode ? walk.NodeFrame(id, after, f.O, id, i + 1) : walk.OrderFrame(id, ownerNode, after, f.O, i + 1));
            }

            return walk;
        }

        /// <summary>
        /// The expanded set as <see cref="Snapshot"/> writes it: non-empty nodes, distinct and in ordinal order, at most
        /// <see cref="MaxExpanded"/> of them and <see cref="MaxExpandedLength"/> characters together.
        /// </summary>
        private static bool ExpandedIsValid(IReadOnlyList<string> expanded)
        {
            if (expanded.Count > MaxExpanded)
            {
                return false;
            }

            var length = 0;
            string? previous = null;
            foreach (var x in expanded)
            {
                if (x is not { Length: > 0 } || (length += x.Length) > MaxExpandedLength
                    || (previous is not null && string.CompareOrdinal(previous, x) >= 0))
                {
                    return false;
                }

                previous = x;
            }

            return true;
        }

        /// <summary>
        /// The node or order of a cursor frame's partition, when the partition is exactly the one this walk builds for it (the
        /// caller's company, the request's direction and set, a node at even levels and an order at odd ones); else null.
        /// </summary>
        private string? IdOf(string? partition, bool node)
        {
            var empty = node ? TraceEdges.NodePartition(_company, "", !_request.Forward, _request.IncludeReversed)
                : TraceEdges.OrderPartition(_company, "", !_request.Forward, _request.IncludeReversed);
            var cut = (node ? _company + "|trace-node:" : _company + "|trace-order:").Length;
            if (partition is null || partition.Length <= empty.Length || !partition.StartsWith(empty[..cut], StringComparison.Ordinal)
                || !partition.EndsWith(empty[cut..], StringComparison.Ordinal))
            {
                return null;
            }

            var id = partition[cut..^(empty.Length - cut)];
            var rebuilt = node ? TraceEdges.NodePartition(_company, id, !_request.Forward, _request.IncludeReversed)
                : TraceEdges.OrderPartition(_company, id, !_request.Forward, _request.IncludeReversed);
            return string.Equals(rebuilt, partition, StringComparison.Ordinal) ? id : null;
        }

        private Frame NodeFrame(string node, ListIndexCursor? after, string? ownerId, string? ownerNode, int depth) =>
            new(node, TraceEdges.NodePartition(_company, node, !_request.Forward, _request.IncludeReversed), after, ownerId, ownerNode, depth);

        private Frame OrderFrame(string order, string ownerNode, ListIndexCursor? after, string? ownerId, int depth) =>
            new(order, TraceEdges.OrderPartition(_company, order, !_request.Forward, _request.IncludeReversed), after, ownerId, ownerNode, depth);

        /// <summary>The state after the rows taken so far, for the next page.</summary>
        public CursorState Snapshot() => new(
            _count,
            [.. _stack.Select(f => new FrameState(f.Partition, f.After?.SortKey, f.After?.StreamKey, f.OwnerId, f.OwnerNode, f.Depth))],
            [.. _expanded.Order(StringComparer.Ordinal)]);

        /// <summary>The next row of the walk in pre-order, or null at its end.</summary>
        public async Task<LotTraceRow?> NextAsync(CancellationToken ct)
        {
            while (_stack.Count > 0)
            {
                var top = _stack[^1];
                if (top.Buffer.Count == 0 && !top.Exhausted)
                {
                    await FillAsync(top, ct).ConfigureAwait(false);
                }

                if (!top.Buffer.TryDequeue(out var entry))
                {
                    _stack.RemoveAt(_stack.Count - 1);
                    continue;
                }

                top.After = entry.Cursor;
                if (entry.Row.State is not TraceEdgeRow edge)
                {
                    continue;
                }

                _emitted++;
                return await TakeAsync(top, edge, ct).ConfigureAwait(false);
            }

            return null;
        }

        /// <summary>
        /// Reads the frame's next chunk: 1, 2, 4, … rows, at most what the page still needs plus one, so rows read ahead
        /// and not taken stay within the rows the page lists.
        /// </summary>
        private async Task FillAsync(Frame frame, CancellationToken ct)
        {
            var cap = Math.Max(1, _limit - _emitted + 1);
            var chunk = Math.Min(1 << Math.Min(frame.Reads, 20), cap);
            frame.Reads++;
            var rows = await _scope.State.ListIndexAsync(
                _scope.Tenant,
                new ListIndexRead(InventoryTraceStreams.EdgeIndex, frame.Partition, chunk) { After = frame.After },
                ct).ConfigureAwait(false);
            foreach (var row in rows)
            {
                frame.Buffer.Enqueue(row);
            }

            frame.Exhausted = rows.Count < chunk;
        }

        /// <summary>The row of an edge taken from <paramref name="frame"/>, and its children's frame when it expands.</summary>
        private async Task<LotTraceRow> TakeAsync(Frame frame, TraceEdgeRow edge, CancellationToken ct)
        {
            var id = (++_count).ToString(CultureInfo.InvariantCulture);
            var reversed = edge.Quantity == 0m;
            var node = edge.Untracked ? null : TraceEdges.Node(edge.ItemNo, edge.Lot, edge.Serial);
            var cycle = false;
            var repeat = false;
            if (node is not null && !reversed && edge.Kind is TraceEdgeKind.Consumption or TraceEdgeKind.Output)
            {
                // Forward an output, backward a consumption leads to its node's own edges; the other kind to its order's.
                var nodeExpansion = edge.Kind == (_request.Forward ? TraceEdgeKind.Output : TraceEdgeKind.Consumption);
                if (nodeExpansion)
                {
                    cycle = node == _request.StartNode || _stack.Any(f => f.OwnerNode == node);
                    repeat = !cycle && _expanded.Contains(node);
                }

                if (!cycle && !repeat && frame.Depth < _request.MaxDepth)
                {
                    if (nodeExpansion)
                    {
                        if (await ReachedAgainAsync(node, edge.ProductionOrderNo!, ct).ConfigureAwait(false))
                        {
                            _expanded.Add(node);
                        }

                        _stack.Add(NodeFrame(node, null, id, node, frame.Depth + 1));
                    }
                    else
                    {
                        _stack.Add(OrderFrame(edge.ProductionOrderNo!, node, null, id, frame.Depth + 1));
                    }
                }
            }

            return new LotTraceRow(
                id,
                frame.OwnerId,
                frame.Depth,
                edge.Kind,
                edge.DocumentNo,
                edge.FirstDate,
                edge.LastDate,
                edge.ItemNo,
                edge.Lot,
                edge.Serial,
                edge.Quantity,
                edge.PartyKind,
                edge.PartyId,
                null,
                edge.ProductionOrderNo,
                edge.Untracked,
                cycle,
                repeat,
                reversed);
        }

        /// <summary>
        /// Whether a node expanded through <paramref name="order"/> can be reached again in this trace (erratum E71): it came
        /// out of (forward) or went into (backward) another order too, or the order has another tracked counterpart on the
        /// side the walk came from. A missing degree row counts as "yes".
        /// </summary>
        private async Task<bool> ReachedAgainAsync(string node, string order, CancellationToken ct) =>
            (await DegreeAsync(TraceEdges.NodeDegreeKey(_company, node, consumption: !_request.Forward), ct).ConfigureAwait(false)) is not { Many: false }
            || (await DegreeAsync(TraceEdges.OrderDegreeKey(_company, order, consumption: _request.Forward), ct).ConfigureAwait(false)) is not { Many: false };

        private async Task<TraceDegreeRow?> DegreeAsync(string key, CancellationToken ct)
        {
            if (!_degrees.TryGetValue(key, out var row))
            {
                row = (await _scope.State.GetStateAsync(_scope.Tenant, StreamId.For(InventoryTraceStreams.DegreeCategory, key), ct).ConfigureAwait(false))?.State as TraceDegreeRow;
                _degrees[key] = row;
            }

            return row;
        }
    }

    // --- party names ---------------------------------------------------------------------------------------------------------

    /// <summary>The rows with their parties' names, each party asked once over committed state (<see cref="InventorySlots.PartyNames"/>).</summary>
    private static async Task<IReadOnlyList<LotTraceRow>> NamedAsync(ReadScope scope, IReadOnlyList<LotTraceRow> rows, CancellationToken ct)
    {
        var parties = rows
            .Where(r => r.PartyKind is not null && r.PartyId is not null)
            .Select(r => (Kind: r.PartyKind!, Id: r.PartyId!))
            .Distinct()
            .ToArray();
        var committed = scope.Committed
            ?? scope.State as ICommittedReads
            ?? scope.Services?.GetService(typeof(ICommittedReads)) as ICommittedReads;
        if (parties.Length == 0 || committed is null)
        {
            return rows;
        }

        var company = scope.Company;
        var context = new CommandContext(scope.Tenant, scope.Company, new Actor("inventory.read", ActorKind.System));
        var names = await committed.ReadCommittedAsync(
            context,
            reads => parties.Select(p => reads.Provide(InventorySlots.PartyNames, new StockPartyNameRequest(company, new PartyRef(p.Kind, p.Id)))).ToArray(),
            ct).ConfigureAwait(false);
        var byParty = parties.Select((p, i) => (p, names[i])).ToDictionary(x => x.p, x => x.Item2);
        return [.. rows.Select(r => r.PartyKind is { } kind && r.PartyId is { } partyId ? r with { PartyName = byParty[(kind, partyId)] } : r)];
    }

    // --- the cursor ------------------------------------------------------------------------------------------------------------

    // "t1." + 16 hex digits of the request's hash + "." + base64url of the deflated JSON of the cursor state.
    private const string Prefix = "t1.";

    /// <summary>FNV-1a (64 bit) of the checked request: a cursor of another trace is refused.</summary>
    private static ulong Hash(Request request)
    {
        var hash = 14695981039346656037UL;
        var text = string.Join(
            "\u0000",
            InventoryTraceReadNames.Trace,
            request.ItemNo,
            request.Lot ?? "",
            request.Serial ?? "",
            request.Forward ? Forward : Backward,
            request.MaxDepth.ToString(CultureInfo.InvariantCulture),
            request.IncludeReversed ? "true" : "false");
        foreach (var b in Encoding.UTF8.GetBytes(text))
        {
            hash = (hash ^ b) * 1099511628211UL;
        }

        return hash;
    }

    private static string Encode(CursorState state, ulong hash)
    {
        using var buffer = new MemoryStream();
        using (var deflate = new DeflateStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
        {
            JsonSerializer.Serialize(deflate, state);
        }

        var text = Prefix + hash.ToString("x16", CultureInfo.InvariantCulture) + "." + Convert.ToBase64String(buffer.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return text.Length <= MaxCursorLength
            ? text
            : throw new QueryRefusedException(new TypedError(
                InventoryTraceErrors.CursorTooLarge,
                $"The next page's cursor would be {text.Length} characters, over the limit of {MaxCursorLength}: trace with a smaller maxDepth or from a narrower start.",
                "maxDepth",
                "trace-cursor-size",
                args: ErrorArgs.Of(("limit", MaxCursorLength.ToString(CultureInfo.InvariantCulture)))));
    }

    private static QueryRefusedException CursorInvalid() => new(new TypedError(
        InventoryTraceErrors.CursorInvalid, "after is not a cursor of this lot.trace query: pass the next cursor of the previous page.", "after", "trace-cursor"));

    /// <summary>The cursor's state; refused <see cref="InventoryTraceErrors.CursorInvalid"/> unless this trace gave it.</summary>
    private static CursorState Decode(string text, ulong hash)
    {
        if (text.Length > MaxCursorLength
            || !text.StartsWith(Prefix, StringComparison.Ordinal)
            || text.Length < Prefix.Length + 17
            || text[Prefix.Length + 16] != '.'
            || !string.Equals(text.Substring(Prefix.Length, 16), hash.ToString("x16", CultureInfo.InvariantCulture), StringComparison.Ordinal))
        {
            throw CursorInvalid();
        }

        try
        {
            var body = text[(Prefix.Length + 17)..].Replace('-', '+').Replace('_', '/');
            body = body.PadRight(body.Length + ((4 - (body.Length % 4)) % 4), '=');
            using var deflate = new DeflateStream(new MemoryStream(Convert.FromBase64String(body)), CompressionMode.Decompress);

            // Inflate at most MaxCursorBody bytes: a small text must not expand without bound.
            using var json = new MemoryStream();
            var chunk = new byte[4096];
            int read;
            while ((read = deflate.Read(chunk, 0, chunk.Length)) > 0)
            {
                if (json.Length + read > MaxCursorBody)
                {
                    throw CursorInvalid();
                }

                json.Write(chunk, 0, read);
            }

            json.Position = 0;
            var state = JsonSerializer.Deserialize<CursorState>(json);
            return state is { F: not null, X: not null } && state.F.All(f => f is not null)
                ? state
                : throw CursorInvalid();
        }
        catch (Exception e) when (e is JsonException or InvalidDataException or FormatException or ArgumentException or NotSupportedException or IOException)
        {
            throw CursorInvalid();
        }
    }
}
