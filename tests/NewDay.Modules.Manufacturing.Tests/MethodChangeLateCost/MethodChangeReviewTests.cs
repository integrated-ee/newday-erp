using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing.Tests.ForwardingPages;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.AverageLateCost.AverageLateCostKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.MethodChangeLateCost.MethodChangeKit;
using static NewDay.Modules.Manufacturing.Tests.ReversalAfterLateCost.LateCostBackPostgresTests;

namespace NewDay.Modules.Manufacturing.Tests.MethodChangeLateCost;

/// <summary>#932, from the review of #981: many small documents on both sides of the change, returns twice, two changes, and longer random histories.</summary>
public sealed class MethodChangeReviewTests(ManufacturingPostgres postgres, ITestOutputHelper output) : IClassFixture<ManufacturingPostgres>
{
    private const int Histories = 80;
    private const int PostgresHistories = 6;

    [Theory]
    [InlineData(490, 1000)]
    [InlineData(300, 1000)]
    [InlineData(0, 1000)]
    public async Task A_batch_stays_within_the_limit_when_every_shipment_is_a_document_of_its_own(int before, int after)
    {
        // [SCENARIO] COST140. Each of them touches several names. The takings before the change and those of the layer share one batch's limit.
        var h = NewHarness([
            CreateV4(), LateCostRule(2, Nov(1)), Po(V1, Nov(2), Plant, PoLine(W, 5000m, 8.00m)), IssuePo("PO-4"), Receive("PO-4", Nov(2), RcLine(1, 5000m)),
            new CreateSalesOrder(Id(), C1, Nov(3), Plant, [new SalesOrderLineInput(W, 4000m, 100.00m)]), new ReleaseSalesOrder(Id(), "SO-1")]);
        void Ship(int documents, DateOnly date)
        {
            for (var i = 0; i < documents; i++)
            {
                h.Run(new PostSalesShipment(Id(), "SO-1", date, [new SalesShipmentLineInput(1, 1m)]));
            }
        }

        Ship(before, Nov(20));
        h.Run(ToFifo(Nov(29)));
        Ship(after, Dec(2));
        h.StopCosting();
        h.Run(Freight(Dec(5), amount: 50.00m));

        // The first batch by hand: a refusal shows here with its code.
        h.Run(new AdjustCost(Id(), W, Plant));
        h.StartCosting();

        // 0.01 a piece.
        Assert.Equal((5000m - before - after) * 8.01m, StockBalance(h.Kernel, InventoryAccount, W, Plant));
        Assert.Equal((before + after) * 8.01m, Balance(h.Kernel, Cogs) + Balance(h.Kernel, ShippedNotInvoiced));
        await AssertSettledAsync(h, (W, Plant));
    }

    [Theory]
    [InlineData(OpeningValueBasis.Carrying)]
    [InlineData(OpeningValueBasis.Fifo)]
    public async Task A_batch_stays_within_the_limit_when_every_taking_is_of_an_order_of_its_own(OpeningValueBasis basis)
    {
        // [SCENARIO] #932 with #1005. A taking of an order needs more names than a shipment's: the order gets a notice of its own. So a batch
        // stops at its number of names, on both sides of the change, and what it did not get to waits.
        const int Orders = 600;
        var h = NewHarness([
            CreateV4(), LateCostRule(2, Nov(1)), Po(V1, Nov(2), Plant, PoLine(W, 2000m, 8.00m)), IssuePo("PO-4"), Receive("PO-4", Nov(2), RcLine(1, 2000m)),
            Item("GADGET", "Gadget", "PCS", Products, CostingMethod.Fifo), Bom("GADGET", V1Code, Nov(1), Line(W, 1m)), Certify("GADGET", V1Code)]);
        void Use(DateOnly date)
        {
            for (var i = 0; i < Orders; i++)
            {
                var order = OrderNo(h.Run(CreateOrder("GADGET", 1m, date)));
                h.Run(Release(order, date));
                h.Run(Consume(order, date, Comp(1, 1m)));
            }
        }

        Use(Nov(20));
        h.Run(ToFifo(basis == OpeningValueBasis.Fifo ? Jan(1) : Nov(29), basis));
        Use(basis == OpeningValueBasis.Fifo ? Jan(2) : Dec(2));
        h.StopProduction();
        h.Run(Freight(basis == OpeningValueBasis.Fifo ? Jan(5) : Dec(5), amount: 20.00m));

        // Every order costs its notice, which is more events than the harness lets the two services add.
        for (var i = 0; i < h.Kernel.Log.Count; i++)
        {
            await h.Production.HandleAsync(h.Kernel.Log[i], Ct);
        }

        h.MarkProductionDelivered();
        h.Start();

        // 0.01 a piece.
        Assert.Equal(800 * 8.01m, StockBalance(h.Kernel, InventoryAccount, W, Plant));
        Assert.Equal(2 * Orders * 8.01m, Balance(h.Kernel, Wip));
        var names = h.Kernel.Log.Where(e => e.Event is CostApplied { Shares.Count: > 0 }).Select(e => PageKit.AuditNames(h.Kernel, e.CommandId).Count).ToArray();
        output.WriteLine(string.Join(", ", names));

        Assert.InRange(names.Max(), 2_490, 2_520);
        await AssertSettledAsync(h, (W, Plant));
    }

