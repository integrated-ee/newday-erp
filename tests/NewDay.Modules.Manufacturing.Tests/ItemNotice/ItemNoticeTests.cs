using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.CloseFootprint.CloseKit;
using static NewDay.Modules.Manufacturing.Tests.ItemNotice.ItemNoticeKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.ItemNotice;

/// <summary>
/// #889 in memory (docs/specs/costing.md, erratum of 22 Dec 2026, COST76–COST82): the costing worker meets a notice of a movement
/// it has not costed yet, while another notice is dated before the movements. The movements go first, up to that one; every
/// month ends with the amounts of a worker that was never behind; nothing is left waiting and the periods close.
/// </summary>
public sealed class ItemNoticeTests
{
    public static TheoryData<string> Histories => ItemNoticeKit.Histories;

    /// <summary>The <c>cost.pending</c> blockers of a month's close.</summary>
    private static string[] Pending(ManufacturingHarness h, DateOnly month) =>
    [
        .. h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(new ClosePeriod(Id(), month))).Errors
            .Where(e => e.Code == "cost.pending").Select(e => $"{Arg(e, "item")}/{Arg(e, "location")} {Arg(e, "date")} -> {e.Suggestion?.Command}"),
    ];

    [Fact]
    public async Task COST76_the_worker_costs_the_movements_up_to_the_one_the_notice_names_and_then_the_notices()
    {
        // [SCENARIO] COST76, the steps of #889 one by one. MO-1 and MO-2 are KIT orders of 10.
        var h = NewHarness(CreateOrder(K, 10m, Nov(20)), Release(Mo1, Nov(20)), CreateOrder(K, 10m, Nov(20)), Release(Mo2, Nov(20)));
        Post(h, Consume(Mo1, Nov(28), Comp(1, 40m)), Output(Mo1, Nov(28), 4m));
        AssertCaughtUp(h);
        h.StopCosting();
        Post(
            h,
            StockOut(Dec(5), Plant, ILine(K, 1m)),
            Output(Mo2, Dec(10), 4m), Consume(Mo2, Dec(10), Comp(2, 1m, lot: "L-R1")),
            Consume(Mo1, Nov(30), Comp(1, 10m)));

        // Notice 1 names v3, not costed; notice 2 is dated before v2. The close is blocked from that date.
        var facts = FactsOf(h.Kernel.Streams(), K, Plant);
        Assert.Equal([(1L, Dec(10), 3L, 3.40m), (2L, Nov(30), 1L, 0.40m)], facts.Notices.Select(n => (n.N, n.Date, Assert.Single(n.Lines).Version, n.Lines[0].Delta.Total)));
        Assert.Equal([(2L, Dec(5)), (3L, Dec(10))], facts.Rows.Select(r => (r.Version, r.Row.PostingDate)));
        Assert.Contains($"{K}/{Plant} 2026-11-30 -> cost.adjust", Pending(h, Nov1));

        h.StartCosting();

        Assert.Equal(["1-1", "2-2", "3-3", "n1-1", "n2-2"], BatchesOf(h.Kernel.Log, K, Plant).Take(5));

        // November: MO-1's four kits cost 4/10 of 5.00. December: MO-2's cost 4/10 of the resin's 8.00, and one of the kits of
        // November is issued at 0.50, 0.10 of it from notice 2, dated as the issue.
        Assert.Equal((2.00m, 3.00m), (PostedIn(h, Nov1, FinishedGoods), PostedIn(h, Nov1, Wip)));
        Assert.Equal((2.70m, 4.80m, 0.50m), (PostedIn(h, Dec1, FinishedGoods), PostedIn(h, Dec1, Wip), PostedIn(h, Dec1, Adjustment)));
        AssertCaughtUp(h);
        Assert.Empty(await All<CostPendingRow>(h.Kernel, InventoryReadNames.CostPending));
        Close(h, Nov1);
        Close(h, Dec1);
    }

    [Theory]
    [MemberData(nameof(Histories))]
    public void The_movements_go_first_and_every_month_has_the_amounts_of_a_worker_never_behind(string history)
    {
        // [SCENARIO] COST76, COST78 to COST82: the order of the batches; nothing waits; the same amounts to the cent in every
        // month and account; every entry sums to zero; a replay rebuilds the state; the periods close.
        var x = Of(history);
        var (never, h) = (NeverBehind(x), Behind(x));
        var costed = BatchesOf(h.Kernel.Log, x.Item, x.Location).Length;

        h.StartCosting();

        Assert.Equal(x.Batches, BatchesOf(h.Kernel.Log, x.Item, x.Location).Skip(costed).Take(x.Batches.Length));
        AssertCaughtUp(h);
        AssertSameAmounts(never, h);
        Close(h, Nov1);
        if (history != "month end")
        {
            // December of that history first needs a settlement of its own fixed overhead.
            Close(h, Dec1);
            Close(h, Jan(1));
        }
    }

    [Theory]
    [MemberData(nameof(Histories))]
    public void Running_costing_again_changes_nothing(string history)
    {
        // [SCENARIO] #889: after the item was unstuck, every event once more to new workers, and the command by hand.
        var x = Of(history);
        var h = Behind(x);
        h.StartCosting();
        AssertCaughtUp(h);
        var before = Everything(h.Kernel);

        h.Redeliver(freshWorkers: true);

        Assert.Equal(before, Everything(h.Kernel));
        Assert.Equal("cost.up-to-date", AssertRefused(h, Next(x.Item, x.Location)).Code);
    }

    [Theory]
    [MemberData(nameof(Histories))]
    public void By_hand_cost_adjust_alone_leads_out_of_the_state(string history)
    {
        // [SCENARIO] COST77: with item costing still stopped, a person sends what the close blocker suggests, cost.adjust with the
        // item and location only, until it says up to date. Every batch commits, simulated and executed alike, in the worker's
        // order, and the amounts are the worker's.
        var x = Of(history);
        var (never, h) = (NeverBehind(x), Behind(x));
        var costed = BatchesOf(h.Kernel.Log, x.Item, x.Location).Length;

        CostByHand(h, x.Item, x.Location);

        Assert.Equal(x.Batches, BatchesOf(h.Kernel.Log, x.Item, x.Location).Skip(costed).Take(x.Batches.Length));
        for (var round = 0; AllFacts(h.Kernel.Streams()).Where(f => f.Rows.Count + f.Notices.Count > 0).ToArray() is { Length: > 0 } waiting; round++)
        {
            Assert.True(round < 10, "The items never come to rest.");
            Array.ForEach(waiting, f => CostByHand(h, f.Item, f.Location));
        }

        AssertCaughtUp(h);
        AssertSameAmounts(never, h);
    }

    /// <summary>Sends <c>cost.adjust</c> for an item and location until nothing of it waits.</summary>
    private static void CostByHand(ManufacturingHarness h, string item, string location)
    {
        for (var batch = 0; FactsOf(h.Kernel.Streams(), item, location) is { } f && f.Rows.Count + f.Notices.Count > 0; batch++)
        {
            Assert.True(batch < 20, $"{item}/{location} still waits after {batch} batches.");
            h.RunSimulated(Next(item, location));
        }
    }

    [Theory]
    [MemberData(nameof(Histories))]
    public void By_hand_a_notice_that_waits_is_refused_with_the_movement_to_cost_first(string history)
    {
        // [SCENARIO] COST77, COST80: the run up to the notice that waits, and the run past it, are refused whole, in simulate and
        // commit; nothing is written. The suggested command then commits.
        var x = Of(history);
        var h = Behind(x);
        var notices = FactsOf(h.Kernel.Streams(), x.Item, x.Location).Notices;

        AssertNoticeTooEarly(AssertRefused(h, Notices(x.Item, x.Location, notices[0].N, x.Waiting)), x.Item, x.Location, x.Named);
        AssertNoticeTooEarly(AssertRefused(h, Notices(x.Item, x.Location, notices[0].N, notices[^1].N)), x.Item, x.Location, x.Named);

        h.RunSimulated(Next(x.Item, x.Location));
    }

    [Fact]
    public void COST78_by_hand_the_movements_go_up_to_the_named_one_and_no_further()
    {
        // [SCENARIO] COST78: v3 is named by notice 1; v4 has v3's date and v5 a later one; notice 2 is dated 30 Nov.
        var h = Behind(Of("movements after the named one"));

        Assert.Equal((2L, 2L), Costed(h.RunSimulated(Movements(K, Plant, 2, 5))));
        Assert.Equal((3L, 3L), Costed(h.RunSimulated(Movements(K, Plant, 3, 5))));

        // The next notice can be applied now, so the notices go first again.
        AssertMovementTooEarly(AssertRefused(h, Movements(K, Plant, 4, 5)), K, Plant, Nov(30));
        AssertMovementTooEarly(AssertRefused(h, Movements(K, Plant, 4)), K, Plant, Nov(30));
        h.RunSimulated(Notices(K, Plant, 1, 1));
        AssertMovementTooEarly(AssertRefused(h, Movements(K, Plant, 4)), K, Plant, Nov(30));
        h.RunSimulated(Notices(K, Plant, 2, 2));
        Assert.Equal((4L, 4L), Costed(h.RunSimulated(Movements(K, Plant, 4))));
        Assert.Equal((5L, 5L), Costed(h.RunSimulated(Movements(K, Plant, 5))));

        static (long From, long To) Costed(ExecutionResult result)
        {
            var applied = Assert.Single(Emitted<CostApplied>(result));
            Assert.Null(applied.FromNotice);
            return (applied.FromVersion, applied.ToVersion);
        }
    }
}
