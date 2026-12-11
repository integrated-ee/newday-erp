using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.FixedOverheadPassKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// docs/specs/manufacturing.md, "Amendment: fixed overhead on months with reversed or negative hours" (#623, decision 97):
/// a reversal of an earlier month's time is a correction of the reversal's month, kept apart from that month's hours,
/// and that month's settlement returns the original month's reduction for the reversed hours (cumulatively), dated its
/// own last day; nothing posts into the original month. MF316–MF324, MF326 and MF327 as scenarios, MF325 as a property.
/// The givens are MF305's (OH-CNC `fixed` at 20.00, N 100 h; December MO-90 60 h, MO-91 65 h, F_actual 2,000.00), with
/// MO-91's 65 h posted as 55 h + 10 h on 6 Dec so that "10 h of MO-91's December posting" can be reversed on its own
/// (a production posting is reversed whole); December's totals and MF243's split are the same.
/// </summary>
public sealed class FixedOverheadCorrectionTests
{
    private const string OverheadUnsettled = "production.overhead-unsettled";
    private const string ActualInvalid = "production.fixed-overhead-actual-invalid";
    private const decimal Rate = 20.00m;

    private static DateOnly Jan1 => Jan(1);

    private static DateOnly Feb1 => Feb(1);

    private static DateOnly Mar(int day) => new(2027, 3, day);

    private static DateOnly Apr(int day) => new(2027, 4, day);

    private static DateOnly LastDayOf(DateOnly period) => period.AddMonths(1).AddDays(-1);

    // --- readers ------------------------------------------------------------------------------------------------------------

    private static PostedEntry[] EntriesOf(ManufacturingHarness h, Guid commandId) =>
        [.. h.Kernel.Journal.Where(e => e.CommandId == commandId).OrderBy(e => e.Sequence)];

    private static (string Account, decimal Amount, string? Stock, string? Party)[] NetOfCommand(ManufacturingHarness h, Guid commandId) =>
        Sorted(EntriesOf(h, commandId)
            .SelectMany(e => e.Entry.Lines.Where(l => l.Ledger is null))
            .GroupBy(l => (l.Account, Stock: l.Stock is { } s ? s.Item + "/" + s.Location : null, Party: l.Party?.ToString()))
            .Select(g => (g.Key.Account, g.Sum(l => l.Amount.Amount), g.Key.Stock, g.Key.Party))
            .Where(x => x.Item2 != 0m));

