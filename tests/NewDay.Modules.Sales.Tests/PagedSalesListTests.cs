using System.Globalization;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>Read helpers for the paged list tests: queries and lookups over a <see cref="CountingStateStore"/>.</summary>
internal static class PagedReads
{
    /// <summary>The O(page) bound of docs/specs/paged-read-models.md: 4 × (n + 1) + 20 states for a page of n.</summary>
    public static int Bound(int limit) => (4 * (limit + 1)) + 20;

    public static ReadScope Scope(InMemoryKernel kernel, IStateStore store) => new(TestContexts.Default.Tenant, Company, store, kernel, kernel.Explainer());

    public static Task<QueryPage> PageAsync(InMemoryKernel kernel, IStateStore store, string query, IReadOnlyDictionary<string, string>? filters, string? after, int limit) =>
        Assert.Single(kernel.Catalog.Queries, q => q.Name == query).Read(Scope(kernel, store), new QueryRequest(filters ?? new Dictionary<string, string>(), after, limit), Ct);

    /// <summary>Every page of a query through its cursors; asserts each page reads O(page).</summary>
    public static async Task<List<TRow>> AllAsync<TRow>(InMemoryKernel kernel, string query, IReadOnlyDictionary<string, string>? filters, int limit)
    {
        var store = new CountingStateStore(kernel);
        var rows = new List<TRow>();
        string? after = null;
        for (var guard = 0; guard < 10_000; guard++)
        {
            store.Reset();
            var page = await PageAsync(kernel, store, query, filters, after, limit);
            Assert.True(store.StatesRead <= Bound(limit), $"{query}: a page of {limit} read {store.StatesRead} states (category rows {store.CategoryRows}, index rows {store.IndexRows}, gets {store.GetCalls}).");
            Assert.True(page.Rows.Count <= limit);
            rows.AddRange(page.Rows.Cast<TRow>());
            if (page.Next is null)
            {
                return rows;
            }

            Assert.Equal(limit, page.Rows.Count);
            after = page.Next;
        }

        throw new InvalidOperationException(query + " did not end.");
    }

    public static async Task<(IReadOnlyList<LookupOption> Options, int StatesRead)> LookupAsync(InMemoryKernel kernel, string entity, string text, int limit)
    {
        var store = new CountingStateStore(kernel);
        var options = await Assert.Single(kernel.Catalog.Lookups, l => l.Entity == entity).Search(Scope(kernel, store), text, limit, Ct);
        return (options, store.StatesRead);
    }

    /// <summary>The number part of a document number: SI-10 is 10.</summary>
    public static int Number(string document) => int.Parse(document[(document.LastIndexOf('-') + 1)..], CultureInfo.InvariantCulture);

    /// <summary>H12: newest first, posting date descending, then number descending in number order.</summary>
    public static string[] NewestFirst(IEnumerable<(string Number, DateOnly Date)> documents) =>
        [.. documents.OrderByDescending(d => d.Date).ThenByDescending(d => Number(d.Number)).Select(d => d.Number)];
}

/// <summary>20 000 invoices to customer C on 40 dates, then SI-20001..SI-20003 to customer D: seeded once (in memory).</summary>
public sealed class TwentyThousandInvoices
{
    public const int Total = 20_000;

    public static readonly DateOnly Oct1 = new(2026, 10, 1);

    public TwentyThousandInvoices()
    {
        Kernel = NewKernel(null, NewCustomer(), NewCustomer(CustomerD, name: "Delta AS"));
        var documents = new List<(string Number, DateOnly Date, Guid Customer)>(Total + 3);
        for (var i = 0; i < Total; i++)
        {
            var date = Oct1.AddDays(i % 40);
            Run(Kernel, TestContexts.Default, new PostSalesInvoice(Id(), CustomerC, date, [Line(1m, 10m + (i % 7))]));
            documents.Add(("SI-" + (i + 1).ToString(CultureInfo.InvariantCulture), date, CustomerC));
        }

        foreach (var (date, n) in new[] { (Nov5, 1), (Nov5.AddDays(1), 2), (Nov5.AddDays(-1), 3) })
        {
            Run(Kernel, TestContexts.Default, new PostSalesInvoice(Id(), CustomerD, date, [Line(1m, 99m)]));
            documents.Add(("SI-" + (Total + n).ToString(CultureInfo.InvariantCulture), date, CustomerD));
        }

        Documents = documents;
    }

