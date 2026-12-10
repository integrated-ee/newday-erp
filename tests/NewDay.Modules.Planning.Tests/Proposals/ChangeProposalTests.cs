using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.DraftOrderKit;
using static NewDay.Modules.Planning.Tests.PlanningKit;
using static NewDay.Modules.Planning.Tests.Proposals.ProposalKit;

namespace NewDay.Modules.Planning.Tests.Proposals;

/// <summary>
/// docs/specs/planning.md <i>C1: change proposals for draft orders</i> (#610), the set: <c>planning.save-proposals</c>
/// stores and checks change proposals (the C1 checks after id, kind and item, before vendor, quantity, date and cut; one
/// error per proposal), <c>planning.accept-proposals</c> re-checks each changed order and runs one
/// <c>production.change-order</c> per production change and one <c>purchase.change-order</c> per changed purchase order
/// after the create follow-ups (C1-7, C1-8, C1-9). MRP97–MRP100, MRP105 (the save). Every command is simulated first and
/// must agree with execute and write nothing (<see cref="ProposalKit.SimulateThenExecute"/>).
/// </summary>
public sealed class ChangeProposalTests
{
    private const string OrderNotFound = "planning.order-not-found";
    private const string OrderNotDraft = "planning.order-not-draft";
    private const string OrderChanged = "planning.order-changed";
    private const string ChangeMismatch = "planning.change-mismatch";
    private const string ChangeDuplicate = "planning.change-duplicate";

    /// <summary>MRP97's world and save: G-DRAFT-PO, MRP94's proposals saved as S9 with the read's basis.</summary>
    private static async Task<(DraftWorld World, SaveProposals Save, ExecutionResult Saved)> Mrp97SavedAsync()
    {
        var w = DraftPo();
        var (save, rows) = await SaveFromReadC1Async(w.Kernel, "S9", Coil1000);
        Assert.Equal(["P-1"], rows.Select(r => Txt(r, "id")));
        var saved = Commit(w.Kernel, save, G);
        return (w, save, saved);
    }

    /// <summary>MRP94's P-1 as the input a save sends (MRP100's base, MRP105's save).</summary>
    private static ProposalInput Mrp94P1(string po2, long version) =>
        Purchase("P-1", Coil1000, V1, 60m, Dec(3), Dec(16), 16.50m, "EUR") with { ChangesOrder = po2, ChangesLine = 1, OrderVersion = version, QuantityBefore = 30m };

    /// <summary>MRP90's P-1 as the input a save sends.</summary>
    private static ProposalInput Mrp90P1(string mo1, long version) =>
        Production("P-1", Door, "1", Dec(9), Dec(10), quantity: 8m) with { ChangesOrder = mo1, OrderVersion = version, QuantityBefore = 4m };

    private static string FollowUpText(AcceptanceFollowUp f) => $"{f.CommandId:D} {f.Kind} [{string.Join(",", f.ProposalIds)}] {f.OrderNo ?? "-"}";

    // ==== MRP97 ===========================================================================================================

    [Fact]
    public async Task MRP97_the_saved_change_proposal_keeps_the_order_line_version_and_quantity_before()
    {
        // [SCENARIO] MRP97, the save: P-1 stored with changesOrder PO-2, line 1, orderVersion v, quantityBefore 30,
        // quantity 60, price 16.50 (the order's).
        var (w, _, saved) = await Mrp97SavedAsync();

        var ev = Assert.Single(EventsOf<ProposalsSaved>(saved));
        var p1 = Assert.Single(ev.Proposals);
        Assert.Equal(
            ("P-1", ProposalKind.Purchase, Coil1000, w.Docs.Po2, (int?)1, (long?)w.Po2Version, (decimal?)30m, 60m),
            (p1.Id, p1.Kind, p1.ItemNo, p1.ChangesOrder, p1.ChangesLine, p1.OrderVersion, p1.QuantityBefore, p1.Quantity));
        Assert.Equal(((Guid?)V1, "EUR", (decimal?)16.50m, (DateOnly?)Dec(3), Dec(16)), (p1.VendorId, p1.Currency, p1.UnitPrice, p1.OrderDate, p1.DueDate));
        Assert.Equal(1, ev.FollowUps);
        Assert.Empty(ev.Skipped);
        Assert.Equal(1L, w.Po2Version);
    }

