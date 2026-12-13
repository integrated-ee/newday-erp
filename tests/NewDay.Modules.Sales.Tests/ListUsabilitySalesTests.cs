using System.Globalization;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>Reads of docs/specs/slice-4/list-usability.md: a query with search, sort and ranges over a <see cref="CountingStateStore"/>.</summary>
internal static class ListReads
{
    /// <summary>A request: equality filters, then the new members.</summary>
    public static QueryRequest Request(
        int limit,
        string? after = null,
        string? q = null,
        string? sort = null,
        IReadOnlyDictionary<string, string>? filters = null,
        (DateOnly? From, DateOnly? To)? postingDate = null) =>
        new(filters ?? new Dictionary<string, string>(), after, limit)
        {
            Search = q,
            Sort = sort is null ? null : new QuerySort(sort.TrimStart('-'), sort.StartsWith('-')),
            Ranges = postingDate is { } r ? new Dictionary<string, QueryRange> { ["postingDate"] = new(r.From, r.To) } : new Dictionary<string, QueryRange>(),
        };

    public static Task<QueryPage> PageAsync(InMemoryKernel kernel, IStateStore store, string query, QueryRequest request) =>
        Assert.Single(kernel.Catalog.Queries, x => x.Name == query).Read(PagedReads.Scope(kernel, store), request, Ct);

    /// <summary>Every page through the cursors, with the request's search, sort and filters; optionally asserts each page reads O(page).</summary>
    public static async Task<List<TRow>> AllAsync<TRow>(InMemoryKernel kernel, string query, QueryRequest request, bool bounded = false)
    {
        var store = new CountingStateStore(kernel);
        var rows = new List<TRow>();
        var next = request;
        for (var guard = 0; guard < 10_000; guard++)
        {
            store.Reset();
            var page = await PageAsync(kernel, store, query, next);
            if (bounded)
            {
                Assert.True(store.StatesRead <= PagedReads.Bound(request.Limit), $"{query}: a page of {request.Limit} read {store.StatesRead} states.");
            }

            Assert.True(page.Rows.Count <= request.Limit);
            rows.AddRange(page.Rows.Cast<TRow>());
            if (page.Next is null)
            {
                return rows;
            }

            // A filtering scan may end a page early at its budget, with fewer rows and a cursor to continue (LU14).
            next = next with { After = page.Next };
        }

        throw new InvalidOperationException(query + " did not end.");
    }

    public static List<TRow> All<TRow>(InMemoryKernel kernel, string query, QueryRequest request) =>
        AllAsync<TRow>(kernel, query, request).GetAwaiter().GetResult();

    /// <summary>
    /// Names compare as the list indexes compare them: in the company's collation. The test company applies the Estonian
    /// pack, so since list-usability-2 section 7 (#327) that is the Estonian alphabet (Š before Õ), no longer open
    /// question 4's upper-cased ordinal order. The names of these tests differ in their first three characters, so the
    /// whole name orders as its three-character prefix does.
    /// </summary>
    public static int CompareNames(string a, string b) => global::NewDay.Localization.EE.Tests.EstonianAlphabetModel.Compare(a, b);

    /// <summary>
    /// The spec's order for <c>sort</c>: by the column, then the number in number order, both ascending; a descending
    /// sort is the exact reverse.
    /// </summary>
    public static string[] Sorted(IEnumerable<SalesInvoiceListRow> rows, string sort)
    {
        var field = sort.TrimStart('-');
        Comparison<SalesInvoiceListRow> byColumn = field switch
        {
            "number" => (a, b) => 0,
            "customerName" => (a, b) => CompareNames(a.CustomerName, b.CustomerName),
            "postingDate" => (a, b) => a.PostingDate.CompareTo(b.PostingDate),
            "dueDate" => (a, b) => a.DueDate.CompareTo(b.DueDate),
            _ => throw new ArgumentOutOfRangeException(nameof(sort), sort, "not a sortable column"),
        };
        var list = rows.ToList();
        list.Sort((a, b) => byColumn(a, b) is var c && c != 0 ? c : PagedReads.Number(a.Number).CompareTo(PagedReads.Number(b.Number)));
        if (sort.StartsWith('-'))
        {
            list.Reverse();
        }

        return [.. list.Select(r => r.Number)];
    }

    /// <summary>The spec's search: the text from a word start of a searchable field starts with q, case-insensitive.</summary>
    public static bool Matches(string q, params string?[] fields) =>
        ListKeys.SearchText(q).Length == 0 || fields.Any(f => f is not null && ListKeys.Matches(new LookupOption(f, f), q));
}

/// <summary>
/// The examples of docs/specs/slice-4/list-usability.md section 2: customers Põhja Puit OÜ (14 days), Aknad ja Uksed AS
/// (30 days), Saare Kala OÜ (7 days); SI-1 … SI-12 to them in turn on the spec's dates; SI-2 credited by SC-1.
/// </summary>
internal static class ListExamples
{
    public static readonly Guid Puit = new("00000000-0000-4000-8000-0000002450a1");
    public static readonly Guid Aknad = new("00000000-0000-4000-8000-0000002450a2");
    public static readonly Guid Saare = new("00000000-0000-4000-8000-0000002450a3");

    /// <summary>SI-1 … SI-12 posting dates, in number order; SI-12 is dated 2 Nov, so number order is not date order.</summary>
    public static readonly DateOnly[] Dates =
    [
        Day("2026-10-25"), Day("2026-10-31"), Day("2026-11-01"), Day("2026-11-05"), Day("2026-11-05"), Day("2026-11-10"),
        Day("2026-11-15"), Day("2026-11-20"), Day("2026-11-25"), Day("2026-11-30"), Day("2026-12-01"), Day("2026-11-02"),
    ];

    /// <summary>Newest first (posting date, then number, descending): the default order (L21).</summary>
    public static readonly string[] NewestFirst = ["SI-11", "SI-10", "SI-9", "SI-8", "SI-7", "SI-6", "SI-5", "SI-4", "SI-12", "SI-3", "SI-2", "SI-1"];

