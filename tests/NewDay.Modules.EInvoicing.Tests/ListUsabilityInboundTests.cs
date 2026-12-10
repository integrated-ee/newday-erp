using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>Reads of <c>e-invoice.inbound-list</c> (docs/specs/list-usability-2.md LV41-LV43).</summary>
internal static class InboundListReads
{
    public static QueryRequest Request(int limit, string? q = null, string? sort = null, string? status = null, bool person = true) =>
        new(status is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["status"] = status }, null, limit)
        {
            // A person reads (docs/specs/agent-redaction.md decision 13).
            SeesUntrustedText = person,
            Search = q,
            Sort = sort is null ? null : new QuerySort(sort.TrimStart('-'), sort.StartsWith('-')),
        };

    private static QueryDefinition Query(InMemoryKernel kernel) => Assert.Single(kernel.Catalog.Queries, q => q.Name == EInvoicingReadNames.InboundList);

    public static ReadScope Scope(InMemoryKernel kernel, IStateStore store) => new(Tenant, Company, store, kernel, kernel.Explainer());

    /// <summary>Every row's id through the cursors; a filtering scan may end a page early with a cursor (LU14).</summary>
    public static Guid[] All(InMemoryKernel kernel, QueryRequest request)
    {
        var ids = new List<Guid>();
        for (var guard = 0; guard < 10_000; guard++)
        {
            var page = Query(kernel).Read(Scope(kernel, kernel), request, Ct).GetAwaiter().GetResult();
            Assert.True(page.Rows.Count <= request.Limit);
            ids.AddRange(page.Rows.Cast<InboundEInvoiceListRow>().Select(r => Guid.Parse(r.Id)));
            if (page.Next is null)
            {
                return [.. ids];
            }

            request = request with { After = page.Next };
        }

        throw new InvalidOperationException("e-invoice.inbound-list did not end.");
    }

    public static async Task<(InboundEInvoiceListRow[] Rows, string? Next, int StatesRead)> FirstPageAsync(InMemoryKernel kernel, QueryRequest request)
    {
        var store = new CountingStateStore(kernel);
        var page = await Query(kernel).Read(Scope(kernel, store), request, Ct);
        return ([.. page.Rows.Cast<InboundEInvoiceListRow>()], page.Next, store.StatesRead);
    }
}

/// <summary>
/// docs/specs/list-usability-2.md LV41-LV42 (#364; orchestrator decision on review M1): inbound e-invoices are a list index
/// like the inbox: newest received first, a status partition, search as a filtering scan, ties by arrival in the sort's
/// direction (so <c>-receivedAt</c> is the exact reverse of <c>receivedAt</c>).
/// </summary>
public sealed class ListUsabilityInboundTests
{
    private static readonly Guid A1001 = new("00000000-0000-4000-8000-000000364e01");
    private static readonly Guid A1002 = new("00000000-0000-4000-8000-000000364e02");
    private static readonly Guid Garbage = new("00000000-0000-4000-8000-000000364e03");
    private static readonly Guid B7 = new("00000000-0000-4000-8000-000000364e04");

    /// <summary>
    /// A-1001 at 10:00, A-1002 at 11:00 (both from Kontoritarbed OÜ, received), an unreadable file at 12:00 and B-7 at
    /// 12:00 after it (same moment, later arrival).
    /// </summary>
    private static InMemoryKernel Examples()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 11, 5, 10, 0, 0, TimeSpan.Zero));
        var kernel = NewKernel(clock, SetUp());
        Given(kernel, Person, Receive(D1("A-1001"), A1001, VendorV, messageId: "m-1"));
        clock.Advance(TimeSpan.FromHours(1));
        Given(kernel, Person, Receive(D1("A-1002"), A1002, VendorV, messageId: "m-2"));
        clock.Advance(TimeSpan.FromHours(1));
        Given(kernel, Person, Receive(null, Garbage, messageId: "m-3"));
        Given(kernel, Person, Receive(D1("B-7"), B7, VendorV, messageId: "m-4"));
        return kernel;
    }

    [Fact]
    public void LV41_newest_received_first_ties_by_arrival_and_the_ascending_sort_is_the_exact_reverse()
    {
        // [SCENARIO] LV41: the default and sort=-receivedAt agree; sort=receivedAt is their exact reverse, at any limit.
        var kernel = Examples();
        Guid[] newestFirst = [B7, Garbage, A1002, A1001];

        Assert.Equal(newestFirst, InboundListReads.All(kernel, InboundListReads.Request(100)));
        Assert.Equal(newestFirst, InboundListReads.All(kernel, InboundListReads.Request(1)));
        Assert.Equal(newestFirst, InboundListReads.All(kernel, InboundListReads.Request(1, sort: "-receivedAt")));
        Assert.Equal(newestFirst.Reverse(), InboundListReads.All(kernel, InboundListReads.Request(1, sort: "receivedAt")));
        Assert.Equal(newestFirst.Reverse(), InboundListReads.All(kernel, InboundListReads.Request(3, sort: "receivedAt")));
    }

    [Fact]
    public void LV41_status_and_search()
    {
        // [SCENARIO] LV41: status is one of the options; search reads the seller, number and purchase invoice number.
        var kernel = Examples();

        Assert.Equal([Garbage], InboundListReads.All(kernel, InboundListReads.Request(1, status: "unreadable")));
        Assert.Equal([B7, A1002, A1001], InboundListReads.All(kernel, InboundListReads.Request(1, status: "received")));
        Assert.Equal([A1002, A1001], InboundListReads.All(kernel, InboundListReads.Request(1, q: "a-100")));
        Assert.Equal([B7, A1002, A1001], InboundListReads.All(kernel, InboundListReads.Request(1, q: "kontori")));
        Assert.Equal([A1001], InboundListReads.All(kernel, InboundListReads.Request(1, q: "a-1001", sort: "receivedAt")));
        Assert.Empty(InboundListReads.All(kernel, InboundListReads.Request(1, q: "zz")));
        Assert.Empty(InboundListReads.All(kernel, InboundListReads.Request(1, q: "toritarbed")));
    }

    [Fact]
    public async Task LV41_a_cursor_continues_only_its_own_query()
    {
        var kernel = Examples();
        var first = InboundListReads.Request(1);
        var page = await InboundListReads.FirstPageAsync(kernel, first);
        Assert.NotNull(page.Next);

        var second = await InboundListReads.FirstPageAsync(kernel, first with { After = page.Next });
        Assert.Equal(Garbage.ToString("D"), Assert.Single(second.Rows).Id);
        await Assert.ThrowsAsync<FormatException>(() => InboundListReads.FirstPageAsync(kernel, InboundListReads.Request(1, sort: "receivedAt") with { After = page.Next }));
        await Assert.ThrowsAsync<FormatException>(() => InboundListReads.FirstPageAsync(kernel, InboundListReads.Request(1, status: "received") with { After = page.Next }));
    }
}

