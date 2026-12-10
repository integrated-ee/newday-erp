using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Manufacturing.Tests;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.Expected;
using static NewDay.Modules.Planning.Tests.PlanningKit;

namespace NewDay.Modules.Planning.Tests;

/// <summary>
/// docs/specs/planning.md §3 "Netting and proposals (P1)", MRP20–MRP28: reservations, lot order, receipts, firm before
/// planned, excess, joining, sizing, late dates and replenishment none.
/// </summary>
public sealed class NettingTests
{
    [Fact]
    public async Task MRP20_a_reservation_for_no_lot_takes_the_first_lot_and_no_two_demands_take_the_same_quantity()
    {
        // [SCENARIO] MRP20
        var (k, d) = GPlan(new GPlanOptions { Mo2LotReservation = false });
        var so3 = ReleasedSale(k, Coil1000, 30m, Dec(9));

        var plan = await PlanAsync(k, Coil1000);

        Assert.Equal(
        [
            $"{Coil1000} production-component {d.Mo2}/1 2026-12-08 6: reserved K-22 6 => covered",
            $"{Coil1000} sales-line {so3}/1 2026-12-09 30: stock K-22 24, stock K-23 6 => covered",
        ],
            plan.AllRows);
        Assert.Empty(plan.Proposals);
    }

    [Fact]
    public async Task PE16_a_lot_reserved_after_a_no_lot_reservation_is_given_out_once()
    {
        // Erratum PE16 (the review of #492): lot-specific reserved parts come off their lots first; then the no-lot parts,
        // in creation order, take what is left, in lot order. MO-2 keeps its release's 6 for no lot; MO-3 (BLANK B,
        // 10 batches, 30 m) reserves all of K-22 afterwards. MO-2's 6 therefore come from K-23 (7), leaving 1 for SO-3,
        // whose other 6 are PO-2's, late.
        var (k, d) = GPlan(new GPlanOptions { Mo2LotReservation = false });
        var mo3 = OrderNo(Run(k, CoOrder(Blank, 10m, Dec(10), "B") with { DueDate = Dec(11) }));
        Run(k, Release(mo3, Dec(3)));
        Run(k, new ReserveProductionMaterial(Id(), mo3, 1, 30m, Lot: "K-22"));
        var so3 = ReleasedSale(k, Coil1000, 7m, Dec(9));

        var plan = await PlanAsync(k, Coil1000);

        Assert.Equal(
        [
            $"{Coil1000} production-component {d.Mo2}/1 2026-12-08 6: reserved K-23 6 => covered",
            $"{Coil1000} sales-line {so3}/1 2026-12-09 7: stock K-23 1, incoming {d.Po2}/1 2026-12-16 6 late => late",
            $"{Coil1000} production-component {mo3}/1 2026-12-10 30: reserved K-22 30 => covered",
        ],
            plan.AllRows);
        Assert.Empty(plan.Proposals);

        var fromLots = plan.Rows.SelectMany(r => Arr(r, "coverage"))
            .Where(p => Txt(p, "source") is "reserved" or "stock")
            .GroupBy(p => Opt(p, "lot"))
            .ToDictionary(g => g.Key ?? "-", g => g.Sum(p => Num(p, "quantity")));
        Assert.Equal(30m, fromLots["K-22"]);
        Assert.Equal(7m, fromLots["K-23"]);
    }

