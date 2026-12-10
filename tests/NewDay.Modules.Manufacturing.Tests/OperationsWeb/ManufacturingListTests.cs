using System.Globalization;
using System.Text.Json.Nodes;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.OperationsWeb.OperationsWebReads;

namespace NewDay.Modules.Manufacturing.Tests.OperationsWeb;

/// <summary>
/// docs/specs/operations-web.md (#504) sections 4 and 5 on the Inventory (standard cost) and Manufacturing reads: the cost
/// version list (OW50), the version's items with the revaluation an activation would post (OW51, OW52, OW53, OW54, OW57),
/// <i>Activate all</i>'s query and its plan of activations (OW55, OW56), the standard cost list and record (OW60), BOM and
/// routing lists, records, version lookups and where-used (OW70–OW77), work centers with today's rates (OW78, OW79),
/// overhead rules (OW80), paging (OW91), tenancy (OW90), replay (OW92) and simulate (OW93). Today is 20 Nov 2026.
/// <para>
/// G-STOCK leaves CONTROLLER out (specific costing is M2, see M1/ManufacturingTestData), so OW51's CONTROLLER on hand is 0
/// here, not 5 (SCENARIOS.md, Choices).
/// </para>
/// </summary>
public sealed class ManufacturingListTests
{
    private static readonly DateOnly Jan1 = new(2027, 1, 1);

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static Dictionary<string, decimal> ByAccount(InMemoryKernel kernel, string documentNo) =>
        Entries(kernel, documentNo)
            .SelectMany(e => e.Entry.Lines.Where(l => l.Ledger is null))
            .GroupBy(l => l.Account)
            .Where(g => g.Sum(l => l.Amount.Amount) != 0m)
            .ToDictionary(g => g.Key, g => g.Sum(l => l.Amount.Amount));

    private static QueryRequest Version(string code, params (string Key, string Value)[] more) =>
        Request(Filters([("versionCode", code), .. more]));

    private static Task<List<JsonObject>> VersionItemsAsync(InMemoryKernel kernel, string code, params (string Key, string Value)[] more) =>
        RowsAsync(kernel, "standard-cost.version-items", Version(code, more), bounded: false);

    // ---- OW50: cost versions -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task OW50_cost_versions_newest_effective_date_first()
    {
        // [SCENARIO] OW50
        var kernel = NewKernel(CostVersion(Std2027, Jan1, "Standards 2027"));

        var rows = await RowsAsync(kernel, "cost-version.list");
        Assert.Equal([(Std2027, "Standards 2027", "2027-01-01"), (Std2026, "Standards 2026", "2026-11-01")], rows.Select(r => (Txt(r, "code"), Txt(r, "description"), Txt(r, "effectiveDate"))));
        Assert.Equal([Std2026], Col(await RowsAsync(kernel, "cost-version.list", Request(q: "2026"), bounded: false), "code"));

        var record = await RecordAsync(kernel, "cost-version", Std2027);
        Assert.Equal((Std2027, "2027-01-01"), (Txt(record, "code"), Txt(record, "effectiveDate")));
    }

    [Fact]
    public async Task OW50_cost_versions_with_the_same_effective_date_are_in_code_order()
    {
        var kernel = NewKernel(CostVersion("STD-B", Jan1), CostVersion("STD-A", Jan1));

        Assert.Equal(["STD-A", "STD-B", Std2026], Col(await RowsAsync(kernel, "cost-version.list"), "code"));
    }

    // ---- OW51–OW54, OW57: a version's items ---------------------------------------------------------------------------------

    [Fact]
    public async Task OW51_the_items_of_STD_2026_after_G_STOCK_in_item_order_with_on_hand_and_revaluation()
    {
        // [SCENARIO] OW51 (CONTROLLER on hand 0: its receipt is M2).
        var kernel = NewKernel(GStock());

        var rows = await VersionItemsAsync(kernel, Std2026);

        Assert.Equal([B, Ctrl, Ms, Nut, R, Sw, Steel, T, Tp], Col(rows, "itemNo"));
        (string, string, string, decimal, string?, decimal?, decimal, decimal?, bool?) Shape(JsonObject r) => (
            Txt(r, "itemNo"), Txt(r, "costingMethod"), Txt(r, "source"), Num(r, "total"), Opt(r, "activeVersion"), NumOpt(r, "activeTotal"),
            Num(r, "quantityOnHand"), NumOpt(r, "revaluation"), r["active"] is null ? null : Bool(r, "active"));
        Assert.Equal(
            [
                (B, "standard", "set", 4.000000m, Std2026, 4.000000m, 100m, 0.00m, true),
                (Ctrl, "specific", "set", 200.000000m, null, null, 0m, null, null),
                (Ms, "standard", "roll-up", 820.000000m, Std2026, 820.000000m, 0m, 0.00m, true),
                (Nut, "standard", "set", 0.333333m, Std2026, 0.333333m, 0m, 0.00m, true),
                (R, "fifo", "set", 7.600000m, null, null, 20m, null, null),
                (Sw, "average", "set", 0.100000m, null, null, 1000m, null, null),
                (Steel, "average", "set", 100.000000m, null, null, 100m, null, null),
                (T, "standard", "roll-up", 67.470000m, Std2026, 67.470000m, 0m, 0.00m, true),
                (Tp, "standard", "roll-up", 79.470000m, Std2026, 79.470000m, 0m, 0.00m, true),
            ],
            rows.Select(Shape));
        Assert.Equal("Board", Txt(rows[0], "description"));
    }

