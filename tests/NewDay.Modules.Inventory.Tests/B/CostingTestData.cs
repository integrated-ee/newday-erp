using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory.Tests.A2;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// The givens of docs/specs/costing.md (part B): the inventory givens, except that P (PAINT, lots) and S (SCANNER,
/// serials) are FIFO items here, W (WIDGET) stays average, and F (FILTER, "Filter", PCS, no tracking) is FIFO. The
/// member provider of part A2 is installed, so counts post (ANNA posts, JAAN counts).
/// <para>
/// Everything under <c>B/</c> names the part B public surface (<c>PUBLIC_SURFACE.md</c>, "Part B") and does not compile
/// until it exists. Nothing outside <c>B/</c> refers to it.
/// </para>
/// </summary>
public static class CostingTestData
{
    public const string F = "FILTER";

    /// <summary>The cost adjustment series.</summary>
    public const string CaSeries = "CA";

    /// <summary>The worker's system actor (costing.md, "The worker").</summary>
    public static readonly Actor WorkerActor = new("inventory.costing", ActorKind.System);

    /// <summary>The context the worker sends its batches in.</summary>
    public static CommandContext WorkerContext => new(TestContexts.Default.Tenant, Company, WorkerActor);

    public static DateOnly December(int day) => new(2026, 12, day);

    public static CreateItem FifoItem(string no, string description, string unit, ItemTracking tracking = ItemTracking.None) =>
        new(Id(), no, description, unit, Goods, tracking, CostingMethod.Fifo);

    /// <summary>The modules of the inventory givens and the A2 member provider.</summary>
    public static IModule[] CostingModules() => InventoryA2TestData.A2Modules();

    /// <summary>The books (company, pack), October closed, DEPT, the four items and the two locations.</summary>
    public static Command[] CostingGivens(DateOnly? fiscalYearStart = null) =>
    [
        new CreateCompany(Id(), Company.Value, "Demo OÜ", "12345678", "EUR", "EE", fiscalYearStart ?? new DateOnly(2026, 1, 1)),
        ApplyPack(),
        new ClosePeriod(Id(), new DateOnly(2026, 10, 1)),
        new CreateDimension(Id(), Dept, "Department"),
        new CreateDimensionValue(Id(), Dept, "SALES", "Sales"),
        new CreateDimensionValue(Id(), Dept, "OPS", "Operations"),
        Item(W, "Widget", "PCS"),
        FifoItem(P, "Paint", "L", ItemTracking.Lot),
        FifoItem(S, "Scanner", "PCS", ItemTracking.Serial),
        FifoItem(F, "Filter", "PCS"),
        MainLocation(),
        ShopLocation(),
    ];

    /// <summary>
    /// A kernel with the costing givens and a harness on it. The harness starts after the givens (they move no stock) and is
    /// running: it runs the worker to quiescence after every step, unless a test stops it.
    /// </summary>
    public static CostingHarness NewCosting(params Command[] more) => NewCostingFrom(CostingGivens(), more);

    /// <summary>
    /// The same for a company whose fiscal year starts 1 Dec 2025, so its periods run from December 2025 to November 2026
    /// and no period follows November (COST23, COST24).
    /// </summary>
    public static CostingHarness NewCostingWithoutDecember(params Command[] more) => NewCostingFrom(CostingGivens(new DateOnly(2025, 12, 1)), more);

    /// <summary>The same with more modules installed (e.g. an injected validator, COST74).</summary>
    public static CostingHarness NewCostingWith(IModule[] extra, params Command[] more) => NewCostingFrom(CostingGivens(), more, extra);

