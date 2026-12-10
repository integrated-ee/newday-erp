using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using NewDay.Modules.Sales;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.M4Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// The M5 givens of docs/specs/manufacturing.md section 15 on top of the M2, M3 and M4 kits: G-TRACE and the reads of
/// <c>lot.trace</c>. Document numbers are read from the results (the spec's "MO-6", "SH-11" are whatever numbers they
/// drew), never assumed.
/// <para>
/// G-TRACE: G-STOCK, G-MO1, G-SUB with MF140 (GR-6 8 Nov, 5 units of op 10) and MF141's output (TP 5 lot TP-1 on 8 Nov),
/// then SH-11 9 Nov T 4 lot T-1 to C1 from PLANT and SH-12 10 Nov TP 2 lot TP-1 to C2 (each shipment invoiced the same day,
/// erratum E33). MF141's November settlement is left out: it posts variances and moves no lot.
/// </para>
/// </summary>
public static class M5Data
{
    public const string Forward = "forward";
    public const string Backward = "backward";

    /// <summary>The default and the largest <c>maxDepth</c> (decision 33).</summary>
    public const int DefaultMaxDepth = 10;

    public const int MaxMaxDepth = 20;

    /// <summary>The spec's paging bound (MF155, "Paging is O(page)"): 4 × (n + 1) + 20 + 2 × maxDepth states per page.</summary>
    public static int TraceBound(int limit, int maxDepth) => (4 * (limit + 1)) + 20 + (2 * maxDepth);

    // --- G-TRACE ------------------------------------------------------------------------------------------------------------

    /// <summary>G-TRACE's documents.</summary>
    public sealed record GTraceDocs(string Mo1, string Mo6, string Po6, string Gr6, string Output6, Sale Sh11, Sale Sh12);

    /// <summary>G-TRACE in memory (the workers run after every step), optionally with every posting simulated first.</summary>
    public static (ManufacturingHarness H, GTraceDocs Docs) GTraceHarness(bool simulate = false)
    {
        var h = NewHarness(CreateC2());
        return (h, GTrace(h, simulate));
    }

    /// <summary>G-TRACE on a harness that has G-STOCK and C2.</summary>
    public static GTraceDocs GTrace(ManufacturingHarness h, bool simulate = false) =>
        GTraceAsync(c => Task.FromResult(simulate ? h.RunSimulated(c) : h.Run(c))).GetAwaiter().GetResult();

    /// <summary>
    /// G-TRACE's steps after G-STOCK and C2, against an executor that must commit each command (so the in-memory scenarios
    /// and the PostgreSQL MF159 and paging tests run the same steps): G-MO1; G-SUB (MO-6 TP 5 released 6 Nov, T 5 lot T-1
    /// PLANT → SUB-V3, consumed from SUB-V3, PO-6 from V3 issued); MF140's GR-6 8 Nov; MF141's output TP 5 lot TP-1 8 Nov;
    /// SH-11 9 Nov T 4 lot T-1 to C1; SH-12 10 Nov TP 2 lot TP-1 to C2.
    /// </summary>
    public static async Task<GTraceDocs> GTraceAsync(Func<Command, Task<ExecutionResult>> run)
    {
        var mo1 = OrderNo(await run(CreateOrder(T, 10m, Nov(2))));
        await run(Release(mo1, Nov(2)));
        await run(Consume(mo1, Nov(3), Comp(1, 42m), Comp(2, 160m), Comp(3, 5m, lot: "L-R1")));
        await run(Time(mo1, Nov(4), Op(10, 3.5m), Op(20, 5.5m)));
        await run(Output(mo1, Nov(5), 10m, lot: "T-1"));

        var mo6 = OrderNo(await run(CreateOrder(Tp, 5m, Nov(6))));
        await run(Release(mo6, Nov(6)));
        await run(new PostStockTransfer(Id(), Nov(6), Plant, SubV3, [new StockTransferLine(T, 5m, Lot: "T-1")]));
        await run(Consume(mo6, Nov(6), new ProductionConsumptionLine(5m, ComponentLineNo: 1, LocationCode: SubV3, Lot: "T-1")));

        // Erratum E67: the consumption from SUB-V3 used up the line, but main keeps the line's PLANT reservation of 5, so
        // SH-11 (T 4 from PLANT) would be refused stock.reserved. Released here so the trace scenarios test the trace;
        // ReservationReadingTests pins the reading that the consumption itself releases it.
        await run(new ReleaseProductionReservation(Id(), mo6, 1));
        var po6 = PoNo(await run(SubcontractPo(V3, Nov(6), M4PendingMembers.SubcontractLine(mo6, 10, 5m, 12.50m))));
        await run(IssuePo(po6));

        var gr6 = GrNo(await run(Gr6(po6, Nov(8), 5m)));
        var output6 = PostingNo(await run(Output(mo6, Nov(8), 5m, lot: "TP-1")));
        var sh11 = await ShipLotAsync(run, C1, T, 4m, "T-1", Nov(9));
        var sh12 = await ShipLotAsync(run, C2, Tp, 2m, "TP-1", Nov(10));
        return new GTraceDocs(mo1, mo6, po6, gr6, output6, sh11, sh12);
    }

