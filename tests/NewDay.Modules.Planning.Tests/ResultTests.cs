using System.Text.RegularExpressions;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Manufacturing.Tests;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.Expected;
using static NewDay.Modules.Planning.Tests.PlanningKit;

namespace NewDay.Modules.Planning.Tests;

/// <summary>
/// docs/specs/planning.md §5 "Result, determinism, bounds (P1)": the header and coverage parts (MRP40), the basis (MRP41),
/// asOf from ReadScope.Today (MRP43), the refusals (MRP45, MRP45b), paging (MRP46), simulate and tenancy (MRP47).
/// MRP42 is <see cref="PlanningPropertyTests"/>; MRP44 and MRP45c are <see cref="ReadBoundTests"/>.
/// </summary>
public sealed partial class ResultTests
{
    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex Sha256Hex();

    [Fact]
    public async Task MRP40_the_header_and_the_coverage_parts()
    {
        // [SCENARIO] MRP40
        var (k, d) = GPlan();

        var plan = await PlanAsync(k, Door);

        Assert.Equal("2026-12-07", Txt(plan.Header, "asOf"));
        Assert.Equal("2027-03-07", Txt(plan.Header, "horizonEnd"));
        Assert.Equal(Plant, Txt(plan.Header, "locationCode"));
        Assert.Equal(Mrp10Scope, plan.Scope);
        Assert.Empty(plan.Warnings);
        Assert.Matches(Sha256Hex(), plan.Basis);

        var row = plan.Row(Blank, $"{d.Mo1}/1");
        Assert.Equal(
            [
                ("reserved", "BL-90", (string?)null, (decimal?)null, (string?)null, (string?)null, false, 1m),
                ("incoming", null, d.Mo2, 1m, "2026-12-08", null, false, 2m),
                ("proposed", null, null, null, null, "P-2", false, 1m),
            ],
            Arr(row, "coverage").Select(p => (Txt(p, "source"), Opt(p, "lot"), Opt(p, "orderNo"), NumOpt(p, "lineNo"), Opt(p, "date") is { } date && Txt(p, "source") == "incoming" ? date : null, Opt(p, "proposalId"), Bool(p, "late"), Num(p, "quantity"))));
        Assert.Equal((1m, 0m, 2m, 1m, 0m), (Num(row, "reserved"), Num(row, "stock"), Num(row, "incoming"), Num(row, "proposed"), Num(row, "uncovered")));
        Assert.Equal((Blank, 1m, "production-component", false, 4m, "proposed"), (Txt(row, "itemNo"), Num(row, "level"), Txt(row, "kind"), Bool(row, "pastDue"), Num(row, "quantity"), Txt(row, "status")));

        // Erratum PE1: every row also carries the read's location, asOf, horizon and basis (the header of a paged query).
        Assert.All(plan.Rows.Concat(plan.Proposals), r =>
        {
            Assert.Equal(Plant, Txt(r, "locationCode"));
            Assert.Equal("2026-12-07", Txt(r, "asOf"));
            Assert.Equal(90m, Num(r, "horizonDays"));
            Assert.Equal(plan.Basis, Txt(r, "basis"));
        });
    }

    [Fact]
    public async Task MRP41_the_same_state_gives_the_same_plan_and_basis_and_an_unread_state_does_not_change_it()
    {
        // [SCENARIO] MRP41
        var (k, _) = GPlan();

        var first = await PlanAsync(k, Door);
        var second = await PlanAsync(k, Door);
        Assert.Equal(WireJson(first.Header).ToJsonString(), WireJson(second.Header).ToJsonString());
        Assert.Equal(first.Whole(), second.Whole());

        // SCREW is outside the scope: the read never reads its states.
        Run(k, StockIn(Dec(4), Plant, RLine(Sw, 10m, 0.10m)));
        var afterScrew = await PlanAsync(k, Door);
        Assert.Equal(first.Basis, afterScrew.Basis);
        Assert.Equal(first.Whole(), afterScrew.Whole());

        // A receipt of COIL-2000 (in the scope) changes the basis, though K-21 still covers P-2/1.
        Run(k, StockIn(Dec(4), Plant, RLine(Coil2000, 5m, 32.00m, lot: "K-26").WithLotAttributes(Coil(2000m, 5m, 157m))));
        var afterCoil = await PlanAsync(k, Door);
        Assert.NotEqual(first.Basis, afterCoil.Basis);
    }

