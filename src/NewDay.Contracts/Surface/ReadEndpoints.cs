using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>Routes of the read surface: what the web app reads besides commands, explain and history.</summary>
public static class ReadPaths
{
    /// <summary>The companies the caller may work in (<see cref="CompanyResponse"/>[]).</summary>
    public const string Companies = "/companies";

    /// <summary>The home queue of the caller's company (<see cref="QueueItemResponse"/>[]): pending approvals and open notices, newest first.</summary>
    public const string Queue = "/queue";

    /// <summary>One request that waits, or waited, for a person: <see cref="ApprovalResponse"/> (spec approval-review-card, A1).</summary>
    public const string Approval = "/approvals/{approvalId}";

    /// <summary>The installed modules' views: designed layouts and lists as JSON objects.</summary>
    public const string Views = "/views";

    /// <summary>One record: <c>GET /records/{entity}/{id}</c> answers <see cref="RecordResponse"/>.</summary>
    public const string Record = "/records/{entity}/{id}";

    /// <summary>A list query: <c>GET /queries/{name}?{filter}=value&amp;limit=&amp;after=</c> answers an array of rows.</summary>
    public const string Query = "/queries/{name}";

    /// <summary>A lookup: <c>GET /lookup/{entity}?q=&amp;limit=</c> answers <see cref="LookupOptionResponse"/>[].</summary>
    public const string Lookup = "/lookup/{entity}";

    /// <summary>The global search: <c>GET /search?q=&amp;types=&amp;limit=</c> answers <see cref="SearchResponse"/>.</summary>
    public const string Search = "/search";

    /// <summary>A principal for display: <c>GET /principals/{id}</c> answers <see cref="PrincipalResponse"/>.</summary>
    public const string Principal = "/principals/{id}";

    /// <summary>
    /// The commands the caller may run in the company of <c>X-Company-Id</c>: <c>GET /me/commands</c> answers
    /// <see cref="MyCommandsResponse"/> (spec docs/specs/ui-permissions.md U60-U65).
    /// </summary>
    public const string MyCommands = "/me/commands";

    /// <summary>The response header that carries the cursor of the next page of a query; absent on the last page.</summary>
    public const string NextPageHeader = "X-Next-After";

    /// <summary>The response header that carries a query's ASCII-escaped JSON summary when it has one (#538).</summary>
    public const string QuerySummaryHeader = "X-Query-Summary";
}

