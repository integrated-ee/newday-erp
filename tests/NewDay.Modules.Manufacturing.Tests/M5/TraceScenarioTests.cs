using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.M5Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// docs/specs/manufacturing.md section 15, "Lot traceability (M5)": MF150–MF154, MF156–MF158 and MF182 on G-TRACE,
/// G-TIMBER and G-V-like givens, read through <c>lot.trace</c> page by page with the spec's O(page) bound. Trees are
/// compared canonically (siblings sorted), because the spec fixes the edges under each parent but not the order of
/// siblings; <see cref="M5Data.AssertWalk"/> checks the depth-first shape of every trace.
/// </summary>
public sealed class TraceScenarioTests
{
    private const string Klient = "Klient AS";
    private const string KlientKaks = "Klient Kaks AS";
    private const string Tarnija = "Tarnija OÜ";

    /// <summary>The purchase receipt that brought <paramref name="item"/> lot or serial <paramref name="lotOrSerial"/> in.</summary>
    private static string ReceiptOf(InMemoryKernel kernel, string item, string lotOrSerial) =>
        Assert.Single(
            kernel.Log.Select(e => e.Event).OfType<PurchaseReceiptPosted>(),
            r => r.Lines.Any(l => l.ItemNo == item && (l.Lot == lotOrSerial || (l.Serials?.Contains(lotOrSerial) ?? false)))).No;

    // --- MF150, MF151: G-TRACE forward and backward ----------------------------------------------------------------------------

    [Fact]
    public async Task MF150_forward_from_L_R1_reaches_both_customers_through_MO1_and_MO6()
    {
        // [SCENARIO] MF150
        var (h, d) = GTraceHarness();

        var rows = await TraceAsync(h.Kernel, R, lot: "L-R1", direction: Forward);

        AssertWalk(rows, Forward);
        Assert.Equal(
            Expected(
                new T5($"Consumption RESIN L-R1 5 order {d.Mo1}",
                    new T5($"Output TABLE T-1 10 order {d.Mo1}",
                        new T5($"Shipment TABLE T-1 4 doc {d.Sh11.Shipment} {Klient}"),
                        new T5($"Consumption TABLE T-1 5 order {d.Mo6}",
                            new T5($"Output TABLE-P TP-1 5 order {d.Mo6}",
                                new T5($"Shipment TABLE-P TP-1 2 doc {d.Sh12.Shipment} {KlientKaks}")))))),
            Tree(rows));
        Assert.Equal(new[] { 1, 2, 3, 3, 4, 5 }, rows.Select(r => r.Depth).Order().ToArray());

        // The transfer of T-1 to SUB-V3 makes no edge, and the subcontract receipt GR-6 moves no stock: neither is listed.
        Assert.DoesNotContain(rows, r => r.DocumentNo == d.Gr6);
        // Parties as on the journal lines, and the movements' dates.
        var sh11 = Assert.Single(rows, r => r.Kind == TraceEdgeKind.Shipment && r.ItemNo == T);
        Assert.Equal(PartyOf(Customer(C1)), PartyOf(sh11));
        Assert.Equal((Nov(9), Nov(9)), (sh11.FirstDate, sh11.LastDate));
        var sh12 = Assert.Single(rows, r => r.Kind == TraceEdgeKind.Shipment && r.ItemNo == Tp);
        Assert.Equal(PartyOf(Customer(C2)), PartyOf(sh12));
        var consumption = Assert.Single(rows, r => r.Depth == 1);
        Assert.Equal((Nov(3), Nov(3)), (consumption.FirstDate, consumption.LastDate));
        Assert.Equal(Nov(5), Assert.Single(rows, r => r.Kind == TraceEdgeKind.Output && r.ItemNo == T).FirstDate);
        Assert.Equal(Nov(6), Assert.Single(rows, r => r.Kind == TraceEdgeKind.Consumption && r.ItemNo == T).FirstDate);
        Assert.Equal(Nov(8), Assert.Single(rows, r => r.Kind == TraceEdgeKind.Output && r.ItemNo == Tp).FirstDate);
        Assert.All(rows, r => Assert.False(r.Cycle || r.Repeat || r.Reversed || r.Untracked, Describe(r)));
    }