    private static CostingHarness NewCostingFrom(Command[] givens, Command[] more, IModule[]? extra = null)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. CostingModules(), .. extra ?? []]));
        foreach (var command in givens)
        {
            Run(kernel, command, InventoryA2TestData.AnnaPosts);
        }

        var harness = new CostingHarness(kernel, Company);
        foreach (var command in more)
        {
            harness.Run(command);
        }

        return harness;
    }

    // --- spec givens ---------------------------------------------------------------------------------------------------

    /// <summary>G10, ST-1: 2 Nov at SHOP, F 10 × 2.00 (20.00).</summary>
    public static PostStockReceipt G10St1() => Receipt(Nov(2), Shop, RLine(F, 10m, 2.00m));

    /// <summary>G10, ST-2: 3 Nov at SHOP, F 10 × 3.00 (30.00).</summary>
    public static PostStockReceipt G10St2() => Receipt(Nov(3), Shop, RLine(F, 10m, 3.00m));

    /// <summary>G10: ST-1 and ST-2.</summary>
    public static Command[] G10() => [G10St1(), G10St2()];

    /// <summary>COST10's ST-3: 4 Nov issue F 15 at SHOP, offset 4000 (the default).</summary>
    public static PostStockIssue IssueF(DateOnly date, decimal quantity, string? offset = null, IReadOnlyList<DimensionValueRef>? dimensions = null) =>
        Issue(date, Shop, ILine(F, quantity, offset: offset, dimensions: dimensions));

    /// <summary>COST40's MAIN givens: ST-1 2 Nov F 10 × 2.00 into A-01; ST-2 3 Nov F 10 × 3.00 into A-01.</summary>
    public static Command[] G40Main() => [Receipt(Nov(2), Main, RLine(F, 10m, 2.00m, A01)), Receipt(Nov(3), Main, RLine(F, 10m, 3.00m, A01))];

    /// <summary>COST40's ST-3: 4 Nov, transfer F 15 MAIN A-01 → SHOP.</summary>
    public static PostStockTransfer TransferF(DateOnly date, decimal quantity = 15m) =>
        InventoryA2TestData.Transfer(date, Main, Shop, InventoryA2TestData.TLine(F, quantity, fromBin: A01));

    /// <summary>A person's <c>cost.adjust</c>.</summary>
    public static AdjustCost Adjust(string item, string location, long? fromVersion = null, long? toVersion = null) =>
        new(Id(), item, location, fromVersion, toVersion);

    /// <summary>The batch the worker would send, under its derived id.</summary>
    public static AdjustCost WorkerBatch(string item, string location, long from, long to) =>
        new(CostingWorker.BatchCommandId(TestContexts.Default.Tenant, Company, item, location, from, to), item, location, from, to);

    // --- reading -------------------------------------------------------------------------------------------------------

    /// <summary>The <c>cost.applied</c> events of a stream, oldest first.</summary>
    public static CostApplied[] Applied(InMemoryKernel kernel, string item, string location) =>
        [.. kernel.Log.Where(e => e.Stream == InventoryStreams.Cost(Company, item, location)).Select(e => e.Event).OfType<CostApplied>()];

    /// <summary>The one <c>cost.applied</c> of a stream that covers this version.</summary>
    public static CostApplied AppliedAt(InMemoryKernel kernel, string item, string location, long version) =>
        Assert.Single(Applied(kernel, item, location), a => a.FromVersion <= version && version <= a.ToVersion);

    /// <summary>The batches (from, to) of a stream, in order.</summary>
    public static (long From, long To)[] Batches(InMemoryKernel kernel, string item, string location) =>
        [.. Applied(kernel, item, location).Select(a => (a.FromVersion, a.ToVersion))];

    public static CostAppliedLine LineOf(CostApplied applied, long version, int line = 1) =>
        Assert.Single(applied.Lines, l => l.Version == version && l.Line == line);

    /// <summary>A take as (layer version, layer line, quantity, value).</summary>
    public static (long, int, decimal, decimal)[] Takes(CostAppliedLine line) =>
        [.. line.Takes.Select(t => (t.LayerVersion, t.LayerLine, t.Quantity, t.Value))];

    /// <summary>The open layers as (version, line, quantity left, value left), oldest first.</summary>
    public static (long, int, decimal, decimal)[] Layers(CostState? state) =>
        [.. (state?.Layers ?? []).Select(l => (l.Version, l.Line, l.QuantityLeft, l.ValueLeft))];

    /// <summary>The entries with document numbers of the CA series, oldest first.</summary>
    public static PostedEntry[] CaEntries(InMemoryKernel kernel) =>
        [.. kernel.Journal.Where(e => e.Entry.DocumentNo is { } no && no.StartsWith(CaSeries + "-", StringComparison.Ordinal)).OrderBy(e => e.Sequence)];

    /// <summary>The CA entry with this number.</summary>
    public static JournalEntry Ca(InMemoryKernel kernel, string no) => Assert.Single(Entries(kernel, no)).Entry;

    /// <summary>The offset line of an entry on this account with this dimension set.</summary>
    public static JournalLine OffsetLine(JournalEntry entry, string account, IReadOnlyList<DimensionValueRef>? dimensions = null) =>
        Assert.Single(entry.Lines, l => l.Account == account && l.Stock is null && l.Dimensions.DimensionSetId == (dimensions is null ? 0 : DimensionSets.IdOf(dimensions)));

    /// <summary>The sum of an account's lines on entries with these document numbers.</summary>
    public static decimal NetOf(InMemoryKernel kernel, string account, params string[] documents) =>
        kernel.Journal.Where(e => documents.Contains(e.Entry.DocumentNo)).SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && l.Account == account).Sum(l => l.Amount.Amount);

    /// <summary>Executes one command; fails unless it is refused; checks it wrote nothing, drew no CA or ST number and moved no cost position.</summary>
    public static ExecutionResult RefuseCost(CostingHarness harness, Command command, CommandContext? context = null)
    {
        var kernel = harness.Kernel;
        var before = harness.Fingerprint();
        var (log, ca) = (kernel.Log.Count, kernel.LastSequence(Company, CaSeries));
        var result = kernel.Execute(context ?? TestContexts.Default, CommandPlan.Of(command));
        Assert.False(result.Committed, $"{ContractNameAttribute.Of(command.GetType())} must be refused, but it committed.");
        Assert.Equal((log, ca), (kernel.Log.Count, kernel.LastSequence(Company, CaSeries)));
        Assert.Equal(before, harness.Fingerprint());
        return result;
    }
}
