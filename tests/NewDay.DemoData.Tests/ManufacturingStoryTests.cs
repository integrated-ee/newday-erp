using NewDay.Kernel;

namespace NewDay.DemoData.Tests;

/// <summary>
/// DD109 (small) and DD111 on the small manufacturing run on <c>memory</c> (docs/specs/demo-data.md 4b.5, 4b.9, 4b.10, 9.10):
/// the exact sales order quotas and the ranges of 4b.9's small column; the forced shortage, the abnormal loss and the trading
/// stories for the accessories.
/// </summary>
[Collection(ManufacturingRunGroup.Name)]
public sealed class ManufacturingStoryTests(ManufacturingRunFixture fixture)
{
    private RecordedRun Run => fixture.Run.AssertComplete();

    [Fact]
    public void DD109_sales_orders_are_40_product_orders_at_PLANT_and_20_accessory_orders_at_MAIN_by_month_never_mixed()
    {
        // [SCENARIO] DD109, small: products Sep 14, Oct 12, Nov 12, Dec 2; accessories Sep 7, Oct 6 + the forced back order
        // of 1 Oct (erratum DME3), Nov 6, Dec 1 (T4 in D3:
        // an order has products or accessories, never both; products at PLANT, accessories at MAIN).
        Assert.Equal(40, Manufacturing.SmallProductQuota.Values.Sum());
        Assert.Equal(20, Manufacturing.SmallAccessoryQuota.Values.Sum());
        var items = ManufacturingItems.Of(Run.Log);
        var orders = Run.CommandsNamed("sales.create-order");
        Manufacturing.AssertQuotas(orders, Manufacturing.SmallProductQuota, Manufacturing.SmallAccessoryQuota, Trading.BackOrderDay);
        Assert.All(orders, o =>
        {
            var lineItems = o.Arr("lines").Select(l => l.Str("itemNo")).ToArray();
            if (o.Str("locationCode") == Manufacturing.Plant)
            {
                Assert.All(lineItems, i => Assert.Contains(i, items.Products));
            }
            else
            {
                Assert.All(lineItems, i => Assert.Contains(i, items.Accessories));
            }

            Assert.InRange(lineItems.Length, 1, 6);
            Assert.True(Demo.IsWorkingDay(o.Date("orderDate")));
            Assert.All(o.Arr("lines"), l => Assert.True(l.Has("unitPrice")));
        });

        // Product line quantities (4b.4): desks and tables 1–20, shelves and cabinets 1–10, arms and stands 2–30.
        Assert.All(orders.Where(o => o.Str("locationCode") == Manufacturing.Plant).SelectMany(o => o.Arr("lines")), l =>
        {
            var item = l.Str("itemNo");
            var (min, max) = item.Split('-')[0] switch
            {
                "DESK" or "TABLE" => (1m, 20m),
                "SHELF" or "CAB" => (1m, 10m),
                _ => (2m, 30m),
            };
            Assert.InRange(l.Dec("quantity"), min, max);
        });
    }