    [Fact]
    public async Task MF151_backward_from_TP1_reaches_the_vendor_of_L_R1_and_lists_BOARD_and_SCREW_untracked()
    {
        // [SCENARIO] MF151
        var (h, d) = GTraceHarness();
        var gr2 = ReceiptOf(h.Kernel, R, "L-R1");

        var rows = await TraceAsync(h.Kernel, Tp, lot: "TP-1", direction: Backward);

        AssertWalk(rows, Backward);
        Assert.Equal(
            Expected(
                new T5($"Output TABLE-P TP-1 5 order {d.Mo6}",
                    new T5($"Consumption TABLE T-1 5 order {d.Mo6}",
                        new T5($"Output TABLE T-1 10 order {d.Mo1}",
                            new T5($"Consumption RESIN L-R1 5 order {d.Mo1}",
                                new T5($"PurchaseReceipt RESIN L-R1 10 doc {gr2} {Tarnija}")),
                            new T5($"Consumption BOARD (untracked) 42 order {d.Mo1} untracked"),
                            new T5($"Consumption SCREW (untracked) 160 order {d.Mo1} untracked"))))),
            Tree(rows));
        Assert.Equal(new[] { 1, 2, 3, 4, 4, 4, 5 }, rows.Select(r => r.Depth).Order().ToArray());
        Assert.Equal(PartyOf(Vendor(V1)), PartyOf(Assert.Single(rows, r => r.Kind == TraceEdgeKind.PurchaseReceipt)));
        Assert.Equal(Nov(1), Assert.Single(rows, r => r.Kind == TraceEdgeKind.PurchaseReceipt).FirstDate);
        // The subcontractor V3 is not a source of TP-1: the subcontract receipt moved no stock (open question Q2).
        Assert.DoesNotContain(rows, r => r.PartyId == PartyOf(Vendor(V3)).Id);
    }

    [Fact]
    public async Task MF150_maxDepth_cuts_the_walk_and_20_is_allowed()
    {
        // [SCENARIO] MF150 with maxDepth (decision 33: default 10, at most 20).
        var (h, d) = GTraceHarness();

        var two = await TraceAsync(h.Kernel, R, lot: "L-R1", maxDepth: 2);
        var one = await TraceAsync(h.Kernel, R, lot: "L-R1", maxDepth: 1);
        var twenty = await TraceAsync(h.Kernel, R, lot: "L-R1", maxDepth: 20);
        var standard = await TraceAsync(h.Kernel, R, lot: "L-R1");

        AssertWalk(two, Forward, maxDepth: 2);
        Assert.Equal(new[] { $"1 Consumption RESIN L-R1 5 order {d.Mo1}", $"2 Output TABLE T-1 10 order {d.Mo1}" }, two.Select(Describe).ToArray());
        Assert.Equal(new[] { $"1 Consumption RESIN L-R1 5 order {d.Mo1}" }, one.Select(Describe).ToArray());
        Assert.Equal(Tree(standard), Tree(twenty));
        Assert.Equal(6, standard.Count);
    }

