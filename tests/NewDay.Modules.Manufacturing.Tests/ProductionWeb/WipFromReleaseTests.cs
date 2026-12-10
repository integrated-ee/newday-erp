using System.Text.Json.Nodes;
using CsCheck;
using NewDay.Kernel;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ProductionWeb.ProductionWebKit;

namespace NewDay.Modules.Manufacturing.Tests.ProductionWeb;

/// <summary>
/// docs/specs/manufacturing.md, "Amendment: month-end settlement and the WIP row" A2 (#596, decision 92): an order is in
/// <c>production.wip</c> (and <c>production.wip-reconciliation</c>) from its release on, whether or not the production
/// costing worker has run; a draft, and an order cancelled as a draft, never. MF288–MF291 as scenarios, MF292 as a
/// property. Every list read goes through <see cref="ProductionWebKit.RowsAsync"/>, which checks the O(page) bound (MF181).
/// </summary>
public sealed class WipFromReleaseTests
{
    private const string WipList = "production.wip";
    private const string Reconciliation = "production.wip-reconciliation";

    private static readonly DateOnly Today = Nov(20);

    private static Task<List<JsonObject>> Open(ManufacturingHarness h) => RowsAsync(h.Kernel, WipList, Today);

    private static Task<List<JsonObject>> Closed(ManufacturingHarness h) => RowsAsync(h.Kernel, WipList, Today, Request(Filters(("closed", "true"))));

    private static Task<List<JsonObject>> ForOrder(ManufacturingHarness h, string order) => RowsAsync(h.Kernel, WipList, Today, Request(Filters(("orderNo", order))));

    private static (string Order, string Status, decimal Charged, decimal Attributed, decimal Wip, bool Pending) Row(JsonObject r) =>
        (Txt(r, "orderNo"), Txt(r, "status"), Num(r, "charged"), Num(r, "attributed"), Num(r, "wip"), Bool(r, "costPending"));

