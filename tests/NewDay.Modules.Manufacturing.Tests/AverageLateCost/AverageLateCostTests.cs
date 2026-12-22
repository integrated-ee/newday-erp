using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.AverageLateCost.AverageLateCostKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.AverageLateCost;

/// <summary>
/// #923 (docs/specs/costing.md, erratum of the decision lead, 22 Dec 2026, COST100 to COST109 and COST122): the ruling's worked cases with their
/// exact amounts, however fast costing ran.
/// </summary>
public sealed class AverageLateCostTests
{
    public static TheoryData<string> Cases => AverageLateCostKit.Cases;

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task COST100_every_worked_case_has_its_amounts_when_costing_keeps_up(string name)
    {
        // [SCENARIO] COST100.
        var x = Of(name);
        var h = NewHarness(GivensOf(name));
        var before = JournalOf(h).ToArray();

        Post(h, x.Bookings);

        AssertCase(x, before, [.. JournalOf(h)]);
        foreach (var (item, location, quantity, value) in x.Stock)
        {
            Assert.Equal((quantity, value), await PoolAsync(h.Kernel, item, location));
        }

        await AssertSettledAsync(h, [.. x.Stock.Select(s => (s.Item, s.Location))]);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task COST101_wherever_costing_stops_and_starts_again_the_amounts_are_the_same(string name)
    {
        // [SCENARIO] COST101: item costing stops before booking i and starts again after booking j, for every i and j.
        var x = Of(name);
        for (var from = 0; from < x.Bookings.Length; from++)
        {
            for (var to = from; to < x.Bookings.Length; to++)
            {
                var again = Of(name);
                var h = NewHarness(GivensOf(name));
                var before = JournalOf(h).ToArray();
                Post(h, again.Bookings[..from]);
                h.StopCosting();
                Post(h, again.Bookings[from..(to + 1)]);
                h.StartCosting();
                Post(h, again.Bookings[(to + 1)..]);

                AssertCase(x, before, [.. JournalOf(h)]);
                await AssertSettledAsync(h, [.. x.Stock.Select(s => (s.Item, s.Location))]);
            }
        }
    }

    /// <summary>Where, when the freight comes, and whether costing is behind for all of it.</summary>
    public static TheoryData<string, string, bool> ReturnCases
    {
        get
        {
            var cases = new TheoryData<string, string, bool>();
            foreach (var location in new[] { Plant, Shop })
            {
                foreach (var freight in new[] { "before the return", "before the reversal", "after the reversal" })
                {
                    cases.Add(location, freight, false);
                    cases.Add(location, freight, true);
                }
            }

            return cases;
        }
    }

    [Fact]
    public void COST102_only_goods_that_were_there_with_the_named_ones_share_the_late_cost()
    {
        // [SCENARIO] COST102: SHOP has 10 WIDGET at 8.00. 2 leave before the move of 28 Nov, 5 after it, then 5 more arrive at 8.00 and
        // 5 leave. The late 2.00 is for the 2 moved: nothing for the first issue; round(2.00 × 5 / 10) = 1.00 for the
        // second; round(1.00 × 5 / 10) = 0.50 for the third; 0.50 stays.
        var h = NewHarness([.. Widgets(), StockIn(Nov(3), Shop, RLine(W, 10m, 8.00m))]);
        var adjustment = Balance(h.Kernel, Adjustment);
        Post(
            h,
            Issue(Nov(27), 2m), Move(Plant, Shop, Nov(28), 2m), Issue(Dec(5), 5m), StockIn(Dec(6), Shop, RLine(W, 5m, 8.00m)), Issue(Dec(7), 5m));
        var after = LastSequence(h.Kernel);

        h.Run(Freight(Nov(30)));

        var issued = CaLines(h.Kernel, after).Where(l => l.Account == Adjustment).OrderBy(l => l.Date).ToArray();
        Assert.Equal([(Dec(5), Adjustment, 1.00m, null), (Dec(7), Adjustment, 0.50m, null)], issued);
        Assert.Equal((5m, 40.50m), (Position(h.Kernel, W, Shop).Quantity, StockBalance(h.Kernel, InventoryAccount, W, Shop)));

        // 12 pieces issued at 8.00 less the 5 received (40.00) against the same account, and 1.50.
        Assert.Equal((12m * 8.00m) - 40.00m + 1.50m, Balance(h.Kernel, Adjustment) - adjustment);
    }

    [Fact]
    public async Task COST103_a_late_cost_of_goods_that_are_all_gone_goes_with_them_and_later_goods_do_not_carry_it()
    {
        // [SCENARIO] COST103: 2 moved to SHOP and shipped; 3 more are received there at 8.00; then the freight. COGS gets the whole
        // 2.00 (rounded in two shipments of 1: 1.00 and 1.00), the 3 stay at 24.00. A shipment brought back in part brings its part.
        var h = NewHarness(Widgets());
        Post(
            h,
            Move(Plant, Shop, Nov(28), 2m), new CreateSalesOrder(Id(), C1, Dec(5), Shop, [new SalesOrderLineInput(W, 2m, 100.00m)]), new ReleaseSalesOrder(Id(), "SO-1"),
            new PostSalesShipment(Id(), "SO-1", Dec(5), [new SalesShipmentLineInput(1, 2m)]), StockIn(Dec(6), Shop, RLine(W, 3m, 8.00m)), Freight(Nov(30)));
        Assert.Equal((2.00m, 24.00m), (Balance(h.Kernel, Cogs, Customer(C1)), StockBalance(h.Kernel, InventoryAccount, W, Shop)));

        h.Run(new PostSalesReturnReceipt(Id(), C1, Dec(8), [new SalesReturnReceiptLineInput("SH-1", 1, 1m)]));
        Assert.Equal((1.00m, 33.00m), (Balance(h.Kernel, Cogs, Customer(C1)), StockBalance(h.Kernel, InventoryAccount, W, Shop)));

        h.Run(Issue(Dec(9), 4m));
        Assert.Equal((0m, 0m), await PoolAsync(h.Kernel, W, Shop));
        await AssertSettledAsync(h, (W, Shop), (W, Plant));
    }

    [Theory]
    [InlineData("the movement is later")]
    [InlineData("the late cost is later")]
    [InlineData("the month is closed to it")]
    public void COST104_the_share_has_the_later_date_of_the_late_cost_and_the_movement_or_the_first_day_that_accepts_it(string name)
    {
        // [SCENARIO] COST104: 1 of the 2 at SHOP issued. The 1.00 is posted on: the issue's date; the freight's date; and with November
        // soft-closed without cost.adjust while costing was behind, on 1 Dec.
        var (issued, freight, date) = name switch
        {
            "the movement is later" => (Dec(5), Nov(30), Dec(5)),
            "the late cost is later" => (Nov(29), Dec(10), Dec(10)),
            _ => (Nov(29), Nov(30), Dec(1)),
        };
        var h = NewHarness(Widgets());
        Post(h, Move(Plant, Shop, Nov(28), 2m), Issue(issued, 1m));
        var after = LastSequence(h.Kernel);
        h.StopCosting();
        h.Run(Freight(freight));
        if (name == "the month is closed to it")
        {
            h.Run(new SoftClosePeriod(Id(), Nov1, ["revaluation.post"]));
        }

        h.StartCosting();

        var lines = CaLines(h.Kernel, after);
        Assert.Equal((date, Adjustment, 1.00m, null), Assert.Single(lines, l => l.Account == Adjustment));
        Assert.Contains((date, InventoryAccount, -1.00m, W + "/" + Shop), lines);
        Assert.Equal(9.00m, StockBalance(h.Kernel, InventoryAccount, W, Shop));
    }

    [Fact]
    public async Task COST105_a_long_pass_goes_on_in_batches_of_500_lines_and_the_cost_is_pending_until_it_is_done()
    {
        // [SCENARIO] COST105: 1,200 WIDGET moved to SHOP and 1,100 issued on 3 documents of 400, 400 and 300 lines. Freight of 12.00: 0.01
        // a piece. By hand: no batch changes more than 500 lines, cost.adjust is simulated and executed alike, SHOP is
        // pending between them, and at the end the issues have 11.00.
        var h = NewHarness(
            CreateV4(), LateCostRule(2, Nov(1)), Po(V1, Nov(2), Plant, PoLine(W, 1200m, 8.00m)), IssuePo("PO-4"), Receive("PO-4", Nov(2), RcLine(1, 1200m)),
            Move(Plant, Shop, Nov(28), 1200m));
        foreach (var lines in new[] { 400, 400, 300 })
        {
            h.Run(StockOut(Dec(5), Shop, [.. Enumerable.Repeat(ILine(W, 1m), lines)]));
        }

        var adjustment = Balance(h.Kernel, Adjustment);
        h.StopCosting();
        h.Run(Freight(Nov(30), amount: 12.00m));
        h.Run(new AdjustCost(Id(), W, Plant));
        var batches = new List<int>();
        while ((await All<CostPendingRow>(h.Kernel, InventoryReadNames.CostPending)).Any(p => p.LocationCode == Shop))
        {
            Assert.True(batches.Count < 10, "The pass does not end.");
            var applied = Assert.Single(Emitted<CostApplied>(h.RunSimulated(new AdjustCost(Id(), W, Shop))));
            batches.Add(applied.Shares.Count);
        }

        Assert.All(batches, n => Assert.InRange(n, 0, 500));
        Assert.True(batches.Count >= 3, $"1,100 lines need at least 3 batches, not {batches.Count}.");
        Assert.Equal(1100, batches.Sum());
        Assert.Equal(11.00m, Balance(h.Kernel, Adjustment) - adjustment);
        Assert.Equal((100m, 801.00m), await PoolAsync(h.Kernel, W, Shop));
        h.StartCosting();
        await AssertSettledAsync(h, (W, Shop), (W, Plant));
    }

    [Fact]
    public async Task COST106_the_CA_line_names_the_freight_and_the_transfer_it_came_through()
    {
        // [SCENARIO] COST106: case 1. As for a FIFO item, the 1.00 on the issue is explained by the transfer (ST-3), the issue (ST-4) and
        // the freight invoice.
        var h = NewHarness(Widgets());
        Post(h, Move(Plant, Shop, Nov(28), 2m), Issue(Dec(5), 1m));
        var after = LastSequence(h.Kernel);
        var invoice = No(h.Run(Freight(Nov(30))), PiSeries);
        var entry = Assert.Single(CaEntries(h.Kernel), e => e.Sequence > after && e.Entry.Lines.Any(l => l.Ledger is null && l.Account == Adjustment));
        var index = entry.Entry.Lines.Select((l, i) => (l, i)).Single(x => x.l.Ledger is null && x.l.Account == Adjustment).i;

        var explanation = await h.Kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new JournalLineTarget(entry.Sequence, index)), Ct);

