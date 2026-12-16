using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using NewDay.Modules.Sales;
using static NewDay.Modules.Manufacturing.Tests.CycData;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// The kit of the #788 amendment (docs/specs/manufacturing.md, "Amendment: cost-cycle pages and the cycle close blocker
/// within the plan footprint", decisions 98–101, MF331–MF341): harnesses whose Manufacturing module carries the cycle
/// settlement's test options (<see cref="CycleSettlementOptions"/>, set at registration), MF264's history in the shapes
/// the scenarios vary, the valued lines in the rounding order, and a run's footprint as period-close decision 17 counts
/// it (the streams a step reads, appends to and saves, plus the period calendar when it posts).
/// </summary>
public static class PageKit
{
    /// <summary>The budget the scenarios' exact boundaries use: max(2,000 − 60, 500) (B = 60).</summary>
    public const int SpecBudget = 1_940;

    /// <summary>A page budget no history of these tests reaches: one page.</summary>
    public const int Unbounded = 1_000_000;

    /// <summary>A plan footprint limit no history of these tests reaches (the one-page reference settlements).</summary>
    public const int NoFootprintLimit = 1_000_000;

    /// <summary>The modules of <see cref="TestModules"/> with the Manufacturing module built with <paramref name="options"/>.</summary>
    public static IModule[] ModulesWith(CycleSettlementOptions options) =>
        [.. TestModules().Select(m => m is ManufacturingModule ? new ManufacturingModule(new ProductionReadOptions(), options) : m)];

    /// <summary>
    /// A harness on the M1 givens and section 13c's givens whose Manufacturing module has the page budget
    /// <paramref name="budget"/> (null: the product's budget) and, for MF339, the build that reads every line's value.
    /// </summary>
    public static ManufacturingHarness PagedHarness(
        int? budget,
        CycGivens? givens = null,
        bool readAll = false,
        int maxPlanFootprint = CommandPlan.DefaultMaxPlanFootprint,
        params Command[] more)
    {
        var options = new CycleSettlementOptions { PageBudget = budget, ReadAllLineValues = readAll };
        var kernel = new InMemoryKernel(ModuleCatalog.Build(ModulesWith(options)), new FixedClock(ClockNow)) { MaxPlanFootprint = maxPlanFootprint };
        foreach (var command in Givens())
        {
            Run(kernel, command);
        }

        var h = new ManufacturingHarness(kernel, Company);
        foreach (var command in Givens13c(givens).Concat(more))
        {
            h.Run(command);
        }

        return h;
    }

    // --- MF264's history ------------------------------------------------------------------------------------------------------

    /// <summary>The shape of MF264's history a scenario uses.</summary>
    /// <param name="Receipt">GR-50's litres of S-1 (2,600; MF337 3,100; MF333 10,100).</param>
    /// <param name="IssueDocuments">The 10 Dec issue documents (5; MF333 20; MF341 2,500).</param>
    /// <param name="LinesPerDocument">Lines of 1 l each (500; MF341 1).</param>
    /// <param name="ShipmentDocuments">MF332: shipments of 500 lines × 1 l of S-1 to C1 on 10 Dec instead of the issues.</param>
    /// <param name="HoldCosting">MF340 (c): the costing worker is held until every 10 Dec document exists.</param>
    public sealed record Mf264Shape(decimal Receipt = 2_600m, int IssueDocuments = 5, int LinesPerDocument = 500, int ShipmentDocuments = 0, bool HoldCosting = false);

    /// <summary>The documents of MF264's history.</summary>
    public sealed class Mf264Docs
    {
        public string Gr50 { get; set; } = "";

        public string Mo50 { get; set; } = "";

        public string Mo51 { get; set; } = "";

        public string Mo52 { get; set; } = "";

        public List<string> Shipments { get; } = [];

        /// <summary>The adjustment account (the issues' offset) before the 10 Dec documents (E76's base).</summary>
        public decimal AdjustmentBefore { get; set; }
    }

