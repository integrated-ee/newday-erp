using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// The M3 givens of docs/specs/manufacturing.md on top of the M1 and M2 kits: section 13's timber items, BOMs and
/// G-TIMBER (MF120–MF138), section 13b's G-DOOR (MF250–MF256), the late-cost rule, landed-cost charges and their credit
/// memos. Document numbers are read from the results, never assumed. G-TIMBER is written once against an executor, so
/// the in-memory scenarios and the PostgreSQL MF168 run the same steps.
/// </summary>
public static class M3Data
{
    // --- section 13: items, parties --------------------------------------------------------------------------------------
    public const string Mix = "TIMBER-MIX";
    public const string GradeA = "GRADE-A";
    public const string GradeB = "GRADE-B";
    public const string GradeC = "GRADE-C";
    public const string GradeD = "GRADE-D";
    public const string GradeE = "GRADE-E";
    public const string Pb = "PLANED-B";
    public const string Bark = "BARK";

    /// <summary>A test product of GLUE (BOM GLUE 1 per unit), so a consumption of GLUE stays within its allowance (M3 properties).</summary>
    public const string GlueKit = "GLUE-KIT";

    /// <summary>A bought FIFO item without tracking (GOODS), for the review-gap scenarios.</summary>
    public const string Paste = "PASTE";

    /// <summary>The five co-products of BOM GRADE-A, in output line order.</summary>
    public static readonly string[] Grades = [GradeA, GradeB, GradeC, GradeD, GradeE];

    /// <summary>The sales prices per m³ of the price list from 1 Oct: A 400, B 300, C 200, D 150, E 50.</summary>
    public static readonly decimal[] GradePrices = [400m, 300m, 200m, 150m, 50m];

    /// <summary>The quantities per batch: A 2.0, B 3.0, C 4.0, D 5.0, E 6.0 m³ (BARK 1.0 t).</summary>
    public static readonly decimal[] GradeQuantities = [2.0m, 3.0m, 4.0m, 5.0m, 6.0m];

    public static readonly Guid V4 = new("00000000-0000-4000-8000-0000000000a4");
    public static readonly Guid C2 = new("00000000-0000-4000-8000-0000000000c2");

    public const string PiSeries = PurchaseNumberSeries.Invoice;
    public const string PcSeries = PurchaseNumberSeries.CreditMemo;

    // --- section 13b: G-DOOR ------------------------------------------------------------------------------------------------
    public const string Strip = "STRIP";
    public const string Door = "DOOR";
    public const string Cut = "CUT";

    // --- commands ------------------------------------------------------------------------------------------------------------

    /// <summary>Vendor V4 "Veod OÜ" (carrier).</summary>
    public static CreateVendor CreateV4() => new(Id(), V4, "Veod OÜ", EstonianPostingGroups.Domestic, 14, VatTreatment: PartyVatTreatment.Domestic);

    /// <summary>Customer C2.</summary>
    public static CreateCustomer CreateC2() => new(Id(), C2, "Klient Kaks AS", EstonianPostingGroups.Domestic, 14, "10000002", null, "Klient Kaks AS, Tartu", PartyVatTreatment.Domestic);

    /// <summary><c>inventory.set-late-cost-rule</c>.</summary>
    public static SetLateCostRule LateCostRule(int rule, DateOnly validFrom) => new(Id(), rule, validFrom);

    /// <summary>A co-product BOM version (per batch) with its allocation, optionally of a named alternative.</summary>
    public static SaveBomVersion CoBom(string item, string version, DateOnly validFrom, BomLine[] inputs, BomOutput[] outputs, BomAllocation allocation, string? alternative = null)
    {
        var bom = new SaveBomVersion(Id(), item, version, validFrom, inputs, BomKind.CoProduct, outputs).WithAllocation(allocation);
        return alternative is null ? bom : bom.WithAlternative(alternative);
    }

    /// <summary>A co-product order of <paramref name="batches"/> batches at PLANT (erratum E24: quantity 0, batches given).</summary>
    public static CreateProductionOrder CoOrder(string item, decimal batches, DateOnly start, string? alternative = null) =>
        new CreateProductionOrder(Id(), item, Plant, start, 0m, BomAlternative: alternative).WithBatches(batches);

