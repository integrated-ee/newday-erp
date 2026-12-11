using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Ledger;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ProductionWeb.ProductionWebKit;

namespace NewDay.Modules.Manufacturing.Tests.ProductionWeb;

/// <summary>
/// docs/specs/production-web.md (#517) section 6: <c>production.absorption</c> as one row per month over a period range
/// with the <c>settlement</c> state (PW60–PW62, PW64), and the <c>overhead-rule</c> record's hidden <c>fixed</c> flag, its
/// <i>Absorption by month</i> related list and its <i>Settle fixed overhead</i> action (PW63, PW65), with
/// <c>production.fixed-overhead-actual</c>'s <c>period</c> taking a date. The rows are read by wire name.
/// </summary>
public sealed class AbsorptionTests
{
    private const string Absorption = "production.absorption";
    private const string Rule = "overhead-rule";

    // The MF242–MF248 givens (FixedOverheadAbnormalLossTests), repeated here because they are private there.
    private static SetOverheadRule FixedOhCnc() =>
        new SetOverheadRule(Id(), OhCnc, Oct(1), OverheadBasis.WorkCenterHour, 20.00m, OverheadAbsorption, WorkCenterCode: Cnc).AsFixed(100m, [Depreciation], null);

    private static PostJournal Expense(DateOnly date, decimal amount) =>
        new(Id(), date, "Depreciation", [new JournalLineInput(Depreciation, amount), new JournalLineInput(RetainedEarnings, -amount)]);

    private static SettleFixedOverhead Settle(DateOnly period, decimal actual) => new(Id(), OhCnc, period, actual);

    private static Command[] KWithCnc() =>
    [
        Routing(K, V1Code, Oct(1), 1m, new RoutingOperation(10, Cnc, "Machining", RunHours: 6m)), CertifyRouting(K, V1Code),
    ];

    private static string KOrder(ManufacturingHarness h, decimal quantity, DateOnly date, decimal hours)
    {
        var order = OrderNo(h.Run(CreateOrder(K, quantity, date)));
        h.Run(Release(order, date));
        h.Run(Time(order, date, Op(10, hours)));
        return order;
    }

    /// <summary>MF243's given on top of G-MO1: November's CNC and ASSY hours, then December's MO-90 60 h and MO-91 65 h.</summary>
    private static (ManufacturingHarness H, string Mo90, string Mo91) GMo1AndDecember()
    {
        var h = NewHarness([FixedOhCnc(), .. KWithCnc()]);
        GMo1(h);
        var mo90 = KOrder(h, 10m, Dec(5), 60m);
        var mo91 = KOrder(h, 12m, Dec(6), 65m);
        h.Run(Output(mo90, Dec(20), 10m));
        return (h, mo90, mo91);
    }

    private static (string Period, string? WorkCenter, string? Rule) Key(JsonObject r) => (Txt(r, "period"), Opt(r, "workCenterCode"), Opt(r, "ruleCode"));

    private static Task<List<JsonObject>> ReadAsync(InMemoryKernel kernel, DateOnly today, QueryRequest? request = null) =>
        RowsAsync(kernel, Absorption, today, request, bounded: false);

    [Fact]
    public async Task PW60_a_November_range_gives_one_row_per_work_center_for_the_month_by_code()
    {
        // [SCENARIO] PW60: 1.11.2026 ASSY 5.5 h, labour 176.00, machine 0.00, overhead 0.00; 1.11.2026 CNC 3.5 h, 105.00,
        // 175.00, 70.00 (MF183; work centers by code). No row opens a record (ruleCode null on both).
        var h = NewHarness();
        GMo1(h);

        var rows = await ReadAsync(h.Kernel, Dec(1), Request(ranges: ("period", Nov(1), Nov(30))));

        Assert.Equal(
            [
                ("2026-11-01", Assy, (string?)null, 5.5m, 176.00m, 0.00m, 0.00m),
                ("2026-11-01", Cnc, (string?)null, 3.5m, 105.00m, 175.00m, 70.00m),
            ],
            rows.Select(r => (Txt(r, "period"), Txt(r, "workCenterCode"), Opt(r, "ruleCode"), Num(r, "hours"), Num(r, "labour"), Num(r, "machine"), Num(r, "overhead"))));
        Assert.All(rows, r => Assert.Null(Opt(r, "settlement")));

        var query = QueryOf(h.Kernel.Catalog, Absorption);
        Assert.Equal((Rule, "ruleCode"), (query.Entity, query.OpenField));
    }