    /// <summary>
    /// MF264's history (section 13c's givens with COAT tolerance 50 %, as CycleLateCostTests): GR-50 SOLVENT lot S-1 × 2.00
    /// on 1 Dec, MO-50, MO-51 and MO-52 as G-CYC, November closed, then the 10 Dec documents of <paramref name="shape"/>.
    /// </summary>
    public static Mf264Docs Mf264History(ManufacturingHarness h, Mf264Shape? shape = null)
    {
        var s = shape ?? new Mf264Shape();
        var docs = new Mf264Docs();
        var po = No(h.Run(Po(V1, Dec(1), Plant, PoLine(Solvent, s.Receipt, 2.00m))), "PO");
        h.Run(IssuePo(po));
        docs.Gr50 = No(h.Run(Receive(po, Dec(1), RcLine(1, s.Receipt, "S-1"))), "GR");
        docs.Mo50 = OrderNo(h.Run(CoOrder(Coating, 10m, Dec(1))));
        h.Run(Release(docs.Mo50, Dec(1)));
        h.Run(Consume(docs.Mo50, Dec(2), Comp(1, 100m, lot: "S-1")));
        h.Run(Time(docs.Mo50, Dec(2), Op(10, 5m)));
        h.Run(OutputLines(docs.Mo50, Dec(3), OutLine(1, 10m), OutLine(2, 80m, "SP-1")));
        docs.Mo51 = OrderNo(h.Run(CreateOrder(Solvent, 80m, Dec(3))));
        h.Run(Release(docs.Mo51, Dec(3)));
        h.Run(Consume(docs.Mo51, Dec(4), Comp(1, 80m, lot: "SP-1")));
        h.Run(Time(docs.Mo51, Dec(4), Op(10, 1m)));
        h.Run(Output(docs.Mo51, Dec(5), 80m, lot: "S-2"));
        docs.Mo52 = OrderNo(h.Run(CoOrder(Coating, 8m, Dec(5))));
        h.Run(Release(docs.Mo52, Dec(5)));
        h.Run(Consume(docs.Mo52, Dec(6), Comp(1, 80m, lot: "S-2")));
        h.Run(Time(docs.Mo52, Dec(6), Op(10, 4m)));
        h.Run(OutputLines(docs.Mo52, Dec(7), OutLine(1, 8m), OutLine(2, 64m, "SP-2")));
        docs.AdjustmentBefore = Balance(h.Kernel, Adjustment);

        // November is closed before the 10 Dec documents: its close does not depend on them, and closing it after them
        // would measure the November close's look-back instead of the scenario's runs.
        h.Run(new ClosePeriod(Id(), Nov(1)));
        if (s.HoldCosting)
        {
            h.StopCosting();
        }

        for (var document = 0; document < s.IssueDocuments && s.ShipmentDocuments == 0; document++)
        {
            h.Run(StockOut(Dec(10), Plant, [.. Enumerable.Range(0, s.LinesPerDocument).Select(_ => ILine(Solvent, 1m, "S-1"))]));
        }

        for (var document = 0; document < s.ShipmentDocuments; document++)
        {
            docs.Shipments.Add(Ship(h, Solvent, s.LinesPerDocument, Dec(10), "S-1"));
        }

        if (s.HoldCosting)
        {
            h.StartCosting();
        }

        return docs;
    }

    /// <summary>A shipment of <paramref name="lines"/> lines × 1 of <paramref name="item"/> to C1, invoiced the same day (COGS on the invoice).</summary>
    public static string Ship(ManufacturingHarness h, string item, int lines, DateOnly date, string? lot)
    {
        var so = No(h.Run(new CreateSalesOrder(Id(), C1, date, Plant, [.. Enumerable.Range(0, lines).Select(_ => new SalesOrderLineInput(item, 1m, 100.00m))])), "SO");
        h.Run(new ReleaseSalesOrder(Id(), so));
        var shipment = No(h.Run(new PostSalesShipment(Id(), so, date, [.. Enumerable.Range(1, lines).Select(i => new SalesShipmentLineInput(i, 1m, Lot: lot))])), "SH");
        var group = h.Kernel.State<ItemState>(InventoryStreams.Item(Company, item))!.ProductGroup;
        h.Run(new PostSalesInvoice(Id(), C1, date, [.. Enumerable.Range(1, lines).Select(i => new SalesLine("Sale", 1m, 100.00m, group, null, null, ShipmentNo: shipment, ShipmentLineNo: i))]));
        return shipment;
    }

    // --- lines ------------------------------------------------------------------------------------------------------------------

