using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Manufacturing.Tests.LateNotice;
using static NewDay.Modules.Manufacturing.Tests.FixedOverheadPassKit;
using static NewDay.Modules.Manufacturing.Tests.LateNotice.LateNoticeKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.NotCosted.NotCostedKit;

namespace NewDay.Modules.Manufacturing.Tests.CostSequence;

/// <summary>
/// The edges of erratum E14's amendment (#879) that the histories of #879 do not reach, because there every posting has a date
/// of its own and every notice names one posting: where a batch of rows ends, where a run of notices ends, and a notice that
/// waits for two postings. In each, the order has CNC time of 4 Dec and RESIN of 7 Dec costed (rows 1 to 3, notice 1) when the
/// worker falls behind; what waits is of 12 Jan, and December's fixed overhead, dated 31 Dec, is settled last. So the last
/// notice is dated before the rows that wait, and it does not name a posting. Then what a person is told in these states: the
/// refusals lead out of each of them, and none says that all is done while something waits.
/// </summary>
public sealed class CostSequenceTests
{
    public static TheoryData<string> Histories => LateNoticeKit.Histories;

    /// <summary>
    /// Freight entered on 12 Jan, RESIN taken on that day, and December's overhead: notice 2 names a costed posting, notice 3 the
    /// RESIN that waits (MP-3, row 4), both of 12 Jan; notice 4, of 31 Dec, names none.
    /// </summary>
    private static Command[] FreightResinDecember() => [ChargeInvoice(V4, "V4-1", Jan(12), "GR-2", 1, 2.00m), Resin(), December()];

    private static ManufacturingHarness Company(bool behind)
    {
        var h = NewHarness([CreateV4(), LateCostRule(2, Nov(1)), .. KWithCnc(), FixedOhCnc(), Expense(Dec(15), 35.00m)]);
        Post(
            h,
            CreateOrder(K, 10m, Dec(1)), Release(Mo1, Dec(1)), Time(Mo1, Dec(4), Op(10, 3.5m)),
            Consume(Mo1, Dec(7), Comp(2, 0.5m, lot: "L-R1")));
        Assert.Equal((3L, null), (CostOf(h.Kernel, Mo1)!.Position, FactsOf(h).PendingDate));
        if (behind)
        {
            h.StopProduction();
        }

        return h;
    }

    private static ManufacturingHarness Company(bool behind, Command[] waiting)
    {
        var h = Company(behind);
        Post(h, waiting);
        return h;
    }

    private static Command December() => FixedOverheadPassKit.Settle(Dec1, 35.00m);

    private static Command Resin() => Consume(Mo1, Jan(12), Comp(2, 0.5m, lot: "L-R1"));

    private static Command Screws() => Consume(Mo1, Jan(12), Comp(1, 5m));

    /// <summary>What the worker sends once it is started: the rows of a batch, or the notices of a run.</summary>
    private static string[] SentBy(ManufacturingHarness h)
    {
        var before = h.ProductionAttempts.Count;
        CatchUp(h);
        return [.. h.ProductionAttempts.Skip(before).Select(a => $"{(a.FromNotice is { } n ? $"notices {n}-{a.ToNotice}" : $"rows {a.FromVersion}-{a.ToVersion}")} {a.Outcome}")];
    }

    [Fact]
    public void A_batch_of_rows_ends_at_the_posting_the_next_notice_names()
    {
        // [SCENARIO] #879, E14: "up to and including that posting and no further". RESIN (row 4) and SCREWs (row 5) are taken on
        // one day. Notice 2 names the RESIN. After row 4 nothing waits any more, so the notices go before row 5.
        var h = Company(behind: true, [Resin(), Screws(), December()]);
        Assert.Equal((2, Jan(12), Dec(31)), (FactsOf(h).Notices.Count, NoticeOf(h, Mo1, 2).Date, NoticeOf(h, Mo1, 3).Date));

        // By hand, whether or not the person names a last row beyond it.
        foreach (var command in new[] { OwnPostings(Mo1), OwnPostings(Mo1) with { FromVersion = 4, ToVersion = 5 } })
        {
            var applied = Assert.Single(Emitted<ProductionCostApplied>(h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(command))));
            Assert.Equal((4L, 4L), (applied.FromVersion, applied.ToVersion));
        }