    [Fact]
    public void DD109_the_small_column_of_4b_9_holds()
    {
        // [SCENARIO] DD109, small column. Of the small column's financial shape only the WIP row is checked (erratum DME5, as
        // DTE10: the small run has no full fiscal year); that row is DD103's WIP at the September and October ends.
        Assert.Equal(4, Run.CommandsNamed("work-center.create").Count);
        Assert.Equal(4, Run.CommandsNamed("overhead-rule.set").Count);
        Assert.Equal(6, Run.Events("bom.version-certified").Count);
        Assert.Equal(6, Run.Events("routing.version-certified").Count);
        Assert.Single(Run.CommandsNamed("standard-cost.create-version"));
        Assert.Equal(6, Run.CommandsNamed("standard-cost.activate").Count);
        Assert.InRange(Run.Events("planning.proposals-saved").Count, 12, 14);

        var book = ProductionBook.Of(Run.Kernel.Log);
        Assert.InRange(book.Orders.Count, 25, 60);
        Assert.True(book.Orders.Values.Count(o => o.ClosedOn is not null) >= 15);
        var started = book.Orders.Values.Count(o => o.Live.Any(p => p.Kind == "consumption"));
        Assert.Equal(started, book.Postings("consumption").Count(p => p.ReversedOn is null));
        var finished = book.Orders.Values.Count(o => o.Live.Any(p => p.Kind == "output"));
        Assert.Equal(finished, book.Postings("output").Count());
        Assert.InRange(book.Postings("time").Count(), 60, 250);

        var acceptancePlans = Run.Plans.Where(p => p.Plan.Commands.Any(c => Demo.ContractName(c) == "planning.accept-proposals")).Select(p => p.Plan.PlanId).ToHashSet();
        var purchaseFollowUps = Run.Kernel.Audit.Count(a => a.CommandName == "purchase.create-order" && acceptancePlans.Contains(a.PlanId));
        Assert.InRange(purchaseFollowUps, 15, 50);
        Assert.InRange(Run.Plans.Sum(p => p.Plan.Commands.Count), 900, 1600);
    }

    [Fact]
    public void DD111_the_forced_shortage_releases_the_first_orders_with_a_shortage_and_consumes_only_after_the_first_receipt()
    {
        // [SCENARIO] DD111, shortage (4b.10): the FIFO component with the longest lead time starts with 3 days of demand;
        // on a tie, the lowest item number (erratum DME9).
        var items = ManufacturingItems.Of(Run.Log);
        var leadTimes = Run.CommandsNamed("planning.set-sourcing").Where(s => items.Method(s.Str("itemNo")) == "fifo")
            .GroupBy(s => s.Str("itemNo")).ToDictionary(g => g.Key, g => g.Max(s => s.Get("leadTimeDays").GetInt32()));
        var longest = leadTimes.Values.Max();
        var scarce = leadTimes.Where(kv => kv.Value == longest).Select(kv => kv.Key).Order(StringComparer.Ordinal).First();

        var reservations = Run.EventsWithLog("production.material-reserved").Where(e => e.Json.Str("itemNo") == scarce).ToArray();
        Assert.NotEmpty(reservations);
        var shorted = reservations.Where(e => e.Json.Dec("shortage") > 0m).ToArray();
        Assert.NotEmpty(shorted);

        var firstReceipt = Run.EventsWithLog("purchase.receipt-posted")
            .Where(r => r.Json.Arr("lines").Any(l => l.Str("itemNo") == scarce)).Select(r => r.Recorded.Position).DefaultIfEmpty(long.MaxValue).Min();
        Assert.NotEqual(long.MaxValue, firstReceipt);
        Assert.True(shorted[0].Recorded.Position < firstReceipt, "The first shortage came after the first receipt.");

        var book = ProductionBook.Of(Run.Kernel.Log);
        foreach (var order in shorted.Select(s => s.Json.Str("orderNo")).Distinct(StringComparer.Ordinal))
        {
            var consumed = book.Orders[order].Postings.Where(p => p.Kind == "consumption").ToArray();
            Assert.All(consumed, c => Assert.True(c.Position > firstReceipt, $"{order} consumed {scarce} before its first receipt."));
        }
    }