    // --- MF152: G-TIMBER ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task MF152_backward_from_GRADE_C_C1_and_forward_from_MIX_M1_through_the_co_product_order()
    {
        // [SCENARIO] MF152
        var h = TimberHarness();
        var d = Timber(h);

        var back = await TraceAsync(h.Kernel, GradeC, lot: "C-1", direction: Backward);
        var forward = await TraceAsync(h.Kernel, Mix, lot: "M-1", direction: Forward);

        AssertWalk(back, Backward);
        Assert.Equal(
            Expected(
                new T5($"Output GRADE-C C-1 4 order {d.Mo20}",
                    new T5($"Consumption TIMBER-MIX M-1 10 order {d.Mo20}",
                        new T5($"PurchaseReceipt TIMBER-MIX M-1 10 doc {d.Gr20} {Tarnija}")))),
            Tree(back));

        AssertWalk(forward, Forward);
        Assert.Equal(
            Expected(
                new T5($"Consumption TIMBER-MIX M-1 10 order {d.Mo20}",
                    new T5($"Output GRADE-A A-1 2 order {d.Mo20}",
                        new T5($"Shipment GRADE-A A-1 2 doc {d.ShipA!.Shipment} {Klient}")),
                    new T5($"Output GRADE-B B-1 3 order {d.Mo20}",
                        new T5($"Consumption GRADE-B B-1 3 order {d.Mo21}",
                            new T5($"Output PLANED-B PB-1 2.5 order {d.Mo21}",
                                new T5($"Shipment PLANED-B PB-1 1 doc {d.ShipPb!.Shipment} {KlientKaks}")))),
                    new T5($"Output GRADE-C C-1 4 order {d.Mo20}"),
                    new T5($"Output GRADE-D D-1 5 order {d.Mo20}",
                        new T5($"Shipment GRADE-D D-1 2 doc {d.ShipD!.Shipment} {Klient}")),
                    new T5($"Output GRADE-E E-1 6 order {d.Mo20}"),
                    new T5($"Output BARK (untracked) 1 order {d.Mo20} untracked"))),
            Tree(forward));
    }

    // --- MF153: reversals -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task MF153_a_reversed_consumption_drops_out_and_shows_with_quantity_0_and_reversed_only_on_request()
    {
        // [SCENARIO] MF153 (MF97: MP-1 of MO-1, before output, reversed on 4 Nov)
        var h = NewHarness();
        var mo1 = GMo1(h, output: false);
        h.RunSimulated(ReversePosting(mo1.Consumption, Nov(4)));

        var live = await TraceAsync(h.Kernel, R, lot: "L-R1");
        var all = await TraceAsync(h.Kernel, R, lot: "L-R1", includeReversed: true);

        Assert.Empty(live);
        AssertWalk(all, Forward);
        var row = Assert.Single(all);
        Assert.Equal($"1 Consumption RESIN L-R1 0 order {mo1.Order} reversed", Describe(row));
        Assert.True(row.Reversed);
        Assert.Equal(Nov(3), row.FirstDate);

        // The lot's source is untouched by the reversal.
        var gr2 = ReceiptOf(h.Kernel, R, "L-R1");
        Assert.Equal(new[] { $"1 PurchaseReceipt RESIN L-R1 10 doc {gr2} {Tarnija}" }, (await TraceAsync(h.Kernel, R, lot: "L-R1", direction: Backward)).Select(Describe).ToArray());

        // Consuming the lot into the order again raises the same row (one per node, direction and target), not a second one.
        h.Run(Consume(mo1.Order, Nov(5), Comp(3, 2m, lot: "L-R1")));
        Assert.Equal(new[] { $"1 Consumption RESIN L-R1 2 order {mo1.Order}" }, (await TraceAsync(h.Kernel, R, lot: "L-R1")).Select(Describe).ToArray());
        Assert.Equal(new[] { $"1 Consumption RESIN L-R1 2 order {mo1.Order}" }, (await TraceAsync(h.Kernel, R, lot: "L-R1", includeReversed: true)).Select(Describe).ToArray());
    }

