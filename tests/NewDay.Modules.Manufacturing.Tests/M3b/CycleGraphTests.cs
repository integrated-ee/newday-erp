using NewDay.Kernel;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.CycData;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// Section 13c, the production graph with <c>returned</c> outputs (MF210, MF222, MF261's formation date) and a merge of
/// two cycles ("The production graph": the merging edge's date becomes the new key's <c>formedOn</c>).
/// </summary>
public sealed class CycleGraphTests
{
    private static string[] Tokens(string path) =>
        [.. path.Split((char[])[' ', '→', '-', '>', ',', ';', '<', '(', ')'], StringSplitOptions.RemoveEmptyEntries)];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MF210_one_cycle_keyed_SOLVENT_with_SOLVENT_and_SPENT_whichever_BOM_is_certified_first(bool solventFirst)
    {
        // [SCENARIO] MF210
        var h = CycHarness(new CycGivens(SolventFirst: solventFirst));
        var k = h.Kernel;

        var expected = Json(new ProductionCycle(Solvent, [Solvent, Spent], Oct(1)));
        Assert.Equal(expected, Json(GraphRow(k, Solvent)!.Cycle));
        Assert.Equal(expected, Json(GraphRow(k, Spent)!.Cycle));
        Assert.Null(GraphRow(k, Coating)!.Cycle);

        // The returned output makes the edge SOLVENT → SPENT; the co-product SOLVENT → COATING; recovery SPENT → SOLVENT.
        Assert.Equal(new[] { Spent }, GraphRow(k, Solvent)!.MadeFrom);
        Assert.Equal(new[] { Coating, Spent }, GraphRow(k, Solvent)!.UsedIn);
        Assert.Equal(new[] { Solvent }, GraphRow(k, Spent)!.MadeFrom);
        Assert.Equal(new[] { Solvent }, GraphRow(k, Spent)!.UsedIn);
        Assert.Equal(new[] { Solvent }, GraphRow(k, Coating)!.MadeFrom);
        Assert.Empty(GraphRow(k, Coating)!.UsedIn);
    }

    [Fact]
    public void A_by_product_makes_no_edge()
    {
        // "by-products get no edge (their value does not depend on cost)": WATER is a by-product of BOM SOLVENT.
        var h = CycHarness(new CycGivens(WaterByProduct: true));
        Assert.Empty(GraphRow(h.Kernel, Water)?.MadeFrom ?? []);
        Assert.DoesNotContain(Water, GraphRow(h.Kernel, Spent)!.UsedIn);
    }

    [Fact]
    public void MF261_the_cycle_is_dated_by_the_BOM_version_whose_edge_closed_the_loop()
    {
        // [SCENARIO] MF261 (graph): BOM COATING (1 Oct) first, BOM SOLVENT valid from 1 Dec closes the loop.
        var h = CycHarness(new CycGivens(SolventBomFrom: Dec(1)));
        Assert.Equal(Json(new ProductionCycle(Solvent, [Solvent, Spent], Dec(1))), Json(GraphRow(h.Kernel, Solvent)!.Cycle));
    }

    [Fact]
    public void MF222_a_member_cannot_become_FIFO()
    {
        // [SCENARIO] MF222 (item)
        var h = CycHarness();
        var error = Error(h.Refuse(new UpdateItem(Id(), Solvent, CostingMethod: CostingMethod.Fifo)), "item.cycle-method", "costingMethod");
        Assert.Equal(Solvent, Arg(error, "cycle"));
        Assert.Equal(CostingMethod.Average, h.Kernel.State<ItemState>(InventoryStreams.Item(Company, Solvent))!.CostingMethod);
    }

    [Fact]
    public void MF222_a_BOM_putting_FIFO_COATING_into_the_cycle_is_refused_with_its_path()
    {
        // [SCENARIO] MF222 (BOM): SOLVENT V2 consumes COATING, so COATING → SOLVENT → COATING would be a loop with a FIFO item.
        var h = CycHarness(more: Bom(Solvent, "V2", Dec(1), Line(Spent, 1m), Line(Coating, 0.1m)));

        var error = Error(h.Refuse(Certify(Solvent, "V2")), "bom.cycle-method", "lines[1].componentItemNo");

        Assert.Equal(Coating, Arg(error, "item"));
        var path = Tokens(Arg(error, "path"));
        Assert.Equal(Coating, path[0]);
        Assert.Equal(Coating, path[^1]);
        Assert.Contains(Solvent, path);
        Assert.Null(GraphRow(h.Kernel, Coating)!.Cycle);
        Assert.DoesNotContain(Coating, GraphRow(h.Kernel, Solvent)!.MadeFrom);
    }

    [Fact]
    public void MF222_a_consumption_putting_FIFO_COATING_into_the_cycle_is_refused()
    {
        // [SCENARIO] MF222 (consumption form, "The production graph": production.cycle-method at consumption).
        var h = CycHarness();
        var docs = Cyc(h, new CycRun(ThroughStep: 3));

        var error = Error(h.Refuse(Consume(docs.Mo51, Dec(5), Unplanned(Coating, 1m))), "production.cycle-method", "lines[0].itemNo");

        Assert.Equal(Coating, Arg(error, "item"));
        Assert.Contains(Solvent, Tokens(Arg(error, "path")));
        Assert.DoesNotContain(Coating, GraphRow(h.Kernel, Solvent)!.MadeFrom);
    }

    [Fact]
    public void Two_cycles_merged_by_a_new_edge_take_the_lowest_key_and_the_merging_edges_date()
    {
        // "on a merge, the date of the edge that merged them, which becomes the new key's formation date".
        const string x1 = "MX-1", x2 = "MX-2", y1 = "MY-1", y2 = "MY-2";
        var h = EmptyHarness(
            Item(x1, "X1", "L", Goods, CostingMethod.Average),
            Item(x2, "X2", "L", Goods, CostingMethod.Average),
            Item(y1, "Y1", "L", Goods, CostingMethod.Average),
            Item(y2, "Y2", "L", Goods, CostingMethod.Average),
            Bom(x1, V1Code, Oct(1), Line(x2, 1m)),
            Certify(x1, V1Code),
            Bom(x2, V1Code, Oct(1), Line(x1, 1m)),
            Certify(x2, V1Code),
            Bom(y1, V1Code, Nov(1), Line(y2, 1m)),
            Certify(y1, V1Code),
            Bom(y2, V1Code, Nov(1), Line(y1, 1m)),
            Certify(y2, V1Code),
            Bom(x1, "V2", Dec(1), Line(x2, 1m), Line(y1, 1m)),
            Certify(x1, "V2"));
        Assert.Equal(Json(new ProductionCycle(x1, [x1, x2], Oct(1))), Json(GraphRow(h.Kernel, x1)!.Cycle));
        Assert.Equal(Json(new ProductionCycle(y1, [y1, y2], Nov(1))), Json(GraphRow(h.Kernel, y2)!.Cycle));

        h.Run(Bom(y1, "V2", Dec(10), Line(y2, 1m), Line(x1, 1m)));
        h.Run(Certify(y1, "V2"));

        var merged = Json(new ProductionCycle(x1, [x1, x2, y1, y2], Dec(10)));
        foreach (var item in new[] { x1, x2, y1, y2 })
        {
            Assert.Equal(merged, Json(GraphRow(h.Kernel, item)!.Cycle));
        }
    }
}
