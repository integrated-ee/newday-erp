using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Modules.Manufacturing.Tests.OperationsWeb;

/// <summary>
/// Reads of docs/specs/operations-web.md (#504) against the in-memory kernel: a query by name with search, sort, ranges and
/// equality filters, paged through its cursors with the O(page) bound checked, rows compared as JSON (so members this spec
/// adds, e.g. <c>description</c> on <c>stock.position</c>, are read by their wire name without a compile-time type), records
/// and lookups. "Today" is the spec's 20 Nov 2026 (<see cref="ReadScope.Today"/>). A copy of the Inventory tests' kit (NewDay.Modules.Inventory.Tests.OperationsWeb), renamed where the module kits have the same name.
/// </summary>
internal static class OperationsWebReads
{
    public static readonly DateOnly Today = new(2026, 11, 20);

    private static readonly JsonSerializerOptions RowJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) },
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static ReadScope ReadScopeOf(InMemoryKernel kernel, IStateStore? store = null, CompanyId? company = null) =>
        new(TestContexts.Default.Tenant, company ?? TestContexts.Default.Company, store ?? kernel, kernel, kernel.Explainer())
        {
            Committed = kernel,
            Today = Today,
        };

    public static Dictionary<string, string> Filters(params (string Key, string Value)[] filters) =>
        filters.ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);

    /// <summary>A request: equality filters, search, sort (<c>-field</c> descending) and date ranges by field.</summary>
    public static QueryRequest Request(
        IReadOnlyDictionary<string, string>? filters = null,
        string? q = null,
        string? sort = null,
        int limit = 50,
        params (string Field, DateOnly? From, DateOnly? To)[] ranges) =>
        new(filters ?? new Dictionary<string, string>(), null, limit)
        {
            Search = q,
            Sort = sort is null ? null : new QuerySort(sort.TrimStart('-'), sort.StartsWith('-')),
            Ranges = ranges.ToDictionary(r => r.Field, r => new QueryRange(r.From, r.To), StringComparer.Ordinal),
        };

    public static QueryDefinition QueryOf(InMemoryKernel kernel, string name) =>
        kernel.Catalog.Queries.SingleOrDefault(q => q.Name == name)
            ?? throw new Xunit.Sdk.XunitException($"The module must register the query '{name}' (operations-web.md).");

    public static Task<QueryPage> PageAsync(InMemoryKernel kernel, string query, QueryRequest request, IStateStore? store = null, CompanyId? company = null) =>
        QueryOf(kernel, query).Read(ReadScopeOf(kernel, store, company), request, Ct);

    /// <summary>A row as its wire JSON (camelCase members, kebab-case enum values).</summary>
    public static JsonObject WireJson(object row) => JsonSerializer.SerializeToNode(row, row.GetType(), RowJson)!.AsObject();

    /// <summary>
    /// Every row through the cursors. With <paramref name="bounded"/> each page reads at most
    /// <see cref="PagedReadProbe.Bound"/> states (O(page)); otherwise (a filtering scan) at most
    /// <see cref="ListIndexReads.ScanBudget"/> index rows a page (LU14, LU69).
    /// </summary>
    public static async Task<List<JsonObject>> RowsAsync(InMemoryKernel kernel, string query, QueryRequest? request = null, bool bounded = true, CompanyId? company = null)
    {
        var next = request ?? Request();
        var rows = new List<JsonObject>();
        var store = new CountingStateStore(kernel);
        for (var guard = 0; guard < 100_000; guard++)
        {
            store.Reset();
            var page = await PageAsync(kernel, query, next, store, company);
            Assert.True(page.Rows.Count <= next.Limit, $"{query}: a page of {next.Limit} has {page.Rows.Count} rows.");
            if (bounded)
            {
                Assert.True(store.StatesRead <= PagedReadProbe.Bound(next.Limit), $"{query}: a page of {next.Limit} read {store.StatesRead} states (bound {PagedReadProbe.Bound(next.Limit)}).");
            }
            else
            {
                Assert.True(store.IndexRows <= ListIndexReads.ScanBudget, $"{query}: a scan page read {store.IndexRows} index rows (budget {ListIndexReads.ScanBudget}).");
            }

            rows.AddRange(page.Rows.Select(WireJson));
            if (page.Next is null)
            {
                return rows;
            }

            next = next with { After = page.Next };
        }

        throw new Xunit.Sdk.XunitException(query + " did not end.");
    }

    public static string Txt(JsonObject row, string member) =>
        row[member] is JsonValue v && v.TryGetValue<string>(out var s) ? s : throw new Xunit.Sdk.XunitException($"Row has no text member '{member}': {row.ToJsonString()}");

    public static string? Opt(JsonObject row, string member) =>
        row.TryGetPropertyValue(member, out var node)
            ? node is null ? null : node is JsonValue v && v.TryGetValue<string>(out var s) ? s : node.ToJsonString()
            : throw new Xunit.Sdk.XunitException($"Row has no member '{member}': {row.ToJsonString()}");

    public static decimal Num(JsonObject row, string member) =>
        row[member] is JsonValue v ? v.GetValue<decimal>() : throw new Xunit.Sdk.XunitException($"Row has no number '{member}': {row.ToJsonString()}");

    public static decimal? NumOpt(JsonObject row, string member) =>
        row.TryGetPropertyValue(member, out var node)
            ? node is null ? null : node.GetValue<decimal>()
            : throw new Xunit.Sdk.XunitException($"Row has no member '{member}': {row.ToJsonString()}");

    public static bool Bool(JsonObject row, string member) =>
        row[member] is JsonValue v ? v.GetValue<bool>() : throw new Xunit.Sdk.XunitException($"Row has no boolean '{member}': {row.ToJsonString()}");

    public static string[] Col(IEnumerable<JsonObject> rows, string member) => [.. rows.Select(r => Txt(r, member))];

    public static async Task<JsonObject?> RecordOrNullAsync(InMemoryKernel kernel, string entity, string id, CompanyId? company = null)
    {
        var record = kernel.Catalog.RecordReads.SingleOrDefault(r => r.Entity == entity)
            ?? throw new Xunit.Sdk.XunitException($"The module must register the record '{entity}' (operations-web.md).");
        var snapshot = await record.Read(ReadScopeOf(kernel, null, company), id, Ct);
        return snapshot is null ? null : WireJson(snapshot.Values);
    }

    public static async Task<JsonObject> RecordAsync(InMemoryKernel kernel, string entity, string id, CompanyId? company = null) =>
        await RecordOrNullAsync(kernel, entity, id, company) ?? throw new Xunit.Sdk.XunitException($"{entity}/{id} must exist.");

    public static async Task<IReadOnlyList<LookupOption>> LookupAsync(InMemoryKernel kernel, string entity, string text, IReadOnlyDictionary<string, string>? filters = null, CompanyId? company = null)
    {
        var lookup = kernel.Catalog.Lookups.SingleOrDefault(l => l.Entity == entity)
            ?? throw new Xunit.Sdk.XunitException($"The module must register the lookup '{entity}' (operations-web.md).");
        return await lookup.SearchAsync(ReadScopeOf(kernel, null, company), new LookupRequest(text, LookupDefinition.DefaultLimit, filters ?? new Dictionary<string, string>()), Ct);
    }

    /// <summary>The refusal of a read: a <see cref="QueryRefusedException"/> with its typed error.</summary>
    public static async Task<TypedError> RefusedAsync(InMemoryKernel kernel, string query, QueryRequest request)
    {
        var error = await Assert.ThrowsAsync<QueryRefusedException>(() => PageAsync(kernel, query, request));
        return error.Error;
    }

    /// <summary>Every list read of every query name: the text of all pages, for replay comparisons (L26, OW92).</summary>
    public static async Task<string> ListsTextAsync(InMemoryKernel kernel, int limit, params (string Query, IReadOnlyDictionary<string, string>? Filters)[] lists)
    {
        var parts = new List<string>();
        foreach (var (query, filters) in lists)
        {
            var rows = await RowsAsync(kernel, query, Request(filters, limit: limit), bounded: false);
            parts.Add(query + ":" + new JsonArray([.. rows]).ToJsonString());
        }

        return string.Join('\n', parts);
    }
}