    /// <summary>A sale (sales order, release, shipment and its invoice the same day), each command through <paramref name="run"/>.</summary>
    public static Sale ShipLotWith(Func<Command, ExecutionResult> run, Guid customer, string item, decimal quantity, string? lot, DateOnly date, string location = Plant) =>
        ShipLotAsync(c => Task.FromResult(run(c)), customer, item, quantity, lot, date, location).GetAwaiter().GetResult();

    /// <summary>A released sales order of one line to <paramref name="customer"/>, for shipments the test posts itself.</summary>
    public static string SalesOrder(InMemoryKernel kernel, Guid customer, string item, decimal quantity, DateOnly date, string location = Plant)
    {
        var so = No(Run(kernel, new CreateSalesOrder(Id(), customer, date, location, [new SalesOrderLineInput(item, quantity, 100.00m)])), "SO");
        Run(kernel, new ReleaseSalesOrder(Id(), so));
        return so;
    }

    /// <summary>A shipment of one lot (or serials) on line 1 of <paramref name="salesOrder"/>.</summary>
    public static PostSalesShipment Shipment(string salesOrder, DateOnly date, decimal quantity, string? lot = null, IReadOnlyList<string>? serials = null) =>
        new(Id(), salesOrder, date, [new SalesShipmentLineInput(1, quantity, Lot: lot, Serials: serials)]);

    // --- reading lot.trace ----------------------------------------------------------------------------------------------------

    /// <summary>The <c>lot.trace</c> query of the kernel's catalog; fails until it is registered.</summary>
    public static QueryDefinition TraceQuery(InMemoryKernel kernel) =>
        kernel.Catalog.Queries.SingleOrDefault(q => q.Name == InventoryTraceReadNames.Trace)
            ?? throw new InvalidOperationException("No query lot.trace (I-M6): Inventory must register it.");

    /// <summary>The filters of a trace request.</summary>
    public static Dictionary<string, string> TraceFilters(string item, string? lot, string? serial, string direction, int? maxDepth, bool includeReversed)
    {
        var filters = new Dictionary<string, string>(StringComparer.Ordinal) { ["itemNo"] = item, ["direction"] = direction };
        if (lot is not null)
        {
            filters["lot"] = lot;
        }

        if (serial is not null)
        {
            filters["serial"] = serial;
        }

        if (maxDepth is { } depth)
        {
            filters["maxDepth"] = depth.ToString(CultureInfo.InvariantCulture);
        }

        if (includeReversed)
        {
            filters["includeReversed"] = "true";
        }

        return filters;
    }

    /// <summary>
    /// Every row of a trace, page by page through the cursor, each page read through a counting store and held to the
    /// spec's bound (4 × (n + 1) + 20 + 2 × maxDepth states). A full page must carry a cursor, a short page none.
    /// </summary>
    public static async Task<List<LotTraceRow>> TraceAsync(
        InMemoryKernel kernel,
        string item,
        string? lot = null,
        string? serial = null,
        string direction = Forward,
        int? maxDepth = null,
        bool includeReversed = false,
        int limit = QueryDefinition.MaxLimit)
    {
        var definition = TraceQuery(kernel);
        var filters = TraceFilters(item, lot, serial, direction, maxDepth, includeReversed);
        var bound = TraceBound(limit, maxDepth ?? DefaultMaxDepth);
        var store = new CountingStateStore(kernel);
        var rows = new List<LotTraceRow>();
        string? after = null;
        for (var guard = 0; guard < 100_000; guard++)
        {
            store.Reset();
            var page = await definition.Read(PagedReadProbe.Scope(kernel, store), new QueryRequest(filters, after, limit), Ct);
            Assert.True(store.StatesRead <= bound, $"lot.trace {item} {lot ?? serial} {direction}: a page of {limit} read {store.StatesRead} states (gets {store.GetCalls}, index rows {store.IndexRows}, category rows {store.CategoryRows}); at most {bound}.");
            Assert.True(page.Rows.Count <= limit, $"A page of limit {limit} had {page.Rows.Count} rows.");
            Assert.True(page.Next is null || page.Rows.Count == limit, $"A page with a cursor must be full: {page.Rows.Count} of {limit}.");
            rows.AddRange(page.Rows.Cast<LotTraceRow>());
            if (page.Next is null)
            {
                return rows;
            }

            after = page.Next;
        }

        throw new InvalidOperationException("lot.trace did not end.");
    }

