using System.Globalization;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M5Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// The invariants M5 touches, over generated histories of lot and serial movements (no workers: the trace does not depend
/// on costs). A history starts from G-STOCK with three released orders (TABLE 10, KIT 10, MACHINE 5) and a released
/// sales order of TABLE, and draws from: stock receipts, purchase receipts and purchase returns of new RESIN lots; issues,
/// counts (shortage and surplus) and transfers of RESIN lots; consumption of RESIN lots into the TABLE and KIT orders,
/// with untracked BOARD and SCREW beside them; outputs of TABLE lots and of untracked KIT; shipments and sales returns of
/// TABLE lots; CONTROLLER serials received, consumed into the MACHINE order and MACHINE serials output; and reversals of
/// any earlier stock document, production posting, purchase receipt or shipment. Refusals (reservations, stock, over-output)
/// are part of the history: a refused command must leave no edge.
/// <list type="bullet">
/// <item><b>Every lot movement yields exactly its edges</b>: per node and direction, the depth-1 rows with
/// <c>includeReversed</c> are the model's edges, one per (node, direction, target), with the net quantity, the party and
/// <c>reversed</c> exactly when the net is 0; without <c>includeReversed</c> the zero rows are gone.</item>
/// <item><b>Trace is symmetric</b> (forward and backward are inverses, order-level genealogy): every (A, order, B, qA, qB)
/// seen forward from A at depth 2 is seen backward from B, and each equals the model's net quantities; an order's
/// untracked components and outputs are listed once per item.</item>
/// <item><b>Paging is stable and complete</b>: every trace has the walk's shape, and its pages of 1, 2 and 3 rows put
/// together equal the trace in one page.</item>
/// <item><b>Replay</b> rebuilds identical state and identical traces.</item>
/// <item><b>Simulate equals execute and writes nothing</b>, the traces of the touched nodes included.</item>
/// </list>
/// Coverage does not depend on CsCheck's seed (R9, erratum E6): a scripted history that commits every kind runs first.
/// </summary>
public sealed class M5PropertyTests
{
    private const int Iterations = 10;

    private enum Kind
    {
        StockReceipt,
        PurchaseReceipt,
        ConsumeIntoTable,
        ConsumeIntoKit,
        OutputTable,
        OutputKit,
        Ship,
        Issue,
        CountSurplus,
        CountShortage,
        Transfer,
        Reverse,
        SalesReturn,
        PurchaseReturn,
        ReceiveSerial,
        ConsumeSerial,
        OutputSerial,
    }

    private const int Kinds = 17;

    private const string Tarnija = "Tarnija OÜ";
    private const string Klient = "Klient AS";

    private sealed record Node(string Item, string? Lot, string? Serial)
    {
        public bool Tracked => Lot is not null || Serial is not null;

        public override string ToString() => Lot is not null ? $"{Item} {Lot}" : Serial is not null ? $"{Item} #{Serial}" : $"{Item} (untracked)";
    }

    /// <summary>One movement's part of an edge: in or out of a node, of a kind, towards an order or a document.</summary>
    private sealed record Contribution(Node Node, bool In, TraceEdgeKind Kind, string? Order, string? Document, string? Party, decimal Quantity, DateOnly Date)
    {
        public Contribution Negated(DateOnly date) => this with { Quantity = -Quantity, Date = date };

        public (Node, bool, TraceEdgeKind, string?, string?) Key => (Node, In, Kind, Order, Order is null ? Document : null);
    }

    private sealed class History
    {
        private readonly int[] _committed;
        private int _day;
        private int _lots;
        private int _serials;

        public History(int[] committed)
        {
            _committed = committed;
            Kernel = ClockedKernel([.. Givens(), .. GStockM2()]);
            foreach (var receipt in Kernel.Log.Select(e => e.Event).OfType<PurchaseReceiptPosted>())
            {
                foreach (var line in receipt.Lines.Where(l => l.Lot is not null || l.Serials is { Count: > 0 }))
                {
                    foreach (var node in NodesOf(line.ItemNo, line.Lot, line.Serials))
                    {
                        Add(receipt.No, new Contribution(node.Node, true, TraceEdgeKind.PurchaseReceipt, null, receipt.No, Tarnija, node.Quantity(line.Quantity), receipt.PostingDate));
                    }
                }
            }

            TableOrder = OrderNo(Run(Kernel, CreateOrder(T, 10m, Nov(2))));
            Run(Kernel, Release(TableOrder, Nov(2)));
            KitOrder = OrderNo(Run(Kernel, CreateOrder(K, 10m, Nov(2))));
            Run(Kernel, Release(KitOrder, Nov(2)));
            MachineOrder = OrderNo(Run(Kernel, CreateOrder(M, 5m, Nov(2))));
            Run(Kernel, Release(MachineOrder, Nov(2)));
            SalesOrderNo = SalesOrder(Kernel, C1, T, 1000m, Nov(2));
        }

