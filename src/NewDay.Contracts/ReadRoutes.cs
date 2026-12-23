using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>
/// One generic read route, declared once for REST and MCP (spec docs/specs/mcp-parity.md decision 3): the route's method
/// and template, the MCP tool's name (also the route's name and OpenAPI operation id), its title and description, the
/// input record whose members are the path and fixed query parameters (null when there are none), and the answer.
/// </summary>
/// <param name="Method">The HTTP method, upper case.</param>
/// <param name="Path">The route template.</param>
/// <param name="ToolName">The MCP tool name, route name and operation id.</param>
/// <param name="Title">The tool's title.</param>
/// <param name="Description">The tool's description.</param>
/// <param name="Input">The input record; null when the route takes no parameter.</param>
/// <param name="Response">The 200 answer's type.</param>
public sealed record ReadRoute(string Method, string Path, string ToolName, string Title, string Description, Type? Input, Type Response)
{
    /// <summary>
    /// What the first path parameter names, so the tool's schema lists the catalog's names of that kind as its <c>enum</c>
    /// (spec mcp-parity decision 2: a typed target); <see cref="ReadTarget.None"/> for none.
    /// </summary>
    public ReadTarget Target { get; init; }

    /// <summary>The OpenAPI description, when REST callers need other words than the tool's (headers instead of members); null for <see cref="Description"/>.</summary>
    public string? RestDescription { get; init; }

    /// <summary>Query parameters only REST takes, not members of <see cref="Input"/> (e.g. <c>includeFreeText</c>, which a redacted reader never gets).</summary>
    public IReadOnlyList<ReadRouteParameter> RestParameters { get; init; } = [];

    /// <summary>The error answers, each with the <c>ErrorResponse</c> body.</summary>
    public IReadOnlyList<EndpointRefusal> Refusals { get; init; } = [];

    /// <summary>The path parameters of <see cref="Path"/>, in order.</summary>
    public IReadOnlyList<string> PathParameters =>
        [.. Path.Split('/').Where(s => s.StartsWith('{') && s.EndsWith('}')).Select(s => s.Trim('{', '}'))];
}

/// <summary>What the target of a generic read tool names (spec mcp-parity decision 2); also the kinds of <c>describe_read</c>.</summary>
public enum ReadTarget
{
    /// <summary>No target.</summary>
    None,

    /// <summary>A query of the UI metadata's <c>queries</c>, by name.</summary>
    Query,

    /// <summary>A record type of the UI metadata's <c>records</c>, by entity.</summary>
    Record,

    /// <summary>A lookup of the UI metadata's <c>lookups</c>, by entity.</summary>
    Lookup,
}

/// <summary>A REST-only query parameter of a <see cref="ReadRoute"/>.</summary>
/// <param name="Name">The parameter's name.</param>
/// <param name="Description">What it is.</param>
/// <param name="Type">Its JSON Schema type.</param>
public sealed record ReadRouteParameter(string Name, string Description, string Type = "string");

/// <summary>The seven generic read routes, in the table order of spec mcp-parity decision 3, then <c>search</c> (spec global-search) and <c>get_approval</c> (spec approval-review-card).</summary>
public static class ReadRoutes
{
    private const string ReadAccess = "The caller may not read the books of this company (auth.not-permitted).";
    /// <summary>What a lookup with <see cref="LookupDefinition.CodesOf"/> answers, for both descriptions of the lookup route.</summary>
    private const string StandardCodes = "A lookup whose metadata has codesOf answers standard codes without names, all of them when no limit is given: codesOf region means the two-letter country codes of ISO 3166-1. The country lookup is the same for every company and needs none.";

    private const string CompanyRequired = "No company is named (auth.company-required): send X-Company-Id.";
    private const string NotSignedIn = "Not signed in (auth.unauthenticated).";
    private const string Unavailable = "No kernel is configured on this server (read.not-available).";
    private const string Redacted = " Members listed in `redacted` hold text from outside the company and are hidden from agents.";

