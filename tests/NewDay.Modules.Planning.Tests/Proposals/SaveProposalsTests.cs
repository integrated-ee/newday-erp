using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Manufacturing.Tests;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.CuttingKit;
using static NewDay.Modules.Planning.Tests.PlanningKit;
using static NewDay.Modules.Planning.Tests.Proposals.ProposalKit;

namespace NewDay.Modules.Planning.Tests.Proposals;

/// <summary>
/// docs/specs/planning.md §7 "Proposal sets (P3)", MRP70–MRP72: <c>planning.save-proposals</c> stores what the saver read
/// (or made), as a set numbered from <c>PLN</c>, with the figures the cut validator computes, the acceptance version of its
/// location and the follow-up count; it refuses an infeasible or malformed set with the codes of the spec's table; it
/// skips vendorless purchases and the cuts that only draw on them with a warning; simulating it is the validator (every
/// case is simulated first and must agree with execute and write nothing). Saving changes no plan.
/// </summary>
public sealed class SaveProposalsTests
{
    private static ProposalsSaved SavedOf(ExecutionResult result)
    {
        var saved = Assert.Single(EventsOf<ProposalsSaved>(result));
        return saved;
    }

    private static string SavedText(SavedProposal p) =>
        $"{p.Id} {p.Kind.ToString().ToLowerInvariant()} {p.ItemNo} alt={p.BomAlternative} q={N(p.Quantity)} batches={(p.Batches is { } b ? N(b) : "-")} "
        + $"start {(p.StartDate is { } s ? Iso(s) : "-")} order {(p.OrderDate is { } o ? Iso(o) : "-")} due {Iso(p.DueDate)} "
        + $"vendor {p.VendorId?.ToString("D") ?? "-"} {(p.UnitPrice is { } u ? N(u) : "-")} {p.Currency ?? "-"} "
        + $"costs {Cost(p.MaterialCost)}/{Cost(p.ByProductValue)}/{Cost(p.OperationCost)}/{Cost(p.TotalCost)}/{Cost(p.CostPerUnit)}";

    private static string Cost(decimal? value) => value is { } v ? N(v) : "-";

    /// <summary>The same text from a proposal row of <c>planning.proposals</c>.</summary>
    private static string RowSavedText(JsonObject r) =>
        $"{Txt(r, "id")} {Txt(r, "kind")} {Txt(r, "itemNo")} alt={Opt(r, "alternative")} q={N(Num(r, "quantity"))} batches={(NumOpt(r, "batches") is { } b ? N(b) : "-")} "
        + $"start {Opt(r, "startDate") ?? "-"} order {Opt(r, "orderDate") ?? "-"} due {Txt(r, "dueDate")} "
        + $"vendor {Opt(r, "vendorId") ?? "-"} {(NumOpt(r, "unitPrice") is { } u ? N(u) : "-")} {Opt(r, "currency") ?? "-"} "
        + $"costs {Cost(NumOpt(r, "materialCost"))}/{Cost(NumOpt(r, "byProductValue"))}/{Cost(NumOpt(r, "operationCost"))}/{Cost(NumOpt(r, "totalCost"))}/{Cost(NumOpt(r, "costPerUnit"))}";

    // ==== MRP70 ============================================================================================================

    [Fact]
    public async Task MRP70_an_agent_saves_what_planning_proposals_returned_as_S1_numbered_PLN_1()
    {
        // [SCENARIO] MRP70
        var (k, _) = Mrp51();
        var planBefore = await CutPlanAsync(k, Door);
        var (save, rows) = await SaveFromReadAsync(k);
        Assert.Equal(["P-1", "P-2", "P-3"], rows.Select(r => Txt(r, "id")));
        Assert.Equal(planBefore.Basis, save.Basis);

        var result = Commit(k, save, G);

        Assert.Equal("PLN-1", No(result, PlnSeries));
        var emitted = Assert.Single(result.Events, e => e.Event is ProposalsSaved);
        Assert.Equal(SetStream("S1"), emitted.Stream);
        var saved = (ProposalsSaved)emitted.Event;
        Assert.Equal(("S1", "PLN-1", Plant, AsOf, planBefore.Basis, 0L, 3), (saved.SetId, saved.No, saved.LocationCode, saved.AsOf, saved.Basis, saved.AcceptanceVersion, saved.FollowUps));
        Assert.Equal([Door], saved.Scope!.ItemNo);
        Assert.Equal(90, saved.Scope.HorizonDays);
        Assert.Equal(G.Actor, saved.SavedBy);
        Assert.Empty(saved.Skipped);
        Assert.Empty(result.Warnings);

        // P-1, P-2, P-3 with the same figures the read showed, cuts included.
        Assert.Equal(rows.Select(RowSavedText), saved.Proposals.Select(SavedText));
        foreach (var (stored, row) in saved.Proposals.Zip(rows))
        {
            Assert.Equal(Cuts(row).Select(c => Canon(c)), stored.Cuts.Select(c => Canon(WireJson(c))));
        }

        // The set record: saved, PLN-1, the basis; nothing else changed by saving.
        var record = await SetAsync(k, "S1");
        Assert.Equal(("PLN-1", "saved", planBefore.Basis), (Txt(record, "no"), Txt(record, "status"), Txt(record, "basis")));
        Assert.Equal(["P-1 saved", "P-2 saved", "P-3 saved"], ProposalStatuses(record));

        // A set is not supply: the plan and its basis are unchanged.
        var planAfter = await CutPlanAsync(k, Door);
        Assert.Equal(planBefore.CutWhole(), planAfter.CutWhole());
        Assert.Equal(planBefore.Basis, planAfter.Basis);
    }

