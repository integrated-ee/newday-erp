using System.Text.Json;

namespace NewDay.DemoData.Tests;

/// <summary>
/// DD88 (small), DD89 and DD90 on the small trading run on <c>memory</c> (docs/specs/demo-data.md 4.5, 4.9, 4.10, 7,
/// 9.9): the volumes of 4.9's small column, every story with its dates, and the smoke list with D2's additions.
/// </summary>
[Collection(TradingRunGroup.Name)]
public sealed class TradingStoryTests(TradingRunFixture fixture)
{
    private static readonly DateOnly[] FullMonths = [new(2026, 9, 1), new(2026, 10, 1), new(2026, 11, 1)];

    private RecordedRun Run => fixture.Run.AssertComplete();

    private IReadOnlyList<(DemoPlan Plan, JsonElement Json)> Sent(string contract) =>
        Run.Commands.Where(c => c.Name == contract).Select(c => (c.Plan, c.Json)).ToArray();

    // ---- DD88: the small column of 4.9 ---------------------------------------------------------------------------

    [Fact]
    public void DD88_sales_orders_are_the_quota_of_73_by_month_plus_the_forced_back_order()
    {
        // [SCENARIO] DD88: round(20 × 1.10^(i/12) × s(m)), pro rata in December (4.9): Sep 20, Oct 20, Nov 28, Dec 5.
        // The forced back order of Thu 1 Oct comes on top of the quota: 73 + 1 = 74 created, October 21 (erratum DTE1).
        var orders = Run.CommandsNamed("sales.create-order");
        var byMonth = orders.GroupBy(o => Demo.MonthStart(o.Date("orderDate"))).ToDictionary(g => g.Key, g => g.Count());
        var expected = Trading.SmallOrderQuota.ToDictionary(kv => kv.Key, kv => kv.Value + (kv.Key == Demo.MonthStart(Trading.BackOrderDay) ? 1 : 0));
        Assert.Equal(expected.OrderBy(kv => kv.Key), byMonth.OrderBy(kv => kv.Key));
        Assert.Equal(73, Trading.SmallOrderQuota.Values.Sum());
        Assert.All(orders, o => Assert.True(Demo.IsWorkingDay(o.Date("orderDate")), $"An order dated {o.Date("orderDate")}, not a working day."));
        Assert.All(orders, o => Assert.Equal(Trading.NextWorkingDay(o.Date("orderDate")), o.Date("requestedDate")));
        Assert.InRange(orders.Sum(o => o.Arr("lines").Count), 150, 220);
    }

    [Fact]
    public void DD88_the_small_column_of_4_9_holds()
    {
        // [SCENARIO] DD88, small column. Items, locations, parties and people are in TradingSetupTests. The small run
        // has no full fiscal year, so 4.9's financial shape is not checked here; only the standard run checks it
        // (erratum DTE10, TradingStandardRunTests).
        Assert.InRange(Run.Events("sales.shipment-posted").Count, 65, 85);
        Assert.InRange(Run.Events("sales.invoice-posted").Count, 60, 85);
        Assert.Equal(2, Run.Events("sales.return-receipt-posted").Count);
        Assert.Equal(2, Run.Events("sales.return-receipt-credited").Count);

        var orders = Run.Events("purchase.order-created");
        Assert.InRange(orders.Count, 12, 30);
        Assert.Contains(orders, o => o.Str("currency") == "USD");
        var receipts = Run.Events("purchase.receipt-posted");
        Assert.InRange(receipts.Count, 12, 35);
        Assert.Contains(receipts.GroupBy(r => r.Str("orderNo")), g => g.Count() == 2);

        var invoices = Sent("purchase.post-invoice");
        var matched = invoices.Where(i => Trading.IsMatched(i.Json)).ToArray();
        Assert.InRange(matched.Length, 10, 35);
        Assert.Contains(matched, i => i.Json.StrOrNull("currency") == "USD");
        Assert.InRange(invoices.Count - matched.Length, 15, 25);

        var differences = Run.Events("purchase.receipt-invoiced").SelectMany(e => e.Arr("lines")).Where(l => l.Dec("difference") != 0m).ToArray();
        Assert.True(differences.Length >= 2, $"{differences.Length} lines with a price difference.");
        Assert.Contains(differences, l => Trading.GroupOf(l.Str("itemNo")).Method == "fifo");

        Assert.Equal(3, Run.Events("purchase.return-shipment-posted").Count);
        Assert.Equal(3, Run.Events("purchase.return-shipment-credited").Count);
        var transfers = Run.Events("stock.transfer-posted");
        Assert.InRange(transfers.Count, 10, 14);
        Assert.All(FullMonths, m => Assert.Contains(transfers, t => Demo.MonthStart(t.Date("postingDate")) == m));
        Assert.Equal(3, Run.Events("stock.bins-moved").Count);
        Assert.Equal(3, Run.Events("stock.issue-posted").Count);
        Assert.Equal(2, Run.Events("stock.count-posted").Count);

        // As 3.4's small table: payroll, DEPR, VAT returns and closed months.
        SmallScale.Payroll(Run);
        SmallScale.Depreciation(Run);
        SmallScale.ClosedMonths(Run);
        VdMonths.AssertFiledForExactlyTheMonthsWithEuSales(Run);
        Assert.Equal(
            [("KMD", FullMonths[0]), ("KMD", FullMonths[1])],
            Run.Events("vat.return-filed").Where(e => e.Str("returnCode") == "KMD").Select(e => ("KMD", e.Date("periodStart"))).Order().ToArray());

        // Commands of the engine's plans; costing: at least one CA entry.
        Assert.InRange(Run.Plans.Sum(p => p.Plan.Commands.Count), 700, 1200);
        Assert.Contains(Run.Kernel.Journal, TradingLedger.IsCostingEntry);
    }