    /// <summary>One output line of a co-product order.</summary>
    public static ProductionOutputLine OutLine(int outputLineNo, decimal quantity, string? lot = null, LotAttributes? attributes = null) =>
        new(quantity, OutputLineNo: outputLineNo, Lot: lot, LotAttributes: attributes);

    /// <summary>An output posting with several lines.</summary>
    public static PostProductionOutput OutputLines(string orderNo, DateOnly date, params ProductionOutputLine[] lines) => new(Id(), orderNo, date, lines);

    /// <summary>A purchase invoice with one landed-cost charge on a receipt line (O-M2; erratum E23: quantity 1, the amount as unit price).</summary>
    public static PostPurchaseInvoice ChargeInvoice(Guid vendor, string vendorInvoiceNo, DateOnly date, string receiptNo, int receiptLineNo, decimal amount, string description = "Freight") =>
        new(Id(), vendor, vendorInvoiceNo, date, date, [new PurchaseLine(description, 1m, amount, Account: null).WithCharge(receiptNo, receiptLineNo)]);

    /// <summary>A vendor credit memo of a charge (erratum E23: the standalone credit memo with a charge line).</summary>
    public static PostStandalonePurchaseCreditMemo ChargeCredit(Guid vendor, string vendorCreditMemoNo, DateOnly date, string receiptNo, int receiptLineNo, decimal amount, string description = "Freight") =>
        new(Id(), vendor, vendorCreditMemoNo, date, date, [new PurchaseLine(description, 1m, amount, Account: null).WithCharge(receiptNo, receiptLineNo)]);

    /// <summary>A purchase invoice matching a whole receipt line at <paramref name="unitPrice"/>.</summary>
    public static PostPurchaseInvoice MatchInvoice(Guid vendor, string vendorInvoiceNo, DateOnly date, string receiptNo, int receiptLineNo, decimal quantity, decimal unitPrice, string description = "Goods") =>
        new(Id(), vendor, vendorInvoiceNo, date, date, [new PurchaseLine(description, quantity, unitPrice, Account: null, ReceiptNo: receiptNo, ReceiptLineNo: receiptLineNo)]);

    // --- section 13 givens ---------------------------------------------------------------------------------------------------

    /// <summary>How BOM GRADE-A V1 allocates: sales value (the givens), physical or ratio with the outputs' weights.</summary>
    public enum TimberAllocation
    {
        SalesValue,
        Physical,
        Ratio,
    }

    /// <summary>The variant of BOM GRADE-A V1 a scenario uses.</summary>
    /// <param name="Allocation">The allocation method.</param>
    /// <param name="Weights">For physical or ratio: the weight per unit of A … E (default 1 each).</param>
    /// <param name="BarkValue">BARK's fixed value per t (20.00 in the givens; 0 as scrap, MF129; 40.00 in MF133).</param>
    /// <param name="GradesMethod">The grades' costing method: specific (the givens) or standard (MF130).</param>
    /// <param name="PriceListFrom3Nov">An extra price list version from 3 Nov (A 600), to show the release date chooses it.</param>
    /// <param name="MixTolerance">MIX's <c>abnormalTolerancePercent</c> (0 in the givens; above 0 lets an order consume more
    /// MIX than planned without abnormal loss, §7c).</param>
    /// <param name="SortTolerance">SORT's <c>abnormalTolerancePercent</c> (0 in the givens), likewise for hours.</param>
    /// <param name="GradeBGroup">GRADE-B's product posting group (PRODUCTS in the givens; GOODS to show per-group variance accounts).</param>
    public sealed record TimberBom(
        TimberAllocation Allocation = TimberAllocation.SalesValue,
        decimal[]? Weights = null,
        decimal BarkValue = 20.00m,
        CostingMethod GradesMethod = CostingMethod.Specific,
        bool PriceListFrom3Nov = false,
        decimal MixTolerance = 0m,
        decimal SortTolerance = 0m,
        string GradeBGroup = Products);

    public static BomAllocation TimberAllocationOf(TimberBom bom) => bom.Allocation switch
    {
        TimberAllocation.SalesValue => new BomAllocation(
            AllocationMethod.SalesValue,
            PriceList: bom.PriceListFrom3Nov
                ? [PriceList(Oct(1), GradePrices), PriceList(Nov(3), [600m, 300m, 200m, 150m, 50m])]
                : [PriceList(Oct(1), GradePrices)]),
        TimberAllocation.Physical => new BomAllocation(AllocationMethod.Physical),
        TimberAllocation.Ratio => new BomAllocation(AllocationMethod.Ratio),
        _ => throw new ArgumentOutOfRangeException(nameof(bom)),
    };

