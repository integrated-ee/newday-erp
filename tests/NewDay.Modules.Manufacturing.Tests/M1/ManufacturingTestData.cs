using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Ledger;
using NewDay.Modules.Orders;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// The givens of docs/specs/manufacturing.md ("Givens"), as far as increment M1 reaches them: company "Demo OÜ" in EUR
/// with the Estonian pack (from version 17: 1520, 1530, 4030, 4040, 4050, 4060, 4070, 4400, the PRODUCTS group and setups,
/// series MO, MP and SV), October 2026 closed, locations PLANT, SUB-V3 and SHOP, the scenario accounts (4010 COGS, 4020
/// price difference, 4051–4059 variances and cost difference, 4410 applied labour, 4420 applied machine, 4430 overhead
/// absorption, 4440 abnormal loss), the items of the spec's table and W (WIDGET, average) of the inventory givens,
/// vendors V1 and V3, customer C1, the work centers, overhead rules, BOMs and routings (certified V1 from 1 Oct), and
/// cost version STD-2026 rolled and activated on 1 Nov.
/// <para>
/// G-STOCK is posted with purchase receipts (GR-1 B, GR-2 and GR-3 R) and stock receipts (SW, STEEL); CTRL's GR-4 is left
/// out (specific costing is M2). G-MO1 is M2 (production orders): where an M1 scenario needs its stock effects, the
/// stand-in <see cref="GMo1StandIn"/> issues B 42 on 3 Nov (B/PLANT 58 / 232.00, as MP-1 leaves it) and receives T 10 lot
/// T-1 on 5 Nov without a unit cost (T/PLANT 10 / 674.70 = round(10 × 67.47), as MP-3 leaves it).
/// </para>
/// <para>Which spec rows the M1 tests cover and which are deferred, and why: SIGNATURES.md ("Scope") in this project.</para>
/// </summary>
public static class ManufacturingTestData
{
    public static readonly CompanyId Company = TestContexts.Default.Company;

    // --- items (spec table) ---------------------------------------------------------------------------------------------
    public const string B = "BOARD";
    public const string Sw = "SCREW";
    public const string R = "RESIN";
    public const string T = "TABLE";
    public const string K = "KIT";
    public const string Tp = "TABLE-P";
    public const string Steel = "STEEL";
    public const string Ctrl = "CONTROLLER";
    public const string M = "MACHINE";
    public const string Ms = "MACHINE-S";
    public const string Nut = "NUT";

    /// <summary>W of the inventory givens: GOODS, average.</summary>
    public const string W = "WIDGET";

    // --- locations ------------------------------------------------------------------------------------------------------
    public const string Plant = "PLANT";
    public const string SubV3 = "SUB-V3";
    public const string Shop = "SHOP";

    // --- groups ---------------------------------------------------------------------------------------------------------
    public const string Goods = "GOODS";
    public const string Products = "PRODUCTS";

    // --- accounts -------------------------------------------------------------------------------------------------------
    public const string InventoryAccount = "1500";
    public const string FinishedGoods = "1530";
    public const string Wip = "1520";
    public const string Sni = "1510";
    public const string Grni = "2110";
    public const string Adjustment = "4000";
    public const string Cogs = "4010";
    public const string PriceDifference = "4020";
    public const string Ppv = "4040";
    public const string Revaluation = "4060";
    public const string MaterialUsage = "4051";
    public const string MaterialCost = "4052";
    public const string LabourRate = "4053";
    public const string LabourEfficiency = "4054";
    public const string MachineRate = "4055";
    public const string MachineEfficiency = "4056";
    public const string OverheadVariance = "4057";
    public const string SubcontractingVariance = "4058";
    public const string CostDifference = "4059";
    public const string AppliedLabour = "4410";
    public const string AppliedMachine = "4420";
    public const string OverheadAbsorption = "4430";
    public const string AbnormalLoss = "4440";