        public InMemoryKernel Kernel { get; }

        public string TableOrder { get; }

        public string KitOrder { get; }

        public string MachineOrder { get; }

        public string SalesOrderNo { get; }

        /// <summary>Every committed document's contributions, by document number, in commit order.</summary>
        public Dictionary<string, List<Contribution>> Documents { get; } = new(StringComparer.Ordinal);

        public List<Contribution> Contributions { get; } = [];

        public List<(string Document, string Kind)> Reversible { get; } = [];

        public List<(string Shipment, string Lot)> Shipments { get; } = [];

        public List<(string Receipt, string Lot)> PurchaseReceipts { get; } = [];

        public List<string> SerialsInStock { get; } = [];

        public int TableOutputs { get; set; }

        public int KitOutputs { get; set; }

        public int MachineOutputs { get; set; }

        public HashSet<Node> Nodes => [.. Contributions.Select(c => c.Node).Where(n => n.Tracked)];

        private static IEnumerable<(Node Node, Func<decimal, decimal> Quantity)> NodesOf(string item, string? lot, IReadOnlyList<string>? serials) =>
            serials is { Count: > 0 }
                ? serials.Select(s => (new Node(item, null, s), (Func<decimal, decimal>)(_ => 1m)))
                : [(new Node(item, lot, null), q => q)];

        private void Add(string document, params Contribution[] contributions)
        {
            if (!Documents.TryGetValue(document, out var list))
            {
                list = [];
                Documents[document] = list;
            }

            list.AddRange(contributions);
            Contributions.AddRange(contributions);
        }

        public DateOnly Next() => Nov(3).AddDays(_day++);

        private string NewLot(string prefix) => prefix + "-" + (++_lots).ToString(CultureInfo.InvariantCulture);

        private string NewSerial(string prefix) => prefix + "-" + (++_serials).ToString(CultureInfo.InvariantCulture);

        private (string Lot, decimal Quantity)[] Lots(string item, string location = Plant) =>
            [.. (Stock(Kernel, item, location)?.Buckets ?? []).Where(b => b.Lot is not null && b.Quantity > 0m).Select(b => (b.Lot!, b.Quantity)).OrderBy(b => b.Item1, StringComparer.Ordinal)];

        /// <summary>
        /// Simulates, then executes one command: the simulation writes nothing (the traces of <paramref name="touched"/>
        /// included) and agrees with the execution; when it commits, its contributions join the model.
        /// </summary>
        private ExecutionResult Step(Kind kind, Command command, Node[] touched, Func<ExecutionResult, DateOnly, Contribution[]> edges, DateOnly date, string? reversibleAs = null)
        {
            var before = Footprint(Kernel);
            var traces = TracesText(Kernel, touched);
            var simulated = Kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
            Assert.Equal(before, Footprint(Kernel));
            Assert.Equal(traces, TracesText(Kernel, touched));
            var executed = Kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
            Assert.Equal(Describe(simulated), Describe(executed));
            if (!executed.Committed)
            {
                Assert.Equal(before, Footprint(Kernel));
                Assert.Equal(traces, TracesText(Kernel, touched));
                return executed;
            }

            var document = executed.Numbers.Count > 0 ? executed.Numbers[^1].Value : command.CommandId.ToString();
            Add(document, edges(executed, date));
            if (reversibleAs is not null)
            {
                Reversible.Add((document, reversibleAs));
            }

            _committed[(int)kind]++;
            return executed;
        }