    /// <summary>What came on the adjustment account since the company's opening stock.</summary>
    private static decimal Adjusted(ManufacturingHarness h) => Balance(h.Kernel, Adjustment) - Balance(NewHarness().Kernel, Adjustment);

    public static TheoryData<string, bool, bool> ReturnedTwice => new(
        from freight in new[] { "before the change", "after the change", "after the reversal", "at the end" }
        from change in new[] { true, false }
        from behind in new[] { true, false }
        select (freight, change, behind));

    [Theory]
    [MemberData(nameof(ReturnedTwice))]
    public async Task Goods_returned_reversed_and_returned_again_leave_nothing_on_the_shipment(string freight, bool change, bool behind)
    {
        // [SCENARIO] COST139. 4 shipped, 1 returned, FIFO, the return reversed, all 4 returned: every piece is in stock, whatever came when.
        Command[] At(string when, DateOnly date) => when == freight ? [Freight(date)] : [];
        var h = Books([
            .. Widgets(), .. Take("shipment", Plant, 10m, 4m, Nov(20)), new PostSalesReturnReceipt(Id(), C1, Nov(23), [new SalesReturnReceiptLineInput("SH-1", 1, 1m)]),
            .. At("before the change", Nov(24)), .. change ? [ToFifo(Nov(29))] : (Command[])[]]);
        if (behind)
        {
            h.StopCosting();
        }

        Post(h, [
            .. At("after the change", Nov(30)), new ReverseSalesReturnReceipt(Id(), "SRT-1", Dec(1)), .. At("after the reversal", Dec(2)),
            new PostSalesReturnReceipt(Id(), C1, Dec(3), [new SalesReturnReceiptLineInput("SH-1", 1, 4m)]), .. At("at the end", Dec(4))]);
        h.StartCosting();

        Assert.Equal(
            (90.00m, 0m, 0m, 0m),
            (StockBalance(h.Kernel, InventoryAccount, W, Plant), Balance(h.Kernel, Cogs), Balance(h.Kernel, ShippedNotInvoiced), Adjusted(h)));
        await AssertSettledAsync(h, (W, Plant));
    }

    [Theory]
    [InlineData(OpeningValueBasis.Carrying, false, 0)]
    [InlineData(OpeningValueBasis.Carrying, true, 0)]
    [InlineData(OpeningValueBasis.Fifo, false, -0.24)]
    [InlineData(OpeningValueBasis.Fifo, true, -0.24)]
    public async Task Goods_of_two_prices_returned_reversed_and_returned_again(OpeningValueBasis basis, bool freight, decimal left)
    {
        // [SCENARIO] COST142. 10 at 8.00 and 10 at 6.00: the 4 are shipped at 7.00 each. With the FIFO opening the layer has 17 at 115.00 (the returned one at 7.00, 10 at
        // 6.00 and 6 at 8.00), so the reversed return takes a piece of 6.76, and that is what the shipment gets for it. All 4 come back at 7.00.
        // The 0.24 is the restatement of that piece: it stays on the shipment's account, with the opposite in the stock's value.
        var h = Books([
            .. Widgets(), StockIn(Nov(4), Plant, RLine(W, 10m, 6.00m)), .. Take("shipment", Plant, 20m, 4m, Nov(20)),
            new PostSalesReturnReceipt(Id(), C1, Nov(23), [new SalesReturnReceiptLineInput("SH-1", 1, 1m)]), ToFifo(Jan1, basis), new ReverseSalesReturnReceipt(Id(), "SRT-1", Jan(5)),
            .. freight ? [Freight(Jan(6))] : (Command[])[], new PostSalesReturnReceipt(Id(), C1, Jan(7), [new SalesReturnReceiptLineInput("SH-1", 1, 4m)])]);

        output.WriteLine($"COGS {Balance(h.Kernel, Cogs)}, 1510 {Balance(h.Kernel, ShippedNotInvoiced)}, 4000 {Adjusted(h)}, PLANT {StockBalance(h.Kernel, InventoryAccount, W, Plant)}, equity {Balance(h.Kernel, Equity)}");
        Assert.Equal(left, Balance(h.Kernel, Cogs) + Balance(h.Kernel, ShippedNotInvoiced));
        await AssertSettledAsync(h, (W, Plant));
    }

