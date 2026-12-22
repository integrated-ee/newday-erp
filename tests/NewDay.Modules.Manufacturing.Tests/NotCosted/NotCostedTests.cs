using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.CloseFootprint.CloseKit;
using static NewDay.Modules.Manufacturing.Tests.CycData;
using static NewDay.Modules.Manufacturing.Tests.FixedOverheadPassKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.NotCosted.NotCostedKit;

namespace NewDay.Modules.Manufacturing.Tests.NotCosted;

/// <summary>
/// #814 in memory: a cost notice given by hand before the order has costed the posting it names is refused, in simulate and
/// commit, with the postings to cost first as the next command. Only such a notice is refused: what committed before still
/// commits, a line that does not exist is still a bug, and the costing worker does what it did.
/// </summary>
public sealed class NotCostedTests
{
    // --- the issue ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_notice_whose_posting_is_not_costed_yet_is_refused_in_simulate_and_commit_and_nothing_is_written()
    {
        // [SCENARIO] #814, "Reproduce".
        var h = NewHarness();
        var (order, posting) = ConsumeBehindTheWorker(h);

        AssertRefused(h, Notices(order, 1, 1), posting, 1);

        // The order waits as before, and still holds November open.
        AssertBlocks(h, Nov1, Cost(order, Nov(3)));
    }

    [Fact]
    public void The_same_command_commits_once_the_suggested_command_has_costed_the_posting()
    {
        // [SCENARIO] #814: the suggestion is followed to the end. A batch takes the postings of one date, so the release of
        // 2 Nov comes first, and after it the notice still waits for the consumption of 3 Nov.
        var h = NewHarness();
        var (order, posting) = ConsumeBehindTheWorker(h);
        var command = Notices(order, 1, 1);
        AssertRefused(h, command, posting, 1);
        h.Run(OwnPostings(order));
        AssertRefused(h, command, posting, 1);
        h.Run(OwnPostings(order));
        Assert.Equal((52.50m, 0L), (CostOf(h.Kernel, order)!.Charged, CostOf(h.Kernel, order)!.NoticesApplied));

        // The same command, with the id that was refused twice: a refusal is not remembered under it.
        var applied = h.RunSimulated(command);

        var batch = Assert.Single(Emitted<ProductionCostApplied>(applied));
        Assert.Equal((1L, 1L, Nov(3)), (batch.FromNotice, batch.ToNotice, batch.BatchDate));
        Assert.Equal((50.00m, 1L), (CostOf(h.Kernel, order)!.Charged, CostOf(h.Kernel, order)!.NoticesApplied));

        // Sent again after the commit it is a duplicate with the same answer.
        var before = Everything(h.Kernel);
        var retry = h.Execute(command);
        Assert.True(retry.Duplicate);
        Assert.Equal(Describe(applied), Describe(retry));
        Assert.Equal(before, Everything(h.Kernel));
    }

