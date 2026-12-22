using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host;
using NewDay.Kernel;

namespace NewDay.Modules.Reporting;

/// <summary>
/// The reporting routes (spec docs/specs/slice-4/reporting.md R81–R84), reached through <see cref="NewDay.Host.IHostedModule"/>:
/// <c>GET /reports</c> (the catalogue, spec reports-and-navigation-ui RN3), <c>GET /reports/run/{code}</c>, <c>POST /reports/preview</c>, <c>POST /reports/explain</c>, <c>GET /reports/gl-detail</c>
/// and <c>GET /reports/aged/{receivables|payables}</c>. Each is mapped from its declaration (<see cref="ReportingEndpoints"/>,
/// spec generated-module-routes), which authorizes it as the route operation <c>reporting.read</c> before the handler
/// runs. Each answers what <see cref="ReportService"/> answers, in the surface's JSON; a <see cref="ReportException"/>
/// becomes 400 (404 for an unknown report) with its errors. Reads only, with the same read access check as
/// <c>GET /records/...</c>.
/// </summary>
internal static class ReportingServer
{
    /// <summary>Maps the routes from their declarations; the host puts them behind authentication and tags them with the module.</summary>
    /// <param name="routes">Where to map them.</param>
    public static void MapRoutes(IEndpointRouteBuilder routes)
    {
        routes.MapContract(ReportingEndpoints.List, (Delegate)CatalogAsync);
        routes.MapContract(ReportingEndpoints.Run, (Delegate)RunAsync);
        routes.MapContract(ReportingEndpoints.GlDetail, (Delegate)GlDetailAsync);
        routes.MapContract(ReportingEndpoints.Aged, (Delegate)AgedAsync);
        routes.MapContract(ReportingEndpoints.Preview, (Delegate)PreviewAsync);
        routes.MapContract(ReportingEndpoints.Explain, (Delegate)ExplainAsync);
        routes.MapContract(ReportingEndpoints.AnnualReports, (Delegate)AnnualReportsAsync);
        routes.MapContract(ReportingEndpoints.AnnualReportMapping, (Delegate)AnnualReportMappingAsync);
        routes.MapContract(ReportingEndpoints.AnnualReport, (Delegate)AnnualReportAsync);
        routes.MapContract(ReportingEndpoints.AnnualReportDownload, (Delegate)AnnualReportFileAsync);
    }

    // ---- The annual report (docs/specs/annual-report.md) ----------------------------------------------------------

    /// <summary>The media type of an XML annual report file (e.g. XBRL).</summary>
    internal const string XmlMediaType = "application/xml";

    /// <summary>The media type the file route sends for any other format.</summary>
    internal const string OctetStream = "application/octet-stream";

    private static Task<IResult> AnnualReportsAsync(HttpContext http) =>
        AnnualReadAsync(http, async reader => Json(await reader.ListAsync(http.RequestAborted).ConfigureAwait(false)));

    private static Task<IResult> AnnualReportMappingAsync(HttpContext http, string definition) =>
        AnnualReadAsync(http, async reader =>
        {
            var year = Date(http.Request.Query, "fiscalYearStart", required: false);
            return year.Error ?? Json(await reader.GetMappingAsync(definition, year.Value, http.RequestAborted).ConfigureAwait(false));
        });

    private static Task<IResult> AnnualReportAsync(HttpContext http, string definition, string fiscalYearStart) =>
        AnnualReadAsync(http, async reader =>
        {
            var (start, on, knownAt, error) = AnnualReportParameters(http.Request.Query, fiscalYearStart);
            return error ?? Json(await reader.GetAsync(definition, start, on, knownAt, http.RequestAborted).ConfigureAwait(false));
        });