    [Theory]
    [InlineData(2, 1, 8.00, 1.00, 0)]
    [InlineData(2, 2, 8.50, 0, 0.50)]
    [InlineData(1, 1, 0, 1.00, 0)]
    [InlineData(1, 2, 0, 0, 1.00)]
    public async Task With_the_fifo_value_the_last_line_of_a_receipt_came_last(int second, int charged, decimal stock, decimal adjusted, decimal sold)
    {
        // [SCENARIO] COST151. One receipt has WIDGET on two lines at 8.00, 1 piece and then 1 or 2. One piece is issued and then one shipped, FIFO at the FIFO value,
        // freight of 1.00 on one of the lines. The piece of the first line left first, with the issue, and one of the second line with the shipment. What
        // is on hand is of the second line, which is how the opening value counts it.
        var h = Books([
            CreateV4(), LateCostRule(2, Nov(1)), Po(V1, Nov(2), Plant, PoLine(W, 1m, 8.00m), PoLine(W, second, 8.00m)), IssuePo("PO-4"),
            ManufacturingTestData.Receive("PO-4", Nov(2), RcLine(1, 1m), RcLine(2, second)), Issue(Dec(10), 1m, Plant), .. Take("shipment", Plant, second, 1m, Dec(11)),
            ToFifo(Jan1, OpeningValueBasis.Fifo), ChargeInvoice(V4, "F-1", Jan(5), Receipt, charged, 1.00m)]);

        Assert.Equal((stock, 8.00m + adjusted, sold), (StockBalance(h.Kernel, InventoryAccount, W, Plant), Adjusted(h), Balance(h.Kernel, Cogs)));
        await AssertSettledAsync(h, (W, Plant));
    }

    [Fact]
    public async Task With_the_fifo_value_the_middle_line_of_a_receipt_left_second_also_with_short_pages()
    {
        // [SCENARIO] COST151 with three lines of 1, 1 and 2 pieces: the issue took the first line's piece and the shipment the middle one's. With short pages
        // the way back over the receipt and the giving are batches of their own.
        Command[] goods = [
            CreateV4(), LateCostRule(2, Nov(1)), Po(V1, Nov(2), Plant, PoLine(W, 1m, 8.00m), PoLine(W, 1m, 8.00m), PoLine(W, 2m, 8.00m)), IssuePo("PO-4"),
            ManufacturingTestData.Receive("PO-4", Nov(2), RcLine(1, 1m), RcLine(2, 1m), RcLine(3, 2m)), Issue(Dec(10), 1m, Plant), .. Take("shipment", Plant, 3m, 1m, Dec(11)),
            ToFifo(Jan1, OpeningValueBasis.Fifo), ChargeInvoice(V4, "F-1", Jan(5), Receipt, 2, 1.00m)];
        foreach (var h in new[] { Books(goods), ShortPagesTests.Company([.. GStockM2(), .. goods]) })
        {
            Assert.Equal((16.00m, 8.00m, 1.00m), (StockBalance(h.Kernel, InventoryAccount, W, Plant), Adjusted(h), Balance(h.Kernel, Cogs)));
            await AssertSettledAsync(h, (W, Plant));
        }
    }

