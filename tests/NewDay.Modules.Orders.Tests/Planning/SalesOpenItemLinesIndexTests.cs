using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.SalesOrdersTestData;

namespace NewDay.Modules.Orders.Tests.Planning;

/// <summary>
/// docs/specs/planning.md erratum PE18 (the review of #492): planning reads sales demand per item and location, so Orders
/// adds the list index <c>sales-open-item-lines</c> over <c>sales-order</c>, partition <c>{company}|{item}|{location}</c>
/// (the line's location, else the order's): one entry per line of a <c>released</c> order with quantity − shipped &gt; 0,
/// by requested date (else the order date), order no., line. Draft, closed and cancelled orders have none. The existing
/// <c>orders.sales-open-order-lines</c> (by item) is unchanged. Found by its name's suffix, as
/// <see cref="PurchaseOpenItemLinesIndexTests"/>.
/// </summary>
public sealed class SalesOpenItemLinesIndexTests
{
    private const string Suffix = "sales-open-item-lines";

    private static string IndexName(InMemoryKernel k)
    {
        var name = k.Catalog.ListIndexes.Keys.SingleOrDefault(n => n == Suffix || n.EndsWith("." + Suffix, StringComparison.Ordinal))
            ?? throw new Xunit.Sdk.XunitException($"Orders must register the list index '{Suffix}' (planning.md PE18).");
        Assert.Equal(OrderStreams.SalesOrderCategory, k.Catalog.ListIndexes[name]);
        return name;
    }

    private static string Partition(string item, string location) => $"{Company.Value:D}|{item}|{location}";

    private static async Task<string[]> ReadAsync(InMemoryKernel k, string item, string location)
    {
        var rows = await k.ListIndexAsync(TestContexts.Default.Tenant, new ListIndexRead(IndexName(k), Partition(item, location), 500), Ct);
        return [.. rows.Select(r => ((SalesOrderState)r.Row.State!).No)];
    }

    private static string[] Placements(InMemoryKernel k, string orderNo)
    {
        var stream = OrderStreams.SalesOrder(Company, orderNo);
        var state = k.State<SalesOrderState>(stream);
        return [.. k.Catalog.ListIndexEntries(stream, state).Where(p => p.Index == IndexName(k)).Select(p => $"{p.Partition} {p.SortKey}")];
    }

    private static string Released(InMemoryKernel k, CreateSalesOrder order)
    {
        var no = No(Run(k, order));
        Run(k, Release(no));
        return no;
    }

    [Fact]
    public async Task Released_lines_are_listed_by_requested_date_then_order_then_line_and_drafts_are_not()
    {
        var k = NewSalesKernel();
        // SO-1: order 1 Nov, requested 20 Nov. SO-2: 2 Nov, requested 10 Nov. SO-3: 5 Nov, no requested date (its order
        // date). SO-4: 5 Nov too. SO-5: two lines, requested 8 Nov. SO-6: a draft.
        var so1 = Released(k, CreateSo(C1, Nov(1), Shop, SoLine(W, 5m, 10m)) with { RequestedDate = Nov(20) });
        var so2 = Released(k, CreateSo(C1, Nov(2), Shop, SoLine(W, 5m, 10m)) with { RequestedDate = Nov(10) });
        var so3 = Released(k, CreateSo(C1, Nov(5), Shop, SoLine(W, 5m, 10m)));
        var so4 = Released(k, CreateSo(C1, Nov(5), Shop, SoLine(W, 5m, 10m)));
        var so5 = Released(k, CreateSo(C1, Nov(3), Shop, SoLine(W, 1m, 10m), SoLine(W, 1m, 10m)) with { RequestedDate = Nov(8) });
        var draft = No(Run(k, CreateSo(C1, Nov(1), Shop, SoLine(W, 1m, 10m))));

        Assert.Equal([so3, so4, so5, so5, so2, so1], await ReadAsync(k, W, Shop));
        Assert.Equal(2, Placements(k, so5).Length);
        Assert.Empty(Placements(k, draft));
    }

