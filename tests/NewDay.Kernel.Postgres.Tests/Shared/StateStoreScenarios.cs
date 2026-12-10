using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// ADR 0008 item 3: the read surface reads committed current state through <see cref="IStateStore"/>, which
/// both kernels implement over what handlers read (records, event-stream projections, sync projection rows).
/// One stream, or a keyset page of a category by key prefix in ordinal key order. Record reads, list queries
/// and lookups are built on it, so a wrong order, a leaking prefix or a skipped key here shows up as a wrong
/// customer list or an invoice of another company on screen.
/// </summary>
public abstract class StateStoreScenarios(IKernelFactory factory)
{
    private const string Customers = ToyCustomerModule.Category;

    private static Guid Id() => Guid.NewGuid();

    private static ToyCustomer Card(string name) => new(name, null, 14);

    private static CreateToyCustomer Create(string no, string? name = null) => new(Id(), no, name ?? "Customer " + no, null, 14);

    private static TenantId Tenant => Ctx.Tenant;

    private static IStateStore Store(IKernelUnderTest kernel) => kernel switch
    {
        InMemoryUnderTest memory => memory.Inner,
        PostgresUnderTest postgres => postgres.Inner,
        _ => throw new InvalidOperationException("Unknown kernel under test: " + kernel.GetType().Name),
    };

    private static string[] Keys(IEnumerable<StateRow> rows) => [.. rows.Select(r => r.Stream.Key)];

    /// <summary>Customers whose keys sort differently by ordinal, culture and length, plus look-alikes that must not match prefix "a:".</summary>
    private async Task<IKernelUnderTest> StartWithCustomersAsync()
    {
        var kernel = await factory.StartAsync(PartTwoModules.All());
        await kernel.GivenAsync(
            Create("a:2"), Create("b:1"), Create("a:10"), Create("a:a"), Create("ab:1"), Create("a:1"), Create("a:B"),
            new OpenAccount(Id(), "a:1", "An account with a customer's key, in another category"));
        return kernel;
    }

    // ---- one stream ------------------------------------------------------------------------------

    [Fact]
    public async Task A_record_is_read_with_its_current_version_and_state()
    {
        // [SCENARIO] A record opened right after a save shows it (ADR 0008 item 3: reads are as of the last
        // commit). The version is the number of saves, so the record's header and its History tab agree.
        await using var kernel = await factory.StartAsync(PartTwoModules.All());
        await kernel.GivenAsync(Create("K1", "Acme Ltd"));
        var k1 = ToyCustomerModule.Customer("K1");

        Assert.Equal(new StateRow(k1, 1, Card("Acme Ltd")), await Store(kernel).GetStateAsync(Tenant, k1, Ct));

        await kernel.GivenAsync(new UpdateToyCustomer(Id(), "K1", "Acme Group Ltd", null, 14));

        Assert.Equal(new StateRow(k1, 2, Card("Acme Group Ltd")), await Store(kernel).GetStateAsync(Tenant, k1, Ct));
    }

    [Fact]
    public async Task An_event_stream_is_read_as_its_projection_with_the_number_of_events_folded()
    {
        // [SCENARIO] Posted documents are event streams: the read must return the folded state (what the
        // handler would read), not the events, and the version counts the events (open + two deposits = 3).
        await using var kernel = await factory.StartAsync(PartTwoModules.All());
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"), new Deposit(Id(), "A", 100m), new Deposit(Id(), "A", 25m));

        var row = await Store(kernel).GetStateAsync(Tenant, ToyModule.Account("A"), Ct);

        Assert.Equal(new StateRow(ToyModule.Account("A"), 3, new ToyAccount("A", "Alice", 125m)), row);
    }

    [Fact]
    public async Task A_synchronous_projection_row_is_read_like_any_state()
    {
        // [SCENARIO] The store covers everything a handler reads with Get, sync projection rows included:
        // credit used by account A after one 400 invoice, version 1.
        await using var kernel = await factory.StartAsync(PartTwoModules.All());
        await kernel.GivenAsync(ToyInvoiceSeries(), new OpenAccount(Id(), "A", "Alice"), new IssueInvoice(Id(), "A", 400m));

        var row = await Store(kernel).GetStateAsync(Tenant, ToyCreditModule.Used("A"), Ct);

        Assert.Equal(new StateRow(ToyCreditModule.Used("A"), 1, new ToyCreditUsed("A", 400m, 1)), row);
    }

