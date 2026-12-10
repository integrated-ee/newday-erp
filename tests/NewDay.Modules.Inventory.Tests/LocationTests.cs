using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests;

/// <summary>docs/specs/inventory.md §2 Locations and bins, part A1: INV10–INV14 and INV34.</summary>
public sealed class LocationTests
{
    private static Scenario Books() => Scenario.For(TestModules()).GivenExecuted(InventoryTestData.Books());

    private static readonly StreamId MainStream = InventoryStreams.Location(Company, Main);

    private static (string Code, bool Blocked)[] Bins(LocationState state) => [.. state.Bins.Select(b => (b.Code, b.Blocked))];

    [Fact]
    public async Task INV10_two_locations_MAIN_lists_its_bins_and_the_bin_lookup_is_per_location()
    {
        var result = Books().GivenExecuted(MainLocation()).When(ShopLocation());

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var main = result.Kernel.State<LocationState>(MainStream);
        Assert.NotNull(main);
        Assert.Equal(("Main warehouse", true, false), (main.Name, main.BinsRequired, main.Blocked));
        Assert.Equal(new[] { (A01, false), (A02, false) }, Bins(main));
        var shop = result.Kernel.State<LocationState>(InventoryStreams.Location(Company, Shop));
        Assert.NotNull(shop);
        Assert.False(shop.BinsRequired);
        Assert.Empty(shop.Bins);

        var mainBins = await Lookup(result.Kernel, InventoryReadNames.Bin, "", Filter(("locationCode", Main)));
        Assert.Equal(new[] { A01, A02 }, mainBins.Select(o => o.Id));
        Assert.Empty(await Lookup(result.Kernel, InventoryReadNames.Bin, "", Filter(("locationCode", Shop))));

        var list = await All<LocationListRow>(result.Kernel, InventoryReadNames.LocationList);
        Assert.Equal(new[] { Main, Shop }, list.Select(r => r.Code).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("code", "location.code-invalid")]
    [InlineData("name", "location.name-required")]
    [InlineData("bins", "location.bins-not-used")]
    [InlineData("bins[1]", "location.bin-duplicate")]
    [InlineData("lowercase-bin", "bin.code-invalid")]
    [InlineData("long-bin", "bin.code-invalid")]
    public void INV11_location_create_refuses_each_invalid_field(string @case, string code)
    {
        var (command, field) = @case switch
        {
            "code" => (new CreateLocation(Id(), "main warehouse", "Main warehouse"), "code"),
            "name" => (new CreateLocation(Id(), Main, " "), "name"),
            "bins" => (new CreateLocation(Id(), Main, "Main warehouse", BinsRequired: false, Bins: [A01]), "bins"),
            "bins[1]" => (new CreateLocation(Id(), Main, "Main warehouse", true, [A01, A01]), "bins[1]"),
            "lowercase-bin" => (new CreateLocation(Id(), Main, "Main warehouse", true, ["a-01"]), "bins[0]"),
            _ => (new CreateLocation(Id(), Main, "Main warehouse", true, [new string('A', 21)]), "bins[0]"),
        };

        var result = Books().When(command).ThenRefused(code, field);
        Assert.Null(result.Kernel.State<LocationState>(MainStream));
    }

    [Fact]
    public void INV11_a_location_code_taken_is_refused() =>
        Books().GivenExecuted(MainLocation()).When(new CreateLocation(Id(), Main, "Other")).ThenRefused("location.code-taken", "code");

    [Fact]
    public void INV11_a_bin_code_of_20_characters_is_allowed()
    {
        var result = Books().When(new CreateLocation(Id(), Main, "Main warehouse", true, [new string('A', 20)]));
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
    }

    [Fact]
    public void INV12_location_update_adds_a_bin_and_blocks_another_as_version_2()
    {
        var result = Books().GivenExecuted(MainLocation()).When(new UpdateLocation(Id(), Main, AddBins: ["A-03"], BlockBins: [A02]));

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var main = result.Kernel.State<LocationState>(MainStream)!;
        Assert.Equal(new[] { (A01, false), (A02, true), ("A-03", false) }, Bins(main));
        Assert.Equal(2L, result.Kernel.Load(MainStream).Version);
    }

    [Fact]
    public async Task INV12_a_blocked_bin_is_not_offered_by_the_bin_lookup()
    {
        var kernel = NewKernel(new UpdateLocation(Id(), Main, BlockBins: [A02]));
        var options = await Lookup(kernel, InventoryReadNames.Bin, "", Filter(("locationCode", Main)));
        Assert.Equal(new[] { A01 }, options.Select(o => o.Id));
    }

    [Fact]
    public void INV13_a_blocked_bin_takes_nothing_in_but_stock_can_leave_it()
    {
        var kernel = NewKernel(
            Receipt(Nov(2), Main, RLine(W, 5m, 10m, A02)),
            new UpdateLocation(Id(), Main, AddBins: ["A-03"], BlockBins: [A02]));

        var receipt = Refuse(kernel, Receipt(Nov(3), Main, RLine(W, 1m, 10m, A02)));
        Error(receipt, "bin.blocked", "lines[0].bin");

        Run(kernel, Issue(Nov(3), Main, ILine(W, 5m, A02)));
        Assert.Equal(0m, Bucket(kernel, W, Main, A02));
    }

    [Fact]
    public void INV13_unblocking_a_bin_lets_stock_in_again()
    {
        var kernel = NewKernel(new UpdateLocation(Id(), Main, BlockBins: [A02]), new UpdateLocation(Id(), Main, UnblockBins: [A02]));
        Run(kernel, Receipt(Nov(3), Main, RLine(W, 1m, 10m, A02)));
        Assert.Equal(1m, Bucket(kernel, W, Main, A02));
    }

    [Fact]
    public void INV14_a_blocked_location_refuses_receipts_and_issues_but_not_a_reversal()
    {
        var kernel = NewKernel(Inv20(), new UpdateLocation(Id(), Main, Blocked: true));

        Error(Refuse(kernel, Receipt(Nov(3), Main, RLine(W, 1m, 10m, A01))), "location.blocked", "locationCode");
        Error(Refuse(kernel, Issue(Nov(3), Main, ILine(W, 1m, A01))), "location.blocked", "locationCode");

        Run(kernel, Reverse("ST-1", Nov(3)));
        Assert.Equal((0m, 0m), Position(kernel, W, Main));
    }

    [Fact]
    public void INV14_a_blocked_item_does_not_stop_a_reversal_either()
    {
        var kernel = NewKernel(Inv20(), new UpdateItem(Id(), W, Blocked: true));
        Run(kernel, Reverse("ST-1", Nov(3)));
        Assert.Equal((0m, 0m), Position(kernel, W, Main));
    }

    [Fact]
    public void INV34_updating_an_unknown_location_is_refused_suggesting_location_create()
    {
        var result = Books().When(new UpdateLocation(Id(), "NOPE", Name: "x")).ThenRefused("location.not-found", "code");
        Assert.Equal("location.create", Error(result.Executed, "location.not-found").Suggestion?.Command);
    }

    [Fact]
    public void INV34_blocking_an_unknown_bin_is_refused() =>
        Books().GivenExecuted(MainLocation()).When(new UpdateLocation(Id(), Main, BlockBins: ["Z-9"])).ThenRefused("bin.not-found", "blockBins[0]");

    [Fact]
    public void INV34_adding_an_existing_bin_is_refused() =>
        Books().GivenExecuted(MainLocation()).When(new UpdateLocation(Id(), Main, AddBins: [A01])).ThenRefused("location.bin-duplicate", "addBins[0]");

    [Fact]
    public void INV34_a_location_without_bins_cannot_get_one() =>
        Books().GivenExecuted(ShopLocation()).When(new UpdateLocation(Id(), Shop, AddBins: [A01])).ThenRefused("location.bins-not-used", "addBins");
}
