using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Ledger;
using static NewDay.Modules.Manufacturing.Tests.CloseFootprint.CloseKit;
using static NewDay.Modules.Manufacturing.Tests.CycData;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.M4Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.CloseFootprint;

/// <summary>
/// #809 F3–F6: an order blocks a close exactly while it can (a late notice, a late movement, reopened, cancelled, variances
/// pending again), and once it is finished the close does not read it any more. Every step compares the slot, the
/// simulated <c>period.close</c> and the full-scan oracle with the expected blockers.
/// </summary>
public sealed class CloseListingTests
{
    private static CostInboxState Inbox(ManufacturingHarness h, string order) =>
        h.Kernel.State<CostInboxState>(InventoryM2Streams.CostInbox(Company, InventoryM2Streams.ProductionTarget(order)))!;

    /// <summary>Applies the order's next unapplied notice by hand, with the production worker stopped.</summary>
    private static void ApplyNextNotice(ManufacturingHarness h, string order)
    {
        var next = Inbox(h, order).Applied + 1;
        h.Run(new AdjustProductionCost(Id(), order, Sources: new CostNoticeRun(next, next)));
    }

    /// <summary>Costs the order's next movement row by hand, with the production worker stopped.</summary>
    private static void CostNextRow(ManufacturingHarness h, string order)
    {
        var next = (CostOf(h.Kernel, order)?.Position ?? 0L) + 1;
        h.Run(new AdjustProductionCost(Id(), order, next, next));
    }

    // --- F3 -----------------------------------------------------------------------------------------------------------------

    /// <summary>Late-cost rule 2; a standard order (G-MO1) and an actual-cost order (G-K), each with 5 of L-R1's 10 kg, both closed and caught up.</summary>
    private static (ManufacturingHarness H, string Table, string Kit) TwoClosedOrders()
    {
        var h = NewHarness(LateCostRule(2, Nov(1)));
        var kit = GK(h).Order;
        var table = GMo1(h).Order;
        h.Run(CloseOrder(table, Nov(30)));
        h.Run(CloseOrder(kit, Nov(30)));
        foreach (var month in new[] { Nov1, Dec1 })
        {
            AssertBlocks(h, month);
        }

        return (h, table, kit);
    }

    /// <summary>The purchase invoice of GR-2 (L-R1) at 8.50 instead of 8.00.</summary>
    private static Command LatePrice(ManufacturingHarness h, DateOnly date) =>
        MatchInvoice(V1, "R-LATE", date, Movement(h.Kernel, R, Plant, 1)!.DocumentNo, 1, 10m, 8.50m);

    [Fact]
    public void F3_a_late_price_difference_on_closed_caught_up_orders_blocks_the_close_until_it_is_applied()
    {
        // [SCENARIO] F3: both orders are finished; the invoice of 5 Dec sends each a notice. Each blocks December, not
        // November, from the notice's date until production.adjust-cost applies it.
        var (h, table, kit) = TwoClosedOrders();
        h.StopProduction();
        h.Run(LatePrice(h, Dec(5)));

        Assert.All(new[] { table, kit }, o => Assert.True(Inbox(h, o).Counter > Inbox(h, o).Applied, $"{o} must have an unapplied notice."));
        AssertBlocks(h, Nov1);
        AssertBlocks(h, Dec1, Cost(kit, Dec(5)), Cost(table, Dec(5)));

        // The kit's notice applied: an actual-cost order has no variances, so it is finished again.
        ApplyNextNotice(h, kit);
        AssertBlocks(h, Dec1, Cost(table, Dec(5)));

        // The table's too: its variances are now unsettled (F6), until the worker settles them.
        ApplyNextNotice(h, table);
        AssertBlocks(h, Dec1, Variance(table, Dec1));

        h.StartProduction();
        AssertBlocks(h, Dec1);
        Close(h, Nov1);
        Close(h, Dec1);
    }

    [Fact]
    public void F3_the_close_reads_a_finished_order_only_while_its_notice_is_not_applied()
    {
        // [SCENARIO] F1 with F3: no name of a finished order in the close before the notice and none after it is applied.
        var (h, table, kit) = TwoClosedOrders();
        Assert.Empty(NamesOf(h, Dec1, table));
        Assert.Empty(NamesOf(h, Dec1, kit));

        h.Run(LatePrice(h, Dec(5)));

        AssertBlocks(h, Dec1);
        Assert.Empty(NamesOf(h, Dec1, table));
        Assert.Empty(NamesOf(h, Dec1, kit));
    }

