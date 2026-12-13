using System.Globalization;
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
using NewDay.Modules.Crm;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Projects;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;
using BillingInterval = NewDay.Modules.Contracts.BillingInterval;
using BillingTiming = NewDay.Modules.Contracts.BillingTiming;
using ContractLine = NewDay.Modules.Contracts.ContractLine;
using CreateContract = NewDay.Modules.Contracts.CreateContract;

using NewDay.Localization.EE.Tests;

namespace NewDay.Contracts.Tests;

/// <summary>What one list declares (docs/specs/list-usability-2.md section 1).</summary>
public sealed record ListDeclaration(string Query, string[] Search, string[] Sortable, string? DefaultSort, string[] Filters, string[] Ranges);

/// <summary>
/// docs/specs/list-usability-2.md (#364) in the generated contracts of the shipped distribution: what every list says it
/// can search, sort and filter (LV1-LV3), the shipped views' filter bars (LV50, LV51) and the REST refusals (LV5-LV9) on
/// the real host with the in-memory kernel.
/// </summary>
public sealed class ListUsability2ContractTests
{
    private static ContractSet Shipped() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    private static Dictionary<string, JsonObject> UiQueries(ContractSet contracts) =>
        Arr(contracts.ToUiMetadata()["queries"]).Select(Obj).ToDictionary(q => Str(q["name"]), StringComparer.Ordinal);

    private static string[] List(JsonObject query, string member) =>
        query[member] is null ? throw new Xunit.Sdk.XunitException($"{Str(query["name"])} has no '{member}'.") : Strings(query[member]);

    private static string? DefaultSort(JsonObject query) => query["defaultSort"] is JsonValue v ? v.GetValue<string>() : null;

    private static JsonObject Column(JsonObject query, string name) =>
        Arr(query["columns"]).Select(Obj).SingleOrDefault(c => Str(c["name"]) == name) ?? throw new Xunit.Sdk.XunitException($"{Str(query["name"])} has no column '{name}'.");

    private static string[] Sorted(IEnumerable<string> values) => [.. values.Order(StringComparer.Ordinal)];

    /// <summary>The table of section 1.</summary>
    public static readonly ListDeclaration[] Declarations =
    [
        new("open-item.list", ["number", "partyName", "paymentReference"], ["number", "partyName", "postingDate", "dueDate"], "dueDate", ["kind", "partyKind", "partyId", "currency", "status"], ["postingDate", "dueDate"]), // partyKind: filter-pickers.md section 3 (#367)
        new("account.list", ["no", "name"], ["no", "name"], "no", ["category", "blocked", "directPosting"], []),
        new("currency.list", ["code", "name"], ["code"], "code", [], []),
        new("calendar.list", ["code", "name"], ["code"], "code", [], []),
        new("customer-posting-group.list", ["code", "description"], ["code"], "code", [], []),
        new("vendor-posting-group.list", ["code", "description"], ["code"], "code", [], []),
        new("product-posting-group.list", ["code", "description"], ["code"], "code", [], []),
        new("general-posting-setup.list", ["businessGroup", "productGroup"], ["businessGroup", "productGroup"], "businessGroup", ["businessGroup", "productGroup"], []),
        new("tax-category.list", ["code", "name"], ["code"], "code", ["treatment"], []),
        new("accounting-period.list", [], ["start"], "-start", ["status"], ["start"]),
        new("number-series.list", ["code", "prefix"], ["code"], "code", [], []),
        new("project.list", ["code", "name"], ["code", "name"], "code", ["billingMethod"], []),
        new("resource.list", ["name"], ["name"], "name", ["blocked"], []),
        new("project-entry.list", ["projectCode", "resourceName", "description"], ["date", "projectCode"], "-date", ["projectCode", "kind", "billable", "status"], ["date"]),
        new("contract.list", ["code", "description", "customerName"], ["code", "customerName", "startDate"], "code", ["customerId", "interval"], ["startDate"]),
        new("contact.list", ["name", "companyName", "email"], ["name"], "name", ["kind", "companyContactId"], []),
        new("crm.opportunity-list", ["name", "contactName"], ["name", "expectedCloseDate"], "-expectedCloseDate", ["contactId", "stage", "ownerId", "status"], ["expectedCloseDate"]),
        new("sales.quote-list", ["number", "customerName"], ["number", "customerName", "quoteDate", "validUntil"], "-quoteDate", ["customerId", "opportunityId", "status"], ["quoteDate", "validUntil"]),
        new("e-invoice.inbound-list", ["seller", "number", "purchaseInvoiceNo"], ["receivedAt"], "-receivedAt", ["status"], []),
        new("inbox.items", ["fileName", "sender"], ["receivedAt", "fileName"], "-receivedAt", ["status", "kind"], []),
        new("schedule.list", ["code", "name"], ["code", "name"], "code", ["enabled", "lastOutcome"], []),
        new("identity.people", ["name", "email"], ["name", "email"], "name", ["status"], []),
    ];

    public static TheoryData<string> DeclaredLists => new(Declarations.Select(d => d.Query));

    private static ListDeclaration Declaration(string query) => Declarations.Single(d => d.Query == query);

