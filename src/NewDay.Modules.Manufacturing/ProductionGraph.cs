using NewDay.Kernel;
using NewDay.Modules.Inventory;

namespace NewDay.Modules.Manufacturing;

/// <summary>
/// The production graph (docs/specs/manufacturing.md §2, decision 40): one row per item with the items it is made from,
/// the items it is used in and the cycle it belongs to. A cycle is a strongly connected set of items that are not valued
/// at standard (a standard item's value is a constant, so it cuts every loop through it). Edges are append-only: certifying
/// a BOM version adds its edges and finds the cycles they close; closing a version changes nothing. A cycle with a FIFO or
/// specific member is refused. Pure.
/// </summary>
internal static class ProductionGraph
{
    private const string Arrow = " → ";

    /// <summary>A refused cycle: the offending member, the path around the loop and the members of the item's cycle.</summary>
    internal sealed record Refusal(string Item, string Path, IReadOnlySet<string> Members);

    /// <summary>The rows to save, or the refusal.</summary>
    internal sealed record Result(IReadOnlyList<(StreamId Stream, ProductionGraphItemRow Row)> Rows, Refusal? Cycle)
    {
        /// <summary>Adds the changed rows to a decision.</summary>
        public Decision Save(Decision decision)
        {
            foreach (var (stream, row) in Rows)
            {
                decision = decision.AndSave(stream, row);
            }

            return decision;
        }
    }

    private sealed class Node(string item, ProductionGraphItemRow? stored)
    {
        public string Item { get; } = item;

        public ProductionGraphItemRow? Stored { get; } = stored;

        public SortedSet<string> MadeFrom { get; } = new(stored?.MadeFrom ?? [], StringComparer.Ordinal);

        public SortedSet<string> UsedIn { get; } = new(stored?.UsedIn ?? [], StringComparer.Ordinal);

        public ProductionCycle? Cycle { get; set; } = stored?.Cycle;
    }

