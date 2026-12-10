using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.Expected;
using static NewDay.Modules.Planning.Tests.PlanningKit;
using static NewDay.Modules.Planning.Tests.Rules.RulesKit;

namespace NewDay.Modules.Planning.Tests.Rules;

/// <summary>
/// docs/specs/planning-extensions.md X1 scenarios PX3 and PX5–PX29 (PX13 is <see cref="PlanningRulePlannerTests"/>, PX1
/// and PX4 are in NewDay.Contracts.Tests): the planner asks the four rules through the read's rule session, the bound
/// provider's answer changes the plan exactly as the spec's expected rows say, a refused rule refuses the read with the
/// kernel's typed error, and bindings and provider reads enter the basis. In memory, G-PLAN with G-RULES; every plan
/// read is checked for conservation (<see cref="PlanningKit.AssertConsistent"/>).
/// </summary>
public sealed class PlanningRuleScenarioTests
{
    private const string SourcingSlot = PlanningRules.SourcingChoiceSlot;
    private const string DemandSlot = PlanningRules.DemandOrderSlot;
    private const string SupplySlot = PlanningRules.SupplyOrderSlot;
    private const string LotSlot = PlanningRules.LotSizeSlot;

    private const string RuleProviderMissing = "kernel.rule-provider-missing";
    private const string RuleProviderFailed = "kernel.rule-provider-failed";
    private const string RuleResultInvalid = "kernel.rule-result-invalid";
    private const string RuleReadsExceeded = "kernel.rule-reads-exceeded";

    private static string PreferredVendorOf(string item) => PlanningRuleToys.PreferredVendor(Company, item).ToString();

    /// <summary>PX5's proposal: V2, 16.20 USD, order 7 Dec, due 28 Dec, late, 60 (minimum 30, multiple 30).</summary>
    private static string[] Px5Proposals(string so3) =>
        [$"P-1 purchase {Coil1000} {V2Name} 16.2 USD q=60 excess=1 order 2026-12-07 due 2026-12-28 late for [{so3}/1 59]"];

    private static string[] Px5Rows(GPlanDocs d, string so3) =>
    [
        Mrp23Rows(d, so3)[0],
        Mrp23Rows(d, so3)[1],
        $"{Coil1000} sales-line {so3}/1 2026-12-20 80: incoming {d.Po2}/1 2026-12-16 21, proposed P-1 59 late => late",
    ];

    // ==== §1 Declarations and the default ===============================================================================

    [Fact]
    public async Task PX3_installed_but_unbound_providers_never_run_and_the_plan_and_basis_are_MRP23s()
    {
        // [SCENARIO] PX3: the reference is MRP23 on a kernel without G-RULES, read without a rule session.
        var w = Mrp23();
        var (plain, _, _) = Mrp23Plain();
        var reference = await PlanAsync(plain, Coil1000);

        var plan = await RulePlanAsync(w.Kernel, Coil1000);

        Assert.Equal(Mrp23Rows(w.Docs, w.So3!), plan.AllRows);
        Assert.Equal(Mrp23Proposals(w.So3!), plan.AllProposals);
        Assert.Equal(reference.Whole(), plan.Whole());
        Assert.Equal(reference.Basis, plan.Basis);
        Assert.Equal(0, w.Spy.AllCalls);
        Assert.Empty(w.Spy.Asks);
    }

    // ==== §2 Sourcing ====================================================================================================

    [Fact]
    public async Task PX5_bound_to_prefer_v2_P1_is_from_V2_late_and_the_basis_moves()
    {
        // [SCENARIO] PX5
        var w = Mrp23();
        var unbound = await RulePlanAsync(w.Kernel, Coil1000);

        Bind(w.Kernel, SourcingSlot, "toy.prefer-v2");
        var plan = await RulePlanAsync(w.Kernel, Coil1000);

        Assert.Equal(Px5Rows(w.Docs, w.So3!), plan.AllRows);
        Assert.Equal(Px5Proposals(w.So3!), plan.AllProposals);
        var p1 = plan.Proposal("P-1");
        Assert.Equal((V2.ToString("D"), "USD", 16.200000m), (Opt(p1, "vendorId"), Opt(p1, "currency"), Num(p1, "unitPrice")));
        Assert.True(Bool(p1, "late"));
        Assert.Equal("late", Txt(plan.Row(Coil1000, $"{w.So3}/1"), "status"));
        Assert.NotEqual(unbound.Basis, plan.Basis);
        Assert.Equal(1, w.Spy["toy.prefer-v2"]);
    }

    [Fact]
    public async Task PX5_the_proposals_query_returns_the_same_proposal_and_basis()
    {
        // [SCENARIO] PX5 through planning.proposals?itemNo=COIL-1000…
        var w = Mrp23();
        Bind(w.Kernel, SourcingSlot, "toy.prefer-v2");
        var plan = await RulePlanAsync(w.Kernel, Coil1000);

        var page = await RulePageAsync(w.Kernel, PlanningReadNames.Proposals, Filters(Coil1000, AsOf));

        var row = WireJson(Assert.Single(page.Rows));
        Assert.Equal(Px5Proposals(w.So3!)[0], ProposalText(row));
        Assert.Equal(plan.Basis, Txt(row, "basis"));
    }

