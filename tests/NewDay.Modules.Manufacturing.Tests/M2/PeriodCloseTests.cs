using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Inventory.Tests.B;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>Period close and the production blockers (section 11): MF107–MF110, MF115, MF116.</summary>
public sealed class PeriodCloseTests
{
    private static TypedError Blocker(ExecutionResult result, string code)
    {
        Assert.False(result.Committed);
        Assert.Equal(PeriodErrorCodes.CloseBlocked, result.Errors[0].Code);
        Assert.Equal("start", result.Errors[0].Field);
        Assert.Contains(code, Arg(result.Errors[0], "blockers").Split(','));
        var blocker = Assert.Single(result.Errors.Skip(1), e => e.Code == code);
        Assert.Equal("start", blocker.Field);
        return blocker;
    }

    [Fact]
    public void MF107_an_order_with_uncosted_movements_blocks_the_close()
    {
        // [SCENARIO] MF107
        var h = NewHarness(MTolerances());
        h.StopProduction();
        var docs = GV(h, throughStep: 4);

        var blocker = Blocker(h.Refuse(new ClosePeriod(Id(), Nov1)), "production.cost-pending");

        Assert.Equal((docs.Order, "2026-11-03"), (Arg(blocker, "order"), Arg(blocker, "date")));
        Assert.Equal("production.adjust-cost", blocker.Suggestion?.Command);
    }

    [Fact]
    public void MF108_once_the_worker_has_run_the_close_commits()
    {
        // [SCENARIO] MF108
        var h = NewHarness(MTolerances());
        h.StopProduction();
        GV(h, throughStep: 4);
        h.Refuse(new ClosePeriod(Id(), Nov1));

        h.StartProduction();

        Assert.Single(Emitted<PeriodClosed>(h.Run(new ClosePeriod(Id(), Nov1))));
    }

    [Fact]
    public async Task MF109_an_unread_notice_blocks_its_own_period_only()
    {
        // [SCENARIO] MF109
        var h = NewHarness(MTolerances());
        var docs = GV(h, throughStep: 5);
        h.StopCosting();
        GV(h, throughStep: 6, docs: docs, fromStep: 6);
        var inbox = h.Kernel.State<CostInboxState>(InventoryM2Streams.CostInbox(Company, InventoryM2Streams.StockTarget(M, Plant)))!;
        Assert.Equal(Dec(10), inbox.PendingMinDate);

        h.Run(new ClosePeriod(Id(), Nov1));

        var pending = Assert.Single(await All<CostPendingRow>(h.Kernel, InventoryReadNames.CostPending), r => r.ItemNo == M);
        Assert.Equal((Plant, Dec(10)), (pending.LocationCode, pending.Date));
        var blocker = Blocker(h.Refuse(new ClosePeriod(Id(), Dec1)), "cost.pending");
        Assert.Equal((M, Plant, "2026-12-10", "1"), (Arg(blocker, "item"), Arg(blocker, "location"), Arg(blocker, "date"), Arg(blocker, "notice")));
    }

    [Fact]
    public async Task MF110_the_wip_reconciliation_shows_no_difference_after_the_workers()
    {
        // [SCENARIO] MF110 (concrete histories; the property is in M2PropertyTests)
        var h = NewHarness(MTolerances());
        var v = GV(h, throughStep: 9);
        var t = GMo1(h);
        h.Run(SettleVariances(t.Order, Nov1));

        var rows = await All<WipReconciliationRow>(h.Kernel, ProductionReadNames.WipReconciliation, limit: 200);

        // production-web.md (#517): the reconciliation is paged by order no. descending (number order, PW54).
        Assert.Equal(new[] { t.Order, v.Order }, rows.Select(r => r.OrderNo).ToArray());

        foreach (var order in new[] { v.Order, t.Order })
        {
            var row = Assert.Single(rows, r => r.OrderNo == order);
            Assert.Equal(WipOf(h.Kernel, order), row.LedgerWip);
            Assert.Equal(row.Charged - row.Attributed, row.LedgerWip);
            Assert.Equal(0m, row.Difference);
        }

        // G-V after step 9: charged 2,650.01, attributed SN-1 640.00 + SN-2 690.00. G-MO1 after November's settlement: 0
        // (before it, the ledger holds the unsettled 86.63 and "attributed" is ambiguous for a standard order: choice C14).
        Assert.Equal(1320.01m, Assert.Single(rows, r => r.OrderNo == v.Order).LedgerWip);
        Assert.Equal(0m, Assert.Single(rows, r => r.OrderNo == t.Order).LedgerWip);
    }

    [Fact]
    public void MF115_an_unsettled_variance_blocks_the_close_until_the_settlement()
    {
        // [SCENARIO] MF115
        var h = NewHarness();
        var docs = GMo1(h);

        var blocker = Blocker(h.Refuse(new ClosePeriod(Id(), Nov1)), "production.variance-unsettled");

        Assert.Equal((docs.Order, "2026-11"), (Arg(blocker, "order"), Arg(blocker, "period")));
        Assert.Equal("production.settle-variances", blocker.Suggestion?.Command);

        h.Run(SettleVariances(docs.Order, Nov1));
        Assert.Single(Emitted<PeriodClosed>(h.Run(new ClosePeriod(Id(), Nov1))));
    }

    [Fact]
    public void MF116_settlements_run_oldest_first_and_post_only_the_periods_change()
    {
        // [SCENARIO] MF116
        var h = NewHarness();
        var docs = GMo1(h);
        h.Run(Time(docs.Order, Dec(3), Op(20, 1m)));

        var early = Error(h.Refuse(SettleVariances(docs.Order, Dec1)), "production.variance-previous-unsettled");
        Assert.Equal("period", early.Field);
        Assert.Equal("2026-11", Arg(early, "period"));

        h.Run(SettleVariances(docs.Order, Nov1));
        var december = h.RunSimulated(SettleVariances(docs.Order, Dec1));

        Assert.Equal(Sorted([L(LabourEfficiency, 30.00m), L(LabourRate, 2.00m), L(Wip, -32.00m)]), NetOf(december));
        Assert.All(december.JournalEntries, e => Assert.Equal(Dec(31), e.PostingDate));
        Assert.Equal(0m, WipOf(h.Kernel, docs.Order));
    }
}