    public InMemoryKernel Kernel { get; }

    public IReadOnlyList<(string Number, DateOnly Date, Guid Customer)> Documents { get; }
}

/// <summary>
/// docs/specs/paged-read-models.md L20, L22-L24 for the sales invoice list (#256), in memory, on 20 003 invoices: four
/// times the old 5000 cap. Every page reads O(page) states (<see cref="CountingStateStore"/>): a list that still reads
/// the whole category (or every customer's invoices for one customer's list) reads 20 000 and fails.
/// </summary>
public sealed class SalesListScaleTests(TwentyThousandInvoices data) : IClassFixture<TwentyThousandInvoices>
{
    [Fact]
    public async Task L23_paging_through_twenty_thousand_invoices_returns_each_once_newest_first_reading_only_each_page()
    {
        // [SCENARIO] L23, L20: 41 pages of 500 (the last 3 rows); the newest invoice leads: SI-20000, posted 9 Nov
        // (Oct1 + 39, the latest of C's 40 dates, and the highest number on it), after D's 4-6 Nov; every invoice once
        // in H12 order; no read.too-many-rows.
        var rows = await PagedReads.AllAsync<SalesInvoiceListRow>(data.Kernel, SalesReadNames.InvoiceList, null, QueryDefinition.MaxLimit);

        Assert.Equal(new DateOnly(2026, 11, 9), data.Documents.Max(d => d.Date));
        Assert.Equal("SI-20000", rows[0].Number);
        Assert.Equal(PagedReads.NewestFirst(data.Documents.Select(d => (d.Number, d.Date))), rows.Select(r => r.Number).ToArray());
    }

    [Fact]
    public async Task L20_the_first_page_of_100_reads_about_100_states()
    {
        // [SCENARIO] L20 (performance smoke, not a budget): a page of 100 from 20 003 invoices reads O(page).
        var store = new CountingStateStore(data.Kernel);

        var page = await PagedReads.PageAsync(data.Kernel, store, SalesReadNames.InvoiceList, null, null, QueryDefinition.DefaultLimit);

        Assert.Equal(QueryDefinition.DefaultLimit, page.Rows.Count);
        Assert.NotNull(page.Next);
        Assert.True(store.StatesRead <= PagedReads.Bound(QueryDefinition.DefaultLimit), $"read {store.StatesRead} states");
        Assert.Equal(0, store.CategoryRows);
    }

    [Fact]
    public async Task L22_one_customers_invoices_are_read_from_its_partition_without_scanning_the_others()
    {
        // [SCENARIO] L22: D has 3 invoices among 20 003; its list reads O(page), not C's 20 000.
        var store = new CountingStateStore(data.Kernel);

        var page = await PagedReads.PageAsync(data.Kernel, store, SalesReadNames.InvoiceList, new Dictionary<string, string> { ["customerId"] = CustomerD.ToString("D") }, null, QueryDefinition.DefaultLimit);

        Assert.Equal(["SI-20002", "SI-20001", "SI-20003"], page.Rows.Cast<SalesInvoiceListRow>().Select(r => r.Number));
        Assert.All(page.Rows.Cast<SalesInvoiceListRow>(), r => Assert.Equal(CustomerD.ToString("D"), r.CustomerId));
        Assert.Null(page.Next);
        Assert.True(store.StatesRead <= PagedReads.Bound(QueryDefinition.DefaultLimit), $"read {store.StatesRead} states");
    }

