using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.Planning;

/// <summary>
/// docs/specs/planning.md "Changes to other specs", manufacturing.md (P1): two list indexes over
/// <c>production-order</c>, partition <c>{company}|{item}|{location}</c>:
/// <c>production-open-components</c> (open component lines of draft and released orders, expected − consumed &gt; 0, by
/// start date then order no.) and <c>production-open-outputs</c> (open output lines, planned − output &gt; 0, by due
/// date). Tests first (#492): the indexes are found by their names' suffixes.
/// </summary>
public sealed class ProductionOpenLinesIndexTests
{
    private const string Components = "production-open-components";
    private const string Outputs = "production-open-outputs";

    private static string IndexName(InMemoryKernel k, string suffix)
    {
        var name = k.Catalog.ListIndexes.Keys.SingleOrDefault(n => n == suffix || n.EndsWith("." + suffix, StringComparison.Ordinal))
            ?? throw new Xunit.Sdk.XunitException($"Manufacturing must register the list index '{suffix}' (planning.md, Changes to other specs).");
        Assert.Equal(ProductionStreams.OrderCategory, k.Catalog.ListIndexes[name]);
        return name;
    }

    private static string Partition(string item, string location) => $"{Company.Value:D}|{item}|{location}";

    private static async Task<string[]> ReadAsync(InMemoryKernel k, string suffix, string item, string location = Plant)
    {
        var rows = await k.ListIndexAsync(TestContexts.Default.Tenant, new ListIndexRead(IndexName(k, suffix), Partition(item, location), 500), Ct);
        return [.. rows.Select(r => ((ProductionOrderState)r.Row.State!).No)];
    }

    private static string[] Placements(InMemoryKernel k, string suffix, string orderNo)
    {
        var stream = ProductionStreams.Order(Company, orderNo);
        return [.. k.Catalog.ListIndexEntries(stream, Order(k, orderNo)).Where(p => p.Index == IndexName(k, suffix)).Select(p => p.Partition)];
    }

    private static string NewOrder(ManufacturingHarness h, decimal quantity, DateOnly start, DateOnly due) =>
        OrderNo(h.Run(CreateOrder(T, quantity, start) with { DueDate = due }));

    [Fact]
    public async Task Component_lines_are_listed_per_item_and_location_by_start_date_then_order()
    {
        var h = NewHarness();
        var late = NewOrder(h, 1m, Nov(5), Nov(6));
        var early = NewOrder(h, 1m, Nov(2), Nov(9));
        var sameDay = NewOrder(h, 1m, Nov(5), Nov(5));
        h.Run(Release(early, Nov(2)));

        Assert.Equal([early, late, sameDay], await ReadAsync(h.Kernel, Components, B));
        Assert.Equal([early, late, sameDay], await ReadAsync(h.Kernel, Components, Sw));
        Assert.Equal([early, late, sameDay], await ReadAsync(h.Kernel, Components, R));
        Assert.Equal([Partition(B, Plant), Partition(R, Plant), Partition(Sw, Plant)], Placements(h.Kernel, Components, late).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Output_lines_are_listed_by_due_date()
    {
        var h = NewHarness();
        var first = NewOrder(h, 1m, Nov(2), Nov(20));
        var second = NewOrder(h, 1m, Nov(5), Nov(10));

        Assert.Equal([second, first], await ReadAsync(h.Kernel, Outputs, T));
        Assert.Equal([Partition(T, Plant)], Placements(h.Kernel, Outputs, first));
        Assert.Empty(await ReadAsync(h.Kernel, Outputs, B));
    }

    [Fact]
    public async Task A_fully_consumed_component_line_and_a_fully_output_line_leave()
    {
        var h = NewHarness();
        var mo = NewOrder(h, 1m, Nov(2), Nov(3));
        h.Run(Release(mo, Nov(2)));

        h.Run(Consume(mo, Nov(3), Comp(1, 4m)));
        h.Run(Consume(mo, Nov(3), Comp(2, 10m)));
        Assert.Empty(await ReadAsync(h.Kernel, Components, B));
        Assert.Equal([mo], await ReadAsync(h.Kernel, Components, Sw));

        h.Run(Output(mo, Nov(3), 1m, lot: "T-90"));
        Assert.Empty(await ReadAsync(h.Kernel, Outputs, T));
        Assert.Empty(Placements(h.Kernel, Outputs, mo));
    }

    [Fact]
    public async Task Cancel_and_close_take_every_line_out()
    {
        var h = NewHarness();
        var cancelled = NewOrder(h, 1m, Nov(2), Nov(3));
        var closed = NewOrder(h, 1m, Nov(2), Nov(3));
        h.Run(Release(closed, Nov(2)));

        h.Run(new CancelProductionOrder(Id(), cancelled));
        h.Run(CloseOrder(closed, Nov(3)));

        foreach (var item in new[] { B, Sw, R })
        {
            Assert.Empty(await ReadAsync(h.Kernel, Components, item));
        }

        Assert.Empty(await ReadAsync(h.Kernel, Outputs, T));
    }

    [Fact]
    public async Task A_component_line_moved_to_another_location_moves_partition()
    {
        var h = NewHarness();
        var mo = NewOrder(h, 1m, Nov(2), Nov(3));
        var order = Order(h.Kernel, mo)!;

        h.Run(new ChangeProductionOrder(Id(), mo, Nov(2), Components: [.. order.Components.Select(c => new ProductionComponentInput(c.LineNo, c.ItemNo, c.ExpectedQuantity, c.ItemNo == B ? Shop : null))]));

        Assert.Empty(await ReadAsync(h.Kernel, Components, B));
        Assert.Equal([mo], await ReadAsync(h.Kernel, Components, B, Shop));
        Assert.Equal([mo], await ReadAsync(h.Kernel, Components, Sw));
    }

    [Fact]
    public async Task Both_indexes_rebuild_on_replay()
    {
        var h = NewHarness();
        var a = NewOrder(h, 2m, Nov(4), Nov(8));
        var b = NewOrder(h, 1m, Nov(2), Nov(9));
        h.Run(Release(a, Nov(2)));
        h.Run(Consume(a, Nov(5), Comp(1, 2m)));

        var replayed = h.Kernel.Replay();

        foreach (var (suffix, item) in new[] { (Components, B), (Components, Sw), (Outputs, T) })
        {
            Assert.Equal(await ReadAsync(h.Kernel, suffix, item), await ReadAsync(replayed, suffix, item));
        }

        Assert.Equal([b, a], await ReadAsync(replayed, Components, B));
    }
}
