using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>Lot attributes and the dimension lookup (section 7b, I-M7): MF230–MF233.</summary>
public sealed class LotDimensionsTests
{
    private static StockLotState LotOf(InMemoryKernel kernel, string item, string lot) => kernel.State<StockLotState>(InventoryStreams.Lot(Company, item, lot))!;

    private static Dictionary<string, string> ThreeCoils(params (string Key, string Value)[] more) =>
        F([("itemNo", $"{Coil2000},{Coil1000},{Coil1250}"), .. more]);

    [Fact]
    public void MF230_receipts_create_lots_with_attributes_and_refuse_missing_conflicting_and_lotless_attributes()
    {
        // [SCENARIO] MF230
        var h = CoilHarness();

        foreach (var (item, lot, attributes) in new[]
        {
            (Coil2000, "K-1", Coil(2000m, 60m, 1884m)), (Coil1000, "K-2", Coil(1000m, 30m, 471m)),
            (Coil1250, "K-3", Coil(1250m, 24m, 471m)), (Coil1000, "K-4", Coil(1000m, 2m, 31.4m)),
        })
        {
            Assert.Equal(attributes, LotOf(h.Kernel, item, lot).Attributes);
            Assert.Equal(1L, h.Kernel.Load(InventoryStreams.Lot(Company, item, lot)).Version);
        }

        var missing = Error(h.Refuse(StockIn(Dec(2), Plant, RLine(Coil1000, 5m, 16.00m, lot: "K-5").WithLotAttributes(new LotAttributes(1000m, 2m, 5m, null)))), "lot.attributes-required");
        Assert.Equal("lines[0].lotAttributes", missing.Field);
        Assert.Contains("weight", Arg(missing, "missing"), StringComparison.Ordinal);
        Assert.DoesNotContain("width", Arg(missing, "missing"), StringComparison.Ordinal);

        var conflict = Error(h.Refuse(StockIn(Dec(2), Plant, RLine(Coil1000, 5m, 16.00m, lot: "K-2").WithLotAttributes(Coil(1100m, 5m, 78.5m)))), "lot.attributes-conflict");
        Assert.Equal("lines[0].lotAttributes.width", conflict.Field);
        Assert.Equal("1000", Arg(conflict, "width"));

        var lotless = Error(h.Refuse(new UpdateItem(Id(), Sw).WithLotAttributes([LotAttribute.Width])), "item.lot-attributes-need-lots");
        Assert.Equal("lotAttributes", lotless.Field);
    }

    [Fact]
    public async Task MF231_the_lot_lookup_merges_item_ranges_by_width_and_follows_a_correction_in_the_same_commit()
    {
        // [SCENARIO] MF231
        var h = CoilHarness();

        var rows = await All<StockLotRow>(h.Kernel, InventoryM2ReadNames.Lots, ThreeCoils(("widthMin", "1000"), ("lengthMin", "3")));
        Assert.Equal(
            new[] { ("K-2", Coil1000, 1000m, 30m), ("K-3", Coil1250, 1250m, 24m), ("K-1", Coil2000, 2000m, 60m) },
            rows.Select(r => (r.Lot, r.ItemNo, r.Width ?? 0m, r.Length ?? 0m)).ToArray());

        Assert.Empty(await All<StockLotRow>(h.Kernel, InventoryM2ReadNames.Lots, F(("itemNo", Coil1000), ("widthMin", "1100"))));

        var noItem = await Assert.ThrowsAsync<QueryRefusedException>(() => All<StockLotRow>(h.Kernel, InventoryM2ReadNames.Lots, F(("widthMin", "1000"))));
        Assert.Equal(("query.parameter-required", "itemNo"), (noItem.Error.Code, noItem.Error.Field));

        // production-web.md (#517): without an item but with a location the read uses the location partition, and the
        // rows open the stock-lot record.
        var atPlant = await All<StockLotRow>(h.Kernel, InventoryM2ReadNames.Lots, F(("locationCode", Plant), ("widthMin", "1000")));
        Assert.Equal(new[] { "K-2", "K-4", "K-3", "K-1" }, atPlant.Select(r => r.Lot).ToArray());
        Assert.Equal("stock-lot", h.Kernel.Catalog.Queries.Single(q => q.Name == InventoryM2ReadNames.Lots).Entity);

        var many = string.Join(",", Enumerable.Range(1, 21).Select(i => $"ITEM-{i}"));
        var tooMany = await Assert.ThrowsAsync<QueryRefusedException>(() => All<StockLotRow>(h.Kernel, InventoryM2ReadNames.Lots, F(("itemNo", many))));
        Assert.Equal(("query.parameter-invalid", "itemNo"), (tooMany.Error.Code, tooMany.Error.Field));
        Assert.Equal("20", Arg(tooMany.Error, "max"));

        h.Run(new CorrectLotAttributes(Id(), Coil1000, "K-2", Coil(1010m, 30m, 471m)));

        var after = await All<StockLotRow>(h.Kernel, InventoryM2ReadNames.Lots, ThreeCoils(("widthMin", "1000"), ("lengthMin", "3")));
        Assert.Equal(new[] { ("K-2", 1010m), ("K-3", 1250m), ("K-1", 2000m) }, after.Select(r => (r.Lot, r.Width ?? 0m)).ToArray());
        // K-2 has left the 1000 key; K-4 (COIL-1000, width 1000, 2 m) is still there and has no length filter (erratum E11).
        Assert.Equal(new[] { "K-4" }, (await All<StockLotRow>(h.Kernel, InventoryM2ReadNames.Lots, F(("itemNo", Coil1000), ("widthMin", "1000"), ("widthMax", "1005")))).Select(r => r.Lot).ToArray());

        var precision = Error(h.Refuse(new CorrectLotAttributes(Id(), Coil1000, "K-2", Coil(1000.0005m, 30m, 471m))), "lot.attributes-invalid");
        Assert.True(precision.Args?.ContainsKey("width"), $"lot.attributes-invalid must name width: {Json(precision.Args)}");
    }