    public static BomPriceListVersion PriceList(DateOnly validFrom, decimal[] prices) =>
        new(validFrom, [.. Grades.Select((g, i) => new BomPrice(g, prices[i]))]);

    /// <summary>
    /// Section 13's givens: MIX (GOODS, BDL, lot, specific), GRADE-A … E (PRODUCTS, M3, lot, specific or standard), PB
    /// (PRODUCTS, M3, lot, specific), BARK (GOODS, T, FIFO), vendor V4, customer C2; BOM GRADE-A V1 co-product per batch
    /// (MIX 10; A 2.0, B 3.0, C 4.0, D 5.0, E 6.0, BARK 1.0 by-product), routing 10 SORT 5 h per batch; BOM PB V1 GRADE-B
    /// 1.2 per m³, routing 10 PLANE 1.2 h per m³; all certified from 1 Oct. For standard grades (MF130): MIX planned
    /// 300.000000 in STD-2026, the co-product roll-up of GRADE-A (erratum E26) and the grades activated on 1 Nov.
    /// </summary>
    public static Command[] TimberGivens(TimberBom? variant = null)
    {
        var bom = variant ?? new TimberBom();
        var weights = bom.Weights ?? [1m, 1m, 1m, 1m, 1m];
        var outputs = Grades
            .Select((g, i) => new BomOutput(g, GradeQuantities[i], BomOutputRole.CoProduct, Weight: bom.Allocation == TimberAllocation.SalesValue ? null : weights[i]))
            .Append(new BomOutput(Bark, 1.0m, BomOutputRole.ByProduct, FixedValue: bom.BarkValue))
            .ToArray();
        Command[] items =
        [
            CreateV4(),
            CreateC2(),
            Item(Mix, "Mixed bundle", "BDL", Goods, CostingMethod.Specific, ItemTracking.Lot),
            .. Grades.Select(g => Item(g, "Timber " + g, "M3", g == GradeB ? bom.GradeBGroup : Products, bom.GradesMethod, ItemTracking.Lot)),
            Item(Pb, "Planed B", "M3", Products, CostingMethod.Specific, ItemTracking.Lot),
            Item(Bark, "Bark", "T", Goods, CostingMethod.Fifo),
            CoBom(GradeA, V1Code, Oct(1), [bom.MixTolerance > 0m ? Line(Mix, 10m).WithAbnormalTolerance(bom.MixTolerance) : Line(Mix, 10m)], outputs, TimberAllocationOf(bom)),
            Certify(GradeA, V1Code),
            Routing(GradeA, V1Code, Oct(1), 1m, bom.SortTolerance > 0m
                ? new RoutingOperation(10, Sort, "Sorting", RunHours: 5m).WithAbnormalTolerance(bom.SortTolerance)
                : new RoutingOperation(10, Sort, "Sorting", RunHours: 5m)),
            CertifyRouting(GradeA, V1Code),
            Bom(Pb, V1Code, Oct(1), Line(GradeB, 1.2m)),
            Certify(Pb, V1Code),
            Routing(Pb, V1Code, Oct(1), 1m, new RoutingOperation(10, Plane, "Planing", RunHours: 1.2m)),
            CertifyRouting(Pb, V1Code),
        ];
        return bom.GradesMethod != CostingMethod.Standard
            ? items
            :
            [
                .. items,
                Set(Std2026, Mix, 300.000000m),
                RollUp(Std2026, GradeA),
                .. Grades.Select(g => Activate(g, Std2026, Nov(1))),
            ];
    }

    /// <summary>A harness on the M1 givens and G-STOCK with CTRL (M2), then section 13's givens.</summary>
    public static ManufacturingHarness TimberHarness(TimberBom? variant = null, params Command[] more) =>
        NewHarness([.. TimberGivens(variant), .. more]);

