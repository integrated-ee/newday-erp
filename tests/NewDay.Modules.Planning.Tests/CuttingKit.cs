using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Manufacturing.Tests;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.PlanningKit;

namespace NewDay.Modules.Planning.Tests;

/// <summary>
/// The P2 givens of docs/specs/planning.md (G-PATTERNS, G-MIX, MRP56's BLANK-S), built with commands only, and the P2
/// reading of a plan: the cut columns of a proposal (<c>cuts</c>, <c>excessPieces</c>, the costs) and the lot class of a
/// coverage part, by wire name (SIGNATURES.md, "P2"). Every plan read through <see cref="CutPlanAsync"/> is checked for
/// conservation and for the agreement of each cut proposal with the rows of its input item
/// (<see cref="AssertCutConsistent"/>).
/// </summary>
public static class CuttingKit
{
    public const string PatternCategory = "planning-cut-pattern";
    public const string CutPatternList = "planning.cut-pattern-list";
    public const string PatternInputInvalid = "planning.pattern-input-invalid";
    public const string PatternOutputUnknown = "planning.pattern-output-unknown";
    public const string PatternMismatch = "planning.pattern-mismatch";

    public const string BlankS = "BLANK-S";
    public const string Blank9 = "BLANK-9";

    /// <summary>The record of the pattern of <paramref name="item"/>'s BOM alternative <paramref name="alternative"/>.</summary>
    public static StreamId PatternStream(string item, string alternative, CompanyId? company = null) =>
        StreamId.For(PatternCategory, (company ?? Company).Value.ToString("D") + ":" + item + ":" + alternative);

    public static SetCutPattern Pattern(string item, string alternative, params (string Item, decimal Width, int Count)[] pieces) =>
        new(Id(), item, alternative, [.. pieces.Select(p => new CutPatternPiece(p.Item, p.Width, p.Count))]);

    /// <summary>G-PATTERNS: BLANK A (BLANK 1000 × 2), B (BLANK 1000 × 1), C (BLANK 1000 × 1 and STRIP 250 × 1).</summary>
    public static Command[] GPatterns() =>
    [
        Pattern(Blank, "A", (Blank, 1000m, 2)),
        Pattern(Blank, "B", (Blank, 1000m, 1)),
        Pattern(Blank, "C", (Blank, 1000m, 1), (Strip, 250m, 1)),
    ];

    /// <summary>G-PLAN with G-PATTERNS (MRP51), then <paramref name="more"/>.</summary>
    public static (InMemoryKernel Kernel, GPlanDocs Docs) GPlanCut(GPlanOptions? options = null, params Command[] more) =>
        GPlan(options, [.. GPatterns(), .. more]);

    /// <summary>A stock receipt of one coil lot at PLANT on 1 Dec (width, received length = quantity, cost per m).</summary>
    public static PostStockReceipt CoilIn(string item, string lot, decimal width, decimal length, decimal costPerMetre, DateOnly? date = null) =>
        StockIn(date ?? Dec(1), Plant, new StockReceiptLine(item, length, costPerMetre, Lot: lot).WithLotAttributes(Coil(width, length, length * 15.7m)));

    // ---- MRP56: BLANK-S -------------------------------------------------------------------------------------------------

    /// <summary>
    /// MRP56's givens: master data, G-PLAN's parameters, G-PATTERNS, BLANK-S (PCS, lot, specific; co-product alternative S1
    /// COIL-1000 2.1 m → BLANK-S 1, routing CUT 0.1 h; pattern S1 BLANK-S 1000 × 1; production, lead 1), and the COIL-1000
    /// lots K-22 (30 m of 30, new) and K-23 (7 m of 30, remnant) at 16.00 per m.
    /// </summary>
    public static InMemoryKernel Mrp56Kernel(params Command[] more)
    {
        var area = new BomAllocation(AllocationMethod.Physical);
        return BaseKernel(
        [
            .. GPlanParameters(),
            .. GPatterns(),
            Item(BlankS, "Short door blank 1 × 2.1 m", "PCS", Products, CostingMethod.Specific, ItemTracking.Lot).WithDefaultBomAlternative("S1"),
            CoBom(BlankS, V1Code, Oct(1), [Line(Coil1000, 2.1m)], [new BomOutput(BlankS, 1m, Weight: 2.1m)], area, alternative: "S1"),
            Certify(BlankS, V1Code).WithAlternative("S1"),
            Routing(BlankS, V1Code, Oct(1), 1m, new RoutingOperation(10, Cut, "Cutting", RunHours: 0.1m)),
            CertifyRouting(BlankS, V1Code),
            Params(BlankS, PlanningReplenishment.Production, lead: 1),
            Pattern(BlankS, "S1", (BlankS, 1000m, 1)),
            CoilIn(Coil1000, "K-22", 1000m, 30m, 16.00m),
            CoilIn(Coil1000, "K-23", 1000m, 30m, 16.00m),
            StockOut(Dec(2), Plant, ILine(Coil1000, 23m, "K-23")),
            .. more,
        ]);
    }