        public void Apply((int Kind, int Arg) step)
        {
            var date = Next();
            var arg = step.Arg;
            switch ((Kind)step.Kind)
            {
                case Kind.StockReceipt:
                    {
                        var lot = NewLot("G");
                        var quantity = 2m + (arg % 3);
                        var node = new Node(R, lot, null);
                        Step(Kind.StockReceipt, StockIn(date, Plant, new StockReceiptLine(R, quantity, 8.00m, Lot: lot)), [node],
                            (r, d) => [new Contribution(node, true, TraceEdgeKind.StockReceipt, null, No(r, InventoryNumberSeries.Stock), null, quantity, d)], date, "stock");
                        break;
                    }

                case Kind.PurchaseReceipt:
                    {
                        var lot = NewLot("P");
                        var quantity = 3m + (arg % 3);
                        var po = No(Run(Kernel, Po(V1, date, Plant, PoLine(R, quantity, 8.00m))), OrderNumberSeries.PurchaseOrder);
                        Run(Kernel, IssuePo(po));
                        var node = new Node(R, lot, null);
                        var result = Step(Kind.PurchaseReceipt, Receive(po, date, RcLine(1, quantity, lot)), [node],
                            (r, d) => [new Contribution(node, true, TraceEdgeKind.PurchaseReceipt, null, No(r, OrderNumberSeries.PurchaseReceipt), Tarnija, quantity, d)], date, "receipt");
                        if (result.Committed)
                        {
                            PurchaseReceipts.Add((No(result, OrderNumberSeries.PurchaseReceipt), lot));
                        }

                        break;
                    }

                case Kind.ConsumeIntoTable or Kind.ConsumeIntoKit:
                    {
                        var lots = Lots(R);
                        if (lots.Length == 0)
                        {
                            break;
                        }

                        var (lot, onHand) = lots[arg % lots.Length];
                        var quantity = Math.Min(onHand, 1m + (arg % 2));
                        var table = (Kind)step.Kind == Kind.ConsumeIntoTable;
                        var order = table ? TableOrder : KitOrder;
                        var untracked = table ? B : Sw;
                        var untrackedQuantity = 1m + (arg % 4);
                        var node = new Node(R, lot, null);
                        var command = Consume(order, date, Comp(table ? 3 : 2, quantity, lot: lot), Comp(1, untrackedQuantity));
                        Step((Kind)step.Kind, command, [node],
                            (r, d) =>
                            [
                                new Contribution(node, false, TraceEdgeKind.Consumption, order, null, null, quantity, d),
                                new Contribution(new Node(untracked, null, null), false, TraceEdgeKind.Consumption, order, null, null, untrackedQuantity, d),
                            ],
                            date,
                            "production");
                        break;
                    }

                case Kind.OutputTable when TableOutputs < 10:
                    {
                        var lot = arg % 2 == 0 ? "TA" : "TB";
                        var node = new Node(T, lot, null);
                        var result = Step(Kind.OutputTable, Output(TableOrder, date, 1m, lot: lot), [node],
                            (r, d) => [new Contribution(node, true, TraceEdgeKind.Output, TableOrder, null, null, 1m, d)], date, "production");
                        TableOutputs += result.Committed ? 1 : 0;
                        break;
                    }

                case Kind.OutputKit when KitOutputs < 10:
                    {
                        var result = Step(Kind.OutputKit, Output(KitOrder, date, 1m), [],
                            (r, d) => [new Contribution(new Node(K, null, null), true, TraceEdgeKind.Output, KitOrder, null, null, 1m, d)], date, "production");
                        KitOutputs += result.Committed ? 1 : 0;
                        break;
                    }

                case Kind.Ship:
                    {
                        var lots = Lots(T);
                        if (lots.Length == 0)
                        {
                            break;
                        }

                        var (lot, _) = lots[arg % lots.Length];
                        var node = new Node(T, lot, null);
                        var result = Step(Kind.Ship, Shipment(SalesOrderNo, date, 1m, lot: lot), [node],
                            (r, d) => [new Contribution(node, false, TraceEdgeKind.Shipment, null, No(r, OrderNumberSeries.Shipment), Klient, 1m, d)], date, "shipment");
                        if (result.Committed)
                        {
                            Shipments.Add((No(result, OrderNumberSeries.Shipment), lot));
                        }

                        break;
                    }

                case Kind.Issue:
                    {
                        var lots = Lots(R);
                        if (lots.Length == 0)
                        {
                            break;
                        }

                        var (lot, _) = lots[arg % lots.Length];
                        var node = new Node(R, lot, null);
                        Step(Kind.Issue, StockOut(date, Plant, ILine(R, 1m, lot)), [node],
                            (r, d) => [new Contribution(node, false, TraceEdgeKind.Issue, null, No(r, InventoryNumberSeries.Stock), null, 1m, d)], date, "stock");
                        break;
                    }

                case Kind.CountSurplus or Kind.CountShortage:
                    {
                        var lots = Lots(R);
                        if (lots.Length == 0)
                        {
                            break;
                        }

                        var (lot, book) = lots[arg % lots.Length];
                        var surplus = (Kind)step.Kind == Kind.CountSurplus;
                        var node = new Node(R, lot, null);
                        var line = surplus
                            ? new StockCountLine(R, book + 1m, Lot: lot, ExpectedQuantity: book, UnitCost: 8.00m)
                            : new StockCountLine(R, book - 1m, Lot: lot, ExpectedQuantity: book);
                        var count = new PostStockCount(Id(), date, Plant, date, [Members.Jaan], "Spot count", [line]);
                        Step((Kind)step.Kind, count, [node],
                            (r, d) => [new Contribution(node, surplus, surplus ? TraceEdgeKind.CountSurplus : TraceEdgeKind.CountShortage, null, No(r, InventoryNumberSeries.Stock), null, 1m, d)], date, "stock");
                        break;
                    }

                case Kind.Transfer:
                    {
                        var lots = Lots(R);
                        if (lots.Length == 0)
                        {
                            break;
                        }

                        var (lot, _) = lots[arg % lots.Length];
                        var node = new Node(R, lot, null);
                        // Transfers keep the lot and make no edge.
                        Step(Kind.Transfer, new PostStockTransfer(Id(), date, Plant, Shop, [new StockTransferLine(R, 1m, Lot: lot)]), [node], (_, _) => [], date, "stock");
                        break;
                    }

                case Kind.Reverse when Reversible.Count > 0:
                    {
                        var (document, kind) = Reversible[arg % Reversible.Count];
                        Command command = kind switch
                        {
                            "stock" => new ReverseStockDocument(Id(), document, date),
                            "production" => ReversePosting(document, date),
                            "shipment" => new ReverseSalesShipment(Id(), document, date),
                            _ => new ReversePurchaseReceipt(Id(), document, date),
                        };
                        var touched = Documents[document].Select(c => c.Node).Where(n => n.Tracked).Distinct().ToArray();
                        var result = Step(Kind.Reverse, command, touched, (_, d) => [.. Documents[document].Select(c => c.Negated(d))], date);
                        if (result.Committed)
                        {
                            Reversible.RemoveAll(x => x.Document == document);
                            Shipments.RemoveAll(x => x.Shipment == document);
                            PurchaseReceipts.RemoveAll(x => x.Receipt == document);
                        }

                        break;
                    }

                case Kind.SalesReturn when Shipments.Count > 0:
                    {
                        var (shipment, lot) = Shipments[arg % Shipments.Count];
                        var node = new Node(T, lot, null);
                        Step(Kind.SalesReturn, new PostSalesReturnReceipt(Id(), C1, date, [new SalesReturnReceiptLineInput(shipment, 1, 1m, Lot: lot)]), [node],
                            (r, d) => [new Contribution(node, true, TraceEdgeKind.SalesReturn, null, No(r, OrderNumberSeries.SalesReturn), Klient, 1m, d)], date);
                        break;
                    }

                case Kind.PurchaseReturn when PurchaseReceipts.Count > 0:
                    {
                        var (receipt, lot) = PurchaseReceipts[arg % PurchaseReceipts.Count];
                        var node = new Node(R, lot, null);
                        Step(Kind.PurchaseReturn, new PostPurchaseReturnShipment(Id(), V1, date, [new PurchaseReturnShipmentLineInput(receipt, 1, 1m, Lot: lot)]), [node],
                            (r, d) => [new Contribution(node, false, TraceEdgeKind.PurchaseReturn, null, No(r, OrderNumberSeries.PurchaseReturn), Tarnija, 1m, d)], date);
                        break;
                    }

                case Kind.ReceiveSerial:
                    {
                        var serial = NewSerial("S");
                        var node = new Node(Ctrl, null, serial);
                        var result = Step(Kind.ReceiveSerial, StockIn(date, Plant, new StockReceiptLine(Ctrl, 1m, 200.00m, Serials: [serial])), [node],
                            (r, d) => [new Contribution(node, true, TraceEdgeKind.StockReceipt, null, No(r, InventoryNumberSeries.Stock), null, 1m, d)], date, "stock");
                        if (result.Committed)
                        {
                            SerialsInStock.Add(serial);
                        }

                        break;
                    }

                case Kind.ConsumeSerial when SerialsInStock.Count > 0:
                    {
                        var serial = SerialsInStock[arg % SerialsInStock.Count];
                        var node = new Node(Ctrl, null, serial);
                        var result = Step(Kind.ConsumeSerial, Consume(MachineOrder, date, Comp(2, 1m, serial: serial)), [node],
                            (r, d) => [new Contribution(node, false, TraceEdgeKind.Consumption, MachineOrder, null, null, 1m, d)], date, "production");
                        if (result.Committed)
                        {
                            SerialsInStock.Remove(serial);
                        }

                        break;
                    }

                case Kind.OutputSerial when MachineOutputs < 5:
                    {
                        var serial = NewSerial("M");
                        var node = new Node(M, null, serial);
                        var result = Step(Kind.OutputSerial, OutputSerial(MachineOrder, date, serial), [node],
                            (r, d) => [new Contribution(node, true, TraceEdgeKind.Output, MachineOrder, null, null, 1m, d)], date, "production");
                        MachineOutputs += result.Committed ? 1 : 0;
                        break;
                    }
            }
        }
    }