    [Fact]
    public void F3_two_notices_block_from_the_earlier_date_whichever_was_sent_first()
    {
        // [SCENARIO] F3 on MF113's construction: a closed order consumed R at SHOP on 28 Nov and at PLANT on 10 Dec, both valued
        // provisionally. PLANT is costed first, so notice n is dated 10 Dec and notice n + 1 is dated 28 Nov.
        var h = NewHarness(new PostStockTransfer(Id(), Nov(2), Plant, Shop, [new StockTransferLine(R, 5m, Lot: "L-R2")]));
        h.StopCosting();
        var kit = OrderNo(h.Run(CreateOrder(K, 10m, Nov(2))));
        h.Run(Release(kit, Nov(2)));
        h.Run(Consume(kit, Nov(28), new ProductionConsumptionLine(1m, ItemNo: R, LocationCode: Shop, Lot: "L-R2")));
        h.Run(Consume(kit, Dec(10), new ProductionConsumptionLine(1m, ItemNo: R, LocationCode: Plant, Lot: "L-R1")));
        h.Run(Output(kit, Dec(11), 10m));
        h.Run(CloseOrder(kit, Dec(12)));
        AssertBlocks(h, Dec1); // Every row is processed; inventory's own cost.pending is not a production blocker.
        h.StopProduction();

        h.Run(new AdjustCost(Id(), R, Plant));
        AssertBlocks(h, Nov1);
        AssertBlocks(h, Dec1, Cost(kit, Dec(10)));

        h.Run(new AdjustCost(Id(), R, Shop));
        AssertBlocks(h, Nov1, Cost(kit, Nov(28)));
        AssertBlocks(h, Dec1, Cost(kit, Nov(28)));

        h.Start();
        AssertBlocks(h, Nov1);
        AssertBlocks(h, Dec1);
        Assert.Empty(NamesOf(h, Nov1, kit));
        Close(h, Nov1);
        Close(h, Dec1);
    }

    [Fact]
    public void F3_a_fixed_overhead_reduction_on_a_closed_order_blocks_the_close_until_it_is_applied()
    {
        // [SCENARIO] F3, the second writer of notices: production.settle-fixed-overhead of November (3.5 h at 20.00, actual
        // 35.00) lowers the closed order's cost with a notice dated 30 Nov.
        var h = NewHarness(
            new SetOverheadRule(Id(), OhCnc, Oct(1), OverheadBasis.WorkCenterHour, 20.00m, OverheadAbsorption, WorkCenterCode: Cnc).AsFixed(100m, [Depreciation]),
            new PostJournal(Id(), Nov(15), "Depreciation", [new JournalLineInput(Depreciation, 35.00m), new JournalLineInput(RetainedEarnings, -35.00m)]));
        var order = GMo1(h).Order;
        h.Run(CloseOrder(order, Nov(30)));
        AssertBlocks(h, Nov1);
        h.StopProduction();

        var settled = Assert.Single(Emitted<FixedOverheadSettled>(h.Run(new SettleFixedOverhead(Id(), OhCnc, Nov1, 35.00m))));

        Assert.Equal(order, Assert.Single(settled.Reductions).OrderNo);
        AssertBlocks(h, Nov1, Cost(order, Nov(30)));
        h.StartProduction();
        Close(h, Nov1);
        Assert.Empty(NamesOf(h, Dec1, order));
    }

    [Fact]
    public void F3_a_cycle_settlement_that_changes_closed_orders_blocks_the_close_until_it_is_applied()
    {
        // [SCENARIO] F3, the third writer of notices: cost.settle-cycle of December, after the cycle's orders were closed.
        var h = CycHarness();
        var docs = Cyc(h);
        string[] orders = [docs.Mo50, docs.Mo51, docs.Mo52];
        foreach (var order in orders)
        {
            h.Run(CloseOrder(order, Dec(20)));
        }

        AssertBlocks(h, Dec1);
        h.StopProduction();

        h.Run(Settle(Solvent, "2026-12"));

        var notified = orders.Where(o => h.Kernel.State<CostInboxState>(InventoryM2Streams.CostInbox(Company, InventoryM2Streams.ProductionTarget(o))) is { } i && i.Counter > i.Applied).ToArray();
        Assert.NotEmpty(notified);
        var blocked = new Scan(h.Kernel.Streams()).Blockers(Dec1);
        Assert.Equal(notified.Order(StringComparer.Ordinal), blocked.Where(b => b.StartsWith(CostPending, StringComparison.Ordinal)).Select(b => b.Split(' ')[1]));
        AssertBlocks(h, Dec1, blocked);

        h.StartProduction();
        AssertBlocks(h, Dec1);
    }

