using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReservationRules.ReservationKit;

namespace NewDay.Modules.Manufacturing.Tests.ReservationRules;

/// <summary>
/// docs/specs/reservation-due-date-numbering-rules.md Model §1 on the slot itself, no kernel: the built-in rule
/// (<c>slot.Initial</c>, today's <c>ReserveAll</c> line body and the raise branch of <c>Resize</c>) and the five checks
/// (<c>slot.Check</c>), including the null and malformed answers of review m2. Requests are built by hand.
/// </summary>
public sealed class ReservationRuleUnitTests
{
    private static ReserveMaterialRequest Request(
        ReserveMaterialTrigger trigger = ReserveMaterialTrigger.Release,
        decimal open = 30m,
        decimal free = 32m,
        LotReservation[]? held = null,
        ReserveMaterialPlannedLot[]? planned = null,
        ReserveMaterialLot[]? lots = null) =>
        new(
            Company, trigger, "MO-91", "BLANK-B", Dec(8), Dec(9), Dec(2), 1, "COIL-1000", "PLANT", open, 0m, open,
            held ?? [], planned ?? [], free, lots ?? [new("K-2", 30m, 30m), new("K-4", 2m, 2m)]);

    private static ReserveMaterialResult Answer(params LotReservation[] lots) => new(lots);

    private static LotReservation L(string? lot, decimal quantity) => new(lot, quantity);

    private static string[] Built(ReserveMaterialRequest request) => LotTexts(PendingReservation.Slot.Initial(request).Lots);

    private static string? Problem(ReserveMaterialRequest request, ReserveMaterialResult? result) => PendingReservation.Slot.Check(request, result!);

    // ---- the built-in rule ------------------------------------------------------------------------------------------------

    [Fact]
    public void Built_in_release_reserves_min_of_open_and_free_from_any_lot()
    {
        Assert.Equal(["* 30"], Built(Request()));
        Assert.Equal(["* 2"], Built(Request(free: 2m)));
        Assert.Empty(Built(Request(free: 0m)));
    }

    [Fact]
    public void Built_in_release_takes_planned_lots_first_then_any_lot()
    {
        // RDN5's request.
        Assert.Equal(["* 28", "K-4 2"], Built(Request(planned: [new("K-4", 2m)])));
    }

    [Fact]
    public void Built_in_release_caps_a_planned_lot_at_its_free_and_counts_earlier_entries_of_the_same_lot()
    {
        // K-4 planned twice (2 then 1): the second entry finds nothing left of K-4's free 2.
        Assert.Equal(["* 28", "K-4 2"], Built(Request(planned: [new("K-4", 2m), new("K-4", 1m)])));
        // K-4 planned 5 with 2 free: 2 of K-4, the rest of any lot.
        Assert.Equal(["* 28", "K-4 2"], Built(Request(planned: [new("K-4", 5m)])));
        // Planned lots beyond min(open, free) stop at the total.
        Assert.Equal(["K-2 10"], Built(Request(open: 10m, planned: [new("K-2", 20m), new("K-4", 2m)])));
    }

    [Fact]
    public void Built_in_reopen_is_the_release_body()
    {
        Assert.Equal(Built(Request(planned: [new("K-4", 2m)])), Built(Request(ReserveMaterialTrigger.Reopen, planned: [new("K-4", 2m)])));
    }

    [Fact]
    public void Built_in_change_adds_min_of_what_is_open_and_what_is_free_beyond_held_to_held()
    {
        // RDN6: held any 30, open 33, free 32 → more = min(3, 2) = 2 → any 32 (one null entry).
        var answer = PendingReservation.Slot.Initial(Request(ReserveMaterialTrigger.Change, open: 33m, free: 32m, held: [L(null, 30m)])).Lots;
        Assert.Equal(["* 32"], LotTexts(answer));
        Assert.Single(answer);
        // Held of a lot keeps the lot and adds any lot.
        Assert.Equal(["* 1", "K-2 20"], Built(Request(ReserveMaterialTrigger.Change, open: 21m, free: 32m, held: [L("K-2", 20m)])));
        // Nothing free beyond held: Held unchanged.
        Assert.Equal(["* 20"], Built(Request(ReserveMaterialTrigger.Change, open: 33m, free: 20m, held: [L(null, 20m)])));
    }

