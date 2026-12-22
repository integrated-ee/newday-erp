using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.CloseFootprint.CloseKit;
using static NewDay.Modules.Manufacturing.Tests.FixedOverheadPassKit;
using static NewDay.Modules.Manufacturing.Tests.LateNotice.LateNoticeKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.NotCosted.NotCostedKit;
using static NewDay.Modules.Manufacturing.Tests.ProductionWeb.ProductionWebKit;

namespace NewDay.Modules.Manufacturing.Tests.LateNotice;

/// <summary>
/// #879 in memory: the production costing worker meets a notice of a posting it has not costed yet, while a notice sent
/// later is dated earlier. It does not throw; the order's postings go first; every period ends with the amounts of a worker
/// that was never behind; nothing is left waiting and the periods close.
/// </summary>
public sealed class LateNoticeTests
{
    public static TheoryData<string> Histories => LateNoticeKit.Histories;

    [Fact]
    public void The_worker_catches_up_on_a_reversal_when_a_freight_invoice_of_an_earlier_month_came_after_it()
    {
        // [SCENARIO] MF343 (#879), the history of CsCheck seed e16796-38oO6 without the orders that play no part.
        var h = NewHarness(CreateV4(), LateCostRule(2, Nov(1)));

        // 7 Dec: MO-1 for 2 KIT takes 0.5 kg of RESIN lot L-R1, 4.25 at the average of 8.50. The lot cost 8.00: notice 1, −0.25.
        Post(h, CreateOrder(K, 2m, Dec(7)), Release(Mo1, Dec(7)), Consume(Mo1, Dec(7), Comp(2, 0.5m, lot: "L-R1")));
        // 8 Dec: 1 of 2 is put out at half of 4.00. All of this is costed; then the worker falls behind.
        Post(h, Output(Mo1, Dec(8), 1m));
        Assert.Equal((3L, 4.00m, 2.00m), (CostOf(h.Kernel, Mo1)!.Position, CostOf(h.Kernel, Mo1)!.Charged, WipOf(h.Kernel, Mo1)));
        h.StopProduction();

        // 12 Jan: the output is reversed. KIT's own costing sends notice 2, which names the reversal.
        Post(h, ReversePosting("MP-2", Jan(12)));
        // Then 3.00 of freight for the 10 kg arrives, dated 30 Nov: notice 3, +0.15, dated 7 Dec as the consumption it names.
        Post(h, ChargeInvoice(V4, "V4-1", Nov(30), "GR-2", 1, 3.00m));
        Assert.Equal(($"stock:{K}:{Plant}", Jan(12)), (NoticeOf(h, Mo1, 2).Source, NoticeOf(h, Mo1, 2).Date));
        Assert.Equal(($"stock:{R}:{Plant}", Dec(7), 0.15m), (NoticeOf(h, Mo1, 3).Source, NoticeOf(h, Mo1, 3).Date, Assert.Single(NoticeOf(h, Mo1, 3).Lines).Delta.Total));
        Close(h, Nov1);
        AssertBlocks(h, Dec1, Cost(Mo1, Dec(7)));

        CatchUp(h);

        // The reversal goes before the freight, and a reversed output takes no later cost (decision 18). So December keeps the
        // 2.00 the output was costed at, and work in progress the rest with all of the freight, 2.15; January takes the 2.00
        // back. Had the freight gone first, December would say 2.08 and 2.07.
        Assert.Equal((2.00m, 2.15m), (PostedIn(h, Dec1, FinishedGoods), PostedIn(h, Dec1, Wip)));
        Assert.Equal((-2.00m, 2.00m), (PostedIn(h, Jan(1), FinishedGoods), PostedIn(h, Jan(1), Wip)));

        // 0.5 kg at 8.30, all of it in work in progress; no kit in stock and no value left there; the rest of the 173.00 of
        // RESIN on its account. Without notice 3 the order would hold 4.00, with it twice 4.30.
        AssertCaughtUp(h);
        Assert.Equal((4.15m, 4.15m), (CostOf(h.Kernel, Mo1)!.Charged, WipOf(h.Kernel, Mo1)));
        Assert.Equal((0.00m, 168.85m), (StockBalance(h.Kernel, FinishedGoods, K, Plant), StockBalance(h.Kernel, InventoryAccount, R, Plant)));
        EveryEntryBalances(h.Kernel);
        Close(h, Dec1);
        Close(h, Jan(1));
    }

    [Theory]
    [MemberData(nameof(Histories))]
    public void No_amount_is_lost_or_counted_twice(string history)
    {
        // [SCENARIO] MF343 and MF344 (#879), with MF114: in every period work in progress, stock value and variances are those
        // of the same history with every notice arriving after its posting is costed; after the order's close and the period-end
        // pass too.
        var (never, h) = (NeverBehind(Of(history)), Behind(Of(history)));

        CatchUp(h);

        AssertCaughtUp(h);
        AssertSameAmounts(never, h);
        foreach (var company in new[] { never, h })
        {
            Post(company, Of(history).After);
            company.SettleEndedPeriods(Feb(5));
        }

        AssertSameAmounts(never, h);
        Assert.All(Months, m => Assert.Empty(Blockers(h.Kernel, m)));
    }

