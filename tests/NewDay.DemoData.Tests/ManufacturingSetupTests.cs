using System.Text.Json;

namespace NewDay.DemoData.Tests;

/// <summary>
/// DD100 and the setup of <c>manufacturing-company@1</c> on the small manufacturing run (docs/specs/demo-data.md 4b.3, 4b.4):
/// the plant, the 24 items, work centers with their rates and overhead rules, BOMs and routings, standard cost, planning
/// parameters and sourcing, the opening stock and the people. Read from the engine's committed plans and the kernel's log.
/// </summary>
[Collection(ManufacturingRunGroup.Name)]
public sealed class ManufacturingSetupTests(ManufacturingRunFixture fixture)
{
    private RecordedRun Run => fixture.Run.AssertComplete();

    private ManufacturingItems Items => ManufacturingItems.Of(Run.Log);

    private IReadOnlyList<(DemoPlan Plan, JsonElement Json)> SetupCommands(string contract) =>
        Run.Commands.Where(c => c.Name == contract && c.Plan.Stage == DemoStage.Setup).Select(c => (c.Plan, c.Json)).ToArray();

    [Fact]
    public void Items_are_the_24_of_the_small_scale_made_items_standard_in_PRODUCTS_and_components_and_accessories_in_GOODS()
    {
        // 4b.4, 4b.9: 4 products + 2 frames + 12 components + 6 accessories = 24.
        var items = Items;
        Assert.Equal(24, items.All.Count);
        Assert.Equal(Manufacturing.MadeItems(small: true).Order(StringComparer.Ordinal), items.Made);
        Assert.Equal(Manufacturing.Products(small: true).Order(StringComparer.Ordinal), items.Products);
        Assert.Equal(Manufacturing.Frames(small: true).Order(StringComparer.Ordinal), items.Frames);
        Assert.All(items.Made, i =>
        {
            Assert.Equal("standard", items.Method(i));
            Assert.Equal("none", items.Tracking(i));
        });

        // Components: 12, of which 9 average and 3 FIFO (the tubes, sheet and boards); 1 lot-tracked (paint or glue).
        // Units are upper case (M, KG, PCS, BOX): item.create refuses lower case with item.unit-invalid (erratum DME20).
        Assert.Equal(12, items.Components.Count);
        Assert.Equal(9, items.Components.Count(i => items.Method(i) == "average"));
        Assert.Equal(3, items.Components.Count(i => items.Method(i) == "fifo"));
        Assert.Single(items.Components, i => items.Tracking(i) == "lot");
        Assert.DoesNotContain(items.Components, i => items.Tracking(i) == "serial");
        Assert.All(items.Components, i => Assert.Contains(items.Unit(i), new[] { "M", "KG", "PCS", "BOX" }));
        Assert.All(items.Components.Where(i => items.Method(i) == "fifo"), i => Assert.Contains(items.Unit(i), new[] { "M", "KG", "PCS" }));
        Assert.All(items.Components.Where(i => items.Tracking(i) == "lot"), i => Assert.Equal("average", items.Method(i)));

        // Accessories: 6 at MAIN, average, untracked, in the units of the CBL, PER and OFF bands (PCS or BOX).
        Assert.Equal(6, items.Accessories.Count);
        Assert.All(items.Accessories, i =>
        {
            Assert.Equal("average", items.Method(i));
            Assert.Equal("none", items.Tracking(i));
            Assert.Contains(items.Unit(i), new[] { "PCS", "BOX" });
        });

        // Owner, in plans of at most 250 steps.
        Assert.All(SetupCommands("item.create"), c => Assert.Equal(DemoActorRole.Owner, c.Plan.Actor));
    }

