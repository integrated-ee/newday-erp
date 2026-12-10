using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Sales;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// ADR 0008 items 3-6 end to end on the real host with identity and the PostgreSQL kernel: the companies,
/// records, lists, lookups, queue and views the web app reads, and every refusal. One seeded database for the
/// class (<see cref="SeededReadHost"/>); no test writes. Needs Docker.
/// </summary>
public sealed class ReadSurfaceTests(SeededReadHost fixture) : IClassFixture<SeededReadHost>
{
    private static readonly string AcmeId = SeededReadHost.AcmeId.ToString("D");
    private static readonly string BravoId = SeededReadHost.BravoId.ToString("D");
    private static readonly string CharlieId = SeededReadHost.CharlieId.ToString("D");
    private static readonly string AuroraId = SeededReadHost.Aurora.ToString("D");

    private IdentityTestHost Host => fixture.Host;

    private Task<JsonNode> AccountantGetAsync(string path) => OkAsync(Host, path, fixture.Accountant, DemoId);

    // ---- access ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData(ReadPaths.Companies)]
    [InlineData(ReadPaths.Views)]
    [InlineData(ReadPaths.Queue)]
    [InlineData("/records/sales-invoice/SI-1")]
    [InlineData("/queries/customer.list")]
    [InlineData("/lookup/customer")]
    public async Task Without_a_token_every_read_is_401(string path)
    {
        // [SCENARIO] ADR 0008 item 5: the read surface is in the authenticated contract group. Customer lists and
        // invoices are business data; nothing is readable anonymously.
        using var response = await GetAsync(Host, path, token: null, company: DemoId);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData(ReadPaths.Queue)]
    [InlineData("/records/sales-invoice/SI-1")]
    [InlineData("/queries/customer.list")]
    [InlineData("/lookup/customer")]
    public async Task A_caller_with_several_companies_must_name_one(string path)
    {
        // [SCENARIO] ADR 0008 item 5 / #119: the admin's role is tenant-wide, so no company can be assumed; reading
        // without X-Company-Id is 400 auth.company-required rather than showing books the person did not choose.
        var error = await RefusedAsync(Host, path, fixture.Admin, company: null, HttpStatusCode.BadRequest);

        Assert.Equal(AccessErrorCodes.CompanyRequired, error.Code);
    }

    [Theory]
    [InlineData(ReadPaths.Queue)]
    [InlineData("/records/sales-invoice/SI-1")]
    [InlineData("/queries/sales.invoice-list")]
    [InlineData("/lookup/sales-invoice")]
    public async Task Naming_a_company_without_a_role_there_is_403(string path)
    {
        // [SCENARIO] #119 item 4: the header chooses among the caller's companies; it must not open Aurora AS, where
        // the accountant has no role, even though Aurora has an SI-1 of its own.
        var error = await RefusedAsync(Host, path, fixture.Accountant, AuroraId, HttpStatusCode.Forbidden);

        Assert.Equal(AccessErrorCodes.NotPermitted, error.Code);
    }

    // ---- companies, queue, views ------------------------------------------------------------------------

    [Fact]
    public async Task The_accountant_lists_only_the_demo_company()
    {
        // [SCENARIO] ADR 0008 item 5: /companies lists the companies the caller may work in. The accountant's only
        // role is in Demo OÜ, so Aurora AS - which exists in the same tenant - is not listed. No header is needed:
        // this is how the web app learns which header to send.
        var companies = await OkAsync(Host, ReadPaths.Companies, fixture.Accountant);

        var demo = Obj(Assert.Single(Arr(companies)));
        Assert.Equal(DemoId, Str(demo["id"]));
        Assert.Equal("Demo OÜ", Str(demo["name"]));
        Assert.Equal("12345678", Str(demo["registrationNumber"]));
        Assert.Equal("EUR", Str(demo["baseCurrency"]));
        Assert.Equal("EE", Str(demo["country"]));
    }

    [Fact]
    public async Task The_admin_lists_every_company_of_the_kernel_by_name()
    {
        // [SCENARIO] ADR 0008 item 5: an all-companies role lists every company that exists, sorted by name -
        // Aurora AS (created second) before Demo OÜ.
        var companies = await OkAsync(Host, ReadPaths.Companies, fixture.Admin);

        Assert.Equal(["Aurora AS", "Demo OÜ"], Column(companies, "name"));
        Assert.Equal([AuroraId, DemoId], Column(companies, "id"));
    }

    [Fact]
    public async Task The_queue_is_empty_until_approvals_land()
    {
        // [SCENARIO] ADR 0008 item 5: /queue answers an empty list (not 404), so the home page renders.
        var queue = await AccountantGetAsync(ReadPaths.Queue);

        Assert.Empty(Arr(queue));
    }

    [Fact]
    public async Task The_sales_views_are_served_as_json_objects_with_ids()
    {
        // [SCENARIO] ADR 0008 item 6: the designed sales invoice and credit memo forms and the customer and invoice
        // lists come from the server, not the web app's mock.
        var views = Arr(await OkAsync(Host, ReadPaths.Views, fixture.Accountant));

        Assert.All(views, v => Assert.False(string.IsNullOrEmpty(Str(Obj(v)["id"])), "Every view needs a string id."));
        var invoiceForm = Find(views, "id", "sales.invoice");
        Assert.Equal(("form", "sales.post-invoice"), (Str(invoiceForm["kind"]), Str(invoiceForm["command"])));
        var creditForm = Find(views, "id", "sales.credit-memo");
        Assert.Equal(("form", "sales.post-credit-memo"), (Str(creditForm["kind"]), Str(creditForm["command"])));
        var customers = Find(views, "id", "customer.list");
        Assert.Equal(("grid", "customer.list"), (Str(customers["kind"]), Str(customers["query"])));
        Assert.Equal("grid", Str(Find(views, "id", "sales.invoice-list")["kind"]));
    }

