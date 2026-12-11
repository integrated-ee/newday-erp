using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReservationRules.ReservationKit;
using Web = NewDay.Modules.Manufacturing.Tests.ProductionWeb.ProductionWebKit;

namespace NewDay.Modules.Manufacturing.Tests.ReservationRules;

/// <summary>
/// docs/specs/reservation-due-date-numbering-rules.md, the #626 amendment (Model §4 "Record views", "The data (#626)"):
/// <c>ProductionReservationLine.Rule</c> in the order's state is set by the fold from each <c>production.material-reserved</c>,
/// and each component line of the <c>production-order</c> record carries it as <c>reservedByRule</c> (RDN16b). Read by wire
/// name, as <c>GET /records/production-order/{no}</c> answers. Every command is simulated before it is executed (the kit).
/// </summary>
public sealed class ReservationMarkerReadTests
{
    private const string Entity = "production-order";

    /// <summary>"Today" of the reads: after every command of the scenario.</summary>
    private static DateOnly Today => Dec(10);

    /// <summary>Component line 1 of the order's record (wire JSON).</summary>
    private static async Task<JsonObject> Line1Async(ResWorld w, string orderNo, CompanyId? company = null)
    {
        var record = await Web.RecordAsync(w.Kernel, Entity, orderNo, Today, company);
        return Assert.Single(Web.Arr(record, "components"), c => Web.Num(c, "lineNo") == 1m);
    }

    /// <summary>Line 1's <c>reservedByRule</c>; the member must be on the wire (null when not set).</summary>
    private static async Task<string?> MarkerAsync(ResWorld w, string orderNo, CompanyId? company = null) =>
        Web.Opt(await Line1Async(w, orderNo, company), "reservedByRule");

    /// <summary>The <c>Rule</c> of line 1's reservation line in the order's state, or null when it has none.</summary>
    private static string? StateRule(InMemoryKernel kernel, string orderNo, CompanyId? company = null) =>
        kernel.State<ProductionOrderState>(ProductionStreams.Order(company ?? Company, orderNo))!.Reservations
            .LastOrDefault(l => l.ComponentLineNo == 1)?.Rule;

    private static async Task AssertMarkerAsync(ResWorld w, string orderNo, string? expected, string step, CompanyId? company = null)
    {
        Assert.True(expected == await MarkerAsync(w, orderNo, company), $"{step}: {orderNo} line 1 reservedByRule must be {expected ?? "null"}, got {await MarkerAsync(w, orderNo, company) ?? "null"}.");
        Assert.True(expected == StateRule(w.Kernel, orderNo, company), $"{step}: {orderNo} line 1's reservation line Rule must be {expected ?? "null"}, got {StateRule(w.Kernel, orderNo, company) ?? "null"}.");
    }

    // ==== RDN16b ==============================================================================================================

