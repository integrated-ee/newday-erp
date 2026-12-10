using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Ledger;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.Perf515;

/// <summary>
/// #515 item 1, erratum E86 (decision 83 bounded): after a command outside manufacturing the production costing worker
/// re-reads <c>production.fixed-overhead-actual</c> only for what that command touched. A command that posts to none of
/// the fixed rules' expense accounts costs it no explain call and a number of state reads that does not depend on how
/// many months are settled; a posting to an expense account dated in a settled month re-reads and resettles that month
/// only. Measured through counting wrappers of everything the worker reads through (committed reads, the explain service
/// over a counting kernel history, the kernel it sends to), with 2 and with 10 settled months of OH-CNC (fixed, normal
/// capacity 100 h, expense account 4300), each month with two time postings (fixed-overhead hours rows) of a K order.
/// </summary>
public sealed class ResettleBoundTests
{
    private const int Few = 2;
    private const int Many = 10;

    private static SetOverheadRule FixedOhCnc() =>
        new SetOverheadRule(Id(), OhCnc, Oct(1), OverheadBasis.WorkCenterHour, 20.00m, OverheadAbsorption, WorkCenterCode: Cnc).AsFixed(100m, [Depreciation]);

    private static PostJournal Journal(DateOnly date, string account, decimal amount) =>
        new(Id(), date, "Journal", [new JournalLineInput(account, amount), new JournalLineInput(RetainedEarnings, -amount)]);

    private static DateOnly Month(int i) => new DateOnly(2026, 11, 1).AddMonths(i);

    /// <summary>
    /// G-STOCK, OH-CNC fixed and K with a CNC operation; then per month from November 2026 a K order of 2 with 10 h and
    /// 2 h of CNC time, 2,000.00 of depreciation on 4300 and the month's settlement (H 12 ≤ N 100, F ≥ budget: A = 240.00,
    /// nothing posts). Every month stays open (the givens open November 2026 to December 2027).
    /// </summary>
    private static (ManufacturingHarness H, CountedWorker Probe) SettledMonths(int months)
    {
        CountedWorker? probe = null;
        var h = new ManufacturingHarness(ClockedKernel(Givens()), Company, k => (probe = new CountedWorker(k)).Worker);
        Command[] setup =
        [
            .. GStockM2(),
            FixedOhCnc(),
            Routing(K, V1Code, Oct(1), 1m, new RoutingOperation(10, Cnc, "Machining", RunHours: 6m)),
            CertifyRouting(K, V1Code),
        ];
        foreach (var command in setup)
        {
            h.Run(command);
        }

        for (var i = 0; i < months; i++)
        {
            var first = Month(i);
            var order = OrderNo(h.Run(CreateOrder(K, 2m, first.AddDays(1))));
            h.Run(Release(order, first.AddDays(1)));
            h.Run(Time(order, first.AddDays(2), Op(10, 10m)));
            h.Run(Time(order, first.AddDays(3), Op(10, 2m)));
            h.Run(Journal(first.AddDays(14), Depreciation, 2000.00m));
            var settled = Assert.Single(Emitted<FixedOverheadSettled>(h.Run(new SettleFixedOverhead(Id(), OhCnc, first, 2000.00m))));
            Assert.Equal((12m, 240.00m, 0m), (settled.Hours, settled.Absorbed, settled.Excess));
        }

        Assert.Equal(months, h.Kernel.Log.Select(e => e.Event).OfType<FixedOverheadSettled>().Count());
        return (h, probe!);
    }

    private static WorkerReads Measure(ManufacturingHarness h, CountedWorker probe, Command command)
    {
        probe.Reset();
        h.Run(command);
        return probe.Snapshot();
    }

    public static TheoryData<string> Unrelated => ["journal-4200", "stock-receipt"];

    private static Command UnrelatedCommand(string kind) => kind switch
    {
        // A general journal on payroll (4200), dated in November, a settled month: no fixed rule names 4200.
        "journal-4200" => Journal(Nov(20), Payroll, 100.00m),
        // A stock receipt of screws dated in November: Inventory's command and the costing worker's cost.adjust after it.
        _ => StockIn(Nov(20), Plant, RLine(Sw, 10m, 0.10m)),
    };

    [Theory]
    [MemberData(nameof(Unrelated))]
    public void E86_a_command_outside_manufacturing_that_posts_to_no_expense_account_reads_no_settled_month(string kind)
    {
        // [SCENARIO] E86 (#515 item 1): with 2 or 10 settled months in open periods, an unrelated command costs the worker
        // the same few reads, no explain call per settled month, and sends nothing.
        var (few, fewProbe) = SettledMonths(Few);
        var (many, manyProbe) = SettledMonths(Many);

        var a = Measure(few, fewProbe, UnrelatedCommand(kind));
        var b = Measure(many, manyProbe, UnrelatedCommand(kind));

        var detail = $"{Few} months: {a}; {Many} months: {b}";
        // At most one explain call per command it handles (to learn which accounts the command posted to, if it must
        // ask), never one per settled month: the receipt case has the receipt and the costing worker's cost.adjust.
        Assert.True(b.ExplainCalls <= a.ExplainCalls && b.ExplainCalls <= 2, "Explain calls must not grow with the settled months. " + detail);
        Assert.True(b.EntriesRead <= a.EntriesRead && b.EntriesRead <= 4, "Journal entries read: at most the command's own. " + detail);
        Assert.True(b.ProjectionRows <= a.ProjectionRows, "Balance projection rows must not grow with the settled months. " + detail);
        Assert.True(b.StatesRead <= a.StatesRead + 2, $"State reads must not grow with the settled months ({Many - Few} more months). " + detail);
        Assert.True(b.CommittedReadCalls <= a.CommittedReadCalls + 1, "Committed-read snapshots must not grow with the settled months. " + detail);
        Assert.Equal(0, b.CommandsSent);
        // Nothing was settled again.
        Assert.Equal(Many, many.Kernel.Log.Select(e => e.Event).OfType<FixedOverheadSettled>().Count());
    }

