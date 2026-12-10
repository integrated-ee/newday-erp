using NewDay.Kernel;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReservationRules.ReservationKit;

namespace NewDay.Modules.Manufacturing.Tests.ReservationRules;

/// <summary>
/// docs/specs/reservation-due-date-numbering-rules.md §2, "Reservations: a bound provider", in memory: RDN10–RDN15 and
/// RDN17 on G-RES and G-TOY-RES. RDN16 (the web marker) is a web test.
/// </summary>
public sealed class ReservationBoundTests
{
    // ==== RDN10 ===============================================================================================================

    [Fact]
    public void RDN10_toy_priority_holds_MO_91_back_and_MO_92_released_later_takes_the_stock()
    {
        // [SCENARIO] RDN10
        var w = Rdn10();

        var r91 = Commit(w, ReleaseOf(w.Mo91));
        var r92 = Commit(w, ReleaseOf(w.Mo92));

        var e91 = ReservedEvent(r91, w.Mo91);
        Assert.Equal((0m, 30m, (string?)ReservationToys.Priority), (e91.Quantity, e91.Shortage, PendingReservation.RuleOf(e91)));
        Assert.Equal(0m, Reserved(w, w.Mo91));
        Assert.Contains(BindingOf(Company) + "@1", Reads(r91));
        Assert.Contains(ReservationToys.PriorityOf(Company, w.Mo91) + "@1", Reads(r91));

        var e92 = ReservedEvent(r92, w.Mo92);
        Assert.Equal((30m, 0m, (string?)ReservationToys.Priority), (e92.Quantity, e92.Shortage, PendingReservation.RuleOf(e92)));
        Assert.Equal(30m, Reserved(w, w.Mo92));
        Assert.Contains(ReservationToys.PriorityOf(Company, w.Mo92) + "@0", Reads(r92));
        Assert.Equal(32m, Stock(w.Kernel, Coil1000, Plant)!.Quantity);
        Assert.Equal(30m, Stock(w.Kernel, Coil1000, Plant)!.Reserved);
    }

    [Fact]
    public void RDN10_the_provider_is_asked_once_per_line_with_the_release_request_and_the_built_in_answer_as_previous()
    {
        // [SCENARIO] RDN10, the request of MO-91's release: trigger release, nothing held, free 32, lots K-2 30 and K-4 2.
        var w = Rdn10();

        Commit(w, ReleaseOf(w.Mo91));

        var ask = Assert.Single(w.Spy.Asks);
        Assert.Equal(ReservationToys.Priority, ask.Provider);
        var r = ask.Request;
        Assert.Equal((ReserveMaterialTrigger.Release, w.Mo91, BlankB, Dec(8), (DateOnly?)Dec(9), ReleaseDate), (r.Trigger, r.OrderNo, r.OrderItemNo, r.StartDate, r.DueDate, r.PostingDate));
        Assert.Equal((1, Coil1000, Plant, 30m, 0m, 30m, 32m), (r.ComponentLineNo, r.ItemNo, r.LocationCode, r.ExpectedQuantity, r.ConsumedQuantity, r.Open, r.Free));
        Assert.Empty(r.Held);
        Assert.Empty(r.PlannedLots);
        Assert.Equal([("K-2", 30m, 30m), ("K-4", 2m, 2m)], r.Lots.Select(l => (l.Lot, l.OnHand, l.Free)).ToArray());
        Assert.Equal(["* 30"], LotTexts(ask.Previous.Lots));
        Assert.Empty(ask.Result!.Lots);
    }

    [Fact]
    public void RDN10_the_planned_lots_of_the_line_are_in_the_request_in_order()
    {
        // [SCENARIO] RDN10's request on MO-93 (Model §1: PlannedLots, the order's planned lots of this line, in order).
        var w = Rdn10();

        Commit(w, ReleaseOf(w.Mo93));

        var ask = Assert.Single(w.Spy.Asks);
        Assert.Equal([new ReserveMaterialPlannedLot("K-4", 2m)], ask.Request.PlannedLots);
        Assert.Equal(["* 28", "K-4 2"], LotTexts(ask.Previous.Lots));
    }

    // ==== RDN11 ===============================================================================================================

    [Fact]
    public void RDN11_toy_lots_desc_takes_K_4_first_and_MO_92_gets_the_rest_of_K_2()
    {
        // [SCENARIO] RDN11
        var w = World();
        Bind(w, ReservationToys.LotsDesc);

        var r91 = Commit(w, ReleaseOf(w.Mo91));
        var r92 = Commit(w, ReleaseOf(w.Mo92));

        Assert.Equal(["K-2 28", "K-4 2"], LotsOf(w, w.Mo91));
        var e91 = ReservedEvent(r91, w.Mo91);
        Assert.Equal((30m, (string?)null, 0m, (string?)ReservationToys.LotsDesc), (e91.Quantity, e91.Lot, e91.Shortage, PendingReservation.RuleOf(e91)));
        Assert.Equal(["K-2 2"], LotsOf(w, w.Mo92));
        var e92 = ReservedEvent(r92, w.Mo92);
        Assert.Equal((2m, (string?)"K-2", 28m, (string?)ReservationToys.LotsDesc), (e92.Quantity, e92.Lot, e92.Shortage, PendingReservation.RuleOf(e92)));
    }

    // ==== RDN12 ===============================================================================================================