    [Theory]
    [InlineData(490, 1000)]
    [InlineData(300, 1000)]
    [InlineData(1000, 1000)]
    public async Task A_batch_stays_within_the_limit_for_goods_that_came_by_a_transfer(int before, int after)
    {
        // [SCENARIO] COST143. As COST140, at the location the goods were moved to. There a notice brings the freight: the pass over the late part goes over the
        // shipments of before the change, and then the layer of the change passes the rest on to those after it.
        var h = NewHarness([
            CreateV4(), LateCostRule(2, Nov(1)), Po(V1, Nov(2), Plant, PoLine(W, 5000m, 8.00m)), IssuePo("PO-4"), Receive("PO-4", Nov(2), RcLine(1, 5000m)), Move(Plant, Shop, Nov(3), 5000m),
            new CreateSalesOrder(Id(), C1, Nov(3), Shop, [new SalesOrderLineInput(W, 4000m, 100.00m)]), new ReleaseSalesOrder(Id(), "SO-1")]);
        void Ship(int documents, DateOnly date)
        {
            for (var i = 0; i < documents; i++)
            {
                h.Run(new PostSalesShipment(Id(), "SO-1", date, [new SalesShipmentLineInput(1, 1m)]));
            }
        }

        Ship(before, Nov(20));
        h.Run(ToFifo(Nov(29)));
        Ship(after, Dec(2));
        h.Run(Freight(Dec(5), amount: 50.00m));

        // 0.01 a piece.
        Assert.Equal((5000m - before - after) * 8.01m, StockBalance(h.Kernel, InventoryAccount, W, Shop));
        Assert.Equal((before + after) * 8.01m, Balance(h.Kernel, Cogs) + Balance(h.Kernel, ShippedNotInvoiced));
        var names = h.Kernel.Log.Where(e => e.Event is CostApplied { LocationCode: Shop, Shares.Count: > 0 }).Select(e => PageKit.AuditNames(h.Kernel, e.CommandId).Count).ToArray();
        output.WriteLine(string.Join(", ", names));
        Assert.InRange(names.Max(), 1, 2_520);
        await AssertSettledAsync(h, (W, Plant), (W, Shop));
    }

    [Theory]
    [InlineData(OpeningValueBasis.Carrying)]
    [InlineData(OpeningValueBasis.Fifo)]
    public async Task After_a_change_its_reversal_and_a_second_change_a_late_cost_is_shared_up_to_the_second(OpeningValueBasis basis)
    {
        var h = Books([.. Widgets(), Issue(Nov(20), 4m, Plant), ToFifo(Nov(29)), ChangeBack(Nov(30)), Issue(Dec(1), 1m, Plant), ToFifo(Jan1, basis), Issue(Jan(3), 2m, Plant), Freight(Jan(5))]);

        // 1.00 a piece: 3 are left and 7 are out.
        Assert.Equal((27.00m, 63.00m), (StockBalance(h.Kernel, InventoryAccount, W, Plant), Adjusted(h)));
        await AssertSettledAsync(h, (W, Plant));
    }

    [Fact]
    public async Task By_hand_the_movements_after_a_price_difference_wait_until_it_is_shared()
    {
        // [SCENARIO] COST141. Rule 1: the layer gets it for what was left when it was booked, so an issue costed before that would change the amounts.
        ManufacturingHarness Late()
        {
            var h = NewHarness([
                CreateV4(), LateCostRule(1, Nov(1)), Po(V1, Nov(2), Plant, PoLine(W, 1200m, 8.00m)), IssuePo("PO-4"), Receive("PO-4", Nov(2), RcLine(1, 1200m)),
                .. new[] { 400, 400 }.Select(lines => StockOut(Dec(5), Plant, [.. Enumerable.Repeat(ILine(W, 1m), lines)])), ToFifo(Jan1)]);
            h.StopCosting();
            h.Run(MatchInvoice(V1, "V1-9", Jan(5), Receipt, 1, 1200m, 8.10m));
            h.Run(Issue(Jan(6), 200m, Plant));
            return h;
        }

        var worker = Late();
        worker.StartCosting();

        var byHand = Late();
        byHand.Run(new AdjustCost(Id(), W, Plant));
        var state = byHand.Kernel.State<CostState>(InventoryStreams.Cost(Company, W, Plant))!;
        Assert.NotEmpty(state.Forwarding);
        Error(byHand.Refuse(new AdjustCost(Id(), W, Plant, state.Position + 1, state.Position + 1)), "cost.source-pending");
        byHand.StartCosting();

        Assert.Equal(Balances(JournalOf(worker)), Balances(JournalOf(byHand)));
        await AssertSettledAsync(byHand, (W, Plant));
    }

    // --- random histories -----------------------------------------------------------------------------------------------------------

    internal enum Op
    {
        ToShop,
        ToStore,
        Issue,
        PlantIssue,
        Ship,
        PlantShip,

        /// <summary>The customer returns a part.</summary>
        Return,
        ReturnReversed,

        /// <summary>An issue or a transfer is reversed.</summary>
        Undo,
        Freight,
        Credit,
        PriceDifference,
        Receive,
        Stop,
        Start,
    }

    internal sealed record Step(Op Op, int Pick);

