using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Sales;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/slice-4/list-usability.md section 1 and LU62 (#245) in the generated contracts of the shipped distribution
/// (design rule 5): what each list says it can search, sort and filter (LU1), the OpenAPI of <c>/queries</c> (LU8), the
/// shipped list views' filters (LU62), and the REST refusals (LU4-LU7) on the real host with the in-memory kernel.
/// </summary>
public sealed class ListUsabilityContractTests
{
    private static ContractSet Shipped() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    private static Dictionary<string, JsonObject> UiQueries(ContractSet contracts) =>
        Arr(contracts.ToUiMetadata()["queries"]).Select(Obj).ToDictionary(q => Str(q["name"]), StringComparer.Ordinal);

    private static string[] List(JsonObject query, string member) => query[member] is null ? throw new Xunit.Sdk.XunitException($"{Str(query["name"])} has no '{member}'.") : Strings(query[member]);

    private static string? DefaultSort(JsonObject query) => query["defaultSort"] is JsonValue v ? v.GetValue<string>() : null;

    public static TheoryData<string, string[], string[], string?, string[], string[]> Lists => new()
    {
        { "customer.list", ["name", "registrationNumber", "vatNumber"], ["name"], "name", ["unknownCountry"], [] },
        { "vendor.list", ["name", "registrationNumber", "vatNumber"], ["name"], "name", ["unknownCountry"], [] },
        // Amended by docs/specs/issued-numbers-and-annex-warnings.md IN62 (#409): the sales lists also search the issued number.
        { "sales.invoice-list", ["number", "customerName", "issuedNo"], ["number", "customerName", "postingDate", "dueDate"], "-postingDate", ["customerId", "status"], ["postingDate"] },
        { "sales.credit-memo-list", ["number", "invoiceNo", "customerName", "issuedNo"], ["number", "customerName", "postingDate"], "-postingDate", ["invoiceNo", "customerId"], ["postingDate"] },
        { "purchase.invoice-list", ["number", "vendorName", "vendorInvoiceNo"], ["number", "vendorName", "postingDate", "dueDate"], "-postingDate", ["vendorId", "status"], ["postingDate"] },
        { "purchase.credit-memo-list", ["number", "invoiceNo", "vendorName", "vendorCreditMemoNo"], ["number", "vendorName", "postingDate"], "-postingDate", ["invoiceNo", "vendorId"], ["postingDate"] },
    };

    [Theory]
    [MemberData(nameof(Lists))]
    public void LU1_each_list_of_this_change_says_what_it_searches_sorts_and_filters(string name, string[] search, string[] sortable, string? defaultSort, string[] filters, string[] ranges)
    {
        // [SCENARIO] LU1: the UI metadata the web app reads for the search box, the sortable headers and the filters.
        var query = UiQueries(Shipped())[name];

        Assert.Equal(search, List(query, "search"));
        Assert.Equal(sortable, List(query, "sortable"));
        Assert.Equal(defaultSort, DefaultSort(query));
        Assert.Equal(filters, List(query, "filters"));
        Assert.Equal(ranges, List(query, "ranges"));
    }

    // Amended by docs/specs/list-usability-2.md LV1 (#364): the chart of accounts, currencies, open items and contacts now
    // search and sort; the queries shown only on a record still do neither.
    [Theory]
    [InlineData("crm.interaction-list")]
    [InlineData("account.journal-line-list")]
    [InlineData("schedule.run-list")]
    [InlineData("e-invoice.outbound-list")]
    public void LU1_other_lists_say_they_search_sort_and_range_nothing(string name)
    {
        var query = UiQueries(Shipped())[name];

        Assert.Empty(List(query, "search"));
        Assert.Empty(List(query, "sortable"));
        Assert.Empty(List(query, "ranges"));
        Assert.Null(DefaultSort(query));
    }

    [Fact]
    public void LU1_the_status_filter_is_a_column_with_its_options_so_the_screen_can_offer_them()
    {
        var invoices = UiQueries(Shipped())["sales.invoice-list"];
        var status = Arr(invoices["columns"]).Select(Obj).Single(c => Str(c["name"]) == "status");

        Assert.Equal(["posted", "credited"], Arr(status["options"]).Select(o => Str(Obj(o)["value"])).ToArray());
    }

    [Fact]
    public void LU8_the_openapi_of_queries_documents_search_sort_ranges_and_the_new_refusals()
    {
        var get = Obj(Obj(Obj(Shipped().ToOpenApi()["paths"])[ReadPaths.Query])["get"]);
        var parameters = Arr(get["parameters"]).Select(Obj).ToDictionary(p => Str(p["name"]), StringComparer.Ordinal);
        var bad = Str(Obj(Obj(get["responses"])["400"])["description"]);

        Assert.Equal("query", Str(parameters["q"]["in"]));
        Assert.Equal("query", Str(parameters["sort"]["in"]));
        Assert.Contains("-", Str(parameters["sort"]["description"]), StringComparison.Ordinal);
        Assert.Contains("From", Str(get["description"]), StringComparison.Ordinal);
        Assert.Contains("To", Str(get["description"]), StringComparison.Ordinal);
        Assert.Contains(ContractErrorCodes.QueryInvalidSort, bad, StringComparison.Ordinal);
        Assert.Contains(ContractErrorCodes.QueryInvalidFilter, bad, StringComparison.Ordinal);
    }

    [Fact]
    public void LU8_the_new_error_codes_have_texts_in_both_languages()
    {
        var errors = Obj(Obj(Shipped().ToUiMetadata()["messages"])["errors"]);

        foreach (var code in new[] { ContractErrorCodes.QueryInvalidSort, ContractErrorCodes.QueryInvalidFilter })
        {
            var text = Obj(Obj(errors[code])["message"]);
            Assert.False(string.IsNullOrWhiteSpace(Str(text["en"])));
            Assert.False(string.IsNullOrWhiteSpace(Str(text["et"])));
        }
    }

    // ---- LU62: the shipped views ---------------------------------------------------------------------------------

    private static Dictionary<string, JsonElement> Views() =>
        ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()).Views
            .Select(v => JsonElement.Parse(v))
            .ToDictionary(v => v.GetProperty("id").GetString()!, StringComparer.Ordinal);

    private static string[] ViewFilters(JsonElement view) =>
        view.TryGetProperty("filters", out var filters) ? [.. filters.EnumerateArray().Select(f => f.GetProperty("field").GetString()!)] : [];

    // Amended by docs/specs/filter-pickers.md section 4 (#367): the customer and vendor filters show as pickers first.
    [Theory]
    [InlineData("sales.invoice-list", new[] { "customerId", "status", "postingDate" })]
    [InlineData("purchase.invoice-list", new[] { "vendorId", "status", "postingDate" })]
    [InlineData("sales.credit-memo-list", new[] { "customerId", "postingDate" })]
    [InlineData("purchase.credit-memo-list", new[] { "vendorId", "postingDate" })]
    public void LU62_the_document_lists_ship_their_filters_as_data(string view, string[] filters)
    {
        Assert.Equal(filters, ViewFilters(Views()[view]));
    }

    [Fact]
    public void LU62_every_view_filter_names_an_equality_filter_with_options_or_a_range_of_its_query()
    {
        // [SCENARIO] LU61/LU62 on the server side: a shipped view never names a filter its query cannot take.
        var contracts = Shipped();
        var queries = UiQueries(contracts);
        var withFilters = 0;
        foreach (var view in Views().Values.Where(v => v.GetProperty("kind").GetString() == "grid"))
        {
            var fields = ViewFilters(view);
            if (fields.Length == 0)
            {
                continue;
            }

            withFilters++;
            var query = queries[view.GetProperty("query").GetString()!];
            var columns = Arr(query["columns"]).Select(Obj).ToDictionary(c => Str(c["name"]), StringComparer.Ordinal);
            foreach (var field in fields)
            {
                var isRange = List(query, "ranges").Contains(field);
                // Amended by docs/specs/list-usability-2.md LV50/LV57 (#364) and §6 (#544): an equality filter on a yes/no or single-date column shows too.
                var isOptionFilter = List(query, "filters").Contains(field)
                    && (columns[field]["options"] is JsonArray { Count: > 0 }
                        || (columns[field]["type"] is JsonValue type && type.GetValue<string>() is "boolean" or "date"));
                // Amended by docs/specs/filter-pickers.md FP42 (#367): an equality filter whose query names its lookup shows as a picker.
                var isPicker = List(query, "filters").Contains(field) && query["filterLookups"] is JsonObject lookups && lookups.ContainsKey(field);
                Assert.True(isRange || isOptionFilter || isPicker, $"View {view.GetProperty("id").GetString()}: filter '{field}' is neither a range nor an option, yes/no, date or picker filter of its query.");
            }
        }

        Assert.True(withFilters >= 4, "the four document lists ship filters (LU62)");
    }

    // ---- LU4-LU7: REST refusals (in-memory kernel, no Docker) ---------------------------------------------------

    private sealed class Books : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private Books(WebApplication app)
        {
            _app = app;
            Client = app.GetTestClient();
        }

        public HttpClient Client { get; }

        public static async Task<Books> StartAsync()
        {
            var modules = global::NewDay.Server.Distribution.Modules().ToArray();
            var kernel = new InMemoryKernel(modules);
            var seed = new CommandContext(DevelopmentCallerContext.Tenant, DevelopmentCallerContext.Company, new Actor("seed", ActorKind.System));
            var customer = Guid.NewGuid();
            Given(kernel, seed, EstonianDemoCompany.Plan(DevelopmentCallerContext.Company.Value, 2026));
            Given(kernel, seed, CommandPlan.Of(new CreateCustomer(Guid.NewGuid(), customer, "Põhja Puit OÜ", EstonianPostingGroups.Domestic, 14, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic)));
            Given(kernel, seed, CommandPlan.Of(new CreateCustomer(Guid.NewGuid(), Guid.NewGuid(), "Aknad ja Uksed AS", EstonianPostingGroups.Domestic, 30, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic)));
            foreach (var day in new[] { 3, 5, 7 })
            {
                Given(kernel, seed, CommandPlan.Of(new PostSalesInvoice(Guid.NewGuid(), customer, new DateOnly(2026, 11, day), [new SalesLine("Consulting", 1m, 100m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard)])));
            }

            var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
            builder.WebHost.UseTestServer();
            builder.Services.AddSingleton<IKernel>(kernel);
            var app = builder.Build();
            app.MapNewDay();
            await app.StartAsync(Ct);
            return new Books(app);
        }

        private static void Given(InMemoryKernel kernel, CommandContext context, CommandPlan plan)
        {
            var result = kernel.Execute(context, plan);
            Assert.True(result.Committed && result.Succeeded, "Test setup must commit; got " + KernelJson.Canonical(result.Errors));
        }

        public async Task<JsonArray> OkAsync(string path)
        {
            using var response = await Client.GetAsync(path, Ct);
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {path} must answer 200; got {(int)response.StatusCode}: {text}");
            return Arr(JsonNode.Parse(text));
        }

        public async Task<TypedError> RefusedAsync(string path)
        {
            using var response = await Client.GetAsync(path, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            return await SingleErrorAsync(response);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.DisposeAsync();
        }
    }

    private static string[] Numbers(JsonArray rows) => [.. rows.Select(r => Str(Obj(r)["number"]))];

    [Theory]
    [InlineData("sort=total")]
    [InlineData("sort=-")]
    [InlineData("sort=Number")]
    [InlineData("sort=--number")]
    [InlineData("sort=status")]
    public async Task LU4_a_sort_the_list_cannot_do_is_refused_naming_the_sortable_columns(string parameter)
    {
        await using var books = await Books.StartAsync();

        var error = await books.RefusedAsync("/queries/sales.invoice-list?" + parameter);

        Assert.Equal((ContractErrorCodes.QueryInvalidSort, "sort"), (error.Code, error.Field));
        Assert.Contains("customerName", error.Message, StringComparison.Ordinal);
        Assert.Contains("postingDate", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("status=paid", "status")]
    [InlineData("status=Posted", "status")]
    [InlineData("postingDateFrom=2026-13-01", "postingDateFrom")]
    [InlineData("postingDateTo=1.11.2026", "postingDateTo")]
    [InlineData("postingDateFrom=2026-11-1", "postingDateFrom")]
    public async Task LU5_LU6_a_status_that_is_not_an_option_or_a_date_that_is_not_iso_is_refused(string parameter, string field)
    {
        await using var books = await Books.StartAsync();

        var error = await books.RefusedAsync("/queries/sales.invoice-list?" + parameter);

        Assert.Equal((ContractErrorCodes.QueryInvalidFilter, field), (error.Code, error.Field));
    }

    [Fact]
    public async Task LU7_q_on_a_list_without_searchable_columns_is_an_unknown_filter()
    {
        // Amended by docs/specs/list-usability-2.md LV7 (#364): account.list now searches; a related-only list does not.
        await using var books = await Books.StartAsync();

        var error = await books.RefusedAsync("/queries/crm.interaction-list?q=1200");

        Assert.Equal((ContractErrorCodes.QueryUnknownFilter, "q"), (error.Code, error.Field));
    }

    [Fact]
    public async Task LU7_a_range_parameter_of_a_list_without_that_range_is_an_unknown_filter()
    {
        await using var books = await Books.StartAsync();

        var error = await books.RefusedAsync("/queries/sales.invoice-list?dueDateFrom=2026-11-01");

        Assert.Equal((ContractErrorCodes.QueryUnknownFilter, "dueDateFrom"), (error.Code, error.Field));
    }

    [Fact]
    public async Task LU10_LU21_LU32_search_sort_and_ranges_reach_the_list_over_rest()
    {
        // [SCENARIO] SI-1 (3 Nov), SI-2 (5 Nov), SI-3 (7 Nov) to Põhja Puit: the parameters arrive as the request's
        // Search, Sort and Ranges, with the equality filter alongside.
        await using var books = await Books.StartAsync();

        Assert.Equal(["SI-3", "SI-2", "SI-1"], Numbers(await books.OkAsync("/queries/sales.invoice-list?q=puit")));
        Assert.Empty(await books.OkAsync("/queries/sales.invoice-list?q=aknad"));
        Assert.Equal(["SI-1", "SI-2", "SI-3"], Numbers(await books.OkAsync("/queries/sales.invoice-list?sort=postingDate")));
        Assert.Equal(["SI-2", "SI-1"], Numbers(await books.OkAsync("/queries/sales.invoice-list?postingDateTo=2026-11-05")));
        Assert.Equal(["SI-2"], Numbers(await books.OkAsync("/queries/sales.invoice-list?postingDateFrom=2026-11-04&postingDateTo=2026-11-06&status=posted")));
        Assert.Empty(await books.OkAsync("/queries/sales.invoice-list?status=credited"));
        Assert.Equal(["Aknad ja Uksed AS"], Arr(await books.OkAsync("/queries/customer.list?q=uksed")).Select(r => Str(Obj(r)["name"])).ToArray());
        Assert.Equal(["Põhja Puit OÜ", "Aknad ja Uksed AS"], Arr(await books.OkAsync("/queries/customer.list?sort=-name")).Select(r => Str(Obj(r)["name"])).ToArray());
    }

    [Theory]
    [InlineData("&sort=number")]
    [InlineData("&q=puit")]
    [InlineData("&status=posted")]
    [InlineData("&postingDateFrom=2026-11-01")]
    public async Task LU27_a_cursor_reused_with_another_query_is_refused_as_invalid_paging(string other)
    {
        // [SCENARIO] LU27 on REST: X-Next-After of ?sort=postingDate&limit=1 continues that query only.
        await using var books = await Books.StartAsync();
        using var first = await books.Client.GetAsync("/queries/sales.invoice-list?sort=postingDate&limit=1", Ct);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var next = Assert.Single(first.Headers.GetValues(ReadPaths.NextPageHeader));
        var after = "&after=" + Uri.EscapeDataString(next);

        Assert.Equal(["SI-2"], Numbers(await books.OkAsync("/queries/sales.invoice-list?sort=postingDate&limit=1" + after)));
        var error = await books.RefusedAsync("/queries/sales.invoice-list?sort=postingDate&limit=1" + other + after);

        Assert.Equal((ContractErrorCodes.QueryInvalidPaging, "after"), (error.Code, error.Field));
    }
}