    [Fact]
    public async Task MRP97_accepting_runs_one_purchase_change_order_with_every_line_and_the_expected_version_and_PO_2_stays_a_draft()
    {
        // [SCENARIO] MRP97, the acceptance: one follow-up {purchase, [P-1], orderNo PO-2}; purchase.change-order PO-2,
        // expectedVersion v, lines [1: COIL-1000 60 × 16.50, expected 16 Dec]; PO-2 is version v + 1 with line 1 at 60,
        // still a draft; no PO number is drawn. The simulation returns the same steps and writes nothing.
        var (w, _, _) = await Mrp97SavedAsync();
        var k = w.Kernel;
        var v = w.Po2Version;
        var lineBefore = PurchaseOrder(k, w.Docs.Po2).Line(1)!.Line;
        var follow = PurchaseChangeFollowUp("S9", w.Docs.Po2);

        var (simulated, executed) = SimulateThenExecute(k, new AcceptProposals(Id(), "S9"), P);

        foreach (var result in new[] { simulated, executed })
        {
            Assert.True(result.Succeeded, Json(result.Errors));
            Assert.Equal(2, result.Steps.Count);
            var change = Assert.IsType<ChangePurchaseOrder>(result.Steps[1].Command);
            Assert.Equal((follow, w.Docs.Po2, (long?)v), (change.CommandId, change.OrderNo, change.ExpectedVersion));
            Assert.Equal(((Guid?)null, (string?)null, (DateOnly?)null), (change.VendorId, change.Currency, change.OrderDate));
            var line = Assert.Single(change.Lines);
            Assert.Equal(
                ((int?)1, PurchaseOrderLineKind.Item, Coil1000, 60m, (decimal?)16.50m, (DateOnly?)Dec(16), Plant, lineBefore.Description),
                (line.LineNo, line.Kind, line.ItemNo, line.Quantity, line.UnitPrice, line.ExpectedDate, line.LocationCode, line.Description));
            Assert.DoesNotContain(result.Numbers, n => n.Series == "PO");
        }

        Assert.True(executed.Committed);
        var accepted = Assert.Single(EventsOf<ProposalsAccepted>(executed));
        Assert.Equal([$"{follow:D} Purchase [P-1] {w.Docs.Po2}"], accepted.FollowUps.Select(FollowUpText));
        Assert.Equal(["P-1"], accepted.Accepted);

        var po2 = PurchaseOrder(k, w.Docs.Po2);
        Assert.Equal((v + 1, PurchaseOrderStatus.Draft, 60m, 16.50m), (po2.Version, po2.Status, po2.Line(1)!.Line.Quantity, po2.Line(1)!.Line.UnitPrice));
        Assert.Single(po2.Lines);
        Assert.Equal($"S9 Purchase [P-1] {w.Docs.Po2}", AcceptedText(await AcceptedOrderAsync(k, follow)));
        Assert.Equal("accepted", Txt(await SetAsync(k, "S9"), "status"));
    }

    [Fact]
    public async Task MRP97_after_the_acceptance_MRP94s_read_is_covered_by_PO_2s_49_and_proposes_nothing()
    {
        // [SCENARIO] MRP97: "MRP94's read again: SO-3/1 is covered by stock 31 and PO-2 49 (16 Dec); no proposal".
        var (w, _, _) = await Mrp97SavedAsync();
        Accept(w.Kernel, "S9");

        var plan = await ReadAsync(w.Kernel, Coil1000);

        Assert.Equal(
            $"{Coil1000} sales-line {w.So3}/1 2026-12-20 80: stock K-22 24, stock K-23 7, incoming {w.Docs.Po2}/1 2026-12-16 49 => covered",
            RowText(plan.Row(Coil1000, $"{w.So3}/1")));
        Assert.Empty(plan.Proposals);
    }

    [Fact]
    public async Task MRP97_a_change_follow_up_id_never_collides_with_a_create_follow_up_id()
    {
        // The kind parts "production-change" and "purchase-change" differ from the create follow-ups', so a proposal id can
        // never collide with an order number.
        Assert.NotEqual(ProductionFollowUp("S9", "PO-2"), PurchaseChangeFollowUp("S9", "PO-2"));
        Assert.NotEqual(ProductionFollowUp("S9", "MO-1"), ProductionChangeFollowUp("S9", "MO-1"));
        Assert.NotEqual(ProductionChangeFollowUp("S9", "X"), PurchaseChangeFollowUp("S9", "X"));
        await Task.CompletedTask;
    }

