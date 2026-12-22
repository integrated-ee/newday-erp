using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Ledger;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReversedOutput.ReversedOutputKit;

namespace NewDay.Modules.Manufacturing.Tests.ReversedOutput;

/// <summary>
/// #910, MF351–MF359: a reversed output changes how many units share an order's cost, never how much. What the units the
/// reversal took cost more or less than the output's posted value stays in the open order's WIP and goes to the cost
/// difference account when the order is closed. Every close and late cost runs twice: by the workers, and by hand with each
/// cost command simulated before it commits.
/// </summary>
public sealed class ReversedOutputTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MF351_an_order_whose_reversal_took_its_only_other_output_comes_to_rest(bool byHand)
    {
        // [SCENARIO] MF351, the issue's steps (example A).
        var h = Harness();
        var x = ExampleA(h);
        Assert.Equal(new Balances(-10.00m, 5.00m, 0.00m, 5.00m, 0.00m), Of(h));

        Then(h, byHand, () => h.Run(CloseOrder(x.Order, Nov(10))));

        Assert.Equal(new Balances(-10.00m, 0.00m, 0.00m, 5.00m, 5.00m), Of(h));
        Assert.Equal(5.00m, On(h, Nov(10), CostDifference, x.Order));
        await AssertAtRestAsync(h);
        AssertASecondRunPostsNothing(h);
        ReplayAssert.RebuildsIdenticalState(h.Kernel);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MF351_outputs_of_4_and_4_with_4_issued_come_to_rest(bool byHand)
    {
        // [SCENARIO] MF351: 10 kits for 10.00. The second 4 get all 10.00 at the close; the reversal took them, posted at 4.00.
        var h = Harness();
        var x = OwnOutput(h, 10m, 4m, 4m);
        Assert.Equal(new Balances(-10.00m, 6.00m, 0.00m, 4.00m, 0.00m), Of(h));

        Then(h, byHand, () => h.Run(CloseOrder(x.Order, Nov(10))));

        Assert.Equal(new Balances(-10.00m, 0.00m, 0.00m, 4.00m, 6.00m), Of(h));
        await AssertAtRestAsync(h);
        AssertASecondRunPostsNothing(h);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MF352_MF353_a_reversal_that_took_part_of_the_other_output_and_a_late_cost_in_the_next_month(bool byHand)
    {
        // [SCENARIO] MF352 (example B): the reversal's share of the layer is round(4.00 × 4 / 6) = 2.67, the kits keep 1.33.
        var h = Harness();
        var x = ExampleB(h);
        Assert.Equal(new Balances(-10.00m, 4.00m, 2.00m, 4.00m, 0.00m), Of(h));

        Then(h, byHand, () => h.Run(CloseOrder(x.Order, Nov(10))));

        Assert.Equal(new Balances(-10.00m, 0.00m, 3.33m, 4.00m, 2.67m), Of(h));
        Assert.Equal(2.67m, On(h, Nov(10), CostDifference, x.Order));
        await AssertAtRestAsync(h);
        AssertASecondRunPostsNothing(h);

        // [SCENARIO] MF353: November is closed; 3.00 more on the order's screws, dated 5 Dec. Only the change is posted.
        h.Run(new ClosePeriod(Id(), Nov1));

        Then(h, byHand, () => h.Run(LateCost(Dec(5), 3.00m)));

        Assert.Equal(new Balances(-13.00m, 0.00m, 4.33m, 4.00m, 4.67m), Of(h, late: 3.00m));
        Assert.Equal((2.67m, 2.00m), (On(h, Nov(10), CostDifference, x.Order), On(h, Dec(5), CostDifference, x.Order)));
        await AssertAtRestAsync(h);
        AssertASecondRunPostsNothing(h);
        ReplayAssert.RebuildsIdenticalState(h.Kernel);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MF353_a_late_cost_on_the_open_order_stays_in_its_WIP(bool byHand)
    {
        // [SCENARIO] MF353, the order open: the 6 kits get round(13.00 × 6 / 10) = 7.80; the reversal's share of the 1.80 is 1.20.
        // WIP is 13.00 − 7.80 + 1.20: the 1.20 is not shared out again.
        var h = Harness();
        ExampleB(h);

        Then(h, byHand, () => h.Run(LateCost(Dec(5), 3.00m)));

        Assert.Equal(new Balances(-13.00m, 6.40m, 2.60m, 4.00m, 0.00m), Of(h, late: 3.00m));
        await AssertAtRestAsync(h);
        AssertASecondRunPostsNothing(h);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MF354_reopening_takes_the_difference_back_and_closing_again_posts_it_again(bool byHand)
    {
        // [SCENARIO] MF354: example B closed, reopened on 12 Nov and closed again on 14 Nov.
        var h = Harness();
        var x = ExampleB(h);
        h.Run(CloseOrder(x.Order, Nov(10)));

        Then(h, byHand, () => h.Run(ReopenOrder(x.Order, Nov(12))));

        Assert.Equal(new Balances(-10.00m, 4.00m, 2.00m, 4.00m, 0.00m), Of(h));
        Assert.Equal((2.67m, -2.67m), (On(h, Nov(10), CostDifference, x.Order), On(h, Nov(12), CostDifference, x.Order)));
        await AssertAtRestAsync(h);

        Then(h, byHand, () => h.Run(CloseOrder(x.Order, Nov(14))));

        Assert.Equal(new Balances(-10.00m, 0.00m, 3.33m, 4.00m, 2.67m), Of(h));
        Assert.Equal(2.67m, On(h, Nov(14), CostDifference, x.Order));
        await AssertAtRestAsync(h);
        AssertASecondRunPostsNothing(h);
        ReplayAssert.RebuildsIdenticalState(h.Kernel);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MF355_two_orders_of_one_kit_that_took_from_each_other_come_to_rest(bool byHand)
    {
        // [SCENARIO] MF355: MO-1 for 10.00 (first output posted at 5.00), MO-2 for 16.00 (8.00). MO-1's reversal took MO-2's good
        // kit and MO-2's took MO-1's.
        var h = Harness();
        var (mo1, mo2) = TwoOrders(h);
        Assert.Equal(new Balances(-26.00m, 13.00m, 0.00m, 13.00m, 0.00m), Of(h));

        // MO-1's good kit gets 10.00. MO-2, which took it, is open: +5.00 in its WIP. MO-1 took a kit that costs 8.00 so far.
        Then(h, byHand, () => h.Run(CloseOrder(mo1, Nov(10))));

        Assert.Equal(new Balances(-26.00m, 10.00m, 0.00m, 13.00m, 3.00m), Of(h));
        Assert.Equal((0.00m, 10.00m), (WipOf(h.Kernel, mo1), WipOf(h.Kernel, mo2)));

        // MO-2's good kit gets 16.00, so MO-1's difference is 16.00 − 5.00; MO-2's is 10.00 − 8.00. Dated MO-2's close.
        Then(h, byHand, () => h.Run(CloseOrder(mo2, Nov(12))));

        Assert.Equal(new Balances(-26.00m, 0.00m, 0.00m, 13.00m, 13.00m), Of(h));
        Assert.Equal((11.00m, 2.00m), (ByOrder(h.Kernel, CostDifference, mo1), ByOrder(h.Kernel, CostDifference, mo2)));
        Assert.Equal((3.00m, 8.00m), (On(h, Nov(10), CostDifference, mo1), On(h, Nov(12), CostDifference, mo1)));
        await AssertAtRestAsync(h);
        AssertASecondRunPostsNothing(h);
        ReplayAssert.RebuildsIdenticalState(h.Kernel);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MF356_a_reversal_that_took_bought_kits_does_not_make_the_good_kits_dearer(bool byHand)
    {
        // [SCENARIO] MF356 (example C): the 4 bought kits cost 8.00 against the 4.00 the output was posted at.
        var h = Harness();
        var x = BoughtKits(h);
        Assert.Equal(new Balances(-10.00m, 14.00m, 0.00m, 4.00m, 0.00m), Of(h));

        Then(h, byHand, () => Out(h, x.Order, Nov(7), 10m));

        Assert.Equal(new Balances(-10.00m, 4.00m, 10.00m, 4.00m, 0.00m), Of(h));

        h.Run(CloseOrder(x.Order, Nov(10)));

        Assert.Equal(new Balances(-10.00m, 0.00m, 10.00m, 4.00m, 4.00m), Of(h));
        Assert.Equal(-8.00m, Balance(h.Kernel, Grni) + Bought);
        await AssertAtRestAsync(h);
        AssertASecondRunPostsNothing(h);
    }

    [Fact]
    public async Task MF356_an_order_closed_without_a_good_output_posts_all_of_it_as_abnormal_loss()
    {
        // [SCENARIO] MF356, no output after the reversal (E1, rule 5): 10.00 of screws − 4.00 + 8.00.
        var h = Harness();
        var x = BoughtKits(h);

        h.Run(CloseOrder(x.Order, Nov(10)));

        Assert.Equal(new Balances(-10.00m, 0.00m, 0.00m, 4.00m, 0.00m, AbnormalLoss4440: 14.00m), Of(h));
        await AssertAtRestAsync(h);
        AssertASecondRunPostsNothing(h);

        // Reopened, put out and closed again, the difference is a cost difference and nothing is lost.
        h.Run(ReopenOrder(x.Order, Nov(12)));
        Assert.Equal(new Balances(-10.00m, 14.00m, 0.00m, 4.00m, 0.00m), Of(h));
        Out(h, x.Order, Nov(13), 10m);
        h.Run(CloseOrder(x.Order, Nov(14)));
        Assert.Equal(new Balances(-10.00m, 0.00m, 10.00m, 4.00m, 4.00m), Of(h));
        await AssertAtRestAsync(h);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MF357_a_reversal_from_its_own_layer_after_a_late_cost_leaves_no_difference(bool byHand)
    {
        // [SCENARIO] MF357: the output is posted at 4.00; 3.00 late makes it 5.20; it is on hand when it is reversed. Its 1.20 is
        // taken back, so the units cost what was posted. The next 10 kits get all 13.00.
        var h = Harness();
        var order = KitOrder(h, 10m, 100m);
        var output = Out(h, order, Nov(3), 4m);
        h.Run(LateCost(Nov(4), 3.00m));
        Assert.Equal(new Balances(-13.00m, 7.80m, 5.20m, 0.00m, 0.00m), Of(h, late: 3.00m));

        Then(h, byHand, () => h.Run(ReversePosting(output, Nov(5))));

        Assert.Equal(new Balances(-13.00m, 13.00m, 0.00m, 0.00m, 0.00m), Of(h, late: 3.00m));
        Out(h, order, Nov(6), 10m);
        h.Run(CloseOrder(order, Nov(10)));
        Assert.Equal(new Balances(-13.00m, 0.00m, 13.00m, 0.00m, 0.00m), Of(h, late: 3.00m));
        Assert.DoesNotContain(PrimaryLines(h.Kernel), l => l.Account == CostDifference);
        await AssertAtRestAsync(h);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MF358_a_late_cost_dated_before_the_close_is_booked_on_the_day_of_the_close(bool byHand)
    {
        // [SCENARIO] MF358 (rule 7): example B closed on 10 Dec; 3.00 late, dated 20 Nov. The kits' change is November's; the cost
        // difference is not booked before the order was closed.
        var h = Harness();
        var x = ExampleB(h);
        h.Run(CloseOrder(x.Order, Dec(10)));
        Assert.Equal(2.67m, On(h, Dec(10), CostDifference, x.Order));

        Then(h, byHand, () => h.Run(LateCost(Nov(20), 3.00m)));

        Assert.Equal(new Balances(-13.00m, 0.00m, 4.33m, 4.00m, 4.67m), Of(h, late: 3.00m));
        Assert.Equal((4.67m, 0.00m), (On(h, Dec(10), CostDifference, x.Order), On(h, Nov(20), CostDifference, x.Order)));
        await AssertAtRestAsync(h);
    }

    [Fact]
    public async Task MF358_in_a_month_that_takes_no_costs_the_difference_is_booked_on_the_first_day_that_does()
    {
        // [SCENARIO] MF358 (rule 7): the late cost is dated 20 Nov; November is soft-closed for the cost commands before they run.
        var h = Harness();
        var x = ExampleB(h);
        h.Run(CloseOrder(x.Order, Nov(10)));
        h.Stop();
        h.Run(LateCost(Nov(20), 3.00m));
        h.Run(new SoftClosePeriod(Id(), Nov1, ["revaluation.post"]));

        h.Start();

        Assert.Equal(new Balances(-13.00m, 0.00m, 4.33m, 4.00m, 4.67m), Of(h, late: 3.00m));
        Assert.Equal((2.67m, 2.00m), (On(h, Nov(10), CostDifference, x.Order), On(h, Dec(1), CostDifference, x.Order)));
        await AssertAtRestAsync(h);
    }

    [Fact]
    public async Task MF359_a_standard_order_with_the_same_history_posts_no_cost_difference()
    {
        // [SCENARIO] MF359 (rule 9): T costs 67.47. 4 out, issued, 6 out, the first reversed: 2 left. The variances and the abnormal
        // loss take all the rest of the order's 761.33, as before.
        var h = NewHarness();
        var docs = GMo1(h, output: false);
        var first = PostingNo(h.Run(Output(docs.Order, Nov(5), 4m, lot: "T-1")));
        h.Run(StockOut(Nov(6), Plant, ILine(T, 4m, "T-1")));
        h.Run(Output(docs.Order, Nov(7), 6m, lot: "T-1"));
        h.Run(ReversePosting(first, Nov(8)));

        h.Run(CloseOrder(docs.Order, Nov(10)));

        Assert.Equal((134.94m, 269.88m, 0.00m), (StockBalance(h.Kernel, FinishedGoods, T, Plant), 4m * 67.47m, WipOf(h.Kernel, docs.Order)));
        Assert.DoesNotContain(PrimaryLines(h.Kernel), l => l.Account == CostDifference);
        string[] rest = [MaterialUsage, MaterialCost, LabourRate, LabourEfficiency, MachineRate, MachineEfficiency, OverheadVariance, SubcontractingVariance, AbnormalLoss];
        Assert.Equal(761.33m - 404.82m, rest.Sum(a => Balance(h.Kernel, a)));
        M3Data.EveryEntryBalances(h.Kernel);
        M3Data.EveryInboxIsCaughtUp(h.Kernel);
        Assert.All(await All<WipReconciliationRow>(h.Kernel, ProductionReadNames.WipReconciliation), r => Assert.Equal(0m, r.Difference));
        AssertASecondRunPostsNothing(h);
    }
}