    // --- F4 -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void F4_a_subcontract_invoice_difference_on_a_closed_order_blocks_the_close_until_it_is_costed_and_settled()
    {
        // [SCENARIO] F4 on MF143: the painting order is closed and settled in November; its invoice of 3 Dec is 2.50 more
        // than received, a movement row of the closed order.
        var (h, docs) = GSubHarness();
        h.Run(CloseOrder(docs.Mo1, Nov(7)));
        var receipt = GrNo(h.Run(Gr6(docs.Po6!, Nov(8), 5m)));
        h.Run(Output(docs.Mo6, Nov(8), 5m, lot: "TP-1"));
        h.Run(CloseOrder(docs.Mo6, Nov(9)));
        AssertBlocks(h, Nov1);
        AssertBlocks(h, Dec1);
        Assert.Empty(NamesOf(h, Dec1, docs.Mo6));
        h.StopProduction();

        var invoice = PiNo(h.Run(SubInvoice(receipt, Dec(3), 5m, 13.00m)));

        AssertBlocks(h, Nov1);
        AssertBlocks(h, Dec1, Cost(docs.Mo6, Dec(3)));

        // Costed by hand: the variance is pending again (F6); settled by hand: finished.
        CostNextRow(h, docs.Mo6);
        AssertBlocks(h, Dec1, Variance(docs.Mo6, Dec1));
        h.Run(SettleVariances(docs.Mo6, Dec1));
        AssertBlocks(h, Dec1);
        Assert.Empty(NamesOf(h, Dec1, docs.Mo6));

        // The credit memo of the invoice comes back to the same closed order.
        h.Run(CreditOf(invoice, Dec(4)));
        AssertBlocks(h, Dec1, Cost(docs.Mo6, Dec(4)));

        h.StartProduction();
        AssertBlocks(h, Dec1);
        Close(h, Nov1);
        Close(h, Dec1);
    }

    // --- F5 -----------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(K)]
    [InlineData(T)]
    public void F5_an_order_closed_reopened_posted_and_closed_again_blocks_exactly_while_it_is_not_costed_or_settled(string item)
    {
        // [SCENARIO] F5
        var h = NewHarness();
        h.StopProduction();
        var order = OrderNo(h.Run(CreateOrder(item, 4m, Nov(2))));
        ProductionConsumptionLine Screws(decimal quantity) => item == K ? Comp(1, quantity) : Comp(2, quantity);
        AssertBlocks(h, Nov1);
        h.Run(Release(order, Nov(2)));
        AssertBlocks(h, Nov1); // A release row carries no cost.

        h.Run(Consume(order, Nov(3), Screws(10m)));
        AssertBlocks(h, Nov1, Cost(order, Nov(3)));
        h.Run(Output(order, Nov(5), 2m, lot: item == K ? null : "T-1"));
        h.Run(CloseOrder(order, Nov(6)));
        AssertBlocks(h, Nov1, Cost(order, Nov(3)));
        h.StartProduction(); // Costed and, for the standard order, settled at once by the close.
        AssertBlocks(h, Nov1);
        Assert.Empty(NamesOf(h, Nov1, order));

        h.StopProduction();
        h.Run(ReopenOrder(order, Dec(7)));
        h.Run(Consume(order, Dec(8), Screws(5m)));
        AssertBlocks(h, Nov1);
        AssertBlocks(h, Dec1, Cost(order, Dec(7)));
        h.StartProduction();
        // Released again: a standard order's December variances wait for the month end; an actual-cost order does not block.
        string[] open = item == K ? [] : [Variance(order, Dec1)];
        AssertBlocks(h, Dec1, open);

        h.StopProduction();
        h.Run(CloseOrder(order, Dec(9)));
        AssertBlocks(h, Dec1, [Cost(order, Dec(9)), .. open]);
        h.StartProduction();
        AssertBlocks(h, Dec1);
        Assert.Empty(NamesOf(h, Dec1, order));
        Close(h, Nov1);
        Close(h, Dec1);
    }