    // ---- MRP63: G-MIX -----------------------------------------------------------------------------------------------------

    /// <summary>
    /// G-MIX on the M1 givens and G-STOCK (without G-DOOR, whose BLANK has alternatives A–C): COIL-2000 and COIL-1000 as in
    /// G-DOOR with G-PLAN's parameters; BLANK (only alternative M: COIL-2000 3 m → BLANK 1 + BLANK-9 1; pattern M BLANK
    /// 1000 × 1, BLANK-9 900 × 1) and BLANK-9 (PCS, FIFO; only alternative N: COIL-1000 3 m → BLANK-9 1; pattern N BLANK-9
    /// 900 × 1), both production, lead 1, routing CUT 0.1 h; lots K-31 COIL-2000 2000 × 30 m × 32.00 and K-32 COIL-1000
    /// 1000 × 30 m × 16.00, both new; released sales orders of BLANK and BLANK-9.
    /// </summary>
    public static (InMemoryKernel Kernel, string BlankSo, string Blank9So) GMix(decimal blank9Quantity = 3m, DateOnly? blank9Requested = null)
    {
        var area = new BomAllocation(AllocationMethod.Physical);
        var k = ClockedKernel(Givens(), PlanningKit.Modules());
        Command[] givens =
        [
            .. GStock(),
            Item(Coil2000, "Steel coil 2 mm × 2000 mm", "M", Goods, CostingMethod.Specific, ItemTracking.Lot).WithLotAttributes(CoilAttributes, lengthIsQuantity: true),
            Item(Coil1000, "Steel coil 2 mm × 1000 mm", "M", Goods, CostingMethod.Specific, ItemTracking.Lot).WithLotAttributes(CoilAttributes, lengthIsQuantity: true),
            new CreateWorkCenter(Id(), Cut, "Cutting", Rates: [Rate(Oct(1), 30.00m)]),
            Item(Blank, "Door blank 1000 × 3 m", "PCS", Products, CostingMethod.Specific, ItemTracking.Lot).WithDefaultBomAlternative("M"),
            Item(Blank9, "Door blank 900 × 3 m", "PCS", Products, CostingMethod.Fifo).WithDefaultBomAlternative("N"),
            CoBom(Blank, V1Code, Oct(1), [Line(Coil2000, 3m)], [new BomOutput(Blank, 1m, Weight: 3.0m), new BomOutput(Blank9, 1m, Weight: 2.7m)], area, alternative: "M"),
            Certify(Blank, V1Code).WithAlternative("M"),
            CoBom(Blank9, V1Code, Oct(1), [Line(Coil1000, 3m)], [new BomOutput(Blank9, 1m, Weight: 2.7m)], area, alternative: "N"),
            Certify(Blank9, V1Code).WithAlternative("N"),
            Routing(Blank, V1Code, Oct(1), 1m, new RoutingOperation(10, Cut, "Cutting", RunHours: 0.1m)),
            CertifyRouting(Blank, V1Code),
            Routing(Blank9, V1Code, Oct(1), 1m, new RoutingOperation(10, Cut, "Cutting", RunHours: 0.1m)),
            CertifyRouting(Blank9, V1Code),
            Params(Blank, PlanningReplenishment.Production, lead: 1),
            Params(Blank9, PlanningReplenishment.Production, lead: 1),
            Params(Coil2000, PlanningReplenishment.Purchase, lead: 14, nominalLength: 60m, nominalWidth: 2000m, remnantLength: 10m),
            Params(Coil1000, PlanningReplenishment.Purchase, lead: 7, nominalLength: 30m, nominalWidth: 1000m, remnantLength: 10m),
            Pattern(Blank, "M", (Blank, 1000m, 1), (Blank9, 900m, 1)),
            Pattern(Blank9, "N", (Blank9, 900m, 1)),
            CoilIn(Coil2000, "K-31", 2000m, 30m, 32.00m),
            CoilIn(Coil1000, "K-32", 1000m, 30m, 16.00m),
        ];
        foreach (var command in givens)
        {
            Run(k, command);
        }

        var blankSo = ReleasedSale(k, Blank, 4m, Dec(14));
        var blank9So = ReleasedSale(k, Blank9, blank9Quantity, blank9Requested ?? Dec(15));
        return (k, blankSo, blank9So);
    }

