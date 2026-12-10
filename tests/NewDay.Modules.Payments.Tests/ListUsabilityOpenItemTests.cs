using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>Reads of <c>open-item.list</c> with search, sort, filters and ranges (docs/specs/list-usability-2.md).</summary>
internal static class OpenItemListReads
{
    public static QueryRequest Request(
        int limit,
        string? q = null,
        string? sort = null,
        IReadOnlyDictionary<string, string>? filters = null,
        (DateOnly? From, DateOnly? To)? postingDate = null,
        (DateOnly? From, DateOnly? To)? dueDate = null)
    {
        var ranges = new Dictionary<string, QueryRange>(StringComparer.Ordinal);
        if (postingDate is { } p)
        {
            ranges["postingDate"] = new QueryRange(p.From, p.To);
        }

        if (dueDate is { } d)
        {
            ranges["dueDate"] = new QueryRange(d.From, d.To);
        }

        return new QueryRequest(filters ?? new Dictionary<string, string>(), null, limit)
        {
            Search = q,
            Sort = sort is null ? null : new QuerySort(sort.TrimStart('-'), sort.StartsWith('-')),
            Ranges = ranges,
        };
    }

    public static Dictionary<string, string> Filters(params (string Name, string? Value)[] filters) =>
        filters.Where(f => f.Value is not null).ToDictionary(f => f.Name, f => f.Value!, StringComparer.Ordinal);

    private static QueryDefinition Query(InMemoryKernel kernel) => Assert.Single(kernel.Catalog.Queries, q => q.Name == PaymentReadNames.OpenItemList);

    /// <summary>One page and the states it read.</summary>
    public static async Task<(OpenItemListRow[] Rows, string? Next, int StatesRead)> PageAsync(InMemoryKernel kernel, QueryRequest request)
    {
        var store = new CountingStateStore(kernel);
        var page = await Query(kernel).Read(OpenItemReads.Scope(kernel, store), request, Ct);
        return ([.. page.Rows.Cast<OpenItemListRow>()], page.Next, store.StatesRead);
    }

    /// <summary>Every page through the cursors; a filtering scan may end a page early with a cursor (LU14).</summary>
    public static List<OpenItemListRow> All(InMemoryKernel kernel, QueryRequest request)
    {
        var rows = new List<OpenItemListRow>();
        for (var guard = 0; guard < 10_000; guard++)
        {
            var page = Query(kernel).Read(OpenItemReads.Scope(kernel, kernel), request, Ct).GetAwaiter().GetResult();
            Assert.True(page.Rows.Count <= request.Limit);
            rows.AddRange(page.Rows.Cast<OpenItemListRow>());
            if (page.Next is null)
            {
                return rows;
            }

            request = request with { After = page.Next };
        }

        throw new InvalidOperationException("open-item.list did not end.");
    }

    public static string[] Numbers(IEnumerable<OpenItemListRow> rows) => [.. rows.Select(r => r.Number)];

    /// <summary>The spec's search (LU10): a word start of number, party name or payment reference starts with q.</summary>
    public static bool Matches(string? q, OpenItemListRow row) =>
        q is null || ListKeys.SearchText(q).Length == 0
        || new[] { row.Number, row.PartyName, row.PaymentReference }.Any(f => f is not null && ListKeys.Matches(new LookupOption(f, f), q));

    /// <summary>
    /// A party's name in a sort key (personal-data decision 3, ADR 0026 item 5): its first three characters, upper-cased
    /// invariant, compared ordinal; open items by party sort by this prefix, then by number.
    /// </summary>
    public static string NamePrefix(string name) => (name.Length <= 3 ? name : name[..3]).ToUpperInvariant();