    [Fact]
    public void The_worker_does_what_it_did_and_catches_up_after_the_refusal()
    {
        // [SCENARIO] #814: "the cost worker's own path is unchanged". Three companies post the same: the worker never stops;
        // it stops and starts again; it stops, a person asks by hand after each posting, and it starts again.
        static (ManufacturingHarness H, string Order) Company(bool stopped, bool asked)
        {
            var h = NewHarness();
            if (stopped)
            {
                h.StopProduction();
            }

            var order = NewKitOrder(h);
            var posting = PostingNo(h.Run(Consume(order, Nov(3), Comp(1, 100m), Comp(2, 5m, lot: "L-R1"))));
            if (asked)
            {
                AssertRefused(h, Notices(order, 1, 1), posting, 1);
            }

            h.Run(Output(order, Nov(4), 4m));
            if (asked)
            {
                AssertRefused(h, Notices(order, 1, 1), posting, 1);
            }

            h.StartProduction();
            return (h, order);
        }

        var (never, _) = Company(stopped: false, asked: false);
        var (left, _) = Company(stopped: true, asked: false);
        var (h, order) = Company(stopped: true, asked: true);

        static string Sent(ManufacturingHarness h) =>
            Json(h.ProductionAttempts.Select(a => new { a.CommandId, a.FromVersion, a.ToVersion, a.FromNotice, a.ToNotice, a.Outcome, a.Error }));
        Assert.Equal(Sent(left), Sent(h));

        // By date: the release, the consumption, its notice, then the output of the day after.
        Assert.Equal(
            [(1L, 1L, null), (2L, 2L, null), (3L, 2L, 1L), (3L, 3L, (long?)null)],
            h.ProductionAttempts.Select(a => (a.FromVersion, a.ToVersion, a.FromNotice)));
        Assert.All(h.ProductionAttempts, a => Assert.Equal(CostBatchOutcome.Committed, a.Outcome));

        // 10.00 of screws and 40.00 of resin; the 4 of 10 put out carry 20.00.
        Assert.Equal((50.00m, 20.00m, 30.00m), (CostOf(h.Kernel, order)!.Charged, OutputLine(h.Kernel, order).Attributed.Total, WipOf(h.Kernel, order)));
        Assert.Equal(never.Values(), h.Values());
        EveryInboxIsCaughtUp(h.Kernel);
        EveryEntryBalances(h.Kernel);
        ReplayAssert.RebuildsIdenticalState(h.Kernel);
        Close(h, Nov1);
    }

    [Fact]
    public void A_person_and_an_agent_get_the_same_answer()
    {
        // [SCENARIO] #814: one answer, whoever asks; the agent can follow it as well.
        var h = NewHarness();
        var (order, posting) = ConsumeBehindTheWorker(h);

        var person = AssertRefused(h, Notices(order, 1, 1), posting, 1, TestContexts.Default);
        var agent = AssertRefused(h, Notices(order, 1, 1), posting, 1, TestContexts.AgentForUser);

        Assert.Equal(Json(person), Json(agent));
        h.Run(OwnPostings(order), TestContexts.AgentForUser);
        h.Run(OwnPostings(order), TestContexts.AgentForUser);
        h.Run(Notices(order, 1, 1), TestContexts.AgentForUser);
        Assert.Equal(50.00m, CostOf(h.Kernel, order)!.Charged);
    }

    // --- which posting, which notice --------------------------------------------------------------------------------------------

    [Fact]
    public void The_refusal_names_the_posting_the_notice_names_not_the_first_that_waits()
    {
        // [SCENARIO] #814: MP-1 takes SCREW as the item's movement 3, line 1, and MP-2 takes RESIN as that item's movement 3,
        // line 1. The notice is RESIN's. While MP-1 waits too it is not the one named; once MP-1 is costed the notice must not
        // land on its line, which has the same numbers.
        var h = NewHarness(StockOut(Nov(1), Plant, ILine(Sw, 1m)));
        h.StopProduction();
        var order = NewKitOrder(h);
        h.Run(Consume(order, Nov(2), Comp(1, 100m)));
        var resin = PostingNo(h.Run(Consume(order, Nov(3), Comp(2, 5m, lot: "L-R1"))));
        var line = Assert.Single(NoticeOf(h, order, 1).Lines);
        Assert.Equal((3L, 1), (line.Version, line.Line));
        Assert.Equal(new StockLineRef(Sw, Plant, 3, 1), h.Kernel.State<ProductionMovementRow>(ProductionStreams.Movement(Company, order, 2))!.StockLines.Single());

        AssertRefused(h, Notices(order, 1, 1), resin, 1);
        h.Run(OwnPostings(order));
        Assert.Equal(2L, CostOf(h.Kernel, order)!.Position);
        AssertRefused(h, Notices(order, 1, 1), resin, 1);

        h.Run(OwnPostings(order));
        h.RunSimulated(Notices(order, 1, 1));
        Assert.Equal([(Sw, 10.00m), (R, 40.00m)], CostOf(h.Kernel, order)!.Lines.Select(l => (l.ItemNo!, l.Actual.Total)));
    }

