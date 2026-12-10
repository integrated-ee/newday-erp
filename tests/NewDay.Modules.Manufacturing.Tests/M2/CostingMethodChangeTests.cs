using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>Changing an item's costing method (section 7, I-M6): MF67–MF69.</summary>
public sealed class CostingMethodChangeTests
{
    private static readonly DateOnly Jan1 = new(2027, 1, 1);

    private static ItemState ItemOf(InMemoryKernel kernel, string item) => kernel.State<ItemState>(InventoryStreams.Item(Company, item))!;

    private static ManufacturingHarness Glue() => NewHarness(
        Item(M2Data.Glue, "Glue", "KG", Goods, CostingMethod.Average),
        StockIn(Nov(1), Plant, RLine(M2Data.Glue, 100m, 1.00m)),
        StockIn(Dec(1), Plant, RLine(M2Data.Glue, 100m, 2.00m)),
        StockOut(Dec(10), Plant, ILine(M2Data.Glue, 100m)));

    private static ChangeCostingMethod ToFifo(string item, DateOnly date, OpeningValueBasis basis = OpeningValueBasis.Carrying, string? restatement = null) =>
        new(Id(), item, date, CostingMethod.Fifo, basis, restatement);

    [Fact]
    public void MF67_average_to_fifo_opens_one_layer_at_the_carrying_value_and_reverses_until_the_item_moves()
    {
        // [SCENARIO] MF67
        var h = NewHarness();
        Assert.Equal((1000m, 100.00m), Position(h.Kernel, Sw, Plant));

        var change = h.RunSimulated(ToFifo(Sw, Nov(6)));

        Assert.Empty(change.JournalEntries);
        Assert.Equal(CostingMethod.Fifo, ItemOf(h.Kernel, Sw).CostingMethod);
        var changed = Assert.Single(Emitted<CostingMethodChanged>(change));
        Assert.Equal((CostingMethod.Average, CostingMethod.Fifo, Nov(6)), (changed.From, changed.To, changed.PostingDate));
        var version = StockVersion(h.Kernel, Sw, Plant);
        Assert.Equal(StockMovementKind.MethodChange, Movement(h.Kernel, Sw, Plant, version)!.Kind);
        var layer = Layer(h.Kernel, Sw, Plant, version)!;
        Assert.Equal((1000m, 100.00m, 1000m, 100.00m), (layer.QuantityIn, layer.BaseIn, layer.QuantityLeft, layer.BaseLeft));
        Assert.Equal((1000m, 100.00m), Position(h.Kernel, Sw, Plant));

        var reversed = h.RunSimulated(new ReverseCostingMethodChange(Id(), Sw, Nov(6)));
        Assert.Empty(reversed.JournalEntries);
        Assert.Equal(CostingMethod.Average, ItemOf(h.Kernel, Sw).CostingMethod);
        Assert.Equal((1000m, 100.00m), Position(h.Kernel, Sw, Plant));

        h.Run(ToFifo(Sw, Nov(6)));
        h.Run(StockOut(Nov(7), Plant, ILine(Sw, 1m)));
        var moved = Error(h.Refuse(new ReverseCostingMethodChange(Id(), Sw, Nov(8))), "item.moved-since-method-change");
        Assert.Equal("itemNo", moved.Field);
        Assert.Equal(CostingMethod.Fifo, ItemOf(h.Kernel, Sw).CostingMethod);

        var back = h.Refuse(new ChangeCostingMethod(Id(), Sw, Nov(8), CostingMethod.Average));
        Assert.Contains(back.Errors, e => e.Code == "item.method-change-not-supported");
    }

    [Fact]
    public void MF67_a_method_change_needs_a_reason()
    {
        var h = NewHarness();

        Assert.Contains(h.Refuse(ToFifo(Sw, Nov(6)), NoReason).Errors, e => e.Code == "kernel.reason-required");
    }

    [Fact]
    public async Task MF68_the_effect_read_and_a_fifo_opening_value_restated_against_equity_then_reversed()
    {
        // [SCENARIO] MF68
        var h = Glue();
        Assert.Equal((100m, 150.00m), Position(h.Kernel, M2Data.Glue, Plant));

        var effect = Assert.Single(await All<CostingMethodChangeEffectRow>(h.Kernel, InventoryM2ReadNames.CostingMethodChangeEffect, F(("itemNo", M2Data.Glue), ("date", "2027-01-01"))));
        Assert.Equal((Plant, 100m, 150.00m, 200.00m, 50.00m), (effect.LocationCode, effect.Quantity, effect.Carrying, effect.FifoValue, effect.Difference));

        var change = h.RunSimulated(ToFifo(M2Data.Glue, Jan1, OpeningValueBasis.Fifo, RetainedEarnings));

        Assert.Equal(Sorted([L(InventoryAccount, 50.00m, M2Data.Glue, Plant), L(RetainedEarnings, -50.00m)]), NetOf(change));
        Assert.All(change.JournalEntries, e => Assert.Equal(Jan1, e.PostingDate));
        var version = StockVersion(h.Kernel, M2Data.Glue, Plant);
        Assert.Equal(StockMovementKind.MethodChange, Movement(h.Kernel, M2Data.Glue, Plant, version)!.Kind);
        var layer = Layer(h.Kernel, M2Data.Glue, Plant, version)!;
        Assert.Equal((100m, 200.00m), (layer.QuantityIn, layer.BaseIn));
        Assert.Equal((100m, 200.00m), Position(h.Kernel, M2Data.Glue, Plant));
        // Comparatives are not restated: nothing is dated in 2026.
        Assert.DoesNotContain(change.JournalEntries, e => e.PostingDate.Year == 2026);

        var reversal = h.RunSimulated(new ReverseCostingMethodChange(Id(), M2Data.Glue, Jan1));

        Assert.Equal(Sorted([L(InventoryAccount, -50.00m, M2Data.Glue, Plant), L(RetainedEarnings, 50.00m)]), NetOf(reversal));
        Assert.Equal(CostingMethod.Average, ItemOf(h.Kernel, M2Data.Glue).CostingMethod);
        Assert.Equal((100m, 150.00m), Position(h.Kernel, M2Data.Glue, Plant));
        Assert.Equal(0m, Balance(h.Kernel, RetainedEarnings));
    }

    [Fact]
    public void MF69_restatement_refusals_date_not_a_year_start_account_missing_account_not_equity()
    {
        // [SCENARIO] MF69
        var h = Glue();

        var date = Error(h.Refuse(ToFifo(M2Data.Glue, Dec(15), OpeningValueBasis.Fifo, RetainedEarnings)), "item.restatement-date-invalid");
        Assert.Equal("postingDate", date.Field);
        Assert.Equal(("2026-12-15", "2027-01-01"), (Arg(date, "date"), Arg(date, "yearStart")));

        Assert.Equal("restatementAccount", Error(h.Refuse(ToFifo(M2Data.Glue, Jan1, OpeningValueBasis.Fifo)), "item.restatement-account-required").Field);

        var invalid = Error(h.Refuse(ToFifo(M2Data.Glue, Jan1, OpeningValueBasis.Fifo, Adjustment)), "item.restatement-account-invalid");
        Assert.Equal("restatementAccount", invalid.Field);
        Assert.Equal(Adjustment, Arg(invalid, "account"));

        var committed = h.Run(ToFifo(M2Data.Glue, Jan1, OpeningValueBasis.Fifo, RetainedEarnings));
        Assert.Equal(Sorted([L(InventoryAccount, 50.00m, M2Data.Glue, Plant), L(RetainedEarnings, -50.00m)]), NetOf(committed));
    }
}