    [Fact]
    public async Task OW52_a_version_not_yet_active_shows_the_revaluation_activation_would_post()
    {
        // [SCENARIO] OW52: round(10 × 70.00) − 674.70 = 25.30.
        var kernel = NewKernel([.. GStock(), .. GMo1StandIn(), CostVersion("STD-SET", Jan1), Set("STD-SET", T, 70.000000m)]);
        Assert.Equal((10m, 674.70m), Position(kernel, T, Plant));

        var table = Assert.Single(await VersionItemsAsync(kernel, "STD-SET"));

        Assert.Equal((T, "standard", "set", 70.000000m, Std2026, 67.470000m, 10m, 25.30m, false),
            (Txt(table, "itemNo"), Txt(table, "costingMethod"), Txt(table, "source"), Num(table, "total"), Txt(table, "activeVersion"), Num(table, "activeTotal"), Num(table, "quantityOnHand"), Num(table, "revaluation"), Bool(table, "active")));
    }

    [Fact]
    public async Task OW53_the_version_items_without_a_version_are_refused_on_versionCode()
    {
        // [SCENARIO] OW53
        var kernel = NewKernel();

        var error = await RefusedAsync(kernel, "standard-cost.version-items", Request());

        Assert.Equal(("query.invalid-filter", "versionCode"), (error.Code, error.Field)); // ContractErrorCodes.QueryInvalidFilter (NewDay.Contracts)
    }

    /// <summary>OW54: STD-2027 (effective 1 Jan 2027) with BOARD 4.20 set, SCREW 0.11 and RESIN 7.80 planned; no TABLE or TABLE-P entry.</summary>
    private static Command[] Std2027ByHand() =>
        [CostVersion(Std2027, Jan1, "Standards 2027"), Set(Std2027, B, 4.200000m), Set(Std2027, Sw, 0.110000m), Set(Std2027, R, 7.800000m)];

    [Fact]
    public async Task OW54_rolling_up_TABLE_P_rolls_TABLE_first_at_the_rates_of_1_January_and_both_show_source_roll_up()
    {
        // [SCENARIO] OW54: TABLE 69.583000, TABLE-P 81.583000 (checked against MF28/MF29: material 22.46, MOH 5% 1.123,
        // labour CNC 9.00 + ASSY 0.5 × 32.00, machine 15.00, overhead 6.00; TABLE-P = TABLE + painting 12.00).
        var kernel = NewKernel([.. GStock(), .. Std2027ByHand()]);

        RunSimulated(kernel, RollUp(Std2027, Tp));

        var table = Entry(kernel, T, Std2027);
        Assert.Equal(new CostElements(Material: 22.460000m, MaterialOverhead: 1.123000m, Labour: 25.000000m, Machine: 15.000000m, ManufacturingOverhead: 6.000000m), table.Elements);
        Assert.Equal(69.583000m, table.Elements.Total);
        var painted = Entry(kernel, Tp, Std2027);
        Assert.Equal((69.583000m, 12.000000m, 81.583000m), (painted.Elements.Material, painted.Elements.Subcontracting, painted.Elements.Total));

        var rows = await VersionItemsAsync(kernel, Std2027);
        Assert.Equal([B, R, Sw, T, Tp], Col(rows, "itemNo"));
        Assert.Equal(
            [(T, "roll-up", 69.583000m), (Tp, "roll-up", 81.583000m)],
            rows.Where(r => Txt(r, "itemNo") is T or Tp).Select(r => (Txt(r, "itemNo"), Txt(r, "source"), Num(r, "total"))));
        Assert.Equal(["set", "set", "set"], rows.Where(r => Txt(r, "itemNo") is B or R or Sw).Select(r => Txt(r, "source")));
    }

    [Fact]
    public async Task OW57_every_standard_item_of_STD_2026_is_active_so_activate_all_finds_nothing()
    {
        // [SCENARIO] OW57: the query Activate all reads is empty.
        var kernel = NewKernel(GStock());

        Assert.Empty(await VersionItemsAsync(kernel, Std2026, ("costingMethod", "standard"), ("active", "false")));
        Assert.Equal([B, Ms, Nut, T, Tp], Col(await VersionItemsAsync(kernel, Std2026, ("costingMethod", "standard"), ("active", "true")), "itemNo"));
    }

    // ---- OW55, OW56: Activate all -------------------------------------------------------------------------------------

    private static InMemoryKernel Ow55Kernel()
    {
        // "Periods to February 2027 open": the M2 givens already open the fiscal year 2027 (erratum E17).
        var kernel = NewKernel([.. GStock(), .. Std2027ByHand()]);
        Run(kernel, RollUp(Std2027, Tp));
        return kernel;
    }

    private static CommandPlan ActivatePlan(IEnumerable<string> items, DateOnly date) =>
        CommandPlan.Of([.. items.Select(item => (Command)Activate(item, Std2027, date))]);

