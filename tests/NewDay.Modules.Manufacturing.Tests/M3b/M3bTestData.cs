using System.Globalization;
using System.Numerics;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using NewDay.Modules.Sales;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// The M3b givens of docs/specs/manufacturing.md section 13c on top of the M1 and M3 kits: work centers COAT, REC, GEN and
/// BOIL, locations L1 and L2, the items SOLVENT, SPENT and COATING with BOMs COATING (co-product, SPENT returned) and
/// SOLVENT (recovery), G-CYC, G-POWER, readers of the M3b rows and an exact rational type for the oracles. Document
/// numbers are read from the results, never assumed.
/// </summary>
public static class CycData
{
    public const string Solvent = "SOLVENT";
    public const string Spent = "SPENT";
    public const string Coating = "COATING";
    public const string Water = "WATER";
    public const string Power = "POWER";
    public const string Steam = "STEAM";

    public const string Coat = "COAT";
    public const string Rec = "REC";
    public const string Generator = "GEN";
    public const string Boil = "BOIL";

    public const string L1 = "L1";
    public const string L2 = "L2";

    public const string Nov26 = "2026-11";
    public const string Dec26 = "2026-12";
    public const string Jan27 = "2027-01";

    // --- commands --------------------------------------------------------------------------------------------------------

    /// <summary><c>cost.settle-cycle</c>.</summary>
    public static SettleCostCycle Settle(string key, string period, bool? useFixedValues = null) => new(Id(), key, Month(period), useFixedValues);