    // ==== MRP98 ===========================================================================================================

    [Fact]
    public async Task MRP98_accepting_MRP90_creates_P_2s_order_then_changes_MO_1_to_8_posting_nothing_and_a_change_back_corrects_it()
    {
        // [SCENARIO] MRP98: step order is the create follow-ups (P-2), then the production changes in proposal id order.
        var w = DraftMo();
        var k = w.Kernel;
        var (save, _) = await SaveFromReadC1Async(k, "S10", Door);
        var saved = Assert.Single(EventsOf<ProposalsSaved>(Commit(k, save, G)));
        var p1 = saved.Proposals.Single(p => p.Id == "P-1");
        Assert.Equal((w.Docs.Mo1, (int?)null, (long?)1L, (decimal?)4m, 8m, "1"), (p1.ChangesOrder, p1.ChangesLine, p1.OrderVersion, p1.QuantityBefore, p1.Quantity, p1.BomAlternative));
        Assert.Equal(2, saved.FollowUps);
        var journal = k.Journal.Count;
        var create = ProductionFollowUp("S10", "P-2");
        var change = ProductionChangeFollowUp("S10", w.Docs.Mo1);

        var result = Accept(k, "S10");

        Assert.Equal([nameof(AcceptProposals), nameof(CreateProductionOrder), nameof(ChangeProductionOrder)], result.Steps.Select(s => s.Command.GetType().Name));
        Assert.Equal(create, result.Steps[1].Command.CommandId);
        var cmd = Assert.IsType<ChangeProductionOrder>(result.Steps[2].Command);
        Assert.Equal((change, w.Docs.Mo1, Dec(7), (decimal?)8m), (cmd.CommandId, cmd.OrderNo, cmd.PostingDate, cmd.Quantity));
        Assert.Equal(((DateOnly?)null, (DateOnly?)null, (decimal?)null), (cmd.StartDate, cmd.DueDate, cmd.Batches));
        Assert.Null(cmd.Components);
        Assert.Null(cmd.Operations);
        var accepted = Assert.Single(EventsOf<ProposalsAccepted>(result));
        Assert.Equal([$"{create:D} Production [P-2] -", $"{change:D} Production [P-1] {w.Docs.Mo1}"], accepted.FollowUps.Select(FollowUpText));

        var mo1 = Order(k, w.Docs.Mo1)!;
        Assert.Equal((2L, 8m, ProductionOrderStatus.Draft), (ProductionVersion(k, w.Docs.Mo1), mo1.Quantity, mo1.Status));
        Assert.Equal([$"1 {Blank} 8"], mo1.Components.Select(c => $"{c.LineNo} {c.ItemNo} {N(c.ExpectedQuantity)}"));
        Assert.Equal(journal, k.Journal.Count);

        // C1-8: the correction is another change that sets quantityBefore again; the order keeps every version.
        Run(k, new ChangeProductionOrder(Id(), w.Docs.Mo1, Dec(7), Quantity: 4m));
        mo1 = Order(k, w.Docs.Mo1)!;
        Assert.Equal((3L, 4m), (ProductionVersion(k, w.Docs.Mo1), mo1.Quantity));
        Assert.Equal([$"1 {Blank} 4"], mo1.Components.Select(c => $"{c.LineNo} {c.ItemNo} {N(c.ExpectedQuantity)}"));
        Assert.Equal(journal, k.Journal.Count);
    }

    // ==== MRP99 ===========================================================================================================

    [Fact]
    public async Task MRP99a_PO_2_changed_by_a_person_after_the_save_refuses_the_acceptance_order_changed()
    {
        // [SCENARIO] MRP99 (a): field setId (no proposalIds), args proposal P-1, order PO-2, version v, current v + 1.
        var (w, _, _) = await Mrp97SavedAsync();
        var v = w.Po2Version;
        Run(w.Kernel, new ChangePurchaseOrder(Id(), w.Docs.Po2, [new PurchaseOrderLineInput(Coil1000, 40m, 16.50m, ExpectedDate: Dec(16), LineNo: 1)]));

        var result = Refused(w.Kernel, new AcceptProposals(Id(), "S9"), P);

        var error = ErrorOn(result, OrderChanged, "setId");
        Assert.Equal(("P-1", w.Docs.Po2), (ArgText(error, "proposal"), ArgText(error, "order")));
        Assert.Equal((v, v + 1), (ArgNum(error, "version"), ArgNum(error, "current")));
        Assert.Equal("saved", Txt(await SetAsync(w.Kernel, "S9"), "status"));
        Assert.Equal((v + 1, 40m), (w.Po2Version, PurchaseOrder(w.Kernel, w.Docs.Po2).Line(1)!.Line.Quantity));
    }