    [Theory]
    [InlineData(PlanningReadNames.Requirements)]
    [InlineData(PlanningReadNames.Proposals)]
    public async Task MRP41_a_different_parameter_gives_a_different_basis(string query)
    {
        // MRP41: the basis covers the read's parameters too, so the same state read with another horizon is another basis.
        var (k, _) = GPlan();

        var page90 = await PageAsync(k, query, Filters(Door, AsOf));
        var page60 = await PageAsync(k, query, Filters(Door, AsOf, horizonDays: 60));

        Assert.NotEqual(Txt(WireJson(page90.Rows[0]), "basis"), Txt(WireJson(page60.Rows[0]), "basis"));
    }

    [Fact]
    public async Task MRP43_without_asOf_the_plan_is_for_ReadScope_Today()
    {
        // [SCENARIO] MRP43 (erratum PE11: in process, through ReadScope.Today, instead of GET on a host).
        var (k, d) = GPlan();

        var plan = await PlanAsync(k, Door, today: Dec(7), useToday: true);
        Assert.Equal("2026-12-07", Txt(plan.Header, "asOf"));
        Assert.Equal(Mrp10Rows(d), plan.AllRows);
        Assert.Equal(Mrp10Proposals(d), plan.AllProposals);

        var (rows, _) = await QueryAllAsync(k, PlanningReadNames.Requirements, Filters(Door), today: Dec(7));
        Assert.Equal(Mrp10Rows(d), rows.Select(RowText));
        Assert.All(rows, r => Assert.Equal("2026-12-07", Txt(r, "asOf")));

        var later = await PlanAsync(k, Door, today: Dec(9), useToday: true);
        Assert.Equal("2026-12-09", Txt(later.Header, "asOf"));
        Assert.Equal("2027-03-09", Txt(later.Header, "horizonEnd"));
    }

    // ---- MRP45 / MRP45b: refusals -----------------------------------------------------------------------------------------

    [Fact]
    public async Task MRP45_itemNo_and_locationCode_are_required()
    {
        // [SCENARIO] MRP45: without itemNo → query.parameter-required (itemNo); the same for locationCode.
        var (k, _) = GPlan();

        foreach (var query in new[] { PlanningReadNames.Requirements, PlanningReadNames.Proposals })
        {
            var noItem = await QueryRefusedAsync(k, query, new Dictionary<string, string> { ["locationCode"] = Plant });
            Assert.Equal(("query.parameter-required", "itemNo"), (noItem.Code, noItem.Field));
            var noLocation = await QueryRefusedAsync(k, query, new Dictionary<string, string> { ["itemNo"] = Door });
            Assert.Equal(("query.parameter-required", "locationCode"), (noLocation.Code, noLocation.Field));
        }
    }

    [Fact]
    public async Task MRP45_at_most_20_items()
    {
        // [SCENARIO] MRP45: 21 items → query.parameter-invalid (itemNo, max 20); 20 are read.
        string[] extra = [.. Enumerable.Range(1, 21).Select(i => $"PLN-{i:00}")];
        var (k, _) = GPlan(more: [.. extra.Select(i => (Command)Item(i, i, "PCS", Goods, CostingMethod.Fifo))]);

        var error = await QueryRefusedAsync(k, PlanningReadNames.Requirements, Filters(string.Join(',', extra)));
        Assert.Equal("query.parameter-invalid itemNo {max=20}", ErrorText(error));

        var twenty = await PlanAsync(k, string.Join(',', extra.Take(20)));
        Assert.Equal(20, twenty.Scope.Length);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(367)]
    public async Task MRP45_horizonDays_is_1_to_366(int horizon)
    {
        // [SCENARIO] MRP45: horizonDays 0 and 367 → query.parameter-invalid (horizonDays, min 1, max 366).
        var (k, _) = GPlan();

        var error = await QueryRefusedAsync(k, PlanningReadNames.Requirements, Filters(Door, AsOf, horizonDays: horizon));

        Assert.Equal("query.parameter-invalid horizonDays {max=366, min=1}", ErrorText(error));
    }

    [Theory]
    [InlineData(1, "2026-12-08")]
    [InlineData(366, "2027-12-08")]
    public async Task MRP45_edge_horizonDays_1_and_366_are_read(int horizon, string end)
    {
        var (k, _) = GPlan();

        var plan = await PlanAsync(k, Door, horizonDays: horizon);

        Assert.Equal(end, Txt(plan.Header, "horizonEnd"));
    }