    [Fact]
    public async Task MF153_a_reversed_shipment_drops_out_of_T1s_uses_and_shows_as_reversed_on_request()
    {
        // [SCENARIO] MF153 for shipments: "A reversal lowers the row's net quantity; a row at 0 drops out".
        var (h, d) = GTraceHarness();
        var so = No(h.Run(new CreateSalesOrder(Id(), C1, Nov(11), Plant, [new SalesOrderLineInput(T, 1m, 100.00m)])), OrderNumberSeries.SalesOrder);
        h.Run(new ReleaseSalesOrder(Id(), so));
        var shipment = No(h.RunSimulated(Shipment(so, Nov(11), 1m, lot: "T-1")), OrderNumberSeries.Shipment);
        Assert.Contains($"1 Shipment TABLE T-1 1 doc {shipment} {Klient}", (await TraceAsync(h.Kernel, T, lot: "T-1", maxDepth: 1)).Select(Describe));

        h.RunSimulated(new ReverseSalesShipment(Id(), shipment, Nov(12)));

        var live = await TraceAsync(h.Kernel, T, lot: "T-1", maxDepth: 1);
        Assert.Equal(
            new[] { $"1 Consumption TABLE T-1 5 order {d.Mo6}", $"1 Shipment TABLE T-1 4 doc {d.Sh11.Shipment} {Klient}" }.Order(StringComparer.Ordinal),
            live.Select(Describe).Order(StringComparer.Ordinal));
        var all = await TraceAsync(h.Kernel, T, lot: "T-1", maxDepth: 1, includeReversed: true);
        var reversed = Assert.Single(all, r => r.Reversed);
        Assert.Equal($"1 Shipment TABLE T-1 0 doc {shipment} {Klient} reversed", Describe(reversed));
        // E72: a reversed row's last date is its last movement's, the reversal included.
        Assert.Equal((Nov(11), Nov(12)), (reversed.FirstDate, reversed.LastDate));
        Assert.Equal(3, all.Count);
    }

    [Fact]
    public async Task A_reversed_output_leaves_the_consumed_lot_with_a_consumption_but_no_output_under_it()
    {
        // MF153's rule for an output: MO-6's output of TP-1 reversed before anything was shipped.
        var h = NewHarness(CreateC2());
        var mo1 = GMo1(h);
        var mo6 = OrderNo(h.Run(CreateOrder(Tp, 5m, Nov(6))));
        h.Run(Release(mo6, Nov(6)));
        h.Run(Consume(mo6, Nov(7), Comp(1, 5m, lot: "T-1")));
        var output = PostingNo(h.Run(Output(mo6, Nov(8), 5m, lot: "TP-1")));
        h.RunSimulated(ReversePosting(output, Nov(9)));

        var forward = await TraceAsync(h.Kernel, T, lot: "T-1");
        Assert.Equal(new[] { $"1 Consumption TABLE T-1 5 order {mo6}" }, forward.Select(Describe).ToArray());
        Assert.Empty(await TraceAsync(h.Kernel, Tp, lot: "TP-1", direction: Backward));
        var all = await TraceAsync(h.Kernel, Tp, lot: "TP-1", direction: Backward, includeReversed: true);
        Assert.Equal($"1 Output TABLE-P TP-1 0 order {mo6} reversed", Describe(Assert.Single(all)));
        Assert.NotNull(mo1.Output);
    }

    // --- MF154: serials, order-level genealogy ------------------------------------------------------------------------------

