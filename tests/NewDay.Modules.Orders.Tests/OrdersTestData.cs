using System.Globalization;
using System.Runtime.CompilerServices;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Ledger;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Orders.Tests;

/// <summary>
/// The givens of docs/specs/orders.md: company "Demo OÜ" in EUR with the Estonian pack (inventory GOODS → 1500 / 4000,
/// the pack's order accounts 2110 and 1510), October closed, dimension DEPT (SALES, OPS), items W (WIDGET), P (PAINT,
/// lot) and S (SCANNER, serial), all GOODS and average, locations MAIN (bins A-01, A-02) and SHOP (no bins); accounts
/// 4010 (COGS) and 4020 (price difference) and the order posting setup GOODS → 2110 / 1510 / 4010 / 4020, so that every
/// line of a scenario can be seen; vendors V1 "Tarnija OÜ" (domestic) and V2 "Supplier Inc" (invoices in USD), and USD
/// at 0.900000 EUR from 10 Nov and 0.920000 from 20 Nov. Every command runs in <see cref="TestContexts.Default"/>.
/// </summary>
public static class OrdersTestData
{
    public static readonly CompanyId Company = TestContexts.Default.Company;

    public static readonly Currency Eur = new("EUR", 2);

    public static readonly Currency UsdCurrency = new("USD", 2);

    public const string W = "WIDGET";
    public const string P = "PAINT";
    public const string S = "SCANNER";
    public const string Main = "MAIN";
    public const string Shop = "SHOP";
    public const string A01 = "A-01";
    public const string A02 = "A-02";

    public const string Goods = "GOODS";
    public const string Dept = "DEPT";
    public const string Usd = "USD";

    /// <summary>Inventory (Varud), no direct posting.</summary>
    public const string InventoryAccount = "1500";

    /// <summary>The inventory adjustment account of GOODS (Kaubad, materjal ja teenused).</summary>
    public const string Adjustment = "4000";

    /// <summary>Goods received not invoiced (Saabunud arveteta kaubad), no direct posting, from the pack.</summary>
    public const string Grni = "2110";

    /// <summary>Shipped not invoiced (Lähetatud arveteta kaubad), no direct posting, from the pack.</summary>
    public const string Sni = "1510";

    /// <summary>COGS in the scenarios (the pack's default is 4000).</summary>
    public const string Cogs = "4010";

    /// <summary>Price difference in the scenarios (the pack's default is 4000).</summary>
    public const string PriceDifference = "4020";

    public const string Payables = "2100";
    public const string VatDeductible = "1310";
    public const string OtherExpense = "4100";
    public const string OpeningBalances = "2900";

    public const string GrniName = "Saabunud arveteta kaubad";
    public const string SniName = "Lähetatud arveteta kaubad";

    public const string OrderSeries = "PO";
    public const string ReceiptSeries = "GR";
    public const string InvoiceSeries = "PI";

    public static readonly Guid V1 = new("00000000-0000-4000-8000-0000000000a1");
    public static readonly Guid V2 = new("00000000-0000-4000-8000-0000000000a2");
    public const string V1Name = "Tarnija OÜ";
    public const string V2Name = "Supplier Inc";

    public static PartyRef Party(Guid vendor) => PurchaseStreams.Party(vendor);

    public static DateOnly Nov(int day) => new(2026, 11, day);

    public static readonly DateOnly Oct31 = new(2026, 10, 31);

    public static Guid Id() => Guid.NewGuid();