    /// <summary>Every generic read route, in decision 3's table order, then <c>search</c> and <c>get_approval</c>.</summary>
    public static IReadOnlyList<ReadRoute> All { get; } =
    [
        new("GET", ReadPaths.Companies, "list_companies", "Companies",
            "The companies the signed-in caller may work in, by name; archived companies only with `includeArchived` true. A caller with several companies names one in the X-Company-Id header for every other read.",
            typeof(CompaniesReadInput), typeof(IReadOnlyList<CompanyResponse>))
        {
            RestDescription = "The companies the signed-in caller may work in, by name; archived companies only with includeArchived=true.",
            Refusals = [new(400, "includeArchived is not true or false (contract.invalid-payload)."), new(401, NotSignedIn), new(503, Unavailable)],
        },
        new("GET", ReadPaths.Queue, "get_queue", "Home queue",
            "Proposals and exceptions waiting for a person in the caller's company, newest first, one page at a time: `limit` (at most 500) and `after` (the previous page's `next`).",
            typeof(QueueReadInput), typeof(IReadOnlyList<QueueItemResponse>))
        {
            RestDescription = "Proposals and exceptions waiting for a person in the caller's company, newest first, paged with limit and after; the X-Next-After header carries the next page's cursor.",
            Refusals = [new(400, "A bad limit or cursor (query.invalid-paging), or no company is named (auth.company-required)."), new(401, NotSignedIn), new(403, ReadAccess)],
        },
        new("GET", ReadPaths.Query, "query", "Query a list",
            "Reads one page of a list (name from `describe_read` or the enum), with its filters in `params`, `q` to search, `sort`, `limit` (at most 500) and `after` for the next page. Call `describe_read` first to learn a list's filters." + Redacted,
            typeof(QueryReadInput), typeof(IReadOnlyList<JsonObject>))
        {
            Target = ReadTarget.Query,
            RestDescription = "Rows of a list (e.g. customer.list), filtered by equality on the query's filters (?customerId=…, a status one of its column's options), searched with q, ordered with sort, limited to date ranges with ?{field}From=yyyy-MM-dd and ?{field}To=yyyy-MM-dd and amount ranges with ?{field}From=-12.40 (both inclusive, either left out), and paged with limit and after; the X-Next-After header carries the next page's cursor. The columns and each query's search, sortable, defaultSort, filters and ranges are in the UI metadata's queries.",
            Refusals =
            [
                new(400, "Not a filter of this query (query.unknown-filter), a sort it cannot do (query.invalid-sort), a filter value it cannot take, a date not yyyy-MM-dd or an amount that is not a number (query.invalid-filter), a bad limit or cursor (query.invalid-paging), or no company named (auth.company-required)."),
                new(401, NotSignedIn),
                new(403, ReadAccess),
                new(404, "No such query (query.not-found)."),
                new(503, Unavailable),
            ],
        },
        new("GET", ReadPaths.Record, "get_record", "Read a record",
            "One record of the caller's company (a customer, a posted invoice, a bank entry, ...): its stream, version and values. `describe_read` with kind record names its fields." + Redacted,
            typeof(RecordReadInput), typeof(RecordResponse))
        {
            Target = ReadTarget.Record,
            RestDescription = "One record of the caller's company (a customer, a posted invoice or credit memo): its stream, version and values. The fields are in the UI metadata's records.",
            Refusals = [new(400, CompanyRequired), new(401, NotSignedIn), new(403, ReadAccess), new(404, "No such record in this company (record.not-found)."), new(503, Unavailable)],
        },
        new("GET", ReadPaths.Lookup, "lookup", "Look up values",
            "The options (id, label, detail) of a reference field of the caller's company whose id, label or detail matches `q`, narrowed by the lookup's own filters in `params` (`describe_read` with kind lookup names them); at most 100. " + StandardCodes,
            typeof(LookupReadInput), typeof(IReadOnlyList<LookupOptionResponse>))
        {
            Target = ReadTarget.Lookup,
            RestDescription = "The options of a reference field of the caller's company whose id, label or detail matches q, narrowed by the lookup's equality filters (?partyId=…); the UI metadata's lookups list each lookup's filters. Any other parameter but q and limit is refused (query.unknown-filter), so an unfiltered list is never taken for a filtered one. " + StandardCodes,
            Refusals =
            [
                new(400, "Not a filter of this lookup (query.unknown-filter), a filter given twice (query.repeated-filter), a bad limit (query.invalid-paging), or no company named (auth.company-required; not for a lookup that holds no company's data, such as country)."),
                new(401, NotSignedIn),
                new(403, ReadAccess),
                new(404, "No such lookup (lookup.not-found)."),
                new(503, Unavailable),
            ],
        },
        new("GET", ReadPaths.Principal, "get_principal", "Principal",
            "Who a person, agent or integration of the caller's tenant is, for display: name, email, and for an agent the person it acts for.",
            typeof(PrincipalReadInput), typeof(PrincipalResponse))
        {
            Refusals = [new(400, CompanyRequired), new(401, NotSignedIn), new(403, ReadAccess), new(404, "No such principal in the caller's tenant (principal.not-found).")],
        },
        new("GET", ContractEndpoints.HistoryPath, "get_history", "Record history",
            "Every change of a record (its event stream), oldest first, with the command, who, when, and the state before and after. `category` and `key` are the two parts of the record's stream (get_record's `stream`, split at the first '/'). Reasons are not returned to agents." + Redacted,
            typeof(HistoryReadInput), typeof(HistoryResponse))
        {
            RestDescription = "Every change of a record (its event stream), oldest first, with the command, who, when, and the state before and after. Reasons are returned only to a person who sets includeFreeText.",
            RestParameters = [new("includeFreeText", "True to include the commands' reasons (people only).", "boolean")],
            Refusals =
            [
                new(400, "Not a valid stream id or includeFreeText (contract.invalid-payload), or no company is named (auth.company-required)."),
                new(401, NotSignedIn),
                new(403, "The caller may not read the records of this company."),
                new(404, "The record belongs to another company (explain.not-found)."),
                new(503, "No history service is configured (explain.not-available)."),
            ],
        },
        new("GET", ReadPaths.Search, "search", "Search records",
            "Finds records of the caller's company by number, code or name when you do not know their type or id: per record type the best hits (exact, then prefix, then word) with the `id` that `get_record` takes, a title and a detail; `more` true when the type may hold more hits than shown. A type with no `hits` and `more` true was not searched to the end: the record may exist, so do not conclude that it is missing. A longer text alone does not help: names, e-mail addresses and personal codes are looked up by their first three characters. Try another word of the name (added or alone), the record's whole number, a legal person's whole registration or VAT number, or `query` the type's list with the same `q`, page by page to the end (the list does not search e-mail addresses). To list or filter one type use `query`.",
            typeof(SearchReadInput), typeof(SearchResponse))
        {
            RestDescription = "Finds records of the caller's company by number, code or name over every record type the UI metadata's records mark searchable: per record type the best hits (exact, then prefix, then word) with the id GET /records/{entity}/{id} takes, a title and a detail; more is true when the type may hold more hits than shown. A type with no hits and more true was not searched to the end, and the record may exist. A longer text alone does not help: names, e-mail addresses and personal codes are looked up by their first three characters. Another word of the name, the record's whole number, a legal person's whole registration or VAT number, or the type's list with the same q, read to its last page, can find it (the list does not search e-mail addresses). A type without a group has no match. The answer is not paged.",
            Refusals =
            [
                new(400, "The text is too short or too long (search.query-too-short, search.query-too-long), a type the caller cannot search (search.unknown-type), a bad limit (query.invalid-paging), a parameter given twice (query.repeated-filter) or not known (query.unknown-filter), or no company named (auth.company-required)."),
                new(401, NotSignedIn),
                new(403, ReadAccess),
                new(503, Unavailable),
            ],
        },
        new("GET", ReadPaths.Approval, "get_approval", "Read a request",
            "One request that a policy holds for a person, waiting or answered: who asked, why, the commands it holds with their inputs, and who answered it. `get_queue` lists the waiting ones. It shows what the asker was shown then; to see what approving it does now, `simulate` `approval.approve`. Only a person can do that, approve it or reject it. A command with `withheld` true has no input here, and `withheldReason` says why: `not-permitted`, it is about access or personal data and the reader has no right to that; `outside-text-unknown`, nothing says which of its fields hold text from outside, so only a person who opens the request sees them." + Redacted,
            typeof(ApprovalReadInput), typeof(ApprovalResponse))
        {
            RestDescription = "One request that a policy holds for a person, waiting or answered: who asked, why, the commands it holds with their inputs, and who answered it. A command with `withheld` true has no input here; `withheldReason` says why. What approving it does now is POST /commands/approval.approve/simulate.",
            Refusals =
            [
                new(400, CompanyRequired),
                new(401, NotSignedIn),
                new(403, ReadAccess),
                new(404, "No such request in this company (approval.not-found)."),
                new(503, Unavailable),
            ],
        },
    ];