    // ---- LV1-LV3: the metadata --------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(DeclaredLists))]
    public void LV1_each_list_says_what_it_searches_sorts_and_filters(string name)
    {
        // [SCENARIO] LV1: the search box, the sortable headers and the filter bar of every list come from these.
        var expected = Declaration(name);
        var query = UiQueries(Shipped())[name];

        Assert.Equal(Sorted(expected.Search), Sorted(List(query, "search")));
        Assert.Equal(Sorted(expected.Sortable), Sorted(List(query, "sortable")));
        Assert.Equal(expected.DefaultSort, DefaultSort(query));
        Assert.Equal(Sorted(expected.Filters), Sorted(List(query, "filters")));
        Assert.Equal(Sorted(expected.Ranges), Sorted(List(query, "ranges")));
    }

    [Theory]
    [InlineData("crm.interaction-list")]
    [InlineData("account.journal-line-list")]
    [InlineData("attachment.list")]
    [InlineData("email.list")]
    [InlineData("e-invoice.outbound-list")]
    [InlineData("schedule.run-list")]
    public void LV1_the_related_only_queries_search_sort_and_range_nothing(string name)
    {
        var query = UiQueries(Shipped())[name];

        Assert.Empty(List(query, "search"));
        Assert.Empty(List(query, "sortable"));
        Assert.Empty(List(query, "ranges"));
        Assert.Null(DefaultSort(query));
    }

    public static TheoryData<string, string, string[], string[], string[]> OptionColumns => new()
    {
        {
            "open-item.list", "kind",
            // Amended by docs/specs/refunds.md RF51 (#401): the two refund kinds.
            ["sales-invoice", "sales-credit-memo", "payment", "purchase-invoice", "purchase-credit-memo", "vendor-refund", "customer-refund"],
            ["Sales invoice", "Sales credit memo", "Payment", "Purchase invoice", "Purchase credit memo", "Refund from vendor", "Refund to customer"],
            ["Müügiarve", "Müügi kreeditarve", "Makse", "Ostuarve", "Ostu kreeditarve", "Hankija tagasimakse", "Tagasimakse kliendile"]
        },
        { "open-item.list", "status", ["open", "closed", "reversed"], ["Open", "Closed", "Reversed"], ["Avatud", "Suletud", "Storneeritud"] },
        { "inbox.items", "status", ["new", "done", "dismissed"], ["New", "Done", "Dismissed"], ["Uus", "Valmis", "Kõrvale jäetud"] },
        { "identity.people", "status", ["active", "invited", "revoked"], ["Active", "Invited", "Revoked"], ["Aktiivne", "Kutsutud", "Eemaldatud"] },
    };

    [Theory]
    [MemberData(nameof(OptionColumns))]
    public void LV2_columns_of_a_fixed_list_carry_their_options_with_labels_in_both_languages(string name, string column, string[] values, string[] en, string[] et)
    {
        // [SCENARIO] LV2: open items show "Purchase invoice", not "purchase-invoice"; the filter bar offers the options.
        var field = Column(UiQueries(Shipped())[name], column);
        var options = Arr(field["options"]).Select(Obj).ToArray();

        Assert.Equal("enum", Str(field["type"]));
        Assert.Equal(values, options.Select(o => Str(o["value"])));
        Assert.Equal(en, options.Select(o => Str(Obj(o["label"])["en"])));
        Assert.Equal(et, options.Select(o => Str(Obj(o["label"])["et"])));
    }

    [Theory]
    [InlineData("account.list", "blocked")]
    [InlineData("account.list", "directPosting")]
    [InlineData("resource.list", "blocked")]
    [InlineData("project-entry.list", "billable")]
    [InlineData("schedule.list", "enabled")]
    public void LV3_yes_no_columns_are_filters_of_type_boolean(string name, string column)
    {
        var query = UiQueries(Shipped())[name];

        Assert.Equal("boolean", Str(Column(query, column)["type"]));
        Assert.Contains(column, List(query, "filters"));
    }

    [Theory]
    [InlineData("open-item.list", "kind")]
    [InlineData("project-entry.list", "kind")]
    [InlineData("contract.list", "interval")]
    [InlineData("project.list", "billingMethod")]
    [InlineData("tax-category.list", "treatment")]
    [InlineData("accounting-period.list", "status")]
    [InlineData("account.list", "category")]
    [InlineData("e-invoice.inbound-list", "status")]
    [InlineData("schedule.list", "lastOutcome")]
    public void LV2_every_option_filter_of_the_bar_has_options(string name, string column)
    {
        var query = UiQueries(Shipped())[name];

        Assert.Contains(column, List(query, "filters"));
        Assert.True(Column(query, column)["options"] is JsonArray { Count: > 0 }, $"{name}.{column} must carry its options.");
    }

    // ---- LV50, LV51: the shipped views' filter bars --------------------------------------------------------------

