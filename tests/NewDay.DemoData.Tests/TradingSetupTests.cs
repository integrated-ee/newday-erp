using System.Text.RegularExpressions;

namespace NewDay.DemoData.Tests;

/// <summary>
/// The setup and golden data of <c>trading-company@1</c> on the small trading run (docs/specs/demo-data.md 4.3, 4.4, 4.7,
/// 4.8, 2.3): items, locations and bins, the opening stock (DD94), prices, people, parties, and the demo clock of the
/// stock stage and the costing pass. Read from the engine's committed plans and the kernel's log.
/// </summary>
[Collection(TradingRunGroup.Name)]
public sealed partial class TradingSetupTests(TradingRunFixture fixture)
{
    private RecordedRun Run => fixture.Run.AssertComplete();

    [Fact]
    public void Items_are_the_thirty_of_the_small_table_with_their_unit_method_tracking_and_group()
    {
        // 4.7: CBL 8, PER 7, STO 4, OFF 6, CON 2, DSP 3; 24 average, 6 FIFO; 3 lot-tracked (2 with expiry); 2 serial-tracked.
        var items = Run.CommandsNamed("item.create");
        Assert.Equal(Trading.ItemNumbers(small: true).Order(StringComparer.Ordinal), items.Select(i => i.Str("no")).Order(StringComparer.Ordinal));
        Assert.All(items, i =>
        {
            var group = Trading.GroupOf(i.Str("no"));
            Assert.Equal("GOODS", i.Str("productGroup"));
            Assert.Equal(group.Unit, i.Str("unit"));
            Assert.Equal(group.Method, i.StrOrNull("costingMethod") ?? "average");
            var tracking = i.StrOrNull("tracking") ?? "none";
            Assert.True(tracking == "none" || tracking == group.Tracking, $"{i.Str("no")} is tracked by {tracking}.");
            Assert.False(string.IsNullOrWhiteSpace(i.Str("description")));
        });
        Assert.Equal(24, items.Count(i => (i.StrOrNull("costingMethod") ?? "average") == "average"));
        Assert.Equal(6, items.Count(i => i.StrOrNull("costingMethod") == "fifo"));
        Assert.Equal(3, items.Count(i => i.StrOrNull("tracking") == "lot"));
        Assert.Equal(2, items.Count(i => i.StrOrNull("tracking") == "lot" && i.Str("no").StartsWith("CON-", StringComparison.Ordinal)));
        Assert.Single(items, i => i.StrOrNull("tracking") == "lot" && i.Str("no").StartsWith("OFF-", StringComparison.Ordinal));
        Assert.Equal(2, items.Count(i => i.StrOrNull("tracking") == "serial"));
        Assert.All(items.Where(i => i.StrOrNull("tracking") == "serial"), i => Assert.StartsWith("DSP-", i.Str("no"), StringComparison.Ordinal));

        // Which ones (erratum DTE7): the lowest-numbered OFF and DSP items, so OFF-001 and DSP-001, DSP-002.
        Assert.Equal(["CON-001", "CON-002", "OFF-001"], items.Where(i => i.StrOrNull("tracking") == "lot").Select(i => i.Str("no")).Order(StringComparer.Ordinal));
        Assert.Equal(Trading.LotItems(small: true).Order(StringComparer.Ordinal), items.Where(i => i.StrOrNull("tracking") == "lot").Select(i => i.Str("no")).Order(StringComparer.Ordinal));
        Assert.Equal(Trading.SerialItems(small: true), items.Where(i => i.StrOrNull("tracking") == "serial").Select(i => i.Str("no")).Order(StringComparer.Ordinal));

        // Owner, in plans of at most 250 steps (4.3).
        Assert.All(Run.Plans.Where(p => p.Plan.Commands.Any(c => Demo.ContractName(c) == "item.create")), p =>
        {
            Assert.Equal(DemoActorRole.Owner, p.Actor);
            Assert.InRange(p.Plan.Commands.Count, 1, 250);
        });
    }