    [Fact]
    public void DD111_the_overuse_in_November_is_material_usage_variance_on_4050_for_its_standard_order_and_4070_stays_0()
    {
        // [SCENARIO] DD111, abnormal loss (4b.10): once, in November, a line 12 % over expected, beyond scrap and the 5 %.
        // The made items are standard (decision 33), and the product computes abnormal loss only for actual-cost outputs
        // (ProductionCosting.ComputeAbnormal), so the overuse is part of the order's material usage variance on 4050 and
        // 4070 stays 0 (erratum DME26).
        var book = ProductionBook.Of(Run.Kernel.Log);
        var over = book.Postings("consumption").Where(p => p.ReversedOn is null && p.Date.Month == 11)
            .Where(p => p.Lines.Any(l => l.Dec("quantity") / book.Orders[p.OrderNo].Expected(l.Get("componentLineNo").GetInt32()) >= 1.10m))
            .ToArray();
        var posting = Assert.Single(over);
        var order = book.Orders[posting.OrderNo];
        Assert.NotNull(order.ClosedOn);

        // A standard order: released with a cost sheet.
        var released = Run.Events("production.order-released").Single(r => r.Str("orderNo") == order.No);
        Assert.True(released.Has("costSheet"), $"{order.No} was released without a cost sheet, so it is not a standard order.");
        var sheet = released.Get("costSheet").Arr("components").ToDictionary(c => c.Str("itemNo"), StringComparer.Ordinal);

        // 4070 is 0 for the order (and for every order), and no cost-applied of the order carries an abnormal loss.
        var loss = TradingLedger.Lines(Run.Kernel.Journal, Manufacturing.AbnormalLoss).Where(x => x.Line.CostObject?.Id == order.No).ToArray();
        Assert.Equal(0m, loss.Sum(x => x.Line.Amount.Amount));
        Assert.Equal(0m, TradingLedger.Balance(Run.Kernel.Journal, Manufacturing.AbnormalLoss));
        Assert.All(order.CostApplied, c => Assert.Equal(0m, c.Json.Dec("abnormalLoss")));

        // The over-used line's excess at standard is an unfavourable usage variance.
        var overLine = posting.Lines.First(l => l.Dec("quantity") / order.Expected(l.Get("componentLineNo").GetInt32()) >= 1.10m);
        var overItem = overLine.Str("itemNo");
        var live = order.Live.ToArray();
        var made = live.Where(p => p.Kind == "output").SelectMany(p => p.Lines).Where(l => l.StrOrNull("itemNo") == order.Item).Sum(l => l.Dec("quantity"));
        Assert.True(made > 0m, $"{order.No} has no output.");
        decimal Consumed(string item) => live.Where(p => p.Kind == "consumption").SelectMany(p => p.Lines).Where(l => l.StrOrNull("itemNo") == item).Sum(l => l.Dec("quantity"));
        decimal UsageAtStandard(string item) => (Consumed(item) - (made * sheet[item].Dec("quantityPer"))) * sheet[item].Dec("unitCost");
        Assert.True(sheet.ContainsKey(overItem), $"{overItem} is not on {order.No}'s cost sheet.");
        Assert.True(UsageAtStandard(overItem) > 0m, $"The overuse of {overItem} on {order.No} is not above standard.");

        // The order's settled material usage variance is the components' usage at standard (to the rounding of each
        // output line and component), and it reaches 4050 with the order's reference.
        var settledUsage = order.Settlements.SelectMany(s => s.Arr("posted")).Where(p => p.Str("type") == "material-usage").Sum(p => p.Dec("amount"));
        var expectedUsage = sheet.Keys.Sum(UsageAtStandard);
        var outputLines = live.Where(p => p.Kind == "output").Sum(p => p.Lines.Count);
        var tolerance = 0.01m * sheet.Count * Math.Max(1, outputLines) * Math.Max(1, order.Settlements.Count);
        Assert.True(Math.Abs(settledUsage - expectedUsage) <= tolerance,
            $"{order.No} settled a material usage variance of {settledUsage}, expected {expectedUsage:0.00} (± {tolerance}).");
        Assert.NotEqual(0m, settledUsage);
        var onVariances = TradingLedger.Lines(Run.Kernel.Journal, Manufacturing.Variances).Where(x => x.Line.CostObject?.Id == order.No).ToArray();
        Assert.NotEmpty(onVariances);
        Assert.Equal(
            Math.Abs(order.Settlements.SelectMany(s => s.Arr("posted")).Sum(p => p.Dec("amount"))),
            Math.Abs(onVariances.Sum(x => x.Line.Amount.Amount)));
        Assert.Contains(onVariances, x => x.Line.Description?.Contains("material usage", StringComparison.Ordinal) == true && x.Line.Amount.Amount != 0m);
    }

