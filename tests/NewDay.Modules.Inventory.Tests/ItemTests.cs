using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests;

/// <summary>docs/specs/inventory.md §1 Items, part A1: INV1–INV8.</summary>
public sealed class ItemTests
{
    private static Scenario Books() => Scenario.For(TestModules()).GivenExecuted(InventoryTestData.Books());

    private static readonly StreamId WStream = InventoryStreams.Item(Company, W);

    [Fact]
    public async Task INV1_item_create_saves_version_1_with_the_defaults_lists_it_and_the_lookup_finds_it()
    {
        // [SCENARIO] INV1: tracking none, costing average, not blocked; on item-list; the item lookup finds it by "wid".
        var result = Books().When(new CreateItem(Id(), W, "Widget", "PCS", Goods));

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var state = result.Kernel.State<ItemState>(WStream);
        Assert.NotNull(state);
        Assert.Equal((W, "Widget", "PCS", Goods, ItemTracking.None, CostingMethod.Average, false),
            (state.No, state.Description, state.Unit, state.ProductGroup, state.Tracking, state.CostingMethod, state.Blocked));
        Assert.Equal(1L, result.Kernel.Load(WStream).Version);
        Assert.Equal(Company.Value.ToString("D") + ":" + W, WStream.Key);

        var rows = await All<ItemListRow>(result.Kernel, InventoryReadNames.ItemList);
        Assert.Equal(W, Assert.Single(rows).No);

        var options = await Lookup(result.Kernel, InventoryReadNames.Item, "wid");
        Assert.Equal(W, Assert.Single(options).Id);
        Assert.Empty(await Lookup(result.Kernel, InventoryReadNames.Item, "zzz"));
    }

    public static TheoryData<string, string, string, string, CostingMethod, ItemTracking, string, string> Inv2Cases() => new()
    {
        // no, description, unit, group, costing, tracking, code, field
        { "widget!", "Widget", "PCS", Goods, CostingMethod.Average, ItemTracking.None, "item.no-invalid", "no" },
        { "W", " ", "PCS", Goods, CostingMethod.Average, ItemTracking.None, "item.description-required", "description" },
        { "W", "Widget", "pieces of 12", Goods, CostingMethod.Average, ItemTracking.None, "item.unit-invalid", "unit" },
        { "W", "Widget", "PCS", "NOPE", CostingMethod.Average, ItemTracking.None, "posting.group-not-found", "productGroup" },
        { "W", "Widget", "PCS", Goods, CostingMethod.Specific, ItemTracking.None, "item.specific-needs-tracking", "costingMethod" },
        { "W", "Widget", "PCS", Goods, CostingMethod.Average, ItemTracking.LotAndSerial, "item.tracking-not-available", "tracking" },
    };

    [Theory]
    [MemberData(nameof(Inv2Cases))]
    public void INV2_item_create_refuses_each_invalid_field(string no, string description, string unit, string group, CostingMethod costing, ItemTracking tracking, string code, string field)
    {
        var result = Books()
            .When(new CreateItem(Id(), no, description, unit, group, tracking, costing))
            .ThenRefused(code, field);

        if (code == "item.costing-method-not-available")
        {
            var expected = costing switch { CostingMethod.Standard => "standard", CostingMethod.Specific => "specific", _ => "fifo" };
            Assert.Equal(expected, Arg(Error(result.Executed, code), "method"));
        }

        Assert.Null(result.Kernel.State<ItemState>(InventoryStreams.Item(Company, no)));
    }

    [Fact]
    public void INV2_an_item_number_already_taken_is_refused() =>
        Books()
            .GivenExecuted(new CreateItem(Id(), W, "Widget", "PCS", Goods))
            .When(new CreateItem(Id(), W, "Another widget", "PCS", Goods))
            .ThenRefused("item.no-taken", "no");

    [Fact]
    public void INV3_an_item_without_movements_takes_a_new_description_tracking_and_unit_as_version_2()
    {
        var result = Books()
            .GivenExecuted(new CreateItem(Id(), W, "Widget", "PCS", Goods))
            .When(new UpdateItem(Id(), W, Description: "Widget, blue", Unit: "BOX", Tracking: ItemTracking.Lot));

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var state = result.Kernel.State<ItemState>(WStream)!;
        Assert.Equal(("Widget, blue", "BOX", ItemTracking.Lot, Goods, CostingMethod.Average), (state.Description, state.Unit, state.Tracking, state.ProductGroup, state.CostingMethod));
        Assert.Equal(2L, result.Kernel.Load(WStream).Version);
    }

    [Theory]
    [InlineData("tracking")]
    [InlineData("unit")]
    [InlineData("productGroup")]
    public void INV4_after_a_receipt_the_tracking_unit_and_group_are_locked(string field)
    {
        // [SCENARIO] INV4: item-moved/{company}:WIDGET exists after INV20, so these fields are locked.
        var update = field switch
        {
            "tracking" => new UpdateItem(Id(), W, Tracking: ItemTracking.Lot),
            "unit" => new UpdateItem(Id(), W, Unit: "BOX"),
            _ => new UpdateItem(Id(), W, ProductGroup: "SERVICES"),
        };

        var result = Given(Inv20()).When(update).ThenRefused("item.locked-after-movements", field);
        Assert.NotNull(result.Kernel.State<ItemMovedRow>(InventoryStreams.ItemMoved(Company, W)));
        Assert.Equal(1L, result.Kernel.Load(WStream).Version);
    }