    [Fact]
    public void A_notice_that_names_a_costed_and_an_uncosted_posting_is_refused_whole()
    {
        // [SCENARIO] #814: PASTE 10 × 8.00. MP-1 (1 kg, 3 Nov) is costed; the worker stops; MP-2 (1 kg, 10 Nov) waits. The
        // invoice asks 0.50 more a kg (late-cost rule 2), so one notice carries +0.50 for each. MP-1's part is not applied alone.
        var h = NewHarness(LateCostRule(2, Nov(1)), Item(Paste, "Paste", "KG", Goods, CostingMethod.Fifo));
        var po = No(h.Run(Po(V1, Nov(1), Plant, PoLine(Paste, 10m, 8.00m))), "PO");
        h.Run(IssuePo(po));
        var receipt = No(h.Run(Receive(po, Nov(1), RcLine(1, 10m))), "GR");
        var order = NewKitOrder(h);
        h.Run(Consume(order, Nov(3), Unplanned(Paste, 1m)));
        h.StopProduction();
        var waiting = PostingNo(h.Run(Consume(order, Nov(10), Unplanned(Paste, 1m))));
        h.Run(MatchInvoice(V1, "P-LATE", Nov(20), receipt, 1, 10m, 8.50m));
        Assert.Equal([0.50m, 0.50m], NoticeOf(h, order, 1).Lines.Select(l => l.Delta.Total));
        Assert.Equal((2L, 8.00m), (CostOf(h.Kernel, order)!.Position, CostOf(h.Kernel, order)!.Charged));

        AssertRefused(h, Notices(order, 1, 1), waiting, 1);

        h.Run(OwnPostings(order));
        h.RunSimulated(Notices(order, 1, 1));
        Assert.Equal([8.50m, 8.50m], CostOf(h.Kernel, order)!.Lines.Select(l => l.Actual.Total));
    }

    [Fact]
    public void A_run_is_refused_whole_for_a_later_notice_that_waits_and_the_earlier_one_can_go_alone()
    {
        // [SCENARIO] #814: two consumptions of RESIN on 3 Nov, 2 kg and 3 kg, with notices 1 (−1.00) and 2 (−1.50). Only the
        // first is costed: the run of both is refused for notice 2, as Inventory refuses such a run; notice 1 alone commits,
        // although the order has another posting that waits.
        var h = NewHarness();
        h.StopProduction();
        var order = NewKitOrder(h);
        h.Run(Consume(order, Nov(3), Comp(2, 2m, lot: "L-R1")));
        var second = PostingNo(h.Run(Consume(order, Nov(3), Comp(2, 3m, lot: "L-R1"))));
        h.Run(new AdjustProductionCost(Id(), order, 1, 1));
        h.Run(new AdjustProductionCost(Id(), order, 2, 2));

        AssertRefused(h, Notices(order, 1, 2), second, 2);
        h.RunSimulated(Notices(order, 1, 1));
        AssertRefused(h, Notices(order, 2, 2), second, 2);

        h.Run(OwnPostings(order));
        h.RunSimulated(Notices(order, 2, 2));
        Assert.Equal((40.00m, 2L), (CostOf(h.Kernel, order)!.Charged, CostOf(h.Kernel, order)!.NoticesApplied));
    }

    [Fact]
    public void A_posting_more_than_a_batch_behind_the_cost_is_still_not_costed_rather_than_missing()
    {
        // [SCENARIO] #814: the worker has been stopped for long. 1,000 time postings of 3 Nov, a full batch, stand between the
        // cost's position and the consumption the notice names, so the answer cannot come from the next batch alone; after
        // the suggestion is run once the notice still waits.
        var h = NewHarness(KWithCnc());
        h.StopProduction();
        var order = NewKitOrder(h);
        h.Run(OwnPostings(order));
        for (var i = 0; i < 1_000; i++)
        {
            h.Run(Time(order, Nov(3), Op(10, 0.01m)));
        }

        var posting = PostingNo(h.Run(Consume(order, Nov(3), Comp(2, 5m, lot: "L-R1"))));

        AssertRefused(h, Notices(order, 1, 1), posting, 1);
        h.Run(OwnPostings(order));
        Assert.Equal(1_001L, CostOf(h.Kernel, order)!.Position);
        AssertRefused(h, Notices(order, 1, 1), posting, 1);

        h.Run(OwnPostings(order));
        var before = CostOf(h.Kernel, order)!.Charged;
        h.RunSimulated(Notices(order, 1, 1));
        Assert.Equal(before - 2.50m, CostOf(h.Kernel, order)!.Charged);
    }