    // ---- the checks -------------------------------------------------------------------------------------------------------

    [Fact]
    public void Check_passes_a_valid_answer_and_an_empty_one_on_release_and_reopen()
    {
        Assert.Null(Problem(Request(), Answer(L("K-4", 2m), L(null, 28m))));
        Assert.Null(Problem(Request(), Answer()));
        Assert.Null(Problem(Request(ReserveMaterialTrigger.Reopen), Answer()));
        Assert.Null(Problem(Request(), Answer(L("K-2", 1.000000m))));
    }

    [Theory]
    [InlineData("K-2", 1, "K-2", 1)]
    [InlineData(null, 1, null, 2)]
    public void Check_1_a_lot_twice(string? first, int a, string? second, int b) =>
        Assert.Equal(CheckText[1], Problem(Request(), Answer(L(first, a), L(second, b))));

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1.0000001")]
    public void Check_1_a_quantity_not_above_0_or_with_more_than_6_decimals(string quantity) =>
        Assert.Equal(CheckText[1], Problem(Request(), Answer(L(null, decimal.Parse(quantity, System.Globalization.CultureInfo.InvariantCulture)))));

    [Fact]
    public void Check_1_null_answers_never_throw()
    {
        // Review m2: a null list and a null entry. (A null result never reaches the check: the kernel refuses it as
        // kernel.rule-provider-failed, RBE16; see RDN21.)
        Assert.Equal(CheckText[1], Problem(Request(), new ReserveMaterialResult(null!)));
        Assert.Equal(CheckText[1], Problem(Request(), new ReserveMaterialResult([null!])));
    }

    [Fact]
    public void Check_2_a_lot_not_on_hand() =>
        Assert.Equal(CheckText[2], Problem(Request(), Answer(L("K-9", 1m))));

    [Fact]
    public void Check_3_a_lot_above_its_free() =>
        Assert.Equal(CheckText[3], Problem(Request(), Answer(L("K-4", 3m))));

    [Fact]
    public void Check_4_a_sum_above_min_of_open_and_free()
    {
        Assert.Equal(CheckText[4], Problem(Request(), Answer(L(null, 31m))));
        Assert.Equal(CheckText[4], Problem(Request(open: 30m, free: 20m), Answer(L(null, 21m))));
        Assert.Equal(CheckText[4], Problem(Request(), Answer(L("K-2", 29m), L("K-4", 2m))));
        Assert.Null(Problem(Request(open: 30m, free: 20m), Answer(L(null, 20m))));
    }

    [Fact]
    public void Check_5_a_change_may_not_lower_a_held_lot_but_a_release_may_answer_anything_valid()
    {
        var held = new[] { L(null, 20m), L("K-2", 5m) };
        Assert.Equal(CheckText[5], Problem(Request(ReserveMaterialTrigger.Change, open: 33m, held: held), Answer()));
        Assert.Equal(CheckText[5], Problem(Request(ReserveMaterialTrigger.Change, open: 33m, held: held), Answer(L(null, 25m), L("K-2", 4m))));
        Assert.Equal(CheckText[5], Problem(Request(ReserveMaterialTrigger.Change, open: 33m, held: held), Answer(L(null, 20m))));
        Assert.Null(Problem(Request(ReserveMaterialTrigger.Change, open: 33m, held: held), Answer(L(null, 20m), L("K-2", 5m))));
        Assert.Null(Problem(Request(ReserveMaterialTrigger.Change, open: 33m, held: held), Answer(L(null, 21m), L("K-2", 5m), L("K-4", 1m))));
        // An empty answer on a change passes only when nothing is held.
        Assert.Null(Problem(Request(ReserveMaterialTrigger.Change, open: 33m), Answer()));
    }

    [Fact]
    public void Checks_report_the_first_failure_in_order()
    {
        // A duplicate unknown lot fails check 1 before check 2; an unknown lot over the total fails check 2 before check 4.
        Assert.Equal(CheckText[1], Problem(Request(), Answer(L("K-9", 1m), L("K-9", 1m))));
        Assert.Equal(CheckText[2], Problem(Request(), Answer(L("K-9", 100m))));
        Assert.Equal(CheckText[3], Problem(Request(), Answer(L("K-4", 3m), L(null, 40m))));
    }
}
