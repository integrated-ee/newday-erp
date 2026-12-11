using NewDay.Kernel;
using NewDay.Modules.Manufacturing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.DraftOrderKit;
using static NewDay.Modules.Planning.Tests.PlanningKit;

namespace NewDay.Modules.Planning.Tests;

/// <summary>
/// docs/specs/planning.md <i>C1: change proposals for draft orders</i> (#610), the read: phase 2 step 2b joins a requirement
/// to a qualifying draft order (C1-3, C1-4) as a change proposal sized on the whole order (C1-5) whose component demand is
/// only the increase (C1-6). MRP90–MRP96, MRP101, MRP102, MRP105 (the read), MRP106. In memory, without a rule session
/// (the built-in rule, rule-bindings decision 13); the rule-session forms are <c>Rules/DraftOrderJoinRuleTests</c>.
/// </summary>
public sealed class DraftOrderJoinTests
{
    // ==== MRP90 ===========================================================================================================

    private static string[] Mrp90Rows(GPlanDocs d) =>
    [
        $"{Door} sales-line {d.So1}/1 2026-12-14 10: stock D-1+D-2 2, incoming {d.Mo1}/1 2026-12-10 4, proposed P-1 4 => proposed",
        $"{Blank} production-component {d.Mo1}/1 2026-12-09 4: stock BL-90 1, incoming {d.Mo2}/1 2026-12-08 2, proposed P-2 1 => proposed",
        $"{Blank} planned-component P-1/1 2026-12-09 4: proposed P-2 4 => proposed",
        $"{Coil2000} planned-component P-2/1 2026-12-08 9: stock K-21 9 => covered",
    ];

    private static string[] Mrp90Proposals(DraftWorld w) =>
    [
        $"P-1 production {Door} 1 q=8 excess=0 start 2026-12-09 due 2026-12-10 for [{w.Docs.So1}/1 4] | {w.Docs.Mo1} v={w.Mo1Version} before=4",
        $"P-2 production {Blank} A q=6 batches=3 excess=1 start 2026-12-08 due 2026-12-09 for [{w.Docs.Mo1}/1 1, P-1/1 4] | -",
    ];

    /// <summary>MRP90b's (and MRP91's, MRP106's, PX112's) plan: a new DOOR proposal 4, start 12 Dec, due 14 Dec; as MRP10 but BL-90 is stock (no reservation).</summary>
    internal static string[] NewDoorRows(GPlanDocs d, decimal mo1Line = 4m) =>
    [
        $"{Door} sales-line {d.So1}/1 2026-12-14 10: stock D-1+D-2 2, incoming {d.Mo1}/1 2026-12-10 4, proposed P-1 4 => proposed",
        mo1Line == 4m
            ? $"{Blank} production-component {d.Mo1}/1 2026-12-09 4: stock BL-90 1, incoming {d.Mo2}/1 2026-12-08 2, proposed P-2 1 => proposed"
            : $"{Blank} production-component {d.Mo1}/1 2026-12-09 {N(mo1Line)}: stock BL-90 1, incoming {d.Mo2}/1 2026-12-08 2, proposed P-2 {N(mo1Line - 3m)} => proposed",
        $"{Blank} planned-component P-1/1 2026-12-12 4: proposed P-2 4 => proposed",
        $"{Coil2000} planned-component P-2/1 2026-12-08 9: stock K-21 9 => covered",
    ];

    internal static string NewDoorP1(GPlanDocs d) => $"P-1 production {Door} 1 q=4 excess=0 start 2026-12-12 due 2026-12-14 for [{d.So1}/1 4] | -";