    [Fact]
    public async Task L24_the_invoice_lookup_finds_numbers_by_prefix_past_the_old_cap_reading_only_the_options()
    {
        // [SCENARIO] L24: the credit memo form's invoice picker. "si-1999" (any case) finds SI-1999 and SI-19990..SI-19999,
        // which a 5000-row read never reached; at most limit options; O(limit) states.
        var (options, read) = await PagedReads.LookupAsync(data.Kernel, SalesReadNames.Invoice, "si-1999", LookupDefinition.DefaultLimit);
        var (limited, _) = await PagedReads.LookupAsync(data.Kernel, SalesReadNames.Invoice, "SI-1", 5);

        Assert.Equal(
            new[] { "SI-1999" }.Concat(Enumerable.Range(19_990, 10).Select(n => "SI-" + n.ToString(CultureInfo.InvariantCulture))).Order(StringComparer.Ordinal),
            options.Select(o => o.Id).Order(StringComparer.Ordinal));
        Assert.True(read <= PagedReads.Bound(LookupDefinition.DefaultLimit), $"read {read} states");
        Assert.Equal(5, limited.Count);
        Assert.All(limited, o => Assert.StartsWith("SI-1", o.Id, StringComparison.Ordinal));
        Assert.Equal(limited.Count, limited.Select(o => o.Id).Distinct(StringComparer.Ordinal).Count());
    }
}

/// <summary>
/// docs/specs/paged-read-models.md L21, L24, L25, L26, L28 for the sales lists and lookups (#256), in memory.
/// </summary>
public sealed class PagedSalesListTests
{
    private static string Id(Guid id) => id.ToString("D");

    [Fact]
    public async Task L24_the_customer_lookup_matches_word_starts_among_6000_customers_and_reads_only_the_options()
    {
        // [SCENARIO] L24: "Põhja Puit OÜ" sorts after 6000 "Customer nnnn" rows; "puit" (a word start, any case) finds
        // it, "hja" (inside a word) does not, "customer 59" gives at most limit options. ADR 0024 consequence 2: a
        // customer's name is personal data, so its index keeps a 3-letter prefix ("CUS" for all 6000) ordered by id,
        // and a search opens the options of the prefix and filters them in memory, reading at most 20 pages (spec
        // personal-data open question 12 (d)) instead of O(limit). The 100 "Customer 59nn" get the lowest ids so they
        // lead the "CUS" options whatever the size of that window.
        static Guid CustomerId(int i) => Guid.Parse(FormattableString.Invariant($"{(i >= 5900 ? 0 : 1):x8}-0000-0000-0000-{i:x12}"));
        var commands = Enumerable.Range(0, 6000).Select(i => (Command)NewCustomer(CustomerId(i), name: FormattableString.Invariant($"Customer {i:D4}"))).ToList();
        var puit = Guid.NewGuid();
        commands.Add(NewCustomer(puit, name: "Põhja Puit OÜ"));
        var kernel = NewKernel(null, [.. commands]);

        var (found, read) = await PagedReads.LookupAsync(kernel, SalesReadNames.Customer, "puit", LookupDefinition.DefaultLimit);
        var (inside, _) = await PagedReads.LookupAsync(kernel, SalesReadNames.Customer, "hja", LookupDefinition.DefaultLimit);
        var (many, manyRead) = await PagedReads.LookupAsync(kernel, SalesReadNames.Customer, "customer 59", LookupDefinition.DefaultLimit);

        var option = Assert.Single(found);
        Assert.Equal((Id(puit), "Põhja Puit OÜ"), (option.Id, option.Label));
        Assert.Empty(inside);
        Assert.Equal(LookupDefinition.DefaultLimit, many.Count);
        Assert.All(many, o => Assert.StartsWith("Customer 59", o.Label, StringComparison.Ordinal));
        Assert.True(read <= 20 * PagedReads.Bound(LookupDefinition.DefaultLimit), $"read {read} states");
        Assert.True(manyRead <= 20 * PagedReads.Bound(LookupDefinition.DefaultLimit), $"read {manyRead} states");
    }