    [Fact]
    public async Task MRP70_saving_draws_no_production_or_purchase_number_and_writes_only_the_set_stream()
    {
        // [SCENARIO] MRP70, invariant "No writes": a saved set changes no plan; only an acceptance creates orders.
        var (k, _) = Mrp51();
        var (save, _) = await SaveFromReadAsync(k);
        var mo = k.LastSequence(Company, MoSeries);
        var po = k.LastSequence(Company, "PO");

        var result = Commit(k, save, G);

        Assert.Equal([PlnSeries], result.Numbers.Select(n => n.Series).Distinct());
        Assert.Equal((mo, po), (k.LastSequence(Company, MoSeries), k.LastSequence(Company, "PO")));
        Assert.Equal([SetStream("S1")], result.Events.Select(e => e.Stream).Distinct());
        Assert.Single(result.Steps);
        Assert.Equal(0L, AcceptanceVersion(k));
    }

    [Fact]
    public async Task MRP70_a_retry_with_the_same_command_id_is_the_kernels_duplicate_and_draws_no_second_number()
    {
        // [SCENARIO] MRP70 / Errors: "a retry with the same command id is the kernel's duplicate, not set-exists".
        var (k, _) = Mrp51();
        var (save, _) = await SaveFromReadAsync(k);
        Commit(k, save, G);
        var log = k.Log.Count;

        var retry = k.Execute(G, CommandPlan.Of(save));

        Assert.True(retry.Duplicate);
        Assert.Equal(log, k.Log.Count);
        Assert.Equal(1L, k.LastSequence(Company, PlnSeries));
    }

    [Fact]
    public async Task MRP70_without_setId_the_set_is_keyed_by_the_command_id_in_D_format()
    {
        // [SCENARIO] MRP70 / Proposal sets: setId "defaults to the command id in D format".
        var (k, _) = Mrp51();
        var (save, _) = await SaveFromReadAsync(k, setId: null);

        var result = Commit(k, save, G);

        var id = save.CommandId.ToString("D");
        var emitted = Assert.Single(result.Events, e => e.Event is ProposalsSaved);
        Assert.Equal((SetStream(id), id), (emitted.Stream, ((ProposalsSaved)emitted.Event).SetId));
        Assert.Equal("PLN-1", Txt(await SetAsync(k, id), "no"));
    }

    // ==== MRP71 ============================================================================================================

    [Fact]
    public async Task MRP71_an_agent_saves_its_own_plan_and_the_handler_computes_the_cut_figures()
    {
        // [SCENARIO] MRP71
        var (k, _) = Mrp51();

        var result = Commit(k, Save(Mrp71Proposals()), G);

        Assert.Equal("PLN-1", No(result, PlnSeries));
        var saved = SavedOf(result);
        Assert.Equal(2, saved.FollowUps);
        var p1 = saved.Proposals.Single(p => p.Id == "P-1");
        Assert.Equal((Door, "1", 4m, Dec(12), Dec(14)), (p1.ItemNo, p1.BomAlternative, p1.Quantity, p1.StartDate!.Value, p1.DueDate));
        var p2 = saved.Proposals.Single(p => p.Id == "P-2");
        Assert.Equal((Blank, "A", 6m, 3m, Dec(8), Dec(9)), (p2.ItemNo, p2.BomAlternative, p2.Quantity, p2.Batches!.Value, p2.StartDate!.Value, p2.DueDate));

        var cut = WireJson(Assert.Single(p2.Cuts));
        Assert.Equal(("K-21", 3m, 9m, 24m), (Opt(cut, "lot"), Num(cut, "batches"), Num(cut, "lengthUsed"), Num(cut, "lengthLeft")));
        Assert.Equal("in=18 item=18 other=0 scrap=0 yield=100% scrap=0%", AreaText(cut));
        Assert.Equal((288.00m, 0m, 9.00m, 297.00m, 49.500000m), (p2.MaterialCost!.Value, p2.ByProductValue ?? 0m, p2.OperationCost!.Value, p2.TotalCost!.Value, p2.CostPerUnit!.Value));

        // A production proposal that is not a cut proposal has no cuts and no costs (PE23).
        Assert.Empty(p1.Cuts);
        Assert.Null(p1.TotalCost);
    }