    [Fact]
    public async Task PW61_without_a_range_the_last_twelve_months_and_the_fixed_rule_row_settles()
    {
        // [SCENARIO] PW61: MF242 (OH-CNC fixed, normal 100 h, F_actual November 2,000.00, not settled), today 3 Dec.
        // November: ASSY, CNC, then OH-CNC (CNC) 3.5 h, normal 100, actual 2,000.00, volume variance 1,930.00, not-settled.
        // After the settlement (MF242: nothing posts), settled.
        var h = NewHarness(FixedOhCnc());
        GMo1(h);
        h.Run(Expense(Nov(15), 2000.00m));

        var rows = await ReadAsync(h.Kernel, Dec(3));

        Assert.Equal(
            [("2026-11-01", Assy, null), ("2026-11-01", Cnc, null), ("2026-11-01", Cnc, OhCnc)],
            rows.Select(Key));
        var fixedRow = rows[2];
        Assert.Equal(
            (3.5m, (decimal?)100m, (decimal?)2000.00m, (decimal?)1930.00m, "not-settled"),
            (Num(fixedRow, "hours"), NumOpt(fixedRow, "normalCapacityHours"), NumOpt(fixedRow, "actualFixedOverhead"), NumOpt(fixedRow, "volumeVariance"), Opt(fixedRow, "settlement")));

        var settled = h.Run(Settle(Nov(1), 2000.00m));
        Assert.Empty(settled.JournalEntries);

        var after = Assert.Single(await ReadAsync(h.Kernel, Dec(3)), r => Opt(r, "ruleCode") == OhCnc);
        Assert.Equal(("2026-11-01", "settled"), (Txt(after, "period"), Opt(after, "settlement")));
    }

    [Fact]
    public async Task PW61_the_default_range_is_the_month_of_today_and_the_eleven_before_it()
    {
        // [SCENARIO] PW61 "Without a range: December 2026 back to January 2026 (12 months)": November 2026 is inside the
        // window up to today 31 Oct 2027 (November 2026 … October 2027) and outside it from 1 Nov 2027 on.
        var h = NewHarness();
        GMo1(h);

        Assert.Equal(2, (await ReadAsync(h.Kernel, new DateOnly(2027, 10, 31))).Count);
        Assert.Empty(await ReadAsync(h.Kernel, new DateOnly(2027, 11, 1)));
        Assert.Empty(await ReadAsync(h.Kernel, new DateOnly(2026, 10, 31)));
    }

    [Fact]
    public async Task PW61_period_descending_then_work_centers_by_code_then_fixed_rules_by_code()
    {
        // [SCENARIO] PW61/PW63 order: "period desc; in a month the work center rows by code, then the fixed rule rows by code".
        var (h, _, _) = GMo1AndDecember();
        h.Run(Expense(Dec(15), 2000.00m));

        var rows = await ReadAsync(h.Kernel, new DateOnly(2027, 1, 2));

        Assert.Equal(
            [
                ("2026-12-01", Cnc, null), ("2026-12-01", Cnc, OhCnc),
                ("2026-11-01", Assy, null), ("2026-11-01", Cnc, null), ("2026-11-01", Cnc, OhCnc),
            ],
            rows.Select(Key));
        Assert.Equal(125m, Num(rows[0], "hours"));
    }

    [Fact]
    public async Task PW62_from_is_an_unknown_filter_and_a_range_over_120_months_is_invalid_on_periodFrom()
    {
        // [SCENARIO] PW62: ?from=2026-11-01 → query.unknown-filter (from); ?periodFrom=2016-01-01&periodTo=2026-12-31 →
        // query.invalid-filter, field periodFrom (over 120 months), with and without ruleCode. 120 months exactly reads.
        var h = NewHarness();
        GMo1(h);

        var unknown = await RefusedAsync(h.Kernel, Absorption, Request(Filters(("from", "2026-11-01"))), Dec(1));
        Assert.Equal(("query.unknown-filter", "from"), (unknown.Code, unknown.Field));
        var unknownTo = await RefusedAsync(h.Kernel, Absorption, Request(Filters(("to", "2026-11-30"))), Dec(1));
        Assert.Equal(("query.unknown-filter", "to"), (unknownTo.Code, unknownTo.Field));

        var tooLong = await RefusedAsync(h.Kernel, Absorption, Request(ranges: ("period", new DateOnly(2016, 1, 1), Dec(31))), Dec(1));
        Assert.Equal(("query.invalid-filter", "periodFrom"), (tooLong.Code, tooLong.Field));
        var tooLongRule = await RefusedAsync(h.Kernel, Absorption, Request(Filters(("ruleCode", OhCnc)), ranges: ("period", new DateOnly(2016, 1, 1), Dec(31))), Dec(1));
        Assert.Equal(("query.invalid-filter", "periodFrom"), (tooLongRule.Code, tooLongRule.Field));

        Assert.Equal(2, (await ReadAsync(h.Kernel, Dec(1), Request(ranges: ("period", new DateOnly(2017, 1, 1), Dec(31))))).Count);
    }