    [Fact]
    public async Task MF154_backward_from_SN1_lists_both_controllers_because_genealogy_is_order_level()
    {
        // [SCENARIO] MF154 (MF79: MO-3 M 2; STEEL 4 shared; C-1 for SN-1 and C-2 for SN-2; FIT 10 h; output SN-1, then SN-2)
        var h = NewHarness();
        var mo3 = OrderNo(h.Run(CreateOrder(M, 2m, Nov(2))));
        h.Run(Release(mo3, Nov(2)));
        h.Run(Consume(mo3, Nov(3), Comp(1, 4m), Comp(2, 1m, serial: "C-1", forUnit: Unit(M, "SN-1")), Comp(2, 1m, serial: "C-2", forUnit: Unit(M, "SN-2"))));
        h.Run(Time(mo3, Nov(4), Op(10, 10m)));
        h.Run(OutputSerial(mo3, Nov(5), "SN-1"));
        h.Run(OutputSerial(mo3, Nov(6), "SN-2"));
        var gr4 = ReceiptOf(h.Kernel, Ctrl, "C-1");
        Assert.Equal(gr4, ReceiptOf(h.Kernel, Ctrl, "C-2"));

        var rows = await TraceAsync(h.Kernel, M, serial: "SN-1", direction: Backward);

        AssertWalk(rows, Backward);
        Assert.Equal(
            Expected(
                new T5($"Output MACHINE #SN-1 1 order {mo3}",
                    new T5($"Consumption STEEL (untracked) 4 order {mo3} untracked"),
                    new T5($"Consumption CONTROLLER #C-1 1 order {mo3}",
                        new T5($"PurchaseReceipt CONTROLLER #C-1 1 doc {gr4} {Tarnija}")),
                    new T5($"Consumption CONTROLLER #C-2 1 order {mo3}",
                        new T5($"PurchaseReceipt CONTROLLER #C-2 1 doc {gr4} {Tarnija}")))),
            Tree(rows));
        Assert.All(rows.Where(r => r.Serial is not null), r => Assert.Null(r.Lot));

        // Forward from C-2 reaches both machines, SN-1 included (decision 30).
        var forward = await TraceAsync(h.Kernel, Ctrl, serial: "C-2");
        Assert.Equal(
            Expected(new T5($"Consumption CONTROLLER #C-2 1 order {mo3}", new T5($"Output MACHINE #SN-1 1 order {mo3}"), new T5($"Output MACHINE #SN-2 1 order {mo3}"))),
            Tree(forward));
    }

    // --- MF156: the diamond -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task MF156_a_diamond_expands_TP1_under_the_first_branch_and_lists_it_with_repeat_under_the_second()
    {
        // [SCENARIO] MF156
        var h = NewHarness();
        var mo1 = GMo1(h);
        var mo4 = OrderNo(h.Run(CreateOrder(T, 10m, Nov(6))));
        h.Run(Release(mo4, Nov(6)));
        h.Run(Consume(mo4, Nov(6), Comp(3, 5m, lot: "L-R1")));
        h.Run(Output(mo4, Nov(7), 10m, lot: "T-2"));
        var mo6 = OrderNo(h.Run(CreateOrder(Tp, 5m, Nov(7))));
        h.Run(Release(mo6, Nov(7)));
        h.Run(Consume(mo6, Nov(8), Comp(1, 3m, lot: "T-1"), Comp(1, 2m, lot: "T-2")));
        h.Run(Output(mo6, Nov(9), 5m, lot: "TP-1"));
        var sale = ShipLot(h, C1, Tp, 2m, "TP-1", Nov(10));

        var rows = await TraceAsync(h.Kernel, R, lot: "L-R1");

        AssertWalk(rows, Forward);
        var tp1 = rows.Where(r => r.ItemNo == Tp && r.Lot == "TP-1" && r.Kind == TraceEdgeKind.Output).ToArray();
        Assert.Equal(2, tp1.Length);
        var first = tp1[0];
        var second = tp1[1];
        Assert.Equal((false, false), (first.Repeat, first.Cycle));
        Assert.Equal(new[] { $"{first.Depth + 1} Shipment TABLE-P TP-1 2 doc {sale.Shipment} {Klient}" }, Children(rows, first).Select(Describe).ToArray());
        Assert.Equal((true, false), (second.Repeat, second.Cycle));
        Assert.Empty(Children(rows, second));
        Assert.Equal((5m, mo6), (second.Quantity, second.ProductionOrderNo));
        // The two branches: MO-1 → T-1 → MO-6 and MO-4 → T-2 → MO-6, each TP-1 at depth 4.
        Assert.Equal(new[] { 4, 4 }, tp1.Select(r => r.Depth).ToArray());
        Assert.Equal(
            new[] { mo1.Order, mo4 }.Order(StringComparer.Ordinal),
            rows.Where(r => r.Depth == 1).Select(r => r.ProductionOrderNo!).Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "T-1", "T-2" }, rows.Where(r => r.ItemNo == T && r.Kind == TraceEdgeKind.Output).Select(r => r.Lot!).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(rows, r => r.Cycle);
        Assert.Single(rows, r => r.Kind == TraceEdgeKind.Shipment);
    }

