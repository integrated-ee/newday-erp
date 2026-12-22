using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Sales.Tests.CustomFieldTestData;
using static NewDay.Modules.Sales.Tests.InvoiceDrafts.DraftKit;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests.InvoiceDrafts;

/// <summary>
/// docs/specs/sales-invoice-drafts.md section "Reads" and DR50–DR52 (#350): the record <c>sales-invoice-draft</c>, read as
/// the API writes it, and the list <c>sales.invoice-draft-list</c> of open drafts.
/// </summary>
public sealed class InvoiceDraftReadTests
{
    private static readonly Guid F = new("00000000-0000-4000-8000-0000003500f1");

    /// <summary>D saved on 19 Dec, E on 20 Dec, F on 21 Dec.</summary>
    private static InMemoryKernel ThreeDays()
    {
        var clock = Clock();
        clock.Now = clock.Now.AddDays(-2);
        var kernel = DraftBooks(clock);
        foreach (var draft in new[] { D, E, F })
        {
            Ok(kernel, SaveX(draft));
            clock.Now = clock.Now.AddDays(1);
        }

        return kernel;
    }

    [Fact]
    public async Task DR50_the_list_shows_open_drafts_newest_first_and_no_invoice()
    {
        // [SCENARIO] DR50.
        var kernel = ThreeDays();
        Ok(kernel, Discard(E));
        Ok(kernel, V1Invoice());

        Assert.Equal([F, D], await ListedAsync(kernel));
        var invoices = await PagedReads.AllAsync<SalesInvoiceListRow>(kernel, SalesReadNames.InvoiceList, null, 50);
        Assert.Equal(["SI-1"], invoices.Select(i => i.Number));
    }

    [Fact]
    public async Task DR50_drafts_of_one_day_are_ordered_by_id_and_pages_repeat_none()
    {
        // [SCENARIO] section "Reads": ties by id; a page of 1 at a time gives the same rows as one page.
        var ids = Enumerable.Range(0, 7).Select(_ => Id()).ToArray();
        var kernel = DraftBooks([.. ids.Select(id => (Command)SaveX(id))]);

        var all = await ListedAsync(kernel);
        var paged = await ListedAsync(kernel, new QueryRequest(new Dictionary<string, string>(), null, 1));

        Assert.Equal(all, paged);
        var byId = ids.OrderBy(i => i.ToString("D"), StringComparer.Ordinal).ToArray();
        Assert.True(all.SequenceEqual(byId) || all.SequenceEqual(byId.Reverse()), "Drafts of one day must be ordered by id.");
    }

    [Fact]
    public async Task DR50_a_row_shows_the_stored_name_dates_currency_and_net()
    {
        // [SCENARIO] section "Reads": the row's currency is never empty.
        var kernel = DraftBooks(CreateUsd(), SaveD() with { Reference = "PO 7", PostingDate = new DateOnly(2026, 12, 31) }, SaveX(E, C2) with { Currency = Usd });

        var rows = (await ListAsync(kernel)).ToDictionary(r => Guid.Parse(Text(r["id"])!));

        var d = rows[D];
        Assert.Equal((C1.ToString("D"), NameOne, "2026-12-21", "2026-12-31", "PO 7", Eur, 350.00m), (Text(d["customerId"]), Text(d["customerName"]), Text(d["savedOn"]), Text(d["postingDate"]), Text(d["reference"]), Text(d["currency"]), Dec(d["net"])));
        var e = rows[E];
        Assert.Equal((NameTwo, null, null, Usd), (Text(e["customerName"]), Text(e["postingDate"]), Text(e["reference"]), Text(e["currency"])));
    }

    [Fact]
    public async Task DR50_a_draft_saved_again_moves_to_its_new_day_and_is_listed_once()
    {
        // [SCENARIO] section "Reads": newest first follows the last save.
        var kernel = ThreeDays();

        Ok(kernel, Resave(D, 1, first: 4m)); // 22 Dec

        Assert.Equal([D, F, E], await ListedAsync(kernel));
    }

    [Fact]
    public async Task DR51_the_list_filters_by_customer_and_searches_name_and_reference()
    {
        // [SCENARIO] DR51.
        var kernel = DraftBooks(SaveD() with { Reference = "PO 7" }, SaveX(E, C2));
        QueryRequest Search(string q) => new(new Dictionary<string, string>(), null, 50) { Search = q };

        Assert.Equal([D], await ListedAsync(kernel, new QueryRequest(new Dictionary<string, string> { ["customerId"] = C1.ToString("D") }, null, 50)));
        Assert.Equal([D], await ListedAsync(kernel, Search("PO 7")));
        Assert.Equal([E], await ListedAsync(kernel, Search("two")));
        Assert.Empty(await ListedAsync(kernel, Search("nothing like it")));
    }

    [Theory]
    [InlineData("customerName")]
    [InlineData("savedOn")]
    public async Task The_list_sorts_both_ways_by_name_and_by_saving_date(string field)
    {
        // [SCENARIO] section "Reads": customerName and savedOn are sortable; a descending sort is the exact reverse. The two
        // names share their first three letters, so D and E differ by name only under another customer.
        var clock = Clock();
        var alpha = Id();
        var kernel = DraftBooks(clock, NewCustomer(alpha, name: "Alpha Customer"), SaveX(E, alpha));
        clock.Now = clock.Now.AddDays(1);
        Ok(kernel, SaveD());
        QueryRequest By(bool descending) => new(new Dictionary<string, string>(), null, 50) { Sort = new QuerySort(field, descending) };

        Assert.Equal([E, D], await ListedAsync(kernel, By(false)));
        Assert.Equal([D, E], await ListedAsync(kernel, By(true)));
    }