    /// <summary>The route whose tool is <paramref name="toolName"/>, or null.</summary>
    /// <param name="toolName">A tool name.</param>
    public static ReadRoute? Find(string toolName) => All.FirstOrDefault(r => string.Equals(r.ToolName, toolName, StringComparison.Ordinal));
}

/// <summary>The input of <c>list_companies</c> (<c>GET /companies</c>).</summary>
/// <param name="IncludeArchived">True to list archived companies too (spec company-archive CA29); left out, they are not listed.</param>
public sealed record CompaniesReadInput(
    [Hint("en", "True to list archived companies too; each row says whether it is archived.")] bool? IncludeArchived);

/// <summary>The input of <c>get_queue</c> (<c>GET /queue</c>).</summary>
/// <param name="Limit">Rows per page, 1–500 (default 100).</param>
/// <param name="After">The cursor of the next page.</param>
public sealed record QueueReadInput(
    [property: Range(1, QueryDefinition.MaxLimit)] [Hint("en", "Rows per page, 1 to 500 (default 100).")] int? Limit,
    [Hint("en", "The cursor of the next page: the previous page's next (over REST the X-Next-After header).")] string? After);

/// <summary>The input of <c>query</c> (<c>GET /queries/{name}</c>).</summary>
/// <param name="Name">The query's name.</param>
/// <param name="Params">The query's filters and ranges, sent as query parameters as they are.</param>
/// <param name="Q">The search text.</param>
/// <param name="Sort">The sort column, <c>-</c> for descending.</param>
/// <param name="Limit">Rows per page, 1–500 (default 100).</param>
/// <param name="After">The cursor of the next page.</param>
public sealed record QueryReadInput(
    [Hint("en", "The query, e.g. customer.list.")] string Name,
    [Hint("en", "The query's filters and ranges by name, each with its values (several values repeat the filter), e.g. {\"status\": [\"open\"], \"bookingDateFrom\": [\"2026-11-01\"]}; describe_read names them.")] IReadOnlyDictionary<string, IReadOnlyList<string>>? Params,
    [Hint("en", "Search text: rows one of whose searchable columns has a word starting with it, case-insensitive. Only on a query with searchable columns.")] string? Q,
    [Hint("en", "One sortable column: {field} ascending or -{field} descending, e.g. -postingDate. Without it the query's default sort.")] string? Sort,
    [property: Range(1, QueryDefinition.MaxLimit)] [Hint("en", "Rows per page, 1 to 500 (default 100).")] int? Limit,
    [Hint("en", "The cursor of the next page: the previous page's next (over REST the X-Next-After header).")] string? After);