    private static Task<IResult> AnnualReportFileAsync(HttpContext http, string definition, string fiscalYearStart) =>
        AnnualReadAsync(http, async reader =>
        {
            var (start, on, knownAt, error) = AnnualReportParameters(http.Request.Query, fiscalYearStart);
            if (error is not null)
            {
                return error;
            }

            var preview = await reader.GetAsync(definition, start, on, knownAt, http.RequestAborted).ConfigureAwait(false);
            if (preview.File is not { } file)
            {
                return Results.Json(new ErrorResponse(preview.Errors), ContractJson.Options, contentType: null, statusCode: StatusCodes.Status400BadRequest);
            }

            http.Response.Headers.XContentTypeOptions = "nosniff";
            var mediaType = string.Equals(file.MediaType, XmlMediaType, StringComparison.OrdinalIgnoreCase) ? XmlMediaType : OctetStream;
            return Results.File(new System.Text.UTF8Encoding(false).GetBytes(file.Content), mediaType, file.FileName);
        });

    /// <summary>The fiscal year from the path and <c>on</c> and <c>knownAt</c> from the query.</summary>
    private static (DateOnly Start, DateOnly? On, DateTimeOffset? KnownAt, IResult? Error) AnnualReportParameters(IQueryCollection query, string fiscalYearStart)
    {
        if (!DateOnly.TryParseExact(fiscalYearStart, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start))
        {
            return (default, null, null, Invalid("fiscalYearStart", "fiscalYearStart is a date as yyyy-MM-dd."));
        }

        var on = Date(query, "on", required: false);
        var knownAt = Instant(query, "knownAt");
        return (start, on.Value, knownAt.Value, on.Error ?? knownAt.Error);
    }

    /// <summary>
    /// As <see cref="ReadAsync"/>, for the annual report reads: an <see cref="AnnualReportReadException"/> becomes 404 for
    /// an unknown definition or fiscal year and 400 otherwise, with its errors.
    /// </summary>
    private static async Task<IResult> AnnualReadAsync(HttpContext http, Func<AnnualReportReader, Task<IResult>> read)
    {
        var (caller, refusal) = await ContractEndpoints.ReadCallerAsync(http).ConfigureAwait(false);
        if (caller is null)
        {
            return refusal!;
        }

        if (await ContractEndpoints.ReadScopeOfAsync(http, caller).ConfigureAwait(false) is not { } scope)
        {
            return ContractEndpoints.Refusal(StatusCodes.Status503ServiceUnavailable, new TypedError(
                ContractErrorCodes.ReadUnavailable, "Reading is not available on this server: no kernel is configured.", rule: "kernel-installed"));
        }

        try
        {
            return await read(new AnnualReportReader(scope, http.RequestServices.GetService<TimeProvider>())).ConfigureAwait(false);
        }
        catch (AnnualReportReadException e)
        {
            var status = e.Errors.Any(x => x.Code is AnnualReportErrors.DefinitionUnknown or AnnualReportErrors.FiscalYearNotFound)
                ? StatusCodes.Status404NotFound
                : StatusCodes.Status400BadRequest;
            return Results.Json(new ErrorResponse(e.Errors), ContractJson.Options, contentType: null, statusCode: status);
        }
        catch (ReadLimitExceededException e)
        {
            return ContractEndpoints.Refusal(StatusCodes.Status500InternalServerError, new TypedError(ContractErrorCodes.ReadTooManyRows, e.Message, rule: "read-row-cap"));
        }
    }

    private static Task<IResult> CatalogAsync(HttpContext http) =>
        ReadAsync(http, async (reports, _) => Json(await reports.CatalogAsync(http.RequestAborted).ConfigureAwait(false)));

    private static Task<IResult> RunAsync(HttpContext http, string code) =>
        ReadAsync(http, async (reports, query) =>
        {
            var parameters = Parameters(query, required: true);
            return parameters.Error ?? Json(await reports.RunAsync(code, parameters.Value!, http.RequestAborted).ConfigureAwait(false));
        });

    private static Task<IResult> GlDetailAsync(HttpContext http) =>
        ReadAsync(http, async (reports, query) =>
        {
            var from = Date(query, "from", required: true);
            var to = Date(query, "to", required: true);
            var knownAt = Instant(query, "knownAt");
            var dimensions = Dimensions(query);
            var limit = Integer(query, "limit");
            var error = from.Error ?? to.Error ?? knownAt.Error ?? dimensions.Error ?? limit.Error;
            if (error is not null)
            {
                return error;
            }

            var request = new GlDetailRequest(from.Value!.Value, to.Value!.Value, Text(query, "accounts"), knownAt.Value, dimensions.Value, limit.Value ?? 500, Text(query, "after"));
            return Json(await reports.GlDetailAsync(request, http.RequestAborted).ConfigureAwait(false));
        });

