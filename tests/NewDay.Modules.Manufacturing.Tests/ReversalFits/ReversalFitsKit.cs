using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.ReversalFits;

/// <summary>
/// Shared kit of #922 (docs/specs/inventory.md, erratum of the decision lead, 22 Dec 2026): everything that can be posted can be
/// reversed. Builds a document of any kind and size, with its reversal, and counts the names each of them needs.
/// </summary>
public static class ReversalFitsKit
{
    public const string Binned = "BINNED";
    public const string Binned2 = "BINNED-2";
    public const string A1 = "A-01";
    public const string A2 = "A-02";

    /// <summary>What one plan may touch (Kernel:MaxPlanFootprint), Villem's 5,000.</summary>
    public const int Limit = CommandPlan.DefaultMaxPlanFootprint;

    private const string Order = "MO-1";
#pragma warning disable CA2211 // a throwaway branch
    public static Func<int, string> GroupOf = _ => Goods;
    public static string? Offset;
#pragma warning restore CA2211

    /// <summary>The documents that move goods or production, each with a compensating command.</summary>
    public enum Kind
    {
        Receipt,
        OpeningReceipt,
        Issue,
        Transfer,
        BinMove,
        CountSurplus,
        CountShortage,
        PurchaseReceipt,
        Shipment,
        PurchaseReturn,
        SalesReturn,
        Consumption,
        Output,
        Time,
    }

    /// <summary>The goods on a document.</summary>
    /// <param name="Tracking">No tracking, a lot on each line, or serial numbers.</param>
    /// <param name="Method">The costing method; <c>specific</c> needs lots or serial numbers.</param>
    public sealed record Ware(ItemTracking Tracking, CostingMethod Method)
    {
        public override string ToString() => $"{Tracking} {Method}";
    }

    /// <param name="Items">Different items.</param>
    /// <param name="Lines">Lines of each item, each with a lot of its own if the item has lots.</param>
    /// <param name="Units">Pieces on each line, each with a serial number of its own if the item has them.</param>
    public sealed record Size(int Items, int Lines, int Units)
    {
        public int AllLines => Items * Lines;

        public override string ToString() => $"{Items}x{Lines}x{Units}";
    }

    /// <param name="Kind">The kind of document.</param>
    /// <param name="Ware">Its goods.</param>
    /// <param name="Size">Its size.</param>
    /// <param name="Bins">The locations have bins.</param>
    /// <param name="Known">The items have been at the place they come to before.</param>
    public sealed record Doc(Kind Kind, Ware Ware, Size Size, bool Bins = false, bool Known = true)
    {
        /// <summary>Other goods on the same document (goods of another tracking or method than <see cref="Ware"/>).</summary>
        public IReadOnlyList<(Ware Ware, Size Size)> More { get; init; } = [];

        public IEnumerable<(Ware Ware, Size Size)> Parts => [(Ware, Size), .. More];

        public override string ToString() =>
            $"{Kind} of {string.Join(" and ", Parts.Select(p => $"{p.Ware} {p.Size}"))}{(Bins ? ", bins" : "")}{(Known ? "" : ", new there")}";
    }

    public static readonly Ware[] Wares =
    [
        .. from t in new[] { ItemTracking.None, ItemTracking.Lot, ItemTracking.Serial }
           from m in new[] { CostingMethod.Average, CostingMethod.Fifo, CostingMethod.Standard, CostingMethod.Specific }
           where t != ItemTracking.None || m != CostingMethod.Specific
           select new Ware(t, m),
    ];

    /// <summary>What a company can post at all: production outputs are FIFO, specific or standard, one item here; time has no goods.</summary>
    public static bool Allowed(Doc doc) => doc.Kind switch
    {
        Kind.Output => doc.Ware.Method != CostingMethod.Average && doc.Size.Items == 1,
        Kind.Time => doc is { Ware: { Tracking: ItemTracking.None, Method: CostingMethod.Average }, Size: { Items: 1, Units: 1 }, Bins: false, Known: true },
        Kind.BinMove => doc is { Bins: true, Known: true },
        Kind.CountSurplus => doc.Ware.Tracking != ItemTracking.None || doc.Size.Lines == 1,
        Kind.CountShortage => doc.Known && (doc.Ware.Tracking != ItemTracking.None || doc.Size.Lines == 1),
        Kind.Issue or Kind.Shipment or Kind.PurchaseReturn or Kind.SalesReturn or Kind.Consumption => doc.Known,
        _ => true,
    };