    [Fact]
    public async Task The_partition_is_the_lines_item_and_location()
    {
        var k = NewSalesKernel();
        var so = Released(k, CreateSo(C1, Nov(1), Shop, SoLine(W, 5m, 10m), SoLine(P, 2m, 10m), SoLine(W, 3m, 10m, location: Main)));

        Assert.Equal([so], await ReadAsync(k, W, Shop));
        Assert.Equal([so], await ReadAsync(k, P, Shop));
        Assert.Equal([so], await ReadAsync(k, W, Main));
        Assert.Empty(await ReadAsync(k, P, Main));
        Assert.Equal(3, Placements(k, so).Length);
        Assert.All(Placements(k, so), p => Assert.Contains(p.Split(' ')[0], new[] { Partition(W, Shop), Partition(P, Shop), Partition(W, Main) }));
    }

    [Fact]
    public async Task A_fully_shipped_line_leaves_and_a_partly_shipped_line_stays()
    {
        var k = NewSalesKernel(St1());
        var so = Released(k, CreateSo(C1, Nov(3), Main, SoLine(W, 4m, 20m), SoLine(W, 5m, 20m)));

        Run(k, Ship(so, Nov(5), ShLine(1, 4m, A01), ShLine(2, 2m, A01)));

        Assert.Equal([so], await ReadAsync(k, W, Main));
        Assert.Single(Placements(k, so));
    }

    [Fact]
    public async Task Closed_and_cancelled_orders_leave_and_a_reopened_order_comes_back()
    {
        var k = NewSalesKernel(St1());
        var closed = Released(k, CreateSo(C1, Nov(3), Main, SoLine(W, 5m, 20m)));
        Run(k, Ship(closed, Nov(5), ShLine(1, 2m, A01)));
        var cancelled = Released(k, CreateSo(C1, Nov(3), Main, SoLine(W, 5m, 20m)));
        Assert.Equal([closed, cancelled], await ReadAsync(k, W, Main));

        Run(k, CloseSo(closed));
        Run(k, CancelSo(cancelled));
        Assert.Empty(await ReadAsync(k, W, Main));
        Assert.Empty(Placements(k, closed));

        Run(k, ReopenSo(closed));
        Assert.Equal([closed], await ReadAsync(k, W, Main));
    }

    [Fact]
    public async Task A_change_moves_the_entry()
    {
        var k = NewSalesKernel();
        var so = Released(k, CreateSo(C1, Nov(1), Shop, SoLine(W, 5m, 10m)));

        Run(k, ChangeSo(so, SoLine(P, 5m, 10m, lineNo: 1)));
        if (k.State<SalesOrderState>(OrderStreams.SalesOrder(Company, so))?.Status != SalesOrderStatus.Released)
        {
            Run(k, Release(so));
        }

        Assert.Empty(await ReadAsync(k, W, Shop));
        Assert.Equal([so], await ReadAsync(k, P, Shop));
    }

    [Fact]
    public async Task The_existing_open_order_lines_index_is_unchanged_and_both_rebuild_on_replay()
    {
        var k = NewSalesKernel(St1());
        var so = Released(k, CreateSo(C1, Nov(3), Main, SoLine(W, 5m, 20m), SoLine(P, 2m, 20m, location: Shop)) with { RequestedDate = Nov(9) });
        Run(k, Ship(so, Nov(5), ShLine(1, 1m, A01)));
        Assert.Contains("orders.sales-open-order-lines", k.Catalog.ListIndexes.Keys);

        var replayed = k.Replay();

        Assert.Equal([so], await ReadAsync(replayed, W, Main));
        Assert.Equal(await ReadAsync(k, W, Main), await ReadAsync(replayed, W, Main));
        Assert.Equal(await ReadAsync(k, P, Shop), await ReadAsync(replayed, P, Shop));
        Assert.Equal(Placements(k, so), Placements(replayed, so));
    }
}