    /// <param name="FifoOpening">The change opens at the FIFO value.</param>
    /// <param name="Rule">The late-cost rule.</param>
    /// <param name="Twice">An earlier change was reversed.</param>
    /// <param name="Before">What is booked before the change of 1 January.</param>
    /// <param name="After">What is booked after it.</param>
    internal sealed record History(bool FifoOpening, int Rule, bool Twice, Step[] Before, Step[] After);

    /// <summary>What was booked: null is the worker's stop or start.</summary>
    internal sealed record Line(Command? Command, bool Starts = false);

    /// <param name="Late">A late cost after the change.</param>
    /// <param name="Behind">One that costing found with others, because it had stopped.</param>
    /// <param name="Returned">A return of before the change, reversed after it.</param>
    /// <param name="Difference">A price difference after the change.</param>
    internal sealed record Had(bool Late, bool Behind, bool Returned, bool Difference);

    private static Gen<Step[]> Steps(int from, int to) => Gen.Select(
        Gen.Frequency(
            (2, Op.ToShop), (1, Op.ToStore), (1, Op.Issue), (1, Op.PlantIssue), (1, Op.Ship), (1, Op.PlantShip), (2, Op.Return), (2, Op.ReturnReversed), (2, Op.Undo), (2, Op.Freight),
            (1, Op.Credit), (1, Op.PriceDifference), (1, Op.Receive), (2, Op.Stop), (1, Op.Start)),
        Gen.Int[0, 999],
        (op, pick) => new Step(op, pick)).Array[from, to];

    private static readonly Gen<(Step[] Before, Step[] After)> AnySteps = Gen.Select(Steps(2, 12), Steps(2, 12), (before, after) => (before, after));

    /// <summary>A return of before the change is reversed after it, and a late cost comes, all while costing is stopped. What the steps between do is random.</summary>
    private static readonly Gen<(Step[] Before, Step[] After)> ReturnReversedLater = Gen.Select(
        Gen.Int[0, 999].Array[4], Steps(0, 5), Steps(0, 3), Steps(0, 3), Steps(0, 3),
        (picks, before, first, between, last) => (
            (Step[])[new(Op.PlantShip, picks[0]), .. before, new(Op.Return, picks[1])],
            (Step[])[.. first, new(Op.Stop, 0), new(Op.ReturnReversed, picks[2]), .. between, new(Op.Freight, picks[3]), .. last]));

    private static readonly Gen<History> AnyHistory = Gen.Select(
        Gen.Bool, Gen.Int[1, 2], Gen.Bool, Gen.Frequency((1, AnySteps), (1, ReturnReversedLater)), (fifo, rule, twice, steps) => new History(fifo, rule, twice, steps.Before, steps.After));

    /// <summary>
    /// 5 to 7 single pieces taken from PLANT one by one, then a late cost for the first receipt, and after the change another one for it. Late-cost rule 2,
    /// so both go over the same takings. What the steps between do is random.
    /// </summary>
    private static readonly Gen<History> SameTakingsTwice = Gen.Select(
        Gen.Select(Gen.Bool, Gen.Int[0, 249], (ship, pick) => new Step(ship ? Op.PlantShip : Op.PlantIssue, pick * 4)).Array[5, 7], Gen.Int[0, 499].Array[2], Steps(0, 2), Steps(0, 3), Steps(0, 3),
        Gen.Select(Gen.Bool, Gen.Bool),
        (takings, picks, before, first, last, change) => new History(
            change.Item1, 2, change.Item2,
            [.. takings, .. before, new(Op.Freight, picks[0] * 2)],
            [.. first, new(Op.Freight, picks[1] * 2), .. last]));

    private static string Text(History x) =>
        $"fifo opening {x.FifoOpening}, rule {x.Rule}, twice {x.Twice}: " + string.Join(" ", x.Before.Select(s => $"{s.Op}:{s.Pick}")) + " | " + string.Join(" ", x.After.Select(s => $"{s.Op}:{s.Pick}"));

    /// <summary>Two purchase receipts at PLANT: GR-5 with 10 at 8.00 and GR-6 with 6 at 7.00.</summary>
    private static Command[] TwoReceipts(int rule) => [.. Widgets(rule), Po(V1, Nov(3), Plant, PoLine(W, 6m, 7.00m)), IssuePo("PO-5"), Receive("PO-5", Nov(3), RcLine(1, 6m))];