    // --- MF157: refusals --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task MF157_an_untracked_item_an_unknown_lot_and_a_depth_outside_1_to_20_are_refused()
    {
        // [SCENARIO] MF157
        var h = NewHarness();

        var untracked = await TraceRefusedAsync(h.Kernel, TraceFilters(W, "L-1", null, Forward, null, false));
        var unknown = await TraceRefusedAsync(h.Kernel, TraceFilters(R, "NOPE", null, Forward, null, false));
        var deep = await TraceRefusedAsync(h.Kernel, TraceFilters(R, "L-R1", null, Forward, 21, false));
        var zero = await TraceRefusedAsync(h.Kernel, TraceFilters(R, "L-R1", null, Backward, 0, false));

        Assert.Equal(("trace.item-not-tracked", "itemNo"), (untracked.Code, untracked.Field));
        Assert.Equal(("trace.lot-not-found", "lot"), (unknown.Code, unknown.Field));
        Assert.Equal(("trace.depth-invalid", "maxDepth"), (deep.Code, deep.Field));
        Assert.Equal(("trace.depth-invalid", "maxDepth"), (zero.Code, zero.Field));
        // E72: an unknown serial is refused on serial; a lot item read with neither a lot nor a serial on lot.
        var serial = await TraceRefusedAsync(h.Kernel, TraceFilters(Ctrl, null, "NOPE", Forward, null, false));
        Assert.Equal(("trace.lot-not-found", "serial"), (serial.Code, serial.Field));
        var neither = await TraceRefusedAsync(h.Kernel, TraceFilters(R, null, null, Forward, null, false));
        Assert.Equal(("trace.lot-not-found", "lot"), (neither.Code, neither.Field));
        // An untracked item whose stock exists (SW) is refused just the same: no edge names it as a node.
        Assert.Equal("trace.item-not-tracked", (await TraceRefusedAsync(h.Kernel, TraceFilters(Sw, "L-1", null, Backward, null, false))).Code);
    }

    // --- MF158: returns ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task MF158_a_sales_return_is_a_source_of_T1_and_a_purchase_return_a_use_of_L_R2()
    {
        // [SCENARIO] MF158
        var (h, d) = GTraceHarness();
        var srt = No(h.RunSimulated(new PostSalesReturnReceipt(Id(), C1, Nov(11), [new SalesReturnReceiptLineInput(d.Sh11.Shipment, 1, 1m, Lot: "T-1")])), OrderNumberSeries.SalesReturn);
        var gr3 = ReceiptOf(h.Kernel, R, "L-R2");
        var prt = No(h.RunSimulated(new PostPurchaseReturnShipment(Id(), V1, Nov(11), [new PurchaseReturnShipmentLineInput(gr3, 1, 3m, Lot: "L-R2")])), OrderNumberSeries.PurchaseReturn);

        var sources = await TraceAsync(h.Kernel, T, lot: "T-1", direction: Backward, maxDepth: 1);
        var uses = await TraceAsync(h.Kernel, R, lot: "L-R2", direction: Forward);
        var t1Uses = await TraceAsync(h.Kernel, T, lot: "T-1", maxDepth: 1);

        Assert.Equal(
            new[] { $"1 Output TABLE T-1 10 order {d.Mo1}", $"1 SalesReturn TABLE T-1 1 doc {srt} {Klient}" }.Order(StringComparer.Ordinal),
            sources.Select(Describe).Order(StringComparer.Ordinal));
        Assert.Equal(PartyOf(Customer(C1)), PartyOf(Assert.Single(sources, r => r.Kind == TraceEdgeKind.SalesReturn)));
        Assert.Equal(new[] { $"1 PurchaseReturn RESIN L-R2 3 doc {prt} {Tarnija}" }, uses.Select(Describe).ToArray());
        Assert.Equal(PartyOf(Vendor(V1)), PartyOf(uses[0]));
        // The return is a source of its own: the shipment's row keeps its 4.
        Assert.Contains($"1 Shipment TABLE T-1 4 doc {d.Sh11.Shipment} {Klient}", t1Uses.Select(Describe));

        // Their compensating commands take the rows back out.
        h.Run(new ReverseSalesReturnReceipt(Id(), srt, Nov(12)));
        h.Run(new ReversePurchaseReturnShipment(Id(), prt, Nov(12)));
        Assert.DoesNotContain(await TraceAsync(h.Kernel, T, lot: "T-1", direction: Backward, maxDepth: 1), r => r.Kind == TraceEdgeKind.SalesReturn);
        Assert.Empty(await TraceAsync(h.Kernel, R, lot: "L-R2"));
    }