    [Fact]
    public void MRP71_the_cut_figures_are_computed_whatever_the_saver_sends_for_the_proposal_quantity()
    {
        // [SCENARIO] MRP71: "P-2's computed quantity is 6" — the handler computes quantity = batches × outputs per batch.
        var (k, _) = Mrp51();
        var proposals = Mrp71Proposals();
        proposals[1] = proposals[1] with { Quantity = 99m };

        var result = Commit(k, Save(proposals), G);

        Assert.Equal(6m, SavedOf(result).Proposals.Single(p => p.Id == "P-2").Quantity);
    }

    // ==== MRP72: the refusals of the validator ==============================================================================

    private static ProposalInput[] With(ProposalInput second) => [DoorP1(), second];

    public static TheoryData<string, string, string, string> CutRefusals() => new()
    {
        // case, code, field, args
        { "a", CutLotWrongItem, "proposals[1].cuts[0].lot", "expected=COIL-2000, item=COIL-1000, lot=K-23" },
        { "b", CutTooNarrow, "proposals[1].cuts[0].lot", "usedWidth=2000, width=1000" },
        { "c", CutOverLength, "proposals[1].cuts[0].batches", "available=7, lot=K-23, needed=9" },
        { "d", CutOverLength, "proposals[1].cuts[1].batches", "available=24, lot=K-22, needed=27" },
        { "lot-not-found", CutLotNotFound, "proposals[1].cuts[0].lot", "" },
    };

    private static ProposalInput CaseProposal(string @case) => @case switch
    {
        "a" => CutProposal("P-2", "A", Dec(8), Dec(9), LotCut("K-23", 2m)),
        "b" => CutProposal("P-2", "A", Dec(8), Dec(9), LotCut("K-25", 1m)),
        "c" => CutProposal("P-2", "B", Dec(8), Dec(9), LotCut("K-23", 3m)),
        "d" => CutProposal("P-2", "B", Dec(8), Dec(9), LotCut("K-22", 6m), LotCut("K-22", 3m)),
        "lot-not-found" => CutProposal("P-2", "B", Dec(8), Dec(9), LotCut("K-99", 1m)),
        _ => throw new ArgumentOutOfRangeException(nameof(@case)),
    };

    [Theory]
    [MemberData(nameof(CutRefusals))]
    public void MRP72_an_infeasible_cut_is_refused_with_the_lot_the_needed_and_the_available_length(string @case, string code, string field, string args)
    {
        // [SCENARIO] MRP72 (a)–(d), and planning.cut-lot-not-found from the table.
        var (k, _) = Mrp51();

        var result = Refused(k, Save(With(CaseProposal(@case))), G);

        var error = ErrorOn(result, code, field);
        if (args.Length > 0)
        {
            Assert.Equal($"{code} {field} {{{args}}}", ErrorText(error));
        }

        Assert.False(string.IsNullOrWhiteSpace(error.Suggestion?.Command), "Every refusal suggests a next command (Errors).");
        Assert.Equal(0L, k.LastSequence(Company, PlnSeries));
    }

    [Fact]
    public void MRP72d_cuts_on_one_lot_count_in_order_so_the_first_cut_that_fits_is_not_the_one_blamed()
    {
        // [SCENARIO] MRP72 (d), reversed: 3 then 6 batches of K-22 (available 24): 9 m fit, 27 m do not, so cuts[1] is blamed.
        var (k, _) = Mrp51();

        var result = Refused(k, Save(With(CutProposal("P-2", "B", Dec(8), Dec(9), LotCut("K-22", 3m), LotCut("K-22", 6m)))), G);

        var error = ErrorOn(result, CutOverLength, "proposals[1].cuts[1].batches");
        Assert.Equal((24m, 27m), (ArgNum(error, "available"), ArgNum(error, "needed")));
    }

    [Fact]
    public void MRP72_cuts_on_one_lot_across_two_proposals_count_together()
    {
        // [SCENARIO] MRP72 / Errors: "the set's cuts on that lot, counted in order up to this one". Two proposals of 4 and
        // 5 batches on K-22 (24 available): 12 m fit, then 27 m do not.
        var (k, _) = Mrp51();

        var result = Refused(k, Save([DoorP1(), CutProposal("P-2", "B", Dec(8), Dec(9), LotCut("K-22", 4m)), CutProposal("P-3", "B", Dec(10), Dec(11), LotCut("K-22", 5m))]), G);

        var error = ErrorOn(result, CutOverLength, "proposals[2].cuts[0].batches");
        Assert.Equal(("K-22", 24m, 27m), (ArgText(error, "lot"), ArgNum(error, "available"), ArgNum(error, "needed")));
    }

