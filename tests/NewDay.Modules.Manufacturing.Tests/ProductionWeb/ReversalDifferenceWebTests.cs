using System.Text.Json.Nodes;
using CsCheck;
using NewDay.Kernel.Testing;
using NewDay.Modules.Manufacturing.Tests.ReversedOutput;
using static NewDay.Modules.Manufacturing.Tests.CloseFootprint.CloseKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ProductionWeb.ProductionWebKit;
using static NewDay.Modules.Manufacturing.Tests.ReversedOutput.ReversedOutputKit;

namespace NewDay.Modules.Manufacturing.Tests.ProductionWeb;

/// <summary>
/// PW137 (#910): the reversal difference on the order record, in <c>production.wip</c> and in <c>production.unit-costs</c>, and the
/// WIP identity with it: wip = Σ remaining − abnormal loss − the reversal difference of a closed order + unsettled variance.
/// </summary>
public sealed class ReversalDifferenceWebTests
{
    private static readonly DateOnly Today = Dec(31);

    /// <summary>What the record and the WIP row say, and the part only the record has.</summary>
    private sealed record Figures(decimal Charged, decimal Attributed, decimal Wip, decimal Difference, decimal AbnormalLoss, decimal Remaining);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PW137_the_difference_is_in_WIP_while_the_order_is_open_and_out_of_it_once_closed(bool goodOutput)
    {
        // [SCENARIO] PW137 on MF356's order: 10 kits for 10.00; 4 posted at 4.00 and reversed, which took kits that cost 8.00.
        var h = Harness();
        var x = BoughtKits(h);
        await CheckAsync(new Figures(14.00m, 0.00m, 14.00m, 4.00m, 0.00m, 14.00m));
        if (goodOutput)
        {
            Out(h, x.Order, Nov(7), 10m);
            await CheckAsync(new Figures(14.00m, 10.00m, 4.00m, 4.00m, 0.00m, 4.00m));
        }

        h.Run(CloseOrder(x.Order, Nov(10)));

        await CheckAsync(goodOutput ? new Figures(14.00m, 14.00m, 0.00m, 4.00m, 0.00m, 4.00m) : new Figures(14.00m, 14.00m, 0.00m, 0.00m, 14.00m, 14.00m));

        async Task CheckAsync(Figures expected)
        {
            var (record, wip, units) = await ReadAsync(h.Kernel, x.Order);
            AssertIdentities(record, wip, units);
            var material = Arr(record, "costByElement").Single(e => Txt(e, "element") == "material");
            Assert.Equal(expected, new Figures(Num(record, "charged"), Num(record, "attributed"), Num(record, "wip"), Num(record, "reversalDifference"), Num(record, "abnormalLoss"), Num(material, "remaining")));
            Assert.Equal(expected.Charged, Num(material, "charged"));

            // The reversed output keeps its row: what was put out, that it costs nothing any more, when it was reversed and the difference.
            var reversed = Assert.Single(units, u => Txt(u, "documentNo") == x.Reversed);
            Assert.Equal((4m, 0m, 0m, 0m, 0m), (Num(reversed, "quantity"), Num(reversed, "direct"), Num(reversed, "shared"), Num(reversed, "attributed"), Num(reversed, "recognised")));
            Assert.Equal((expected.Difference, "2026-11-06", false), (Num(reversed, "reversalDifference"), Txt(reversed, "reversedOn"), Bool(reversed, "onHand")));
            Assert.All(units.Where(u => u != reversed), u => Assert.Equal(((decimal?)null, (string?)null, true), (NumOpt(u, "reversalDifference"), Opt(u, "reversedOn"), Bool(u, "onHand"))));
        }
    }