    // --- the expected rows ----------------------------------------------------------------------------------------------------

    private static string Quantity(decimal q) => q.ToString("0.######", CultureInfo.InvariantCulture);

    /// <summary>A row text as <see cref="M5Data.Describe"/> writes it, at <paramref name="depth"/>.</summary>
    private static string RowText(int depth, TraceEdgeKind kind, Node node, decimal quantity, string? order, string? document, string? party) =>
        $"{depth} {kind} {node} {Quantity(quantity)} {(order is not null ? "order " + order : "doc " + document)}{(party is null ? "" : " " + party)}{(node.Tracked ? "" : " untracked")}{(quantity == 0m ? " reversed" : "")}";

    /// <summary>The model's edges: one per (node, direction, kind, target), with the net quantity.</summary>
    private static IEnumerable<(Contribution First, decimal Net, DateOnly FirstDate, DateOnly LastDate)> Edges(History history) =>
        history.Contributions
            .GroupBy(c => c.Key)
            .Select(g => (g.First(), g.Sum(c => c.Quantity), g.Min(c => c.Date), g.Max(c => c.Date)));

    private static string TracesText(InMemoryKernel kernel, IEnumerable<Node> nodes) =>
        string.Join(
            "\n",
            nodes.Where(n => n.Tracked).OrderBy(n => n.ToString(), StringComparer.Ordinal).SelectMany(n => new[] { Forward, Backward }.Select(direction =>
                n + " " + direction + ": " + Outline(TraceOrEmpty(kernel, n.Item, n.Lot, n.Serial, direction)))));