    [Fact]
    public void INV4_with_part_B_fifo_after_a_receipt_is_refused_as_locked()
    {
        // [SCENARIO] INV4 / INV4b (part B, #141): fifo is available, so a method change of a moved item meets the lock.
        var result = Given(Inv20())
            .When(new UpdateItem(Id(), W, CostingMethod: CostingMethod.Fifo))
            .ThenRefused("item.locked-after-movements", "costingMethod");

        Assert.DoesNotContain(result.Executed.Errors, e => e.Code == "item.costing-method-not-available");
    }

    [Fact]
    public void INV4_after_a_receipt_the_description_still_changes_as_version_2()
    {
        var result = Given(Inv20()).When(new UpdateItem(Id(), W, Description: "Widget, blue"));

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        Assert.Equal("Widget, blue", result.Kernel.State<ItemState>(WStream)!.Description);
        Assert.Equal(2L, result.Kernel.Load(WStream).Version);
    }

    [Fact]
    public void INV4_the_lock_comes_from_any_location_not_just_the_first()
    {
        // The item moved only at SHOP: the lock is per item, not per item and location.
        Given(Inv22())
            .When(new UpdateItem(Id(), W, Unit: "BOX"))
            .ThenRefused("item.locked-after-movements", "unit");
    }

    [Fact]
    public void INV4_a_receipt_that_was_reversed_still_leaves_the_item_locked()
    {
        // item-moved is written once and never again: a reversal does not unlock the item.
        Given(Inv20(), Reverse("ST-1", Nov(3)))
            .When(new UpdateItem(Id(), W, Tracking: ItemTracking.Lot))
            .ThenRefused("item.locked-after-movements", "tracking");
    }

    [Fact]
    public void INV5_a_blocked_item_is_refused_on_receipts_and_issues_and_posts_again_after_unblocking()
    {
        var kernel = NewKernel(Inv20(), new UpdateItem(Id(), W, Blocked: true));

        var receipt = Refuse(kernel, Receipt(Nov(3), Main, RLine(W, 1m, 12.50m, A01)));
        Assert.Equal("lines[0].itemNo", Error(receipt, "item.blocked").Field);
        var issue = Refuse(kernel, Issue(Nov(3), Main, ILine(W, 1m, A01)));
        Assert.Equal("lines[0].itemNo", Error(issue, "item.blocked").Field);

        Run(kernel, new UpdateItem(Id(), W, Blocked: false));
        Run(kernel, Receipt(Nov(3), Main, RLine(W, 1m, 12.50m, A01)));
        Run(kernel, Issue(Nov(3), Main, ILine(W, 1m, A01)));
        Assert.Equal(10m, Position(kernel, W, Main).Quantity);
    }

    [Fact]
    public void INV6_updating_an_unknown_item_is_refused_suggesting_item_create()
    {
        var result = Books().When(new UpdateItem(Id(), "NOPE", Description: "x")).ThenRefused("item.not-found", "no");
        Assert.Equal("item.create", Error(result.Executed, "item.not-found").Suggestion?.Command);
    }

    [Fact]
    public void INV7_the_item_record_keeps_both_versions_and_version_2_names_its_command()
    {
        var create = new CreateItem(Id(), W, "Widget", "PCS", Goods);
        var update = new UpdateItem(Id(), W, Description: "Widget, blue", Unit: "BOX", Tracking: ItemTracking.Lot);
        var kernel = new InMemoryKernel(ModuleCatalog.Build(TestModules()));
        foreach (var c in (Command[])[.. InventoryTestData.Books(), create, update])
        {
            Run(kernel, c);
        }

        var versions = kernel.RecordVersions.Where(v => v.Record == WStream).OrderBy(v => v.Version).ToArray();
        Assert.Equal(new long[] { 1, 2 }, versions.Select(v => v.Version));
        var v1 = Assert.IsType<ItemState>(versions[0].State);
        var v2 = Assert.IsType<ItemState>(versions[1].State);
        Assert.Equal(("Widget", "PCS", ItemTracking.None), (v1.Description, v1.Unit, v1.Tracking));
        Assert.Equal(("Widget, blue", "BOX", ItemTracking.Lot), (v2.Description, v2.Unit, v2.Tracking));
        Assert.Equal(create.CommandId, versions[0].CommandId);
        Assert.Equal(update.CommandId, versions[1].CommandId);
    }

    [Theory]
    [InlineData("description", "item.description-required")]
    [InlineData("productGroup", "posting.group-not-found")]
    [InlineData("unit", "item.unit-invalid")]
    [InlineData("costingMethod", "item.specific-needs-tracking")]
    public void INV8_item_update_refuses_invalid_values_and_writes_nothing(string field, string code)
    {
        var update = field switch
        {
            "description" => new UpdateItem(Id(), W, Description: " "),
            "productGroup" => new UpdateItem(Id(), W, ProductGroup: "NOPE"),
            "unit" => new UpdateItem(Id(), W, Unit: "x y"),
            _ => new UpdateItem(Id(), W, CostingMethod: CostingMethod.Specific), // W has no tracking (MF25)
        };

        var result = Books().GivenExecuted(new CreateItem(Id(), W, "Widget", "PCS", Goods)).When(update).ThenRefused(code, field);
        Assert.Equal(1L, result.Kernel.Load(WStream).Version);
        Assert.Single(result.Kernel.RecordVersions, v => v.Record == WStream);
    }
}