    // --- work centers, rules, versions ------------------------------------------------------------------------------------
    public const string Cnc = "CNC";
    public const string Assy = "ASSY";
    public const string Fit = "FIT";
    public const string Sort = "SORT";
    public const string Plane = "PLANE";
    public const string SubPaint = "SUBPAINT";
    public const string OhCnc = "OH-CNC";
    public const string MohT = "MOH-T";
    public const string V1Code = "V1";
    public const string Std2026 = "STD-2026";
    public const string Std2027 = "STD-2027";

    public const string SvSeries = "SV";

    // --- parties --------------------------------------------------------------------------------------------------------
    public static readonly Guid V1 = new("00000000-0000-4000-8000-0000000000a1");
    public static readonly Guid V3 = new("00000000-0000-4000-8000-0000000000a3");
    public static readonly Guid C1 = new("00000000-0000-4000-8000-0000000000c1");

    public static PartyRef Vendor(Guid id) => PurchaseStreams.Party(id);

    public static PartyRef Customer(Guid id) => SalesStreams.Party(id);

    public static DateOnly Oct(int day) => new(2026, 10, day);

    public static DateOnly Nov(int day) => new(2026, 11, day);

    public static DateOnly Dec(int day) => new(2026, 12, day);

    public static Guid Id() => Guid.NewGuid();