    [Fact]
    public void MRP72_a_cut_that_uses_exactly_the_available_length_is_saved()
    {
        // [SCENARIO] MRP72 (c), the boundary: K-22 has 24 m available (30 on hand − 6 reserved for MO-2); 8 batches × 3 m = 24.
        var (k, _) = Mrp51();

        var result = Commit(k, Save(With(CutProposal("P-2", "B", Dec(8), Dec(9), LotCut("K-22", 8m)))), G);

        var cut = WireJson(Assert.Single(SavedOf(result).Proposals.Single(p => p.Id == "P-2").Cuts));
        Assert.Equal((24m, 0m), (Num(cut, "lengthUsed"), Num(cut, "lengthLeft")));
    }

    [Fact]
    public void MRP72e_a_fractional_batch_is_quantity_invalid()
    {
        // [SCENARIO] MRP72 (e): 1.5 batches. The proposal's batches and its cut's batches are both 1.5; either field is the
        // spec's (erratum PE35).
        var (k, _) = Mrp51();

        var result = Refused(k, Save(With(CutProposal("P-2", "B", Dec(8), Dec(9), LotCut("K-23", 1.5m)))), G);

        var error = Assert.Single(result.Errors, e => e.Code == QuantityInvalid);
        Assert.Contains(error.Field, new[] { "proposals[1].batches", "proposals[1].cuts[0].batches" });
    }

    public static TheoryData<string, string> QuantityRefusals() => new()
    {
        { "zero-quantity", "proposals[0].quantity" },
        { "negative-quantity", "proposals[0].quantity" },
        { "zero-cut-batches", "proposals[1].cuts[0].batches" },
        { "fractional-production-batches", "proposals[1].batches" },
        { "zero-purchase", "proposals[1].quantity" },
    };

    [Theory]
    [MemberData(nameof(QuantityRefusals))]
    public void MRP72_quantities_must_be_positive_and_batches_whole(string @case, string field)
    {
        // [SCENARIO] MRP72 / Errors: planning.quantity-invalid on proposals[i].quantity / .batches / .cuts[j].batches.
        var (k, _) = Mrp51();
        ProposalInput[] proposals = @case switch
        {
            "zero-quantity" => [DoorP1() with { Quantity = 0m }],
            "negative-quantity" => [DoorP1() with { Quantity = -1m }],
            "zero-cut-batches" => [DoorP1(), CutProposal("P-2", "B", Dec(8), Dec(9), LotCut("K-23", 0m)) with { Batches = 2m }],
            "fractional-production-batches" => [DoorP1(), Production("P-2", Blank, "B", Dec(8), Dec(9), batches: 2.5m)],
            "zero-purchase" => [DoorP1(), Purchase("P-2", Coil1000, V2, 0m, Dec(20), new DateOnly(2027, 1, 10), 16.20m, Usd)],
            _ => throw new ArgumentOutOfRangeException(nameof(@case)),
        };

        var result = Refused(k, Save(proposals), G);

        ErrorOn(result, QuantityInvalid, field);
    }

    [Fact]
    public void MRP72f_a_cut_items_alternative_without_an_active_pattern_is_pattern_not_found()
    {
        // [SCENARIO] MRP72 (f)
        var (k, _) = Mrp51();

        var result = Refused(k, Save(With(CutProposal("P-2", "D", Dec(8), Dec(9), LotCut("K-23", 2m)))), G);

        ErrorOn(result, PatternNotFound, "proposals[1].bomAlternative");
    }

    [Fact]
    public void MRP72f_a_blocked_pattern_is_not_active()
    {
        // [SCENARIO] MRP72 (f) / Errors: "a cut item's alternative without an active pattern". B blocked.
        var (k, _) = Mrp51(more: Pattern(Blank, "B", (Blank, 1000m, 1)) with { Blocked = true });

        var result = Refused(k, Save(With(BlankBFromK23())), G);

        ErrorOn(result, PatternNotFound, "proposals[1].bomAlternative");
    }

    [Fact]
    public void MRP72_a_pattern_that_does_not_match_the_BOM_version_on_the_start_date_is_pattern_mismatch()
    {
        // [SCENARIO] MRP72 / Errors and MRP66: BLANK B's V2 from 11 Dec inputs COIL-1250; pattern B is for COIL-1000. A cut
        // proposal on B starting 12 Dec is refused, naming the version V2 (PE26). Starting 8 Dec (V1) it is saved.
        var bomV2 = new Command[]
        {
            CoBom(Blank, "V2", Dec(11), [Line(Coil1250, 3m)], [new BomOutput(Blank, 1m, Weight: 3.0m)], new BomAllocation(AllocationMethod.Physical), alternative: "B"),
            Certify(Blank, "V2").WithAlternative("B"),
        };
        var (k, _) = Mrp51(more: bomV2);

        var result = Refused(k, Save(With(CutProposal("P-2", "B", Dec(12), Dec(13), LotCut("K-23", 2m)))), G);

        var error = ErrorOn(result, "planning.pattern-mismatch", "proposals[1].bomAlternative");
        Assert.Equal("V2", ArgText(error, "version"));
        Commit(k, Save(With(BlankBFromK23())), G);
    }