    /// <summary>Books a history in a company whose costing never stops. Quantities stay within what is on hand.</summary>
    private static (ManufacturingHarness H, List<Line> Lines, Had Had) Book(History x)
    {
        var h = NewHarness(TwoReceipts(x.Rule));
        List<Line> lines = [];
        var onHand = new Dictionary<string, decimal> { [Plant] = 16m, [Shop] = 0m, [Store] = 0m };
        List<(string No, string At, decimal Left)> shipments = [];
        List<(string No, int Shipment, decimal Quantity, bool BeforeChange)> returns = [];
        List<(string No, string From, string? To, decimal Quantity)> documents = [];
        List<(string Receipt, string No, decimal Amount)> freights = [];
        HashSet<string> priced = [];
        var (today, orders, invoices, changed, stopped) = (Dec(1), 0, 0, false, false);
        var had = new Had(false, false, false, false);

        ExecutionResult Do(Command command)
        {
            lines.Add(new Line(command));
            return h.Run(command);
        }

        void Costing(bool starts)
        {
            lines.Add(new Line(null, starts));
            stopped = !starts;
        }

        void Late() => had = changed ? had with { Late = true, Behind = had.Behind || stopped } : had;

        void Go(Step step)
        {
            decimal Units(string location) => Math.Min((step.Pick % 4) + 1m, onHand[location]);
            today = today.AddDays(1);
            switch (step.Op)
            {
                case Op.ToShop or Op.ToStore:
                    var (from, to) = step.Op == Op.ToShop ? (Plant, Shop) : (Shop, Store);
                    if (Units(from) is > 0m and var moved)
                    {
                        (onHand[from], onHand[to]) = (onHand[from] - moved, onHand[to] + moved);
                        documents.Add((No(Do(Move(from, to, today, moved)), "ST"), from, to, moved));
                    }

                    break;
                case Op.Issue or Op.PlantIssue:
                    var at = step.Op == Op.Issue ? Shop : Plant;
                    if (Units(at) is > 0m and var issued)
                    {
                        onHand[at] -= issued;
                        documents.Add((No(Do(Issue(today, issued, at)), "ST"), at, null, issued));
                    }

                    break;
                case Op.Ship or Op.PlantShip:
                    var place = step.Op == Op.Ship ? Shop : Plant;
                    if (Units(place) is > 0m and var shipped)
                    {
                        onHand[place] -= shipped;
                        var order = $"SO-{++orders}";
                        Do(new CreateSalesOrder(Id(), C1, today, place, [new SalesOrderLineInput(W, shipped, 100.00m)]));
                        Do(new ReleaseSalesOrder(Id(), order));
                        shipments.Add((No(Do(new PostSalesShipment(Id(), order, today, [new SalesShipmentLineInput(1, shipped)])), "SH"), place, shipped));
                    }

                    break;
                case Op.Return:
                    int[] open = [.. Enumerable.Range(0, shipments.Count).Where(i => shipments[i].Left > 0m)];
                    if (open.Length > 0)
                    {
                        var of = open[step.Pick % open.Length];
                        var shipment = shipments[of];
                        var back = Math.Min(shipment.Left, (step.Pick % 2) + 1m);
                        shipments[of] = shipment with { Left = shipment.Left - back };
                        onHand[shipment.At] += back;
                        returns.Add((No(Do(new PostSalesReturnReceipt(Id(), C1, today, [new SalesReturnReceiptLineInput(shipment.No, 1, back)])), "SRT"), of, back, !changed));
                    }

                    break;
                case Op.ReturnReversed:
                    int[] reversible = [.. Enumerable.Range(0, returns.Count).Where(i => onHand[shipments[returns[i].Shipment].At] >= returns[i].Quantity)];
                    if (reversible.Length > 0)
                    {
                        var returned = returns[reversible[step.Pick % reversible.Length]];
                        returns.Remove(returned);
                        var shipment = shipments[returned.Shipment];
                        shipments[returned.Shipment] = shipment with { Left = shipment.Left + returned.Quantity };
                        onHand[shipment.At] -= returned.Quantity;
                        Do(new ReverseSalesReturnReceipt(Id(), returned.No, today));
                        had = had with { Returned = had.Returned || (changed && returned.BeforeChange) };
                    }

                    break;
                case Op.Undo:
                    var undoable = documents.Where(d => d.To is null || onHand[d.To] >= d.Quantity).ToArray();
                    if (undoable.Length > 0)
                    {
                        var undone = undoable[step.Pick % undoable.Length];
                        documents.Remove(undone);
                        onHand[undone.From] += undone.Quantity;
                        if (undone.To is { } location)
                        {
                            onHand[location] -= undone.Quantity;
                        }

                        Do(Undo(undone.No, today));
                    }

                    break;
                case Op.Freight:
                    freights.Add((step.Pick % 2 == 0 ? "GR-5" : "GR-6", $"C-{++invoices}", ((step.Pick % 997) + 1) / 100m));
                    Do(ChargeInvoice(V4, $"F-{invoices}", today, freights[^1].Receipt, 1, freights[^1].Amount));
                    Late();
                    break;
                case Op.Credit when freights.Count > 0:
                    var credited = freights[step.Pick % freights.Count];
                    freights.Remove(credited);
                    Do(ChargeCredit(V4, credited.No, today, credited.Receipt, 1, credited.Amount));
                    Late();
                    break;
                case Op.PriceDifference:
                    var receipt = step.Pick % 2 == 0 ? "GR-5" : "GR-6";
                    if (priced.Add(receipt))
                    {
                        Do(MatchInvoice(V1, "V-" + receipt, today, receipt, 1, receipt == "GR-5" ? 10m : 6m, 7.33m));
                        Late();
                        had = had with { Difference = had.Difference || changed };
                    }

                    break;
                case Op.Receive:
                    var where = step.Pick % 3 == 0 ? Shop : Plant;
                    onHand[where] += 3m;
                    Do(StockIn(today, where, RLine(W, 3m, 5.00m)));
                    break;
                case Op.Stop or Op.Start:
                    Costing(step.Op == Op.Start);
                    break;
            }
        }

        for (var i = 0; i < x.Before.Length; i++)
        {
            if (x.Twice && i == x.Before.Length / 2)
            {
                // A change needs settled costs.
                Costing(true);
                today = today.AddDays(1);
                Do(ToFifo(today));
                Do(ChangeBack(today));
            }

            Go(x.Before[i]);
        }

        Costing(true);
        today = Jan1;
        Do(ToFifo(Jan1, x.FifoOpening ? OpeningValueBasis.Fifo : OpeningValueBasis.Carrying));
        changed = true;
        foreach (var step in x.After)
        {
            Go(step);
        }

        return (h, lines, had);
    }

