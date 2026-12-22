using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.Modules.Reporting;

/// <summary>The body of <c>POST /reports/preview</c> (spec docs/specs/generated-module-routes.md, the reporting module).</summary>
/// <param name="Definition">The unsaved definition to run.</param>
/// <param name="Parameters">The run's parameters.</param>
public sealed record PreviewReportRequest(DefineReport Definition, ReportParameters Parameters);

/// <summary>The body of <c>POST /reports/explain</c>.</summary>
/// <param name="Query">The cell's query, exactly as the report result carried it.</param>
/// <param name="MaxLines">The most lines to list, 1 to 1000; 200 when left out.</param>
public sealed record ExplainReportCellRequest(CellQuery Query, int? MaxLines = null);

/// <summary>The hints the report routes' query parameters share (spec generated-module-routes GR35).</summary>
internal static class ReportQueryHints
{
    /// <summary>Of <c>knownAt</c>.</summary>
    public const string KnownAt = "Read the books as they were known at this instant (ISO 8601, e.g. 2026-11-30T10:00:00Z, at least 5 seconds ago); left out for now.";

    /// <summary>Of <c>dimension</c>.</summary>
    public const string Dimension = "A global dimension filter as CODE:VALUE (e.g. DEPT:ADMIN); repeat it for more than one.";
}

/// <summary>The query parameters of <c>GET /reports/run/{code}</c>.</summary>
/// <param name="From">The first day of the period, as yyyy-MM-dd; left out for an as-of statement (a balance sheet).</param>
/// <param name="To">The last day of the period, or the as-of day, as yyyy-MM-dd.</param>
/// <param name="KnownAt">Read the books as they were known at this instant (ISO 8601); left out for now.</param>
/// <param name="Dimension">Global dimension filters as CODE:VALUE (e.g. DEPT:ADMIN), repeatable.</param>
public sealed record RunReportQuery(
    [Hint("en", "The first day of the period, as yyyy-MM-dd; left out for an as-of statement such as a balance sheet.")] DateOnly? From,
    [Hint("en", "The last day of the period, or the as-of day, as yyyy-MM-dd.")] DateOnly To,
    [Hint("en", ReportQueryHints.KnownAt)] DateTimeOffset? KnownAt,
    [Hint("en", ReportQueryHints.Dimension)] IReadOnlyList<string>? Dimension);

/// <summary>The query parameters of <c>GET /reports/gl-detail</c>.</summary>
/// <param name="From">The first day, as yyyy-MM-dd.</param>
/// <param name="To">The last day, as yyyy-MM-dd.</param>
/// <param name="Accounts">The accounts to list, as an account selector (e.g. 1000..1999); left out for every account.</param>
/// <param name="KnownAt">Read the books as they were known at this instant (ISO 8601); left out for now.</param>
/// <param name="Dimension">Global dimension filters as CODE:VALUE (e.g. DEPT:ADMIN), repeatable.</param>
/// <param name="Limit">The most lines on a page; 500 when left out.</param>
/// <param name="After">The previous page's <c>next</c>, to read the page after it.</param>
public sealed record GlDetailQuery(
    [Hint("en", "The first day, as yyyy-MM-dd.")] DateOnly From,
    [Hint("en", "The last day, as yyyy-MM-dd.")] DateOnly To,
    [Hint("en", "The accounts to list, comma-separated: an account (2410), a range (1000..1999), a prefix (24*), a category (category:Asset) or *; left out for every account.")] string? Accounts,
    [Hint("en", ReportQueryHints.KnownAt)] DateTimeOffset? KnownAt,
    [Hint("en", ReportQueryHints.Dimension)] IReadOnlyList<string>? Dimension,
    [Hint("en", "The most lines on a page; 500 when left out.")] int? Limit,
    [Hint("en", "The previous page's next, to read the page after it; left out for the first page.")] string? After);