    [Fact]
    public async Task A_stream_or_record_that_does_not_exist_reads_as_null()
    {
        // [SCENARIO] GET /records answers 404 record.not-found for a missing record; the store must say
        // "none" (null), not throw and not return an empty state.
        await using var kernel = await factory.StartAsync(PartTwoModules.All());
        await kernel.GivenAsync(Create("K1"));

        Assert.Null(await Store(kernel).GetStateAsync(Tenant, ToyCustomerModule.Customer("K2"), Ct));
        Assert.Null(await Store(kernel).GetStateAsync(Tenant, ToyModule.Account("K1"), Ct));
    }

    // ---- a category by key prefix -------------------------------------------------------------------

    [Fact]
    public async Task A_category_is_listed_by_key_prefix_in_ordinal_key_order()
    {
        // [SCENARIO] Lists are per company: the prefix "{company}:" must return exactly that company's keys.
        // "ab:1" and "b:1" do not start with "a:", and the toy account keyed "a:1" is another category. The order
        // is ordinal (a:1 < a:10 < a:2 < a:B < a:a), never culture order, so both kernels page identically and
        // a keyset cursor never skips or repeats a row.
        await using var kernel = await StartWithCustomersAsync();

        var rows = await Store(kernel).ListStatesAsync(Tenant, Customers, "a:", after: null, limit: 100, Ct);

        Assert.Equal(["a:1", "a:10", "a:2", "a:B", "a:a"], Keys(rows));
        Assert.All(rows, r => Assert.Equal(Customers, r.Stream.Category));
        Assert.Equal(new StateRow(ToyCustomerModule.Customer("a:10"), 1, Card("Customer a:10")), rows[1]);
    }

    [Fact]
    public async Task An_empty_prefix_lists_every_key_of_the_category()
    {
        // [SCENARIO] A tenant-wide read (e.g. the company list) passes an empty prefix: every record of the
        // category, still in ordinal order, and still no row of another category.
        await using var kernel = await StartWithCustomersAsync();

        var rows = await Store(kernel).ListStatesAsync(Tenant, Customers, "", after: null, limit: 100, Ct);

        Assert.Equal(["a:1", "a:10", "a:2", "a:B", "a:a", "ab:1", "b:1"], Keys(rows));
    }

    [Fact]
    public async Task Limit_and_after_page_through_the_keys_without_skipping_or_repeating()
    {
        // [SCENARIO] Keyset paging: limit caps the page and "after" continues strictly after the last key seen.
        // Walking pages of two from the start must give every key once, in order; a cursor that is not itself
        // a key ("a:15") continues at the next greater key.
        await using var kernel = await StartWithCustomersAsync();
        var store = Store(kernel);

        var first = await store.ListStatesAsync(Tenant, Customers, "a:", after: null, limit: 2, Ct);
        var second = await store.ListStatesAsync(Tenant, Customers, "a:", after: first[^1].Stream.Key, limit: 2, Ct);
        var third = await store.ListStatesAsync(Tenant, Customers, "a:", after: second[^1].Stream.Key, limit: 2, Ct);
        var beyond = await store.ListStatesAsync(Tenant, Customers, "a:", after: "a:a", limit: 2, Ct);
        var between = await store.ListStatesAsync(Tenant, Customers, "a:", after: "a:15", limit: 100, Ct);

        Assert.Equal(["a:1", "a:10"], Keys(first));
        Assert.Equal(["a:2", "a:B"], Keys(second));
        Assert.Equal(["a:a"], Keys(third));
        Assert.Empty(beyond);
        Assert.Equal(["a:2", "a:B", "a:a"], Keys(between));
    }

    [Fact]
    public async Task A_prefix_is_matched_literally_not_as_a_pattern()
    {
        // [SCENARIO] Keys are any text without '/', so a prefix may contain '_' or '%'. Matching it as a SQL
        // LIKE pattern would let "x_" match "xy:1" - another company's rows in a list. Only literal prefixes match.
        await using var kernel = await factory.StartAsync(PartTwoModules.All());
        await kernel.GivenAsync(Create("x_:1"), Create("xy:1"), Create("p%:1"), Create("pq:1"));
        var store = Store(kernel);

        Assert.Equal(["x_:1"], Keys(await store.ListStatesAsync(Tenant, Customers, "x_", null, 100, Ct)));
        Assert.Equal(["p%:1"], Keys(await store.ListStatesAsync(Tenant, Customers, "p%", null, 100, Ct)));
    }