    [Fact]
    public void The_table_of_these_histories_has_variances_to_compare()
    {
        // Guards No_amount_is_lost_or_counted_twice: its standard order settles variances, and the notices are part of them.
        var x = Of("resin from another location into a table");
        var h = NeverBehind(x);
        Post(h, x.After);
        h.SettleEndedPeriods(Feb(5));

        Assert.Equal(-0.25m, Assert.Single(NoticeOf(h, Mo1, 2).Lines).Delta.Total);
        Assert.Contains(Amounts(h), a => a.Contains($" 4051 {Mo1} ", StringComparison.Ordinal));
        Assert.Equal(0.00m, WipOf(h.Kernel, Mo1));
    }

    [Theory]
    [MemberData(nameof(Histories))]
    public void A_second_run_changes_nothing(string history)
    {
        // [SCENARIO] #879: every event once more, to new workers, and the command by hand, after the worker has settled.
        var h = Behind(Of(history));
        CatchUp(h);
        var before = Everything(h.Kernel);

        h.Redeliver(freshWorkers: true);

        Assert.Equal(before, Everything(h.Kernel));
        Assert.Equal("production.cost-up-to-date", Assert.Single(h.Refuse(OwnPostings(Mo1)).Errors).Code);
    }

    [Theory]
    [MemberData(nameof(Histories))]
    public void The_notices_that_waited_are_applied_and_the_periods_close(string history)
    {
        // [SCENARIO] #879: whatever the worker leaves for a later round it applies in one, with no new posting to wake it. Until
        // then the order holds its month open; afterwards November, December and January close.
        var x = Of(history);
        var h = Behind(x);
        var month = new DateOnly(x.PendingFrom.Year, x.PendingFrom.Month, 1);
        Assert.Contains(Cost(Mo1, x.PendingFrom), Blockers(h.Kernel, month));
        var waiting = FactsOf(h).Notices.Count;
        Assert.True(waiting >= 2);

        CatchUp(h);

        var inbox = h.Kernel.State<CostInboxState>(InventoryM2Streams.CostInbox(Company, InventoryM2Streams.ProductionTarget(Mo1)))!;
        Assert.True(inbox.Applied >= x.Next - 1 + waiting, $"{inbox.Applied} of {inbox.Counter} notices are applied.");
        AssertCaughtUp(h);
        h.SettleEndedPeriods(Feb(5));
        Close(h, Nov1);
        Close(h, Dec1);
        Close(h, Jan(1));
    }

    [Fact]
    public void The_period_end_pass_goes_on_past_an_order_in_this_state()
    {
        // [SCENARIO] MF345 (#879), where the host's pass makes the state itself: on 5 Dec it settles November's fixed overhead,
        // dated 30 Nov, and costs the orders it notified. MO-1 took resin on 3 Dec, which waits; MO-2 has nothing to do with it,
        // and its November variances are settled too. Then November closes.
        static ManufacturingHarness Company(bool behind)
        {
            var h = NewHarness(FixedOhCnc(), Expense(Nov(15), 70.00m));
            foreach (var order in new[] { Mo1, "MO-2" })
            {
                Post(h, CreateOrder(T, 10m, Nov(2)), Release(order, Nov(2)), Time(order, Nov(4), Op(10, 3.5m)), Output(order, Nov(5), 1m, lot: "T-1"));
            }

            if (behind)
            {
                h.StopProduction();
            }

            Post(h, Consume(Mo1, Dec(3), Comp(3, 5m, lot: "L-R1")));
            h.SettleEndedPeriods(Dec(5));
            return h;
        }

        var (never, h) = (Company(behind: false), Company(behind: true));

        Assert.Contains(h.PeriodEndAttempts, a => a.OrderNo == "MO-2" && a.Outcome == CostBatchOutcome.Committed);
        CatchUp(h);
        h.SettleEndedPeriods(Dec(5));
        AssertCaughtUp(h);
        AssertSameAmounts(never, h);
        Close(h, Nov1);
    }

    [Theory]
    [MemberData(nameof(Histories))]
    public void By_hand_the_next_notice_is_refused_as_one_whose_posting_is_not_costed_yet(string history)
    {
        // [SCENARIO] #879 with #814: the typed refusal, in simulate and commit, for the notice alone and for the whole run. The
        // worker then still catches up.
        var x = Of(history);
        var h = Behind(x);

        AssertRefused(h, Notices(Mo1, x.Next, x.Next), x.Posting, x.Next);
        AssertRefused(h, Notices(Mo1, x.Next, NoticesSent(h, Mo1)), x.Posting, x.Next);

        CatchUp(h);
        AssertCaughtUp(h);
        Assert.DoesNotContain(h.ProductionAttempts, a => a.Error?.Code == Code);
    }

    [Theory]
    [MemberData(nameof(Histories))]
    public async Task By_hand_the_order_page_leads_out_of_the_state(string history)
    {
        // [SCENARIO] MF343 (#879), by hand: the page's Update cost offers "the next batch of the production costing worker, by
        // the worker's own rule" (docs/specs/production-web.md), so with the worker still stopped every batch it offers commits,
        // until the order is costed with the same amounts in every period. A person is never left with only refusals.
        var x = Of(history);
        var (never, h) = (NeverBehind(x), Behind(Of(history)));
        for (var batch = 1; ; batch++)
        {
            var page = await RecordAsync(h.Kernel, "production-order", Mo1, Feb(5));
            if (Opt(page, "canUpdateCost") != "true")
            {
                break;
            }

            Assert.True(batch <= 10, $"The page still offers a batch after {batch - 1}.");
            var body = Prefill(ActionOf(h.Kernel, "production-order", NextCommand), Mo1, page, Feb(5));
            h.RunSimulated(CommandFrom(h.Kernel, NextCommand, body));
        }

        AssertCaughtUp(h);
        AssertSameAmounts(never, h);
    }
}
