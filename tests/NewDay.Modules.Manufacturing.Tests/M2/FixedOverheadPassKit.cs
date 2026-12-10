using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Ledger;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// The givens of docs/specs/manufacturing.md MF305–MF315 (#601), shared by <c>FixedOverheadPassTests</c> (in memory) and
/// <c>FixedOverheadPassPostgresTests</c>: OH-CNC `fixed` at 20.00 per CNC hour, normal capacity 100 h, expense account 4300
/// (MF242), K with a CNC routing, and MF243's December (MO-90 60 h, MO-91 65 h, actual-cost orders of K; MO-90 outputs its
/// 10 on 20 Dec). These are the commands of <c>FixedOverheadAbnormalLossTests</c>' MF243 givens, written again here
/// because that class keeps them private.
/// </summary>
public static class FixedOverheadPassKit
{
    /// <summary>OH-CNC `fixed`, N 100 h, expense account 4300 (MF242).</summary>
    public static SetOverheadRule FixedOhCnc() =>
        new SetOverheadRule(Id(), OhCnc, Oct(1), OverheadBasis.WorkCenterHour, 20.00m, OverheadAbsorption, WorkCenterCode: Cnc).AsFixed(100m, [Depreciation]);

    /// <summary>K gets a routing with CNC 6 h per unit, so K orders absorb OH-CNC (MF243).</summary>
    public static Command[] KWithCnc() =>
    [
        Routing(K, V1Code, Oct(1), 1m, new RoutingOperation(10, Cnc, "Machining", RunHours: 6m)), CertifyRouting(K, V1Code),
    ];

    /// <summary>A fixed overhead expense on 4300 (the rule's expense account) against 2900.</summary>
    public static PostJournal Expense(DateOnly date, decimal amount) =>
        new(Id(), date, "Depreciation", [new JournalLineInput(Depreciation, amount), new JournalLineInput(RetainedEarnings, -amount)]);

    /// <summary>A person's (or an agent's) <c>production.settle-fixed-overhead</c> OH-CNC.</summary>
    public static SettleFixedOverhead Settle(DateOnly period, decimal actual) => new(Id(), OhCnc, period, actual);

    /// <summary>The id of decision 96 for OH-CNC.</summary>
    public static Guid FixedId(DateOnly period, decimal hours, decimal actual, int count) =>
        ProductionCostingWorker.SettlementCommandId(TestContexts.Default.Tenant, Company, OhCnc, period, hours, actual, count);

    /// <summary>An actual-cost K order released on <paramref name="date"/> with <paramref name="hours"/> CNC hours that day.</summary>
    public static string KOrder(ManufacturingHarness h, decimal quantity, DateOnly date, decimal hours)
    {
        var order = OrderNo(h.Run(CreateOrder(K, quantity, date)));
        h.Run(Release(order, date));
        h.Run(Time(order, date, Op(10, hours)));
        return order;
    }

    /// <summary>
    /// MF243's December on <paramref name="h"/>: MO-90 K 10 (5 Dec, 60 h, output 10 on 20 Dec), MO-91 K 12 (6 Dec, 65 h),
    /// then the December 4300 postings giving F_actual <paramref name="actual"/> (none when null).
    /// </summary>
    public static (string Mo90, string Mo91) December(ManufacturingHarness h, decimal? actual = 2000.00m)
    {
        var mo90 = KOrder(h, 10m, Dec(5), 60m);
        var mo91 = KOrder(h, 12m, Dec(6), 65m);
        h.Run(Output(mo90, Dec(20), 10m));
        if (actual is { } amount)
        {
            h.Run(Expense(Dec(15), amount));
        }

        return (mo90, mo91);
    }
}
