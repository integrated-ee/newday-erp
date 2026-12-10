using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Modules.Manufacturing.Tests.ProductionWeb;

/// <summary>
/// Reads of docs/specs/production-web.md (#517) against the in-memory kernel, by wire name (camelCase members, kebab-case
/// enum values), so the reshaped <c>production-order</c> view and the new rows are read without a compile-time type: a
/// query by name with search, sort, ranges and filters, paged through its cursors with the O(page) bound or the scan
/// budget checked; records; lookups; the actions a record offers (their <c>when</c>, <c>unless</c> and <c>whenPresent</c>
/// conditions over the record's values) and the command an action's prefill builds, as the web's <c>prefillFor</c> does.
/// "Today" is <see cref="ReadScope.Today"/>; each scenario names its date.
/// </summary>
internal static class ProductionWebKit
{
    private static readonly JsonSerializerOptions RowJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) },
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static ReadScope ScopeOf(InMemoryKernel kernel, DateOnly today, IStateStore? store = null, CompanyId? company = null) =>
        new(TestContexts.Default.Tenant, company ?? TestContexts.Default.Company, store ?? kernel, kernel, kernel.Explainer())
        {
            Committed = kernel,
            Today = today,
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

    public static QueryDefinition QueryOf(ModuleCatalog catalog, string name) =>
        catalog.Queries.SingleOrDefault(q => q.Name == name)
            ?? throw new Xunit.Sdk.XunitException($"The modules must register the query '{name}' (production-web.md).");

    public static Task<QueryPage> PageAsync(InMemoryKernel kernel, string query, QueryRequest request, DateOnly today, IStateStore? store = null, CompanyId? company = null) =>
        QueryOf(kernel.Catalog, query).Read(ScopeOf(kernel, today, store, company), request, Ct);

    /// <summary>A row as its wire JSON (camelCase members, kebab-case enum values).</summary>
    public static JsonObject WireJson(object row) => JsonSerializer.SerializeToNode(row, row.GetType(), RowJson)!.AsObject();

    /// <summary>
    /// Every row through the cursors. With <paramref name="bounded"/> each page reads at most
    /// <see cref="PagedReadProbe.Bound"/> states (O(page)); otherwise (a filtering scan) at most
    /// <see cref="ListIndexReads.ScanBudget"/> index rows a page (LU14).
    /// </summary>
    public static async Task<List<JsonObject>> RowsAsync(InMemoryKernel kernel, string query, DateOnly today, QueryRequest? request = null, bool bounded = true, CompanyId? company = null)
    {
        var (rows, _) = await PagesAsync(kernel, query, today, request, bounded, company);
        return rows;
    }

    /// <summary>Every row and every cursor through the pages (PW121, PW122).</summary>
    public static async Task<(List<JsonObject> Rows, List<string> Cursors)> PagesAsync(InMemoryKernel kernel, string query, DateOnly today, QueryRequest? request = null, bool bounded = true, CompanyId? company = null)
    {
        var next = request ?? Request();
        var rows = new List<JsonObject>();
        var cursors = new List<string>();
        var store = new CountingStateStore(kernel);
        for (var guard = 0; guard < 100_000; guard++)
        {
            store.Reset();
            var page = await PageAsync(kernel, query, next, today, store, company);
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
                return (rows, cursors);
            }

            cursors.Add(page.Next);
            next = next with { After = page.Next };
        }

        throw new Xunit.Sdk.XunitException(query + " did not end.");
    }

    public static async Task<TypedError> RefusedAsync(InMemoryKernel kernel, string query, QueryRequest request, DateOnly today)
    {
        var error = await Assert.ThrowsAsync<QueryRefusedException>(() => PageAsync(kernel, query, request, today));
        return error.Error;
    }

    public static RecordReadDefinition RecordOf(InMemoryKernel kernel, string entity) =>
        kernel.Catalog.RecordReads.SingleOrDefault(r => r.Entity == entity)
            ?? throw new Xunit.Sdk.XunitException($"The modules must register the record '{entity}' (production-web.md).");

    public static async Task<JsonObject?> RecordOrNullAsync(InMemoryKernel kernel, string entity, string id, DateOnly today, CompanyId? company = null, IStateStore? store = null)
    {
        var snapshot = await RecordOf(kernel, entity).Read(ScopeOf(kernel, today, store, company), id, Ct);
        return snapshot is null ? null : WireJson(snapshot.Values);
    }

    public static async Task<JsonObject> RecordAsync(InMemoryKernel kernel, string entity, string id, DateOnly today, CompanyId? company = null) =>
        await RecordOrNullAsync(kernel, entity, id, today, company) ?? throw new Xunit.Sdk.XunitException($"{entity}/{id} must exist.");

    public static async Task<IReadOnlyList<LookupOption>> LookupAsync(InMemoryKernel kernel, string entity, string text, DateOnly today, IReadOnlyDictionary<string, string>? filters = null, CompanyId? company = null, IStateStore? store = null)
    {
        var lookup = kernel.Catalog.Lookups.SingleOrDefault(l => l.Entity == entity)
            ?? throw new Xunit.Sdk.XunitException($"The modules must register the lookup '{entity}' (production-web.md).");
        return await lookup.SearchAsync(ScopeOf(kernel, today, store, company), new LookupRequest(text, LookupDefinition.DefaultLimit, filters ?? new Dictionary<string, string>()), Ct);
    }

    // ---- reading values by wire name ------------------------------------------------------------------------------------

    public static string Txt(JsonObject row, string member) =>
        row[member] is JsonValue v && v.TryGetValue<string>(out var s) ? s : throw new Xunit.Sdk.XunitException($"No text member '{member}': {row.ToJsonString()}");

    public static string? Opt(JsonObject row, string member) =>
        row.TryGetPropertyValue(member, out var node)
            ? node is null ? null : node is JsonValue v && v.TryGetValue<string>(out var s) ? s : node.ToJsonString()
            : throw new Xunit.Sdk.XunitException($"No member '{member}': {row.ToJsonString()}");

    public static decimal Num(JsonObject row, string member) =>
        row[member] is JsonValue v ? v.GetValue<decimal>() : throw new Xunit.Sdk.XunitException($"No number '{member}': {row.ToJsonString()}");

    public static decimal? NumOpt(JsonObject row, string member) =>
        row.TryGetPropertyValue(member, out var node)
            ? node is null ? null : node.GetValue<decimal>()
            : throw new Xunit.Sdk.XunitException($"No member '{member}': {row.ToJsonString()}");

    public static bool Bool(JsonObject row, string member) =>
        row[member] is JsonValue v ? v.GetValue<bool>() : throw new Xunit.Sdk.XunitException($"No boolean '{member}': {row.ToJsonString()}");

    public static JsonObject[] Arr(JsonObject row, string member) =>
        row[member] is JsonArray a ? [.. a.Select(n => n!.AsObject())] : throw new Xunit.Sdk.XunitException($"No array member '{member}': {row.ToJsonString()}");

    public static string[] Col(IEnumerable<JsonObject> rows, string member) => [.. rows.Select(r => Txt(r, member))];

    // ---- actions ----------------------------------------------------------------------------------------------------------

    /// <summary>The value of a record field as the web compares it (<c>when.equals</c>): text, a number or a boolean as text.</summary>
    private static string? FieldText(JsonObject record, string field) =>
        record[field] switch
        {
            null => null,
            JsonValue v when v.TryGetValue<string>(out var s) => s,
            JsonValue v when v.TryGetValue<bool>(out var b) => b ? "true" : "false",
            JsonNode n => n.ToJsonString(),
        };

    private static bool Present(JsonObject record, string field) =>
        FieldText(record, field) is { Length: > 0 } text && text != "[]";

    /// <summary>Is the action offered on this record by its conditions (permissions aside; the admin may run every command)?</summary>
    public static bool Holds(RecordAction action, JsonObject record) =>
        (action.WhenField is null || FieldText(record, action.WhenField) == action.WhenEquals)
        && (action.UnlessField is null || !Present(record, action.UnlessField))
        && (action.WhenPresentField is null || Present(record, action.WhenPresentField));

    /// <summary>The actions the record offers by their conditions, in order.</summary>
    public static RecordAction[] Offered(InMemoryKernel kernel, string entity, JsonObject record) =>
        [.. RecordOf(kernel, entity).Actions.Where(a => a.Each is null && Holds(a, record))];

    /// <summary>The commands of the offered actions, with the label (en) when the action has one, e.g. "Change lines".</summary>
    public static string[] OfferedLabels(InMemoryKernel kernel, string entity, JsonObject record) =>
        [.. Offered(kernel, entity, record).Select(a => a.Labels is { } l && l.TryGetValue("en", out var en) ? en : a.Command)];

    /// <summary>The single action of <paramref name="command"/> (labelled <paramref name="en"/> when given) the record type declares.</summary>
    public static RecordAction ActionOf(InMemoryKernel kernel, string entity, string command, string? en = null)
    {
        var actions = RecordOf(kernel, entity).Actions.Where(a => a.Command == command && (en is null || (a.Labels is { } l && l.TryGetValue("en", out var x) && x == en))).ToArray();
        return actions.Length == 1 ? actions[0] : throw new Xunit.Sdk.XunitException($"{entity} must declare exactly one action {command} {en}; found {actions.Length}.");
    }

    /// <summary>
    /// The command's JSON as the web's <c>prefillFor</c> builds it: <c>$self</c> the record id, <c>$today</c>, <c>=text</c>
    /// a literal, else the record field of that name (copied as it is; a list of lines by name). Fields left empty (null or
    /// absent) are not written.
    /// </summary>
    public static JsonObject Prefill(RecordAction action, string id, JsonObject record, DateOnly today)
    {
        var body = new JsonObject();
        foreach (var (field, source) in action.Prefill)
        {
            JsonNode? value = source switch
            {
                "$self" => JsonValue.Create(id),
                "$today" => JsonValue.Create(Iso(today)),
                _ when source.StartsWith('=') => JsonValue.Create(source[1..]),
                _ => record[source]?.DeepClone(),
            };
            if (value is not null)
            {
                body[field] = value;
            }
        }

        return body;
    }

    /// <summary>The command of <paramref name="name"/> read from its JSON, as REST reads it (a new command id).</summary>
    public static Command CommandFrom(InMemoryKernel kernel, string name, JsonObject body)
    {
        var type = kernel.Catalog.CommandType(name) ?? throw new Xunit.Sdk.XunitException($"No command {name}.");
        var json = Trim(type, (JsonObject)body.DeepClone());
        json["commandId"] = Guid.NewGuid().ToString("D");
        return (Command)(json.Deserialize(type, KernelJson.Options) ?? throw new Xunit.Sdk.XunitException($"{name}: {json.ToJsonString()} did not read."));
    }

    /// <summary>
    /// Keeps the members <paramref name="type"/> has, recursively into lists and objects, and drops nulls: as the web's
    /// <c>prefillFor</c> copies a record's lines "with the line fields the command has" (a record line also carries
    /// <c>consumedQuantity</c>, <c>openQuantity</c>, …).
    /// </summary>
    private static JsonObject Trim(Type type, JsonObject json)
    {
        var properties = type.GetProperties().ToDictionary(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name), p => p.PropertyType, StringComparer.Ordinal);
        foreach (var key in json.Select(p => p.Key).ToArray())
        {
            if (!properties.TryGetValue(key, out var member) || json[key] is null)
            {
                json.Remove(key);
                continue;
            }

            var inner = Nullable.GetUnderlyingType(member) ?? member;
            var element = inner.IsGenericType && inner.GetGenericArguments() is [var only] && typeof(System.Collections.IEnumerable).IsAssignableFrom(inner) ? only : null;
            if (json[key] is JsonArray array && element is not null && element.IsClass && element != typeof(string))
            {
                foreach (var item in array.OfType<JsonObject>())
                {
                    Trim(element, item);
                }
            }
            else if (json[key] is JsonObject nested && inner.IsClass && inner != typeof(string))
            {
                Trim(inner, nested);
            }
        }

        return json;
    }
}