/// <summary>The query parameters of <c>GET /reports/aged/{kind}</c>.</summary>
/// <param name="AsOf">The day the open items are aged at, as yyyy-MM-dd.</param>
/// <param name="Buckets">The bucket bounds in days, comma-separated (e.g. 30,60,90, the default).</param>
public sealed record AgedReportQuery(
    [Hint("en", "The day the open items are aged at, as yyyy-MM-dd.")] DateOnly AsOf,
    [Hint("en", "The bucket bounds in days, comma-separated whole numbers (e.g. 30,60,90, the default when left out).")] string? Buckets);

/// <summary>The query parameters of <c>GET /annual-reports/{definition}/{fiscalYearStart}</c> and its <c>/file</c>.</summary>
/// <param name="On">The filing date that chooses the definition's version, as yyyy-MM-dd; left out for the company's today.</param>
/// <param name="KnownAt">Read the books as they were known at this instant (ISO 8601); left out for now.</param>
public sealed record AnnualReportQuery(
    [Hint("en", "The filing date, as yyyy-MM-dd: it chooses the definition's version in force; left out for the company's today.")] DateOnly? On,
    [Hint("en", ReportQueryHints.KnownAt)] DateTimeOffset? KnownAt);

/// <summary>The query parameters of <c>GET /annual-reports/{definition}/mapping</c>.</summary>
/// <param name="FiscalYearStart">The first day of the fiscal year whose amounts to show, as yyyy-MM-dd; left out for none.</param>
public sealed record AnnualReportMappingQuery(
    [Hint("en", "The first day of the fiscal year whose amounts to show beside each account, as yyyy-MM-dd; left out for no amounts.")] DateOnly? FiscalYearStart);

/// <summary>
/// The reporting module's routes as declared endpoint contracts (spec docs/specs/generated-module-routes.md): the
/// module declares them in <see cref="ReportingModule.Register"/> and maps each from its declaration, so the generated
/// OpenAPI, the MCP read tools and the served routes are one contract. Every route is authorized as the route operation
/// <c>reporting.read</c>; all are agent-readable (the preview of an unsaved definition since spec mcp-parity decision 7).
/// </summary>
internal static class ReportingEndpoints
{
    private static readonly EndpointRefusal BadRequest = new(
        400,
        $"The request is not valid ({ContractErrorCodes.InvalidPayload}, {AccessErrorCodes.CompanyRequired}) or the books refuse it (report.*, e.g. {ReportingErrors.PeriodInvalid}).");

    private static readonly EndpointRefusal Unauthenticated = new(401, $"Not signed in ({AccessErrorCodes.Unauthenticated}).");

    private static readonly EndpointRefusal Forbidden = new(
        403,
        $"The caller may not read reports: the token lacks the scope {NewDayScopes.ReportingRead} ({AccessErrorCodes.MissingScope}), "
            + $"or has no membership ({AccessErrorCodes.NoMembership}) or role in the company ({AccessErrorCodes.NotPermitted}).");

    private static readonly EndpointRefusal TooManyRows = new(500, $"The read would exceed the row cap ({ContractErrorCodes.ReadTooManyRows}); narrow it.");

    private static readonly EndpointRefusal Unavailable = new(503, $"No kernel is configured on this server ({ContractErrorCodes.ReadUnavailable}).");

    private static readonly EndpointRefusal[] Refusals = [BadRequest, Unauthenticated, Forbidden, TooManyRows, Unavailable];

    /// <summary><c>GET /reports</c>: the catalogue (spec reports-and-navigation-ui RN1–RN3).</summary>
    public static readonly EndpointContract List = new(
        "GET",
        "/reports",
        "list_reports",
        "List reports",
        "Lists the reports the company can run: its statements (standard and its own definitions), the G/L detail, the aged receivables and payables and, where tax returns are installed, the VAT reconciliation (get_vat_reconciliation), each with the parameters it takes.",
        null,
        typeof(IReadOnlyList<ReportCatalogEntry>),
        "The reports, statements first.",
        [],
        Refusals)
    {
        Operation = NewDayScopes.ReportingRead,
        AgentReadable = true,
    };