    [Fact]
    public async Task DR52_the_record_shows_the_content_the_amounts_and_no_tax()
    {
        // [SCENARIO] DR52.
        var kernel = DraftBooks(SaveD());

        var (record, version) = await RecordAsync(kernel, D);

        Assert.Equal((1L, D.ToString("D"), "draft", "2026-12-21"), (version, Text(record["id"]), Text(record["status"]), Text(record["savedOn"])));
        Assert.Equal((C1.ToString("D"), NameOne), (RefId(record["customer"]), Text(record["customer"]!["label"])));
        Assert.Equal((null, Eur, 350.00m, null), (Text(record["currency"]), Text(record["netCurrency"]), Dec(record["net"]), record["invoiceNo"]));
        var lines = record["lines"]!.AsArray().Select(l => l!.AsObject()).ToArray();
        Assert.Equal(
            [("Consulting", 3m, 100.00m, 300.00m), ("Travel", 1m, 50.00m, 50.00m)],
            lines.Select(l => (Text(l["description"])!, Dec(l["quantity"])!.Value, Dec(l["unitPrice"])!.Value, Dec(l["amount"])!.Value)));

        string[] never = ["tax", "taxAmount", "taxRate", "vat", "vatDate", "total", "totalAccounting", "exchangeRate"];
        Assert.DoesNotContain(record.Select(p => p.Key).Concat(lines.SelectMany(l => l.Select(p => p.Key))), k => never.Contains(k));
    }

    [Fact]
    public async Task DR52_a_line_has_an_amount_only_when_quantity_and_price_are_given()
    {
        // [SCENARIO] section "Reads": amount is null, not 0, on an unfinished line.
        var kernel = DraftBooks(new SaveSalesInvoiceDraft(D, C1, [new("Consulting"), new(Quantity: 2m), new(UnitPrice: 5m), new(Quantity: 3m, UnitPrice: 0.335m)]));

        var (record, _) = await RecordAsync(kernel, D);

        Assert.Equal([null, null, null, 1.01m], record["lines"]!.AsArray().Select(l => Dec(l!["amount"])));
        Assert.Equal(1.01m, Dec(record["net"]));
    }

    [Fact]
    public async Task A_draft_is_read_only_in_its_own_company()
    {
        // [SCENARIO] section "Reads" with DR14: another company's draft is no record and no row.
        var kernel = DraftBooks(SaveD());
        var other = new CompanyId(new Guid("00000000-0000-0000-0000-0000000350c2"));

        Assert.Null(await FindRecordAsync(Scope(kernel, other), kernel.Catalog, D));
        Assert.Empty(await ListAsync(Scope(kernel, other), kernel.Catalog));
        Assert.Null(await FindRecordAsync(Scope(kernel), kernel.Catalog, Id()));
        Assert.NotNull(await FindRecordAsync(Scope(kernel), kernel.Catalog, D));
    }

    [Fact]
    public async Task A_page_of_the_list_reads_only_the_page()
    {
        // [SCENARIO] docs/specs/paged-read-models.md L20 for the new list: 300 drafts, a page of 20.
        var kernel = DraftBooks([.. Enumerable.Range(0, 300).Select(_ => (Command)SaveX(Id()))]);
        var store = new CountingStateStore(kernel);

        var page = await PagedReads.PageAsync(kernel, store, SalesReadNames.InvoiceDraftList, null, null, 20);

        Assert.Equal(20, page.Rows.Count);
        Assert.NotNull(page.Next);
        Assert.True(store.StatesRead <= PagedReads.Bound(20), $"read {store.StatesRead} states");
    }

    [Fact]
    public async Task DR107_what_the_record_returns_can_be_sent_back_as_it_is()
    {
        // [SCENARIO] decision 17, DR107 on one unfinished draft: no currency, a half-filled line, a blocked customer.
        var kernel = DraftBooks(new SaveSalesInvoiceDraft(D, C1, [new("Consulting", 3m), new()], Reference: "PO 7"), new UpdateCustomer(Id(), C1, Blocked: true));
        var (record, version) = await RecordAsync(kernel, D);

        Assert.Empty(Ok(kernel, SaveBack(record, version)).Events);
        AssertOpen(kernel, D, net: 0m);
    }

    [Fact]
    public async Task The_history_shows_every_save()
    {
        // [SCENARIO] section "Reads": the history keeps the draft as it was saved, and the posting.
        var kernel = DraftBooks(SaveD(), Resave(D, 1, first: 4m), PostX(D, 2, first: 5m));

        var history = await kernel.Explainer().GetHistoryAsync(TestContexts.Default, new HistoryRequest(Stream(D)), Ct);

        Assert.Equal(3, history.Version);
        Assert.Equal(["sales.save-invoice-draft", "sales.save-invoice-draft", "sales.post-invoice"], history.Changes.OrderBy(c => c.ToVersion).Select(c => c.CommandName));
        Assert.Equal([350.00m, 450.00m], EventsOf(kernel, D).OfType<SalesInvoiceDraftSaved>().Select(s => s.Net));
        Assert.Equal(550.00m, Assert.Single(Invoices(kernel)).Net);
    }
}