    [Fact]
    public async Task MRP99a_with_proposal_ids_the_error_is_on_the_id()
    {
        // Errors (C1): field proposalIds[i] when ids were given.
        var (w, _, _) = await Mrp97SavedAsync();
        Run(w.Kernel, new ChangePurchaseOrder(Id(), w.Docs.Po2, [new PurchaseOrderLineInput(Coil1000, 40m, 16.50m, ExpectedDate: Dec(16), LineNo: 1)]));

        var result = Refused(w.Kernel, new AcceptProposals(Id(), "S9", ["P-1"]), P);

        Assert.Equal("P-1", ArgText(ErrorOn(result, OrderChanged, "proposalIds[0]"), "proposal"));
    }

    [Fact]
    public async Task MRP99b_PO_2_issued_after_the_save_refuses_the_acceptance_order_not_draft()
    {
        // [SCENARIO] MRP99 (b): args status issued; nothing is changed and the set stays saved.
        var (w, _, _) = await Mrp97SavedAsync();
        Run(w.Kernel, IssuePo(w.Docs.Po2));
        var version = w.Po2Version;

        var result = Refused(w.Kernel, new AcceptProposals(Id(), "S9"), P);

        var error = ErrorOn(result, OrderNotDraft, "setId");
        Assert.Equal(("P-1", w.Docs.Po2, "issued"), (ArgText(error, "proposal"), ArgText(error, "order"), ArgText(error, "status")));
        Assert.Equal("saved", Txt(await SetAsync(w.Kernel, "S9"), "status"));
        Assert.Equal((version, 30m), (w.Po2Version, PurchaseOrder(w.Kernel, w.Docs.Po2).Line(1)!.Line.Quantity));
    }

    [Fact]
    public async Task MRP99_edge_a_production_draft_changed_after_the_save_refuses_the_acceptance_and_P_2s_order_is_not_created()
    {
        // C1-7 for production: MO-1's due date changed by a person (version 2) after S10 was saved at version 1.
        var w = DraftMo();
        var (save, _) = await SaveFromReadC1Async(w.Kernel, "S10", Door);
        Commit(w.Kernel, save, G);
        Run(w.Kernel, new ChangeProductionOrder(Id(), w.Docs.Mo1, Dec(7), DueDate: Dec(11)));
        var mo = w.Kernel.LastSequence(Company, MoSeries);

        var result = Refused(w.Kernel, new AcceptProposals(Id(), "S10"), P);

        var error = ErrorOn(result, OrderChanged, "setId");
        Assert.Equal(("P-1", w.Docs.Mo1), (ArgText(error, "proposal"), ArgText(error, "order")));
        Assert.Equal((1m, 2m), (ArgNum(error, "version"), ArgNum(error, "current")));
        Assert.Equal(mo, w.Kernel.LastSequence(Company, MoSeries));
        Assert.Equal(4m, Order(w.Kernel, w.Docs.Mo1)!.Quantity);
    }

    [Fact]
    public async Task MRP99_edge_a_released_draft_refuses_the_acceptance_order_not_draft()
    {
        // C1-3, C1-7: MO-1 released after S10 was saved.
        var w = DraftMo();
        var (save, _) = await SaveFromReadC1Async(w.Kernel, "S10", Door);
        Commit(w.Kernel, save, G);
        Run(w.Kernel, Release(w.Docs.Mo1, Dec(7)));

        var result = Refused(w.Kernel, new AcceptProposals(Id(), "S10"), P);

        Assert.Equal("released", ArgText(ErrorOn(result, OrderNotDraft, "setId"), "status"));
    }

    // ==== MRP100 ==========================================================================================================

    public static TheoryData<string> Mrp100Cases() => ["a", "b", "c", "d", "e", "f"];

