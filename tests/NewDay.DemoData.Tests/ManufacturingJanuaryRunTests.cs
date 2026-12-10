namespace NewDay.DemoData.Tests;

/// <summary>
/// DD106 on the January run (docs/specs/demo-data.md 4b.5 M0, 4b.8, 9): on Fri 2 Jan 2026, before any other stock step of
/// the day, new rate versions (+4 %), new sourcing versions (+3 %), <c>STD-2026</c> created, set, rolled up and activated,
/// revaluing the made items' stock by <c>SV</c> entries on 4080; orders released in December keep <c>STD-2025</c>.
/// </summary>
[Collection(JanuaryRunGroup.Name)]
public sealed class ManufacturingJanuaryRunTests(JanuaryRunFixture fixture)
{
    private static readonly string[] M0Commands =
        ["work-center.update", "planning.set-sourcing", "standard-cost.create-version", "standard-cost.set", "standard-cost.roll-up", "standard-cost.activate"];

    private RecordedRun Run => fixture.Run.AssertComplete();

    [Fact]
    public void DD106_the_quotas_are_exact_49_product_and_25_accessory_orders()
    {
        // [SCENARIO] DD106: Oct 2025 to Jan 2026 whole, February 5/19. The forced back order is the first working day of
        // Start's second month, Mon 3 Nov 2025 (see the spec question on DTE1 in D3).
        Assert.Equal(49, Manufacturing.JanuaryProductQuota.Values.Sum());
        Assert.Equal(25, Manufacturing.JanuaryAccessoryQuota.Values.Sum());
        Assert.Equal(Manufacturing.JanuaryStart, fixture.Run.Report.Start);
        Manufacturing.AssertQuotas(Run.CommandsNamed("sales.create-order"), Manufacturing.JanuaryProductQuota, Manufacturing.JanuaryAccessoryQuota, new DateOnly(2025, 11, 3));
    }

    [Fact]
    public void DD106_M0_runs_on_2_January_before_any_other_stock_step_of_the_day()
    {
        // [SCENARIO] DD106.
        var day = Manufacturing.NewYearDay;
        Assert.Equal(Trading.NthWorkingDay(new DateOnly(2026, 1, 1), 1), day);
        var stock = Trading.StockPlans(Run.Plans).Where(p => p.BusinessDate == day).ToArray();
        bool IsM0(DemoPlan p) => p.Plan.Commands.All(c => M0Commands.Contains(Demo.ContractName(c)));
        var lastM0 = Array.FindLastIndex(stock, IsM0);
        Assert.True(lastM0 >= 0, "No M0 plan on 2 Jan 2026.");
        Assert.All(stock[..(lastM0 + 1)], p =>
        {
            Assert.True(IsM0(p), $"Plan {p.Key} runs before M0 ends on {day}.");
            Assert.Equal(DemoActorRole.Owner, p.Actor);
        });
        Assert.DoesNotContain(stock[(lastM0 + 1)..], IsM0);

        // Every M0 command of the run is on that day, and none before.
        var m0 = Run.Commands.Where(c => c.Plan.Stage != DemoStage.Setup && M0Commands.Contains(c.Name)).ToArray();
        Assert.NotEmpty(m0);
        Assert.All(m0, c => Assert.Equal(day, c.Plan.BusinessDate));
    }