    public static CreateCustomer Customer(Guid id, string name, string registration, int days) =>
        new(Id(), id, name, EstonianPostingGroups.Domestic, days, registration, "EE1" + registration, "Tartu mnt 1, Tallinn", VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic);

    public static Guid CustomerOf(int n) => (n % 3) switch { 1 => Puit, 2 => Aknad, _ => Saare };

    public static InMemoryKernel Kernel(bool credit = true)
    {
        var commands = new List<Command>
        {
            Customer(Puit, "Põhja Puit OÜ", "10000001", 14),
            Customer(Aknad, "Aknad ja Uksed AS", "10000002", 30),
            Customer(Saare, "Saare Kala OÜ", "10000003", 7),
        };
        for (var n = 1; n <= 12; n++)
        {
            commands.Add(new PostSalesInvoice(Id(), CustomerOf(n), Dates[n - 1], [Line(1m, 10m * n)]));
        }

        if (credit)
        {
            commands.Add(CreditMemo("SI-2", Day("2026-12-02")));
        }

        return NewKernel(null, [.. commands]);
    }
}

/// <summary>
/// docs/specs/slice-4/list-usability.md LU10-LU36 for the sales lists (#245), in memory: search, sort, status and posting
/// date filters on <c>customer.list</c>, <c>sales.invoice-list</c> and <c>sales.credit-memo-list</c>.
/// </summary>
public sealed class ListUsabilitySalesTests
{
    private static string[] Numbers(IEnumerable<SalesInvoiceListRow> rows) => [.. rows.Select(r => r.Number)];

    private static Task<List<SalesInvoiceListRow>> Invoices(InMemoryKernel kernel, QueryRequest request) =>
        ListReads.AllAsync<SalesInvoiceListRow>(kernel, SalesReadNames.InvoiceList, request);

    private static async Task<string[]> CustomerNames(InMemoryKernel kernel, QueryRequest request) =>
        [.. (await ListReads.AllAsync<CustomerListRow>(kernel, SalesReadNames.CustomerList, request)).Select(r => r.Name)];

    // ---- LU10-LU13 search -------------------------------------------------------------------------------------

    [Fact]
    public async Task LU10_the_customer_list_searches_word_starts_of_the_name_and_number_prefixes()
    {
        // [SCENARIO] LU10: word starts of name, registration and VAT number, any case; inside a word never; blank is all.
        var kernel = ListExamples.Kernel();

        Assert.Equal(["Põhja Puit OÜ"], await CustomerNames(kernel, ListReads.Request(10, q: "puit")));
        Assert.Equal(["Põhja Puit OÜ"], await CustomerNames(kernel, ListReads.Request(10, q: "PUIT")));
        Assert.Empty(await CustomerNames(kernel, ListReads.Request(10, q: "hja")));
        Assert.Equal(["Põhja Puit OÜ", "Saare Kala OÜ"], await CustomerNames(kernel, ListReads.Request(10, q: "oü")));
        Assert.Equal(["Aknad ja Uksed AS", "Põhja Puit OÜ", "Saare Kala OÜ"], await CustomerNames(kernel, ListReads.Request(10, q: "1000000")));
        Assert.Equal(["Aknad ja Uksed AS"], await CustomerNames(kernel, ListReads.Request(10, q: "10000002")));
        Assert.Equal(["Aknad ja Uksed AS"], await CustomerNames(kernel, ListReads.Request(10, q: "ee110000002")));
        Assert.Equal(["Aknad ja Uksed AS", "Põhja Puit OÜ", "Saare Kala OÜ"], await CustomerNames(kernel, ListReads.Request(10, q: "  ")));
    }

    [Fact]
    public async Task LU11_the_invoice_list_searches_numbers_and_customer_names_newest_first_but_not_the_status()
    {
        // [SCENARIO] LU11: "si-1" is a number prefix (SI-1, SI-10, SI-11, SI-12), shown newest first, not in number order.
        var kernel = ListExamples.Kernel();

        Assert.Equal(["SI-11", "SI-10", "SI-12", "SI-1"], Numbers(await Invoices(kernel, ListReads.Request(5, q: "si-1"))));
        Assert.Equal(["SI-11", "SI-8", "SI-5", "SI-2"], Numbers(await Invoices(kernel, ListReads.Request(5, q: "aknad"))));
        Assert.Equal(["SI-11", "SI-8", "SI-5", "SI-2"], Numbers(await Invoices(kernel, ListReads.Request(5, q: "  Uksed "))));
        Assert.Empty(await Invoices(kernel, ListReads.Request(5, q: "posted")));
        Assert.Empty(await Invoices(kernel, ListReads.Request(5, q: "I-1")));
    }

    [Fact]
    public async Task LU12_a_search_pages_through_its_matches_each_once_newest_first()
    {
        // [SCENARIO] LU12: 300 invoices, 120 to Aknad on 30 dates: q=aknad with limit 50 gives 50 + 50 + 20, in order.
        var commands = new List<Command> { ListExamples.Customer(ListExamples.Aknad, "Aknad ja Uksed AS", "10000002", 30), NewCustomer() };
        var documents = new List<(string Number, DateOnly Date, bool Aknad)>();
        for (var i = 0; i < 300; i++)
        {
            var aknad = i % 5 < 2;
            var date = Day("2026-11-01").AddDays(i % 30);
            commands.Add(new PostSalesInvoice(Id(), aknad ? ListExamples.Aknad : CustomerC, date, [Line(1m, 5m)]));
            documents.Add(("SI-" + (i + 1).ToString(CultureInfo.InvariantCulture), date, aknad));
        }

        var kernel = NewKernel(null, [.. commands]);
        var pages = new List<int>();
        var rows = new List<SalesInvoiceListRow>();
        var request = ListReads.Request(50, q: "aknad");
        var store = new CountingStateStore(kernel);
        while (true)
        {
            var page = await ListReads.PageAsync(kernel, store, SalesReadNames.InvoiceList, request);
            pages.Add(page.Rows.Count);
            rows.AddRange(page.Rows.Cast<SalesInvoiceListRow>());
            if (page.Next is null)
            {
                break;
            }

            request = request with { After = page.Next };
        }

        Assert.Equal([50, 50, 20], pages);
        Assert.Equal(PagedReads.NewestFirst(documents.Where(d => d.Aknad).Select(d => (d.Number, d.Date))), Numbers(rows));
    }