    /// <summary>The same bookings in another company, which stops costing where the history says.</summary>
    private static void Replay(ManufacturingHarness h, List<Line> lines)
    {
        foreach (var line in lines)
        {
            if (line.Command is { } command)
            {
                h.Run(command);
            }
            else if (line.Starts)
            {
                h.StartCosting();
            }
            else
            {
                h.StopCosting();
            }
        }

        h.StartCosting();
    }

    private static void AssertSeen(List<Had> seen, int histories, ITestOutputHelper output)
    {
        var text = $"Of {histories} histories {seen.Count(s => s.Late)} had a late cost after the change, {seen.Count(s => s.Behind)} with costing stopped, {seen.Count(s => s.Difference)} a price difference; "
            + $"{seen.Count(s => s.Returned)} a return of before it reversed.";
        output.WriteLine(text);
        Assert.True(seen.Count(s => s.Behind) >= histories / 6 && seen.Count(s => s.Returned) >= histories / 20 && seen.Count(s => s.Difference) >= histories / 20, text);
    }

    [Fact]
    public async Task Property_returns_two_receipts_two_changes_and_both_rules_give_the_same_however_fast_costing_ran()
    {
        // [PROPERTY] COST133, longer histories: the same balances as a worker that kept up, account = layers after all, replay and every event again change nothing.
        List<Had> seen = [];
        await AnyHistory.SampleAsync(
            async history =>
            {
                var (never, lines, had) = Book(history);
                await AssertSettledAsync(never, (W, Plant), (W, Shop), (W, Store));
                var stopping = NewHarness(TwoReceipts(history.Rule));
                Replay(stopping, lines);
                Assert.Equal(Balances(JournalOf(never)), Balances(JournalOf(stopping)));
                await AssertSettledAsync(stopping, (W, Plant), (W, Shop), (W, Store));
                seen.Add(had);
            },
            iter: Histories,
            threads: 1,
            print: Text);
        AssertSeen(seen, Histories, output);
    }

