using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.CycData;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReversedOutput.ReversedOutputKit;

namespace NewDay.Modules.Manufacturing.Tests.ReversedOutput;

/// <summary>
/// #910 beyond the ruling's examples: no period that takes the entry (MF366), the next output posted before the workers ran
/// (MF367), one posting of several outputs (MF368), explain when a line books only a change (MF369), a cycle order closed with
/// no good output (MF371), and a posting with standard and other outputs (MF374).
/// </summary>
public sealed class ReversedOutputCostingTests
{
    internal const string Dust = "DUST";
    internal const string Thinner = "THINNER";

    /// <summary>The bought kits' receipt: the screws' is GR-1.</summary>
    internal const string KitReceipt = "GR-2";

    // --- MF366 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task MF366_with_no_period_that_takes_it_the_difference_waits_in_work_in_progress_until_one_is_opened()
    {
        // [SCENARIO] MF366 (rule 7): example C, 10 out, closed on 10 Nov with 4.00 booked. Freight of 4.00 on the bought kits, which
        // the reversal took, is dated 20 Dec 2027. That is the last month with a period, and it takes cost.adjust only.
        var h = Harness();
        var x = BoughtKits(h);
        Out(h, x.Order, Nov(7), 10m);
        h.Run(CloseOrder(x.Order, Nov(10)));
        var (freight, opened) = (new DateOnly(2027, 12, 20), new DateOnly(2028, 1, 1));
        h.Stop();
        h.Run(ChargeInvoice(V4, "V4-1", freight, KitReceipt, 1, 4.00m));
        h.Run(new SoftClosePeriod(Id(), new DateOnly(2027, 12, 1), ["cost.adjust"]));

        h.Start();

        // The freight is on the order, and the order waits.
        Assert.Equal(new Balances(-10.00m, 4.00m, 10.00m, 4.00m, 4.00m), Of(h));
        var inbox = h.Kernel.State<CostInboxState>(InventoryM2Streams.CostInbox(Company, InventoryM2Streams.ProductionTarget(x.Order)))!;
        var next = inbox.Applied + 1;
        var error = Error(h.Refuse(new AdjustProductionCost(Id(), x.Order, Sources: new CostNoticeRun(next, next))), PeriodErrorCodes.NotOpen, "orderNo");
        Assert.Equal(("2027-12-20", "period.open"), (Arg(error, "date"), error.Suggestion?.Command));

        h.Run(new OpenPeriod(Id(), opened, new DateOnly(2028, 1, 31)));

        Assert.Equal(new Balances(-10.00m, 0.00m, 10.00m, 4.00m, 8.00m), Of(h));
        Assert.Equal((4.00m, 4.00m), (On(h, Nov(10), CostDifference, x.Order), On(h, opened, CostDifference, x.Order)));
        await AssertAtRestAsync(h);
    }

    // --- MF367 --------------------------------------------------------------------------------------------------------------

