using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using NewDay.Modules.Sales;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// The M2 givens of docs/specs/manufacturing.md on top of the M1 kit (<see cref="ManufacturingTestData"/>): G-STOCK with
/// CTRL's GR-4 (specific costing is M2), G-MO1, G-K, G-V, G-COIL, and the production commands as one-liners. Document
/// numbers are read from the results (a scenario's "MO-2" is whatever number its order drew), never assumed.
/// <para>
/// The givens of M1's kit set the inventory posting setups as the spec's table (no <c>productionConsumptionAccount</c>,
/// PRODUCTS adjustment 4000), and the manufacturing settings without a capitalisation account, so consumption and output
/// post WIP against inventory only ("Without it (the scenario givens) these postings are WIP against inventory only").
/// </para>
/// </summary>
public static class M2Data
{
    public const string MoSeries = ProductionNumberSeries.Order;
    public const string MpSeries = ProductionNumberSeries.Posting;
    public const string CaSeries = "CA";

    public const string Glue = "GLUE";
    public const string Coil2000 = "COIL-2000";
    public const string Coil1000 = "COIL-1000";
    public const string Coil1250 = "COIL-1250";

    /// <summary>Stand-in for MO-80's BLANK (M3 co-product BOM): a standard BOM of 1.5 m COIL-2000 per blank.</summary>
    public const string Blank = "BLANK";

    /// <summary>Stand-in for BLANK alternative B (M3): a standard BOM of 3 m COIL-1000 per blank.</summary>
    public const string BlankB = "BLANK-B";

    public const string RetainedEarnings = "2900";
    public const string Depreciation = "4300";
    public const string Payroll = "4200";

    public static DateOnly Jan(int day) => new(2027, 1, day);

    public static DateOnly Feb(int day) => new(2027, 2, day);

    public static DateOnly Nov1 => Nov(1);

    public static DateOnly Dec1 => Dec(1);

    // --- givens ---------------------------------------------------------------------------------------------------------------

    /// <summary>G-STOCK with CTRL: M1's G-STOCK plus PO for CTRL on five lines, received on GR-4 one serial each (C-1 … C-5).</summary>
    public static Command[] GStockM2() =>
    [
        .. GStock(),
        Po(V1, Nov(1), Plant, PoLine(Ctrl, 1m, 200.00m), PoLine(Ctrl, 1m, 250.00m), PoLine(Ctrl, 1m, 200.00m), PoLine(Ctrl, 1m, 300.00m), PoLine(Ctrl, 1m, 200.00m)),
        IssuePo("PO-3"),
        Receive("PO-3", Nov(1), Serial(1, "C-1"), Serial(2, "C-2"), Serial(3, "C-3"), Serial(4, "C-4"), Serial(5, "C-5")),
    ];

    private static PurchaseReceiptLineInput Serial(int line, string serial) => new(line, 1m, Serials: [serial]);

    /// <summary>
    /// The kernel's clock: 31 Oct 2026, before every scenario date. The workers' period-end sends (the variance settlement
    /// "once the period's last day has passed", the fixed overhead settlement "after the month's last day") therefore never
    /// fire on their own in these tests; each scenario sends them as the worker would, on the day the spec names (choice C4
    /// in SCENARIOS.md). The order close's at-once settlement does not depend on the clock.
    /// </summary>
    public static readonly DateTimeOffset ClockNow = new(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);

