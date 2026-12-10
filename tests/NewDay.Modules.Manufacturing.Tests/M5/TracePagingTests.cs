using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.M5Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// "Paging is O(page)" (decision 33): the walk is depth first and the cursor holds the stack; a page of n rows reads at
/// most 4 × (n + 1) + 20 + 2 × maxDepth states, whatever the size of the history (MF155). Pages are stable and complete:
/// the pages of any size, put together, are the trace read in one page, with the same repeat and cycle marks.
/// </summary>
public sealed class TracePagingTests
{
    private const int Lots = 5_000;
    private const int LinesPerDocument = 500;

    private static string LotNo(int i) => "Q-" + i.ToString("0000", CultureInfo.InvariantCulture);

    /// <summary>
    /// MF155's history without the workers (they play no part in the trace): 5,000 lots of RESIN received on ten stock
    /// receipts, consumed by one TABLE order of 10,000 (RESIN expected 5,000) on ten postings, and output as lot P-1.
    /// </summary>
    private static (InMemoryKernel Kernel, string Order) FiveThousandLots()
    {
        var kernel = ClockedKernel([.. Givens(), .. GStockM2()]);
        for (var d = 0; d < Lots / LinesPerDocument; d++)
        {
            Run(kernel, StockIn(Nov(2), Plant, [.. Enumerable.Range((d * LinesPerDocument) + 1, LinesPerDocument).Select(i => new StockReceiptLine(R, 1m, 8.00m, Lot: LotNo(i)))]));
        }

        var order = OrderNo(Run(kernel, CreateOrder(T, 10_000m, Nov(2))));
        Run(kernel, Release(order, Nov(2)));
        for (var d = 0; d < Lots / LinesPerDocument; d++)
        {
            Run(kernel, Consume(order, Nov(3), [.. Enumerable.Range((d * LinesPerDocument) + 1, LinesPerDocument).Select(i => Comp(3, 1m, lot: LotNo(i)))]));
        }

        Run(kernel, Output(order, Nov(4), 1m, lot: "P-1"));
        return (kernel, order);
    }

    [Fact]
    public async Task MF155_pages_of_50_through_an_order_that_consumed_5000_lots_read_O_page_states_without_repeats_or_gaps()
    {
        // [SCENARIO] MF155 (read backward from the output lot, erratum E66: forward from the output lot does not reach the
        // order's 5,000 inputs)
        var (kernel, order) = FiveThousandLots();
        var definition = TraceQuery(kernel);
        var filters = TraceFilters(T, "P-1", null, Backward, null, false);

        // One page, then the next by its cursor: each within 4 × 51 + 20 + 2 × 10 = 244 states.
        var store = new CountingStateStore(kernel);
        var first = await definition.Read(PagedReadProbe.Scope(kernel, store), new QueryRequest(filters, null, 50), Ct);
        Assert.True(store.StatesRead <= TraceBound(50, DefaultMaxDepth), $"The first page read {store.StatesRead} states; at most {TraceBound(50, DefaultMaxDepth)}.");
        Assert.Equal(50, first.Rows.Count);
        Assert.NotNull(first.Next);
        store.Reset();
        var second = await definition.Read(PagedReadProbe.Scope(kernel, store), new QueryRequest(filters, first.Next, 50), Ct);
        Assert.True(store.StatesRead <= TraceBound(50, DefaultMaxDepth), $"The second page read {store.StatesRead} states; at most {TraceBound(50, DefaultMaxDepth)}.");
        Assert.Equal(50, second.Rows.Count);

        // Every page (TraceAsync holds each to the bound), then all of it: 1 output, 5,000 consumptions, 5,000 receipts.
        var paged = await TraceAsync(kernel, T, lot: "P-1", direction: Backward, limit: 50);
        AssertWalk(paged, Backward);
        Assert.Equal(1 + Lots + Lots, paged.Count);
        Assert.Equal(first.Rows.Cast<LotTraceRow>().Concat(second.Rows.Cast<LotTraceRow>()).Select(r => r.Id), paged.Take(100).Select(r => r.Id));
        var output = Assert.Single(paged, r => r.Depth == 1);
        Assert.Equal($"1 Output TABLE P-1 1 order {order}", Describe(output));
        var consumed = paged.Where(r => r.Depth == 2).ToArray();
        Assert.Equal(Enumerable.Range(1, Lots).Select(LotNo), consumed.Select(r => r.Lot!).Order(StringComparer.Ordinal));
        Assert.All(consumed, r => Assert.Equal((TraceEdgeKind.Consumption, 1m, order), (r.Kind, r.Quantity, r.ProductionOrderNo)));
        Assert.All(paged.Where(r => r.Depth == 3), r => Assert.Equal((TraceEdgeKind.StockReceipt, 1m), (r.Kind, r.Quantity)));
        Assert.All(consumed, c => Assert.Single(Children(paged, c)));
        Assert.DoesNotContain(paged, r => r.Repeat || r.Cycle);

        // The same rows as pages of 500.
        Assert.Equal(Outline(paged), Outline(await TraceAsync(kernel, T, lot: "P-1", direction: Backward, limit: 500)));
    }

