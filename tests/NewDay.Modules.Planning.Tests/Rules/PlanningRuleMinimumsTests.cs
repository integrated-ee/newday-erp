using NewDay.Kernel.Testing;
using NewDay.Modules.Planning.Tests.CutRules;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.Expected;
using static NewDay.Modules.Planning.Tests.PlanningKit;
using static NewDay.Modules.Planning.Tests.Rules.RulesKit;

namespace NewDay.Modules.Planning.Tests.Rules;

/// <summary>
/// docs/specs/planning-extensions.md "<c>planning.lot-size</c> and the two minimums (#600)": the lot-size request carries
/// the effective minimum and multiple (planning.md decision 23) and, separately, the item's and the chosen sourcing's
/// values, so a provider can combine them its own way. PX24b (the request's members in MRP37, MRP10, MRP35 and MRP55b) and
/// PX24c (G-RULES' <c>toy.sourcing-minimum</c> lets the sourcing's minimum win again).
/// </summary>
public sealed class PlanningRuleMinimumsTests
{
    private const string LotSlot = PlanningRules.LotSizeSlot;

    /// <summary>MRP37's given with G-RULES: MRP23 with COIL-1000 <c>minimumQuantity</c> 100 (no item multiple) at PLANT.</summary>
    private static ToyWorld Mrp37(decimal multiple = 0m)
    {
        var w = Mrp23();
        Run(w.Kernel, GPlanParameter(Coil1000, p => p with { SafetyStock = 40m, MinimumQuantity = 100m, OrderMultiple = multiple }));
        return w;
    }

    /// <summary>MRP35's given with G-RULES (MRP30 with both COIL-1000 sourcings blocked; SO-3 80 on 10 Jan 2027), with COIL-1000's minimum and multiple.</summary>
    private static ToyWorld Mrp35(decimal minimum = 0m, decimal multiple = 0m)
    {
        var spy = new PlanningRuleSpy();
        var (k, d) = GPlan(
            WithToys(spy, new GPlanOptions { Sourcing = false }),
            Sourcing(Coil1000, V1, 16.50m, "EUR", 7, 30m, 30m, blocked: true),
            Sourcing(Coil1000, V2, 16.20m, Usd, 21, 30m, 30m, blocked: true),
            GPlanParameter(Coil1000, p => p with { MinimumQuantity = minimum, OrderMultiple = multiple }));
        return new ToyWorld(k, d, spy, ReleasedSale(k, Coil1000, 80m, Jan(10)));
    }

    private static (decimal Minimum, decimal Multiple, decimal ItemMinimum, decimal ItemMultiple, decimal? SourcingMinimum, decimal? SourcingMultiple) Minimums(LotSizeRequest r) =>
        (r.MinimumQuantity, r.OrderMultiple, r.ItemMinimumQuantity, r.ItemOrderMultiple, r.SourcingMinimumQuantity, r.SourcingOrderMultiple);

    // ==== PX24b ============================================================================================================

    [Fact]
    public async Task PX24b_MRP37s_request_has_the_effective_values_and_both_sources()
    {
        // [SCENARIO] PX24b, MRP37: MinimumQuantity 100 (the larger), OrderMultiple 30 (V1's), the item's 100 and 0, V1's 30 and 30.
        var w = Mrp37();
        Bind(w.Kernel, LotSlot, "toy.record-lots");

        var plan = await RulePlanAsync(w.Kernel, Coil1000);

        var ask = Assert.Single(w.Spy.Of<LotSizeRequest, LotSize>("toy.record-lots"));
        Assert.Equal(
            new LotSizeRequest(Company, Plant, Coil1000, ProposalKind.Purchase, "P-1", V1, null, Dec(13), Dec(20), 59m, 100m, 30m, false, null, null, 100m, 0m, 30m, 30m),
            ask.Request);
        Assert.Equal(new LotSize(120m, null), ask.Previous);
        Assert.Equal([$"P-1 purchase {Coil1000} {V1Name} 16.5 EUR q=120 excess=61 order 2026-12-13 due 2026-12-20 for [{w.So3}/1 59]"], plan.AllProposals);
    }