    [Fact]
    public void MRP72g_a_vendorless_purchase_and_the_cut_that_only_draws_on_it_are_skipped_with_warnings()
    {
        // [SCENARIO] MRP72 (g)
        var (k, _) = Mrp51();
        ProposalInput[] proposals =
        [
            DoorP1(),
            BlankBFromK23(),
            Purchase("P-7", Coil1000, null, 30m, Dec(7), Dec(17)),
            CutProposal("P-8", "B", Dec(18), Dec(19), PurchaseCut("P-7", 2m)),
        ];

        var result = Commit(k, Save(proposals), G);

        var saved = SavedOf(result);
        Assert.Equal(["P-1", "P-2"], saved.Proposals.Select(p => p.Id));
        Assert.Equal(2, saved.FollowUps);
        Assert.Equal(
            ["planning.proposal-skipped proposals[2] {id=P-7, reason=no-vendor}", "planning.proposal-skipped proposals[3] {id=P-8, reason=depends-on-skipped}"],
            result.Warnings.Select(ErrorText));
        Assert.Equal(["2 P-7 no-vendor", "3 P-8 depends-on-skipped"], saved.Skipped.Select(s => $"{s.Index} {s.Id} {s.Reason}"));
    }

    [Fact]
    public async Task MRP72g_the_record_shows_the_save_warnings()
    {
        // [SCENARIO] MRP72 (g) / The set record: "the warnings of the save (skipped proposals)".
        var (k, _) = Mrp51();
        Commit(k, Save([DoorP1(), Purchase("P-7", Coil1000, null, 30m, Dec(7), Dec(17))], setId: "S1"), G);

        var record = await SetAsync(k, "S1");

        Assert.Contains("planning.proposal-skipped proposals[1] {id=P-7, reason=no-vendor}", RecordWarnings(record));
    }

    [Fact]
    public void MRP72g_a_cut_with_another_source_left_keeps_that_cut()
    {
        // [SCENARIO] Proposal sets, Skipped proposals: "A cut whose other cuts remain keeps them".
        var (k, _) = Mrp51();
        ProposalInput[] proposals =
        [
            DoorP1(),
            Purchase("P-7", Coil1000, null, 30m, Dec(7), Dec(17)),
            CutProposal("P-8", "B", Dec(8), Dec(9), LotCut("K-23", 2m), PurchaseCut("P-7", 2m)),
        ];

        var result = Commit(k, Save(proposals), G);

        var p8 = SavedOf(result).Proposals.Single(p => p.Id == "P-8");
        Assert.Equal(["K-23"], p8.Cuts.Select(c => Opt(WireJson(c), "lot")));
        Assert.Equal(["planning.proposal-skipped proposals[1] {id=P-7, reason=no-vendor}"], result.Warnings.Select(ErrorText));
    }

    [Fact]
    public void MRP72h_a_cut_drawing_on_a_purchase_proposal_of_another_item_is_cut_source_invalid()
    {
        // [SCENARIO] MRP72 (h): a cut on B (COIL-1000) whose purchaseProposal buys COIL-2000.
        var (k, _) = Mrp51();
        ProposalInput[] proposals =
        [
            DoorP1(),
            Purchase("P-9", Coil2000, V1, 60m, Dec(7), Dec(17), 32.00m, "EUR"),
            CutProposal("P-2", "B", Dec(18), Dec(19), PurchaseCut("P-9", 1m)),
        ];

        var result = Refused(k, Save(proposals), G);

        ErrorOn(result, CutSourceInvalid, "proposals[2].cuts[0]");
    }

    [Fact]
    public void MRP72h_cuts_beyond_the_purchase_proposals_quantity_are_cut_source_invalid()
    {
        // [SCENARIO] Errors: cut-source-invalid "one over its … proposed length (args available, needed)". P-6 buys 30 m of
        // COIL-1000; 11 batches of B need 33 m.
        var (k, _) = Mrp51();
        ProposalInput[] proposals =
        [
            Purchase("P-6", Coil1000, V1, 30m, Dec(7), Dec(17), 16.00m, "EUR"),
            CutProposal("P-5", "B", Dec(18), Dec(19), PurchaseCut("P-6", 11m)),
        ];

        var result = Refused(k, Save(proposals), G);

        var error = ErrorOn(result, CutSourceInvalid, "proposals[1].cuts[0]");
        Assert.Equal((30m, 33m), (ArgNum(error, "available"), ArgNum(error, "needed")));
    }