    /// <summary><c>GET /reports/run/{code}</c>: a statement for a period or as of a day.</summary>
    public static readonly EndpointContract Run = new(
        "GET",
        "/reports/run/{code}",
        "run_report",
        "Run a report",
        "Runs a statement (e.g. TB, BS, IS or the company's own definition) for a period (from, to) or as of a day (to). Each cell carries the query that explain_report_cell explains.",
        null,
        typeof(ReportResult),
        "The statement.",
        [new EndpointParameter("code", typeof(string), "The report's code, as list_reports names it (e.g. TB).")],
        [.. Refusals, new EndpointRefusal(404, $"No report has this code ({ReportingErrors.NotFound}).")])
    {
        Query = typeof(RunReportQuery),
        Operation = NewDayScopes.ReportingRead,
        AgentReadable = true,
    };

    /// <summary><c>GET /reports/gl-detail</c>: the G/L detail, a page at a time.</summary>
    public static readonly EndpointContract GlDetail = new(
        "GET",
        "/reports/gl-detail",
        "get_gl_detail",
        "G/L detail",
        "Lists the posted lines of the accounts for a period with each account's opening, debit, credit and closing balance, a page at a time (pass the answer's next as after).",
        null,
        typeof(GlDetailPage),
        "One page of the G/L detail.",
        [],
        Refusals)
    {
        Query = typeof(GlDetailQuery),
        Operation = NewDayScopes.ReportingRead,
        AgentReadable = true,
    };

    /// <summary><c>GET /reports/aged/{kind}</c>: aged receivables or payables.</summary>
    public static readonly EndpointContract Aged = new(
        "GET",
        "/reports/aged/{kind}",
        "get_aged_report",
        "Aged report",
        "Ages the open receivables or payables at a day, by party and bucket, and checks them against the control accounts.",
        null,
        typeof(AgedReport),
        "The aged report.",
        [new EndpointParameter("kind", typeof(AgedKind), "Receivables (customers) or payables (vendors).")],
        Refusals)
    {
        Query = typeof(AgedReportQuery),
        Operation = NewDayScopes.ReportingRead,
        AgentReadable = true,
    };

    /// <summary><c>POST /reports/preview</c>: runs an unsaved definition without saving it; the definition editor and the read tool preview_report.</summary>
    public static readonly EndpointContract Preview = new(
        "POST",
        "/reports/preview",
        "preview_report",
        "Preview a report",
        "Runs an unsaved report definition, as reporting.define-report would save it, for the given parameters. Nothing is saved.",
        typeof(PreviewReportRequest),
        typeof(ReportResult),
        "The statement the definition gives.",
        [],
        Refusals)
    {
        Operation = NewDayScopes.ReportingRead,

        // Runs a definition without saving it: a read a person does in the report designer (spec mcp-parity decision 7).
        AgentReadable = true,
    };

    /// <summary><c>POST /reports/explain</c>: the lines behind one cell.</summary>
    public static readonly EndpointContract Explain = new(
        "POST",
        "/reports/explain",
        "explain_report_cell",
        "Explain a report cell",
        "Explains one amount of a report: the accounts and posted lines it sums. Send the cell's query exactly as run_report returned it; a formula cell is explained by its operands.",
        typeof(ExplainReportCellRequest),
        typeof(CellExplanation),
        "The cell's accounts and lines.",
        [],
        Refusals)
    {
        Operation = NewDayScopes.ReportingRead,
        AgentReadable = true,
    };

    private static readonly EndpointRefusal AnnualReportNotFound = new(
        404, $"The company has no such annual report definition ({AnnualReportErrors.DefinitionUnknown}) or no fiscal year starts on the date ({AnnualReportErrors.FiscalYearNotFound}).");

    private static readonly EndpointRefusal[] AnnualReportRefusals =
    [
        new(400, $"The request is not valid ({ContractErrorCodes.InvalidPayload}, {AccessErrorCodes.CompanyRequired}), no version is in force ({AnnualReportErrors.NoVersion}), \"known at\" is too recent ({ReportingErrors.KnownAtTooRecent}) or a rule refused (kernel.rule-*)."),
        Unauthenticated,
        Forbidden,
        AnnualReportNotFound,
        TooManyRows,
        Unavailable,
    ];