    private static Task<IResult> AgedAsync(HttpContext http, string kind) =>
        ReadAsync(http, async (reports, query) =>
        {
            AgedKind? aged = kind switch
            {
                "receivables" => AgedKind.Receivables,
                "payables" => AgedKind.Payables,
                _ => null,
            };
            if (aged is null)
            {
                return Invalid("kind", "The aged report is 'receivables' or 'payables'.");
            }

            var asOf = Date(query, "asOf", required: true);
            if (asOf.Error is not null)
            {
                return asOf.Error;
            }

            List<int>? buckets = null;
            if (Text(query, "buckets") is { } text)
            {
                buckets = [];
                foreach (var part in text.Split(','))
                {
                    if (!int.TryParse(part.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var bound))
                    {
                        return Invalid("buckets", "buckets is a comma-separated list of whole numbers of days, e.g. 30,60,90.");
                    }

                    buckets.Add(bound);
                }
            }

            return Json(await reports.AgedAsync(new AgedRequest(aged.Value, asOf.Value!.Value, buckets), http.RequestAborted).ConfigureAwait(false));
        });

    private static Task<IResult> PreviewAsync(HttpContext http) =>
        ReadAsync(http, async (reports, _) =>
        {
            var (body, error) = await BodyAsync<PreviewReportRequest>(http).ConfigureAwait(false);
            if (error is not null)
            {
                return error;
            }

            if (body?.Definition is null || body.Parameters is null)
            {
                return Invalid("definition", "The body needs a definition and parameters.");
            }

            return Json(await reports.PreviewAsync(body.Definition, body.Parameters, http.RequestAborted).ConfigureAwait(false));
        });

    private static Task<IResult> ExplainAsync(HttpContext http) =>
        ReadAsync(http, async (reports, _) =>
        {
            var (body, error) = await BodyAsync<ExplainReportCellRequest>(http).ConfigureAwait(false);
            if (error is not null)
            {
                return error;
            }

            if (body?.Query is null)
            {
                return Invalid("query", "The body needs the cell's query.");
            }

            if (body.Query.Measure == CellMeasure.Formula)
            {
                return Invalid("query.measure", "A formula cell is explained by its operands; explain those cells.");
            }

            if (body.MaxLines is < 1 or > ExplainRequest.MaxEntriesLimit)
            {
                return Invalid("maxLines", $"maxLines is 1 to {ExplainRequest.MaxEntriesLimit}.");
            }

            return Json(await reports.ExplainCellAsync(body.Query, body.MaxLines ?? 200, http.RequestAborted).ConfigureAwait(false));
        });

    /// <summary>
    /// Checks the caller's read access to its company (the route operation <c>reporting.read</c> was checked before the
    /// handler ran, by the declaration), then answers with <paramref name="read"/>; a <see cref="ReportException"/>
    /// becomes 400 or 404.
    /// </summary>
    private static async Task<IResult> ReadAsync(HttpContext http, Func<ReportService, IQueryCollection, Task<IResult>> read)
    {
        var (caller, refusal) = await ContractEndpoints.ReadCallerAsync(http).ConfigureAwait(false);
        if (caller is null)
        {
            return refusal!;
        }

        if (await ContractEndpoints.ReadScopeOfAsync(http, caller).ConfigureAwait(false) is not { } scope)
        {
            return ContractEndpoints.Refusal(StatusCodes.Status503ServiceUnavailable, new TypedError(
                ContractErrorCodes.ReadUnavailable, "Reading is not available on this server: no kernel is configured.", rule: "kernel-installed"));
        }

        try
        {
            var reports = new ReportService(scope, http.RequestServices.GetService<TimeProvider>(), http.RequestServices.GetService<ModuleCatalog>());
            return await read(reports, http.Request.Query).ConfigureAwait(false);
        }
        catch (ReportException e)
        {
            var status = e.Errors.Any(x => x.Code == ReportingErrors.NotFound) ? StatusCodes.Status404NotFound : StatusCodes.Status400BadRequest;
            return Results.Json(new ErrorResponse(e.Errors), ContractJson.Options, contentType: null, statusCode: status);
        }
        catch (ReadLimitExceededException e)
        {
            return ContractEndpoints.Refusal(StatusCodes.Status500InternalServerError, new TypedError(ContractErrorCodes.ReadTooManyRows, e.Message, rule: "read-row-cap"));
        }
    }