    [Fact]
    public async Task PX24b_edge_MRP37cs_request_carries_the_items_multiple_although_the_sourcings_is_used()
    {
        // PX24b on MRP37c (item multiple 25): OrderMultiple stays V1's 30; ItemOrderMultiple is the item's 25.
        var w = Mrp37(multiple: 25m);
        Bind(w.Kernel, LotSlot, "toy.record-lots");

        await RulePlanAsync(w.Kernel, Coil1000);

        var ask = Assert.Single(w.Spy.Of<LotSizeRequest, LotSize>("toy.record-lots"));
        Assert.Equal((100m, 30m, 100m, 25m, (decimal?)30m, (decimal?)30m), Minimums(ask.Request));
        Assert.Equal(new LotSize(120m, null), ask.Previous);
    }

    [Fact]
    public async Task PX24b_in_PX24s_givens_production_requests_have_the_items_zeros_and_no_sourcing_values()
    {
        // [SCENARIO] PX24b, PX24's givens (MRP10): P-1 DOOR and P-2 BLANK (asked twice, new and joined) have
        // ItemMinimumQuantity 0, ItemOrderMultiple 0 and both sourcing members null.
        var w = Mrp10();
        Bind(w.Kernel, LotSlot, "toy.record-lots");

        await RulePlanAsync(w.Kernel, Door);

        var asks = w.Spy.Of<LotSizeRequest, LotSize>("toy.record-lots");
        Assert.Equal([(Door, "P-1"), (Blank, "P-2"), (Blank, "P-2")], asks.Select(a => (a.Request.ItemNo, a.Request.ProposalId)));
        Assert.All(asks, a => Assert.Equal((0m, 0m, 0m, 0m, (decimal?)null, (decimal?)null), Minimums(a.Request)));
    }

    [Fact]
    public async Task PX24b_edge_a_production_request_carries_the_items_minimum_and_multiple_and_no_sourcing_values()
    {
        // PX24b on MRP27/MRP37f (DOOR minimum 10, multiple 5): the effective values are the item's; sourcing members null.
        var w = Mrp10();
        Run(w.Kernel, GPlanParameter(Door, p => p with { MinimumQuantity = 10m, OrderMultiple = 5m }));
        Bind(w.Kernel, LotSlot, "toy.record-lots");

        await RulePlanAsync(w.Kernel, Door);

        var door = Assert.Single(w.Spy.Of<LotSizeRequest, LotSize>("toy.record-lots"), a => a.Request.ItemNo == Door);
        Assert.Equal((10m, 5m, 10m, 5m, (decimal?)null, (decimal?)null), Minimums(door.Request));
        Assert.Equal(new LotSize(10m, null), door.Previous);
    }

    [Fact]
    public async Task PX24b_in_MRP35s_givens_a_purchase_without_a_vendor_has_no_sourcing_values()
    {
        // [SCENARIO] PX24b, MRP35's givens (both sourcings blocked): VendorId and both sourcing members null; the minimum
        // is the item's (0).
        var w = Mrp35();
        Bind(w.Kernel, LotSlot, "toy.record-lots");

        await RulePlanAsync(w.Kernel, Coil1000);

        var ask = Assert.Single(w.Spy.Of<LotSizeRequest, LotSize>("toy.record-lots"));
        Assert.Equal(
            new LotSizeRequest(Company, Plant, Coil1000, ProposalKind.Purchase, "P-1", null, null, Jan(3), Jan(10), 19m, 0m, 0m, false, null, null, 0m, 0m, null, null),
            ask.Request);
        Assert.Equal(new LotSize(19m, null), ask.Previous);
    }

    [Fact]
    public async Task PX24b_edge_in_MRP37es_givens_the_minimum_is_the_items_never_a_blocked_sourcings()
    {
        // PX24b on MRP37e (COIL-1000 minimum 25, multiple 10, sourcings blocked at 30 and 30): the effective values and
        // the item's are 25 and 10; the sourcing members are null; the built-in answers 30.
        var w = Mrp35(25m, 10m);
        Bind(w.Kernel, LotSlot, "toy.record-lots");

        await RulePlanAsync(w.Kernel, Coil1000);

        var ask = Assert.Single(w.Spy.Of<LotSizeRequest, LotSize>("toy.record-lots"));
        Assert.Null(ask.Request.VendorId);
        Assert.Equal((25m, 10m, 25m, 10m, (decimal?)null, (decimal?)null), Minimums(ask.Request));
        Assert.Equal(new LotSize(30m, null), ask.Previous);
    }