    /// <summary>Synchronous <see cref="TraceAsync"/>, for property tests.</summary>
    public static List<LotTraceRow> Trace(InMemoryKernel kernel, string item, string? lot = null, string? serial = null, string direction = Forward, int? maxDepth = null, bool includeReversed = false, int limit = QueryDefinition.MaxLimit) =>
        TraceAsync(kernel, item, lot, serial, direction, maxDepth, includeReversed, limit).GetAwaiter().GetResult();

    /// <summary>A trace that must be refused: the query's typed error.</summary>
    public static async Task<TypedError> TraceRefusedAsync(InMemoryKernel kernel, Dictionary<string, string> filters)
    {
        var definition = TraceQuery(kernel);
        var refused = await Assert.ThrowsAsync<QueryRefusedException>(() => definition.Read(PagedReadProbe.Scope(kernel, kernel), new QueryRequest(filters, null, 50), Ct));
        return refused.Error;
    }

    // --- the shape of a walk -------------------------------------------------------------------------------------------------

    /// <summary>
    /// The structure every trace has (decision 33, "the walk is depth first"): unique ids; depth-1 rows have no parent; every
    /// other row's parent comes before it and is one level up; the rows are in pre-order, so a parent's subtree is
    /// contiguous; nothing is deeper than <paramref name="maxDepth"/>; a leaf kind, an untracked, cycle or repeat row has no
    /// children; and no row has quantity 0 unless it is a reversed row.
    /// </summary>
    public static void AssertWalk(IReadOnlyList<LotTraceRow> rows, string direction, int maxDepth = DefaultMaxDepth)
    {
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        var open = new Stack<string>();
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            Assert.True(index.TryAdd(row.Id, i), $"Row id {row.Id} is listed twice.");
            Assert.InRange(row.Depth, 1, maxDepth);
            while (open.Count >= row.Depth)
            {
                open.Pop();
            }

            if (row.Depth == 1)
            {
                Assert.Null(row.ParentId);
            }
            else
            {
                Assert.True(open.Count == row.Depth - 1 && open.Peek() == row.ParentId, $"Row {i} ({Describe(row)}) at depth {row.Depth} must follow its parent's subtree: parent {row.ParentId}, open path [{string.Join(",", open.Reverse())}].");
                var parent = rows[index[row.ParentId!]];
                Assert.False(parent.Untracked || parent.Cycle || parent.Repeat, $"{Describe(parent)} is not expanded, yet {Describe(row)} hangs under it.");
                Assert.True(Expands(parent), $"{Describe(parent)} is a leaf {direction}, yet {Describe(row)} hangs under it.");
                Assert.True(ChildKinds(parent, direction).Contains(row.Kind), $"{Describe(row)} cannot hang under {Describe(parent)} {direction}.");
            }

            Assert.True(row.Quantity != 0m || row.Reversed, $"{Describe(row)} has quantity 0 without being reversed.");
            Assert.True(!row.Reversed || row.Quantity == 0m, $"{Describe(row)} is marked reversed with quantity {row.Quantity}.");
            Assert.True(row.Untracked == (row.Lot is null && row.Serial is null), $"{Describe(row)}: a row without a lot or serial is exactly an untracked row.");
            Assert.True(!row.Untracked || row.Kind is TraceEdgeKind.Consumption or TraceEdgeKind.Output, $"{Describe(row)}: only an order's components and outputs are untracked edges.");
            Assert.True(row.ProductionOrderNo is not null == row.Kind is TraceEdgeKind.Consumption or TraceEdgeKind.Output, $"{Describe(row)}: production rows name their order, and only they.");
            Assert.True(row.FirstDate <= row.LastDate, $"{Describe(row)}: first date after last.");
            open.Push(row.Id);
        }
    }

    /// <summary>Which kinds expand in a direction: forward a consumption (to the order's outputs) and an output (to its node's out edges); backward the mirror.</summary>
    public static bool Expands(LotTraceRow row) =>
        row.Kind is TraceEdgeKind.Consumption or TraceEdgeKind.Output;

    private static readonly TraceEdgeKind[] OutKinds = [TraceEdgeKind.Shipment, TraceEdgeKind.PurchaseReturn, TraceEdgeKind.Issue, TraceEdgeKind.CountShortage, TraceEdgeKind.Consumption];

    private static readonly TraceEdgeKind[] InKinds = [TraceEdgeKind.PurchaseReceipt, TraceEdgeKind.StockReceipt, TraceEdgeKind.OpeningReceipt, TraceEdgeKind.CountSurplus, TraceEdgeKind.SalesReturn, TraceEdgeKind.Output];

    /// <summary>The kinds a row's children may have.</summary>
    public static TraceEdgeKind[] ChildKinds(LotTraceRow parent, string direction) => (direction, parent.Kind) switch
    {
        (Forward, TraceEdgeKind.Consumption) => [TraceEdgeKind.Output],
        (Forward, TraceEdgeKind.Output) => OutKinds,
        (Backward, TraceEdgeKind.Output) => [TraceEdgeKind.Consumption],
        (Backward, TraceEdgeKind.Consumption) => InKinds,
        _ => [],
    };

    /// <summary>The kinds of a node's own edges in a direction (the depth-1 rows).</summary>
    public static TraceEdgeKind[] NodeKinds(string direction) => direction == Forward ? OutKinds : InKinds;

    /// <summary>The children of a row.</summary>
    public static LotTraceRow[] Children(IReadOnlyList<LotTraceRow> rows, LotTraceRow parent) => [.. rows.Where(r => r.ParentId == parent.Id)];

    /// <summary>The node of a row as text: <c>ITEM lot</c>, <c>ITEM #serial</c> or <c>ITEM (untracked)</c>.</summary>
    public static string Node(LotTraceRow row) =>
        row.Lot is not null ? $"{row.ItemNo} {row.Lot}" : row.Serial is not null ? $"{row.ItemNo} #{row.Serial}" : $"{row.ItemNo} (untracked)";

    /// <summary>A row as one comparable line: depth, kind, node, quantity, order or document, party name and the marks.</summary>
    public static string Describe(LotTraceRow row) => string.Create(
        CultureInfo.InvariantCulture,
        $"{row.Depth} {row.Kind} {Node(row)} {row.Quantity:0.######} {(row.ProductionOrderNo is not null ? "order " + row.ProductionOrderNo : "doc " + row.DocumentNo)}{(row.PartyName is null ? "" : " " + row.PartyName)}{(row.Untracked ? " untracked" : "")}{(row.Cycle ? " cycle" : "")}{(row.Repeat ? " repeat" : "")}{(row.Reversed ? " reversed" : "")}");

    /// <summary>The rows as an indented outline (pre-order, children under their parent), for exact comparisons.</summary>
    public static string Outline(IReadOnlyList<LotTraceRow> rows) =>
        string.Join("\n", rows.Select(r => new string(' ', 2 * (r.Depth - 1)) + Describe(r)));

    /// <summary>
    /// The rows as a canonical tree, independent of the order of siblings (the spec does not fix it): each row with its
    /// children sorted by their own canonical text. Two traces with equal trees list the same edges under the same parents.
    /// </summary>
    public static string Tree(IReadOnlyList<LotTraceRow> rows)
    {
        string Of(LotTraceRow row) =>
            Describe(row) + "{" + string.Join(";", Children(rows, row).Select(Of).Order(StringComparer.Ordinal)) + "}";

        return string.Join(";", rows.Where(r => r.Depth == 1).Select(Of).Order(StringComparer.Ordinal));
    }

    /// <summary>A tree written by hand for <see cref="Tree"/>: a row text and its children.</summary>
    public sealed record T5(string Row, params T5[] Children)
    {
        public string Canonical(int depth = 1) =>
            depth.ToString(CultureInfo.InvariantCulture) + " " + Row + "{" + string.Join(";", Children.Select(c => c.Canonical(depth + 1)).Order(StringComparer.Ordinal)) + "}";
    }

    /// <summary>The canonical text of a forest written by hand.</summary>
    public static string Expected(params T5[] roots) => string.Join(";", roots.Select(r => r.Canonical()).Order(StringComparer.Ordinal));

    /// <summary>A row's party as (kind, id), as the journal line's <c>PartyRef</c> has it.</summary>
    public static (string? Kind, string? Id) PartyOf(LotTraceRow row) => (row.PartyKind, row.PartyId);

    public static (string? Kind, string? Id) PartyOf(PartyRef party) => (party.Kind, party.Id);
}