    // ---- DD89: the stories of 4.10 ---------------------------------------------------------------------------------

    [Fact]
    public void DD89_split_delivery_every_fourth_order_arrives_in_two_parts_each_invoiced_on_its_own()
    {
        // [SCENARIO] DD89, split delivery (T1): the 4th, 8th, … purchase order in creation order, 50–70 % of each line on
        // the expected date, the rest 3–8 working days later. 1-based, in creation order (erratum DTE2).
        var orders = Run.Events("purchase.order-created").ToArray();
        var receipts = Run.Events("purchase.receipt-posted").GroupBy(r => r.Str("orderNo")).ToDictionary(g => g.Key, g => g.OrderBy(r => r.Date("postingDate")).ToArray());
        var split = 0;
        for (var i = 0; i < orders.Length; i++)
        {
            var order = orders[i];
            if (!receipts.TryGetValue(order.Str("no"), out var got))
            {
                continue;
            }

            Assert.Equal(order.Date("expectedDate"), got[0].Date("postingDate"));
            if ((i + 1) % 4 != 0)
            {
                Assert.Single(got);
                continue;
            }

            if (got.Length < 2)
            {
                // The rest is not due before Today.
                Assert.True(Trading.WorkingDaysBetween(got[0].Date("postingDate"), Trading.Today) < 8, $"Split order {order.Str("no")} never got its second part.");
                continue;
            }

            split++;
            Assert.Equal(2, got.Length);
            Assert.InRange(Trading.WorkingDaysBetween(got[0].Date("postingDate"), got[1].Date("postingDate")), 3, 8);
            foreach (var line in order.Arr("lines"))
            {
                var first = got[0].Arr("lines").Where(l => l.Get("orderLineNo").GetInt32() == line.Get("lineNo").GetInt32()).Sum(l => l.Dec("quantity"));
                var second = got[1].Arr("lines").Where(l => l.Get("orderLineNo").GetInt32() == line.Get("lineNo").GetInt32()).Sum(l => l.Dec("quantity"));
                Assert.Equal(line.Dec("quantity"), first + second);
                Assert.InRange(first / line.Dec("quantity"), 0.5m - (1m / line.Dec("quantity")), 0.7m + (1m / line.Dec("quantity")));
            }

            // Each receipt invoiced on its own.
            var invoicedBy = Run.Events("purchase.receipt-invoiced").Where(e => got.Any(r => r.Str("no") == e.Str("receiptNo"))).ToArray();
            Assert.All(invoicedBy.GroupBy(e => e.Str("invoiceNo")), g => Assert.Single(g.Select(e => e.Str("receiptNo")).Distinct()));
        }

        Assert.True(split >= 1, "No purchase order arrived in two parts.");
    }