    [Fact]
    public void MRP72h_a_cut_on_an_open_receipt_within_its_outstanding_length_is_saved_and_beyond_it_is_refused()
    {
        // [SCENARIO] Proposal sets: "receipt (orderNo, lineNo)"; Errors: cut-source-invalid over the outstanding length.
        // G-PLAN's PO-2 line 1 has 30 m of COIL-1000 outstanding (expected 16 Dec).
        var (k, d) = Mrp51();

        Commit(k, Save([CutProposal("P-2", "B", Dec(16), Dec(17), ReceiptCut(d.Po2, 1, 10m))], setId: "R1"), G);
        var result = Refused(k, Save([CutProposal("P-2", "B", Dec(16), Dec(17), ReceiptCut(d.Po2, 1, 11m))], setId: "R2"), G);

        var error = ErrorOn(result, CutSourceInvalid, "proposals[0].cuts[0]");
        Assert.Equal((30m, 33m), (ArgNum(error, "available"), ArgNum(error, "needed")));
    }

    [Fact]
    public void MRP72i_a_due_date_before_the_start_date_is_date_invalid()
    {
        // [SCENARIO] MRP72 (i)
        var (k, _) = Mrp51();

        var result = Refused(k, Save([Production("P-1", Door, "1", Dec(12), Dec(11), quantity: 4m)]), G);

        ErrorOn(result, DateInvalid, "proposals[0].dueDate");
    }

    [Fact]
    public void MRP72i_a_purchase_due_before_its_order_date_is_date_invalid()
    {
        // [SCENARIO] Errors: date-invalid "due before start or order date".
        var (k, _) = Mrp51();

        var result = Refused(k, Save([DoorP1(), Purchase("P-2", Coil1000, V1, 30m, Dec(20), Dec(19), 16.00m, "EUR")]), G);

        ErrorOn(result, DateInvalid, "proposals[1].dueDate");
    }

    [Fact]
    public void MRP72i_due_on_the_start_date_is_saved()
    {
        // [SCENARIO] Errors: date-invalid rule "due ≥ start / order date" — equal dates are valid.
        var (k, _) = Mrp51();

        Commit(k, Save([Production("P-1", Door, "1", Dec(12), Dec(12), quantity: 4m)]), G);
    }

    private static ProposalInput[] Doors(int count) =>
        [.. Enumerable.Range(1, count).Select(i => Production($"P-{i:000}", Door, "1", Dec(12), Dec(14), quantity: 1m))];

    [Fact]
    public void MRP72j_250_production_proposals_need_250_follow_ups_and_are_refused()
    {
        // [SCENARIO] MRP72 (j)
        var (k, _) = Mrp51();

        var result = Refused(k, Save(Doors(250)), G);

        Assert.Equal($"{ProposalSetTooLarge} proposals {{followUps=250, max=249}}", ErrorText(ErrorOn(result, ProposalSetTooLarge, "proposals")));
    }

    [Fact]
    public void MRP72j_249_follow_ups_are_saved()
    {
        // [SCENARIO] MRP72 (j), the boundary: ≤ 249 follow-ups.
        var (k, _) = Mrp51();

        var result = Commit(k, Save(Doors(249)), G);

        Assert.Equal(249, SavedOf(result).FollowUps);
    }

    [Fact]
    public void MRP72j_purchase_proposals_count_one_follow_up_per_vendor_group()
    {
        // [SCENARIO] Errors: "production proposals + purchase groups". 248 production proposals and 3 purchases in 2 groups
        // (V1 EUR 20 Dec twice, V2 USD 20 Dec) need 250; with the V2 purchase on the V1 group's date and vendor, 249.
        var (k, _) = Mrp51();
        var due = new DateOnly(2027, 1, 10);
        ProposalInput[] purchases =
        [
            Purchase("Q-1", Coil1000, V1, 30m, Dec(20), due, 16.00m, "EUR"),
            Purchase("Q-2", Coil2000, V1, 60m, Dec(20), due, 32.00m, "EUR"),
            Purchase("Q-3", Coil1000, V2, 30m, Dec(20), due, 16.20m, Usd),
        ];

        var refused = Refused(k, Save([.. Doors(248), .. purchases]), G);
        Assert.Equal("250", ArgText(ErrorOn(refused, ProposalSetTooLarge, "proposals"), "followUps"));

        var saved = Commit(k, Save([.. Doors(248), .. purchases[..2]]), G);
        Assert.Equal(249, SavedOf(saved).FollowUps);
    }

    [Fact]
    public async Task MRP72k_a_second_save_of_S1_with_another_command_id_is_set_exists()
    {
        // [SCENARIO] MRP72 (k)
        var (k, _) = Mrp51();
        var (save, _) = await SaveFromReadAsync(k);
        Commit(k, save, G);

        var result = Refused(k, save with { CommandId = Id() }, G);

        ErrorOn(result, SetExists, "setId");
        Assert.Equal(1L, k.LastSequence(Company, PlnSeries));
    }