    [Fact]
    public async Task LU20_the_default_order_and_sort_minus_posting_date_give_identical_pages_and_cursors()
    {
        // [SCENARIO] LU20: the default is posting date descending (L21); naming it changes nothing, cursors included.
        var kernel = ListExamples.Kernel();
        var store = new CountingStateStore(kernel);

        var plain = await ListReads.PageAsync(kernel, store, SalesReadNames.InvoiceList, ListReads.Request(5));
        var named = await ListReads.PageAsync(kernel, store, SalesReadNames.InvoiceList, ListReads.Request(5, sort: "-postingDate"));

        Assert.Equal(ListExamples.NewestFirst.Take(5), Numbers(named.Rows.Cast<SalesInvoiceListRow>()));
        Assert.Equal(Numbers(plain.Rows.Cast<SalesInvoiceListRow>()), Numbers(named.Rows.Cast<SalesInvoiceListRow>()));
        Assert.Equal(plain.Next, named.Next);
        Assert.Equal(ListExamples.NewestFirst, Numbers(await Invoices(kernel, ListReads.Request(4, sort: "-postingDate"))));
    }

    [Fact]
    public async Task LU21_sort_by_posting_date_ascending_is_the_exact_reverse_oldest_first_then_number_ascending()
    {
        // [SCENARIO] LU21: SI-4 and SI-5 share 5 Nov: ascending lists SI-4 before SI-5; SI-12 (2 Nov) sits before SI-3.
        var kernel = ListExamples.Kernel();

        var rows = Numbers(await Invoices(kernel, ListReads.Request(5, sort: "postingDate")));

        Assert.Equal(["SI-1", "SI-2", "SI-3", "SI-12", "SI-4", "SI-5", "SI-6", "SI-7", "SI-8", "SI-9", "SI-10", "SI-11"], rows);
        Assert.Equal(Enumerable.Reverse(ListExamples.NewestFirst), rows);
    }

    [Fact]
    public async Task LU22_sort_by_customer_name_then_number_and_its_exact_reverse()
    {
        // [SCENARIO] LU22: Aknad's, Põhja Puit's, then Saare Kala's invoices, each customer's by number in number order.
        var kernel = ListExamples.Kernel();

        var ascending = Numbers(await Invoices(kernel, ListReads.Request(5, sort: "customerName")));
        var descending = Numbers(await Invoices(kernel, ListReads.Request(5, sort: "-customerName")));

        Assert.Equal(["SI-2", "SI-5", "SI-8", "SI-11", "SI-1", "SI-4", "SI-7", "SI-10", "SI-3", "SI-6", "SI-9", "SI-12"], ascending);
        Assert.Equal(Enumerable.Reverse(ascending), descending);
    }

    [Fact]
    public async Task LU23_sort_by_number_is_number_order_and_by_due_date_then_number()
    {
        // [SCENARIO] LU23: SI-9 before SI-10 (number order, not text order); due dates differ by the customers' terms
        // (Põhja Puit 14 days, Aknad 30, Saare Kala 7), so due date order is not posting date order.
        var kernel = ListExamples.Kernel();
        var all = await Invoices(kernel, ListReads.Request(50));

        Assert.Equal(Enumerable.Range(1, 12).Select(n => "SI-" + n.ToString(CultureInfo.InvariantCulture)), Numbers(await Invoices(kernel, ListReads.Request(5, sort: "number"))));
        Assert.Equal(Enumerable.Range(1, 12).Reverse().Select(n => "SI-" + n.ToString(CultureInfo.InvariantCulture)), Numbers(await Invoices(kernel, ListReads.Request(5, sort: "-number"))));

        var byDue = Numbers(await Invoices(kernel, ListReads.Request(5, sort: "dueDate")));
        Assert.Equal(ListReads.Sorted(all, "dueDate"), byDue);
        Assert.NotEqual(ListReads.Sorted(all, "postingDate"), byDue);
        Assert.Equal(Enumerable.Reverse(byDue), Numbers(await Invoices(kernel, ListReads.Request(5, sort: "-dueDate"))));
    }

    [Fact]
    public async Task LU24_the_customer_list_sorts_by_name_descending()
    {
        var kernel = ListExamples.Kernel();

        Assert.Equal(["Saare Kala OÜ", "Põhja Puit OÜ", "Aknad ja Uksed AS"], await CustomerNames(kernel, ListReads.Request(2, sort: "-name")));
        Assert.Equal(["Aknad ja Uksed AS", "Põhja Puit OÜ", "Saare Kala OÜ"], await CustomerNames(kernel, ListReads.Request(2, sort: "name")));
    }

    // ---- LU30-LU36 filters --------------------------------------------------------------------------------------

    [Fact]
    public async Task LU30_the_status_filter_keeps_credited_or_posted_invoices_newest_first()
    {
        var kernel = ListExamples.Kernel();

        var credited = await Invoices(kernel, ListReads.Request(5, filters: new Dictionary<string, string> { ["status"] = "credited" }));
        var posted = await Invoices(kernel, ListReads.Request(5, filters: new Dictionary<string, string> { ["status"] = "posted" }));

        Assert.Equal(["SI-2"], Numbers(credited));
        Assert.Equal(ListExamples.NewestFirst.Where(n => n != "SI-2"), Numbers(posted));
        Assert.All(posted, r => Assert.Equal("posted", r.Status));
    }