    [Fact]
    public async Task MRP45_a_scope_of_201_items_is_too_large_and_200_is_not()
    {
        // [SCENARIO] MRP45: TOP's BOM uses 200 items, so its scope is 201 items; TOP-2's uses 199 (a scope of 200).
        string[] parts = [.. Enumerable.Range(1, 200).Select(i => $"G{i:000}")];
        var k = BaseKernel(
        [
            .. parts.Select(p => (Command)Item(p, p, "PCS", Goods, CostingMethod.Fifo)),
            Item("TOP", "Top", "PCS", Products, CostingMethod.Fifo),
            Bom("TOP", V1Code, Oct(1), [.. parts.Select(p => Line(p, 1m))]),
            Certify("TOP", V1Code),
            Item("TOP-2", "Top two", "PCS", Products, CostingMethod.Fifo),
            Bom("TOP-2", V1Code, Oct(1), [.. parts.Skip(1).Select(p => Line(p, 1m))]),
            Certify("TOP-2", V1Code),
        ]);

        var error = await PlanRefusedAsync(k, new PlanRequest(Plant, ["TOP"], AsOf));
        Assert.Equal("planning.scope-too-large itemNo {items=201, max=200}", ErrorText(error));
        Assert.Equal("planning.requirements", error.Suggestion?.Command);

        var plan = await PlanAsync(k, "TOP-2");
        Assert.Equal(200, plan.Scope.Length);
    }

    [Fact]
    public async Task MRP45_an_item_with_2001_open_rows_is_too_large_and_2000_is_not()
    {
        // [SCENARIO] MRP45: PART's open component lines at PLANT: 2,000 drafts of ASM are read; one more is refused.
        var k = BaseKernel(
            Item("PART", "Part", "PCS", Goods, CostingMethod.Fifo),
            Item("ASM", "Assembly", "PCS", Products, CostingMethod.Fifo),
            Bom("ASM", V1Code, Oct(1), Line("PART", 1m)),
            Certify("ASM", V1Code),
            Routing("ASM", V1Code, Oct(1), 1m, new RoutingOperation(10, Assy, "Assembly", RunHours: 0.1m)),
            CertifyRouting("ASM", V1Code));
        for (var i = 0; i < 2000; i++)
        {
            Run(k, new CreateProductionOrder(Id(), "ASM", Plant, Dec(10), 1m));
        }

        var plan = await PlanAsync(k, "PART");
        Assert.Equal(2000, plan.RowsOf("PART").Length);

        Run(k, new CreateProductionOrder(Id(), "ASM", Plant, Dec(10), 1m));
        var error = await PlanRefusedAsync(k, new PlanRequest(Plant, ["PART"], AsOf));
        Assert.Equal("planning.scope-too-large itemNo {item=PART, max=2000, rows=2001}", ErrorText(error));
    }

    [Fact]
    public async Task MRP45b_more_than_20000_rows_in_the_scope_is_too_large()
    {
        // [SCENARIO] MRP45b: 15 lot items with 1,500 lots each at PLANT (none over 2,000; 22,500 in total).
        string[] tops = [.. Enumerable.Range(1, 15).Select(i => $"LOTS-{i:00}")];
        var k = BaseKernel([.. tops.Select(t => (Command)Item(t, t, "PCS", Goods, CostingMethod.Fifo, ItemTracking.Lot))]);
        foreach (var top in tops)
        {
            // A stock document has at most 500 lines.
            for (var from = 1; from <= 1500; from += 500)
            {
                Run(k, StockIn(Dec(1), Plant, [.. Enumerable.Range(from, 500).Select(i => RLine(top, 1m, 1.00m, lot: $"{top}-{i:0000}"))]));
            }
        }

        var error = await PlanRefusedAsync(k, new PlanRequest(Plant, tops, AsOf));

        Assert.Equal("planning.scope-too-large itemNo {max=20000, rows=22500}", ErrorText(error));
        Assert.Equal("planning.requirements", error.Suggestion?.Command);
    }

    [Fact]
    public async Task MRP45b_an_unknown_item_or_location_is_refused_with_its_list_as_the_next_step()
    {
        // [SCENARIO] MRP45b: itemNo=NOPE → item.not-found (itemNo, item NOPE); locationCode=NOWHERE → location.not-found.
        var (k, _) = GPlan();

        var item = await QueryRefusedAsync(k, PlanningReadNames.Requirements, Filters("NOPE"));
        Assert.Equal("item.not-found itemNo {item=NOPE}", ErrorText(item));
        Assert.Equal("item.list", item.Suggestion?.Command);

        var location = await QueryRefusedAsync(k, PlanningReadNames.Proposals, Filters(Door, location: "NOWHERE"));
        Assert.Equal(("location.not-found", "locationCode"), (location.Code, location.Field));
        Assert.Equal("location.list", location.Suggestion?.Command);
    }