    /// <summary>A <c>yyyy-MM</c> period key as the command's and event's first day of the month (erratum E60).</summary>
    public static DateOnly Month(string period) =>
        DateOnly.ParseExact(period + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A returned output of a co-product BOM.</summary>
    public static BomOutput ReturnedOutput(string item, decimal perBatch, string component, decimal? provisional) =>
        provisional is { } p
            ? new BomOutput(item, perBatch, BomOutputRole.Returned, ReturnsComponent: component).WithProvisionalUnitCost(p)
            : new BomOutput(item, perBatch, BomOutputRole.Returned, ReturnsComponent: component);

    /// <summary>Sells <paramref name="quantity"/> of an item from a location to C1 and invoices it the same day (COGS on the invoice).</summary>
    public static string Sell(ManufacturingHarness h, string item, decimal quantity, DateOnly date, string? lot = null, string location = Plant)
    {
        var so = No(h.Run(new CreateSalesOrder(Id(), C1, date, location, [new SalesOrderLineInput(item, quantity, 100.00m)])), "SO");
        h.Run(new ReleaseSalesOrder(Id(), so));
        var shipment = No(h.Run(new PostSalesShipment(Id(), so, date, [new SalesShipmentLineInput(1, quantity, Lot: lot)])), "SH");
        h.Run(new PostSalesInvoice(Id(), C1, date, [new SalesLine("Sale", quantity, 100.00m, h.Kernel.State<ItemState>(InventoryStreams.Item(Company, item))!.ProductGroup, null, null, ShipmentNo: shipment, ShipmentLineNo: 1)]));
        return shipment;
    }

    // --- section 13c givens ------------------------------------------------------------------------------------------------

    /// <summary>The variant of section 13c's givens a scenario uses.</summary>
    /// <param name="SpentPerBatch">SPENT returned per COATING batch (8; MF217 uses 10, 100 % returned).</param>
    /// <param name="SpentProvisional">The SPENT line's <c>provisionalUnitCost</c> (2.00; null leaves it out, MF218).</param>
    /// <param name="SolventStandard">SOLVENT is <c>standard</c> 2.20 in STD-2026, activated 1 Nov (MF223).</param>
    /// <param name="WaterByProduct">BOM SOLVENT is a co-product BOM per batch of 80 l with a WATER by-product 1 at 300.00 (MF218).</param>
    /// <param name="SolventBomFrom">BOM SOLVENT's valid-from (1 Oct; MF261: 1 Dec).</param>
    /// <param name="SolventFirst">Certify BOM SOLVENT before BOM COATING (MF210).</param>
    /// <param name="WithSolventBom">Certify BOM SOLVENT at all (MF261 certifies it later).</param>
    /// <param name="SolventProvisional">BOM SOLVENT's <c>provisionalUnitCost</c> (2.00; null leaves it out).</param>
    /// <param name="SpentTracked">SPENT is lot-tracked (the givens); false for the untracked average case of erratum E15.</param>
    /// <param name="CoatingVersionProvisional">BOM COATING's version-level <c>provisionalUnitCost</c>, the default for
    /// outputs without their own (erratum E64; null leaves it out).</param>
    /// <param name="RecTolerance">REC's <c>abnormalTolerancePercent</c> (null: the operation is not checked for abnormal
    /// loss, M2's rule; E75 sets 0).</param>
    /// <param name="CoatTolerance">COAT's <c>abnormalTolerancePercent</c> (0 in the givens): MF225 and MF229 post an hour
    /// above the plan that the spec treats as normal cost, so they set it (erratum E58).</param>
    public sealed record CycGivens(
        decimal SpentPerBatch = 8m,
        decimal? SpentProvisional = 2.00m,
        bool SolventStandard = false,
        bool WaterByProduct = false,
        DateOnly? SolventBomFrom = null,
        bool SolventFirst = false,
        bool WithSolventBom = true,
        decimal? SolventProvisional = 2.00m,
        bool SpentTracked = true,
        decimal CoatTolerance = 0m,
        decimal? CoatingVersionProvisional = null,
        decimal? RecTolerance = null);

    /// <summary>BOM SOLVENT V1: <c>standard</c> SPENT 1 per l, provisional 2.00; or, with WATER, co-product per batch (SPENT 80 → SOLVENT 80, WATER 1 at 300.00).</summary>
    public static Command[] SolventBom(CycGivens g) =>
    [
        g.WaterByProduct
            ? CoBom(
                Solvent,
                V1Code,
                g.SolventBomFrom ?? Oct(1),
                [Line(Spent, 80m)],
                [g.SolventProvisional is { } wp ? new BomOutput(Solvent, 80m).WithProvisionalUnitCost(wp) : new BomOutput(Solvent, 80m), new BomOutput(Water, 1m, BomOutputRole.ByProduct, FixedValue: 300.00m)],
                new BomAllocation(AllocationMethod.Physical))
            : g.SolventProvisional is { } p
                ? Bom(Solvent, V1Code, g.SolventBomFrom ?? Oct(1), Line(Spent, 1m)).WithProvisionalUnitCost(p)
                : Bom(Solvent, V1Code, g.SolventBomFrom ?? Oct(1), Line(Spent, 1m)),
        Certify(Solvent, V1Code),
        Routing(Solvent, V1Code, g.SolventBomFrom ?? Oct(1), 1m, g.RecTolerance is { } rt
            ? new RoutingOperation(10, Rec, "Recovery", RunHours: g.WaterByProduct ? 1m : 0.0125m).WithAbnormalTolerance(rt)
            : new RoutingOperation(10, Rec, "Recovery", RunHours: g.WaterByProduct ? 1m : 0.0125m)),
        CertifyRouting(Solvent, V1Code),
    ];

    private static SaveBomVersion CoatingCoBom(CycGivens g) =>
        CoBom(
            Coating,
            V1Code,
            Oct(1),
            [Line(Solvent, 10m)],
            [new BomOutput(Coating, 1m), ReturnedOutput(Spent, g.SpentPerBatch, Solvent, g.SpentProvisional)],
            new BomAllocation(AllocationMethod.Physical));

    /// <summary>BOM COATING V1, co-product per batch: SOLVENT 10; COATING 1, SPENT returned (from SOLVENT); routing COAT 0.5 h per batch.</summary>
    public static Command[] CoatingBom(CycGivens g) =>
    [
        g.CoatingVersionProvisional is { } vp
            ? CoatingCoBom(g).WithProvisionalUnitCost(vp)
            : CoatingCoBom(g),
        Certify(Coating, V1Code),
        Routing(Coating, V1Code, Oct(1), 1m, g.CoatTolerance > 0m
            ? new RoutingOperation(10, Coat, "Coating", RunHours: 0.5m).WithAbnormalTolerance(g.CoatTolerance)
            : new RoutingOperation(10, Coat, "Coating", RunHours: 0.5m)),
        CertifyRouting(Coating, V1Code),
    ];

    /// <summary>Section 13c's givens: work centers, locations, items, vendor V4 and the two BOMs.</summary>
    public static Command[] Givens13c(CycGivens? variant = null)
    {
        var g = variant ?? new CycGivens();
        Command[] master =
        [
            CreateV4(),
            new CreateWorkCenter(Id(), Coat, "Coating", Rates: [Rate(Oct(1), 30.00m)]),
            new CreateWorkCenter(Id(), Rec, "Recovery", Rates: [Rate(Oct(1), 30.00m)]),
            new CreateWorkCenter(Id(), Generator, "Generator", Rates: [Rate(Oct(1), 50.00m)]),
            new CreateWorkCenter(Id(), Boil, "Boiler", Rates: [Rate(Oct(1), 30.00m)]),
            new CreateLocation(Id(), L1, "Tank 1"),
            new CreateLocation(Id(), L2, "Tank 2"),
            Item(Solvent, "Solvent", "L", Goods, g.SolventStandard ? CostingMethod.Standard : CostingMethod.Average, ItemTracking.Lot),
            Item(Spent, "Spent solvent", "L", Goods, CostingMethod.Average, g.SpentTracked ? ItemTracking.Lot : ItemTracking.None),
            Item(Coating, "Coating", "PCS", Products, CostingMethod.Fifo),
            Item(Water, "Water", "L", Goods, CostingMethod.Fifo),
            .. g.SolventStandard ? [Set(Std2026, Solvent, 2.20m), Activate(Solvent, Std2026, Nov(1))] : Array.Empty<Command>(),
        ];
        var coating = CoatingBom(g);
        var solvent = g.WithSolventBom ? SolventBom(g) : [];
        return g.SolventFirst ? [.. master, .. solvent, .. coating] : [.. master, .. coating, .. solvent];
    }

    /// <summary>A harness on the M1 givens (no G-STOCK), section 13c's givens, then <paramref name="more"/>.</summary>
    public static ManufacturingHarness CycHarness(CycGivens? variant = null, params Command[] more) =>
        EmptyHarness([.. Givens13c(variant), .. more]);

    // --- G-CYC ---------------------------------------------------------------------------------------------------------------

    /// <summary>What a G-CYC run does, where a scenario changes it.</summary>
    /// <param name="ThroughStep">The last step (1–5).</param>
    /// <param name="Mo52Batches">MO-52's planned batches (8; MF229: 16).</param>
    /// <param name="StepsOneTwoInNovember">Steps 1–2 dated 1–3 Nov (MF262).</param>
    /// <param name="Simulate">Simulate every command before executing it.</param>
    /// <param name="Mo51Batches">With the WATER variant, MO-51 is a co-product order of one batch.</param>
    /// <param name="AfterStep">Called after each step with its number (MF267 invoices between steps 3 and 4).</param>
    public sealed record CycRun(int ThroughStep = 5, decimal Mo52Batches = 8m, bool StepsOneTwoInNovember = false, bool Simulate = false, bool Mo51Batches = false, Action<int, CycDocs>? AfterStep = null);

    /// <summary>G-CYC's documents.</summary>
    public sealed class CycDocs
    {
        public string Po50 { get; set; } = "";

        public string Gr50 { get; set; } = "";

        public string Mo50 { get; set; } = "";

        public string Consumption50 { get; set; } = "";

        public string Time50 { get; set; } = "";

        public string Output50 { get; set; } = "";

        public string Mo51 { get; set; } = "";

        public string Consumption51 { get; set; } = "";

        public string Time51 { get; set; } = "";

        public string Output51 { get; set; } = "";

        public string Mo52 { get; set; } = "";

        public string Consumption52 { get; set; } = "";

        public string Time52 { get; set; } = "";

        public string Output52 { get; set; } = "";

        public string? Sh50 { get; set; }
    }

    /// <summary>
    /// G-CYC (all at PLANT; the workers run after each step unless stopped):
    /// 1. 1 Dec GR-50 from V1 (PO-50): SOLVENT 100 lot S-1 × 2.00;
    /// 2. MO-50 COATING 10 batches, released 1 Dec; 2 Dec SOLVENT 100 lot S-1 and COAT 5 h; 3 Dec COATING 10, SPENT 80 lot SP-1;
    /// 3. MO-51 SOLVENT 80, released 3 Dec; 4 Dec SPENT 80 lot SP-1 and REC 1 h; 5 Dec SOLVENT 80 lot S-2;
    /// 4. MO-52 COATING 8 batches, released 5 Dec; 6 Dec SOLVENT 80 lot S-2 and COAT 4 h; 7 Dec COATING 8, SPENT 64 lot SP-2;
    /// 5. 15 Dec SH-50 COATING 2 to C1.
    /// </summary>
    public static CycDocs Cyc(ManufacturingHarness h, CycRun? options = null)
    {
        var o = options ?? new CycRun();
        var docs = new CycDocs();
        ExecutionResult Go(Command c) => o.Simulate ? h.RunSimulated(c) : h.Run(c);
        DateOnly Early(int day) => o.StepsOneTwoInNovember ? Nov(day) : Dec(day);

        docs.Po50 = No(Go(Po(V1, Early(1), Plant, PoLine(Solvent, 100m, 2.00m))), "PO");
        Go(IssuePo(docs.Po50));
        docs.Gr50 = No(Go(Receive(docs.Po50, Early(1), RcLine(1, 100m, "S-1"))), "GR");
        o.AfterStep?.Invoke(1, docs);
        if (o.ThroughStep < 2)
        {
            return docs;
        }

        docs.Mo50 = OrderNo(Go(CoOrder(Coating, 10m, Early(1))));
        Go(Release(docs.Mo50, Early(1)));
        docs.Consumption50 = PostingNo(Go(Consume(docs.Mo50, Early(2), Comp(1, 100m, lot: "S-1"))));
        docs.Time50 = PostingNo(Go(Time(docs.Mo50, Early(2), Op(10, 5m))));
        docs.Output50 = PostingNo(Go(OutputLines(docs.Mo50, Early(3), OutLine(1, 10m), OutLine(2, 80m, "SP-1"))));
        o.AfterStep?.Invoke(2, docs);
        if (o.ThroughStep < 3)
        {
            return docs;
        }

        docs.Mo51 = OrderNo(Go(o.Mo51Batches ? CoOrder(Solvent, 1m, Dec(3)) : CreateOrder(Solvent, 80m, Dec(3))));
        Go(Release(docs.Mo51, Dec(3)));
        docs.Consumption51 = PostingNo(Go(Consume(docs.Mo51, Dec(4), Comp(1, 80m, lot: "SP-1"))));
        docs.Time51 = PostingNo(Go(Time(docs.Mo51, Dec(4), Op(10, 1m))));
        docs.Output51 = PostingNo(Go(o.Mo51Batches
            ? OutputLines(docs.Mo51, Dec(5), OutLine(1, 80m, "S-2"), OutLine(2, 1m))
            : Output(docs.Mo51, Dec(5), 80m, lot: "S-2")));
        o.AfterStep?.Invoke(3, docs);
        if (o.ThroughStep < 4)
        {
            return docs;
        }

        docs.Mo52 = OrderNo(Go(CoOrder(Coating, o.Mo52Batches, Dec(5))));
        Go(Release(docs.Mo52, Dec(5)));
        docs.Consumption52 = PostingNo(Go(Consume(docs.Mo52, Dec(6), Comp(1, 80m, lot: "S-2"))));
        docs.Time52 = PostingNo(Go(Time(docs.Mo52, Dec(6), Op(10, 4m))));
        docs.Output52 = PostingNo(Go(OutputLines(docs.Mo52, Dec(7), OutLine(1, 8m), OutLine(2, 64m, "SP-2"))));
        o.AfterStep?.Invoke(4, docs);
        if (o.ThroughStep < 5)
        {
            return docs;
        }

        docs.Sh50 = Sell(h, Coating, 2m, Dec(15));
        return docs;
    }

    // --- G-POWER (MF216) ------------------------------------------------------------------------------------------------------

    /// <summary>
    /// G-POWER: POWER (PRODUCTS, KWH, average) and STEAM (PRODUCTS, T, average); BOM POWER STEAM 0.01 per kWh, provisional
    /// 0.54, routing GEN 0.01 h per kWh; BOM STEAM POWER 2 per t, provisional 4.00, routing BOIL 0.1 h per t; 1 Dec stock
    /// receipt STEAM 20 × 4.00.
    /// </summary>
    public static Command[] PowerGivens() =>
    [
        Item(Power, "Power", "KWH", Products, CostingMethod.Average),
        Item(Steam, "Steam", "T", Products, CostingMethod.Average),
        Bom(Power, V1Code, Oct(1), Line(Steam, 0.01m)).WithProvisionalUnitCost(0.54m),
        Certify(Power, V1Code),
        Routing(Power, V1Code, Oct(1), 1m, new RoutingOperation(10, Generator, "Generation", RunHours: 0.01m)),
        CertifyRouting(Power, V1Code),
        Bom(Steam, V1Code, Oct(1), Line(Power, 2m)).WithProvisionalUnitCost(4.00m),
        Certify(Steam, V1Code),
        Routing(Steam, V1Code, Oct(1), 1m, new RoutingOperation(10, Boil, "Boiling", RunHours: 0.1m)),
        CertifyRouting(Steam, V1Code),
        StockIn(Dec(1), Plant, RLine(Steam, 20m, 4.00m)),
    ];

    // --- reading ----------------------------------------------------------------------------------------------------------------

    public static ProductionGraphItemRow? GraphRow(InMemoryKernel kernel, string item) =>
        kernel.State<ProductionGraphItemRow>(ManufacturingStreams.GraphItem(Company, item));

    public static CostCycleState? CycleOf(InMemoryKernel kernel, string key, string period) =>
        kernel.State<CostCycleState>(InventoryM3bStreams.CostCycle(Company, key, period));

    public static CostCycleStreamState? CycleStreamOf(InMemoryKernel kernel, string item, string location, string period) =>
        kernel.State<CostCycleStreamState>(InventoryM3bStreams.CostCycleStream(Company, item, location, period));

    public static CostCycleOrderRow? CycleOrderOf(InMemoryKernel kernel, string memberItem, string period, string orderNo) =>
        kernel.State<CostCycleOrderRow>(InventoryM3bStreams.CostCycleOrder(Company, memberItem, period, orderNo));

    /// <summary>The current actual value of the order's consumption lines of <paramref name="item"/>.</summary>
    public static decimal ConsumedValue(InMemoryKernel kernel, string orderNo, string item) =>
        CostOf(kernel, orderNo)!.Lines.Where(l => l.Kind == ProductionPostingKind.Consumption && l.ItemNo == item).Sum(l => l.Actual.Total);

    /// <summary>The attributed total of the order's not-reversed output lines of <paramref name="item"/>.</summary>
    public static decimal OutputValue(InMemoryKernel kernel, string orderNo, string item) =>
        CostOf(kernel, orderNo)!.Outputs.Where(o => o.ItemNo == item && !o.Reversed).Sum(o => o.Attributed.Total);

    /// <summary>The 1500 (GOODS) or 1530 (PRODUCTS) balance of a stream.</summary>
    public static decimal Inv(InMemoryKernel kernel, string item, string location = Plant) =>
        StockBalance(kernel, item is Coating or Power or Steam ? FinishedGoods : InventoryAccount, item, location);

    /// <summary>
    /// A result's primary lines netted per (account, reference): the stock as item/location, the production order, or the
    /// party; zero nets dropped. The spec lists a settlement's lines in pairs; netting per reference is what it fixes
    /// without fixing how the lines are grouped.
    /// </summary>
    public static (string Account, string Ref, decimal Amount)[] NetByRef(ExecutionResult result, params string[] accounts) =>
        [.. result.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null && (accounts.Length == 0 || accounts.Contains(l.Account)))
            .GroupBy(l => (l.Account, Ref: l.Stock is { } s ? s.Item + "/" + s.Location : l.CostObject is { } c ? c.Id : l.Party?.ToString() ?? ""))
            .Select(g => (g.Key.Account, g.Key.Ref, g.Sum(l => l.Amount.Amount)))
            .Where(x => x.Item3 != 0m)
            .OrderBy(x => x.Account, StringComparer.Ordinal).ThenBy(x => x.Ref, StringComparer.Ordinal)];