    [Fact]
    public async Task LU32_a_posting_date_range_is_inclusive_at_both_ends_and_either_end_may_be_left_out()
    {
        // [SCENARIO] LU32: 1 Nov (SI-3) and 30 Nov (SI-10) are included; 31 Oct (SI-2) and 1 Dec (SI-11) are not.
        var kernel = ListExamples.Kernel();
        var nov1 = Day("2026-11-01");
        var nov30 = Day("2026-11-30");

        Assert.Equal(["SI-10", "SI-9", "SI-8", "SI-7", "SI-6", "SI-5", "SI-4", "SI-12", "SI-3"], Numbers(await Invoices(kernel, ListReads.Request(4, postingDate: (nov1, nov30)))));
        Assert.Equal(["SI-11", "SI-10", "SI-9", "SI-8", "SI-7", "SI-6", "SI-5", "SI-4", "SI-12", "SI-3"], Numbers(await Invoices(kernel, ListReads.Request(4, postingDate: (nov1, null)))));
        Assert.Equal(ListExamples.NewestFirst.Where(n => n != "SI-11"), Numbers(await Invoices(kernel, ListReads.Request(4, postingDate: (null, nov30)))));
        Assert.Empty(await Invoices(kernel, ListReads.Request(4, postingDate: (nov30, nov1))));
        Assert.Equal(["SI-5", "SI-4"], Numbers(await Invoices(kernel, ListReads.Request(4, postingDate: (Day("2026-11-05"), Day("2026-11-05"))))));
    }

    [Fact]
    public async Task LU32_a_range_with_an_ascending_sort_and_a_customer_filter_combine()
    {
        var kernel = ListExamples.Kernel();

        var rows = await Invoices(kernel, ListReads.Request(
            2,
            sort: "postingDate",
            filters: new Dictionary<string, string> { ["customerId"] = ListExamples.Puit.ToString("D") },
            postingDate: (Day("2026-11-01"), Day("2026-11-30"))));

        Assert.Equal(["SI-4", "SI-7", "SI-10"], Numbers(rows));
    }

    [Fact]
    public async Task LU34_the_credit_memo_list_searches_the_invoice_number_and_filters_by_posting_date()
    {
        // [SCENARIO] LU34: SC-1 credits SI-2 on 2 Dec; SC-2 credits SI-12 on 3 Dec.
        var kernel = ListExamples.Kernel();
        Run(kernel, TestContexts.Default, CreditMemo("SI-12", Day("2026-12-03")));

        var bySi2 = await ListReads.AllAsync<SalesCreditMemoListRow>(kernel, SalesReadNames.CreditMemoList, ListReads.Request(5, q: "si-2"));
        var bySi1 = await ListReads.AllAsync<SalesCreditMemoListRow>(kernel, SalesReadNames.CreditMemoList, ListReads.Request(5, q: "si-1"));
        var dec3 = await ListReads.AllAsync<SalesCreditMemoListRow>(kernel, SalesReadNames.CreditMemoList, ListReads.Request(5, postingDate: (Day("2026-12-03"), null)));
        var byName = await ListReads.AllAsync<SalesCreditMemoListRow>(kernel, SalesReadNames.CreditMemoList, ListReads.Request(5, q: "saare"));

        Assert.Equal(["SC-1"], bySi2.Select(r => r.Number));
        Assert.Equal(["SC-2"], bySi1.Select(r => r.Number));
        Assert.Equal(["SC-2"], dec3.Select(r => r.Number));
        Assert.Equal(["SC-2"], byName.Select(r => r.Number));
    }

    [Fact]
    public async Task LU36_crediting_an_invoice_moves_it_from_posted_to_credited_in_the_same_commit()
    {
        var kernel = ListExamples.Kernel(credit: false);
        var posted = new Dictionary<string, string> { ["status"] = "posted" };
        var credited = new Dictionary<string, string> { ["status"] = "credited" };
        Assert.Contains("SI-2", Numbers(await Invoices(kernel, ListReads.Request(20, filters: posted))));

        Run(kernel, TestContexts.Default, CreditMemo("SI-2", Day("2026-12-02")));

        Assert.DoesNotContain("SI-2", Numbers(await Invoices(kernel, ListReads.Request(20, filters: posted))));
        Assert.Equal(["SI-2"], Numbers(await Invoices(kernel, ListReads.Request(20, filters: credited))));
    }

    [Fact]
    public async Task LU36_a_simulated_credit_memo_moves_nothing()
    {
        var kernel = ListExamples.Kernel(credit: false);

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(CreditMemo("SI-2", Day("2026-12-02"))));