    /// <summary>What G-TIMBER's steps 2 and 3 do, where a scenario changes them.</summary>
    /// <param name="AOutput">GRADE-A's output quantity (2.0 planned; MF136 outputs 2.3).</param>
    /// <param name="MixQuantity">MIX consumed from lot M-1 (10; MF133 consumes 0.1 for a joint cost of 30.00).</param>
    /// <param name="SortHours">SORT hours (5; 0 posts no time).</param>
    /// <param name="WithM2">Also receive lot M-2 (10 × 280.00) on 1 Nov (MF127).</param>
    /// <param name="Simulate">Simulate every command before executing it (design rule 3; in memory only).</param>
    public sealed record TimberRun(decimal AOutput = 2.0m, decimal MixQuantity = 10m, decimal SortHours = 5m, bool WithM2 = false, bool Simulate = false);

    /// <summary>G-TIMBER's documents and the stock versions the layers sit on.</summary>
    public sealed class TimberDocs
    {
        public string Po20 { get; set; } = "";

        public string Gr20 { get; set; } = "";

        public string? GrM2 { get; set; }

        public string Mo20 { get; set; } = "";

        public string Consumption20 { get; set; } = "";

        public string? Time20 { get; set; }

        public string Output20 { get; set; } = "";

        public ExecutionResult? Output20Result { get; set; }

        public string? Mo21 { get; set; }

        public string? Consumption21 { get; set; }

        public string? Output21 { get; set; }

        public Sale? ShipA { get; set; }

        public Sale? ShipPb { get; set; }

        public Sale? ShipD { get; set; }
    }

    /// <summary>
    /// G-TIMBER through <paramref name="throughStep"/> (1–4), against an executor that must commit each command:
    /// 1. PO-20 from V1 MIX 10 × 300.00, GR-20 1 Nov lot M-1;
    /// 2. MO-20 GRADE-A 1 batch released 2 Nov; 3 Nov MIX 10 lot M-1; 4 Nov SORT 5 h; 5 Nov output A 2.0 A-1, B 3.0 B-1,
    ///    C 4.0 C-1, D 5.0 D-1, E 6.0 E-1, BARK 1.0;
    /// 3. MO-21 PB 2.5 released 7 Nov; 8 Nov GRADE-B 3.0 lot B-1; 9 Nov PLANE 3 h; 10 Nov output PB 2.5 lot PB-1;
    /// 4. 12 Nov A 2.0 lot A-1 to C1; 13 Nov PB 1.0 lot PB-1 to C2; 14 Nov D 2.0 lot D-1 to C1.
    /// </summary>
    public static async Task<TimberDocs> TimberAsync(Func<Command, Task<ExecutionResult>> run, int throughStep = 4, TimberRun? options = null)
    {
        var o = options ?? new TimberRun();
        var docs = new TimberDocs();

        docs.Po20 = No(await run(Po(V1, Nov(1), Plant, PoLine(Mix, 10m, 300.00m))), "PO");
        await run(IssuePo(docs.Po20));
        docs.Gr20 = No(await run(Receive(docs.Po20, Nov(1), RcLine(1, 10m, "M-1"))), "GR");
        if (o.WithM2)
        {
            var po = No(await run(Po(V1, Nov(1), Plant, PoLine(Mix, 10m, 280.00m))), "PO");
            await run(IssuePo(po));
            docs.GrM2 = No(await run(Receive(po, Nov(1), RcLine(1, 10m, "M-2"))), "GR");
        }

        if (throughStep < 2)
        {
            return docs;
        }

        docs.Mo20 = No(await run(CoOrder(GradeA, 1m, Nov(2))), MoSeries);
        await run(Release(docs.Mo20, Nov(2)));
        docs.Consumption20 = No(await run(Consume(docs.Mo20, Nov(3), Comp(1, o.MixQuantity, lot: "M-1"))), MpSeries);
        if (o.SortHours > 0m)
        {
            docs.Time20 = No(await run(Time(docs.Mo20, Nov(4), Op(10, o.SortHours))), MpSeries);
        }

        var output = await run(OutputLines(
            docs.Mo20,
            Nov(5),
            OutLine(1, o.AOutput, "A-1"),
            OutLine(2, 3.0m, "B-1"),
            OutLine(3, 4.0m, "C-1"),
            OutLine(4, 5.0m, "D-1"),
            OutLine(5, 6.0m, "E-1"),
            OutLine(6, 1.0m)));
        docs.Output20 = No(output, MpSeries);
        docs.Output20Result = output;
        if (throughStep < 3)
        {
            return docs;
        }

        docs.Mo21 = No(await run(CreateOrder(Pb, 2.5m, Nov(7))), MoSeries);
        await run(Release(docs.Mo21, Nov(7)));
        docs.Consumption21 = No(await run(Consume(docs.Mo21, Nov(8), Comp(1, 3.0m, lot: "B-1"))), MpSeries);
        await run(Time(docs.Mo21, Nov(9), Op(10, 3m)));
        docs.Output21 = No(await run(Output(docs.Mo21, Nov(10), 2.5m, lot: "PB-1")), MpSeries);
        if (throughStep < 4)
        {
            return docs;
        }

        docs.ShipA = await ShipLotAsync(run, C1, GradeA, 2.0m, "A-1", Nov(12));
        docs.ShipPb = await ShipLotAsync(run, C2, Pb, 1.0m, "PB-1", Nov(13));
        docs.ShipD = await ShipLotAsync(run, C1, GradeD, 2.0m, "D-1", Nov(14));
        return docs;
    }