    /// <summary><c>GET /annual-reports</c>: the annual report definitions offered and the company's fiscal years (docs/specs/annual-report.md).</summary>
    public static readonly EndpointContract AnnualReports = new(
        "GET",
        "/annual-reports",
        "list_annual_reports",
        "List annual reports",
        "Lists the annual report definitions the company may use (code, labels, versions with their first filing date and taxonomy) and the company's fiscal years (dates, whether ended, ledger status, filings).",
        null,
        typeof(AnnualReportList),
        "The definitions and fiscal years.",
        [],
        AnnualReportRefusals)
    {
        Operation = NewDayScopes.ReportingRead,
        AgentReadable = true,
    };

    /// <summary><c>GET /annual-reports/{definition}/{fiscalYearStart}</c>: the annual report preview.</summary>
    public static readonly EndpointContract AnnualReport = new(
        "GET",
        "/annual-reports/{definition}/{fiscalYearStart}",
        "get_annual_report",
        "Get an annual report",
        "Computes the annual report of a fiscal year from the books: the balance sheet and the income statement with the prior year's comparatives, each amount with the queries that explain_report_cell explains, the checks, errors and warnings, and the file to upload (null while there are errors). Nothing is saved.",
        null,
        typeof(AnnualReportPreview),
        "The annual report preview.",
        [
            new EndpointParameter("definition", typeof(string), "The annual report definition's code, as list_annual_reports names it."),
            new EndpointParameter("fiscalYearStart", typeof(DateOnly), "The first day of the fiscal year, as yyyy-MM-dd."),
        ],
        AnnualReportRefusals)
    {
        Query = typeof(AnnualReportQuery),
        Operation = NewDayScopes.ReportingRead,
        AgentReadable = true,
    };

    /// <summary><c>GET /annual-reports/{definition}/{fiscalYearStart}/file</c>: the annual report file to upload.</summary>
    public static readonly EndpointContract AnnualReportDownload = new(
        "GET",
        "/annual-reports/{definition}/{fiscalYearStart}/file",
        "download_annual_report",
        "Download an annual report file",
        "The annual report's file (e.g. an XBRL instance) as an attachment, exactly get_annual_report's file.content; 400 with the report's errors when the file cannot be written. Sent as application/xml when the format says so, otherwise as application/octet-stream.",
        null,
        null,
        "The file.",
        [
            new EndpointParameter("definition", typeof(string), "The annual report definition's code, as list_annual_reports names it."),
            new EndpointParameter("fiscalYearStart", typeof(DateOnly), "The first day of the fiscal year, as yyyy-MM-dd."),
        ],
        AnnualReportRefusals)
    {
        Query = typeof(AnnualReportQuery),
        Operation = NewDayScopes.ReportingRead,
        AgentReadable = true,
        // The format chooses its media type; the route sends only these two, so the contract lists exactly what it answers.
        Binary = new EndpointBinary([ReportingServer.XmlMediaType, ReportingServer.OctetStream]),
    };

    /// <summary><c>GET /annual-reports/{definition}/mapping</c>: every account with the line it feeds.</summary>
    public static readonly EndpointContract AnnualReportMapping = new(
        "GET",
        "/annual-reports/{definition}/mapping",
        "get_annual_report_mapping",
        "Get an annual report mapping",
        "Lists every account of the chart with the line of the annual report definition it feeds, where that comes from (company, default, rule or none), the company's own row and, for a fiscal year, its amounts; unmapped accounts with an amount are flagged.",
        null,
        typeof(AnnualReportMappingView),
        "The accounts and their lines.",
        [new EndpointParameter("definition", typeof(string), "The annual report definition's code, as list_annual_reports names it.")],
        AnnualReportRefusals)
    {
        Query = typeof(AnnualReportMappingQuery),
        Operation = NewDayScopes.ReportingRead,
        AgentReadable = true,
    };

    /// <summary>The routes, in the order the module declares them.</summary>
    public static IReadOnlyList<EndpointContract> All { get; } = [List, Run, GlDetail, Aged, Preview, Explain, AnnualReports, AnnualReportMapping, AnnualReport, AnnualReportDownload];
}