        Assert.True(simulated.Succeeded);
        Assert.Empty(await Invoices(kernel, ListReads.Request(20, filters: new Dictionary<string, string> { ["status"] = "credited" })));
    }

    // ---- LU26, LU35 properties ----------------------------------------------------------------------------------

    private static readonly Guid[] Customers = [ListExamples.Puit, ListExamples.Aknad, ListExamples.Saare];
    private static readonly string[] Names = ["Põhja Puit OÜ", "aknad ja uksed AS", "Saare Kala OÜ", "Õun OÜ", "Beta", "Šokolaad AS"];
    private static readonly string[] Sorts = ["number", "-number", "customerName", "-customerName", "postingDate", "-postingDate", "dueDate", "-dueDate"];
    private static readonly string[] Searches = ["", "si-1", "si-2", "aknad", "OÜ", "kala", "zz", "beta"];

    private static readonly Gen<Command> InvoiceGen =
        Gen.Select(Gen.OneOf(Customers), Gen.Int[1, 8], Gen.Int[1, 900], (customer, day, cents) =>
            (Command)new PostSalesInvoice(Guid.NewGuid(), customer, new DateOnly(2026, 11, day), [Line(1m, cents)]));

    private static readonly Gen<Command> CreditGen =
        Gen.Select(Gen.Int[1, 14], Gen.Int[9, 12], (n, day) => (Command)CreditMemo("SI-" + n.ToString(CultureInfo.InvariantCulture), new DateOnly(2026, 11, day)));

    private static readonly Gen<Command> RenameGen =
        Gen.Select(Gen.OneOf(Customers), Gen.OneOf(Names), (customer, name) => (Command)new UpdateCustomer(Guid.NewGuid(), customer, Name: name));

    private static readonly Gen<Command[]> Histories = Gen.OneOf(InvoiceGen, InvoiceGen, InvoiceGen, CreditGen, RenameGen).Array[1, 18];

    private static InMemoryKernel Build(Command[] commands)
    {
        var kernel = NewKernel(
            null,
            ListExamples.Customer(ListExamples.Puit, "Põhja Puit OÜ", "10000001", 14),
            ListExamples.Customer(ListExamples.Aknad, "Aknad ja Uksed AS", "10000002", 30),
            ListExamples.Customer(ListExamples.Saare, "Saare Kala OÜ", "10000003", 7));
        foreach (var command in commands)
        {
            _ = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
        }

        return kernel;
    }

    [Fact]
    public void LU26_every_sort_pages_through_every_row_once_in_its_order_and_the_replay_reads_the_same()
    {
        // [SCENARIO] LU26: for random invoices, credit memos and renames, each sortable column in both directions pages
        // through every invoice once with any limit, in the spec's order; -x is the reverse of x; the replay agrees.
        Gen.Select(Histories, Gen.Int[1, 6]).Sample((commands, limit) =>
        {
            var kernel = Build(commands);
            var replay = kernel.Replay();
            var all = ListReads.All<SalesInvoiceListRow>(kernel, SalesReadNames.InvoiceList, ListReads.Request(500));

            foreach (var sort in Sorts)
            {
                var rows = ListReads.All<SalesInvoiceListRow>(kernel, SalesReadNames.InvoiceList, ListReads.Request(limit, sort: sort));
                Assert.Equal(ListReads.Sorted(all, sort), Numbers(rows));
                Assert.Equal(
                    Json(rows),
                    Json(ListReads.All<SalesInvoiceListRow>(replay, SalesReadNames.InvoiceList, ListReads.Request(limit, sort: sort))));
            }

            var names = ListReads.All<CustomerListRow>(kernel, SalesReadNames.CustomerList, ListReads.Request(limit, sort: "-name"));
            Assert.Equal(
                ListReads.All<CustomerListRow>(kernel, SalesReadNames.CustomerList, ListReads.Request(limit, sort: "name")).Select(r => r.Id).Reverse(),
                names.Select(r => r.Id));
        }, iter: 40);
    }

    [Fact]
    public void LU35_any_combination_of_search_sort_status_customer_and_date_range_gives_exactly_the_matching_rows_in_order()
    {
        // [SCENARIO] LU35: the list with conditions equals the unfiltered list's rows that satisfy every condition, in
        // the requested order (the default order when no sort), each once, with any limit.
        var conditions = Gen.Select(
            Gen.OneOf(Searches),
            Gen.Int[0, Sorts.Length],
            Gen.Int[0, 2],
            Gen.Int[0, Customers.Length],
            Gen.Select(Gen.Int[0, 9], Gen.Int[0, 9], (from, to) => (from, to)));

        Gen.Select(Histories, conditions, Gen.Int[1, 5]).Sample((commands, c, limit) =>
        {
            var (q, sortIndex, statusIndex, customerIndex, days) = c;
            var status = statusIndex switch { 1 => "posted", 2 => "credited", _ => null };
            var sort = sortIndex < Sorts.Length ? Sorts[sortIndex] : null;
            var customer = customerIndex < Customers.Length ? Customers[customerIndex].ToString("D") : null;
            DateOnly? from = days.from == 0 ? null : new DateOnly(2026, 11, days.from);
            DateOnly? to = days.to == 0 ? null : new DateOnly(2026, 11, days.to);
            var filters = new Dictionary<string, string>();
            if (status is not null)
            {
                filters["status"] = status;
            }

            if (customer is not null)
            {
                filters["customerId"] = customer;
            }

            var kernel = Build(commands);
            var all = ListReads.All<SalesInvoiceListRow>(kernel, SalesReadNames.InvoiceList, ListReads.Request(500));
            var kept = all.Where(r =>
                ListReads.Matches(q, r.Number, r.CustomerName)
                && (status is null || r.Status == status)
                && (customer is null || r.CustomerId == customer)
                && (from is null || r.PostingDate >= from)
                && (to is null || r.PostingDate <= to)).ToList();
            var expected = sort is null ? Numbers(kept) : ListReads.Sorted(kept, sort);

            var rows = ListReads.All<SalesInvoiceListRow>(
                kernel,
                SalesReadNames.InvoiceList,
                ListReads.Request(limit, q: q, sort: sort, filters: filters, postingDate: from is null && to is null ? null : (from, to)));

            Assert.Equal(expected, Numbers(rows));
        }, iter: 80);
    }

    // ---- LU27: a cursor belongs to its query ------------------------------------------------------------------

    public static TheoryData<string> OtherQueries => new() { "sort:number", "sort:-customerName", "q:aknad", "status:posted", "customer", "range" };

    private static QueryRequest Other(string other, QueryRequest first) => other switch
    {
        "sort:number" => first with { Sort = new QuerySort("number", false) },
        "sort:-customerName" => first with { Sort = new QuerySort("customerName", true) },
        "q:aknad" => first with { Search = "aknad" },
        "status:posted" => first with { Filters = new Dictionary<string, string> { ["status"] = "posted" } },
        "customer" => first with { Filters = new Dictionary<string, string> { ["customerId"] = ListExamples.Puit.ToString("D") } },
        "range" => first with { Ranges = new Dictionary<string, QueryRange> { ["postingDate"] = new(Day("2026-11-01"), null) } },
        _ => throw new ArgumentOutOfRangeException(nameof(other)),
    };

    [Theory]
    [MemberData(nameof(OtherQueries))]
    public async Task LU27_a_cursor_reused_with_another_sort_search_filter_or_range_is_a_format_error(string other)
    {
        // [SCENARIO] LU27: the cursor carries a hash of the partition, sort, range and search; the same cursor with any
        // other query is refused (400 query.invalid-paging on REST) instead of paging from a wrong position.
        var kernel = ListExamples.Kernel();
        var store = new CountingStateStore(kernel);
        var first = ListReads.Request(2, sort: "customerName");
        var page = await ListReads.PageAsync(kernel, store, SalesReadNames.InvoiceList, first);
        Assert.NotNull(page.Next);

        var same = await ListReads.PageAsync(kernel, store, SalesReadNames.InvoiceList, first with { After = page.Next });
        Assert.Equal(["SI-8", "SI-11"], same.Rows.Cast<SalesInvoiceListRow>().Select(r => r.Number));

        await Assert.ThrowsAsync<FormatException>(() => ListReads.PageAsync(kernel, store, SalesReadNames.InvoiceList, Other(other, first) with { After = page.Next }));
    }

    [Fact]
    public async Task LU27_a_customer_list_cursor_is_refused_by_the_invoice_list_and_by_another_customer_query()
    {
        var kernel = ListExamples.Kernel();
        var store = new CountingStateStore(kernel);
        var customers = await ListReads.PageAsync(kernel, store, SalesReadNames.CustomerList, ListReads.Request(1));
        Assert.NotNull(customers.Next);

        await Assert.ThrowsAsync<FormatException>(() => ListReads.PageAsync(kernel, store, SalesReadNames.InvoiceList, ListReads.Request(1, after: customers.Next)));
        await Assert.ThrowsAsync<FormatException>(() => ListReads.PageAsync(kernel, store, SalesReadNames.CustomerList, ListReads.Request(1, after: customers.Next, sort: "-name")));
        await Assert.ThrowsAsync<FormatException>(() => ListReads.PageAsync(kernel, store, SalesReadNames.CustomerList, ListReads.Request(1, after: customers.Next, q: "puit")));
    }

    // ---- LU39: a scan stays in the scope's company --------------------------------------------------------------

    [Theory]
    [InlineData("other")]
    [InlineData("lookalike")]
    [InlineData("empty")]
    public async Task LU39_a_scan_of_a_partition_outside_the_scopes_company_is_refused(string which)
    {
        // [SCENARIO] LU39 (defensive): PageAsync with a scan refuses a partition that is not the scope's company or one of
        // its "{company}|..." partitions, as the lookup read does; no row of another company can leak through a key mistake.
        var kernel = ListExamples.Kernel();
        var company = ListKeys.Company(Company);
        var partition = which switch
        {
            "other" => Guid.NewGuid().ToString("D") + "|sort:number",
            "lookalike" => company + "x|sort:number",
            _ => "",
        };
        var scope = PagedReads.Scope(kernel, kernel);

        await Assert.ThrowsAsync<ArgumentException>(() => scope.PageAsync(ListReads.Request(10), SalesReadNames.InvoiceList, new ListIndexScan(partition, Descending: true), Ct));
    }

    [Fact]
    public async Task LU39_the_scopes_own_partition_is_read()
    {
        var kernel = ListExamples.Kernel();
        var scope = PagedReads.Scope(kernel, kernel);

        var page = await scope.PageAsync(ListReads.Request(20), SalesReadNames.InvoiceList, new ListIndexScan(ListKeys.Company(Company), Descending: true), Ct);

        Assert.Equal(12, page.Rows.Count);
    }

    // ---- LU35 for the credit memo list ------------------------------------------------------------------------

    private static readonly string[] MemoSorts = ["number", "-number", "customerName", "-customerName", "postingDate", "-postingDate"];
    private static readonly string[] MemoSearches = ["", "sc-1", "si-1", "si-2", "aknad", "OÜ", "zz"];

    private static readonly Gen<Command[]> MemoHistories =
        Gen.OneOf(InvoiceGen, InvoiceGen, CreditGen, CreditGen, RenameGen).Array[1, 20];

    private static string[] SortedMemos(IEnumerable<SalesCreditMemoListRow> rows, string sort)
    {
        Comparison<SalesCreditMemoListRow> byColumn = sort.TrimStart('-') switch
        {
            "number" => (a, b) => 0,
            "customerName" => (a, b) => ListReads.CompareNames(a.CustomerName, b.CustomerName),
            "postingDate" => (a, b) => a.PostingDate.CompareTo(b.PostingDate),
            _ => throw new ArgumentOutOfRangeException(nameof(sort)),
        };
        var list = rows.ToList();
        list.Sort((a, b) => byColumn(a, b) is var c && c != 0 ? c : PagedReads.Number(a.Number).CompareTo(PagedReads.Number(b.Number)));
        if (sort.StartsWith('-'))
        {
            list.Reverse();
        }

        return [.. list.Select(r => r.Number)];
    }

    [Fact]
    public void LU35_any_combination_on_the_credit_memo_list_gives_exactly_the_matching_rows_in_order()
    {
        // [SCENARIO] LU35 for sales.credit-memo-list: search (number, invoice number, customer), sort, customerId,
        // invoiceNo and a posting date range; each combination equals filtering the unfiltered list, each row once.
        var conditions = Gen.Select(
            Gen.OneOf(MemoSearches),
            Gen.Int[0, MemoSorts.Length],
            Gen.Int[0, Customers.Length],
            Gen.Int[0, 14],
            Gen.Select(Gen.Int[0, 12], Gen.Int[0, 12], (from, to) => (from, to)));

        Gen.Select(MemoHistories, conditions, Gen.Int[1, 4]).Sample((commands, c, limit) =>
        {
            var (q, sortIndex, customerIndex, invoice, days) = c;
            var sort = sortIndex < MemoSorts.Length ? MemoSorts[sortIndex] : null;
            var customer = customerIndex < Customers.Length ? Customers[customerIndex].ToString("D") : null;
            var invoiceNo = invoice == 0 ? null : "SI-" + invoice.ToString(CultureInfo.InvariantCulture);
            DateOnly? from = days.from == 0 ? null : new DateOnly(2026, 11, days.from);
            DateOnly? to = days.to == 0 ? null : new DateOnly(2026, 11, days.to);
            var filters = new Dictionary<string, string>();
            if (customer is not null)
            {
                filters["customerId"] = customer;
            }

            if (invoiceNo is not null)
            {
                filters["invoiceNo"] = invoiceNo;
            }

            var kernel = Build(commands);
            var all = ListReads.All<SalesCreditMemoListRow>(kernel, SalesReadNames.CreditMemoList, ListReads.Request(500));
            var kept = all.Where(r =>
                ListReads.Matches(q, r.Number, r.InvoiceNo, r.CustomerName)
                && (customer is null || r.CustomerId == customer)
                && (invoiceNo is null || r.InvoiceNo == invoiceNo)
                && (from is null || r.PostingDate >= from)
                && (to is null || r.PostingDate <= to)).ToList();
            var expected = sort is null ? [.. kept.Select(r => r.Number)] : SortedMemos(kept, sort);

            var rows = ListReads.All<SalesCreditMemoListRow>(
                kernel,
                SalesReadNames.CreditMemoList,
                ListReads.Request(limit, q: q, sort: sort, filters: filters, postingDate: from is null && to is null ? null : (from, to)));

            Assert.Equal(expected, rows.Select(r => r.Number).ToArray());
        }, iter: 80);
    }

    // ---- LU34a: an invoice's credit memos read the invoice's partition ------------------------------------------

    [Fact]
    public async Task LU34a_a_customer_and_invoice_filter_on_the_credit_memo_list_reads_only_the_invoices_partition()
    {
        // [SCENARIO] LU34a (open question 3, final review): 300 invoices of customer C, each credited; customerId=C with
        // invoiceNo=SI-7 reads the invoice's partition (one credit memo) and checks the customer on it, never the
        // customer's 300 credit memos.
        var commands = new List<Command> { NewCustomer() };
        for (var i = 1; i <= 300; i++)
        {
            commands.Add(new PostSalesInvoice(Id(), CustomerC, Day("2026-11-02"), [Line(1m, 10m)]));
        }

        for (var i = 1; i <= 300; i++)
        {
            commands.Add(CreditMemo("SI-" + i.ToString(CultureInfo.InvariantCulture), Day("2026-11-03")));
        }

        var kernel = NewKernel(null, [.. commands]);
        var store = new CountingStateStore(kernel);
        var filters = new Dictionary<string, string> { ["customerId"] = CustomerC.ToString("D"), ["invoiceNo"] = "SI-7" };

        var page = await ListReads.PageAsync(kernel, store, SalesReadNames.CreditMemoList, ListReads.Request(QueryDefinition.DefaultLimit, filters: filters));

        var memo = Assert.Single(page.Rows.Cast<SalesCreditMemoListRow>());
        Assert.Equal(("SC-7", "SI-7"), (memo.Number, memo.InvoiceNo));
        Assert.Null(page.Next);
        Assert.True(store.StatesRead <= PagedReads.Bound(1), $"read {store.StatesRead} states (index rows {store.IndexRows}); the customer's partition holds 300");
    }
}

