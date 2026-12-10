using System.Globalization;
using System.Text.Json.Nodes;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Localization.EE;
using NewDay.Modules.Sales;
using static NewDay.Host.Tests.Identity.ReadSurface;
using NewInvoice = NewDay.Modules.Sales.PostSalesInvoice;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// docs/specs/slice-1-hardening.md H8-H10, H18 (#231): clearing a customer field over the wire. JSON null
/// given for an optional member clears it (payment terms fall back to the 14-day default); a member left
/// out keeps its value, so an agent's partial change never wipes data. Each test has its own database on
/// the real host with identity and the PostgreSQL kernel. Needs Docker.
/// </summary>
public sealed class CustomerClearOverTheWireTests(Postgres postgres) : IClassFixture<Postgres>
{
    private static readonly Guid Customer = new("00000000-0000-4000-8000-0000000c1ea1");
    private static readonly string CustomerId = Customer.ToString("D");

    private const string Reg = "10000001";
    private const string Vat = "EE110000001";
    private const string Address = "Tartu mnt 1, Tallinn";

    /// <summary>A host with the demo company and one customer at version 1 (reg, VAT, address, 14 days).</summary>
    private async Task<(IdentityTestHost Host, string Token)> GivenCustomerAsync()
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: SalesModules());
        var kernel = KernelOf(host);
        await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
        await GivenAsync(kernel, Demo, ReadSurface.Customer(Customer, "Acme OÜ", Reg));
        var token = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        return (host, token);
    }

    private static Task<CommandResult> UpdateAsync(IdentityTestHost host, string token, JsonObject members)
    {
        var body = new JsonObject { ["commandId"] = Guid.NewGuid(), ["customerId"] = CustomerId };
        foreach (var (name, value) in members)
        {
            body[name] = value?.DeepClone();
        }
        return PostCommandAsync(host, token, "customer.update", body, DemoId);
    }

    private static async Task<JsonObject> RecordAsync(IdentityTestHost host, string token) =>
        Obj(await OkAsync(host, "/records/customer/" + CustomerId, token, DemoId));

    private static async Task<JsonArray> ChangesAsync(IdentityTestHost host, string token, JsonObject record) =>
        Arr(Obj(await OkAsync(host, "/history/" + Str(record["stream"]), token, DemoId))["changes"]);

    /// <summary>The field change of <paramref name="field"/> in a history change, as (before, after).</summary>
    private static (string? Before, string? After) FieldChange(JsonNode? change, string field)
    {
        var entry = Obj(Assert.Single(Arr(Obj(change)["fields"]), f => Str(Obj(f)["field"]) == field));
        return (Str(entry["before"]), Str(entry["after"]));
    }

    [Fact]
    public async Task H8_explicit_nulls_clear_registration_number_vat_number_and_address_and_history_shows_it()
    {
        // [SCENARIO] H8 (#231): the Edit form sends null for the fields the person emptied. A wrong VAT number
        // ("not a vat") must be removable; reading null as "keep" left it there while the form said Done.
        var (host, token) = await GivenCustomerAsync();
        await using var _ = host;

        await UpdateAsync(host, token, new JsonObject { ["registrationNumber"] = null, ["vatNumber"] = null, ["address"] = null });

        var record = await RecordAsync(host, token);
        var values = Obj(record["values"]);
        Assert.Equal(2L, record["version"]!.GetValue<long>());
        Assert.Null(values["registrationNumber"]);
        Assert.Null(values["vatNumber"]);
        Assert.Null(values["address"]);
        Assert.Equal("Acme OÜ", Str(values["name"]));
        Assert.Equal(14, values["paymentTermsDays"]!.GetValue<int>());

        var change = (await ChangesAsync(host, token, record))[^1];
        Assert.Equal(("customer.update", 2L), (Str(Obj(change)["command"]), Obj(change)["toVersion"]!.GetValue<long>()));
        Assert.Equal((Reg, (string?)null), FieldChange(change, "registrationNumber"));
        Assert.Equal((Vat, (string?)null), FieldChange(change, "vatNumber"));
        Assert.Equal((Address, (string?)null), FieldChange(change, "address"));
    }

    [Fact]
    public async Task H9_explicit_null_payment_terms_fall_back_to_the_14_day_default()
    {
        // [SCENARIO] H9: payment terms cannot be "none"; an emptied field means the create rule's default
        // (ADR 0009 item 6), not "keep 30" and not 0 (which would make every invoice due at once).
        var (host, token) = await GivenCustomerAsync();
        await using var _ = host;
        await UpdateAsync(host, token, new JsonObject { ["paymentTermsDays"] = 30 });

        await UpdateAsync(host, token, new JsonObject { ["paymentTermsDays"] = null });

        var record = await RecordAsync(host, token);
        Assert.Equal(SalesDefaults.PaymentTermsDays, Obj(record["values"])["paymentTermsDays"]!.GetValue<int>());
        Assert.Equal(3L, record["version"]!.GetValue<long>());
        Assert.Equal(("30", "14"), FieldChange((await ChangesAsync(host, token, record))[^1], "paymentTermsDays"));
    }

    [Fact]
    public async Task H10_members_left_out_keep_their_values_and_an_empty_text_still_clears()
    {
        // [SCENARIO] H10: an agent that renames a customer sends only the name; that must not wipe the VAT
        // number or reset the terms. An empty text clears, as the contract said before.
        var (host, token) = await GivenCustomerAsync();
        await using var _ = host;
        await UpdateAsync(host, token, new JsonObject { ["paymentTermsDays"] = 30 });

        await UpdateAsync(host, token, new JsonObject { ["name"] = "Acme Group OÜ", ["address"] = "" });

        var values = Obj((await RecordAsync(host, token))["values"]);
        Assert.Equal("Acme Group OÜ", Str(values["name"]));
        Assert.Equal(Reg, Str(values["registrationNumber"]));
        Assert.Equal(Vat, Str(values["vatNumber"]));
        Assert.Equal(30, values["paymentTermsDays"]!.GetValue<int>());
        Assert.Null(values["address"]);
    }

    [Fact]
    public async Task H18_restoring_version_1_after_a_clear_brings_the_vat_number_back_as_version_3()
    {
        // [SCENARIO] H18 (#233 with #231): History's "Restore this version" issues customer.restore-version with
        // the row's version and the version on screen; the result is a new version equal to version 1.
        var (host, token) = await GivenCustomerAsync();
        await using var _ = host;
        await UpdateAsync(host, token, new JsonObject { ["vatNumber"] = null });

        await PostCommandAsync(host, token, "customer.restore-version", new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["customerId"] = CustomerId,
            ["version"] = 1,
            ["expectedVersion"] = 2,
        }, DemoId);

        var record = await RecordAsync(host, token);
        Assert.Equal(3L, record["version"]!.GetValue<long>());
        Assert.Equal(Vat, Str(Obj(record["values"])["vatNumber"]));
        var changes = await ChangesAsync(host, token, record);
        Assert.Equal([1L, 2L, 3L], changes.Select(c => Obj(c)["toVersion"]!.GetValue<long>()).ToArray());
        Assert.Equal("customer.restore-version", Str(Obj(changes[^1])["command"]));
        Assert.Equal(((string?)null, Vat), FieldChange(changes[^1], "vatNumber"));
    }
}