    [Fact]
    public async Task RDN16b_the_marker_follows_the_lines_last_reservation_event_through_reserve_change_release_close_and_reopen()
    {
        // [SCENARIO] RDN16b, company A (bound to toy.priority, toy-priority/{A}:MO-91 = Hold), steps (1)–(5).
        var w = Rdn10();

        // (1) RDN10: MO-91 held back (reserved 0) and MO-92 (reserved 30), both by toy.priority.
        Commit(w, ReleaseOf(w.Mo91));
        Commit(w, ReleaseOf(w.Mo92));
        await AssertMarkerAsync(w, w.Mo91, ReservationToys.Priority, "(1)");
        await AssertMarkerAsync(w, w.Mo92, ReservationToys.Priority, "(1)");
        Assert.Equal((0m, 30m), (Web.Num(await Line1Async(w, w.Mo91), "reserved"), Web.Num(await Line1Async(w, w.Mo91), "shortage")));
        Assert.Equal((30m, 0m), (Web.Num(await Line1Async(w, w.Mo92), "reserved"), Web.Num(await Line1Async(w, w.Mo92), "shortage")));
        // MO-93 is still a draft: no reservation, no marker.
        await AssertMarkerAsync(w, w.Mo93, null, "(1) MO-93 draft");

        // (2) production.reserve MO-92 line 1 2 of K-4: explicit values, rule null. MO-91 keeps its marker.
        Commit(w, ReserveOf(w.Mo92, 2m, "K-4"));
        await AssertMarkerAsync(w, w.Mo92, null, "(2)");
        await AssertMarkerAsync(w, w.Mo91, ReservationToys.Priority, "(2) MO-91");

        // (3) MO-91 production.change-order to 9 batches. The marker is the rule of the line's last production.material-reserved
        // (spec RDN16b step 3: MO-91 holds 0, so the change raises and asks toy.priority, as RDN13).
        Commit(w, ChangeTo(w.Mo91, 9m));
        Assert.Equal(ReservationToys.Priority, PendingReservation.RuleOf(LastReserved(w, w.Mo91)));
        await AssertMarkerAsync(w, w.Mo91, ReservationToys.Priority, "(3)");

        // (4) production.release-reservation MO-92 line 1: the line has no reservation, so no marker.
        Commit(w, new ReleaseProductionReservation(Id(), w.Mo92, 1));
        await AssertMarkerAsync(w, w.Mo92, null, "(4)");

        // (5) close MO-91: null; reopen it: the reopen asks toy.priority again.
        Commit(w, CloseOrder(w.Mo91, CloseDate));
        await AssertMarkerAsync(w, w.Mo91, null, "(5) after close");
        var reopened = Commit(w, ReopenOrder(w.Mo91, CloseDate));
        Assert.Equal(ReservationToys.Priority, PendingReservation.RuleOf(ReservedEvent(reopened, w.Mo91)));
        await AssertMarkerAsync(w, w.Mo91, ReservationToys.Priority, "(5) after reopen");
    }

    [Fact]
    public async Task RDN16b_in_company_B_without_a_binding_RDN4_leaves_both_markers_null()
    {
        // [SCENARIO] RDN16b, B: RDN4 (unbound) gives MO-91 reserved 30 and MO-92 reserved 2, both with reservedByRule null,
        // while A's orders of the same numbers carry toy.priority.
        var w = Rdn10(withB: true);
        Commit(w, ReleaseOf(w.Mo91));
        Commit(w, ReleaseOf(w.Mo92));

        Commit(w, ReleaseOf(w.Mo91), InB);
        Commit(w, ReleaseOf(w.Mo92), InB);

        Assert.Equal(30m, Web.Num(await Line1Async(w, w.Mo91, CompanyB), "reserved"));
        Assert.Equal(2m, Web.Num(await Line1Async(w, w.Mo92, CompanyB), "reserved"));
        await AssertMarkerAsync(w, w.Mo91, null, "B", CompanyB);
        await AssertMarkerAsync(w, w.Mo92, null, "B", CompanyB);
        await AssertMarkerAsync(w, w.Mo91, ReservationToys.Priority, "A");
        await AssertMarkerAsync(w, w.Mo92, ReservationToys.Priority, "A");
    }

    [Fact]
    public async Task RDN16b_a_lowering_change_draws_down_with_rule_null_and_clears_the_marker()
    {
        // [SCENARIO] RDN16b step (3)'s case as Model §4 states it: "a lowering production.change-order (draw-down emits rule null)
        // clear[s] it". MO-92 holds 30 by toy.priority; 9 batches (27 m) is below what it holds, so the rule is not asked.
        var w = Rdn10();
        Commit(w, ReleaseOf(w.Mo91));
        Commit(w, ReleaseOf(w.Mo92));
        await AssertMarkerAsync(w, w.Mo92, ReservationToys.Priority, "before");

        var changed = Commit(w, ChangeTo(w.Mo92, 9m));

        var drawDown = ReservedEvent(changed, w.Mo92);
        Assert.Equal((27m, (string?)null), (drawDown.Quantity, PendingReservation.RuleOf(drawDown)));
        await AssertMarkerAsync(w, w.Mo92, null, "after the draw-down");
        Assert.Equal(27m, Web.Num(await Line1Async(w, w.Mo92), "reserved"));
    }