/// <summary>20 000 invoices to customer C on 40 dates, SI-20001 … SI-20003 to D (Delta AS), and SI-5, SI-500 and SI-15000 credited.</summary>
public sealed class TwentyThousandWithCredits
{
    public TwentyThousandWithCredits()
    {
        Data = new TwentyThousandInvoices();
        foreach (var number in new[] { "SI-5", "SI-500", "SI-15000" })
        {
            Run(Data.Kernel, TestContexts.Default, CreditMemo(number, new DateOnly(2026, 11, 10)));
        }
    }

    public TwentyThousandInvoices Data { get; }
}

/// <summary>
/// docs/specs/slice-4/list-usability.md LU13, LU25, LU31 and LU33 at scale (#245): 20 003 invoices. One sort, one status
/// or one date range alone reads O(page) (<see cref="CountingStateStore"/>); a search finds its rows past any cap.
/// </summary>
public sealed class ListUsabilityScaleTests(TwentyThousandWithCredits fixture) : IClassFixture<TwentyThousandWithCredits>
{
    private TwentyThousandInvoices Data => fixture.Data;

    private static string Name(Guid customer) => customer == CustomerD ? "Delta AS" : CustomerName;

    private sealed record Doc(string Number, DateOnly Date, string Customer)
    {
        public DateOnly Due => Date.AddDays(14);
    }