        Assert.Equal(["rows 4-4 Committed", "notices 2-2 Committed", "notices 3-3 Committed", "rows 5-5 Committed"], SentBy(h));
        AssertCaughtUp(h);
        AssertSameAmounts(Company(behind: false, [Resin(), Screws(), December()]), h);
    }

    [Fact]
    public void After_that_posting_the_rows_wait_for_the_notices_again()
    {
        // [SCENARIO] #879: the exception ends with the wait. With row 4 costed notice 2 can be applied, and notice 3 is dated
        // before row 5, so row 5 is refused production.source-pending as ever until both are.
        var h = Company(behind: true, [Resin(), Screws(), December()]);
        h.RunSimulated(OwnPostings(Mo1));

        Assert.Equal("production.source-pending", Assert.Single(h.Refuse(OwnPostings(Mo1)).Errors).Code);

        h.RunSimulated(Notices(Mo1, 2, 2));
        Assert.Equal("production.source-pending", Assert.Single(h.Refuse(OwnPostings(Mo1)).Errors).Code);
        h.RunSimulated(Notices(Mo1, 3, 3));
        h.RunSimulated(OwnPostings(Mo1));
        AssertCaughtUp(h);
    }

    [Fact]
    public void The_workers_run_of_notices_ends_before_one_that_waits()
    {
        // [SCENARIO] #879: notices 2 and 3 are both of 12 Jan, so they are one run. Notice 2 (freight entered on the day) names the
        // RESIN of 7 Dec, which is costed; notice 3 names that of 12 Jan, which is not. The worker does not send the run that
        // would be refused whole (#814): it applies notice 2 alone, costs the posting, then goes on.
        var h = Company(behind: true, FreightResinDecember());
        Assert.Equal([Jan(12), Jan(12), Dec(31)], FactsOf(h).Notices.OrderBy(n => n.N).Select(n => n.Date));
        Assert.Equal([[], ["MP-3"]], new[] { 2, 3 }.Select(n => NotCostedOf(FactsOf(h), NoticeOf(h, Mo1, n)).Select(r => r.DocumentNo!).ToArray()));
        AssertRefused(h, Notices(Mo1, 2, 3), "MP-3", 3);

        Assert.Equal(["notices 2-2 Committed", "rows 4-4 Committed", "notices 3-3 Committed", "notices 4-4 Committed"], SentBy(h));
        AssertCaughtUp(h);
        AssertSameAmounts(Company(behind: false, FreightResinDecember()), h);
    }

    [Fact]
    public void A_notice_that_names_two_postings_waits_for_both()
    {
        // [SCENARIO] #879 and #814: RESIN's own costing was behind too, so it costs the two consumptions of 12 Jan (rows 4 and 5)
        // in one batch and sends one notice that names both. The refusal names the first that waits, then the second; the
        // worker's batch ends at the second and leaves the SCREWs of the same day (row 6) for after the notices.
        var h = Company(behind: true);
        h.StopCosting();
        Post(h, Resin(), Resin(), Screws());
        h.StartCosting();
        Post(h, December());
        Assert.Equal(["MP-3", "MP-4"], NotCostedOf(FactsOf(h), NoticeOf(h, Mo1, 2)).Select(r => r.DocumentNo));
        Assert.True(IsTheState(FactsOf(h)));

        AssertRefused(h, Notices(Mo1, 2, 2), "MP-3", 2);
        var first = Assert.Single(Emitted<ProductionCostApplied>(h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(OwnPostings(Mo1)))));
        Assert.Equal((4L, 5L), (first.FromVersion, first.ToVersion));
        h.RunSimulated(OwnPostings(Mo1) with { FromVersion = 4, ToVersion = 4 });
        AssertRefused(h, Notices(Mo1, 2, 2), "MP-4", 2);

        Assert.Equal(["rows 5-5 Committed", "notices 2-2 Committed", "notices 3-3 Committed", "rows 6-6 Committed"], SentBy(h));
        AssertCaughtUp(h);
        AssertSameAmounts(Company(behind: false, [Resin(), Resin(), Screws(), December()]), h);
    }

    [Fact]
    public void The_two_refusals_do_not_send_a_person_from_one_to_the_other()
    {
        // [SCENARIO] MF347 (#814, #879): all the notices at once are refused because of MP-3, and MP-3 because of the notices. The
        // refusal of the notices says both steps, in the order that works, so a person who follows it reaches the end.
        var h = Company(behind: true, FreightResinDecember());
        var refused = AssertRefused(h, Notices(Mo1, 2, 4), "MP-3", 3);
        Assert.Equal("production.source-pending", Assert.Single(h.Refuse(OwnPostings(Mo1)).Errors).Code);
        Assert.Equal(
            "First apply any waiting cost notices numbered below 3. Then cost the order's own postings: adjust the cost of order MO-1 with the notice run left empty.",
            refused.Suggestion!.Reason);

        h.RunSimulated(Notices(Mo1, 2, 2));
        h.RunSimulated(OwnPostings(Mo1));
        Assert.Equal(4L, CostOf(h.Kernel, Mo1)!.Position);
        h.RunSimulated(Notices(Mo1, 3, 4)); // it ends with its first date
        h.RunSimulated(Notices(Mo1, 4, 4));

        AssertCaughtUp(h);
        AssertSameAmounts(Company(behind: false, FreightResinDecember()), h);
    }

    [Theory]
    [MemberData(nameof(Histories))]
    public void A_person_who_does_what_the_refusal_says_gets_every_history_costed(string history)
    {
        // [SCENARIO] MF347 in the histories of #879: with the worker stopped, the person gives all the notices that wait and, when
        // they are refused, does what the next step says and nothing else.
        var h = Behind(Of(history));
        for (var round = 1; FactsOf(h).PendingDate is not null; round++)
        {
            Assert.True(round <= 10, "The refusals lead nowhere.");
            var sent = h.Execute(Waiting(h) is { Length: > 0 } all ? Notices(Mo1, all[0], all[^1]) : OwnPostings(Mo1));
            if (sent.Committed)
            {
                continue;
            }

            // "First apply any waiting cost notices numbered below {notice}."
            var notice = long.Parse(Arg(Assert.Single(sent.Errors), "notice"), CultureInfo.InvariantCulture);
            while (Waiting(h)[0] < notice)
            {
                h.RunSimulated(Notices(Mo1, Waiting(h)[0], notice - 1));
            }

            // "Then cost the order's own postings: adjust the cost of order {order} with the notice run left empty."
            h.RunSimulated(OwnPostings(Mo1));
        }

        AssertCaughtUp(h);
        AssertSameAmounts(NeverBehind(Of(history)), h);

        static long[] Waiting(ManufacturingHarness h) => [.. FactsOf(h).Notices.Select(n => n.N).Order()];
    }

    [Fact]
    public void With_no_posting_left_to_cost_the_empty_run_names_the_notices_that_wait()
    {
        // [SCENARIO] MF348: every posting is costed and only December's overhead, notice 2, waits. The empty run costs postings, so
        // it has nothing to do, but it does not say that the cost is up to date; what it suggests commits. Then it says so.
        var h = Company(behind: true, [December()]);

        var error = Assert.Single(h.Refuse(OwnPostings(Mo1)).Errors);
        Assert.Equal(("production.cost-up-to-date", "orderNo", "cost-pending"), (error.Code, error.Field, error.Rule));
        Assert.Equal((Mo1, "2"), (Arg(error, "order"), Arg(error, "notice")));
        Assert.Equal("The postings of MO-1 are costed, but its cost notices from 2 on wait to be applied.", error.Message);
        Assert.Equal((NextCommand, "Apply the next cost notices of MO-1: adjust its cost with the notice run 2 to 2."), (error.Suggestion?.Command, error.Suggestion?.Reason));

        h.RunSimulated(Notices(Mo1, 2, 2));
        AssertCaughtUp(h);
        var done = Assert.Single(h.Refuse(OwnPostings(Mo1)).Errors);
        Assert.Equal(("production.cost-up-to-date", "The cost of MO-1 is up to date."), (done.Code, done.Message));
        Assert.Null(done.Suggestion);
        Assert.Equal(["order"], done.Args!.Keys);
    }
}
