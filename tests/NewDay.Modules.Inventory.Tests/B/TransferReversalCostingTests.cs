using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory.Tests.A2;
using static NewDay.Modules.Inventory.Tests.B.CostingTestData;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// docs/specs/costing.md §5 Transfers and reversals (COST40–COST49; COST47 is in <see cref="FifoCostingTests"/>): the
/// cross-stream <c>follows</c>, the source-pending guard, the dependants' wake-up, <c>fixed</c> lines taking their own
/// layer first, and reversals within one batch.
/// </summary>
public sealed class TransferReversalCostingTests
{
    private static CostingHarness Cost40() => NewCosting([.. G40Main(), TransferF(Nov(4))]);

    [Fact]
    public void COST40_the_transfer_out_takes_the_oldest_layers_and_the_transfer_in_follows_it_without_an_entry()
    {
        // [SCENARIO] COST40
        var costing = Cost40();
        var kernel = costing.Kernel;

        var main = AppliedAt(kernel, F, Main, 3);
        var outLine = LineOf(main, 3);
        Assert.Equal((StockValuation.Outbound, 37.50m, 35.00m, 2.50m), (outLine.Kind, outLine.Provisional, outLine.Actual, outLine.Adjustment));
        Assert.Equal(new[] { (1L, 1, 10m, 20.00m), (2L, 1, 5m, 15.00m) }, Takes(outLine));
        Assert.Equal(new[] { new StockStreamRef(F, Shop) }, main.Dependants);
        Assert.Equal("CA-1", main.DocumentNo);

        var ca1 = Ca(kernel, "CA-1");
        Assert.Equal(Nov(4), ca1.PostingDate);
        AssertLines(ca1, L(InventoryAccount, 2.50m, F, Main), L(InventoryAccount, -2.50m, F, Shop));

        var shop = AppliedAt(kernel, F, Shop, 1);
        var inLine = LineOf(shop, 1);
        Assert.Equal((StockValuation.Follows, 37.50m, 35.00m, -2.50m), (inLine.Kind, inLine.Provisional, inLine.Actual, inLine.Adjustment));
        Assert.Null(shop.DocumentNo);
        Assert.Single(CaEntries(kernel));

        Assert.Equal(new[] { (1L, 1, 15m, 35.00m) }, Layers(costing.Cost(F, Shop)));
        Assert.Equal(new[] { (2L, 1, 5m, 15.00m) }, Layers(costing.Cost(F, Main)));
        Assert.Equal((15.00m, 35.00m), (costing.ValueOnHand(F, Main), costing.ValueOnHand(F, Shop)));
        Assert.Equal((15.00m, 35.00m), (costing.StockBalance(F, Main), costing.StockBalance(F, Shop)));
        Assert.Equal((2.50m, -2.50m), (costing.Cost(F, Main)!.AdjustmentTotal, costing.Cost(F, Shop)!.AdjustmentTotal));
    }

    [Fact]
    public void COST41_the_destination_waits_for_its_source_and_the_sources_cost_applied_wakes_it()
    {
        // [SCENARIO] COST41
        var costing = NewCosting();
        costing.Stop();
        foreach (var command in (Command[])[.. G40Main(), TransferF(Nov(4))])
        {
            costing.Run(command);
        }

        var result = RefuseCost(costing, Adjust(F, Shop));

        var error = Error(result, "cost.source-pending", "itemNo");
        Assert.Equal((F, Main, "3"), (Arg(error, "item"), Arg(error, "location"), Arg(error, "version")));
        Assert.Equal("cost.adjust", error.Suggestion?.Command);

        // The worker has seen none of the postings; only MAIN's cost.applied can wake SHOP.
        costing.SkipBacklog();
        costing.Start();
        costing.Run(Adjust(F, Main));

        Assert.Equal(3L, costing.Position(F, Main));
        Assert.Equal(1L, costing.Position(F, Shop));
        Assert.Contains(costing.Attempts, a => a.LocationCode == Shop && a.Outcome == CostBatchOutcome.Committed);
        Assert.Equal(1, costing.Kernel.Audit.Count(a => a.CommandName == "cost.adjust" && a.Actor != WorkerActor));
        Assert.Equal(new[] { (1L, 1, 15m, 35.00m) }, Layers(costing.Cost(F, Shop)));
    }