    public static decimal Dec(string text) => decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture);

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static string Json(object? value) => KernelJson.Canonical(value);

    /// <summary>
    /// A property test's sample for CsCheck's failure message: the value tuple's items, each as canonical JSON. The tuple
    /// itself serializes as "{}" (its items are fields), so a failure showed its seed but not its sample (#591).
    /// </summary>
    public static string Print(ITuple sample) =>
        "(" + string.Join(", ", Enumerable.Range(0, sample.Length).Select(i => Json(sample[i]))) + ")";

    /// <summary>
    /// The modules, in hook order: finance, ledger, payments with its purchase side (as the shipped distribution loads
    /// them), purchasing, sales, inventory, orders, the packs.
    /// </summary>
    public static IModule[] TestModules() =>
    [
        new FinanceModule(), new LedgerModule(), new PaymentsModule(), new PurchasePaymentsModule(), new PurchasingModule(), new SalesModule(),
        new InventoryModule(), new OrdersModule(), new EuLocalizationModule(), new EstonianLocalizationModule(),
    ];

    /// <summary>The same company without the Orders module (OR63).</summary>
    public static IModule[] ModulesWithoutOrders() => [.. TestModules().Where(m => m is not OrdersModule)];

    public static CreateCompany NewCompany() => new(Id(), Company.Value, "Demo OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1));

    public static ApplyCountryPack ApplyPack() => new(Id(), EstonianLocalizationModule.PackCode);

    public static CreateItem Item(string no, string description, string unit, ItemTracking tracking = ItemTracking.None, string group = Goods) =>
        new(Id(), no, description, unit, group, tracking);

    public static CreateVendor Vendor(Guid id, string name) =>
        new(Id(), id, name, EstonianPostingGroups.Domestic, 14, VatTreatment: PartyVatTreatment.Domestic);

    public static SetOrderPostingSetup Setup(string group, string grni, string sni, string cogs, string priceDifference) =>
        new(Id(), group, grni, sni, cogs, priceDifference);

    /// <summary>The company, the pack, periods, dimensions, items and locations: the inventory givens.</summary>
    public static Command[] Books() =>
    [
        NewCompany(),
        ApplyPack(),
        new ClosePeriod(Id(), new DateOnly(2026, 10, 1)),
        new CreateDimension(Id(), Dept, "Department"),
        new CreateDimensionValue(Id(), Dept, "SALES", "Sales"),
        new CreateDimensionValue(Id(), Dept, "OPS", "Operations"),
        Item(W, "Widget", "PCS"),
        Item(P, "Paint", "L", ItemTracking.Lot),
        Item(S, "Scanner", "PCS", ItemTracking.Serial),
        new CreateLocation(Id(), Main, "Main warehouse", BinsRequired: true, Bins: [A01, A02]),
        new CreateLocation(Id(), Shop, "Shop"),
        new CreateAccount(Id(), Cogs, "Müüdud kaupade kulu", AccountCategory.Expense),
        new CreateAccount(Id(), PriceDifference, "Hinnavahed", AccountCategory.Expense),
        Vendor(V1, V1Name),
        Vendor(V2, V2Name),
        new CreateCurrency(Id(), Usd, "US dollar", 2),
        new SetExchangeRate(Id(), Usd, Nov(10), 0.900000m),
        new SetExchangeRate(Id(), Usd, Nov(20), 0.920000m),
    ];

    /// <summary>Every given of the spec, the order posting setup GOODS included.</summary>
    public static Command[] Givens() => [.. Books(), Setup(Goods, Grni, Sni, Cogs, PriceDifference)];

    public static InMemoryKernel EmptyKernel(IModule[]? modules = null) => new(ModuleCatalog.Build(modules ?? TestModules()));

    /// <summary>A kernel with every given, then <paramref name="more"/>, each its own plan that must commit.</summary>
    public static InMemoryKernel NewKernel(params Command[] more)
    {
        var kernel = EmptyKernel();
        foreach (var command in Givens().Concat(more))
        {
            Run(kernel, command);
        }

        return kernel;
    }

    /// <summary>A kernel with the books but no order posting setup of the scenarios' own (the pack's GOODS row may exist).</summary>
    public static InMemoryKernel BooksKernel(params Command[] more)
    {
        var kernel = EmptyKernel();
        foreach (var command in Books().Concat(more))
        {
            Run(kernel, command);
        }

        return kernel;
    }

    /// <summary>A scenario (simulate, then execute, compared) with every given, then <paramref name="more"/>.</summary>
    public static Scenario Given(params Command[] more) => Scenario.For(TestModules()).GivenExecuted([.. Givens(), .. more]);

    /// <summary>Executes one command as its own plan; fails the test unless it commits.</summary>
    public static ExecutionResult Run(InMemoryKernel kernel, Command command, CommandContext? context = null)
    {
        var result = kernel.Execute(context ?? TestContexts.Default, CommandPlan.Of(command));
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
        return result;
    }

    /// <summary>Simulates, then executes one command; fails unless both agree and it commits (design rule 3).</summary>
    public static ExecutionResult RunSimulated(InMemoryKernel kernel, Command command)
    {
        var before = kernel.Log.Count;
        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
        Assert.Equal(before, kernel.Log.Count);
        var executed = Run(kernel, command);
        Assert.Equal(Describe(simulated), Describe(executed));
        return executed;
    }

    /// <summary>What simulate and execute must agree on: events, entries, numbers, errors.</summary>
    public static string Describe(ExecutionResult result) => Json(new
    {
        events = result.Events.Select(e => new { stream = e.Stream.ToString(), e.Event }),
        entries = result.JournalEntries,
        numbers = result.Numbers.Select(n => n.Value),
        errors = result.Errors,
    });

    /// <summary>Executes one command; fails unless it is refused, and checks the refusal wrote nothing and drew no number.</summary>
    public static ExecutionResult Refuse(InMemoryKernel kernel, Command command, CommandContext? context = null)
    {
        var log = kernel.Log.Count;
        var journal = kernel.Journal.Count;
        var series = SeriesState(kernel);
        var result = kernel.Execute(context ?? TestContexts.Default, CommandPlan.Of(command));
        Assert.False(result.Committed, $"{ContractNameAttribute.Of(command.GetType())} must be refused, but it committed.");
        Assert.Equal((log, journal, series), (kernel.Log.Count, kernel.Journal.Count, SeriesState(kernel)));
        return result;
    }

    private static string SeriesState(InMemoryKernel kernel) =>
        // O2 adds the sales order, shipment, sales invoice and sales credit memo series, O3 the return series (PRT, SRT):
        // a refusal draws none of them.
        string.Join(",", new[] { OrderSeries, ReceiptSeries, InvoiceSeries, "PC", "ST", "SO", "SH", "SI", "SC", "PRT", "SRT" }.Select(s => kernel.LastSequence(Company, s).ToString(CultureInfo.InvariantCulture)));

    public static TypedError Error(ExecutionResult result, string code) =>
        Assert.Single(result.Errors, e => e.Code == code);

    public static TypedError Error(ExecutionResult result, string code, string field) =>
        Assert.Single(result.Errors, e => e.Code == code && e.Field == field);

    public static decimal NumberArg(TypedError error, string name) => Dec(Arg(error, name));

    public static string Arg(TypedError error, string name)
    {
        Assert.NotNull(error.Args);
        Assert.True(error.Args.ContainsKey(name), $"{error.Code} has no arg '{name}': {Json(error.Args)}");
        return error.Args[name];
    }

    /// <summary>The one number a plan drew.</summary>
    public static string No(ExecutionResult result) => Assert.Single(result.Numbers).Value;

    public static T[] Emitted<T>(ExecutionResult result)
        where T : Event => [.. result.Events.Select(e => e.Event).OfType<T>()];

    public static IReadOnlyList<DimensionValueRef> DeptOf(string value) => [new DimensionValueRef(Dept, value)];

    // --- commands --------------------------------------------------------------------------------------------------

    public static PurchaseOrderLineInput PoLine(
        string item,
        decimal quantity,
        decimal? unitPrice,
        string? location = null,
        IReadOnlyList<DimensionValueRef>? dimensions = null,
        int? lineNo = null,
        string? description = null,
        DateOnly? expectedDate = null) =>
        new(item, quantity, unitPrice, location, description, expectedDate, dimensions, lineNo);

    public static CreatePurchaseOrder CreatePo(Guid vendor, DateOnly date, string location, params PurchaseOrderLineInput[] lines) =>
        new(Id(), vendor, date, location, lines);

    public static CreatePurchaseOrder CreatePoIn(string currency, Guid vendor, DateOnly date, string location, params PurchaseOrderLineInput[] lines) =>
        new(Id(), vendor, date, location, lines, Currency: currency);

    public static IssuePurchaseOrder Issue(string orderNo) => new(Id(), orderNo);

    public static ChangePurchaseOrder Change(string orderNo, params PurchaseOrderLineInput[] lines) => new(Id(), orderNo, lines);

    public static PurchaseReceiptLineInput RcLine(int orderLineNo, decimal quantity, string? bin = null, string? lot = null, DateOnly? lotExpiry = null, IReadOnlyList<string>? serials = null) =>
        new(orderLineNo, quantity, bin, lot, lotExpiry, serials);

    public static PostPurchaseReceipt Receive(string orderNo, DateOnly date, params PurchaseReceiptLineInput[] lines) =>
        new(Id(), orderNo, date, lines);

    public static ReversePurchaseReceipt ReverseReceipt(string receiptNo, DateOnly date) => new(Id(), receiptNo, date);

    /// <summary>A matched invoice line: no account, the receipt line named.</summary>
    public static PurchaseLine Matched(string receiptNo, int receiptLineNo, decimal quantity, decimal unitPrice, string description = "Widget") =>
        new(description, quantity, unitPrice, Account: null, ReceiptNo: receiptNo, ReceiptLineNo: receiptLineNo);

    public static PurchaseLine Unmatched(string description, decimal quantity, decimal unitPrice, string? account, string? taxCategory = EstonianTaxCategories.Standard) =>
        new(description, quantity, unitPrice, account, taxCategory);

    public static PostPurchaseInvoice Invoice(Guid vendor, string vendorInvoiceNo, DateOnly date, params PurchaseLine[] lines) =>
        new(Id(), vendor, vendorInvoiceNo, date, date, lines);

    public static PostPurchaseInvoice InvoiceIn(string currency, Guid vendor, string vendorInvoiceNo, DateOnly date, params PurchaseLine[] lines) =>
        new(Id(), vendor, vendorInvoiceNo, date, date, lines, Currency: currency);

    public static PostPurchaseCreditMemo CreditMemo(string invoiceNo, DateOnly date) => new(Id(), invoiceNo, date);

    public static ReversePurchaseCreditMemo ReverseCreditMemo(string creditMemoNo, DateOnly date) => new(Id(), creditMemoNo, date);

    public static StockIssueLine IssueLine(string item, decimal quantity, string? bin = null) => new(item, quantity, bin);

    public static PostStockIssue StockIssue(DateOnly date, string location, params StockIssueLine[] lines) => new(Id(), date, location, lines);

    // --- the spec's givens as commands -----------------------------------------------------------------------------

    /// <summary>OR10: 1 Nov, V1, MAIN, line 1 W 10 × 12.50, line 2 W 4 × 10.00 at SHOP with DEPT OPS. Gives PO-1.</summary>
    public static CreatePurchaseOrder Or10() =>
        CreatePo(V1, Nov(1), Main, PoLine(W, 10m, 12.50m), PoLine(W, 4m, 10.00m, Shop, DeptOf("OPS")));

    /// <summary>G-PO: OR10, then issued. PO-1, issued, version 2.</summary>
    public static Command[] GPo() => [Or10(), Issue("PO-1")];

    /// <summary>OR30: 2 Nov, PO-1, delivery note DN-501, line 1 W 6 into A-01. Gives GR-1.</summary>
    public static PostPurchaseReceipt Or30() =>
        new(Id(), "PO-1", Nov(2), [RcLine(1, 6m, A01)], VendorDeliveryNote: "DN-501");

    /// <summary>OR31: 4 Nov, PO-1, line 1 W 4 into A-02 and line 2 W 4 at SHOP. Gives GR-2.</summary>
    public static PostPurchaseReceipt Or31() => Receive("PO-1", Nov(4), RcLine(1, 4m, A02), RcLine(2, 4m));

    /// <summary>G-PR: G-PO, OR30, OR31. W/MAIN 10 / 125.00, W/SHOP 4 / 40.00, GRNI −165.00.</summary>
    public static Command[] GPr() => [.. GPo(), Or30(), Or31()];

    /// <summary>OR50: PI-1 on 5 Nov, V1 "A-77", line 1 matched to GR-1 line 1, W 6 × 13.00.</summary>
    public static PostPurchaseInvoice Or50(DateOnly? date = null) => Invoice(V1, "A-77", date ?? Nov(5), Matched("GR-1", 1, 6m, 13.00m));

    /// <summary>OR36's order: PO in USD for V2 at SHOP, W 10 × 3.00 USD, then issued (its number is the next PO).</summary>
    public static CreatePurchaseOrder UsdOrder() => CreatePoIn(Usd, V2, Nov(1), Shop, PoLine(W, 10m, 3.00m));

    // --- reading -----------------------------------------------------------------------------------------------------

    public static StockState? Stock(InMemoryKernel kernel, string item, string location) =>
        kernel.State<StockState>(InventoryStreams.Stock(Company, item, location));

    public static (decimal Quantity, decimal Value) Position(InMemoryKernel kernel, string item, string location) =>
        Stock(kernel, item, location) is { } s ? (s.Quantity, s.Value) : (0m, 0m);

    public static StockMovementRow? Movement(InMemoryKernel kernel, string item, string location, long version) =>
        kernel.State<StockMovementRow>(InventoryStreams.Movement(Company, item, location, version));

    public static long StockVersion(InMemoryKernel kernel, string item, string location) =>
        kernel.Load(InventoryStreams.Stock(Company, item, location)).Version;

    public static PostedEntry[] Entries(InMemoryKernel kernel, string documentNo) =>
        [.. kernel.Journal.Where(e => e.Entry.DocumentNo == documentNo).OrderBy(e => e.Sequence)];

    public static IEnumerable<JournalLine> PrimaryLines(InMemoryKernel kernel) =>
        kernel.Journal.SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null);

    /// <summary>The balance of an account over every committed entry.</summary>
    public static decimal Balance(InMemoryKernel kernel, string account) =>
        PrimaryLines(kernel).Where(l => l.Account == account).Sum(l => l.Amount.Amount);

    /// <summary>The balance of an account for one party.</summary>
    public static decimal Balance(InMemoryKernel kernel, string account, PartyRef party) =>
        PrimaryLines(kernel).Where(l => l.Account == account && l.Party == party).Sum(l => l.Amount.Amount);

    /// <summary>The balance of an account as of a date.</summary>
    public static decimal BalanceAsOf(InMemoryKernel kernel, string account, DateOnly date) =>
        kernel.Journal.Where(e => e.Entry.PostingDate <= date).SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && l.Account == account).Sum(l => l.Amount.Amount);

    /// <summary>The inventory lines with this stock reference.</summary>
    public static decimal StockBalance(InMemoryKernel kernel, string item, string location) =>
        PrimaryLines(kernel).Where(l => l.Account == InventoryAccount && l.Stock == new StockRef(item, location)).Sum(l => l.Amount.Amount);

    /// <summary>A line as (account, amount, "item/location" or null).</summary>
    public static (string Account, decimal Amount, string? Stock) L(string account, decimal amount, string? item = null, string? location = null) =>
        (account, amount, item is null ? null : item + "/" + location);

    public static (string Account, decimal Amount, string? Stock)[] Sorted(IEnumerable<(string Account, decimal Amount, string? Stock)> lines) =>
        [.. lines.OrderBy(l => l.Account, StringComparer.Ordinal).ThenBy(l => l.Amount).ThenBy(l => l.Stock, StringComparer.Ordinal)];

    public static (string Account, decimal Amount, string? Stock)[] Lines(JournalEntry entry) =>
        Sorted(entry.Lines.Where(l => l.Ledger is null).Select(l => (l.Account, l.Amount.Amount, l.Stock?.ToString())));

    public static void AssertLines(JournalEntry entry, params (string Account, decimal Amount, string? Stock)[] expected) =>
        Assert.Equal(Sorted(expected), Lines(entry));

    /// <summary>
    /// The net per (account, stock reference) over every entry with this document number and posting date, zero sums left
    /// out. A document's lines may come in one entry or several (the Purchasing entry and the Orders contributor's): the
    /// spec fixes what is posted, not how it is split.
    /// </summary>
    public static (string Account, decimal Amount, string? Stock)[] Net(InMemoryKernel kernel, string documentNo, DateOnly? date = null) =>
        Sorted(Entries(kernel, documentNo)
            .Where(e => date is null || e.Entry.PostingDate == date)
            .SelectMany(e => e.Entry.Lines.Where(l => l.Ledger is null))
            .GroupBy(l => (l.Account, Stock: l.Stock?.ToString()))
            .Select(g => (g.Key.Account, g.Sum(l => l.Amount.Amount), g.Key.Stock))
            .Where(x => x.Item2 != 0m));

    /// <summary>The net per (account, stock reference) of every entry posted on a date, whatever its document number.</summary>
    public static (string Account, decimal Amount, string? Stock)[] NetOn(InMemoryKernel kernel, DateOnly date, long afterSequence = 0) =>
        Sorted(kernel.Journal
            .Where(e => e.Entry.PostingDate == date && e.Sequence > afterSequence)
            .SelectMany(e => e.Entry.Lines.Where(l => l.Ledger is null))
            .GroupBy(l => (l.Account, Stock: l.Stock?.ToString()))
            .Select(g => (g.Key.Account, g.Sum(l => l.Amount.Amount), g.Key.Stock))
            .Where(x => x.Item2 != 0m));

    public static long LastEntrySequence(InMemoryKernel kernel) => kernel.Journal.Count == 0 ? 0 : kernel.Journal.Max(e => e.Sequence);

    public static void AssertNet(InMemoryKernel kernel, string documentNo, DateOnly? date, params (string Account, decimal Amount, string? Stock)[] expected) =>
        Assert.Equal(Sorted(expected), Net(kernel, documentNo, date));

    // --- read surface --------------------------------------------------------------------------------------------------

    public static ReadScope Scope(InMemoryKernel kernel, IStateStore? store = null) =>
        new(TestContexts.Default.Tenant, Company, store ?? kernel, kernel, kernel.Explainer());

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

    public static Task<PurchaseOrderView> OrderView(InMemoryKernel kernel, string no) => View<PurchaseOrderView>(kernel, OrderReadNames.PurchaseOrder, no);

    public static Task<PurchaseReceiptView> ReceiptView(InMemoryKernel kernel, string no) => View<PurchaseReceiptView>(kernel, OrderReadNames.PurchaseReceipt, no);

    public static Task<List<ReceivedNotInvoicedRow>> NotInvoiced(InMemoryKernel kernel, IReadOnlyDictionary<string, string>? filters = null) =>
        All<ReceivedNotInvoicedRow>(kernel, OrderReadNames.ReceivedNotInvoiced, filters);

    public static Dictionary<string, string> Filter(params (string Key, string Value)[] filters) =>
        filters.ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);

    public static async Task<IReadOnlyList<AccountUse>> AccountUses(InMemoryKernel kernel) =>
        await kernel.ReadCommittedAsync(TestContexts.Default, r => r.Provide(FinanceSlots.AccountUses, Company), Ct);
}