    [Fact]
    public async Task PW62_the_fixed_overhead_actual_period_takes_a_month_or_any_day_of_it()
    {
        // [SCENARIO] "production.fixed-overhead-actual's period filter takes yyyy-MM as shipped or a date yyyy-MM-dd; any day
        // reads its month" (decision 13; the form's $period is a date).
        var h = NewHarness(FixedOhCnc());
        GMo1(h);
        h.Run(Expense(Nov(15), 2000.00m));
        h.Run(Expense(Dec(2), 999.00m));

        foreach (var period in new[] { "2026-11", "2026-11-01", "2026-11-30" })
        {
            var row = Assert.Single(await All<FixedOverheadActualRow>(h.Kernel, ProductionReadNames.FixedOverheadActual, F(("ruleCode", OhCnc), ("period", period))));
            Assert.Equal((Depreciation, 2000.00m, Nov(1)), (row.Account, row.Amount, row.Period));
        }
    }

    [Fact]
    public async Task PW63_the_rule_record_offers_settle_fixed_overhead_and_the_settlement_posts_MF243s_CA()
    {
        // [SCENARIO] PW63 (MF243): December MO-90 60 h, MO-91 65 h, F_actual 2,000.00; today 2 Jan 2027. Absorption by month
        // lists November and December; Settle fixed overhead { ruleCode: $self } → period 1 Dec 2026, the actual 2,000.00
        // read from production.fixed-overhead-actual for the form's date; the preview is the 31 Dec CA (1520 −240.00 MO-90,
        // −260.00 MO-91, 4430 +500.00); afterwards December's row is settled.
        var (h, mo90, mo91) = GMo1AndDecember();
        h.Run(Expense(Dec(15), 2000.00m));
        var today = new DateOnly(2027, 1, 2);

        var record = await RecordAsync(h.Kernel, Rule, OhCnc, today);
        Assert.Equal("true", Txt(record, "fixed"));

        var related = Assert.Single(RecordOf(h.Kernel, Rule).Related, r => r.Query == Absorption);
        Assert.Equal(("ruleCode", "Absorption by month", "Kapitaliseerimine kuude kaupa"), (related.Filter, related.Labels["en"], related.Labels["et"]));
        var byMonth = await ReadAsync(h.Kernel, today, Request(Filters(("ruleCode", OhCnc))));
        Assert.Equal([("2026-12-01", Cnc, OhCnc), ("2026-11-01", Cnc, OhCnc)], byMonth.Select(Key));
        Assert.Equal("not-settled", Opt(byMonth[0], "settlement"));

        var action = ActionOf(h.Kernel, Rule, "production.settle-fixed-overhead", "Settle fixed overhead");
        Assert.Equal(("Arvelda püsiüldkulud", "$self"), (action.Labels!["et"], action.Prefill["ruleCode"]));
        Assert.True(Holds(action, record));

        var actual = Assert.Single(await All<FixedOverheadActualRow>(h.Kernel, ProductionReadNames.FixedOverheadActual, F(("ruleCode", OhCnc), ("period", "2026-12-01"))));
        Assert.Equal((Depreciation, 2000.00m, (decimal?)null), (actual.Account, actual.Amount, actual.Settled));

        var body = Prefill(action, OhCnc, record, today);
        body["period"] = "2026-12-01";
        body["actualFixedOverhead"] = actual.Amount;
        var command = CommandFrom(h.Kernel, "production.settle-fixed-overhead", body);

        var result = h.RunSimulated(command);

        Assert.Equal(Sorted([L(Wip, -500.00m), L(OverheadAbsorption, 500.00m)]), NetOf(result));
        Assert.All(result.JournalEntries, e => Assert.Equal(Dec(31), e.PostingDate));
        var lines = result.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null && l.Account == Wip).ToList();
        Assert.Equal(-240.00m, lines.Where(l => l.CostObject == ProductionRef(mo90)).Sum(l => l.Amount.Amount));
        Assert.Equal(-260.00m, lines.Where(l => l.CostObject == ProductionRef(mo91)).Sum(l => l.Amount.Amount));