    [Fact]
    public async Task PW137_a_standard_order_has_no_difference_and_its_cost_by_element_adds_up_to_what_it_was_charged()
    {
        // [SCENARIO] PW137 on MF359's order. The reversed 4 were posted at 269.88. Before #910 the elements still counted those as
        // charged, so they did not add up to the header.
        var h = NewHarness();
        var order = GMo1(h, output: false).Order;
        var first = PostingNo(h.Run(Output(order, Nov(5), 4m, lot: "T-1")));
        h.Run(StockOut(Nov(6), Plant, ILine(T, 4m, "T-1")));
        var second = PostingNo(h.Run(Output(order, Nov(7), 6m, lot: "T-1")));
        h.Run(ReversePosting(first, Nov(8)));

        foreach (var closed in new[] { false, true })
        {
            if (closed)
            {
                h.Run(CloseOrder(order, Nov(10)));
            }

            var (record, wip, units) = await ReadAsync(h.Kernel, order);
            AssertIdentities(record, wip, units);
            Assert.Equal((761.33m, 0.00m), (Num(record, "charged"), Num(record, "reversalDifference")));
            Assert.Equal([second], Col(units, "documentNo"));
        }
    }

    [Fact]
    public void Property_the_identities_hold_after_every_history_with_the_orders_closed_and_open_again()
    {
        // [PROPERTY] PW137 on MF364's histories, which end with both orders closed; then both are reopened. A reopened order has the
        // difference in WIP again.
        const int histories = 40;
        var differs = 0;
        ReversedOutputHistory.Steps.Sample(
            steps =>
            {
                var world = new CostWorld.Memory();
                new ReversedOutputHistory(world).Run(steps);
                string[] orders = [.. new Scan(world.Streams()).Orders.Select(o => o.Order.No)];
                differs += Check("closed") ? 1 : 0;
                foreach (var order in orders)
                {
                    Assert.True(world.Execute(ReopenOrder(order, Today)).Committed);
                }

                world.Rest(ReversedOutputHistory.BaseRounds);
                Check("released");

                bool Check(string status)
                {
                    var any = false;
                    foreach (var order in orders)
                    {
                        var (record, wip, units) = ReadAsync(world.Kernel, order).GetAwaiter().GetResult();
                        Assert.Equal(status, Txt(record, "status"));
                        AssertIdentities(record, wip, units);
                        any |= Num(record, "reversalDifference") != 0m;
                    }

                    return any;
                }
            },
            iter: histories,
            threads: 1,
            print: steps => string.Join("\n", steps.Select(s => s.ToString())));

        Assert.True(differs >= histories * 3 / 10, $"Only {differs} of {histories} histories ended with a reversal difference.");
    }

    private static async Task<(JsonObject Record, JsonObject Wip, List<JsonObject> Units)> ReadAsync(InMemoryKernel kernel, string order)
    {
        var record = await RecordAsync(kernel, ProductionReadNames.Order, order, Today);
        var closed = Txt(record, "status") == "closed" ? "true" : "false";
        var wip = Assert.Single(await RowsAsync(kernel, ProductionReadNames.Wip, Today, Request(Filters(("closed", closed)))), r => Txt(r, "orderNo") == order);
        return (record, wip, await RowsAsync(kernel, ProductionReadNames.UnitCosts, Today, Request(Filters(("orderNo", order)))));
    }

    /// <summary>
    /// The WIP identity; the elements add up to the header; the list says what the record says; and the unit cost rows add up to the
    /// order's difference and to what its outputs carry.
    /// </summary>
    private static void AssertIdentities(JsonObject record, JsonObject wip, List<JsonObject> units)
    {
        var elements = Arr(record, "costByElement");
        var booked = Txt(record, "status") == "closed" ? Num(record, "reversalDifference") : 0m;
        Assert.Equal(Num(record, "wip"), elements.Sum(e => Num(e, "remaining")) - Num(record, "abnormalLoss") - booked + (NumOpt(record, "unsettledVariance") ?? 0m));
        Assert.Equal(Num(record, "wip"), Num(record, "charged") - Num(record, "attributed"));
        Assert.Equal(Num(record, "charged"), elements.Sum(e => Num(e, "charged")));
        foreach (var member in new[] { "charged", "attributed", "wip", "reversalDifference" })
        {
            Assert.Equal(Num(record, member), Num(wip, member));
        }

        Assert.Equal(Num(record, "reversalDifference"), units.Sum(u => NumOpt(u, "reversalDifference") ?? 0m));
        Assert.Equal(elements.Sum(e => Num(e, "attributed")), units.Sum(u => Num(u, "attributed")));
    }
}