    [Fact]
    public async Task MRP21_draft_and_issued_purchase_lines_offer_their_outstanding_closed_offer_nothing_and_a_cancel_frees_the_reservation()
    {
        // [SCENARIO] MRP21 (erratum PE10: "PO-2 changed to a draft" is PO-2 created and not issued; Orders has no un-issue).
        var (k, d) = GPlan(new GPlanOptions { Po2Issued = false });
        var so3 = ReleasedSale(k, Coil1000, 60m, Dec(20));
        var po3 = No(Run(k, Po(V1, Dec(15), Plant, PoLine(Coil1000, 10m, 16.50m))), "PO");
        Run(k, IssuePo(po3));
        Run(k, Receive(po3, Dec(15), RcLine(1, 4m, "K-30").WithLotAttributes(Coil(1000m, 4m, 62.8m))));

        // A draft PO-2 is incoming 30 on 16 Dec; PO-3 offers 10 − 4 = 6, dated 15 Dec (its order date: no expected date).
        var plan = await PlanAsync(k, Coil1000);
        Assert.Equal(
            $"{Coil1000} sales-line {so3}/1 2026-12-20 60: stock K-22 24, stock K-23 7, stock K-30 4, incoming {po3}/1 2026-12-15 6, incoming {d.Po2}/1 2026-12-16 19 => covered",
            RowText(plan.Row(Coil1000, $"{so3}/1")));

        // PO-3 closed: it offers nothing; PO-2 gives the 6.
        Run(k, new ClosePurchaseOrder(Id(), po3));
        plan = await PlanAsync(k, Coil1000);
        Assert.Equal(
            $"{Coil1000} sales-line {so3}/1 2026-12-20 60: stock K-22 24, stock K-23 7, stock K-30 4, incoming {d.Po2}/1 2026-12-16 25 => covered",
            RowText(plan.Row(Coil1000, $"{so3}/1")));

        // MO-2 cancelled: its line is no demand and its reservation is gone, so K-22 offers 30.
        Run(k, new CancelProductionOrder(Id(), d.Mo2));
        plan = await PlanAsync(k, Coil1000);
        Assert.Equal(
            [$"{Coil1000} sales-line {so3}/1 2026-12-20 60: stock K-22 30, stock K-23 7, stock K-30 4, incoming {d.Po2}/1 2026-12-16 19 => covered"],
            plan.AllRows);
    }

    [Fact]
    public async Task MRP22_a_receipt_after_the_need_covers_it_late_and_no_proposal_is_made()
    {
        // [SCENARIO] MRP22
        var (k, d) = GPlan();
        var so3 = ReleasedSale(k, Coil1000, 50m, Dec(12));

        var plan = await PlanAsync(k, Coil1000);

        var row = plan.Row(Coil1000, $"{so3}/1");
        Assert.Equal($"{Coil1000} sales-line {so3}/1 2026-12-12 50: stock K-22 24, stock K-23 7, incoming {d.Po2}/1 2026-12-16 19 late => late", RowText(row));
        Assert.Equal("late", Txt(row, "status"));
        Assert.Empty(plan.Proposals);
    }

    [Fact]
    public async Task MRP23_safety_stock_is_due_on_asOf_and_the_purchase_proposal_is_sized_by_the_sourcing()
    {
        // [SCENARIO] MRP23
        var (k, d) = GPlan(more: GPlanParameter(Coil1000, p => p with { SafetyStock = 40m }));
        var so3 = ReleasedSale(k, Coil1000, 80m, Dec(20));

        var plan = await PlanAsync(k, Coil1000);

        Assert.Equal(
        [
            $"{Coil1000} safety-stock - 2026-12-07 40: stock K-22 24, stock K-23 7, incoming {d.Po2}/1 2026-12-16 9 late => late",
            $"{Coil1000} production-component {d.Mo2}/1 2026-12-08 6: reserved K-22 6 => covered",
            $"{Coil1000} sales-line {so3}/1 2026-12-20 80: incoming {d.Po2}/1 2026-12-16 21, proposed P-1 59 => proposed",
        ],
            plan.AllRows);
        Assert.Equal([$"P-1 purchase {Coil1000} {V1Name} 16.5 EUR q=60 excess=1 order 2026-12-13 due 2026-12-20 for [{so3}/1 59]"], plan.AllProposals);
        var p1 = plan.Proposal("P-1");
        Assert.Equal(V1.ToString("D"), Opt(p1, "vendorId"));
        Assert.Equal(16.500000m, Num(p1, "unitPrice"));
    }