    [Fact]
    public void RDN12_reserve_none_leaves_the_full_shortage_and_production_reserve_is_the_outside_allocators_path()
    {
        // [SCENARIO] RDN12, on the shipped modules only (no toy module).
        var w = World(toys: false);
        Bind(w, PendingReservation.ReserveNone);

        var release = Commit(w, ReleaseOf(w.Mo91));

        var e = ReservedEvent(release, w.Mo91);
        Assert.Equal((0m, 30m, (string?)PendingReservation.ReserveNone), (e.Quantity, e.Shortage, PendingReservation.RuleOf(e)));
        Assert.Equal(0m, Reserved(w, w.Mo91));

        var reserve = Commit(w, ReserveOf(w.Mo91, 30m));

        Assert.Equal(30m, Reserved(w, w.Mo91));
        var r = ReservedEvent(reserve, w.Mo91);
        Assert.Equal((30m, (string?)null), (r.Quantity, PendingReservation.RuleOf(r)));
        Assert.False(ReadsBinding(reserve, Company));
    }

    // ==== RDN13 ===============================================================================================================

    [Fact]
    public void RDN13_a_raising_change_asks_toy_priority_which_holds_0_and_the_shortage_moves_to_33()
    {
        // [SCENARIO] RDN13
        var w = Rdn10();
        Commit(w, ReleaseOf(w.Mo91));

        var result = Commit(w, ChangeTo(w.Mo91, 11m));

        var ask = Assert.Single(w.Spy.Asks);
        Assert.Equal((ReserveMaterialTrigger.Change, 33m), (ask.Request.Trigger, ask.Request.Open));
        Assert.Empty(ask.Request.Held);
        var e = ReservedEvent(result, w.Mo91);
        Assert.Equal((0m, 33m, (string?)ReservationToys.Priority), (e.Quantity, e.Shortage, PendingReservation.RuleOf(e)));
        Assert.Equal(0m, Reserved(w, w.Mo91));
    }

    // ==== RDN14 ===============================================================================================================

    [Fact]
    public void RDN14_company_Bs_release_is_unbound_and_never_asks_company_As_provider()
    {
        // [SCENARIO] RDN14: A bound as RDN10; B unbound with the same records (toy-priority/{B}:MO-91 = Hold).
        var w = Rdn10(withB: true);

        var result = Commit(w, ReleaseOf(w.Mo91), InB);

        Assert.Equal(30m, Reserved(w, w.Mo91, CompanyB));
        Assert.Equal(0, w.Spy.AllCalls);
        Assert.Null(PendingReservation.RuleOf(ReservedEvent(result, w.Mo91)));
        Assert.Contains(BindingOf(CompanyB) + "@0", Reads(result));
        Assert.False(ReadsBinding(result, Company));
        Assert.Equal(0m, Reserved(w, w.Mo91, Company));
    }

    // ==== RDN15 ===============================================================================================================

    [Fact]
    public void RDN15_a_binding_change_never_re_reserves()
    {
        // [SCENARIO] RDN15
        var w = Rdn10();
        Commit(w, ReleaseOf(w.Mo91));
        Commit(w, ReleaseOf(w.Mo92));
        var before = Json(new { a = ReservationOf(w, w.Mo91), b = ReservationOf(w, w.Mo92), s = Stock(w.Kernel, Coil1000, Plant) });

        var bound = Bind(w, RuleBindings.BuiltIn);

        Assert.Empty(Emitted<ProductionMaterialReserved>(bound));
        Assert.Equal(before, Json(new { a = ReservationOf(w, w.Mo91), b = ReservationOf(w, w.Mo92), s = Stock(w.Kernel, Coil1000, Plant) }));
        Assert.Equal(ReservationToys.Priority, PendingReservation.RuleOf(LastReserved(w, w.Mo91)));
        Assert.Equal(ReservationToys.Priority, PendingReservation.RuleOf(LastReserved(w, w.Mo92)));
    }

    // ==== RDN17 ===============================================================================================================

    [Fact]
    public void RDN17_reserve_none_on_a_raising_change_keeps_what_the_outside_allocator_set()
    {
        // [SCENARIO] RDN17, review M1.
        var w = World(toys: false);
        Bind(w, PendingReservation.ReserveNone);
        Commit(w, ReleaseOf(w.Mo91));
        Commit(w, ReserveOf(w.Mo91, 20m));

        var result = Commit(w, ChangeTo(w.Mo91, 11m));

        Assert.Equal(20m, Reserved(w, w.Mo91));
        var e = ReservedEvent(result, w.Mo91);
        Assert.Equal((20m, 13m, (string?)PendingReservation.ReserveNone), (e.Quantity, e.Shortage, PendingReservation.RuleOf(e)));
        Assert.Contains(BindingOf(Company) + "@1", Reads(result));
    }

    [Fact]
    public void RDN17_reserve_none_on_a_raising_change_of_an_unreserved_line_moves_only_the_shortage()
    {
        // [SCENARIO] RDN17's shape with nothing held: reserve-none answers Held = [], so the line holds 0 and the shortage
        // is the new open quantity (the event is emitted because the shortage changed, as RDN13).
        var w = World(toys: false);
        Bind(w, PendingReservation.ReserveNone);
        Commit(w, ReleaseOf(w.Mo91));

        var result = Commit(w, ChangeTo(w.Mo91, 11m));

        var e = ReservedEvent(result, w.Mo91);
        Assert.Equal((0m, 33m), (e.Quantity, e.Shortage));
        Assert.Equal(32m, Stock(w.Kernel, Coil1000, Plant)!.Quantity - Stock(w.Kernel, Coil1000, Plant)!.Reserved);
    }
}