    [Fact]
    public void DD89_matched_invoices_take_whole_receipt_lines_0_to_10_working_days_after_arrival_and_price_differences_go_to_4000_with_the_vendor()
    {
        // [SCENARIO] DD89, price difference (T2, 4.7).
        var receipts = Run.Events("purchase.receipt-posted").ToDictionary(r => r.Str("no"));
        var orderPrices = Run.Events("purchase.order-created").ToDictionary(o => o.Str("no"), o => o.Arr("lines").ToDictionary(l => l.Get("lineNo").GetInt32(), l => l.Dec("unitPrice")));
        var priced = 0;
        foreach (var (plan, invoice) in Sent("purchase.post-invoice").Where(i => Trading.IsMatched(i.Json)))
        {
            Assert.Equal(Trading.StockLane, plan.Lane);
            Assert.Equal(DemoActorRole.Agent, plan.Actor);
            var posting = invoice.Date("postingDate");
            Assert.Equal(Trading.PreviousWorkingDay(posting), invoice.Date("documentDate"));
            foreach (var line in invoice.Arr("lines"))
            {
                var receipt = receipts[line.Str("receiptNo")];
                var received = Assert.Single(receipt.Arr("lines"), l => l.Get("lineNo").GetInt32() == line.Get("receiptLineNo").GetInt32());
                Assert.Equal(received.Dec("quantity"), line.Dec("quantity"));
                var days = Trading.WorkingDaysBetween(receipt.Date("postingDate"), posting);
                Assert.InRange(days, received.Str("currency") == "USD" ? 2 : 0, 10);
                var orderPrice = orderPrices[receipt.Str("orderNo")][received.Get("orderLineNo").GetInt32()];
                var price = line.Dec("unitPrice");
                if (price != orderPrice)
                {
                    priced++;
                    var ratio = price / orderPrice;
                    Assert.InRange(ratio, 1.005m, 1.035m);
                }
            }
        }

        Assert.True(priced >= 2, $"{priced} matched lines priced over the order.");

        // The difference is on 4000 with the vendor, and the share on hand is a price-difference movement.
        var differenceInvoices = Run.Events("purchase.receipt-invoiced").Where(e => e.Arr("lines").Any(l => l.Dec("difference") != 0m)).Select(e => e.Str("invoiceNo")).ToHashSet(StringComparer.Ordinal);
        Assert.NotEmpty(differenceInvoices);
        Assert.Contains(Run.Kernel.Journal, e => e.Entry.DocumentNo is { } no && differenceInvoices.Contains(no)
            && e.Entry.Lines.Any(l => l.Account == "4000" && l.Party?.Kind == "vendor"));
        Assert.Contains(Run.Events("stock.movement-posted"), m => Trading.Kind(m) == "price-difference" && Trading.GroupOf(m.Str("itemNo")).Method == "fifo");
    }

    [Fact]
    public void DD89_a_USD_order_is_received_and_invoiced_on_different_days_at_different_rates()
    {
        // [SCENARIO] DD89, USD (4.10).
        var receipts = Run.Events("purchase.receipt-posted").ToDictionary(r => r.Str("no"));
        var usd = Run.Events("purchase.invoice-posted").Where(i => i.Str("currency") == "USD").ToArray();
        var matchedUsd = Sent("purchase.post-invoice").Where(i => Trading.IsMatched(i.Json) && i.Json.StrOrNull("currency") == "USD").ToArray();
        Assert.NotEmpty(matchedUsd);
        Assert.Contains(matchedUsd, i =>
        {
            var receipt = receipts[i.Json.Arr("lines")[0].Str("receiptNo")];
            var posted = usd.Single(e => e.Str("vendorInvoiceNo") == i.Json.Str("vendorInvoiceNo"));
            return receipt.Date("postingDate") != i.Json.Date("postingDate") && receipt.Arr("lines")[0].Dec("rate") != posted.Dec("exchangeRate");
        });
    }

    [Fact]
    public void DD89_the_forced_back_order_of_Thu_1_October_ships_in_two_parts()
    {
        // [SCENARIO] DD89, back order (4.10): the MAIN item with the smallest available quantity above 0 among items with
        // an open purchase order, for its available quantity + half its open purchase quantity. It ships in part on
        // release (Fri 2 Oct) and the rest after the receipt.
        var created = Run.Events("sales.order-created").Where(o => o.Date("orderDate") == Trading.BackOrderDay && o.Str("locationCode") == "MAIN").ToArray();
        var shipments = Run.Events("sales.shipment-posted").GroupBy(s => s.Str("orderNo")).ToDictionary(g => g.Key, g => g.ToArray());
        var backOrder = Assert.Single(created, o => o.Arr("lines").Count == 1
            && shipments.TryGetValue(o.Str("no"), out var s) && s.Length >= 2
            && s.OrderBy(x => x.Date("postingDate")).First().Date("postingDate") == Trading.NextWorkingDay(Trading.BackOrderDay));
        var item = backOrder.Arr("lines")[0].Str("itemNo");
        var parts = shipments[backOrder.Str("no")].OrderBy(s => s.Date("postingDate")).ToArray();
        var receivedBetween = Run.Events("purchase.receipt-posted").Any(r =>
            r.Date("postingDate") > parts[0].Date("postingDate") && r.Date("postingDate") <= parts[^1].Date("postingDate")
            && r.Arr("lines").Any(l => l.Str("itemNo") == item));
        Assert.True(receivedBetween, $"The back order of {item} was not completed after a receipt of it.");
        Assert.Equal(backOrder.Arr("lines")[0].Dec("quantity"), parts.SelectMany(p => p.Arr("lines")).Sum(l => l.Dec("quantity")));
        Assert.Contains(Run.Events("sales.order-released"), r => r.Str("orderNo") == backOrder.Str("no"));
    }