    [Fact]
    public async Task MRP45b_a_cycle_refusal_suggests_saving_a_BOM_version()
    {
        // The Errors table: planning.cycle-in-scope → bom.save-version.
        var k = BaseKernel(
            Item("S", "S", "L", Goods, CostingMethod.Average),
            Item("R", "R", "L", Goods, CostingMethod.Average),
            Bom("R", V1Code, Oct(1), Line("S", 1m)),
            Certify("R", V1Code),
            Bom("S", V1Code, Oct(1), Line("R", 0.5m)),
            Certify("S", V1Code));

        var error = await QueryRefusedAsync(k, PlanningReadNames.Requirements, Filters("S"));

        Assert.Equal(PlanningErrors.CycleInScope, error.Code);
        Assert.Equal("bom.save-version", error.Suggestion?.Command);
    }

    // ---- MRP46: paging --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task MRP46_254_rows_page_as_100_100_54_each_once_in_order()
    {
        // [SCENARIO] MRP46: 250 more DOOR lines (one order, 14 Dec): DOOR 251 rows, BLANK 2, COIL-2000 1.
        var (k, _) = GPlan();
        ReleasedSaleLines(k, Dec(14), Enumerable.Repeat((Door, 1m), 250));
        var plan = await PlanAsync(k, Door);
        Assert.Equal(254, plan.Rows.Length);

        var sizes = new List<int>();
        var paged = new List<string>();
        string? after = null;
        do
        {
            var page = await PageAsync(k, PlanningReadNames.Requirements, Filters(Door, AsOf), after, 100);
            sizes.Add(page.Rows.Count);
            paged.AddRange(page.Rows.Select(r => RowText(WireJson(r))));
            after = page.Next;
        }
        while (after is not null);

        Assert.Equal([100, 100, 54], sizes);
        Assert.Equal(plan.AllRows, paged);
    }