    [Fact]
    public async Task L20_the_customer_list_pages_past_5000_customers_by_name()
    {
        // [SCENARIO] L20, L21: 6000 customers (past the old cap, which answered read.too-many-rows): pages of 500, every
        // customer once, each page O(page). ADR 0024 consequence 2: a customer's name is personal data, so the list
        // sorts by the name's 3-letter prefix ignoring case ("CLI" before "CUS", "c" and "C" together), then by id -
        // not by the whole name.
        var customers = Enumerable.Range(0, 6000)
            .Select(i => (Id: Guid.NewGuid(), Name: (i % 3 == 0 ? "c" : "C") + (i % 2 == 0 ? "ustomer" : "lient") + FormattableString.Invariant($" {5999 - i:D4}")))
            .ToArray();
        var kernel = NewKernel(null, [.. customers.Select(c => (Command)NewCustomer(c.Id, name: c.Name))]);

        var rows = await PagedReads.AllAsync<CustomerListRow>(kernel, SalesReadNames.CustomerList, null, QueryDefinition.MaxLimit);

        var expected = customers
            .OrderBy(c => c.Name.Trim().ToUpperInvariant()[..3], StringComparer.Ordinal)
            .ThenBy(c => Id(c.Id), StringComparer.Ordinal)
            .Select(c => (Id(c.Id), c.Name))
            .ToArray();
        Assert.Equal(expected, rows.Select(r => (r.Id, r.Name)).ToArray());
    }

    [Fact]
    public async Task L25_a_renamed_customer_moves_in_the_list_at_once_and_is_listed_once()
    {
        // [SCENARIO] L25: rename "Zeta OÜ" to "Alfa OÜ": the next read lists it first with the new name, never twice.
        var zeta = Guid.NewGuid();
        var kernel = NewKernel(null, NewCustomer(zeta, name: "Zeta OÜ"), NewCustomer(CustomerD, name: "Mets AS"));

        Run(kernel, TestContexts.Default, new UpdateCustomer(Guid.NewGuid(), zeta, Name: "Alfa OÜ"));

        var rows = await PagedReads.AllAsync<CustomerListRow>(kernel, SalesReadNames.CustomerList, null, 1);
        Assert.Equal([(Id(zeta), "Alfa OÜ"), (Id(CustomerD), "Mets AS")], rows.Select(r => (r.Id, r.Name)));
    }

    [Fact]
    public async Task L25_a_credited_invoice_shows_credited_at_its_place_on_the_next_read()
    {
        // [SCENARIO] L25: the row is the invoice's current state, not a copy taken at posting.
        var kernel = NewKernel(null, NewCustomer(), V1Invoice(), new PostSalesInvoice(Guid.NewGuid(), CustomerC, Nov5.AddDays(1), [Line(1m, 10m)]));

        Run(kernel, TestContexts.Default, CreditMemo("SI-1", Nov5.AddDays(2)));

        var rows = await PagedReads.AllAsync<SalesInvoiceListRow>(kernel, SalesReadNames.InvoiceList, null, 1);
        Assert.Equal([("SI-2", "posted"), ("SI-1", "credited")], rows.Select(r => (r.Number, r.Status)));
        var memos = await PagedReads.AllAsync<SalesCreditMemoListRow>(kernel, SalesReadNames.CreditMemoList, new Dictionary<string, string> { ["invoiceNo"] = "SI-1" }, 10);
        Assert.Equal(["SC-1"], memos.Select(m => m.Number));
    }

    [Fact]
    public async Task L28_a_cursor_the_list_did_not_hand_out_is_a_format_error()
    {
        var kernel = NewKernel(null, NewCustomer(), V1Invoice());
        var store = new CountingStateStore(kernel);

        await Assert.ThrowsAsync<FormatException>(() => PagedReads.PageAsync(kernel, store, SalesReadNames.InvoiceList, null, "garbage", 10));
        await Assert.ThrowsAsync<FormatException>(() => PagedReads.PageAsync(kernel, store, SalesReadNames.CustomerList, null, "garbage", 10));
    }

    // ---- L26: property ------------------------------------------------------------------------------------

    private static readonly Guid[] Customers = [CustomerC, CustomerD, new("00000000-0000-4000-8000-00000000c0e1")];
    private static readonly string[] CustomerNames = ["Acme OÜ", "acme oü", "Zeta AS", "Õun OÜ", "Beta"];