    [Fact]
    public async Task MRP90_SO_1_joins_the_draft_MO_1_an_acceptance_created_as_a_change_proposal_to_8_exploding_only_the_increase()
    {
        // [SCENARIO] MRP90
        var w = DraftMo();
        Assert.Equal(1L, w.Mo1Version);

        var plan = await ReadAsync(w.Kernel, Door);

        Assert.Equal(Mrp90Rows(w.Docs), plan.AllRows);
        Assert.Equal(Mrp90Proposals(w), WithChanges(plan));
        var p1 = plan.Proposal("P-1");
        Assert.Equal(("production", w.Docs.Mo1, (decimal?)null, (decimal?)w.Mo1Version, (decimal?)4m), (Txt(p1, "kind"), Opt(p1, "changesOrder"), NumOpt(p1, "changesLine"), NumOpt(p1, "orderVersion"), NumOpt(p1, "quantityBefore")));
        Assert.Equal((8m, 0m, false, "1"), (Num(p1, "quantity"), Num(p1, "excess"), Bool(p1, "late"), Opt(p1, "alternative")));
    }

    [Fact]
    public async Task MRP90_the_proposals_query_carries_the_change_members_and_the_draft_is_unchanged_by_the_read()
    {
        // [SCENARIO] MRP90 through planning.proposals (ProposalRow gains changesOrder, changesLine, orderVersion,
        // quantityBefore); a read writes nothing, so MO-1 keeps quantity 4 at version 1.
        var w = DraftMo();

        var (rows, _) = await QueryAllAsync(w.Kernel, PlanningReadNames.Proposals, Filters(Door, AsOf));

        Assert.Equal(Mrp90Proposals(w), rows.Select(r => ProposalText(r) + " | " + ChangeText(r)));
        Assert.Equal((4m, ProductionOrderStatus.Draft, 1L), (Order(w.Kernel, w.Docs.Mo1)!.Quantity, Order(w.Kernel, w.Docs.Mo1)!.Status, w.Mo1Version));
    }

    // ==== MRP90b ==========================================================================================================

    [Fact]
    public async Task MRP90b_with_joinDraftOrders_false_the_plan_is_the_plan_before_C1()
    {
        // [SCENARIO] MRP90b: the default. A new DOOR proposal 4, start 12 Dec, due 14 Dec; P-1/1 BLANK 4 dated 12 Dec. No
        // proposal carries a C1 member (ChangeText checks all four are null or absent).
        var w = DraftMo(p => p with { JoinDraftOrders = false });

        var plan = await ReadAsync(w.Kernel, Door);

        Assert.Equal(NewDoorRows(w.Docs), plan.AllRows);
        Assert.Equal(
        [
            NewDoorP1(w.Docs),
            $"P-2 production {Blank} A q=6 batches=3 excess=1 start 2026-12-08 due 2026-12-09 for [{w.Docs.Mo1}/1 1, P-1/1 4] | -",
        ],
            WithChanges(plan));
    }

    [Fact]
    public async Task MRP90b_the_parameter_record_and_list_show_joinDraftOrders_and_the_default_is_false()
    {
        // Model (C1): planning.set-item-parameters gains joinDraftOrders (default false); planning.item-parameter-list shows it.
        var w = DraftMo();

        var (rows, _) = await QueryAllAsync(w.Kernel, PlanningReadNames.ItemParameterList, new Dictionary<string, string>(StringComparer.Ordinal) { ["locationCode"] = Plant });

        var door = rows.Single(r => Txt(r, "itemNo") == Door);
        var blank = rows.Single(r => Txt(r, "itemNo") == Blank);
        Assert.True(Bool(door, "joinDraftOrders"), door.ToJsonString());
        Assert.Equal(5m, Num(door, "batchWindowDays"));
        Assert.False(Bool(blank, "joinDraftOrders"), blank.ToJsonString());
        Assert.False(Params(Blank, PlanningReplenishment.Production).JoinDraftOrders);
    }

    // ==== MRP91 ===========================================================================================================