        var december = (await ReadAsync(h.Kernel, today, Request(Filters(("ruleCode", OhCnc)))))[0];
        Assert.Equal(("2026-12-01", "settled"), (Txt(december, "period"), Opt(december, "settlement")));
    }

    [Fact]
    public async Task PW64_new_hours_make_the_month_stale_the_rerun_posts_the_difference_and_a_later_expense_reads_actual_changed()
    {
        // [SCENARIO] PW64 (MF244, MF248): settled; 5 h on MO-91 dated 30 Dec → stale; settle again → +36.92 MO-90, +63.08
        // MO-91 and settled; with the production worker stopped (so the state stays visible) a later 4300 posting dated in
        // December → actual-changed, read from the rule's expense accounts as production.fixed-overhead-actual reads them.
        var (h, mo90, mo91) = GMo1AndDecember();
        h.Run(Expense(Dec(15), 2000.00m));
        h.Run(Settle(Dec(1), 2000.00m));
        var today = new DateOnly(2027, 1, 2);

        async Task<string?> December() =>
            Opt((await ReadAsync(h.Kernel, today, Request(Filters(("ruleCode", OhCnc)))))[0], "settlement");

        Assert.Equal("settled", await December());

        h.Run(Time(mo91, Dec(30), Op(10, 5m)));
        Assert.Equal("stale", await December());

        var rerun = h.Run(Settle(Dec(1), 2000.00m));
        var wip = rerun.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null && l.Account == Wip).ToList();
        Assert.Equal((-36.92m, -63.08m), (wip.Where(l => l.CostObject == ProductionRef(mo90)).Sum(l => l.Amount.Amount), wip.Where(l => l.CostObject == ProductionRef(mo91)).Sum(l => l.Amount.Amount)));
        Assert.Equal("settled", await December());

        h.StopProduction();
        h.Run(Expense(Dec(20), 100.00m));
        Assert.Equal("actual-changed", await December());
        var actual = Assert.Single(await All<FixedOverheadActualRow>(h.Kernel, ProductionReadNames.FixedOverheadActual, F(("ruleCode", OhCnc), ("period", "2026-12-15"))));
        Assert.Equal((2100.00m, (decimal?)2000.00m), (actual.Amount, actual.Settled));
    }

    [Fact]
    public async Task PW65_a_variable_rule_offers_no_settlement_and_lists_no_absorption_by_month()
    {
        // [SCENARIO] PW65: MOH-T (material-percent, variable): no Settle fixed overhead; Absorption by month is empty. OH-CNC
        // in the same company, made fixed, does offer it (the flag follows the rule, not the company).
        var h = NewHarness(FixedOhCnc());
        GMo1(h);

        var moh = await RecordAsync(h.Kernel, Rule, MohT, Dec(3));
        Assert.Equal("false", Opt(moh, "fixed") ?? "false");
        Assert.DoesNotContain("production.settle-fixed-overhead", Offered(h.Kernel, Rule, moh).Select(a => a.Command));
        Assert.Empty(await ReadAsync(h.Kernel, Dec(3), Request(Filters(("ruleCode", MohT)))));

        var oh = await RecordAsync(h.Kernel, Rule, OhCnc, Dec(3));
        Assert.Contains("production.settle-fixed-overhead", Offered(h.Kernel, Rule, oh).Select(a => a.Command));
    }

    [Fact]
    public async Task The_fixed_flag_follows_the_version_valid_today_else_the_earliest()
    {
        // [SCENARIO] "fixed: "true" when its version valid today, else its earliest version, is fixed" (overhead-rule record).
        // OH-CNC variable from 1 Oct, fixed from 1 Dec: on 30 Nov "false", on 1 Dec "true". OH-CNC fixed from 1 Oct, read
        // on 30 Sep (no version valid yet): "true", its earliest version's.
        var h = NewHarness(FixedOhCnc() with { CommandId = Id(), ValidFrom = Dec(1) });

        Assert.Equal("false", Opt(await RecordAsync(h.Kernel, Rule, OhCnc, Nov(30)), "fixed") ?? "false");
        Assert.Equal("true", Txt(await RecordAsync(h.Kernel, Rule, OhCnc, Dec(1)), "fixed"));

        var early = NewHarness(FixedOhCnc());
        Assert.Equal("true", Txt(await RecordAsync(early.Kernel, Rule, OhCnc, new DateOnly(2026, 9, 30)), "fixed"));
    }

    [Fact]
    public async Task Issue646_absorption_read_shows_corrections_and_returns_and_reconciles_to_ledger()
    {
        // #646: January reverses 10 h of MO-91's December CNC time (200.00 at rate) and returns 40.00 of December's
        // reduction. production.absorption for January reports correctedHours=10, correctedOverhead=200.00,
        // returnedReduction=40.00 and returns=[{originalPeriod: 2026-12-01, correctedHours: 10, amount: 40.00}],
        // reconciling directly to 4300 + 4430 by posting date in January.
        var h = NewHarness([FixedOhCnc(), .. KWithCnc()]);
        var mo90 = OrderNo(h.Run(CreateOrder(K, 10m, Dec(5))));
        h.Run(Release(mo90, Dec(5)));
        h.Run(Time(mo90, Dec(5), Op(10, 60m)));
        var mo91 = OrderNo(h.Run(CreateOrder(K, 12m, Dec(6))));
        h.Run(Release(mo91, Dec(6)));
        h.Run(Time(mo91, Dec(6), Op(10, 55m)));
        var tenPosting = PostingNo(h.Run(Time(mo91, Dec(6), Op(10, 10m))));
        h.Run(Expense(Dec(15), 2000.00m));
        h.Run(Settle(Dec(1), 2000.00m));

        // January: own time 50 h on a new order (1,000.00 absorbed), F_actual 600.00 (reduction 700.00 -> carried 300.00),
        // plus reversal of 10 h of MO-91's December time (+200.00 on 4430) and return (-40.00 on 4430).
        var mo92 = OrderNo(h.Run(CreateOrder(K, 10m, Jan(2))));
        h.Run(Release(mo92, Jan(2)));
        h.Run(Time(mo92, Jan(4), Op(10, 50m)));
        h.Run(Expense(Jan(3), 600.00m));
        h.Run(ReversePosting(tenPosting, Jan(5)));
        h.Run(Settle(Jan(1), 600.00m));

        var janRow = Assert.Single(
            await ReadAsync(h.Kernel, Feb(1), Request(Filters(("ruleCode", OhCnc)), ranges: ("period", Jan(1), Jan(31)))),
            r => Opt(r, "ruleCode") == OhCnc);

        Assert.Equal("settled", Opt(janRow, "settlement"));
        Assert.Equal(50m, Num(janRow, "hours"));
        Assert.Equal(300.00m, Num(janRow, "overhead"));
        Assert.Equal(600.00m, NumOpt(janRow, "actualFixedOverhead"));
        Assert.Equal(300.00m, NumOpt(janRow, "volumeVariance"));
        Assert.Equal(10m, NumOpt(janRow, "correctedHours"));
        Assert.Equal(200.00m, NumOpt(janRow, "correctedOverhead"));
        Assert.Equal(40.00m, NumOpt(janRow, "returnedReduction"));

        var returns = janRow["returns"]!.AsArray();
        Assert.Single(returns);
        var ret = returns[0]!.AsObject();
        Assert.Equal("2026-12-01", Txt(ret, "originalPeriod"));
        Assert.Equal(10m, Num(ret, "correctedHours"));
        Assert.Equal(40.00m, Num(ret, "amount"));

        // Reconcile directly to January ledger postings on 4300 + 4430 (credits negative):
        // 4300 = +600.00; 4430 = -1000.00 (own time) + 700.00 (reduction) + 200.00 (reversal) - 40.00 (return) = -140.00.
        // Total P&L = 460.00 = actualFixedOverhead (600) - (overhead (300) - correctedOverhead (200) + returnedReduction (40)).
        var janLedgerNet = h.Kernel.Journal
            .Where(e => e.Entry.PostingDate >= Jan(1) && e.Entry.PostingDate <= Jan(31))
            .SelectMany(e => e.Entry.Lines)
            .Where(l => l.Ledger is null && (l.Account == Depreciation || l.Account == OverheadAbsorption))
            .Sum(l => l.Amount.Amount);
        var reconciled = NumOpt(janRow, "actualFixedOverhead")!.Value
            - (Num(janRow, "overhead") - NumOpt(janRow, "correctedOverhead")!.Value + NumOpt(janRow, "returnedReduction")!.Value);
        Assert.Equal(460.00m, janLedgerNet);
        Assert.Equal(janLedgerNet, reconciled);
    }
}
