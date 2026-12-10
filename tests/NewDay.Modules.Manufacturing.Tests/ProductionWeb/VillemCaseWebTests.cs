using System.Text.Json.Nodes;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ProductionWeb.ProductionWebKit;

namespace NewDay.Modules.Manufacturing.Tests.ProductionWeb;

/// <summary>
/// docs/specs/production-web.md (#517) sections 7 and 8: Villem's case (G-V) read through the record and its
/// <c>production.unit-costs</c> related list with the new <c>documentNo</c>, <c>postingDate</c>, <c>customerName</c> and the
/// shipment link (PW74–PW79), the standard order's variances by type and <i>Settle variances</i> (PW79–PW82), and the
/// invariants "Σ unit cost actual = Σ costByElement.attributed; closed = charged" and "variances.amount per type = what
/// production.settle-variances posts cumulatively" (one shared function). The workers run after each step.
/// </summary>
public sealed class VillemCaseWebTests
{
    private const string Order = "production-order";
    private const string UnitCosts = "production.unit-costs";

    private static readonly (VarianceType Type, string Wire, string Account)[] Types =
    [
        (VarianceType.MaterialUsage, "material-usage", MaterialUsage), (VarianceType.MaterialCost, "material-cost", MaterialCost),
        (VarianceType.LabourRate, "labour-rate", LabourRate), (VarianceType.LabourEfficiency, "labour-efficiency", LabourEfficiency),
        (VarianceType.MachineRate, "machine-rate", MachineRate), (VarianceType.MachineEfficiency, "machine-efficiency", MachineEfficiency),
        (VarianceType.Overhead, "overhead", OverheadVariance), (VarianceType.Subcontracting, "subcontracting", SubcontractingVariance),
    ];

    private static Task<List<JsonObject>> UnitCostRows(ManufacturingHarness h, string order, DateOnly today) =>
        RowsAsync(h.Kernel, UnitCosts, today, Request(Filters(("orderNo", order))), bounded: false);

    private static JsonObject BySerial(IEnumerable<JsonObject> rows, string serial) => Assert.Single(rows, r => Opt(r, "serial") == serial);

    // ==== section 7: G-V =================================================================================================

    [Fact]
    public async Task PW74_PW75_the_unit_cost_row_names_its_output_posting_and_after_the_shipment_the_customer_by_name()
    {
        // [SCENARIO] PW74: MP-4 20.11.2026 MACHINE SN-1 1, direct 200.00, shared 320.00, actual 520.00, recognised 520.00,
        // on hand. PW75: on hand No, shipment (a link to sales-shipment), customer Klient AS; WIP list MO-10 1,800.01 /
        // 520.00 / 1,280.01. The row opens its output posting (entity production-posting, OpenField documentNo).
        var h = NewHarness(MTolerances());
        var docs = GV(h, throughStep: 4);

        var row = Assert.Single(await UnitCostRows(h, docs.Order, Nov(20)));
        Assert.Equal(
            (docs.Postings[4], "2026-11-20", M, "SN-1", 1m, 200.00m, 320.00m, 520.00m, 520.00m, true),
            (Txt(row, "documentNo"), Txt(row, "postingDate"), Txt(row, "itemNo"), Txt(row, "serial"), Num(row, "quantity"), Num(row, "direct"), Num(row, "shared"), Num(row, "attributed"), Num(row, "recognised"), Bool(row, "onHand")));
        Assert.Null(Opt(row, "shipmentNo"));
        Assert.Null(Opt(row, "customerName"));
        var query = QueryOf(h.Kernel.Catalog, UnitCosts);
        Assert.Equal(("production-posting", "documentNo"), (query.Entity, query.OpenField));

        GV(h, throughStep: 5, docs: docs, fromStep: 5);

        var shipped = Assert.Single(await UnitCostRows(h, docs.Order, Nov(25)));
        Assert.Equal(
            (false, docs.Shipments["SN-1"], "sales-shipment", "Klient AS", C1.ToString()),
            (Bool(shipped, "onHand"), Txt(shipped, "shipmentNo"), Txt(shipped, "shipmentEntity"), Txt(shipped, "customerName"), Txt(shipped, "customerId")));
        var wip = Assert.Single(await RowsAsync(h.Kernel, "production.wip", Nov(25)), r => Txt(r, "orderNo") == docs.Order);
        Assert.Equal((1800.01m, 520.00m, 1280.01m), (Num(wip, "charged"), Num(wip, "attributed"), Num(wip, "wip")));
    }