    /// <summary>Section 1 "Orders": by the column, then the number in number order; descending is the exact reverse.</summary>
    public static string[] Sorted(IEnumerable<OpenItemListRow> rows, string sort)
    {
        Comparison<OpenItemListRow> byColumn = sort.TrimStart('-') switch
        {
            "number" => (_, _) => 0,
            "partyName" => (a, b) => string.CompareOrdinal(NamePrefix(a.PartyName), NamePrefix(b.PartyName)),
            "postingDate" => (a, b) => a.PostingDate.CompareTo(b.PostingDate),
            "dueDate" => (a, b) => a.DueDate.CompareTo(b.DueDate),
            _ => throw new ArgumentOutOfRangeException(nameof(sort), sort, "not a sortable column of open-item.list"),
        };
        var list = rows.ToList();
        list.Sort((a, b) => byColumn(a, b) is var c && c != 0 ? c : OpenItemReads.NumberOrder.Compare(a.Number, b.Number));
        if (sort.StartsWith('-'))
        {
            list.Reverse();
        }

        return Numbers(list);
    }
}

/// <summary>
/// docs/specs/list-usability-2.md section 2.1 (#364): open items by kind, status, party and currency, by due date and
/// posting date ranges, searched by number, party and payment reference, and sorted by number, party, posting or due date.
/// The examples: SI-1 (Acme OÜ, 1 Nov, due 15 Nov), SI-2 (Acme AS, 3 Nov, due 17 Nov), PI-1 (Tarnija AS, 4 Nov, due
/// 18 Nov), SI-3 (Acme OÜ, USD, 10 Nov, due 24 Nov), PR-1 (Acme AS, 12 Nov, unapplied), SI-4 and PR-2 (Acme AS, closed).
/// Acme OÜ and Acme AS share the name prefix ACM, so by party they sort together by number.
/// </summary>
public sealed class ListUsabilityOpenItemTests
{
    private static readonly DateOnly Nov4 = new(2026, 11, 4);
    private static readonly DateOnly Nov15 = new(2026, 11, 15);
    private static readonly DateOnly Nov17 = new(2026, 11, 17);
    private static readonly DateOnly Nov18 = new(2026, 11, 18);
    private static readonly DateOnly Nov24 = new(2026, 11, 24);
    private static readonly DateOnly Nov25 = new(2026, 11, 25);

    private static InMemoryKernel Examples() => NewKernel(
        NewCustomer(),
        NewCustomer(CustomerD, "Acme AS"),
        NewVendor(),
        CreateUsd(),
        UsdRate(Nov1, 0.92m),
        Invoice124(CustomerC, postingDate: Nov1),
        new PostSalesInvoice(Id(), CustomerD, Nov3, [Line(3m, 100.00m), Line(1m, 50.00m)]),
        PurchaseInvoice("PI-1", 62.00m, postingDate: Nov4),
        Invoice124(CustomerC, Usd, Nov10),
        Receive(50.00m, postingDate: Nov12, customerId: CustomerD),
        new PostSalesInvoice(Id(), CustomerD, Nov20, [Line(1m, 100.00m)]),
        Receive(124.00m, postingDate: Nov25, customerId: CustomerD, applications: [Apply("SI-4")]));

    private static string[] Read(InMemoryKernel kernel, QueryRequest request) => OpenItemListReads.Numbers(OpenItemListReads.All(kernel, request));

    private static QueryRequest R(
        string? q = null,
        string? sort = null,
        (string, string?)[]? filters = null,
        (DateOnly?, DateOnly?)? postingDate = null,
        (DateOnly?, DateOnly?)? dueDate = null,
        int limit = 2) =>
        OpenItemListReads.Request(limit, q, sort, OpenItemListReads.Filters(filters ?? []), postingDate, dueDate);

    [Fact]
    public void LV10_the_examples_list_open_items_by_due_date_then_number()
    {
        // [SCENARIO] LV10: the order of L31 is unchanged and is the default order (defaultSort "dueDate").
        var kernel = Examples();

        Assert.Equal(["PR-1", "SI-1", "SI-2", "PI-1", "SI-3"], Read(kernel, R()));
        Assert.Equal(Read(kernel, R()), Read(kernel, R(sort: "dueDate")));
    }