    /// <summary>
    /// Adds the made-from edges of a certified BOM version and finds the cycles they close. Edges are append-only (§2, "ever
    /// created"; review ruling R2): closing or replacing a version never removes one. Only what is reachable from a new
    /// edge is read (review ruling R1): a version that adds no edge reads only its outputs' rows.
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="edges">Each output of the version and the items it is made from.</param>
    /// <param name="date">The valid-from of the version (a new cycle's formed-on date).</param>
    /// <param name="reads">The reads.</param>
    public static Result Add(CompanyId company, IReadOnlyList<(string Item, IReadOnlyList<string> From)> edges, DateOnly date, IReadContext reads)
    {
        var nodes = new Dictionary<string, Node>(StringComparer.Ordinal);
        Node Load(string item)
        {
            if (!nodes.TryGetValue(item, out var node))
            {
                // A version read: two certifications touching the same rows cannot both commit.
                node = new Node(item, reads.Get<ProductionGraphItemRow>(ManufacturingStreams.GraphItem(company, item)));
                nodes.Add(item, node);
            }

            return node;
        }

        var added = new List<(string Parent, string Component)>();
        foreach (var (item, from) in edges)
        {
            var parent = Load(item);
            foreach (var component in from.Where(c => !parent.MadeFrom.Contains(c)).Distinct(StringComparer.Ordinal))
            {
                added.Add((item, component));
            }
        }

        if (added.Count == 0)
        {
            return new Result([], null);
        }

        foreach (var (parent, component) in added)
        {
            Load(parent).MadeFrom.Add(component);
            Load(component).UsedIn.Add(parent);
        }

        var methods = new Dictionary<string, CostingMethod?>(StringComparer.Ordinal);
        bool Counts(string item)
        {
            if (!methods.TryGetValue(item, out var method))
            {
                method = ManufacturingRules.Method(company, item, reads);
                methods.Add(item, method);
            }

            return method is not CostingMethod.Standard;
        }

        // A new edge closes a loop only when its parent is reachable from its component along made-from edges of items
        // that are not standard (a standard item cuts every loop through it).
        var open = added.Where(e => Counts(e.Parent) && Counts(e.Component)).ToList();
        var reach = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>(open.Select(e => e.Component));
        while (queue.Count > 0)
        {
            var item = queue.Dequeue();
            if (!reach.Add(item))
            {
                continue;
            }

            foreach (var next in Load(item).MadeFrom.Where(Counts))
            {
                if (!reach.Contains(next))
                {
                    queue.Enqueue(next);
                }
            }
        }

        var closing = open.Where(e => reach.Contains(e.Parent)).Select(e => e.Parent).Distinct(StringComparer.Ordinal).ToList();
        if (closing.Count > 0)
        {
            // The new cycles are made of what the new edges reach and the old cycles of their parents.
            var vertices = new HashSet<string>(reach, StringComparer.Ordinal);
            foreach (var parent in closing)
            {
                vertices.Add(parent);
                vertices.UnionWith(Load(parent).Stored?.Cycle?.Members ?? []);
            }

            foreach (var v in vertices)
            {
                Load(v);
            }

            var cycles = StronglyConnected(vertices.Where(Counts), item => nodes[item].MadeFrom.Where(Counts));
            foreach (var members in cycles.OrderBy(m => m.Min(StringComparer.Ordinal), StringComparer.Ordinal))
            {
                // Deterministic arguments (review ruling R5): the lowest offending member, whatever the certify order.
                if (members.Order(StringComparer.Ordinal).FirstOrDefault(m => methods[m] is CostingMethod.Fifo or CostingMethod.Specific) is { } offending)
                {
                    return new Result([], new Refusal(offending, Path(offending, members, nodes), members));
                }
            }

            foreach (var members in cycles)
            {
                var sorted = members.Order(StringComparer.Ordinal).ToArray();
                var old = sorted.Select(m => nodes[m].Stored?.Cycle).FirstOrDefault(c => c is not null && c.Members.SequenceEqual(sorted, StringComparer.Ordinal));
                var cycle = new ProductionCycle(sorted[0], sorted, old?.FormedOn ?? date);
                foreach (var member in sorted)
                {
                    nodes[member].Cycle = cycle;
                }
            }
        }

        var rows = new List<(StreamId, ProductionGraphItemRow)>();
        foreach (var node in nodes.Values.OrderBy(n => n.Item, StringComparer.Ordinal))
        {
            var row = new ProductionGraphItemRow(node.Item, [.. node.MadeFrom], [.. node.UsedIn], node.Cycle);
            if (node.Stored is null ? row.MadeFrom.Count == 0 && row.UsedIn.Count == 0 && row.Cycle is null : Same(node.Stored, row))
            {
                continue;
            }

            rows.Add((ManufacturingStreams.GraphItem(company, node.Item), row));
        }

        return new Result(rows, null);
    }

    private static bool Same(ProductionGraphItemRow a, ProductionGraphItemRow b) =>
        a.MadeFrom.SequenceEqual(b.MadeFrom, StringComparer.Ordinal)
        && a.UsedIn.SequenceEqual(b.UsedIn, StringComparer.Ordinal)
        && (a.Cycle is null
            ? b.Cycle is null
            : b.Cycle is not null && a.Cycle.Key == b.Cycle.Key && a.Cycle.FormedOn == b.Cycle.FormedOn && a.Cycle.Members.SequenceEqual(b.Cycle.Members, StringComparer.Ordinal));