    [Fact]
    public async Task PX24b_in_MRP55bs_givens_the_cut_steps_request_has_the_items_90_and_V1s_60()
    {
        // [SCENARIO] PX24b, MRP55b's givens: the cut step's request for P-1 COIL-2000 has MinimumQuantity 90, OrderMultiple 60,
        // ItemMinimumQuantity 90, SourcingMinimumQuantity 60, SourcingOrderMultiple 60 (COIL-2000 sets no item multiple: 0).
        // It is the one lot-size ask of the read (PX49), at creation, with Cut set; the built-in answers 120.
        var w = CutRulesKit.Mrp54(Dec(28), GPlanParameter(Coil2000, p => p with { MinimumQuantity = 90m }));
        Bind(w.Kernel, LotSlot, "toy.record-lots");

        var plan = await CutRulesKit.RuleCutPlanAsync(w.Kernel, Blank);

        var ask = Assert.Single(w.Spy.Of<LotSizeRequest, LotSize>("toy.record-lots"));
        Assert.Equal((Coil2000, ProposalKind.Purchase, "P-1", (Guid?)V1), (ask.Request.ItemNo, ask.Request.Kind, ask.Request.ProposalId, ask.Request.VendorId));
        Assert.NotNull(ask.Request.Cut);
        Assert.Equal((90m, 60m, 90m, 0m, (decimal?)60m, (decimal?)60m), Minimums(ask.Request));
        Assert.Equal(new LotSize(120m, null), ask.Previous);
        Assert.Equal(120m, Num(plan.Proposal("P-1"), "quantity"));
    }

    // ==== PX24c ============================================================================================================

    [Fact]
    public async Task PX24c_toy_sourcing_minimum_lets_the_sourcings_minimum_win_so_MRP37s_P1_is_60()
    {
        // [SCENARIO] PX24c: MRP37 bound to toy.sourcing-minimum: 59 → V1's 30 → 59 → multiple 30 → 60, excess 1 (the
        // built-in's 120 is the provider's previous). The rows are MRP23's.
        var w = Mrp37();
        Bind(w.Kernel, LotSlot, PlanningRuleToys.SourcingMinimum);

        var plan = await RulePlanAsync(w.Kernel, Coil1000);

        Assert.Equal(Mrp23Rows(w.Docs, w.So3!), plan.AllRows);
        Assert.Equal(Mrp23Proposals(w.So3!), plan.AllProposals);
        var p1 = plan.Proposal("P-1");
        Assert.Equal((60m, 1m), (Num(p1, "quantity"), Num(p1, "excess")));
        var ask = Assert.Single(w.Spy.Of<LotSizeRequest, LotSize>(PlanningRuleToys.SourcingMinimum));
        Assert.Equal((new LotSize(120m, null), (LotSize?)new LotSize(60m, null)), (ask.Previous, ask.Result));
    }

    [Fact]
    public async Task PX24c_the_proposals_query_answers_60_with_the_plans_basis()
    {
        // [SCENARIO] PX24c through planning.proposals?itemNo=COIL-1000…
        var w = Mrp37();
        Bind(w.Kernel, LotSlot, PlanningRuleToys.SourcingMinimum);
        var plan = await RulePlanAsync(w.Kernel, Coil1000);

        var page = await RulePageAsync(w.Kernel, PlanningReadNames.Proposals, Filters(Coil1000, AsOf));

        var row = WireJson(Assert.Single(page.Rows));
        Assert.Equal(Mrp23Proposals(w.So3!)[0], ProposalText(row));
        Assert.Equal(plan.Basis, Txt(row, "basis"));
    }