    [Fact]
    public async Task A_category_with_no_states_lists_nothing()
    {
        // [SCENARIO] An empty company has an empty list, not an error.
        await using var kernel = await factory.StartAsync(PartTwoModules.All());

        Assert.Empty(await Store(kernel).ListStatesAsync(Tenant, Customers, "", null, 10, Ct));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task A_limit_below_one_is_refused(int limit)
    {
        // [SCENARIO] IStateStore: limit is at least 1. Zero would be an endless loop for a reader that pages
        // until a short page; it must be refused, not answered with an empty page.
        await using var kernel = await factory.StartAsync(PartTwoModules.All());

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Store(kernel).ListStatesAsync(Tenant, Customers, "", null, limit, Ct));
    }

    // ---- ReadScope helpers over the store ------------------------------------------------------------

    [Fact]
    public async Task AllStates_reads_every_matching_state_in_key_order_up_to_the_maximum()
    {
        // [SCENARIO] ADR 0008 item 3: small lists are read whole (bounded) and sorted in memory. The helper
        // returns the matching rows in key order and stops at the bound rather than reading without limit.
        await using var kernel = await StartWithCustomersAsync();
        var scope = Scope(kernel);

        var all = await scope.AllStatesAsync(Customers, "a:", max: 5000, Ct);
        var capped = await scope.AllStatesAsync(Customers, "a:", max: 3, Ct);

        Assert.Equal(["a:1", "a:10", "a:2", "a:B", "a:a"], Keys(all));
        Assert.Equal(["a:1", "a:10", "a:2"], Keys(capped));
    }

    [Fact]
    public async Task The_scope_prefix_is_the_company_id_and_a_colon()
    {
        // [SCENARIO] Every company-scoped key starts with the company id in "D" format and ':' (SalesStreams);
        // the scope's prefix must be exactly that, or a list would match no rows or another company's.
        await using var kernel = await factory.StartAsync(PartTwoModules.All());

        Assert.Equal(Ctx.Company.Value.ToString("D") + ":", Scope(kernel).CompanyPrefix);
    }

    [Fact]
    public async Task Balance_is_the_partys_primary_ledger_balance_in_the_scopes_company()
    {
        // [SCENARIO] ADR 0008 item 4: a customer record's balance comes from the ledger, so it is the number its
        // explain panel lists. C has 100 + 50 in the primary ledger; the 999 in parallel ledger X and C's sale in
        // another company must not count; D has 70; a party without lines is 0.
        await using var kernel = await factory.StartAsync(new PartyLedgerModule());
        var day = new DateOnly(2026, 11, 1);
        await kernel.GivenAsync(
            new PostSale(Id(), "S1", "C", day, 100m),
            new PostSale(Id(), "S2", "C", day, 50m, ParallelParty: "C"),
            new PostSale(Id(), "S3", "D", day, 70m));
        await kernel.GivenAsync(OtherCompany(), new PostSale(Id(), "S1", "C", day, 1000m));
        var scope = Scope(kernel);

        Assert.Equal(150m, await scope.BalanceAsync(PartyLedgerModule.Customer("C"), Ct));
        Assert.Equal(70m, await scope.BalanceAsync(PartyLedgerModule.Customer("D"), Ct));
        Assert.Equal(0m, await scope.BalanceAsync(PartyLedgerModule.Customer("nobody"), Ct));
    }

    private static ReadScope Scope(IKernelUnderTest kernel) =>
        new(Ctx.Tenant, Ctx.Company, Store(kernel), new UnusedReadModels(), new ExplainService(kernel.Catalog, kernel.History));

    /// <summary>The scope's read models; these scenarios read none, so any use is a failure.</summary>
    private sealed class UnusedReadModels : IReadModelStore
    {
        public Task<TRow?> GetAsync<TRow>(string model, string key, CancellationToken cancellationToken = default)
            where TRow : class => throw new InvalidOperationException("These reads must not use read models.");

        public Task<IReadOnlyList<ReadModelRow<TRow>>> ListAsync<TRow>(string model, string? after = null, int limit = 100, CancellationToken cancellationToken = default)
            where TRow : class => throw new InvalidOperationException("These reads must not use read models.");

        public Task<ReadModelStatus> StatusAsync(string model, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("These reads must not use read models.");
    }
}

public sealed class InMemoryStateStoreScenarios() : StateStoreScenarios(new InMemoryKernelFactory());

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresStateStoreScenarios(PostgresServer server) : StateStoreScenarios(new PostgresKernelFactory(server));