    [Fact]
    public void LV11_the_kind_filter_keeps_one_kind()
    {
        // [SCENARIO] LV11.
        var kernel = Examples();

        Assert.Equal(["PI-1"], Read(kernel, R(filters: [("kind", OpenItemKinds.PurchaseInvoice)])));
        Assert.Equal(["PR-1"], Read(kernel, R(filters: [("kind", OpenItemKinds.Payment)])));
        Assert.Equal(["SI-1", "SI-2", "SI-3"], Read(kernel, R(filters: [("kind", OpenItemKinds.SalesInvoice)])));
        Assert.Empty(Read(kernel, R(filters: [("kind", OpenItemKinds.PurchaseCreditMemo)])));
    }

    [Fact]
    public void LV12_kind_combines_with_the_closed_status()
    {
        // [SCENARIO] LV12: status still chooses open, closed or reversed items; kind narrows within it.
        var kernel = Examples();

        Assert.Equal(["SI-4"], Read(kernel, R(filters: [("kind", OpenItemKinds.SalesInvoice), ("status", OpenItemStatus.Closed)])));
        Assert.Equal(["PR-2"], Read(kernel, R(filters: [("kind", OpenItemKinds.Payment), ("status", OpenItemStatus.Closed)])));
    }

    [Fact]
    public void LV13_a_due_date_range_is_inclusive_and_either_end_may_be_left_out()
    {
        // [SCENARIO] LV13.
        var kernel = Examples();

        Assert.Equal(["SI-1", "SI-2", "PI-1"], Read(kernel, R(dueDate: (Nov15, Nov18))));
        Assert.Equal(["PR-1", "SI-1"], Read(kernel, R(dueDate: (null, Nov15))));
        Assert.Equal(["SI-3"], Read(kernel, R(dueDate: (new DateOnly(2026, 11, 19), null))));
        Assert.Empty(Read(kernel, R(dueDate: (Nov24, Nov17))));
    }

    [Fact]
    public void LV14_a_posting_date_range_alone_and_with_a_kind()
    {
        // [SCENARIO] LV14: the rows keep the due-date order.
        var kernel = Examples();

        Assert.Equal(["SI-2", "PI-1", "SI-3"], Read(kernel, R(postingDate: (Nov3, Nov10))));
        Assert.Equal(["SI-2", "SI-3"], Read(kernel, R(filters: [("kind", OpenItemKinds.SalesInvoice)], postingDate: (Nov3, Nov10))));
    }

    [Fact]
    public void LV15_the_currency_filter_is_exact()
    {
        // [SCENARIO] LV15: currency codes are compared exactly; a code in another case matches nothing (not an error).
        var kernel = Examples();

        Assert.Equal(["SI-3"], Read(kernel, R(filters: [("currency", Usd)])));
        Assert.Equal(["PR-1", "SI-1", "SI-2", "PI-1"], Read(kernel, R(filters: [("currency", Eur)])));
        Assert.Empty(Read(kernel, R(filters: [("currency", "usd")])));
    }

    [Fact]
    public void LV16_search_finds_numbers_parties_and_payment_references()
    {
        // [SCENARIO] LV16: SI-1's payment reference is 13 (7-3-1 of its number).
        var kernel = Examples();
        Assert.Equal("13", OpenItemListReads.All(kernel, R()).Single(r => r.Number == "SI-1").PaymentReference);

        Assert.Equal(["PI-1"], Read(kernel, R(q: "tarnija")));
        Assert.Equal(["PR-1", "SI-2", "PI-1"], Read(kernel, R(q: "as")));
        Assert.Equal(["PR-1", "SI-1", "SI-2", "SI-3"], Read(kernel, R(q: "acme")));
        Assert.Equal(["SI-1", "SI-3"], Read(kernel, R(q: "oü")));
        Assert.Equal(["SI-1", "SI-2", "SI-3"], Read(kernel, R(q: "si-")));
        Assert.Equal(["SI-1"], Read(kernel, R(q: "13")));
        Assert.Empty(Read(kernel, R(q: "cme")));
    }