    [Fact]
    public void MRP72l_an_empty_proposals_list_is_proposals_required()
    {
        // [SCENARIO] MRP72 (l)
        var (k, _) = Mrp51();

        ErrorOn(Refused(k, Save([]), G), ProposalsRequired, "proposals");
    }

    [Fact]
    public void MRP72m_only_a_vendorless_purchase_leaves_nothing_and_is_proposals_required()
    {
        // [SCENARIO] MRP72 (m)
        var (k, _) = Mrp51();

        ErrorOn(Refused(k, Save([Purchase("P-7", Coil1000, null, 30m, Dec(7), Dec(17))]), G), ProposalsRequired, "proposals");
    }

    public static TheoryData<string> BadSetIds() => new()
    {
        new string('S', 51),
        "S 1",
        "S/1",
        "Š1",
        "",
    };

    [Theory]
    [MemberData(nameof(BadSetIds))]
    public void MRP72_a_set_id_over_50_characters_or_outside_the_alphabet_is_set_id_invalid(string setId)
    {
        // [SCENARIO] Errors: planning.set-id-invalid (args max 50).
        var (k, _) = Mrp51();

        var error = ErrorOn(Refused(k, Save([DoorP1()], setId: setId), G), SetIdInvalid, "setId");

        Assert.Equal("50", ArgText(error, "max"));
    }

    [Fact]
    public void MRP72_a_set_id_of_50_characters_of_the_alphabet_is_saved()
    {
        // [SCENARIO] Errors: the boundary of set-id-invalid.
        var (k, _) = Mrp51();
        var id = "Aa0._-" + new string('z', 44);

        var result = Commit(k, Save([DoorP1()], setId: id), G);

        Assert.Equal(id, SavedOf(result).SetId);
    }

    public static TheoryData<string> BadProposalIds() => new()
    {
        new string('P', 31),
        "",
        "P 1",
        "P/1",
        "Š1",
    };

    [Theory]
    [MemberData(nameof(BadProposalIds))]
    public void PE48_a_proposal_id_over_30_characters_empty_or_outside_the_alphabet_is_proposal_id_invalid(string id)
    {
        // [SCENARIO] Erratum PE48 (coordinator ruling): proposals[i].id is 1-30 characters of [A-Za-z0-9._-], so that
        // the created orders' sourceRef PLN-n/<id> stays within PE33's 50. The bad id is the second proposal's.
        var (k, _) = Mrp51();

        ErrorOn(Refused(k, Save([DoorP1(), DoorP1(id)]), G), ProposalIdInvalid, "proposals[1].id");
    }

    [Fact]
    public void PE48_a_proposal_id_of_30_characters_of_the_alphabet_is_saved_and_its_source_ref_fits()
    {
        // [SCENARIO] Erratum PE48: the boundary. PLN-1/ plus 30 characters is 36, within 50.
        var (k, _) = Mrp51();
        var id = "Aa0._-" + new string('z', 24);

        var saved = SavedOf(Commit(k, Save([DoorP1(id)], setId: "S30"), G));

        Assert.Equal([id], saved.Proposals.Select(p => p.Id));
        var order = Assert.IsType<CreateProductionOrder>(Accept(k, "S30").Steps[1].Command);
        Assert.Equal($"PLN-1/{id}", order.SourceRef);
    }

    [Fact]
    public void PE51_501_proposals_are_refused_proposal_set_too_large_with_proposals_and_max_500()
    {
        // [SCENARIO] Erratum PE51 (coordinator ruling): more than 500 proposals are refused before any proposal is
        // validated, with args proposals and max 500 (the follow-up cap of 249 is a separate check with followUps).
        // Every proposal here is also invalid (an unknown item), so a refusal that validated them would name their fields.
        var (k, _) = Mrp51();
        ProposalInput[] proposals = [.. Enumerable.Range(1, 501).Select(i => Production($"P-{i:000}", "NO-SUCH", "1", Dec(12), Dec(14), quantity: 1m))];

        var result = Refused(k, Save(proposals), G);

        var error = Assert.Single(result.Errors);
        Assert.Equal((ProposalSetTooLarge, "proposals"), (error.Code, error.Field));
        Assert.Equal(501m, ArgNum(error, "proposals"));
        Assert.Equal(500m, ArgNum(error, "max"));
        Assert.Null(ArgText(error, "followUps"));
    }

    [Fact]
    public void PE51_the_follow_up_cap_is_a_separate_check_with_followUps_and_max_249()
    {
        // [SCENARIO] Erratum PE51 with MRP72 (j): 250 valid production proposals are under the 500 cap, so the refusal is
        // the follow-up cap, args followUps 250 and max 249, without the proposals arg.
        var (k, _) = Mrp51();

        var error = ErrorOn(Refused(k, Save(Doors(250)), G), ProposalSetTooLarge, "proposals");

        Assert.Equal(250m, ArgNum(error, "followUps"));
        Assert.Equal(249m, ArgNum(error, "max"));
        Assert.Null(ArgText(error, "proposals"));
    }