    [Fact]
    public void DD106_new_rates_are_4_percent_up_new_sourcing_3_percent_up_and_STD_2026_is_activated_for_every_made_item()
    {
        // [SCENARIO] DD106.
        var day = Manufacturing.NewYearDay;
        var newYear = new DateOnly(2026, 1, 1);
        var updates = Run.Commands.Where(c => c.Name == "work-center.update" && c.Plan.BusinessDate == day).ToArray();
        Assert.Equal(Manufacturing.WorkCenters.Select(w => w.Code).Order(StringComparer.Ordinal), updates.Select(u => u.Json.Str("code")).Order(StringComparer.Ordinal));
        foreach (var wc in Manufacturing.WorkCenters)
        {
            var update = updates.Single(u => u.Json.Str("code") == wc.Code).Json;
            var rate = Assert.Single(update.Arr("rates"), r => r.Date("validFrom") == newYear);
            Assert.Equal(Manufacturing.NewYearRate(wc.Labour), rate.Dec("labourRate"));
            Assert.Equal(Manufacturing.NewYearRate(wc.Machine), rate.Has("machineRate") ? rate.Dec("machineRate") : 0m);
        }

        // Sourcing: a new version valid 1 Jan per component and vendor, 3 % up (rounded to cents).
        var before = Run.Commands.Where(c => c.Name == "planning.set-sourcing" && c.Plan.Stage == DemoStage.Setup)
            .ToDictionary(c => (c.Json.Str("itemNo"), c.Json.Id("vendorId")), c => c.Json.Dec("unitPrice"));
        var after = Run.Commands.Where(c => c.Name == "planning.set-sourcing" && c.Plan.BusinessDate == day).Select(c => c.Json).ToArray();
        Assert.Equal(before.Keys.Order(), after.Select(s => (s.Str("itemNo"), s.Id("vendorId"))).Order());
        Assert.All(after, s =>
        {
            Assert.Equal(newYear, s.Date("validFrom"));
            var old = before[(s.Str("itemNo"), s.Id("vendorId"))];
            Assert.InRange(s.Dec("unitPrice"), (old * 1.03m) - 0.01m, (old * 1.03m) + 0.01m);
        });

        // STD-2025 from setup (Start 1 Oct 2025), STD-2026 effective 1 Jan.
        Assert.Equal(["STD-2025", "STD-2026"], Run.CommandsNamed("standard-cost.create-version").Select(v => v.Str("code")).Order(StringComparer.Ordinal));
        var std2026 = Run.CommandsNamed("standard-cost.create-version").Single(v => v.Str("code") == "STD-2026");
        Assert.Equal(newYear, std2026.Date("effectiveDate"));
        var made = Manufacturing.MadeItems(small: true).Order(StringComparer.Ordinal).ToArray();
        var activated = Run.Events("standard-cost.activated").Where(e => e.Str("versionCode") == "STD-2026").ToArray();
        Assert.Equal(made, activated.Select(a => a.Str("itemNo")).Order(StringComparer.Ordinal));
        Assert.All(activated, a =>
        {
            Assert.Equal(day, a.Date("postingDate"));
            Assert.Equal("STD-2025", a.StrOrNull("previousVersion"));
        });
        Assert.All(Run.CommandsNamed("standard-cost.set").Where(s => s.Str("versionCode") == "STD-2026"), s =>
            Assert.Contains(after, a => a.Str("itemNo") == s.Str("itemNo") && a.Dec("unitPrice") == s.Get("elements").Dec("material")));
    }

    [Fact]
    public void DD106_the_made_items_stock_is_revalued_by_SV_entries_on_4080_and_December_releases_keep_STD_2025()
    {
        // [SCENARIO] DD106 (4b.8 "The new year").
        var day = Manufacturing.NewYearDay;
        var sv = Run.Kernel.Journal.Where(e => e.Entry.DocumentNo?.StartsWith("SV", StringComparison.Ordinal) == true && e.Entry.PostingDate == day).ToArray();
        Assert.NotEmpty(sv);
        Assert.All(sv, e => Assert.All(e.Entry.Lines.Where(l => l.Ledger is null), l => Assert.Contains(l.Account, new[] { Manufacturing.ProductsInventory, Manufacturing.Revaluation })));
        Assert.Contains(sv.SelectMany(e => e.Entry.Lines), l => l.Account == Manufacturing.Revaluation && l.Amount.Amount != 0m);
        Assert.Contains(Run.Events("stock.movement-posted"), m => Trading.Kind(m) == "standard-revaluation" && m.Date("postingDate") == day);

        var book = ProductionBook.Of(Run.Kernel.Log);
        var december = book.Orders.Values.Where(o => o.ReleasedOn is { } r && r.Year == 2025 && r.Month == 12).ToArray();
        Assert.NotEmpty(december);
        Assert.All(december, o =>
        {
            Assert.Equal("STD-2025", o.CostVersion);
            Assert.All(o.Settlements.Where(s => s.Has("basis")), s => Assert.Equal("STD-2025", s.Get("basis").StrOrNull("costVersion")));
        });
        Assert.All(book.Orders.Values.Where(o => o.ReleasedOn >= day), o => Assert.Equal("STD-2026", o.CostVersion));
        Assert.Contains(december, o => o.Settlements.Count > 0);
        Assert.True(Run.Report.Verification?.Passed, "verify of the January run did not pass.");
    }
}