    public static TheoryData<string, bool> Behind()
    {
        var data = new TheoryData<string, bool>();
        foreach (var example in new[] { "A", "B", "C" })
        {
            data.Add(example, false);
            data.Add(example, true);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Behind))]
    public async Task MF367_the_next_output_before_the_workers_ran_takes_its_share_of_the_orders_cost_and_ends_as_after_them(string example, bool closedToo)
    {
        // [SCENARIO] MF367: the reversal, then all that was still to come of the order is put out, and with closedToo the close, before
        // any of it is costed. The output is posted at its share of what the order took: the reversal's units are not in it, although
        // in example C they cost 4.00 more. In the end the same as with the workers running all along.
        var (kits, posted, open) = example switch
        {
            "A" => (1m, 5.00m, new Balances(-10.00m, 0.00m, 5.00m, 5.00m, 0.00m)),
            "B" => (4m, 4.00m, new Balances(-10.00m, 0.00m, 6.00m, 4.00m, 0.00m)),
            _ => (10m, 10.00m, new Balances(-10.00m, 4.00m, 10.00m, 4.00m, 0.00m)),
        };
        var closed = open with { Wip1520 = 0.00m, CostDifference4059 = open.Wip1520 };
        async Task<ManufacturingHarness> HistoryAsync(bool behind)
        {
            var h = Harness();
            if (behind)
            {
                h.Stop();
            }

            var x = example switch
            {
                "A" => ExampleA(h),
                "B" => ExampleB(h),
                _ => BoughtKits(h),
            };
            Assert.Equal(posted, NetOf(h.Run(Output(x.Order, Nov(7), kits)), FinishedGoods).Sum(l => l.Amount));
            if (!closedToo)
            {
                h.Start();
                Assert.Equal(open, Of(h));
                await AssertAtRestAsync(h);
            }

            h.Run(CloseOrder(x.Order, Nov(10)));
            h.Start();
            Assert.Equal(closed, Of(h));
            Assert.Equal(closed.CostDifference4059, On(h, Nov(10), CostDifference, x.Order));
            await AssertAtRestAsync(h);
            return h;
        }

        await HistoryAsync(behind: false);
        AssertASecondRunPostsNothing(await HistoryAsync(behind: true));
    }

    // --- MF368 --------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// MF368 (a) up to the reversal: 100 screws (10.00); MP-2 puts out 4 kits (3.20) and 4 dust (2.00), all of them issued; then
    /// 4 kits are bought for 8.00 and 4 dust received at 4.00.
    /// </summary>
    internal static (ManufacturingHarness H, string Order, string Both) KitsAndDust()
    {
        var h = Harness(
            Item(Dust, "Dust", "PCS", Goods, CostingMethod.Average),
            CoBom(K, "V3", Nov(2), [Line(ScrewF, 10m).WithAbnormalTolerance(10000m)], [new BomOutput(K, 1m), new BomOutput(Dust, 1m, BomOutputRole.ByProduct, FixedValue: 0.50m)], new BomAllocation(AllocationMethod.Physical)),
            Certify(K, "V3"));
        var order = OrderNo(h.Run(CoOrder(K, 10m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        h.Run(Consume(order, Nov(2), Comp(1, 100m)));
        var both = PostingNo(h.Run(OutputLines(order, Nov(3), OutLine(1, 4m), OutLine(2, 4m))));
        h.Run(StockOut(Nov(4), Plant, ILine(K, 4m), ILine(Dust, 4m)));
        BuyKits(h, Nov(5), 4m, 2.00m);
        h.Run(StockIn(Nov(5), Plant, RLine(Dust, 4m, 1.00m)));
        return (h, order, both);
    }

    /// <summary>MF361's company and its recovery order: 80 SPENT and an hour, 190.00, for SOLVENT 40 (a cycle member) and THINNER 40 (none).</summary>
    internal static (ManufacturingHarness H, string Order) Recovery()
    {
        var h = CycHarness(
            new CycGivens(WithSolventBom: false),
            Item(Thinner, "Thinner", "L", Goods, CostingMethod.Fifo),
            CoBom(Solvent, V1Code, Oct(1), [Line(Spent, 80m)], [new BomOutput(Solvent, 40m).WithProvisionalUnitCost(2.00m), new BomOutput(Thinner, 40m)], new BomAllocation(AllocationMethod.Physical)),
            Certify(Solvent, V1Code),
            Routing(Solvent, V1Code, Oct(1), 1m, new RoutingOperation(10, Rec, "Recovery", RunHours: 1m)),
            CertifyRouting(Solvent, V1Code));
        Cyc(h, new CycRun(ThroughStep: 2));
        var order = OrderNo(h.Run(CoOrder(Solvent, 1m, Dec(3))));
        h.Run(Release(order, Dec(3)));
        h.Run(Consume(order, Dec(4), Comp(1, 80m, lot: "SP-1")));
        h.Run(Time(order, Dec(4), Op(10, 1m)));
        return (h, order);
    }

    /// <summary>MF361 up to the reversal: only THINNER 40 is put out (95.00) and issued; 40 are received for 200.00, and the output is reversed from those.</summary>
    internal static (ManufacturingHarness H, string Order) RecoveryWithThinnerReversed()
    {
        var (h, order) = Recovery();
        var posted = PostingNo(h.Run(OutputLines(order, Dec(5), OutLine(2, 40m))));
        h.Run(StockOut(Dec(6), Plant, ILine(Thinner, 40m)));
        h.Run(StockIn(Dec(7), Plant, RLine(Thinner, 40m, 5.00m)));
        h.Run(ReversePosting(posted, Dec(8)));
        return (h, order);
    }

    [Fact]
    public async Task MF368_each_output_of_a_reversed_posting_has_its_own_difference()
    {
        // [SCENARIO] MF368 (a): the reversal takes the bought kits and the received dust. Freight of 4.00 on the bought kits is the
        // kits' alone.
        var (h, order, both) = KitsAndDust();

        h.Run(ReversePosting(both, Nov(6)));

        await AssertDifferencesAsync(kits: 4.80m, dust: 2.00m, wip: 16.80m);

        h.Run(ChargeInvoice(V4, "V4-1", Nov(6), KitReceipt, 1, 4.00m));

        await AssertDifferencesAsync(kits: 8.80m, dust: 2.00m, wip: 20.80m);

        h.Run(OutputLines(order, Nov(7), OutLine(1, 10m), OutLine(2, 10m)));

        Assert.Equal((5.00m, 5.00m), (StockBalance(h.Kernel, FinishedGoods, K, Plant), Inv(h.Kernel, Dust)));
        await AssertDifferencesAsync(kits: 8.80m, dust: 2.00m, wip: 10.80m);

        h.Run(CloseOrder(order, Nov(10)));

        await AssertDifferencesAsync(kits: 8.80m, dust: 2.00m, wip: 0.00m);
        Assert.Equal(10.80m, ByOrder(h.Kernel, CostDifference, order));
        var facts = await FactsAsync(h, Nov(10), 10.80m);
        Assert.Equal([$"{both} ({order}, {K}, 2026-11-06)", $"{both} ({order}, {Dust}, 2026-11-06)"], Values(facts, ReversalDifferenceFacts.Output));
        Assert.Equal(["3.20", "2.00"], Values(facts, ReversalDifferenceFacts.Posted));
        Assert.Equal(["12.00", "4.00"], Values(facts, ReversalDifferenceFacts.Cost));
        EveryEntryBalances(h.Kernel);
        EveryInboxIsCaughtUp(h.Kernel);
        AssertASecondRunPostsNothing(h);

        async Task AssertDifferencesAsync(decimal kits, decimal dust, decimal wip)
        {
            var cost = CostOf(h.Kernel, order)!;
            Assert.Equal((kits, dust), (Reversed(cost, K).ReversalDifference, Reversed(cost, Dust).ReversalDifference));
            Assert.Equal(wip, WipOf(h.Kernel, order));
            Assert.All(await All<WipReconciliationRow>(h.Kernel, ProductionReadNames.WipReconciliation), r => Assert.Equal(0m, r.Difference));
        }
    }

    [Fact]
    public async Task MF368_a_cycle_output_reversed_in_the_same_posting_keeps_the_rules_of_the_cycle()
    {
        // [SCENARIO] MF368 (b, rule 10): MF361's order took 190.00 and puts out SOLVENT 40 (a cycle output, 80.00) and THINNER 40 (no
        // member, 110.00) in one posting. Both are issued, 40 of each are received for 200.00, and the posting is reversed from those.
        // THINNER's 90.00 is reversal difference; SOLVENT's units stay in the order's shared cost, as before #910.
        var (h, order) = Recovery();
        var both = PostingNo(h.Run(OutputLines(order, Dec(5), OutLine(1, 40m, "S-2"), OutLine(2, 40m))));
        h.Run(StockOut(Dec(6), Plant, ILine(Solvent, 40m, "S-2"), ILine(Thinner, 40m)));
        h.Run(StockIn(Dec(7), Plant, RLine(Solvent, 40m, 5.00m, "S-2"), RLine(Thinner, 40m, 5.00m)));

        h.Run(ReversePosting(both, Dec(8)));

        var cost = CostOf(h.Kernel, order)!;
        var (solvent, thinner) = (Reversed(cost, Solvent), Reversed(cost, Thinner));
        Assert.Equal((true, 80.00m, 0.00m), (solvent.Cycle, solvent.Posted, solvent.ReversalDifference));
        Assert.Equal((false, 110.00m, 90.00m), (thinner.Cycle, thinner.Posted, thinner.ReversalDifference));
        Assert.Equal((190.00m + 200.00m, 190.00m + 120.00m + 90.00m), (cost.SharedPool.Total, WipOf(h.Kernel, order)));
        Assert.All(await All<WipReconciliationRow>(h.Kernel, ProductionReadNames.WipReconciliation), r => Assert.Equal(0m, r.Difference));
        EveryEntryBalances(h.Kernel);
        EveryInboxIsCaughtUp(h.Kernel);
    }

    internal static ProductionOutputCost Reversed(ProductionCostState cost, string item) => Assert.Single(cost.Outputs, o => o.Reversed && o.ItemNo == item);

    // --- MF369 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task MF369_explain_of_a_change_and_of_a_reopen_says_what_was_booked_before()
    {
        // [SCENARIO] MF369 on example B: closed with 2.67; the late 3.00 adds 2.00; the reopen takes 4.67 back. Each line names MP-2, its
        // posted 4.00 and what the units cost now; the second and the third also what was booked before.
        var h = Harness();
        var x = ExampleB(h);
        h.Run(CloseOrder(x.Order, Nov(10)));
        h.Run(LateCost(Dec(5), 3.00m));
        h.Run(new ReopenProductionOrder(Id(), x.Order, Dec(12)));

        await AssertExplainedAsync(h, x, Nov(10), 2.67m, cost: "6.67", before: null);
        await AssertExplainedAsync(h, x, Dec(5), 2.00m, cost: "8.67", before: "2.67");
        await AssertExplainedAsync(h, x, Dec(12), -4.67m, cost: "8.67", before: "4.67");
    }

    [Fact]
    public async Task MF369_a_difference_that_a_later_cost_ends_is_taken_back_and_explained()
    {
        // [SCENARIO] MF369 on example C: closed with 4.00; then the bought kits are invoiced at 1.00 instead of 2.00, so the units the
        // reversal took cost what the output was posted at. The 4.00 comes back, and its line still says where it came from.
        var h = Harness();
        var x = BoughtKits(h);
        Out(h, x.Order, Nov(7), 10m);
        h.Run(CloseOrder(x.Order, Nov(10)));

        h.Run(MatchInvoice(V1, "V1-1", Dec(5), KitReceipt, 1, 4m, 1.00m));

        Assert.Equal((0.00m, 0.00m), (ByOrder(h.Kernel, CostDifference, x.Order), WipOf(h.Kernel, x.Order)));
        await AssertExplainedAsync(h, x, Dec(5), -4.00m, cost: "4.00", before: "4.00");
        await AssertAtRestAsync(h);
    }

    /// <summary>The order's one line on 4059 on <paramref name="date"/>: the amount, the reversed MP-2 with its posted 4.00, the units' cost, and what was booked before.</summary>
    private static async Task AssertExplainedAsync(ManufacturingHarness h, Case x, DateOnly date, decimal amount, string cost, string? before)
    {
        var facts = await FactsAsync(h, date, amount);

        Assert.Equal($"{x.Reversed} ({x.Order}, {K}, 2026-11-06)", Assert.Single(Values(facts, ReversalDifferenceFacts.Output)));
        Assert.Equal(("4.00", cost), (Assert.Single(Values(facts, ReversalDifferenceFacts.Posted)), Assert.Single(Values(facts, ReversalDifferenceFacts.Cost))));
        Assert.Equal(before is null ? [] : [before], Values(facts, ReversalDifferenceFacts.Before));
    }

    // --- MF371 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task MF371_a_cycle_order_closed_with_no_good_output_has_the_difference_in_its_abnormal_loss_only()
    {
        // [SCENARIO] MF371 (rules 5 and 10): MF361's order, closed after the reversal. All of it is abnormal loss: the 190.00 it took
        // and the 105.00 the reversal's units cost beyond the 95.00 posted. A person settles December with fixed values, which books
        // what is left of an order's shared cost: nothing, for the difference is not part of it.
        var (h, order) = RecoveryWithThinnerReversed();
        h.Run(CloseOrder(order, Dec(10)));
        h.Today = Jan(1);
        h.Quiesce();
        AssertAllIsLost();

        var result = SettleSimulated(h, Solvent, Dec26, useFixedValues: true);

        NothingPosted(result);
        Assert.Equal(CycleBasis.Fixed, CycleOf(h.Kernel, Solvent, Dec26)!.Basis);
        AssertAllIsLost();
        EveryEntryBalances(h.Kernel);
        EveryInboxIsCaughtUp(h.Kernel);
        Assert.All(await All<WipReconciliationRow>(h.Kernel, ProductionReadNames.WipReconciliation), r => Assert.Equal(0m, r.Difference));

        void AssertAllIsLost() =>
            Assert.Equal((0.00m, 190.00m + 105.00m, 0.00m), (WipOf(h.Kernel, order), ByOrder(h.Kernel, AbnormalLoss, order), ByOrder(h.Kernel, CostDifference, order)));
    }

    // --- MF374 --------------------------------------------------------------------------------------------------------------

    /// <summary>MF374 (a): the price of the 4 kits the reversal takes, and what they cost beyond the 3.47 posted.</summary>
    public static TheoryData<decimal, decimal> KitPrices() => new() { { 2.00m, 4.53m }, { 0.865m, -0.01m } };

    [Theory]
    [MemberData(nameof(KitPrices))]
    public async Task MF374_a_standard_by_product_in_the_same_posting_keeps_only_its_own_rounding(decimal price, decimal beyond)
    {
        // [SCENARIO] MF374 (a): example C with NUT, a standard item of 0.333333, as by-product at that value. MP-2 puts out 4 kits
        // (3.47) and 4 nuts (1.33); the kits are issued, 4 are bought for 8.00, and 1 nut is received. The reversal takes 4 of the 5
        // nuts at 1.67 − 0.33 = 1.34: the cent is NUT's own and goes to 4000. What the kits cost more, 8.00 − 3.47, is the order's.
        // Bought for 3.46, the kits cost a cent less: the entry would balance without the two cents, but each is still posted.
        var h = Harness(
            CoBom(K, "V3", Nov(2), [Line(ScrewF, 10m).WithAbnormalTolerance(10000m)], [new BomOutput(K, 1m), new BomOutput(Nut, 1m, BomOutputRole.ByProduct, FixedValue: 0.333333m)], new BomAllocation(AllocationMethod.Physical)),
            Certify(K, "V3"));
        var order = OrderNo(h.Run(CoOrder(K, 10m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        h.Run(Consume(order, Nov(2), Comp(1, 100m)));
        var both = PostingNo(h.Run(OutputLines(order, Nov(3), OutLine(1, 4m), OutLine(2, 4m))));
        h.Run(IssueKits(Nov(4), 4m));
        BuyKits(h, Nov(5), 4m, price);
        h.Run(StockIn(Nov(5), Plant, RLine(Nut, 1m, null)));

        h.RunSimulated(ReversePosting(both, Nov(6)));

        Assert.Equal(new Balances(-10.00m + 0.33m, 10.00m + beyond, 0.00m, 3.47m - 0.34m + 0.01m, 0.00m), Of(h));
        var cost = CostOf(h.Kernel, order)!;
        Assert.Equal((beyond, 0.00m), (Reversed(cost, K).ReversalDifference, Reversed(cost, Nut).ReversalDifference));
        await AssertAtRestAsync(h);

        h.Run(StockOut(Nov(7), Plant, ILine(Nut, 1m)));
        h.Run(OutputLines(order, Nov(7), OutLine(1, 10m), OutLine(2, 10m)));
        h.Run(CloseOrder(order, Nov(10)));

        Assert.Equal(new Balances(-10.00m + 3.33m, 0.00m, 6.67m, 3.47m, beyond), Of(h));
        Assert.Equal(beyond, ByOrder(h.Kernel, CostDifference, order));
        await AssertAtRestAsync(h);
        AssertASecondRunPostsNothing(h);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MF374_in_a_standard_order_a_by_products_difference_is_variance_however_it_was_posted(bool together)
    {
        // [SCENARIO] MF374 (b, rule 9): MF130's order, 3,215.00, puts out its five grades at standard and BARK (FIFO) at 20.00, in one
        // posting or BARK in one of its own. The BARK is issued, 1 t is received at 25.00, and the reversal takes that. Its 5.00 are
        // the order's: work in progress, and variance at the close. Nothing goes to 4000 or 4059.
        var h = TimberHarness(new TimberBom(GradesMethod: CostingMethod.Standard));
        Timber(h, throughStep: 1);
        var order = OrderNo(h.Run(CoOrder(GradeA, 1m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        h.Run(Consume(order, Nov(3), Comp(1, 10m, lot: "M-1")));
        h.Run(Time(order, Nov(4), Op(10, 5m)));
        var bark = OutLine(6, 1.0m);
        ProductionOutputLine[][] postings = together ? [[.. GradeLines(1), bark]] : [[bark], GradeLines(1)];
        var posted = postings.Select(lines => PostingNo(h.Run(OutputLines(order, Nov(5), lines)))).ToArray();
        h.Run(StockOut(Nov(6), Plant, ILine(Bark, 1.0m)));
        h.Run(StockIn(Nov(7), Plant, RLine(Bark, 1.0m, 25.00m)));
        var adjustment = Balance(h.Kernel, Adjustment);

        foreach (var posting in posted)
        {
            h.RunSimulated(ReversePosting(posting, Nov(8)));
        }

        Assert.Equal((3215.00m + 5.00m, adjustment), (WipOf(h.Kernel, order), Balance(h.Kernel, Adjustment)));

        h.Run(OutputLines(order, Nov(9), [.. GradeLines(2), bark]));
        h.Run(CloseOrder(order, Nov(10)));

        Assert.Equal((0.00m, adjustment, 5.00m), (WipOf(h.Kernel, order), Balance(h.Kernel, Adjustment), Balance(h.Kernel, MaterialCost)));
        Assert.DoesNotContain(PrimaryLines(h.Kernel), l => l.Account == CostDifference);
        Assert.All(await All<WipReconciliationRow>(h.Kernel, ProductionReadNames.WipReconciliation), r => Assert.Equal(0m, r.Difference));
        EveryEntryBalances(h.Kernel);
        EveryInboxIsCaughtUp(h.Kernel);

        static ProductionOutputLine[] GradeLines(int lot) => [.. Grades.Select((g, i) => OutLine(i + 1, GradeQuantities[i], $"{g}-{lot}"))];
    }

    /// <summary>The facts of the one line on the cost difference account that posted <paramref name="amount"/> on <paramref name="date"/>.</summary>
    private static async Task<ExplainFact[]> FactsAsync(ManufacturingHarness h, DateOnly date, decimal amount)
    {
        var (sequence, index, posted) = Assert.Single(
            from entry in h.Kernel.Journal
            where entry.Entry.PostingDate == date
            from line in entry.Entry.Lines.Select((l, i) => (Line: l, Index: i))
            where line.Line.Ledger is null && line.Line.Account == CostDifference
            select (entry.Sequence, line.Index, line.Line.Amount.Amount));
        Assert.True(posted == amount, string.Create(CultureInfo.InvariantCulture, $"4059 on {date:yyyy-MM-dd}: {posted}, not {amount}."));
        var explanation = await h.Kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new JournalLineTarget(sequence, index)), Ct);
        return [.. Assert.Single(Assert.Single(explanation!.Entries).Lines).Facts];
    }

    private static string[] Values(IEnumerable<ExplainFact> facts, string code) => [.. facts.Where(f => f.Code == code).Select(f => f.Value)];
}