    private static Dictionary<string, JsonElement> Views() =>
        ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()).Views
            .Select(v => JsonElement.Parse(v))
            .ToDictionary(v => v.GetProperty("id").GetString()!, StringComparer.Ordinal);

    private static string[] ViewFilters(JsonElement view) =>
        view.TryGetProperty("filters", out var filters) ? [.. filters.EnumerateArray().Select(f => f.GetProperty("field").GetString()!)] : [];

    /// <summary>
    /// What the bar can show of a query: equality filters on an option, boolean or single-date column (#544) or with a
    /// lookup (a picker, docs/specs/filter-pickers.md section 4, amending LV50), then the ranges, each in the query's order.
    /// </summary>
    private static string[] Showable(JsonObject query)
    {
        var columns = Arr(query["columns"]).Select(Obj).ToDictionary(c => Str(c["name"]), StringComparer.Ordinal);
        var pickers = query["filterLookups"] is JsonObject lookups ? lookups.Select(p => p.Key).ToHashSet(StringComparer.Ordinal) : [];
        var equality = List(query, "filters").Where(f => pickers.Contains(f) || (columns.TryGetValue(f, out var c) && (c["options"] is JsonArray { Count: > 0 } || Str(c["type"]) is "boolean" or "date")));
        return [.. equality, .. List(query, "ranges")];
    }

    public static TheoryData<string, string[]> ShippedFilters => new()
    {
        { "open-item.list", ["kind", "partyKind", "partyId", "currency", "status", "postingDate", "dueDate"] }, // filter-pickers.md section 4 (#367)
        { "account.list", ["category", "blocked", "directPosting"] },
        { "tax-category.list", ["treatment"] },
        { "accounting-period.list", ["status", "start"] },
        { "project.list", ["billingMethod"] },
        { "resource.list", ["blocked"] },
        { "project-entry.list", ["projectCode", "kind", "billable", "status", "date"] },
        { "contract.list", ["customerId", "interval", "startDate"] },
        { "contact.list", ["kind"] },
        { "crm.opportunity-list", ["contactId", "status", "expectedCloseDate"] },
        { "sales.quote-list", ["customerId", "status", "quoteDate", "validUntil"] },
        { "e-invoice.inbound-list", ["status"] },
        { "inbox.items", ["status"] },
        { "schedule.list", ["enabled", "lastOutcome"] },
        { "identity.people", ["status"] },
        { "sales.invoice-list", ["customerId", "status", "postingDate"] },
        { "purchase.invoice-list", ["vendorId", "status", "postingDate"] },
        { "sales.credit-memo-list", ["customerId", "postingDate"] },
        { "purchase.credit-memo-list", ["vendorId", "postingDate"] },
        { "planning.requirements", ["itemNo", "locationCode", "asOf"] },
        { "planning.proposals", ["itemNo", "locationCode", "asOf"] },
    };

    [Theory]
    [MemberData(nameof(ShippedFilters))]
    public void LV51_the_shipped_views_show_their_filters(string view, string[] filters)
    {
        // [SCENARIO] LV51: the filters each grid view ships (order-insensitive here; LV50 pins the order).
        Assert.Equal(Sorted(filters), Sorted(ViewFilters(Views()[view])));
    }

    [Fact]
    public void LV50_every_grid_view_shows_exactly_the_filters_its_query_can_show_in_the_querys_order()
    {
        // [SCENARIO] LV50: a query with an option, yes/no or date filter never has a view without the bar, and no view
        // names a filter the bar cannot show (a text equality filter, a filter of another query).
        var queries = UiQueries(Shipped());
        var problems = new List<string>();
        var checkedViews = 0;
        foreach (var view in Views().Values.Where(v => v.GetProperty("kind").GetString() == "grid"))
        {
            var id = view.GetProperty("id").GetString()!;
            var query = queries[view.GetProperty("query").GetString()!];
            var expected = Showable(query);
            var actual = ViewFilters(view);
            checkedViews++;
            if (!expected.SequenceEqual(actual, StringComparer.Ordinal))
            {
                problems.Add($"{id}: shows [{string.Join(", ", actual)}], its query can show [{string.Join(", ", expected)}]");
            }
        }

        Assert.True(checkedViews >= 25, $"only {checkedViews} grid views were checked");
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    // ---- LV5-LV9: REST refusals ------------------------------------------------------------------------------------

    [Theory]
    [InlineData("/queries/account.list?blocked=yes", "blocked")]
    [InlineData("/queries/account.list?blocked=True", "blocked")]
    [InlineData("/queries/account.list?blocked=", "blocked")]
    [InlineData("/queries/account.list?directPosting=1", "directPosting")]
    [InlineData("/queries/resource.list?blocked=no", "blocked")]
    public async Task LV5_a_yes_no_filter_takes_true_or_false_exactly(string path, string field)
    {
        await using var books = await SeededBooks.StartAsync(seed: false);

        var error = await books.RefusedAsync(path);

        Assert.Equal((ContractErrorCodes.QueryInvalidFilter, field), (error.Code, error.Field));
    }

    [Theory]
    [InlineData("kind=invoice", "kind")]
    [InlineData("kind=Sales-invoice", "kind")]
    [InlineData("status=paid", "status")]
    [InlineData("dueDateFrom=1.11.2026", "dueDateFrom")]
    [InlineData("postingDateTo=2026-02-30", "postingDateTo")]
    public async Task LV6_open_items_refuse_a_kind_status_or_date_that_is_not_one(string parameter, string field)
    {
        await using var books = await SeededBooks.StartAsync(seed: false);

        var error = await books.RefusedAsync("/queries/open-item.list?" + parameter);

        Assert.Equal((ContractErrorCodes.QueryInvalidFilter, field), (error.Code, error.Field));
    }

    [Theory]
    [InlineData("sort=amount")]
    [InlineData("sort=remaining")]
    [InlineData("sort=kind")]
    public async Task LV6_open_items_refuse_a_sort_they_cannot_do_naming_the_sortable_columns(string parameter)
    {
        await using var books = await SeededBooks.StartAsync(seed: false);

        var error = await books.RefusedAsync("/queries/open-item.list?" + parameter);

        Assert.Equal((ContractErrorCodes.QueryInvalidSort, "sort"), (error.Code, error.Field));
        Assert.Contains("dueDate", error.Message, StringComparison.Ordinal);
        Assert.Contains("partyName", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LV7_q_on_a_related_only_list_is_an_unknown_filter()
    {
        await using var books = await SeededBooks.StartAsync(seed: false);

        var error = await books.RefusedAsync("/queries/crm.interaction-list?q=call");

        Assert.Equal((ContractErrorCodes.QueryUnknownFilter, "q"), (error.Code, error.Field));
    }

    [Theory]
    [InlineData("/queries/project.list?interval=monthly", "interval")]
    [InlineData("/queries/project.list?startFrom=2026-01-01", "startFrom")]
    [InlineData("/queries/accounting-period.list?q=2026", "q")]
    [InlineData("/queries/currency.list?status=open", "status")]
    public async Task LV8_a_parameter_of_another_list_is_an_unknown_filter(string path, string field)
    {
        await using var books = await SeededBooks.StartAsync(seed: false);

        var error = await books.RefusedAsync(path);

        Assert.Equal((ContractErrorCodes.QueryUnknownFilter, field), (error.Code, error.Field));
    }

    [Theory]
    [InlineData("/queries/e-invoice.inbound-list?q=a-1&status=received&sort=-receivedAt")]
    [InlineData("/queries/inbox.items?q=p1&status=new&kind=other&sort=fileName")]
    [InlineData("/queries/schedule.list?q=rates&enabled=false&lastOutcome=missed&sort=-name")]
    [InlineData("/queries/identity.people?q=mari&status=invited&sort=-email")]
    [InlineData("/queries/accounting-period.list?status=closed&startFrom=2026-04-01&startTo=2026-06-30&sort=start")]
    public async Task LV37_LV39_the_lists_without_seeded_rows_take_their_parameters(string path)
    {
        // [SCENARIO] LV37-LV39 on REST: every parameter of section 1 is accepted (200), not refused as unknown.
        await using var books = await SeededBooks.StartAsync(seed: false);

        _ = await books.AllAsync(path[(path.IndexOf('?', StringComparison.Ordinal) + 1)..], path[9..path.IndexOf('?', StringComparison.Ordinal)]);
    }

    [Theory]
    [InlineData("&sort=-name")]
    [InlineData("&q=web")]
    [InlineData("&billingMethod=fixed-price")]
    public async Task LV9_a_cursor_of_a_list_read_in_memory_continues_only_its_own_query(string other)
    {
        // [SCENARIO] LV9: project.list?sort=name&limit=1 hands out a cursor that its own query follows; with another sort,
        // search or filter it is 400 query.invalid-paging, never a page from a wrong position.
        await using var books = await SeededBooks.StartAsync(seed: true);
        const string First = "/queries/project.list?sort=name&limit=1";
        using var first = await books.Client.GetAsync(First, Ct);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var after = "&after=" + Uri.EscapeDataString(Assert.Single(first.Headers.GetValues(ReadPaths.NextPageHeader)));

        var second = await books.OkAsync(First + after);
        Assert.Single(second);
        var error = await books.RefusedAsync(First + other + after);

        Assert.Equal((ContractErrorCodes.QueryInvalidPaging, "after"), (error.Code, error.Field));
    }

    // ---- LV40: every list on REST -----------------------------------------------------------------------------------

    public static TheoryData<string> SeededLists => new()
    {
        "open-item.list", "account.list", "currency.list", "calendar.list", "customer-posting-group.list", "vendor-posting-group.list",
        "product-posting-group.list", "general-posting-setup.list", "tax-category.list", "accounting-period.list", "number-series.list",
        "project.list", "resource.list", "project-entry.list", "contract.list", "contact.list", "crm.opportunity-list", "sales.quote-list",
    };

    [Theory]
    [MemberData(nameof(SeededLists))]
    public async Task LV40_search_filters_ranges_and_sorts_give_exactly_the_matching_rows_of_the_list(string name)
    {
        // [SCENARIO] LV40: for each list of the table, every searchable column, every filter value present, every range
        // and every sortable column in both directions, against the list's own unfiltered rows.
        await using var books = await SeededBooks.StartAsync(seed: true);
        var declaration = Declaration(name);
        var all = await books.AllAsync("", name);
        Assert.True(all.Count >= 2, $"{name}: the seed gives at least two rows, got {all.Count}");
        var selective = 0;

        // The default order.
        var (defaultField, defaultDescending) = Parse(declaration.DefaultSort!);
        AssertOrdered(name, all, defaultField, defaultDescending);

        // Search: a word start of a row's value; the matches keep the list's order. Nothing matches "zzqx".
        foreach (var column in declaration.Search)
        {
            var q = SearchTextFor(all, declaration, column);
            if (q is null)
            {
                continue;
            }

            var expected = Ids(all.Where(r => declaration.Search.Any(c => Matches(r[c], q))));
            var got = Ids(await books.AllAsync("q=" + Uri.EscapeDataString(q), name));
            Assert.True(expected.SequenceEqual(got), $"{name}?q={q}: expected [{string.Join(", ", expected)}], got [{string.Join(", ", got)}]");
            selective += expected.Length < all.Count ? 1 : 0;
        }

        if (declaration.Search.Length > 0)
        {
            Assert.Empty(await books.AllAsync("q=zzqx", name));
        }

        // Equality filters: each value present (statuses of open items choose another index, LV12: tested in the module).
        foreach (var filter in declaration.Filters.Where(f => !(name == "open-item.list" && f == "status")))
        {
            foreach (var value in all.Select(r => FilterValue(r[filter])).OfType<string>().Distinct(StringComparer.Ordinal).Take(4))
            {
                var expected = Ids(all.Where(r => FilterValue(r[filter]) == value));
                var got = Ids(await books.AllAsync(filter + "=" + Uri.EscapeDataString(value), name));
                Assert.True(expected.SequenceEqual(got), $"{name}?{filter}={value}: expected [{string.Join(", ", expected)}], got [{string.Join(", ", got)}]");
                selective += expected.Length < all.Count ? 1 : 0;
            }
        }

        // Ranges: inclusive at both ends, either end optional.
        foreach (var range in declaration.Ranges)
        {
            var dates = all.Select(r => r[range]?.GetValue<string>()).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            Assert.True(dates.Length >= 2, $"{name}: the seed gives at least two {range} values");
            var from = dates[dates.Length / 2];
            var to = dates[(dates.Length - 1) / 2];
            foreach (var (parameters, keep) in new (string, Func<string, bool>)[]
            {
                ($"{range}From={from}", d => string.CompareOrdinal(d, from) >= 0),
                ($"{range}To={to}", d => string.CompareOrdinal(d, to) <= 0),
                ($"{range}From={dates[0]}&{range}To={dates[0]}", d => d == dates[0]),
                ($"{range}From={dates[^1]}&{range}To={dates[0]}", _ => false),
            })
            {
                var expected = Ids(all.Where(r => r[range]?.GetValue<string>() is { } d && keep(d)));
                var got = Ids(await books.AllAsync(parameters, name));
                Assert.True(expected.SequenceEqual(got), $"{name}?{parameters}: expected [{string.Join(", ", expected)}], got [{string.Join(", ", got)}]");
                selective += expected.Length < all.Count ? 1 : 0;
            }
        }

        // Sorts: every row once, ordered by the column; descending is the exact reverse.
        foreach (var column in declaration.Sortable)
        {
            var ascending = await books.AllAsync("sort=" + column, name);
            var descending = await books.AllAsync("sort=-" + column, name);
            Assert.Equal(Ids(all).Order(StringComparer.Ordinal), Ids(ascending).Order(StringComparer.Ordinal));
            AssertOrdered(name, ascending, column, descending: false);
            Assert.Equal(Ids(ascending).Reverse(), Ids(descending));
        }

        Assert.True(declaration.Search.Length + declaration.Filters.Length + declaration.Ranges.Length == 0 || selective > 0, $"{name}: no search, filter or range of the seed narrowed the list");
    }

    private static (string Field, bool Descending) Parse(string sort) => sort.StartsWith('-') ? (sort[1..], true) : (sort, false);

    private static string[] Ids(IEnumerable<JsonObject> rows) => [.. rows.Select(r => Str(r["id"]))];

    private static string? FilterValue(JsonNode? node) => node switch
    {
        null => null,
        JsonValue v when v.GetValueKind() == JsonValueKind.True => "true",
        JsonValue v when v.GetValueKind() == JsonValueKind.False => "false",
        JsonValue v when v.GetValueKind() == JsonValueKind.String => v.GetValue<string>(),
        _ => null,
    };

    /// <summary>The spec's search (LU10): the text from a word start of the value starts with q, case-insensitive.</summary>
    private static bool Matches(JsonNode? value, string q) =>
        FilterValue(value) is { } text && ListKeys.Matches(new LookupOption(text, text), q);

    /// <summary>A word start of a row's value in <paramref name="column"/> that narrows the list when one does.</summary>
    private static string? SearchTextFor(List<JsonObject> all, ListDeclaration declaration, string column)
    {
        string? any = null;
        foreach (var row in all)
        {
            if (FilterValue(row[column]) is not { } text)
            {
                continue;
            }

            foreach (var word in text.Split([' ', '-', '.', '@', ',', '/', ':', '(', ')'], StringSplitOptions.RemoveEmptyEntries))
            {
                var q = word.Length > 4 ? word[..4] : word;
                any ??= q;
                var count = all.Count(r => declaration.Search.Any(c => Matches(r[c], q)));
                if (count > 0 && count < all.Count)
                {
                    return q;
                }
            }
        }

        return any;
    }

    private static readonly HashSet<string> OrdinalColumns = new(["no", "code", "businessGroup", "productGroup", "projectCode", "prefix"], StringComparer.Ordinal);

    /// <summary>
    /// The sort keys that hold only a three-character prefix of a person's name (personal-data decision 3, ADR 0026
    /// item 5): such a list sorts by the prefix, then by number, so only the prefix order is checked here.
    /// </summary>
    private static readonly HashSet<(string List, string Column)> PersonalPrefixColumns = [("open-item.list", "partyName"), ("sales.quote-list", "customerName")];

    /// <summary>
    /// Section 1 "Orders": numbers in number order (a quote revision "SQ-2/2" as SQ-2 revision 2), codes ordinal, dates by
    /// date, personal names by their three-character prefix, other text in the company's collation (section 7: the
    /// Estonian demo company sorts in the Estonian alphabet).
    /// </summary>
    private static int CompareColumn(string list, string column, JsonNode? a, JsonNode? b)
    {
        var x = FilterValue(a);
        var y = FilterValue(b);
        if (x is null || y is null)
        {
            return (x is null ? 0 : 1) - (y is null ? 0 : 1);
        }

        if (column == "number")
        {
            var (px, nx, rx) = SplitNumber(x);
            var (py, ny, ry) = SplitNumber(y);
            var c = string.CompareOrdinal(px, py);
            return c != 0 ? c : nx != ny ? nx.CompareTo(ny) : rx.CompareTo(ry);
        }

        if (PersonalPrefixColumns.Contains((list, column)))
        {
            return EstonianAlphabetModel.Compare(EstonianAlphabetModel.Prefix(x), EstonianAlphabetModel.Prefix(y));
        }

        if (column == "receivedAt")
        {
            return DateTimeOffset.Parse(x, CultureInfo.InvariantCulture).CompareTo(DateTimeOffset.Parse(y, CultureInfo.InvariantCulture));
        }

        // Text in the company's collation (list-usability-2 section 7, #327): the seeded company is the Estonian demo
        // company, so the Estonian alphabet (Õ before Ä), no longer upper-cased ordinal.
        return OrdinalColumns.Contains(column) || IsIsoDate(x)
            ? string.CompareOrdinal(x, y)
            : EstonianAlphabetModel.Compare(x, y);
    }

    private static bool IsIsoDate(string text) => DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    private static (string Prefix, long Number, long Revision) SplitNumber(string shown)
    {
        var slash = shown.LastIndexOf('/');
        var revision = slash > 0 && long.TryParse(shown[(slash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var r) ? r : 1;
        var text = slash > 0 ? shown[..slash] : shown;
        var i = text.Length;
        while (i > 0 && char.IsAsciiDigit(text[i - 1]))
        {
            i--;
        }

        return (text[..i], i < text.Length && text.Length - i < 18 ? long.Parse(text[i..], CultureInfo.InvariantCulture) : 0, revision);
    }

    private static void AssertOrdered(string name, List<JsonObject> rows, string column, bool descending)
    {
        for (var i = 1; i < rows.Count; i++)
        {
            var c = CompareColumn(name, column, rows[i - 1][column], rows[i][column]);
            Assert.True(descending ? c >= 0 : c <= 0, $"{name} by {(descending ? "-" : "")}{column}: row {i} ({rows[i - 1][column]?.ToJsonString()}) and row {i + 1} ({rows[i][column]?.ToJsonString()}) are out of order");
        }
    }

    // ---- The host --------------------------------------------------------------------------------------------------

    /// <summary>
    /// The real host on the in-memory kernel with the Estonian demo company and, when seeded, at least two rows in every
    /// list of LV40 (section 2's examples where they fit).
    /// </summary>
    private sealed class SeededBooks : IAsyncDisposable
    {
        private static readonly Guid Puit = new("00000000-0000-4000-8000-0000003640a1");
        private static readonly Guid Aknad = new("00000000-0000-4000-8000-0000003640a2");
        private static readonly Guid Tarnija = new("00000000-0000-4000-8000-0000003640b1");
        private static readonly Guid Mari = new("00000000-0000-4000-8000-0000003640c1");
        private static readonly Guid Jaan = new("00000000-0000-4000-8000-0000003640c2");
        private static readonly Guid PohjaContact = new("00000000-0000-4000-8000-0000003640d1");
        private static readonly Guid AknadContact = new("00000000-0000-4000-8000-0000003640d2");
        private static readonly Guid MariContact = new("00000000-0000-4000-8000-0000003640d3");

        private readonly WebApplication _app;

        private SeededBooks(WebApplication app)
        {
            _app = app;
            Client = app.GetTestClient();
        }

        public HttpClient Client { get; }

        private static DateOnly Nov(int day) => new(2026, 11, day);

        public static async Task<SeededBooks> StartAsync(bool seed)
        {
            var modules = global::NewDay.Server.Distribution.Modules().ToArray();
            var kernel = new InMemoryKernel(modules);
            var context = new CommandContext(DevelopmentCallerContext.Tenant, DevelopmentCallerContext.Company, new Actor("seed", ActorKind.System));
            Given(kernel, context, EstonianDemoCompany.Plan(DevelopmentCallerContext.Company.Value, 2026));
            if (seed)
            {
                // A person: time and expenses are approved by a signed-in person only.
                var person = context with { Actor = new Actor("seed-person", ActorKind.Person), Provenance = new Provenance(TestContexts.Reason) }; // #368: corrections need a reason
                foreach (var command in Seed())
                {
                    Given(kernel, person, CommandPlan.Of(command));
                }
            }

            var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
            builder.WebHost.UseTestServer();
            builder.Services.AddSingleton<IKernel>(kernel);
            var app = builder.Build();
            app.MapNewDay();
            await app.StartAsync(Ct);
            return new SeededBooks(app);
        }

        private static SalesLine Sale(decimal quantity, decimal price) => new("Consulting", quantity, price, EstonianPostingGroups.Services, EstonianTaxCategories.Standard);

        private static ContractLine Hosting() => new("Hosting", 1m, 49.90m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard);

        private static IEnumerable<Command> Seed()
        {
            static Guid Id() => Guid.NewGuid();
            var domestic = PartyVatTreatment.Domestic;

            // Parties.
            yield return new CreateCustomer(Id(), Puit, "Põhja Puit OÜ", EstonianPostingGroups.Domestic, 14, "10003641", "EE100003641", "Tartu mnt 1, Tallinn", VatTreatment: domestic);
            yield return new CreateCustomer(Id(), Aknad, "Aknad ja Uksed AS", EstonianPostingGroups.Domestic, 30, "10003642", "EE100003642", "Pärnu mnt 2, Tallinn", VatTreatment: domestic);
            yield return new CreateVendor(Id(), Tarnija, "Tarnija AS", EstonianPostingGroups.Domestic, 14, VatTreatment: domestic);

            // Currencies, accounts, calendars, a closed period.
            yield return new CreateCurrency(Id(), "USD", "US dollar", 2);
            yield return new CreateCurrency(Id(), "GBP", "Pound sterling", 2);
            yield return new SetExchangeRate(Id(), "USD", Nov(1), 1.08m);
            yield return new CreateAccount(Id(), "9990", "Suspense clearing", AccountCategory.Expense, DirectPosting: false);
            yield return new UpdateAccount(Id(), EstonianAccounts.ReverseChargeVatPayable, Blocked: true);
            yield return new CreateCalendar(Id(), "STANDARD", "Standard week", [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday], 8m, EstonianHolidays.SetCode);
            yield return new CreateCalendar(Id(), "SHIFT", "Shift work", [DayOfWeek.Saturday, DayOfWeek.Sunday], 12m);
            yield return new ClosePeriod(Id(), new DateOnly(2026, 6, 1));

            // Open items of every kind (section 2.1's examples).
            yield return new PostSalesInvoice(Id(), Puit, Nov(1), [Sale(1m, 100m)]);
            yield return new PostSalesInvoice(Id(), Aknad, Nov(3), [Sale(3m, 100m), Sale(1m, 50m)]);
            yield return new PostPurchaseInvoice(Id(), Tarnija, "A-100", Nov(4), Nov(4), [new PurchaseLine("Paper", 1m, 62m, EstonianAccounts.Purchases, EstonianTaxCategories.Exempt)]);
            yield return new PostSalesInvoice(Id(), Puit, Nov(10), [Sale(1m, 100m)], Currency: "USD");
            yield return new RecordReceivedPayment(Id(), Aknad, Nov(12), EstonianAccounts.Bank, 50m);
            yield return new PostSalesInvoice(Id(), Aknad, Nov(20), [Sale(1m, 100m)]);
            yield return new PostSalesCreditMemo(Id(), "SI-4", Nov(21));

            // Projects, resources, time and expenses.
            yield return new CreateResource(Id(), Mari, "Mari Maasikas", 30m, 80m, "STANDARD");
            yield return new CreateResource(Id(), Jaan, "Jaan Tamm", 25.5m, 65m, "STANDARD");
            yield return new UpdateResource(Id(), Jaan, Blocked: true);
            ProjectTask[] tasks = [new("DEV", "Development"), new("PM", "Project management", Billable: false)];
            yield return new CreateProject(Id(), "WEB-1", "Acme web shop", Puit, BillingMethod.TimeAndMaterials, EstonianPostingGroups.Services, EstonianTaxCategories.Standard, tasks);
            yield return new CreateProject(Id(), "FIX-1", "Acme support contract", Puit, BillingMethod.FixedPrice, EstonianPostingGroups.Services, EstonianTaxCategories.Standard, tasks, BillingPlan: [new ProjectBillingPlanLine("F1", "November instalment", 5000m, Nov(30))]);
            yield return new CreateProject(Id(), "MS-1", "Aknad intranet", Aknad, BillingMethod.Milestones, EstonianPostingGroups.Services, EstonianTaxCategories.Standard, tasks, BillingPlan: [new ProjectBillingPlanLine("M1", "Design approved", 4000m, Nov(15))]);
            var e1 = Id();
            var x1 = Id();
            var e2 = Id();
            var e3 = Id();
            yield return new RecordProjectTime(Id(), e1, "WEB-1", "DEV", Mari, Nov(2), 6.5m, "Requirements workshop");
            yield return new RecordProjectExpense(Id(), x1, "WEB-1", "DEV", Nov(2), "Taxi to client", 18.40m, ResourceId: Mari);
            yield return new RecordProjectTime(Id(), e2, "FIX-1", "DEV", Mari, Nov(3), 8m, "Checkout page");
            yield return new RecordProjectTime(Id(), e3, "MS-1", "PM", Mari, Nov(5), 2m, "Weekly status");
            yield return new ApproveProjectEntries(Id(), [x1, e2]);
            yield return new RejectProjectEntry(Id(), e3, "Wrong project");

            // Contracts.
            yield return new CreateContract(Id(), "CT-1", Puit, "Hosting", Nov(1), BillingInterval.Monthly, BillingTiming.InAdvance, [Hosting()]);
            yield return new CreateContract(Id(), "CT-2", Aknad, "Support", new DateOnly(2026, 10, 1), BillingInterval.Quarterly, BillingTiming.InAdvance, [Hosting()]);
            yield return new CreateContract(Id(), "CT-3", Puit, "Licences", new DateOnly(2026, 12, 1), BillingInterval.Yearly, BillingTiming.InAdvance, [Hosting()]);

            // Contacts, opportunities, quotes.
            yield return new CreateContact(Id(), PohjaContact, ContactKind.Company, "Põhja Puit OÜ", Email: "info@pohjapuit.ee");
            yield return new CreateContact(Id(), AknadContact, ContactKind.Company, "Aknad AS", Email: "info@aknad.ee");
            yield return new CreateContact(Id(), MariContact, ContactKind.Person, "Mari Maasikas", PohjaContact, "CFO", "mari@pohjapuit.ee");
            var erp = Id();
            yield return new CreateOpportunity(Id(), Id(), "Website rebuild", PohjaContact, 12_000m, new DateOnly(2026, 12, 15));
            yield return new CreateOpportunity(Id(), erp, "ERP rollout", AknadContact, 40_000m, new DateOnly(2027, 1, 31));
            yield return new CreateOpportunity(Id(), Id(), "Support", MariContact, 3_000m, Nov(30));
            yield return new WinOpportunity(Id(), erp, Nov(20));
            var sq2 = Id();
            var sq3 = Id();
            yield return new CreateSalesQuote(Id(), Id(), Puit, Nov(5), Nov(30), [Sale(1m, 100m)]);
            yield return new CreateSalesQuote(Id(), sq2, Aknad, Nov(10), Nov(20), [Sale(2m, 100m)]);
            yield return new CreateSalesQuote(Id(), sq3, Puit, Nov(12), new DateOnly(2026, 12, 12), [Sale(3m, 100m)]);
            yield return new IssueSalesQuote(Id(), sq2);
            yield return new IssueSalesQuote(Id(), sq3);
            yield return new AcceptSalesQuote(Id(), sq3, Nov(13));
            yield return new ReviseSalesQuote(Id(), sq2);
            yield return new IssueSalesQuote(Id(), sq2);
        }

        private static void Given(InMemoryKernel kernel, CommandContext context, CommandPlan plan)
        {
            var result = kernel.Execute(context, plan);
            Assert.True(result.Committed && result.Succeeded, $"Test setup {ContractNameAttribute.Of(plan.Commands[0].GetType())} must commit; got " + KernelJson.Canonical(result.Errors));
        }

        public async Task<JsonArray> OkAsync(string path)
        {
            using var response = await Client.GetAsync(path, Ct);
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {path} must answer 200; got {(int)response.StatusCode}: {text}");
            return Arr(JsonNode.Parse(text));
        }

        /// <summary>Every row of <paramref name="query"/> with <paramref name="parameters"/>, 7 per page, through X-Next-After.</summary>
        public async Task<List<JsonObject>> AllAsync(string parameters, string query)
        {
            var rows = new List<JsonObject>();
            string? after = null;
            for (var guard = 0; guard < 200; guard++)
            {
                var path = $"/queries/{query}?limit=7" + (parameters.Length > 0 ? "&" + parameters : "") + (after is null ? "" : "&after=" + Uri.EscapeDataString(after));
                using var response = await Client.GetAsync(path, Ct);
                var text = await response.Content.ReadAsStringAsync(Ct);
                Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {path} must answer 200; got {(int)response.StatusCode}: {text}");
                rows.AddRange(Arr(JsonNode.Parse(text)).Select(Obj));
                if (!response.Headers.TryGetValues(ReadPaths.NextPageHeader, out var next))
                {
                    return rows;
                }

                after = Assert.Single(next);
            }

            throw new InvalidOperationException($"{query}?{parameters} did not end within 200 pages.");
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
}