    /// <summary>A member stream line: the key of its <c>inventory.cost-movement</c> and <c>inventory.cost-cycle-line</c> rows.</summary>
    public readonly record struct LineKey(string Item, string Location, long Version, int Line)
    {
        public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Item}/{Location}:{Version}:{Line}");
    }

    /// <summary>A stock ledger line with its row's date, kind and document.</summary>
    public sealed record StreamLine(LineKey Key, DateOnly Date, StockMovementKind Kind, StockMovementLine Line, string DocumentNo);

    /// <summary>Every line of a stock stream, by version and line.</summary>
    public static List<StreamLine> LinesOf(InMemoryKernel kernel, string item, string location)
    {
        var lines = new List<StreamLine>();
        for (long version = 1; Movement(kernel, item, location, version) is { } row; version++)
        {
            for (var i = 0; i < row.Lines.Count; i++)
            {
                lines.Add(new StreamLine(new LineKey(item, location, version, i + 1), row.PostingDate, row.Kind, row.Lines[i], row.DocumentNo));
            }
        }

        return lines;
    }

    /// <summary>The rounding order of one stream's lines: (date, version, line).</summary>
    public static IEnumerable<StreamLine> InRoundingOrder(IEnumerable<StreamLine> lines) =>
        lines.OrderBy(l => l.Date).ThenBy(l => l.Key.Version).ThenBy(l => l.Key.Line);

    /// <summary>
    /// MF264's valued lines in the rounding order (SOLVENT/PLANT's December lines but GR-50, then SPENT/PLANT's), and GR-50,
    /// the only external line.
    /// </summary>
    public static (List<StreamLine> Valued, StreamLine Gr50) Mf264Lines(InMemoryKernel kernel)
    {
        static bool December(StreamLine l) => l.Date.Year == 2026 && l.Date.Month == 12;
        var solvent = InRoundingOrder(LinesOf(kernel, Solvent, Plant).Where(December)).ToList();
        var gr50 = Assert.Single(solvent, l => l.Kind == StockMovementKind.PurchaseReceipt);
        var spent = InRoundingOrder(LinesOf(kernel, Spent, Plant).Where(December));
        return ([.. solvent.Where(l => l != gr50), .. spent], gr50);
    }

    /// <summary>
    /// The names a page touches for its lines, counted as C2 does: 2 per line (its two rows), 1 more per sale (its COGS
    /// adjustment record), and 1 per distinct production order its lines name (the order's notice row; the base holds
    /// every cycle order's inbox).
    /// </summary>
    public static int PageNames(IEnumerable<StreamLine> lines)
    {
        var list = lines.ToList();
        return list.Sum(l => 2 + (l.Kind == StockMovementKind.Shipment ? 1 : 0))
            + list.Select(l => l.Line.CostObject).OfType<CostObjectRef>().Distinct().Count();
    }

    // --- footprints -------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The distinct names a result's steps touched as period-close decision 17 counts them (#318's tests): the streams read,
    /// appended to and saved, plus the company's period calendar when a step posted.
    /// </summary>
    public static HashSet<StreamId> Names(ExecutionResult result)
    {
        var names = new HashSet<StreamId>();
        foreach (var step in result.Steps)
        {
            names.UnionWith(step.Reads.Select(r => r.Stream));
            names.UnionWith(step.Events.Select(e => e.Stream));
            names.UnionWith(step.Records.Select(r => r.Record));
            if (step.JournalEntries.Count > 0)
            {
                names.Add(Periods.Calendar(Company));
            }
        }

        return names;
    }

    /// <summary>The same count for a committed command, from the kernel's audit, log and record versions.</summary>
    public static HashSet<StreamId> AuditNames(InMemoryKernel kernel, Guid commandId)
    {
        var names = new HashSet<StreamId>();
        foreach (var audit in kernel.Audit.Where(a => a.CommandId == commandId))
        {
            names.UnionWith(audit.Reads.Select(r => r.Stream));
        }

        names.UnionWith(kernel.Log.Where(e => e.CommandId == commandId).Select(e => e.Stream));
        names.UnionWith(kernel.RecordVersions.Where(v => v.CommandId == commandId).Select(v => v.Record));
        if (kernel.Journal.Any(e => e.CommandId == commandId))
        {
            names.Add(Periods.Calendar(Company));
        }

        return names;
    }

    /// <summary>The names of the Inventory and Manufacturing rows (not the kernel's, the ledger's or the series').</summary>
    public static int ModuleNames(IEnumerable<StreamId> names) =>
        names.Count(n => n.Category.StartsWith("inventory.", StringComparison.Ordinal) || n.Category.StartsWith("manufacturing.", StringComparison.Ordinal));

    /// <summary>A sorted text form of names, for equality.</summary>
    public static string[] Sorted(IEnumerable<StreamId> names) => [.. names.Select(n => n.ToString()).Order(StringComparer.Ordinal)];

    /// <summary>The names per category, for comparing two footprints.</summary>
    public static SortedDictionary<string, int> PerCategory(IEnumerable<StreamId> names) =>
        new(names.GroupBy(n => n.Category, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal), StringComparer.Ordinal);

    private static LineKey KeyOf(StreamId stream)
    {
        var parts = stream.Key.Split(':');
        return new LineKey(parts[1], parts[2], long.Parse(parts[3], CultureInfo.InvariantCulture), int.Parse(parts[4], CultureInfo.InvariantCulture));
    }

    private static bool IsLineRow(StreamId stream) =>
        stream.Category is InventoryStreams.CostMovementCategory or CycleSettlementStreams.LineCategory;

    /// <summary>The lines whose <c>inventory.cost-movement</c> or <c>inventory.cost-cycle-line</c> row a result read.</summary>
    public static string[] LineRowReads(ExecutionResult result) =>
        [.. result.Steps.SelectMany(s => s.Reads).Select(r => r.Stream).Where(IsLineRow).Select(KeyOf).Distinct().Select(k => k.ToString()).Order(StringComparer.Ordinal)];

    /// <summary>The lines whose <c>inventory.cost-cycle-line</c> row a result saved (the lines it changed).</summary>
    public static string[] LineRowsWritten(ExecutionResult result) =>
        [.. result.Steps.SelectMany(s => s.Records).Select(r => r.Record).Where(r => r.Category == CycleSettlementStreams.LineCategory).Select(KeyOf).Distinct().Select(k => k.ToString()).Order(StringComparer.Ordinal)];

    /// <summary>The movement rows (<c>inventory.movement</c>) of a stream a result read, by version.</summary>
    public static long[] MovementReads(ExecutionResult result, string item, string location) =>
        [.. result.Steps.SelectMany(s => s.Reads).Select(r => r.Stream)
            .Where(s => s.Category == InventoryStreams.MovementCategory && s.Key.StartsWith(Company.Value.ToString("D", CultureInfo.InvariantCulture) + ":" + item + ":" + location + ":", StringComparison.Ordinal))
            .Select(s => long.Parse(s.Key[(s.Key.LastIndexOf(':') + 1)..], CultureInfo.InvariantCulture)).Distinct().Order()];

    public static string[] Keys(IEnumerable<StreamLine> lines) => [.. lines.Select(l => l.Key.ToString()).Order(StringComparer.Ordinal)];

    // --- running pages ------------------------------------------------------------------------------------------------------------

    /// <summary>A committed page: its result, its footprint and the settlement after it.</summary>
    public sealed record PageRun(ExecutionResult Result, HashSet<StreamId> Names, CostCycleState State)
    {
        public long? Cursor => Assert.Single(Emitted<CostCycleSettled>(Result)).Cursor;
    }

    /// <summary>
    /// Simulates <c>cost.settle-cycle</c>, checks the simulation wrote nothing, then executes the same command and checks
    /// both give the same events, entries, numbers and footprint (design rule 3; C2 "Simulate").
    /// </summary>
    public static PageRun SettlePage(ManufacturingHarness h, string key, string period, bool? useFixedValues = null)
    {
        var command = Settle(key, period, useFixedValues);
        var before = Footprint(h.Kernel);
        var simulated = h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
        Assert.True(simulated.Succeeded, $"The simulated page must succeed: {Json(simulated.Errors)}");
        Assert.Equal(before, Footprint(h.Kernel));
        var executed = h.Run(command);
        Assert.Equal(Describe(simulated), Describe(executed));
        Assert.Equal(Sorted(Names(simulated)), Sorted(Names(executed)));
        return new PageRun(executed, Names(executed), CycleOf(h.Kernel, key, period)!);
    }

    /// <summary>Settles until the cursor is null (at most <paramref name="max"/> runs); each run simulated first.</summary>
    public static List<PageRun> SettleAll(ManufacturingHarness h, string key, string period, int max = 40, bool simulate = true, bool? useFixedValues = null)
    {
        var runs = new List<PageRun>();
        do
        {
            if (simulate)
            {
                runs.Add(SettlePage(h, key, period, useFixedValues));
            }
            else
            {
                var result = h.Run(Settle(key, period, useFixedValues));
                runs.Add(new PageRun(result, Names(result), CycleOf(h.Kernel, key, period)!));
            }
        }
        while (runs[^1].State.Cursor is not null && runs.Count < max);

        Assert.Null(runs[^1].State.Cursor);
        return runs;
    }

    /// <summary>The cost-cycle record with its cursor replaced, as a cursor stored before #788 (MF335).</summary>
    public static void SeedCursor(ManufacturingHarness h, string key, string period, long? cursor) =>
        h.Kernel.SeedRecord(InventoryM3bStreams.CostCycle(Company, key, period), CycleOf(h.Kernel, key, period)! with { Cursor = cursor });

    /// <summary>A stream row without C3's marks: as a row written before #788, and for comparing rows of different histories.</summary>
    public static CostCycleStreamState? Unmarked(CostCycleStreamState? row) =>
        row is null ? null : row with { ScanVersion = null, LaterVersions = null, ScanNotice = null, LaterNotices = null };

    /// <summary>Writes a line to the test's output (the figures a limit scenario records).</summary>
    public static void Record(string text) => TestContext.Current.TestOutputHelper?.WriteLine(text);
}