    [Fact]
    public void DD89_returns_to_vendors_on_2_Oct_3_Nov_and_2_Dec_each_credited_the_next_working_day_against_its_return_line()
    {
        // [SCENARIO] DD89 (T3): accountant, "Damaged in transport", 10–25 % of a receipt line (at least 1), credited on the
        // next working day by purchase.post-standalone-credit-memo naming the return line, at the invoice price.
        var returns = Sent("purchase.post-return-shipment");
        Assert.Equal([new DateOnly(2026, 10, 2), new DateOnly(2026, 11, 3), new DateOnly(2026, 12, 2)], returns.Select(r => r.Json.Date("postingDate")).Order().ToArray());
        Assert.All(returns, r =>
        {
            Assert.Equal(DemoActorRole.Accountant, r.Plan.Actor);
            Assert.Equal("Damaged in transport", r.Plan.Provenance.Reason);
            Assert.Equal(Trading.StockLane, r.Plan.Lane);
        });

        var posted = Run.Events("purchase.return-shipment-posted").ToDictionary(r => r.Str("no"));
        var receipts = Run.Events("purchase.receipt-posted").ToDictionary(r => r.Str("no"));
        foreach (var ret in posted.Values)
        {
            var line = Assert.Single(ret.Arr("lines"));
            var receipt = receipts[line.Str("receiptNo")];
            var received = receipt.Arr("lines").Single(l => l.Get("lineNo").GetInt32() == line.Get("receiptLineNo").GetInt32());
            Assert.InRange(line.Dec("quantity"), Math.Max(1m, Math.Floor(received.Dec("quantity") * 0.10m)), Math.Max(1m, Math.Ceiling(received.Dec("quantity") * 0.25m)));
            Assert.InRange(ret.Date("postingDate").DayNumber - receipt.Date("postingDate").DayNumber, 5, 30);
            Assert.Equal(line.Dec("quantity"), line.Dec("invoicedQuantity"));
        }

        var credits = Sent("purchase.post-standalone-credit-memo");
        Assert.Equal(3, credits.Count);
        foreach (var (plan, credit) in credits)
        {
            Assert.Equal(DemoActorRole.Accountant, plan.Actor);
            var line = Assert.Single(credit.Arr("lines"));
            var ret = posted[line.Str("returnShipmentNo")];
            Assert.Equal(Trading.NextWorkingDay(ret.Date("postingDate")), credit.Date("postingDate"));
            Assert.Equal(ret.Arr("lines")[0].Get("lineNo").GetInt32(), line.Get("returnLineNo").GetInt32());
        }
    }

    [Fact]
    public void DD89_customer_returns_on_12_Oct_and_11_Nov_go_into_RET_with_the_shipped_lots_and_are_credited_with_their_return_lines()
    {
        // [SCENARIO] DD89 (T7).
        var returns = Sent("sales.post-return-receipt");
        Assert.Equal([new DateOnly(2026, 10, 12), new DateOnly(2026, 11, 11)], returns.Select(r => r.Json.Date("postingDate")).Order().ToArray());
        Assert.All(returns, r =>
        {
            Assert.Equal(DemoActorRole.Accountant, r.Plan.Actor);
            Assert.Equal("Customer returned goods", r.Plan.Provenance.Reason);
        });

        var shipments = Run.Events("sales.shipment-posted").ToDictionary(s => s.Str("no"));
        var invoicedShipments = Run.Events("sales.shipment-invoiced").Select(e => e.Str("shipmentNo")).ToHashSet(StringComparer.Ordinal);
        foreach (var ret in Run.Events("sales.return-receipt-posted"))
        {
            foreach (var line in ret.Arr("lines"))
            {
                // Erratum DTE8: a MAIN return into RET; a SHOP pick-up's return at SHOP, with no bin. The location is on
                // the shipment's lines (SalesShipmentPostedLine), not its header.
                var shipment = shipments[line.Str("shipmentNo")];
                var shippedFrom = shipment.Arr("lines").Single(l => l.Get("lineNo").GetInt32() == line.Get("shipmentLineNo").GetInt32()).Str("locationCode");
                Assert.Equal(shippedFrom, line.Str("locationCode"));
                Assert.Equal(shippedFrom == "MAIN" ? "RET" : null, line.StrOrNull("bin"));

                Assert.Contains(line.Str("shipmentNo"), invoicedShipments);
                Assert.InRange(ret.Date("postingDate").DayNumber - shipment.Date("postingDate").DayNumber, 7, 45);
                var shipped = shipment.Arr("lines").Single(l => l.Get("lineNo").GetInt32() == line.Get("shipmentLineNo").GetInt32());
                Assert.InRange(line.Dec("quantity"), 1m, shipped.Dec("quantity"));
                Assert.Equal(shipped.StrOrNull("lot"), line.StrOrNull("lot"));
                Assert.All(line.Strs("serials"), s => Assert.Contains(s, shipped.Strs("serials")));
            }
        }

        var credits = Sent("sales.post-credit-memo").Where(c => c.Json.Arr("lines").Count > 0).ToArray();
        Assert.Equal(2, credits.Length);
        Assert.All(credits, c =>
        {
            Assert.Equal(DemoActorRole.Accountant, c.Plan.Actor);
            Assert.All(c.Json.Arr("lines"), l => Assert.True(l.Has("returnReceiptNo") && l.Has("returnLineNo")));
            Assert.True(c.Json.StrOrNull("reason") == "Goods returned" || c.Plan.Provenance.Reason == "Goods returned");
        });
        Assert.Equal(2, Run.Events("sales.return-receipt-credited").Count);
    }