    [Fact]
    public void A_reversal_not_costed_yet_makes_its_notice_wait_as_any_posting()
    {
        // [SCENARIO] #814: MP-1 of 3 Nov is reversed on 4 Nov; the return's own costing sends notice 2 (+2.50). With MP-1
        // costed and notice 1 applied, notice 2 waits for the reversal, which carries the document no. of what it reverses.
        var h = NewHarness();
        h.StopProduction();
        var order = NewKitOrder(h);
        var posting = PostingNo(h.Run(Consume(order, Nov(3), Comp(2, 5m, lot: "L-R1"))));
        h.Run(ReversePosting(posting, Nov(4)));
        Assert.Equal((Nov(4), 2.50m), (NoticeOf(h, order, 2).Date, Assert.Single(NoticeOf(h, order, 2).Lines).Delta.Total));
        h.Run(OwnPostings(order));
        h.Run(OwnPostings(order));
        h.Run(Notices(order, 1, 1));
        Assert.Equal(40.00m, CostOf(h.Kernel, order)!.Charged);

        AssertRefused(h, Notices(order, 2, 2), posting, 2);

        h.Run(OwnPostings(order));
        h.RunSimulated(Notices(order, 2, 2));
        Assert.Equal(0.00m, CostOf(h.Kernel, order)!.Charged);
    }

    [Fact]
    public void A_cycle_settlements_notice_waits_for_the_posting_it_names_too()
    {
        // [SCENARIO] #814: a cycle settlement names the item and location in the line's note, not in the source, and notifies
        // every order that consumed a member. MO-3, outside the cycle, took SOLVENT 10 on 20 Dec at 2.00 and has not costed it
        // when December is settled at 2.30.
        var h = CycHarness(null, GStock());
        Cyc(h, new CycRun(ThroughStep: 3));
        h.StopProduction();
        var order = OrderNo(h.Run(CreateOrder(K, 10m, Dec(10))));
        h.Run(Release(order, Dec(10)));
        var posting = PostingNo(h.Run(Consume(order, Dec(20), Unplanned(Solvent, 10m, lot: "S-2"))));
        h.Run(CycData.Settle(Solvent, Dec26));
        var notice = NoticeOf(h, order, 1);
        Assert.StartsWith("cycle:", notice.Source, StringComparison.Ordinal);
        var delta = Assert.Single(notice.Lines).Delta.Total;
        Assert.NotEqual(0m, delta);

        AssertRefused(h, Notices(order, 1, 1), posting, 1);

        h.Run(OwnPostings(order));
        h.Run(OwnPostings(order));
        var provisional = CostOf(h.Kernel, order)!.Charged;
        h.RunSimulated(Notices(order, 1, 1));
        Assert.Equal(provisional + delta, CostOf(h.Kernel, order)!.Charged);
    }

    // --- beside the other refusals ------------------------------------------------------------------------------------------------