/// <summary>Records each stream a read loads (<see cref="IStateStore.GetStateAsync"/>), to count party reads per page (OW39a).</summary>
internal sealed class RecordingStateStore(IStateStore inner) : IStateStore
{
    private readonly List<StreamId> _reads = [];

    public IReadOnlyList<StreamId> Reads
    {
        get
        {
            lock (_reads)
            {
                return [.. _reads];
            }
        }
    }

    public int IndexRows { get; private set; }

    public void Reset()
    {
        lock (_reads)
        {
            _reads.Clear();
        }

        IndexRows = 0;
    }

    public Task<StateRow?> GetStateAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default)
    {
        lock (_reads)
        {
            _reads.Add(stream);
        }

        return inner.GetStateAsync(tenant, stream, cancellationToken);
    }

    public Task<IReadOnlyList<StateRow>> ListStatesAsync(TenantId tenant, string category, string keyPrefix, string? after, int limit, CancellationToken cancellationToken = default) =>
        inner.ListStatesAsync(tenant, category, keyPrefix, after, limit, cancellationToken);

    public async Task<IReadOnlyList<ListIndexRow>> ListIndexAsync(TenantId tenant, ListIndexRead read, CancellationToken cancellationToken = default)
    {
        var rows = await inner.ListIndexAsync(tenant, read, cancellationToken).ConfigureAwait(false);
        IndexRows += rows.Count;
        return rows;
    }

    public Task<long?> LastNumberAsync(TenantId tenant, CompanyId company, string series, CancellationToken cancellationToken = default) =>
        inner.LastNumberAsync(tenant, company, series, cancellationToken);
}

/// <summary>An array member of a row, or a test failure naming it.</summary>
internal static class RowArrays
{
    public static JsonArray Arr(this JsonObject row, string member) =>
        row[member] as JsonArray ?? throw new Xunit.Sdk.XunitException($"Row has no array member '{member}': {row.ToJsonString()}");
}