    [Fact]
    public async Task PW76_PW77_after_step_12_and_after_the_reversal_of_the_January_time_the_units_move()
    {
        // [SCENARIO] PW76 (MF177): SN-1 200.00 / 560.00 / 760.00 shipped Klient AS; SN-2 250.00 / 560.00 / 810.00 shipped;
        // SN-3 200.00 / 560.01 / 760.01 on hand; SN-4 300.00 / 560.00 / 860.00 on hand; WIP 560.00. PW77 (step 13): MP-8
        // reversed on 5.2.2027 (the record), then FIT 15 h: SN-1 730.00, SN-2 780.00, SN-3 730.01, SN-4 830.00.
        var h = NewHarness(MTolerances());
        var docs = GV(h, throughStep: 12);

        var rows = await UnitCostRows(h, docs.Order, Jan(25));
        Assert.Equal(
            [
                ("SN-1", 200.00m, 560.00m, 760.00m, false, "Klient AS"), ("SN-2", 250.00m, 560.00m, 810.00m, false, "Klient AS"),
                ("SN-3", 200.00m, 560.01m, 760.01m, true, (string?)null), ("SN-4", 300.00m, 560.00m, 860.00m, true, null),
            ],
            rows.Select(r => (Txt(r, "serial"), Num(r, "direct"), Num(r, "shared"), Num(r, "attributed"), Bool(r, "onHand"), Opt(r, "customerName"))));
        Assert.Equal([docs.Postings[4], docs.Postings[8], docs.Postings[12], docs.Postings[12]], Col(rows, "documentNo"));
        Assert.Equal(560.00m, Num(await RecordAsync(h.Kernel, Order, docs.Order, Jan(25)), "wip"));

        // Step 13 through the posting record's Reverse, then a new time posting.
        var time = docs.Postings[10];
        var posting = await RecordAsync(h.Kernel, "production-posting", time, Feb(5));
        var reverse = ActionOf(h.Kernel, "production-posting", "production.reverse-posting", "Reverse");
        h.Run(CommandFrom(h.Kernel, "production.reverse-posting", Prefill(reverse, time, posting, Feb(5))));
        var newTime = PostingNo(h.Run(Time(docs.Order, Feb(5), Op(10, 15m))));

        var reversed = await RecordAsync(h.Kernel, "production-posting", time, Feb(5));
        Assert.Equal(("reversed", "2027-02-05"), (Txt(reversed, "status"), Txt(reversed, "reversedOn")));
        Assert.NotEqual(time, newTime);
        var after = await UnitCostRows(h, docs.Order, Feb(5));
        Assert.Equal([730.00m, 780.00m, 730.01m, 830.00m], new[] { "SN-1", "SN-2", "SN-3", "SN-4" }.Select(s => Num(BySerial(after, s), "attributed")));
    }

    [Fact]
    public async Task PW78_closing_MO_10_reads_charged_as_the_sum_of_the_units_and_lists_it_only_as_closed()
    {
        // [SCENARIO] PW78 (MF93): closed (the reason is the default context's): Closed, Reopen offered; SN-1 850.00, SN-2 900.00, SN-3
        // 850.01 shipped; SN-4 950.00, SN-5 850.00 on hand; Σ actual 4,400.01 = charged; WIP 0.00, MO-10 listed only under
        // closed.
        var h = NewHarness(MTolerances());
        var docs = GV(h, throughStep: 16);
        var record = await RecordAsync(h.Kernel, Order, docs.Order, Feb(28));
        var close = ActionOf(h.Kernel, Order, "production.close-order", "Close");
        h.Run(CommandFrom(h.Kernel, "production.close-order", Prefill(close, docs.Order, record, Feb(28))));

        var closed = await RecordAsync(h.Kernel, Order, docs.Order, Feb(28));
        Assert.Equal("closed", Txt(closed, "status"));
        Assert.Contains("Reopen", OfferedLabels(h.Kernel, Order, closed));
        var rows = await UnitCostRows(h, docs.Order, Feb(28));
        Assert.Equal(
            [("SN-1", 850.00m, false), ("SN-2", 900.00m, false), ("SN-3", 850.01m, false), ("SN-4", 950.00m, true), ("SN-5", 850.00m, true)],
            rows.Select(r => (Txt(r, "serial"), Num(r, "attributed"), Bool(r, "onHand"))).OrderBy(t => t.Item1, StringComparer.Ordinal));
        Assert.Equal(4400.01m, rows.Sum(r => Num(r, "attributed")));
        Assert.Equal(Num(closed, "charged"), rows.Sum(r => Num(r, "attributed")));
        Assert.Equal(0.00m, Num(closed, "wip"));

        Assert.DoesNotContain(docs.Order, Col(await RowsAsync(h.Kernel, "production.wip", Feb(28)), "orderNo"));
        var closedRow = Assert.Single(await RowsAsync(h.Kernel, "production.wip", Feb(28), Request(Filters(("closed", "true")))), r => Txt(r, "orderNo") == docs.Order);
        Assert.Equal(0.00m, Num(closedRow, "wip"));
    }