    // --- a document ----------------------------------------------------------------------------------------------------------------

    private static string ItemNo(Ware ware, int item) => $"{ware.Tracking.ToString()[0]}{ware.Method.ToString()[..2].ToUpperInvariant()}-{item:000}";

    private sealed record Row(Ware Ware, string Item, decimal Quantity, string? Lot, string[]? Serials);

    private static Row[] Rows(Doc doc) => [.. doc.Parts.SelectMany(p => Rows(p.Ware, p.Size, "X"))];

    private static Row[] Rows(Ware ware, Size size, string set) =>
    [
        .. from i in Enumerable.Range(1, size.Items)
           from l in Enumerable.Range(1, size.Lines)
           select new Row(
               ware, ItemNo(ware, i), size.Units, ware.Tracking == ItemTracking.Lot ? $"{set}{i}-{l}" : null,
               ware.Tracking == ItemTracking.Serial ? [.. Enumerable.Range(1, size.Units).Select(u => $"{set}{i}-{l}-{u}")] : null),
    ];

    /// <summary>The company's locations with bins, an item for each row, and its standard cost of 2.00 where it needs one.</summary>
    private static IEnumerable<Command> Master(Doc doc)
    {
        yield return new CreateLocation(Id(), Binned, "Binned", BinsRequired: true, Bins: [A1, A2]);
        yield return new CreateLocation(Id(), Binned2, "Binned too", BinsRequired: true, Bins: [A1, A2]);
        foreach (var (ware, i) in doc.Parts.SelectMany(p => Enumerable.Range(1, p.Size.Items).Select(i => (p.Ware, i))))
        {
            var no = ItemNo(ware, i);
            yield return Item(no, no, "PCS", GroupOf(i), ware.Method, ware.Tracking);
            if (ware.Method == CostingMethod.Standard)
            {
                yield return Set(Std2026, no, 2.00m);
                yield return Activate(no, Std2026, Nov(1));
            }
        }
    }

    /// <summary>Receipts of the rows at 3.00 a piece, on as many documents as their size needs.</summary>
    private static IEnumerable<Command> StockUp(IEnumerable<Row> rows, string location, string? bin)
    {
        List<StockReceiptLine> lines = [];
        var pieces = 0;
        foreach (var row in rows)
        {
            if (lines.Count == 250 || (lines.Count > 0 && pieces + (row.Serials?.Length ?? 0) > 500))
            {
                yield return StockIn(Nov(2), location, [.. lines]);
                (lines, pieces) = ([], 0);
            }

            lines.Add(new StockReceiptLine(row.Item, row.Quantity, 3.00m, bin, row.Lot, Serials: row.Serials));
            pieces += row.Serials?.Length ?? 0;
        }

        yield return StockIn(Nov(2), location, [.. lines]);
    }