    [Fact]
    public async Task Pages_of_any_size_put_together_are_the_whole_trace_with_the_same_repeat_marks()
    {
        // MF156's diamond: a repeat mark depends on what earlier pages expanded, so the cursor must carry it.
        var h = NewHarness();
        GMo1(h);
        var mo4 = OrderNo(h.Run(CreateOrder(T, 10m, Nov(6))));
        h.Run(Release(mo4, Nov(6)));
        h.Run(Consume(mo4, Nov(6), Comp(3, 5m, lot: "L-R1")));
        h.Run(Output(mo4, Nov(7), 10m, lot: "T-2"));
        var mo6 = OrderNo(h.Run(CreateOrder(Tp, 5m, Nov(7))));
        h.Run(Release(mo6, Nov(7)));
        h.Run(Consume(mo6, Nov(8), Comp(1, 3m, lot: "T-1"), Comp(1, 2m, lot: "T-2")));
        h.Run(Output(mo6, Nov(9), 5m, lot: "TP-1"));
        ShipLot(h, C1, Tp, 2m, "TP-1", Nov(10));
        ShipLot(h, C1, T, 1m, "T-1", Nov(10));
        ShipLot(h, C1, T, 1m, "T-2", Nov(10));

        foreach (var (item, lot, direction) in new[] { (R, "L-R1", Forward), (Tp, "TP-1", Backward), (T, "T-1", Forward) })
        {
            var whole = await TraceAsync(h.Kernel, item, lot: lot, direction: direction);
            AssertWalk(whole, direction);
            Assert.True(whole.Count > 3, $"{item} {lot} {direction} needs a trace longer than a page: {whole.Count} rows.");
            for (var limit = 1; limit <= 7; limit++)
            {
                var paged = await TraceAsync(h.Kernel, item, lot: lot, direction: direction, limit: limit);
                Assert.Equal(Outline(whole), Outline(paged));
                Assert.Equal(whole.Select(r => (r.Id, r.ParentId)), paged.Select(r => (r.Id, r.ParentId)));
            }
        }

        Assert.Single(await TraceAsync(h.Kernel, R, lot: "L-R1", limit: 1), r => r.Repeat);
    }

    [Fact]
    public async Task A_cursor_read_again_gives_the_same_page()
    {
        var (h, _) = GTraceHarness();
        var definition = TraceQuery(h.Kernel);
        var filters = TraceFilters(R, "L-R1", null, Forward, null, false);
        var first = await definition.Read(PagedReadProbe.Scope(h.Kernel, h.Kernel), new QueryRequest(filters, null, 2), Ct);

        var again = await definition.Read(PagedReadProbe.Scope(h.Kernel, h.Kernel), new QueryRequest(filters, first.Next, 2), Ct);
        var once = await definition.Read(PagedReadProbe.Scope(h.Kernel, h.Kernel), new QueryRequest(filters, first.Next, 2), Ct);

        Assert.NotNull(first.Next);
        Assert.Equal(Outline(again.Rows.Cast<LotTraceRow>().ToArray()), Outline(once.Rows.Cast<LotTraceRow>().ToArray()));
        Assert.Equal(again.Next, once.Next);
    }
}