    [Fact]
    public async Task PW79_MACHINE_S_a_standard_unit_with_a_labour_efficiency_variance_settled_from_the_record()
    {
        // [SCENARIO] PW79 (MF96): after step 4, today 1 Dec: SN-1 actual 520.00, standard 820.00, variance −300.00; labour
        // efficiency −300.00 unsettled −300.00; variances to settle from 1.11.2026; Settle variances prefilled with 1.11.2026;
        // the preview is the 30 Nov CA (4054 −300.00, 1520 +300.00); then settled −300.00, unsettled 0.00, from empty.
        var h = NewHarness(MTolerances());
        var docs = GV(h, throughStep: 4, item: Ms);

        var unit = Assert.Single(await UnitCostRows(h, docs.Order, Dec(1)));
        Assert.Equal((520.00m, (decimal?)820.00m, (decimal?)(-300.00m)), (Num(unit, "attributed"), NumOpt(unit, "standard"), NumOpt(unit, "variance")));

        var record = await RecordAsync(h.Kernel, Order, docs.Order, Dec(1));
        var labour = Assert.Single(Arr(record, "variances"), v => Txt(v, "type") == "labour-efficiency");
        Assert.Equal((-300.00m, 0m, -300.00m), (Num(labour, "amount"), Num(labour, "settled"), Num(labour, "unsettled")));
        Assert.Equal(("2026-11-01", (decimal?)(-300.00m)), (Txt(record, "variancesUnsettledFrom"), NumOpt(record, "unsettledVariance")));

        var settle = ActionOf(h.Kernel, Order, "production.settle-variances", "Settle variances");
        var body = Prefill(settle, docs.Order, record, Dec(1));
        Assert.Equal((docs.Order, "2026-11-01"), (Txt(body, "orderNo"), Txt(body, "period")));
        var result = h.RunSimulated(CommandFrom(h.Kernel, "production.settle-variances", body));
        Assert.Equal(Sorted([L(LabourEfficiency, -300.00m), L(Wip, 300.00m)]), NetOf(result));
        Assert.All(result.JournalEntries, e => Assert.Equal(Nov(30), e.PostingDate));

        var after = await RecordAsync(h.Kernel, Order, docs.Order, Dec(1));
        var settled = Assert.Single(Arr(after, "variances"), v => Txt(v, "type") == "labour-efficiency");
        Assert.Equal((-300.00m, 0.00m), (Num(settled, "settled"), Num(settled, "unsettled")));
        Assert.Null(Opt(after, "variancesUnsettledFrom"));
        Assert.DoesNotContain("Settle variances", OfferedLabels(h.Kernel, Order, after));
    }

    // ==== section 8: G-MO1 ===============================================================================================