    /// <summary>What the company does before the document, on top of the module's givens without stock.</summary>
    public static Command[] Before(Doc doc)
    {
        var (from, to, bin) = Places(doc);
        var rows = Rows(doc);
        var known = doc.Parts.SelectMany(p => Rows(p.Ware, new Size(p.Size.Items, 1, 1), "K"));
        List<Command> commands = [.. Master(doc)];
        if (doc.Known && doc.Kind is not Kind.Time)
        {
            commands.AddRange(StockUp(known, to, bin));
        }

        switch (doc.Kind)
        {
            case Kind.Issue or Kind.Transfer or Kind.BinMove or Kind.CountShortage or Kind.Consumption or Kind.Shipment or Kind.SalesReturn:
                commands.AddRange(StockUp(rows, from, bin));
                break;
            case Kind.PurchaseReceipt or Kind.PurchaseReturn:
                commands.AddRange([Po(V1, Nov(2), to, [.. rows.Select(r => PoLine(r.Item, r.Quantity, 3.00m))]), IssuePo("PO-1")]);
                break;
        }

        switch (doc.Kind)
        {
            case Kind.PurchaseReturn:
                commands.Add(ReceiptOf(rows, bin, Nov(3)));
                break;
            case Kind.Shipment or Kind.SalesReturn:
                commands.AddRange([new CreateSalesOrder(Id(), C1, Nov(3), from, [.. rows.Select(r => new SalesOrderLineInput(r.Item, r.Quantity, 10.00m))]), new ReleaseSalesOrder(Id(), "SO-1")]);
                if (doc.Kind == Kind.SalesReturn)
                {
                    commands.Add(ShipmentOf(rows, bin, Nov(4)));
                }

                break;
            case Kind.Consumption:
                commands.AddRange([CreateOrder(K, 10m, Nov(3), location: from), Release(Order, Nov(3))]);
                break;
            case Kind.Time:
                commands.AddRange([CreateOrder(T, 1_000m, Nov(3)), Release(Order, Nov(3))]);
                break;
            case Kind.Output:
                var no = ItemNo(doc.Ware, 1);
                commands.AddRange(
                [
                    Bom(no, V1Code, Oct(1), Line(Sw, 1m)), Certify(no, V1Code), CreateOrder(no, rows.Sum(r => r.Quantity), Nov(3), location: to), Release(Order, Nov(3)),
                ]);
                break;
        }

        return [.. commands];
    }

    private static (string From, string To, string? Bin) Places(Doc doc) => doc.Kind switch
    {
        Kind.Transfer => doc.Bins ? (Binned, Binned2, A1) : (Plant, Shop, null),
        _ => doc.Bins ? (Binned, Binned, A1) : (Plant, Plant, null),
    };

    private static PostPurchaseReceipt ReceiptOf(Row[] rows, string? bin, DateOnly date) =>
        new(Id(), "PO-1", date, [.. rows.Select((r, i) => new PurchaseReceiptLineInput(i + 1, r.Quantity, bin, r.Lot, Serials: r.Serials))]);

    private static PostSalesShipment ShipmentOf(Row[] rows, string? bin, DateOnly date) =>
        new(Id(), "SO-1", date, [.. rows.Select((r, i) => new SalesShipmentLineInput(i + 1, r.Quantity, bin, r.Lot, r.Serials))]);