    [Fact]
    public async Task MRP91_a_draft_due_before_the_window_is_not_joined()
    {
        // [SCENARIO] MRP91: MO-1 is due 10 Dec < 14 − 3.
        var w = DraftMo(p => p with { BatchWindowDays = 3 });

        var plan = await ReadAsync(w.Kernel, Door);

        Assert.Equal(NewDoorRows(w.Docs), plan.AllRows);
        Assert.Equal(NewDoorP1(w.Docs), WithChanges(plan)[0]);
    }

    [Fact]
    public async Task MRP91_edge_a_draft_due_exactly_on_the_windows_first_day_is_joined()
    {
        // Built-in rule: NeededOn − batchWindowDays ≤ DueDate ≤ NeededOn, both ends included. With window 4, 14 − 4 = 10 Dec
        // = MO-1's due date, so MRP90's change proposal is made.
        var w = DraftMo(p => p with { BatchWindowDays = 4 });

        var plan = await ReadAsync(w.Kernel, Door);

        Assert.Equal(Mrp90Proposals(w), WithChanges(plan));
    }

    // ==== MRP92 ===========================================================================================================

    [Fact]
    public async Task MRP92_the_items_minimum_applies_to_the_orders_new_total()
    {
        // [SCENARIO] MRP92: Served 4 + 4 = 8 → minimum 10; excess 10 − 4 − 4 = 2; P-1/1 BLANK 10 − 4 = 6, dated 9 Dec.
        var w = DraftMo(p => p with { MinimumQuantity = 10m });

        var plan = await ReadAsync(w.Kernel, Door);

        Assert.Equal(
            $"P-1 production {Door} 1 q=10 excess=2 start 2026-12-09 due 2026-12-10 for [{w.Docs.So1}/1 4] | {w.Docs.Mo1} v={w.Mo1Version} before=4",
            WithChanges(plan)[0]);
        Assert.Equal($"{Door} sales-line {w.Docs.So1}/1 2026-12-14 10: stock D-1+D-2 2, incoming {w.Docs.Mo1}/1 2026-12-10 4, proposed P-1 4 => proposed", plan.RowsOf(Door).Single());
        var p11 = plan.Row(Blank, "P-1/1");
        Assert.Equal(("planned-component", 6m, "2026-12-09"), (Txt(p11, "kind"), Num(p11, "quantity"), Txt(p11, "date")));
    }

    // ==== MRP93 ===========================================================================================================

    [Fact]
    public async Task MRP93_a_later_need_joins_the_change_proposal_in_step_2_and_MO_1_is_changed_once()
    {
        // [SCENARIO] MRP93: SO-2/1 3 on 15 Dec joins P-1 (due 10 Dec ≥ 15 − 5): MO-1 to 4 + 4 + 3 = 11, P-1/1 BLANK 7.
        var w = DraftMo();
        var so2 = ReleasedSale(w.Kernel, Door, 3m, Dec(15));

        var plan = await ReadAsync(w.Kernel, Door);

        Assert.Equal($"{Door} sales-line {so2}/1 2026-12-15 3: proposed P-1 3 => proposed", RowText(plan.Row(Door, $"{so2}/1")));
        var doorProposals = plan.Proposals.Where(p => Txt(p, "itemNo") == Door).ToArray();
        var p1 = Assert.Single(doorProposals);
        Assert.Equal(
            $"P-1 production {Door} 1 q=11 excess=0 start 2026-12-09 due 2026-12-10 for [{w.Docs.So1}/1 4, {so2}/1 3] | {w.Docs.Mo1} v={w.Mo1Version} before=4",
            ProposalText(p1) + " | " + ChangeText(p1));
        Assert.Single(plan.Proposals, p => Opt(p, "changesOrder") == w.Docs.Mo1);
        Assert.Equal((7m, "2026-12-09"), (Num(plan.Row(Blank, "P-1/1"), "quantity"), Txt(plan.Row(Blank, "P-1/1"), "date")));
    }

    // ==== MRP94 ===========================================================================================================