    /// <summary>A fixed clock.</summary>
    public sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>A kernel with the fixed clock and <paramref name="givens"/>, each its own plan that must commit.</summary>
    public static InMemoryKernel ClockedKernel(IEnumerable<Command> givens, IModule[]? modules = null)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(modules ?? TestModules()), new FixedClock(ClockNow));
        foreach (var command in givens)
        {
            Run(kernel, command);
        }

        return kernel;
    }

    /// <summary>
    /// A harness on the M1 givens (no stock yet), then G-STOCK with CTRL and <paramref name="more"/> run through it, so
    /// the costing worker sees every stock movement from the first receipt on.
    /// </summary>
    public static ManufacturingHarness NewHarness(params Command[] more)
    {
        var h = new ManufacturingHarness(ClockedKernel(Givens()), Company);
        foreach (var command in GStockM2().Concat(more))
        {
            h.Run(command);
        }

        return h;
    }

    /// <summary>A harness on the M1 givens only (no stock), then <paramref name="more"/>.</summary>
    public static ManufacturingHarness EmptyHarness(params Command[] more)
    {
        var h = new ManufacturingHarness(ClockedKernel(Givens()), Company);
        foreach (var command in more)
        {
            h.Run(command);
        }

        return h;
    }

    /// <summary>
    /// T's STD-2027 standard set by hand (material 22.20, material overhead 1.11, labour 24.00, machine 15.00,
    /// manufacturing overhead 6.00 = 68.31), as M1's ActivationTests: a roll-up on 1 Dec would take ASSY's 32.00 and give
    /// 69.31 (erratum E3, as erratum MF37).
    /// </summary>
    public static readonly CostElements Table2027 = new(22.20m, 1.11m, 24.00m, 15.00m, 6.00m);

    // --- abnormal-loss tolerances (section 7c; choices C8, C9) ---------------------------------------------------------------

    /// <summary>
    /// M's BOM V2 and routing V2 from 1 Nov, as V1 but with CTRL's line at abnormal tolerance 50% and FIT at 10%. G-V
    /// books 75 h of FIT against 14 h × 5 units, and MF81 consumes a third CTRL for an order of 2; with V1's 0% both would
    /// be abnormal loss under section 7c, which the rows' numbers do not show (choice C8).
    /// </summary>
    public static Command[] MTolerances() =>
    [
        Bom(M, "V2", Nov(1), Line(Steel, 2m), Line(Ctrl, 1m).WithAbnormalTolerance(50m)), Certify(M, "V2"),
        Routing(M, "V2", Nov(1), 1m, new RoutingOperation(10, Fit, "Fitting", RunHours: 14.0m).WithAbnormalTolerance(10m)), CertifyRouting(M, "V2"),
    ];

    /// <summary>K's BOM V2 from 1 Nov: SW 10 and R 0.5 per unit with the given abnormal tolerances (choices C9, C10).</summary>
    public static Command[] KTolerances(decimal screw, decimal resin = 0m) =>
    [
        Bom(K, "V2", Nov(1), Line(Sw, 10m).WithAbnormalTolerance(screw), Line(R, 0.5m).WithAbnormalTolerance(resin)), Certify(K, "V2"),
    ];

    // --- production commands ------------------------------------------------------------------------------------------------

    public static CreateProductionOrder CreateOrder(string item, decimal quantity, DateOnly start, ProductionSharing sharing = ProductionSharing.Planned, string location = Plant) =>
        new(Id(), item, location, start, quantity, Sharing: sharing);

    public static ReleaseProductionOrder Release(string orderNo, DateOnly date) => new(Id(), orderNo, date);

    public static ProductionConsumptionLine Comp(int componentLine, decimal quantity, string? lot = null, string? serial = null, ProductionUnit? forUnit = null) =>
        new(quantity, ComponentLineNo: componentLine, Lot: lot, Serials: serial is null ? null : [serial], ForUnit: forUnit);

    public static ProductionConsumptionLine Unplanned(string item, decimal quantity, string? lot = null) => new(quantity, ItemNo: item, Lot: lot);

    public static PostProductionConsumption Consume(string orderNo, DateOnly date, params ProductionConsumptionLine[] lines) => new(Id(), orderNo, date, lines);

    public static ProductionTimeLine Op(int operation, decimal hours, ProductionUnit? forUnit = null) => new(operation, hours, ForUnit: forUnit);

    public static PostProductionTime Time(string orderNo, DateOnly date, params ProductionTimeLine[] lines) => new(Id(), orderNo, date, lines);

    public static PostProductionOutput Output(string orderNo, DateOnly date, decimal quantity, string? lot = null, IReadOnlyList<string>? serials = null) =>
        new(Id(), orderNo, date, [new ProductionOutputLine(quantity, Lot: lot, Serials: serials)]);

    public static PostProductionOutput OutputSerial(string orderNo, DateOnly date, params string[] serials) =>
        new(Id(), orderNo, date, [new ProductionOutputLine(serials.Length, Serials: serials)]);

    public static ReverseProductionPosting ReversePosting(string documentNo, DateOnly date) => new(Id(), documentNo, date);

    public static CloseProductionOrder CloseOrder(string orderNo, DateOnly date) => new(Id(), orderNo, date);

    public static ReopenProductionOrder ReopenOrder(string orderNo, DateOnly date) => new(Id(), orderNo, date);

    public static ReportProductionProgress Progress(string orderNo, DateOnly date, decimal progress) => new(Id(), orderNo, date, progress);

    public static SettleProductionVariances SettleVariances(string orderNo, DateOnly periodStart) => new(Id(), orderNo, periodStart);

    public static ProductionUnit Unit(string item, string serial) => new(item, Serial: serial);

    public static string OrderNo(ExecutionResult result) => No(result, MoSeries);

    public static string PostingNo(ExecutionResult result) => No(result, MpSeries);

    // --- G-MO1 ----------------------------------------------------------------------------------------------------------

    /// <summary>G-MO1's documents.</summary>
    public sealed record GMo1Docs(string Order, string Consumption, string Time, string? Output);

    /// <summary>
    /// G-MO1: MO-1 T 10 at PLANT, created and released 2 Nov; MP-1 3 Nov consumption B 42, SW 160, R 5 lot L-R1; MP-2
    /// 4 Nov time op 10 3.5 h and op 20 5.5 h; MP-3 output T 10 lot T-1 on <paramref name="outputDate"/> (5 Nov), or no
    /// output.
    /// </summary>
    public static GMo1Docs GMo1(ManufacturingHarness h, bool output = true, DateOnly? outputDate = null)
    {
        var order = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        var consumption = PostingNo(h.Run(Consume(order, Nov(3), Comp(1, 42m), Comp(2, 160m), Comp(3, 5m, lot: "L-R1"))));
        var time = PostingNo(h.Run(Time(order, Nov(4), Op(10, 3.5m), Op(20, 5.5m))));
        var outputNo = output ? PostingNo(h.Run(Output(order, outputDate ?? Nov(5), 10m, lot: "T-1"))) : null;
        return new GMo1Docs(order, consumption, time, outputNo);
    }

    // --- G-K ------------------------------------------------------------------------------------------------------------

    /// <summary>G-K's documents.</summary>
    public sealed record GKDocs(string Order, string Consumption, string Output4, string? Output6);

    /// <summary>
    /// G-K: MO-2 K 10 at PLANT (FIFO, actual cost), released 2 Nov; MP-4 2 Nov consumption SW 100 (10.00) and R 5 lot
    /// L-R1 (provisional 42.50); MP-5 3 Nov output K 4; MP-6 4 Nov output K 6 (unless <paramref name="secondOutput"/> is
    /// false).
    /// </summary>
    public static GKDocs GK(ManufacturingHarness h, bool secondOutput = true, ProductionSharing sharing = ProductionSharing.Planned)
    {
        var order = OrderNo(h.Run(CreateOrder(K, 10m, Nov(2), sharing)));
        h.Run(Release(order, Nov(2)));
        var consumption = PostingNo(h.Run(Consume(order, Nov(2), Comp(1, 100m), Comp(2, 5m, lot: "L-R1"))));
        var output4 = PostingNo(h.Run(Output(order, Nov(3), 4m)));
        var output6 = secondOutput ? PostingNo(h.Run(Output(order, Nov(4), 6m))) : null;
        return new GKDocs(order, consumption, output4, output6);
    }

    // --- G-V ------------------------------------------------------------------------------------------------------------

    /// <summary>G-V's documents, by step.</summary>
    public sealed class GVDocs
    {
        public string Order { get; set; } = "";

        public string SalesOrder { get; set; } = "";

        public Dictionary<int, string> Postings { get; } = [];

        public Dictionary<string, string> Shipments { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, long> OutputVersions { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>The item G-V produces: M (specific, actual cost) or MS (standard 820.00, MF96).</summary>
    /// <param name="h">The harness.</param>
    /// <param name="throughStep">The last step to run (1–17).</param>
    /// <param name="item">M or MS.</param>
    /// <param name="sharing">Planned (default) or equivalent units (MF95).</param>
    /// <param name="docs">Continue an earlier run.</param>
    /// <param name="fromStep">The first step to run.</param>
    /// <param name="progress">Progress to report before steps 4, 8 and 12 (MF95): (step, progress).</param>
    public static GVDocs GV(ManufacturingHarness h, int throughStep = 17, string item = M, ProductionSharing sharing = ProductionSharing.Planned, GVDocs? docs = null, int fromStep = 1, IReadOnlyDictionary<int, (DateOnly Date, decimal Progress)>? progress = null)
    {
        docs ??= new GVDocs();
        for (var step = fromStep; step <= throughStep; step++)
        {
            if (progress is not null && progress.TryGetValue(step, out var p))
            {
                h.Run(Progress(docs.Order, p.Date, p.Progress));
            }

            switch (step)
            {
                case 1:
                    docs.Order = OrderNo(h.Run(CreateOrder(item, 5m, Nov(2), sharing)));
                    h.Run(Release(docs.Order, Nov(2)));
                    docs.SalesOrder = No(h.Run(new CreateSalesOrder(Id(), C1, Nov(2), Plant, [new SalesOrderLineInput(item, 5m, 1500.00m)])), "SO");
                    h.Run(new ReleaseSalesOrder(Id(), docs.SalesOrder));
                    docs.Postings[1] = PostingNo(h.Run(Consume(docs.Order, Nov(3), Comp(1, 10m))));
                    break;
                case 2:
                    docs.Postings[2] = PostingNo(h.Run(Time(docs.Order, Nov(10), Op(10, 20m))));
                    break;
                case 3:
                    docs.Postings[3] = PostingNo(h.Run(Consume(docs.Order, Nov(12), Comp(2, 1m, serial: "C-1", forUnit: Unit(item, "SN-1")))));
                    break;
                case 4:
                    docs.Postings[4] = OutputUnits(h, docs, item, Nov(20), "SN-1");
                    break;
                case 5:
                    Ship(h, docs, item, Nov(25), "SN-1");
                    break;
                case 6:
                    docs.Postings[6] = PostingNo(h.Run(Time(docs.Order, Dec(10), Op(10, 20m))));
                    break;
                case 7:
                    docs.Postings[7] = PostingNo(h.Run(Consume(docs.Order, Dec(12), Comp(2, 1m, serial: "C-2", forUnit: Unit(item, "SN-2")))));
                    break;
                case 8:
                    docs.Postings[8] = OutputUnits(h, docs, item, Dec(15), "SN-2");
                    break;
                case 9:
                    Ship(h, docs, item, Dec(20), "SN-2");
                    break;
                case 10:
                    docs.Postings[10] = PostingNo(h.Run(Time(docs.Order, Jan(8), Op(10, 20m))));
                    break;
                case 11:
                    docs.Postings[11] = PostingNo(h.Run(Consume(
                        docs.Order,
                        Jan(12),
                        Comp(2, 1m, serial: "C-3", forUnit: Unit(item, "SN-3")),
                        Comp(2, 1m, serial: "C-4", forUnit: Unit(item, "SN-4")))));
                    break;
                case 12:
                    docs.Postings[12] = OutputUnits(h, docs, item, Jan(25), "SN-3", "SN-4");
                    break;
                case 13:
                    h.Run(ReversePosting(docs.Postings[10], Feb(5)));
                    docs.Postings[13] = PostingNo(h.Run(Time(docs.Order, Feb(5), Op(10, 15m))));
                    break;
                case 14:
                    Ship(h, docs, item, Feb(10), "SN-3");
                    break;
                case 15:
                    docs.Postings[15] = PostingNo(h.Run(Time(docs.Order, Feb(15), Op(10, 20m))));
                    break;
                case 16:
                    h.Run(Consume(docs.Order, Feb(18), Comp(2, 1m, serial: "C-5", forUnit: Unit(item, "SN-5"))));
                    docs.Postings[16] = OutputUnits(h, docs, item, Feb(20), "SN-5");
                    break;
                case 17:
                    h.Run(CloseOrder(docs.Order, Feb(28)));
                    break;
            }
        }

        return docs;
    }

    private static string OutputUnits(ManufacturingHarness h, GVDocs docs, string item, DateOnly date, params string[] serials)
    {
        var no = PostingNo(h.Run(OutputSerial(docs.Order, date, serials)));
        var version = StockVersion(h.Kernel, item, Plant);
        foreach (var serial in serials)
        {
            docs.OutputVersions[serial] = version;
        }

        return no;
    }

    /// <summary>Ships one serial on the G-V sales order to C1 and invoices it the same day (COGS 4010 with C1).</summary>
    public static string Ship(ManufacturingHarness h, GVDocs docs, string item, DateOnly date, string serial)
    {
        var shipment = No(h.Run(new PostSalesShipment(Id(), docs.SalesOrder, date, [new SalesShipmentLineInput(1, 1m, Serials: [serial])])), "SH");
        h.Run(new PostSalesInvoice(Id(), C1, date, [new SalesLine("Machine", 1m, 1500.00m, Products, null, null, ShipmentNo: shipment, ShipmentLineNo: 1)]));
        docs.Shipments[serial] = shipment;
        return shipment;
    }

    /// <summary>Sells <paramref name="quantity"/> of an untracked item from PLANT to C1 and invoices it the same day.</summary>
    public static string SellUntracked(ManufacturingHarness h, string item, decimal quantity, DateOnly date, string? lot = null)
    {
        var so = No(h.Run(new CreateSalesOrder(Id(), C1, date, Plant, [new SalesOrderLineInput(item, quantity, 100.00m)])), "SO");
        h.Run(new ReleaseSalesOrder(Id(), so));
        var shipment = No(h.Run(new PostSalesShipment(Id(), so, date, [new SalesShipmentLineInput(1, quantity, Lot: lot)])), "SH");
        h.Run(new PostSalesInvoice(Id(), C1, date, [new SalesLine("Sale", quantity, 100.00m, Products, null, null, ShipmentNo: shipment, ShipmentLineNo: 1)]));
        return shipment;
    }

    // --- G-COIL -----------------------------------------------------------------------------------------------------------

    public static readonly LotAttribute[] CoilAttributes = [LotAttribute.Width, LotAttribute.Thickness, LotAttribute.Length, LotAttribute.Weight];

    public static LotAttributes Coil(decimal width, decimal length, decimal weight, decimal thickness = 2m) => new(width, thickness, length, weight);

    /// <summary>
    /// G-COIL's items (GOODS, unit M, lot, specific, width/thickness/length/weight, lengthIsQuantity) and the stand-in
    /// products BLANK and BLANK-B (PRODUCTS, lot, specific) with their standard BOMs (1.5 m COIL-2000 and 3 m COIL-1000 per
    /// blank), certified from 1 Oct.
    /// </summary>
    public static Command[] CoilItems() =>
    [
        Item(Coil2000, "Steel coil 2 mm × 2000 mm", "M", Goods, CostingMethod.Specific, ItemTracking.Lot).WithLotAttributes(CoilAttributes, lengthIsQuantity: true),
        Item(Coil1000, "Steel coil 2 mm × 1000 mm", "M", Goods, CostingMethod.Specific, ItemTracking.Lot).WithLotAttributes(CoilAttributes, lengthIsQuantity: true),
        Item(Coil1250, "Steel coil 2 mm × 1250 mm", "M", Goods, CostingMethod.Specific, ItemTracking.Lot).WithLotAttributes(CoilAttributes, lengthIsQuantity: true),
        Item(Blank, "Door blank 1 × 3 m", "PCS", Products, CostingMethod.Specific, ItemTracking.Lot),
        Item(BlankB, "Door blank 1 × 3 m (pattern B)", "PCS", Products, CostingMethod.Specific, ItemTracking.Lot),
        Bom(Blank, V1Code, Oct(1), Line(Coil2000, 1.5m)), Certify(Blank, V1Code),
        Bom(BlankB, V1Code, Oct(1), Line(Coil1000, 3m)), Certify(BlankB, V1Code),
    ];

    /// <summary>
    /// GR-80 from V1, 1 Dec, at PLANT: COIL-2000 K-1 60 × 32.00 (2000, 2, 60, 1,884); COIL-1000 K-2 30 × 16.00 (1000, 2,
    /// 30, 471); COIL-1250 K-3 24 × 20.00 (1250, 2, 24, 471); COIL-1000 K-4 2 × 16.00 (1000, 2, 2, 31.4).
    /// </summary>
    public static Command[] Gr80() =>
    [
        Po(V1, Dec(1), Plant, PoLine(Coil2000, 60m, 32.00m), PoLine(Coil1000, 30m, 16.00m), PoLine(Coil1250, 24m, 20.00m), PoLine(Coil1000, 2m, 16.00m)),
        IssuePo("PO-3"),
        Receive(
            "PO-3",
            Dec(1),
            RcLine(1, 60m, "K-1").WithLotAttributes(Coil(2000m, 60m, 1884m)),
            RcLine(2, 30m, "K-2").WithLotAttributes(Coil(1000m, 30m, 471m)),
            RcLine(3, 24m, "K-3").WithLotAttributes(Coil(1250m, 24m, 471m)),
            RcLine(4, 2m, "K-4").WithLotAttributes(Coil(1000m, 2m, 31.4m))),
    ];

    /// <summary>G-COIL: the M1 givens (G-STOCK without CTRL, so GR-80's order is PO-3), the coil items and GR-80.</summary>
    public static ManufacturingHarness CoilHarness(params Command[] more) => EmptyHarness([.. GStock(), .. CoilItems(), .. Gr80(), .. more]);

    /// <summary>G-COIL without GR-80 (the coil items and BOMs, no coil stock yet).</summary>
    public static ManufacturingHarness CoilItemsHarness(params Command[] more) => EmptyHarness([.. GStock(), .. CoilItems(), .. more]);

    // --- reading ----------------------------------------------------------------------------------------------------------

    public static ProductionOrderState? Order(InMemoryKernel kernel, string orderNo) => kernel.State<ProductionOrderState>(ProductionStreams.Order(Company, orderNo));

    public static ProductionCostState? CostOf(InMemoryKernel kernel, string orderNo) => kernel.State<ProductionCostState>(ProductionStreams.Cost(Company, orderNo));

    public static CostObjectRef ProductionRef(string orderNo) => new(CostObjectKinds.ProductionOrder, orderNo);

    /// <summary>The WIP account's lines with this order's production reference (the WIP of one order).</summary>
    public static decimal WipOf(InMemoryKernel kernel, string orderNo) =>
        PrimaryLines(kernel).Where(l => l.Account == Wip && l.CostObject == ProductionRef(orderNo)).Sum(l => l.Amount.Amount);

    /// <summary>The order's lines on <paramref name="account"/> with its production reference.</summary>
    public static decimal ByOrder(InMemoryKernel kernel, string account, string orderNo) =>
        PrimaryLines(kernel).Where(l => l.Account == account && l.CostObject == ProductionRef(orderNo)).Sum(l => l.Amount.Amount);

    /// <summary>The entries of the CA series, oldest first.</summary>
    public static PostedEntry[] CaEntries(InMemoryKernel kernel) =>
        [.. kernel.Journal.Where(e => e.Entry.DocumentNo is { } no && no.StartsWith("CA-", StringComparison.Ordinal)).OrderBy(e => e.Sequence)];

    /// <summary>The net of every CA line per (account, stock, party) since journal sequence <paramref name="after"/>.</summary>
    public static (string Account, decimal Amount, string? Stock, string? Party)[] CaNetSince(InMemoryKernel kernel, long after, params string[] accounts) =>
        Sorted(CaEntries(kernel).Where(e => e.Sequence > after)
            .SelectMany(e => e.Entry.Lines.Where(l => l.Ledger is null))
            .Where(l => accounts.Length == 0 || accounts.Contains(l.Account))
            .GroupBy(l => (l.Account, Stock: l.Stock is { } s ? s.Item + "/" + s.Location : null, Party: l.Party?.ToString()))
            .Select(g => (g.Key.Account, g.Sum(l => l.Amount.Amount), g.Key.Stock, g.Key.Party))
            .Where(x => x.Item2 != 0m));

    /// <summary>The journal's last sequence (0 when empty), to net what came after.</summary>
    public static long LastSequence(InMemoryKernel kernel) => kernel.Journal.Count == 0 ? 0 : kernel.Journal.Max(e => e.Sequence);

    /// <summary>A production posting's own entry, netted per (account, stock, party).</summary>
    public static (string Account, decimal Amount, string? Stock, string? Party)[] NetOf(ExecutionResult result, params string[] accounts) =>
        Sorted(result.JournalEntries
            .SelectMany(e => e.Lines.Where(l => l.Ledger is null))
            .Where(l => accounts.Length == 0 || accounts.Contains(l.Account))
            .GroupBy(l => (l.Account, Stock: l.Stock is { } s ? s.Item + "/" + s.Location : null, Party: l.Party?.ToString()))
            .Select(g => (g.Key.Account, g.Sum(l => l.Amount.Amount), g.Key.Stock, g.Key.Party))
            .Where(x => x.Item2 != 0m));

    /// <summary>The WIP lines of a result by element: the journal line's description is not the element, so the WIP lines are summed per amount sign.</summary>
    public static decimal[] WipLines(ExecutionResult result) =>
        [.. result.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null && l.Account == Wip).Select(l => l.Amount.Amount).Order()];

    public static CostLayerState? Layer(InMemoryKernel kernel, string item, string location, long version, int line = 1) =>
        kernel.State<CostLayerState>(InventoryM2Streams.CostLayer(Company, item, location, version, line));

    public static ProductionOutputCost OutputLine(InMemoryKernel kernel, string orderNo, string? serial = null, int index = 0)
    {
        var cost = CostOf(kernel, orderNo);
        Assert.True(cost is not null, $"{orderNo} has no production cost stream.");
        return serial is null ? cost.Outputs[index] : Assert.Single(cost.Outputs, o => o.Serial == serial && !o.Reversed);
    }

    public static decimal Variance(ProductionOutputCost line, VarianceType type) => line.Variances.Where(v => v.Type == type).Sum(v => v.Amount);

    public static decimal Cogs1(InMemoryKernel kernel) => Balance(kernel, Cogs, Customer(C1));

    public static Dictionary<string, string> F(params (string Key, string Value)[] filters) => Filter(filters);

    public static DateOnly PeriodOf(DateOnly date) => new(date.Year, date.Month, 1);

    public static CommandContext NoReason => TestContexts.WithoutReason();
}