    [Fact]
    public void E86_an_expense_posting_in_a_settled_month_resettles_that_month_only_with_reads_bounded_by_it()
    {
        // [SCENARIO] E86 with decision 83: a 4300 credit of 1,900.00 dated 20 Nov lowers November's F_actual to 100.00. The
        // worker re-reads November only and settles it again (A = min(240.00, 100.00 × 12 / 100) = 12.00, excess 228.00);
        // its reads are the same whether 2 or 10 months are settled.
        var (few, fewProbe) = SettledMonths(Few);
        var (many, manyProbe) = SettledMonths(Many);

        var a = Measure(few, fewProbe, Journal(Nov(20), Depreciation, -1900.00m));
        var b = Measure(many, manyProbe, Journal(Nov(20), Depreciation, -1900.00m));

        var detail = $"{Few} months: {a}; {Many} months: {b}";
        Assert.True(b.ExplainCalls <= a.ExplainCalls, "Explain calls must not grow with the settled months. " + detail);
        Assert.True(b.EntriesRead <= a.EntriesRead + 2, "Journal entries read must not grow with the settled months. " + detail);
        Assert.True(b.StatesRead <= a.StatesRead + 2, "State reads must not grow with the settled months. " + detail);
        Assert.True(b.CommandsSent <= a.CommandsSent, "Commands sent must not grow with the settled months. " + detail);

        foreach (var (h, months) in new[] { (few, Few), (many, Many) })
        {
            var settlements = h.Kernel.Log.Select(e => e.Event).OfType<FixedOverheadSettled>().ToArray();
            Assert.Equal(months + 1, settlements.Length);
            var rerun = settlements[^1];
            Assert.Equal((OhCnc, Nov1), (rerun.RuleCode, rerun.Period));
            Assert.Equal((100.00m, 12.00m, 228.00m), (rerun.ActualFixedOverhead, rerun.Absorbed, rerun.Excess));
        }
    }

    [Fact]
    public async Task E93_expense_postings_handed_to_the_worker_out_of_entry_order_both_resettle_their_months()
    {
        // [SCENARIO] E93 (#515 review): journal entry ids come from a sequence, and concurrent postings may commit out of
        // id order. A (4300 −1,900.00, 20 Nov) takes the lower entry id, B (4300 −1,900.00, 20 Dec) the higher; the worker
        // is handed B's events first, then A's (as when A commits after B). Both months are settled again (F_actual 100.00,
        // A 12.00, excess 228.00 each), with one bounded read per command (its own entry, then the month it touched).
        var (h, probe) = SettledMonths(Few);
        h.StopProduction();
        var a = Journal(Nov(20), Depreciation, -1900.00m);
        var b = Journal(Dec(20), Depreciation, -1900.00m);
        h.Run(a);
        h.Run(b);
        Assert.True(h.Kernel.Journal.Single(e => e.CommandId == a.CommandId).Sequence < h.Kernel.Journal.Single(e => e.CommandId == b.CommandId).Sequence);
        h.MarkProductionDelivered();

        probe.Reset();
        foreach (var recorded in h.Kernel.Log.Where(e => e.CommandId == b.CommandId).Concat(h.Kernel.Log.Where(e => e.CommandId == a.CommandId)).ToArray())
        {
            await h.Production.HandleAsync(recorded, TestContext.Current.CancellationToken);
        }

        var reads = probe.Snapshot();
        h.StartProduction();

        var reruns = h.Kernel.Log.Select(e => e.Event).OfType<FixedOverheadSettled>().Skip(Few).ToArray();
        Assert.Equal(new[] { Nov1, Dec1 }, reruns.Select(r => r.Period).Order().ToArray());
        Assert.All(reruns, r => Assert.Equal((100.00m, 12.00m, 228.00m), (r.ActualFixedOverhead, r.Absorbed, r.Excess)));
        // Per command: one read of its own entries and one re-read of the month it touched (that month's two 4300
        // entries): at most 2 explain calls and 1 + 2 entries each, however many events the command has.
        var events = h.Kernel.Log.Count(e => e.CommandId == a.CommandId || e.CommandId == b.CommandId);
        Assert.True(reads.ExplainCalls <= 4, $"At most two explain calls per command handled ({events} events of 2 commands). {reads}");
        Assert.True(reads.EntriesRead <= 6, $"At most each command's own entry and its month's 4300 entries, once ({events} events of 2 commands). {reads}");
    }
}