    // --- MF159 (in memory): replay ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task MF159_replaying_the_log_builds_the_same_trace_rows_as_were_built_live()
    {
        // [SCENARIO] MF159 in memory: the in-memory kernel rebuilds synchronous projections from its log (ADR 0018); the
        // PostgreSQL first-start build is ManufacturingM5PostgresTests.MF159_*.
        var (h, _) = GTraceHarness();
        var replayed = h.Kernel.Replay();

        foreach (var (item, lot, direction) in new[] { (R, "L-R1", Forward), (Tp, "TP-1", Backward), (T, "T-1", Forward), (T, "T-1", Backward), (R, "L-R2", Forward) })
        {
            Assert.Equal(
                Outline(await TraceAsync(h.Kernel, item, lot: lot, direction: direction, includeReversed: true)),
                Outline(await TraceAsync(replayed, item, lot: lot, direction: direction, includeReversed: true)));
        }

        ReplayAssert.RebuildsIdenticalState(h.Kernel);
    }

    // --- MF182: the order's genealogy -----------------------------------------------------------------------------------------

    [Fact]
    public async Task MF182_MO6s_genealogy_lists_T1_in_and_TP1_out_and_agrees_with_the_trace_around_the_order()
    {
        // [SCENARIO] MF182 on the full G-TRACE (transfer to SUB-V3, subcontract receipt, shipments)
        var (h, d) = GTraceHarness();

        var mo6 = await View<ProductionOrderView>(h.Kernel, ProductionReadNames.Order, d.Mo6);
        var mo1 = await View<ProductionOrderView>(h.Kernel, ProductionReadNames.Order, d.Mo1);

        Assert.Equal(new[] { new ProductionGenealogyEntry(T, "T-1", null, 5m) }, mo6.Inputs.ToArray());
        Assert.Equal(new[] { new ProductionGenealogyEntry(Tp, "TP-1", null, 5m) }, mo6.Produced.ToArray());

        // The order's in partition is what the trace lists under its output, its out partition what it lists under its
        // consumption (order-level genealogy: "A consumption edge is listed … in the order's in partition").
        var back = await TraceAsync(h.Kernel, T, lot: "T-1", direction: Backward, maxDepth: 2);
        var underOutput = back.Where(r => r.Depth == 2).Select(r => (r.ItemNo, r.Lot, r.Quantity)).Order().ToArray();
        Assert.Equal(mo1.Inputs.Select(i => (i.ItemNo, i.Lot, i.Quantity)).Order().ToArray(), underOutput);
        var forward = await TraceAsync(h.Kernel, T, lot: "T-1", direction: Forward, maxDepth: 2);
        var underConsumption = forward.Where(r => r.Depth == 2 && r.ProductionOrderNo == d.Mo6).Select(r => (r.ItemNo, r.Lot, r.Quantity)).ToArray();
        Assert.Equal(mo6.Produced.Select(o => (o.ItemNo, o.Lot, o.Quantity)).ToArray(), underConsumption);
    }
}