    // ---- records --------------------------------------------------------------------------------------

    [Fact]
    public async Task V1_the_invoice_record_shows_the_posted_invoice()
    {
        // [SCENARIO] Spec V1 read back: SI-1 to Acme OÜ, 350.00 net + 84.00 VAT = 434.00, posted 5 Nov, due 14 days
        // later. Amounts are JSON numbers that keep their scale ("434.00"), so the UI shows what was posted, dates
        // are ISO, the customer is a reference { id, label }. The stream is the invoice's (its history), version 1.
        var record = Obj(await AccountantGetAsync("/records/sales-invoice/SI-1"));
        var values = Obj(record["values"]);

        Assert.Equal("SI-1", Str(record["id"]));
        Assert.Equal(SalesReadNames.Invoice, Str(record["entity"]));
        Assert.Equal(SalesStreams.Invoice(new(Demo), "SI-1").ToString(), Str(record["stream"]));
        Assert.Equal(1L, record["version"]!.GetValue<long>());

        Assert.Equal("SI-1", Str(values["number"]));
        Assert.Equal("posted", Str(values["status"]));
        Assert.Null(values["creditMemoNo"]);
        Assert.Equal(AcmeId, Str(Obj(values["customer"])["id"]));
        Assert.Equal("Acme OÜ", Str(Obj(values["customer"])["label"]));
        Assert.Equal("2026-11-05", Str(values["postingDate"]));
        Assert.Equal("2026-11-19", Str(values["dueDate"]));
        Assert.Equal("EUR", Str(values["currency"]));
        Assert.Equal("350.00", Raw(values["net"]));
        Assert.Equal("84.00", Raw(values["tax"]));
        Assert.Equal("434.00", Raw(values["total"]));
        Assert.Equal(434.00m, Dec(values["totalAccounting"]));

        var lines = Arr(values["lines"]);
        Assert.Equal(["Consulting", "Travel"], Column(lines, "description"));
        Assert.Equal([300.00m, 50.00m], lines.Select(l => Dec(Obj(l)["amount"])).ToArray());
        Assert.Equal(["STANDARD", "STANDARD"], Column(lines, "taxCategory"));
        Assert.Equal([24m, 24m], lines.Select(l => Dec(Obj(l)["taxRate"])).ToArray());
    }

    [Fact]
    public async Task V4_a_credited_invoice_shows_its_status_and_credit_memo_and_the_credit_memo_links_back()
    {
        // [SCENARIO] Spec V4 read back: SC-2 credited SI-2, so SI-2's status is "credited" with credit memo SC-2 (the
        // Credit action is offered only while "posted"). SC-2 references the invoice and the customer it credits.
        var invoice = Obj(Obj(await AccountantGetAsync("/records/sales-invoice/SI-2"))["values"]);
        var memo = Obj(await AccountantGetAsync("/records/sales-credit-memo/SC-2"));
        var memoValues = Obj(memo["values"]);

        Assert.Equal(("credited", "SC-2"), (Str(invoice["status"]), Str(invoice["creditMemoNo"])));
        Assert.Equal(SalesStreams.CreditMemo(new(Demo), "SC-2").ToString(), Str(memo["stream"]));
        Assert.Equal("SC-2", Str(memoValues["number"]));
        Assert.Equal("SI-2", Str(Obj(memoValues["invoice"])["id"]));
        Assert.Equal(BravoId, Str(Obj(memoValues["customer"])["id"]));
        Assert.Equal("bravo Ehitus AS", Str(Obj(memoValues["customer"])["label"]));
        Assert.Equal("2026-11-06", Str(memoValues["postingDate"]));
        Assert.Equal(12.40m, Dec(memoValues["total"]));
    }

    [Fact]
    public async Task The_customer_record_shows_its_card_and_its_ledger_balance()
    {
        // [SCENARIO] ADR 0008 item 4: a customer's balance on its record is the ledger's (what its explain panel
        // lists): Acme owes SI-1's 434.00. bravo's only invoice was credited, so it owes 0.00.
        var acme = Obj(await AccountantGetAsync("/records/customer/" + AcmeId));
        var values = Obj(acme["values"]);
        var bravo = Obj(Obj(await AccountantGetAsync("/records/customer/" + BravoId))["values"]);

        Assert.Equal(AcmeId, Str(acme["id"]));
        Assert.Equal(SalesStreams.Customer(new(Demo), SeededReadHost.AcmeId).ToString(), Str(acme["stream"]));
        Assert.Equal(1L, acme["version"]!.GetValue<long>());
        Assert.Equal("Acme OÜ", Str(values["name"]));
        Assert.Equal("10000001", Str(values["registrationNumber"]));
        Assert.Equal("EE110000001", Str(values["vatNumber"]));
        Assert.Equal("DOMESTIC", Str(values["postingGroup"]));
        Assert.Equal(14, values["paymentTermsDays"]!.GetValue<int>());
        Assert.Equal(434.00m, Dec(values["balance"]));
        Assert.Equal(0m, Dec(bravo["balance"]));
    }

    [Fact]
    public async Task The_company_prefixed_stream_key_opens_the_same_record()
    {
        // [SCENARIO] ADR 0008 item 5: explain's event streams carry "{company}:SI-1"; following such a link must
        // open the invoice as if its number had been given.
        var record = Obj(await AccountantGetAsync($"/records/sales-invoice/{DemoId}:SI-1"));

        Assert.Equal("SI-1", Str(Obj(record["values"])["number"]));
        Assert.Equal("434.00", Raw(Obj(record["values"])["total"]));
    }