/// <summary>
/// docs/specs/slice-1-hardening.md H12, H13 (#232) and H17's metadata (#233) on one seeded database: 101
/// customers, 106 invoices (101 to one customer) on many dates, three credit memos. Lists are newest first
/// for documents and by name for master data, and every row is reachable through X-Next-After. No test
/// writes. Needs Docker.
/// </summary>
public sealed class ListPagingAndOrderTests(ManyRowsHost fixture) : IClassFixture<ManyRowsHost>
{
    private IdentityTestHost Host => fixture.Host;

    /// <summary>Reads a list page by page through X-Next-After; returns each page's rows.</summary>
    private async Task<List<JsonArray>> PagesAsync(string path)
    {
        var pages = new List<JsonArray>();
        string? after = null;
        for (var guard = 0; guard < 20; guard++)
        {
            var url = after is null ? path : path + (path.Contains('?', StringComparison.Ordinal) ? "&" : "?") + "after=" + Uri.EscapeDataString(after);
            using var response = await GetAsync(Host, url, fixture.Accountant, DemoId);
            pages.Add(Arr(await OkBodyAsync(response, url)));
            if (!response.Headers.TryGetValues(ReadPaths.NextPageHeader, out var next))
            {
                return pages;
            }

            after = Assert.Single(next);
        }

        throw new InvalidOperationException($"{path} did not end within 20 pages.");
    }