    /// <summary>The document itself, dated 5 Nov.</summary>
    public static Command Posting(Doc doc)
    {
        var (from, to, bin) = Places(doc);
        var date = Nov(5);
        var rows = Rows(doc);
        return doc.Kind switch
        {
            Kind.Receipt => new PostStockReceipt(Id(), date, to, [.. rows.Select(r => new StockReceiptLine(r.Item, r.Quantity, 3.00m, bin, r.Lot, Serials: r.Serials, OffsetAccount: Offset))]),
            Kind.OpeningReceipt => new PostStockReceipt(Id(), date, to, [.. rows.Select(r => new StockReceiptLine(r.Item, r.Quantity, 3.00m, bin, r.Lot, Serials: r.Serials))], Opening: true),
            Kind.Issue => new PostStockIssue(Id(), date, from, [.. rows.Select(r => new StockIssueLine(r.Item, r.Quantity, bin, r.Lot, r.Serials, OffsetAccount: Offset))]),
            Kind.Transfer => new PostStockTransfer(Id(), date, from, to, [.. rows.Select(r => new StockTransferLine(r.Item, r.Quantity, bin, bin, r.Lot, r.Serials))]),
            Kind.BinMove => new MoveStockBins(Id(), date, from, [.. rows.Select(r => new StockBinMoveLine(r.Item, r.Quantity, A1, A2, r.Lot, r.Serials))]),
            Kind.CountSurplus or Kind.CountShortage => new PostStockCount(Id(), date, from, date, [Members.Jaan], "Count", [.. rows.SelectMany(r => CountLines(doc, r, bin))]),
            Kind.PurchaseReceipt => ReceiptOf(rows, bin, date),
            Kind.Shipment => ShipmentOf(rows, bin, date),
            Kind.PurchaseReturn => new PostPurchaseReturnShipment(Id(), V1, date, [.. rows.Select((r, i) => new PurchaseReturnShipmentLineInput("GR-1", i + 1, r.Quantity, bin, r.Lot, r.Serials))]),
            Kind.SalesReturn => new PostSalesReturnReceipt(Id(), C1, date, [.. rows.Select((r, i) => new SalesReturnReceiptLineInput("SH-1", i + 1, r.Quantity, bin, r.Lot, r.Serials))]),
            Kind.Consumption => Consume(Order, date, [.. rows.Select(r => new ProductionConsumptionLine(r.Quantity, ItemNo: r.Item, LocationCode: from, Bin: bin, Lot: r.Lot, Serials: r.Serials))]),
            Kind.Output => new PostProductionOutput(Id(), Order, date, [.. rows.Select(r => new ProductionOutputLine(r.Quantity, 1, bin, r.Lot, Serials: r.Serials))]),
            Kind.Time => Time(Order, date, [.. rows.Select(_ => Op(10, 1m))]),
            _ => throw new ArgumentOutOfRangeException(nameof(doc), doc, null),
        };
    }

    private static IEnumerable<StockCountLine> CountLines(Doc doc, Row row, string? bin)
    {
        var surplus = doc.Kind == Kind.CountSurplus;
        decimal? cost = surplus && row.Ware.Method != CostingMethod.Standard ? 3.00m : null;
        return row.Serials is { } serials
            ? serials.Select(s => new StockCountLine(row.Item, surplus ? 1m : 0m, bin, Serial: s, UnitCost: cost))
            : [new StockCountLine(row.Item, surplus ? row.Quantity + (row.Lot is null && doc.Known ? 1m : 0m) : row.Lot is null ? 1m : 0m, bin, row.Lot, UnitCost: cost)];
    }

    /// <summary>The compensating command of the document that <paramref name="posted"/> posted, dated 6 Nov.</summary>
    public static Command Reversal(Doc doc, ExecutionResult posted)
    {
        string No(string series) => ManufacturingTestData.No(posted, series);
        var date = Nov(6);
        return doc.Kind switch
        {
            Kind.PurchaseReceipt => new ReversePurchaseReceipt(Id(), No("GR"), date),
            Kind.Shipment => new ReverseSalesShipment(Id(), No("SH"), date),
            Kind.PurchaseReturn => new ReversePurchaseReturnShipment(Id(), posted.Numbers.Single().Value, date),
            Kind.SalesReturn => new ReverseSalesReturnReceipt(Id(), posted.Numbers.Single().Value, date),
            Kind.Consumption or Kind.Output or Kind.Time => ReversePosting(No("MP"), date),
            _ => new ReverseStockDocument(Id(), No("ST"), date),
        };
    }

    // --- names ---------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The names a plan touched: as MF333 counts them, and the rows folded from its events, those it asks for and does not find
    /// included (period-close.md, decision 17). <see cref="ReversalFitsPostgresTests"/> holds this count against the kernel's own.
    /// </summary>
    /// <param name="catalog">The modules.</param>
    /// <param name="before">The company's states before the plan: some rows are keyed by a stream's state (decision 20).</param>
    /// <param name="result">The plan's result.</param>
    public static HashSet<string> Names(ModuleCatalog catalog, IReadOnlyDictionary<StreamId, StreamSnapshot> before, ExecutionResult result)
    {
        HashSet<string> names = [.. PageKit.Names(result).Select(n => n.ToString())];
        var states = new Dictionary<StreamId, object?>();
        foreach (var (stream, @event) in result.Events.Select(e => (e.Stream, e.Event)))
        {
            var old = states.TryGetValue(stream, out var folded) ? folded : before.TryGetValue(stream, out var snapshot) ? snapshot.State : null;
            states[stream] = catalog.Apply(stream, old, @event);
            names.UnionWith(catalog.SyncProjectionRowsOf(stream, @event, old, states[stream]).Select(n => n.ToString()));
        }

        return names;
    }