/// <summary>300 readable inbound e-invoices a minute apart and 2 unreadable files among them; seeded once.</summary>
public sealed class ThreeHundredInbound
{
    public ThreeHundredInbound()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 11, 5, 8, 0, 0, TimeSpan.Zero));
        Kernel = NewKernel(clock, SetUp());
        for (var i = 1; i <= 302; i++)
        {
            var id = Guid.NewGuid();
            Ids.Add(id);
            var unreadable = i is 7 or 150;
            Given(Kernel, Person, Receive(unreadable ? null : D1("A-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)), id, unreadable ? null : VendorV, messageId: "m-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            if (unreadable)
            {
                Unreadable.Add(id);
            }

            clock.Advance(TimeSpan.FromMinutes(1));
        }
    }

    public InMemoryKernel Kernel { get; }

    /// <summary>In arrival order.</summary>
    public List<Guid> Ids { get; } = [];

    /// <summary>In arrival order.</summary>
    public List<Guid> Unreadable { get; } = [];
}

/// <summary>
/// docs/specs/list-usability-2.md LV42 (#364): the inbound list is a list index, so the unfiltered first page, the
/// ascending order's first page and a status alone read O(page), not the company's 302 inbound e-invoices.
/// </summary>
public sealed class ListUsabilityInboundScaleTests(ThreeHundredInbound data) : IClassFixture<ThreeHundredInbound>
{
    private const int Limit = 20;

    [Fact]
    public async Task LV42_the_first_page_newest_first_reads_only_the_page()
    {
        var (rows, next, read) = await InboundListReads.FirstPageAsync(data.Kernel, InboundListReads.Request(Limit));

        Assert.Equal(Enumerable.Reverse(data.Ids).Take(Limit), rows.Select(r => Guid.Parse(r.Id)));
        Assert.NotNull(next);
        Assert.True(read <= PagedReadProbe.Bound(Limit), $"the first page read {read} states");
    }

    [Fact]
    public async Task LV42_the_first_page_oldest_first_reads_only_the_page()
    {
        var (rows, next, read) = await InboundListReads.FirstPageAsync(data.Kernel, InboundListReads.Request(Limit, sort: "receivedAt"));

        Assert.Equal(data.Ids.Take(Limit), rows.Select(r => Guid.Parse(r.Id)));
        Assert.NotNull(next);
        Assert.True(read <= PagedReadProbe.Bound(Limit), $"sort=receivedAt read {read} states");
    }

    [Fact]
    public async Task LV42_the_unreadable_files_among_300_are_read_from_their_own_partition()
    {
        var (rows, next, read) = await InboundListReads.FirstPageAsync(data.Kernel, InboundListReads.Request(Limit, status: "unreadable"));

        Assert.Equal(Enumerable.Reverse(data.Unreadable), rows.Select(r => Guid.Parse(r.Id)));
        Assert.Null(next);
        Assert.True(read <= PagedReadProbe.Bound(Limit), $"status=unreadable read {read} states");
    }

    [Fact]
    public void LV42_every_row_once_through_the_cursors_in_both_directions()
    {
        Assert.Equal(Enumerable.Reverse(data.Ids), InboundListReads.All(data.Kernel, InboundListReads.Request(7)));
        Assert.Equal(data.Ids, InboundListReads.All(data.Kernel, InboundListReads.Request(13, sort: "receivedAt")));
    }
}