    /// <summary>The run's parameters from <c>from</c>, <c>to</c>, <c>knownAt</c> and <c>dimension</c>.</summary>
    private static (ReportParameters? Value, IResult? Error) Parameters(IQueryCollection query, bool required)
    {
        var from = Date(query, "from", required: false);
        var to = Date(query, "to", required);
        var knownAt = Instant(query, "knownAt");
        var dimensions = Dimensions(query);
        var error = from.Error ?? to.Error ?? knownAt.Error ?? dimensions.Error;
        return error is not null ? (null, error) : (new ReportParameters(from.Value, to.Value!.Value, knownAt.Value, dimensions.Value), null);
    }

    private static (DateOnly? Value, IResult? Error) Date(IQueryCollection query, string name, bool required)
    {
        if (Text(query, name) is not { } text)
        {
            return required ? (null, Invalid(name, $"{name} is required, as yyyy-MM-dd.")) : (null, null);
        }

        return DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? (date, null)
            : (null, Invalid(name, $"{name} is a date as yyyy-MM-dd."));
    }

    private static (DateTimeOffset? Value, IResult? Error) Instant(IQueryCollection query, string name)
    {
        if (Text(query, name) is not { } text)
        {
            return (null, null);
        }

        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var instant)
            ? (instant, null)
            : (null, Invalid(name, $"{name} is an ISO 8601 instant, e.g. 2026-05-01T10:00:00Z."));
    }

    private static (int? Value, IResult? Error) Integer(IQueryCollection query, string name) =>
        Text(query, name) is not { } text ? (null, null)
        : int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? (value, null)
        : (null, Invalid(name, $"{name} is a whole number."));

    /// <summary>The <c>dimension=CODE:VALUE</c> filters (repeatable).</summary>
    private static (IReadOnlyList<DimensionFilter>? Value, IResult? Error) Dimensions(IQueryCollection query)
    {
        var filters = new List<DimensionFilter>();
        foreach (var text in query["dimension"])
        {
            var colon = text?.IndexOf(':', StringComparison.Ordinal) ?? -1;
            if (colon <= 0 || colon == text!.Length - 1)
            {
                return (null, Invalid("dimension", "dimension is CODE:VALUE, e.g. DEPT:ADMIN."));
            }

            filters.Add(new DimensionFilter(text[..colon], text[(colon + 1)..]));
        }

        return (filters.Count == 0 ? null : filters, null);
    }

    private static string? Text(IQueryCollection query, string name) =>
        query.TryGetValue(name, out var values) && values.Count > 0 && !string.IsNullOrEmpty(values[0]) ? values[0] : null;

    private static async Task<(T? Body, IResult? Error)> BodyAsync<T>(HttpContext http)
        where T : class
    {
        if (!http.Request.HasJsonContentType())
        {
            return (null, Invalid(null, "Send the body as JSON with Content-Type: application/json."));
        }

        try
        {
            return (await JsonSerializer.DeserializeAsync<T>(http.Request.Body, ContractJson.Options, http.RequestAborted).ConfigureAwait(false), null);
        }
        catch (JsonException e)
        {
            return (null, Invalid(null, "The body is not valid: " + e.Message));
        }
    }

    private static IResult Json<T>(T value) => Results.Json(value, ContractJson.Options);

    private static IResult Invalid(string? field, string message) =>
        ContractEndpoints.Refusal(StatusCodes.Status400BadRequest, new TypedError(ContractErrorCodes.InvalidPayload, message, field, "report-request"));
}