    [Theory]
    [InlineData("/records/sales-invoice/SI-999")]
    [InlineData("/records/sales-credit-memo/SC-99")]
    [InlineData("/records/customer/00000000-0000-4000-8000-0000000000ff")]
    [InlineData("/records/customer/not-a-customer-id")]
    [InlineData("/records/no-such-entity/1")]
    public async Task A_missing_record_or_unknown_entity_is_404(string path)
    {
        // [SCENARIO] ADR 0008 item 5: 404 record.not-found for a missing record or an unknown entity - including
        // an id that cannot even be a customer id, which must not surface as a 500.
        var error = await RefusedAsync(Host, path, fixture.Accountant, DemoId, HttpStatusCode.NotFound);

        Assert.Equal(ContractErrorCodes.RecordNotFound, error.Code);
    }

    [Fact]
    public async Task Another_companys_records_are_404_even_by_their_exact_key()
    {
        // [SCENARIO] ADR 0008 item 5: Aurora AS has an SI-1 and a customer too. In the demo company, Aurora's
        // prefixed key and Aurora's customer id are "not found" - never Aurora's data, and not a 403 that would
        // confirm the record exists.
        foreach (var path in new[] { $"/records/sales-invoice/{AuroraId}:SI-1", "/records/customer/" + SeededReadHost.AuroraCustomerId.ToString("D") })
        {
            var error = await RefusedAsync(Host, path, fixture.Accountant, DemoId, HttpStatusCode.NotFound);
            Assert.Equal(ContractErrorCodes.RecordNotFound, error.Code);
        }
    }

    [Fact]
    public async Task The_company_header_chooses_whose_SI_1_is_read()
    {
        // [SCENARIO] Numbers repeat across companies. The admin reading SI-1 with X-Company-Id Aurora sees Aurora's
        // 1238.76 invoice; with the demo company, the demo's 434.00 one. A read must use the caller's company only.
        var aurora = Obj(Obj(await OkAsync(Host, "/records/sales-invoice/SI-1", fixture.Admin, AuroraId))["values"]);
        var demo = Obj(Obj(await OkAsync(Host, "/records/sales-invoice/SI-1", fixture.Admin, DemoId))["values"]);

        Assert.Equal((1238.76m, "Aurora Klient OÜ"), (Dec(aurora["total"]), Str(Obj(aurora["customer"])["label"])));
        Assert.Equal((434.00m, "Acme OÜ"), (Dec(demo["total"]), Str(Obj(demo["customer"])["label"])));
    }

    // ---- queries --------------------------------------------------------------------------------------