        var text = Json(Assert.Single(Assert.Single(explanation!.Entries).Lines).Facts);
        Assert.Contains("ST-3", text, StringComparison.Ordinal);
        Assert.Contains("ST-4", text, StringComparison.Ordinal);
        Assert.Contains(invoice, text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, 125.00)]
    [InlineData(true, 127.50)]
    public void COST107_at_the_receipts_own_location_the_order_of_the_bookings_still_counts_and_the_speed_does_not(bool freightFirst, double stock)
    {
        // [SCENARIO] COST107 (decision 26, unchanged): PLANT has 10 WIDGET at 8.00, receives 10 more and issues 5. Freight 10.00 on the
        // second receipt: 125.00 in stock when booked after the issue, 127.50 before it.
        foreach (var behind in new[] { false, true })
        {
            var h = NewHarness(CreateV4(), LateCostRule(2, Nov(1)), StockIn(Nov(2), Plant, RLine(W, 10m, 8.00m)), Po(V1, Nov(3), Plant, PoLine(W, 10m, 8.00m)), IssuePo("PO-4"));
            if (behind)
            {
                h.StopCosting();
            }

            h.Run(Receive("PO-4", Nov(3), RcLine(1, 10m)));
            Command[] bookings = freightFirst ? [Freight(Nov(4)), Issue(Nov(5), 5m, Plant)] : [Issue(Nov(5), 5m, Plant), Freight(Nov(6))];
            Post(h, bookings);
            h.StartCosting();
            Assert.Equal((decimal)stock, StockBalance(h.Kernel, InventoryAccount, W, Plant));
        }
    }

    [Theory]
    [InlineData(true, 49.00, 89.00)]
    [InlineData(false, 48.00, 90.00)]
    public async Task COST107_a_transfer_sent_back_after_other_goods_left_counts_the_order_of_the_bookings_and_not_the_speed(bool freightFirst, double issued, double plant)
    {
        // [SCENARIO] COST107: SHOP has 10 WIDGET at 8.00, gets 2 and issues 6, then the 2 go back. With the freight first, the issue took
        // round(2.00 × 6 / 12) = 1.00 and the 2 take back the 1.00 that is left. Afterwards, all 10.00 is for the 10 pieces at PLANT.
        Command[] back = [Undo("ST-4", Dec(8))];
        foreach (var from in new[] { 0, 1, 2, 3, 4 })
        {
            var h = NewHarness([.. Widgets(), StockIn(Nov(3), Shop, RLine(W, 10m, 8.00m))]);
            var adjustment = Balance(h.Kernel, Adjustment);
            Command[] bookings = [Move(Plant, Shop, Nov(28), 2m), Issue(Dec(5), 6m), .. freightFirst ? [Freight(Nov(30)), .. back] : (Command[])[.. back, Freight(Nov(30))]];
            Post(h, bookings[..from]);
            h.StopCosting();
            Post(h, bookings[from..]);
            h.StartCosting();

            Assert.Equal(
                ((decimal)issued, (decimal)plant, 32.00m),
                (Balance(h.Kernel, Adjustment) - adjustment, StockBalance(h.Kernel, InventoryAccount, W, Plant), StockBalance(h.Kernel, InventoryAccount, W, Shop)));
            await AssertSettledAsync(h, (W, Plant), (W, Shop));
        }
    }

    [Theory]
    [MemberData(nameof(ReturnCases))]
    public async Task COST109_a_return_reversed_as_the_last_goods_in_stock_gives_its_share_back_to_cost_of_goods_sold(string location, string freight, bool behind)
    {
        // [SCENARIO] COST109 (#929). PLANT: 4 of the 10 shipped, 6 issued, 1 returned, the return reversed: the freight is 4.00 for the
        // shipment and 6.00 for the issue. SHOP: 3 moved there, 2 shipped, 1 issued, 1 returned, the return reversed: 2.00 and 1.00.
        var (move, shipped, issued) = location == Plant ? ((Command[])[], 4m, 6m) : ([Move(Plant, Shop, Nov(28), 3m)], 2m, 1m);
        Command[] At(string when) => freight == when ? [Freight(Dec(9))] : [];
        var h = NewHarness(Widgets());
        var adjustment = Balance(h.Kernel, Adjustment);
        if (behind)
        {
            h.StopCosting();
        }

        Post(
            h,
            [
                .. move, new CreateSalesOrder(Id(), C1, Dec(5), location, [new SalesOrderLineInput(W, shipped, 100.00m)]), new ReleaseSalesOrder(Id(), "SO-1"),
                new PostSalesShipment(Id(), "SO-1", Dec(5), [new SalesShipmentLineInput(1, shipped)]), Issue(Dec(6), issued, location), .. At("before the return"),
                new PostSalesReturnReceipt(Id(), C1, Dec(9), [new SalesReturnReceiptLineInput("SH-1", 1, 1m)]), .. At("before the reversal"),
                new ReverseSalesReturnReceipt(Id(), "SRT-1", Dec(9)), .. At("after the reversal"),
            ]);
        h.StartCosting();

        Assert.Equal(
            (shipped * 1.00m, issued * 9.00m, 0m, location == Plant ? 0m : 63.00m),
            (Balance(h.Kernel, Cogs, Customer(C1)), Balance(h.Kernel, Adjustment) - adjustment, StockBalance(h.Kernel, InventoryAccount, W, location),
                StockBalance(h.Kernel, InventoryAccount, W, Plant)));
        await AssertSettledAsync(h, (W, Plant), (W, Shop));
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task COST122_a_method_change_between_the_movement_and_the_late_cost_or_the_reversal_changes_no_amount(bool andBack, bool freightFirst, bool issueReversed)
    {
        // [SCENARIO] COST122: case 1 (and case 6), WIDGET made FIFO on 10 Dec after the freight, or made FIFO and average again before or
        // after it. A freight that comes after the change to FIFO, for a receipt before it, is not decided.
        var h = NewHarness(Widgets());
        var adjustment = Balance(h.Kernel, Adjustment);
        var change = new ChangeCostingMethod(Id(), W, Dec(10), CostingMethod.Fifo);
        Post(
            h,
            [
                Move(Plant, Shop, Nov(28), 2m), Issue(Dec(5), 1m), .. freightFirst ? [Freight(Nov(30))] : (Command[])[],
                change, .. andBack ? [new ReverseCostingMethodChange(Id(), W, Dec(10))] : (Command[])[],
                .. freightFirst ? (Command[])[] : [Freight(Dec(11))], .. issueReversed ? [Undo("ST-4", Dec(12))] : (Command[])[],
            ]);

        Assert.Equal(
            (issueReversed ? 0m : 9.00m, 72.00m, issueReversed ? 18.00m : 9.00m),
            (Balance(h.Kernel, Adjustment) - adjustment, StockBalance(h.Kernel, InventoryAccount, W, Plant), StockBalance(h.Kernel, InventoryAccount, W, Shop)));
        await AssertSettledAsync(h, (W, Plant), (W, Shop));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task COST123_goods_that_come_back_after_a_change_to_FIFO_are_a_layer_of_their_own(bool behind)
    {
        // [SCENARIO] COST123: 10 WIDGET at 8.00 at PLANT, changed to FIFO; 3 issued, and the issue reversed. The 3 follow the issue's
        // actual cost as a new layer: 7 at 56.00 and 3 at 24.00, together what the stock account holds.
        var h = NewHarness(Widgets());
        if (behind)
        {
            h.StopCosting();
        }

        h.Run(new ChangeCostingMethod(Id(), W, Dec(1), CostingMethod.Fifo));
        h.Run(Undo(No(h.Run(Issue(Dec(5), 3m, Plant)), "ST"), Dec(8)));
        h.StartCosting();

        Assert.Equal([(7m, 56.00m, 0m), (3m, 24.00m, 0m)], (await LayersAsync(h.Kernel, W, Plant)).Select(l => (l.QuantityLeft, l.ValueLeft, l.LaterCostsLeft ?? 0m)));
        Assert.Equal((10m, 80.00m), await PoolAsync(h.Kernel, W, Plant));
        await AssertSettledAsync(h, (W, Plant));
    }
}