    /// <summary>G-TIMBER in memory (the workers run to quiescence after every step).</summary>
    public static TimberDocs Timber(ManufacturingHarness h, int throughStep = 4, TimberRun? options = null) =>
        TimberAsync(c => Task.FromResult(options?.Simulate == true ? h.RunSimulated(c) : h.Run(c)), throughStep, options).GetAwaiter().GetResult();

    /// <summary>A sale's documents: the shipment (1530/1500 → 1510) and the sales invoice that posts COGS (orders.md).</summary>
    public sealed record Sale(string Shipment, string Invoice);

    /// <summary>
    /// Sells <paramref name="quantity"/> of a lot from <paramref name="location"/> to <paramref name="customer"/>: sales
    /// order, release, shipment, and the sales invoice of the shipment line the same day (COGS 4010 with the customer
    /// posts on the invoice, as M2's <c>SellUntracked</c>; erratum E33).
    /// </summary>
    public static async Task<Sale> ShipLotAsync(Func<Command, Task<ExecutionResult>> run, Guid customer, string item, decimal quantity, string? lot, DateOnly date, string location = Plant)
    {
        var so = No(await run(new CreateSalesOrder(Id(), customer, date, location, [new SalesOrderLineInput(item, quantity, 500.00m)])), "SO");
        await run(new ReleaseSalesOrder(Id(), so));
        var shipment = No(await run(new PostSalesShipment(Id(), so, date, [new SalesShipmentLineInput(1, quantity, Lot: lot)])), "SH");
        var invoice = No(
            await run(new PostSalesInvoice(Id(), customer, date, [new SalesLine("Sale", quantity, 500.00m, GroupOf(item), null, null, ShipmentNo: shipment, ShipmentLineNo: 1)])),
            SalesNumberSeries.Invoice);
        return new Sale(shipment, invoice);
    }

    /// <summary>The product posting group of an item the tests sell: GOODS for bought items, PRODUCTS for produced ones.</summary>
    public static string GroupOf(string item) =>
        item is Glue or Paste or Bark or Mix or Strip or Coil1000 or Coil1250 or Coil2000 or Sw or R or B or W or Steel or Ctrl or Nut ? Goods : Products;

    /// <summary>In memory: sells a lot (or an untracked item) to a customer and invoices it.</summary>
    public static Sale ShipLot(ManufacturingHarness h, Guid customer, string item, decimal quantity, string? lot, DateOnly date, string location = Plant) =>
        ShipLotAsync(c => Task.FromResult(h.Run(c)), customer, item, quantity, lot, date, location).GetAwaiter().GetResult();

    // --- section 13b givens: G-DOOR ----------------------------------------------------------------------------------------