    [Fact]
    public void F5_a_reversed_posting_blocks_until_its_reversal_is_costed()
    {
        // [SCENARIO] F5, "reversals": the reversal is a movement row of its own date.
        var h = NewHarness();
        var order = OrderNo(h.Run(CreateOrder(K, 4m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        var posting = PostingNo(h.Run(Consume(order, Nov(3), Comp(1, 10m))));
        AssertBlocks(h, Nov1);
        h.StopProduction();

        h.Run(ReversePosting(posting, Dec(2)));

        AssertBlocks(h, Nov1);
        AssertBlocks(h, Dec1, Cost(order, Dec(2)));
        h.StartProduction();
        AssertBlocks(h, Dec1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void F5_a_cancelled_order_never_blocks_and_the_close_does_not_read_it(bool workersStopped)
    {
        // [SCENARIO] F5: a released order without postings has nothing to cost, before and after its cancellation, whether or
        // not the worker ever saw its release; the cancelled order is not read. A cancelled draft likewise.
        var h = NewHarness();
        if (workersStopped)
        {
            h.Stop();
        }

        var released = OrderNo(h.Run(CreateOrder(T, 4m, Nov(2))));
        h.Run(Release(released, Nov(2)));
        var draft = OrderNo(h.Run(CreateOrder(K, 4m, Nov(2))));
        AssertBlocks(h, Nov1);

        h.Run(new CancelProductionOrder(Id(), released));
        h.Run(new CancelProductionOrder(Id(), draft));

        Assert.Equal(ProductionOrderStatus.Cancelled, Order(h.Kernel, released)!.Status);
        AssertBlocks(h, Nov1);
        Assert.Empty(NamesOf(h, Nov1, released));
        Assert.Empty(NamesOf(h, Nov1, draft));

        h.Start();
        AssertBlocks(h, Nov1);
        Assert.Empty(NamesOf(h, Nov1, released));
        Close(h, Nov1);
    }

    [Theory]
    [InlineData(K)]
    [InlineData(T)]
    public void F5_an_order_closed_reopened_and_cancelled_without_postings_blocks_until_its_rows_are_costed(string item)
    {
        // [SCENARIO] F5: the worker saw nothing of the order. Its close (6 Nov) and reopen (2 Dec) are movement rows to cost,
        // which its cancellation does not undo: cancelled, it blocks from the close row's date, then from the reopen row's,
        // and is read no more once both are costed.
        var h = NewHarness();
        h.Stop();
        var order = OrderNo(h.Run(CreateOrder(item, 4m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        h.Run(CloseOrder(order, Nov(6)));
        h.Run(ReopenOrder(order, Dec(2)));
        AssertBlocks(h, Nov1, Cost(order, Nov(6)));

        h.Run(new CancelProductionOrder(Id(), order));

        Assert.Equal(ProductionOrderStatus.Cancelled, Order(h.Kernel, order)!.Status);
        AssertBlocks(h, Nov1, Cost(order, Nov(6)));
        AssertBlocks(h, Dec1, Cost(order, Nov(6)));

        if (item == K)
        {
            CostNextRow(h, order); // the release row, which carries no cost
            AssertBlocks(h, Nov1, Cost(order, Nov(6)));
            CostNextRow(h, order); // the close row
            AssertBlocks(h, Nov1);
            AssertBlocks(h, Dec1, Cost(order, Dec(2)));
            CostNextRow(h, order); // the reopen row
        }
        else
        {
            h.Start();
        }

        AssertBlocks(h, Nov1);
        AssertBlocks(h, Dec1);
        Assert.Empty(NamesOf(h, Nov1, order));
        Assert.Empty(NamesOf(h, Dec1, order));
        h.Start();
        Close(h, Nov1);
        Close(h, Dec1);
    }

    [Fact]
    public void F8_a_closed_order_costed_only_before_515_does_not_block_and_is_not_read_after_its_next_cost_batch()
    {
        // [SCENARIO] F8: the order's cost row is the record that versions before #515 saved, up to its close row, and its
        // cost stream has no event. The record, and the inbox whose notices it has applied, are what the current code computes
        // for the same commands in a second company.
        static (ManufacturingHarness H, string Kit) ClosedKit(bool costed)
        {
            var h = NewHarness(LateCostRule(2, Nov(1)));
            if (!costed)
            {
                h.StopProduction();
            }

            var kit = GK(h).Order;
            h.Run(CloseOrder(kit, Nov(30)));
            return (h, kit);
        }

        var (today, sameKit) = ClosedKit(costed: true);
        var (h, kit) = ClosedKit(costed: false);
        Assert.Equal(sameKit, kit);
        Assert.Empty(NamesOf(today, Dec1, kit));
        AssertBlocks(h, Dec1, Cost(kit, Nov(2)));

        h.Kernel.SeedRecord(ProductionStreams.LegacyCost(Company, kit), CostOf(today.Kernel, kit)!);
        Assert.Equal((Inbox(h, kit).Counter, Inbox(h, kit).Counter), (Inbox(today, kit).Counter, Inbox(today, kit).Applied));
        h.Kernel.SeedRecord(InventoryM2Streams.CostInbox(Company, InventoryM2Streams.ProductionTarget(kit)), Inbox(today, kit));

        // Costed: it does not block. Listed: nothing has told the close's rows so, and the close reads the old record to see it.
        Assert.Null(CostOf(h.Kernel, kit));
        AssertBlocks(h, Nov1);
        AssertBlocks(h, Dec1);
        Assert.Contains(ProductionStreams.LegacyCost(Company, kit).ToString(), NamesOf(h, Dec1, kit));

        h.Run(LatePrice(h, Dec(5)));
        AssertBlocks(h, Nov1);
        AssertBlocks(h, Dec1, Cost(kit, Dec(5)));

        // The batch that applies the notice starts the order's cost stream from the old record: from then on it is not read.
        ApplyNextNotice(h, kit);
        Assert.Equal(CostOf(today.Kernel, kit)!.Position, CostOf(h.Kernel, kit)!.Position);
        AssertBlocks(h, Nov1);
        AssertBlocks(h, Dec1);
        Assert.Empty(NamesOf(h, Nov1, kit));
        Assert.Empty(NamesOf(h, Dec1, kit));

        h.StartProduction();
        Close(h, Nov1);
        Close(h, Dec1);
    }

    [Fact]
    public void F5_a_partly_run_cost_adjustment_blocks_from_the_first_row_that_is_left()
    {
        // [SCENARIO] F2 / F5: rows of November and December, costed one by one by hand on a closed order.
        var h = NewHarness();
        h.StopProduction();
        var order = OrderNo(h.Run(CreateOrder(K, 4m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        h.Run(Consume(order, Nov(10), Comp(1, 10m)));
        h.Run(Consume(order, Dec(10), Comp(1, 10m)));
        h.Run(Output(order, Dec(12), 4m));
        h.Run(CloseOrder(order, Jan(4)));
        AssertBlocks(h, Nov1, Cost(order, Nov(10)));

        var expected = new[] { Nov(10), Nov(10), Dec(10), Dec(12), Jan(4) }; // before the release row, then each cost row
        foreach (var date in expected)
        {
            AssertBlocks(h, Nov1, date <= Nov(30) ? [Cost(order, date)] : []);
            AssertBlocks(h, Dec1, date <= Dec(31) ? [Cost(order, date)] : []);
            AssertBlocks(h, Jan(1), Cost(order, date));
            CostNextRow(h, order);
        }

        AssertBlocks(h, Jan(1));
        Assert.Empty(NamesOf(h, Jan(1), order));
    }

    // --- F6 -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void F6_a_released_orders_variances_pend_settle_and_pend_again_with_every_later_cost()
    {
        // [SCENARIO] F6
        var h = NewHarness();
        var order = GMo1(h).Order;
        AssertBlocks(h, Nov1, Variance(order, Nov1));
        AssertBlocks(h, Dec1, Variance(order, Nov1));

        h.Run(SettleVariances(order, Nov1));
        AssertBlocks(h, Nov1);
        AssertBlocks(h, Dec1);

        // A later cost dated in the settled month.
        h.Run(Time(order, Nov(30), Op(20, 1m)));
        AssertBlocks(h, Nov1, Variance(order, Nov1));
        h.Run(SettleVariances(order, Nov1));
        AssertBlocks(h, Nov1);

        // And one of the next month: only December's close waits for it.
        h.Run(Time(order, Dec(3), Op(20, 1m)));
        AssertBlocks(h, Nov1);
        AssertBlocks(h, Dec1, Variance(order, Dec1));
        h.Run(SettleVariances(order, Dec1));
        AssertBlocks(h, Dec1);

        Close(h, Nov1);
        Close(h, Dec1);
    }

    [Fact]
    public void F6_a_closed_orders_variances_pend_again_when_a_late_cost_is_applied_twice_over()
    {
        // [SCENARIO] F6 after the close: settled, pending by the late price difference, settled, pending by a later charge.
        var h = NewHarness([LateCostRule(2, Nov(1)), CreateV4()]);
        var order = GMo1(h).Order;
        h.Run(CloseOrder(order, Nov(30)));
        AssertBlocks(h, Nov1);
        h.StopProduction();

        h.Run(LatePrice(h, Dec(5)));
        ApplyNextNotice(h, order);
        AssertBlocks(h, Dec1, Variance(order, Dec1));
        h.Run(SettleVariances(order, Dec1));
        AssertBlocks(h, Dec1);
        Assert.Empty(NamesOf(h, Dec1, order));

        h.Run(ChargeInvoice(V4, "V4-1", Dec(20), Movement(h.Kernel, R, Plant, 1)!.DocumentNo, 1, 10.00m));
        AssertBlocks(h, Dec1, Cost(order, Dec(20)));
        ApplyNextNotice(h, order);
        AssertBlocks(h, Dec1, Variance(order, Dec1));
        h.Run(SettleVariances(order, Dec1));

        AssertBlocks(h, Dec1);
        Assert.Empty(NamesOf(h, Dec1, order));
        Close(h, Nov1);
        Close(h, Dec1);
    }

    // --- F7 (what a posting writes) -------------------------------------------------------------------------------------------

    [Fact]
    public void F7_postings_on_different_open_orders_write_no_common_production_row()
    {
        // [SCENARIO] F7: 150 open orders, so that a shared row for up to 149 groups of orders holds two of them. Each has a
        // first posting, costed; then a time posting, and one more while the first is not costed yet. No manufacturing or
        // cost-inbox row changes with the postings of two orders, except the work center's absorption row of the month, which
        // they share today; two such postings on PostgreSQL would wait for each other and rerun.
        var h = NewHarness();
        var orders = new List<string>();
        for (var i = 0; i < 150; i++)
        {
            var order = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));
            h.Run(Release(order, Nov(2)));
            h.Run(Time(order, Nov(3), Op(20, 0.1m)));
            orders.Add(order);
        }

        h.StopProduction();
        var writers = new Dictionary<StreamId, HashSet<string>>();
        var readers = new Dictionary<StreamId, HashSet<string>>();
        var before = h.Kernel.Streams();
        foreach (var day in new[] { 4, 5 })
        {
            foreach (var order in orders)
            {
                var result = h.Run(Time(order, Nov(day), Op(20, 0.1m)));
                foreach (var read in result.Steps.SelectMany(x => x.Reads))
                {
                    (readers.TryGetValue(read.Stream, out var set) ? set : readers[read.Stream] = []).Add(order);
                }

                var after = h.Kernel.Streams();
                foreach (var (stream, snapshot) in after)
                {
                    if (!before.TryGetValue(stream, out var old) || old.Version != snapshot.Version)
                    {
                        (writers.TryGetValue(stream, out var set) ? set : writers[stream] = []).Add(order);
                    }
                }

                before = after;
            }
        }

        var shared = writers.Where(w => w.Value.Count > 1).Select(w => w.Key.Category).Distinct().Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { ProductionStreamsM2.AbsorptionCategory }, shared);

        // Nor does a posting read any other row that another order's posting writes, which would make it rerun.
        var conflicts = readers.Where(r => writers.TryGetValue(r.Key, out var by) && by.Union(r.Value).Count() > 1).Select(r => r.Key.Category).Distinct().ToArray();
        Assert.Empty(conflicts.Except([ProductionStreamsM2.AbsorptionCategory]));
    }
}