    [Fact]
    public void LV17_each_sort_and_its_exact_reverse()
    {
        // [SCENARIO] LV17.
        var kernel = Examples();

        Assert.Equal(["PI-1", "PR-1", "SI-1", "SI-2", "SI-3"], Read(kernel, R(sort: "number")));
        Assert.Equal(["SI-3", "SI-2", "SI-1", "PR-1", "PI-1"], Read(kernel, R(sort: "-number")));
        Assert.Equal(["PR-1", "SI-1", "SI-2", "SI-3", "PI-1"], Read(kernel, R(sort: "partyName")));
        Assert.Equal(["PI-1", "SI-3", "SI-2", "SI-1", "PR-1"], Read(kernel, R(sort: "-partyName")));
        Assert.Equal(["SI-1", "SI-2", "PI-1", "SI-3", "PR-1"], Read(kernel, R(sort: "postingDate")));
        Assert.Equal(["SI-3", "PI-1", "SI-2", "SI-1", "PR-1"], Read(kernel, R(sort: "-dueDate")));
    }

    [Fact]
    public void LV18_a_party_combines_with_a_kind_or_a_due_date_range()
    {
        // [SCENARIO] LV18.
        var kernel = Examples();

        Assert.Equal(["PR-1"], Read(kernel, R(filters: [("partyId", CustomerD.ToString("D")), ("kind", OpenItemKinds.Payment)])));
        Assert.Equal(["SI-1"], Read(kernel, R(filters: [("partyId", CustomerC.ToString("D"))], dueDate: (null, Nov20))));
    }

    [Fact]
    public async Task LV27_a_cursor_continues_only_the_query_it_was_made_for()
    {
        // [SCENARIO] LU27 for open items: a cursor of sort=partyName is refused with a kind, a due date range or another sort.
        var kernel = Examples();
        var first = R(sort: "partyName", limit: 2);
        var page = await OpenItemListReads.PageAsync(kernel, first);
        Assert.Equal(["PR-1", "SI-1"], page.Rows.Select(r => r.Number));
        Assert.NotNull(page.Next);

        var next = await OpenItemListReads.PageAsync(kernel, first with { After = page.Next });
        Assert.Equal(["SI-2", "SI-3"], next.Rows.Select(r => r.Number));
        await Assert.ThrowsAsync<FormatException>(() => OpenItemListReads.PageAsync(kernel, R(sort: "-partyName") with { After = page.Next }));
        await Assert.ThrowsAsync<FormatException>(() => OpenItemListReads.PageAsync(kernel, R(sort: "partyName", filters: [("kind", OpenItemKinds.SalesInvoice)]) with { After = page.Next }));
        await Assert.ThrowsAsync<FormatException>(() => OpenItemListReads.PageAsync(kernel, R(sort: "partyName", dueDate: (Nov1, null)) with { After = page.Next }));
    }
}

/// <summary>
/// 1 500 open sales invoices (SI-1 … SI-1500) posted on 30 days, on days 1-15 to E "Acme AS" (45 days) and on days 16-30
/// to C "Acme OÜ" (14 days), so posting-date, due-date and party orders all differ; and 3 purchase invoices of V (PI-1 …
/// PI-3); seeded once.
/// </summary>
public sealed class FifteenHundredOpenItems
{
    public static readonly Guid CustomerE = new("00000000-0000-4000-8000-00000000c0e1");