    [Fact]
    public async Task PW80_settle_variances_from_the_record_posts_MF87s_CA_and_clears_the_unsettled()
    {
        // [SCENARIO] PW80: the preview is MF87's CA dated 30 Nov: 4051 +8.00, 4052 +2.00, 4053 +11.00, 4054 +30.00, 4056
        // +25.00, 4057 +10.63, 1520 −86.63; afterwards WIP 0.00, unsettled 0.00, settled per type as MF86, no Settle
        // variances; production.wip MO-1 0.00.
        var h = NewHarness();
        var m = GMo1(h);
        var record = await RecordAsync(h.Kernel, Order, m.Order, Dec(1));

        var body = Prefill(ActionOf(h.Kernel, Order, "production.settle-variances", "Settle variances"), m.Order, record, Dec(1));
        var result = h.RunSimulated(CommandFrom(h.Kernel, "production.settle-variances", body));

        Assert.Equal(
            Sorted([L(MaterialUsage, 8.00m), L(MaterialCost, 2.00m), L(LabourRate, 11.00m), L(LabourEfficiency, 30.00m), L(MachineEfficiency, 25.00m), L(OverheadVariance, 10.63m), L(Wip, -86.63m)]),
            NetOf(result));
        Assert.All(result.JournalEntries, e => Assert.Equal(Nov(30), e.PostingDate));

        var after = await RecordAsync(h.Kernel, Order, m.Order, Dec(1));
        Assert.Equal((0.00m, (decimal?)0.00m), (Num(after, "wip"), NumOpt(after, "unsettledVariance")));
        Assert.Equal(
            [8.00m, 2.00m, 11.00m, 30.00m, 0m, 25.00m, 10.63m, 0m],
            Types.Select(t => Num(Assert.Single(Arr(after, "variances"), v => Txt(v, "type") == t.Wire), "settled")));
        Assert.All(Arr(after, "variances"), v => Assert.Equal(0m, Num(v, "unsettled")));
        Assert.DoesNotContain("Settle variances", OfferedLabels(h.Kernel, Order, after));
        Assert.Equal(0.00m, Num(Assert.Single(await RowsAsync(h.Kernel, "production.wip", Dec(1)), r => Txt(r, "orderNo") == m.Order), "wip"));
    }

    [Fact]
    public async Task PW81_the_palette_run_for_December_is_refused_and_the_record_prefills_the_earliest_period_first()
    {
        // [SCENARIO] PW81 (MF116): November not settled, a 3 Dec time posting, today 2 Jan 2027. The palette run for December
        // → production.variance-previous-unsettled (args order MO-1, period 2026-11), next step Settle production variances.
        // The record's action is prefilled with 1.11.2026, then with 1.12.2026.
        var h = NewHarness();
        var m = GMo1(h);
        h.Run(Time(m.Order, Dec(3), Op(20, 1m)));
        var today = new DateOnly(2027, 1, 2);

        var refused = Error(h.Refuse(SettleVariances(m.Order, Dec(1))), "production.variance-previous-unsettled");
        Assert.Equal((m.Order, "2026-11", "production.settle-variances"), (Arg(refused, "order"), Arg(refused, "period"), refused.Suggestion?.Command));

        var action = ActionOf(h.Kernel, Order, "production.settle-variances", "Settle variances");
        var first = Prefill(action, m.Order, await RecordAsync(h.Kernel, Order, m.Order, today), today);
        Assert.Equal("2026-11-01", Txt(first, "period"));
        h.Run(CommandFrom(h.Kernel, "production.settle-variances", first));

        var second = Prefill(action, m.Order, await RecordAsync(h.Kernel, Order, m.Order, today), today);
        Assert.Equal("2026-12-01", Txt(second, "period"));
        var december = h.RunSimulated(CommandFrom(h.Kernel, "production.settle-variances", second));
        Assert.Equal(Sorted([L(LabourEfficiency, 30.00m), L(LabourRate, 2.00m), L(Wip, -32.00m)]), NetOf(december));
        Assert.Null(Opt(await RecordAsync(h.Kernel, Order, m.Order, today), "variancesUnsettledFrom"));
    }

    [Fact]
    public async Task PW81_variances_unsettled_from_counts_only_periods_that_ended_before_today()
    {
        // [SCENARIO] variancesUnsettledFrom: "among periods that ended before today": on 30 Nov November has not ended (null);
        // on 1 Dec it is 1.11.2026.
        var h = NewHarness();
        var m = GMo1(h);

        Assert.Null(Opt(await RecordAsync(h.Kernel, Order, m.Order, Nov(30)), "variancesUnsettledFrom"));
        Assert.Equal("2026-11-01", Opt(await RecordAsync(h.Kernel, Order, m.Order, Dec(1)), "variancesUnsettledFrom"));
    }