    [Fact]
    public async Task The_customer_list_is_sorted_by_name_ignoring_case_with_balances_from_the_read_model()
    {
        // [SCENARIO] ADR 0008 items 4 and 6: customers by name, case-insensitive ("bravo" between Acme and Charlie,
        // not last as ordinal order would put it). Balances are receivables less credit memos: Acme 434.00, bravo
        // 0.00 (credited), Charlie 8 x 12.40 - 12.40 = 86.80, Delta 12.40. Aurora's customer is not listed.
        var rows = await AccountantGetAsync("/queries/customer.list");

        Assert.Equal(["Acme OÜ", "bravo Ehitus AS", "Charlie Kala OÜ", "Delta Puit OÜ"], Column(rows, "name"));
        Assert.Equal([434.00m, 0m, 86.80m, 12.40m], Arr(rows).Select(r => Dec(Obj(r)["balance"])).ToArray());
        var acme = Obj(Arr(rows)[0]);
        Assert.Equal(AcmeId, Str(acme["id"]));
        Assert.Equal("10000001", Str(acme["registrationNumber"]));
        Assert.Equal("DOMESTIC", Str(acme["postingGroup"]));
        Assert.Equal(14, acme["paymentTermsDays"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_list_pages_with_a_cursor_in_the_next_after_header()
    {
        // [SCENARIO] ADR 0008 item 5: limit caps a page; X-Next-After carries the cursor while more rows follow and
        // is absent on the last page. Two pages of two give the four customers once each, in list order.
        using var first = await GetAsync(Host, "/queries/customer.list?limit=2", fixture.Accountant, DemoId);
        var firstRows = await OkBodyAsync(first, "customer.list page 1");
        Assert.True(first.Headers.TryGetValues(ReadPaths.NextPageHeader, out var cursors), "A page with more rows after it must carry X-Next-After.");
        var cursor = Assert.Single(cursors);

        using var second = await GetAsync(Host, "/queries/customer.list?limit=2&after=" + Uri.EscapeDataString(cursor), fixture.Accountant, DemoId);
        var secondRows = await OkBodyAsync(second, "customer.list page 2");

        Assert.Equal(["Acme OÜ", "bravo Ehitus AS"], Column(firstRows, "name"));
        Assert.Equal(["Charlie Kala OÜ", "Delta Puit OÜ"], Column(secondRows, "name"));
        Assert.False(second.Headers.Contains(ReadPaths.NextPageHeader), "The last page must not carry X-Next-After.");
    }

    [Fact]
    public async Task The_invoice_list_is_newest_first_by_posting_date_then_number_in_number_order()
    {
        // [SCENARIO] slice-1-hardening H12 (#232; was ascending, ADR 0008 item 6): on 5 Nov the numbers run SI-10,
        // SI-9, ..., SI-1 - SI-10 before SI-9, which a plain text sort would reverse; SI-11 is back-dated to 1 Oct, so
        // it comes last. Credited invoices show status "credited". Aurora's SI-1 is not in the demo company's list.
        var rows = await AccountantGetAsync("/queries/sales.invoice-list");

        Assert.Equal(["SI-10", "SI-9", "SI-8", "SI-7", "SI-6", "SI-5", "SI-4", "SI-3", "SI-2", "SI-1", "SI-11"], Column(rows, "number"));
        Assert.Equal(Column(rows, "number"), Column(rows, "id"));
        var si1 = Find(rows, "number", "SI-1");
        Assert.Equal((AcmeId, "Acme OÜ", "2026-11-05", "2026-11-19", "EUR", "posted"),
            (Str(si1["customerId"]), Str(si1["customerName"]), Str(si1["postingDate"]), Str(si1["dueDate"]), Str(si1["currency"]), Str(si1["status"])));
        Assert.Equal("434.00", Raw(si1["total"]));
        Assert.Equal(["credited", "credited"], new[] { Str(Find(rows, "number", "SI-2")["status"]), Str(Find(rows, "number", "SI-3")["status"]) });
    }

    [Fact]
    public async Task The_invoice_list_filters_by_customer()
    {
        // [SCENARIO] A customer's record lists its invoices through sales.invoice-list?customerId=: only Charlie's
        // eight, still in list order (newest first, slice-1-hardening H12); a customer without invoices has none.
        var charlie = await AccountantGetAsync("/queries/sales.invoice-list?customerId=" + CharlieId);
        var nobody = await AccountantGetAsync("/queries/sales.invoice-list?customerId=" + Guid.NewGuid().ToString("D"));

        Assert.Equal(["SI-10", "SI-9", "SI-8", "SI-7", "SI-6", "SI-5", "SI-4", "SI-3"], Column(charlie, "number"));
        Assert.Empty(Arr(nobody));
    }

    [Fact]
    public async Task The_credit_memo_list_filters_by_invoice_and_by_customer()
    {
        // [SCENARIO] An invoice's record lists its credit memos (filter invoiceNo); a customer's record lists its
        // credit memos (filter customerId). SC-1 credits Charlie's SI-3, SC-2 bravo's SI-2, both on 6 Nov, so the
        // higher number comes first (newest first, slice-1-hardening H12).
        var all = await AccountantGetAsync("/queries/sales.credit-memo-list");
        var ofSi2 = await AccountantGetAsync("/queries/sales.credit-memo-list?invoiceNo=SI-2");
        var ofCharlie = await AccountantGetAsync("/queries/sales.credit-memo-list?customerId=" + CharlieId);

        Assert.Equal(["SC-2", "SC-1"], Column(all, "number"));
        var sc2 = Obj(Assert.Single(Arr(ofSi2)));
        Assert.Equal(("SC-2", "SI-2", BravoId, "bravo Ehitus AS"), (Str(sc2["number"]), Str(sc2["invoiceNo"]), Str(sc2["customerId"]), Str(sc2["customerName"])));
        Assert.Equal(12.40m, Dec(sc2["total"]));
        Assert.Equal(["SC-1"], Column(ofCharlie, "number"));
    }

    [Theory]
    [InlineData("/queries/customer.list?customerId=x", "customerId")]
    [InlineData("/queries/sales.invoice-list?invoiceNo=SI-1", "invoiceNo")]
    [InlineData("/queries/sales.credit-memo-list?status=posted", "status")]
    public async Task A_parameter_that_is_not_a_filter_of_the_query_is_refused_naming_it(string path, string parameter)
    {
        // [SCENARIO] ADR 0008 item 5: an unknown filter is 400 query.unknown-filter with field = the parameter, so an
        // agent sees its mistake instead of getting an unfiltered list it would take as filtered.
        var error = await RefusedAsync(Host, path, fixture.Accountant, DemoId, HttpStatusCode.BadRequest);

        Assert.Equal((ContractErrorCodes.QueryUnknownFilter, parameter), (error.Code, error.Field));
    }

    [Theory]
    [InlineData("/queries/customer.list?limit=0")]
    [InlineData("/queries/customer.list?limit=501")]
    [InlineData("/queries/customer.list?limit=ten")]
    [InlineData("/queries/customer.list?after=not-a-cursor-of-this-query")]
    public async Task A_bad_limit_or_cursor_is_refused_as_invalid_paging(string path)
    {
        // [SCENARIO] ADR 0008 item 5: limit is 1..500 (default 100) and after must be a cursor this query made;
        // anything else is 400 query.invalid-paging, not a silently clamped or restarted list.
        var error = await RefusedAsync(Host, path, fixture.Accountant, DemoId, HttpStatusCode.BadRequest);

        Assert.Equal(ContractErrorCodes.QueryInvalidPaging, error.Code);
    }

    [Theory]
    [InlineData("/queries/no-such.query")]
    [InlineData("/queries/company.list")]
    public async Task An_unknown_query_or_the_tenant_wide_company_list_is_404(string path)
    {
        // [SCENARIO] ADR 0008 item 5: company.list is tenant-wide and served only by /companies (which filters by the
        // caller's roles); through /queries it would list companies the caller may not see, so it does not exist there.
        var error = await RefusedAsync(Host, path, fixture.Accountant, DemoId, HttpStatusCode.NotFound);

        Assert.Equal(ContractErrorCodes.QueryNotFound, error.Code);
    }

    // ---- lookups --------------------------------------------------------------------------------------

    [Fact]
    public async Task The_customer_lookup_matches_name_registration_number_or_id_ignoring_case()
    {
        // [SCENARIO] ADR 0008 item 5 as amended by paged-read-models decision 2 (L24) and slice-4/parties decision 8:
        // options are { id: customer id, label: name, detail: customer number · registration number }; the search text matches an id prefix or a word start of the
        // label or detail, case-insensitively. The four seeded ids share "…-00000000c0" and differ only at the end, so
        // that prefix finds all four and the whole id only Acme; a fragment from inside the id ("c0c1", or the last 12
        // characters the old "contains" rule matched) finds nothing. Aurora's customer is never offered.
        var all = await AccountantGetAsync("/lookup/customer");
        var byName = await AccountantGetAsync("/lookup/customer?q=PUIT");
        var byRegistration = await AccountantGetAsync("/lookup/customer?q=10000003");
        var byIdPrefix = await AccountantGetAsync("/lookup/customer?q=" + AcmeId[..34].ToUpperInvariant());
        var byId = await AccountantGetAsync("/lookup/customer?q=" + AcmeId.ToUpperInvariant());
        var insideId = await AccountantGetAsync("/lookup/customer?q=c0c1");
        var idTail = await AccountantGetAsync("/lookup/customer?q=" + AcmeId[^12..].ToUpperInvariant());
        var otherCompany = await AccountantGetAsync("/lookup/customer?q=Aurora");
        var limited = await AccountantGetAsync("/lookup/customer?limit=2");

        Assert.Equal(new[] { "Acme OÜ", "Charlie Kala OÜ", "Delta Puit OÜ", "bravo Ehitus AS" }, Column(all, "label").Order(StringComparer.Ordinal));
        var acme = Find(all, "id", AcmeId);
        Assert.Equal(("Acme OÜ", "C-0001 · 10000001"), (Str(acme["label"]), Str(acme["detail"]))); // the number first (spec slice-4/parties decision 8, P47)
        Assert.Equal(["Delta Puit OÜ"], Column(byName, "label"));
        Assert.Equal(["Charlie Kala OÜ"], Column(byRegistration, "label"));
        Assert.Equal(
            new[] { SeededReadHost.AcmeId, SeededReadHost.BravoId, SeededReadHost.CharlieId, SeededReadHost.DeltaId }.Select(g => g.ToString("D")).Order(StringComparer.Ordinal),
            Column(byIdPrefix, "id").Order(StringComparer.Ordinal));
        Assert.Equal([AcmeId], Column(byId, "id"));
        Assert.Empty(Arr(insideId));
        Assert.Empty(Arr(idTail));
        Assert.Empty(Arr(otherCompany));
        Assert.Equal(2, Arr(limited).Count);
    }

    [Fact]
    public async Task The_invoice_lookup_offers_numbers_with_customer_date_and_total_as_detail()
    {
        // [SCENARIO] sales.post-credit-memo's invoiceNo looks up sales-invoice: id = label = number; ui-polish U11:
        // detail = "{customer} · {posting date} · {total} {currency}". "SI-1" is a prefix match, so SI-1, SI-10 and
        // SI-11 are offered and SI-2 is not. SI-11 (1 x 10.00 + 24% VAT, back-dated to 1 Oct) shows its own date.
        var options = await AccountantGetAsync("/lookup/sales-invoice?q=si-1");

        Assert.Equal(new[] { "SI-1", "SI-10", "SI-11" }, Column(options, "id").Order(StringComparer.Ordinal));
        Assert.All(Arr(options), o => Assert.Equal(Str(Obj(o)["id"]), Str(Obj(o)["label"])));
        Assert.Equal("Acme OÜ · 2026-11-05 · 434.00 EUR", Str(Find(options, "id", "SI-1")["detail"]));
        Assert.Equal("Delta Puit OÜ · 2026-10-01 · 12.40 EUR", Str(Find(options, "id", "SI-11")["detail"]));
    }

    [Fact]
    public async Task The_setup_lookups_offer_the_packs_codes()
    {
        // [SCENARIO] ADR 0008 item 6 / #194 item 5: the codes a command field references are picked from lookups,
        // not typed. Posting groups are the Estonian pack's three with their descriptions; tax categories carry their
        // name as detail; product groups are those of the general posting setup.
        var groups = Arr(await AccountantGetAsync("/lookup/customer-posting-group"));
        var standard = await AccountantGetAsync("/lookup/tax-category?q=standard");
        var taxCategories = await AccountantGetAsync("/lookup/tax-category");
        var productGroups = await AccountantGetAsync("/lookup/product-posting-group");

        Assert.Equal(
            new (string?, string?, string?)[] { ("DOMESTIC", "DOMESTIC", "Kodumaised kliendid"), ("EU", "EU", "Kliendid teistes EL-i liikmesriikides"), ("FOREIGN", "FOREIGN", "Kliendid väljaspool EL-i") },
            groups.Select(g => (Str(Obj(g)["id"]), Str(Obj(g)["label"]), Str(Obj(g)["detail"]))).ToArray());
        var std = Obj(Assert.Single(Arr(standard)));
        Assert.Equal(("STANDARD", "STANDARD", "Standardmäär"), (Str(std["id"]), Str(std["label"]), Str(std["detail"])));
        Assert.Contains("REDUCED-9", Column(taxCategories, "id"));
        Assert.Contains("EXEMPT", Column(taxCategories, "id"));
        Assert.Equal(new[] { "GOODS", "SERVICES" }, Column(productGroups, "id").Order(StringComparer.Ordinal));
        Assert.Equal(Column(productGroups, "id"), Column(productGroups, "label"));
    }

    [Fact]
    public async Task The_product_group_lookup_shows_each_groups_description_as_detail()
    {
        // [SCENARIO] ADR 0009 item 5: product posting groups are master data now, and the Estonian pack (version 3)
        // names them, so the invoice line's product group picker shows SERVICES "Teenused" and GOODS "Kaubad" -
        // the same texts the revenue journal lines print.
        var productGroups = await AccountantGetAsync("/lookup/product-posting-group");

        var services = Find(productGroups, "id", "SERVICES");
        var goods = Find(productGroups, "id", "GOODS");
        Assert.Equal(("SERVICES", "Teenused"), (Str(services["label"]), Str(services["detail"])));
        Assert.Equal(("GOODS", "Kaubad"), (Str(goods["label"]), Str(goods["detail"])));
    }

    [Fact]
    public async Task The_currency_lookup_lists_the_base_currency_first_then_created_currencies_by_code()
    {
        // [SCENARIO] ADR 0008 item 6: an invoice's currency field defaults to the base currency, so EUR comes first;
        // then the created currencies by code (CHF before USD, although USD was created first), with name as detail.
        var currencies = await AccountantGetAsync("/lookup/currency");

        Assert.Equal(["EUR", "CHF", "USD"], Column(currencies, "id"));
        Assert.Equal(("USD", "US dollar"), (Str(Find(currencies, "id", "USD")["label"]), Str(Find(currencies, "id", "USD")["detail"])));
    }

    [Fact]
    public async Task An_unknown_lookup_is_404()
    {
        var error = await RefusedAsync(Host, "/lookup/no-such-entity", fixture.Accountant, DemoId, HttpStatusCode.NotFound);

        Assert.Equal(ContractErrorCodes.LookupNotFound, error.Code);
    }

    [Theory]
    [InlineData("/lookup/customer?limit=0")]
    [InlineData("/lookup/customer?limit=101")]
    public async Task A_lookup_limit_outside_1_to_100_is_invalid_paging(string path)
    {
        // [SCENARIO] ADR 0008 item 5: a lookup returns at most 100 options; a larger or empty request is refused.
        var error = await RefusedAsync(Host, path, fixture.Accountant, DemoId, HttpStatusCode.BadRequest);

        Assert.Equal(ContractErrorCodes.QueryInvalidPaging, error.Code);
    }

    // ---- contracts metadata ------------------------------------------------------------------------------

    [Fact]
    public async Task Contracts_describe_the_queries_with_columns_generated_from_the_row_types()
    {
        // [SCENARIO] ADR 0008 item 2 / design rule 5: GET /contracts gains queries in the web app's QueryMeta shape,
        // generated from the row records. The balance column is money that explains the customer's balance; the
        // invoice total is money in the row's currency that explains the document; status is an enum.
        var contracts = Obj(await OkAsync(Host, ContractEndpoints.ContractsPath, fixture.Accountant));
        var queries = Arr(contracts["queries"]);

        var customers = Find(queries, "name", "customer.list");
        Assert.Equal("customer", Str(customers["entity"]));
        Assert.Equal(("Customers", "Kliendid"), (Str(Obj(customers["label"])["en"]), Str(Obj(customers["label"])["et"])));
        var name = Find(customers["columns"], "name", "name");
        Assert.Equal(("text", true, "Nimi"), (Str(name["type"]), name["required"]!.GetValue<bool>(), Str(Obj(name["label"])["et"])));
        var balance = Find(customers["columns"], "name", "balance");
        Assert.Equal("money", Str(balance["type"]));
        Assert.Equal(("balance", "customer"), (Str(Obj(Obj(balance["hints"])["explain"])["kind"]), Str(Obj(Obj(balance["hints"])["explain"])["party"])));
        HiddenIfListed(customers["columns"], "id");

        var invoices = Find(queries, "name", "sales.invoice-list");
        Assert.Equal("sales-invoice", Str(invoices["entity"]));
        var total = Find(invoices["columns"], "name", "total");
        Assert.Equal(("money", "currency"), (Str(total["type"]), Str(total["currencyField"])));
        Assert.Equal(("document", "number"), (Str(Obj(Obj(total["hints"])["explain"])["kind"]), Str(Obj(Obj(total["hints"])["explain"])["numberField"])));
        var status = Find(invoices["columns"], "name", "status");
        Assert.Equal("enum", Str(status["type"]));
        Assert.Equal(new[] { "credited", "posted" }, Column(status["options"], "value").Order(StringComparer.Ordinal));
        Assert.Equal("Krediteeritud", Str(Obj(Find(status["options"], "value", "credited")["label"])["et"]));
        Assert.Equal("date", Str(Find(invoices["columns"], "name", "postingDate")["type"]));

        Assert.DoesNotContain("company.list", Column(queries, "name"));
    }

    [Fact]
    public async Task Contracts_describe_the_customer_record_with_its_lists_and_actions()
    {
        // [SCENARIO] ADR 0008 item 2: the customer record (RecordMeta): titled by name, history on, its balance a
        // primary money field that explains the customer's balance. Its invoices and credit memos are related lists
        // filtered by customerId; Edit opens customer.update and "new invoice" opens sales.post-invoice, both with
        // the customer prefilled ($self) and the invoice dated today.
        var record = Find(Obj(await OkAsync(Host, ContractEndpoints.ContractsPath, fixture.Accountant))["records"], "entity", "customer");

        Assert.Equal(("Customer", "Klient"), (Str(Obj(record["label"])["en"]), Str(Obj(record["label"])["et"])));
        Assert.Equal(("sales.customer", "name"), (Str(record["stream"]), Str(record["titleField"])));
        Assert.True(record["history"]!.GetValue<bool>(), "A customer's changes are its history.");
        var balance = Find(record["fields"], "name", "balance");
        Assert.Equal(("money", "primary"), (Str(balance["type"]), Str(Obj(balance["hints"])["importance"])));
        Assert.Equal(("balance", "customer"), (Str(Obj(Obj(balance["hints"])["explain"])["kind"]), Str(Obj(Obj(balance["hints"])["explain"])["party"])));
        Assert.False(Find(record["fields"], "name", "registrationNumber")["required"]!.GetValue<bool>(), "A nullable field is not required.");
        HiddenIfListed(record["fields"], "id");

        var related = Arr(record["related"]);
        Assert.Contains(related, r => Str(Obj(r)["query"]) == "sales.invoice-list" && Str(Obj(r)["filter"]) == "customerId");
        Assert.Contains(related, r => Str(Obj(r)["query"]) == "sales.credit-memo-list" && Str(Obj(r)["filter"]) == "customerId");

        var edit = Find(record["actions"], "command", "customer.update");
        Assert.Equal("Edit", Str(Obj(edit["label"])["en"]));
        Assert.Equal("$self", Str(Obj(edit["prefill"])["customerId"]));
        var invoice = Find(record["actions"], "command", "sales.post-invoice");
        Assert.Equal(("$self", "$today"), (Str(Obj(invoice["prefill"])["customerId"]), Str(Obj(invoice["prefill"])["postingDate"])));
    }

    [Fact]
    public async Task Contracts_describe_the_invoice_and_credit_memo_records()
    {
        // [SCENARIO] ADR 0008 item 2: an invoice shows its number and status in the header and its journal entries;
        // Credit (sales.post-credit-memo with the invoice and today) is offered only while the status is "posted";
        // its credit memos are a related list filtered by invoiceNo. Lines are a lines field, the customer a
        // reference. The credit memo shows its journal and references the invoice it credits.
        var records = Obj(await OkAsync(Host, ContractEndpoints.ContractsPath, fixture.Accountant))["records"];
        var invoice = Find(records, "entity", "sales-invoice");
        var memo = Find(records, "entity", "sales-credit-memo");

        Assert.Equal(("sales.invoice", "number", "status"), (Str(invoice["stream"]), Str(invoice["numberField"]), Str(invoice["statusField"])));
        Assert.True(invoice["journal"]!.GetValue<bool>(), "A posted invoice shows its journal entries.");
        var credit = Find(invoice["actions"], "command", "sales.post-credit-memo");
        Assert.Equal(("$self", "$today"), (Str(Obj(credit["prefill"])["invoiceNo"]), Str(Obj(credit["prefill"])["postingDate"])));
        Assert.Equal(("status", "posted"), (Str(Obj(credit["when"])["field"]), Str(Obj(credit["when"])["equals"])));
        Assert.Contains(Arr(invoice["related"]), r => Str(Obj(r)["query"]) == "sales.credit-memo-list" && Str(Obj(r)["filter"]) == "invoiceNo");

        var customer = Find(invoice["fields"], "name", "customer");
        Assert.Equal(("reference", "customer"), (Str(customer["type"]), ReferenceEntity(customer["reference"])));
        var lines = Find(invoice["fields"], "name", "lines");
        Assert.Equal("lines", Str(lines["type"]));
        Assert.Equal(("money", "currency"), (Str(Find(lines["fields"], "name", "amount")["type"]), Str(Find(lines["fields"], "name", "amount")["currencyField"])));
        Assert.Equal("enum", Str(Find(invoice["fields"], "name", "status")["type"]));
        Assert.Equal("date", Str(Find(invoice["fields"], "name", "dueDate")["type"]));

        Assert.Equal("sales.credit-memo", Str(memo["stream"]));
        Assert.True(memo["journal"]!.GetValue<bool>(), "A posted credit memo shows its journal entries.");
        Assert.Equal("sales-invoice", ReferenceEntity(Find(memo["fields"], "name", "invoice")["reference"]));
    }

    [Theory]
    [InlineData("customer.create", "postingGroup", "customer-posting-group")]
    [InlineData("customer.update", "customerId", "customer")]
    [InlineData("sales.post-invoice", "customerId", "customer")]
    [InlineData("sales.post-invoice", "lines[].taxCategory", "tax-category")]
    [InlineData("sales.post-invoice", "lines[].productGroup", "product-posting-group")]
    [InlineData("sales.post-credit-memo", "invoiceNo", "sales-invoice")]
    public async Task A_referencing_command_field_names_its_lookup_in_the_field_and_the_schema(string command, string path, string entity)
    {
        // [SCENARIO] ADR 0008 item 2: [Reference] on a command field adds `reference` to its UI field and
        // `x-reference` to its JSON Schema property, so a form offers a lookup for a code such as postingGroup
        // instead of a free text box. Assumption: the reference is written either as the entity name or as
        // { entity } (the web adapter reads both); the entity is what is pinned.
        var commands = Obj(await OkAsync(Host, ContractEndpoints.ContractsPath, fixture.Accountant))["commands"];
        var contract = Find(commands, "name", command);

        var field = Find(contract["fields"], "path", path);
        Assert.Equal(entity, ReferenceEntity(field["reference"]));

        var property = path.Split("[].") switch
        {
            [var top] => Obj(Obj(Obj(contract["schema"])["properties"])[top]),
            [var top, var member] => Obj(Obj(Obj(Obj(Obj(Obj(contract["schema"])["properties"])[top])["items"])["properties"])[member]),
            _ => throw new InvalidOperationException("Unexpected path " + path),
        };
        Assert.Equal(entity, ReferenceEntity(property["x-reference"]));
    }

    /// <summary>A [Hidden] member is either left out or listed with hints.hidden = true; never shown.</summary>
    private static void HiddenIfListed(JsonNode? fields, string name)
    {
        var field = Arr(fields).Select(Obj).SingleOrDefault(f => Str(f["name"]) == name);
        if (field is not null)
        {
            Assert.True(Obj(field["hints"])["hidden"]?.GetValue<bool>() == true, $"Field {name} is [Hidden]; if listed it must carry hints.hidden = true.");
        }
    }
}

/// <summary>
/// The read walk of spec V1 and V4 on a fresh host per test: what the accountant posts over REST is what the record,
/// the lists and the balances show next, without waiting (ADR 0008 item 4: the host catches read models up before
/// reading). Needs Docker.
/// </summary>
public sealed class ReadSurfaceWalkTests(Postgres postgres) : IClassFixture<Postgres>
{
    private static readonly Guid Customer = new("00000000-0000-4000-8000-00000000c0c1");
    private static readonly string CustomerId = Customer.ToString("D");

    [Fact]
    public async Task V1_and_V4_posting_and_crediting_an_invoice_show_at_once_in_records_lists_and_balances()
    {
        // [SCENARIO] Spec V1 then V4, read back after each step. After SI-1 (434.00): the invoice is "posted", the
        // customer's record balance (ledger) and list balance (read model) are both 434.00 immediately - a list that
        // lagged would show the accountant a balance that contradicts the invoice they just posted. After SC-1: SI-1 is
        // "credited" by SC-1, both balances are 0.00, and SI-1's credit memo list holds SC-1.
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: SalesModules());
        var kernel = KernelOf(host);
        await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
        await GivenAsync(kernel, Demo, ReadSurface.Customer(Customer, "Acme OÜ", "10000001"));
        var token = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();

        var posted = await PostCommandAsync(host, token, "sales.post-invoice", new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["customerId"] = CustomerId,
            ["postingDate"] = "2026-11-05",
            ["lines"] = new JsonArray(
                new JsonObject { ["description"] = "Consulting", ["quantity"] = 3, ["unitPrice"] = 100.00m, ["productGroup"] = "SERVICES", ["taxCategory"] = "STANDARD" },
                new JsonObject { ["description"] = "Travel", ["quantity"] = 1, ["unitPrice"] = 50.00m, ["productGroup"] = "SERVICES", ["taxCategory"] = "STANDARD" }),
        }, DemoId);
        Assert.Equal("SI-1", Assert.Single(Assert.Single(posted.Steps).Numbers).Value);

        var invoice = Obj(await OkAsync(host, "/records/sales-invoice/SI-1", token, DemoId));
        Assert.Equal(("posted", "434.00"), (Str(Obj(invoice["values"])["status"]), Raw(Obj(invoice["values"])["total"])));
        Assert.Equal(434.00m, await RecordBalanceAsync(host, token));
        Assert.Equal(434.00m, await ListBalanceAsync(host, token));
        var listed = Obj(Assert.Single(Arr(await OkAsync(host, "/queries/sales.invoice-list?customerId=" + CustomerId, token, DemoId))));
        Assert.Equal(("SI-1", "posted"), (Str(listed["number"]), Str(listed["status"])));
        Assert.Empty(Arr(await OkAsync(host, "/queries/sales.credit-memo-list?invoiceNo=SI-1", token, DemoId)));

        var credited = await PostCommandAsync(host, token, "sales.post-credit-memo", new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["invoiceNo"] = "SI-1",
            ["postingDate"] = "2026-11-06",
        }, DemoId);
        Assert.Equal("SC-1", Assert.Single(Assert.Single(credited.Steps).Numbers).Value);

        var after = Obj(await OkAsync(host, "/records/sales-invoice/SI-1", token, DemoId));
        Assert.Equal(("credited", "SC-1"), (Str(Obj(after["values"])["status"]), Str(Obj(after["values"])["creditMemoNo"])));
        Assert.True(after["version"]!.GetValue<long>() > invoice["version"]!.GetValue<long>(), "Crediting changes the invoice: its version must move on.");
        Assert.Equal(0m, await RecordBalanceAsync(host, token));
        Assert.Equal(0m, await ListBalanceAsync(host, token));
        Assert.Equal("credited", Str(Obj(Assert.Single(Arr(await OkAsync(host, "/queries/sales.invoice-list?customerId=" + CustomerId, token, DemoId))))["status"]));
        var memo = Obj(Assert.Single(Arr(await OkAsync(host, "/queries/sales.credit-memo-list?invoiceNo=SI-1", token, DemoId))));
        Assert.Equal(("SC-1", "SI-1", CustomerId), (Str(memo["number"]), Str(memo["invoiceNo"]), Str(memo["customerId"])));
        Assert.Equal("434.00", Raw(memo["total"]));
        var memoRecord = Obj(await OkAsync(host, "/records/sales-credit-memo/SC-1", token, DemoId));
        Assert.Equal(("SI-1", "434.00"), (Str(Obj(Obj(memoRecord["values"])["invoice"])["id"]), Raw(Obj(memoRecord["values"])["total"])));
    }

    [Fact]
    public async Task A_company_identity_grants_but_the_kernel_does_not_have_is_not_listed()
    {
        // [SCENARIO] ADR 0008 item 5: /companies lists companies that exist. On a fresh database the identity seed
        // gives the accountant a role in the demo company, but the kernel has no such company yet; listing it would
        // send the web app into a company whose every read fails. Both the accountant and the admin see none.
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: SalesModules());
        var accountant = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();

        Assert.Empty(Arr(await OkAsync(host, ReadPaths.Companies, accountant)));
        Assert.Empty(Arr(await OkAsync(host, ReadPaths.Companies, admin)));
    }

    private static async Task<decimal> RecordBalanceAsync(IdentityTestHost host, string token) =>
        Dec(Obj(Obj(await OkAsync(host, "/records/customer/" + CustomerId, token, DemoId))["values"])["balance"]);

    private static async Task<decimal> ListBalanceAsync(IdentityTestHost host, string token) =>
        Dec(Find(await OkAsync(host, "/queries/customer.list", token, DemoId), "id", CustomerId)["balance"]);
}