    private static int Number(string document) => int.Parse(document[(document.IndexOf('-', StringComparison.Ordinal) + 1)..], CultureInfo.InvariantCulture);

    /// <summary>Newest first: posting date descending, then number descending in number order.</summary>
    private static string[] NewestFirst(IEnumerable<(string Number, DateOnly Date)> documents) =>
        [.. documents.OrderByDescending(d => d.Date).ThenByDescending(d => Number(d.Number)).Select(d => d.Number)];

    [Fact]
    public async Task H12_the_invoice_list_is_newest_first_by_posting_date_then_number_in_number_order()
    {
        // [SCENARIO] H12: the invoice just posted (SI-106, the latest date) leads; SI-105 is the newest number but
        // back-dated, so it is last; on one date SI-10 comes before SI-9 (number order, not text order).
        var rows = Column(await OkAsync(Host, "/queries/sales.invoice-list?limit=500", fixture.Accountant, DemoId), "number");

        Assert.Equal(NewestFirst(fixture.InvoiceDates), rows);
        Assert.Equal("SI-106", rows[0]);
        Assert.Equal("SI-105", rows[^1]);
    }

    [Fact]
    public async Task H12_the_credit_memo_list_is_newest_first_too()
    {
        // [SCENARIO] H12: SC-3 and SC-1 on 5 Nov (SC-3 the higher number first), then SC-2 on 3 Nov - a newer
        // number with an older date comes after.
        var rows = Column(await OkAsync(Host, "/queries/sales.credit-memo-list", fixture.Accountant, DemoId), "number");

        Assert.Equal(["SC-3", "SC-1", "SC-2"], rows);
    }

    [Fact]
    public async Task H12_master_data_stays_sorted_by_name_ignoring_case()
    {
        var rows = Column(await OkAsync(Host, "/queries/customer.list?limit=500", fixture.Accountant, DemoId), "name");

        Assert.Equal(fixture.CustomerNames.Order(StringComparer.OrdinalIgnoreCase).ToArray(), rows);
    }

    [Fact]
    public async Task H13_the_invoice_list_pages_100_at_a_time_and_every_invoice_is_reachable_once_in_order()
    {
        // [SCENARIO] H13: without limit the first page has 100 rows and a cursor; following the cursor yields the
        // remaining 6, the last page without the header. Nothing is lost or repeated across the page boundary.
        var pages = await PagesAsync("/queries/sales.invoice-list");

        Assert.Equal([100, 6], pages.Select(p => p.Count).ToArray());
        Assert.Equal("SI-106", Str(Obj(pages[0][0])["number"]));
        var all = pages.SelectMany(p => Column(p, "number")).ToArray();
        Assert.Equal(NewestFirst(fixture.InvoiceDates), all);
    }

    [Fact]
    public async Task H13_a_customers_invoices_page_past_100()
    {
        // [SCENARIO] H13: the customer's Sales invoices list (filter customerId) has 101 rows: 100 + 1, newest first.
        var pages = await PagesAsync("/queries/sales.invoice-list?customerId=" + ManyRowsHost.Many.ToString("D"));

        Assert.Equal([100, 1], pages.Select(p => p.Count).ToArray());
        Assert.Equal(NewestFirst(fixture.Invoices.Where(i => i.Customer == ManyRowsHost.Many).Select(i => (i.Number, i.Date))), pages.SelectMany(p => Column(p, "number")).ToArray());
    }

    [Fact]
    public async Task H13_the_101st_customer_is_reachable()
    {
        var pages = await PagesAsync("/queries/customer.list");

        Assert.Equal([100, 1], pages.Select(p => p.Count).ToArray());
        Assert.Equal(fixture.CustomerNames.Order(StringComparer.OrdinalIgnoreCase).ToArray(), pages.SelectMany(p => Column(p, "name")).ToArray());
    }