    [Fact]
    public async Task MF288_a_draft_order_is_not_listed()
    {
        // [SCENARIO] MF288
        var h = NewHarness();
        var order = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));

        Assert.DoesNotContain(order, Col(await Open(h), "orderNo"));
        Assert.DoesNotContain(order, Col(await Closed(h), "orderNo"));
        Assert.Empty(await ForOrder(h, order));
        Assert.DoesNotContain(order, Col(await RowsAsync(h.Kernel, Reconciliation, Today), "orderNo"));
    }

    [Fact]
    public async Task MF289_a_released_order_is_listed_before_the_worker_runs_with_cost_pending()
    {
        // [SCENARIO] MF289
        var h = NewHarness();
        var order = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));
        h.StopProduction();
        h.Run(Release(order, Nov(2)));
        Assert.Null(CostOf(h.Kernel, order));

        var before = (order, "released", 0.00m, 0.00m, 0.00m, true);
        Assert.Equal([before], (await Open(h)).Select(Row));
        Assert.Equal([before], (await ForOrder(h, order)).Select(Row));
        Assert.Empty(await Closed(h));

        h.StartProduction();

        var after = (order, "released", 0.00m, 0.00m, 0.00m, false);
        Assert.Equal([after], (await Open(h)).Select(Row));
        Assert.Equal([after], (await ForOrder(h, order)).Select(Row));
    }

    [Fact]
    public async Task MF290_the_reconciliation_shows_the_ledger_WIP_of_an_order_without_a_cost_stream_as_its_difference()
    {
        // [SCENARIO] MF290
        var h = NewHarness();
        var order = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));
        h.Stop();
        h.Run(Release(order, Nov(2)));
        h.Run(Consume(order, Nov(3), Comp(1, 42m), Comp(2, 160m), Comp(3, 5m, lot: "L-R1")));
        Assert.Null(CostOf(h.Kernel, order));
        Assert.Equal(237.83m, WipOf(h.Kernel, order));

        Assert.Equal([(order, "released", 0.00m, 0.00m, 0.00m, true)], (await Open(h)).Select(Row));
        var pending = Assert.Single(await RowsAsync(h.Kernel, Reconciliation, Today, Request(Filters(("orderNo", order)))));
        Assert.Equal((order, 237.83m, 0.00m, 0.00m, 237.83m), (Txt(pending, "orderNo"), Num(pending, "ledgerWip"), Num(pending, "charged"), Num(pending, "attributed"), Num(pending, "difference")));

        h.Start();

        Assert.Equal([(order, "released", 235.33m, 0.00m, 235.33m, false)], (await Open(h)).Select(Row));
        var caught = Assert.Single(await RowsAsync(h.Kernel, Reconciliation, Today, Request(Filters(("orderNo", order)))));
        Assert.Equal((235.33m, 235.33m, 0.00m, 0.00m), (Num(caught, "ledgerWip"), Num(caught, "charged"), Num(caught, "attributed"), Num(caught, "difference")));
    }

    [Fact]
    public async Task MF291_a_cancelled_order_that_was_released_is_listed_closed_and_one_cancelled_as_a_draft_never()
    {
        // [SCENARIO] MF291
        var h = NewHarness();
        h.StopProduction();
        var mo7 = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));
        h.Run(Release(mo7, Nov(2)));
        h.Run(new CancelProductionOrder(Id(), mo7)); // the default context's reason
        var mo8 = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));
        h.Run(new CancelProductionOrder(Id(), mo8));
        Assert.Null(CostOf(h.Kernel, mo7));

        Assert.Empty(await Open(h));
        Assert.Equal([(mo7, "cancelled", 0.00m, true)], (await Closed(h)).Select(r => (Txt(r, "orderNo"), Txt(r, "status"), Num(r, "wip"), Bool(r, "costPending"))));
        Assert.Empty(await ForOrder(h, mo8));

        h.StartProduction();

        Assert.Empty(await Open(h));
        // With the worker caught up no row has costPending (MF292).
        Assert.Equal([(mo7, "cancelled", 0.00m, false)], (await Closed(h)).Select(r => (Txt(r, "orderNo"), Txt(r, "status"), Num(r, "wip"), Bool(r, "costPending"))));
        Assert.Empty(await ForOrder(h, mo8));
        Assert.DoesNotContain(mo8, Col(await RowsAsync(h.Kernel, Reconciliation, Today), "orderNo"));
    }

    // --- MF292 (property) -------------------------------------------------------------------------------------------------

    private static readonly Gen<(int Kind, int Pick, int Qty)> Step = Gen.Select(Gen.Int[0, 8], Gen.Int[0, 99], Gen.Int[1, 4]);

    /// <summary>The orders listed (open and closed=true) are exactly the orders ever released, in the right partition.</summary>
    private static async Task ListedAreTheReleased(ManufacturingHarness h, HashSet<string> released)
    {
        var open = await RowsAsync(h.Kernel, WipList, Today, Request(limit: 3));
        var closed = await RowsAsync(h.Kernel, WipList, Today, Request(Filters(("closed", "true")), limit: 3));
        var listed = open.Concat(closed).Select(r => Txt(r, "orderNo")).ToArray();
        Assert.Equal(listed.Length, listed.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(released.Order(StringComparer.Ordinal), listed.Order(StringComparer.Ordinal));
        Assert.All(open, r => Assert.Equal("released", Txt(r, "status")));
        Assert.All(closed, r => Assert.Contains(Txt(r, "status"), new[] { "closed", "cancelled" }));
        foreach (var row in open.Concat(closed))
        {
            var order = Order(h.Kernel, Txt(row, "orderNo"))!;
            Assert.Equal(order.Status.ToString().ToLowerInvariant(), Txt(row, "status"));
        }

        var reconciled = Col(await RowsAsync(h.Kernel, Reconciliation, Today, Request(limit: 3)), "orderNo");
        Assert.Equal(released.Order(StringComparer.Ordinal), reconciled.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void MF292_property_the_listed_orders_are_the_released_ones_whether_or_not_the_workers_ran()
    {
        // [SCENARIO] MF292: random creates, releases, consumptions, outputs, closes, reopens and cancellations on KIT and
        // TABLE orders, with the workers stopped and started at random; after every step the listed orders are exactly
        // those ever released. Caught up: no costPending, MF176 (Σ wip = the production-referenced WIP balance, per order
        // and overall) and MF110 (reconciliation difference 0).
        Step.Array[3, 16].Sample(
            steps =>
            {
                var h = NewHarness();
                var orders = new List<string>();
                var released = new HashSet<string>(StringComparer.Ordinal);
                var date = Nov(2);
                foreach (var (kind, pick, qty) in steps)
                {
                    date = date.AddDays(1);
                    var o = orders.Count == 0 ? null : orders[pick % orders.Count];
                    if (kind == 8)
                    {
                        if (h.ProductionStopped)
                        {
                            h.Start();
                        }
                        else if (pick % 2 == 0)
                        {
                            h.StopProduction();
                        }
                        else
                        {
                            h.Stop();
                        }

                        continue;
                    }

                    Command? command = kind switch
                    {
                        0 => CreateOrder(pick % 2 == 0 ? K : T, 10m, Nov(2)),
                        1 when o is not null => Release(o, date),
                        2 when o is not null => Consume(o, date, Comp(1, qty)),
                        3 when o is not null => Order(h.Kernel, o)?.ItemNo == T ? Output(o, date, 1m, lot: $"W-{pick}-{qty}") : Output(o, date, qty),
                        4 when o is not null => CloseOrder(o, date),
                        5 when o is not null => ReopenOrder(o, date),
                        6 or 7 when o is not null => new CancelProductionOrder(Id(), o),
                        _ => null,
                    };
                    if (command is null)
                    {
                        continue;
                    }

                    var result = h.Execute(command);
                    if (result.Committed && result.Numbers.Any(n => n.Series == MoSeries))
                    {
                        orders.Add(OrderNo(result));
                    }

                    if (result.Committed && command is ReleaseProductionOrder r)
                    {
                        released.Add(r.OrderNo);
                    }

                    ListedAreTheReleased(h, released).GetAwaiter().GetResult();
                }

                h.Start();
                ListedAreTheReleased(h, released).GetAwaiter().GetResult();

                var open = RowsAsync(h.Kernel, WipList, Today).GetAwaiter().GetResult();
                var closed = RowsAsync(h.Kernel, WipList, Today, Request(Filters(("closed", "true")))).GetAwaiter().GetResult();
                var rows = open.Concat(closed).ToArray();
                Assert.All(rows, r => Assert.False(Bool(r, "costPending"), $"{Txt(r, "orderNo")} is cost pending with the workers caught up."));
                foreach (var row in rows)
                {
                    Assert.Equal(WipOf(h.Kernel, Txt(row, "orderNo")), Num(row, "wip"));
                }

                var referenced = PrimaryLines(h.Kernel).Where(l => l.Account == Wip && l.CostObject?.Kind == CostObjectKinds.ProductionOrder).Sum(l => l.Amount.Amount);
                Assert.Equal(referenced, rows.Sum(r => Num(r, "wip")));
                var reconciliation = RowsAsync(h.Kernel, Reconciliation, Today).GetAwaiter().GetResult();
                Assert.All(reconciliation, r =>
                {
                    Assert.Equal(WipOf(h.Kernel, Txt(r, "orderNo")), Num(r, "ledgerWip"));
                    Assert.Equal(0.00m, Num(r, "difference"));
                });
            },
            iter: 25,
            threads: 1,
            print: steps => string.Join(" ", steps.Select(s => s.ToString())));
    }
}
