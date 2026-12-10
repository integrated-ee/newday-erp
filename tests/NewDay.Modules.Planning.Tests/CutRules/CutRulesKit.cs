using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Manufacturing.Tests;
using NewDay.Modules.Planning.Tests.Rules;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.CuttingKit;
using static NewDay.Modules.Planning.Tests.PlanningKit;
using static NewDay.Modules.Planning.Tests.Rules.RulesKit;

namespace NewDay.Modules.Planning.Tests.CutRules;

/// <summary>A cut given with G-RULES: the kernel, its sales order (MRP54–MRP57) or G-PLAN's documents, and the spy.</summary>
public sealed record CutWorld(InMemoryKernel Kernel, PlanningRuleSpy Spy, GPlanDocs? Docs = null, string? So = null);

/// <summary>
/// The X3 givens of docs/specs/planning-extensions.md on the P2 kits: MRP51, MRP54/MRP55 and MRP57 with G-RULES installed
/// (<see cref="PlanningRuleToys"/> with <see cref="CutRuleToys"/>), the same givens without G-RULES as the reference plan,
/// reads through the company's rule session checked for conservation and cut consistency
/// (<see cref="CuttingKit.AssertCutConsistent"/>), and the recorded asks of the cut slot.
/// </summary>
public static class CutRulesKit
{
    public const string CutSlot = PlanningRules.CutCandidateOrderSlot;
    public const string SourcingSlot = PlanningRules.SourcingChoiceSlot;
    public const string SupplySlot = PlanningRules.SupplyOrderSlot;
    public const string LotSlot = PlanningRules.LotSizeSlot;

    public const string RuleProviderMissing = "kernel.rule-provider-missing";
    public const string RuleProviderFailed = "kernel.rule-provider-failed";
    public const string RuleResultInvalid = "kernel.rule-result-invalid";
    public const string RuleReadsExceeded = "kernel.rule-reads-exceeded";

    public static readonly DateOnly Jan10 = new(2027, 1, 10);
    public static readonly DateOnly Jan11 = new(2027, 1, 11);

    // ---- givens -----------------------------------------------------------------------------------------------------------

    /// <summary>MRP51 (G-PLAN, G-PATTERNS) with G-RULES, then <paramref name="more"/>.</summary>
    public static CutWorld Mrp51(GPlanOptions? options = null, bool prefetch = true, params Command[] more)
    {
        var spy = new PlanningRuleSpy();
        var (k, d) = GPlanCut(WithToys(spy, options, prefetch), more);
        return new CutWorld(k, spy, d);
    }

    /// <summary>MRP54's givens (master data, G-PATTERNS, G-SOURCING, no stock or orders) with G-RULES, and SO-5 BLANK 10 requested <paramref name="requested"/> (11 Jan 2027; MRP55: 28 Dec).</summary>
    public static CutWorld Mrp54(DateOnly? requested = null, params Command[] more)
    {
        var spy = new PlanningRuleSpy();
        var k = BaseKernelWith([new PlanningRuleToys(spy)], [.. GPlanParameters(), .. GSourcing(), .. GPatterns(), .. more]);
        return new CutWorld(k, spy, So: ReleasedSale(k, Blank, 10m, requested ?? Jan11));
    }

    /// <summary>MRP54's givens without G-RULES (the reference plan).</summary>
    public static (InMemoryKernel Kernel, string So) Mrp54Plain(DateOnly? requested = null)
    {
        var k = BaseKernel([.. GPlanParameters(), .. GSourcing(), .. GPatterns()]);
        return (k, ReleasedSale(k, Blank, 10m, requested ?? Jan11));
    }

    /// <summary>
    /// MRP57's givens with G-RULES: MRP56 (master data, G-PATTERNS, BLANK-S, COIL-1000 lots K-22 30 m new and K-23 7 m
    /// remnant at 16.00) with a third lot K-26 COIL-1000 of <paramref name="k26Length"/> m (remnant), and SO-6 BLANK 2
    /// requested 14 Dec (SO-7 removed). Read with <c>itemNo=BLANK,BLANK-S</c>.
    /// </summary>
    public static CutWorld Mrp57(decimal k26Length = 5m, IModule[]? modules = null)
    {
        var spy = new PlanningRuleSpy();
        var area = new BomAllocation(AllocationMethod.Physical);
        var k = BaseKernelWith(
            modules ?? [new PlanningRuleToys(spy)],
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
                CoilIn(Coil1000, "K-26", 1000m, k26Length, 16.00m, Dec(3)),
            ]);
        return new CutWorld(k, spy, So: ReleasedSale(k, Blank, 2m, Dec(14)));
    }

    public const string Mrp57Items = Blank + "," + BlankS;

    // ---- reading ----------------------------------------------------------------------------------------------------------

    /// <summary>The plan of <paramref name="items"/> read with the company's rule session, checked as <see cref="CuttingKit.CutPlanAsync"/>.</summary>
    public static Task<Plan> RuleCutPlanAsync(InMemoryKernel kernel, string items, IStateStore? ruleStore = null, CompanyId? company = null) =>
        CutPlanInAsync(RuleScope(kernel, ruleStore, company), Request(items));

    /// <summary>The whole result as canonical JSON (rows, proposals, cuts, warnings and basis), read with the company's rule session.</summary>
    public static async Task<string> RuleCanonicalAsync(InMemoryKernel kernel, string items) =>
        KernelJson.Canonical(await PlanningReads.PlanAsync(RuleScope(kernel), Request(items), PlanningKit.Ct));

    /// <summary>The calls of the cut slot's <paramref name="provider"/>, in call order.</summary>
    public static IReadOnlyList<(CutCandidateOrderRequest Request, CutCandidateOrder Previous, CutCandidateOrder? Result)> CutAsks(PlanningRuleSpy spy, string provider) =>
        spy.Of<CutCandidateOrderRequest, CutCandidateOrder>(provider);

    /// <summary>An entry as one line of text (for failure messages).</summary>
    public static string EntryText(CutCandidateEntry e) =>
        $"{e.Source} {e.Class} {e.Alternative} {e.InputItemNo} lot={e.Lot} order={e.OrderNo}/{e.LineNo} prop={e.ProposalId} coil={e.Coil}/{e.Coils} w={e.Width} avail={e.AvailableLength} on={e.AvailableOn} start={e.CutStart} l={e.PieceLength} n={e.OutputPerBatch} m={e.MaterialCost} cpu={e.CostPerUnit} rank={e.SupplyRank} offer={e.Offer}";
}