    [Fact]
    public async Task OW55_activate_all_reads_the_standard_items_not_active_and_one_plan_of_three_activates_them()
    {
        // [SCENARIO] OW55: BOARD, TABLE, TABLE-P (SCREW and RESIN are not standard and are left out).
        var kernel = Ow55Kernel();

        var pending = await VersionItemsAsync(kernel, Std2027, ("costingMethod", "standard"), ("active", "false"));
        Assert.Equal([B, T, Tp], Col(pending, "itemNo"));
        Assert.Equal([20.00m, 0.00m, 0.00m], pending.Select(r => Num(r, "revaluation")));

        var plan = ActivatePlan(Col(pending, "itemNo"), Jan1);
        var before = Footprint(kernel);
        var simulated = kernel.Simulate(TestContexts.Default, plan);
        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Equal(before, Footprint(kernel));
        var executed = kernel.Execute(TestContexts.Default, plan);
        Assert.True(executed.Committed, Json(executed.Errors));
        Assert.Equal(Describe(simulated), Describe(executed));

        var sv = No(executed, SvSeries);
        Assert.Equal(new Dictionary<string, decimal> { [InventoryAccount] = 20.00m, [Revaluation] = -20.00m }, ByAccount(kernel, sv));

        Assert.Empty(await VersionItemsAsync(kernel, Std2027, ("costingMethod", "standard"), ("active", "false")));
        Assert.All((await VersionItemsAsync(kernel, Std2027)).Where(r => Txt(r, "itemNo") is B or T or Tp), r => Assert.True(Bool(r, "active")));
        Assert.Equal([B, T, Tp], Col(await RowsAsync(kernel, "standard-cost.list", Request(Filters(("activeVersion", Std2027)))), "itemNo"));
    }

    [Fact]
    public void OW55_the_three_activations_simulate_as_they_execute_and_post_only_BOARDs_revaluation()
    {
        // OW55's plan on the existing commands (no new read): simulate = execute (design rule 3), SV 1500 +20.00 / 4060 −20.00.
        var kernel = Ow55Kernel();
        var plan = ActivatePlan([B, T, Tp], Jan1);

        var simulated = kernel.Simulate(TestContexts.Default, plan);
        var executed = kernel.Execute(TestContexts.Default, plan);

        Assert.True(executed.Committed, Json(executed.Errors));
        Assert.Equal(Describe(simulated), Describe(executed));
        Assert.Equal([B, T, Tp], Emitted<StandardCostActivated>(executed).Select(e => e.ItemNo));
        Assert.Equal(new Dictionary<string, decimal> { [InventoryAccount] = 20.00m, [Revaluation] = -20.00m }, ByAccount(kernel, No(executed, SvSeries)));
        Assert.Equal((Std2027, (DateOnly?)Jan1), (Standard(kernel, T)!.ActiveVersion, Standard(kernel, T)!.ActiveFrom));
    }

    [Fact]
    public void OW56_activate_all_before_the_effective_date_is_refused_at_its_first_step_and_writes_nothing()
    {
        // [SCENARIO] OW56: posting date 31 Dec 2026 → standard-cost.before-effective at BOARD's step.
        var kernel = Ow55Kernel();
        var before = Footprint(kernel);

        var simulated = kernel.Simulate(TestContexts.Default, ActivatePlan([B, T, Tp], Dec(31)));

        Assert.False(simulated.Succeeded);
        var error = Assert.Single(simulated.Errors, e => e.Code == StandardCostErrors.BeforeEffective);
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
        Assert.Equal(before, Footprint(kernel));
        Assert.Equal(Std2026, Standard(kernel, B)!.ActiveVersion);
    }

    // ---- OW60: standard costs ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task OW60_the_standard_cost_list_has_every_item_with_an_entry_in_item_order_and_filters_by_active_version()
    {
        // [SCENARIO] OW60
        var kernel = NewKernel();

        var rows = await RowsAsync(kernel, "standard-cost.list");
        Assert.Equal([B, Ctrl, Ms, Nut, R, Sw, Steel, T, Tp], Col(rows, "itemNo"));
        Assert.DoesNotContain(W, Col(rows, "itemNo"));
        var table = rows.Single(r => Txt(r, "itemNo") == T);
        Assert.Equal(("Table", "standard", Std2026, "2026-11-01", 67.470000m), (Txt(table, "description"), Txt(table, "costingMethod"), Txt(table, "activeVersion"), Txt(table, "activeFrom"), Num(table, "activeTotal")));
        var screw = rows.Single(r => Txt(r, "itemNo") == Sw);
        Assert.Equal(((string?)null, (string?)null, (decimal?)null), (Opt(screw, "activeVersion"), Opt(screw, "activeFrom"), NumOpt(screw, "activeTotal")));

        Assert.Equal([B, Ms, Nut, T, Tp], Col(await RowsAsync(kernel, "standard-cost.list", Request(Filters(("activeVersion", Std2026)))), "itemNo"));
        Assert.Equal([B, Ms, Nut, T, Tp], Col(await RowsAsync(kernel, "standard-cost.list", Request(Filters(("costingMethod", "standard"))), bounded: false), "itemNo"));
        Assert.Equal([T, Tp], Col(await RowsAsync(kernel, "standard-cost.list", Request(q: "table"), bounded: false), "itemNo"));

        var record = await RecordAsync(kernel, "standard-cost", T);
        Assert.Equal((T, Std2026), (Txt(record, "itemNo"), Txt(record, "activeVersion")));
        var entry = Assert.Single(record.Arr("entries"))!.AsObject();
        Assert.Equal(Std2026, Txt(entry, "version"));
    }

    // ---- OW70–OW75: BOMs ----------------------------------------------------------------------------------------------------

    private static Command TableV2() => Bom(T, "V2", Nov(1), Line(B, 4m), Line(Sw, 12m), Line(R, 0.5m));