    private IEnumerable<Doc> Docs => Data.Documents.Select(d => new Doc(d.Number, d.Date, Name(d.Customer)));

    private static string[] Expected(IEnumerable<Doc> docs, string sort)
    {
        var field = sort.TrimStart('-');
        Comparison<Doc> byColumn = field switch
        {
            "number" => (a, b) => 0,
            "customerName" => (a, b) => ListReads.CompareNames(a.Customer, b.Customer),
            "postingDate" => (a, b) => a.Date.CompareTo(b.Date),
            "dueDate" => (a, b) => a.Due.CompareTo(b.Due),
            _ => throw new ArgumentOutOfRangeException(nameof(sort)),
        };
        var list = docs.ToList();
        list.Sort((a, b) => byColumn(a, b) is var c && c != 0 ? c : PagedReads.Number(a.Number).CompareTo(PagedReads.Number(b.Number)));
        if (sort.StartsWith('-'))
        {
            list.Reverse();
        }

        return [.. list.Select(d => d.Number)];
    }

    private async Task<(string[] Numbers, int Read, bool More)> FirstPage(QueryRequest request)
    {
        var store = new CountingStateStore(Data.Kernel);
        var page = await ListReads.PageAsync(Data.Kernel, store, SalesReadNames.InvoiceList, request);
        return ([.. page.Rows.Cast<SalesInvoiceListRow>().Select(r => r.Number)], store.StatesRead, page.Next is not null);
    }

    [Theory]
    [InlineData("number")]
    [InlineData("-number")]
    [InlineData("customerName")]
    [InlineData("-customerName")]
    [InlineData("postingDate")]
    [InlineData("-postingDate")]
    [InlineData("dueDate")]
    [InlineData("-dueDate")]
    public async Task LU25_the_first_page_of_each_sort_is_the_right_100_rows_and_reads_only_the_page(string sort)
    {
        // [SCENARIO] LU25: each sort order is a partition of the list index; a sort done in memory reads 20 003 states.
        var (numbers, read, more) = await FirstPage(ListReads.Request(QueryDefinition.DefaultLimit, sort: sort));

        Assert.Equal(Expected(Docs, sort).Take(QueryDefinition.DefaultLimit), numbers);
        Assert.True(more);
        Assert.True(read <= PagedReads.Bound(QueryDefinition.DefaultLimit), $"sort={sort}: read {read} states");
    }

