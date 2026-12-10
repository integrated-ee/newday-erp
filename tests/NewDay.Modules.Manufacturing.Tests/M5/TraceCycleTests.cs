using NewDay.Kernel;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.CycData;
using static NewDay.Modules.Manufacturing.Tests.M5Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// The <c>cycle</c> mark (decision 41, "Trace" under *Cyclic production*): "a node already on the path is marked
/// <c>cycle</c> and not expanded again, and every lot is expanded the first time it is reached, so every lot in reach is
/// listed once". MF221 runs on M3b's section-13c givens (<c>CycData.CycHarness</c>: a <c>returned</c> output and
/// <c>average</c> cycle members, #531). The same rule is also proved with a loop of <b>standard</b> items (decision 40: a standard
/// item is never a cycle member, so the loop needs no M3b settlement): TABLE lot T-1 consumed into a TABLE-P order that
/// outputs TP-9, and TP-9 consumed (unplanned) into a TABLE order that outputs T-1 again. An order may not consume its
/// own output item (<c>production.component-is-output</c>), so the loop needs two items.
/// </summary>
public sealed class TraceCycleTests
{
    [Fact]
    public async Task MF221_forward_from_S1_marks_the_refilled_tank_lot_cycle_and_lists_every_lot_once()
    {
        // [SCENARIO] MF221: G-CYC with MO-51's output going into lot S-1 (the tank lot refilled) and MO-52 consuming S-1.
        var h = CycHarness();
        var po = No(h.Run(Po(V1, Dec(1), Plant, PoLine(Solvent, 100m, 2.00m))), "PO");
        h.Run(IssuePo(po));
        h.Run(Receive(po, Dec(1), RcLine(1, 100m, "S-1")));
        var mo50 = OrderNo(h.Run(CoOrder(Coating, 10m, Dec(1))));
        h.Run(Release(mo50, Dec(1)));
        h.Run(Consume(mo50, Dec(2), Comp(1, 100m, lot: "S-1")));
        h.Run(OutputLines(mo50, Dec(3), OutLine(1, 10m), OutLine(2, 80m, "SP-1")));
        var mo51 = OrderNo(h.Run(CreateOrder(Solvent, 80m, Dec(3))));
        h.Run(Release(mo51, Dec(3)));
        h.Run(Consume(mo51, Dec(4), Comp(1, 80m, lot: "SP-1")));
        h.Run(Output(mo51, Dec(5), 80m, lot: "S-1"));
        var mo52 = OrderNo(h.Run(CoOrder(Coating, 8m, Dec(5))));
        h.Run(Release(mo52, Dec(5)));
        h.Run(Consume(mo52, Dec(6), Comp(1, 80m, lot: "S-1")));
        h.Run(OutputLines(mo52, Dec(7), OutLine(1, 8m), OutLine(2, 64m, "SP-2")));

        var rows = await TraceAsync(h.Kernel, Solvent, lot: "S-1");

        AssertWalk(rows, Forward);
        Assert.Equal(
            Expected(
                new T5($"Consumption SOLVENT S-1 100 order {mo50}",
                    new T5($"Output SPENT SP-1 80 order {mo50}",
                        new T5($"Consumption SPENT SP-1 80 order {mo51}",
                            new T5($"Output SOLVENT S-1 80 order {mo51} cycle"))),
                    new T5($"Output COATING (untracked) 10 order {mo50} untracked")),
                new T5($"Consumption SOLVENT S-1 80 order {mo52}",
                    new T5($"Output SPENT SP-2 64 order {mo52}"),
                    new T5($"Output COATING (untracked) 8 order {mo52} untracked"))),
            Tree(rows));
        // Every lot in reach is expanded once: S-1 (the start), SP-1 and SP-2.
        Assert.Equal(new[] { "SP-1", "SP-2" }, rows.Where(r => r.ItemNo == Spent && r.Kind == TraceEdgeKind.Output).Select(r => r.Lot!).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(rows, r => r.Repeat);
    }

    /// <summary>
    /// A loop through lots of the standard items TABLE and TABLE-P: G-MO1 (T-1 from L-R1), then MO-X (TABLE-P) consumes T-1 1
    /// and outputs TP-9 1, and MO-Y (TABLE) consumes TP-9 1 (unplanned) and outputs T 1 into lot T-1 again.
    /// </summary>
    private static (ManufacturingHarness H, string Mo1, string MoX, string MoY) StandardLoop()
    {
        var h = NewHarness();
        var mo1 = GMo1(h);
        var moX = OrderNo(h.Run(CreateOrder(Tp, 1m, Nov(6))));
        h.Run(Release(moX, Nov(6)));
        h.Run(Consume(moX, Nov(6), Comp(1, 1m, lot: "T-1")));
        h.Run(Output(moX, Nov(7), 1m, lot: "TP-9"));
        var moY = OrderNo(h.Run(CreateOrder(T, 1m, Nov(7))));
        h.Run(Release(moY, Nov(7)));
        h.Run(Consume(moY, Nov(8), Unplanned(Tp, 1m, "TP-9")));
        h.Run(Output(moY, Nov(9), 1m, lot: "T-1"));
        return (h, mo1.Order, moX, moY);
    }

    [Fact]
    public async Task A_lot_loop_forward_marks_the_start_lot_cycle_where_it_comes_back_and_does_not_expand_it()
    {
        // The MF221 rule on main: T-1 → MO-X → TP-9 → MO-Y → T-1 (cycle).
        var (h, _, moX, moY) = StandardLoop();

        var rows = await TraceAsync(h.Kernel, T, lot: "T-1");

        AssertWalk(rows, Forward);
        Assert.Equal(
            Expected(
                new T5($"Consumption TABLE T-1 1 order {moX}",
                    new T5($"Output TABLE-P TP-9 1 order {moX}",
                        new T5($"Consumption TABLE-P TP-9 1 order {moY}",
                            new T5($"Output TABLE T-1 1 order {moY} cycle"))))),
            Tree(rows));
        var cycle = Assert.Single(rows, r => r.Cycle);
        Assert.Equal((4, false), (cycle.Depth, cycle.Repeat));
        Assert.Empty(Children(rows, cycle));
    }

    [Fact]
    public async Task A_lot_loop_backward_marks_the_start_lot_cycle_and_still_reaches_its_vendor_through_the_first_order()
    {
        var (h, mo1, moX, moY) = StandardLoop();

        var rows = await TraceAsync(h.Kernel, T, lot: "T-1", direction: Backward);

        AssertWalk(rows, Backward);
        var gr2 = Assert.Single(h.Kernel.Log.Select(e => e.Event).OfType<PurchaseReceiptPosted>(), r => r.Lines.Any(l => l.Lot == "L-R1")).No;
        Assert.Equal(
            Expected(
                new T5($"Output TABLE T-1 10 order {mo1}",
                    new T5($"Consumption RESIN L-R1 5 order {mo1}", new T5($"PurchaseReceipt RESIN L-R1 10 doc {gr2} Tarnija OÜ")),
                    new T5($"Consumption BOARD (untracked) 42 order {mo1} untracked"),
                    new T5($"Consumption SCREW (untracked) 160 order {mo1} untracked")),
                new T5($"Output TABLE T-1 1 order {moY}",
                    new T5($"Consumption TABLE-P TP-9 1 order {moY}",
                        new T5($"Output TABLE-P TP-9 1 order {moX}",
                            new T5($"Consumption TABLE T-1 1 order {moX} cycle"))))),
            Tree(rows));
    }

    [Fact]
    public async Task The_cycle_mark_falls_on_the_lot_that_closes_the_loop_on_the_current_path()
    {
        // "`cycle` is used only for a node already on the current path" (MF156): from L-R1, T-1 is reached through MO-1 and
        // the loop brings it back under MO-Y while it is on the path (cycle on T-1). From TP-9, the loop closes on TP-9.
        var (h, mo1, moX, moY) = StandardLoop();

        var fromResin = await TraceAsync(h.Kernel, R, lot: "L-R1");
        var fromTp9 = await TraceAsync(h.Kernel, Tp, lot: "TP-9");

        AssertWalk(fromResin, Forward);
        Assert.Equal(
            Expected(
                new T5($"Consumption RESIN L-R1 5 order {mo1}",
                    new T5($"Output TABLE T-1 10 order {mo1}",
                        new T5($"Consumption TABLE T-1 1 order {moX}",
                            new T5($"Output TABLE-P TP-9 1 order {moX}",
                                new T5($"Consumption TABLE-P TP-9 1 order {moY}",
                                    new T5($"Output TABLE T-1 1 order {moY} cycle"))))))),
            Tree(fromResin));
        AssertWalk(fromTp9, Forward);
        Assert.Equal(
            Expected(
                new T5($"Consumption TABLE-P TP-9 1 order {moY}",
                    new T5($"Output TABLE T-1 1 order {moY}",
                        new T5($"Consumption TABLE T-1 1 order {moX}",
                            new T5($"Output TABLE-P TP-9 1 order {moX} cycle"))))),
            Tree(fromTp9));
    }

    [Fact]
    public async Task The_default_depth_is_10_and_a_deeper_chain_is_listed_to_20()
    {
        // decision 33: maxDepth default 10, at most 20. Six lot-tracked FIFO products D1 … D6, each made from one of the
        // previous (D1 from RESIN): a chain of six orders, twelve levels deep from L-R1.
        var chain = Enumerable.Range(1, 6).Select(i => "D" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        var h = NewHarness(
        [
            .. chain.Select(d => Item(d, "Stage " + d, "PCS", Products, CostingMethod.Fifo, ItemTracking.Lot)),
            .. chain.SelectMany((d, i) => new Command[] { Bom(d, V1Code, Oct(1), Line(i == 0 ? R : chain[i - 1], 1m)), Certify(d, V1Code) }),
        ]);
        var lot = "L-R1";
        for (var i = 0; i < chain.Length; i++)
        {
            var order = OrderNo(h.Run(CreateOrder(chain[i], 1m, Nov(2 + i))));
            h.Run(Release(order, Nov(2 + i)));
            h.Run(Consume(order, Nov(2 + i), Comp(1, 1m, lot: lot)));
            lot = chain[i] + "-1";
            h.Run(Output(order, Nov(2 + i), 1m, lot: lot));
        }

        var standard = await TraceAsync(h.Kernel, R, lot: "L-R1");
        var deep = await TraceAsync(h.Kernel, R, lot: "L-R1", maxDepth: 20);

        Assert.Equal(Enumerable.Range(1, 10), standard.Select(r => r.Depth));
        Assert.Equal(Enumerable.Range(1, 12), deep.Select(r => r.Depth));
        Assert.Equal(("D6", "D6-1", TraceEdgeKind.Output), (deep[^1].ItemNo, deep[^1].Lot, deep[^1].Kind));
        Assert.Equal(Outline(standard), Outline(deep.Take(10).ToArray()));
        Assert.Equal(Outline(deep.Where(r => r.Depth <= 3).ToArray()), Outline(await TraceAsync(h.Kernel, R, lot: "L-R1", maxDepth: 3)));
    }
}