    [Fact]
    public void Locations_are_MAIN_with_its_31_bins_and_SHOP_without_bins()
    {
        // 4.3.
        var locations = Run.CommandsNamed("location.create").ToDictionary(l => l.Str("code"));
        Assert.Equal(["MAIN", "SHOP"], locations.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("Põhiladu", locations["MAIN"].Str("name"));
        Assert.True(locations["MAIN"].Get("binsRequired").GetBoolean());
        Assert.Equal(Trading.MainBins.Order(StringComparer.Ordinal), locations["MAIN"].Strs("bins").Order(StringComparer.Ordinal));
        Assert.Equal("Kauplus", locations["SHOP"].Str("name"));
        Assert.False(locations["SHOP"].Has("binsRequired") && locations["SHOP"].Get("binsRequired").GetBoolean());
        Assert.Empty(locations["SHOP"].Arr("bins"));
    }

    [Fact]
    public void No_inventory_order_or_project_posting_setup_is_sent_and_no_crm_or_project_command()
    {
        // Decision 26: the pack's GOODS setups apply. 4.3: no project.set-posting-setup. Decision 30: no crm@1.
        var names = Run.Commands.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain("inventory.set-posting-setup", names);
        Assert.DoesNotContain("order.set-posting-setup", names);
        Assert.DoesNotContain("project.set-posting-setup", names);
        Assert.DoesNotContain(names, n => n.StartsWith("crm.", StringComparison.Ordinal) || n.StartsWith("project", StringComparison.Ordinal)
            || n.StartsWith("contract.", StringComparison.Ordinal) || n.Contains("quote", StringComparison.Ordinal));
        Assert.All(Run.Plans, p => Assert.Contains(p.Module, Trading.Modules));
    }

    [Fact]
    public void DD94_opening_stock_is_a_dated_receipt_offset_to_2900_never_opening_true()
    {
        // [SCENARIO] DD94 (4.3, decision 28).
        var opening = Run.Plans.Where(p => p.Stage == DemoStage.Setup)
            .SelectMany(p => p.Plan.Commands.Where(c => Demo.ContractName(c) == "stock.post-receipt").Select(c => (Plan: p, Json: Demo.Json(c))))
            .ToArray();
        Assert.NotEmpty(opening);
        Assert.Contains(opening, o => o.Json.Str("locationCode") == "MAIN");
        Assert.Contains(opening, o => o.Json.Str("locationCode") == "SHOP");
        foreach (var (plan, receipt) in opening)
        {
            Assert.Equal(DemoActorRole.Owner, plan.Actor);
            Assert.Equal(Trading.Start, receipt.Date("postingDate"));
            Assert.False(receipt.Has("opening") && receipt.Get("opening").GetBoolean(), "The opening stock must not be posted with opening: true (decision 28).");
            var lines = receipt.Arr("lines");
            Assert.InRange(lines.Count, 1, 100);
            Assert.All(lines, l =>
            {
                Assert.Equal("2900", l.Str("offsetAccount"));
                var group = Trading.GroupOf(l.Str("itemNo"));
                var cost = l.Dec("unitCost");
                Assert.InRange(cost, group.MinCost, group.MaxCost);
                Assert.Equal(Math.Round(cost, 2), cost);
                Assert.True(l.Dec("quantity") > 0m && l.Dec("quantity") == Math.Round(l.Dec("quantity")));
                if (group.Tracking == "serial" && l.Arr("serials").Count > 0)
                {
                    Assert.Equal(l.Dec("quantity"), l.Arr("serials").Count);
                }
            });

            // SHOP holds only SHOP items (4.3: 7–14 days of demand at SHOP for the SHOP items).
            if (receipt.Str("locationCode") == "SHOP")
            {
                Assert.All(lines, l => Assert.Contains(l.Str("itemNo"), Trading.ShopItems(small: true)));
            }
            else
            {
                // MAIN: into the item's home bin, a B bin for a unit cost of EUR 50 or more, else an A bin (4.6).
                Assert.All(lines, l => Assert.StartsWith(l.Dec("unitCost") >= 50m ? "B-" : "A-", l.Str("bin"), StringComparison.Ordinal));
            }
        }

        // Erratum DTE5: floor(10 % × group size) items start without stock; that is none of the small scale, so every
        // item has opening stock at MAIN, and every SHOP item at SHOP.
        Assert.Empty(Trading.WithoutOpeningStock(small: true));
        var stocked = opening.SelectMany(o => o.Json.Arr("lines").Select(l => (Location: o.Json.Str("locationCode"), Item: l.Str("itemNo")))).ToHashSet();
        Assert.All(Trading.ItemNumbers(small: true), i => Assert.Contains(("MAIN", i), stocked));
        Assert.All(Trading.ShopItems(small: true), i => Assert.Contains(("SHOP", i), stocked));

        // Erratum DTE6: the home bins are shared; the k-th A item in item number order takes A bin (k mod 24) + 1, and
        // B the same with 6 bins. One bin per item.
        var mainLines = opening.Where(o => o.Json.Str("locationCode") == "MAIN").SelectMany(o => o.Json.Arr("lines")).ToArray();
        var homes = Trading.HomeBins(mainLines.GroupBy(l => l.Str("itemNo")).ToDictionary(g => g.Key, g => g.First().Dec("unitCost")));
        Assert.All(mainLines, l => Assert.Equal(homes[l.Str("itemNo")], l.Str("bin")));

        // The opening stock's ledger: inventory against 2900, and the trial balance of September opens balanced.
        var openingIds = opening.Select(o => o.Json.Id("commandId")).ToHashSet();
        var entries = Run.Kernel.Journal.Where(e => openingIds.Contains(e.CommandId)).ToArray();
        Assert.NotEmpty(entries);
        Assert.All(entries, e => Assert.All(e.Entry.Lines.Where(l => l.Ledger is null), l => Assert.Contains(l.Account, new[] { "1500", "2900" })));
        Assert.All(entries.SelectMany(e => e.Entry.Lines).Where(l => l.Account == "1500"), l => Assert.NotNull(l.Stock));
        var openingValue = opening.SelectMany(o => o.Json.Arr("lines")).Sum(l => Math.Round(l.Dec("quantity") * l.Dec("unitCost"), 2, MidpointRounding.AwayFromZero));
        Assert.Equal(openingValue, entries.SelectMany(e => e.Entry.Lines).Where(l => l.Account == "1500" && l.Ledger is null).Sum(l => l.Amount.Amount));
        Assert.Equal(-openingValue, entries.SelectMany(e => e.Entry.Lines).Where(l => l.Account == "2900" && l.Ledger is null).Sum(l => l.Amount.Amount));

        // The opening journal (accountant, dated Start, "Opening balances"): bank EUR 250,000 and share capital 25,000 on 2800.
        var journal = Assert.Single(Run.Plans.Where(p => p.Stage == DemoStage.Setup).SelectMany(p => p.Plan.Commands.Select(c => (p, c))), x => Demo.ContractName(x.c) == "journal.post");
        Assert.Equal(DemoActorRole.Accountant, journal.p.Actor);
        var json = Demo.Json(journal.c);
        Assert.Equal(Trading.Start, json.Date("postingDate"));
        Assert.Contains(json.Arr("lines"), l => l.Str("account") == "2800");
        Assert.Contains(json.Arr("lines"), l => l.Str("account") == "2900");

        // The costing pass after setup leaves nothing pending: every item and location of the opening stock is costed by
        // the worker before Start's first plan (setup runs on the day before Start, 2.3).
        var setupCosting = Trading.CostingAudit(Run).Where(a => a.CommittedAt < Demo.Tallinn(Trading.Start, 0)).Select(a => a.CommandId).ToHashSet();
        Assert.NotEmpty(setupCosting);
        var costedAtSetup = Run.Kernel.Log.Where(e => e.ContractName == "cost.applied" && setupCosting.Contains(e.CommandId))
            .Select(e => Demo.Json(e.Event)).Select(c => (c.Str("itemNo"), c.Str("locationCode"))).ToHashSet();
        var openingStock = opening.SelectMany(o => o.Json.Arr("lines").Select(l => (l.Str("itemNo"), o.Json.Str("locationCode")))).ToHashSet();
        Assert.All(openingStock, s => Assert.Contains(s, costedAtSetup));
    }

    [Fact]
    public void Opening_CON_stock_comes_in_two_lots_of_half_each_received_180_and_90_days_before_Start_expiring_exactly_90_days_apart()
    {
        // 4.7 and erratum DTE4: so the first shipment of a CON item proves first expiry, first out. Lot codes L{yyMMdd}{nn}
        // by the lot's receipt date: lot 1 Start − 180 days (5 Mar 2026), lot 2 Start − 90 days (3 Jun 2026). Each expires
        // at its receipt date + the item's shelf life (540–1,095 days), so the two differ by exactly 90 days. Both are
        // opening stock, posted on the opening receipt dated Start against 2900 (DD94).
        var lines = Run.Plans.Where(p => p.Stage == DemoStage.Setup)
            .SelectMany(p => p.Plan.Commands).Where(c => Demo.ContractName(c) == "stock.post-receipt")
            .SelectMany(c => Demo.Json(c).Arr("lines")).Where(l => l.Str("itemNo").StartsWith("CON-", StringComparison.Ordinal))
            .GroupBy(l => l.Str("itemNo")).ToArray();
        Assert.NotEmpty(lines);
        foreach (var item in lines)
        {
            var lots = item.ToArray();
            Assert.Equal(2, lots.Length);
            Assert.Equal(lots[0].Dec("quantity"), lots[1].Dec("quantity"));
            Assert.All(lots, l => Assert.Matches(LotCode(), l.Str("lot")));
            Assert.NotEqual(lots[0].Str("lot"), lots[1].Str("lot"));
            var expiries = lots.Select(l => l.Date("lotExpiry")).Order().ToArray();
            Assert.True(expiries[1].DayNumber - expiries[0].DayNumber == 90, $"{item.Key}: expiries {expiries[0]} and {expiries[1]}.");

            var first = lots.Single(l => l.Str("lot").StartsWith("L" + Trading.OpeningLot1Date.ToString("yyMMdd", System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal));
            var second = lots.Single(l => l.Str("lot").StartsWith("L" + Trading.OpeningLot2Date.ToString("yyMMdd", System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal));
            var shelfLife = first.Date("lotExpiry").DayNumber - Trading.OpeningLot1Date.DayNumber;
            Assert.InRange(shelfLife, 540, 1095);
            Assert.Equal(shelfLife, second.Date("lotExpiry").DayNumber - Trading.OpeningLot2Date.DayNumber);
            Assert.Equal("2900", first.Str("offsetAccount"));
            Assert.Equal("2900", second.Str("offsetAccount"));
        }
    }

    [Fact]
    public void Serials_are_item_number_dash_six_digits_ascending_per_item_across_all_receipts()
    {
        // 4.7: {itemNo}-{nnnnnn}, ascending per item across all receipts (opening and purchase), in commit order.
        var serials = Run.Kernel.Log.Where(e => e.ContractName == "stock.movement-posted")
            .Select(e => Demo.Json(e.Event))
            .Where(m => Trading.Kind(m) is "receipt" or "purchase-receipt")
            .SelectMany(m => m.Arr("lines").SelectMany(l => l.Strs("serials").Select(s => (Item: m.Str("itemNo"), Serial: s))))
            .ToArray();
        Assert.NotEmpty(serials);
        foreach (var item in serials.GroupBy(s => s.Item))
        {
            var numbers = item.Select(s =>
            {
                Assert.Matches($"^{Regex.Escape(item.Key)}-\\d{{6}}$", s.Serial);
                return int.Parse(s.Serial[^6..], System.Globalization.CultureInfo.InvariantCulture);
            }).ToArray();
            Assert.Equal(numbers.Order(), numbers);
            Assert.Equal(numbers.Length, numbers.Distinct().Count());
        }
    }

    [Fact]
    public void List_prices_are_cost_times_a_135_to_180_percent_markup_rounded_to_ten_cents_less_one_cent()
    {
        // 4.7: MAIN sales lines are at list price; SHOP pick-ups at list + 10 %. No January in the small run.
        var cost = Run.Plans.Where(p => p.Stage == DemoStage.Setup).SelectMany(p => p.Plan.Commands)
            .Where(c => Demo.ContractName(c) == "stock.post-receipt").SelectMany(c => Demo.Json(c).Arr("lines"))
            .GroupBy(l => l.Str("itemNo")).ToDictionary(g => g.Key, g => g.First().Dec("unitCost"));
        var mainLines = Run.CommandsNamed("sales.create-order").Where(o => o.Str("locationCode") == "MAIN").SelectMany(o => o.Arr("lines")).ToArray();
        Assert.NotEmpty(mainLines);
        Assert.All(mainLines, l => Assert.True(l.Has("unitPrice"), "T4 states every line's unitPrice."));
        foreach (var byItem in mainLines.GroupBy(l => l.Str("itemNo")))
        {
            var prices = byItem.Select(l => l.Dec("unitPrice")).Distinct().ToArray();
            var price = Assert.Single(prices);
            Assert.True(price % 0.10m == 0.09m, $"{byItem.Key}'s list price {price} is not rounded to EUR 0.10 less 0.01.");
            if (cost.TryGetValue(byItem.Key, out var unitCost))
            {
                Assert.InRange(price, (unitCost * 1.35m) - 0.06m, (unitCost * 1.80m) + 0.05m);
            }
        }

        // SHOP pick-ups at list + 10 %, rounded to cents, midpoint away from zero (erratum DTE9).
        var listPrice = mainLines.GroupBy(l => l.Str("itemNo")).ToDictionary(g => g.Key, g => g.First().Dec("unitPrice"));
        var shopLines = Run.CommandsNamed("sales.create-order").Where(o => o.Str("locationCode") == "SHOP").SelectMany(o => o.Arr("lines")).ToArray();
        Assert.NotEmpty(shopLines);
        var priced = shopLines.Where(l => listPrice.ContainsKey(l.Str("itemNo"))).ToArray();
        Assert.NotEmpty(priced);
        Assert.All(priced, l => Assert.Equal(Trading.ShopPrice(listPrice[l.Str("itemNo")]), l.Dec("unitPrice")));
        Assert.All(shopLines.GroupBy(l => l.Str("itemNo")), g => Assert.Single(g.Select(x => x.Dec("unitPrice")).Distinct()));

        // Every line's quantity is whole and in its group's band (4.7); only the forced back order (4.10) may be outside.
        var orders = Run.CommandsNamed("sales.create-order");
        var outside = orders.SelectMany(o => o.Arr("lines").Select(l => (Order: o, Line: l)))
            .Where(x =>
            {
                var group = Trading.GroupOf(x.Line.Str("itemNo"));
                var quantity = x.Line.Dec("quantity");
                Assert.Equal(Math.Round(quantity), quantity);
                return quantity < group.MinQuantity || quantity > group.MaxQuantity;
            })
            .ToArray();
        Assert.True(outside.Length <= 1, $"{outside.Length} order lines are outside their band.");
        Assert.All(outside, x => Assert.Equal(Trading.BackOrderDay, x.Order.Date("orderDate")));

        // 1–6 lines an order.
        Assert.All(orders, o => Assert.InRange(o.Arr("lines").Count, 1, 6));
    }

    [Fact]
    public void People_are_six_with_the_trading_roles_and_nobody_books_time()
    {
        // 4.4, small column: 1 director, 1 sales, 1 buyer, 2 warehouse, 1 office; 6 throughout.
        var roles = Run.CommandsNamed("resource-role.create").Select(r => (r.Str("code"), r.Str("name"))).ToArray();
        Assert.Contains(("DIRECTOR", "Juhataja"), roles);
        Assert.Contains(("SALES", "Müügijuht"), roles);
        Assert.Contains(("BUYER", "Ostujuht"), roles);
        Assert.Contains(("WAREHOUSE", "Laotöötaja"), roles);
        Assert.Contains(("OFFICE", "Kontor ja finants"), roles);
        var resources = Run.CommandsNamed("resource.create");
        Assert.Equal(6, resources.Count);
        Assert.Equal(
            new[] { "BUYER", "DIRECTOR", "OFFICE", "SALES", "WAREHOUSE", "WAREHOUSE" },
            resources.Select(r => r.Str("roleCode")).Order(StringComparer.Ordinal).ToArray());
        Assert.All(resources, r =>
        {
            Assert.Equal("STANDARD", r.Str("calendarCode"));
            Assert.Equal(r.Dec("unitCost"), r.Dec("unitPrice"));
        });
        Assert.Empty(Run.CommandsNamed("project-entry.record-time"));
        Assert.DoesNotContain(Run.CommandsNamed("resource.update"), u => u.Has("blocked") && u.Get("blocked").GetBoolean());
    }

    [Fact]
    public void Parties_are_15_customers_with_contacts_and_10_vendors_4_of_goods_and_6_of_expenses()
    {
        // 4.8, small column.
        Assert.Equal(15, Run.CommandsNamed("customer.create").Count);
        Assert.Equal(15, Run.CommandsNamed("contact.create").Count);
        var vendors = Run.CommandsNamed("vendor.create");
        Assert.Equal(10, vendors.Count);
        var us = vendors.Where(v => v.StrOrNull("countryCode") == "US").ToArray();
        Assert.Single(us);
        Assert.All(us, v =>
        {
            Assert.Equal("FOREIGN", v.Str("postingGroup"));
            Assert.False(v.Has("vatNumber"));
        });
        Assert.Contains(Run.CommandsNamed("customer.create"), c => c.StrOrNull("vatNumber") is { } vat && !vat.StartsWith("EE", StringComparison.Ordinal));
        Assert.All(Run.CommandsNamed("customer.create"), c => Assert.Equal(c.StrOrNull("countryCode") is null or "EE" ? 14 : 30, c.Get("paymentTermsDays").GetInt32()));
    }

    [Fact]
    public void The_stock_stage_runs_from_13_00_ten_seconds_a_plan_and_the_costing_pass_commits_at_14_00()
    {
        // 2.3 (D2): stock plans at 13:00 + 10 s each; every costing command after a stock stage at 14:00 of the day;
        // after setup, one minute after setup's last plan.
        var commits = Run.Audit.GroupBy(a => a.PlanId).ToDictionary(g => g.Key, g => g.First().CommittedAt);
        var stock = Trading.StockPlans(Run.Plans).ToArray();
        Assert.NotEmpty(stock);
        foreach (var day in stock.GroupBy(p => p.BusinessDate))
        {
            var plans = day.ToArray();
            Assert.True(plans.Length <= 360, $"{day.Key}: {plans.Length} stock plans.");
            for (var i = 0; i < plans.Length; i++)
            {
                Assert.Equal(Demo.Tallinn(day.Key, 13).AddSeconds(10 * i), commits[plans[i].Plan.PlanId]);
            }
        }

        var lastSetup = Run.Plans.Where(p => p.Stage == DemoStage.Setup).Select(p => commits[p.Plan.PlanId]).Max();
        foreach (var costing in Trading.CostingAudit(Run))
        {
            if (costing.CommittedAt <= lastSetup.AddMinutes(1))
            {
                Assert.Equal(lastSetup.AddMinutes(1), costing.CommittedAt);
            }
            else
            {
                var day = Demo.TallinnDate(costing.CommittedAt);
                Assert.Equal(Demo.Tallinn(day, 14), costing.CommittedAt);
                Assert.Contains(stock, p => p.BusinessDate == day);
            }
        }
    }

    [GeneratedRegex(@"^L\d{6}\d{2}$")]
    private static partial Regex LotCode();
}