    [Fact]
    public void MRP72_two_proposals_with_one_id_are_proposal_duplicate_id()
    {
        // [SCENARIO] Errors: planning.proposal-duplicate-id on proposals[i].id (the second).
        var (k, _) = Mrp51();

        ErrorOn(Refused(k, Save([DoorP1(), BlankBFromK23("P-1")]), G), ProposalDuplicateId, "proposals[1].id");
    }

    [Fact]
    public void MRP72_an_unknown_item_or_vendor_and_a_blocked_item_or_vendor_are_refused_on_their_field()
    {
        // [SCENARIO] Errors: vendor.not-found, vendor.blocked, item.not-found, item.blocked "as elsewhere", on the field.
        var (k, _) = Mrp51();
        var due = new DateOnly(2027, 1, 10);

        ErrorOn(Refused(k, Save([DoorP1(), Production("P-2", "NO-SUCH", "1", Dec(8), Dec(9), quantity: 1m)]), G), "item.not-found", "proposals[1].itemNo");
        ErrorOn(Refused(k, Save([DoorP1(), Purchase("P-2", Coil1000, Guid.NewGuid(), 30m, Dec(20), due, 16m, "EUR")]), G), "vendor.not-found", "proposals[1].vendorId");

        Run(k, new UpdateItem(Id(), Door, Blocked: true));
        ErrorOn(Refused(k, Save([DoorP1()]), G), "item.blocked", "proposals[0].itemNo");
    }

    [Fact]
    public void MRP72_simulation_gives_each_refusal_and_warning_identically()
    {
        // [SCENARIO] MRP72: "Simulate gives each refusal and warning identically" — over every case above at once.
        var (k, d) = Mrp51();
        ProposalInput[][] cases =
        [
            With(CaseProposal("a")), With(CaseProposal("b")), With(CaseProposal("c")), With(CaseProposal("d")),
            With(CutProposal("P-2", "B", Dec(8), Dec(9), LotCut("K-23", 1.5m))),
            With(CutProposal("P-2", "D", Dec(8), Dec(9), LotCut("K-23", 2m))),
            [DoorP1(), BlankBFromK23(), Purchase("P-7", Coil1000, null, 30m, Dec(7), Dec(17)), CutProposal("P-8", "B", Dec(18), Dec(19), PurchaseCut("P-7", 2m))],
            [Production("P-1", Door, "1", Dec(12), Dec(11), quantity: 4m)],
            Doors(250),
            [],
            [Purchase("P-7", Coil1000, null, 30m, Dec(7), Dec(17))],
            [CutProposal("P-2", "B", Dec(16), Dec(17), ReceiptCut(d.Po2, 1, 11m))],
        ];

        foreach (var proposals in cases)
        {
            var command = Save(proposals, setId: "SIM-" + k.Log.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
            var simulated = k.Simulate(G, CommandPlan.Of(command));
            var executed = k.Execute(G, CommandPlan.Of(command with { CommandId = Id() }));
            Assert.Equal(string.Join("; ", simulated.Errors.Select(ErrorText)), string.Join("; ", executed.Errors.Select(ErrorText)));
            Assert.Equal(string.Join("; ", simulated.Warnings.Select(ErrorText)), string.Join("; ", executed.Warnings.Select(ErrorText)));

            // Every case is a planning refusal or warning, never the kernel's own (e.g. an unknown command).
            Assert.NotEmpty(simulated.Errors.Concat(simulated.Warnings));
            Assert.All(simulated.Errors.Concat(simulated.Warnings), e => Assert.StartsWith("planning.", e.Code, StringComparison.Ordinal));
        }
    }

    // ==== X2 surface on save (the P3 part of PX32–PX34 lives in ExternalProposalsTests) ============================================

    [Fact]
    public async Task MRP70_note_scope_and_basis_are_stored_and_the_origin_of_a_read_set_is_plan()
    {
        // [SCENARIO] MRP70 / The set record: the header shows asOf, location, scope, note; origin is derived from the basis.
        var (k, _) = Mrp51();
        var (save, _) = await SaveFromReadAsync(k);

        Commit(k, save with { Note = "<b>morning run</b>" }, G);

        var record = await SetAsync(k, "S1");
        Assert.Equal(("<b>morning run</b>", "plan", "2026-12-07", Plant), (Txt(record, "note"), Txt(record, "origin"), Txt(record, "asOf"), Txt(record, "locationCode")));
        Assert.Equal(0m, Num(record, "acceptanceVersion"));
        Assert.Equal(TestContexts.AgentForUser.Actor.Id, Opt(record["savedBy"]!.AsObject(), "id"));
    }
}