    [Fact]
    public async Task MF232_remaining_length_is_the_lots_on_hand_for_a_length_is_quantity_item()
    {
        // [SCENARIO] MF232: MO-80 stands in as a BLANK order of 14 (21 m of COIL-2000, choice C7).
        var h = CoilHarness();
        var order = OrderNo(h.Run(CreateOrder(Blank, 14m, Dec(2))));
        h.Run(Release(order, Dec(2)));
        h.Run(Consume(order, Dec(3), Comp(1, 21m, lot: "K-1")));

        Assert.Equal(39m, LotOf(h.Kernel, Coil2000, "K-1").RemainingLength);
        var k1 = Assert.Single(await All<StockLotRow>(h.Kernel, InventoryM2ReadNames.Lots, F(("itemNo", Coil2000))));
        Assert.Equal((39m, 39m, 60m), (k1.RemainingLength, k1.OnHand, k1.Length));
        Assert.Empty(await All<StockLotRow>(h.Kernel, InventoryM2ReadNames.Lots, F(("itemNo", Coil2000), ("lengthMin", "40"))));
        Assert.Single(await All<StockLotRow>(h.Kernel, InventoryM2ReadNames.Lots, F(("itemNo", Coil2000), ("lengthMin", "39"))));
    }

    [Fact]
    public void MF233_correcting_attributes_versions_the_lot_without_an_entry_and_needs_a_reason()
    {
        // [SCENARIO] MF233
        var h = CoilHarness();
        var journal = h.Kernel.Journal.Count;

        var result = h.RunSimulated(new CorrectLotAttributes(Id(), Coil1250, "K-3", Coil(1250m, 24m, 468m)));

        var corrected = Assert.Single(Emitted<LotAttributesCorrected>(result));
        Assert.Equal(468m, corrected.Attributes.Weight);
        Assert.Equal(2L, h.Kernel.Load(InventoryStreams.Lot(Company, Coil1250, "K-3")).Version);
        Assert.Equal(468m, LotOf(h.Kernel, Coil1250, "K-3").Attributes?.Weight);
        Assert.Equal(1250m, LotOf(h.Kernel, Coil1250, "K-3").Attributes?.Width);
        Assert.Empty(result.JournalEntries);
        Assert.Equal(journal, h.Kernel.Journal.Count);
        // Version 1 is kept: the lot's version 1 still carries the receipt's 471.
        var first = h.Kernel.LoadVersion(InventoryStreams.Lot(Company, Coil1250, "K-3"), 1);
        Assert.Equal(471m, Assert.IsType<StockLotState>(first.State).Attributes?.Weight);

        var noReason = h.Refuse(new CorrectLotAttributes(Id(), Coil1250, "K-3", Coil(1250m, 24m, 467m)), NoReason);
        Assert.Contains(noReason.Errors, e => e.Code == "kernel.reason-required");
    }
}