    // ---- reading a P2 plan --------------------------------------------------------------------------------------------------

    /// <summary>
    /// The plan of <paramref name="items"/>, as <see cref="PlanningKit.PlanAsync"/> reads it, checked with
    /// <see cref="AssertCutConsistent"/> (P1's check counts every proposed part against the proposal's pegging; a cut
    /// proposal's pieces of other scope items are taken outside its pegging, erratum PE27).
    /// </summary>
    public static async Task<Plan> CutPlanAsync(InMemoryKernel kernel, string items, DateOnly? asOf = null, IStateStore? store = null) =>
        Checked(await PlanningReads.PlanAsync(ScopeOf(kernel, AsOf, store), new PlanRequest(Plant, items.Split(','), asOf ?? AsOf), PlanningKit.Ct));

    /// <summary>The plan of <paramref name="request"/> on any read scope (replayed or PostgreSQL kernels), checked.</summary>
    public static async Task<Plan> CutPlanInAsync(ReadScope scope, PlanRequest request) =>
        Checked(await PlanningReads.PlanAsync(scope, request, PlanningKit.Ct));

    private static Plan Checked(PlanResult result)
    {
        var json = WireJson(result);
        var plan = new Plan(json["header"]!.AsObject(), Arr(json, "requirements"), Arr(json, "proposals"));
        AssertCutConsistent(plan);
        return plan;
    }

