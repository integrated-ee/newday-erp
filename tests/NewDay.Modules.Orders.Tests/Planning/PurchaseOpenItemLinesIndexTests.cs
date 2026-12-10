using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Orders.Tests.OrdersTestData;

namespace NewDay.Modules.Orders.Tests.Planning;

/// <summary>
/// docs/specs/planning.md "Changes to other specs", orders.md (P1): the list index <c>purchase-open-item-lines</c>
/// over <c>purchase-order</c>, partition <c>{company}|{item}|{location}</c>: one entry per line of kind <c>item</c> of a
/// <c>draft</c> or <c>issued</c> order with quantity − received &gt; 0, by expected date (the line's, else the order's,
/// else its order date), order no., line. The existing availability index is unchanged. Tests first (#492): the index is
/// found by its name's suffix, whatever module prefix the implementation gives it.
/// </summary>
public sealed class PurchaseOpenItemLinesIndexTests
{
    private const string Suffix = "purchase-open-item-lines";

    private static string IndexName(InMemoryKernel k)
    {
        var name = k.Catalog.ListIndexes.Keys.SingleOrDefault(n => n == Suffix || n.EndsWith("." + Suffix, StringComparison.Ordinal))
            ?? throw new Xunit.Sdk.XunitException($"Orders must register the list index '{Suffix}' (planning.md, Changes to other specs).");
        Assert.Equal(OrderStreams.PurchaseOrderCategory, k.Catalog.ListIndexes[name]);
        return name;
    }

    private static string Partition(string item, string location) => $"{Company.Value:D}|{item}|{location}";

    /// <summary>The partition's rows in index order, as order numbers (one per line entry).</summary>
    private static async Task<string[]> ReadAsync(InMemoryKernel k, string item, string location)
    {
        var rows = await k.ListIndexAsync(TestContexts.Default.Tenant, new ListIndexRead(IndexName(k), Partition(item, location), 500), Ct);
        return [.. rows.Select(r => ((PurchaseOrderState)r.Row.State!).No)];
    }

    /// <summary>The index entries one order's state places, as "partition sortKey".</summary>
    private static string[] Placements(InMemoryKernel k, string orderNo)
    {
        var stream = OrderStreams.PurchaseOrder(Company, orderNo);
        var state = k.State<PurchaseOrderState>(stream);
        return [.. k.Catalog.ListIndexEntries(stream, state).Where(p => p.Index == IndexName(k)).Select(p => $"{p.Partition} {p.SortKey}")];
    }

    [Fact]
    public async Task Draft_and_issued_lines_are_listed_by_expected_date_then_order_then_line()
    {
        var k = NewKernel();
        // PO-1: order date 1 Nov, line expected 20 Nov. PO-2: 2 Nov, header expected 10 Nov. PO-3: 5 Nov, no expected
        // date (its order date). PO-4: 5 Nov too, issued. PO-5: two lines, expected 12 and 8 Nov.
        var po1 = No(Run(k, CreatePo(V1, Nov(1), Shop, PoLine(W, 5m, 10m, expectedDate: Nov(20)))));
        var po2 = No(Run(k, CreatePo(V1, Nov(2), Shop, PoLine(W, 5m, 10m)) with { ExpectedDate = Nov(10) }));
        var po3 = No(Run(k, CreatePo(V1, Nov(5), Shop, PoLine(W, 5m, 10m))));
        var po4 = No(Run(k, CreatePo(V1, Nov(5), Shop, PoLine(W, 5m, 10m))));
        Run(k, Issue(po4));
        var po5 = No(Run(k, CreatePo(V1, Nov(3), Shop, PoLine(W, 1m, 10m, expectedDate: Nov(12)), PoLine(W, 1m, 10m, expectedDate: Nov(8)))));

        Assert.Equal([po3, po4, po5, po2, po5, po1], await ReadAsync(k, W, Shop));
        Assert.All(Placements(k, po5), p => Assert.StartsWith(Partition(W, Shop) + " ", p, StringComparison.Ordinal));
        Assert.Equal(2, Placements(k, po5).Length);
    }

    [Fact]
    public async Task The_partition_is_the_lines_item_and_location()
    {
        var k = NewKernel();
        var po = No(Run(k, CreatePo(V1, Nov(1), Shop, PoLine(W, 5m, 10m), PoLine(P, 2m, 10m), PoLine(W, 3m, 10m, location: Main))));

        Assert.Equal([po], await ReadAsync(k, W, Shop));
        Assert.Equal([po], await ReadAsync(k, P, Shop));
        Assert.Equal([po], await ReadAsync(k, W, Main));
        Assert.Empty(await ReadAsync(k, P, Main));
        Assert.Equal(3, Placements(k, po).Length);
    }

    [Fact]
    public async Task A_fully_received_line_leaves_and_a_partly_received_line_stays()
    {
        var k = NewKernel();
        var po = No(Run(k, CreatePo(V1, Nov(1), Shop, PoLine(W, 5m, 10m), PoLine(W, 4m, 10m))));
        Run(k, Issue(po));

        Run(k, Receive(po, Nov(3), RcLine(1, 5m), RcLine(2, 1m)));

        Assert.Equal([po], await ReadAsync(k, W, Shop));
        Assert.Single(Placements(k, po));
    }

    [Fact]
    public async Task Closed_and_cancelled_orders_leave_and_a_reopened_order_comes_back()
    {
        var k = NewKernel();
        var closed = No(Run(k, CreatePo(V1, Nov(1), Shop, PoLine(W, 5m, 10m))));
        Run(k, Issue(closed));
        Run(k, Receive(closed, Nov(3), RcLine(1, 2m)));
        var cancelled = No(Run(k, CreatePo(V1, Nov(1), Shop, PoLine(W, 5m, 10m))));
        Assert.Equal([closed, cancelled], await ReadAsync(k, W, Shop));

        Run(k, new ClosePurchaseOrder(Id(), closed));
        Run(k, new CancelPurchaseOrder(Id(), cancelled));
        Assert.Empty(await ReadAsync(k, W, Shop));
        Assert.Empty(Placements(k, closed));

        Run(k, new ReopenPurchaseOrder(Id(), closed));
        Assert.Equal([closed], await ReadAsync(k, W, Shop));
    }

    [Fact]
    public async Task A_change_moves_the_entry()
    {
        var k = NewKernel();
        var po = No(Run(k, CreatePo(V1, Nov(1), Shop, PoLine(W, 5m, 10m))));

        Run(k, Change(po, PoLine(P, 5m, 10m, lineNo: 1)));

        Assert.Empty(await ReadAsync(k, W, Shop));
        Assert.Equal([po], await ReadAsync(k, P, Shop));
    }

    [Fact]
    public async Task The_existing_availability_index_is_unchanged_and_both_rebuild_on_replay()
    {
        var k = NewKernel();
        var po = No(Run(k, CreatePo(V1, Nov(1), Shop, PoLine(W, 5m, 10m, expectedDate: Nov(9)), PoLine(P, 2m, 10m))));
        Run(k, Issue(po));
        Run(k, Receive(po, Nov(3), RcLine(1, 1m)));
        Assert.Contains("orders.availability-purchase", k.Catalog.ListIndexes.Keys);

        var replayed = k.Replay();

        Assert.Equal(await ReadAsync(k, W, Shop), await ReadAsync(replayed, W, Shop));
        Assert.Equal(await ReadAsync(k, P, Shop), await ReadAsync(replayed, P, Shop));
        Assert.Equal(Placements(k, po), Placements(replayed, po));
    }
}