    internal static string Mrp94Row(DraftWorld w) =>
        $"{Coil1000} sales-line {w.So3}/1 2026-12-20 80: stock K-22 24, stock K-23 7, incoming {w.Docs.Po2}/1 2026-12-16 30, proposed P-1 19 => proposed";

    internal static string Mrp94P1(DraftWorld w) =>
        $"P-1 purchase {Coil1000} {V1Name} 16.5 EUR q=60 excess=11 order 2026-12-03 due 2026-12-16 for [{w.So3}/1 19] | {w.Docs.Po2}/1 v={w.Po2Version} before=30";

    [Fact]
    public async Task MRP94_SO_3_joins_line_1_of_the_draft_PO_2_sized_on_the_lines_new_total_with_the_orders_vendor_price_and_dates()
    {
        // [SCENARIO] MRP94: Served 30 + 19 = 49 → minimum 30 → V1's multiple 30 → 60; excess 60 − 30 − 19 = 11.
        var w = DraftPo();

        var plan = await ReadAsync(w.Kernel, Coil1000);

        Assert.Equal(
        [
            $"{Coil1000} production-component {w.Docs.Mo2}/1 2026-12-08 6: reserved K-22 6 => covered",
            Mrp94Row(w),
        ],
            plan.AllRows);
        Assert.Equal([Mrp94P1(w)], WithChanges(plan));
        var p1 = plan.Proposal("P-1");
        Assert.Equal((V1.ToString("D"), "EUR", 16.50m, false), (Opt(p1, "vendorId"), Opt(p1, "currency"), Num(p1, "unitPrice"), Bool(p1, "late")));
        Assert.Equal((1m, (decimal)w.Po2Version, 30m), (NumOpt(p1, "changesLine"), NumOpt(p1, "orderVersion"), NumOpt(p1, "quantityBefore")));
    }

    // ==== MRP95 ===========================================================================================================

    internal static string NewPurchaseP1(DraftWorld w) =>
        $"P-1 purchase {Coil1000} {V1Name} 16.5 EUR q=30 excess=11 order 2026-12-13 due 2026-12-20 for [{w.So3}/1 19] | -";

    [Fact]
    public async Task MRP95_an_issued_order_is_never_a_candidate()
    {
        // [SCENARIO] MRP95: PO-2 created by the acceptance and then issued (as G-PLAN).
        var w = DraftPo(po2Issued: true);

        var plan = await ReadAsync(w.Kernel, Coil1000);

        Assert.Equal([NewPurchaseP1(w)], WithChanges(plan));
        Assert.Equal(
            $"{Coil1000} sales-line {w.So3}/1 2026-12-20 80: stock K-22 24, stock K-23 7, incoming {w.Docs.Po2}/1 2026-12-16 30, proposed P-1 19 => proposed",
            RowText(plan.Row(Coil1000, $"{w.So3}/1")));
    }

    // ==== MRP96 ===========================================================================================================

    [Fact]
    public async Task MRP96_a_draft_of_another_vendor_than_the_chosen_one_is_no_candidate()
    {
        // [SCENARIO] MRP96: V1's sourcing blocked (a version from 2 Dec, as MRP35's edge), so V2 is chosen (late: order 7 Dec,
        // arrival 28 Dec). PO-2 is V1's: no candidate; a new purchase from V2.
        var w = DraftPo(more: Sourcing(Coil1000, V1, 16.50m, "EUR", 7, 30m, 30m, from: Dec(2), blocked: true));

        var plan = await ReadAsync(w.Kernel, Coil1000);

        Assert.Equal([$"P-1 purchase {Coil1000} {V2Name} 16.2 USD q=30 excess=11 order 2026-12-07 due 2026-12-28 late for [{w.So3}/1 19] | -"], WithChanges(plan));
    }