    /// <summary>
    /// G-DOOR without GR-80: the coil items of G-COIL; work center CUT (labour 30.00); BLANK (PRODUCTS, PCS, lot, specific,
    /// default alternative A), STRIP (GOODS, M, lot, FIFO, width and length, length is quantity), DOOR (PRODUCTS, PCS,
    /// serial, specific); BOM BLANK alternatives A (COIL-2000 3 m → BLANK 2), B (COIL-1000 3 m → BLANK 1) and C (COIL-1250
    /// 3 m → BLANK 1 and STRIP 3 m), per batch, allocation physical by area (BLANK 3.0 m² per piece); routing 10 CUT 0.1 h
    /// per batch; BOM DOOR BLANK 1, routing 10 ASSY 1.0 h. All certified from 1 Oct.
    /// </summary>
    /// <param name="stripRole">STRIP in alternative C: a by-product (the givens) or a co-product (MF255).</param>
    /// <param name="stripFixedValue">STRIP's fixed value per m as a by-product: 2.00, or 0.00 as scrap.</param>
    /// <param name="stripArea">STRIP's area per m as a co-product (0.25 m²).</param>
    public static Command[] DoorGivens(BomOutputRole stripRole = BomOutputRole.ByProduct, decimal stripFixedValue = 2.00m, decimal stripArea = 0.25m)
    {
        var area = new BomAllocation(AllocationMethod.Physical);
        var strip = stripRole == BomOutputRole.ByProduct
            ? new BomOutput(Strip, 3m, BomOutputRole.ByProduct, FixedValue: stripFixedValue)
            : new BomOutput(Strip, 3m, BomOutputRole.CoProduct, Weight: stripArea);
        return
        [
            Item(Coil2000, "Steel coil 2 mm × 2000 mm", "M", Goods, CostingMethod.Specific, ItemTracking.Lot).WithLotAttributes(CoilAttributes, lengthIsQuantity: true),
            Item(Coil1000, "Steel coil 2 mm × 1000 mm", "M", Goods, CostingMethod.Specific, ItemTracking.Lot).WithLotAttributes(CoilAttributes, lengthIsQuantity: true),
            Item(Coil1250, "Steel coil 2 mm × 1250 mm", "M", Goods, CostingMethod.Specific, ItemTracking.Lot).WithLotAttributes(CoilAttributes, lengthIsQuantity: true),
            new CreateWorkCenter(Id(), Cut, "Cutting", Rates: [Rate(Oct(1), 30.00m)]),
            Item(Blank, "Door blank 1 × 3 m, 2 mm", "PCS", Products, CostingMethod.Specific, ItemTracking.Lot).WithDefaultBomAlternative("A"),
            Item(Strip, "Strip 250 mm", "M", Goods, CostingMethod.Fifo, ItemTracking.Lot).WithLotAttributes([LotAttribute.Width, LotAttribute.Length], lengthIsQuantity: true),
            Item(Door, "Door", "PCS", Products, CostingMethod.Specific, ItemTracking.Serial),
            CoBom(Blank, V1Code, Oct(1), [Line(Coil2000, 3m)], [new BomOutput(Blank, 2m, Weight: 3.0m)], area, alternative: "A"),
            Certify(Blank, V1Code).WithAlternative("A"),
            CoBom(Blank, V1Code, Oct(1), [Line(Coil1000, 3m)], [new BomOutput(Blank, 1m, Weight: 3.0m)], area, alternative: "B"),
            Certify(Blank, V1Code).WithAlternative("B"),
            CoBom(Blank, V1Code, Oct(1), [Line(Coil1250, 3m)], [new BomOutput(Blank, 1m, Weight: 3.0m), strip], area, alternative: "C"),
            Certify(Blank, V1Code).WithAlternative("C"),
            Routing(Blank, V1Code, Oct(1), 1m, new RoutingOperation(10, Cut, "Cutting", RunHours: 0.1m)),
            CertifyRouting(Blank, V1Code),
            Bom(Door, V1Code, Oct(1), Line(Blank, 1m)),
            Certify(Door, V1Code),
            Routing(Door, V1Code, Oct(1), 1m, new RoutingOperation(10, Assy, "Assembly", RunHours: 1.0m)),
            CertifyRouting(Door, V1Code),
        ];
    }

    /// <summary>G-DOOR: the M1 givens and G-STOCK (without CTRL, so GR-80's order is PO-3), the door givens and GR-80 (1 Dec).</summary>
    public static ManufacturingHarness DoorHarness(BomOutputRole stripRole = BomOutputRole.ByProduct, decimal stripFixedValue = 2.00m, params Command[] more) =>
        EmptyHarness([.. GStock(), .. DoorGivens(stripRole, stripFixedValue), .. Gr80(), .. more]);

    // --- reading ------------------------------------------------------------------------------------------------------------