    [Fact]
    public async Task PW82_closing_an_order_without_output_settles_every_variance_at_once()
    {
        // [SCENARIO] PW82 (MF105): MO-5 TABLE released, consumption and time, no output; Close → material cost 224.00,
        // overhead 81.33, labour rate 281.00, machine rate 175.00, all settled; WIP 0.00.
        var h = NewHarness();
        var m = GMo1(h, output: false);
        var record = await RecordAsync(h.Kernel, Order, m.Order, Nov(6));
        h.Run(CommandFrom(h.Kernel, "production.close-order", Prefill(ActionOf(h.Kernel, Order, "production.close-order", "Close"), m.Order, record, Nov(6))));

        var closed = await RecordAsync(h.Kernel, Order, m.Order, Nov(6));
        Assert.Equal(
            [0m, 224.00m, 281.00m, 0m, 175.00m, 0m, 81.33m, 0m],
            Types.Select(t => Num(Assert.Single(Arr(closed, "variances"), v => Txt(v, "type") == t.Wire), "settled")));
        Assert.All(Arr(closed, "variances"), v => Assert.Equal(Num(v, "amount"), Num(v, "settled")));
        Assert.Equal((0.00m, (decimal?)0.00m), (Num(closed, "wip"), NumOpt(closed, "unsettledVariance")));

        // Review M1: the closed partition of production.wip and the reconciliation agree with the record: WIP 0.00, no
        // difference (not the 761.33 charged).
        var listed = Assert.Single(await RowsAsync(h.Kernel, "production.wip", Nov(6), Request(Filters(("closed", "true")))), r => Txt(r, "orderNo") == m.Order);
        Assert.Equal(0.00m, Num(listed, "wip"));
        var reconciled = Assert.Single(await RowsAsync(h.Kernel, "production.wip-reconciliation", Nov(6), Request()), r => Txt(r, "orderNo") == m.Order);
        Assert.Equal((0.00m, 0.00m), (Num(reconciled, "ledgerWip"), Num(reconciled, "difference")));
    }

    [Fact]
    public void Invariant_variances_by_type_equal_what_settle_variances_posts_cumulatively()
    {
        // [SCENARIO] Invariant "On every standard order record, variances.amount per type equals what
        // production.settle-variances would post cumulatively for the same end date, and unsettledVariance = Σ unsettled".
        // Random G-MO1 variants: output quantity, hours of a second time posting and its month, the record read at 1 Dec
        // and 2 Jan; the settlement is simulated (nothing commits) for each unsettled period in turn.
        Gen.Select(Gen.Int[1, 10], Gen.Int[0, 6], Gen.Bool).Sample( // output within the plan of 10 (no over-output tolerance in the givens)
            sample =>
            {
                var (output, extraHours, december) = sample;
                var h = NewHarness();
                var m = GMo1(h, output: false);
                h.Run(Output(m.Order, Nov(5), output, lot: "T-1"));
                if (extraHours > 0)
                {
                    h.Run(Time(m.Order, december ? Dec(3) : Nov(6), Op(20, extraHours)));
                }

                var today = new DateOnly(2027, 1, 2);
                var record = RecordAsync(h.Kernel, Order, m.Order, today).GetAwaiter().GetResult();
                var variances = Arr(record, "variances");
                Assert.Equal(Types.Select(t => t.Wire), variances.Select(v => Txt(v, "type")));
                Assert.Equal(variances.Sum(v => Num(v, "unsettled")), NumOpt(record, "unsettledVariance"));

                // Settle every period in turn: what posts on each type's account sums to the record's amount.
                var posted = Types.ToDictionary(t => t.Account, _ => 0m);
                foreach (var period in new[] { Nov(1), Dec(1) })
                {
                    var result = h.Execute(SettleVariances(m.Order, period));
                    if (!result.Committed)
                    {
                        continue;
                    }

                    foreach (var line in result.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null && posted.ContainsKey(l.Account)))
                    {
                        posted[line.Account] += line.Amount.Amount;
                    }
                }

                Assert.Equal(Types.Select(t => (t.Wire, Num(Assert.Single(variances, v => Txt(v, "type") == t.Wire), "amount"))), Types.Select(t => (t.Wire, posted[t.Account])));
                var settledRecord = RecordAsync(h.Kernel, Order, m.Order, today).GetAwaiter().GetResult();
                Assert.All(Arr(settledRecord, "variances"), v => Assert.Equal(0m, Num(v, "unsettled")));
            },
            iter: 12,
            threads: 1);
    }
}