    [Fact]
    public async Task LU31_the_credited_invoices_among_twenty_thousand_are_read_from_their_own_partition()
    {
        // [SCENARIO] LU31: SI-15000 (9 Nov), SI-500 (20 Oct), SI-5 (5 Oct), newest first; O(page), not a scan.
        var (numbers, read, more) = await FirstPage(ListReads.Request(QueryDefinition.DefaultLimit, filters: new Dictionary<string, string> { ["status"] = "credited" }));

        Assert.Equal(["SI-15000", "SI-500", "SI-5"], numbers);
        Assert.False(more);
        Assert.True(read <= PagedReads.Bound(QueryDefinition.DefaultLimit), $"read {read} states");
    }

    [Fact]
    public async Task LU33_one_days_range_reads_only_its_page_newest_first_and_oldest_first()
    {
        // [SCENARIO] LU33: 15 Oct holds 500 invoices (every 40th); the first page of 100 is that day's highest numbers
        // (default) or lowest (sort=postingDate), reading O(page): a range is a key range of the date-first order.
        var day = new DateOnly(2026, 10, 15);
        var thatDay = Docs.Where(d => d.Date == day).ToList();
        Assert.Equal(500, thatDay.Count);

        var (newest, newestRead, newestMore) = await FirstPage(ListReads.Request(QueryDefinition.DefaultLimit, postingDate: (day, day)));
        var (oldest, oldestRead, _) = await FirstPage(ListReads.Request(QueryDefinition.DefaultLimit, sort: "postingDate", postingDate: (day, day)));

        Assert.Equal(Expected(thatDay, "-postingDate").Take(100), newest);
        Assert.Equal(Expected(thatDay, "postingDate").Take(100), oldest);
        Assert.True(newestMore);
        Assert.True(newestRead <= PagedReads.Bound(QueryDefinition.DefaultLimit), $"read {newestRead} states");
        Assert.True(oldestRead <= PagedReads.Bound(QueryDefinition.DefaultLimit), $"read {oldestRead} states");
    }

    [Fact]
    public async Task LU13_a_search_finds_its_rows_among_twenty_thousand_without_a_too_many_rows_refusal()
    {
        // [SCENARIO] LU13: the cost of a search is not pinned (open question 2), only that it answers, correctly.
        var one = await ListReads.AllAsync<SalesInvoiceListRow>(Data.Kernel, SalesReadNames.InvoiceList, ListReads.Request(QueryDefinition.DefaultLimit, q: "si-20002"));
        var delta = await ListReads.AllAsync<SalesInvoiceListRow>(Data.Kernel, SalesReadNames.InvoiceList, ListReads.Request(QueryDefinition.DefaultLimit, q: "delta"));

        Assert.Equal(["SI-20002"], one.Select(r => r.Number));
        Assert.Equal(["SI-20002", "SI-20001", "SI-20003"], delta.Select(r => r.Number));
    }

    // ---- LU14: a filtering scan has a budget ------------------------------------------------------------------

    [Fact]
    public async Task LU14_a_search_that_matches_nothing_reads_at_most_its_budget_in_batches_and_returns_a_cursor_to_continue()
    {
        // [SCENARIO] LU14: q=zz, limit 1 among 20 003 invoices: the page stops at the scan budget (no rows yet, not an
        // error) with a cursor; each read of the index asks for at least ScanBatch rows, so at most ceil(budget/batch) reads.
        var store = new CountingStateStore(Data.Kernel);
        var request = ListReads.Request(1, q: "zz");

        var page = await ListReads.PageAsync(Data.Kernel, store, SalesReadNames.InvoiceList, request);

        Assert.Empty(page.Rows);
        Assert.NotNull(page.Next);
        var maxReads = (ListIndexReads.ScanBudget + ListIndexReads.ScanBatch - 1) / ListIndexReads.ScanBatch;
        Assert.True(store.IndexCalls <= maxReads, $"{store.IndexCalls} index reads; at most {maxReads}");
        Assert.True(store.IndexRows <= ListIndexReads.ScanBudget + ListIndexReads.ScanBatch, $"read {store.IndexRows} index rows");
        Assert.True(store.IndexRows >= ListIndexReads.ScanBudget, $"read only {store.IndexRows} index rows before giving up");
    }

    [Fact]
    public async Task LU14_following_the_continuation_cursors_reaches_the_end_and_finds_every_match_once()
    {
        // [SCENARIO] LU14: q=si-1999 matches SI-1999 and SI-19990 ... SI-19999 (11 rows) spread through the list. Paging
        // with limit 100 through the continuation cursors returns them all once, newest first, each page within the
        // budget, and the last page has no cursor.
        var store = new CountingStateStore(Data.Kernel);
        var request = ListReads.Request(QueryDefinition.DefaultLimit, q: "si-1999");
        var found = new List<SalesInvoiceListRow>();
        var pages = 0;
        while (true)
        {
            store.Reset();
            var page = await ListReads.PageAsync(Data.Kernel, store, SalesReadNames.InvoiceList, request);
            pages++;
            Assert.True(store.IndexRows <= ListIndexReads.ScanBudget + ListIndexReads.ScanBatch, $"page {pages} read {store.IndexRows} index rows");
            found.AddRange(page.Rows.Cast<SalesInvoiceListRow>());
            if (page.Next is null)
            {
                break;
            }

            request = request with { After = page.Next };
        }

        var expected = Docs.Where(d => d.Number.StartsWith("SI-1999", StringComparison.Ordinal)).ToList();
        Assert.Equal(11, expected.Count);
        Assert.Equal(Expected(expected, "-postingDate"), found.Select(r => r.Number));
        Assert.True(pages >= 4, $"20 003 rows at a budget of {ListIndexReads.ScanBudget} take several pages; took {pages}");
    }
}