    [Fact]
    public void DD89_the_count_of_30_September_at_MAIN_and_SHOP_each_has_a_difference_counted_by_the_accountant_approved_by_the_owner()
    {
        // [SCENARIO] DD89 (T11, 4.6).
        var counts = Sent("stock.post-count");
        Assert.Equal(["MAIN", "SHOP"], counts.Select(c => c.Json.Str("locationCode")).Order(StringComparer.Ordinal));
        Assert.All(counts, c =>
        {
            Assert.Equal(DemoActorRole.Owner, c.Plan.Actor);
            Assert.Equal(new DateOnly(2026, 9, 30), c.Json.Date("postingDate"));
            Assert.Equal(new DateOnly(2026, 9, 30), c.Json.Date("countDate"));
            Assert.Equal([NewDay.Host.Identity.DevTenant.AccountantPersonId.ToString("D")], c.Json.Strs("countedBy"));
            Assert.Equal("Quarterly count", c.Json.Str("reason"));
            Assert.All(c.Json.Arr("lines"), l =>
            {
                Assert.True(l.Dec("expectedQuantity") > 0m, "A count line for a row without stock.");
                Assert.False(l.Has("unitCost"));
                var delta = l.Dec("countedQuantity") - l.Dec("expectedQuantity");
                Assert.InRange(delta, -2m, 2m);
                if (l.Has("serial") || Trading.GroupOf(l.Str("itemNo")).Prefix == "CON")
                {
                    Assert.Equal(0m, delta);
                }
            });
            Assert.Contains(c.Json.Arr("lines"), l => l.Dec("countedQuantity") != l.Dec("expectedQuantity"));
        });
        Assert.All(Sent("stock.post-count").Single(c => c.Json.Str("locationCode") == "SHOP").Json.Arr("lines"), l => Assert.Contains(l.Str("itemNo"), Trading.ShopItems(small: true)));

        // Erratum DTE7: at MAIN, 30 Sep is in the year's third quarter (q = 2): the items at 0-based position p in item
        // number order with p mod 4 == 2, each counted when the model holds stock of it at MAIN.
        var quarter = Trading.CountQuarterItems(small: true, q: 2);
        Assert.Equal(["CBL-003", "CBL-007", "DSP-001", "OFF-002", "OFF-006", "PER-004", "STO-001"], quarter);
        var main = counts.Single(c => c.Json.Str("locationCode") == "MAIN");
        var counted = main.Json.Arr("lines").Select(l => l.Str("itemNo")).ToHashSet(StringComparer.Ordinal);
        Assert.All(counted, i => Assert.Contains(i, quarter));
        var countId = main.Json.Id("commandId");
        var firstOfCount = Run.Kernel.Log.First(e => e.CommandId == countId).Position;
        var before = StockReplay.Of(Run.Kernel.Log.Where(e => e.Position < firstOfCount));
        Assert.All(quarter.Where(i => before.At(i, "MAIN") > 0m), i => Assert.Contains(i, counted));

        // The kernel agrees with the model: book quantity = expected quantity on every posted line; posted against 4000.
        Assert.All(Run.Events("stock.count-posted").SelectMany(e => e.Arr("lines")), l => Assert.Equal(l.Dec("bookQuantity"), l.Dec("countedQuantity") - l.Dec("difference")));
        Assert.All(Run.Events("stock.count-posted"), e => Assert.Equal(NewDay.Host.Identity.DevTenant.AdminPersonId.ToString("D"), e.Str("approvedBy")));
    }