    [Fact]
    public async Task PX6_bound_back_to_built_in_the_rows_are_MRP23s_but_the_basis_has_the_binding_at_version_2()
    {
        // [SCENARIO] PX6
        var w = Mrp23();
        var unbound = await RulePlanAsync(w.Kernel, Coil1000);
        Bind(w.Kernel, SourcingSlot, "toy.prefer-v2");
        var bound = await RulePlanAsync(w.Kernel, Coil1000);

        Bind(w.Kernel, SourcingSlot, RuleBindings.BuiltIn);
        w.Spy.Reset();
        var plan = await RulePlanAsync(w.Kernel, Coil1000);

        Assert.Equal(Mrp23Rows(w.Docs, w.So3!), plan.AllRows);
        Assert.Equal(Mrp23Proposals(w.So3!), plan.AllProposals);
        Assert.NotEqual(unbound.Basis, plan.Basis);
        Assert.NotEqual(bound.Basis, plan.Basis);
        Assert.Equal(0, w.Spy.AllCalls);
    }

    [Fact]
    public async Task PX7_a_declining_provider_gives_the_no_vendor_proposal_with_sourcing_declined_not_no_sourcing()
    {
        // [SCENARIO] PX7: the item's 7-day lead time and no minimum or multiple, as the no-sourcing path.
        var w = Mrp23();
        Bind(w.Kernel, SourcingSlot, "toy.decline");

        var plan = await RulePlanAsync(w.Kernel, Coil1000);

        Assert.Equal([$"P-1 purchase {Coil1000} no-vendor - q=59 excess=0 order 2026-12-13 due 2026-12-20 for [{w.So3}/1 59]"], plan.AllProposals);
        Assert.Null(Opt(plan.Proposal("P-1"), "vendorId"));
        Assert.Equal(
            $"{Coil1000} sales-line {w.So3}/1 2026-12-20 80: incoming {w.Docs.Po2}/1 2026-12-16 21, proposed P-1 59 => proposed",
            RowText(plan.Row(Coil1000, $"{w.So3}/1")));
        Assert.Contains($"planning.sourcing-declined itemNo {{item={Coil1000}, provider=toy.decline}}", plan.Warnings);
        Assert.DoesNotContain(plan.Warnings, x => x.StartsWith("planning.no-sourcing", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PX7_edge_unbound_no_sourcing_still_warns_no_sourcing_and_never_sourcing_declined()
    {
        // Decision 12: "The built-in rule never declines, so the warning never appears unbound." MRP35's given (every
        // sourcing blocked), read with a rule session and no binding.
        var spy = new PlanningRuleSpy();
        var (k, _) = GPlan(
            WithToys(spy, new GPlanOptions { Sourcing = false }),
            [Sourcing(Coil1000, V1, 16.50m, "EUR", 7, 30m, 30m, blocked: true), Sourcing(Coil1000, V2, 16.20m, Usd, 21, 30m, 30m, blocked: true)]);
        ReleasedSale(k, Coil1000, 80m, Jan(10));

        var plan = await RulePlanAsync(k, Coil1000);

        Assert.Contains($"planning.no-sourcing {{item={Coil1000}}}", plan.WarningsByCode());
        Assert.DoesNotContain(plan.Warnings, x => x.StartsWith("planning.sourcing-declined", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PX8_an_index_outside_the_candidates_refuses_the_read_with_rule_result_invalid()
    {
        // [SCENARIO] PX8
        var w = Mrp23();
        Bind(w.Kernel, SourcingSlot, "toy.index-out");

        var error = await RuleRefusedAsync(w.Kernel, Coil1000);

        AssertRuleRefusal(error, RuleResultInvalid, SourcingSlot, "toy.index-out");
        Assert.Equal("The choice must be one of the 2 candidates.", ArgOf(error, "problem"));
        Assert.Equal("rule-binding.set", error.Suggestion?.Command);
    }

    [Fact]
    public async Task PX8_both_plan_queries_refuse_with_the_same_error_and_return_no_rows()
    {
        // Decision 8: planning.requirements and planning.proposals refuse with the rule's error; a partial plan is never returned.
        var w = Mrp23();
        Bind(w.Kernel, SourcingSlot, "toy.index-out");

        foreach (var query in new[] { PlanningReadNames.Requirements, PlanningReadNames.Proposals, PlanningReadNames.Plan })
        {
            var error = await RulePageRefusedAsync(w.Kernel, query, Filters(Coil1000, AsOf));
            AssertRuleRefusal(error, RuleResultInvalid, SourcingSlot, "toy.index-out");
        }
    }

    [Fact]
    public async Task PX9_a_provider_reading_its_own_record_chooses_V2_in_one_discovery_one_load_one_real_pass()
    {
        // [SCENARIO] PX9
        var w = Mrp23();
        Prefer(w.Kernel, Coil1000, V2);
        Bind(w.Kernel, SourcingSlot, "toy.preferred-vendor");
        var store = new StreamRecordingStore(w.Kernel);

        var plan = await RulePlanAsync(w.Kernel, Coil1000, store);

        Assert.Equal(Px5Rows(w.Docs, w.So3!), plan.AllRows);
        Assert.Equal(Px5Proposals(w.So3!), plan.AllProposals);

        // One real pass: the provider ran once for the one purchase need and never failed on a missing stream; the
        // discovery pass asked its prefetch; the record was loaded once.
        Assert.Equal(1, w.Spy["toy.preferred-vendor"]);
        Assert.True(w.Spy.Prefetches("toy.preferred-vendor") >= 1, "A provider with a prefetch is asked for it in a discovery pass.");
        Assert.Equal(1, store.Of(PlanningRuleToys.PreferredVendorCategory).GetValueOrDefault(PreferredVendorOf(Coil1000)));
    }

    [Fact]
    public async Task PX9_the_providers_record_is_in_the_basis()
    {
        // [SCENARIO] PX9 "The basis also includes toy-preferred-vendor/{company}:COIL-1000@1": the basis is a hash, so it
        // is shown by change (erratum PXE8): saving the same vendor again (version 2) changes the basis, not the plan.
        var w = Mrp23();
        Prefer(w.Kernel, Coil1000, V2);
        Bind(w.Kernel, SourcingSlot, "toy.preferred-vendor");
        var first = await RulePlanAsync(w.Kernel, Coil1000);

        Prefer(w.Kernel, Coil1000, V2);
        var second = await RulePlanAsync(w.Kernel, Coil1000);

        Assert.Equal(first.Whole(), second.Whole());
        Assert.NotEqual(first.Basis, second.Basis);
    }

    [Fact]
    public async Task PX10_without_the_providers_record_the_plan_is_MRP23s_and_creating_the_record_moves_the_basis()
    {
        // [SCENARIO] PX10 (RB104): the absent record is read at @0; creating it, even naming V1, changes the basis.
        var w = Mrp23();
        var unbound = await RulePlanAsync(w.Kernel, Coil1000);
        Bind(w.Kernel, SourcingSlot, "toy.preferred-vendor");

        var absent = await RulePlanAsync(w.Kernel, Coil1000);
        Assert.Equal(Mrp23Rows(w.Docs, w.So3!), absent.AllRows);
        Assert.Equal(Mrp23Proposals(w.So3!), absent.AllProposals);
        Assert.NotEqual(unbound.Basis, absent.Basis);
        Assert.Equal(1, w.Spy["toy.preferred-vendor"]);

        Prefer(w.Kernel, Coil1000, V1);
        var created = await RulePlanAsync(w.Kernel, Coil1000);
        Assert.Equal(absent.Whole(), created.Whole());
        Assert.NotEqual(absent.Basis, created.Basis);
    }

    [Fact]
    public async Task PX11_a_cursor_read_before_the_providers_record_changed_is_refused_plan_changed()
    {
        // [SCENARIO] PX11
        var w = Mrp23();
        Prefer(w.Kernel, Coil1000, V2);
        Bind(w.Kernel, SourcingSlot, "toy.preferred-vendor");
        var page1 = await RulePageAsync(w.Kernel, PlanningReadNames.Requirements, Filters(Coil1000, AsOf), limit: 1);
        Assert.NotNull(page1.Next);

        Prefer(w.Kernel, Coil1000, V1);
        var error = await RulePageRefusedAsync(w.Kernel, PlanningReadNames.Requirements, Filters(Coil1000, AsOf), page1.Next);

        Assert.Equal(("planning.plan-changed", "after"), (error.Code, error.Field));
    }

    [Fact]
    public async Task PX11_a_binding_change_between_pages_is_refused_plan_changed_too()
    {
        // Decision 7: "Paging with a cursor whose basis has changed, a binding change included, is refused".
        var w = Mrp23();
        var page1 = await RulePageAsync(w.Kernel, PlanningReadNames.Requirements, Filters(Coil1000, AsOf), limit: 1);
        Assert.NotNull(page1.Next);

        Bind(w.Kernel, SourcingSlot, "toy.prefer-v2");
        var error = await RulePageRefusedAsync(w.Kernel, PlanningReadNames.Requirements, Filters(Coil1000, AsOf), page1.Next);

        Assert.Equal(("planning.plan-changed", "after"), (error.Code, error.Field));
    }

    private static readonly CompanyId Teine = new(new Guid("00000000-0000-4000-8000-00000000549b"));

    private static CommandContext InTeine => P with { Company = Teine };

    /// <summary>MRP47's "Teine OÜ": its own DOOR (purchased, no sourcing) and a released SO DOOR 3.</summary>
    private static string GivenTeine(InMemoryKernel k)
    {
        Command[] teine =
        [
            new CreateCompany(Id(), Teine.Value, "Teine OÜ", "87654321", "EUR", "EE", new DateOnly(2026, 1, 1)),
            .. Books().Skip(1),
            Item(Door, "Uks", "PCS", Products, CostingMethod.Fifo),
        ];
        foreach (var command in teine)
        {
            Run(k, command, InTeine);
        }

        var so = No(Run(k, new CreateSalesOrder(Id(), C1, Dec(3), Plant, [new SalesOrderLineInput(Door, 3m, 99.00m)], RequestedDate: Dec(14)), InTeine), "SO");
        Run(k, new ReleaseSalesOrder(Id(), so), InTeine);
        Run(k, Params(Door, PlanningReplenishment.Purchase), InTeine);
        return so;
    }

    [Fact]
    public async Task PX12_a_binding_in_Demo_changes_nothing_in_another_companys_plan()
    {
        // [SCENARIO] PX12: Demo OÜ bound to toy.prefer-v2 (PX5); the second company has no binding. Its plan, read before and
        // after Demo's binding, is identical, basis included, and Demo's provider never runs for it.
        var w = Mrp23();
        var so = GivenTeine(w.Kernel);
        var before = await RulePlanAsync(w.Kernel, Door, company: Teine);

        Bind(w.Kernel, SourcingSlot, "toy.prefer-v2");
        w.Spy.Reset();
        var after = await RulePlanAsync(w.Kernel, Door, company: Teine);

        Assert.Equal([$"P-1 purchase {Door} no-vendor - q=3 excess=0 order 2026-12-14 due 2026-12-14 for [{so}/1 3]"], after.AllProposals);
        Assert.Equal(before.Whole(), after.Whole());
        Assert.Equal(before.Basis, after.Basis);
        Assert.Equal(0, w.Spy.AllCalls);
        Assert.Equal(Px5Proposals(w.So3!), (await RulePlanAsync(w.Kernel, Coil1000)).AllProposals);
    }

    [Fact]
    public async Task PX12_a_binding_in_another_company_changes_nothing_in_Demos_MRP23()
    {
        // [SCENARIO] PX12, the other direction (erratum PXE6): the second company bound to toy.prefer-v2; Demo's MRP23 read
        // is identical to MRP23, basis included.
        var w = Mrp23();
        GivenTeine(w.Kernel);
        var before = await RulePlanAsync(w.Kernel, Coil1000);

        Bind(w.Kernel, SourcingSlot, "toy.prefer-v2", InTeine);
        w.Spy.Reset();
        var after = await RulePlanAsync(w.Kernel, Coil1000);

        Assert.Equal(Mrp23Rows(w.Docs, w.So3!), after.AllRows);
        Assert.Equal(Mrp23Proposals(w.So3!), after.AllProposals);
        Assert.Equal(before.Basis, after.Basis);
        Assert.Equal(0, w.Spy.AllCalls);
    }

    // ==== §3 Demand and supply order =====================================================================================

    [Fact]
    public async Task PX14_sales_first_covers_SO3_from_stock_and_PO2_and_the_safety_stock_joins_P1_late()
    {
        // [SCENARIO] PX14 (erratum PXE12 for the details the spec leaves to MRP23's rules): the safety stock (7 Dec) cannot
        // take P-1's excess, available from its due date 20 Dec, so it joins P-1, whose dates stay.
        var w = Mrp23();
        Bind(w.Kernel, DemandSlot, "toy.sales-first");

        var plan = await RulePlanAsync(w.Kernel, Coil1000);

        Assert.Equal(
        [
            $"{Coil1000} safety-stock - 2026-12-07 40: proposed P-1 40 late => late",
            $"{Coil1000} production-component {w.Docs.Mo2}/1 2026-12-08 6: reserved K-22 6 => covered",
            $"{Coil1000} sales-line {w.So3}/1 2026-12-20 80: stock K-22 24, stock K-23 7, incoming {w.Docs.Po2}/1 2026-12-16 30, proposed P-1 19 => proposed",
        ],
            plan.AllRows);
        Assert.Equal([$"P-1 purchase {Coil1000} {V1Name} 16.5 EUR q=60 excess=1 order 2026-12-13 due 2026-12-20 for [{w.So3}/1 19, safety-stock 40]"], plan.AllProposals);

        // Asked once per item and phase (decision 6): Firm with the three demands, Net with SO-3/1 19 and the safety stock 40.
        var asks = w.Spy.Of<DemandOrderRequest, DemandOrder>("toy.sales-first");
        Assert.Equal([PlanningPhase.Firm, PlanningPhase.Net], asks.Select(a => a.Request.Phase));
        Assert.Equal([3, 2], asks.Select(a => a.Request.Demands.Count));
        Assert.Equal([1, 2, 0], asks[0].Result!.Order);
    }

    [Fact]
    public async Task PX15_the_firm_request_lists_MRP23s_three_demands_in_canonical_order_and_the_built_in_answers_2_0_1()
    {
        // [SCENARIO] PX15, through a recording provider that answers previous (the built-in's answer).
        var w = Mrp23();
        Bind(w.Kernel, DemandSlot, "toy.record-demands");

        var plan = await RulePlanAsync(w.Kernel, Coil1000);

        Assert.Equal(Mrp23Rows(w.Docs, w.So3!), plan.AllRows);
        var asks = w.Spy.Of<DemandOrderRequest, DemandOrder>("toy.record-demands").Where(a => a.Request.ItemNo == Coil1000).ToArray();
        Assert.Equal([PlanningPhase.Firm, PlanningPhase.Net], asks.Select(a => a.Request.Phase));

        var firm = asks[0];
        Assert.Equal((Company, Plant, AsOf), (firm.Request.Company, firm.Request.LocationCode, firm.Request.AsOf));
        Assert.Equal(
        [
            new DemandEntry(RequirementKind.ProductionComponent, w.Docs.Mo2, 1, Dec(8), false, 6m),
            new DemandEntry(RequirementKind.SalesLine, w.So3, 1, Dec(20), false, 80m),
            new DemandEntry(RequirementKind.SafetyStock, null, 0, Dec(7), false, 40m),
        ],
            firm.Request.Demands);
        Assert.All(firm.Request.Demands, d => Assert.DoesNotContain('/', d.Document ?? ""));
        Assert.Equal([2, 0, 1], firm.Previous.Order);

        // Net: what remains of SO-3/1 after phase 1 (Quantity is what remains).
        Assert.Equal([new DemandEntry(RequirementKind.SalesLine, w.So3, 1, Dec(20), false, 59m)], asks[1].Request.Demands);
        Assert.Equal([0], asks[1].Previous.Order);
    }

    [Fact]
    public async Task PX15_edge_a_past_due_demand_is_dated_asOf_and_marked_past_due()
    {
        // Fields (M8): Date is the planning date, moved up to asOf when past due. MRP12's SO-1 requested 1 Dec.
        var spy = new PlanningRuleSpy();
        var (k, d) = GPlan(WithToys(spy, new GPlanOptions { So1Requested = Dec(1) }));
        Bind(k, DemandSlot, "toy.record-demands");

        await RulePlanAsync(k, Door);

        var firm = spy.Of<DemandOrderRequest, DemandOrder>("toy.record-demands").Single(a => a.Request.ItemNo == Door && a.Request.Phase == PlanningPhase.Firm);
        Assert.Equal([new DemandEntry(RequirementKind.SalesLine, d.So1, 1, Dec(7), true, 10m)], firm.Request.Demands);
    }

    [Fact]
    public async Task PX15_edge_planned_component_demand_names_the_proposal_without_the_line_and_is_asked_in_the_net_phase()
    {
        // MRP10: BLANK's Net request holds MO-1/1's remaining 1 and P-1/1 4 (Document "P-1", line 1).
        var w = Mrp10();
        Bind(w.Kernel, DemandSlot, "toy.record-demands");

        await RulePlanAsync(w.Kernel, Door);

        var net = w.Spy.Of<DemandOrderRequest, DemandOrder>("toy.record-demands").Single(a => a.Request.ItemNo == Blank && a.Request.Phase == PlanningPhase.Net);
        Assert.Equal(
        [
            new DemandEntry(RequirementKind.ProductionComponent, w.Docs.Mo1, 1, Dec(9), false, 1m),
            new DemandEntry(RequirementKind.PlannedComponent, "P-1", 1, Dec(12), false, 4m),
        ],
            net.Request.Demands);

        // COIL-2000 has no firm demand, so it is not asked for phase 1 (decision 6).
        Assert.DoesNotContain(w.Spy.Of<DemandOrderRequest, DemandOrder>("toy.record-demands"), a => a.Request.ItemNo == Coil2000 && a.Request.Phase == PlanningPhase.Firm);
    }

    [Fact]
    public async Task PX16_an_order_with_a_demand_twice_refuses_the_read()
    {
        // [SCENARIO] PX16
        var w = Mrp23();
        Bind(w.Kernel, DemandSlot, "toy.demand-dup");

        var error = await RuleRefusedAsync(w.Kernel, Coil1000);

        AssertRuleRefusal(error, RuleResultInvalid, DemandSlot, "toy.demand-dup");
        Assert.Equal("The order must list each of the 3 demands exactly once.", ArgOf(error, "problem"));
    }

    [Fact]
    public async Task PX17_reversed_lots_give_MO2s_no_lot_reservation_from_K23_and_SO3_takes_K23_then_K22()
    {
        // [SCENARIO] PX17
        var w = Mrp20();
        Bind(w.Kernel, SupplySlot, "toy.reverse-lots");

        var plan = await RulePlanAsync(w.Kernel, Coil1000);

        Assert.Equal(
        [
            $"{Coil1000} production-component {w.Docs.Mo2}/1 2026-12-08 6: reserved K-23 6 => covered",
            $"{Coil1000} sales-line {w.So3}/1 2026-12-09 30: stock K-23 1, stock K-22 29 => covered",
        ],
            plan.AllRows);
        Assert.Empty(plan.Proposals);

        // No lot is taken beyond its on-hand quantity (K-22 30, K-23 7: the supplies the provider was offered).
        var request = Assert.Single(w.Spy.Of<SupplyOrderRequest, SupplyOrder>("toy.reverse-lots"), a => a.Request.ItemNo == Coil1000).Request;
        Assert.Equal(
        [
            new SupplyEntry(CoverageSource.Stock, "K-22", null, null, null, 0, null, 30m),
            new SupplyEntry(CoverageSource.Stock, "K-23", null, null, null, 0, null, 7m),
            new SupplyEntry(CoverageSource.Incoming, null, null, null, w.Docs.Po2, 1, Dec(16), 30m),
        ],
            request.Supplies);
        var taken = plan.Rows.SelectMany(r => Arr(r, "coverage")).Where(p => Txt(p, "source") is "stock" or "reserved")
            .GroupBy(p => Opt(p, "lot")).ToDictionary(g => g.Key!, g => g.Sum(p => Num(p, "quantity")));
        Assert.Equal(7m, taken["K-23"]);
        Assert.Equal(29m, taken["K-22"]);
    }

    [Fact]
    public async Task PX17_edge_the_built_in_supply_answer_is_MRP20s_lot_order()
    {
        // The recording provider passes previous through: K-22 before K-23 (no expiry, key order), then PO-2.
        var w = Mrp20();
        Bind(w.Kernel, SupplySlot, "toy.record-supplies");

        var plan = await RulePlanAsync(w.Kernel, Coil1000);

        Assert.Equal(
        [
            $"{Coil1000} production-component {w.Docs.Mo2}/1 2026-12-08 6: reserved K-22 6 => covered",
            $"{Coil1000} sales-line {w.So3}/1 2026-12-09 30: stock K-22 24, stock K-23 6 => covered",
        ],
            plan.AllRows);
        var ask = Assert.Single(w.Spy.Of<SupplyOrderRequest, SupplyOrder>("toy.record-supplies"), a => a.Request.ItemNo == Coil1000);
        Assert.Equal([0, 1, 2], ask.Previous.Order);
    }

    [Fact]
    public async Task PX18_an_order_that_drops_a_supply_refuses_the_read()
    {
        // [SCENARIO] PX18
        var w = Mrp20();
        Bind(w.Kernel, SupplySlot, "toy.supply-drop");

        var error = await RuleRefusedAsync(w.Kernel, Coil1000);

        AssertRuleRefusal(error, RuleResultInvalid, SupplySlot, "toy.supply-drop");
        Assert.Equal("The order must list each of the 3 supplies exactly once.", ArgOf(error, "problem"));
    }

    // ==== §4 Lot size ======================================================================================================

    [Fact]
    public async Task PX19_exact_sizing_orders_59_with_no_excess()
    {
        // [SCENARIO] PX19
        var w = Mrp23();
        Bind(w.Kernel, LotSlot, "toy.exact");

        var plan = await RulePlanAsync(w.Kernel, Coil1000);

        Assert.Equal(Mrp23Rows(w.Docs, w.So3!), plan.AllRows);
        Assert.Equal([$"P-1 purchase {Coil1000} {V1Name} 16.5 EUR q=59 excess=0 order 2026-12-13 due 2026-12-20 for [{w.So3}/1 59]"], plan.AllProposals);
    }

    [Fact]
    public async Task PX20_a_quantity_below_what_the_proposal_serves_refuses_the_read()
    {
        // [SCENARIO] PX20
        var w = Mrp23();
        Bind(w.Kernel, LotSlot, "toy.short");

        var error = await RuleRefusedAsync(w.Kernel, Coil1000);

        AssertRuleRefusal(error, RuleResultInvalid, LotSlot, "toy.short");
        Assert.Equal("The quantity must cover the 59 the proposal serves.", ArgOf(error, "problem"));
    }

    [Fact]
    public async Task PX21_a_quantity_over_the_bound_refuses_the_read()
    {
        // [SCENARIO] PX21: 1000 × max(served 59, minimum 30, multiple 30, built-in 60) = 60000.
        var w = Mrp23();
        Bind(w.Kernel, LotSlot, "toy.huge");

        var error = await RuleRefusedAsync(w.Kernel, Coil1000);

        AssertRuleRefusal(error, RuleResultInvalid, LotSlot, "toy.huge");
        Assert.Equal("The quantity may be at most 60000.", ArgOf(error, "problem"));
    }

    [Fact]
    public async Task PX22_half_a_batch_on_BLANKs_co_product_proposal_refuses_after_DOORs_proposal_passed()
    {
        // [SCENARIO] PX22
        var w = Mrp10();
        Bind(w.Kernel, LotSlot, "toy.half-batch");

        var error = await RuleRefusedAsync(w.Kernel, Door);

        AssertRuleRefusal(error, RuleResultInvalid, LotSlot, "toy.half-batch");
        Assert.Contains("batch", ArgOf(error, "problem") ?? "", StringComparison.OrdinalIgnoreCase);
        var asks = w.Spy.Of<LotSizeRequest, LotSize>("toy.half-batch");
        Assert.Equal((Door, "P-1", (decimal?)null), (asks[0].Request.ItemNo, asks[0].Request.ProposalId, asks[0].Request.OutputPerBatch));
        Assert.Equal(asks[0].Previous, asks[0].Result);
        Assert.Contains(asks, a => a.Request.ItemNo == Blank && a.Request.ProposalId == "P-2" && a.Request.OutputPerBatch == 2m);
    }

    [Fact]
    public async Task PX23_exact_keeps_co_product_sizing_so_MRP10_is_unchanged()
    {
        // [SCENARIO] PX23
        var w = Mrp10();
        var unbound = await RulePlanAsync(w.Kernel, Door);
        Bind(w.Kernel, LotSlot, "toy.exact");

        var plan = await RulePlanAsync(w.Kernel, Door);

        Assert.Equal(Mrp10Rows(w.Docs), plan.AllRows);
        Assert.Equal(Mrp10Proposals(w.Docs), plan.AllProposals);
        Assert.Equal(Mrp10Scope, plan.Scope);
        Assert.Empty(plan.Warnings);
        Assert.NotEqual(unbound.Basis, plan.Basis);
        Assert.Equal(3, w.Spy["toy.exact"]);
    }

    [Fact]
    public async Task PX24_the_lot_size_requests_of_MRP10()
    {
        // [SCENARIO] PX24: asked once per sizing (decision 6): P-1 DOOR new; P-2 BLANK new (MO-1/1's 1); P-2 joined (5).
        var w = Mrp10();
        Bind(w.Kernel, LotSlot, "toy.record-lots");

        var plan = await RulePlanAsync(w.Kernel, Door);

        Assert.Equal(Mrp10Proposals(w.Docs), plan.AllProposals);
        var asks = w.Spy.Of<LotSizeRequest, LotSize>("toy.record-lots");
        Assert.Equal(
        [
            new LotSizeRequest(Company, Plant, Door, ProposalKind.Production, "P-1", null, "1", Dec(12), Dec(14), 4m, 0m, 0m, true, null),
            new LotSizeRequest(Company, Plant, Blank, ProposalKind.Production, "P-2", null, "A", Dec(8), Dec(9), 1m, 0m, 0m, false, 2m),
            new LotSizeRequest(Company, Plant, Blank, ProposalKind.Production, "P-2", null, "A", Dec(8), Dec(9), 5m, 0m, 0m, false, 2m),
        ],
            asks.Select(a => a.Request));
        Assert.Equal([new LotSize(4m, null), new LotSize(2m, 1m), new LotSize(6m, 3m)], asks.Select(a => a.Previous));
    }

    [Fact]
    public async Task PX24_edge_a_purchase_lot_size_request_carries_the_chosen_sourcings_vendor_minimum_and_multiple()
    {
        // MRP23's P-1: V1, order 13 Dec, due 20 Dec, served 59, minimum 30, multiple 30; built-in 60.
        var w = Mrp23();
        Bind(w.Kernel, LotSlot, "toy.record-lots");

        await RulePlanAsync(w.Kernel, Coil1000);

        var ask = Assert.Single(w.Spy.Of<LotSizeRequest, LotSize>("toy.record-lots"));
        Assert.Equal(new LotSizeRequest(Company, Plant, Coil1000, ProposalKind.Purchase, "P-1", V1, null, Dec(13), Dec(20), 59m, 30m, 30m, false, null) with { SourcingMinimumQuantity = 30m, SourcingOrderMultiple = 30m }, ask.Request);
        Assert.Equal(new LotSize(60m, null), ask.Previous);
    }

    [Fact]
    public async Task PX24_edge_the_sourcing_request_holds_both_candidates_in_canonical_order()
    {
        // The sourcing request of MRP23's need on 20 Dec: V1 (16.50 EUR, on time) and V2 (16.20 USD at the 1 Dec rate:
        // round6(16.20 × 0.9259259259) = 15.000000, late), by vendor id; the built-in answers V1.
        var w = Mrp23();
        Bind(w.Kernel, SourcingSlot, "toy.record-sourcing");

        await RulePlanAsync(w.Kernel, Coil1000);

        var ask = Assert.Single(w.Spy.Of<SourcingChoiceRequest, SourcingChoice>("toy.record-sourcing"));
        Assert.Equal((Company, Plant, Coil1000, AsOf, Dec(20)), (ask.Request.Company, ask.Request.LocationCode, ask.Request.ItemNo, ask.Request.AsOf, ask.Request.NeededOn));
        Assert.Equal(
        [
            new SourcingCandidate(V1, V1Name, Dec(1), "EUR", 16.50m, 7, 30m, 30m, Dec(13), Dec(20), true, 16.500000m),
            new SourcingCandidate(V2, V2Name, Dec(1), Usd, 16.20m, 21, 30m, 30m, Dec(7), Dec(28), false, 15.000000m),
        ],
            ask.Request.Candidates);
        Assert.Equal(0, ask.Previous.Candidate);
    }

    // ==== §5 Bindings, failures and scale ===================================================================================

    [Fact]
    public async Task PX25_a_binding_to_an_uninstalled_provider_refuses_the_read_with_provider_missing()
    {
        // [SCENARIO] PX25: the catalog rebuilt without toy.planning-rules (a restart, RBE13).
        var w = Mrp23();
        Bind(w.Kernel, SourcingSlot, "toy.prefer-v2");
        var restarted = w.Kernel.Replay(ModuleCatalog.Build(PlanningKit.Modules()));

        var refused = await Assert.ThrowsAsync<QueryRefusedException>(() => PlanningReads.PlanAsync(RuleScope(restarted), Request(Coil1000), PlanningKit.Ct));

        AssertRuleRefusal(refused.Error, RuleProviderMissing, SourcingSlot, "toy.prefer-v2");
        Assert.Equal("rule-binding.set", refused.Error.Suggestion?.Command);
        var page = await Assert.ThrowsAsync<QueryRefusedException>(() =>
            QueryOf(restarted, PlanningReadNames.Requirements).Read(RuleScope(restarted), new QueryRequest(Filters(Coil1000, AsOf), null, 100), PlanningKit.Ct));
        Assert.Equal(RuleProviderMissing, page.Error.Code);
    }

    [Fact]
    public async Task PX26_a_throwing_provider_refuses_the_read_with_provider_failed_and_its_text_is_not_returned()
    {
        // [SCENARIO] PX26 (RBE8: logged, not returned).
        var w = Mrp23();
        Bind(w.Kernel, SourcingSlot, "toy.sourcing-throws");

        var error = await RuleRefusedAsync(w.Kernel, Coil1000);

        AssertRuleRefusal(error, RuleProviderFailed, SourcingSlot, "toy.sourcing-throws");
        Assert.DoesNotContain(PlanningRuleToys.ThrowSecret, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(error.Args?.Values ?? [], v => v.Contains(PlanningRuleToys.ThrowSecret, StringComparison.Ordinal));
    }

    /// <summary>G-WIDE: 100 purchased items W-001 … W-100 (SO line 10 on 20 Dec, no stock, V1 EUR 7 days) under W-KIT.</summary>
    private static (ToyWorld World, string[] Items) GWide()
    {
        var spy = new PlanningRuleSpy();
        var k = BaseKernelWith([new PlanningRuleToys(spy)]);
        string[] items = [.. Enumerable.Range(1, 100).Select(i => "W-" + i.ToString("000", System.Globalization.CultureInfo.InvariantCulture))];
        foreach (var item in items)
        {
            Run(k, Item(item, "Wide " + item, "PCS", Goods, CostingMethod.Fifo));
            Run(k, Params(item, PlanningReplenishment.Purchase));
            Run(k, Sourcing(item, V1, 1.00m, "EUR", 7, 0m, 0m));
        }

        Run(k, Item("W-KIT", "Wide kit", "PCS", Products, CostingMethod.Fifo));
        Run(k, Bom("W-KIT", V1Code, Oct(1), [.. items.Select(i => Line(i, 1m))]));
        Run(k, Certify("W-KIT", V1Code));
        var so = ReleasedSaleLines(k, Dec(20), items.Select(i => (i, 10m)));
        foreach (var item in items)
        {
            Prefer(k, item, V1);
        }

        return (new ToyWorld(k, null!, spy, so), items);
    }

    [Fact]
    public async Task PX27_a_wide_plan_reads_100_provider_streams_within_the_cap_in_one_real_pass()
    {
        // [SCENARIO] PX27: cap 64 + 2 × 101 = 266.
        var (w, items) = GWide();
        Bind(w.Kernel, SourcingSlot, "toy.preferred-vendor");
        var store = new StreamRecordingStore(w.Kernel);

        var plan = await RulePlanAsync(w.Kernel, "W-KIT", store);

        Assert.Equal(101, plan.Scope.Length);
        Assert.Equal(100, plan.Proposals.Length);
        Assert.All(plan.Proposals, p => Assert.Equal((V1.ToString("D"), "purchase", 10m), (Opt(p, "vendorId"), Txt(p, "kind"), Num(p, "quantity"))));
        Assert.Equal(items, plan.Proposals.Select(p => Txt(p, "itemNo")).Order(StringComparer.Ordinal));

        var read = store.Of(PlanningRuleToys.PreferredVendorCategory);
        Assert.Equal(items.Select(PreferredVendorOf).Order(StringComparer.Ordinal), read.Keys.Order(StringComparer.Ordinal));
        Assert.All(read.Values, n => Assert.Equal(1, n));
        Assert.Equal(100, w.Spy["toy.preferred-vendor"]);
        Assert.True(w.Spy.Prefetches("toy.preferred-vendor") >= 100, "Each ask's prefetch is collected in the discovery pass.");
    }

    [Fact]
    public async Task PX27_the_wide_plans_basis_holds_every_providers_record()
    {
        // [SCENARIO] PX27 "The basis has the 100 toy-preferred-vendor/…@1 entries", by change (PXE8): a new version of
        // any one of them moves the basis.
        var (w, _) = GWide();
        Bind(w.Kernel, SourcingSlot, "toy.preferred-vendor");
        var first = await RulePlanAsync(w.Kernel, "W-KIT");

        Prefer(w.Kernel, "W-073", V1);
        var second = await RulePlanAsync(w.Kernel, "W-KIT");

        Assert.Equal(first.Whole(), second.Whole());
        Assert.NotEqual(first.Basis, second.Basis);
    }

    [Fact]
    public async Task PX28_three_streams_per_item_exceed_the_cap_and_refuse_the_read()
    {
        // [SCENARIO] PX28: 300 streams > 266.
        var (w, _) = GWide();
        Bind(w.Kernel, SourcingSlot, "toy.preferred-vendor-3");

        var error = await RuleRefusedAsync(w.Kernel, "W-KIT");

        Assert.Equal(RuleReadsExceeded, error.Code);
        Assert.Equal("266", ArgOf(error, "max"));
        Assert.Equal(SourcingSlot, ArgOf(error, "slot"));
        Assert.Equal("toy.preferred-vendor-3", ArgOf(error, "provider"));
    }

    [Fact]
    public async Task PX29_two_reads_of_the_same_state_are_byte_identical()
    {
        // [SCENARIO] PX29: the whole result, header (basis, warnings) included, as canonical JSON.
        var w = Mrp23();
        Prefer(w.Kernel, Coil1000, V2);
        Bind(w.Kernel, SourcingSlot, "toy.preferred-vendor");

        var first = await PlanningReads.PlanAsync(RuleScope(w.Kernel), Request(Coil1000), PlanningKit.Ct);
        var second = await PlanningReads.PlanAsync(RuleScope(w.Kernel), Request(Coil1000), PlanningKit.Ct);

        Assert.Equal(KernelJson.Canonical(first), KernelJson.Canonical(second));
        Assert.Equal(Px5Proposals(w.So3!), (await RulePlanAsync(w.Kernel, Coil1000)).AllProposals);
    }
}