    [Theory]
    [MemberData(nameof(Mrp100Cases))]
    public async Task MRP100_the_save_refuses_a_change_proposal_that_does_not_match_its_order(string @case)
    {
        // [SCENARIO] MRP100 (a)–(f), each on MRP94's proposals (the read's basis).
        var w = DraftPo();
        var (rows, basis) = await ReadProposalsAsync(w.Kernel, Coil1000);
        var p1 = ToInputC1(Assert.Single(rows));
        Assert.Equal(Mrp94P1(w.Docs.Po2, w.Po2Version), p1);
        var v = w.Po2Version;
        ProposalInput[] proposals = @case switch
        {
            "a" => [p1 with { ChangesOrder = "PO-99" }],
            "b" => [p1 with { ItemNo = Coil2000 }],
            "c" => [p1 with { OrderVersion = v - 1 }],
            "d" => [p1 with { Quantity = 30m }],
            "e" => [p1 with { UnitPrice = 15.00m }],
            "f" => [p1, p1 with { Id = "P-2" }],
            _ => throw new ArgumentOutOfRangeException(nameof(@case)),
        };

        var result = Refused(w.Kernel, Save(proposals, "S9", basis, new ProposalScope([Coil1000], 90)), G);

        switch (@case)
        {
            case "a":
                Assert.Equal("PO-99", ArgText(ErrorOn(result, OrderNotFound, "proposals[0].changesOrder"), "order"));
                break;
            case "b":
                var b = ErrorOn(result, ChangeMismatch, "proposals[0].itemNo");
                Assert.Equal(("itemNo", w.Docs.Po2), (ArgText(b, "member"), ArgText(b, "order")));
                break;
            case "c":
                var c = ErrorOn(result, OrderChanged, "proposals[0].orderVersion");
                Assert.Equal((v - 1, v), (ArgNum(c, "version"), ArgNum(c, "current")));
                Assert.Equal(w.Docs.Po2, ArgText(c, "order"));
                break;
            case "d":
                var d = ErrorOn(result, QuantityInvalid, "proposals[0].quantity");
                Assert.Equal((30m, "greater-than"), (ArgNum(d, "min"), d.Rule));
                break;
            case "e":
                Assert.Equal("unitPrice", ArgText(ErrorOn(result, ChangeMismatch, "proposals[0].unitPrice"), "member"));
                break;
            case "f":
                var f = ErrorOn(result, ChangeDuplicate, "proposals[1].changesOrder");
                Assert.Equal((w.Docs.Po2, 1m, "P-1"), (ArgText(f, "order"), ArgNum(f, "line"), ArgText(f, "first")));
                break;
        }

        // The first problem per proposal: one error for the one bad proposal.
        Assert.Single(result.Errors);
    }

    public static TheoryData<string, string, string> Mrp100MismatchCases() => new()
    {
        { "startDate", "proposals[0].startDate", "startDate" },
        { "dueDate", "proposals[0].dueDate", "dueDate" },
        { "bomAlternative", "proposals[0].bomAlternative", "bomAlternative" },
        { "batches", "proposals[0].batches", "batches" },
        { "quantityBefore", "proposals[0].quantityBefore", "quantityBefore" },
    };

    [Theory]
    [MemberData(nameof(Mrp100MismatchCases))]
    public async Task MRP100_edge_a_production_change_proposal_must_carry_the_orders_dates_alternative_and_quantity_and_no_batches(string @case, string field, string member)
    {
        // The save's checks (C1): "the dates … when given, equal the order's"; "is on bomAlternative when given";
        // "batches and cuts are not given"; "quantityBefore is its quantity at that version". MRP90's P-1 on G-DRAFT-MO.
        var w = DraftMo();
        var p1 = Mrp90P1(w.Docs.Mo1, w.Mo1Version);
        var bad = @case switch
        {
            "startDate" => p1 with { StartDate = Dec(8) },
            "dueDate" => p1 with { DueDate = Dec(11) },
            "bomAlternative" => p1 with { BomAlternative = "2" },
            "batches" => p1 with { Batches = 2m },
            "quantityBefore" => p1 with { QuantityBefore = 5m },
            _ => throw new ArgumentOutOfRangeException(nameof(@case)),
        };

        var result = Refused(w.Kernel, Save([bad], "S9"), G);

        if (@case == "bomAlternative")
        {
            // DOOR has only alternative 1, so "2" is also P3's planning.bom-alternative-unknown; the spec does not say which
            // of the two checks comes first (open question in the test report). Either refuses on the field.
            Assert.Contains(result.Errors, e => e.Field == field && e.Code is ChangeMismatch or "planning.bom-alternative-unknown");
            return;
        }

        var error = ErrorOn(result, ChangeMismatch, field);
        Assert.Equal((member, w.Docs.Mo1), (ArgText(error, "member"), ArgText(error, "order")));
    }

