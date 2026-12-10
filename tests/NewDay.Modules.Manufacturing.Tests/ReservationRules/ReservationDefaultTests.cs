using NewDay.Kernel;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReservationRules.ReservationKit;

namespace NewDay.Modules.Manufacturing.Tests.ReservationRules;

/// <summary>
/// docs/specs/reservation-due-date-numbering-rules.md §1, "Reservations: declarations and the default", in memory: RDN3
/// (the read-set and marker clauses on the MF234/MF237/MF240 givens; the events themselves are pinned by the approved
/// MF234–MF241 tests and by RDN200's golden data), RDN4–RDN8. No binding record unless a test binds for contrast.
/// </summary>
public sealed class ReservationDefaultTests
{
    // ==== RDN3 ================================================================================================================

    [Fact]
    public void RDN3_an_unbound_release_marks_no_rule_and_reads_the_binding_at_version_0()
    {
        // [SCENARIO] RDN3 on MF240's givens: MO-85 then MO-86, each BLANK-B 10 started 2 Dec, released 2 Dec.
        var h = CoilHarness();
        var mo85 = OrderNo(h.Run(CreateOrder(BlankB, 10m, Dec(2))));
        var mo86 = OrderNo(h.Run(CreateOrder(BlankB, 10m, Dec(2))));

        var first = h.RunSimulated(Release(mo85, Dec(2)));
        var second = h.RunSimulated(Release(mo86, Dec(2)));

        var e85 = Assert.Single(Emitted<ProductionMaterialReserved>(first));
        var e86 = Assert.Single(Emitted<ProductionMaterialReserved>(second));
        Assert.Equal((30m, (string?)null, 0m, (string?)null), (e85.Quantity, e85.Lot, e85.Shortage, PendingReservation.RuleOf(e85)));
        Assert.Equal((2m, (string?)null, 28m, (string?)null), (e86.Quantity, e86.Lot, e86.Shortage, PendingReservation.RuleOf(e86)));
        foreach (var result in new[] { first, second })
        {
            Assert.Equal([BindingOf(Company) + "@0"], Reads(result).Where(r => r.StartsWith(RuleBindings.Category + "/", StringComparison.Ordinal) && r.Contains(Slot, StringComparison.Ordinal)));
        }
    }

    [Fact]
    public void RDN3_a_raising_change_reads_the_binding_and_a_lowering_change_does_not()
    {
        // [SCENARIO] RDN3 on MF237's givens: MO-80 (BLANK 14, 21 m COIL-2000) released; 10 is lower (15 m), 16 is higher (24 m).
        var h = CoilHarness();
        var order = OrderNo(h.Run(CreateOrder(Blank, 14m, Dec(2))));
        h.Run(Release(order, Dec(2)));

        var lower = h.RunSimulated(new ChangeProductionOrder(Id(), order, Dec(3), Quantity: 10m));
        var higher = h.RunSimulated(new ChangeProductionOrder(Id(), order, Dec(3), Quantity: 16m));

        Assert.DoesNotContain(lower.Steps.SelectMany(s => s.Reads), r => r.Stream == RuleBindings.RecordOf(Company, Slot));
        Assert.Contains(BindingOf(Company) + "@0", Reads(higher));
        Assert.All(Emitted<ProductionMaterialReserved>(lower).Concat(Emitted<ProductionMaterialReserved>(higher)), e => Assert.Null(PendingReservation.RuleOf(e)));
        Assert.Equal(24m, Assert.Single(Emitted<ProductionMaterialReserved>(higher)).Quantity);
    }

    [Fact]
    public void RDN3_a_reopen_whose_lines_have_nothing_open_asks_nothing_and_gains_no_binding_read()
    {
        // [SCENARIO] RDN3, review m4: "one whose lines all have nothing open asks nothing and gains nothing". MO-80's only
        // line is consumed in full (21 m of K-1), the order closed and reopened. Bound to toy.over-open, which would refuse
        // any line it is asked for, so a reopen that asked the rule could not commit.
        var w = World();
        var order = No(w.H.Run(CreateOrder(Blank, 14m, Dec(2))), MoSeries);
        w.H.Run(Release(order, Dec(2)));
        w.H.Run(Consume(order, Dec(3), Comp(1, 21m, lot: "K-1")));
        w.H.Run(CloseOrder(order, Dec(4)));
        Bind(w, ReservationToys.OverOpen);

        var reopened = Commit(w, ReopenOrder(order, Dec(5)));

        Assert.False(ReadsBinding(reopened, Company), string.Join(", ", Reads(reopened)));
        Assert.Equal(0, w.Spy.AllCalls);
    }

    // ==== RDN4 ================================================================================================================

    [Fact]
    public void RDN4_released_first_takes_the_stock_and_the_second_gets_the_rest_and_a_shortage()
    {
        // [SCENARIO] RDN4 (as MF240)
        var w = World(toys: false);

        var r91 = Commit(w, ReleaseOf(w.Mo91));
        var r92 = Commit(w, ReleaseOf(w.Mo92));

        var e91 = ReservedEvent(r91, w.Mo91);
        var e92 = ReservedEvent(r92, w.Mo92);
        Assert.Equal((30m, (string?)null, 0m), (e91.Quantity, e91.Lot, e91.Shortage));
        Assert.Equal((2m, 28m), (e92.Quantity, e92.Shortage));
        Assert.Equal((30m, 2m), (Reserved(w, w.Mo91), Reserved(w, w.Mo92)));
        foreach (var result in new[] { r91, r92 })
        {
            Assert.Single(Reads(result), r => r == BindingOf(Company) + "@0");
            Assert.Single(result.Steps.SelectMany(s => s.Reads), r => r.Stream == RuleBindings.RecordOf(Company, Slot));
        }
    }