    /// <summary>
    /// A node's whole trace, or none while the node has no movement yet: the footprint around a step reads the step's nodes
    /// before the step makes them, and a lot with no edge is refused <c>trace.lot-not-found</c> (MF157).
    /// </summary>
    private static List<LotTraceRow> TraceOrEmpty(InMemoryKernel kernel, string item, string? lot, string? serial, string direction)
    {
        try
        {
            return Trace(kernel, item, lot, serial, direction, includeReversed: true);
        }
        catch (QueryRefusedException refused) when (refused.Error.Code == "trace.lot-not-found")
        {
            return [];
        }
    }

    // --- the checks -------------------------------------------------------------------------------------------------------------

    /// <summary>Every lot movement yields exactly its edges, and reversals leave them at 0 and hide them.</summary>
    private static void ExactlyItsEdges(History history)
    {
        var edges = Edges(history).ToArray();
        foreach (var node in history.Nodes)
        {
            foreach (var (direction, inbound) in new[] { (Forward, false), (Backward, true) })
            {
                var expected = edges
                    .Where(e => e.First.Node == node && e.First.In == inbound)
                    .Select(e => RowText(1, e.First.Kind, node, e.Net, e.First.Order, e.First.Order is null ? e.First.Document : null, e.First.Party))
                    .Order(StringComparer.Ordinal)
                    .ToArray();
                var all = Trace(history.Kernel, node.Item, node.Lot, node.Serial, direction, maxDepth: 1, includeReversed: true);
                Assert.Equal(expected, all.Select(r => r.ProductionOrderNo is null ? Describe(r) : ProductionText(r)).Order(StringComparer.Ordinal).ToArray());
                var live = Trace(history.Kernel, node.Item, node.Lot, node.Serial, direction, maxDepth: 1);
                Assert.Equal(expected.Where(e => !e.EndsWith(" reversed", StringComparison.Ordinal)), live.Select(r => r.ProductionOrderNo is null ? Describe(r) : ProductionText(r)).Order(StringComparer.Ordinal));

                // First and last date, for edges that were never reversed (a reversal's date is the implementation's choice).
                foreach (var row in live)
                {
                    var edge = edges.Single(e => e.First.Node == node && e.First.In == inbound && e.First.Kind == row.Kind && (e.First.Order ?? e.First.Document) == (row.ProductionOrderNo ?? row.DocumentNo));
                    if (history.Contributions.Where(c => c.Key == edge.First.Key).All(c => c.Quantity > 0m))
                    {
                        Assert.Equal((edge.FirstDate, edge.LastDate), (row.FirstDate, row.LastDate));
                    }
                }
            }
        }
    }