    [Fact]
    public void COST41_the_worker_meeting_a_pending_source_stops_without_a_from_greater_than_to()
    {
        // The worker's view of COST41: SHOP's event arrives before MAIN is costed.
        var costing = NewCosting();
        costing.Stop();
        foreach (var command in (Command[])[.. G40Main(), TransferF(Nov(4))])
        {
            costing.Run(command);
        }

        costing.Start();

        Assert.False(costing.Pending(F, Main));
        Assert.False(costing.Pending(F, Shop));
        Assert.All(costing.Attempts.Where(a => a.Outcome == CostBatchOutcome.SourcePending), a => Assert.Equal(Shop, a.LocationCode));
    }

    [Fact]
    public void COST42_a_batch_ends_early_before_a_transfer_in_whose_source_is_not_costed()
    {
        // [SCENARIO] COST42
        var costing = NewCosting();
        costing.Stop();
        foreach (var command in (Command[])[.. G40Main(), Receipt(Nov(2), Shop, RLine(F, 5m, 4.00m)), TransferF(Nov(4))])
        {
            costing.Run(command);
        }

        costing.Run(Adjust(F, Shop));

        Assert.Equal(new[] { (1L, 1L) }, Batches(costing.Kernel, F, Shop));
        Assert.True(costing.Pending(F, Shop));
        Assert.Equal(2L, costing.Version(F, Shop));
    }

    [Fact]
    public void COST42_on_one_date_the_batch_still_ends_before_the_transfer_in()
    {
        // [SCENARIO] COST42 where the date does not end the batch: the receipt and the transfer-in share 4 Nov.
        var costing = NewCosting();
        costing.Stop();
        foreach (var command in (Command[])[.. G40Main(), Receipt(Nov(4), Shop, RLine(F, 5m, 4.00m)), TransferF(Nov(4))])
        {
            costing.Run(command);
        }

        costing.Run(Adjust(F, Shop));

        var applied = Assert.Single(Applied(costing.Kernel, F, Shop));
        Assert.Equal((1L, 1L), (applied.FromVersion, applied.ToVersion));
        Assert.True(costing.Pending(F, Shop));
        Assert.Null(costing.CostRow(F, Shop, 2));
    }

    [Fact]
    public void COST43_reversing_an_untouched_receipt_takes_its_own_layer_with_no_adjustment()
    {
        // [SCENARIO] COST43
        var costing = NewCosting(G10());
        var entries = costing.Kernel.Journal.Count;

        var reversal = costing.Run(Reverse("ST-1", Nov(5)));

        AssertLines(reversal.JournalEntries.Single(), L(InventoryAccount, -20.00m, F, Shop), L(Adjustment, 20.00m));
        var line = LineOf(AppliedAt(costing.Kernel, F, Shop, 3), 3);
        Assert.Equal((StockValuation.Fixed, 20.00m, 20.00m, 0.00m), (line.Kind, line.Provisional, line.Actual, line.Adjustment));
        Assert.Equal(new[] { (1L, 1, 10m, 20.00m) }, Takes(line));
        Assert.Equal(new[] { (2L, 1, 10m, 30.00m) }, Layers(costing.Cost(F, Shop)));
        Assert.Equal(entries + 1, costing.Kernel.Journal.Count);
        Assert.Empty(CaEntries(costing.Kernel));
    }

    [Fact]
    public void COST44_a_fixed_line_empties_its_own_layer_first_then_the_oldest_and_the_difference_goes_to_the_adjustment_account()
    {
        // [SCENARIO] COST44
        var costing = NewCosting([.. G10(), IssueF(Nov(4), 5m)]);
        Assert.Equal(2.50m, Ca(costing.Kernel, "CA-1").Lines.Single(l => l.Account == InventoryAccount).Amount.Amount);

        var reversal = costing.Run(Reverse("ST-1", Nov(5)));

        AssertLines(reversal.JournalEntries.Single(), L(InventoryAccount, -20.00m, F, Shop), L(Adjustment, 20.00m));
        var line = LineOf(AppliedAt(costing.Kernel, F, Shop, 4), 4);
        Assert.Equal((StockValuation.Fixed, 20.00m, 25.00m, -5.00m), (line.Kind, line.Provisional, line.Actual, line.Adjustment));
        Assert.Equal(new[] { (1L, 1, 5m, 10.00m), (2L, 1, 5m, 15.00m) }, Takes(line));

        var ca2 = Ca(costing.Kernel, "CA-2");
        Assert.Equal(Nov(5), ca2.PostingDate);
        AssertLines(ca2, L(InventoryAccount, -5.00m, F, Shop), L(Adjustment, 5.00m));
        Assert.Equal((17.50m, -2.50m), (costing.Stock(F, Shop)!.Value, costing.Cost(F, Shop)!.AdjustmentTotal));
        Assert.Equal(new[] { (2L, 1, 5m, 15.00m) }, Layers(costing.Cost(F, Shop)));
        Assert.Equal(15.00m, costing.StockBalance(F, Shop));
    }