    [Fact]
    public async Task OW70_the_bom_list_shows_the_current_version_the_count_and_the_draft_flag()
    {
        // [SCENARIO] OW70
        var kernel = NewKernel(TableV2());

        var rows = await RowsAsync(kernel, "bom.list");
        Assert.Equal(
            [(K, "V1", "2026-10-01", 1m, false), (M, "V1", "2026-10-01", 1m, false), (Ms, "V1", "2026-10-01", 1m, false), (T, "V1", "2026-10-01", 2m, true), (Tp, "V1", "2026-10-01", 1m, false)],
            rows.Select(r => (Txt(r, "itemNo"), Txt(r, "currentVersion"), Txt(r, "currentValidFrom"), Num(r, "versions"), Bool(r, "hasDraft"))));
        Assert.Equal("Table", Txt(rows.Single(r => Txt(r, "itemNo") == T), "description"));
        Assert.Equal([T], Col(await RowsAsync(kernel, "bom.list", Request(Filters(("hasDraft", "true"))), bounded: false), "itemNo"));
        Assert.Equal([T, Tp], Col(await RowsAsync(kernel, "bom.list", Request(q: "table"), bounded: false), "itemNo"));
        Assert.Equal([Tp, T, Ms, M, K], Col(await RowsAsync(kernel, "bom.list", Request(sort: "-itemNo")), "itemNo"));
    }

    [Fact]
    public async Task OW71_the_bom_record_shows_its_versions_and_the_flags_its_actions_need_and_where_it_is_used()
    {
        // [SCENARIO] OW71
        var kernel = NewKernel(TableV2());

        var bom = await RecordAsync(kernel, "bom", T);
        var versions = bom.Arr("versions").Select(v => v!.AsObject()).ToList();
        Assert.Equal([("V1", "certified"), ("V2", "draft")], versions.Select(v => (Txt(v, "versionCode"), Txt(v, "status"))));
        Assert.Equal([(B, 4m), (Sw, 16m), (R, 0.5m)], versions[0].Arr("lines").Select(l => (Txt(l!.AsObject(), "componentItemNo"), Num(l!.AsObject(), "quantityPer"))));
        Assert.Equal(("true", "true"), (Txt(bom, "hasDraft"), Txt(bom, "hasCertified")));

        var usedIn = await RowsAsync(kernel, "bom.where-used", Request(Filters(("componentItemNo", T))));
        Assert.Equal([(T, Tp, "V1", 1m)], usedIn.Select(r => (Txt(r, "componentItemNo"), Txt(r, "itemNo"), Txt(r, "versionCode"), Num(r, "quantityPer"))));
    }

    [Fact]
    public async Task OW72_certify_offers_the_draft_versions_and_once_certified_is_no_longer_offered()
    {
        // [SCENARIO] OW72: bom-version?itemNo=TABLE&status=draft offers V2 only.
        var kernel = NewKernel(TableV2());

        var drafts = await LookupAsync(kernel, "bom-version", string.Empty, Filters(("itemNo", T), ("status", "draft")));
        Assert.Equal(["V2"], drafts.Select(o => o.Id));
        Assert.Equal("V2", drafts[0].Label);

        RunSimulated(kernel, Certify(T, "V2"));

        Assert.Equal("false", Txt(await RecordAsync(kernel, "bom", T), "hasDraft"));
        Assert.Empty(await LookupAsync(kernel, "bom-version", string.Empty, Filters(("itemNo", T), ("status", "draft"))));
        Assert.False(Bool((await RowsAsync(kernel, "bom.list")).Single(r => Txt(r, "itemNo") == T), "hasDraft"));
    }

    [Fact]
    public async Task OW73_closing_V1_makes_V2_the_current_version()
    {
        // [SCENARIO] OW73
        var kernel = NewKernel(TableV2(), Certify(T, "V2"));

        Assert.Equal(["V1", "V2"], (await LookupAsync(kernel, "bom-version", string.Empty, Filters(("itemNo", T)))).Select(o => o.Id));

        RunSimulated(kernel, new CloseBomVersion(Id(), T, "V1"));

        var table = (await RowsAsync(kernel, "bom.list")).Single(r => Txt(r, "itemNo") == T);
        Assert.Equal(("V2", "2026-11-01"), (Txt(table, "currentVersion"), Txt(table, "currentValidFrom")));
    }

    [Fact]
    public async Task OW74_a_bom_whose_versions_are_all_closed_offers_neither_certify_nor_close()
    {
        // [SCENARIO] OW74
        var kernel = NewKernel(new CloseBomVersion(Id(), K, "V1"));

        var kit = await RecordAsync(kernel, "bom", K);
        Assert.Equal(("false", "false"), (Txt(kit, "hasDraft"), Txt(kit, "hasCertified")));
        var row = (await RowsAsync(kernel, "bom.list")).Single(r => Txt(r, "itemNo") == K);
        Assert.Null(Opt(row, "currentVersion"));
        Assert.Null(Opt(row, "currentValidFrom"));
    }

    [Fact]
    public async Task OW73_a_future_certified_version_is_not_yet_current()
    {
        // "Current" is the certified, not closed version with the greatest validFrom on or before today.
        var kernel = NewKernel(Bom(T, "V3", Dec(1), Line(B, 4m)), Certify(T, "V3"));

        Assert.Equal("V1", Txt((await RowsAsync(kernel, "bom.list")).Single(r => Txt(r, "itemNo") == T), "currentVersion"));
    }