    [Fact]
    public async Task H17_the_customer_record_offers_restore_through_customer_restore_version()
    {
        // [SCENARIO] H17: History's "Restore this version" opens the module's own restore command, prefilled with
        // the customer ($self), the row's version ($historyVersion) and the version on screen ($version). The
        // generic record.restore-version stays refused for customers, so the metadata must not name it.
        var records = Obj(await OkAsync(Host, ContractEndpoints.ContractsPath, fixture.Accountant))["records"];
        var restore = Obj(Find(records, "entity", "customer")["restore"]);

        Assert.Equal("customer.restore-version", Str(restore["command"]));
        var prefill = Obj(restore["prefill"]);
        Assert.Equal(("$self", "$historyVersion", "$version"), (Str(prefill["customerId"]), Str(prefill["version"]), Str(prefill["expectedVersion"])));
    }

    [Theory]
    [InlineData("sales-invoice")]
    [InlineData("sales-credit-memo")]
    public async Task H17_posted_documents_offer_no_restore(string entity)
    {
        // [SCENARIO] H17: posted documents are corrected by reversal (design rule 4), never set back.
        var records = Obj(await OkAsync(Host, ContractEndpoints.ContractsPath, fixture.Accountant))["records"];

        Assert.Null(Find(records, "entity", entity)["restore"]);
    }
}

/// <summary>
/// The seeded database of <see cref="ListPagingAndOrderTests"/>: the demo company with 101 customers ("Many
/// OÜ" and "Klient 001".."Klient 100"), 106 invoices (SI-1..SI-101 to Many OÜ, SI-102..SI-106 to Klient 001)
/// on dates spread over October with ties, SI-105 back-dated to 1 Sep and SI-106 on 10 Nov (the latest), and
/// credit memos SC-1 (5 Nov, SI-3), SC-2 (3 Nov, SI-4), SC-3 (5 Nov, SI-5).
/// </summary>
public sealed class ManyRowsHost : IAsyncLifetime
{
    public static readonly Guid Many = new("00000000-0000-4000-8000-0000000a0101");

    private readonly Postgres _postgres = new();
    private IdentityTestHost? _host;

    internal IdentityTestHost Host => _host ?? throw new InvalidOperationException("The fixture has not started.");

    public string Accountant => _accountant?.Value ?? throw new InvalidOperationException("The fixture has not signed in.");

    private FixtureToken? _accountant;

    public List<string> CustomerNames { get; } = [];

    public List<(string Number, DateOnly Date, Guid Customer)> Invoices { get; } = [];

    public IEnumerable<(string Number, DateOnly Date)> InvoiceDates => Invoices.Select(i => (i.Number, i.Date));

    public async ValueTask InitializeAsync()
    {
        await _postgres.InitializeAsync();
        _host = await IdentityTestHost.StartOnDatabaseAsync(await _postgres.CreateDatabaseAsync(), modules: SalesModules());
        var kernel = KernelOf(_host);
        await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));

        await GivenAsync(kernel, Demo, ReadSurface.Customer(Many, "Many OÜ", "30000000"));
        CustomerNames.Add("Many OÜ");
        var first = Guid.Empty;
        for (var i = 1; i <= 100; i++)
        {
            var id = new Guid($"00000000-0000-4000-8000-0000000b{i:D4}");
            first = i == 1 ? id : first;
            var name = $"Klient {i:D3}";
            await GivenAsync(kernel, Demo, ReadSurface.Customer(id, name, (30000000 + i).ToString(CultureInfo.InvariantCulture)));
            CustomerNames.Add(name);
        }

        var october1 = new DateOnly(2026, 10, 1);
        for (var n = 1; n <= 106; n++)
        {
            var date = n switch
            {
                105 => new DateOnly(2026, 9, 1),
                106 => new DateOnly(2026, 11, 10),
                _ => october1.AddDays(n * 7 % 31),
            };
            var customer = n <= 101 ? Many : first;
            await GivenAsync(kernel, Demo, new NewInvoice(Guid.NewGuid(), customer, date, [ReadSurface.Line(1m, 10.00m)]));
            Invoices.Add(($"SI-{n}", date, customer));
        }

        await GivenAsync(
            kernel,
            Demo,
            new PostSalesCreditMemo(Guid.NewGuid(), "SI-3", new DateOnly(2026, 11, 5)),
            new PostSalesCreditMemo(Guid.NewGuid(), "SI-4", new DateOnly(2026, 11, 3)),
            new PostSalesCreditMemo(Guid.NewGuid(), "SI-5", new DateOnly(2026, 11, 5)));

        _accountant = await FixtureToken.SignInAsync(_host, DevTenant.Accountant, AccountantScopes);
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        await _postgres.DisposeAsync();
    }
}