    [Fact]
    public void COST44_the_fixed_lines_difference_goes_to_the_adjustment_account_even_when_the_receipts_offset_was_another()
    {
        // [SCENARIO] COST44 / the offset table: a fixed line reversing a stated line adjusts against the item's adjustment
        // account, not the receipt's offset (here 2900), which the reversal already reversed at the original value.
        var costing = NewCosting(
            Receipt(Nov(2), Shop, RLine(F, 10m, 2.00m, offset: OpeningBalances)),
            G10St2(),
            IssueF(Nov(4), 5m));

        costing.Run(Reverse("ST-1", Nov(5)));

        AssertLines(Ca(costing.Kernel, "CA-2"), L(InventoryAccount, -5.00m, F, Shop), L(Adjustment, 5.00m));
        Assert.Equal(0.00m, NetOf(costing.Kernel, OpeningBalances, "ST-1", "CA-1", "CA-2"));
    }

    [Fact]
    public void COST45_an_issue_reversal_follows_the_issue_and_opens_a_layer_at_its_actual_cost()
    {
        // [SCENARIO] COST45
        var costing = NewCosting([.. G10(), IssueF(Nov(4), 15m)]);

        costing.Run(Reverse("ST-3", Nov(5)));

        var line = LineOf(AppliedAt(costing.Kernel, F, Shop, 4), 4);
        Assert.Equal((StockValuation.Follows, 37.50m, 35.00m, -2.50m), (line.Kind, line.Provisional, line.Actual, line.Adjustment));
        var ca2 = Ca(costing.Kernel, "CA-2");
        Assert.Equal(Nov(5), ca2.PostingDate);
        AssertLines(ca2, L(InventoryAccount, -2.50m, F, Shop), L(Adjustment, 2.50m));
        Assert.Equal(new[] { (2L, 1, 5m, 15.00m), (4L, 1, 15m, 35.00m) }, Layers(costing.Cost(F, Shop)));
        Assert.Equal(0.00m, NetOf(costing.Kernel, Adjustment, "ST-3", "CA-1", "CA-2"));
        Assert.Equal((50.00m, 50.00m), (costing.ValueOnHand(F, Shop), costing.StockBalance(F, Shop)));
    }

    [Fact]
    public void COST46_an_issue_and_its_reversal_in_one_batch_cancel_and_leave_no_entry_and_no_number()
    {
        // [SCENARIO] COST46
        var costing = NewCosting(G10());
        costing.Stop();
        costing.Run(IssueF(Nov(4), 15m));
        costing.Run(Reverse("ST-3", Nov(4)));

        costing.Start();

        var applied = AppliedAt(costing.Kernel, F, Shop, 3);
        Assert.Equal((3L, 4L), (applied.FromVersion, applied.ToVersion));
        Assert.Equal((2.50m, -2.50m), (LineOf(applied, 3).Adjustment, LineOf(applied, 4).Adjustment));
        Assert.Null(applied.DocumentNo);
        Assert.Null(applied.EntryDate);
        Assert.Empty(CaEntries(costing.Kernel));
        Assert.Equal(0, costing.Kernel.LastSequence(Company, CaSeries));
        Assert.Equal(new[] { (2L, 1, 5m, 15.00m), (4L, 1, 15m, 35.00m) }, Layers(costing.Cost(F, Shop)));
    }