    public FifteenHundredOpenItems()
    {
        var commands = new List<Command>
        {
            NewCustomer(),
            new CreateCustomer(Id(), CustomerE, "Acme AS", global::NewDay.Localization.EE.EstonianPostingGroups.Domestic, 45, "10000009", "EE100000009", "Narva mnt 9, Tallinn", VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic),
            NewVendor(),
        };
        for (var i = 0; i < 1500; i++)
        {
            // Days 1-15 to Acme AS (due 16-30 Dec), days 16-30 to Acme OÜ (due 30 Nov - 14 Dec): the first posted are not the
            // first due, and both share the name prefix ACM (by party: prefix, then number).
            var day = 1 + (i % 30);
            commands.Add(Invoice124(day <= 15 ? CustomerE : CustomerC, postingDate: new DateOnly(2026, 11, day)));
        }

        commands.Add(PurchaseInvoice("PI-1", 10m, postingDate: Nov3));
        commands.Add(PurchaseInvoice("PI-2", 20m, postingDate: Nov10));
        commands.Add(PurchaseInvoice("PI-3", 30m, postingDate: Nov20));
        Kernel = NewKernel([.. commands]);
        All = OpenItemListReads.All(Kernel, OpenItemListReads.Request(QueryDefinition.MaxLimit));
    }

    public InMemoryKernel Kernel { get; }

    /// <summary>Every open item in the default order (read through the cursors).</summary>
    public List<OpenItemListRow> All { get; }
}

/// <summary>
/// docs/specs/list-usability-2.md LV19 (#364): kind is a partition, each sort order a partition and a due-date range a key
/// range of the due-date order, so each first page reads O(page) among 1 503 open items.
/// </summary>
public sealed class ListUsabilityOpenItemScaleTests(FifteenHundredOpenItems data) : IClassFixture<FifteenHundredOpenItems>
{
    private const int Limit = 20;

    [Fact]
    public async Task LV19_the_purchase_invoices_among_1500_sales_invoices_read_only_their_page()
    {
        var (rows, next, read) = await OpenItemListReads.PageAsync(data.Kernel, OpenItemListReads.Request(Limit, filters: OpenItemListReads.Filters(("kind", OpenItemKinds.PurchaseInvoice))));

        Assert.Equal(["PI-1", "PI-2", "PI-3"], OpenItemListReads.Numbers(rows));
        Assert.Null(next);
        Assert.True(read <= PagedReadProbe.Bound(Limit), $"kind=purchase-invoice read {read} states");
    }

    [Theory]
    [InlineData("number")]
    [InlineData("-number")]
    [InlineData("partyName")]
    [InlineData("-partyName")]
    [InlineData("postingDate")]
    [InlineData("-postingDate")]
    [InlineData("-dueDate")]
    public async Task LV19_the_first_page_of_each_sort_is_the_right_rows_and_reads_only_the_page(string sort)
    {
        Assert.Equal(1503, data.All.Count);
        var (rows, next, read) = await OpenItemListReads.PageAsync(data.Kernel, OpenItemListReads.Request(Limit, sort: sort));

        Assert.Equal(OpenItemListReads.Sorted(data.All, sort).Take(Limit), OpenItemListReads.Numbers(rows));
        Assert.NotNull(next);
        Assert.True(read <= PagedReadProbe.Bound(Limit), $"sort={sort} read {read} states");
    }

    [Fact]
    public async Task LV19_one_due_date_reads_only_its_page()
    {
        var day = data.All[700].DueDate;
        var thatDay = data.All.Where(r => r.DueDate == day).ToList();
        Assert.True(thatDay.Count > Limit, "the day holds more than a page");

        var (rows, next, read) = await OpenItemListReads.PageAsync(data.Kernel, OpenItemListReads.Request(Limit, dueDate: (day, day)));

        Assert.Equal(OpenItemListReads.Sorted(thatDay, "dueDate").Take(Limit), OpenItemListReads.Numbers(rows));
        Assert.NotNull(next);
        Assert.True(read <= PagedReadProbe.Bound(Limit), $"dueDate {day} read {read} states");
    }
}

