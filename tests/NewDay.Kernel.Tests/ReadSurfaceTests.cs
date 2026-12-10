using NewDay.Kernel.Tests.Toy;

namespace NewDay.Kernel.Tests;

/// <summary>A row of a test query: <c>id</c>, a name and one equality filter.</summary>
public sealed record ToyAccountRow(
    [Hidden] string Id,
    [Label("en", "Name")] string Name,
    [Filter] string OwnerId,
    [Label("en", "Balance"), Money] decimal Balance);

/// <summary>A row type without an <c>Id</c>: no row of it could open a record.</summary>
public sealed record RowWithoutId(string Name);

/// <summary>The view of a test record.</summary>
public sealed record ToyAccountView(string Name, decimal Balance);

/// <summary>
/// ADR 0008 item 3: small lists are read whole, sorted and paged in memory with <see cref="QueryPaging"/>.
/// The paging is keyset (the cursor names the last row seen), so a list that changes between two pages
/// never shows a row twice or skips one, which offset paging would.
/// </summary>
public sealed class QueryPagingTests
{
    private sealed record Row(string Key);

    private static QueryRequest Request(int limit, string? after = null) => new(new Dictionary<string, string>(), after, limit);

    private static string[] Keys(QueryPage page) => [.. page.Rows.Cast<Row>().Select(r => r.Key)];

    private static QueryPage Page(IEnumerable<Row> rows, QueryRequest request) => QueryPaging.Page(rows, r => r.Key, request);

    private static Row[] Rows(params string[] keys) => [.. keys.Select(k => new Row(k))];

    [Fact]
    public void Rows_come_back_sorted_by_the_key_in_ordinal_order()
    {
        // [SCENARIO] Rows arrive in any order (a read collects them from the store); the page is ordered by the
        // read's sort key, ordinally: "A" < "B" < "a" < "b". Culture order (a A b B) would differ between
        // servers and make cursors unreliable.
        var page = Page(Rows("b", "a", "B", "A"), Request(10));

        Assert.Equal(["A", "B", "a", "b"], Keys(page));
        Assert.Null(page.Next);
    }

    [Fact]
    public void A_cursor_continues_after_the_last_row_and_the_last_page_has_no_next()
    {
        // [SCENARIO] Pages of two over five rows: 2 + 2 + 1, every row once, in order. The header X-Next-After is
        // sent only when more rows follow, so the last page's Next is null.
        var rows = Rows("k5", "k3", "k1", "k4", "k2");

        var first = Page(rows, Request(2));
        var second = Page(rows, Request(2, first.Next));
        var third = Page(rows, Request(2, second.Next));

        Assert.Equal(["k1", "k2"], Keys(first));
        Assert.NotNull(first.Next);
        Assert.Equal(["k3", "k4"], Keys(second));
        Assert.NotNull(second.Next);
        Assert.Equal(["k5"], Keys(third));
        Assert.Null(third.Next);
    }

    [Fact]
    public void A_page_that_ends_exactly_at_the_last_row_has_no_next()
    {
        // [SCENARIO] "Next when more follow": four rows in pages of two end on the second page. A cursor there
        // would make the UI fetch an empty third page.
        var rows = Rows("k1", "k2", "k3", "k4");

        var second = Page(rows, Request(2, Page(rows, Request(2)).Next));

        Assert.Equal(["k3", "k4"], Keys(second));
        Assert.Null(second.Next);
    }

    [Fact]
    public void A_row_added_before_the_cursor_does_not_shift_the_next_page()
    {
        // [SCENARIO] Keyset, not offset: after reading k1, k2 a new row k0 is posted. The next page must start
        // at k3; offset paging would show k2 again.
        var first = Page(Rows("k1", "k2", "k3", "k4"), Request(2));

        var second = Page(Rows("k0", "k1", "k2", "k3", "k4"), Request(2, first.Next));

        Assert.Equal(["k3", "k4"], Keys(second));
    }

    [Fact]
    public void No_rows_is_an_empty_last_page()
    {
        // [SCENARIO] A company without invoices lists nothing and offers no next page.
        var page = Page([], Request(100));

        Assert.Empty(page.Rows);
        Assert.Null(page.Next);
    }