    [Fact]
    public void DD89_bin_moves_on_30_Sep_30_Oct_and_30_Nov_empty_RET()
    {
        // [SCENARIO] DD89 (T10).
        var moves = Sent("stock.move-bins");
        Assert.Equal([new DateOnly(2026, 9, 30), new DateOnly(2026, 10, 30), new DateOnly(2026, 11, 30)], moves.Select(m => m.Json.Date("postingDate")).Order().ToArray());
        Assert.All(moves, m =>
        {
            Assert.Equal(DemoActorRole.Owner, m.Plan.Actor);
            Assert.Equal("MAIN", m.Json.Str("locationCode"));
            Assert.All(m.Json.Arr("lines"), l => Assert.NotEqual("RET", l.Str("toBin")));
            Assert.InRange(m.Json.Arr("lines").Where(l => l.Str("fromBin") != "RET").Select(l => l.Str("itemNo")).Distinct().Count(), 2, 5);
            Assert.All(m.Json.Arr("lines").Where(l => l.Str("fromBin") != "RET"), l => Assert.StartsWith("A-", l.Str("toBin"), StringComparison.Ordinal));

            // Erratum DTE6: a moved A item goes to the next A bin in bin order, wrapping A-24 to A-01.
            Assert.All(m.Json.Arr("lines").Where(l => l.Str("fromBin").StartsWith("A-", StringComparison.Ordinal)), l => Assert.Equal(Trading.NextABin(l.Str("fromBin")), l.Str("toBin")));
        });

        // RET goes back to the item's current home bin: the initial home (DTE6), changed by every earlier move.
        var cost = Run.Plans.Where(p => p.Stage == DemoStage.Setup).SelectMany(p => p.Plan.Commands)
            .Where(c => Demo.ContractName(c) == "stock.post-receipt").Select(Demo.Json).Where(r => r.Str("locationCode") == "MAIN")
            .SelectMany(r => r.Arr("lines")).GroupBy(l => l.Str("itemNo")).ToDictionary(g => g.Key, g => g.First().Dec("unitCost"));
        var home = Trading.HomeBins(cost).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        foreach (var m in moves.OrderBy(m => m.Json.Date("postingDate")))
        {
            var lines = m.Json.Arr("lines");
            var movedToday = lines.Where(l => l.Str("fromBin") != "RET").Select(l => l.Str("itemNo")).ToHashSet(StringComparer.Ordinal);
            Assert.All(lines.Where(l => l.Str("fromBin") != "RET"), l => Assert.Equal(home[l.Str("itemNo")], l.Str("fromBin")));
            Assert.All(lines.Where(l => l.Str("fromBin") == "RET" && !movedToday.Contains(l.Str("itemNo"))), l => Assert.Equal(home[l.Str("itemNo")], l.Str("toBin")));
            foreach (var l in lines.Where(l => l.Str("fromBin") != "RET"))
            {
                home[l.Str("itemNo")] = l.Str("toBin");
            }
        }

        // After each bin move, RET holds nothing: replay the stock ledger up to the move's commit.
        // Up to the move command's last event: its own stock.movement-posted events may follow stock.bins-moved in the log.
        foreach (var move in Run.EventsWithLog("stock.bins-moved"))
        {
            var last = Run.Kernel.Log.Where(e => e.CommandId == move.Recorded.CommandId).Max(e => e.Position);
            var replay = StockReplay.Of(Run.Kernel.Log.Where(e => e.Position <= last));
            Assert.All(replay.OnHand.Where(kv => kv.Key.Bin == "RET"), kv => Assert.Equal(0m, kv.Value));
        }

        // A customer return filled RET before the October move.
        Assert.Contains(Run.Events("sales.return-receipt-posted").SelectMany(r => r.Arr("lines")), l => l.StrOrNull("bin") == "RET");
    }

    [Fact]
    public void DD89_damaged_goods_issues_on_14_Sep_14_Oct_and_13_Nov_and_shop_transfers_on_Thursdays()
    {
        // [SCENARIO] DD89 (T9, T8).
        var issues = Sent("stock.post-issue");
        Assert.Equal([new DateOnly(2026, 9, 14), new DateOnly(2026, 10, 14), new DateOnly(2026, 11, 13)], issues.Select(i => i.Json.Date("postingDate")).Order().ToArray());
        Assert.All(issues, i =>
        {
            Assert.Equal(DemoActorRole.Owner, i.Plan.Actor);
            Assert.Equal("Damaged in the warehouse", i.Plan.Provenance.Reason);
            Assert.Equal("MAIN", i.Json.Str("locationCode"));
            // Erratum DTE16: a single line from a single bin.
            var line = Assert.Single(i.Json.Arr("lines"));
            Assert.InRange(line.Dec("quantity"), 1m, 3m);
            Assert.Equal(Math.Round(line.Dec("quantity")), line.Dec("quantity"));
            Assert.Contains(line.Str("bin"), Trading.MainBins);
            Assert.Equal("4000", line.Str("offsetAccount"));
        });

        var transfers = Sent("stock.post-transfer");
        Assert.InRange(transfers.Count, 10, 14);
        Assert.All(transfers, t =>
        {
            Assert.Equal(DemoActorRole.Owner, t.Plan.Actor);
            Assert.Equal(("MAIN", "SHOP"), (t.Json.Str("fromLocationCode"), t.Json.Str("toLocationCode")));
            var day = t.Json.Date("postingDate");
            var thursday = day.AddDays(-(((int)day.DayOfWeek - (int)DayOfWeek.Thursday + 7) % 7));
            Assert.Equal(day, Demo.IsWorkingDay(thursday) ? thursday : Trading.NextWorkingDay(thursday));
            Assert.All(t.Json.Arr("lines"), l => Assert.Contains(l.Str("itemNo"), Trading.ShopItems(small: true)));
        });
    }

