using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.AverageLateCost.AverageLateCostKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.MethodChangeLateCost.MethodChangeKit;
using static NewDay.Modules.Manufacturing.Tests.MethodChangeLateCost.MethodChangeOracle;

namespace NewDay.Modules.Manufacturing.Tests.MethodChangeLateCost;

/// <summary>
/// #932 (docs/specs/costing.md, erratum of the decision lead, 22 Dec 2026, COST124 to COST134): a late cost that is booked after an
/// average item became FIFO, for goods received before.
/// </summary>
public sealed class MethodChangeTests
{
    public static TheoryData<string> Cases => [.. MethodChangeKit.Names];

    private static (string, string)[] Places(Case x) => [.. x.Stock.Select(s => (s.Item, s.Location))];

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task COST124_every_worked_case_has_its_amounts_when_costing_keeps_up(string name)
    {
        // [SCENARIO] COST124.
        var x = MethodChangeKit.Of(name);
        var h = MethodChangeKit.Books(MethodChangeKit.GivensOf(name));
        var before = JournalOf(h).ToArray();

        Post(h, x.Bookings);

        AssertCase(x, before, [.. JournalOf(h)]);
        foreach (var (item, location, quantity, value) in x.Stock)
        {
            Assert.Equal((quantity, value), await PoolAsync(h.Kernel, item, location));
        }

        await AssertSettledAsync(h, Places(x));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task COST125_wherever_costing_stops_and_starts_again_the_amounts_are_the_same(string name)
    {
        // [SCENARIO] COST125: item costing stops before booking i and starts again after booking j. The change itself needs settled costs.
        var x = MethodChangeKit.Of(name);
        var change = Array.FindIndex(x.Bookings, b => b is ChangeCostingMethod);
        for (var from = 0; from < x.Bookings.Length; from++)
        {
            for (var to = from; to < x.Bookings.Length; to++)
            {
                if (from <= change && to >= change)
                {
                    continue;
                }

                var again = MethodChangeKit.Of(name);
                var h = MethodChangeKit.Books(MethodChangeKit.GivensOf(name));
                var before = JournalOf(h).ToArray();
                Post(h, again.Bookings[..from]);
                h.StopCosting();
                Post(h, again.Bookings[from..(to + 1)]);
                h.StartCosting();
                Post(h, again.Bookings[(to + 1)..]);

                AssertCase(x, before, [.. JournalOf(h)]);
                await AssertSettledAsync(h, Places(x));
            }
        }
    }

    [Fact]
    public async Task COST126_case_8_has_two_layers_and_goods_that_come_back_bring_their_part_with_them()
    {
        // [SCENARIO] COST126, case 8: 6 pieces at 54.00 in the layer of the change, 4 at 36.00 in the layer of the reversal.
        foreach (var name in new[] { "8 issue reversed, then freight", "8 freight, then issue reversed" })
        {
            var h = MethodChangeKit.Books([.. MethodChangeKit.GivensOf(name), .. MethodChangeKit.Of(name).Bookings]);
            Assert.Equal([(6m, 54.00m), (4m, 36.00m)], (await LayersAsync(h.Kernel, W, Plant)).Select(l => (l.QuantityLeft, l.ValueLeft + (l.LaterCostsLeft ?? 0m))));
        }
    }

    [Fact]
    public void COST126_case_7_gives_the_takings_before_the_change_theirs_first_and_then_the_layer_by_quantity()
    {
        // [SCENARIO] COST126, case 7: 5.00 for the 5 issued before the change, 1.67 for the 5 of the layer's 15 issued after it.
        const string name = "7 other stock, issued before and after";
        var h = MethodChangeKit.Books(MethodChangeKit.GivensOf(name));
        var bookings = MethodChangeKit.Of(name).Bookings;
        Post(h, bookings[..^1]);
        var after = LastSequence(h.Kernel);
        Post(h, bookings[^1..]);
        Assert.Equal([1.67m, 5.00m], CaLines(h.Kernel, after).Where(l => l.Account == Adjustment).Select(l => l.Amount).Order());
    }

    // --- every way out, and back ---------------------------------------------------------------------------------------------------

    public static TheoryData<string, string, bool, OpeningValueBasis> WaysOut => new(
        from way in Ways
        from location in new[] { Plant, Shop }
        where way != "purchase return" || location == Plant
        from before in new[] { true, false }
        from basis in new[] { OpeningValueBasis.Carrying, OpeningValueBasis.Fifo }
        select (way, location, before, basis));

    [Theory]
    [MemberData(nameof(WaysOut))]
    public async Task COST127_goods_taken_out_in_any_way_before_or_after_the_change_take_their_part_and_bring_it_back(string way, string location, bool before, OpeningValueBasis basis)
    {
        // [SCENARIO] COST127: 10 WIDGET at 8.00 at PLANT, or 5 of them moved to SHOP; 2 of those taken out before the change of 1 Jan or
        // after it; then freight of 10.00. Every piece costs 9.00, wherever it is. Then they come back, and the balances are those of a
        // company that never took them.
        var move = location == Shop ? (Command[])[Move(Plant, Shop, Dec(1), 5m)] : [];
        var onHand = location == Shop ? 5m : 10m;
        Command[] start = [.. Widgets(), .. OrderAtPlant(), .. move];
        var h = MethodChangeKit.Books(start);
        var journal = JournalOf(h).ToArray();
        ExecutionResult? taken = null;
        void Taking(DateOnly date)
        {
            foreach (var command in Take(way, location, onHand, 2m, date))
            {
                taken = h.Run(command);
            }
        }

        if (before)
        {
            Taking(Dec(5));
        }

        h.Run(ToFifo(Jan1, basis));
        if (!before)
        {
            Taking(Jan(2));
        }

        h.Run(Freight(Jan(5)));

        Assert.Equal((onHand - 2m) * 9.00m, StockBalance(h.Kernel, InventoryAccount, W, location));
        if (location == Shop)
        {
            Assert.Equal(45.00m, StockBalance(h.Kernel, InventoryAccount, W, Plant));
        }

        if (CostOf(way, [.. JournalOf(h)], journal) is { } cost)
        {
            Assert.Equal(18.00m, cost);
            Assert.Equal(Sum(journal, PriceDifference), Balance(h.Kernel, PriceDifference));
        }

        h.Run(Back(way, taken!, Jan(8)));

        Assert.Equal(onHand * 9.00m, StockBalance(h.Kernel, InventoryAccount, W, location));
        var never = MethodChangeKit.Books([.. Widgets(), .. OrderAtPlant(), .. location == Shop ? (Command[])[Move(Plant, Shop, Dec(1), 5m)] : [], ToFifo(Jan1, basis), Freight(Jan(5))]);
        Assert.Equal(Balances(JournalOf(never)), Balances(JournalOf(h)));
        await AssertSettledAsync(h, (W, Plant), (W, Shop), (W, Store));
    }

    // --- several late costs --------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task COST128_several_late_costs_before_and_after_the_change_each_reach_every_piece(bool behind)
    {
        // [SCENARIO] COST128: 2 at SHOP, 1 issued there. Freight 10.00 before the change; after it freight 5.00, the goods invoice 10.00
        // higher, and the first freight credited. Each piece: 8.00 + 1.00 + 0.50 + 1.00 − 1.00.
        var h = MethodChangeKit.Books(Widgets());
        var (adjustment, difference) = (Balance(h.Kernel, Adjustment), Balance(h.Kernel, PriceDifference));
        Post(h, Move(Plant, Shop, Nov(28), 2m), Issue(Nov(28), 1m), Freight(Nov(28)), ToFifo(Nov(29)));
        if (behind)
        {
            h.StopCosting();
        }

        Post(h, Freight(Dec(5), "F-2", 5.00m), PriceDifferenceOf10(Dec(6)), FreightCredit(Dec(7)));
        h.StartCosting();

        Assert.Equal(
            (76.00m, 9.50m, 9.50m, 0m),
            (StockBalance(h.Kernel, InventoryAccount, W, Plant), StockBalance(h.Kernel, InventoryAccount, W, Shop), Balance(h.Kernel, Adjustment) - adjustment, Balance(h.Kernel, PriceDifference) - difference));
        await AssertSettledAsync(h, (W, Plant), (W, Shop));
    }

    [Fact]
    public async Task COST128_a_layer_of_the_change_moved_on_again_and_again_passes_its_part_on()
    {
        // [SCENARIO] COST128: 4 to SHOP before the change, 3 of them to STORE after it, 2 of those issued. Then the freight, twice.
        var h = MethodChangeKit.Books(Widgets());
        var adjustment = Balance(h.Kernel, Adjustment);
        Post(
            h,
            Move(Plant, Shop, Nov(28), 4m), ToFifo(Nov(29)), Move(Shop, Store, Nov(30), 3m), Issue(Dec(1), 2m, Store), Freight(Dec(5)), Freight(Dec(6), "F-2"));

        Assert.Equal(
            (60.00m, 10.00m, 10.00m, 20.00m),
            (StockBalance(h.Kernel, InventoryAccount, W, Plant), StockBalance(h.Kernel, InventoryAccount, W, Shop), StockBalance(h.Kernel, InventoryAccount, W, Store), Balance(h.Kernel, Adjustment) - adjustment));
        await AssertSettledAsync(h, (W, Plant), (W, Shop), (W, Store));
    }

    // --- the change reversed -------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false, OpeningValueBasis.Carrying)]
    [InlineData(true, OpeningValueBasis.Carrying)]
    [InlineData(false, OpeningValueBasis.Fifo)]
    [InlineData(true, OpeningValueBasis.Fifo)]
    public async Task COST129_a_change_with_a_late_cost_after_it_cannot_be_reversed_also_when_that_was_credited(bool credited, OpeningValueBasis basis)
    {
        // [SCENARIO] COST129. The reversal is refused and writes nothing; the item stays FIFO and its amounts stay.
        var h = MethodChangeKit.Books([.. Widgets(), Move(Plant, Shop, Dec(1), 2m), ToFifo(Jan1, basis), Freight(Jan(5)), .. credited ? [FreightCredit(Jan(6))] : (Command[])[]]);

        // One error for each location that says no; how many is not the rule.
        var errors = h.Refuse(ChangeBack(Jan(8))).Errors;

        Assert.NotEmpty(errors);
        Assert.All(errors, e => Assert.Equal(("item.moved-since-method-change", "itemNo"), (e.Code, e.Field)));
        Assert.Equal(CostingMethod.Fifo, h.Kernel.State<ItemState>(InventoryStreams.Item(Company, W))!.CostingMethod);
        Assert.Equal(credited ? (64.00m, 16.00m) : (72.00m, 18.00m), (StockBalance(h.Kernel, InventoryAccount, W, Plant), StockBalance(h.Kernel, InventoryAccount, W, Shop)));
        await AssertSettledAsync(h, (W, Plant), (W, Shop));
    }

    [Theory]
    [InlineData(OpeningValueBasis.Carrying)]
    [InlineData(OpeningValueBasis.Fifo)]
    public async Task COST129_after_the_reversal_of_the_change_a_late_cost_is_an_average_items(OpeningValueBasis basis)
    {
        // [SCENARIO] COST129: freight before the change and after its reversal, 2 at SHOP and 1 of them issued: as if nothing had changed.
        Command[] Booked(params Command[] change) => [.. Widgets(), Move(Plant, Shop, Dec(1), 2m), Issue(Dec(5), 1m), Freight(Dec(6)), .. change, Freight(Jan(8), "F-2"), Issue(Jan(9), 3m, Plant)];
        var changed = MethodChangeKit.Books(Booked(ToFifo(Jan1, basis), ChangeBack(Jan1)));
        Assert.Equal(Balances(JournalOf(MethodChangeKit.Books(Booked()))), Balances(JournalOf(changed)));
        Assert.Equal(50.00m, StockBalance(changed.Kernel, InventoryAccount, W, Plant));
        await AssertSettledAsync(changed, (W, Plant), (W, Shop));
    }

    // --- dates, explain, long passes ------------------------------------------------------------------------------------------------

    [Fact]
    public void COST131_the_share_has_the_later_date_of_the_late_cost_and_the_movement()
    {
        // [SCENARIO] COST131: 1 of the 2 at SHOP issued on 28 Nov, before the change, and 1 on 10 Dec, after it; the freight is dated 5 Dec.
        var h = MethodChangeKit.Books([.. Widgets(), Move(Plant, Shop, Nov(28), 2m), Issue(Nov(28), 1m), ToFifo(Nov(29)), Issue(Dec(10), 1m)]);
        var after = LastSequence(h.Kernel);

        h.Run(Freight(Dec(5)));

        Assert.Equal([(Dec(5), 1.00m), (Dec(10), 1.00m)], CaLines(h.Kernel, after).Where(l => l.Account == Adjustment).Select(l => (l.Date, l.Amount)).Order());
    }

    [Fact]
    public async Task COST131_the_line_of_a_share_names_the_freight_the_transfer_and_the_issue()
    {
        // [SCENARIO] COST131: case 2 with the issue after the change. ST-3 is the transfer; the issue's number is read.
        var h = MethodChangeKit.Books([.. Widgets(), Move(Plant, Shop, Nov(28), 2m), ToFifo(Nov(29))]);
        var issue = No(h.Run(Issue(Nov(30), 1m)), "ST");
        var after = LastSequence(h.Kernel);
        var invoice = No(h.Run(Freight(Dec(5))), PiSeries);
        var entry = Assert.Single(CaEntries(h.Kernel), e => e.Sequence > after && e.Entry.Lines.Any(l => l.Ledger is null && l.Account == Adjustment));
        var index = entry.Entry.Lines.Select((l, i) => (l, i)).Single(x => x.l.Ledger is null && x.l.Account == Adjustment).i;

        var explanation = await h.Kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new JournalLineTarget(entry.Sequence, index)), Ct);