    /// <summary>Runs a command that must commit, and counts its names.</summary>
    public static (ExecutionResult Result, HashSet<string> Names) RunCounted(InMemoryKernel kernel, Command command)
    {
        var before = kernel.Streams();
        var result = Run(kernel, command);
        return (result, Names(kernel.Catalog, before, result));
    }

    /// <summary>A company without stock and with the given limit.</summary>
    public static InMemoryKernel NewCompany(int limit, params IEnumerable<Command> more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(TestModules()), new FixedClock(ClockNow)) { MaxPlanFootprint = limit };
        foreach (var command in Givens().Concat(more))
        {
            Run(kernel, command);
        }

        return kernel;
    }

    /// <summary>How many names the document and its reversal need, without a limit.</summary>
    public static (HashSet<string> Posting, HashSet<string> Reversal) Measure(Doc doc)
    {
        var kernel = NewCompany(1_000_000, Before(doc));
        var (posted, posting) = RunCounted(kernel, Posting(doc));
        return (posting, RunCounted(kernel, Reversal(doc, posted)).Names);
    }

    public static string PerCategory(IEnumerable<string> names) =>
        string.Join(", ", names.GroupBy(n => n.Split('/', ' ')[0]).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => string.Create(CultureInfo.InvariantCulture, $"{g.Key} {g.Count()}")));

    // --- what a company holds -----------------------------------------------------------------------------------------------------

    /// <summary>
    /// The stock by place (buckets, serial numbers, lots), its value, and the balance of each account by stock, party and cost
    /// object. A document and its reversal leave all of it as it was (inventory.md, "Reverse is undo").
    /// </summary>
    public static string Holdings(IReadOnlyDictionary<StreamId, StreamSnapshot> streams, IEnumerable<JournalEntry> journal)
    {
        var states = streams.Values.Select(s => s.State).ToArray();
        var lines = states.OfType<StockState>().Where(s => s.Quantity != 0m || s.Value != 0m).Select(s => Text($"stock {s.ItemNo}/{s.LocationCode}: {s.Quantity:0.######} worth {s.Value:0.00}"))
            .Concat(states.OfType<StockState>().SelectMany(s => s.Buckets.Where(b => b.Quantity != 0m).Select(b => Text($"bucket {s.ItemNo}/{s.LocationCode}/{b.Bin}/{b.Lot}: {b.Quantity:0.######}"))))
            .Concat(states.OfType<StockSerialState>().Where(s => s.InStock).Select(s => $"serial {s.ItemNo} {s.Serial}: {s.LocationCode}/{s.Bin}"))
            .Concat(states.OfType<StockLotState>().Where(l => l.Quantity != 0m).Select(l => Text($"lot {l.ItemNo} {l.Lot}: {l.Quantity:0.######}")))
            .Concat(journal.SelectMany(e => e.Lines).Where(l => l.Ledger is null).GroupBy(l => $"{l.Account} {l.Stock} {l.Party} {l.CostObject}")
                .Select(g => (g.Key, Sum: g.Sum(l => l.Amount.Amount))).Where(g => g.Sum != 0m).Select(g => Text($"account {g.Key}: {g.Sum:0.00}")));
        return string.Join('\n', lines.Order(StringComparer.Ordinal));
    }

    public static string Holdings(InMemoryKernel kernel) => Holdings(kernel.Streams(), kernel.Journal.Select(e => e.Entry));

    /// <summary>Every trace row the company has, with its content.</summary>
    public static string TraceRows(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) =>
        string.Join('\n', streams.Where(s => s.Value.State is TraceEdgeRow).Select(s => $"{s.Key} {Json(s.Value.State)}").Order(StringComparer.Ordinal));

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