    private static readonly Gen<Command> InvoiceGen =
        Gen.Select(Gen.OneOf(Customers), Gen.Int[1, 6], Gen.Int[1, 900], (customer, day, cents) =>
            (Command)new PostSalesInvoice(Guid.NewGuid(), customer, new DateOnly(2026, 11, day), [Line(1m, cents)]));

    private static readonly Gen<Command> CreditGen =
        Gen.Select(Gen.Int[1, 12], Gen.Int[6, 9], (n, day) => (Command)CreditMemo("SI-" + n.ToString(CultureInfo.InvariantCulture), new DateOnly(2026, 11, day)));

    private static readonly Gen<Command> RenameGen =
        Gen.Select(Gen.OneOf(Customers), Gen.OneOf(CustomerNames), (customer, name) => (Command)new UpdateCustomer(Guid.NewGuid(), customer, Name: name));

    private static readonly Gen<(Command[] Commands, int Limit)> Cases =
        Gen.Select(Gen.OneOf(InvoiceGen, InvoiceGen, InvoiceGen, CreditGen, RenameGen).Array[1, 20], Gen.Int[1, 7], (commands, limit) => (commands, limit));

    [Fact]
    public void L26_paging_through_every_sales_list_returns_every_row_once_in_order_and_the_replay_reads_the_same()
    {
        // [SCENARIO] L26, L21, L22: for random invoices on random dates, credit memos and customer renames, every list
        // (and each customer's filtered list) pages through every row once in H12 order with any limit, and the kernel
        // rebuilt from its log pages identically.
        Cases.Sample(sample =>
        {
            var kernel = NewKernel(null, NewCustomer(), NewCustomer(CustomerD, name: "Delta AS"), NewCustomer(Customers[2], name: "Echo OÜ"));
            foreach (var command in sample.Commands)
            {
                _ = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
            }

            var text = ListsText(kernel, sample.Limit);
            var invoices = Rows<SalesInvoiceListRow>(kernel, SalesReadNames.InvoiceList, null, sample.Limit);
            var posted = kernel.Streams().Keys.Where(s => s.Category == SalesStreams.InvoiceCategory).Count();

            Assert.Equal(posted, invoices.Count);
            Assert.Equal(PagedReads.NewestFirst(invoices.Select(r => (r.Number, r.PostingDate))), invoices.Select(r => r.Number).ToArray());
            foreach (var customer in Customers)
            {
                var mine = Rows<SalesInvoiceListRow>(kernel, SalesReadNames.InvoiceList, new Dictionary<string, string> { ["customerId"] = Id(customer) }, sample.Limit);
                Assert.Equal(invoices.Where(r => r.CustomerId == Id(customer)).Select(r => r.Number), mine.Select(r => r.Number));
            }

            var customers = Rows<CustomerListRow>(kernel, SalesReadNames.CustomerList, null, sample.Limit);
            Assert.Equal(
                customers.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Id, StringComparer.Ordinal).Select(c => c.Id),
                customers.Select(c => c.Id));
            Assert.Equal(3, customers.Count);

            Assert.Equal(text, ListsText(kernel.Replay(), sample.Limit));
        }, iter: 60);
    }

    private static List<TRow> Rows<TRow>(InMemoryKernel kernel, string query, IReadOnlyDictionary<string, string>? filters, int limit) =>
        PagedReads.AllAsync<TRow>(kernel, query, filters, limit).GetAwaiter().GetResult();

    private static string ListsText(InMemoryKernel kernel, int limit) => string.Join(
        '\n',
        Json(Rows<SalesInvoiceListRow>(kernel, SalesReadNames.InvoiceList, null, limit)),
        Json(Rows<SalesCreditMemoListRow>(kernel, SalesReadNames.CreditMemoList, null, limit)),
        // Balances come from the ledger, which InMemoryKernel.Replay does not carry; the rows and their order are compared.
        Json(Rows<CustomerListRow>(kernel, SalesReadNames.CustomerList, null, limit).Select(r => r with { Balance = 0m })));
}