    /// <summary>
    /// The conservation invariant with cut proposals (spec "Invariants": Conservation, Pieces):
    /// - per row, reserved + stock + incoming + proposed + uncovered = quantity, and each source's parts add up to its column;
    /// - per proposal, quantity = Σ pegging + excess; the proposed parts of rows of its own item add up to its pegging;
    /// - only a cut proposal is drawn on by rows of other items (its pieces), and only by rows dated on or after its due date;
    /// - per cut proposal: its batches are the sum of its cuts' batches, each cut is whole batches, total = material −
    ///   by-products + operations, and the <c>planned-component</c> row of its input item is covered exactly by its cuts.
    /// </summary>
    public static void AssertCutConsistent(Plan plan)
    {
        foreach (var row in plan.Rows)
        {
            var text = RowText(row);
            decimal reserved = Num(row, "reserved"), stock = Num(row, "stock"), incoming = Num(row, "incoming"), proposed = Num(row, "proposed"), uncovered = Num(row, "uncovered");
            Assert.True(reserved >= 0m && stock >= 0m && incoming >= 0m && proposed >= 0m && uncovered >= 0m, $"Negative coverage: {text}");
            Assert.True(reserved + stock + incoming + proposed + uncovered == Num(row, "quantity"), $"Coverage + uncovered ≠ quantity: {text}");
            var parts = Arr(row, "coverage");
            foreach (var (source, column) in new[] { ("reserved", reserved), ("stock", stock), ("incoming", incoming), ("proposed", proposed) })
            {
                Assert.True(parts.Where(p => Txt(p, "source") == source).Sum(p => Num(p, "quantity")) == column, $"The {source} parts do not add up to {column}: {text}");
            }

            Assert.All(parts, p => Assert.True(Num(p, "quantity") > 0m, $"A part of 0: {text}"));
        }

        foreach (var proposal in plan.Proposals)
        {
            var id = Txt(proposal, "id");
            var item = Txt(proposal, "itemNo");
            var pegged = Arr(proposal, "pegging").Sum(p => Num(p, "quantity"));
            Assert.True(Num(proposal, "quantity") == pegged + Num(proposal, "excess"), $"Quantity ≠ served + excess: {ProposalText(proposal)}");
            Assert.True(Num(proposal, "excess") >= 0m, $"Negative excess: {ProposalText(proposal)}");
            var drawn = plan.Rows.Where(r => Txt(r, "itemNo") == item)
                .SelectMany(r => Arr(r, "coverage")).Where(p => Txt(p, "source") == "proposed" && Opt(p, "proposalId") == id).Sum(p => Num(p, "quantity"));
            Assert.True(drawn == pegged, $"{id}: the rows of {item} draw {N(drawn)} but its pegging is {N(pegged)}.");

            var cuts = Cuts(proposal);
            var others = plan.Rows.Where(r => Txt(r, "itemNo") != item && Arr(r, "coverage").Any(p => Txt(p, "source") == "proposed" && Opt(p, "proposalId") == id)).ToArray();
            if (cuts.Length == 0)
            {
                Assert.True(others.Length == 0, $"{id} is no cut proposal, but rows of other items draw on it: {string.Join(" | ", others.Select(RowText))}");
                continue;
            }

            var due = DateOnly.Parse(Txt(proposal, "dueDate"), System.Globalization.CultureInfo.InvariantCulture);
            foreach (var other in others)
            {
                Assert.True(DateOnly.Parse(Txt(other, "date"), System.Globalization.CultureInfo.InvariantCulture) >= due, $"{RowText(other)} takes pieces of {id}, which is due {Iso(due)}.");
            }

            Assert.All(cuts, c => Assert.True(Num(c, "batches") >= 1m && decimal.Truncate(Num(c, "batches")) == Num(c, "batches"), $"{id}: a cut of {N(Num(c, "batches"))} batches."));
            Assert.True(NumOpt(proposal, "batches") == cuts.Sum(c => Num(c, "batches")), $"{id}: batches {NumOpt(proposal, "batches")} ≠ Σ cuts {N(cuts.Sum(c => Num(c, "batches")))}.");
            // Erratum PE31(e): a cut on a vendorless purchase has no material cost, so material, total and per unit are all empty.
            if (NumOpt(proposal, "materialCost") is null)
            {
                Assert.True(NumOpt(proposal, "totalCost") is null && NumOpt(proposal, "costPerUnit") is null, $"{id}: no material cost but a total or cost per unit: {proposal.ToJsonString()}");
            }
            else
            {
                Assert.True(
                    Num(proposal, "totalCost") == Num(proposal, "materialCost") - Num(proposal, "byProductValue") + Num(proposal, "operationCost"),
                    $"{id}: total ≠ material − by-products + operations: {CostText(proposal)}");
            }

            // The input item's planned-component row of the proposal is covered by exactly the cuts (already covered).
            var input = plan.Rows.Where(r => Txt(r, "kind") == "planned-component" && Opt(r, "document") == id + "/1").ToArray();
            var row = Assert.Single(input);
            Assert.True(Num(row, "uncovered") == 0m, $"The material of {id} is already covered: {RowText(row)}");
            Assert.True(Num(row, "quantity") == cuts.Sum(c => Num(c, "lengthUsed")), $"{RowText(row)}: Σ length used of {id}'s cuts is {N(cuts.Sum(c => Num(c, "lengthUsed")))}.");
            Assert.Equal(
                cuts.GroupBy(SourceKey, StringComparer.Ordinal).Select(g => $"{g.Key} {N(g.Sum(c => Num(c, "lengthUsed")))}").Order(StringComparer.Ordinal),
                Arr(row, "coverage").GroupBy(PartKey, StringComparer.Ordinal).Select(g => $"{g.Key} {N(g.Sum(p => Num(p, "quantity")))}").Order(StringComparer.Ordinal));
        }
    }

    /// <summary>A cut's source as the coverage of its material names it: "lot K-23", "order PO-2/1" or "proposal P-6".</summary>
    private static string SourceKey(JsonObject cut) =>
        Opt(cut, "lot") is { Length: > 0 } lot ? "lot " + lot
        : Opt(cut, "orderNo") is { Length: > 0 } order ? $"order {order}/{NumOpt(cut, "lineNo")}"
        : "proposal " + Opt(cut, "proposalId");

    private static string PartKey(JsonObject part) => Txt(part, "source") switch
    {
        "stock" or "reserved" => "lot " + Opt(part, "lot"),
        "incoming" => $"order {Opt(part, "orderNo")}/{NumOpt(part, "lineNo")}",
        "proposed" => "proposal " + Opt(part, "proposalId"),
        var s => s,
    };

    // ---- texts ----------------------------------------------------------------------------------------------------------------

    public static JsonObject[] Cuts(JsonObject proposal) => Arr(proposal, "cuts");

    /// <summary>A cut as "SOURCE class b=BATCHES used=LENGTH": its source, class, batches and length used.</summary>
    public static string CutText(JsonObject cut) =>
        $"{Txt(cut, "source")} {Txt(cut, "class")} b={N(Num(cut, "batches"))} used={N(Num(cut, "lengthUsed"))}";