    [Fact]
    public void The_refusal_and_its_reverse_each_say_what_goes_first()
    {
        // [SCENARIO] #814: consumptions of 3 Nov (costed) and 4 Nov (not), with a notice each. The posting of 4 Nov must wait
        // for the notice of 3 Nov (production.source-pending); the notice of 4 Nov must wait for its posting. Neither text may
        // send the reader the wrong way.
        var h = NewHarness();
        h.StopProduction();
        var order = NewKitOrder(h);
        h.Run(Consume(order, Nov(3), Comp(2, 2m, lot: "L-R1")));
        var second = PostingNo(h.Run(Consume(order, Nov(4), Comp(2, 3m, lot: "L-R1"))));
        h.Run(OwnPostings(order));
        h.Run(OwnPostings(order));
        var noticesFirst = Assert.Single(h.Refuse(OwnPostings(order)).Errors);
        Assert.Equal(("production.source-pending", "notices-first"), (noticesFirst.Code, noticesFirst.Rule));

        // A run ends with its first date, so the notice of 4 Nov does not hold back the one of 3 Nov.
        var applied = Assert.Single(Emitted<ProductionCostApplied>(h.RunSimulated(Notices(order, 1, 2))));
        Assert.Equal((1L, 1L, Nov(3)), (applied.FromNotice, applied.ToNotice, applied.BatchDate));

        var postingsFirst = AssertRefused(h, Notices(order, 2, 2), second, 2);
        Assert.NotEqual(noticesFirst.Message, postingsFirst.Message);
        Assert.NotEqual(noticesFirst.Suggestion!.Reason, postingsFirst.Suggestion!.Reason);

        h.Run(OwnPostings(order));
        h.RunSimulated(Notices(order, 2, 2));
        Assert.Equal(40.00m, CostOf(h.Kernel, order)!.Charged);
    }

    [Fact]
    public void A_run_that_does_not_start_at_the_next_notice_is_stale_whatever_it_names()
    {
        // [SCENARIO] #814 leaves production.stale-batch as it is: the worker drops a stale batch, so it must stay one when the
        // notice's posting is not costed either.
        var h = NewHarness();
        h.StopProduction();
        var order = NewKitOrder(h);
        h.Run(Consume(order, Nov(3), Comp(2, 2m, lot: "L-R1")));
        h.Run(Consume(order, Nov(3), Comp(2, 3m, lot: "L-R1")));
        Assert.Equal(2L, NoticesSent(h, order));

        var error = Assert.Single(h.Refuse(Notices(order, 2, 2)).Errors);

        Assert.Equal(("production.stale-batch", "sources.fromNotice"), (error.Code, error.Field));
    }

    [Fact]
    public void At_month_end_the_command_the_blocked_close_asks_for_is_refused_not_thrown()
    {
        // [SCENARIO] #814 where a person meets it. The worker is behind by a consumption of 3 Dec, whose notice 1 has come;
        // then November's fixed overhead is settled, which sends notice 2 of 30 Nov. November cannot close and the close asks
        // for production.adjust-cost. The next notice by number is the December one. The December posting cannot go first here
        // either, because notice 2 is dated before it; which of them should is not #814's question, and this test does not
        // answer it. It says only that the person is refused, where the command threw.
        var h = NewHarness([.. KWithCnc(), FixedOhCnc()]);
        var order = KOrder(h, 10m, Nov(4), 3.5m);
        h.StopProduction();
        var posting = PostingNo(h.Run(Consume(order, Dec(3), Comp(2, 5m, lot: "L-R1"))));
        h.Run(Expense(Nov(15), 35.00m));
        h.Run(FixedOverheadPassKit.Settle(Nov1, 35.00m));
        Assert.Equal((Dec(3), Nov(30)), (NoticeOf(h, order, 1).Date, NoticeOf(h, order, 2).Date));
        AssertBlocks(h, Nov1, Cost(order, Nov(30)));

        AssertRefused(h, Notices(order, 1, 1), posting, 1);

        AssertBlocks(h, Nov1, Cost(order, Nov(30)));
    }

    // --- what is not refused as "not costed yet" --------------------------------------------------------------------------------