    [Fact]
    public void DD111_the_trading_stories_run_on_their_days_for_the_accessories()
    {
        // [SCENARIO] DD111, the trading stories of DD89 (4.5 T3, T7, T9, T10, T11; the same dates as the small trading run).
        Assert.Equal(
            [new DateOnly(2026, 10, 2), new DateOnly(2026, 11, 3), new DateOnly(2026, 12, 2)],
            Run.CommandsNamed("purchase.post-return-shipment").Select(r => r.Date("postingDate")).Order().ToArray());
        Assert.Equal(3, Run.CommandsNamed("purchase.post-standalone-credit-memo").Count);
        Assert.Equal(
            [new DateOnly(2026, 10, 12), new DateOnly(2026, 11, 11)],
            Run.CommandsNamed("sales.post-return-receipt").Select(r => r.Date("postingDate")).Order().ToArray());
        Assert.Equal(
            [new DateOnly(2026, 9, 14), new DateOnly(2026, 10, 14), new DateOnly(2026, 11, 13)],
            Run.CommandsNamed("stock.post-issue").Select(r => r.Date("postingDate")).Order().ToArray());
        Assert.Equal(
            [new DateOnly(2026, 9, 30), new DateOnly(2026, 10, 30), new DateOnly(2026, 11, 30)],
            Run.CommandsNamed("stock.move-bins").Select(r => r.Date("postingDate")).Order().ToArray());
        var counts = Run.CommandsNamed("stock.post-count");
        Assert.Contains(counts, c => c.Str("locationCode") == "MAIN" && c.Date("postingDate") == Manufacturing.CountDay);
        Assert.Contains(counts, c => c.Str("locationCode") == Manufacturing.Plant && c.Date("postingDate") == Manufacturing.CountDay);

        // Customer returns are received where they were shipped from: a MAIN return into RET, a PLANT return of products at
        // PLANT with no bin (erratum DME14, as DTE8). sales.shipment-posted carries the location on its lines only.
        var shippedFromByLine = Run.Events("sales.shipment-posted")
            .SelectMany(s => s.Arr("lines").Select(l => (Key: (s.Str("no"), l.Get("lineNo").GetInt32()), Location: l.Str("locationCode"))))
            .ToDictionary(x => x.Key, x => x.Location);
        var returnLines = Run.Events("sales.return-receipt-posted").SelectMany(r => r.Arr("lines")).ToArray();
        Assert.NotEmpty(returnLines);
        Assert.Contains(returnLines, l => l.Str("locationCode") == "MAIN");
        Assert.All(returnLines, l =>
        {
            var shippedFrom = shippedFromByLine[(l.Str("shipmentNo"), l.Get("shipmentLineNo").GetInt32())];
            Assert.Equal(shippedFrom, l.Str("locationCode"));
            Assert.Equal(shippedFrom == "MAIN" ? "RET" : null, l.StrOrNull("bin"));
        });

        // Open documents at Today: receipts not invoiced and Today's shipments not invoiced.
        var invoiced = Run.Events("sales.shipment-invoiced").Select(e => e.Str("shipmentNo")).ToHashSet(StringComparer.Ordinal);
        Assert.Contains(Run.Events("sales.shipment-posted"), s => s.Date("postingDate") == Manufacturing.Today && !invoiced.Contains(s.Str("no")));
    }