    /// <summary>The path from the item around its loop back to it along made-from edges inside the cycle (breadth first).</summary>
    private static string Path(string item, IReadOnlySet<string> members, Dictionary<string, Node> nodes)
    {
        var previous = new Dictionary<string, string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        queue.Enqueue(item);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var next in nodes[current].MadeFrom.Where(members.Contains))
            {
                if (next == item)
                {
                    var path = new List<string> { item };
                    for (var at = current; at != item; at = previous[at])
                    {
                        path.Add(at);
                    }

                    path.Reverse();
                    return string.Join(Arrow, [item, .. path]);
                }

                if (previous.TryAdd(next, current))
                {
                    queue.Enqueue(next);
                }
            }
        }

        return item;
    }

    /// <summary>Tarjan's algorithm: the strongly connected sets with more than one member or a loop onto itself.</summary>
    private static List<IReadOnlySet<string>> StronglyConnected(IEnumerable<string> vertices, Func<string, IEnumerable<string>> edges)
    {
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        var low = new Dictionary<string, int>(StringComparer.Ordinal);
        var onStack = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        var result = new List<IReadOnlySet<string>>();
        var counter = 0;
        var inside = vertices.ToHashSet(StringComparer.Ordinal);

        foreach (var root in inside.Order(StringComparer.Ordinal))
        {
            if (index.ContainsKey(root))
            {
                continue;
            }

            // Iterative depth-first search: a frame is a vertex and the enumerator of its remaining edges.
            var frames = new Stack<(string Vertex, IEnumerator<string> Next)>();
            Enter(root);
            while (frames.Count > 0)
            {
                var (vertex, next) = frames.Peek();
                if (next.MoveNext())
                {
                    var w = next.Current;
                    if (!index.TryGetValue(w, out var at))
                    {
                        Enter(w);
                    }
                    else if (onStack.Contains(w))
                    {
                        low[vertex] = Math.Min(low[vertex], at);
                    }

                    continue;
                }

                frames.Pop();
                next.Dispose();
                if (frames.Count > 0)
                {
                    var parent = frames.Peek().Vertex;
                    low[parent] = Math.Min(low[parent], low[vertex]);
                }

                if (low[vertex] == index[vertex])
                {
                    var members = new HashSet<string>(StringComparer.Ordinal);
                    string w;
                    do
                    {
                        w = stack.Pop();
                        onStack.Remove(w);
                        members.Add(w);
                    }
                    while (w != vertex);

                    if (members.Count > 1 || edges(vertex).Contains(vertex))
                    {
                        result.Add(members);
                    }
                }
            }

            void Enter(string v)
            {
                index[v] = counter;
                low[v] = counter;
                counter++;
                stack.Push(v);
                onStack.Add(v);
                frames.Push((v, edges(v).Where(inside.Contains).ToList().GetEnumerator()));
            }
        }

        return result;
    }

    /// <summary>
    /// <c>item.update</c> (field <c>costingMethod</c>) and <c>item.change-costing-method</c> (field <c>to</c>) may not make a cycle member
    /// FIFO or specific: <c>item.cycle-method</c>.
    /// </summary>
    internal sealed class CycleMethodGuard : ICommandValidator<UpdateItem>, ICommandValidator<ChangeCostingMethod>
    {
        public IEnumerable<TypedError> Validate(ChangeCostingMethod command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(reads);
            return command.To is CostingMethod.Fifo or CostingMethod.Specific && ManufacturingRules.IsCode(command.ItemNo)
                && reads.Get<ProductionGraphItemRow>(ManufacturingStreams.GraphItem(reads.Context.Company, command.ItemNo))?.Cycle is { } cycle
                    ? [InCycle(command.ItemNo, cycle, "to")]
                    : [];
        }

        public IEnumerable<TypedError> Validate(UpdateItem command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(reads);
            if (command.CostingMethod is not { } method || !ManufacturingRules.IsCode(command.No))
            {
                yield break;
            }

            var company = reads.Context.Company;
            var row = reads.Get<ProductionGraphItemRow>(ManufacturingStreams.GraphItem(company, command.No));

            // A standard item cuts the loops through it; leaving standard could close a cycle the graph never checked
            // (review ruling R6).
            if (method != CostingMethod.Standard
                && row is { } edges && (edges.MadeFrom.Count > 0 || edges.UsedIn.Count > 0)
                && ManufacturingRules.Method(company, command.No, reads) is CostingMethod.Standard)
            {
                yield return new TypedError(
                    InventoryErrors.ItemStandardInGraph,
                    $"Item {command.No} is valued at standard cost and is in a bill of materials; it stays at standard.",
                    "costingMethod",
                    "graph-items-keep-standard",
                    args: ErrorArgs.Of(("item", command.No)));
                yield break;
            }

            if (method is (CostingMethod.Fifo or CostingMethod.Specific) && row?.Cycle is { } cycle)
            {
                yield return InCycle(command.No, cycle, "costingMethod");
            }
        }

        private static TypedError InCycle(string item, ProductionCycle cycle, string field) => new(
            InventoryErrors.ItemCycleMethod,
            $"Item {item} is part of the production cycle {cycle.Key}; only items with average cost can be.",
            field,
            "cycle-members-average",
            args: ErrorArgs.Of(("item", item), ("cycle", cycle.Key)));
    }
}