    // ==== RDN5 ================================================================================================================

    [Fact]
    public void RDN5_a_planned_lot_is_reserved_first_and_the_rest_from_any_lot()
    {
        // [SCENARIO] RDN5
        var w = World(toys: false);

        var result = Commit(w, ReleaseOf(w.Mo93));

        Assert.Equal(["* 28", "K-4 2"], LotsOf(w, w.Mo93));
        var e = ReservedEvent(result, w.Mo93);
        Assert.Equal((30m, (string?)null, 0m, (string?)null), (e.Quantity, e.Lot, e.Shortage, PendingReservation.RuleOf(e)));
    }

    // ==== RDN6 ================================================================================================================

    [Fact]
    public void RDN6_a_raising_change_reserves_what_is_free_up_to_the_new_open_quantity()
    {
        // [SCENARIO] RDN6: MO-91 holds 30 of COIL-1000/PLANT's 32; 11 batches is 33 m.
        var w = World(toys: false);
        Commit(w, ReleaseOf(w.Mo91));

        var result = Commit(w, ChangeTo(w.Mo91, 11m));

        Assert.Equal(32m, Reserved(w, w.Mo91));
        var e = ReservedEvent(result, w.Mo91);
        Assert.Equal((32m, 1m, (string?)null), (e.Quantity, e.Shortage, PendingReservation.RuleOf(e)));
        Assert.Contains(BindingOf(Company) + "@0", Reads(result));
    }

    [Fact]
    public void RDN6_the_change_asks_the_rule_with_trigger_change_held_any_30_and_free_32_and_the_built_in_answer_any_32()
    {
        // [SCENARIO] RDN6, the request: bound to toy.priority with no toy-priority record, which answers `previous` (the
        // built-in answer) and so shows the request and the built-in answer the rule chain started from.
        var w = World();
        Commit(w, ReleaseOf(w.Mo91));
        Bind(w, ReservationToys.Priority);

        Commit(w, ChangeTo(w.Mo91, 11m));

        var ask = Assert.Single(w.Spy.Asks);
        var r = ask.Request;
        Assert.Equal(ReserveMaterialTrigger.Change, r.Trigger);
        Assert.Equal((w.Mo91, BlankB, Dec(8), (DateOnly?)Dec(9), ChangeDate), (r.OrderNo, r.OrderItemNo, r.StartDate, r.DueDate, r.PostingDate));
        Assert.Equal((1, Coil1000, Plant), (r.ComponentLineNo, r.ItemNo, r.LocationCode));
        Assert.Equal((33m, 0m, 33m, 32m), (r.ExpectedQuantity, r.ConsumedQuantity, r.Open, r.Free));
        Assert.Equal(["* 30"], LotTexts(r.Held));
        Assert.Equal(Company, r.Company);
        // The built-in change: more = min(33 − 30, max(0, 32 − 30)) = 2, added to Held: any 32 (RDN201: it passes the check,
        // so one null lot, not two).
        Assert.Equal(["* 32"], LotTexts(ask.Previous.Lots));
        Assert.Single(ask.Previous.Lots);
    }

    // ==== RDN7 ================================================================================================================

    [Fact]
    public void RDN7_a_lowering_change_does_not_ask_the_rule_and_reads_no_binding()
    {
        // [SCENARIO] RDN7 (as MF237): RDN4, then MO-91 to 9 batches (27 m).
        var w = World(toys: false);
        Commit(w, ReleaseOf(w.Mo91));
        Commit(w, ReleaseOf(w.Mo92));

        var result = Commit(w, ChangeTo(w.Mo91, 9m));

        Assert.Equal(27m, Reserved(w, w.Mo91));
        Assert.False(ReadsBinding(result, Company), string.Join(", ", Reads(result)));
    }

    [Fact]
    public void RDN7_a_lowering_change_commits_even_when_the_bound_provider_would_refuse_every_answer()
    {
        // [SCENARIO] RDN7, contrast: bound to toy.over-open, a lowering change is draw-down (ADR 0041 item 10), not the rule.
        var w = World();
        Commit(w, ReleaseOf(w.Mo91));
        Commit(w, ReleaseOf(w.Mo92));
        Bind(w, ReservationToys.OverOpen);

        Commit(w, ChangeTo(w.Mo91, 9m));

        Assert.Equal(27m, Reserved(w, w.Mo91));
        Assert.Equal(0, w.Spy.AllCalls);
    }

    // ==== RDN8 ================================================================================================================

    [Fact]
    public void RDN8_close_reserve_and_release_reservation_never_ask_the_rule()
    {
        // [SCENARIO] RDN8: RDN4, then the close of MO-91, an explicit 2 of K-4 on MO-92 and its release. Bound to
        // toy.throws, so any of them that asked the rule would be refused.
        var w = World();
        Commit(w, ReleaseOf(w.Mo91));
        Commit(w, ReleaseOf(w.Mo92));
        Bind(w, ReservationToys.Throws);

        var close = Commit(w, CloseOrder(w.Mo91, CloseDate));
        var reserve = Commit(w, ReserveOf(w.Mo92, 2m, "K-4"));
        Assert.Equal(["K-4 2"], LotsOf(w, w.Mo92));
        var release = Commit(w, new ReleaseProductionReservation(Id(), w.Mo92, 1));

        Assert.Equal(0m, Reserved(w, w.Mo91));
        Assert.Equal(0m, Reserved(w, w.Mo92));
        Assert.Equal(0, w.Spy.AllCalls);
        foreach (var result in new[] { close, reserve, release })
        {
            Assert.False(ReadsBinding(result, Company), string.Join(", ", Reads(result)));
        }
    }
}