        var text = Json(Assert.Single(Assert.Single(explanation!.Entries).Lines).Facts);
        Assert.All(new[] { "ST-3", issue, invoice }, no => Assert.Contains(no, text, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(Plant)]
    [InlineData(Shop)]
    public async Task COST132_a_long_history_before_the_change_is_shared_in_batches_of_500_lines(string location)
    {
        // [SCENARIO] COST132: 1,200 WIDGET, at PLANT or moved to SHOP; 1,100 issued on 3 documents before the change. Freight of 12.00: 0.01
        // a piece. By hand: no batch has more than 500 shares, each is simulated and executed alike, the location is pending
        // between them. At the end the issues have 11.00 and the layer of the change 1.00.
        var h = NewHarness(
            [CreateV4(), LateCostRule(2, Nov(1)), Po(V1, Nov(2), Plant, PoLine(W, 1200m, 8.00m)), IssuePo("PO-4"), Receive("PO-4", Nov(2), RcLine(1, 1200m)),
            .. location == Shop ? (Command[])[Move(Plant, Shop, Nov(28), 1200m)] : [],
            .. new[] { 400, 400, 300 }.Select(lines => StockOut(Nov(28), location, [.. Enumerable.Repeat(ILine(W, 1m), lines)])), ToFifo(Nov(29))]);
        var adjustment = Balance(h.Kernel, Adjustment);
        h.StopCosting();
        h.Run(Freight(Dec(5), amount: 12.00m));
        if (location == Shop)
        {
            h.Run(new AdjustCost(Id(), W, Plant));
        }

        var batches = new List<int>();
        while ((await All<CostPendingRow>(h.Kernel, InventoryReadNames.CostPending)).Any(p => p.LocationCode == location))
        {
            Assert.True(batches.Count < 10, "The pass does not end.");
            batches.Add(Assert.Single(Emitted<CostApplied>(h.RunSimulated(new AdjustCost(Id(), W, location)))).Shares.Count);
        }

        Assert.All(batches, n => Assert.InRange(n, 0, 500));
        Assert.Equal(1100, batches.Sum());
        Assert.Equal(11.00m, Balance(h.Kernel, Adjustment) - adjustment);
        Assert.Equal((100m, 801.00m), await PoolAsync(h.Kernel, W, location));
        h.StartCosting();
        await AssertSettledAsync(h, (W, Plant), (W, Shop));
    }

    // --- a return reversed after the change -------------------------------------------------------------------------------------------

    public static TheoryData<string, bool, bool> ReturnsReversed => new(
        from freight in new[] { "before the return", "after the return", "after the change", "after the reversal" }
        from last in new[] { true, false }
        from behind in new[] { true, false }
        select (freight, last, behind));

    [Theory]
    [MemberData(nameof(ReturnsReversed))]
    public async Task COST134_a_return_from_before_the_change_reversed_after_it_gives_its_share_to_the_shipment(string freight, bool last, bool behind)
    {
        // [SCENARIO] COST134 (as COST109, with the change between the return and its reversal). PLANT ships 4 of the 10 and issues 6 (or
        // 3, so that 3 stay at the end); C1 returns 1; FIFO; the return is reversed. Freight of 10.00, 1.00 a piece, at any point: 4.00
        // for the shipment on COGS, the issue at 9.00 a piece on 4000, and what stays at 9.00.
        var issued = last ? 6m : 3m;
        var h = MethodChangeKit.Books(Widgets());
        var adjustment = Balance(h.Kernel, Adjustment);
        Command[] At(string when, DateOnly date) => freight == when ? [Freight(date)] : [];
        Post(
            h,
            [
                .. Take("shipment", Plant, 10m, 4m, Nov(20)), Issue(Nov(21), issued, Plant), .. At("before the return", Nov(22)),
                new PostSalesReturnReceipt(Id(), C1, Nov(23), [new SalesReturnReceiptLineInput("SH-1", 1, 1m)]), .. At("after the return", Nov(24)), ToFifo(Nov(29)),
            ]);
        if (behind)
        {
            h.StopCosting();
        }

        Post(h, [.. At("after the change", Nov(30)), new ReverseSalesReturnReceipt(Id(), "SRT-1", Dec(1)), .. At("after the reversal", Dec(2))]);
        h.StartCosting();

        Assert.Equal(
            (4.00m, issued * 9.00m, (6m - issued) * 9.00m),
            (Balance(h.Kernel, Cogs, Customer(C1)), Balance(h.Kernel, Adjustment) - adjustment, StockBalance(h.Kernel, InventoryAccount, W, Plant)));
        await AssertSettledAsync(h, (W, Plant));
    }

    // --- the oracle of the property --------------------------------------------------------------------------------------------------

    [Fact]
    public void COST133_the_oracle_of_the_property_gives_the_worked_cases()
    {
        // The late cost's own money, 10.00, in the ruling's cases 1 to 5 and 7 to 13.
        Booking receipt = new(What.Receipt, Plant, 10m), move = new(What.Move, Plant, 2m, Shop), change = new(What.Change);
        Booking Out(string location, decimal quantity, string account = Adjustment) => new(What.Take, location, quantity, account);
        void Check(bool fifo, (string Key, decimal Money)[] expected, params Booking[] bookings) =>
            Assert.Equal(expected, expected.Select(e => (e.Key, Math.Round(Spread(bookings, 10.00m, bookings.Length, fifo).GetValueOrDefault(e.Key), 2))));

        Check(false, [(Plant, 8.00m), (Shop, 2.00m)], receipt, move, change);
        Check(false, [(Plant, 8.00m), (Shop, 1.00m), (Adjustment, 1.00m)], receipt, move, Out(Shop, 1m), change);
        Check(false, [(Plant, 8.00m), (Shop, 1.00m), (Adjustment, 1.00m)], receipt, move, change, Out(Shop, 1m));
        Check(false, [(Plant, 6.00m), (Shop, 2.00m), (Adjustment, 2.00m)], receipt, move, change, Out(Plant, 2m));
        Check(false, [(Plant, 10.00m), (Shop, 0m)], receipt, move, change, new(What.Undo, Of: 1));
        Check(false, [(Plant, 3.33m), ("before", 5.00m), ("after", 1.67m)], new(What.Other, Plant, 10m), receipt, Out(Plant, 5m, "before"), change, Out(Plant, 5m, "after"));
        Check(false, [(Plant, 10.00m), (Adjustment, 0m)], receipt, Out(Plant, 4m), change, new(What.Undo, Of: 1));

        Booking glue = new(What.Receipt, Plant, 100m), other = new(What.Other, Plant, 100m);
        Check(false, [(Plant, 0m), (Adjustment, 10.00m)], other, glue, Out(Plant, 100m), change);
        Check(true, [(Plant, 10.00m), (Adjustment, 0m)], other, glue, Out(Plant, 100m), change);
        Check(false, [(Plant, 0m), (Adjustment, 10.00m)], glue, other, Out(Plant, 100m), change);
        Check(true, [(Plant, 0m), (Adjustment, 10.00m)], glue, other, Out(Plant, 100m), change);

        // Cases 11 to 13.
        Check(true, [(Plant, 7.00m), ("lost", 3.00m), ("back", 0m)], receipt, Out(Plant, 4m, "back"), Out(Plant, 3m, "lost"), new(What.Undo, Of: 1), change);
        Check(
            true, [(Plant, 0m), (Shop, 1.00m), (Wip, 8.00m), (Adjustment, 1.00m)],
            receipt, new(What.Other, Plant, 10m), new(What.Move, Plant, 8m, Shop), new(What.Move, Plant, 4m, Shop), Out(Shop, 8m, Wip), Out(Shop, 2m), change);
        Check(
            false, [(Plant, 7.00m), (Shop, 0m), (Adjustment, 3.00m)],
            receipt, new(What.Move, Plant, 4m, Shop), change, Out(Shop, 3m), new(What.Other, Shop, 3m), new(What.Undo, Of: 1));

        // #923, point 7: sent back before the change, with the late cost after that, a transfer has no share.
        Check(
            false, [(Plant, 10.00m), (Shop, 0m), (Adjustment, 0m)],
            receipt, new(What.Other, Shop, 10m), new(What.Move, Plant, 2m, Shop), Out(Shop, 6m), new(What.Undo, Of: 2), change);
    }
}