/// <summary>
/// The read surface over the installed modules' record reads, queries, lookups and views
/// (<see cref="ModuleCatalog.RecordReads"/> …): thin endpoints, every one behind the read access
/// check of <see cref="IReadAccessPolicy"/> (the company list behind <see cref="ICompanyAccess"/>).
/// Reads never write and never reach a command handler (ADR 0008).
/// </summary>
internal static partial class ReadEndpoints
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, IReadOnlySet<string>> UntrustedColumnsByType = new();
    private static readonly JsonSerializerOptions SummaryHeaderJson = new(ContractJson.Options) { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Default };

    /// <summary>The entity of the tenant-wide query behind <c>/companies</c>.</summary>
    internal const string CompanyEntity = "company";

    /// <summary>The most companies <c>/companies</c> reads from the tenant before filtering.</summary>
    private const int MaxCompanies = 100_000;

    internal static void Map(RouteGroupBuilder group)
    {
        // The generic reads are mapped from their declarations (spec mcp-parity decision 3): template, method and name
        // (the tool's) are ReadRoutes.All's, so REST, OpenAPI and the MCP tools cannot drift apart.
        foreach (var route in ReadRoutes.All)
        {
            group.MapRead(route, Handler(route.ToolName));
        }

        group.MapGet(ReadPaths.Views, (Delegate)ViewsAsync).WithName("list_views");
        group.MapGet(ReadPaths.MyCommands, (Delegate)MyCommandsAsync).WithName("list_my_commands");
    }

    /// <summary>The handler of a generic read route, by its tool name; a declared route without one stops the server.</summary>
    private static Delegate Handler(string toolName) => toolName switch
    {
        "list_companies" => (Delegate)CompaniesAsync,
        "get_queue" => (Delegate)QueueAsync,
        "query" => (Delegate)QueryAsync,
        "get_record" => (Delegate)RecordAsync,
        "lookup" => (Delegate)LookupAsync,
        "get_principal" => (Delegate)PrincipalAsync,
        "get_history" => (Delegate)ExplainEndpoints.HistoryAsync,
        "search" => (Delegate)SearchAsync,
        "get_approval" => (Delegate)ApprovalAsync,
        _ => throw new InvalidOperationException($"The read route {toolName} has no handler."),
    };

    /// <summary>
    /// The commands the caller may run in the company it names (spec docs/specs/ui-permissions.md U60-U65): those of
    /// the caller's contracts that <see cref="ICommandAccessPolicy"/> accepts, the same check simulate and execute make,
    /// so the list never differs from the server's decision (asked through <see cref="ICommandAccessPolicy.Permits"/>,
    /// which does not log a refusal per command left out). A company the caller has no role in gives an empty list.
    /// </summary>
    private static async Task<IResult> MyCommandsAsync(HttpContext http)
    {
        if (await ContractEndpoints.CallerAsync(http).ConfigureAwait(false) is not { } caller)
        {
            return ContractEndpoints.Unauthenticated();
        }

        if (caller.Context.Company.Value == Guid.Empty)
        {
            return ExplainEndpoints.Refused(StatusCodes.Status400BadRequest, new TypedError(
                AccessErrorCodes.CompanyRequired, "The commands you may run depend on the company: name it in the X-Company-Id header.", "companyId", "company-required"));
        }

        var services = http.RequestServices;
        var contracts = await CommandGateway.ContractsForAsync(services, caller, http.RequestAborted).ConfigureAwait(false);
        var policy = services.GetRequiredService<ICommandAccessPolicy>();
        // Route operations authorized like commands (attachment.upload) are listed the same way (spec file-upload decision 12):
        // those registered as services and those the declared endpoints name (spec generated-module-routes GR11).
        var declared = services.GetService<ModuleCatalog>()?.Endpoints.Select(e => e.Contract.Operation).OfType<string>() ?? [];
        var operations = services.GetServices<RouteOperation>()
            .Select(o => o.Name)
            .Concat(declared)
            .Distinct(StringComparer.Ordinal)
            .Where(name => policy.PermitsOperation(caller, name));
        var commands = contracts.Commands
            .Where(c => policy.Permits(caller, c))
            .Select(c => c.Name)
            .Concat(operations)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        return Results.Json(new MyCommandsResponse(commands), ContractJson.Options);
    }

    private static async Task<IResult> CompaniesAsync(HttpContext http)
    {
        if (await ContractEndpoints.CallerAsync(http).ConfigureAwait(false) is not { } caller)
        {
            return ContractEndpoints.Unauthenticated();
        }

        // Archived companies only on request (spec company-archive CA28, CA29, decision 11); every row says archived.
        var includeArchived = false;
        if (http.Request.Query["includeArchived"] is { Count: > 0 } given
            && (given.Count > 1 || !bool.TryParse(given[0], out includeArchived)))
        {
            return ExplainEndpoints.Refused(StatusCodes.Status400BadRequest, CommandGateway.Invalid("includeArchived must be true or false.", "includeArchived", "boolean"));
        }

        var services = http.RequestServices;
        var readable = services.GetRequiredService<ICompanyAccess>().Readable(caller);
        var query = services.GetRequiredService<ModuleCatalog>().Queries
            .FirstOrDefault(q => q.Scope == ReadScopeKind.Tenant && q.Entity == CompanyEntity);
        if (query is null)
        {
            return Json(new JsonArray());
        }

        // Tenant-wide: no company in the scope; only companies the caller may work in are listed.
        if (await ScopeOfAsync(services, caller, new CompanyId(Guid.Empty), http.RequestAborted).ConfigureAwait(false) is not { } scope)
        {
            return Unavailable();
        }

        // Every page, then the caller's companies: filtering a truncated first page could drop them.
        var rows = new List<object>();
        string? after = null;
        do
        {
            var page = await query.Read(scope, new QueryRequest(new Dictionary<string, string>(), after, QueryDefinition.MaxLimit), http.RequestAborted).ConfigureAwait(false);
            rows.AddRange(page.Rows);
            after = page.Next;
        }
        while (after is not null && rows.Count < MaxCompanies);

        // The archive records of the tenant, read fresh (no cache); a server whose kernel cannot read state has none.
        var archived = (services.GetService<IStateStore>() ?? services.GetService<IKernel>() as IStateStore) is { } states
            ? await CompanyArchive.ArchivedAsync(states, caller.Context.Tenant, http.RequestAborted).ConfigureAwait(false)
            : new HashSet<CompanyId>();
        var companies = rows
            .Select(Row)
            .Select(r => (Row: r, Id: Guid.TryParse(r["id"]?.GetValue<string>(), out var id) ? id : Guid.Empty))
            .Where(r => r.Id != Guid.Empty && readable.Contains(r.Id))
            .Select(r => new CompanyResponse(
                r.Id,
                r.Row["name"]?.GetValue<string>() ?? "",
                r.Row["registrationNumber"]?.GetValue<string>(),
                r.Row["baseCurrency"]?.GetValue<string>() ?? "",
                r.Row["country"]?.GetValue<string>() ?? "",
                r.Row["timeZone"]?.GetValue<string>(),
                archived.Contains(new CompanyId(r.Id))))
            .Where(c => includeArchived || !c.Archived)
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(c => c.Id)
            .ToArray();
        return Results.Json(companies, ContractJson.Options);
    }

    private static async Task<IResult> QueueAsync(HttpContext http, CancellationToken cancellationToken)
    {
        if (await ContractEndpoints.CallerAsync(http).ConfigureAwait(false) is not { } caller)
        {
            return ContractEndpoints.Unauthenticated();
        }

        if (ExplainEndpoints.ReadRefusal(http, caller) is { } refusal)
        {
            return refusal;
        }

        // Pages like the lists (spec policy-engine decision 13, PE72): ?limit= (default 100, at most 500) and ?after= from
        // the X-Next-After header of the previous page, which the last page leaves out.
        var limit = QueryDefinition.DefaultLimit;
        if (http.Request.Query["limit"] is { Count: > 0 } limits
            && (limits.Count > 1 || !int.TryParse(limits[0], NumberStyles.None, CultureInfo.InvariantCulture, out limit) || limit < 1 || limit > QueryDefinition.MaxLimit))
        {
            return InvalidPaging("limit", $"limit must be a whole number from 1 to {QueryDefinition.MaxLimit}.");
        }

        ListIndexCursor? after = null;
        if (http.Request.Query["after"] is { Count: > 0 } afters)
        {
            try
            {
                after = afters.Count == 1 ? ListIndexCursor.Decode(afters[0]!) : throw new FormatException("after is given more than once.");
            }
            catch (FormatException)
            {
                return InvalidPaging("after", "after is not a cursor of the queue: pass the X-Next-After header of the previous page.");
            }
        }

        // The policy engine's open items (#329), paged, and on the first page every registered source's items (#308's
        // email problems, spec email.md E34), newest first. Integration of 2 Dec: the sources are few and unpaged.
        var services = http.RequestServices;
        var kernel = services.GetService<IKernel>();
        var sources = services.GetServices<IQueueSource>().ToArray();
        var state = services.GetService<IStateStore>() ?? kernel as IStateStore;
        if (state is null && (sources.Length == 0 || after is not null))
        {
            return Results.Json(Array.Empty<QueueItemResponse>(), ContractJson.Options);
        }

        // One more than the page, to know whether another page follows.
        var rows = state is null ? [] : await state.ListIndexAsync(
            caller.Context.Tenant,
            new ListIndexRead(PolicyIndexes.QueueIndex, ListKeys.Company(caller.Context.Company), limit + 1) { After = after, Descending = true },
            cancellationToken).ConfigureAwait(false);
        var page = rows.Take(limit).ToArray();
        if (rows.Count > limit)
        {
            http.Response.Headers[ReadPaths.NextPageHeader] = page[^1].Cursor.Encode();
        }

        var catalog = services.GetRequiredService<ModuleCatalog>();
        var items = page
            .Select(r => r.Row.State)
            .OfType<QueueItemState>()
            .Select(o => QueueItem(catalog, o))
            .ToList();
        if (after is null && sources.Length > 0)
        {
            if (await ScopeOfAsync(services, caller, caller.Context.Company, cancellationToken).ConfigureAwait(false) is not { } scope)
            {
                return Unavailable();
            }

            foreach (var source in sources)
            {
                items.AddRange(await source.ItemsAsync(scope, cancellationToken).ConfigureAwait(false));
            }
        }

        return Results.Json(
            items.OrderByDescending(i => i.CreatedAt).ThenBy(i => i.Id, StringComparer.Ordinal).ToArray(),
            ContractJson.Options);
    }

    /// <summary>
    /// An open approval or notice as the queue lists it, with what it is and its title in each language (spec
    /// approval-review-card, increment A1). A problem of an <see cref="IQueueSource"/> names no kind and no labels itself.
    /// </summary>
    private static QueueItemResponse QueueItem(ModuleCatalog catalog, QueueItemState item)
    {
        var labels = RequestTitles.Of(catalog, item.Commands);
        return new QueueItemResponse(
            item.Id.ToString("D"),
            labels[ContractSet.DefaultLanguage],
            item.Commands.Count > 0 ? item.Commands[0] : null,
            new QueueActor(KernelJson.Serialize(item.Actor.Kind).Trim('"'), item.Actor.Id),
            item.OpenedAt,
            item.Status,
            item.Status switch
            {
                QueueItemState.Waiting => QueueItemKind.Approval,
                QueueItemState.Notice => QueueItemKind.Notice,
                _ => QueueItemKind.Problem,
            },
            labels);
    }

    private static async Task<IResult> ViewsAsync(HttpContext http)
    {
        if (await ContractEndpoints.CallerAsync(http).ConfigureAwait(false) is null)
        {
            return ContractEndpoints.Unauthenticated();
        }

        var views = http.RequestServices.GetRequiredService<ModuleCatalog>().Views;
        return Json(new JsonArray(views.Select(v => JsonNode.Parse(v)).ToArray()));
    }

    private static async Task<IResult> RecordAsync(HttpContext http, string entity, string id)
    {
        if (await ContractEndpoints.CallerAsync(http).ConfigureAwait(false) is not { } caller)
        {
            return ContractEndpoints.Unauthenticated();
        }

        if (ExplainEndpoints.ReadRefusal(http, caller) is { } refusal)
        {
            return refusal;
        }

        var services = http.RequestServices;
        var record = services.GetRequiredService<ModuleCatalog>().RecordReads.FirstOrDefault(r => r.Entity == entity);
        if (record is null || LocalId(id, caller.Context.Company) is not { } local)
        {
            return RecordNotFound();
        }

        if (await ScopeOfAsync(services, caller, caller.Context.Company, http.RequestAborted).ConfigureAwait(false) is not { } scope)
        {
            return Unavailable();
        }

        RecordSnapshot? snapshot;
        try
        {
            snapshot = await record.Read(scope, local, http.RequestAborted).ConfigureAwait(false);
        }
        catch (ReadLimitExceededException e)
        {
            return TooManyRows(http, e);
        }

        var policy = services.GetRequiredService<IReadAccessPolicy>();
        if (snapshot is null || policy.CheckContents(caller, snapshot.Stream, [snapshot.Values]) is not null)
        {
            return RecordNotFound();
        }

        snapshot = snapshot with { Values = OldRunErrors.Shown(snapshot.Values, caller, policy) };

        // The view, redacted by its type for a reader that does not see untrusted text (spec agent-redaction decisions 4, 10).
        var viewType = snapshot.Values.GetType();
        IReadOnlyList<string>? redacted = null;
        JsonElement values;
        if (caller.SeesUntrustedText)
        {
            values = JsonSerializer.SerializeToElement(snapshot.Values, viewType, ContractJson.Options);
        }
        else
        {
            var node = JsonSerializer.SerializeToNode(snapshot.Values, viewType, ContractJson.Options) ?? new JsonObject();
            var paths = ContractEndpoints.Redact(services, node, viewType, snapshot.Values);
            redacted = paths.Count > 0 ? paths : null;
            values = JsonSerializer.SerializeToElement(node, ContractJson.Options);
            if (redacted is not null)
            {
                // The same list as the header a list answers with, so a client reads one place for both (decision 10).
                http.Response.Headers[ContractEndpoints.RedactedFieldsHeader] = string.Join(',', redacted);
            }
        }

        return Results.Json(
            new RecordResponse(CanonicalId(record, snapshot, local), entity, snapshot.Stream.ToString(), snapshot.Version, values)
            {
                Redacted = redacted,
                Streams = snapshot.Streams is { Count: > 0 } all ? [.. all.Select(s => s.ToString())] : null,
            },
            ContractJson.Options);
    }

    private static async Task<IResult> QueryAsync(HttpContext http, string name)
    {
        if (await ContractEndpoints.CallerAsync(http).ConfigureAwait(false) is not { } caller)
        {
            return ContractEndpoints.Unauthenticated();
        }

        if (ExplainEndpoints.ReadRefusal(http, caller) is { } refusal)
        {
            return refusal;
        }

        var services = http.RequestServices;
        var catalog = services.GetRequiredService<ModuleCatalog>();
        var query = catalog.Queries.Concat(catalog.KernelQueries).FirstOrDefault(q => q.Name == name && q.Scope == ReadScopeKind.Company);
        if (query is null)
        {
            return ExplainEndpoints.Refused(StatusCodes.Status404NotFound, new TypedError(
                ContractErrorCodes.QueryNotFound, $"There is no query '{name}'.", "name", "query-exists"));
        }

        var filters = new Dictionary<string, string>(StringComparer.Ordinal);
        var ranges = new Dictionary<string, QueryRange>(StringComparer.Ordinal);
        var amountRanges = new Dictionary<string, QueryAmountRange>(StringComparer.Ordinal);
        string? after = null;
        string? search = null;
        QuerySort? sort = null;
        var limit = QueryDefinition.DefaultLimit;
        foreach (var (key, values) in http.Request.Query)
        {
            var value = values.LastOrDefault() ?? "";
            switch (key)
            {
                case "limit":
                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out limit) || limit < 1 || limit > QueryDefinition.MaxLimit)
                    {
                        return InvalidPaging("limit", $"limit must be a whole number from 1 to {QueryDefinition.MaxLimit}.");
                    }

                    break;
                case "after":
                    after = value;
                    break;

                // Search, sort and date ranges (docs/specs/slice-4/list-usability.md LU4-LU7): a list that cannot do what
                // a parameter asks refuses it, so an agent never takes an unsearched or unsorted list for an answer.
                // A redacted reader's view of a list searches only its visible members; a list whose search is all
                // untrusted has none for it, so q is refused as on a list without search (spec agent-redaction decision 7).
                case "q" when VisibleSearch(query, caller).Count > 0:
                    search = value.Trim();
                    break;
                case "sort":
                    if (TryParseSort(value, out var hidden) && !caller.SeesUntrustedText && query.Sortable.Contains(hidden.Field, StringComparer.Ordinal)
                        && UntrustedColumns(query.RowType).Contains(hidden.Field))
                    {
                        // Ordering by a hidden column leaks it (spec agent-redaction decision 7, AR41).
                        return ExplainEndpoints.Refused(StatusCodes.Status400BadRequest, new TypedError(
                            ContractErrorCodes.QueryInvalidSort,
                            $"You cannot sort by {hidden.Field}: its text is shown to people only.",
                            "sort",
                            "sort-column-visible",
                            args: ErrorArgs.Of(("column", hidden.Field))));
                    }

                    if (!TryParseSort(value, out var parsed) || !query.Sortable.Contains(parsed.Field, StringComparer.Ordinal))
                    {
                        return ExplainEndpoints.Refused(StatusCodes.Status400BadRequest, new TypedError(
                            ContractErrorCodes.QueryInvalidSort,
                            $"'{value}' is not a sort of query '{name}': give a sortable column, with a leading '-' for descending. Its sortable columns: {(query.Sortable.Count == 0 ? "none" : string.Join(", ", query.Sortable))}.",
                            "sort",
                            "query-sort"));
                    }

                    sort = parsed;
                    break;
                default:
                    if (RangeOf(query, key) is { } amount && query.AmountRanges.Contains(amount.Field, StringComparer.Ordinal))
                    {
                        // An amount range takes invariant decimal text, e.g. -12.40 (docs/specs/bank-web.md BW42, BW53).
                        if (!TryParseAmount(value, out var number))
                        {
                            return InvalidFilter(key, $"'{value}' is not an amount: give a number with a point for decimals, e.g. -12.40.");
                        }

                        var given = amountRanges.GetValueOrDefault(amount.Field) ?? new QueryAmountRange(null, null);
                        amountRanges[amount.Field] = amount.IsFrom ? given with { From = number } : given with { To = number };
                        break;
                    }

                    if (RangeOf(query, key) is { } range)
                    {
                        if (!TryParseDate(value, out var day))
                        {
                            return InvalidFilter(key, $"'{value}' is not a date of the form yyyy-MM-dd.");
                        }

                        var current = ranges.GetValueOrDefault(range.Field) ?? new QueryRange(null, null);
                        ranges[range.Field] = range.IsFrom ? current with { From = day } : current with { To = day };
                        break;
                    }

                    if (!query.Filters.Contains(key, StringComparer.Ordinal))
                    {
                        return ExplainEndpoints.Refused(StatusCodes.Status400BadRequest, new TypedError(
                            ContractErrorCodes.QueryUnknownFilter,
                            $"'{key}' is not a filter of query '{name}'. Its filters: {(query.Filters.Count == 0 ? "none" : string.Join(", ", query.Filters))}.",
                            key,
                            "query-filter"));
                    }

                    if (OptionsOf(query, key) is { Count: > 0 } options && !options.Contains(value, StringComparer.Ordinal))
                    {
                        return InvalidFilter(key, $"'{value}' is not a value of '{key}'. Its values: {string.Join(", ", options)}.");
                    }

                    // A yes/no filter takes true or false exactly (docs/specs/list-usability-2.md LV5).
                    if (IsYesNo(query, key) && value is not ("true" or "false"))
                    {
                        return InvalidFilter(key, $"'{value}' is not a value of '{key}'. Its values: true, false.");
                    }

                    filters[key] = value;
                    break;
            }
        }

        if (await ScopeOfAsync(services, caller, caller.Context.Company, http.RequestAborted).ConfigureAwait(false) is not { } scope)
        {
            return Unavailable();
        }

        QueryPage page;
        try
        {
            var request = new QueryRequest(filters, string.IsNullOrEmpty(after) ? null : after, limit)
            {
                Search = string.IsNullOrEmpty(search) ? null : search,
                Sort = sort,
                SeesUntrustedText = caller.SeesUntrustedText,
                Ranges = ranges,
                AmountRanges = amountRanges,
            };
            page = await query.Read(scope, request, http.RequestAborted).ConfigureAwait(false);
        }
        catch (QueryRefusedException e)
        {
            return ExplainEndpoints.Refused(StatusCodes.Status400BadRequest, e.Error);
        }
        catch (FormatException)
        {
            return InvalidPaging("after", "after is not a cursor of this query: pass the X-Next-After header of the previous page.");
        }
        catch (ReadLimitExceededException e)
        {
            return TooManyRows(http, e);
        }

        if (page.Next is { } next)
        {
            http.Response.Headers[ReadPaths.NextPageHeader] = next;
        }

        if (page.Summary is { } summary)
        {
            http.Response.Headers[ReadPaths.QuerySummaryHeader] = JsonSerializer.Serialize(summary, summary.GetType(), SummaryHeaderJson);
        }

        if (caller.SeesUntrustedText)
        {
            var policy = services.GetRequiredService<IReadAccessPolicy>();
            return Json(new JsonArray(page.Rows.Select(r => (JsonNode)Row(OldRunErrors.Shown(r, caller, policy))).ToArray()));
        }

        // Each row redacted by its type; the header names the row type's hidden paths (spec agent-redaction decision 10).
        var rows = new JsonArray();
        foreach (var row in page.Rows)
        {
            var node = Row(row);
            ContractEndpoints.Redact(services, node, row.GetType(), row);
            rows.Add(node);
        }

        if (ReadRedaction.Paths(query.RowType) is { Count: > 0 } paths)
        {
            http.Response.Headers[ContractEndpoints.RedactedFieldsHeader] = string.Join(',', paths);
        }

        return Json(rows);
    }

    /// <summary>The camelCase names of the row type's top-level <see cref="UntrustedTextAttribute"/> members.</summary>
    internal static IReadOnlySet<string> UntrustedColumns(Type rowType) =>
        UntrustedColumnsByType.GetOrAdd(rowType, static t =>
            ReadMembers.Of(t).Where(m => m.Has<UntrustedTextAttribute>()).Select(m => m.Name).ToHashSet(StringComparer.Ordinal));

    /// <summary>The searchable members of a query this caller's search reads: all for a reader that sees untrusted text, the visible ones otherwise.</summary>
    internal static IReadOnlyList<string> VisibleSearch(QueryDefinition query, Caller caller)
    {
        if (caller.SeesUntrustedText)
        {
            return query.Searchable;
        }

        var hidden = UntrustedColumns(query.RowType);
        return [.. query.Searchable.Where(s => !hidden.Contains(s))];
    }

    private static async Task<IResult> LookupAsync(HttpContext http, string entity, string? q, string? limit)
    {
        if (await ContractEndpoints.CallerAsync(http).ConfigureAwait(false) is not { } caller)
        {
            return ContractEndpoints.Unauthenticated();
        }

        var services = http.RequestServices;
        var lookup = services.GetRequiredService<ModuleCatalog>().Lookups.FirstOrDefault(l => l.Entity == entity);

        // A lookup that says it holds no company's data is also answered to a member who names no company, as in the form that
        // creates the first company. Every other refusal stands.
        var needsNoCompany = lookup is { HoldsNoCompanyData: true }
            && services.GetRequiredService<IReadAccessPolicy>().CheckRead(caller) is { Code: AccessErrorCodes.CompanyRequired };
        if (!needsNoCompany && ExplainEndpoints.ReadRefusal(http, caller) is { } refusal)
        {
            return refusal;
        }

        if (lookup is null)
        {
            return ExplainEndpoints.Refused(StatusCodes.Status404NotFound, new TypedError(
                ContractErrorCodes.LookupNotFound, $"There is no lookup '{entity}'.", "entity", "lookup-exists"));
        }

        var count = lookup.CodesOf is null ? LookupDefinition.DefaultLimit : int.MaxValue;
        if (limit is not null
            && (!int.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out count) || count < 1 || count > LookupDefinition.MaxLimit))
        {
            return InvalidPaging("limit", $"limit must be a whole number from 1 to {LookupDefinition.MaxLimit}.");
        }

        // q and limit are reserved; any other parameter must be a filter of the lookup, so an agent never takes an
        // unfiltered list for a filtered one (docs/specs/ui-polish.md U35, open question 7).
        var filters = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, values) in http.Request.Query)
        {
            if (key is "q" or "limit")
            {
                continue;
            }

            if (!lookup.Filters.Contains(key, StringComparer.Ordinal))
            {
                return ExplainEndpoints.Refused(StatusCodes.Status400BadRequest, new TypedError(
                    ContractErrorCodes.QueryUnknownFilter,
                    $"'{key}' is not a filter of lookup '{entity}'. Its filters: {(lookup.Filters.Count == 0 ? "none" : string.Join(", ", lookup.Filters))}.",
                    key,
                    "query-filter"));
            }

            if (values.Count > 1)
            {
                return ExplainEndpoints.Refused(StatusCodes.Status400BadRequest, new TypedError(
                    ContractErrorCodes.QueryRepeatedFilter,
                    $"'{key}' is given {values.Count} times; give a filter of lookup '{entity}' once.",
                    key,
                    "query-filter-once"));
            }

            filters[key] = values.LastOrDefault() ?? "";
        }

        if (await ScopeOfAsync(services, caller, caller.Context.Company, http.RequestAborted).ConfigureAwait(false) is not { } scope)
        {
            return Unavailable();
        }

        IReadOnlyList<LookupOption> options;
        try
        {
            options = await lookup.SearchAsync(scope, new LookupRequest((q ?? "").Trim(), count, filters), http.RequestAborted).ConfigureAwait(false);
        }
        catch (ReadLimitExceededException e)
        {
            return TooManyRows(http, e);
        }

        return Results.Json(options.Take(count).Select(o => new LookupOptionResponse(o.Id, o.Label, o.Detail)).ToArray(), ContractJson.Options);
    }

    /// <summary>
    /// The global search (docs/specs/global-search.md): <see cref="GlobalSearch"/> over the catalog's search sources the
    /// caller may read (<see cref="ISearchTypeAccess"/>). Titles and details come from visible members only (GS3), so the
    /// redactor every read answer passes hides nothing here (decision 9).
    /// </summary>
    private static async Task<IResult> SearchAsync(HttpContext http, string? q, string? types, string? limit)
    {
        if (await ContractEndpoints.CallerAsync(http).ConfigureAwait(false) is not { } caller)
        {
            return ContractEndpoints.Unauthenticated();
        }

        if (ExplainEndpoints.ReadRefusal(http, caller) is { } refusal)
        {
            return refusal;
        }

        // Every parameter is known and given once: a misspelt types would otherwise search everything.
        foreach (var (key, values) in http.Request.Query)
        {
            if (key is not ("q" or "types" or "limit"))
            {
                return ExplainEndpoints.Refused(StatusCodes.Status400BadRequest, new TypedError(
                    ContractErrorCodes.QueryUnknownFilter, $"'{key}' is not a parameter of the search. Its parameters: q, types, limit.", key, "query-filter"));
            }

            if (values.Count > 1)
            {
                return ExplainEndpoints.Refused(StatusCodes.Status400BadRequest, new TypedError(
                    ContractErrorCodes.QueryRepeatedFilter,
                    $"'{key}' is given {values.Count} times; give it once{(key == "types" ? ", the types separated by commas" : "")}.",
                    key,
                    "query-filter-once"));
            }
        }

        var count = GlobalSearch.DefaultLimit;
        if (limit is not null
            && (!int.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out count) || count < 1 || count > GlobalSearch.MaxLimit))
        {
            return InvalidPaging("limit", $"limit must be a whole number from 1 to {GlobalSearch.MaxLimit}.");
        }

        var services = http.RequestServices;
        if (await ScopeOfAsync(services, caller, caller.Context.Company, http.RequestAborted).ConfigureAwait(false) is not { } scope)
        {
            return Unavailable();
        }

        var catalog = services.GetRequiredService<ModuleCatalog>();
        var access = services.GetRequiredService<ISearchTypeAccess>();
        var named = types?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        SearchResult result;
        try
        {
            result = await GlobalSearch.SearchAsync(
                scope,
                catalog.Searches,
                catalog.RecordReads,
                new SearchRequest(q ?? "", named is { Length: > 0 } ? named : null, count),
                entity => access.MaySearch(caller, entity),
                http.RequestAborted).ConfigureAwait(false);
        }
        catch (QueryRefusedException e)
        {
            return ExplainEndpoints.Refused(StatusCodes.Status400BadRequest, e.Error);
        }

        return ContractEndpoints.ReadJson(http, caller, new SearchResponse(
            [.. result.Groups.Select(g => new SearchGroup(g.Entity, [.. g.Hits.Select(h => new SearchHit(h.Id, h.Title, h.Detail, h.Match))], g.More))]));
    }

    /// <summary>
    /// Who a principal of the caller's tenant is, for display (ADR 0009 item 1), behind the same read check as
    /// records: names are shown next to the books of a company the caller may read.
    /// </summary>
    private static async Task<IResult> PrincipalAsync(HttpContext http, string id)
    {
        if (await ContractEndpoints.CallerAsync(http).ConfigureAwait(false) is not { } caller)
        {
            return ContractEndpoints.Unauthenticated();
        }

        if (ExplainEndpoints.ReadRefusal(http, caller) is { } refusal)
        {
            return refusal;
        }

        var found = await http.RequestServices.GetRequiredService<IPrincipalDirectory>().FindAsync(caller, id, http.RequestAborted).ConfigureAwait(false);
        return found is null
            ? ExplainEndpoints.Refused(StatusCodes.Status404NotFound, new TypedError(
                ContractErrorCodes.PrincipalNotFound, "There is no such principal in this tenant.", "id", "principal-exists"))
            : Results.Json(found, ContractJson.Options);
    }

    /// <summary>
    /// The record id within the caller's company: the id itself, or the stream key form
    /// <c>{company}:{id}</c> (explain's event streams carry it) when it names the caller's company; null
    /// when it names another company.
    /// </summary>
    /// <summary>
    /// The record's id as the client should use it from now on (in a <c>$self</c> prefill, a link): the id its stream
    /// names (<see cref="RecordLink.Of"/>: the key without the company prefix, unescaped once) when the requested id is
    /// that id escaped, else the requested id. A route segment keeps <c>%2F</c> encoded, so a document numbered
    /// <c>2026/GJ 1</c> is asked for as <c>2026%2FGJ 1</c>; its number must go back as <c>2026/GJ 1</c>, or a command the
    /// record prefills (<c>journal.reverse</c>, a credit memo) names a document that does not exist (review of #363).
    /// </summary>
    private static string CanonicalId(RecordReadDefinition record, RecordSnapshot snapshot, string local) =>
        RecordLink.Of(snapshot.Stream, [record])?.Id is { } named && named != local && string.Equals(Uri.UnescapeDataString(local), named, StringComparison.Ordinal)
            ? named
            : local;

    private static string? LocalId(string id, CompanyId company)
    {
        var colon = id.IndexOf(':', StringComparison.Ordinal);
        if (colon > 0 && Guid.TryParse(id.AsSpan(0, colon), out var named))
        {
            return named == company.Value && colon < id.Length - 1 ? id[(colon + 1)..] : null;
        }

        return id.Length > 0 ? id : null;
    }

    /// <summary>
    /// What a read works on, or null when the server has no kernel to read from. Its <see cref="ReadScope.Today"/> is the
    /// date at the host clock's instant in the company's time zone, read now, so a change of zone applies to the next
    /// read; a tenant-wide read, or a company without a zone, uses the UTC date (spec company-time-zone Z18–Z20).
    /// </summary>
    internal static async Task<ReadScope?> ScopeOfAsync(IServiceProvider services, Caller caller, CompanyId company, CancellationToken cancellationToken)
    {
        var kernel = services.GetService<IKernel>();
        var state = services.GetService<IStateStore>() ?? kernel as IStateStore;
        var readModels = services.GetService<IReadModelStore>() ?? kernel as IReadModelStore;
        var explain = ExplainEndpoints.ExplainServiceOf(services);
        if (state is null || readModels is null || explain is null)
        {
            return null;
        }

        var now = (services.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
        var zone = company.Value == Guid.Empty ? null : await CompanyZoneAsync(services, caller, company, state, cancellationToken).ConfigureAwait(false);
        if (await CompanyCollationAsync(services, caller, company, state, cancellationToken).ConfigureAwait(false) is not { } collation)
        {
            return null;
        }

        return new ReadScope(caller.Context.Tenant, company, state, readModels, explain)
        {
            // Lists sorted in memory order names as the company's list indexes do (docs/specs/list-usability-2.md section 7).
            Collation = collation,
            Today = CompanyTime.Today(now, zone),
            Reader = caller.Context.Actor,
            SeesUntrustedText = caller.SeesUntrustedText,
            TimeZone = zone,
            Services = services,
            Committed = kernel as ICommittedReads ?? state as ICommittedReads,
            // Read-side decision rules over committed state (docs/specs/rule-bindings.md §3, RBE4).
            Rules = services.GetService<ModuleCatalog>() is { } catalog ? ReadSideRules.For(catalog, state, caller.Context with { Company = company }) : null,
        };
    }

    /// <summary>
    /// The company's zone for a read's today, or null. A provider that fails never fails the read: the failure is logged
    /// as a warning and the read uses the UTC fallback (spec company-time-zone Z26).
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Any provider failure falls back to UTC (Z26); cancellation is rethrown.")]
    private static async Task<string?> CompanyZoneAsync(IServiceProvider services, Caller caller, CompanyId company, IStateStore state, CancellationToken cancellationToken)
    {
        try
        {
            return await services.GetRequiredService<ModuleCatalog>()
                .ProvideAsync(CompanyTime.Zone, new CompanyTimeZoneRequest(company), caller.Context with { Company = company }, state, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            if (services.GetService<ILoggerFactory>()?.CreateLogger("NewDay.Contracts.ReadEndpoints") is { } logger)
            {
                LogZoneFailed(logger, e, company.Value, CompanyTime.FallbackTimeZone);
            }

            return null;
        }
    }

    /// <summary>
    /// The company's collation for the lists a read sorts in memory (docs/specs/list-usability-2.md section 7), asked once
    /// per company and remembered (<see cref="ReadSideProviders.CompanyCollationAsync"/>). Providers are pure, so a failure
    /// is a bug: it is logged as an error and the read is refused as unavailable (null), never answered in another order
    /// than the company's indexes (whose cursors would then skip or repeat rows).
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Any provider failure refuses the read with 503; cancellation is rethrown.")]
    private static async Task<TextCollation?> CompanyCollationAsync(IServiceProvider services, Caller caller, CompanyId company, IStateStore state, CancellationToken cancellationToken)
    {
        if (company.Value == Guid.Empty || services.GetService<ModuleCatalog>() is not { } catalog)
        {
            return TextCollation.Invariant;
        }

        try
        {
            return await catalog.CompanyCollationAsync(company, caller.Context, state, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            if (services.GetService<ILoggerFactory>()?.CreateLogger("NewDay.Contracts.ReadEndpoints") is { } logger)
            {
                LogCollationFailed(logger, e, company.Value);
            }

            return null;
        }
    }

    private static JsonObject Row(object row) =>
        JsonSerializer.SerializeToNode(row, row.GetType(), ContractJson.Options) as JsonObject ?? [];

    private static IResult Json(JsonArray array) => Results.Text(array.ToJsonString(), "application/json");

    private static IResult RecordNotFound() =>
        ExplainEndpoints.Refused(StatusCodes.Status404NotFound, new TypedError(
            ContractErrorCodes.RecordNotFound, "There is no such record in this company.", "id", "record-exists"));

    private static IResult InvalidFilter(string field, string message) =>
        ExplainEndpoints.Refused(StatusCodes.Status400BadRequest, new TypedError(ContractErrorCodes.QueryInvalidFilter, message, field, "query-filter-value"));

    private static bool TryParseSort(string text, out QuerySort sort)
    {
        try
        {
            sort = QuerySort.Parse(text);
            return true;
        }
        catch (FormatException)
        {
            sort = new QuerySort("", false);
            return false;
        }
    }

    /// <summary>A date parameter: exactly <c>yyyy-MM-dd</c> (LU6).</summary>
    private static bool TryParseDate(string text, out DateOnly date)
    {
        date = default;
        return text.Length == 10
            && text[4] == '-'
            && text[7] == '-'
            && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    /// <summary>An amount as an amount range takes it: an optional minus, digits and an optional point with decimals; invariant.</summary>
    private static bool TryParseAmount(string text, out decimal amount)
    {
        amount = 0m;
        return text.Length is > 0 and <= 40
            && text.All(c => char.IsAsciiDigit(c) || c is '-' or '.')
            && decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount);
    }

    /// <summary>The range a <c>{field}From</c> / <c>{field}To</c> parameter names, or null.</summary>
    private static (string Field, bool IsFrom)? RangeOf(QueryDefinition query, string key)
    {
        foreach (var field in query.Ranges)
        {
            if (key == field + "From")
            {
                return (field, true);
            }

            if (key == field + "To")
            {
                return (field, false);
            }
        }

        return null;
    }

    /// <summary>The values an equality filter takes when its column has options (a status, LU5); null when any value goes.</summary>
    private static IReadOnlyList<string>? OptionsOf(QueryDefinition query, string filter) =>
        ReadMembers.Of(query.RowType).FirstOrDefault(m => m.Name == filter) is { } member
            ? [.. member.All<OptionAttribute>().Select(o => o.Value).Distinct(StringComparer.Ordinal)]
            : null;

    /// <summary>True when an equality filter's column is yes/no (a <c>bool</c>): its values are <c>true</c> and <c>false</c>.</summary>
    private static bool IsYesNo(QueryDefinition query, string filter) =>
        ReadMembers.Of(query.RowType).FirstOrDefault(m => m.Name == filter) is { } member
        && (Nullable.GetUnderlyingType(member.Property.PropertyType) ?? member.Property.PropertyType) == typeof(bool);

    private static IResult InvalidPaging(string field, string message) =>
        ExplainEndpoints.Refused(StatusCodes.Status400BadRequest, new TypedError(ContractErrorCodes.QueryInvalidPaging, message, field, "paging"));

    /// <summary>A read past its in-memory cap: logged as a warning and refused, never answered with rows missing.</summary>
    private static IResult TooManyRows(HttpContext http, ReadLimitExceededException e)
    {
        if (http.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("NewDay.Contracts.ReadEndpoints") is { } logger)
        {
            LogTooManyRows(logger, http.Request.Path.Value, e.Category, e.Max);
        }

        return ExplainEndpoints.Refused(StatusCodes.Status500InternalServerError, new TypedError(
            ContractErrorCodes.ReadTooManyRows, e.Message, rule: "read-row-cap"));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Read {Path} refused: {Category} has more than {Max} rows for the company.")]
    private static partial void LogTooManyRows(ILogger logger, string? path, string category, int max);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The time zone of company {Company} could not be read; today is the {Fallback} date for this read.")]
    private static partial void LogZoneFailed(ILogger logger, Exception exception, Guid company, string fallback);

    [LoggerMessage(Level = LogLevel.Error, Message = "The collation of company {Company} could not be read; the read is refused as unavailable.")]
    private static partial void LogCollationFailed(ILogger logger, Exception exception, Guid company);

    private static IResult Unavailable() =>
        ExplainEndpoints.Refused(StatusCodes.Status503ServiceUnavailable, UnavailableError());

    /// <summary>The refusal of whatever needs a <see cref="ReadScope"/> when <see cref="ScopeOfAsync"/> answers null.</summary>
    internal static TypedError UnavailableError() => new(
        ContractErrorCodes.ReadUnavailable, "Reading is not available on this server: no kernel is configured, or the company's list order could not be read.", rule: "kernel-installed");
}