    /// <summary>The not-reversed output line of <paramref name="item"/> in the order's production cost stream.</summary>
    public static ProductionOutputCost LineOf(InMemoryKernel kernel, string orderNo, string item)
    {
        var cost = CostOf(kernel, orderNo);
        Assert.True(cost is not null, $"{orderNo} has no production cost stream.");
        return Assert.Single(cost.Outputs, o => o.ItemNo == item && !o.Reversed);
    }

    /// <summary>The attributed totals of the five grades of a GRADE-A order, A to E.</summary>
    public static decimal[] GradeTotals(InMemoryKernel kernel, string orderNo) =>
        [.. Grades.Select(g => LineOf(kernel, orderNo, g).Attributed.Total)];

    /// <summary>The grades' 1530 balances plus PB's, per stock reference.</summary>
    public static decimal ProductsStock(InMemoryKernel kernel) =>
        Grades.Append(Pb).Sum(i => StockBalance(kernel, FinishedGoods, i, Plant));

    /// <summary>The cost state of a stock stream (average: the pool).</summary>
    public static CostState? CostStateOf(InMemoryKernel kernel, string item, string location) =>
        kernel.State<CostState>(InventoryStreams.Cost(Company, item, location));

    /// <summary>The company's dated late-cost rule record.</summary>
    public static LateCostRuleState? LateCostRuleOf(InMemoryKernel kernel) =>
        kernel.State<LateCostRuleState>(InventoryM3Streams.LateCostRule(Company));

    /// <summary>Every layer row of a stock stream.</summary>
    public static CostLayerState[] LayersOf(InMemoryKernel kernel, string item, string location) =>
        [.. kernel.Streams().Where(s => s.Key.Category == InventoryM2Streams.CostLayerCategory).Select(s => s.Value.State).OfType<CostLayerState>()
            .Where(l => l.ItemNo == item && l.LocationCode == location)];

    /// <summary>MF84 on a stream: every layer's R left = R − round(R × taken / in), and the inventory account per stock reference = Σ (base left + R left).</summary>
    public static void InventoryEqualsTheLayers(InMemoryKernel kernel, string item, string location, string account)
    {
        var layers = LayersOf(kernel, item, location);
        foreach (var layer in layers)
        {
            var taken = layer.QuantityIn - layer.QuantityLeft;
            Assert.Equal(layer.Revaluation - Round2(layer.Revaluation * taken / layer.QuantityIn), layer.RevaluationLeft);
        }

        Assert.Equal(layers.Sum(l => l.BaseLeft + l.RevaluationLeft), StockBalance(kernel, account, item, location));
    }

    /// <summary>Every cost inbox has applied every notice it got (MF168).</summary>
    public static void EveryInboxIsCaughtUp(InMemoryKernel kernel)
    {
        foreach (var inbox in kernel.Streams().Where(s => s.Key.Category == InventoryM2Streams.CostInboxCategory).Select(s => s.Value.State).OfType<CostInboxState>())
        {
            Assert.True(inbox.Applied == inbox.Counter, $"{inbox.Target} applied {inbox.Applied} of {inbox.Counter} notices.");
        }
    }

    public static void EveryEntryBalances(InMemoryKernel kernel)
    {
        foreach (var entry in kernel.Journal)
        {
            Assert.True(entry.Entry.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount) == 0m, $"{entry.Entry.DocumentNo} does not balance.");
        }
    }

    /// <summary>The CA lines since <paramref name="after"/> on <paramref name="account"/>, one by one.</summary>
    public static decimal[] CaAmountsSince(InMemoryKernel kernel, long after, string account) =>
        [.. CaEntries(kernel).Where(e => e.Sequence > after).SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && l.Account == account).Select(l => l.Amount.Amount).Order()];

    /// <summary>
    /// The cumulative rule of the spec, computed independently: shares of <paramref name="total"/> over weights in order,
    /// round(total × S_k / D) − round(total × S_{k−1} / D), with D the sum of the weights (an order that is complete or closed).
    /// </summary>
    public static decimal[] Cumulative(decimal total, IReadOnlyList<decimal> weights)
    {
        var d = weights.Sum();
        var shares = new decimal[weights.Count];
        var s = 0m;
        var previous = 0m;
        for (var k = 0; k < weights.Count; k++)
        {
            s += weights[k];
            var upTo = Round2(total * s / d);
            shares[k] = upTo - previous;
            previous = upTo;
        }

        return shares;
    }
}