    [Fact]
    public async Task MRP46_a_cursor_of_a_changed_plan_is_refused_plan_changed_and_a_new_page_1_works()
    {
        // [SCENARIO] MRP46
        var (k, _) = GPlan();
        ReleasedSaleLines(k, Dec(14), Enumerable.Repeat((Door, 1m), 250));
        var page1 = await PageAsync(k, PlanningReadNames.Requirements, Filters(Door, AsOf), limit: 100);
        Assert.NotNull(page1.Next);

        Run(k, StockIn(Dec(4), Plant, new StockReceiptLine(Door, 1m, 81.50m, Serials: ["D-9"])));

        var error = await QueryRefusedAsync(k, PlanningReadNames.Requirements, Filters(Door, AsOf), page1.Next);
        Assert.Equal(("planning.plan-changed", "after"), (error.Code, error.Field));
        Assert.Equal("planning.requirements", error.Suggestion?.Command);

        var again = await PageAsync(k, PlanningReadNames.Requirements, Filters(Door, AsOf), limit: 100);
        Assert.Equal(100, again.Rows.Count);
        Assert.Contains("D-9", RowText(WireJson(again.Rows[0])), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PE19_a_rate_committed_between_pages_changes_the_basis_and_refuses_the_next_page()
    {
        // Erratum PE19 (the review of #492): the rate lookup reads only states the loader read, so the rates a plan uses
        // are in its basis. SO-3 and SO-4 COIL-1000 make two rows; P-1 is V2's USD purchase ordered 20 Dec (MRP30). A USD
        // rate from 15 Dec, committed after page 1, is the rate of that order date.
        var (k, _) = GPlan();
        ReleasedSale(k, Coil1000, 80m, Jan(10));
        ReleasedSale(k, Coil1000, 20m, Jan(12));
        var before = await PlanAsync(k, Coil1000);
        var page1 = await PageAsync(k, PlanningReadNames.Requirements, Filters(Coil1000, AsOf), limit: 1);
        Assert.NotNull(page1.Next);

        Run(k, new SetExchangeRate(Id(), Usd, Dec(15), 0.950000m));

        var after = await PlanAsync(k, Coil1000);
        Assert.NotEqual(before.Basis, after.Basis);
        var error = await QueryRefusedAsync(k, PlanningReadNames.Requirements, Filters(Coil1000, AsOf), page1.Next);
        Assert.Equal(("planning.plan-changed", "after"), (error.Code, error.Field));
        var proposals1 = await PageAsync(k, PlanningReadNames.Proposals, Filters(Coil1000, AsOf), limit: 1);
        Assert.Equal(after.Basis, Txt(WireJson(proposals1.Rows[0]), "basis"));
    }

    [Fact]
    public async Task MRP46_a_proposals_cursor_of_a_changed_plan_is_refused_too()
    {
        // MRP46 for planning.proposals: 60 DOOR orders on 60 days (DOOR's window is 0) give > 1 page of proposals.
        var (k, _) = GPlan();
        for (var i = 0; i < 60; i++)
        {
            ReleasedSale(k, Door, 1m, Dec(15).AddDays(i));
        }

        var page1 = await PageAsync(k, PlanningReadNames.Proposals, Filters(Door, AsOf), limit: 10);
        Assert.NotNull(page1.Next);
        Run(k, StockIn(Dec(4), Plant, new StockReceiptLine(Door, 1m, 81.50m, Serials: ["D-9"])));

        var error = await QueryRefusedAsync(k, PlanningReadNames.Proposals, Filters(Door, AsOf), page1.Next);

        Assert.Equal(("planning.plan-changed", "after"), (error.Code, error.Field));
    }

    [Fact]
    public async Task MRP46_a_garbage_cursor_is_invalid_paging()
    {
        // [SCENARIO] MRP46: after=garbage → query.invalid-paging. In process a bad cursor is a FormatException, which the
        // REST host maps to 400 query.invalid-paging (as every query); a typed refusal with that code is accepted too.
        var (k, _) = GPlan();

        var thrown = await Record.ExceptionAsync(() => PageAsync(k, PlanningReadNames.Requirements, Filters(Door, AsOf), "garbage"));

        Assert.NotNull(thrown);
        if (thrown is QueryRefusedException refused)
        {
            Assert.Equal("query.invalid-paging", refused.Error.Code);
        }
        else
        {
            Assert.IsAssignableFrom<FormatException>(thrown);
        }
    }

    // ---- MRP47: simulate writes nothing; tenancy ------------------------------------------------------------------------

    [Fact]
    public async Task MRP47_simulating_a_release_and_a_shipment_changes_neither_the_plan_nor_the_basis()
    {
        // [SCENARIO] MRP47 (P1 part): MO-1 is left a draft so its release can be simulated.
        var (k, d) = GPlan(new GPlanOptions { Mo1Released = false });
        var before = await PlanAsync(k, Door);

        var release = k.Simulate(TestContexts.Default, CommandPlan.Of(Release(d.Mo1, Dec(3))));
        var shipment = k.Simulate(TestContexts.Default, CommandPlan.Of(new PostSalesShipment(Id(), d.So1, Dec(5), [new SalesShipmentLineInput(1, 2m, Serials: ["D-1", "D-2"])])));
        Assert.True(release.Succeeded && release.Events.Count > 0, "The release must simulate.");
        Assert.True(shipment.Succeeded && shipment.Events.Count > 0, "The shipment must simulate.");

        var after = await PlanAsync(k, Door);
        Assert.Equal(before.Basis, after.Basis);
        Assert.Equal(before.Whole(), after.Whole());
    }

    private static readonly CompanyId Teine = new(new Guid("00000000-0000-4000-8000-00000000504b"));

    [Fact]
    public async Task MRP47_each_company_sees_only_its_own_plan()
    {
        // [SCENARIO] MRP47: "Teine OÜ" with its own DOOR (purchased) and SO-1 DOOR 3.
        var (k, d) = GPlan();
        var inTeine = TestContexts.Default with { Company = Teine };
        Command[] teine =
        [
            new CreateCompany(Id(), Teine.Value, "Teine OÜ", "87654321", "EUR", "EE", new DateOnly(2026, 1, 1)),
            .. Books().Skip(1),
            Item(Door, "Uks", "PCS", Products, CostingMethod.Fifo),
        ];
        foreach (var command in teine)
        {
            Run(k, command, inTeine);
        }

        var teineSo = No(Run(k, new CreateSalesOrder(Id(), C1, Dec(3), Plant, [new SalesOrderLineInput(Door, 3m, 99.00m)], RequestedDate: Dec(14)), inTeine), "SO");
        Run(k, new ReleaseSalesOrder(Id(), teineSo), inTeine);
        Run(k, Params(Door, PlanningReplenishment.Purchase), inTeine);

        var demo = await PlanAsync(k, Door);
        Assert.Equal(Mrp10Rows(d), demo.AllRows);
        Assert.Equal(Mrp10Proposals(d), demo.AllProposals);

        var other = await PlanAsync(k, Door, company: Teine);
        Assert.Equal([$"{Door} 0"], other.Scope);
        Assert.Equal([$"{Door} sales-line {teineSo}/1 2026-12-14 3: proposed P-1 3 => proposed"], other.AllRows);
        Assert.Equal([$"P-1 purchase {Door} no-vendor - q=3 excess=0 order 2026-12-14 due 2026-12-14 for [{teineSo}/1 3]"], other.AllProposals);
        Assert.NotEqual(demo.Basis, other.Basis);
    }
}