    /// <summary>
    /// A cut with the coil's length left and the end piece flag: "SOURCE class b=B used=U left=L[ end]". Erratum PE31: a cut
    /// with 0 left has no end piece (<c>endPiece</c> null, the lot is used up); with length left it is true or false. Any
    /// other shape shows as " endPiece=…" so the expected text fails.
    /// </summary>
    public static string CutLeftText(JsonObject cut)
    {
        var left = Num(cut, "lengthLeft");
        return $"{CutText(cut)} left={N(left)}{EndPieceText(cut, left)}";
    }

    /// <summary>True when the cut's <c>endPiece</c> is null or absent (erratum PE31: 0 m left).</summary>
    public static bool EndPieceIsNull(JsonObject cut) => !cut.TryGetPropertyValue("endPiece", out var node) || node is null;

    private static string EndPieceText(JsonObject cut, decimal left) =>
        left == 0m
            ? (EndPieceIsNull(cut) ? "" : $" endPiece={cut["endPiece"]!.ToJsonString()}")
            : cut["endPiece"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<bool>(out var b)
                ? (b ? " end" : "")
                : EndPieceIsNull(cut) && Txt(cut, "class") is "incoming" or "purchase"
                    ? "" // a virtual coil's end piece is not ruled: absent reads as none, as before PE31
                    : $" endPiece={cut["endPiece"]?.ToJsonString() ?? "null"}";

    /// <summary>A cut's areas (m²) and percentages: "in=… item=… other=… scrap=… yield=…% scrap=…%".</summary>
    public static string AreaText(JsonObject cut) =>
        $"in={N(Num(cut, "inputArea"))} item={N(Num(cut, "itemArea"))} other={N(Num(cut, "otherArea"))} scrap={N(Num(cut, "scrapArea"))} yield={N(Num(cut, "yieldPercent"))}% scrap={N(Num(cut, "scrapPercent"))}%";

    /// <summary>A cut proposal's costs: "material=… byProducts=… operations=… total=… unit=…"; an empty cost (a vendorless
    /// cut supply, planning-extensions PX53) reads "-".</summary>
    public static string CostText(JsonObject proposal)
    {
        string C(string member) => NumOpt(proposal, member) is { } x ? N(x) : "-";
        return $"material={C("materialCost")} byProducts={C("byProductValue")} operations={C("operationCost")} total={C("totalCost")} unit={C("costPerUnit")}";
    }

    /// <summary>A proposal's excess pieces as "ITEM count", in the order given.</summary>
    public static string[] ExcessPieces(JsonObject proposal) =>
        [.. Arr(proposal, "excessPieces").Select(p => $"{Txt(p, "itemNo")} {N(Num(p, "count"))}")];

    /// <summary>The coverage parts of a row that carry a lot class, as "source SOURCE q class".</summary>
    public static string[] ClassParts(JsonObject row) =>
        [.. Arr(row, "coverage").Where(p => Opt(p, "class") is { Length: > 0 }).Select(p => $"{Txt(p, "source")} {PartKey(p)} {N(Num(p, "quantity"))} {Txt(p, "class")}")];

    /// <summary>What a row draws from each proposal, summed over its parts: "P-n q" in proposal id order (number order).</summary>
    public static string[] ProposedBy(JsonObject row) =>
        [.. Arr(row, "coverage").Where(p => Txt(p, "source") == "proposed")
            .GroupBy(p => Opt(p, "proposalId")!, StringComparer.Ordinal)
            .OrderBy(g => int.Parse(g.Key[2..], System.Globalization.CultureInfo.InvariantCulture))
            .Select(g => $"{g.Key} {N(g.Sum(p => Num(p, "quantity")))}")];

    /// <summary>The whole plan with the P2 columns, for "the same plan" comparisons across kernels.</summary>
    public static string CutWhole(this Plan plan) =>
        plan.Whole() + "\n--\n" + string.Join("\n", plan.Proposals.Select(p =>
            $"{Txt(p, "id")}: {string.Join("; ", Cuts(p).Select(c => CutLeftText(c) + " " + AreaText(c)))}"
            + (Cuts(p).Length > 0 ? " | " + CostText(p) + " | excess pieces " + string.Join(",", ExcessPieces(p)) : "")))
        + "\n--\n" + string.Join("\n", plan.Rows.Select(r => string.Join(",", ClassParts(r))));
}