    [Fact]
    public async Task Property_with_short_pages_on_both_sides_of_the_change_every_balance_is_the_same()
    {
        // [PROPERTY] #932 with #943. A batch has only a few names to pass late costs on within, so that before the change a late cost waits while it is
        // shared out over what left the average pool, and after the change one for the same goods waits while it goes back over the same
        // lines. Every balance is that of a company that gets each late cost through in one batch.
        var (before, after, both) = (0, 0, 0);
        await Gen.Frequency((1, AnyHistory), (1, SameTakingsTwice)).SampleAsync(
            async history =>
            {
                var (never, lines, _) = Book(history);
                var paged = ShortPagesTests.Company([.. GStockM2(), .. TwoReceipts(history.Rule)]);
                Replay(paged, lines);

                Assert.Equal(Balances(JournalOf(never)), Balances(JournalOf(paged)));
                await AssertSettledAsync(paged, (W, Plant), (W, Shop), (W, Store));
                var waiting = paged.Kernel.Log.Select(e => e.Event).OfType<CostApplied>().SelectMany(b => b.Forwarding).ToArray();
                var (shared, earlier) = (waiting.Any(f => f.Sharing is not null), waiting.Any(f => f.Earlier is not null));
                before += shared ? 1 : 0;
                after += earlier ? 1 : 0;
                both += shared && earlier ? 1 : 0;
            },
            iter: Histories,
            threads: 1,
            print: Text);

        var text = $"Of {Histories} companies {before} had a late cost wait before the change, {after} after it, and {both} on both sides.";
        output.WriteLine(text);
        Assert.True(before >= Histories / 5 && after >= Histories / 5 && both >= Histories / 5, text);
    }

    [Theory]
    [InlineData(OpeningValueBasis.Carrying)]
    [InlineData(OpeningValueBasis.Fifo)]
    public async Task A_change_waits_until_a_late_cost_is_shared_out_and_the_next_one_goes_over_the_same_lines(OpeningValueBasis basis)
    {
        // [SCENARIO] #932 with #943. 10 WIDGET at 8.00, 6 issued one by one, then freight, costed as far as one batch goes. The item cannot become FIFO
        // yet: the layer would open without what the lines left are still to get. After it is shared out it can, and a second freight for
        // the same receipt goes over the same 6 lines, in several batches again.
        Command[] goods = [.. Widgets(), .. Enumerable.Repeat(0, 6).Select(_ => Issue(Dec(5), 1m, Plant))];
        var change = ToFifo(Jan1, basis);
        var h = ShortPagesTests.Company([.. GStockM2(), .. goods]);
        h.StopCosting();
        h.Run(Freight(Dec(10), "F-1", 10.03m));
        h.Run(new AdjustCost(Id(), W, Plant));
        var cost = InventoryStreams.Cost(Company, W, Plant);
        Assert.NotNull(Assert.Single(h.Kernel.State<CostState>(cost)!.Forwarding).Sharing);

        Error(h.Refuse(change), InventoryErrors.CostPending);
        h.StartCosting();
        h.Run(change);
        h.StopCosting();
        h.Run(Freight(Jan(5), "F-2", 7.07m));
        h.Run(new AdjustCost(Id(), W, Plant));
        Assert.Contains(h.Kernel.State<CostState>(cost)!.Forwarding, f => f.Earlier is not null);
        h.StartCosting();

        var whole = Books([.. goods, Freight(Dec(10), "F-1", 10.03m), change, Freight(Jan(5), "F-2", 7.07m)]);
        Assert.Equal(Balances(JournalOf(whole)), Balances(JournalOf(h)));
        Assert.Equal(ShortPagesTests.LineCosts(whole.Kernel), ShortPagesTests.LineCosts(h.Kernel));
        await AssertSettledAsync(h, (W, Plant));
    }

    [Fact]
    public async Task On_PostgreSQL_the_longer_histories_have_the_balances_of_a_worker_that_kept_up()
    {
        // [PROPERTY] COST133 on PostgreSQL. After the change costing runs only at the end, so every late cost there waits for others.
        var behind = 0;
        await AnyHistory.SampleAsync(
            async history =>
            {
                var (never, lines, had) = Book(history);
                var database = await postgres.CreateDatabaseAsync();
                await using var server = await Server.StartAsync(database);
                await server.RunAsync([.. Givens(), .. GStockM2(), .. TwoReceipts(history.Rule)]);
                var changed = false;
                foreach (var command in lines.Select(l => l.Command).OfType<Command>())
                {
                    await server.PostAsync(command);
                    if (!changed)
                    {
                        await server.CostAsync();
                    }

                    changed |= command is ChangeCostingMethod { PostingDate: var date } && date == Jan1;
                }

                behind += had.Late ? 1 : 0;
                await server.CostAsync();
                Assert.Equal(Balances(JournalOf(never)), Balances(await server.JournalAsync()));
                await AssertSettledAsync(server, database);
            },
            iter: PostgresHistories,
            threads: 1,
            print: Text);
        Assert.True(behind >= PostgresHistories / 3, $"Only {behind} of {PostgresHistories} histories had a late cost after the change.");
    }
}
