using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Ledger;
using NewDay.Modules.Payments;

namespace NewDay.Modules.Inventory.Tests;

/// <summary>
/// The givens of docs/specs/inventory.md: company "Demo OÜ" in EUR with the Estonian pack at the new version (GOODS →
/// inventory 1500, no direct posting, adjustment 4000; accounts 2900 and 4100), October closed, dimension DEPT with SALES
/// and OPS, items W (WIDGET, none), P (PAINT, lot) and S (SCANNER, serial), all GOODS and average, and locations MAIN
/// (bins A-01, A-02) and SHOP (no bins). Every command runs in <see cref="TestContexts.Default"/> unless a test says so.
/// </summary>
public static class InventoryTestData
{
    public static readonly CompanyId Company = TestContexts.Default.Company;

    public static readonly Currency Eur = new("EUR", 2);

    public const string W = "WIDGET";
    public const string P = "PAINT";
    public const string S = "SCANNER";
    public const string Main = "MAIN";
    public const string Shop = "SHOP";
    public const string A01 = "A-01";
    public const string A02 = "A-02";

    /// <summary>The Estonian pack's inventory account (Varud).</summary>
    public const string InventoryAccount = "1500";

    /// <summary>The Estonian pack's adjustment account (Kaubad, materjal ja teenused).</summary>
    public const string Adjustment = "4000";

    /// <summary>Opening balances (Eelmiste perioodide jaotamata kasum).</summary>
    public const string OpeningBalances = "2900";

    /// <summary>Another expense account that allows direct posting.</summary>
    public const string OtherExpense = "4100";

    /// <summary>Payables: exists, no direct posting.</summary>
    public const string NoDirectPosting = "2100";

    public const string Goods = "GOODS";
    public const string Dept = "DEPT";

    /// <summary>The stock document series.</summary>
    public const string Series = "ST";

    public static DateOnly Nov(int day) => new(2026, 11, day);

    public static readonly DateOnly Oct31 = new(2026, 10, 31);

    public static Guid Id() => Guid.NewGuid();