    [Fact]
    public async Task MRP24_firm_demand_takes_stock_before_planned_demand_dated_earlier()
    {
        // [SCENARIO] MRP24: MO-1 is a draft (no reservation); SO-1 on 10 Dec, so P-1 DOOR 4 starts 8 Dec and P-1/1 is dated
        // 8 Dec, before MO-1/1 (9 Dec). BL-90 still goes to MO-1/1 (phase 1). In phase 2 P-1/1 comes first: P-2 (2 batches,
        // start 7 Dec, due 8 Dec); MO-1/1's net 1 joins it (8 Dec ≥ 9 − 3): 3 batches, excess 1.
        var (k, d) = GPlan(new GPlanOptions { Mo1Released = false, So1Requested = Dec(10) });

        var plan = await PlanAsync(k, Door);

        Assert.Equal(
        [
            $"{Door} sales-line {d.So1}/1 2026-12-10 10: stock D-1+D-2 2, incoming {d.Mo1}/1 2026-12-10 4, proposed P-1 4 => proposed",
            $"{Blank} planned-component P-1/1 2026-12-08 4: proposed P-2 4 => proposed",
            $"{Blank} production-component {d.Mo1}/1 2026-12-09 4: stock BL-90 1, incoming {d.Mo2}/1 2026-12-08 2, proposed P-2 1 => proposed",
            $"{Coil2000} planned-component P-2/1 2026-12-07 9: stock K-21 9 => covered",
        ],
            plan.AllRows);
        Assert.Equal(
        [
            $"P-1 production {Door} 1 q=4 excess=0 start 2026-12-08 due 2026-12-10 for [{d.So1}/1 4]",
            $"P-2 production {Blank} A q=6 batches=3 excess=1 start 2026-12-07 due 2026-12-08 for [P-1/1 4, {d.Mo1}/1 1]",
        ],
            plan.AllProposals);
    }

    [Fact]
    public async Task MRP25_a_proposal_that_cannot_start_in_time_starts_on_asOf_and_is_late()
    {
        // [SCENARIO] MRP25
        var (k, d) = GPlan(new GPlanOptions { So1Requested = Dec(8) });

        var plan = await PlanAsync(k, Door);

        Assert.Equal(
        [
            $"{Door} sales-line {d.So1}/1 2026-12-08 10: stock D-1+D-2 2, incoming {d.Mo1}/1 2026-12-10 4 late, proposed P-1 4 late => late",
            $"{Blank} planned-component P-1/1 2026-12-07 4: proposed P-2 4 late => late",
            $"{Blank} production-component {d.Mo1}/1 2026-12-09 4: reserved BL-90 1, incoming {d.Mo2}/1 2026-12-08 2, proposed P-2 1 => proposed",
            $"{Coil2000} planned-component P-2/1 2026-12-07 9: stock K-21 9 => covered",
        ],
            plan.AllRows);
        Assert.Equal(
        [
            $"P-1 production {Door} 1 q=4 excess=0 start 2026-12-07 due 2026-12-09 late for [{d.So1}/1 4]",
            $"P-2 production {Blank} A q=6 batches=3 excess=1 start 2026-12-07 due 2026-12-08 late for [P-1/1 4, {d.Mo1}/1 1]",
        ],
            plan.AllProposals);
    }

    [Fact]
    public async Task MRP26_with_no_batch_window_a_later_requirement_gets_its_own_proposal()
    {
        // [SCENARIO] MRP26 (erratum PE6: P-2's excess is final, 0 once P-1/1 took it).
        var (k, d) = GPlan(more: GPlanParameter(Blank, p => p with { BatchWindowDays = 0 }));

        var plan = await PlanAsync(k, Door);

        Assert.Equal(
        [
            $"{Door} sales-line {d.So1}/1 2026-12-14 10: stock D-1+D-2 2, incoming {d.Mo1}/1 2026-12-10 4, proposed P-1 4 => proposed",
            $"{Blank} production-component {d.Mo1}/1 2026-12-09 4: reserved BL-90 1, incoming {d.Mo2}/1 2026-12-08 2, proposed P-2 1 => proposed",
            $"{Blank} planned-component P-1/1 2026-12-12 4: proposed P-2 1, proposed P-3 3 => proposed",
            $"{Coil2000} planned-component P-2/1 2026-12-08 3: stock K-21 3 => covered",
            $"{Coil2000} planned-component P-3/1 2026-12-11 6: stock K-21 6 => covered",
        ],
            plan.AllRows);
        Assert.Equal(
        [
            $"P-1 production {Door} 1 q=4 excess=0 start 2026-12-12 due 2026-12-14 for [{d.So1}/1 4]",
            $"P-2 production {Blank} A q=2 batches=1 excess=0 start 2026-12-08 due 2026-12-09 for [{d.Mo1}/1 1, P-1/1 1]",
            $"P-3 production {Blank} A q=4 batches=2 excess=1 start 2026-12-11 due 2026-12-12 for [P-1/1 3]",
        ],
            plan.AllProposals);
    }