    [Theory]
    [InlineData("a movement the item never had", Sw, Plant, 90, 0)]
    [InlineData("a line the posting does not have", Sw, Plant, 0, 6)]
    [InlineData("another item with the same numbers", R, Plant, 0, 0)]
    [InlineData("another location with the same numbers", Sw, Shop, 0, 0)]
    public void A_line_that_does_not_exist_is_a_bug_and_one_not_costed_yet_is_a_refusal(string named, string item, string location, int versionsOn, int linesOn)
    {
        // [SCENARIO] #814: "still told apart". One order, one posting (SCREW 5), one inbox; the notice in it names the
        // posting's line, or a line no posting has. The second is refused neither before nor after the posting is costed: it
        // throws, as docs/system says of a notice that names no stock line of the order.
        var h = NewHarness();
        h.StopProduction();
        var order = NewKitOrder(h);
        var posting = PostingNo(h.Run(Consume(order, Nov(3), Comp(1, 5m))));
        var line = h.Kernel.State<ProductionMovementRow>(ProductionStreams.Movement(Company, order, 2))!.StockLines.OfType<StockLineRef>().Single();
        Assert.Equal(0L, NoticesSent(h, order));
        void Seed(string source, long version, int no)
        {
            var target = InventoryM2Streams.ProductionTarget(order);
            h.Kernel.SeedRecord(InventoryM2Streams.CostNotice(Company, target, 1), new CostNoticeState(target, 1, source, Nov(3), [new CostNoticeLine(version, no, new CostElements(Material: 1m))]));
            h.Kernel.SeedRecord(InventoryM2Streams.CostInbox(Company, target), new CostInboxState(target, 1, 0, Nov(3)));
        }

        void SeedReal() => Seed($"stock:{line.ItemNo}:{line.LocationCode}", line.Version, line.Line);
        void AssertBug()
        {
            Seed($"stock:{item}:{location}", line.Version + versionsOn, line.Line + linesOn);
            var before = Everything(h.Kernel);
            var command = CommandPlan.Of(Notices(order, 1, 1));
            foreach (var bug in new[]
            {
                Assert.Throws<InvalidOperationException>(() => h.Kernel.Simulate(TestContexts.Default, command)),
                Assert.Throws<InvalidOperationException>(() => h.Kernel.Execute(TestContexts.Default, command)),
            })
            {
                Assert.True(bug.Message.Contains($"v{line.Version + versionsOn}/{line.Line + linesOn}", StringComparison.Ordinal), $"{named}: {bug.Message}");
            }

            Assert.Equal(before, Everything(h.Kernel));
        }

        AssertBug();
        SeedReal();
        AssertRefused(h, Notices(order, 1, 1), posting, 1);

        h.Run(OwnPostings(order));
        h.Run(OwnPostings(order));
        AssertBug();
        SeedReal();
        h.RunSimulated(Notices(order, 1, 1));
        Assert.Equal(1.50m, CostOf(h.Kernel, order)!.Charged);
    }

    [Fact]
    public void A_fixed_overhead_notice_names_no_posting_and_is_applied_while_postings_wait()
    {
        // [SCENARIO] #814: only a notice that names an uncosted posting is refused. A fixed overhead settlement's names none,
        // so it commits as before, and the worker then costs the postings to what it would have been in its own order.
        static (ManufacturingHarness H, string Order) Company(bool stopped)
        {
            var h = NewHarness([.. KWithCnc(), FixedOhCnc()]);
            if (stopped)
            {
                h.StopProduction();
            }

            var order = KOrder(h, 10m, Nov(4), 3.5m);
            h.Run(Expense(Nov(15), 35.00m));
            h.Run(FixedOverheadPassKit.Settle(Nov1, 35.00m));
            return (h, order);
        }

        var (never, _) = Company(stopped: false);
        var (h, order) = Company(stopped: true);
        Assert.StartsWith("overhead:", NoticeOf(h, order, 1).Source, StringComparison.Ordinal);
        Assert.Null(CostOf(h.Kernel, order));

        h.RunSimulated(Notices(order, 1, 1));

        Assert.Equal((0L, 1L), (CostOf(h.Kernel, order)!.Position, CostOf(h.Kernel, order)!.NoticesApplied));
        h.StartProduction();
        Assert.Equal(never.Values(), h.Values());
    }
}
