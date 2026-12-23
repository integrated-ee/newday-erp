using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ProductionWeb.ProductionWebKit;
using static NewDay.Modules.Manufacturing.Tests.ReversedOutput.ReversedOutputKit;

namespace NewDay.Modules.Manufacturing.Tests.ReversedOutput;

/// <summary>
/// #910, MF362: what a person or an agent sees of the reversal difference. The reads are taken by wire name
/// (<c>reversalDifference</c>), so the tests fix the contract and not the C# member that will declare it.
/// </summary>
public sealed class ReversedOutputReadTests
{
    private const string Member = "reversalDifference";

    private static async Task<(JsonObject Record, JsonObject Wip, List<JsonObject> Units)> ReadAsync(ManufacturingHarness h, string order)
    {
        var record = await RecordAsync(h.Kernel, ProductionReadNames.Order, order, Nov(20));
        var wip = JsonNode.Parse(Json(Assert.Single(await All<ProductionWipRow>(h.Kernel, ProductionReadNames.Wip, F(("closed", Txt(record, "status") == "closed" ? "true" : "false"))), r => r.OrderNo == order)))!.AsObject();
        var units = (await All<ProductionUnitCostRow>(h.Kernel, ProductionReadNames.UnitCosts, F(("orderNo", order)))).Select(r => JsonNode.Parse(Json(r))!.AsObject()).ToList();
        return (record, wip, units);
    }

    [Fact]
    public async Task MF362_the_reads_show_the_difference_while_the_order_is_open_and_count_it_as_taken_out_once_closed()
    {
        // [SCENARIO] MF362 on example C: 4.00 all along; in WIP while the order is open, out of it when closed.
        var h = Harness();
        var x = BoughtKits(h);
        Out(h, x.Order, Nov(7), 10m);

        foreach (var (closed, inWip) in new[] { (false, 4.00m), (true, 0.00m) })
        {
            if (closed)
            {
                h.Run(CloseOrder(x.Order, Nov(10)));
            }

            var (record, wip, units) = await ReadAsync(h, x.Order);

            Assert.Equal((4.00m, 0.00m, inWip), (Num(record, Member), Num(record, "abnormalLoss"), Num(record, "wip")));
            Assert.Equal((4.00m, inWip), (Num(wip, Member), Num(wip, "wip")));
            Assert.Equal(inWip, Num(record, "charged") - Num(record, "attributed"));
            Assert.Equal(inWip, Num(wip, "charged") - Num(wip, "attributed"));
            // The reversed output's own row carries it; the good output has none.
            Assert.Equal(4.00m, Num(Assert.Single(units, u => Txt(u, "documentNo") == x.Reversed), Member));
            Assert.All(units.Where(u => Txt(u, "documentNo") != x.Reversed), u => Assert.True((NumOpt(u, Member) ?? 0m) == 0m, u.ToJsonString()));
        }
    }

    [Fact]
    public async Task MF362_explain_of_the_4059_line_names_the_reversal_the_posted_value_and_what_the_units_cost()
    {
        // [SCENARIO] MF362 on example B: MP-2 was posted at 4.00 and the units its reversal took cost 6.67.
        var h = Harness();
        var x = ExampleB(h);
        h.Run(CloseOrder(x.Order, Nov(10)));
        var entry = Assert.Single(CaEntries(h.Kernel), e => e.Entry.Lines.Any(l => l.Ledger is null && l.Account == CostDifference));
        var index = entry.Entry.Lines.Select((l, i) => (l, i)).Single(y => y.l.Ledger is null && y.l.Account == CostDifference).i;
        Assert.Equal(2.67m, entry.Entry.Lines[index].Amount.Amount);

        var explanation = await h.Kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new JournalLineTarget(entry.Sequence, index)), Ct);

        var line = Assert.Single(Assert.Single(explanation!.Entries).Lines);
        var text = string.Join(" | ", line.Facts.Select(f => f.Value));
        Assert.Contains(x.Order, text, StringComparison.Ordinal);
        Assert.Contains(x.Reversed, text, StringComparison.Ordinal);
        Assert.True(VillemCaseTests.HasNumber(text, 4.00m) && VillemCaseTests.HasNumber(text, 6.67m), $"The facts name what was posted and what the units cost: {text}");
        Assert.All(line.Facts, f => Assert.False(string.IsNullOrWhiteSpace(f.Label)));
    }
}