    [Fact]
    public void COST46_lines_that_net_to_zero_on_one_offset_group_drop_but_other_groups_stay()
    {
        // The grouping rule: an issue and its reversal cancel on 4000, while another issue on 4100 keeps its line.
        var costing = NewCosting(G10());
        costing.Stop();
        costing.Run(IssueF(Nov(4), 15m));
        costing.Run(Reverse("ST-3", Nov(4)));
        costing.Run(IssueF(Nov(4), 12m, OtherExpense));

        costing.Start();

        var ca1 = Ca(costing.Kernel, "CA-1");
        Assert.DoesNotContain(ca1.Lines, l => l.Account == Adjustment);
        Assert.Single(ca1.Lines, l => l.Account == OtherExpense);
        Assert.Single(CaEntries(costing.Kernel));
    }

    [Fact]
    public void COST48_a_bin_move_is_costed_as_two_lines_without_value_and_cost_is_pending_until_then()
    {
        // [SCENARIO] COST48
        var costing = NewCosting(Receipt(Nov(2), Main, RLine(W, 10m, 12.50m, A01)));
        costing.Stop();
        costing.Run(InventoryA2TestData.Move(Nov(3), Main, InventoryA2TestData.MLine(W, 4m, A01, A02)));
        Assert.True(costing.Pending(W, Main));

        costing.Start();

        var applied = AppliedAt(costing.Kernel, W, Main, 2);
        Assert.Equal((2L, 2L), (applied.FromVersion, applied.ToVersion));
        Assert.Equal(2, applied.Lines.Count);
        Assert.All(applied.Lines, l => Assert.Equal((0m, 0m, 0m), (l.Provisional, l.Actual, l.Adjustment)));
        Assert.NotNull(costing.CostRow(W, Main, 2, 1));
        Assert.NotNull(costing.CostRow(W, Main, 2, 2));
        Assert.Equal(2L, costing.Position(W, Main));
        Assert.False(costing.Pending(W, Main));
        Assert.Empty(CaEntries(costing.Kernel));
        Assert.Equal((10m, 125.00m), (costing.Cost(W, Main)!.PoolQuantity, costing.Cost(W, Main)!.PoolValue));
    }

    [Fact]
    public void COST49_reversing_a_transfer_takes_the_destinations_own_layer_and_the_source_follows_it()
    {
        // [SCENARIO] COST49
        var costing = Cost40();

        var reversal = costing.Run(Reverse("ST-3", Nov(5)));

        AssertLines(reversal.JournalEntries.Single(), L(InventoryAccount, 37.50m, F, Main), L(InventoryAccount, -37.50m, F, Shop));

        var shop = AppliedAt(costing.Kernel, F, Shop, 2);
        var shopLine = LineOf(shop, 2);
        Assert.Equal((StockValuation.Fixed, 37.50m, 35.00m, 2.50m), (shopLine.Kind, shopLine.Provisional, shopLine.Actual, shopLine.Adjustment));
        Assert.Equal(new[] { (1L, 1, 15m, 35.00m) }, Takes(shopLine));
        Assert.Equal(new[] { new StockStreamRef(F, Main) }, shop.Dependants);
        var ca2 = Ca(costing.Kernel, "CA-2");
        Assert.Equal(Nov(5), ca2.PostingDate);
        AssertLines(ca2, L(InventoryAccount, 2.50m, F, Shop), L(InventoryAccount, -2.50m, F, Main));

        var main = AppliedAt(costing.Kernel, F, Main, 4);
        var mainLine = LineOf(main, 4);
        Assert.Equal((StockValuation.Follows, 37.50m, 35.00m, -2.50m), (mainLine.Kind, mainLine.Provisional, mainLine.Actual, mainLine.Adjustment));
        Assert.Null(main.DocumentNo);
        Assert.Equal(2, CaEntries(costing.Kernel).Length);

        Assert.Equal((0m, 0.00m), (costing.Stock(F, Shop)!.Quantity, costing.ValueOnHand(F, Shop)));
        Assert.Empty(costing.Cost(F, Shop)!.Layers);
        Assert.Equal((50.00m, 0.00m), (costing.Stock(F, Main)!.Value, costing.Cost(F, Main)!.AdjustmentTotal));
        Assert.Equal(new[] { (2L, 1, 5m, 15.00m), (4L, 1, 15m, 35.00m) }, Layers(costing.Cost(F, Main)));
        Assert.Equal((50.00m, 0.00m), (costing.StockBalance(F, Main), costing.StockBalance(F, Shop)));
    }
}