    [Fact]
    public async Task PX24c_the_basis_includes_the_binding_record()
    {
        // [SCENARIO] PX24c "The basis includes the binding record": the basis is a hash, so it is shown by change (PXE8).
        // Binding moves it; binding built-in and then the same provider again (version 3) moves it again without
        // changing the plan. Binding the provider it already has saves nothing (rule-bindings decision 5), so it is not used.
        var w = Mrp37();
        var unbound = await RulePlanAsync(w.Kernel, Coil1000);
        Bind(w.Kernel, LotSlot, PlanningRuleToys.SourcingMinimum);
        var first = await RulePlanAsync(w.Kernel, Coil1000);

        Bind(w.Kernel, LotSlot, NewDay.Kernel.RuleBindings.BuiltIn);
        Bind(w.Kernel, LotSlot, PlanningRuleToys.SourcingMinimum);
        var second = await RulePlanAsync(w.Kernel, Coil1000);

        Assert.Equal(120m, Num(unbound.Proposal("P-1"), "quantity"));
        Assert.NotEqual(unbound.Basis, first.Basis);
        Assert.Equal(first.AllProposals, second.AllProposals);
        Assert.Equal(first.AllRows, second.AllRows);
        Assert.NotEqual(first.Basis, second.Basis);
    }

    [Fact]
    public async Task PX24c_edge_with_no_sourcing_values_the_provider_answers_previous()
    {
        // toy.sourcing-minimum's "otherwise previous": on MRP37e (no vendor; sourcing members null) the plan is the built-in's
        // 30 (19 → 25 → 10s), and on MRP27 (a production proposal) DOOR's 10.
        var noVendor = Mrp35(25m, 10m);
        Bind(noVendor.Kernel, LotSlot, PlanningRuleToys.SourcingMinimum);
        var plan = await RulePlanAsync(noVendor.Kernel, Coil1000);
        Assert.Equal([$"P-1 purchase {Coil1000} no-vendor - q=30 excess=11 order 2027-01-03 due 2027-01-10 for [{noVendor.So3}/1 19]"], plan.AllProposals);

        var production = Mrp10();
        Run(production.Kernel, GPlanParameter(Door, p => p with { MinimumQuantity = 10m, OrderMultiple = 5m }));
        Bind(production.Kernel, LotSlot, PlanningRuleToys.SourcingMinimum);
        var doors = await RulePlanAsync(production.Kernel, Door);
        Assert.Equal(10m, Num(doors.Proposal("P-1"), "quantity"));
        Assert.All(production.Spy.Of<LotSizeRequest, LotSize>(PlanningRuleToys.SourcingMinimum), a => Assert.Equal(a.Previous, a.Result));
    }

    [Theory]
    [InlineData(59, 30, 30, 100, 60)] // PX24c
    [InlineData(59, 0, 30, 100, 120)] // the sourcing sets no minimum: the item's
    [InlineData(59, 0, 0, 100, 100)] // ... and no multiple
    [InlineData(10, 30, 0, 100, 30)] // the sourcing's minimum wins although the item's is larger
    [InlineData(59, 0, 0, 0, 59)] // nothing set
    public void PX24c_edge_toy_sourcing_minimum_as_the_spec_words_it(int served, int sourcingMinimum, int multiple, int itemMinimum, int quantity)
    {
        // The G-RULES row of toy.sourcing-minimum, on a hand-built purchase request (OrderMultiple is the effective one).
        var request = new LotSizeRequest(Company, Plant, Coil1000, ProposalKind.Purchase, "P-1", V1, null, Dec(13), Dec(20), served, Math.Max(sourcingMinimum, itemMinimum), multiple, false, null)
            with { ItemMinimumQuantity = itemMinimum, SourcingMinimumQuantity = sourcingMinimum, SourcingOrderMultiple = multiple };

        Assert.Equal(new LotSize(quantity, null), PlanningRuleToys.SourcingMinimumSize(request, new LotSize(-1m, null)));
        Assert.Equal(new LotSize(-1m, null), PlanningRuleToys.SourcingMinimumSize(request with { SourcingMinimumQuantity = null }, new LotSize(-1m, null)));
    }
}