    [Fact]
    public async Task MRP27_a_production_proposal_is_raised_to_the_minimum_then_to_a_multiple()
    {
        // [SCENARIO] MRP27: 4 → minimum 10 → multiple of 5 = 10; excess 6; P-1/1 explodes the whole 10.
        var (k, d) = GPlan(more: GPlanParameter(Door, p => p with { MinimumQuantity = 10m, OrderMultiple = 5m }));

        var plan = await PlanAsync(k, Door);

        Assert.Equal($"P-1 production {Door} 1 q=10 excess=6 start 2026-12-12 due 2026-12-14 for [{d.So1}/1 4]", plan.AllProposals[0]);
        var p11 = plan.Row(Blank, "P-1/1");
        Assert.Equal(10m, Num(p11, "quantity"));
        Assert.Equal("2026-12-12", Txt(p11, "date"));
    }

    [Theory]
    [InlineData(0, 7, 7)]
    [InlineData(10, 5, 10)]
    [InlineData(12, 5, 15)]
    [InlineData(0, 0, 4)]
    public async Task MRP27_edge_minimum_then_multiple(int minimum, int multiple, int quantity)
    {
        // MRP27's rule at its edges: raised to the minimum first, then up to a whole multiple (4 → 7; 4 → 10 → 10; 4 → 12 → 15; none).
        var (k, _) = GPlan(more: GPlanParameter(Door, p => p with { MinimumQuantity = minimum, OrderMultiple = multiple }));

        var plan = await PlanAsync(k, Door);

        var p1 = plan.Proposal("P-1");
        Assert.Equal(quantity, Num(p1, "quantity"));
        Assert.Equal(quantity - 4, Num(p1, "excess"));
    }

    [Fact]
    public async Task MRP28_replenishment_none_takes_what_stock_there_is_and_leaves_the_rest_uncovered_with_a_warning()
    {
        // [SCENARIO] MRP28
        var (k, d) = GPlan(more: GPlanParameter(Coil2000, p => p with { Replenishment = PlanningReplenishment.None }));
        Run(k, StockOut(Dec(4), Plant, ILine(Coil2000, 33m, "K-21")));

        var plan = await PlanAsync(k, Door);
        Assert.Equal([$"{Coil2000} planned-component P-2/1 2026-12-08 9: stock K-25 9 => covered"], plan.RowsOf(Coil2000));
        Assert.DoesNotContain(plan.WarningsByCode(), w => w.StartsWith(PlanningErrors.ReplenishmentNone, StringComparison.Ordinal));

        Run(k, StockOut(Dec(4), Plant, ILine(Coil2000, 12m, "K-25")));
        plan = await PlanAsync(k, Door);
        var row = plan.Row(Coil2000, "P-2/1");
        Assert.Equal($"{Coil2000} planned-component P-2/1 2026-12-08 9: uncovered 9 => uncovered", RowText(row));
        Assert.Equal(9m, Num(row, "uncovered"));
        Assert.DoesNotContain(plan.Proposals, p => Txt(p, "itemNo") == Coil2000);
        Assert.Equal([$"planning.replenishment-none {{item={Coil2000}}}"], plan.WarningsByCode());
    }
}
