using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ProductionWeb.ProductionWebKit;

namespace NewDay.Modules.Manufacturing.Tests.ProductionWeb;

/// <summary>
/// docs/specs/production-web.md, the record's <c>variancesUnsettledFrom</c> as amended by #598 (manufacturing.md decision
/// 93): for a closed order, any unsettled period counts, not only periods that ended before today and the close date's
/// period. A released order keeps the old rule. The closed order's December is left unsettled by a person's
/// <c>production.adjust-cost</c> with the production costing worker stopped (so the worker's at-once settlement does not
/// run), as in MF302 before the worker handles the event.
/// </summary>
public sealed class ClosedOrderRecordTests
{
    private const string Entity = "production-order";

    [Fact]
    public async Task VariancesUnsettledFrom_of_a_closed_order_is_any_unsettled_period_even_one_that_has_not_ended()
    {
        // [SCENARIO] variancesUnsettledFrom (amended by #598): MO-1 closed 30 Nov with November settled; a late difference
        // dated 5 Dec applied by a person's adjust-cost; today 10 Dec (December has not ended) → 2026-12-01, and Settle
        // variances is offered, prefilled with 1.12.2026, posting 4052 +2.50, 1520 −2.50 on 31 Dec.
        var h = NewHarness(LateCostRule(2, Nov(1)));
        var docs = GMo1(h);
        h.Run(SettleVariances(docs.Order, Nov1));
        h.Run(CloseOrder(docs.Order, Nov(30)));
        Assert.Null(Opt(await RecordAsync(h.Kernel, Entity, docs.Order, Dec(10)), "variancesUnsettledFrom"));
        h.StopProduction();
        h.Run(MatchInvoice(V1, "R-2", Dec(5), Movement(h.Kernel, R, Plant, 1)!.DocumentNo, 1, 10m, 8.50m));
        var inbox = h.Kernel.State<CostInboxState>(InventoryM2Streams.CostInbox(Company, InventoryM2Streams.ProductionTarget(docs.Order)))!;
        h.Run(new AdjustProductionCost(Id(), docs.Order, Sources: new CostNoticeRun(inbox.Counter, inbox.Counter)));

        var record = await RecordAsync(h.Kernel, Entity, docs.Order, Dec(10));

        Assert.Equal("closed", Txt(record, "status"));
        Assert.Equal("2026-12-01", Opt(record, "variancesUnsettledFrom"));
        Assert.Contains("Settle variances", OfferedLabels(h.Kernel, Entity, record));
        var body = Prefill(ActionOf(h.Kernel, Entity, "production.settle-variances", "Settle variances"), docs.Order, record, Dec(10));
        Assert.Equal((docs.Order, "2026-12-01"), (Txt(body, "orderNo"), Txt(body, "period")));
        var settled = h.RunSimulated(CommandFrom(h.Kernel, "production.settle-variances", body));
        Assert.Equal(Sorted([L(MaterialCost, 2.50m), L(Wip, -2.50m)]), NetOf(settled));
        Assert.All(settled.JournalEntries, e => Assert.Equal(Dec(31), e.PostingDate));
        Assert.Null(Opt(await RecordAsync(h.Kernel, Entity, docs.Order, Dec(10)), "variancesUnsettledFrom"));
    }

    [Fact]
    public async Task VariancesUnsettledFrom_of_a_released_order_still_counts_only_periods_that_ended_before_today()
    {
        // [SCENARIO] variancesUnsettledFrom (unchanged for released orders): MO-1 released, November settled, a 3 Dec time
        // posting; on 10 Dec December has not ended → null; on 1 Jan → 2026-12-01.
        var h = NewHarness();
        var docs = GMo1(h);
        h.Run(SettleVariances(docs.Order, Nov1));
        h.Run(Time(docs.Order, Dec(3), Op(20, 1m)));

        Assert.Null(Opt(await RecordAsync(h.Kernel, Entity, docs.Order, Dec(10)), "variancesUnsettledFrom"));
        Assert.Equal("2026-12-01", Opt(await RecordAsync(h.Kernel, Entity, docs.Order, Jan(1)), "variancesUnsettledFrom"));
    }
}