    public static decimal Dec(string text) => decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture);

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The modules, in hook order: finance, ledger (general journals), payments (account uses), inventory, the packs.</summary>
    public static IModule[] TestModules() =>
        [new FinanceModule(), new LedgerModule(), new PaymentsModule(), new InventoryModule(), new EuLocalizationModule(), new EstonianLocalizationModule()];

    public static CreateCompany NewCompany() =>
        new(Id(), Company.Value, "Demo OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1));

    public static ApplyCountryPack ApplyPack() => new(Id(), EstonianLocalizationModule.PackCode);

    public static CreateItem Item(string no, string description, string unit, ItemTracking tracking = ItemTracking.None, string group = Goods) =>
        new(Id(), no, description, unit, group, tracking);

    public static CreateLocation MainLocation() => new(Id(), Main, "Main warehouse", BinsRequired: true, Bins: [A01, A02]);

    public static CreateLocation ShopLocation() => new(Id(), Shop, "Shop");

    /// <summary>The company and the pack, before items, locations and dimensions.</summary>
    public static Command[] Books() => [NewCompany(), ApplyPack()];

    /// <summary>Every given of the spec, each its own plan.</summary>
    public static Command[] Givens() =>
    [
        .. Books(),
        new ClosePeriod(Id(), new DateOnly(2026, 10, 1)),
        new CreateDimension(Id(), Dept, "Department"),
        new CreateDimensionValue(Id(), Dept, "SALES", "Sales"),
        new CreateDimensionValue(Id(), Dept, "OPS", "Operations"),
        Item(W, "Widget", "PCS"),
        Item(P, "Paint", "L", ItemTracking.Lot),
        Item(S, "Scanner", "PCS", ItemTracking.Serial),
        MainLocation(),
        ShopLocation(),
    ];

    /// <summary>A scenario with every given, then <paramref name="more"/>.</summary>
    public static Scenario Given(params Command[] more) => Scenario.For(TestModules()).GivenExecuted([.. Givens(), .. more]);

    /// <summary>A kernel with every given, then <paramref name="more"/>, each its own plan that must commit.</summary>
    public static InMemoryKernel NewKernel(params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(TestModules()));
        foreach (var command in Givens().Concat(more))
        {
            Run(kernel, command);
        }

        return kernel;
    }

    /// <summary>Executes one command as its own plan; fails the test unless it commits.</summary>
    public static ExecutionResult Run(InMemoryKernel kernel, Command command, CommandContext? context = null)
    {
        var result = kernel.Execute(context ?? TestContexts.Default, CommandPlan.Of(command));
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
        return result;
    }

    /// <summary>Executes one command; fails the test unless it is refused, and checks a refusal wrote nothing.</summary>
    public static ExecutionResult Refuse(InMemoryKernel kernel, Command command, CommandContext? context = null)
    {
        var log = kernel.Log.Count;
        var journal = kernel.Journal.Count;
        var st = kernel.LastSequence(Company, Series);
        var result = kernel.Execute(context ?? TestContexts.Default, CommandPlan.Of(command));
        Assert.False(result.Committed, $"{ContractNameAttribute.Of(command.GetType())} must be refused, but it committed.");
        Assert.Equal((log, journal, st), (kernel.Log.Count, kernel.Journal.Count, kernel.LastSequence(Company, Series)));
        return result;
    }

    /// <summary>The one error with this code.</summary>
    public static TypedError Error(ExecutionResult result, string code) =>
        Assert.Single(result.Errors, e => e.Code == code);

    /// <summary>The one error with this code and field.</summary>
    public static TypedError Error(ExecutionResult result, string code, string field) =>
        Assert.Single(result.Errors, e => e.Code == code && e.Field == field);

    /// <summary>An error argument read as a number (args are invariant text; "6" and "6.000000" are the same quantity).</summary>
    public static decimal NumberArg(TypedError error, string name)
    {
        Assert.NotNull(error.Args);
        Assert.True(error.Args.ContainsKey(name), $"{error.Code} has no arg '{name}': {Json(error.Args)}");
        return Dec(error.Args[name]);
    }

    public static string Arg(TypedError error, string name)
    {
        Assert.NotNull(error.Args);
        Assert.True(error.Args.ContainsKey(name), $"{error.Code} has no arg '{name}': {Json(error.Args)}");
        return error.Args[name];
    }

    public static string Json(object? value) => KernelJson.Canonical(value);

    // --- commands -----------------------------------------------------------------------------------------------------

    public static StockReceiptLine RLine(
        string item,
        decimal quantity,
        decimal? unitCost,
        string? bin = null,
        string? lot = null,
        DateOnly? lotExpiry = null,
        IReadOnlyList<string>? serials = null,
        string? offset = null,
        IReadOnlyList<DimensionValueRef>? dimensions = null) =>
        new(item, quantity, unitCost, bin, lot, lotExpiry, serials, offset, dimensions);

    public static StockIssueLine ILine(
        string item,
        decimal quantity,
        string? bin = null,
        string? lot = null,
        IReadOnlyList<string>? serials = null,
        string? offset = null,
        IReadOnlyList<DimensionValueRef>? dimensions = null) =>
        new(item, quantity, bin, lot, serials, offset, dimensions);

    public static PostStockReceipt Receipt(DateOnly date, string location, params StockReceiptLine[] lines) =>
        new(Id(), date, location, lines);

    public static PostStockReceipt OpeningReceipt(DateOnly date, string location, params StockReceiptLine[] lines) =>
        new(Id(), date, location, lines, Opening: true);

    public static PostStockIssue Issue(DateOnly date, string location, params StockIssueLine[] lines) =>
        new(Id(), date, location, lines);

    public static ReverseStockDocument Reverse(string documentNo, DateOnly date) => new(Id(), documentNo, date);

    public static IReadOnlyList<DimensionValueRef> DeptOf(string value) => [new DimensionValueRef(Dept, value)];

    // --- spec givens as commands -------------------------------------------------------------------------------------

    /// <summary>INV20: ST-1, 2 Nov at MAIN, W 10 × 12.50 into A-01.</summary>
    public static PostStockReceipt Inv20() => Receipt(Nov(2), Main, RLine(W, 10m, 12.50m, A01));

    /// <summary>INV21 (G4): ST-1, 2 Nov at MAIN, W 10 × 12.50 A-01 and W 5 × 13.10 A-02, both against 2900.</summary>
    public static PostStockReceipt Inv21() =>
        Receipt(Nov(2), Main, RLine(W, 10m, 12.50m, A01, offset: OpeningBalances), RLine(W, 5m, 13.10m, A02, offset: OpeningBalances));

    /// <summary>INV35: ST-2, 5 Nov at MAIN, W 4 from A-01.</summary>
    public static PostStockIssue Inv35() => Issue(Nov(5), Main, ILine(W, 4m, A01));

    /// <summary>INV22: 2 Nov at SHOP, W 3 × 3.333333 (10.00).</summary>
    public static PostStockReceipt Inv22() => Receipt(Nov(2), Shop, RLine(W, 3m, 3.333333m));

    /// <summary>INV24: 2 Nov at SHOP, P 20 × 4.20, lot L-1, expiry 2027-06-30.</summary>
    public static PostStockReceipt Inv24() => Receipt(Nov(2), Shop, RLine(P, 20m, 4.20m, lot: "L-1", lotExpiry: new DateOnly(2027, 6, 30)));

    /// <summary>INV26: 2 Nov at MAIN, S 2 × 350.00 into A-02, serials SN-1 and SN-2.</summary>
    public static PostStockReceipt Inv26() => Receipt(Nov(2), Main, RLine(S, 2m, 350.00m, A02, serials: ["SN-1", "SN-2"]));

    // --- reading -----------------------------------------------------------------------------------------------------

    public static StockState? Stock(InMemoryKernel kernel, string item, string location) =>
        kernel.State<StockState>(InventoryStreams.Stock(Company, item, location));

    /// <summary>The quantity and value of an item and location; (0, 0) before it moved.</summary>
    public static (decimal Quantity, decimal Value) Position(InMemoryKernel kernel, string item, string location) =>
        Stock(kernel, item, location) is { } s ? (s.Quantity, s.Value) : (0m, 0m);

    /// <summary>The quantity of one bucket (bin, lot); 0 when the bucket is not there.</summary>
    public static decimal Bucket(InMemoryKernel kernel, string item, string location, string? bin, string? lot = null) =>
        Stock(kernel, item, location)?.Buckets.Where(b => b.Bin == bin && b.Lot == lot).Sum(b => b.Quantity) ?? 0m;

    public static StockMovementRow? Movement(InMemoryKernel kernel, string item, string location, long version) =>
        kernel.State<StockMovementRow>(InventoryStreams.Movement(Company, item, location, version));

    public static StockSerialState? Serial(InMemoryKernel kernel, string item, string serial) =>
        kernel.State<StockSerialState>(InventoryStreams.Serial(Company, item, serial));

    /// <summary>The committed entries with this document number, oldest first (a reversal keeps the number).</summary>
    public static PostedEntry[] Entries(InMemoryKernel kernel, string documentNo) =>
        [.. kernel.Journal.Where(e => e.Entry.DocumentNo == documentNo).OrderBy(e => e.Sequence)];

    /// <summary>A line as (account, amount, stock reference) for order-insensitive comparison.</summary>
    public static (string Account, decimal Amount, string? Stock) L(string account, decimal amount, string? item = null, string? location = null) =>
        (account, amount, item is null ? null : item + "/" + location);

    /// <summary>The lines of an entry as (account, amount, "item/location" or null), sorted.</summary>
    public static (string Account, decimal Amount, string? Stock)[] Lines(JournalEntry entry) =>
        Sorted(entry.Lines.Select(l => (l.Account, l.Amount.Amount, l.Stock is { } s ? s.Item + "/" + s.Location : null)));

    public static (string Account, decimal Amount, string? Stock)[] Sorted(IEnumerable<(string Account, decimal Amount, string? Stock)> lines) =>
        [.. lines.OrderBy(l => l.Account, StringComparer.Ordinal).ThenBy(l => l.Amount).ThenBy(l => l.Stock, StringComparer.Ordinal)];

    /// <summary>Fails unless the entry has exactly these lines, in any order.</summary>
    public static void AssertLines(JournalEntry entry, params (string Account, decimal Amount, string? Stock)[] expected) =>
        Assert.Equal(Sorted(expected), Lines(entry));

    /// <summary>The balance of an account over every committed entry (primary ledger).</summary>
    public static decimal Balance(InMemoryKernel kernel, string account) =>
        kernel.Journal.SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && l.Account == account).Sum(l => l.Amount.Amount);

    /// <summary>The sum of the inventory account's lines with this stock reference.</summary>
    public static decimal StockBalance(InMemoryKernel kernel, string item, string location, string account = InventoryAccount) =>
        kernel.Journal.SelectMany(e => e.Entry.Lines)
            .Where(l => l.Ledger is null && l.Account == account && l.Stock == new StockRef(item, location))
            .Sum(l => l.Amount.Amount);

    /// <summary>The events of a type the plan emitted.</summary>
    public static T[] Emitted<T>(ExecutionResult result)
        where T : Event => [.. result.Events.Select(e => e.Event).OfType<T>()];

    // --- read surface ------------------------------------------------------------------------------------------------

    public static ReadScope Scope(InMemoryKernel kernel, IStateStore? store = null) =>
        new(TestContexts.Default.Tenant, Company, store ?? kernel, kernel, kernel.Explainer());

    /// <summary>Every row of a query, page by page, each page within the O(page) bound.</summary>
    public static Task<List<TRow>> All<TRow>(InMemoryKernel kernel, string query, IReadOnlyDictionary<string, string>? filters = null, int limit = 50) =>
        PagedReadProbe.AllAsync<TRow>(kernel, query, filters, limit, Ct);

    public static async Task<QueryPage> Page(InMemoryKernel kernel, string query, IReadOnlyDictionary<string, string>? filters, string? after, int limit) =>
        await Assert.Single(kernel.Catalog.Queries, q => q.Name == query)
            .Read(Scope(kernel), new QueryRequest(filters ?? new Dictionary<string, string>(), after, limit), Ct);

    public static async Task<TView> View<TView>(InMemoryKernel kernel, string entity, string id)
    {
        var record = Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == entity);
        var snapshot = await record.Read(Scope(kernel), id, Ct);
        Assert.NotNull(snapshot);
        return Assert.IsType<TView>(snapshot.Values);
    }

    public static async Task<IReadOnlyList<LookupOption>> Lookup(InMemoryKernel kernel, string entity, string text, IReadOnlyDictionary<string, string>? filters = null) =>
        await Assert.Single(kernel.Catalog.Lookups, l => l.Entity == entity)
            .SearchAsync(Scope(kernel), new LookupRequest(text, LookupDefinition.DefaultLimit, filters ?? new Dictionary<string, string>()), Ct);

    public static Dictionary<string, string> Filter(params (string Key, string Value)[] filters) =>
        filters.ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);
}