    [Fact]
    public async Task RDN16b_a_change_that_leaves_the_line_as_it_is_keeps_the_marker()
    {
        // [SCENARIO] Model §4 "The data (#626)": "a change that leaves the line as it is keeps it". MO-92 holds its whole open
        // quantity (30) by toy.priority; a change of the due date alone emits no production.material-reserved.
        var w = Rdn10();
        Commit(w, ReleaseOf(w.Mo91));
        Commit(w, ReleaseOf(w.Mo92));

        var changed = Commit(w, new ChangeProductionOrder(Id(), w.Mo92, ChangeDate, DueDate: Dec(12)));

        Assert.DoesNotContain(Emitted<ProductionMaterialReserved>(changed), e => e.OrderNo == w.Mo92);
        await AssertMarkerAsync(w, w.Mo92, ReservationToys.Priority, "after the change");
    }

    [Fact]
    public async Task RDN16b_reserve_none_marks_the_release_and_the_outside_allocators_reserve_clears_it()
    {
        // [SCENARIO] RDN16b with RDN12's binding: the release's line carries manufacturing.reserve-none; production.reserve
        // (the outside allocator's path) sets explicit values, so the marker is cleared.
        var w = World();
        Bind(w, PendingReservation.ReserveNone);

        Commit(w, ReleaseOf(w.Mo91));
        await AssertMarkerAsync(w, w.Mo91, PendingReservation.ReserveNone, "release");

        Commit(w, ReserveOf(w.Mo91, 30m));
        await AssertMarkerAsync(w, w.Mo91, null, "reserve");
    }

    [Fact]
    public async Task RDN16b_unbound_releases_leave_every_marker_null_on_the_record()
    {
        // [SCENARIO] RDN16b B / RDN3: without a binding every production.material-reserved has rule null, so does the record.
        var w = World(toys: false);

        Commit(w, ReleaseOf(w.Mo91));
        Commit(w, ReleaseOf(w.Mo92));
        Commit(w, ReleaseOf(w.Mo93));

        foreach (var order in new[] { w.Mo91, w.Mo92, w.Mo93 })
        {
            await AssertMarkerAsync(w, order, null, "unbound");
        }
    }

    [Fact]
    public async Task RDN15_a_binding_change_never_changes_the_marker_of_a_stored_reservation()
    {
        // [SCENARIO] RDN15 on the record: after P binds built-in, MO-91 still shows toy.priority (a binding change never re-reserves).
        var w = Rdn10();
        Commit(w, ReleaseOf(w.Mo91));

        Bind(w, RuleBindings.BuiltIn);

        await AssertMarkerAsync(w, w.Mo91, ReservationToys.Priority, "after binding built-in");
    }

    // ==== Replay ==============================================================================================================

    [Fact]
    public async Task Replaying_the_log_rebuilds_the_same_markers_on_the_state_and_the_record()
    {
        // [INVARIANT] Replaying events rebuilds identical state (CLAUDE.md), here the reservation lines' Rule and the record's
        // reservedByRule after RDN16b's steps (1)–(4).
        var w = Rdn10();
        Commit(w, ReleaseOf(w.Mo91));
        Commit(w, ReleaseOf(w.Mo92));
        Commit(w, ReserveOf(w.Mo92, 2m, "K-4"));
        Commit(w, ReleaseOf(w.Mo93));

        var replayed = w with { H = new ManufacturingHarness(w.Kernel.Replay(), w.Company) };

        foreach (var order in new[] { w.Mo91, w.Mo92, w.Mo93 })
        {
            Assert.Equal(Json(w.Kernel.State<ProductionOrderState>(ProductionStreams.Order(Company, order))!.Reservations), Json(replayed.Kernel.State<ProductionOrderState>(ProductionStreams.Order(Company, order))!.Reservations));
            Assert.Equal((await Line1Async(w, order)).ToJsonString(), (await Line1Async(replayed, order)).ToJsonString());
        }

        Assert.Equal((ReservationToys.Priority, (string?)null), (await MarkerAsync(replayed, w.Mo91), await MarkerAsync(replayed, w.Mo92)));
    }
}