    [Fact]
    public async Task MRP100_edge_MRP90s_change_proposal_saves_and_stores_the_orders_dates()
    {
        // The positive form of the production checks: given exactly, it is stored (with the order's dates, C1-1).
        var w = DraftMo();

        var saved = Assert.Single(EventsOf<ProposalsSaved>(Commit(w.Kernel, Save([Mrp90P1(w.Docs.Mo1, w.Mo1Version)], "S9"), G)));

        var p1 = Assert.Single(saved.Proposals);
        Assert.Equal((w.Docs.Mo1, (decimal?)4m, 8m, (DateOnly?)Dec(9), Dec(10), (decimal?)null), (p1.ChangesOrder, p1.QuantityBefore, p1.Quantity, p1.StartDate, p1.DueDate, p1.Batches));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task MRP100_edge_a_change_proposal_of_another_location_than_the_set_is_change_mismatch()
    {
        // "a production order is at the set's location": the set at STORE names MO-1 (PLANT).
        var w = DraftMo();

        var result = Refused(w.Kernel, Save([Mrp90P1(w.Docs.Mo1, w.Mo1Version)], "S9", location: Store), G);

        Assert.Contains(result.Errors, e => e.Code == ChangeMismatch && e.Field is not null && e.Field.StartsWith("proposals[0].", StringComparison.Ordinal));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task MRP100_edge_the_kind_must_be_the_orders()
    {
        // "it is of the proposal's kind": a purchase change proposal naming MO-1.
        var w = DraftMo();
        var wrong = Purchase("P-1", Door, V1, 8m, Dec(3), Dec(10), 1m, "EUR") with { ChangesOrder = w.Docs.Mo1, ChangesLine = 1, OrderVersion = w.Mo1Version, QuantityBefore = 4m };

        var result = Refused(w.Kernel, Save([wrong], "S9"), G);

        Assert.Contains(result.Errors, e => e.Code is ChangeMismatch or OrderNotFound && e.Field is not null && e.Field.StartsWith("proposals[0].", StringComparison.Ordinal));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task MRP100_edge_an_issued_order_is_refused_at_the_save_order_not_draft()
    {
        // "it is a draft": PO-2 issued before the save (args order, status).
        var w = DraftPo(po2Issued: true);

        var result = Refused(w.Kernel, Save([Mrp94P1(w.Docs.Po2, w.Po2Version)], "S9"), G);

        var error = ErrorOn(result, OrderNotDraft, "proposals[0].changesOrder");
        Assert.Equal((w.Docs.Po2, "issued"), (ArgText(error, "order"), ArgText(error, "status")));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task MRP100_edge_a_missing_line_is_change_mismatch_on_changesLine()
    {
        // "for a purchase the line exists".
        var w = DraftPo();

        var result = Refused(w.Kernel, Save([Mrp94P1(w.Docs.Po2, w.Po2Version) with { ChangesLine = 9 }], "S9"), G);

        Assert.Equal("changesLine", ArgText(ErrorOn(result, ChangeMismatch, "proposals[0].changesLine"), "member"));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task MRP100_edge_errors_are_collected_one_per_proposal()
    {
        // "Errors are collected as the save collects the other proposal errors (all proposals checked, one error per
        // proposal)": P-1 with a wrong version and a wrong price gives only order-changed (the earlier check); P-2, a new
        // proposal due before its start, gives date-invalid.
        var w = DraftPo();
        var bad = Mrp94P1(w.Docs.Po2, w.Po2Version) with { OrderVersion = w.Po2Version + 5, UnitPrice = 15.00m };
        var other = Production("P-2", Door, "1", Dec(12), Dec(11), quantity: 4m);

        var result = Refused(w.Kernel, Save([bad, other], "S9"), G);

        Assert.Equal(
            [$"{DateInvalid} proposals[1].dueDate", $"{OrderChanged} proposals[0].orderVersion"],
            result.Errors.Select(e => $"{e.Code} {e.Field}").Order(StringComparer.Ordinal));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task MRP100_edge_a_cut_may_not_draw_on_a_change_proposal()
    {
        // "A cut's purchaseProposal may not name a change proposal (planning.cut-source-invalid)". G-DRAFT-PO with
        // G-PATTERNS: a BLANK B cut proposal drawing 2 batches (6 m) on MRP94's change proposal P-1 (COIL-1000).
        var w = DraftPo(more: CuttingKit.GPatterns());
        var cut = CutProposal("P-2", "B", Dec(17), Dec(18), PurchaseCut("P-1", 2m));

        var result = Refused(w.Kernel, Save([Mrp94P1(w.Docs.Po2, w.Po2Version), cut], "S9"), G);

        ErrorOn(result, CutSourceInvalid, "proposals[1].cuts[0]");
        await Task.CompletedTask;
    }

    [Fact]
    public async Task MRP100_edge_two_production_proposals_changing_MO_1_are_change_duplicate()
    {
        var w = DraftMo();
        var p1 = Mrp90P1(w.Docs.Mo1, w.Mo1Version);

        var result = Refused(w.Kernel, Save([p1, p1 with { Id = "P-2", Quantity = 9m }], "S9"), G);

        var error = ErrorOn(result, ChangeDuplicate, "proposals[1].changesOrder");
        Assert.Equal((w.Docs.Mo1, "P-1"), (ArgText(error, "order"), ArgText(error, "first")));
        await Task.CompletedTask;
    }

    // ==== MRP105 (the save) ===============================================================================================

    [Fact]
    public async Task MRP105_a_save_naming_a_hand_made_draft_is_refused_order_not_found()
    {
        // [SCENARIO] MRP105: PO-2 created by a person with purchase.create-order; the save of MRP94's P-1 naming it.
        var w = DraftPo(Made.ByHandDraft);

        var result = Refused(w.Kernel, Save([Mrp94P1(w.Docs.Po2, w.Po2Version)], "S9"), G);

        Assert.Equal(w.Docs.Po2, ArgText(ErrorOn(result, OrderNotFound, "proposals[0].changesOrder"), "order"));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task MRP105_edge_replaying_the_log_rebuilds_every_projection_and_MRP94s_read_is_identical()
    {
        // C1-3 is decided from Planning's own projections. Replaying the log into a new kernel folds every stream and every
        // synchronous projection row from scratch; the state is identical and MRP94's read, change proposal included, is the
        // same (rows, proposals with their C1 members, basis). The PostgreSQL form is ChangeProposalPostgresTests.
        var w = DraftPo();
        var before = await ReadAsync(w.Kernel, Coil1000);
        Assert.Contains(WithChanges(before), p => p.Contains($"| {w.Docs.Po2}/1 ", StringComparison.Ordinal));

        ReplayAssert.RebuildsIdenticalState(w.Kernel);
        var replayed = w.Kernel.Replay();
        var after = await ReadAsync(replayed, Coil1000);

        Assert.Equal(before.AllRows, after.AllRows);
        Assert.Equal(WithChanges(before), WithChanges(after));
        Assert.Equal(before.Basis, after.Basis);
    }

    // ==== proposal-set-too-large with change proposals ===================================================================

    /// <summary>A two-line draft of V1 (10 due 18 Dec, 5 due 19 Dec, 16.50 EUR, order date 4 Dec) created by one acceptance; returns its number.</summary>
    private static string TwoLineDraft(InMemoryKernel k)
    {
        Run(k, Save([Purchase("P-1", Coil1000, V1, 10m, Dec(4), Dec(18), 16.50m, "EUR"), Purchase("P-2", Coil1000, V1, 5m, Dec(4), Dec(19), 16.50m, "EUR")], setId: "S0T"));
        var accepted = Run(k, new AcceptProposals(Id(), "S0T"));
        var po = Assert.Single(accepted.Numbers, n => n.Series == "PO").Value;
        Assert.Equal(2, PurchaseOrder(k, po).Lines.Count);
        return po;
    }

    private static ProposalInput[] TooLargeSet(DraftWorld w, string poT, int production)
    {
        var v = PurchaseVersion(w.Kernel, poT);
        ProposalInput Change(string id, int line, decimal before, decimal after, DateOnly due) =>
            Purchase(id, Coil1000, V1, after, Dec(4), due, 16.50m, "EUR") with { ChangesOrder = poT, ChangesLine = line, OrderVersion = v, QuantityBefore = before };
        return
        [
            .. Enumerable.Range(1, production).Select(i => Production($"P-{i}", Door, "1", Dec(12), Dec(14), quantity: 1m)),
            Mrp94P1(w.Docs.Po2, w.Po2Version) with { Id = $"P-{production + 1}" },
            Change($"P-{production + 2}", 1, 10m, 20m, Dec(18)),
            Change($"P-{production + 3}", 2, 5m, 10m, Dec(19)),
        ];
    }

    [Fact]
    public void Proposal_set_too_large_counts_each_changed_purchase_order_once()
    {
        // planning.md C1: "planning.proposal-set-too-large counts production proposals (new and change) + purchase groups +
        // distinct changed purchase orders". 247 production + PO-2's change + two line changes of one order = 247 + 2 = 249:
        // saved, 249 follow-ups. With 248 production: 250 > 249, refused.
        var w = DraftPo();
        var poT = TwoLineDraft(w.Kernel);

        var saved = Assert.Single(EventsOf<ProposalsSaved>(Commit(w.Kernel, Save(TooLargeSet(w, poT, 247), "S9"), G)));
        Assert.Equal(249, saved.FollowUps);

        var result = Refused(w.Kernel, Save(TooLargeSet(w, poT, 248), "S10"), G);
        var error = ErrorOn(result, ProposalSetTooLarge, "proposals");
        Assert.Equal((250m, 249m), (ArgNum(error, "followUps"), ArgNum(error, "max")));
    }

    [Fact]
    public void Proposal_set_too_large_counts_a_production_change_like_a_new_production_proposal()
    {
        // 248 new production proposals + MRP90's production change of MO-1 = 249: saved; + one more new = 250: refused.
        var w = DraftMo();
        ProposalInput[] Set(int production) =>
        [
            .. Enumerable.Range(2, production).Select(i => Production($"P-{i}", Door, "1", Dec(12), Dec(14), quantity: 1m)),
            Mrp90P1(w.Docs.Mo1, w.Mo1Version),
        ];

        Assert.Equal(249, Assert.Single(EventsOf<ProposalsSaved>(Commit(w.Kernel, Save(Set(248), "S9"), G))).FollowUps);
        Assert.Equal(250m, ArgNum(ErrorOn(Refused(w.Kernel, Save(Set(249), "S10"), G), ProposalSetTooLarge, "proposals"), "followUps"));
    }

    // ==== the explosion of a change through a scrap line ==================================================================

    [Fact]
    public async Task A_production_change_explodes_the_rounded_increase_of_a_scrap_line_from_the_orders_BOM_version()
    {
        // C1-6: the planned-component demand of a change is (the line after the change, as Manufacturing computes it) − (the
        // line now), each round6(per × (1 + scrap%) × quantity). DOOR's BOM V3 (from 1 Dec, before MO-1 is created): BLANK
        // 0.333333 with 5 % scrap. MO-1 4: round6(0.333333 × 1.05 × 4) = round6(1.3999986) = 1.399999. Changed to 8:
        // round6(2.7999972) = 2.799997. P-1/1 = 2.799997 − 1.399999 = 1.399998, not round6(0.333333 × 1.05 × 4) = 1.399999.
        var k = BaseKernel();
        var d = BuildOn(
            c => Run(k, c),
            Made.ByAcceptance,
            Made.AsGPlan,
            po2Issued: true,
            p => p.ItemNo == Door ? p with { JoinDraftOrders = true, BatchWindowDays = 5 } : p,
            [Bom(Door, "V3", Dec(1), Line(Blank, 0.333333m, 5m)), Certify(Door, "V3")]);
        Assert.Equal(1.399999m, Order(k, d.Mo1)!.Components.Single().ExpectedQuantity);

        var plan = await ReadAsync(k, Door);

        var p1 = plan.Proposal("P-1");
        Assert.Equal((d.Mo1, 4m, 8m), (Opt(p1, "changesOrder"), NumOpt(p1, "quantityBefore") ?? 0m, Num(p1, "quantity")));
        var row = plan.Row(Blank, "P-1/1");
        Assert.Equal(("planned-component", 1.399998m, "2026-12-09"), (Txt(row, "kind"), Num(row, "quantity"), Txt(row, "date")));

        // Accepting the change gives MO-1's line exactly what the plan expected: 1.399999 + 1.399998 = 2.799997.
        var (save, _) = await SaveFromReadC1Async(k, "S10", Door);
        Commit(k, save, G);
        Accept(k, "S10");
        Assert.Equal(2.799997m, Order(k, d.Mo1)!.Components.Single().ExpectedQuantity);
    }
}