    [Fact]
    public void DD100_the_plant_is_a_location_without_bins_next_to_MAIN_and_there_is_no_SHOP()
    {
        // [SCENARIO] DD100 (4b.3 step 1); 4b.5: T8 is not used, no SHOP.
        var locations = Run.CommandsNamed("location.create").ToDictionary(l => l.Str("code"));
        Assert.Equal(["MAIN", Manufacturing.Plant], locations.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("Tootmine", locations[Manufacturing.Plant].Str("name"));
        Assert.False(locations[Manufacturing.Plant].Has("binsRequired") && locations[Manufacturing.Plant].Get("binsRequired").GetBoolean());
        Assert.Empty(locations[Manufacturing.Plant].Arr("bins"));
        Assert.True(locations["MAIN"].Get("binsRequired").GetBoolean());
        Assert.Equal(Trading.MainBins.Order(StringComparer.Ordinal), locations["MAIN"].Strs("bins").Order(StringComparer.Ordinal));
        Assert.Empty(Run.CommandsNamed("stock.post-transfer"));
    }

    [Fact]
    public void DD100_four_work_centers_with_their_rates_from_Start_and_one_variable_work_center_hour_overhead_rule_each()
    {
        // [SCENARIO] DD100 (4b.3 step 3, 4b.4 table).
        var created = SetupCommands("work-center.create");
        Assert.Equal(Manufacturing.WorkCenters.Select(w => w.Code).Order(StringComparer.Ordinal), created.Select(c => c.Json.Str("code")).Order(StringComparer.Ordinal));
        foreach (var wc in Manufacturing.WorkCenters)
        {
            var (plan, json) = created.Single(c => c.Json.Str("code") == wc.Code);
            Assert.Equal(DemoActorRole.Owner, plan.Actor);
            Assert.Equal(wc.Name, json.Str("name"));
            Assert.Equal("internal", json.StrOrNull("kind") ?? "internal");
            var rate = Assert.Single(json.Arr("rates"));
            Assert.Equal(Manufacturing.Start, rate.Date("validFrom"));
            Assert.Equal(wc.Labour, rate.Dec("labourRate"));
            Assert.Equal(wc.Machine, rate.Has("machineRate") ? rate.Dec("machineRate") : 0m);
        }

        var rules = SetupCommands("overhead-rule.set");
        Assert.Equal(4, rules.Count);
        foreach (var wc in Manufacturing.WorkCenters)
        {
            var (plan, rule) = rules.Single(r => r.Json.Str("code") == wc.OverheadCode);
            Assert.Equal(DemoActorRole.Owner, plan.Actor);
            Assert.Equal(wc.Code, rule.Str("workCenterCode"));
            Assert.Equal("work-center-hour", rule.Str("basis"));
            Assert.Equal("variable", rule.StrOrNull("behaviour") ?? "variable");
            Assert.Equal(wc.OverheadRate, rule.Dec("rate"));
            Assert.Equal(Manufacturing.Applied, rule.Str("absorptionAccount"));
            Assert.Equal(Manufacturing.Start, rule.Date("validFrom"));
        }
    }

    [Fact]
    public void DD100_every_made_item_has_a_certified_BOM_V1_and_routing_V1_with_frames_before_the_desks_that_use_them()
    {
        // [SCENARIO] DD100 (4b.3 step 4, 4b.4 BOMs and routings).
        var items = Items;
        var boms = SetupCommands("bom.save-version");
        var routings = SetupCommands("routing.save-version");
        Assert.Equal(items.Made, boms.Select(b => b.Json.Str("itemNo")).Order(StringComparer.Ordinal));
        Assert.Equal(items.Made, routings.Select(r => r.Json.Str("itemNo")).Order(StringComparer.Ordinal));

        foreach (var (plan, bom) in boms)
        {
            var item = bom.Str("itemNo");
            Assert.Equal(DemoActorRole.Owner, plan.Actor);
            Assert.Equal("V1", bom.Str("versionCode"));
            Assert.Equal(Manufacturing.Start, bom.Date("validFrom"));
            Assert.Equal("standard", bom.StrOrNull("kind") ?? "standard");
            Assert.Equal(0m, bom.Has("overOutputTolerancePercent") ? bom.Dec("overOutputTolerancePercent") : 0m);
            var lines = bom.Arr("lines");
            Assert.All(lines, l =>
            {
                var component = l.Str("componentItemNo");
                Assert.True(items.IsComponent(component) || items.Frames.Contains(component), $"{item}'s BOM uses {component}, neither a component nor a frame.");
                Assert.InRange(l.Has("scrapPercent") ? l.Dec("scrapPercent") : 0m, 0m, 3m);
                Assert.Equal(5m, l.Dec("abnormalTolerancePercent"));
                Assert.True(l.Dec("quantityPer") > 0m);
                Assert.True(Manufacturing.Decimals(l.Dec("quantityPer")) <= 3, $"{item}: quantityPer {l.Dec("quantityPer")} has more than 3 decimals.");
                if (items.All.ContainsKey(component) && items.Unit(component) == "PCS")
                {
                    Assert.Equal(Math.Round(l.Dec("quantityPer")), l.Dec("quantityPer"));
                }
            });

            if (Manufacturing.IsDesk(item))
            {
                // Their frame 1, a top board 1, hardware, four glides and a box.
                Assert.Equal(5, lines.Count);
                Assert.Equal(1m, Assert.Single(lines, l => l.Str("componentItemNo") == Manufacturing.FrameOf(item)).Dec("quantityPer"));
                Assert.Contains(lines, l => l.Dec("quantityPer") == 4m && items.IsComponent(l.Str("componentItemNo")));
            }
            else if (Manufacturing.IsFrame(item))
            {
                // Tube 4.0–6.5 m, welding wire and paint powder: 3–4 lines, no frame.
                Assert.InRange(lines.Count, 3, 4);
                Assert.Contains(lines, l => items.Unit(l.Str("componentItemNo")) == "M" && l.Dec("quantityPer") >= 4.0m && l.Dec("quantityPer") <= 6.5m);
                Assert.DoesNotContain(lines, l => Manufacturing.IsFrame(l.Str("componentItemNo")));
            }
            else
            {
                Assert.InRange(lines.Count, 4, 7);
                Assert.DoesNotContain(lines, l => Manufacturing.IsFrame(l.Str("componentItemNo")));
            }
        }

        foreach (var (plan, routing) in routings)
        {
            var item = routing.Str("itemNo");
            Assert.Equal(DemoActorRole.Owner, plan.Actor);
            Assert.Equal("V1", routing.Str("versionCode"));
            Assert.Equal(20m, routing.Dec("standardLotSize"));
            var operations = routing.Arr("operations").OrderBy(o => o.Get("operationNo").GetInt32()).ToArray();
            Assert.Equal(Manufacturing.RoutingOf(item), operations.Select(o => o.Str("workCenterCode")));
            Assert.All(operations, o =>
            {
                Assert.InRange(o.Dec("setupHours"), 0.25m, 1.00m);
                Assert.InRange(o.Dec("runHours"), 0.10m, 0.80m);
                var crew = o.Has("crewSize") ? o.Dec("crewSize") : 1m;
                Assert.Equal(o.Str("workCenterCode") == "ASSY" && item.StartsWith("CAB-", StringComparison.Ordinal) ? 2m : 1m, crew);
                Assert.Equal(25m, o.Dec("abnormalTolerancePercent"));
            });
        }

        // Certified, each V1, by the owner.
        Assert.Equal(items.Made, SetupCommands("bom.certify").Where(c => c.Json.Str("versionCode") == "V1").Select(c => c.Json.Str("itemNo")).Order(StringComparer.Ordinal));
        Assert.Equal(items.Made, SetupCommands("routing.certify").Where(c => c.Json.Str("versionCode") == "V1").Select(c => c.Json.Str("itemNo")).Order(StringComparer.Ordinal));
        Assert.Equal(6, Run.Events("bom.version-certified").Count);
        Assert.Equal(6, Run.Events("routing.version-certified").Count);

        // Frames before the products that use them: a frame's BOM is saved before any BOM that names it.
        var order = Run.Commands.Select((c, i) => (c, i)).Where(x => x.c.Name == "bom.save-version").ToDictionary(x => x.c.Json.Str("itemNo"), x => x.i);
        foreach (var (_, bom) in boms)
        {
            foreach (var frame in bom.Arr("lines").Select(l => l.Str("componentItemNo")).Where(Manufacturing.IsFrame))
            {
                Assert.True(order[frame] < order[bom.Str("itemNo")], $"{frame}'s BOM comes after {bom.Str("itemNo")}'s.");
            }
        }
    }

    [Fact]
    public void DD100_STD_2026_is_effective_at_Start_rolled_up_from_the_components_planned_costs_and_activated_for_every_made_item()
    {
        // [SCENARIO] DD100 (4b.3 step 5): STD-{year of Start}, effective Start; material of each bought component = its
        // sourcing price; roll-up of every product (which rolls the frames too); activation of every made item at Start.
        var items = Items;
        var version = Assert.Single(SetupCommands("standard-cost.create-version"));
        Assert.Equal("STD-2026", version.Json.Str("code"));
        Assert.Equal(Manufacturing.Start, version.Json.Date("effectiveDate"));
        Assert.Equal(DemoActorRole.Owner, version.Plan.Actor);

        var prices = Run.CommandsNamed("planning.set-sourcing").GroupBy(s => s.Str("itemNo")).ToDictionary(g => g.Key, g => g.Select(s => s.Dec("unitPrice")).ToArray());
        var set = SetupCommands("standard-cost.set");
        Assert.Equal(items.Components, set.Select(s => s.Json.Str("itemNo")).Order(StringComparer.Ordinal));
        Assert.All(set, s =>
        {
            Assert.Equal("STD-2026", s.Json.Str("versionCode"));
            var elements = s.Json.Get("elements");
            Assert.Equal(prices[s.Json.Str("itemNo")].Min(), elements.Dec("material"));
            Assert.Equal(elements.Dec("material"), Manufacturing.Total(elements));
        });

        var rolled = SetupCommands("standard-cost.roll-up").SelectMany(r => r.Json.Strs("itemNos")).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(items.Products, rolled.Order(StringComparer.Ordinal));
        Assert.All(SetupCommands("standard-cost.roll-up"), r => Assert.Equal("STD-2026", r.Json.Str("versionCode")));
        Assert.Contains(Run.Events("standard-cost.rolled-up"), e => Manufacturing.IsFrame(e.Str("itemNo")));

        var activated = SetupCommands("standard-cost.activate");
        Assert.Equal(items.Made, activated.Select(a => a.Json.Str("itemNo")).Order(StringComparer.Ordinal));
        Assert.All(activated, a =>
        {
            Assert.Equal("STD-2026", a.Json.Str("versionCode"));
            Assert.Equal(Manufacturing.Start, a.Json.Date("postingDate"));
        });
        Assert.Equal(6, Run.Events("standard-cost.activated").Count);
        Assert.Empty(Run.CommandsNamed("standard-cost.create-version").Skip(1));
    }

    [Fact]
    public void DD100_planning_parameters_at_PLANT_for_every_made_item_and_component_and_a_EUR_sourcing_for_every_component()
    {
        // [SCENARIO] DD100 (4b.3 step 6, 4b.4 planning parameters and sourcing).
        var items = Items;
        var parameters = SetupCommands("planning.set-item-parameters").ToDictionary(p => p.Json.Str("itemNo"), p => p.Json);
        Assert.Equal(items.Made.Concat(items.Components).Order(StringComparer.Ordinal), parameters.Keys.Order(StringComparer.Ordinal));
        foreach (var (item, p) in parameters)
        {
            Assert.Equal(Manufacturing.Plant, p.Str("locationCode"));
            if (items.Made.Contains(item))
            {
                Assert.Equal("production", p.Str("replenishment"));
                Assert.Equal(Manufacturing.IsFrame(item) ? 2 : 3, p.Get("leadTimeDays").GetInt32());
                Assert.Equal(20m, p.Dec("minimumQuantity"));
                Assert.Equal(10m, p.Dec("orderMultiple"));
                if (Manufacturing.IsFrame(item))
                {
                    Assert.Equal(0m, p.Has("safetyStock") ? p.Dec("safetyStock") : 0m);
                }
                else
                {
                    Assert.InRange(p.Dec("safetyStock"), 10m, 30m);
                }
            }
            else
            {
                Assert.Equal("purchase", p.Str("replenishment"));
                var safety = p.Has("safetyStock") ? p.Dec("safetyStock") : 0m;
                Assert.True(items.Method(item) == "fifo" ? safety > 0m : safety == 0m, $"{item} ({items.Method(item)}) has safety stock {safety}.");
            }
        }

        var sourcing = SetupCommands("planning.set-sourcing");
        Assert.Equal(items.Components, sourcing.Select(s => s.Json.Str("itemNo")).Distinct().Order(StringComparer.Ordinal));
        var vendors = Run.CommandsNamed("vendor.create").ToDictionary(v => v.Id("vendorId"), v => v);
        Assert.All(sourcing, s =>
        {
            Assert.Equal(DemoActorRole.Owner, s.Plan.Actor);
            Assert.Equal("EUR", s.Json.Str("currency"));
            Assert.Equal(Manufacturing.Start, s.Json.Date("validFrom"));
            Assert.InRange(s.Json.Get("leadTimeDays").GetInt32(), 3, 12);
            Assert.True(s.Json.Dec("unitPrice") > 0m && Manufacturing.Decimals(s.Json.Dec("unitPrice")) <= 2);
            Assert.True(vendors.ContainsKey(s.Json.Id("vendorId")), "A sourcing names a vendor the run did not create.");
            Assert.NotEqual("US", vendors[s.Json.Id("vendorId")].StrOrNull("countryCode"));
        });

        // Where a component has a second vendor, it is 2 % dearer.
        foreach (var byItem in sourcing.GroupBy(s => s.Json.Str("itemNo")).Where(g => g.Count() > 1))
        {
            var p = byItem.Select(s => s.Json.Dec("unitPrice")).Order().ToArray();
            Assert.Equal(2, p.Length);
            Assert.InRange(p[1], (p[0] * 1.02m) - 0.01m, (p[0] * 1.02m) + 0.01m);
        }

        // The goods vendors of 4b.4 (small 3) are added to trading@1's 10 vendors of 4.8 (4 goods, one of them US, and 6
        // expense), which stay as they are (erratum DME8). Every component is sourced from those 3; none is US or USD
        // (decision 34).
        var created = Run.CommandsNamed("vendor.create");
        Assert.Equal(10 + 3, created.Count);
        Assert.Single(created, v => v.StrOrNull("countryCode") == "US");
        var componentVendors = sourcing.Select(s => s.Json.Id("vendorId")).Distinct().ToArray();
        Assert.Equal(3, componentVendors.Length);
        Assert.All(componentVendors, id =>
        {
            Assert.NotEqual("US", vendors[id].StrOrNull("countryCode"));
            Assert.NotEqual("USD", vendors[id].StrOrNull("currency"));
        });
    }

    [Fact]
    public void Setup_runs_its_steps_in_the_order_of_4b_3_and_sends_no_manufacturing_setup_of_the_pack()
    {
        // 4b.3: PLANT, items, work centers and overhead rules, BOMs and routings, standard cost, planning, opening stock.
        // 4b.1, last row: manufacturing.set-posting-setup and manufacturing.set-settings come from the pack, not sent.
        var names = Run.Commands.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain(names, Manufacturing.PackOnlyCommands.Contains);
        Assert.DoesNotContain("inventory.set-posting-setup", names);
        Assert.DoesNotContain("order.set-posting-setup", names);
        Assert.DoesNotContain(names, n => n.StartsWith("crm.", StringComparison.Ordinal) || n.StartsWith("project", StringComparison.Ordinal));

        var setup = Run.Commands.Where(c => c.Plan.Stage == DemoStage.Setup).Select((c, i) => (c.Name, c.Json, Index: i)).ToArray();
        int First(Func<(string Name, JsonElement Json, int Index), bool> match) => setup.First(match).Index;
        int Last(Func<(string Name, JsonElement Json, int Index), bool> match) => setup.Last(match).Index;
        var plant = First(c => c.Name == "location.create" && c.Json.Str("code") == Manufacturing.Plant);
        var steps = new[]
        {
            (Name: "PLANT", From: plant, To: plant),
            (Name: "items", From: First(c => c.Name == "item.create"), To: Last(c => c.Name == "item.create")),
            (Name: "work centers", From: First(c => c.Name is "work-center.create" or "overhead-rule.set"), To: Last(c => c.Name is "work-center.create" or "overhead-rule.set")),
            (Name: "BOMs and routings", From: First(c => c.Name.StartsWith("bom.", StringComparison.Ordinal) || c.Name.StartsWith("routing.", StringComparison.Ordinal)), To: Last(c => c.Name.StartsWith("bom.", StringComparison.Ordinal) || c.Name.StartsWith("routing.", StringComparison.Ordinal))),
            (Name: "standard cost", From: First(c => c.Name.StartsWith("standard-cost.", StringComparison.Ordinal)), To: Last(c => c.Name.StartsWith("standard-cost.", StringComparison.Ordinal))),
            (Name: "planning", From: First(c => c.Name.StartsWith("planning.set-", StringComparison.Ordinal)), To: Last(c => c.Name.StartsWith("planning.set-", StringComparison.Ordinal))),
            (Name: "opening stock", From: First(c => c.Name == "stock.post-receipt"), To: Last(c => c.Name == "stock.post-receipt")),
        };
        for (var i = 1; i < steps.Length; i++)
        {
            Assert.True(steps[i - 1].To < steps[i].From, $"Setup step '{steps[i].Name}' starts before '{steps[i - 1].Name}' ends.");
        }

        Assert.All(Run.Plans.Where(p => p.Stage == DemoStage.Setup), p => Assert.InRange(p.Plan.Commands.Count, 1, 250));
        Assert.All(Run.Plans, p => Assert.Contains(p.Module, Manufacturing.Modules));
    }

    [Fact]
    public void Opening_stock_is_dated_Start_against_2900_components_and_products_at_PLANT_products_without_unit_cost()
    {
        // 4b.3 step 7: components at PLANT with their cost; products at PLANT without unitCost (a standard item is valued by
        // its rule); accessories at MAIN as 4.3 (into their home bins). Never opening: true (decision 28).
        var items = Items;
        var receipts = SetupCommands("stock.post-receipt");
        Assert.NotEmpty(receipts);
        var lines = receipts.SelectMany(r => r.Json.Arr("lines").Select(l => (Receipt: r.Json, Line: l))).ToArray();
        Assert.All(receipts, r =>
        {
            Assert.Equal(DemoActorRole.Owner, r.Plan.Actor);
            Assert.Equal(Manufacturing.Start, r.Json.Date("postingDate"));
            Assert.False(r.Json.Has("opening") && r.Json.Get("opening").GetBoolean());
            Assert.InRange(r.Json.Arr("lines").Count, 1, 100);
        });
        Assert.All(lines, x =>
        {
            var item = x.Line.Str("itemNo");
            Assert.Equal("2900", x.Line.Str("offsetAccount"));
            if (items.Made.Contains(item))
            {
                Assert.Equal(Manufacturing.Plant, x.Receipt.Str("locationCode"));
                Assert.False(x.Line.Has("unitCost"), $"{item} is a standard item; its opening stock must have no unitCost.");
            }
            else if (items.IsComponent(item))
            {
                Assert.Equal(Manufacturing.Plant, x.Receipt.Str("locationCode"));
                Assert.True(x.Line.Dec("unitCost") > 0m);
                Assert.False(x.Line.Has("bin"));
                if (items.Tracking(item) == "lot")
                {
                    // Paint and glue: lot-tracked with an expiry 365 days after the lot's receipt.
                    Assert.True(x.Line.Has("lot") && x.Line.Has("lotExpiry"), $"{item}'s opening lot has no code or expiry.");
                }
            }
            else
            {
                Assert.Equal("MAIN", x.Receipt.Str("locationCode"));
                Assert.StartsWith(x.Line.Dec("unitCost") >= 50m ? "B-" : "A-", x.Line.Str("bin"), StringComparison.Ordinal);
            }
        });

        Assert.All(items.Components, c => Assert.Contains(lines, x => x.Line.Str("itemNo") == c));
        Assert.All(items.Products, p => Assert.Contains(lines, x => x.Line.Str("itemNo") == p));
        Assert.All(items.Accessories, a => Assert.Contains(lines, x => x.Line.Str("itemNo") == a));

        // The products' opening stock is valued at the active standard (1530, not 1500).
        var productIds = receipts.Where(r => r.Json.Arr("lines").Any(l => items.Made.Contains(l.Str("itemNo")))).Select(r => r.Json.Id("commandId")).ToHashSet();
        var productLines = Run.Kernel.Journal.Where(e => productIds.Contains(e.CommandId)).SelectMany(e => e.Entry.Lines)
            .Where(l => l.Stock is { } s && items.Made.Contains(s.Item)).ToArray();
        Assert.NotEmpty(productLines);
        Assert.All(productLines, l => Assert.Equal(Manufacturing.ProductsInventory, l.Account));
    }

    [Fact]
    public void People_are_eight_with_the_manufacturing_roles()
    {
        // 4b.3, small: DIRECTOR 1, PLANTMGR 1, OPERATOR 3, SALES 1, BUYER 0, WAREHOUSE 1, OFFICE 1.
        var roles = Run.CommandsNamed("resource-role.create").Select(r => (r.Str("code"), r.Str("name"))).ToArray();
        Assert.Contains(("PLANTMGR", "Tootmisjuht"), roles);
        Assert.Contains(("OPERATOR", "Operaator"), roles);
        Assert.Contains(("DIRECTOR", "Juhataja"), roles);
        var resources = Run.CommandsNamed("resource.create");
        Assert.Equal(
            new[] { "DIRECTOR", "OFFICE", "OPERATOR", "OPERATOR", "OPERATOR", "PLANTMGR", "SALES", "WAREHOUSE" },
            resources.Select(r => r.Str("roleCode")).Order(StringComparer.Ordinal).ToArray());
        Assert.Empty(Run.CommandsNamed("project-entry.record-time"));
    }
}