    [Fact]
    public void DD89_FEFO_the_first_shipment_of_a_CON_item_takes_the_opening_lot_with_the_earlier_expiry()
    {
        // [SCENARIO] DD89, first expiry, first out (4.6, 4.7).
        var opening = Run.Plans.Where(p => p.Stage == DemoStage.Setup).SelectMany(p => p.Plan.Commands)
            .Where(c => Demo.ContractName(c) == "stock.post-receipt").SelectMany(c => Demo.Json(c).Arr("lines"))
            .Where(l => l.Str("itemNo").StartsWith("CON-", StringComparison.Ordinal))
            .GroupBy(l => l.Str("itemNo")).ToDictionary(g => g.Key, g => g.OrderBy(l => l.Date("lotExpiry")).First().Str("lot"));
        var firsts = Run.Events("sales.shipment-posted").SelectMany(s => s.Arr("lines"))
            .Where(l => opening.ContainsKey(l.Str("itemNo")))
            .GroupBy(l => l.Str("itemNo")).Select(g => g.First()).ToArray();
        Assert.NotEmpty(firsts);
        Assert.All(firsts, l => Assert.Equal(opening[l.Str("itemNo")], l.Str("lot")));

        // The earlier expiry is the lot received at Start − 180 days (erratum DTE4).
        Assert.All(opening.Values, lot => Assert.StartsWith("L" + Trading.OpeningLot1Date.ToString("yyMMdd", System.Globalization.CultureInfo.InvariantCulture), lot, StringComparison.Ordinal));
    }

    [Fact]
    public void Releases_shipments_and_invoices_follow_T4_to_T6()
    {
        // 4.5: release on the next working day; ship oldest order first; invoice every shipment of the previous working day.
        var created = Run.Events("sales.order-created").ToDictionary(o => o.Str("no"));
        var releasePlans = Sent("sales.release-order");
        Assert.All(releasePlans, r =>
        {
            Assert.Equal(DemoActorRole.Agent, r.Plan.Actor);
            Assert.Equal(Trading.NextWorkingDay(created[r.Json.Str("orderNo")].Date("orderDate")), r.Plan.BusinessDate);
        });
        var shipments = Run.Events("sales.shipment-posted").ToDictionary(s => s.Str("no"));
        foreach (var (plan, invoice) in Sent("sales.post-invoice"))
        {
            Assert.Equal(Trading.StockLane, plan.Lane);
            Assert.All(invoice.Arr("lines"), l =>
            {
                var shipment = shipments[l.Str("shipmentNo")];
                Assert.Equal(Trading.PreviousWorkingDay(invoice.Date("postingDate")), shipment.Date("postingDate"));
                var orderLine = created[shipment.Str("orderNo")].Arr("lines").Single(o => o.Get("lineNo").GetInt32() ==
                    shipment.Arr("lines").Single(s => s.Get("lineNo").GetInt32() == l.Get("shipmentLineNo").GetInt32()).Get("orderLineNo").GetInt32());
                Assert.Equal(orderLine.Dec("unitPrice"), l.Dec("unitPrice"));
            });
        }

        // SHOP pick-ups: 10 % of the quota's orders, SHOP items only.
        var shop = Run.Events("sales.order-created").Where(o => o.Str("locationCode") == "SHOP").ToArray();
        Assert.NotEmpty(shop);
        Assert.All(shop, o => Assert.All(o.Arr("lines"), l => Assert.Contains(l.Str("itemNo"), Trading.ShopItems(small: true))));
    }