    [Fact]
    public void A_cursor_that_is_not_one_this_paging_made_is_not_answered_with_rows()
    {
        // [SCENARIO] ADR 0008 item 5: an "after" that is not a cursor of the query is refused (400
        // query.invalid-paging), so a client with a corrupted cursor learns it instead of silently getting a
        // wrong page. Assumption (the signature does not say how Page signals it): Page throws, and the
        // endpoint maps the failure to query.invalid-paging; the endpoint test pins the wire answer.
        var rows = Rows("k1", "k2");
        var valid = Page(rows, Request(1, Page(rows, Request(1)).Next));
        Assert.Equal(["k2"], Keys(valid));

        var failure = Record.Exception(() => Page(rows, Request(10, "%%% not a cursor %%%")));

        Assert.NotNull(failure);
        Assert.IsNotType<NotImplementedException>(failure);
    }
}

/// <summary>
/// ADR 0008 items 1-2: modules register record reads and queries as definitions whose metadata is generated
/// from the view and row types. Bad names are refused when the definition is made, so they never reach a
/// route or the contracts.
/// </summary>
public sealed class ReadDefinitionTests
{
    private static Task<RecordSnapshot?> NoRecord(ReadScope scope, string id, CancellationToken ct) => Task.FromResult<RecordSnapshot?>(null);

    private static Task<QueryPage> NoRows(ReadScope scope, QueryRequest request, CancellationToken ct) => Task.FromResult(new QueryPage([], null));