    /// <summary>A production row's text without the document (the spec leaves a production row's document to the implementation).</summary>
    private static string ProductionText(LotTraceRow row) => Describe(row with { DocumentNo = null });

    /// <summary>Order-level genealogy and symmetry: (A, order, B, qA, qB) forward from A equals backward from B, and the model.</summary>
    private static void Symmetric(History history)
    {
        var edges = Edges(history).Where(e => e.First.Order is not null && e.Net != 0m).ToArray();
        var expected = (
            from c in edges.Where(e => !e.First.In)
            from o in edges.Where(e => e.First.In && e.First.Order == c.First.Order)
            select $"{c.First.Node}|{c.First.Order}|{o.First.Node}|{Quantity(c.Net)}|{Quantity(o.Net)}").ToHashSet(StringComparer.Ordinal);

        var forward = new HashSet<string>(StringComparer.Ordinal);
        var backward = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in history.Nodes)
        {
            var f = Trace(history.Kernel, node.Item, node.Lot, node.Serial, Forward, maxDepth: 2);
            foreach (var parent in f.Where(r => r.Depth == 1 && r.Kind == TraceEdgeKind.Consumption))
            {
                foreach (var child in Children(f, parent))
                {
                    forward.Add($"{node}|{parent.ProductionOrderNo}|{NodeOf(child)}|{Quantity(parent.Quantity)}|{Quantity(child.Quantity)}");
                }
            }

            var b = Trace(history.Kernel, node.Item, node.Lot, node.Serial, Backward, maxDepth: 2);
            foreach (var parent in b.Where(r => r.Depth == 1 && r.Kind == TraceEdgeKind.Output))
            {
                foreach (var child in Children(b, parent))
                {
                    backward.Add($"{NodeOf(child)}|{parent.ProductionOrderNo}|{node}|{Quantity(child.Quantity)}|{Quantity(parent.Quantity)}");
                }
            }
        }