    private static decimal WipOfCommand(ManufacturingHarness h, Guid commandId, string order) =>
        EntriesOf(h, commandId).SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && l.Account == Wip && l.CostObject == ProductionRef(order)).Sum(l => l.Amount.Amount);

    private static decimal WipLine(ExecutionResult result, string order) =>
        result.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null && l.Account == Wip && l.CostObject == ProductionRef(order)).Sum(l => l.Amount.Amount);

    /// <summary>The WIP of <paramref name="order"/> in every CA entry of a fixed overhead settlement (all its reductions and returns).</summary>
    private static decimal SettlementWipOf(ManufacturingHarness h, string order) =>
        h.Kernel.Log.Where(e => e.Event is FixedOverheadSettled).Select(e => e.CommandId).Distinct().Sum(id => WipOfCommand(h, id, order));

    /// <summary>The 4430 lines dated in [<paramref name="from"/>, <paramref name="to"/>].</summary>
    private static decimal AbsorptionDated(ManufacturingHarness h, DateOnly from, DateOnly to) =>
        h.Kernel.Journal.Where(e => e.Entry.PostingDate >= from && e.Entry.PostingDate <= to)
            .SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && l.Account == OverheadAbsorption).Sum(l => l.Amount.Amount);

    private static FixedOverheadSettled[] FixedSettlements(ManufacturingHarness h, DateOnly period) =>
        [.. h.Kernel.Log.Select(e => e.Event).OfType<FixedOverheadSettled>().Where(s => s.RuleCode == OhCnc && s.Period == period)];

    private static SettleFixedOverhead[] FixedCommands(ManufacturingHarness h) =>
        [.. h.Kernel.Audit.Where(a => a.CommandName == "production.settle-fixed-overhead").Select(a => (SettleFixedOverhead)a.Command)];

    private static FixedOverheadSettlementState? SettlementState(ManufacturingHarness h, DateOnly period) =>
        h.Kernel.State<FixedOverheadSettlementState>(ProductionStreamsM2.FixedOverhead(Company, OhCnc, period));

    private static FixedOverheadHoursRow? HoursRow(ManufacturingHarness h, DateOnly period) =>
        h.Kernel.State<FixedOverheadHoursRow>(ProductionStreamsM2.FixedOverheadHours(Company, OhCnc, period));

    private static IReadOnlyList<FixedOverheadReturn> ReturnsOf(FixedOverheadSettled settled) => settled.Returns ?? [];

    private static (string OrderNo, decimal Amount)[] NonZeroReductions(FixedOverheadSettled settled) =>
        [.. settled.Reductions.Where(r => r.Amount != 0m).Select(r => (r.OrderNo, r.Amount))];

    /// <summary>The <c>production.overhead-unsettled</c> blockers a close of <paramref name="period"/> would report (simulated).</summary>
    private static TypedError[] OverheadBlockers(ManufacturingHarness h, DateOnly period) =>
        [.. h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(new ClosePeriod(Id(), period))).Errors.Where(e => e.Code == OverheadUnsettled)];

    private static void AssertBlocked(ManufacturingHarness h, DateOnly period)
    {
        var blocker = Assert.Single(OverheadBlockers(h, period));
        Assert.Equal((OhCnc, $"{period.Year:D4}-{period.Month:D2}"), (Arg(blocker, "rule"), Arg(blocker, "period")));
    }

    /// <summary>A committed fixed overhead attempt of the pass, sent as <c>manufacturing.costing</c>; returns its one settled event.</summary>
    private static FixedOverheadSettled AssertFixedSettlement(ManufacturingHarness h, ProductionCostBatchAttempt attempt, Guid expectedId, DateOnly period, decimal actual)
    {
        Assert.Equal((Company, expectedId, CostBatchOutcome.Committed), (attempt.Company, attempt.CommandId, attempt.Outcome));
        Assert.Null(attempt.Error);
        var audit = Assert.Single(h.Kernel.Audit, a => a.CommandId == expectedId);
        Assert.Equal("production.settle-fixed-overhead", audit.CommandName);
        Assert.Equal(ProductionCostingWorker.Actor, audit.Actor);
        var command = Assert.IsType<SettleFixedOverhead>(audit.Command);
        Assert.Equal((OhCnc, period, actual), (command.RuleCode, command.Period, command.ActualFixedOverhead));
        return Assert.Single(h.Kernel.Log.Where(e => e.CommandId == expectedId).Select(e => e.Event).OfType<FixedOverheadSettled>());
    }

    /// <summary>The command's CA entries: all dated <paramref name="date"/>, WIP per order as given, against 4430, nothing else.</summary>
    private static void AssertEntry(ManufacturingHarness h, Guid commandId, DateOnly date, (string Order, decimal Wip)[] wip, decimal absorption)
    {
        foreach (var (order, amount) in wip)
        {
            Assert.Equal((order, amount), (order, WipOfCommand(h, commandId, order)));
        }

        Assert.Equal(Sorted([L(Wip, wip.Sum(w => w.Wip)), L(OverheadAbsorption, absorption)]), NetOfCommand(h, commandId));
        var entries = EntriesOf(h, commandId);
        Assert.NotEmpty(entries);
        Assert.All(entries, e => Assert.Equal(date, e.Entry.PostingDate));
        Assert.All(entries, e => Assert.StartsWith("CA-", e.Entry.DocumentNo, StringComparison.Ordinal));
    }

    // --- givens -------------------------------------------------------------------------------------------------------------

    private sealed record Givens305(ManufacturingHarness H, string Mo90, string Mo91, string Mo90Time, string Mo91Main, string Mo91Ten, string? Mo91Ten2 = null);

    /// <summary>
    /// MF305's givens: MO-90 K 10 (5 Dec, 60 h, output 10 on 20 Dec), MO-91 K 12 (6 Dec, 55 h + 10 h), the 4300 postings of
    /// December giving F_actual <paramref name="actual"/>; the workers caught up, no settlement.
    /// </summary>
    private static Givens305 Mf305Givens(decimal actual = 2000.00m, bool threeParts = false)
    {
        var h = NewHarness([FixedOhCnc(), .. KWithCnc()]);
        var mo90 = OrderNo(h.Run(CreateOrder(K, 10m, Dec(5))));
        h.Run(Release(mo90, Dec(5)));
        var time90 = PostingNo(h.Run(Time(mo90, Dec(5), Op(10, 60m))));
        var mo91 = OrderNo(h.Run(CreateOrder(K, 12m, Dec(6))));
        h.Run(Release(mo91, Dec(6)));
        var main = PostingNo(h.Run(Time(mo91, Dec(6), Op(10, threeParts ? 45m : 55m))));
        var ten = PostingNo(h.Run(Time(mo91, Dec(6), Op(10, 10m))));
        var ten2 = threeParts ? PostingNo(h.Run(Time(mo91, Dec(6), Op(10, 10m)))) : null;
        h.Run(Output(mo90, Dec(20), 10m));
        h.Run(Expense(Dec(15), actual));
        Assert.Empty(FixedCommands(h));
        return new Givens305(h, mo90, mo91, time90, main, ten, ten2);
    }

    /// <summary>MF305 after its pass of 1 Jan: December settled on 125 h (MO-90 −240.00, MO-91 −260.00).</summary>
    private static Givens305 Mf305AfterPass(bool closeDecember = false, bool threeParts = false)
    {
        var g = Mf305Givens(threeParts: threeParts);
        var attempts = g.H.SettleEndedPeriods(Jan1);
        Assert.NotEmpty(attempts);
        var settled = AssertFixedSettlement(g.H, attempts[0], FixedId(Dec1, 125m, 2000m, 0), Dec1, 2000.00m);
        Assert.Equal(new[] { (g.Mo90, 240.00m), (g.Mo91, 260.00m) }, NonZeroReductions(settled));
        if (closeDecember)
        {
            g.H.Run(new ClosePeriod(Id(), Nov1));
            Assert.Single(Emitted<PeriodClosed>(g.H.Run(new ClosePeriod(Id(), Dec1))));
        }

        return g;
    }

    // --- MF316 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF316_same_month_reversals_net_into_the_months_hours_and_the_resettlement_returns_the_reductions()
    {
        // [SCENARIO] MF316
        var g = Mf305AfterPass();
        var h = g.H;

        // 2 Jan: every December time posting reversed with posting date 31 Dec (H 0).
        foreach (var doc in new[] { g.Mo90Time, g.Mo91Main, g.Mo91Ten })
        {
            h.Run(ReversePosting(doc, Dec(31)));
        }

        AssertBlocked(h, Dec1);
        var row = HoursRow(h, Dec1)!;
        Assert.Equal(0m, row.Orders.Sum(o => o.Hours));
        Assert.All(row.Orders, o => Assert.True(o.Hours >= 0m, $"{o.OrderNo} has {o.Hours} h in December (never below 0 per order and month)."));
        Assert.Empty(row.Corrections ?? []);

        var attempts = h.SettleEndedPeriods(Jan(2));

        Assert.NotEmpty(attempts);
        var id = FixedId(Dec1, 0m, 2000m, 1);
        var settled = AssertFixedSettlement(h, attempts[0], id, Dec1, 2000.00m);
        Assert.Equal((0m, 2000.00m, 0.00m, 0.00m), (settled.Hours, settled.ActualFixedOverhead, settled.Absorbed, settled.Excess));
        Assert.Empty(NonZeroReductions(settled));
        Assert.Empty(ReturnsOf(settled));
        AssertEntry(h, id, Dec(31), [(g.Mo90, 240.00m), (g.Mo91, 260.00m)], -500.00m);

        // Each order's December fixed overhead nets to 0.00: the reductions came back, and the absorption account is empty.
        Assert.Equal(0m, SettlementWipOf(h, g.Mo90));
        Assert.Equal(0m, SettlementWipOf(h, g.Mo91));
        Assert.Equal(0m, WipOf(h.Kernel, g.Mo91));
        Assert.Equal(0m, Balance(h.Kernel, OverheadAbsorption));
        Assert.Equal(2, SettlementState(h, Dec1)!.Count);
        Assert.Empty(OverheadBlockers(h, Dec1));
    }

    // --- MF317 --------------------------------------------------------------------------------------------------------------

    /// <summary>MF317's steps on MF305 after its pass: F_actual January <paramref name="january"/>, 5 Jan the 10 h reversed.</summary>
    private static (Givens305 G, ExecutionResult Reversal, long Before) Mf317Steps(bool closeDecember = false, decimal january = 1500.00m)
    {
        var g = Mf305AfterPass(closeDecember);
        var h = g.H;
        h.Run(Expense(Jan(3), january));
        var before = LastSequence(h.Kernel);

        var reversal = h.Run(ReversePosting(g.Mo91Ten, Jan(5)));

        // The reversal's own entry is unchanged: dated 5 Jan, 10 h at the original rate on 4430.
        Assert.NotEmpty(reversal.JournalEntries);
        Assert.All(reversal.JournalEntries, e => Assert.Equal(Jan(5), e.PostingDate));
        Assert.Equal(Sorted([L(OverheadAbsorption, 200.00m)]), NetOf(reversal, OverheadAbsorption));
        return (g, reversal, before);
    }

    /// <summary>MF317's (and MF320's) January settlement: H 0, A 0.00, excess 0.00, return 40.00 to MO-91, CA 31 Jan.</summary>
    private static Guid AssertJanuaryReturn40(Givens305 g, IReadOnlyList<ProductionCostBatchAttempt> attempts)
    {
        var h = g.H;
        Assert.NotEmpty(attempts);
        var id = FixedId(Jan1, 0m, 1500m, 0);
        var settled = AssertFixedSettlement(h, attempts[0], id, Jan1, 1500.00m);
        Assert.Equal((0m, 1500.00m, 0.00m, 0.00m), (settled.Hours, settled.ActualFixedOverhead, settled.Absorbed, settled.Excess));
        Assert.Empty(NonZeroReductions(settled));
        var returned = Assert.Single(ReturnsOf(settled));
        // round(260.00 × 10 / 65) = 40.00
        Assert.Equal((g.Mo91, Dec1, 10m, 40.00m), (returned.OrderNo, returned.OriginalPeriod, returned.CorrectedHours, returned.Amount));
        AssertEntry(h, id, Jan(31), [(g.Mo91, 40.00m)], -40.00m);
        var state = SettlementState(h, Jan1)!;
        Assert.Equal(40.00m, Assert.Single(state.Returns ?? []).Amount);
        return id;
    }

    [Fact]
    public void MF317_a_later_month_reversal_is_a_correction_and_its_months_settlement_returns_the_original_reduction()
    {
        // [SCENARIO] MF317
        var (g, reversal, before) = Mf317Steps();
        var h = g.H;

        // December's hours (125) and settlement are untouched.
        var december = HoursRow(h, Dec1)!;
        Assert.Equal(125m, december.Orders.Sum(o => o.Hours));
        Assert.Equal(65m, december.Orders.Where(o => o.OrderNo == g.Mo91).Sum(o => o.Hours));
        Assert.Empty(december.Corrections ?? []);
        Assert.Equal((125m, 1), (SettlementState(h, Dec1)!.Hours, SettlementState(h, Dec1)!.Count));
        Assert.Empty(OverheadBlockers(h, Dec1));

        // January has no hours but a correction (MO-91, 2026-12, 10 h), and so needs a settlement.
        var january = HoursRow(h, Jan1);
        Assert.True(january is not null, "January has no hours row for the correction.");
        Assert.Equal(0m, january.Orders.Sum(o => o.Hours));
        var correction = Assert.Single(january.Corrections ?? []);
        // The sign of a correction's hours and amount is not fixed by the spec (see the test report); its size is.
        Assert.Equal((g.Mo91, Dec1, 10m, 200.00m), (correction.OrderNo, correction.OriginalPeriod, Math.Abs(correction.Hours), Math.Abs(correction.Amount)));
        AssertBlocked(h, Jan1);

        var attempts = h.SettleEndedPeriods(Feb1);

        var id = AssertJanuaryReturn40(g, attempts);
        // MO-91's correction costs 160.00 = 10 h at December's effective 16.00 (reversal +200.00, return −40.00 on 4430).
        Assert.Equal(160.00m, NetOf(reversal, OverheadAbsorption).Sum(l => l.Amount) + NetOfCommand(h, id).Where(l => l.Account == OverheadAbsorption).Sum(l => l.Amount));
        // Nothing was posted into December, and December was not settled again.
        Assert.DoesNotContain(h.Kernel.Journal, e => e.Sequence > before && e.Entry.PostingDate < Jan1);
        Assert.Single(FixedSettlements(h, Dec1));
        Assert.Single(FixedSettlements(h, Jan1));
        Assert.Empty(OverheadBlockers(h, Jan1));
    }

    // --- MF318 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF318_the_correction_is_not_the_months_hours_the_excess_is_split_over_the_own_hours_and_the_return_posts_with_it()
    {
        // [SCENARIO] MF318
        var (g, _, before) = Mf317Steps(january: 600.00m);
        var h = g.H;
        var mo92 = KOrder(h, 9m, Jan(6), 50m);

        var attempts = h.SettleEndedPeriods(Feb1);

        Assert.NotEmpty(attempts);
        var id = FixedId(Jan1, 50m, 600m, 0);
        var settled = AssertFixedSettlement(h, attempts[0], id, Jan1, 600.00m);
        // H 50: A = min(1,000.00, 600.00 × 50 / 100) = 300.00; excess 700.00, all MO-92's.
        Assert.Equal((50m, 100m, 300.00m, 700.00m), (settled.Hours, settled.NormalCapacityHours, settled.Absorbed, settled.Excess));
        Assert.Equal(new[] { (mo92, 700.00m) }, NonZeroReductions(settled));
        var returned = Assert.Single(ReturnsOf(settled));
        Assert.Equal((g.Mo91, Dec1, 40.00m), (returned.OrderNo, returned.OriginalPeriod, returned.Amount));
        AssertEntry(h, id, Jan(31), [(mo92, -700.00m), (g.Mo91, 40.00m)], 660.00m);
        Assert.DoesNotContain(h.Kernel.Journal, e => e.Sequence > before && e.Entry.PostingDate < Jan1);
        Assert.Empty(OverheadBlockers(h, Jan1));
    }

    // --- MF319 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF319_a_full_later_month_reversal_returns_the_whole_reduction_and_the_order_nets_to_zero()
    {
        // [SCENARIO] MF319
        var g = Mf305AfterPass();
        var h = g.H;
        var before = LastSequence(h.Kernel);

        // 5 Jan: all 65 h of MO-91's December CNC time reversed (its two postings).
        var reversals = new[] { g.Mo91Main, g.Mo91Ten }.Select(doc => h.Run(ReversePosting(doc, Jan(5)))).ToArray();

        Assert.All(reversals.SelectMany(r => r.JournalEntries), e => Assert.Equal(Jan(5), e.PostingDate));
        Assert.Equal(1300.00m, reversals.Sum(r => NetOf(r, OverheadAbsorption).Sum(l => l.Amount)));

        var attempts = h.SettleEndedPeriods(Feb1);

        // January has no 4300 postings: F_actual 0.00.
        Assert.NotEmpty(attempts);
        var id = FixedId(Jan1, 0m, 0m, 0);
        var settled = AssertFixedSettlement(h, attempts[0], id, Jan1, 0m);
        Assert.Equal((0m, 0.00m, 0.00m), (settled.Hours, settled.Absorbed, settled.Excess));
        var returned = Assert.Single(ReturnsOf(settled));
        Assert.Equal((g.Mo91, Dec1, 65m, 260.00m), (returned.OrderNo, returned.OriginalPeriod, returned.CorrectedHours, returned.Amount));
        AssertEntry(h, id, Jan(31), [(g.Mo91, 260.00m)], -260.00m);

        // MO-91's fixed overhead over both months nets to 0.00 (1,300.00 − 260.00 − 1,300.00 + 260.00): its WIP is empty.
        Assert.Equal(0m, WipOf(h.Kernel, g.Mo91));
        Assert.Equal(0m, SettlementWipOf(h, g.Mo91));
        // December's ledger still carries exactly 2,000.00; what remains is MO-90's 1,200.00 − 240.00.
        Assert.Equal(-2000.00m, AbsorptionDated(h, Nov1, Dec(31)));
        Assert.Equal(-960.00m, Balance(h.Kernel, OverheadAbsorption));
        Assert.DoesNotContain(h.Kernel.Journal, e => e.Sequence > before && e.Entry.PostingDate < Jan1);
        Assert.Single(FixedSettlements(h, Dec1));
    }

    // --- MF320 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF320_with_December_hard_closed_the_correction_posts_only_in_January_and_nothing_is_sent_for_December()
    {
        // [SCENARIO] MF320
        var (g, _, before) = Mf317Steps(closeDecember: true);
        var h = g.H;
        var commands = FixedCommands(h).Length;

        var attempts = h.SettleEndedPeriods(Feb1);

        AssertJanuaryReturn40(g, attempts);
        // Nothing sent for December: no attempt, no error.
        Assert.All(attempts, a => Assert.Null(a.Error));
        Assert.Equal(commands + 1, FixedCommands(h).Length);
        Assert.Single(FixedCommands(h), c => c.Period == Dec1);
        Assert.Single(FixedSettlements(h, Dec1));
        // No entry since the close is dated in a closed period (on or before 31 Dec).
        Assert.DoesNotContain(h.Kernel.Journal, e => e.Sequence > before && e.Entry.PostingDate <= Dec(31));
        Assert.All(h.Kernel.Journal.Where(e => e.Sequence > before), e => Assert.Equal(Jan1, PeriodOf(e.Entry.PostingDate)));
    }

    // --- MF321 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF321_a_later_resettlement_of_the_original_month_makes_the_correction_month_unsettled_and_only_the_difference_posts()
    {
        // [SCENARIO] MF321
        var (g, _, _) = Mf317Steps();
        var h = g.H;
        var first = AssertJanuaryReturn40(g, h.SettleEndedPeriods(Feb1));
        Assert.Empty(OverheadBlockers(h, Jan1));

        // A 4300 posting of −200.00 dated 31 Dec; the workers settle December again at 1,800.00 (decision 83, MF248).
        h.Run(Expense(Dec(31), -200.00m));

        var december = FixedSettlements(h, Dec1);
        Assert.Equal(2, december.Length);
        Assert.Equal((1800.00m, 700.00m), (december[^1].ActualFixedOverhead, december[^1].Excess));
        Assert.Equal(new[] { (g.Mo90, 336.00m), (g.Mo91, 364.00m) }, NonZeroReductions(december[^1]));
        // January is unsettled: its return is now round(364.00 × 10 / 65) = 56.00.
        AssertBlocked(h, Jan1);
        var before = LastSequence(h.Kernel);

        var attempts = h.SettleEndedPeriods(Feb(2));

        var id = FixedId(Jan1, 0m, 1500m, 1);
        Assert.NotEqual(first, id);
        var attempt = Assert.Single(attempts, a => a.CommandId == id);
        var settled = AssertFixedSettlement(h, attempt, id, Jan1, 1500.00m);
        var returned = Assert.Single(ReturnsOf(settled));
        Assert.Equal((g.Mo91, Dec1, 56.00m), (returned.OrderNo, returned.OriginalPeriod, returned.Amount));
        // Only the difference posts, dated 31 Jan.
        AssertEntry(h, id, Jan(31), [(g.Mo91, 16.00m)], -16.00m);
        Assert.Equal(2, FixedSettlements(h, Jan1).Length);
        Assert.DoesNotContain(h.Kernel.Journal, e => e.Sequence > before && e.Entry.PostingDate < Jan1);
        Assert.Empty(OverheadBlockers(h, Jan1));
    }

    // --- MF322 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF322_a_negative_F_actual_is_refused_on_every_pass_and_the_month_stays_blocked_until_its_postings_are_fixed()
    {
        // [SCENARIO] MF322
        var g = Mf305Givens(actual: -50.00m);
        var h = g.H;
        var journal = h.Kernel.Journal.Count;
        var log = h.Kernel.Log.Count;
        var refusedId = FixedId(Dec1, 125m, -50m, 0);

        for (var pass = 0; pass < 2; pass++)
        {
            var attempt = Assert.Single(h.SettleEndedPeriods(Jan1));
            Assert.Equal((Company, refusedId, CostBatchOutcome.Refused), (attempt.Company, attempt.CommandId, attempt.Outcome));
            Assert.Equal((ActualInvalid, "actualFixedOverhead"), (attempt.Error?.Code, attempt.Error?.Field));
            Assert.Equal(journal, h.Kernel.Journal.Count);
            Assert.Equal(log, h.Kernel.Log.Count);
        }

        Assert.Empty(FixedSettlements(h, Dec1));
        Assert.Null(SettlementState(h, Dec1));

        h.Run(new ClosePeriod(Id(), Nov1));
        var close = h.Refuse(new ClosePeriod(Id(), Dec1));
        var blocker = Assert.Single(close.Errors, e => e.Code == OverheadUnsettled);
        Assert.Equal((OhCnc, "2026-12"), (Arg(blocker, "rule"), Arg(blocker, "period")));

        // A 4300 posting of 2,050.00 dated 31 Dec: F_actual 2,000.00; the pass settles as MF305.
        h.Run(Expense(Dec(31), 2050.00m));
        var attempts = h.SettleEndedPeriods(Jan(2));

        Assert.NotEmpty(attempts);
        var id = FixedId(Dec1, 125m, 2000m, 0);
        var settled = AssertFixedSettlement(h, attempts[0], id, Dec1, 2000.00m);
        Assert.Equal((125m, 2000.00m, 500.00m), (settled.Hours, settled.Absorbed, settled.Excess));
        Assert.Equal(new[] { (g.Mo90, 240.00m), (g.Mo91, 260.00m) }, NonZeroReductions(settled));
        AssertEntry(h, id, Dec(31), [(g.Mo90, -240.00m), (g.Mo91, -260.00m)], 500.00m);
        Assert.Single(FixedSettlements(h, Dec1));
        Assert.Empty(OverheadBlockers(h, Dec1));
    }

    [Fact]
    public void MF322_a_persons_settlement_with_a_negative_F_actual_is_refused_on_the_field()
    {
        // [SCENARIO] MF322 (decision 97: F_actual below 0 stays refused, field actualFixedOverhead, whoever sends it)
        var g = Mf305Givens(actual: -50.00m);

        var refused = g.H.Refuse(Settle(Dec1, -50.00m));

        var error = Error(refused, ActualInvalid);
        Assert.Equal("actualFixedOverhead", error.Field);
        Assert.Empty(FixedSettlements(g.H, Dec1));
    }

    // --- MF323 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF323_the_pass_skips_a_hard_closed_month_with_unsettled_hours_without_an_attempt_or_an_error()
    {
        // [SCENARIO] MF323
        // November's 3.5 CNC h (MF242's MP-2) on an actual-cost K order, so that no standard order's November variances (a
        // separate pass, #597) take part.
        var h = NewHarness([FixedOhCnc(), .. KWithCnc()]);
        KOrder(h, 5m, Nov(5), 3.5m);
        var (mo90, mo91) = December(h);
        // November hard-closed with OH-CNC's 3.5 h never settled, as a close before the rule became fixed would leave it.
        h.Kernel.Seed(Periods.Calendar(Company), new PeriodClosed(Nov1));
        h.Quiesce();
        Assert.NotNull(HoursRow(h, Nov1));
        Assert.Null(SettlementState(h, Nov1));
        var before = LastSequence(h.Kernel);

        var attempts = h.SettleEndedPeriods(Jan1);

        // No attempt for OH-CNC 2026-11 and no error.
        Assert.DoesNotContain(attempts, a => a.CommandId == FixedId(Nov1, 3.5m, 0m, 0));
        Assert.All(attempts, a => Assert.True(a.Error is null, $"The pass returned {a.Error?.Code} for {a.OrderNo} ({a.CommandId}, {a.Outcome})."));
        Assert.DoesNotContain(FixedCommands(h), c => c.Period == Nov1);
        Assert.Empty(FixedSettlements(h, Nov1));
        // December is settled as MF305.
        var id = FixedId(Dec1, 125m, 2000m, 0);
        var attempt = Assert.Single(attempts, a => a.CommandId == id);
        var settled = AssertFixedSettlement(h, attempt, id, Dec1, 2000.00m);
        Assert.Equal((125m, 2000.00m, 500.00m), (settled.Hours, settled.Absorbed, settled.Excess));
        AssertEntry(h, id, Dec(31), [(mo90, -240.00m), (mo91, -260.00m)], 500.00m);
        // Nothing is dated in November (the closed period).
        Assert.DoesNotContain(h.Kernel.Journal, e => e.Sequence > before && e.Entry.PostingDate < Dec1);
    }

    // --- MF324 --------------------------------------------------------------------------------------------------------------

    /// <summary>A harness whose catalog also holds the legacy-row test module; G-STOCK, OH-CNC `fixed` and K's CNC routing.</summary>
    private static ManufacturingHarness LegacyHarness()
    {
        var h = new ManufacturingHarness(ClockedKernel(Givens(), [.. TestModules(), new LegacyFixedOverheadHoursModule()]), Company);
        foreach (var command in GStockM2().Concat([FixedOhCnc(), .. KWithCnc()]))
        {
            h.Run(command);
        }

        return h;
    }

    [Fact]
    public void MF324_a_row_written_under_the_old_rule_counts_an_order_below_zero_as_zero_hours()
    {
        // [SCENARIO] MF324
        var h = LegacyHarness();
        var mo91 = KOrder(h, 12m, Dec(6), 65m);
        var mo92 = KOrder(h, 9m, Jan(6), 50m);
        h.Run(new SaveLegacyFixedOverheadHoursRow(Id(), new FixedOverheadHoursRow(OhCnc, Jan1, Rate, [new(mo91, -10m, -200.00m), new(mo92, 50m, 1000.00m)])));

        var result = h.Run(Settle(Jan1, 600.00m));

        var settled = Assert.Single(Emitted<FixedOverheadSettled>(result));
        // H counts MO-92 only: A = min(1,000.00, 600.00 × 50 / 100) = 300.00, excess 700.00, all MO-92's.
        Assert.Equal((50m, 300.00m, 700.00m), (settled.Hours, settled.Absorbed, settled.Excess));
        Assert.Equal(new[] { (mo92, 700.00m) }, NonZeroReductions(settled));
        Assert.Empty(ReturnsOf(settled));
        Assert.Equal((-700.00m, 0m), (WipLine(result, mo92), WipLine(result, mo91)));
        Assert.Equal(Sorted([L(Wip, -700.00m), L(OverheadAbsorption, 700.00m)]), NetOf(result));
        Assert.All(result.JournalEntries, e => Assert.Equal(Jan(31), e.PostingDate));

        // With MO-92 absent (only MO-91 −10 h): it commits with excess 0.00 and posts nothing.
        var other = LegacyHarness();
        var o91 = KOrder(other, 12m, Dec(6), 65m);
        other.Run(new SaveLegacyFixedOverheadHoursRow(Id(), new FixedOverheadHoursRow(OhCnc, Jan1, Rate, [new(o91, -10m, -200.00m)])));
        var journal = other.Kernel.Journal.Count;

        var alone = other.Run(Settle(Jan1, 600.00m));

        var nothing = Assert.Single(Emitted<FixedOverheadSettled>(alone));
        Assert.Equal((0m, 0.00m, 0.00m), (nothing.Hours, nothing.Absorbed, nothing.Excess));
        Assert.Empty(NonZeroReductions(nothing));
        Assert.Empty(ReturnsOf(nothing));
        Assert.Empty(alone.JournalEntries);
        Assert.Equal(journal, other.Kernel.Journal.Count);
    }

    // --- MF326 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF326_returns_over_several_reversal_months_are_cumulative_so_cents_never_drift()
    {
        // [SCENARIO] MF326
        var h = NewHarness([FixedOhCnc(), .. KWithCnc()]);
        var mo91 = OrderNo(h.Run(CreateOrder(K, 12m, Dec(6))));
        h.Run(Release(mo91, Dec(6)));
        var hours = Enumerable.Range(0, 3).Select(_ => PostingNo(h.Run(Time(mo91, Dec(6), Op(10, 1m))))).ToArray();
        // December's settlement, given as its event: MO-91 3 h, reduction 100.00.
        h.Kernel.Seed(
            ProductionStreamsM2.FixedOverhead(Company, OhCnc, Dec1),
            new FixedOverheadSettled(OhCnc, Dec1, 3m, 100m, 0m, 0m, 100.00m, null, [new FixedOverheadReduction(mo91, 3m, 100.00m)]));
        h.Quiesce();
        Assert.Empty(OverheadBlockers(h, Dec1));

        (DateOnly Month, DateOnly Pass, decimal Return)[] steps =
        [
            (Jan1, Feb1, 33.33m), // round(100 × 1 / 3)
            (Feb1, Mar(1), 33.34m), // round(100 × 2 / 3) − 33.33
            (Mar(1), Apr(1), 33.33m), // 100.00 − 66.67
        ];
        var total = 0m;
        for (var i = 0; i < steps.Length; i++)
        {
            var (month, pass, expected) = steps[i];
            h.Run(ReversePosting(hours[i], month.AddDays(9)));

            var attempts = h.SettleEndedPeriods(pass);

            Assert.NotEmpty(attempts);
            var id = FixedId(month, 0m, 0m, 0);
            var settled = AssertFixedSettlement(h, attempts[0], id, month, 0m);
            var returned = Assert.Single(ReturnsOf(settled));
            Assert.Equal((mo91, Dec1, expected), (returned.OrderNo, returned.OriginalPeriod, returned.Amount));
            AssertEntry(h, id, LastDayOf(month), [(mo91, expected)], -expected);
            total += returned.Amount;

            // The earlier months stay settled: one settlement each, none sent again.
            foreach (var (earlier, _, _) in steps.Take(i + 1))
            {
                Assert.Single(FixedSettlements(h, earlier));
                Assert.Empty(OverheadBlockers(h, earlier));
            }
        }

        Assert.Equal(100.00m, total);
        Assert.Equal(100.00m, SettlementWipOf(h, mo91));
        Assert.Single(FixedSettlements(h, Dec1));
    }

    // --- MF327 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF327_a_month_with_only_corrections_whose_returns_are_zero_needs_no_settlement()
    {
        // [SCENARIO] MF327
        // MF242's November (3.5 CNC h, F_actual 2,000.00, A 70.00 = what was absorbed, no reduction), posted as 2.5 h + 1 h
        // on a K order so that 1 h can be reversed on its own.
        var h = NewHarness([FixedOhCnc(), .. KWithCnc()]);
        var order = OrderNo(h.Run(CreateOrder(K, 10m, Nov(5))));
        h.Run(Release(order, Nov(5)));
        h.Run(Time(order, Nov(5), Op(10, 2.5m)));
        var one = PostingNo(h.Run(Time(order, Nov(5), Op(10, 1m))));
        h.Run(Expense(Nov(15), 2000.00m));
        var november = Assert.Single(Emitted<FixedOverheadSettled>(h.Run(Settle(Nov1, 2000.00m))));
        Assert.Equal((3.5m, 70.00m, 0m), (november.Hours, november.Absorbed, november.Excess));

        h.Run(ReversePosting(one, Jan(5)));
        var correction = Assert.Single(HoursRow(h, Jan1)?.Corrections ?? []);
        Assert.Equal((order, Nov1, 1m), (correction.OrderNo, correction.OriginalPeriod, Math.Abs(correction.Hours)));

        var attempts = h.SettleEndedPeriods(Feb1);

        // The return is 0.00: no settlement is needed or sent, and the close reports no production.overhead-unsettled.
        Assert.All(attempts, a => Assert.Null(a.Error));
        Assert.DoesNotContain(FixedCommands(h), c => c.Period == Jan1);
        Assert.Empty(FixedSettlements(h, Jan1));
        Assert.Empty(OverheadBlockers(h, Jan1));
        Assert.Single(FixedSettlements(h, Nov1));
    }

    // --- MF328 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF328_returns_are_slices_of_one_cumulative_curve_so_the_order_months_are_settled_in_does_not_matter()
    {
        // [SCENARIO] MF328
        // MF305 after its pass, with MO-91's 65 h posted as 45 h + 10 h + 10 h on 6 Dec.
        var g = Mf305AfterPass(threeParts: true);
        var h = g.H;
        h.Run(Expense(Jan(3), -50.00m));
        h.Run(ReversePosting(g.Mo91Ten, Jan(5)));
        h.Run(Expense(Feb(3), 500.00m));
        h.Run(ReversePosting(g.Mo91Ten2!, Feb(5)));

        var first = h.SettleEndedPeriods(Mar(1));

        // January is refused (F_actual −50.00) ...
        var refusedId = FixedId(Jan1, 0m, -50m, 0);
        var refused = Assert.Single(first, a => a.CommandId == refusedId);
        Assert.Equal((CostBatchOutcome.Refused, ActualInvalid), (refused.Outcome, refused.Error?.Code));
        Assert.Empty(FixedSettlements(h, Jan1));
        // ... and February settles first: round(260 × 20 / 65) − round(260 × 10 / 65) = 80.00 − 40.00 = 40.00, not 80.00.
        var februaryId = FixedId(Feb1, 0m, 500m, 0);
        var february = AssertFixedSettlement(h, Assert.Single(first, a => a.CommandId == februaryId), februaryId, Feb1, 500.00m);
        var februaryReturn = Assert.Single(ReturnsOf(february));
        Assert.Equal((g.Mo91, Dec1, 10m, 40.00m), (februaryReturn.OrderNo, februaryReturn.OriginalPeriod, februaryReturn.CorrectedHours, februaryReturn.Amount));
        AssertEntry(h, februaryId, Feb(28), [(g.Mo91, 40.00m)], -40.00m);
        Assert.All(first.Where(a => a.CommandId != refusedId), a => Assert.Null(a.Error));

        // A 4300 posting of 1,550.00 dated 31 Jan: January's F_actual is 1,500.00; the next pass settles January.
        h.Run(Expense(Jan(31), 1550.00m));
        var second = h.SettleEndedPeriods(Mar(2));

        var januaryId = FixedId(Jan1, 0m, 1500m, 0);
        var january = AssertFixedSettlement(h, Assert.Single(second, a => a.CommandId == januaryId), januaryId, Jan1, 1500.00m);
        var januaryReturn = Assert.Single(ReturnsOf(january));
        Assert.Equal((g.Mo91, Dec1, 10m, 40.00m), (januaryReturn.OrderNo, januaryReturn.OriginalPeriod, januaryReturn.CorrectedHours, januaryReturn.Amount));
        AssertEntry(h, januaryId, Jan(31), [(g.Mo91, 40.00m)], -40.00m);
        Assert.All(second, a => Assert.Null(a.Error));

        // February is not settled again; returned in all 80.00 (December's 260.00 for 20 of MO-91's 65 h).
        Assert.Single(FixedSettlements(h, Feb1));
        Assert.Single(FixedSettlements(h, Jan1));
        Assert.Empty(OverheadBlockers(h, Jan1));
        Assert.Empty(OverheadBlockers(h, Feb1));
        Assert.Equal(80.00m, new[] { Jan1, Feb1 }.Sum(m => SettlementState(h, m)!.Returns!.Sum(r => r.Amount)));
        Assert.Equal(-260.00m + 80.00m, SettlementWipOf(h, g.Mo91));
    }

    // --- MF329 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF329_a_month_whose_rule_version_is_variable_is_still_settled_for_its_returns()
    {
        // [SCENARIO] MF329
        var g = Mf305AfterPass();
        var h = g.H;
        // OH-CNC gets a `variable` version valid from 1 Jan (same rate, no normal capacity, no expense accounts).
        h.Run(new SetOverheadRule(Id(), OhCnc, Jan1, OverheadBasis.WorkCenterHour, 20.00m, OverheadAbsorption, WorkCenterCode: Cnc));
        h.Run(Expense(Jan(3), 1500.00m));
        var before = LastSequence(h.Kernel);
        var reversal = h.Run(ReversePosting(g.Mo91Ten, Jan(5)));
        // The reversal still takes December's fixed hours off at December's rate.
        Assert.Equal(Sorted([L(OverheadAbsorption, 200.00m)]), NetOf(reversal, OverheadAbsorption));

        var attempts = h.SettleEndedPeriods(Feb1);

        // January is settled for its return only (H 0): CA 31 Jan 1520 +40.00 (MO-91), 4430 −40.00.
        Assert.All(attempts, a => Assert.Null(a.Error));
        var recorded = Assert.Single(h.Kernel.Log, e => e.Event is FixedOverheadSettled s && s.RuleCode == OhCnc && s.Period == Jan1);
        var settled = (FixedOverheadSettled)recorded.Event;
        Assert.Contains(attempts, a => a.CommandId == recorded.CommandId && a.Outcome == CostBatchOutcome.Committed);
        Assert.Equal((0m, 0.00m), (settled.Hours, settled.Excess));
        Assert.Empty(NonZeroReductions(settled));
        var returned = Assert.Single(ReturnsOf(settled));
        Assert.Equal((g.Mo91, Dec1, 10m, 40.00m), (returned.OrderNo, returned.OriginalPeriod, returned.CorrectedHours, returned.Amount));
        AssertEntry(h, recorded.CommandId, Jan(31), [(g.Mo91, 40.00m)], -40.00m);
        Assert.DoesNotContain(h.Kernel.Journal, e => e.Sequence > before && e.Entry.PostingDate < Jan1);
        Assert.Single(FixedSettlements(h, Dec1));
        Assert.Empty(OverheadBlockers(h, Jan1));
    }

    // --- MF330 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF330_a_settlement_whose_WIP_changes_cancel_still_posts_the_absorption_lines_and_is_period_checked()
    {
        // [SCENARIO] MF330
        // Numbers (the scenario leaves them to the test): OH-CNC gets a `fixed` version from 1 Jan at the same 20.00 and N 100 h,
        // absorbed on 4431. January: MO-91 10 own CNC h (6 Jan), F_actual 1,600.00. H 10 ≤ N: A = min(200.00, 1,600.00 × 10 / 100)
        // = 160.00, excess 40.00, all MO-91's. MO-91's December correction (10 h reversed on 5 Jan) returns
        // round(260.00 × 10 / 65) = 40.00. So MO-91's WIP gets −40.00 and +40.00 (cancel); the reduction credits January's
        // 4431 and the return debits December's 4430.
        const string JanuaryAbsorption = "4431";
        var g = Mf305AfterPass(closeDecember: true);
        var h = g.H;
        h.Run(Account(JanuaryAbsorption, "Kapitaliseeritud püsiüldkulud 2027"));
        h.Run(new SetOverheadRule(Id(), OhCnc, Jan1, OverheadBasis.WorkCenterHour, 20.00m, JanuaryAbsorption, WorkCenterCode: Cnc).AsFixed(100m, [Depreciation]));
        h.Run(Expense(Jan(3), 1600.00m));
        var reversal = h.Run(ReversePosting(g.Mo91Ten, Jan(5)));
        // The reversal takes December's hours off December's absorption account.
        Assert.Equal(Sorted([L(OverheadAbsorption, 200.00m)]), NetOf(reversal, OverheadAbsorption, JanuaryAbsorption));
        h.Run(Time(g.Mo91, Jan(6), Op(10, 10m)));
        h.Run(new SoftClosePeriod(Id(), Jan1, ["production.adjust-cost"]));
        var journal = h.Kernel.Journal.Count;
        var log = h.Kernel.Log.Count;
        var id = FixedId(Jan1, 10m, 1600m, 0);

        // January soft-closed: PeriodNotOpen, nothing posted.
        var refused = Assert.Single(h.SettleEndedPeriods(Feb1), a => a.CommandId == id);
        Assert.Equal((Company, CostBatchOutcome.PeriodNotOpen), (refused.Company, refused.Outcome));
        Assert.Equal(PeriodErrorCodes.SoftClosed, refused.Error?.Code);
        Assert.Equal(journal, h.Kernel.Journal.Count);
        Assert.Equal(log, h.Kernel.Log.Count);
        Assert.Empty(FixedSettlements(h, Jan1));

        h.Run(new ReopenPeriod(Id(), Jan1));
        var attempts = h.SettleEndedPeriods(Feb1);

        var settled = AssertFixedSettlement(h, Assert.Single(attempts, a => a.CommandId == id), id, Jan1, 1600.00m);
        Assert.Equal((10m, 160.00m, 40.00m), (settled.Hours, settled.Absorbed, settled.Excess));
        Assert.Equal(new[] { (g.Mo91, 40.00m) }, NonZeroReductions(settled));
        var returned = Assert.Single(ReturnsOf(settled));
        Assert.Equal((g.Mo91, Dec1, 10m, 40.00m), (returned.OrderNo, returned.OriginalPeriod, returned.CorrectedHours, returned.Amount));

        // One CA entry dated 31 Jan with a CA number: 4431 +40.00, 4430 −40.00, no WIP line.
        var entry = Assert.Single(EntriesOf(h, id));
        Assert.Equal(Jan(31), entry.Entry.PostingDate);
        Assert.StartsWith("CA-", entry.Entry.DocumentNo, StringComparison.Ordinal);
        Assert.Equal(settled.DocumentNo, entry.Entry.DocumentNo);
        Assert.DoesNotContain(entry.Entry.Lines, l => l.Account == Wip);
        Assert.Equal(Sorted([L(JanuaryAbsorption, 40.00m), L(OverheadAbsorption, -40.00m)]), NetOfCommand(h, id));
        Assert.Empty(OverheadBlockers(h, Jan1));
    }

    // --- MF325 (property) ---------------------------------------------------------------------------------------------------

    private enum CorrectionStep
    {
        Time,
        Reverse,
        Expense,
        RefuseMonth,
        SoftCloseDecember,
    }

    private static readonly DateOnly[] PropertyMonths = [Dec1, Jan1, Feb1, Mar(1)];

    /// <summary>
    /// A history of OH-CNC (`fixed`, N 100 h) over December to March: two K orders released 1 Dec (few, so that one order often has several postings of one month reversed in different months); CNC time postings,
    /// reversals dated the step's day (so of the same month or a later one), 4300 postings (some dated the previous
    /// month's last day), postings that make the current month's F_actual −50.00 (its settlement is refused until the end),
    /// and a soft close of December from January on (its settlement is <c>PeriodNotOpen</c> until the end), entered on days
    /// apart by the gaps. The pass runs on the first day of each month before the steps dated on or after it, so later
    /// months are often settled before earlier ones. At the end December is reopened, every negative month gets a
    /// posting that makes its F_actual 100.00, and the pass runs until nothing is left. The model keeps each month's own
    /// hours per order, the corrected hours per (reversal month, order, original month) and the 4300 postings per month.
    /// </summary>
    private sealed class CorrectionHistory
    {
        private static readonly string[] Expected = [ActualInvalid, PeriodErrorCodes.SoftClosed];

        private readonly List<(string Doc, string Order, DateOnly Date, decimal Hours, bool Reversed)> _postings = [];
        private DateOnly _nextPass = Jan1;
        private bool _decemberSoftClosed;

        public CorrectionHistory()
        {
            H = NewHarness([FixedOhCnc(), .. KWithCnc()]);
            Orders = [.. Enumerable.Range(0, 2).Select(_ =>
            {
                var order = OrderNo(H.Run(CreateOrder(K, 10m, Dec(1))));
                H.Run(Release(order, Dec(1)));
                return order;
            })];
        }

        public ManufacturingHarness H { get; }

        public string[] Orders { get; }

        public DateOnly Day { get; private set; } = Dec(2);

        /// <summary>Own hours per (month, order): postings of the month net of the month's own reversals.</summary>
        public Dictionary<(DateOnly Month, string Order), decimal> Own { get; } = [];

        /// <summary>Corrected hours per (reversal month, order, original month).</summary>
        public Dictionary<(DateOnly Month, string Order, DateOnly Original), decimal> Corrected { get; } = [];

        /// <summary>The 4300 postings per month (the model of F_actual).</summary>
        public Dictionary<DateOnly, decimal> Expenses { get; } = [];

        public void Advance(int gap)
        {
            var next = Day.AddDays(gap);
            Day = next > Mar(31) ? Mar(31) : next;
            PassUntil(Day);
        }

        public void PassUntil(DateOnly day)
        {
            for (; _nextPass <= day; _nextPass = _nextPass.AddMonths(1))
            {
                var attempts = H.SettleEndedPeriods(_nextPass);
                Assert.All(attempts, a => Assert.True(
                    a.Error is null || Expected.Contains(a.Error.Code),
                    $"The pass of {_nextPass} returned {a.Error?.Code} for {a.CommandId}."));

                // After every pass, each ended month the close does not list as unsettled holds the slices of the current
                // curves, even where an earlier month is still refused or soft-closed (so a later month settled first).
                foreach (var month in PropertyMonths.Where(m => m.AddMonths(1) <= _nextPass && OverheadBlockers(H, m).Length == 0))
                {
                    AssertSlices(this, month, $"after the pass of {_nextPass}");
                }
            }
        }

        /// <summary>Reopens December, makes every negative month's F_actual 100.00 and runs the pass until nothing commits.</summary>
        public void Finish()
        {
            PassUntil(Apr(1));
            if (_decemberSoftClosed)
            {
                H.Run(new ReopenPeriod(Id(), Dec1));
            }

            foreach (var month in Expenses.Where(e => e.Value < 0m).Select(e => e.Key).ToArray())
            {
                PostExpense(LastDayOf(month), 100.00m - Expenses[month]);
            }

            for (var day = 2; day <= 5; day++)
            {
                var attempts = H.SettleEndedPeriods(Apr(day));
                Assert.All(attempts, a => Assert.True(a.Error is null, $"The final pass of {Apr(day)} returned {a.Error?.Code} for {a.CommandId}."));
                if (!attempts.Any(a => a.Outcome == CostBatchOutcome.Committed))
                {
                    break;
                }
            }
        }

        private static void Add<TKey>(Dictionary<TKey, decimal> map, TKey key, decimal value)
            where TKey : notnull => map[key] = map.GetValueOrDefault(key) + value;

        private void PostExpense(DateOnly date, decimal amount)
        {
            if (amount == 0m)
            {
                return;
            }

            H.Run(Expense(date, amount));
            Add(Expenses, PeriodOf(date), amount);
        }

        public void Apply(CorrectionStep step, int amount, int orderIndex)
        {
            switch (step)
            {
                case CorrectionStep.Time:
                    var order = Orders[orderIndex];
                    var doc = PostingNo(H.Run(Time(order, Day, Op(10, amount))));
                    _postings.Add((doc, order, Day, amount, false));
                    Add(Own, (PeriodOf(Day), order), amount);
                    break;
                case CorrectionStep.Reverse:
                    var open = _postings.Select((p, i) => (p, i)).Where(x => !x.p.Reversed).ToArray();
                    if (open.Length > 0)
                    {
                        var (p, i) = open[amount % open.Length];
                        H.Run(ReversePosting(p.Doc, Day));
                        _postings[i] = p with { Reversed = true };
                        if (PeriodOf(Day) == PeriodOf(p.Date))
                        {
                            Add(Own, (PeriodOf(p.Date), p.Order), -p.Hours);
                        }
                        else
                        {
                            Add(Corrected, (PeriodOf(Day), p.Order, PeriodOf(p.Date)), p.Hours);
                        }
                    }

                    break;
                case CorrectionStep.Expense:
                    var previous = PeriodOf(Day).AddMonths(-1);
                    var backdate = amount % 3 == 0 && PeriodOf(Day) != Dec1 && !(previous == Dec1 && _decemberSoftClosed);
                    PostExpense(backdate ? PeriodOf(Day).AddDays(-1) : Day, amount * 25.00m);
                    break;
                case CorrectionStep.RefuseMonth:
                    PostExpense(Day, -50.00m - Expenses.GetValueOrDefault(PeriodOf(Day)));
                    break;
                case CorrectionStep.SoftCloseDecember when Day >= Jan1 && !_decemberSoftClosed:
                    H.Run(new ClosePeriod(Id(), Nov1));
                    H.Run(new SoftClosePeriod(Id(), Dec1, ["production.adjust-cost"]));
                    _decemberSoftClosed = true;
                    break;
            }
        }

        public decimal OwnHours(DateOnly month) => Own.Where(x => x.Key.Month == month).Sum(x => x.Value);

        public decimal CorrectedHours(DateOnly month) => Corrected.Where(x => x.Key.Month == month).Sum(x => x.Value);
    }

    private static Gen<(CorrectionStep Step, int Gap, int Amount, int Order)[]> CorrectionSteps =>
        Gen.Select(
            Gen.Frequency((6, Gen.Const(CorrectionStep.Time)), (5, Gen.Const(CorrectionStep.Reverse)), (3, Gen.Const(CorrectionStep.Expense)), (2, Gen.Const(CorrectionStep.RefuseMonth)), (1, Gen.Const(CorrectionStep.SoftCloseDecember))),
            Gen.Int[0, 15],
            Gen.Int[1, 40],
            Gen.Int[0, 1]).Array[8, 20];

    private static CorrectionHistory RunHistory((CorrectionStep Step, int Gap, int Amount, int Order)[] steps)
    {
        var history = new CorrectionHistory();
        foreach (var (step, gap, amount, order) in steps)
        {
            history.Advance(gap);
            history.Apply(step, amount, order);
        }

        history.Finish();
        return history;
    }

    /// <summary>The journal as text: date, document and lines per entry, in order (the command ids differ between runs).</summary>
    private static string JournalText(ManufacturingHarness h) =>
        string.Join(
            Environment.NewLine,
            h.Kernel.Journal.OrderBy(e => e.Sequence).Select(e =>
                $"{e.Entry.PostingDate:yyyy-MM-dd} {e.Entry.DocumentNo}: " + string.Join("; ", e.Entry.Lines.Select(l => $"{l.Ledger}/{l.Account} {l.Amount.Amount} {l.CostObject}"))));

    /// <summary>f(x) = round(R × min(x, h_o) / h_o): the cumulative return curve of an order's reduction R on h_o hours.</summary>
    private static decimal Curve(decimal reduction, decimal hours, decimal corrected) =>
        hours == 0m ? 0m : Round2(reduction * Math.Min(corrected, hours) / hours);

    /// <summary>
    /// Each return <paramref name="month"/>'s settlement recorded is f(C) − f(C_before) of its original month's current
    /// curve, and a correction with a non-zero slice has its return.
    /// </summary>
    private static void AssertSlices(CorrectionHistory history, DateOnly month, string when)
    {
        var h = history.H;
        var state = SettlementState(h, month);
        foreach (var ((_, order, original), hours) in history.Corrected.Where(x => x.Key.Month == month))
        {
            var reduction = SettlementState(h, original)?.Reductions.SingleOrDefault(r => r.OrderNo == order);
            var before = history.Corrected.Where(x => x.Key.Order == order && x.Key.Original == original && x.Key.Month < month).Sum(x => x.Value);
            var slice = Curve(reduction?.Amount ?? 0m, reduction?.Hours ?? 0m, before + hours) - Curve(reduction?.Amount ?? 0m, reduction?.Hours ?? 0m, before);
            var recorded = state?.Returns?.Where(r => r.OrderNo == order && r.OriginalPeriod == original).Sum(r => r.Amount) ?? 0m;
            Assert.True(slice == recorded, $"{when}: {month:yyyy-MM} returns {recorded} to {order} for {original:yyyy-MM}, expected {slice} (C_before {before} h, C {before + hours} h, R {reduction?.Amount}, h_o {reduction?.Hours}).");
        }
    }

    /// <summary>MF325's checks on the history of <paramref name="steps"/>, after the last pass.</summary>
    private static void AssertHistory((CorrectionStep Step, int Gap, int Amount, int Order)[] steps)
    {
        var history = RunHistory(steps);
        var h = history.H;

        // No entry of a settlement is dated outside the month it settles.
        foreach (var recorded in h.Kernel.Log.Where(e => e.Event is FixedOverheadSettled))
        {
            var settled = (FixedOverheadSettled)recorded.Event;
            Assert.All(EntriesOf(h, recorded.CommandId), e => Assert.Equal(LastDayOf(settled.Period), e.Entry.PostingDate));
        }

        foreach (var month in PropertyMonths)
        {
            // Every ended month is settled on its current inputs, F_actual included.
            Assert.True(OverheadBlockers(h, month).Length == 0, $"{month:yyyy-MM} reports production.overhead-unsettled after the last pass.");
            var state = SettlementState(h, month);
            if (state is not null)
            {
                Assert.Equal(history.Expenses.GetValueOrDefault(month), state.ActualFixedOverhead);
            }

            // Per month: absorbed at the rate − reductions + returns for that month's own corrections reconcile to the
            // month's postings on the absorption account (credits negative).
            var reductions = state?.Reductions.Sum(r => r.Amount) ?? 0m;
            var returns = state?.Returns?.Sum(r => r.Amount) ?? 0m;
            var expected = (-Rate * history.OwnHours(month)) + (Rate * history.CorrectedHours(month)) + reductions - returns;
            Assert.True(
                expected == AbsorptionDated(h, month, LastDayOf(month)),
                $"{month:yyyy-MM}: 4430 dated in the month is {AbsorptionDated(h, month, LastDayOf(month))}, expected {expected} (own {history.OwnHours(month)} h, corrected {history.CorrectedHours(month)} h, reductions {reductions}, returns {returns}).");

            // Each return is the slice f(C) − f(C_before) of its original month's curve, whatever order the months
            // were settled in (C_before counts the corrections of every earlier month, settled or not).
            AssertSlices(history, month, "at the end");

            // No order's fixed overhead of a month is below 0 across that month and its corrections.
            foreach (var order in history.Orders)
            {
                var own = history.Own.GetValueOrDefault((month, order));
                // The month's row holds the model's own hours per order, never below 0, and no correction as hours.
                Assert.Equal(own, HoursRow(h, month)?.Orders.Where(o => o.OrderNo == order).Sum(o => o.Hours) ?? 0m);
                var reduction = state?.Reductions.Where(r => r.OrderNo == order).Sum(r => r.Amount) ?? 0m;
                var corrected = history.Corrected.Where(x => x.Key.Order == order && x.Key.Original == month).Sum(x => x.Value);
                var returned = PropertyMonths.Where(m => m > month)
                    .Sum(m => SettlementState(h, m)?.Returns?.Where(r => r.OrderNo == order && r.OriginalPeriod == month).Sum(r => r.Amount) ?? 0m);
                var net = (Rate * own) - reduction - (Rate * corrected) + returned;
                Assert.True(net >= 0m, $"{order}'s fixed overhead of {month:yyyy-MM} is {net} (own {own} h, reduction {reduction}, corrected {corrected} h, returned {returned}).");
            }
        }

        foreach (var entry in h.Kernel.Journal)
        {
            Assert.Equal(0m, entry.Entry.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount));
        }

        // Replaying the same commands gives the same entries; replaying the log rebuilds the same state.
        Assert.Equal(JournalText(h), JournalText(RunHistory(steps).H));
        ReplayAssert.RebuildsIdenticalState(h.Kernel);
    }

    [Fact]
    public void MF325_property_corrections_post_in_their_own_month_reconcile_per_month_keep_every_order_at_or_above_zero_and_replay()
    {
        // [SCENARIO] MF325
        CorrectionSteps.Sample(
            AssertHistory,
            iter: 30,
            threads: 1,
            print: steps => string.Join(" ", steps.Select(s => $"{s.Step}+{s.Gap}:{s.Amount}@{s.Order}")));
    }

    [Fact]
    public void MF325_example_a_refused_month_between_two_corrections_of_one_original_month()
    {
        // [SCENARIO] MF325 (MF328's shape as a fixed history of the property): two 10 h postings of one order on 2 Dec,
        // December settled by the pass of 1 Jan with F_actual 0.00 (reduction 400.00 on 20 h); one posting reversed on
        // 1 Jan, January's F_actual made −50.00 (refused); the other reversed on 1 Feb. The pass of 1 Mar settles February
        // while January is still refused: February's return must be its own slice (200.00), not the whole curve so far.
        AssertHistory(
        [
            (CorrectionStep.Time, 0, 10, 0),
            (CorrectionStep.Time, 0, 10, 0),
            (CorrectionStep.Reverse, 30, 0, 0),
            (CorrectionStep.RefuseMonth, 0, 1, 0),
            (CorrectionStep.Reverse, 31, 0, 0),
        ]);
    }

    // --- #645: per-order staleness fingerprint -----------------------------------------------------------------------------

    [Fact]
    public void Issue645_moving_hours_between_orders_with_same_total_marks_month_stale_and_resettles_split()
    {
        // #645: December settled on MO-90 60 h (240.00) and MO-91 65 h (260.00), total 125 h.
        // Moving 10 h off MO-91 and onto MO-90 in December keeps total H = 125 h, yet must mark December
        // unsettled, allow re-settlement (not CostUpToDate), and reallocate excess to MO-90 280.00 / MO-91 220.00.
        var g = Mf305AfterPass();
        var h = g.H;

        h.Run(ReversePosting(g.Mo91Ten, Dec(20)));
        h.Run(Time(g.Mo90, Dec(21), Op(10, 10m)));

        Assert.Equal(125m, HoursRow(h, Dec1)!.Orders.Sum(o => o.Hours));
        AssertBlocked(h, Dec1);

        var attempts = h.SettleEndedPeriods(Jan(2));
        Assert.NotEmpty(attempts);
        var id = FixedId(Dec1, 125m, 2000m, 1);
        var settled = AssertFixedSettlement(h, attempts[0], id, Dec1, 2000.00m);
        Assert.Equal(new[] { (g.Mo90, 280.00m), (g.Mo91, 220.00m) }, NonZeroReductions(settled));
        Assert.Equal(-40.00m, WipOfCommand(h, id, g.Mo90));
        Assert.Equal(40.00m, WipOfCommand(h, id, g.Mo91));
        Assert.Empty(NetOfCommand(h, id));
        Assert.All(EntriesOf(h, id), e => Assert.Equal(Dec(31), e.Entry.PostingDate));
        Assert.Empty(OverheadBlockers(h, Dec1));

        // Settling again with no further change is refused CostUpToDate.
        var duplicate = h.Kernel.Execute(TestContexts.Default, CommandPlan.Of(new SettleFixedOverhead(Id(), OhCnc, Dec1, 2000.00m)));
        Assert.False(duplicate.Committed);
        Assert.Contains(duplicate.Errors, e => e.Code == ProductionErrors.CostUpToDate);
    }

    // --- #651: recorded absorption account and non-fixed undo consistency --------------------------------------------------

    [Fact]
    public void Issue651_returns_and_non_fixed_undos_use_originally_recorded_absorption_account()
    {
        // #651 part 1: December settled on 4430. A later backdated rule version changes December's absorption account
        // to 4439. Reversing 10 h of MO-91's December time in January must return 40.00 on 4430 (originally credited),
        // not 4439.
        var g = Mf305AfterPass();
        var h = g.H;
        const string altAbsorption = "4439";
        h.Run(new CreateAccount(Id(), altAbsorption, "Alt overhead absorption", AccountCategory.Expense));
        Assert.Equal(OverheadAbsorption, SettlementState(h, Dec1)!.AbsorptionAccount);

        h.Run(new SetOverheadRule(Id(), OhCnc, Dec(15), OverheadBasis.WorkCenterHour, Rate, altAbsorption, WorkCenterCode: Cnc)
            .AsFixed(100m, [Depreciation], null));

        h.Run(Expense(Jan(3), 1500.00m));
        h.Run(ReversePosting(g.Mo91Ten, Jan(5)));
        var janSettle = h.Run(new SettleFixedOverhead(Id(), OhCnc, Jan1, 1500.00m));
        var janLines = janSettle.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null).ToArray();
        Assert.Equal(-40.00m, janLines.Where(l => l.Account == OverheadAbsorption).Sum(l => l.Amount.Amount));
        Assert.Equal(0m, janLines.Where(l => l.Account == altAbsorption).Sum(l => l.Amount.Amount));

        // #651 part 2: Changing a settled month's rule version to non-fixed (Variable) without any returns in that month
        // must still allow settling it (not OverheadRuleNotFixed) and reverse the earlier reductions on 4430.
        var h2 = Mf305AfterPass().H;
        h2.Run(new CreateAccount(Id(), altAbsorption, "Alt overhead absorption", AccountCategory.Expense));
        h2.Run(new SetOverheadRule(Id(), OhCnc, Dec(15), OverheadBasis.WorkCenterHour, Rate, altAbsorption, WorkCenterCode: Cnc));
        AssertBlocked(h2, Dec1);

        var undo = h2.Run(new SettleFixedOverhead(Id(), OhCnc, Dec1, 0m));
        Assert.True(undo.Committed, string.Join("; ", undo.Errors.Select(e => e.Message)));
        var undoLines = undo.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null).ToArray();
        Assert.Equal(-500.00m, undoLines.Where(l => l.Account == OverheadAbsorption).Sum(l => l.Amount.Amount));
        Assert.Equal(0m, undoLines.Where(l => l.Account == altAbsorption).Sum(l => l.Amount.Amount));
        Assert.Empty(OverheadBlockers(h2, Dec1));
    }

    // --- #650: out-of-order period closes and reversal guard ---------------------------------------------------------------

    [Fact]
    public void Issue650_reversal_before_closed_month_with_settled_returns_is_refused_and_later_open_month_keeps_exact_cents()
    {
        // #650 exact example: R = 100.00 on h_o = 3 h (December settled: 3 h × 100/3 = 100 excess).
        // Set up 3 postings of 1 h each in December (rate 20 × 3 = 60, or better: 3 postings of 50 h = 150 h,
        // F_actual = 2,900.00 -> rate*H = 3,000, absorbed = 2,900, R = 100.00 on h_o = 150 h, 1/3 = 50 h -> 33.33).
        var h = NewHarness([FixedOhCnc(), .. KWithCnc()]);
        var mo = OrderNo(h.Run(CreateOrder(K, 30m, Dec(5))));
        h.Run(Release(mo, Dec(5)));
        var p1 = PostingNo(h.Run(Time(mo, Dec(5), Op(10, 50m))));
        var p2 = PostingNo(h.Run(Time(mo, Dec(5), Op(10, 50m))));
        _ = PostingNo(h.Run(Time(mo, Dec(5), Op(10, 50m))));
        h.Run(Expense(Dec(15), 2900.00m));
        h.Run(new SettleFixedOverhead(Id(), OhCnc, Dec1, 2900.00m));
        Assert.Equal(100.00m, SettlementState(h, Dec1)!.Reductions.Single().Amount);

        // February reverses 50 h (1/3 of 150 h), settles f(1) = 33.33, and closes while January stays open.
        h.Run(ReversePosting(p1, Feb(5)));
        h.Run(new SettleFixedOverhead(Id(), OhCnc, Feb1, 0m));
        Assert.Equal(33.33m, SettlementState(h, Feb1)!.Returns!.Single().Amount);
        Assert.Single(Emitted<PeriodClosed>(h.Run(new ClosePeriod(Id(), Feb1))));

        // Reversing p2 dated in open January (before closed February) must be refused to prevent losing 0.01.
        var refused = h.Kernel.Execute(TestContexts.Default, CommandPlan.Of(ReversePosting(p2, Jan(10))));
        Assert.False(refused.Committed);
        Assert.Contains(refused.Errors, e => e.Code == ProductionErrors.ReversalBeforeClosedReturnMonth);

        // Dating the reversal in open March (after closed February) succeeds and returns f(2) - f(1) = 33.34 (total 66.67).
        h.Run(ReversePosting(p2, Mar(5)));
        h.Run(new SettleFixedOverhead(Id(), OhCnc, Mar(1), 0m));
        Assert.Equal(33.34m, SettlementState(h, Mar(1))!.Returns!.Single().Amount);
        Assert.Equal(66.67m, SettlementState(h, Feb1)!.Returns!.Single().Amount + SettlementState(h, Mar(1))!.Returns!.Single().Amount);
    }

    [Fact]
    public void Issue650_property_out_of_order_period_closes_never_drift_cumulative_returns()
    {
        // #650 property: random reversal months (Jan/Feb/Mar) and out-of-order closes (including closing Feb before Jan).
        // Every refused reversal reports ReversalBeforeClosedReturnMonth; across all accepted reversals and settlements,
        // total returns equal round(R * min(C_total, h_o) / h_o) <= R with zero cent drift.
        var gen = Gen.Int[0, 2].SelectMany(rev1Month =>
            Gen.Int[0, 2].SelectMany(rev2Month =>
                Gen.Int[0, 2].SelectMany(rev3Month =>
                    Gen.Bool.Select(closeAfterFirst => (rev1Month, rev2Month, rev3Month, closeAfterFirst)))));

        gen.Sample(
            t =>
            {
                DateOnly[] months = [Jan1, Feb1, Mar(1)];
                var h = NewHarness([FixedOhCnc(), .. KWithCnc()]);
                var mo = OrderNo(h.Run(CreateOrder(K, 30m, Dec(5))));
                h.Run(Release(mo, Dec(5)));
                var posts = new[]
                {
                    PostingNo(h.Run(Time(mo, Dec(5), Op(10, 50m)))),
                    PostingNo(h.Run(Time(mo, Dec(5), Op(10, 50m)))),
                    PostingNo(h.Run(Time(mo, Dec(5), Op(10, 50m)))),
                };
                h.Run(Expense(Dec(15), 2900.00m));
                h.Run(new SettleFixedOverhead(Id(), OhCnc, Dec1, 2900.00m));

                var closed = new HashSet<DateOnly>();
                var acceptedHours = 0m;
                void TryReverse(string doc, DateOnly month)
                {
                    var res = h.Kernel.Execute(TestContexts.Default, CommandPlan.Of(ReversePosting(doc, month.AddDays(4))));
                    if (res.Committed)
                    {
                        acceptedHours += 50m;
                    }
                    else
                    {
                        Assert.Contains(res.Errors, e => e.Code is ProductionErrors.ReversalBeforeClosedReturnMonth or ProductionErrors.Backdated or PeriodErrorCodes.Closed);
                    }
                }

                void SettleAllOpen()
                {
                    _ = h.SettleEndedPeriods(Apr(1));
                }

                TryReverse(posts[0], months[t.rev1Month]);
                SettleAllOpen();
                if (t.closeAfterFirst)
                {
                    var mClose = months[t.rev1Month];
                    var closeRes = h.Kernel.Execute(TestContexts.Default, CommandPlan.Of(new ClosePeriod(Id(), mClose)));
                    Assert.True(closeRes.Committed, string.Join("; ", closeRes.Errors.Select(e => e.Message)));
                    closed.Add(mClose);
                }

                TryReverse(posts[1], months[t.rev2Month]);
                SettleAllOpen();
                TryReverse(posts[2], months[t.rev3Month]);
                SettleAllOpen();

                var totalReturned = months.Sum(m => SettlementState(h, m)?.Returns?.Sum(r => r.Amount) ?? 0m);
                var expected = ManufacturingRules.Round(100.00m * Math.Min(acceptedHours, 150m) / 150m, 2);
                Assert.Equal(expected, totalReturned);
                Assert.True(totalReturned <= 100.00m);
                foreach (var entry in h.Kernel.Journal)
                {
                    Assert.Equal(0m, entry.Entry.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount));
                }
            },
            iter: 27,
            threads: 1);
    }
}