/// <summary>The input of <c>get_record</c> (<c>GET /records/{entity}/{id}</c>).</summary>
/// <param name="Entity">The record's entity.</param>
/// <param name="Id">The record's id.</param>
public sealed record RecordReadInput(
    [Hint("en", "The record type, e.g. customer or sales-invoice.")] string Entity,
    [Hint("en", "The record's id, e.g. a customer id or SI-1.")] string Id);

/// <summary>The input of <c>lookup</c> (<c>GET /lookup/{entity}</c>).</summary>
/// <param name="Entity">The lookup's entity.</param>
/// <param name="Q">The search text.</param>
/// <param name="Limit">Options, 1–100 (default 20).</param>
/// <param name="Params">The lookup's filters, sent as query parameters as they are.</param>
public sealed record LookupReadInput(
    [Hint("en", "The referenced entity, e.g. customer-posting-group.")] string Entity,
    [Hint("en", "Search text.")] string? Q,
    [property: Range(1, LookupDefinition.MaxLimit)] [Hint("en", "Options, 1 to 100 (default 20; a lookup with codesOf gives all).")] int? Limit,
    [Hint("en", "The lookup's filters by name, each once, e.g. {\"partyId\": [\"…\"]} on open-item; describe_read names them.")] IReadOnlyDictionary<string, IReadOnlyList<string>>? Params);

/// <summary>The input of <c>get_principal</c> (<c>GET /principals/{id}</c>).</summary>
/// <param name="Id">The principal's id.</param>
public sealed record PrincipalReadInput(
    [Hint("en", "The principal id, as explain and history write actors.")] string Id);

/// <summary>The input of <c>get_approval</c> (<c>GET /approvals/{approvalId}</c>).</summary>
/// <param name="ApprovalId">The approval id.</param>
public sealed record ApprovalReadInput(
    [Hint("en", "The request's id, as get_queue writes it.")] string ApprovalId);

/// <summary>The input of <c>get_history</c> (<c>GET /history/{category}/{key}</c>).</summary>
/// <param name="Category">The record's stream category.</param>
/// <param name="Key">The record's stream key.</param>
public sealed record HistoryReadInput(
    [Hint("en", "The stream category, e.g. customer.")] string Category,
    [Hint("en", "The record's key in its category.")] string Key);

/// <summary>The input of the fixed tool <c>describe_read</c> (spec mcp-parity decision 3).</summary>
/// <param name="Kind"><c>query</c>, <c>record</c> or <c>lookup</c>.</param>
/// <param name="Name">The query's name or the record's or lookup's entity.</param>
public sealed record DescribeReadInput(
    [Hint("en", "What to describe: a list (query), a record type (record) or a lookup (lookup).")] string Kind,
    [Hint("en", "The query's name (e.g. bank-entry.list), or the record's or lookup's entity (e.g. customer).")] string Name);

/// <summary>Maps a generic read route from its declaration (spec mcp-parity decision 3).</summary>
public static class ReadRouteMapping
{
    /// <summary>Maps <paramref name="route"/> with its method and template, named <see cref="ReadRoute.ToolName"/>.</summary>
    /// <param name="routes">The route builder.</param>
    /// <param name="route">The declaration.</param>
    /// <param name="handler">The route's handler.</param>
    public static RouteHandlerBuilder MapRead(this IEndpointRouteBuilder routes, ReadRoute route, Delegate handler)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(handler);

        // The declaration rides along as metadata: the generic read tool finds its route by it (decision 4).
        return routes.MapMethods(route.Path, [route.Method], handler)
            .WithName(route.ToolName)
            .WithMetadata(route);
    }
}