    [Fact]
    public void A_record_read_keeps_its_entity_category_and_view_type()
    {
        var read = RecordReadDefinition.For<ToyAccountView>("toy-account", "toy.account", NoRecord);

        Assert.Equal(("toy-account", "toy.account", typeof(ToyAccountView)), (read.Entity, read.Category, read.ViewType));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Toy-Account")]
    [InlineData("toy.account")]
    [InlineData("toy account")]
    [InlineData("toy/account")]
    public void A_malformed_entity_name_is_refused(string entity)
    {
        // [SCENARIO] The entity is a route segment (/records/{entity}/{id}) and a lookup name: lowercase letters,
        // digits and '-' only, so it can never collide with a path or a contract name.
        Assert.ThrowsAny<ArgumentException>(() => RecordReadDefinition.For<ToyAccountView>(entity, "toy.account", NoRecord));
    }

    [Fact]
    public void A_query_keeps_its_name_entity_and_row_type_and_its_filters_come_from_the_row()
    {
        // [SCENARIO] Design rule 5: filters are declared once, on the row type ([Filter]); the query's filter
        // list is generated from it as camelCase names, and an unmarked column is not a filter.
        var query = QueryDefinition.For<ToyAccountRow>("toy.account-list", "toy-account", NoRows);

        Assert.Equal(("toy.account-list", "toy-account", typeof(ToyAccountRow)), (query.Name, query.Entity, query.RowType));
        Assert.Equal(["ownerId"], query.Filters);
        Assert.Equal(ReadScopeKind.Company, query.Scope);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Toy.AccountList")]
    [InlineData("toy account list")]
    [InlineData("toy/account-list")]
    public void A_malformed_query_name_is_refused(string name)
    {
        // [SCENARIO] Query names are route segments shaped like contract names (lowercase, dotted).
        Assert.ThrowsAny<ArgumentException>(() => QueryDefinition.For<ToyAccountRow>(name, "toy-account", NoRows));
    }

    [Fact]
    public void A_query_row_without_an_id_is_refused()
    {
        // [SCENARIO] A row's id opens its record; a row type without one could never link anywhere.
        Assert.ThrowsAny<ArgumentException>(() => QueryDefinition.For<RowWithoutId>("toy.account-list", "toy-account", NoRows));
    }
}

/// <summary>
/// ADR 0008 item 1: the catalog collects the read surface of every module and checks names are unique, so two
/// modules can never both answer <c>/records/customer</c> or <c>/queries/customer.list</c> - which one won would
/// depend on registration order.
/// </summary>
public sealed class CatalogReadRegistrationTests
{
    private static Task<RecordSnapshot?> NoRecord(ReadScope scope, string id, CancellationToken ct) => Task.FromResult<RecordSnapshot?>(null);

    private static Task<QueryPage> NoRows(ReadScope scope, QueryRequest request, CancellationToken ct) => Task.FromResult(new QueryPage([], null));

    private static Task<IReadOnlyList<LookupOption>> NoOptions(ReadScope scope, string text, int limit, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<LookupOption>>([]);

    private static RecordReadDefinition AccountRecord() => RecordReadDefinition.For<ToyAccountView>("toy-account", "toy.account", NoRecord);

    private static QueryDefinition AccountList() => QueryDefinition.For<ToyAccountRow>("toy.account-list", "toy-account", NoRows);

    private const string FormView = """{ "id": "toy.account-form", "kind": "form", "command": "toy.open-account" }""";

    /// <summary>The toy module and a read module registering the account record, its list, a lookup and a view.</summary>
    private static IModule[] Valid(string name = "reads") =>
        [new ToyModule(), new Reads(name, b => b.RecordRead(AccountRecord()).Query(AccountList()).Lookup(new LookupDefinition("toy-account", NoOptions)).View(FormView))];

    private static void RefusedNaming(string subject, params IModule[] modules)
    {
        var failure = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build(modules));
        Assert.Contains(failure.Problems, p => p.Contains(subject, StringComparison.Ordinal));
    }

    [Fact]
    public void The_catalog_lists_the_registered_reads_in_registration_order()
    {
        // [SCENARIO] The read endpoints and GET /views, /contracts serve exactly what the modules registered.
        var catalog = ModuleCatalog.Build(
        [
            .. Valid(),
            new Reads("more", b => b.Query(QueryDefinition.For<ToyAccountRow>("toy.account-archive", "toy-account", NoRows)).View("""{ "id": "toy.account-grid", "kind": "grid" }""")),
        ]);

        Assert.Equal(["toy-account"], catalog.RecordReads.Select(r => r.Entity));
        Assert.Equal(["toy.account-list", "toy.account-archive"], catalog.Queries.Select(q => q.Name));
        Assert.Equal(["toy-account"], catalog.Lookups.Select(l => l.Entity));
        Assert.Equal(2, catalog.Views.Count);
        Assert.Contains("toy.account-form", catalog.Views[0], StringComparison.Ordinal);
        Assert.Contains("toy.account-grid", catalog.Views[1], StringComparison.Ordinal);
    }

    [Fact]
    public void A_catalog_without_reads_has_empty_lists()
    {
        var catalog = ModuleCatalog.Build([new ToyModule()]);

        Assert.Empty(catalog.RecordReads);
        Assert.Empty(catalog.Queries);
        Assert.Empty(catalog.Lookups);
        Assert.Empty(catalog.Views);
    }

    [Fact]
    public void Two_record_reads_of_one_entity_are_refused_at_startup() =>
        RefusedNaming("toy-account", [.. Valid(), new Reads("other", b => b.RecordRead(AccountRecord()))]);

    [Fact]
    public void Two_queries_of_one_name_are_refused_at_startup() =>
        RefusedNaming("toy.account-list", [.. Valid(), new Reads("other", b => b.Query(AccountList()))]);

    [Fact]
    public void Two_lookups_of_one_entity_are_refused_at_startup() =>
        RefusedNaming("toy-account", [.. Valid(), new Reads("other", b => b.Lookup(new LookupDefinition("toy-account", NoOptions)))]);

    [Fact]
    public void Two_views_with_one_id_are_refused_at_startup() =>
        RefusedNaming("toy.account-form", [.. Valid(), new Reads("other", b => b.View("""{ "id": "toy.account-form", "kind": "grid" }"""))]);

    [Theory]
    [InlineData("not json")]
    [InlineData("""[{ "id": "toy.view" }]""")]
    [InlineData("""{ "kind": "form" }""")]
    [InlineData("""{ "id": 7 }""")]
    [InlineData("""{ "id": "" }""")]
    [InlineData("""{ "id": null }""")]
    public void A_view_that_is_not_a_json_object_with_a_string_id_is_refused(string json)
    {
        // [SCENARIO] IModuleBuilder.View: a view is a JSON object with a non-empty string id (web ADR 0004
        // item 8); the web app keys views by id, so anything else is refused where it is registered.
        Exception? refused = null;
        var module = new Reads("views", b => refused = Record.Exception(() => b.View(json)));

        try
        {
            ModuleCatalog.Build([module]);
        }
        catch (ModuleCatalogException)
        {
            // The catalog may also report it; what matters is that View itself refused.
        }

        Assert.IsAssignableFrom<ArgumentException>(refused);
    }

    private sealed class Reads(string name, Action<IModuleBuilder> register) : IModule
    {
        public string Name => name;

        public void Register(IModuleBuilder builder) => register(builder);
    }
}