        // Forward from every tracked consumed lot sees each pair with a tracked input; backward from every tracked output
        // lot each pair with a tracked output. Both halves equal the model's pairs restricted to their side.
        Assert.Equal(expected.Where(e => !e.Split('|')[0].EndsWith("(untracked)", StringComparison.Ordinal)).Order(StringComparer.Ordinal), forward.Order(StringComparer.Ordinal));
        Assert.Equal(expected.Where(e => !e.Split('|')[2].EndsWith("(untracked)", StringComparison.Ordinal)).Order(StringComparer.Ordinal), backward.Order(StringComparer.Ordinal));
        var both = expected.Where(e => !e.Contains("(untracked)", StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
        Assert.Subset(forward, both);
        Assert.Subset(backward, both);
    }

    private static Node NodeOf(LotTraceRow row) => new(row.ItemNo, row.Lot, row.Serial);

    /// <summary>The walk's shape, stable pages and replay.</summary>
    private static void PagedWalksAndReplay(History history)
    {
        var replayed = history.Kernel.Replay();
        foreach (var node in history.Nodes)
        {
            foreach (var direction in new[] { Forward, Backward })
            {
                var whole = Trace(history.Kernel, node.Item, node.Lot, node.Serial, direction, includeReversed: true);
                AssertWalk(whole, direction);
                foreach (var limit in new[] { 1, 2, 3 })
                {
                    Assert.Equal(Outline(whole), Outline(Trace(history.Kernel, node.Item, node.Lot, node.Serial, direction, includeReversed: true, limit: limit)));
                }

                Assert.Equal(Outline(whole), Outline(Trace(replayed, node.Item, node.Lot, node.Serial, direction, includeReversed: true)));
            }
        }

        ReplayAssert.RebuildsIdenticalState(history.Kernel);
    }

    // --- the histories ---------------------------------------------------------------------------------------------------------

    private static Gen<(int, int)[]> Steps => Gen.Select(Gen.Int[0, Kinds - 1], Gen.Int[0, 7]).Array[6, 24];

    /// <summary>A history that commits every kind (scripted first, so coverage does not depend on the seed).</summary>
    private static readonly (int, int)[] Scripted =
    [
        ((int)Kind.StockReceipt, 0), ((int)Kind.PurchaseReceipt, 1), ((int)Kind.ConsumeIntoTable, 0), ((int)Kind.ConsumeIntoKit, 1),
        ((int)Kind.OutputTable, 0), ((int)Kind.OutputTable, 1), ((int)Kind.OutputKit, 0), ((int)Kind.Ship, 0), ((int)Kind.Issue, 2),
        ((int)Kind.CountSurplus, 0), ((int)Kind.CountShortage, 1), ((int)Kind.Transfer, 0), ((int)Kind.SalesReturn, 0), ((int)Kind.PurchaseReturn, 0),
        ((int)Kind.ReceiveSerial, 0), ((int)Kind.ConsumeSerial, 0), ((int)Kind.OutputSerial, 0), ((int)Kind.Reverse, 2), ((int)Kind.Reverse, 0),
        ((int)Kind.Reverse, 5),
    ];

    private static History RunHistory((int, int)[] steps, int[] committed)
    {
        var history = new History(committed);
        foreach (var step in steps)
        {
            history.Apply(step);
        }

        return history;
    }

    [Fact]
    public void Property_every_lot_movement_yields_exactly_its_edges_and_reversals_hide_them()
    {
        var committed = new int[Kinds];
        var scripted = RunHistory(Scripted, committed);
        for (var kind = 0; kind < Kinds; kind++)
        {
            Assert.True(committed[kind] > 0, $"The scripted history must commit kind {(Kind)kind}: {string.Join(",", committed)}");
        }

        ExactlyItsEdges(scripted);
        Steps.Sample(
            steps => ExactlyItsEdges(RunHistory(steps, committed)),
            iter: Iterations,
            threads: 1,
            print: steps => string.Join(" ", steps.Select(s => $"{(Kind)s.Item1}:{s.Item2}")));
    }

    [Fact]
    public void Property_forward_and_backward_traces_are_inverses_and_genealogy_is_order_level()
    {
        var committed = new int[Kinds];
        Symmetric(RunHistory(Scripted, committed));
        Steps.Sample(
            steps => Symmetric(RunHistory(steps, committed)),
            iter: Iterations,
            threads: 1,
            print: steps => string.Join(" ", steps.Select(s => $"{(Kind)s.Item1}:{s.Item2}")));
    }

    [Fact]
    public void Property_paging_is_stable_and_complete_and_replay_rebuilds_identical_traces()
    {
        var committed = new int[Kinds];
        PagedWalksAndReplay(RunHistory(Scripted, committed));
        Steps.Sample(
            steps => PagedWalksAndReplay(RunHistory(steps, committed)),
            iter: Iterations,
            threads: 1,
            print: steps => string.Join(" ", steps.Select(s => $"{(Kind)s.Item1}:{s.Item2}")));
    }
}