/// <summary>
/// docs/specs/list-usability-2.md LV20 (#364) over the payments property generator: any combination of search, sort, kind,
/// party, currency, status and both date ranges, with any limit, gives exactly the rows of the list with the same status
/// that satisfy every condition, in the requested order, each once; the replayed kernel reads the same.
/// </summary>
public sealed class ListUsabilityOpenItemPropertyTests
{
    private static readonly string?[] Searches = [null, "si-1", "pr", "pi-", "acme", "as", "13", "zz"];
    private static readonly string?[] Sorts = [null, "number", "-number", "partyName", "-partyName", "postingDate", "-postingDate", "dueDate", "-dueDate"];
    private static readonly string?[] Kinds = [null, OpenItemKinds.SalesInvoice, OpenItemKinds.SalesCreditMemo, OpenItemKinds.Payment, OpenItemKinds.PurchaseInvoice];
    private static readonly string?[] Statuses = [null, OpenItemStatus.Closed, OpenItemStatus.Reversed];
    private static readonly string?[] Parties = [null, CustomerC.ToString("D"), CustomerD.ToString("D")];
    private static readonly string?[] Currencies = [null, Eur, Usd];

    [Fact]
    public void LV20_any_combination_gives_exactly_the_matching_rows_in_order_and_the_replay_reads_the_same() =>
        KernelProperties.Check(NewKernelWithSharedPrefix, PaymentsPropertyTests.Commands, Invariants, iterations: 40, maxLength: 15);

    /// <summary>The payments property kernel with customer D renamed "acme AS": it shares the prefix ACM with C "Acme OÜ".</summary>
    private static InMemoryKernel NewKernelWithSharedPrefix()
    {
        var kernel = PaymentsPropertyTests.NewPaymentsKernel();
        Given(kernel, TestContexts.Default, new UpdateCustomer(Id(), CustomerD, Name: "acme AS"));
        return kernel;
    }

    private static void Invariants(InMemoryKernel kernel)
    {
        var seed = kernel.Streams().Count;
        var replay = kernel.Replay();
        for (var i = 0; i < 12; i++)
        {
            var n = seed + (i * 7919);
            var q = Searches[n % Searches.Length];
            var sort = Sorts[(n / 3) % Sorts.Length];
            var kind = Kinds[(n / 5) % Kinds.Length];
            var status = Statuses[(n / 7) % Statuses.Length];
            var party = Parties[(n / 11) % Parties.Length];
            var currency = Currencies[(n / 13) % Currencies.Length];
            var day = 1 + (n % 20);
            (DateOnly?, DateOnly?)? posting = (n / 17) % 3 == 0 ? (new DateOnly(2026, 11, day), null) : null;
            (DateOnly?, DateOnly?)? due = (n / 19) % 3 == 0 ? (null, new DateOnly(2026, 11, Math.Min(30, day + 10))) : null;
            var limit = 1 + (n % 4);

            var all = OpenItemListReads.All(kernel, OpenItemListReads.Request(QueryDefinition.MaxLimit, filters: OpenItemListReads.Filters(("status", status))));
            var kept = all.Where(r =>
                OpenItemListReads.Matches(q, r)
                && (kind is null || r.Kind == kind)
                && (party is null || r.PartyId == party)
                && (currency is null || r.Currency == currency)
                && (posting is not { } p || r.PostingDate >= p.Item1)
                && (due is not { } d || r.DueDate <= d.Item2)).ToList();
            var expected = sort is null ? OpenItemListReads.Numbers(kept) : OpenItemListReads.Sorted(kept, sort);

            var request = OpenItemListReads.Request(
                limit,
                q,
                sort,
                OpenItemListReads.Filters(("status", status), ("kind", kind), ("partyId", party), ("currency", currency)),
                posting,
                due);
            var got = OpenItemListReads.Numbers(OpenItemListReads.All(kernel, request));

            Assert.True(
                expected.SequenceEqual(got, StringComparer.Ordinal),
                $"q={q} sort={sort} kind={kind} status={status} party={party} currency={currency} posting={posting} due={due} limit={limit}: expected [{string.Join(", ", expected)}], got [{string.Join(", ", got)}]");
            Assert.Equal(got, OpenItemListReads.Numbers(OpenItemListReads.All(replay, request)));
        }
    }
}