    [Fact]
    public void Purchase_orders_follow_the_reorder_rule_with_a_lead_time_fixed_per_vendor_and_are_issued_in_the_next_plan()
    {
        // T12, 4.7: lead time per vendor in working days, EE 2–4, FI/LV/SE 4–8, US 15–25; issued by the agent in the next plan.
        var vendors = Run.CommandsNamed("vendor.create").ToDictionary(v => v.Id("vendorId"), v => v.StrOrNull("countryCode") ?? "EE");
        var created = Sent("purchase.create-order");
        Assert.NotEmpty(created);
        foreach (var byVendor in created.GroupBy(c => c.Json.Id("vendorId")))
        {
            var leads = byVendor.Select(c => Trading.WorkingDaysBetween(c.Json.Date("orderDate"), c.Json.Date("expectedDate"))).Distinct().ToArray();
            var lead = Assert.Single(leads);
            var (min, max) = vendors[byVendor.Key] switch
            {
                "EE" => (2, 4),
                "US" => (15, 25),
                _ => (4, 8),
            };
            Assert.InRange(lead, min, max);
            Assert.All(byVendor, c => Assert.Equal(vendors[byVendor.Key] == "US" ? "USD" : "EUR", c.Json.StrOrNull("currency") ?? "EUR"));
        }

        // Erratum DTE41: FIFO items are bought in EUR only; CON from the Swedish vendor in the small run (the Latvian one in
        // standard); the USD story stays with DSP.
        var lines = created.SelectMany(c => c.Json.Arr("lines").Select(l => (Order: c.Json, Item: l.Str("itemNo")))).ToArray();
        Assert.All(lines.Where(x => Trading.GroupOf(x.Item).Method == "fifo"), x => Assert.Equal("EUR", x.Order.StrOrNull("currency") ?? "EUR"));
        var conLines = lines.Where(x => x.Item.StartsWith("CON-", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(conLines);
        Assert.All(conLines, x => Assert.Equal("SE", vendors[x.Order.Id("vendorId")]));
        Assert.Contains(lines, x => x.Item.StartsWith("DSP-", StringComparison.Ordinal) && x.Order.StrOrNull("currency") == "USD");

        var plans = Run.Plans.ToList();
        var orders = Run.Events("purchase.order-created").ToArray();
        var issued = Sent("purchase.issue-order").ToDictionary(i => i.Json.Str("orderNo"), i => i.Plan);
        foreach (var order in orders)
        {
            var createPlan = plans.Single(p => p.Plan.Commands.Any(c => Demo.ContractName(c) == "purchase.create-order" && Demo.Json(c).Id("vendorId") == order.Id("vendorId") && Demo.Json(c).Date("orderDate") == order.Date("orderDate")));
            Assert.True(issued.TryGetValue(order.Str("no"), out var issuePlan), $"Order {order.Str("no")} was never issued.");
            Assert.Equal(plans.IndexOf(createPlan) + 1, plans.IndexOf(issuePlan!));
        }
    }

    [Fact]
    public void Reopened_month_gets_a_late_freight_invoice_and_no_stock_document_after_its_first_close()
    {
        // 4.10: as 3.6, with the late subcontractor invoice replaced by a late freight invoice (an expense, no stock) and
        // without the WIP step. R = September 2026 (Start's month), reopened Mon 26 Oct.
        var september = new DateOnly(2026, 9, 1);
        var closes = Run.EventsWithLog("period.closed").Where(e => e.Json.Date("start") == september).OrderBy(e => e.Recorded.Position).ToArray();
        Assert.Equal(2, closes.Length);
        var firstClose = closes[0].Recorded.Position;
        var reopenedPlans = Run.Plans.Where(p => p.BusinessDate == new DateOnly(2026, 10, 26)).ToArray();
        var late = reopenedPlans.SelectMany(p => p.Plan.Commands).Where(c => Demo.ContractName(c) == "purchase.post-invoice")
            .Select(Demo.Json).Where(c => Demo.MonthStart(c.Date("postingDate")) == september).ToArray();
        var invoice = Assert.Single(late);
        Assert.False(Trading.IsMatched(invoice), "The late invoice of the reopened month must be an expense, not a matched goods invoice.");
        Assert.Empty(Run.CommandsNamed("project.post-wip"));

        var afterFirstClose = Run.Kernel.Log.Where(e => e.Position > firstClose && e.ContractName == "stock.movement-posted")
            .Select(e => Demo.Json(e.Event)).Where(m => Demo.MonthStart(m.Date("postingDate")) == september).ToArray();
        Assert.Empty(afterFirstClose);
    }

    // ---- DD90: the smoke list ---------------------------------------------------------------------------------------

    [Fact]
    public void DD90_the_smoke_list_with_D2_s_additions_passes_and_the_stock_ledger_holds_every_kind()
    {
        // [SCENARIO] DD90.
        var smoke = Assert.Single(fixture.Verify.Checks, c => c.Id == "smoke");
        Assert.True(smoke.Passed, string.Join("; ", smoke.Findings));

        var kinds = Run.Events("stock.movement-posted").Select(Trading.Kind).ToHashSet(StringComparer.Ordinal);
        foreach (var kind in new[] { "receipt", "purchase-receipt", "shipment", "price-difference", "transfer-out", "transfer-in", "issue", "purchase-return", "sales-return" })
        {
            Assert.Contains(kind, kinds);
        }

        Assert.True(kinds.Overlaps(["bin-move", "bin-move-out"]), "No bin move in the stock ledger.");
        Assert.True(kinds.Overlaps(["count", "count-shortage", "count-surplus"]), "No count in the stock ledger.");
        Assert.Contains(Trading.CostingAudit(Run), a => a.CommandName == "cost.adjust");
        var replay = StockReplay.Of(Run.Kernel.Log);
        Assert.Contains(replay.OnHand, kv => kv.Key.Location == "MAIN" && kv.Key.Bin?.StartsWith("A-", StringComparison.Ordinal) == true && kv.Value > 0);
        Assert.Contains(replay.OnHand, kv => kv.Key.Location == "MAIN" && kv.Key.Bin?.StartsWith("B-", StringComparison.Ordinal) == true && kv.Value > 0);
        Assert.Contains(replay.OnHand, kv => kv.Key.Location == "SHOP" && kv.Value > 0);
    }
}