    [Fact]
    public async Task OW75_the_version_lookup_needs_the_item_and_then_offers_every_version_with_its_date()
    {
        // [SCENARIO] OW75
        var kernel = NewKernel(TableV2());

        Assert.Empty(await LookupAsync(kernel, "bom-version", "v"));
        var versions = await LookupAsync(kernel, "bom-version", string.Empty, Filters(("itemNo", T)));
        Assert.Equal([("V1", "V1"), ("V2", "V2")], versions.Select(o => (o.Id, o.Label)));
        Assert.Contains("2026", versions[1].Detail ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal(["V1"], (await LookupAsync(kernel, "bom-version", string.Empty, Filters(("itemNo", K)))).Select(o => o.Id));
        Assert.Equal(["V1"], (await LookupAsync(kernel, "bom-version", string.Empty, Filters(("itemNo", T), ("status", "certified")))).Select(o => o.Id));
    }

    // ---- OW76: routings --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OW76_routings_as_boms_with_their_lookup_certify_and_close()
    {
        // [SCENARIO] OW76
        var kernel = NewKernel(Routing(T, "V2", Nov(1), 10m, new RoutingOperation(10, Cnc, "Machining", RunHours: 0.3m)));

        var rows = await RowsAsync(kernel, "routing.list");
        Assert.Equal([(M, "V1", 1m, false), (Ms, "V1", 1m, false), (T, "V1", 2m, true), (Tp, "V1", 1m, false)], rows.Select(r => (Txt(r, "itemNo"), Txt(r, "currentVersion"), Num(r, "versions"), Bool(r, "hasDraft"))));
        Assert.Equal([T], Col(await RowsAsync(kernel, "routing.list", Request(Filters(("hasDraft", "true"))), bounded: false), "itemNo"));
        Assert.Equal(("true", "true"), (Txt(await RecordAsync(kernel, "routing", T), "hasDraft"), Txt(await RecordAsync(kernel, "routing", T), "hasCertified")));

        Assert.Empty(await LookupAsync(kernel, "routing-version", "v"));
        Assert.Equal(["V2"], (await LookupAsync(kernel, "routing-version", string.Empty, Filters(("itemNo", T), ("status", "draft")))).Select(o => o.Id));

        RunSimulated(kernel, CertifyRouting(T, "V2"));
        RunSimulated(kernel, new CloseRoutingVersion(Id(), T, "V1"));

        Assert.Equal(("false", "true"), (Txt(await RecordAsync(kernel, "routing", T), "hasDraft"), Txt(await RecordAsync(kernel, "routing", T), "hasCertified")));
        Assert.Equal("V2", Txt((await RowsAsync(kernel, "routing.list")).Single(r => Txt(r, "itemNo") == T), "currentVersion"));
    }

    // ---- OW77: where-used ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task OW77_where_used_lists_the_boms_of_a_component_in_item_order()
    {
        // [SCENARIO] OW77
        var kernel = NewKernel(TableV2());

        var rows = await RowsAsync(kernel, "bom.where-used", Request(Filters(("componentItemNo", R))));

        // TABLE's V2 is a draft: where-used lists the versions in force (V1), as OW77's "KIT V1 0.5, TABLE V1 0.5".
        Assert.Equal([(K, "V1", 0.5m), (T, "V1", 0.5m)], rows.Select(r => (Txt(r, "itemNo"), Txt(r, "versionCode"), Num(r, "quantityPer"))));
        Assert.All(rows, r => Assert.Equal(R, Txt(r, "componentItemNo")));
    }

    // ---- OW78, OW79: work centers --------------------------------------------------------------------------------------

    [Fact]
    public async Task OW78_work_centers_in_code_order_with_the_rates_valid_today_and_the_subcontractor()
    {
        // [SCENARIO] OW78
        var kernel = NewKernel();

        var rows = await RowsAsync(kernel, "work-center.list");
        Assert.Equal([Assy, Cnc, Fit, Plane, Sort, SubPaint], Col(rows, "code"));
        var assy = rows.Single(r => Txt(r, "code") == Assy);
        Assert.Equal(("Assembly", "internal", 32.000000m, 0.000000m), (Txt(assy, "name"), Txt(assy, "kind"), Num(assy, "labourRate"), Num(assy, "machineRate")));
        var cnc = rows.Single(r => Txt(r, "code") == Cnc);
        Assert.Equal((30.000000m, 50.000000m), (Num(cnc, "labourRate"), Num(cnc, "machineRate")));
        var sub = rows.Single(r => Txt(r, "code") == SubPaint);
        Assert.Equal(("subcontract", "Värvimine OÜ", (decimal?)null, (decimal?)null, false), (Txt(sub, "kind"), Txt(sub, "vendorName"), NumOpt(sub, "labourRate"), NumOpt(sub, "machineRate"), Bool(sub, "blocked")));
        Assert.Null(Opt(assy, "vendorName"));

        Assert.Equal([SubPaint], Col(await RowsAsync(kernel, "work-center.list", Request(Filters(("kind", "subcontract"))), bounded: false), "code"));
        Assert.Equal([Assy], Col(await RowsAsync(kernel, "work-center.list", Request(q: "assembly"), bounded: false), "code"));

        var record = await RecordAsync(kernel, "work-center", Assy);
        Assert.Equal([("2026-10-01", 30.00m), ("2026-11-04", 32.00m)], record.Arr("rates").Select(r => (Txt(r!.AsObject(), "validFrom"), Num(r!.AsObject(), "labourRate"))));
    }

    [Fact]
    public async Task OW78_before_its_first_version_a_work_center_shows_its_earliest_rates()
    {
        var kernel = NewKernel(new CreateWorkCenter(Id(), "LATER", "Later", Rates: [Rate(Dec(1), 40.00m, 5.00m)]));

        var later = (await RowsAsync(kernel, "work-center.list")).Single(r => Txt(r, "code") == "LATER");
        Assert.Equal((40.000000m, 5.000000m), (Num(later, "labourRate"), Num(later, "machineRate")));
    }

    private static WorkCenterRate[] RatesOf(JsonObject record) =>
        [.. record.Arr("rates").Select(r => r!.AsObject()).Select(r => new WorkCenterRate(DateOnly.Parse(Txt(r, "validFrom"), CultureInfo.InvariantCulture), Num(r, "labourRate"), Num(r, "machineRate")))];

    [Fact]
    public async Task OW79_edit_copies_the_stored_rates_by_name_a_later_version_saves_and_a_past_one_is_refused_at_its_index()
    {
        // [SCENARIO] OW79: the record's rates prefill work-center.update; 1 Dec saved; 1 Nov refused rates[2].validFrom.
        var kernel = NewKernel();
        var stored = RatesOf(await RecordAsync(kernel, "work-center", Assy));
        Assert.Equal([Rate(Oct(1), 30.00m), Rate(Nov(4), 32.00m)], stored);

        var refused = Refuse(kernel, new UpdateWorkCenter(Id(), Assy, Rates: [.. stored, Rate(Nov(1), 31.00m)]));
        Assert.Equal("rates[2].validFrom", Error(refused, ManufacturingErrors.WorkCenterRateVersionPast).Field);

        RunSimulated(kernel, new UpdateWorkCenter(Id(), Assy, Rates: [.. stored, Rate(Dec(1), 33.00m)]));
        var saved = RatesOf(await RecordAsync(kernel, "work-center", Assy));
        Assert.Equal(stored.Append(Rate(Dec(1), 33.00m)), saved);
        Assert.Equal(32.000000m, Num((await RowsAsync(kernel, "work-center.list")).Single(r => Txt(r, "code") == Assy), "labourRate"));
    }

    // ---- OW80: overhead rules ------------------------------------------------------------------------------------------

    [Fact]
    public async Task OW80_overhead_rules_in_code_order_with_todays_version_and_a_new_version()
    {
        // [SCENARIO] OW80
        var kernel = NewKernel();

        var rows = await RowsAsync(kernel, "overhead-rule.list", bounded: false);
        Assert.Equal([MohT, OhCnc], Col(rows, "code"));
        var moh = rows[0];
        Assert.Equal(("material-percent", 5.000000m, T, OverheadAbsorption, "2026-10-01"), (Txt(moh, "basis"), Num(moh, "rate"), Txt(moh, "scopeItemNo"), Txt(moh, "absorptionAccount"), Txt(moh, "validFrom")));
        Assert.Null(Opt(moh, "workCenterCode"));
        var oh = rows[1];
        Assert.Equal(("work-center-hour", 20.000000m, Cnc, OverheadAbsorption), (Txt(oh, "basis"), Num(oh, "rate"), Txt(oh, "workCenterCode"), Txt(oh, "absorptionAccount")));
        Assert.Equal([MohT], Col(await RowsAsync(kernel, "overhead-rule.list", Request(Filters(("basis", "material-percent"))), bounded: false), "code"));
        Assert.Equal([OhCnc], Col(await RowsAsync(kernel, "overhead-rule.list", Request(q: "oh-"), bounded: false), "code"));

        // New version from today (overhead-rule.set prefilled with OH-CNC and today).
        RunSimulated(kernel, new SetOverheadRule(Id(), OhCnc, Today, OverheadBasis.WorkCenterHour, 22.00m, OverheadAbsorption, WorkCenterCode: Cnc));

        var record = await RecordAsync(kernel, "overhead-rule", OhCnc);
        Assert.Equal([("2026-10-01", 20.00m), (Iso(Today), 22.00m)], record.Arr("versions").Select(v => (Txt(v!.AsObject(), "validFrom"), Num(v!.AsObject(), "rate"))));
        var today = (await RowsAsync(kernel, "overhead-rule.list", bounded: false)).Single(r => Txt(r, "code") == OhCnc);
        Assert.Equal((22.000000m, Iso(Today)), (Num(today, "rate"), Txt(today, "validFrom")));
    }

    // ---- OW90: tenancy -------------------------------------------------------------------------------------------------

    private static readonly CompanyId Teine = new(new Guid("00000000-0000-4000-8000-00000000504b"));

    private static CommandContext InTeine => TestContexts.Default with { Company = Teine };

    private static InMemoryKernel TwoCompanies()
    {
        var kernel = NewKernel(TableV2());
        Command[] teine =
        [
            new CreateCompany(Id(), Teine.Value, "Teine OÜ", "87654321", "EUR", "EE", new DateOnly(2026, 1, 1)),
            .. Books().Skip(1),
            Item("WIDGET-2", "Widget two", "PCS", Products, CostingMethod.Standard),
            .. Setups(),
            new CreateWorkCenter(Id(), "TEINE-WC", "Teise töökeskus", Rates: [Rate(Oct(1), 11.00m)]),
            new SetOverheadRule(Id(), "OH-TEINE", Oct(1), OverheadBasis.WorkCenterHour, 1.00m, OverheadAbsorption, WorkCenterCode: "TEINE-WC"),
            Bom("WIDGET-2", "V1", Oct(1), Line(R, 1m)),
            Certify("WIDGET-2", "V1"),
            Routing("WIDGET-2", "V1", Oct(1), 1m, new RoutingOperation(10, "TEINE-WC", "Work", RunHours: 1m)),
            CostVersion("STD-TEINE", Nov(1)),
            Set("STD-TEINE", "WIDGET-2", 9.00m),
            Activate("WIDGET-2", "STD-TEINE", Nov(1)),
        ];
        foreach (var command in teine)
        {
            Run(kernel, command, InTeine);
        }

        return kernel;
    }

    [Theory]
    [InlineData("cost-version.list", null)]
    [InlineData("standard-cost.list", null)]
    [InlineData("standard-cost.version-items", "versionCode=STD-TEINE")]
    [InlineData("bom.list", null)]
    [InlineData("routing.list", null)]
    [InlineData("bom.where-used", "componentItemNo=RESIN")]
    [InlineData("work-center.list", null)]
    [InlineData("overhead-rule.list", null)]
    public async Task OW90_a_manufacturing_list_never_shows_a_row_of_another_company(string query, string? filter)
    {
        // [SCENARIO] OW90
        var kernel = TwoCompanies();
        var filters = filter is null ? null : Filters((filter.Split('=')[0], filter.Split('=')[1]));

        var demo = await RowsAsync(kernel, query, Request(filters), bounded: false);
        Assert.DoesNotContain(demo, r => r.ToJsonString().Contains("WIDGET-2", StringComparison.Ordinal) || r.ToJsonString().Contains("TEINE", StringComparison.Ordinal));
        if (query != "bom.where-used")
        {
            // bom.where-used has no search (operations-web.md, the lists table).
            Assert.DoesNotContain(await RowsAsync(kernel, query, Request(filters, q: "teine"), bounded: false), _ => true);
        }
    }

    [Fact]
    public async Task OW90_the_version_lookups_and_records_stay_in_their_company()
    {
        var kernel = TwoCompanies();

        Assert.Empty(await LookupAsync(kernel, "bom-version", string.Empty, Filters(("itemNo", "WIDGET-2"))));
        Assert.Empty(await LookupAsync(kernel, "routing-version", string.Empty, Filters(("itemNo", "WIDGET-2"))));
        Assert.Equal(["V1"], (await LookupAsync(kernel, "bom-version", string.Empty, Filters(("itemNo", "WIDGET-2")), Teine)).Select(o => o.Id));
        Assert.Null(await RecordOrNullAsync(kernel, "work-center", "TEINE-WC"));
        Assert.NotNull(await RecordOrNullAsync(kernel, "work-center", "TEINE-WC", Teine));
        Assert.Equal(["WIDGET-2"], Col(await RowsAsync(kernel, "bom.list", company: Teine), "itemNo"));
    }

    // ---- OW91: paging -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OW91_every_new_manufacturing_list_pages_every_row_once_in_order_and_the_last_page_has_no_cursor()
    {
        // [SCENARIO] OW91 at a test size: 30 work centers, overhead rules and cost versions; limit 7.
        var more = new List<Command>();
        for (var i = 1; i <= 30; i++)
        {
            var code = $"WC{i:D2}";
            more.Add(new CreateWorkCenter(Id(), code, $"Center {i}", Rates: [Rate(Oct(1), i)]));
            more.Add(new SetOverheadRule(Id(), $"OH{i:D2}", Oct(1), OverheadBasis.WorkCenterHour, i, OverheadAbsorption, WorkCenterCode: code));
            more.Add(CostVersion($"V{i:D2}", Jan1.AddDays(i % 3)));
        }

        var kernel = NewKernel([.. more]);

        var centers = Col(await RowsAsync(kernel, "work-center.list", Request(limit: 7)), "code");
        Assert.Equal(centers.Order(StringComparer.Ordinal), centers);
        Assert.Equal(36, centers.Distinct().Count());
        Assert.Equal(centers.Length, centers.Distinct().Count());

        var rules = Col(await RowsAsync(kernel, "overhead-rule.list", Request(limit: 7), bounded: false), "code");
        Assert.Equal(32, rules.Length);
        Assert.Equal(rules.Order(StringComparer.Ordinal), rules);

        var versions = await RowsAsync(kernel, "cost-version.list", Request(limit: 7));
        Assert.Equal(31, versions.Count);
        Assert.Equal(
            versions.OrderByDescending(v => Txt(v, "effectiveDate"), StringComparer.Ordinal).ThenBy(v => Txt(v, "code"), StringComparer.Ordinal).Select(v => Txt(v, "code")),
            Col(versions, "code"));

        var boms = Col(await RowsAsync(kernel, "bom.list", Request(limit: 2)), "itemNo");
        Assert.Equal([K, M, Ms, T, Tp], boms);
        var items = Col(await RowsAsync(kernel, "standard-cost.version-items", Request(Filters(("versionCode", Std2026)), limit: 2), bounded: false), "itemNo");
        Assert.Equal([B, Ctrl, Ms, Nut, R, Sw, Steel, T, Tp], items);
    }

    // ---- OW92, OW93: replay and simulate --------------------------------------------------------------------------------

    private static readonly (string Query, IReadOnlyDictionary<string, string>? Filters)[] ManufacturingLists =
    [
        ("cost-version.list", null), ("standard-cost.list", null), ("standard-cost.version-items", Filters(("versionCode", Std2026))),
        ("bom.list", null), ("routing.list", null),
        ("bom.where-used", Filters(("componentItemNo", B))), ("work-center.list", null), ("overhead-rule.list", null),
    ];

    private static readonly Gen<Command> StepGen = Gen.OneOf(
        Gen.Select(Gen.Int[2, 4], Gen.Int[1, 28], (n, day) => (Command)Bom(T, "V" + n.ToString(CultureInfo.InvariantCulture), Nov(day), Line(B, n))),
        Gen.Int[1, 4].Select(n => (Command)Certify(T, "V" + n.ToString(CultureInfo.InvariantCulture))),
        Gen.Int[1, 4].Select(n => (Command)new CloseBomVersion(Id(), T, "V" + n.ToString(CultureInfo.InvariantCulture))),
        Gen.Select(Gen.Int[2, 3], Gen.Int[1, 28], (n, day) => (Command)Routing(Tp, "V" + n.ToString(CultureInfo.InvariantCulture), Nov(day), 1m, new RoutingOperation(10, SubPaint, "Painting", SubcontractPrice: n))),
        Gen.Int[1, 3].Select(n => (Command)CertifyRouting(Tp, "V" + n.ToString(CultureInfo.InvariantCulture))),
        Gen.Int[1, 3].Select(n => (Command)new CloseRoutingVersion(Id(), Tp, "V" + n.ToString(CultureInfo.InvariantCulture))),
        Gen.Int[1, 5].Select(n => (Command)new CreateWorkCenter(Id(), "WC" + n.ToString(CultureInfo.InvariantCulture), "Center", Rates: [Rate(Oct(1), n)])),
        Gen.Int[1, 9].Select(n => (Command)new UpdateWorkCenter(Id(), Fit, Blocked: n % 2 == 0)),
        Gen.Int[1, 3].Select(n => (Command)new SetOverheadRule(Id(), "OH-" + n.ToString(CultureInfo.InvariantCulture), Nov(n), OverheadBasis.MaterialPercent, n, OverheadAbsorption)),
        Gen.Const((Command)CostVersion("STD-X", Dec(1))),
        Gen.Int[1, 9].Select(n => (Command)Set("STD-X", n % 2 == 0 ? B : Nut, n)),
        Gen.Const((Command)RollUp("STD-X", T)),
        Gen.Int[0, 1].Select(n => (Command)Activate(n == 0 ? B : Nut, "STD-X", Dec(2))));

    [Fact]
    public void OW92_paging_every_manufacturing_list_returns_every_row_once_and_the_replay_pages_the_same()
    {
        // [SCENARIO] OW92 (property, as L26, L27): random saves, certifications, closes, cost versions and activations.
        Gen.Select(StepGen.Array[1, 15], Gen.Int[1, 5], (steps, limit) => (steps, limit)).Sample(sample =>
        {
            var kernel = NewKernel(GStock());
            foreach (var step in sample.steps)
            {
                _ = kernel.Execute(TestContexts.Default, CommandPlan.Of(step));
            }

            var text = ListsTextAsync(kernel, sample.limit, ManufacturingLists).GetAwaiter().GetResult();
            Assert.Equal(text, ListsTextAsync(kernel.Replay(), sample.limit, ManufacturingLists).GetAwaiter().GetResult());
            var boms = RowsAsync(kernel, "bom.list", Request(limit: sample.limit)).GetAwaiter().GetResult();
            Assert.Equal([K, M, Ms, T, Tp], Col(boms, "itemNo"));
        }, iter: 30);
    }

    [Fact]
    public async Task OW93_simulating_the_spec_actions_and_an_activate_all_plan_writes_no_list_entry()
    {
        // [SCENARIO] OW93 (L2)
        var kernel = Ow55Kernel();
        Run(kernel, TableV2());
        var before = await ListsTextAsync(kernel, 50, ManufacturingLists);
        var records = string.Join('\n', (await RecordAsync(kernel, "bom", T)).ToJsonString(), (await RecordAsync(kernel, "work-center", Assy)).ToJsonString(), (await RecordAsync(kernel, "standard-cost", T)).ToJsonString());

        _ = kernel.Simulate(TestContexts.Default, ActivatePlan([B, T, Tp], Jan1));
        _ = kernel.Simulate(TestContexts.Default, CommandPlan.Of(Certify(T, "V2")));
        _ = kernel.Simulate(TestContexts.Default, CommandPlan.Of(new CloseBomVersion(Id(), T, "V1")));
        _ = kernel.Simulate(TestContexts.Default, CommandPlan.Of(new UpdateWorkCenter(Id(), Assy, Rates: [Rate(Oct(1), 30.00m), Rate(Nov(4), 32.00m), Rate(Dec(1), 33.00m)])));
        _ = kernel.Simulate(TestContexts.Default, CommandPlan.Of(new SetOverheadRule(Id(), OhCnc, Today, OverheadBasis.WorkCenterHour, 22.00m, OverheadAbsorption, WorkCenterCode: Cnc)));
        _ = kernel.Simulate(TestContexts.Default, CommandPlan.Of(Set(Std2027, Nut, 0.5m)));
        _ = kernel.Simulate(TestContexts.Default, CommandPlan.Of(new CreateWorkCenter(Id(), "SIM", "Simulated")));

        Assert.Equal(before, await ListsTextAsync(kernel, 50, ManufacturingLists));
        Assert.Equal(records, string.Join('\n', (await RecordAsync(kernel, "bom", T)).ToJsonString(), (await RecordAsync(kernel, "work-center", Assy)).ToJsonString(), (await RecordAsync(kernel, "standard-cost", T)).ToJsonString()));
    }
}