    /// <summary>Every primary line since <paramref name="after"/>, netted per (account, reference) as <see cref="NetByRef"/>.</summary>
    public static (string Account, string Ref, decimal Amount)[] NetSince(InMemoryKernel kernel, long after, params string[] accounts) =>
        [.. kernel.Journal.Where(e => e.Sequence > after).SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && (accounts.Length == 0 || accounts.Contains(l.Account)))
            .GroupBy(l => (l.Account, Ref: l.Stock is { } s ? s.Item + "/" + s.Location : l.CostObject is { } c ? c.Id : l.Party?.ToString() ?? ""))
            .Select(g => (g.Key.Account, g.Key.Ref, g.Sum(l => l.Amount.Amount)))
            .Where(x => x.Item3 != 0m)
            .OrderBy(x => x.Account, StringComparer.Ordinal).ThenBy(x => x.Ref, StringComparer.Ordinal)];

    public static (string Account, string Ref, decimal Amount)[] N(params (string Account, string Ref, decimal Amount)[] lines) =>
        [.. lines.Where(x => x.Amount != 0m).OrderBy(x => x.Account, StringComparer.Ordinal).ThenBy(x => x.Ref, StringComparer.Ordinal)];

    public static string S(string item, string location = Plant) => item + "/" + location;

    public static string P(Guid party) => Vendor(party).ToString();

    /// <summary>The result posted no line with an amount (a settlement whose values did not change).</summary>
    public static void NothingPosted(ExecutionResult result) =>
        Assert.Equal(0, result.JournalEntries.SelectMany(e => e.Lines).Count(l => l.Ledger is null && l.Amount.Amount != 0m));

    /// <summary>Simulates a settlement, checks it wrote nothing, then executes it and checks both agree (design rule 3).</summary>
    public static ExecutionResult SettleSimulated(ManufacturingHarness h, string key, string period, bool? useFixedValues = null) =>
        h.RunSimulated(Settle(key, period, useFixedValues));

    /// <summary>A refused settlement's error with the code; the refusal wrote nothing (checked by the harness).</summary>
    public static TypedError Refused(ManufacturingHarness h, string key, string period, string code, bool? useFixedValues = null)
    {
        var result = h.Refuse(Settle(key, period, useFixedValues));
        Assert.True(result.Errors.Any(e => e.Code == code), $"Expected {code}, got {Json(result.Errors)}");
        return result.Errors.First(e => e.Code == code);
    }

    /// <summary>The <c>cost.cycle-unsettled</c> blocker of a refused close, checked the way PeriodCloseTests checks blockers.</summary>
    public static TypedError CycleBlocker(ExecutionResult result)
    {
        Assert.False(result.Committed);
        Assert.Equal(PeriodErrorCodes.CloseBlocked, result.Errors[0].Code);
        Assert.Contains("cost.cycle-unsettled", Arg(result.Errors[0], "blockers").Split(','));
        var blocker = Assert.Single(result.Errors.Skip(1), e => e.Code == "cost.cycle-unsettled");
        Assert.Equal("cost.settle-cycle", blocker.Suggestion?.Command);
        return blocker;
    }

    /// <summary>The close blockers of the month starting <paramref name="start"/>, read from the slot (the subject is not on the refusal).</summary>
    public static async Task<IReadOnlyList<CloseBlocker>> CloseBlockersAsync(InMemoryKernel kernel, DateOnly start) =>
        await kernel.ReadCommittedAsync(TestContexts.Default, r => r.Provide(PeriodSlots.CloseBlockers, new CloseBlockersRequest(Company, start, start.AddMonths(1).AddDays(-1))), Ct);

    /// <summary>The single <c>cost.cycle-unsettled</c> blocker of the month, with its subject.</summary>
    public static async Task<CloseBlocker> CycleBlockerAsync(InMemoryKernel kernel, DateOnly start) =>
        Assert.Single(await CloseBlockersAsync(kernel, start), b => b.Error.Code == "cost.cycle-unsettled");

    /// <summary>Closes November (no activity in most givens) and then <paramref name="start"/>'s month; both must commit.</summary>
    public static void CloseThrough(ManufacturingHarness h, DateOnly start)
    {
        for (var month = Nov(1); month <= start; month = month.AddMonths(1))
        {
            h.Run(new ClosePeriod(Id(), month));
        }
    }

    public static Task<List<CostCycleRow>> Cycles(InMemoryKernel kernel, string period) =>
        All<CostCycleRow>(kernel, InventoryM3bReadNames.Cycles, F(("period", period)));

    public static Task<List<CostCycleSystemRow>> CycleSystem(InMemoryKernel kernel, string key, string period) =>
        All<CostCycleSystemRow>(kernel, InventoryM3bReadNames.Cycle, F(("key", key), ("period", period)));
}