    [Fact]
    public async Task MRP96_edge_a_draft_of_the_chosen_vendor_in_another_currency_is_no_candidate()
    {
        // C1-4: "a draft of the chosen vendor in the chosen sourcing version's currency". PO-2 is a hand-made draft (no
        // candidate); a second draft of V1 in USD (10 × 16.20 USD, due 16 Dec) is created by an acceptance. SO-3/1: stock 31,
        // PO-2 30, the USD order 10, 9 left. V1 is chosen in EUR, so the USD order is not a candidate although it is V1's,
        // an acceptance's and due in the window: a new purchase from V1.
        var w = DraftPo(Made.ByHandDraft);
        var usd = ByAcceptance(w.Kernel, "S0U", Proposals.ProposalKit.Purchase("P-1", Coil1000, V1, 10m, Dec(3), Dec(16), 16.20m, Usd));

        var plan = await ReadAsync(w.Kernel, Coil1000);

        Assert.Equal(
            [$"P-1 purchase {Coil1000} {V1Name} 16.5 EUR q=30 excess=21 order 2026-12-13 due 2026-12-20 for [{w.So3}/1 9] | -"],
            WithChanges(plan));
        Assert.DoesNotContain(plan.Proposals, p => Opt(p, "changesOrder") == usd);
    }

    // ==== MRP101 ==========================================================================================================

    [Fact]
    public async Task MRP101_a_draft_with_batches_is_supply_but_never_a_change_candidate()
    {
        // [SCENARIO] MRP101. MO-4 (BLANK A, 1 batch, start and due 9 Dec) is created by an acceptance so that only the
        // batches rule (C1-4) keeps it out: with window 3 the built-in would otherwise join P-1/1 (12 Dec) to it (9 Dec ≥ 12 − 3).
        var (k, d) = Build(Made.AsGPlan, Made.AsGPlan, po2Issued: true, p => p.ItemNo == Blank ? p with { JoinDraftOrders = true, BatchWindowDays = 3 } : p);
        var mo4 = ByAcceptance(k, "S0M", Proposals.ProposalKit.Production("P-1", Blank, "A", Dec(9), Dec(9), batches: 1m));

        var plan = await ReadAsync(k, Door);

        var fromMo4 = plan.Rows.Where(r => Txt(r, "itemNo") == Blank).SelectMany(r => Arr(r, "coverage")).Where(p => Txt(p, "source") == "incoming" && Opt(p, "orderNo") == mo4).ToArray();
        Assert.Equal(2m, fromMo4.Sum(p => Num(p, "quantity")));
        Assert.All(fromMo4, p => Assert.Equal("2026-12-09", Opt(p, "date")));
        Assert.All(plan.Proposals, p => Assert.Equal("-", ChangeText(p)));
        Assert.Contains(plan.Proposals, p => Txt(p, "itemNo") == Blank);
        Assert.Equal((1m, ProductionOrderStatus.Draft), (Order(k, mo4)!.Batches ?? 0m, Order(k, mo4)!.Status));
        _ = d;
    }

    // ==== MRP102 ==========================================================================================================

    [Fact]
    public async Task MRP102_of_two_candidates_in_the_window_the_built_in_takes_the_last_in_canonical_order()
    {
        // [SCENARIO] MRP102: PO-2/1 (16 Dec) and PO-5/1 (18 Dec) are both in 13 … 20 Dec; the built-in takes PO-5:
        // Served 10 + 9 = 19 → minimum 30 → 30, excess 30 − 10 − 9 = 11, due 18 Dec, order date 4 Dec.
        var w = DraftPo();
        var po5 = ByAcceptance(w.Kernel, "S0Q", Proposals.ProposalKit.Purchase("P-1", Coil1000, V1, 10m, Dec(4), Dec(18), 16.50m, "EUR"));
        var po5Version = PurchaseVersion(w.Kernel, po5);

        var plan = await ReadAsync(w.Kernel, Coil1000);

        Assert.Equal(
            $"{Coil1000} sales-line {w.So3}/1 2026-12-20 80: stock K-22 24, stock K-23 7, incoming {w.Docs.Po2}/1 2026-12-16 30, incoming {po5}/1 2026-12-18 10, proposed P-1 9 => proposed",
            RowText(plan.Row(Coil1000, $"{w.So3}/1")));
        Assert.Equal(
            [$"P-1 purchase {Coil1000} {V1Name} 16.5 EUR q=30 excess=11 order 2026-12-04 due 2026-12-18 for [{w.So3}/1 9] | {po5}/1 v={po5Version} before=10"],
            WithChanges(plan));
    }