    public static decimal Num(string text) => decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture);

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// The next round of a loop that delivers to the cost workers what their own commits added, until nothing new is left. Fails after
    /// 100: workers that give each other work without end (#910) then fail their test, instead of running until the job is stopped.
    /// </summary>
    public static int NextRound(int round)
    {
        Assert.True(round < 100, "The cost workers do not come to rest: after 100 rounds their own commits still add events.");
        return round + 1;
    }

    public static string Json(object? value) => KernelJson.Canonical(value);

    /// <summary>round(x) at the accounting currency's 2 decimals, away from zero (Money.Round), computed independently.</summary>
    public static decimal Round2(decimal x) => Math.Round(x, 2, MidpointRounding.AwayFromZero);

    /// <summary>round6(x), away from zero.</summary>
    public static decimal Round6(decimal x) => Math.Round(x, 6, MidpointRounding.AwayFromZero);

    // --- modules --------------------------------------------------------------------------------------------------------

    /// <summary>The modules in hook order, as the shipped distribution loads them, with Manufacturing after Orders and the counters' member list.</summary>
    public static IModule[] TestModules() =>
    [
        new FinanceModule(), new LedgerModule(), new PaymentsModule(), new PurchasePaymentsModule(), new PurchasingModule(), new SalesModule(),
        new InventoryModule(), new OrdersModule(), new ManufacturingModule(), new EuLocalizationModule(), new EstonianLocalizationModule(), new Members(),
    ];

    /// <summary>A reseller's modules: no Manufacturing (decision 2: standard costing is Inventory's).</summary>
    public static IModule[] ModulesWithoutManufacturing() => [.. TestModules().Where(m => m is not ManufacturingModule)];

    public static InMemoryKernel EmptyKernel(IModule[]? modules = null) => new(ModuleCatalog.Build(modules ?? TestModules()));

    // --- the givens as commands -------------------------------------------------------------------------------------------

    public static CreateItem Item(string no, string description, string unit, string group, CostingMethod method, ItemTracking tracking = ItemTracking.None) =>
        new(Id(), no, description, unit, group, tracking, method);

    /// <summary>The company, the pack, periods, accounts, parties, locations, order setups and the items: no manufacturing data.</summary>
    public static Command[] Books() =>
    [
        new CreateCompany(Id(), Company.Value, "Demo OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)),
        new ApplyCountryPack(Id(), EstonianLocalizationModule.PackCode),
        new ClosePeriod(Id(), Oct(1)),
        // The spec's periods run from November 2026 to February 2027, so financial year 2027 is open (erratum E4).
        new OpenFiscalYear(Id(), new DateOnly(2027, 1, 1)),
        Account(Cogs, "Müüdud kaupade kulu"),
        Account(PriceDifference, "Hinnavahed"),
        Account(MaterialUsage, "Materjali kasutuse hälve"),
        Account(MaterialCost, "Materjali hinna hälve"),
        Account(LabourRate, "Tööjõu määra hälve"),
        Account(LabourEfficiency, "Tööjõu efektiivsuse hälve"),
        Account(MachineRate, "Masinatöö määra hälve"),
        Account(MachineEfficiency, "Masinatöö efektiivsuse hälve"),
        Account(OverheadVariance, "Üldkulude hälve"),
        Account(SubcontractingVariance, "Allhanke hälve"),
        Account(CostDifference, "Kuluvahe"),
        Account(AppliedLabour, "Kapitaliseeritud tööjõud"),
        Account(AppliedMachine, "Kapitaliseeritud masinatöö"),
        Account(OverheadAbsorption, "Kapitaliseeritud üldkulud"),
        Account(AbnormalLoss, "Ebatavalised kaod"),
        new CreateVendor(Id(), V1, "Tarnija OÜ", EstonianPostingGroups.Domestic, 14, VatTreatment: PartyVatTreatment.Domestic),
        new CreateVendor(Id(), V3, "Värvimine OÜ", EstonianPostingGroups.Domestic, 14, VatTreatment: PartyVatTreatment.Domestic),
        new CreateCustomer(Id(), C1, "Klient AS", EstonianPostingGroups.Domestic, 14, "10000001", null, "Klient AS, Tallinn", PartyVatTreatment.Domestic),
        // The spec's givens table (Inventory GOODS and PRODUCTS: adjustment 4000, PPV 4040, revaluation 4060, no
        // productionConsumptionAccount). From EE pack v18 (M2) the pack sets PRODUCTS adjustment and revaluation to 4080
        // and GOODS productionConsumptionAccount 4000; the givens set the test chart's values explicitly (#151).
        new SetInventoryPostingSetup(Id(), Goods, InventoryAccount, Adjustment, Ppv, Revaluation),
        new SetInventoryPostingSetup(Id(), Products, FinishedGoods, Adjustment, Ppv, Revaluation),
        new SetOrderPostingSetup(Id(), Goods, Grni, Sni, Cogs, PriceDifference),
        new SetOrderPostingSetup(Id(), Products, Grni, Sni, Cogs, PriceDifference),
        new SetGeneralPostingSetup(Id(), EstonianPostingGroups.Domestic, Products, EstonianAccounts.Revenue, EstonianAccounts.Purchases),
        new CreateLocation(Id(), Plant, "Plant"),
        new CreateLocation(Id(), SubV3, "At Värvimine"),
        new CreateLocation(Id(), Shop, "Shop"),
        Item(W, "Widget", "PCS", Goods, CostingMethod.Average),
        Item(B, "Board", "PCS", Goods, CostingMethod.Standard),
        Item(Sw, "Screw", "PCS", Goods, CostingMethod.Average),
        Item(R, "Resin", "KG", Goods, CostingMethod.Fifo, ItemTracking.Lot),
        Item(T, "Table", "PCS", Products, CostingMethod.Standard, ItemTracking.Lot),
        Item(K, "Kit", "PCS", Products, CostingMethod.Fifo),
        Item(Tp, "Table, painted", "PCS", Products, CostingMethod.Standard, ItemTracking.Lot),
        Item(Steel, "Steel", "M", Goods, CostingMethod.Average),
        Item(Ctrl, "Controller", "PCS", Goods, CostingMethod.Specific, ItemTracking.Serial),
        Item(M, "Machine", "PCS", Products, CostingMethod.Specific, ItemTracking.Serial),
        Item(Ms, "Machine, standard", "PCS", Products, CostingMethod.Standard, ItemTracking.Serial),
        Item(Nut, "Nut", "PCS", Goods, CostingMethod.Standard),
    ];

    public static CreateAccount Account(string no, string name) => new(Id(), no, name, AccountCategory.Expense);

    /// <summary>The manufacturing setups of the givens (GOODS and PRODUCTS) and the settings.</summary>
    public static Command[] Setups() =>
    [
        MfgSetup(Goods),
        MfgSetup(Products),
        new SetManufacturingSettings(Id(), AppliedLabour, AppliedMachine),
    ];

    public static SetManufacturingPostingSetup MfgSetup(string group, string wip = Wip) =>
        new(Id(), group, wip, MaterialUsage, MaterialCost, LabourRate, LabourEfficiency, MachineRate, MachineEfficiency, OverheadVariance, SubcontractingVariance, CostDifference, AbnormalLoss);

    public static WorkCenterRate Rate(DateOnly from, decimal labour, decimal machine = 0m) => new(from, labour, machine);

    /// <summary>The work centers of the givens (rates from 1 Oct; ASSY labour 32.00 from 4 Nov).</summary>
    public static Command[] WorkCenters() =>
    [
        new CreateWorkCenter(Id(), Cnc, "CNC machining", Rates: [Rate(Oct(1), 30.00m, 50.00m)]),
        new CreateWorkCenter(Id(), Assy, "Assembly", Rates: [Rate(Oct(1), 30.00m, 0m), Rate(Nov(4), 32.00m, 0m)]),
        new CreateWorkCenter(Id(), Fit, "Fitting", Rates: [Rate(Oct(1), 30.00m)]),
        new CreateWorkCenter(Id(), Sort, "Sorting", Rates: [Rate(Oct(1), 43.00m)]),
        new CreateWorkCenter(Id(), Plane, "Planing", Rates: [Rate(Oct(1), 30.00m)]),
        new CreateWorkCenter(Id(), SubPaint, "Painting at Värvimine", WorkCenterKind.Subcontract, V3),
    ];

    /// <summary>OH-CNC 20.00 per CNC hour and MOH-T 5% of material for TABLE, from 1 Oct, absorbed on 4430.</summary>
    public static Command[] OverheadRules() =>
    [
        new SetOverheadRule(Id(), OhCnc, Oct(1), OverheadBasis.WorkCenterHour, 20.00m, OverheadAbsorption, WorkCenterCode: Cnc),
        new SetOverheadRule(Id(), MohT, Oct(1), OverheadBasis.MaterialPercent, 5m, OverheadAbsorption, Scope: new OverheadRuleScope(ItemNo: T)),
    ];

    public static BomLine Line(string component, decimal quantityPer, decimal scrap = 0m) => new(component, quantityPer, scrap);

    public static SaveBomVersion Bom(string item, string version, DateOnly validFrom, params BomLine[] lines) => new(Id(), item, version, validFrom, lines);

    public static CertifyBomVersion Certify(string item, string version) => new(Id(), item, version);

    public static SaveRoutingVersion Routing(string item, string version, DateOnly validFrom, decimal lotSize, params RoutingOperation[] operations) =>
        new(Id(), item, version, validFrom, operations, lotSize);

    public static CertifyRoutingVersion CertifyRouting(string item, string version) => new(Id(), item, version);

    /// <summary>T's routing V1: 10 CNC setup 1.0 run 0.2 crew 1; 20 ASSY run 0.5 crew 1; standard lot size <paramref name="lotSize"/> (10 in the givens).</summary>
    public static SaveRoutingVersion TableRouting(decimal lotSize = 10m) =>
        Routing(T, V1Code, Oct(1), lotSize, new RoutingOperation(10, Cnc, "Machining", SetupHours: 1.0m, RunHours: 0.2m), new RoutingOperation(20, Assy, "Assembly", RunHours: 0.5m));

    /// <summary>The BOMs and routings of the givens, each saved and certified (V1 from 1 Oct).</summary>
    public static Command[] BomsAndRoutings() =>
    [
        Bom(T, V1Code, Oct(1), Line(B, 4m), Line(Sw, 16m), Line(R, 0.5m)), Certify(T, V1Code),
        TableRouting(), CertifyRouting(T, V1Code),
        Bom(K, V1Code, Oct(1), Line(Sw, 10m), Line(R, 0.5m)), Certify(K, V1Code),
        Bom(Tp, V1Code, Oct(1), Line(T, 1m)), Certify(Tp, V1Code),
        Routing(Tp, V1Code, Oct(1), 1m, new RoutingOperation(10, SubPaint, "Painting", SubcontractPrice: 12.00m)), CertifyRouting(Tp, V1Code),
        Bom(M, V1Code, Oct(1), Line(Steel, 2m), Line(Ctrl, 1m)), Certify(M, V1Code),
        Routing(M, V1Code, Oct(1), 1m, new RoutingOperation(10, Fit, "Fitting", RunHours: 14.0m)), CertifyRouting(M, V1Code),
        Bom(Ms, V1Code, Oct(1), Line(Steel, 2m), Line(Ctrl, 1m)), Certify(Ms, V1Code),
        Routing(Ms, V1Code, Oct(1), 1m, new RoutingOperation(10, Fit, "Fitting", RunHours: 14.0m)), CertifyRouting(Ms, V1Code),
    ];

    /// <summary>Every manufacturing master data given: setups, work centers, overhead rules, BOMs and routings.</summary>
    public static Command[] MasterData() => [.. Setups(), .. WorkCenters(), .. OverheadRules(), .. BomsAndRoutings()];

    public static SetStandardCost Set(string version, string item, decimal material) => new(Id(), version, item, new CostElements(Material: material));

    public static SetStandardCost Set(string version, string item, CostElements elements) => new(Id(), version, item, elements);

    public static CreateCostVersion CostVersion(string code, DateOnly effective, string description = "Standards") => new(Id(), code, description, effective);

    public static RollUpStandardCost RollUp(string version, params string[] items) => new(Id(), version, items);

    public static ActivateStandardCost Activate(string item, string version, DateOnly date) => new(Id(), item, version, date);

    /// <summary>STD-2026 effective 1 Nov with the set entries and planned costs of the givens, before the roll-up.</summary>
    public static Command[] Std2026Set() =>
    [
        CostVersion(Std2026, Nov(1), "Standards 2026"),
        Set(Std2026, B, 4.00m),
        Set(Std2026, Nut, 0.333333m),
        Set(Std2026, Sw, 0.10m),
        Set(Std2026, R, 7.60m),
        Set(Std2026, Steel, 100.00m),
        Set(Std2026, Ctrl, 200.00m),
    ];

    /// <summary>STD-2026 set, rolled (T, TP, MS) and activated on 1 Nov for B, T, TP, MS and NUT, before any stock.</summary>
    public static Command[] Std2026Active() =>
    [
        .. Std2026Set(),
        RollUp(Std2026, Tp, Ms),
        Activate(B, Std2026, Nov(1)),
        Activate(T, Std2026, Nov(1)),
        Activate(Tp, Std2026, Nov(1)),
        Activate(Ms, Std2026, Nov(1)),
        Activate(Nut, Std2026, Nov(1)),
    ];

    /// <summary>Every M1 given (books, master data, STD-2026 active).</summary>
    public static Command[] Givens() => [.. Books(), .. MasterData(), .. Std2026Active()];

    // --- documents ----------------------------------------------------------------------------------------------------------

    public static CreatePurchaseOrder Po(Guid vendor, DateOnly date, string location, params PurchaseOrderLineInput[] lines) => new(Id(), vendor, date, location, lines);

    public static PurchaseOrderLineInput PoLine(string item, decimal quantity, decimal unitPrice) => new(item, quantity, unitPrice);

    public static IssuePurchaseOrder IssuePo(string orderNo) => new(Id(), orderNo);

    public static PurchaseReceiptLineInput RcLine(int orderLineNo, decimal quantity, string? lot = null) => new(orderLineNo, quantity, Lot: lot);

    public static PostPurchaseReceipt Receive(string orderNo, DateOnly date, params PurchaseReceiptLineInput[] lines) => new(Id(), orderNo, date, lines);

    public static StockReceiptLine RLine(string item, decimal quantity, decimal? unitCost, string? lot = null, string? offset = null) =>
        new(item, quantity, unitCost, Lot: lot, OffsetAccount: offset);

    public static PostStockReceipt StockIn(DateOnly date, string location, params StockReceiptLine[] lines) => new(Id(), date, location, lines);

    public static PostStockIssue StockOut(DateOnly date, string location, params StockIssueLine[] lines) => new(Id(), date, location, lines);

    public static StockIssueLine ILine(string item, decimal quantity, string? lot = null) => new(item, quantity, Lot: lot);

    /// <summary>
    /// G-STOCK at PLANT on 1 Nov: PO-1/GR-1 B 100 × 4.00 from V1; PO-2/GR-2 R lot L-R1 10 × 8.00 and GR-3 R lot L-R2
    /// 10 × 9.00 from V1; ST-1 SW 1,000 × 0.10; ST-2 STEEL 100 × 100.001. (CTRL's GR-4 is left out: specific costing is M2.)
    /// </summary>
    public static Command[] GStock() =>
    [
        Po(V1, Nov(1), Plant, PoLine(B, 100m, 4.00m)),
        IssuePo("PO-1"),
        Receive("PO-1", Nov(1), RcLine(1, 100m)),
        Po(V1, Nov(1), Plant, PoLine(R, 10m, 8.00m), PoLine(R, 10m, 9.00m)),
        IssuePo("PO-2"),
        Receive("PO-2", Nov(1), RcLine(1, 10m, "L-R1")),
        Receive("PO-2", Nov(1), RcLine(2, 10m, "L-R2")),
        StockIn(Nov(1), Plant, RLine(Sw, 1000m, 0.10m)),
        StockIn(Nov(1), Plant, RLine(Steel, 100m, 100.001m)),
    ];

    /// <summary>
    /// The stock effects of G-MO1 without production orders (M2): B 42 issued on 3 Nov (B/PLANT 58 / 232.00) and T 10 lot
    /// T-1 received on 5 Nov without a unit cost, valued by the standard value rule at round(10 × 67.47) = 674.70.
    /// </summary>
    public static Command[] GMo1StandIn() =>
    [
        StockOut(Nov(3), Plant, ILine(B, 42m)),
        StockIn(Nov(5), Plant, RLine(T, 10m, null, lot: "T-1")),
    ];

    // --- kernels ------------------------------------------------------------------------------------------------------------

    /// <summary>A kernel with <paramref name="givens"/>, then <paramref name="more"/>, each its own plan that must commit.</summary>
    public static InMemoryKernel KernelWith(IEnumerable<Command> givens, params Command[] more)
    {
        var kernel = EmptyKernel();
        foreach (var command in givens.Concat(more))
        {
            Run(kernel, command);
        }

        return kernel;
    }

    /// <summary>Books only: no manufacturing master data, no cost version.</summary>
    public static InMemoryKernel BooksKernel(params Command[] more) => KernelWith(Books(), more);

    /// <summary>Books and manufacturing master data; no cost version.</summary>
    public static InMemoryKernel MasterKernel(params Command[] more) => KernelWith([.. Books(), .. MasterData()], more);

    /// <summary>Every M1 given; STD-2026 active.</summary>
    public static InMemoryKernel NewKernel(params Command[] more) => KernelWith(Givens(), more);

    // --- running --------------------------------------------------------------------------------------------------------------

    /// <summary>Executes one command as its own plan; fails the test unless it commits.</summary>
    public static ExecutionResult Run(InMemoryKernel kernel, Command command, CommandContext? context = null)
    {
        var result = kernel.Execute(context ?? TestContexts.Default, CommandPlan.Of(command));
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
        return result;
    }

    /// <summary>Simulates, then executes one command; fails unless the simulation wrote nothing, both agree and it commits (design rule 3).</summary>
    public static ExecutionResult RunSimulated(InMemoryKernel kernel, Command command, CommandContext? context = null)
    {
        var before = Footprint(kernel);
        var simulated = kernel.Simulate(context ?? TestContexts.Default, CommandPlan.Of(command));
        Assert.Equal(before, Footprint(kernel));
        var executed = Run(kernel, command, context);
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

    /// <summary>The log, journal and the SV, MO and MP series: what a refusal or a simulation must leave as it was.</summary>
    public static string Footprint(InMemoryKernel kernel) =>
        Json(new
        {
            log = kernel.Log.Count,
            journal = kernel.Journal.Count,
            series = new[] { SvSeries, "MO", "MP", "ST", "GR", "PO", "CA" }.Select(s => kernel.LastSequence(Company, s)).ToArray(),
            states = kernel.Streams().Count,
        });

    /// <summary>Executes one command; fails unless it is refused, and checks the refusal wrote nothing and drew no number.</summary>
    public static ExecutionResult Refuse(InMemoryKernel kernel, Command command, CommandContext? context = null)
    {
        var before = Footprint(kernel);
        var result = kernel.Execute(context ?? TestContexts.Default, CommandPlan.Of(command));
        Assert.False(result.Committed, $"{ContractNameAttribute.Of(command.GetType())} must be refused, but it committed.");
        Assert.Equal(before, Footprint(kernel));
        return result;
    }

    public static TypedError Error(ExecutionResult result, string code) =>
        Assert.Single(result.Errors, e => e.Code == code);

    public static TypedError Error(ExecutionResult result, string code, string field)
    {
        Assert.True(result.Errors.Any(e => e.Code == code && e.Field == field), $"Expected {code} on {field}, got {Json(result.Errors)}");
        return result.Errors.First(e => e.Code == code && e.Field == field);
    }

    public static string Arg(TypedError error, string name)
    {
        Assert.NotNull(error.Args);
        Assert.True(error.Args.ContainsKey(name), $"{error.Code} has no arg '{name}': {Json(error.Args)}");
        return error.Args[name];
    }

    public static string No(ExecutionResult result, string series) =>
        Assert.Single(result.Numbers, n => n.Series == series).Value;

    public static T[] Emitted<T>(ExecutionResult result)
        where T : Event => [.. result.Events.Select(e => e.Event).OfType<T>()];

    // --- reading --------------------------------------------------------------------------------------------------------------

    public static StockState? Stock(InMemoryKernel kernel, string item, string location) =>
        kernel.State<StockState>(InventoryStreams.Stock(Company, item, location));

    public static (decimal Quantity, decimal Value) Position(InMemoryKernel kernel, string item, string location) =>
        Stock(kernel, item, location) is { } s ? (s.Quantity, s.Value) : (0m, 0m);

    /// <summary>The stock's movement number (<see cref="StockState.Version"/>), 0 before the first movement. Not the stream's
    /// version: reservation changes are written to the stock stream too (erratum E12).</summary>
    public static long StockVersion(InMemoryKernel kernel, string item, string location) =>
        Stock(kernel, item, location)?.Version ?? 0L;

    public static StockMovementRow? Movement(InMemoryKernel kernel, string item, string location, long version) =>
        kernel.State<StockMovementRow>(InventoryStreams.Movement(Company, item, location, version));

    public static StandardCostState? Standard(InMemoryKernel kernel, string item) =>
        kernel.State<StandardCostState>(StandardCostStreams.StandardCost(Company, item));

    /// <summary>The item's entry in a version; fails when there is none.</summary>
    public static StandardCostEntry Entry(InMemoryKernel kernel, string item, string version)
    {
        var state = Standard(kernel, item);
        Assert.True(state is not null, $"{item} has no standard cost stream.");
        return Assert.Single(state.Entries, e => e.VersionCode == version);
    }

    public static PostedEntry[] Entries(InMemoryKernel kernel, string documentNo) =>
        [.. kernel.Journal.Where(e => e.Entry.DocumentNo == documentNo).OrderBy(e => e.Sequence)];

    public static IEnumerable<JournalLine> PrimaryLines(InMemoryKernel kernel) =>
        kernel.Journal.SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null);

    public static decimal Balance(InMemoryKernel kernel, string account) =>
        PrimaryLines(kernel).Where(l => l.Account == account).Sum(l => l.Amount.Amount);

    public static decimal Balance(InMemoryKernel kernel, string account, PartyRef party) =>
        PrimaryLines(kernel).Where(l => l.Account == account && l.Party == party).Sum(l => l.Amount.Amount);

    /// <summary>The lines with this stock reference on any account.</summary>
    public static decimal StockBalance(InMemoryKernel kernel, string account, string item, string location) =>
        PrimaryLines(kernel).Where(l => l.Account == account && l.Stock == new StockRef(item, location)).Sum(l => l.Amount.Amount);

    /// <summary>A line as (account, amount, "item/location" or null, party or null).</summary>
    public static (string Account, decimal Amount, string? Stock, string? Party) L(string account, decimal amount, string? item = null, string? location = null, PartyRef? party = null) =>
        (account, amount, item is null ? null : item + "/" + location, party?.ToString());

    public static (string Account, decimal Amount, string? Stock, string? Party)[] Sorted(IEnumerable<(string Account, decimal Amount, string? Stock, string? Party)> lines) =>
        [.. lines.OrderBy(l => l.Account, StringComparer.Ordinal).ThenBy(l => l.Amount).ThenBy(l => l.Stock, StringComparer.Ordinal).ThenBy(l => l.Party, StringComparer.Ordinal)];

    /// <summary>
    /// The net per (account, stock reference, party) over every entry with this document number, zero sums left out: a
    /// document's lines may come in one entry or several (a contributor's), the spec fixes what is posted, not the split.
    /// </summary>
    public static (string Account, decimal Amount, string? Stock, string? Party)[] Net(InMemoryKernel kernel, string documentNo, params string[] accounts) =>
        Sorted(Entries(kernel, documentNo)
            .SelectMany(e => e.Entry.Lines.Where(l => l.Ledger is null))
            .Where(l => accounts.Length == 0 || accounts.Contains(l.Account))
            .GroupBy(l => (l.Account, Stock: l.Stock is { } s ? s.Item + "/" + s.Location : null, Party: l.Party?.ToString()))
            .Select(g => (g.Key.Account, g.Sum(l => l.Amount.Amount), g.Key.Stock, g.Key.Party))
            .Where(x => x.Item2 != 0m));

    public static void AssertNet(InMemoryKernel kernel, string documentNo, params (string Account, decimal Amount, string? Stock, string? Party)[] expected) =>
        Assert.Equal(Sorted(expected), Net(kernel, documentNo));

    public static void AssertNetOn(InMemoryKernel kernel, string documentNo, string[] accounts, params (string Account, decimal Amount, string? Stock, string? Party)[] expected) =>
        Assert.Equal(Sorted(expected), Net(kernel, documentNo, accounts));

    public static ReadScope Scope(InMemoryKernel kernel) => new(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer());

    public static Task<List<TRow>> All<TRow>(InMemoryKernel kernel, string query, IReadOnlyDictionary<string, string>? filters = null, int limit = 50) =>
        PagedReadProbe.AllAsync<TRow>(kernel, query, filters, limit, Ct);

    public static async Task<TView> View<TView>(InMemoryKernel kernel, string entity, string id)
    {
        var record = Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == entity);
        var snapshot = await record.Read(Scope(kernel), id, Ct);
        Assert.NotNull(snapshot);
        return Assert.IsType<TView>(snapshot.Values);
    }

    public static async Task<IReadOnlyList<LookupOption>> Lookup(InMemoryKernel kernel, string entity, string text) =>
        await Assert.Single(kernel.Catalog.Lookups, l => l.Entity == entity)
            .SearchAsync(Scope(kernel), new LookupRequest(text, LookupDefinition.DefaultLimit, new Dictionary<string, string>()), Ct);

    public static Dictionary<string, string> Filter(params (string Key, string Value)[] filters) =>
        filters.ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);

    public static async Task<IReadOnlyList<AccountUse>> AccountUses(InMemoryKernel kernel) =>
        await kernel.ReadCommittedAsync(TestContexts.Default, r => r.Provide(FinanceSlots.AccountUses, Company), Ct);

    /// <summary>The in-memory <c>company.member</c> provider: the test user and JAAN are active members (counts need a counter).</summary>
    public sealed class Members : IModule, IHostModule
    {
        public const string Jaan = "JAAN";

        public string Name => "test-members";

        public void Register(IModuleBuilder builder) => builder.Provide(KernelSlots.CompanyMember, new Provider());

        private sealed class Provider : IChainedProvider<CompanyMemberRequest, CompanyMembership?>
        {
            public CompanyMembership? Provide(CompanyMemberRequest request, CompanyMembership? previous, IReadContext reads) =>
                request.PersonId == Jaan || request.PersonId == TestContexts.Default.Actor.Id
                    ? new CompanyMembership(request.PersonId, MembershipStatus.Active)
                    : previous;
        }
    }
}