/// <summary>An exact rational for the test oracles (numerator and denominator as big integers, reduced, denominator &gt; 0).</summary>
public readonly record struct Q
{
    public Q(BigInteger numerator, BigInteger denominator)
    {
        if (denominator.IsZero)
        {
            throw new DivideByZeroException();
        }

        if (denominator.Sign < 0)
        {
            numerator = -numerator;
            denominator = -denominator;
        }

        var gcd = BigInteger.GreatestCommonDivisor(numerator, denominator);
        Numerator = gcd.IsZero ? numerator : numerator / gcd;
        Denominator = gcd.IsZero ? denominator : denominator / gcd;
    }

    public BigInteger Numerator { get; }

    public BigInteger Denominator { get; }

    public static Q Zero => new(0, 1);

    public bool IsZero => Numerator.IsZero;

    public int Sign => Numerator.Sign;

    public static Q Of(decimal value)
    {
        var scale = value.Scale;
        var denominator = BigInteger.Pow(10, scale);
        var scaled = value;
        for (var i = 0; i < scale; i++)
        {
            scaled *= 10m;
        }

        var numerator = new BigInteger(scaled);
        return new Q(numerator, denominator);
    }

    /// <summary>Parses <c>n/d</c> (or an integer).</summary>
    public static Q Parse(string text)
    {
        var parts = text.Split('/');
        return parts.Length == 1
            ? new Q(BigInteger.Parse(parts[0], CultureInfo.InvariantCulture), 1)
            : new Q(BigInteger.Parse(parts[0], CultureInfo.InvariantCulture), BigInteger.Parse(parts[1], CultureInfo.InvariantCulture));
    }

    public static Q operator +(Q a, Q b) => new(a.Numerator * b.Denominator + b.Numerator * a.Denominator, a.Denominator * b.Denominator);

    public static Q operator -(Q a, Q b) => new(a.Numerator * b.Denominator - b.Numerator * a.Denominator, a.Denominator * b.Denominator);

    public static Q operator -(Q a) => new(-a.Numerator, a.Denominator);

    public static Q operator *(Q a, Q b) => new(a.Numerator * b.Numerator, a.Denominator * b.Denominator);

    public static Q operator /(Q a, Q b) => new(a.Numerator * b.Denominator, a.Denominator * b.Numerator);

    /// <summary>Rounds away from zero at <paramref name="decimals"/> (<c>Money.Round</c> at 2, round6 at 6).</summary>
    public decimal Round(int decimals = 2)
    {
        var scale = BigInteger.Pow(10, decimals);
        var scaled = Numerator * scale;
        var quotient = BigInteger.DivRem(BigInteger.Abs(scaled), Denominator, out var remainder);
        if (remainder * 2 >= Denominator)
        {
            quotient += 1;
        }

        var signed = scaled.Sign < 0 ? -quotient : quotient;
        return (decimal)signed / (decimal)scale;
    }

    /// <summary>The spec's text form: <c>n/d</c>, reduced.</summary>
    public override string ToString() => $"{Numerator}/{Denominator}";

    /// <summary>
    /// Solves M × x = k exactly by Gaussian elimination, pivoting on the first non-zero row; null when singular.
    /// </summary>
    public static Q[]? Solve(Q[,] m, Q[] k)
    {
        var n = k.Length;
        var a = new Q[n, n + 1];
        for (var i = 0; i < n; i++)
        {
            for (var j = 0; j < n; j++)
            {
                a[i, j] = m[i, j];
            }

            a[i, n] = k[i];
        }

        for (var col = 0; col < n; col++)
        {
            var pivot = -1;
            for (var row = col; row < n; row++)
            {
                if (!a[row, col].IsZero)
                {
                    pivot = row;
                    break;
                }
            }

            if (pivot < 0)
            {
                return null;
            }

            for (var j = 0; j <= n; j++)
            {
                (a[col, j], a[pivot, j]) = (a[pivot, j], a[col, j]);
            }

            for (var row = 0; row < n; row++)
            {
                if (row == col || a[row, col].IsZero)
                {
                    continue;
                }

                var factor = a[row, col] / a[col, col];
                for (var j = col; j <= n; j++)
                {
                    a[row, j] = a[row, j] - factor * a[col, j];
                }
            }
        }

        var x = new Q[n];
        for (var i = 0; i < n; i++)
        {
            x[i] = a[i, n] / a[i, i];
        }

        return x;
    }
}