    [Fact]
    public void DD111_split_delivery_counts_every_purchase_order_together_in_creation_order_and_every_fourth_arrives_in_two_parts()
    {
        // [SCENARIO] DD111, the trading story "split delivery" (T1) in D3: the 4th, 8th, … purchase order, counted across
        // all purchase orders together (acceptance follow-ups at PLANT and T12's at MAIN), 1-based, in creation order
        // (erratum DME13, as DTE2): 50–70 % of each line on the expected date, the rest 3–8 working days later.
        var orders = Run.Events("purchase.order-created").ToArray();
        Assert.Contains(orders, o => o.Str("locationCode") == Manufacturing.Plant);
        Assert.Contains(orders, o => o.Str("locationCode") == "MAIN");
        var receipts = Run.Events("purchase.receipt-posted").GroupBy(r => r.Str("orderNo")).ToDictionary(g => g.Key, g => g.OrderBy(r => r.Date("postingDate")).ToArray());
        var split = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < orders.Length; i++)
        {
            var order = orders[i];
            if (!receipts.TryGetValue(order.Str("no"), out var got))
            {
                continue;
            }

            if (order.Has("expectedDate"))
            {
                Assert.Equal(order.Date("expectedDate"), got[0].Date("postingDate"));
            }

            if ((i + 1) % 4 != 0)
            {
                Assert.True(got.Length == 1, $"{order.Str("no")} (purchase order {i + 1} in creation order) was received in {got.Length} parts.");
                continue;
            }

            if (got.Length < 2)
            {
                Assert.True(Trading.WorkingDaysBetween(got[0].Date("postingDate"), Manufacturing.Today) < 8, $"Split order {order.Str("no")} never got its second part.");
                continue;
            }

            split.Add(order.Str("locationCode"));
            Assert.Equal(2, got.Length);
            Assert.InRange(Trading.WorkingDaysBetween(got[0].Date("postingDate"), got[1].Date("postingDate")), 3, 8);
            foreach (var line in order.Arr("lines"))
            {
                var first = got[0].Arr("lines").Where(l => l.Get("orderLineNo").GetInt32() == line.Get("lineNo").GetInt32()).Sum(l => l.Dec("quantity"));
                var second = got[1].Arr("lines").Where(l => l.Get("orderLineNo").GetInt32() == line.Get("lineNo").GetInt32()).Sum(l => l.Dec("quantity"));
                Assert.Equal(line.Dec("quantity"), first + second);
            }
        }

        Assert.NotEmpty(split);
    }

    [Fact]
    public void The_D3_owner_rows_of_the_actor_table_are_the_owner_s_and_the_stock_stage_holds_all_production_work()
    {
        // 1.4 (decision 32): every manufacturing, planning and standard-cost command is the owner's; 2.5: production work
        // runs in the serial stage 2b, lane stock.
        foreach (var (plan, _, name, _) in Run.Commands.Where(c => Manufacturing.OwnerCommands.Contains(c.Name)))
        {
            Assert.Equal(DemoActorRole.Owner, plan.Actor);
            if (plan.Stage != DemoStage.Setup && (name.StartsWith("production.", StringComparison.Ordinal) || name.StartsWith("planning.", StringComparison.Ordinal)))
            {
                Assert.Equal(Trading.StockLane, plan.Lane);
                Assert.Equal(Trading.StockStage, plan.Stage);
                Assert.Equal(Manufacturing.Module, plan.Module);
            }
        }

        var audit = Run.Audit.Where(a => Manufacturing.OwnerCommands.Contains(a.CommandName)).ToArray();
        Assert.NotEmpty(audit);
        Assert.All(audit, a => Assert.Equal(DemoActors.Owner, a.Actor));

        // The only owner rows of production.create-order and purchase.create-order are acceptance follow-ups (V9).
        var acceptancePlans = Run.Plans.Where(p => p.Plan.Commands.Any(c => Demo.ContractName(c) == "planning.accept-proposals")).Select(p => p.Plan.PlanId).ToHashSet();
        Assert.All(Run.Audit.Where(a => a.CommandName is "production.create-order" or "purchase.create-order" && a.Actor == DemoActors.Owner), a => Assert.Contains(a.PlanId, acceptancePlans));
        Assert.All(Run.Audit.Where(a => a.CommandName == "purchase.create-order" && !acceptancePlans.Contains(a.PlanId)), a => Assert.Equal(ActorKind.Agent, a.Actor.Kind));
    }
}