    // ==== MRP103 ==========================================================================================================

    [Fact]
    public async Task MRP103_without_joinDraftOrders_MRP10s_plan_is_unchanged_and_its_canonical_JSON_names_no_C1_member()
    {
        // [SCENARIO] MRP103: the new members are null and not written ("left out of canonical JSON when null"), so the PX106
        // goldens and every basis stay byte-identical.
        var (k, d) = GPlan();

        var plan = await PlanAsync(k, Door);
        var canonical = KernelJson.Canonical(await PlanningReads.PlanAsync(ScopeOf(k, AsOf), new PlanRequest(Plant, [Door], AsOf), PlanningKit.Ct));

        Assert.Equal(Expected.Mrp10Rows(d), plan.AllRows);
        Assert.Equal(Expected.Mrp10Proposals(d), plan.AllProposals);
        foreach (var member in new[] { "changesOrder", "changesLine", "orderVersion", "quantityBefore" })
        {
            Assert.DoesNotContain($"\"{member}\"", canonical, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task MRP103_hand_made_drafts_of_G_PLAN_stay_supply_as_before_even_with_joinDraftOrders()
    {
        // C1-3 with MRP21 and MRP24: drafts made by hand are never changed, whatever the item's parameter. MRP24's plan with
        // DOOR joinDraftOrders true and a window of 5 is MRP24's plan with a window of 5 and no opt-in.
        var optIn = GPlan(new GPlanOptions { Mo1Released = false, So1Requested = Dec(10) }, GPlanParameter(Door, p => p with { JoinDraftOrders = true, BatchWindowDays = 5 }));
        var plain = GPlan(new GPlanOptions { Mo1Released = false, So1Requested = Dec(10) }, GPlanParameter(Door, p => p with { BatchWindowDays = 5 }));

        var withJoin = await ReadAsync(optIn.Kernel, Door);
        var without = await ReadAsync(plain.Kernel, Door);

        Assert.Equal(without.AllRows, withJoin.AllRows);
        Assert.Equal(WithChanges(without), WithChanges(withJoin));
        Assert.All(withJoin.Proposals, p => Assert.Equal("-", ChangeText(p)));
    }

    // ==== MRP105 (the read) ===============================================================================================

    [Fact]
    public async Task MRP105_a_draft_made_by_hand_is_no_candidate_and_a_new_purchase_is_proposed()
    {
        // [SCENARIO] MRP105, the read: PO-2 created by a person with purchase.create-order (C1-3: looked up in
        // planning.accepted-orders by order number, never by sourceRef).
        var w = DraftPo(Made.ByHandDraft);

        var plan = await ReadAsync(w.Kernel, Coil1000);

        Assert.Equal([NewPurchaseP1(w)], WithChanges(plan));
    }

    // ==== MRP106 ==========================================================================================================

    [Fact]
    public async Task MRP106_a_draft_whose_component_lines_a_person_edited_is_no_candidate()
    {
        // [SCENARIO] MRP106: MO-1's line 1 changed to BLANK 5 before the read; the change would overwrite the edit (C1-6).
        var w = DraftMo();
        Run(w.Kernel, new ChangeProductionOrder(Id(), w.Docs.Mo1, Dec(7), Components: [new ProductionComponentInput(1, Blank, 5m)]));

        var plan = await ReadAsync(w.Kernel, Door);

        Assert.Equal(NewDoorP1(w.Docs), WithChanges(plan)[0]);
        Assert.All(plan.Proposals, p => Assert.Equal("-", ChangeText(p)));
    }

    [Fact]
    public async Task MRP102_edge_two_production_drafts_due_the_same_day_are_ordered_by_number_and_the_later_number_is_joined()
    {
        // Canonical order (planning-extensions C1): due date, then order number in number order, then line. A second DOOR
        // draft MO-x of 1 (start 9 Dec, due 10 Dec) is created by an acceptance after G-DRAFT-MO, so its number is later
        // than MO-1's. SO-1/1: stock 2, MO-1 4, MO-x 1, 3 left. Both are due 10 Dec in 9 … 14 Dec; the built-in takes the
        // last, MO-x: Served 1 + 3 = 4, excess 0.
        var w = DraftMo();
        var mox = ByAcceptance(w.Kernel, "S0X", Proposals.ProposalKit.Production("P-1", Door, "1", Dec(9), Dec(10), quantity: 1m));
        var version = ProductionVersion(w.Kernel, mox);

        var plan = await ReadAsync(w.Kernel, Door);

        Assert.Equal(
            $"P-1 production {Door} 1 q=4 excess=0 start 2026-12-09 due 2026-12-10 for [{w.Docs.So1}/1 3] | {mox} v={version} before=1",
            WithChanges(plan)[0]);
        Assert.Single(plan.Proposals, p => Opt(p, "changesOrder") is not null);
    }

    [Fact]
    public async Task Issue680_acceptance_orders_key_hashes_source_ref_and_handles_slashes_in_free_text()
    {
        // #680: planning.acceptance-orders keys rows by {company:D}:{sha256(setNo)} so free-text sourceRef values
        // (including slashes, spaces or sensitive notes) never enter stream keys, locks or audit reads.
        var secretRef = "customer/secret note: project alpha/P-1";
        var key = PlanningStreams.AcceptanceOrders(Company, secretRef);
        Assert.Equal(PlanningStreams.AcceptanceOrdersCategory, key.Category);
        Assert.DoesNotContain("secret", key.Key, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/", key.Key, StringComparison.Ordinal);
        Assert.Equal(Company.Value.ToString("D").Length + 1 + 64, key.Key.Length);

        var w = DraftMo();
        var handMadeMo = Run(w.Kernel, new CreateProductionOrder(
            Id(),
            Door,
            Plant,
            Dec(9),
            1m,
            DueDate: Dec(10),
            SourceRef: secretRef));
        Assert.True(handMadeMo.Committed, string.Join("; ", handMadeMo.Errors.Select(e => e.Message)));

        var secretPoRef = "vendor/confidential: quote #42";
        var handMadePo = Run(w.Kernel, Po(V1, Dec(3), Plant, PoLine(Coil1000, 10m, 16.50m) with { ExpectedDate = Dec(16) }) with { SourceRef = secretPoRef });
        Assert.True(handMadePo.Committed, string.Join("; ", handMadePo.Errors.Select(e => e.Message)));

        // No planning.acceptance-orders row is written for the hand-made orders (#627), and no stored key or audit read leaks the free text.
        var rows = await w.Kernel.ListStatesAsync(Proposals.ProposalKit.Tenant, PlanningStreams.AcceptanceOrdersCategory, string.Empty, null, 100, TestContext.Current.CancellationToken);
        Assert.NotEmpty(rows);
        Assert.All(rows, r =>
        {
            Assert.DoesNotContain("secret", r.Stream.Key, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("confidential", r.Stream.Key, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(Company.Value.ToString("D").Length + 1 + 64, r.Stream.Key.Length);
        });

        var createdOrderNo = OrderNo(handMadeMo);
        var plan = await ReadAsync(w.Kernel, Door);
        Assert.DoesNotContain(plan.Proposals, p => Opt(p, "changesOrder") == createdOrderNo);
    }
}
