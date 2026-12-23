using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.ForwardingPages;

/// <summary>
/// #1005: a late cost on a FIFO layer goes on to everything that took goods from it (its takes), 1,000 takes per batch, and on an
/// average item to the lines booked after it, 500 per batch (docs/specs/manufacturing.md, *Forwarding is paged*): however many layers
/// the batch reaches and wherever the goods went. One command may touch 5,000 names. A batch that needs more is refused at every
/// event, so the item is never costed again and its month does not close. A batch stops at half of them. #943: the same where an average
/// item was received. The PostgreSQL half needs Docker.
/// </summary>
public sealed class ManyTakesTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private const string Long = "LONG";
    private const string Gadget = "GADGET";
    private const string Store = "STORE";

    /// <summary>GADGET (FIFO, actual cost) is made of 1 LONG.</summary>
    private static Command[] MadeOfLong => [Item(Gadget, "Gadget", "PCS", Products, CostingMethod.Fifo), Bom(Gadget, V1Code, Nov(1), Line(Long, 1m)), Certify(Gadget, V1Code)];

    private static readonly CommandContext Ctx = TestContexts.Default;

    /// <summary>A company on one of the kernels. Its costing services run when a test starts them.</summary>
    private sealed record World(
        IKernel Kernel,
        ICommittedReads Reads,
        Func<Task<IReadOnlyList<RecordedEvent>>> Log,
        Func<Task<IReadOnlyDictionary<StreamId, StreamSnapshot>>> Streams,
        Func<Task<JournalEntry[]>> Journal) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Kernel is IAsyncDisposable kernel ? kernel.DisposeAsync() : ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData(4, 500, false)]
    [InlineData(6, 500, false)]
    [InlineData(3, 1000, false)]
    [InlineData(3, 2000, false)]
    [InlineData(6, 500, true)]
    [InlineData(3, 1000, false, CostingMethod.Average)]
    public async Task Freight_on_several_lines_of_a_receipt_reaches_every_issue(int lines, int issues, bool postgreSql, CostingMethod method = CostingMethod.Fifo)
    {
        // [SCENARIO] #1005. Each receipt line is a layer and is issued on lines of 1. One invoice brings freight for all of them: that is
        // one movement, so no one can cost it in parts. #943: an average item shares the three out one after another.
        await using var world = await CompanyAsync(postgreSql, Received(lines, issues, Issued(Plant, lines * issues), method));
        await ServeAsync(world);
        var expense = await BalanceAsync(world, Adjustment);

        await RunAsync(world, Freight(lines, issues));
        await ServeAsync(world);

        if (method == CostingMethod.Fifo)
        {
            await AssertSharesAsync(world, Plant, lines * Late(issues), lines * issues);
        }

        Assert.Equal((lines * Late(issues), 0m), (await BalanceAsync(world, Adjustment) - expense, await OnHandAsync(world, Plant)));

        // A layer that waits for a later page keeps what it is told about the late cost (explain).
        var sources = (await world.Log()).Select(e => e.Event).OfType<CostApplied>().SelectMany(a => a.Shares).Select(s => s.Source).Distinct();
        Assert.EndsWith(" landed cost on GR-5", Assert.Single(sources));
        await AssertDoneAsync(world);
    }

    [Fact]
    public async Task Pages_of_several_layers_that_wait_at_once_are_passed_on()
    {
        // [SCENARIO] #1005 with #976. A person costs three late costs one by one, and each leaves a page of 1,000. A page goes on with
        // every layer that waits.
        await using var world = await CompanyAsync(false, Received(3, 2000, Issued(Plant, 6000)));
        await ServeAsync(world);
        var expense = await BalanceAsync(world, Adjustment);
        foreach (var line in new[] { 1, 2, 3 })
        {
            await RunAsync(world, ChargeInvoice(V4, $"F-{line}", Nov(10), "GR-5", line, Late(2000)));
            var version = (await world.Streams())[InventoryStreams.Stock(Company, Long, Plant)].Version;
            await RunAsync(world, new AdjustCost(Id(), Long, Plant, version, version));
        }

        Assert.Equal(3, ((CostState)(await world.Streams())[InventoryStreams.Cost(Company, Long, Plant)].State!).Forwarding.Count);
        await ServeAsync(world);

        await AssertSharesAsync(world, Plant, 3 * Late(2000), 6000);
        Assert.Equal((3 * Late(2000), 0m), (await BalanceAsync(world, Adjustment) - expense, await OnHandAsync(world, Plant)));
        await AssertDoneAsync(world);
    }

    [Theory]
    [InlineData(CostingMethod.Fifo)]
    [InlineData(CostingMethod.Average)]
    [InlineData(CostingMethod.Average, true)]
    public async Task Freight_on_a_receipt_that_a_thousand_orders_used_reaches_every_order(CostingMethod method, bool received = false)
    {
        // [SCENARIO] #1005. A small part: each order takes 1 of the receipt with a document of its own, and gets a notice of its own. The
        // average one went to SHOP first. A notice brings the freight there, and a batch goes over the 500 lines after it, with 5 names for
        // each. #943: or the orders take the average one where it was received, and its freight is shared out over them.
        var (at, moved) = ForOrders(method, 1000, received);
        await using var world = await CompanyAsync(false, Received(1, 1000, [.. MadeOfLong, .. moved], method));
        for (var i = 0; i < 1000; i++)
        {
            var order = OrderNo(await RunAsync(world, CreateOrder(Gadget, 1m, Nov(3), location: at)));
            await RunAsync(world, Release(order, Nov(3)));
            await RunAsync(world, Consume(order, Nov(4), Comp(1, 1m)));
        }

        await ServeAsync(world);
        await RunAsync(world, Freight(1, 1000));
        await ServeAsync(world);

        if (method == CostingMethod.Fifo)
        {
            await AssertSharesAsync(world, Plant, Late(1000), 1000);
        }

        Assert.Equal((2000m + Late(1000), 0m, 0m), (await BalanceAsync(world, Wip), await OnHandAsync(world, Plant), await OnHandAsync(world, Shop)));
        var orders = (await world.Streams()).Values.Select(s => s.State).OfType<ProductionCostState>().ToArray();
        Assert.Equal((1000, 2000m + Late(1000)), (orders.Length, orders.Sum(o => o.Charged)));
        await AssertDoneAsync(world);
    }

    [Theory]
    [InlineData(CostingMethod.Fifo)]
    [InlineData(CostingMethod.Average)]
    [InlineData(CostingMethod.Average, true)]
    public async Task Freight_on_a_receipt_that_600_orders_used_and_gave_back_stays_with_the_goods(CostingMethod method, bool received = false)
    {
        // [SCENARIO] #1005. The freight goes to each order with its piece and comes back with it, and the order hears of both. A line needs
        // more names than most here, so a batch has its number of them long before its number of takes or lines. (#943: where an average item
        // was received, what came back counts as never gone, so no order gets a share.)
        var (at, moved) = ForOrders(method, 600, received);
        await using var world = await CompanyAsync(false, Received(1, 600, [.. MadeOfLong, .. moved], method));
        var used = new List<string>();
        for (var i = 0; i < 600; i++)
        {
            var order = OrderNo(await RunAsync(world, CreateOrder(Gadget, 1m, Nov(3), location: at)));
            await RunAsync(world, Release(order, Nov(3)));
            used.Add(PostingNo(await RunAsync(world, Consume(order, Nov(4), Comp(1, 1m)))));
        }

        foreach (var posting in used)
        {
            await RunAsync(world, ReversePosting(posting, Nov(5)));
        }

        await ServeAsync(world);
        await RunAsync(world, Freight(1, 600));
        await ServeAsync(world);

        Assert.Equal((0m, 1200m + Late(600)), (await BalanceAsync(world, Wip), await OnHandAsync(world, at)));
        Assert.Equal(Enumerable.Repeat(0m, 600), (await world.Streams()).Values.Select(s => s.State).OfType<ProductionCostState>().Select(o => o.Charged));
        await AssertDoneAsync(world);
    }

    [Fact]
    public async Task Freight_on_a_receipt_that_one_order_took_piece_by_piece_reaches_the_order()
    {
        // [SCENARIO] #1005. One order takes 3,000 on lines of 1. The item passes the freight on in three pages, and the order hears of 1,000
        // lines with each.
        await using var world = await CompanyAsync(false, Received(1, 3000, MadeOfLong));
        var order = OrderNo(await RunAsync(world, CreateOrder(Gadget, 3000m, Nov(3))));
        await RunAsync(world, Release(order, Nov(3)));
        for (var i = 0; i < 6; i++)
        {
            await RunAsync(world, Consume(order, Nov(4), [.. Enumerable.Repeat(Comp(1, 1m), 500)]));
        }

        await ServeAsync(world);
        await RunAsync(world, Freight(1, 3000));
        await ServeAsync(world);

        await AssertSharesAsync(world, Plant, Late(3000), 3000);
        Assert.Equal((6000m + Late(3000), 0m), (await BalanceAsync(world, Wip), await OnHandAsync(world, Plant)));
        Assert.Equal(6000m + Late(3000), Assert.Single((await world.Streams()).Values.Select(s => s.State).OfType<ProductionCostState>()).Charged);
        await AssertDoneAsync(world);
    }

    [Fact]
    public async Task Freight_on_a_material_reaches_what_was_issued_of_every_order_that_used_it()
    {
        // [SCENARIO] #1005. 100 orders made 30 each, and all of it is issued on lines of 1. The item gets 100 notices of the same date, more
        // than it can apply in one batch.
        await using var world = await CompanyAsync(false, Received(1, 3000, MadeOfLong));
        for (var i = 0; i < 100; i++)
        {
            var order = OrderNo(await RunAsync(world, CreateOrder(Gadget, 30m, Nov(3))));
            await RunAsync(world, Release(order, Nov(3)));
            await RunAsync(world, Consume(order, Nov(4), Comp(1, 30m)));
            await RunAsync(world, Output(order, Nov(4), 30m));
        }

        foreach (var issue in Issued(Plant, 3000, item: Gadget))
        {
            await RunAsync(world, issue);
        }

        await ServeAsync(world);
        var expense = await BalanceAsync(world, Adjustment);

        await RunAsync(world, Freight(1, 3000));
        await ServeAsync(world);

        await AssertSharesAsync(world, Plant, Late(3000), 100);
        await AssertSharesAsync(world, Plant, Late(3000), 3000, Gadget);
        Assert.Equal(
            (Late(3000), 0m, 0m, 0m),
            (await BalanceAsync(world, Adjustment) - expense, await OnHandAsync(world, Plant), await BalanceAsync(world, Wip), await BalanceAsync(world, FinishedGoods)));
        await AssertDoneAsync(world, Gadget);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Freight_on_the_material_of_3000_single_pieces_reaches_each_of_them(bool issued)
    {
        // [SCENARIO] #1005. One order makes 3,000 and puts them out on lines of 1. They are still there, or issued on lines of 1. The freight on
        // the material changes the cost of every piece, and the order tells the item so with a line for each. A notice has at most 500 of
        // them, since it is applied in one batch.
        await using var world = await CompanyAsync(false, Received(1, 3000, MadeOfLong));
        var order = OrderNo(await RunAsync(world, CreateOrder(Gadget, 3000m, Nov(3))));
        await RunAsync(world, Release(order, Nov(3)));
        await RunAsync(world, Consume(order, Nov(4), Comp(1, 3000m)));
        for (var i = 0; i < 6; i++)
        {
            await RunAsync(world, OutputLines(order, Nov(4), [.. Enumerable.Repeat(new ProductionOutputLine(1m), 500)]));
        }

        foreach (var issue in issued ? Issued(Plant, 3000, item: Gadget) : [])
        {
            await RunAsync(world, issue);
        }

        await ServeAsync(world);
        var expense = await BalanceAsync(world, Adjustment);

        await RunAsync(world, Freight(1, 3000));
        await ServeAsync(world);

        await AssertSharesAsync(world, Plant, Late(3000), 1);
        await AssertSharesAsync(world, Plant, Late(3000), issued ? 3000 : 0, Gadget);
        Assert.Equal(
            (issued ? Late(3000) : 0m, 0m, 0m, issued ? 0m : 6000m + Late(3000)),
            (await BalanceAsync(world, Adjustment) - expense, await OnHandAsync(world, Plant), await BalanceAsync(world, Wip), await BalanceAsync(world, FinishedGoods)));
        var notices = (await world.Streams()).Values.Select(s => s.State).OfType<CostNoticeState>().Where(n => n.Target == InventoryM2Streams.StockTarget(Gadget, Plant));
        Assert.Equal(Enumerable.Repeat(500, 6), notices.Select(n => n.Lines.Count));
        await AssertDoneAsync(world, Gadget);
    }

    [Theory]
    [InlineData(CostingMethod.Fifo, false)]
    [InlineData(CostingMethod.Fifo, true)]
    [InlineData(CostingMethod.Average, false)]
    [InlineData(CostingMethod.Average, true)]
    public async Task A_service_that_stops_after_every_batch_applies_each_of_3000_lines_once(CostingMethod method, bool before)
    {
        // [SCENARIO] #1005. STORE got 3,000 and issued them on lines of 1. Notices of one date, each with at most 500 lines, tell it of the
        // freight. Before #1005 a notice could have all 3,000 lines. STORE could not apply that one, so the books may still hold it: it is
        // applied 500 lines at a time. The service ends whenever a batch is stored, before it hears so, and a new one starts over with
        // every event.
        await using var world = await CompanyAsync(false, Received(1, 3000, IssuedAtStore, method));
        await ServeAsync(world);
        var expense = await BalanceAsync(world, Adjustment);
        var kernel = await SendFreightAsync(world, "F-1", before);

        await ServeWithStopsAsync(kernel);

        var last = kernel.State<CostInboxState>(Inbox)!.Counter;
        (long, int?)[] steps = before
            ? [.. Enumerable.Range(1, 5).Select(part => (last - 1, (int?)(500 * part))), (last, null)]
            : [.. Enumerable.Range(1, (int)last).Select(n => ((long)n, (int?)null))];
        Assert.Equal(steps, kernel.RecordVersions.Where(v => v.Record == Inbox).TakeLast(steps.Length).Select(v => (CostInboxState)v.State).Select(i => (i.Applied, i.AppliedLines)));
        await ServeAsync(world);
        await AssertPassedOnAsync(world, method, expense, Late(3000));
    }

    [Fact]
    public async Task A_late_cost_that_comes_between_two_parts_of_an_old_notice_goes_behind_it()
    {
        // [SCENARIO] #1005. A person applies two parts of the old notice, with the command the period close suggests. Then a second freight
        // comes. Its notices get the next numbers, the old one stays as it was sent, and STORE goes on with its third part.
        await using var world = await CompanyAsync(false, Received(1, 3000, IssuedAtStore));
        await ServeAsync(world);
        var expense = await BalanceAsync(world, Adjustment);
        var kernel = await SendFreightAsync(world, "F-1", before: true);
        await RunAsync(world, new AdjustCost(Id(), Long, Store, Sources: new CostNoticeRun(7, 7)));
        await RunAsync(world, new AdjustCost(Id(), Long, Store, Sources: new CostNoticeRun(7, 7)));

        await SendFreightAsync(world, "F-2", before: false);
        Assert.Equal(new CostInboxState(Target, 13, 6, Nov(10)) { AppliedLines = 1000 }, kernel.State<CostInboxState>(Inbox));
        await ServeAsync(world);

        Assert.Single(kernel.RecordVersions, v => v.Record == Notice(7));
        await AssertPassedOnAsync(world, CostingMethod.Fifo, expense, 2 * Late(3000));
    }

    [Fact]
    public void An_inbox_is_stored_as_before_unless_its_next_notice_is_applied_in_part()
    {
        // [SCENARIO] #1005. Every row written before reads back, and one without a part is written the same.
        var inbox = new CostInboxState("stock:LONG:STORE", 7, 6, Nov(10));
        Assert.Equal("""{"target":"stock:LONG:STORE","counter":7,"applied":6,"pendingMinDate":"2026-11-10"}""", KernelJson.Serialize(inbox));
        Assert.Equal("""{"target":"stock:LONG:STORE","counter":7,"applied":6,"pendingMinDate":"2026-11-10","appliedLines":500}""", KernelJson.Serialize(inbox with { AppliedLines = 500 }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(false, CostingMethod.Average)]
    [InlineData(true, CostingMethod.Average)]
    public async Task Freight_on_a_receipt_that_was_moved_on_many_lines_follows_the_goods(bool issued, CostingMethod method = CostingMethod.Fifo)
    {
        // [SCENARIO] #1005, and #943 for the average item. 3,000 go from PLANT to SHOP on lines of 1, each a layer there, and stay or are
        // issued on lines of 1. PLANT passes the freight on in three pages, and SHOP hears of 1,000 lines with each.
        await using var world = await CompanyAsync(false, Received(1, 3000, [.. Moved(Plant, Shop), .. issued ? Issued(Shop, 3000) : []], method));
        await ServeAsync(world);
        var expense = await BalanceAsync(world, Adjustment);

        await RunAsync(world, Freight(1, 3000));
        await ServeAsync(world);

        if (method == CostingMethod.Fifo)
        {
            await AssertSharesAsync(world, Plant, Late(3000), 3000);
            await AssertSharesAsync(world, Shop, Late(3000), issued ? 3000 : 0);
        }

        Assert.Equal(
            (issued ? Late(3000) : 0m, 0m, issued ? 0m : 6000m + Late(3000)),
            (await BalanceAsync(world, Adjustment) - expense, await OnHandAsync(world, Plant), await OnHandAsync(world, Shop)));
        await AssertDoneAsync(world);
    }

    [Fact]
    public async Task Freight_on_goods_that_came_back_and_were_issued_again_reaches_the_second_issue()
    {
        // [SCENARIO] #1005. 1,000 are issued on lines of 1, both issues are reversed, so each piece is a layer of its own, and they are
        // issued again.
        await using var world = await CompanyAsync(
            false,
            Received(1, 1000, [.. Issued(Plant, 1000), new ReverseStockDocument(Id(), "ST-3", Nov(6)), new ReverseStockDocument(Id(), "ST-4", Nov(6)), .. Issued(Plant, 1000, day: 7)]));
        await ServeAsync(world);
        var expense = await BalanceAsync(world, Adjustment);

        await RunAsync(world, Freight(1, 1000));
        await ServeAsync(world);

        // The receipt's takes have the freight, and so have those of the layers the goods came back as.
        await AssertSharesAsync(world, Plant, 2 * Late(1000), 2000);
        Assert.Equal((Late(1000), 0m), (await BalanceAsync(world, Adjustment) - expense, await OnHandAsync(world, Plant)));
        await AssertDoneAsync(world);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Freight_on_an_average_receipt_is_shared_out_before_a_later_issue_is_costed(bool postgreSql, bool stops)
    {
        // [SCENARIO] #943. 3,000 of 4,000 are issued on lines of 1. The freight of 40.07 is for all 4,000: 30.05 of it goes to those lines, in
        // three batches, and 10.02 stays with the other 1,000. 500 of these are issued on the day of the freight, and cost half of what is
        // there once the 30.05 is out. Costed after the first batch, they would cost 10.02 more.
        await using var world = await CompanyAsync(postgreSql, Received(1, 4000, Issued(Plant, 3000), CostingMethod.Average));
        await ServeAsync(world);
        var expense = await BalanceAsync(world, Adjustment);

        await RunAsync(world, Freight(1, 4000));
        await RunAsync(world, StockOut(Nov(10), Plant, ILine(Long, 500m)));
        if (stops)
        {
            await ServeWithStopsAsync((InMemoryKernel)world.Kernel);
        }

        await ServeAsync(world);

        var shares = (await world.Log()).Select(e => e.Event).OfType<CostApplied>().SelectMany(a => a.Shares).ToArray();
        Assert.Equal((3000, 30.05m), (shares.Select(s => s.Take).Distinct().Count(), shares.Sum(s => s.Amount)));
        Assert.Equal((30.05m + 1005.01m, 1005.01m), (await BalanceAsync(world, Adjustment) - expense, await OnHandAsync(world, Plant)));
        await AssertDoneAsync(world);
    }

    [Fact]
    public async Task Freight_on_goods_that_customers_returned_stays_with_them()
    {
        // [SCENARIO] #943 with #911. Of 3,000, four shipments of 500 lines of 1 went out and three came back. The freight of 30.07 is shared
        // out over the one that is still out, 5.01, and then over the returned goods, 5.01, 5.02 and 5.01, which stay in stock. The second
        // return is reversed: its goods are sold again, with their 5.02. Nothing is invoiced, so only late costs are in the cost of sales.
        await using var world = await CompanyAsync(
            false,
            Received(
                1,
                3000,
                [
                    .. Enumerable.Range(1, 4).SelectMany(n => (Command[])
                    [
                        new CreateSalesOrder(Id(), C1, Nov(5), Plant, [.. Enumerable.Repeat(new SalesOrderLineInput(Long, 1m, 5.00m), 500)]), new ReleaseSalesOrder(Id(), $"SO-{n}"),
                        new PostSalesShipment(Id(), $"SO-{n}", Nov(5), [.. Enumerable.Range(1, 500).Select(line => new SalesShipmentLineInput(line, 1m))]),
                    ]),
                    .. Enumerable.Range(1, 3).Select(n => new PostSalesReturnReceipt(Id(), C1, Nov(6), [.. Enumerable.Range(1, 500).Select(line => new SalesReturnReceiptLineInput($"SH-{n}", line, 1m))])),
                ],
                CostingMethod.Average));
        await ServeAsync(world);

        await RunAsync(world, Freight(1, 3000));
        await ServeAsync(world);
        Assert.Equal((1000m, 5.01m, 5025.06m), (await BalanceAsync(world, Sni), await BalanceAsync(world, Cogs), await OnHandAsync(world, Plant)));

        await RunAsync(world, new ReverseSalesReturnReceipt(Id(), "SRT-2", Nov(12)));
        await ServeAsync(world);
        Assert.Equal((2000m, 10.03m, 4020.04m), (await BalanceAsync(world, Sni), await BalanceAsync(world, Cogs), await OnHandAsync(world, Plant)));
        await AssertDoneAsync(world);
    }

    [Theory]
    [InlineData(CostingMethod.Fifo)]
    [InlineData(CostingMethod.Average)]
    public async Task What_490_orders_give_back_on_the_day_of_the_freight_is_costed(CostingMethod method)
    {
        // [SCENARIO] #943. The freight and the goods that come back are movements of one day, 491 lines, so one batch could cost them all. A line
        // that comes back needs about 7 names, and passing the freight on needs more. A batch takes no further movement when there may be
        // too few names left for that.
        await using var world = await CompanyAsync(false, Received(1, 490, MadeOfLong, method));
        var used = new List<string>();
        for (var i = 0; i < 490; i++)
        {
            var order = OrderNo(await RunAsync(world, CreateOrder(Gadget, 1m, Nov(3))));
            await RunAsync(world, Release(order, Nov(3)));
            used.Add(PostingNo(await RunAsync(world, Consume(order, Nov(4), Comp(1, 1m)))));
        }

        await ServeAsync(world);
        await RunAsync(world, Freight(1, 490));
        foreach (var posting in used)
        {
            await RunAsync(world, ReversePosting(posting, Nov(10)));
        }

        await ServeAsync(world);

        Assert.Equal((0m, 980m + Late(490)), (await BalanceAsync(world, Wip), await OnHandAsync(world, Plant)));
        await AssertDoneAsync(world);
    }

    [Fact]
    public async Task Returns_of_500_shipments_that_are_reversed_on_one_day_are_costed()
    {
        // [SCENARIO] #943. No late cost here. Costing the reversal of a return takes 11 names: it reads the return and its shipment too, and
        // each is a document of its own. One batch of 500 lines would need 5,500.
        await using var world = await CompanyAsync(
            false,
            Received(
                1,
                500,
                [
                    .. Enumerable.Range(1, 500).SelectMany(n => (Command[])
                    [
                        new CreateSalesOrder(Id(), C1, Nov(5), Plant, [new SalesOrderLineInput(Long, 1m, 5.00m)]), new ReleaseSalesOrder(Id(), $"SO-{n}"),
                        new PostSalesShipment(Id(), $"SO-{n}", Nov(5), [new SalesShipmentLineInput(1, 1m)]),
                    ]),
                    .. Enumerable.Range(1, 500).Select(n => new PostSalesReturnReceipt(Id(), C1, Nov(6), [new SalesReturnReceiptLineInput($"SH-{n}", 1, 1m)])),
                    .. Enumerable.Range(1, 500).Select(n => new ReverseSalesReturnReceipt(Id(), $"SRT-{n}", Nov(7))),
                ]));
        await ServeAsync(world);

        Assert.Equal((1000m, 0m), (await BalanceAsync(world, Sni), await OnHandAsync(world, Plant)));
        await AssertDoneAsync(world);
    }

    [Theory]
    [InlineData(CostingMethod.Fifo)]
    [InlineData(CostingMethod.Specific)]
    public async Task Six_issues_of_one_day_that_take_500_layers_each_are_costed(CostingMethod method)
    {
        // [SCENARIO] #1020. No late cost here. 3,000 pieces came on lines of their own, so each is a layer. Six issues of 500 are booked on one day before the
        // costing service gets to them. A layer that goods leave needs two names, so one batch of all six would need over 6,000. With lots each receipt is one,
        // and the last one is issued first. A large lot that came before them stays: the issues do not take the oldest layer.
        var lots = method == CostingMethod.Specific;
        string? Lot(int receipt) => lots ? $"L-{receipt}" : null;
        await using var world = await CompanyAsync(
            false,
            [
                Item(Long, "Many layers", "PCS", Goods, method, lots ? ItemTracking.Lot : ItemTracking.None),
                .. lots ? [StockIn(Nov(2), Plant, RLine(Long, 9000m, 2.00m, "L-LARGE"))] : Array.Empty<Command>(),
                .. Enumerable.Range(0, 6).Select(n => StockIn(Nov(2), Plant, [.. Prices(n * 500, 500).Select(price => RLine(Long, 1m, price, Lot(n)))])),
                .. Enumerable.Range(0, 6).Select(n => StockOut(Nov(5), Plant, ILine(Long, 500m, Lot(5 - n)))),
            ]);
        await ServeAsync(world);

        // Four fit in one batch.
        Assert.Equal([4, 2], await BatchesAsync(world, -500m));
        Assert.Equal(Enumerable.Range(0, 6).Select(n => Prices((lots ? 5 - n : n) * 500, 500).Sum()), await CostsAsync(world, -500m));
        Assert.Equal(lots ? 18_000m : 0m, await OnHandAsync(world, Plant));
        await AssertDoneAsync(world);
    }

    [Fact]
    public async Task A_lot_is_issued_on_a_day_with_499_receipts_while_3100_older_ones_are_open()
    {
        // [SCENARIO] #1020. A line that names a lot looks at every receipt with goods left. The 499 receipts of that day need about 2,000 names in the batch, and the
        // issue after them one for each of the 3,100 older ones, which are of another lot. By itself it fits.
        await using var world = await CompanyAsync(
            false,
            [
                Item(Long, "Many receipts", "PCS", Goods, CostingMethod.Specific, ItemTracking.Lot),
                .. Prices(0, 3100).Select(price => StockIn(Nov(2), Plant, RLine(Long, 1m, price, "L-1"))),
                .. Prices(3100, 499).Select(price => StockIn(Nov(5), Plant, RLine(Long, 1m, price, "L-2"))),
                StockOut(Nov(5), Plant, ILine(Long, 1m, "L-2")),
            ]);
        await ServeAsync(world);

        Assert.Equal([1], await BatchesAsync(world, -1m));
        Assert.Equal(Prices(3100, 1), await CostsAsync(world, -1m));
        Assert.Equal(Prices(0, 3599).Sum() - Prices(3100, 1).Sum(), await OnHandAsync(world, Plant));
        await AssertDoneAsync(world);
    }

    [Theory]
    [InlineData(5, 500, 5, false)]
    [InlineData(2, 850, 4, true)]
    [InlineData(2, 2000, 8, false)]
    public async Task Issues_that_took_from_many_layers_are_reversed_on_one_day(int issues, int layers, int receipts, bool sentBack)
    {
        // [SCENARIO] #1020. Goods that come back bring what each layer they were taken from got of late costs, here the freight. For that the batch needs two names
        // a layer, or three when something was taken from it before: a piece that was sent back to the vendor. All reversals of the day would need over 5,000.
        var lines = issues * layers / receipts;
        var freight = Enumerable.Range(0, issues * layers).Select(i => (sentBack ? 2 : 1) * (0.01m + (i % 7 * 0.01m))).ToArray();
        await using var world = await CompanyAsync(
            false,
            [
                CreateV4(), LateCostRule(2, Nov(1)), Item(Long, "Many layers", "PCS", Goods, CostingMethod.Fifo),
                .. Enumerable.Range(0, receipts).SelectMany(n => (Command[])
                [
                    Po(V1, Nov(2), Plant, [.. Prices(n * lines, lines).Select(price => PoLine(Long, sentBack ? 2m : 1m, price))]), IssuePo($"PO-{n + 4}"),
                    Receive($"PO-{n + 4}", Nov(2), [.. Enumerable.Range(1, lines).Select(l => RcLine(l, sentBack ? 2m : 1m))]),
                ]),
                .. Enumerable.Range(0, sentBack ? receipts : 0).Select(n =>
                    new PostPurchaseReturnShipment(Id(), V1, Nov(3), [.. Enumerable.Range(1, lines).Select(l => new PurchaseReturnShipmentLineInput($"GR-{n + 5}", l, 1m))])),
            ]);
        var posted = new List<string>();
        for (var n = 0; n < issues; n++)
        {
            posted.Add(No(await RunAsync(world, StockOut(Nov(5), Plant, ILine(Long, layers))), InventoryNumberSeries.Stock));
        }

        for (var n = 0; n < receipts; n++)
        {
            await RunAsync(world, new PostPurchaseInvoice(
                Id(), V4, $"F-{n}", Nov(10), Nov(10), [.. Enumerable.Range(0, lines).Select(l => new PurchaseLine("Freight", 1m, freight[(n * lines) + l], Account: null).WithCharge($"GR-{n + 5}", l + 1))]));
        }

        await ServeAsync(world);
        foreach (var document in posted)
        {
            await RunAsync(world, new ReverseStockDocument(Id(), document, Nov(12)));
        }

        await ServeAsync(world);

        // All but the last fit in one batch.
        var goods = Enumerable.Range(0, issues).Select(n => Prices(n * layers, layers).Sum()).ToArray();
        var late = freight.Select(f => sentBack ? f / 2 : f).ToArray();
        Assert.Equal([issues - 1, 1], await BatchesAsync(world, layers));
        Assert.Equal(goods, await CostsAsync(world, -layers));
        Assert.Equal(goods.Select((cost, n) => cost + late.Skip(n * layers).Take(layers).Sum()), await CostsAsync(world, layers));
        Assert.Equal(goods.Sum() + late.Sum(), await OnHandAsync(world, Plant));
        await AssertDoneAsync(world);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_comes_to_a_shipment_with_1500_returns_after_a_large_issue_is_costed(bool freight)
    {
        // [SCENARIO] #1020. The freight on a shipment's goods comes back with them, and each return gets what the ones before it did not. So to cost one more the
        // batch reads all 1,500. A further freight goes on to all of them at once. The issue booked before it that day takes 2,000 layers, which need 4,000 names.
        await using var world = await CompanyAsync(
            false,
            Received(
                1,
                1600,
                [
                    new CreateSalesOrder(Id(), C1, Nov(5), Plant, [new SalesOrderLineInput(Long, 1600m, 5.00m)]), new ReleaseSalesOrder(Id(), "SO-1"),
                    new PostSalesShipment(Id(), "SO-1", Nov(5), [new SalesShipmentLineInput(1, 1600m)]), Freight(1, 1600),
                    .. Enumerable.Repeat(0, 1500).Select(_ => new PostSalesReturnReceipt(Id(), C1, Nov(11), [new SalesReturnReceiptLineInput("SH-1", 1, 1m)])),
                    StockIn(Nov(11), Plant, [.. Prices(0, 500).Select(price => RLine(Long, 1m, price))]),
                ]));
        await ServeAsync(world);
        await RunAsync(world, StockOut(Nov(12), Plant, ILine(Long, 2000m)));
        await RunAsync(world, freight ? ChargeInvoice(V4, "F-2", Nov(12), "GR-5", 1, Late(1600)) : new PostSalesReturnReceipt(Id(), C1, Nov(12), [new SalesReturnReceiptLineInput("SH-1", 1, 1m)]));
        await ServeAsync(world);

        // 16.07 of freight on 1,600: 1,500 pieces bring 15.07 back, and one more brings 0.01. Of both freights, 32.14, they have 30.13; 2.01 is for the 100 that are out.
        Assert.Equal([1], await BatchesAsync(world, -2000m));
        Assert.Equal([3000m + 15.07m + Prices(0, 500).Sum()], await CostsAsync(world, -2000m));
        Assert.Equal(freight ? (0m, 2.01m) : (2.01m, 0.99m), (await OnHandAsync(world, Plant), await BalanceAsync(world, Cogs)));
        await AssertDoneAsync(world);
    }

    /// <summary>The prices of so many receipt lines: no two that follow each other are the same.</summary>
    private static IEnumerable<decimal> Prices(int from, int count) => Enumerable.Range(from, count).Select(i => 1.00m + (i % 97 * 0.01m));

    /// <summary>How many lines each batch has that costed a line of this quantity.</summary>
    private static async Task<IEnumerable<int>> BatchesAsync(World world, decimal quantity) =>
        (await world.Log()).Select(e => e.Event).OfType<CostApplied>().Where(a => a.Lines.Any(l => l.Quantity == quantity)).Select(a => a.Lines.Count);

    /// <summary>What the lines of this quantity cost, in the order they were booked.</summary>
    private static async Task<IEnumerable<decimal>> CostsAsync(World world, decimal quantity) =>
        (await world.Log()).Select(e => e.Event).OfType<CostApplied>().SelectMany(a => a.Lines).Where(l => l.Quantity == quantity).Select(l => l.Actual);

    /// <summary>STORE's inbox, and its notices.</summary>
    private static string Target => InventoryM2Streams.StockTarget(Long, Store);

    private static StreamId Inbox => InventoryM2Streams.CostInbox(Company, Target);

    private static StreamId Notice(long n) => InventoryM2Streams.CostNotice(Company, Target, n);

    /// <summary>
    /// A freight invoice for GR-5, passed on at PLANT and at SHOP and not at STORE yet: its notices of at most 500 lines wait there. With
    /// <paramref name="before"/> it is one of 3,000 lines instead, as it could be before #1005, and the others count as applied.
    /// </summary>
    private static async Task<InMemoryKernel> SendFreightAsync(World world, string invoice, bool before)
    {
        var kernel = (InMemoryKernel)world.Kernel;
        await RunAsync(world, Freight(1, 3000, invoice));
        foreach (var location in new[] { Plant, Shop })
        {
            do
            {
                await RunAsync(world, new AdjustCost(Id(), Long, location));
            }
            while (kernel.State<CostState>(InventoryStreams.Cost(Company, Long, location))!.Forwarding.Count > 0);
        }

        if (before)
        {
            var last = kernel.State<CostInboxState>(Inbox)!.Counter;
            var sent = Enumerable.Range(1, (int)last).Select(n => kernel.State<CostNoticeState>(Notice(n))!).ToArray();
            Assert.Equal((500, 3000), (sent.Max(n => n.Lines.Count), sent.Sum(n => n.Lines.Count)));
            kernel.SeedRecord(Notice(last + 1), sent[0] with { N = last + 1, Lines = [.. sent.SelectMany(n => n.Lines)] });
            kernel.SeedRecord(Inbox, new CostInboxState(Target, last + 1, last, Nov(10)));
        }

        return kernel;
    }

    /// <summary>The costing service, which ends whenever a batch is stored. A new one starts over with every event, until nothing is left.</summary>
    private static async Task ServeWithStopsAsync(InMemoryKernel kernel)
    {
        for (var stopped = true; stopped;)
        {
            stopped = false;
            using var running = new CancellationTokenSource();
            var service = new CostingWorker(new StoppingKernel(kernel, running), kernel, Ctx.Tenant);
            try
            {
                foreach (var recorded in kernel.Log)
                {
                    await service.HandleAsync(recorded, running.Token);
                }
            }
            catch (OperationCanceledException) when (running.IsCancellationRequested)
            {
                stopped = true;
            }
        }
    }

    /// <summary>Ends the work of a service once a batch is stored, before the service hears so. The same command once more changes nothing.</summary>
    private sealed class StoppingKernel(InMemoryKernel kernel, CancellationTokenSource running) : IKernel
    {
        public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) => kernel.SimulateAsync(context, plan, cancellationToken);

        public async Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default)
        {
            var result = await kernel.ExecuteAsync(context, plan, cancellationToken);
            Assert.False(result.Duplicate, "The batch has the id of an earlier one.");
            if (result.Committed)
            {
                var events = kernel.Log.Count;
                Assert.True((await kernel.ExecuteAsync(context, plan, cancellationToken)).Duplicate);
                Assert.Equal(events, kernel.Log.Count);
                await running.CancelAsync();
                cancellationToken.ThrowIfCancellationRequested();
            }

            return result;
        }
    }

    /// <summary>The freight followed the 3,000 pieces to STORE and on with their issue.</summary>
    private static async Task AssertPassedOnAsync(World world, CostingMethod method, decimal expense, decimal late)
    {
        if (method == CostingMethod.Fifo)
        {
            await AssertSharesAsync(world, Plant, late, 1);
            await AssertSharesAsync(world, Shop, late, 3000);
            await AssertSharesAsync(world, Store, late, 3000);
        }

        Assert.Equal(
            (late, 0m, 0m, 0m),
            (await BalanceAsync(world, Adjustment) - expense, await OnHandAsync(world, Plant), await OnHandAsync(world, Shop), await OnHandAsync(world, Store)));
        await AssertDoneAsync(world);
    }

    /// <summary>What a layer of <paramref name="pieces"/> gets: 0.01 for each, and 0.07 more, which only some of them get.</summary>
    private static decimal Late(int pieces) => (pieces * 0.01m) + 0.07m;

    /// <summary>LONG (late-cost rule 2) at 2.00: GR-5 brings <paramref name="lines"/> lines of <paramref name="pieces"/> to PLANT.</summary>
    private static Command[] Received(int lines, int pieces, Command[] then, CostingMethod method = CostingMethod.Fifo) =>
    [
        CreateV4(), LateCostRule(2, Nov(1)), Item(Long, "Many takes", "PCS", Goods, method),
        Po(V1, Nov(2), Plant, [.. Enumerable.Repeat(PoLine(Long, pieces, 2.00m), lines)]), IssuePo("PO-4"),
        Receive("PO-4", Nov(2), [.. Enumerable.Range(1, lines).Select(l => RcLine(l, pieces))]),
        .. then,
    ];

    /// <summary>3,000 go from PLANT to SHOP on one line, from there to STORE on lines of 1, and are issued on lines of 1.</summary>
    private static Command[] IssuedAtStore =>
    [
        new CreateLocation(Id(), Store, "Store"), new PostStockTransfer(Id(), Nov(3), Plant, Shop, [new StockTransferLine(Long, 3000m)]),
        .. Moved(Shop, Store), .. Issued(Store, 3000),
    ];

    /// <summary>Where orders take LONG from: where it was received, or (an average item) at SHOP, where it went on one line.</summary>
    private static (string At, Command[] Moved) ForOrders(CostingMethod method, int pieces, bool received) => method == CostingMethod.Fifo || received
        ? (Plant, [])
        : (Shop, [new PostStockTransfer(Id(), Nov(3), Plant, Shop, [new StockTransferLine(Long, pieces)])]);

    /// <summary>3,000 go from one location to another on 3 Nov, on lines of 1.</summary>
    private static Command[] Moved(string from, string to) =>
        [.. Enumerable.Repeat(0, 6).Select(_ => new PostStockTransfer(Id(), Nov(3), from, to, [.. Enumerable.Repeat(new StockTransferLine(Long, 1m), 500)]))];

    /// <summary>Issues of 500 lines of 1.</summary>
    private static Command[] Issued(string location, int pieces, int day = 5, string item = Long) =>
        [.. Enumerable.Repeat(0, pieces / 500).Select(_ => StockOut(Nov(day), location, [.. Enumerable.Repeat(ILine(item, 1m), 500)]))];

    /// <summary>One freight invoice of 10 Nov with a line for each line of GR-5.</summary>
    private static PostPurchaseInvoice Freight(int lines, int pieces, string invoice = "F-1") => new(
        Id(), V4, invoice, Nov(10), Nov(10), [.. Enumerable.Range(1, lines).Select(l => new PurchaseLine("Freight", 1m, Late(pieces), Account: null).WithCharge("GR-5", l))]);

    private async Task<World> CompanyAsync(bool postgreSql, Command[] goods)
    {
        World world;
        if (postgreSql)
        {
            var kernel = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), TestModules(), new PostgresKernelOptions { Time = new FixedClock(ClockNow) }, Ct);
            world = new World(
                kernel, kernel, () => kernel.ReadLogAsync(Ct), () => kernel.StreamsAsync(Ct), async () => [.. (await kernel.ReadJournalAsync(Ct)).Select(e => e.Entry)]);
        }
        else
        {
            var kernel = ClockedKernel([]);
            world = new World(
                kernel, kernel, () => Task.FromResult(kernel.Log), () => Task.FromResult(kernel.Streams()), () => Task.FromResult(kernel.Journal.Select(e => e.Entry).ToArray()));
        }

        foreach (var command in (Command[])[.. Givens(), .. GStockM2(), .. goods])
        {
            await RunAsync(world, command);
        }

        return world;
    }

    private static async Task<ExecutionResult> RunAsync(World world, Command command)
    {
        var result = await world.Kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        return result;
    }

    /// <summary>
    /// Both costing services, started now: they read every event, also those of their own batches. None of the batches is refused, and
    /// none passes a late cost on to more than 1,000 takes or, but for its entries and its event, touches more than 2,500 names for it.
    /// One that also costs a day's movements may have used them for those: it gets 500 more, which is still less than the 5,000 of a plan.
    /// </summary>
    private static async Task ServeAsync(World world)
    {
        var (costing, production) = (new CostingWorker(world.Kernel, world.Reads, Ctx.Tenant), new ProductionCostingWorker(world.Kernel, world.Reads, Ctx.Tenant));
        var sent = new List<(string Of, CostBatchOutcome Outcome, string? Error)>();
        var delivered = 0;
        for (var events = await world.Log(); delivered < events.Count; events = await world.Log())
        {
            for (; delivered < events.Count; delivered++)
            {
                sent.AddRange((await costing.HandleAsync(events[delivered], Ct)).Select(a => ($"{a.ItemNo} at {a.LocationCode}", a.Outcome, a.Error?.Code)));
                sent.AddRange((await production.HandleAsync(events[delivered], Ct)).Select(a => (a.OrderNo, a.Outcome, a.Error?.Code)));
            }
        }

        var refused = sent.Where(a => a.Outcome == CostBatchOutcome.Refused).Select(a => $"{a.Of}: {a.Error}").ToArray();
        Assert.True(refused.Length == 0, $"{refused.Length} of {sent.Count} batches are refused ({string.Join(", ", refused.Distinct())}).");
        var log = await world.Log();
        Assert.DoesNotContain(log.Select(e => e.Event).OfType<CostApplied>().Select(a => a.Shares.Count), takes => takes > 1000);
        if (world.Kernel is InMemoryKernel kernel)
        {
            Assert.InRange(MostNames(log, a => a is { Shares.Count: > 100, Lines.Count: <= 1 }), 0, 2_520);
            Assert.InRange(MostNames(log, a => a.Lines.Count > 1), 0, 4_950);

            // The audit leaves out the row of each line that is costed (inventory.cost-movement), which the kernel counts too.
            int MostNames(IReadOnlyList<RecordedEvent> all, Func<CostApplied, bool> these) =>
                all.Where(e => e.Event is CostApplied applied && these(applied)).Select(e => PageKit.AuditNames(kernel, e.CommandId).Count + ((CostApplied)e.Event).Lines.Count).DefaultIfEmpty().Max();
        }
    }

    /// <summary>
    /// The item's layers at the location got <paramref name="late"/> in all, and each of their <paramref name="takes"/> takes has its part
    /// of its layer's R: round(R × T_j / in) − round(R × T_(j−1) / in), whatever page it came with.
    /// </summary>
    private static async Task AssertSharesAsync(World world, string location, decimal late, int takes, string item = Long)
    {
        var states = (await world.Streams()).Values.Select(s => s.State).ToArray();
        var layers = states.OfType<CostLayerState>().Where(l => l.ItemNo == item && l.LocationCode == location).ToDictionary(l => (l.Version, l.Line));
        var taken = states.OfType<CostTakeState>().Where(t => t.ItemNo == item && t.LocationCode == location).ToArray();
        Assert.Equal((late, takes), (layers.Values.Sum(l => l.Revaluation), taken.Length));
        foreach (var take in taken)
        {
            var layer = layers[(take.LayerVersion, take.LayerLine)];
            var share = Round2(layer.Revaluation * take.Cumulative / layer.QuantityIn) - Round2(layer.Revaluation * (take.Cumulative - take.Quantity) / layer.QuantityIn);
            Assert.Equal((take.LayerVersion, take.LayerLine, take.N, share), (take.LayerVersion, take.LayerLine, take.N, take.ShareForwarded));
        }
    }

    /// <summary>Nothing is left to cost: services started again post nothing, <c>cost.adjust</c> finds nothing and November closes.</summary>
    private static async Task AssertDoneAsync(World world, string item = Long)
    {
        var (events, entries) = ((await world.Log()).Count, (await world.Journal()).Length);
        await ServeAsync(world);
        Assert.Equal((events, entries), ((await world.Log()).Count, (await world.Journal()).Length));
        foreach (var location in new[] { Plant, Shop })
        {
            var last = await world.Kernel.ExecuteAsync(Ctx, CommandPlan.Of(new AdjustCost(Id(), item, location)), Ct);
            Assert.Equal(InventoryErrors.CostUpToDate, Assert.Single(last.Errors).Code);
        }

        var closed = await world.Kernel.ExecuteAsync(Ctx, CommandPlan.Of(new ClosePeriod(Id(), Nov(1))), Ct);
        Assert.True(closed.Committed, Json(closed.Errors));
    }

    private static Task<decimal> OnHandAsync(World world, string location) => BalanceAsync(world, InventoryAccount, new StockRef(Long, location));

    private static async Task<decimal> BalanceAsync(World world, string account, StockRef? stock = null) =>
        (await world.Journal()).SelectMany(e => e.Lines).Where(l => l.Ledger is null && l.Account == account && (stock is null || l.Stock == stock)).Sum(l => l.Amount.Amount);
}
