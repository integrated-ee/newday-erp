using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.TaxReturns;

/// <summary>
/// The tax period routes (spec vat-returns-web §2, VR41), reached through <see cref="NewDay.Host.IHostedModule"/>, each
/// declared once and mapped from its declaration with <c>MapContract</c>, which checks <c>reporting.read</c> first (spec
/// mcp-parity, module routes; each is an MCP read tool):
/// <c>GET /vat/periods</c> (<see cref="TaxReturnReader.PeriodsAsync"/>) and <c>GET /vat/periods/{returnCode}/{periodStart}</c>
/// (<see cref="TaxReturnReader.PeriodAsync"/>), <c>GET /tax-returns/{returnCode}/first-period-change?firstPeriod=yyyy-MM-dd</c>
/// (<see cref="TaxReturnReader.FirstPeriodChangeAsync"/>, spec vat-returns-history decision 17), and
/// <c>GET /vat/reconciliation/{returnCode}?from=yyyy-MM-dd&amp;to=yyyy-MM-dd</c> (<see cref="TaxReturnReader.ReconciliationAsync"/>,
/// spec standard-reports section 5), in the surface's JSON. Reads only, with the same read access check as
/// <c>GET /records/...</c> and the route operation <c>reporting.read</c> (checked first, by <c>MapContract</c>); a refused read is 404 for an unknown return, else 400,
/// with the typed error. Filing stays the commands <c>vat.file-return</c> and <c>vat.amend-return</c>.
/// </summary>
internal static class TaxPeriodRoutes
{
    /// <summary>Maps the routes; the host puts them behind authentication and tags them with the module.</summary>
    /// <param name="routes">Where to map them.</param>
    public static void Map(IEndpointRouteBuilder routes)
    {
        routes.MapContract(Periods, (Delegate)PeriodsAsync);
        routes.MapContract(Period, (Delegate)PeriodAsync);
        routes.MapContract(FirstPeriodChange, (Delegate)FirstPeriodChangeAsync);
        routes.MapContract(Reconciliation, (Delegate)ReconciliationAsync);
    }

    /// <summary>The routes' declarations, in the order the module declares them.</summary>
    public static IReadOnlyList<EndpointContract> All => [Periods, Period, FirstPeriodChange, Reconciliation];

    /// <summary>
    /// <c>GET /vat/periods</c> (spec vat-returns-web VR41), declared once and mapped from its declaration (spec
    /// mcp-parity, module routes): the MCP read tool <c>list_tax_periods</c>.
    /// </summary>
    public static readonly EndpointContract Periods = new(
        "GET",
        "/vat/periods",
        "list_tax_periods",
        "Tax periods",
        "The company's tax periods of every return it files that need a filing: each with its dates, due date, status (open, filed or amended), whether it is overdue or a filing is pending, documents posted after its filing, and its last filing.",
        null,
        typeof(IReadOnlyList<TaxPeriodSummary>),
        "The tax periods.",
        [],
        [
            new EndpointRefusal(400, $"No company is named ({AccessErrorCodes.CompanyRequired})."),
            new EndpointRefusal(401, $"Not signed in ({AccessErrorCodes.Unauthenticated})."),
            new EndpointRefusal(403, $"The caller may not read reports ({AccessErrorCodes.MissingScope}, {AccessErrorCodes.NotPermitted})."),
            new EndpointRefusal(404, $"The company does not exist ({FinanceErrors.CompanyNotFound})."),
            new EndpointRefusal(500, $"The read would exceed the row cap ({ContractErrorCodes.ReadTooManyRows})."),
            new EndpointRefusal(503, $"No kernel is configured on this server ({ContractErrorCodes.ReadUnavailable})."),
        ])
    {
        Operation = NewDayScopes.ReportingRead,
        AgentReadable = true,
    };

    /// <summary>
    /// <c>GET /vat/periods/{returnCode}/{periodStart}</c> (spec vat-returns-web VR41), declared once and mapped from its
    /// declaration: the MCP read tool <c>get_tax_period</c>.
    /// </summary>
    public static readonly EndpointContract Period = new(
        "GET",
        "/vat/periods/{returnCode}/{periodStart}",
        "get_tax_period",
        "Tax period",
        "One tax period of a return: its dates, due date and status, every filing as filed, documents posted after the counting filing, the return's form, and the return as it would be filed now (boxes, annexes, errors and warnings). Reading only; filing is the command vat.file-return.",
        null,
        typeof(TaxPeriodDetail),
        "The tax period.",
        [
            new EndpointParameter("returnCode", typeof(string), "The return code, e.g. as the period list names it."),
            new EndpointParameter("periodStart", typeof(string), "The first day of the period, as yyyy-MM-dd."),
        ],
        [
            new EndpointRefusal(400, $"The period start is not a period start ({TaxReturnErrors.PeriodStartInvalid} on periodStart), or no company is named ({AccessErrorCodes.CompanyRequired})."),
            new EndpointRefusal(401, $"Not signed in ({AccessErrorCodes.Unauthenticated})."),
            new EndpointRefusal(403, $"The caller may not read reports ({AccessErrorCodes.MissingScope}, {AccessErrorCodes.NotPermitted})."),
            new EndpointRefusal(404, $"The return is not offered to the company, or the company does not exist ({TaxReturnErrors.ReturnUnknown}, {FinanceErrors.CompanyNotFound})."),
            new EndpointRefusal(500, $"The read would exceed the row cap ({ContractErrorCodes.ReadTooManyRows})."),
            new EndpointRefusal(503, $"No kernel is configured on this server ({ContractErrorCodes.ReadUnavailable})."),
        ])
    {
        Operation = NewDayScopes.ReportingRead,
        AgentReadable = true,
    };

    /// <summary>
    /// <c>GET /tax-returns/{returnCode}/first-period-change?firstPeriod=yyyy-MM-dd</c> (spec vat-returns-history decision
    /// 17), declared once and mapped from its declaration (spec generated-module-routes): an MCP read tool, so an agent
    /// sees what <c>vat.set-first-period</c> would change without running it.
    /// </summary>
    public static readonly EndpointContract FirstPeriodChange = new(
        "GET",
        "/tax-returns/{returnCode}/first-period-change",
        "get_tax_first_period_change",
        "First period change",
        "What setting the first period New Day files a return for would change: the effective first period and where it comes from, the proposed one, the periods it would hide (no filing here; they stop being due or warned on close) and the periods that would become due. Writes nothing; a person runs vat.set-first-period.",
        null,
        typeof(TaxFirstPeriodChange),
        "What the change would do.",
        [new EndpointParameter("returnCode", typeof(string), "The return code, e.g. as the period list names it.")],
        [
            new EndpointRefusal(400, $"The first period is not a period start or before the return's first period ({TaxReturnErrors.PeriodStartInvalid}, {TaxReturnErrors.PeriodBeforeDefinition} on firstPeriod), or the request is not valid ({AccessErrorCodes.CompanyRequired})."),
            new EndpointRefusal(401, $"Not signed in ({AccessErrorCodes.Unauthenticated})."),
            new EndpointRefusal(403, $"The caller may not read reports ({AccessErrorCodes.MissingScope}, {AccessErrorCodes.NotPermitted})."),
            new EndpointRefusal(404, $"The return is not offered to the company, or the company does not exist ({TaxReturnErrors.ReturnUnknown}, {FinanceErrors.CompanyNotFound})."),
            new EndpointRefusal(500, $"The read would exceed the row cap ({ContractErrorCodes.ReadTooManyRows})."),
            new EndpointRefusal(503, $"No kernel is configured on this server ({ContractErrorCodes.ReadUnavailable})."),
        ])
    {
        Query = typeof(TaxFirstPeriodChangeQuery),
        Operation = NewDayScopes.ReportingRead,
        AgentReadable = true,
    };

    /// <summary>
    /// <c>GET /vat/reconciliation/{returnCode}?from=yyyy-MM-dd&amp;to=yyyy-MM-dd</c> (spec standard-reports sections 3 and 5),
    /// declared once and mapped from its declaration: the MCP read tool <c>get_vat_reconciliation</c>.
    /// </summary>
    public static readonly EndpointContract Reconciliation = new(
        "GET",
        "/vat/reconciliation/{returnCode}",
        "get_vat_reconciliation",
        "VAT reconciliation",
        "Compares a tax return with the books over a range of periods: per period and check the declared, filed, booked and ledger amounts with their differences, as get_tax_period computes them; their totals; and the opening balance, movement, settlements and closing balance of each check's accounts. reconciles is true only when the ledger was read, at least one check was compared, every check of every period reconciles and no filed period needs an amendment. When it is false, the checks with reconciles false and the warnings say why. When the accounts have too many journal lines, the figures that need them are null.",
        null,
        typeof(VatReconciliationReport),
        "The reconciliation.",
        [new EndpointParameter("returnCode", typeof(string), "The return code, e.g. as the period list names it.")],
        [
            new EndpointRefusal(400, $"The range ends before it starts or starts before 1900 ({TaxReturnErrors.ReconciliationRangeInvalid} on from) or has more than 24 periods ({TaxReturnErrors.ReconciliationRangeTooLong} on to), a date is missing or not a date ({ContractErrorCodes.InvalidPayload}), or no company is named ({AccessErrorCodes.CompanyRequired})."),
            new EndpointRefusal(401, $"Not signed in ({AccessErrorCodes.Unauthenticated})."),
            new EndpointRefusal(403, $"The caller may not read reports ({AccessErrorCodes.MissingScope}, {AccessErrorCodes.NotPermitted})."),
            new EndpointRefusal(404, $"The return is not offered to the company, or the company does not exist ({TaxReturnErrors.ReturnUnknown}, {FinanceErrors.CompanyNotFound})."),
            new EndpointRefusal(500, $"The read would exceed the row cap ({ContractErrorCodes.ReadTooManyRows})."),
            new EndpointRefusal(503, $"No kernel is configured on this server ({ContractErrorCodes.ReadUnavailable}), or the server stayed busy with other reconciliations ({TaxReturnErrors.ReconciliationBusy}, with Retry-After)."),
        ])
    {
        Query = typeof(VatReconciliationQuery),
        Operation = NewDayScopes.ReportingRead,
        AgentReadable = true,
    };

    private static Task<IResult> ReconciliationAsync(HttpContext http, string returnCode) =>
        ReadAsync(http, async reader =>
        {
            if (!TryDate(http, "from", out var from, out var refusal) || !TryDate(http, "to", out var to, out refusal))
            {
                return refusal;
            }

            return Json(await reader.ReconciliationAsync(returnCode, from, to, http.RequestAborted).ConfigureAwait(false));
        });

    /// <summary>A required date of the query, or its refusal, as the report routes refuse one.</summary>
    private static bool TryDate(HttpContext http, string name, out DateOnly date, [NotNullWhen(false)] out IResult? refusal)
    {
        var text = http.Request.Query[name].ToString();
        var read = DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
        refusal = read ? null : ContractEndpoints.Refusal(StatusCodes.Status400BadRequest, new TypedError(
            ContractErrorCodes.InvalidPayload, text.Length == 0 ? $"{name} is required, as yyyy-MM-dd." : $"{name} is a date as yyyy-MM-dd.", name, "report-request"));
        return read;
    }

    private static Task<IResult> FirstPeriodChangeAsync(HttpContext http, string returnCode) =>
        ReadAsync(http, async reader =>
        {
            if (!DateOnly.TryParseExact(http.Request.Query["firstPeriod"].ToString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var first))
            {
                return ContractEndpoints.Refusal(StatusCodes.Status400BadRequest, new TypedError(
                    TaxReturnErrors.PeriodStartInvalid, "The first period is a date as yyyy-MM-dd.", "firstPeriod", "period-start"));
            }

            return Json(await reader.FirstPeriodChangeAsync(returnCode, first, http.RequestAborted).ConfigureAwait(false));
        });

    private static Task<IResult> PeriodsAsync(HttpContext http) =>
        ReadAsync(http, async reader => Json(await reader.PeriodsAsync(http.RequestAborted).ConfigureAwait(false)));

    private static Task<IResult> PeriodAsync(HttpContext http, string returnCode, string periodStart) =>
        ReadAsync(http, async reader =>
        {
            if (!DateOnly.TryParseExact(periodStart, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start))
            {
                return ContractEndpoints.Refusal(StatusCodes.Status400BadRequest, new TypedError(
                    TaxReturnErrors.PeriodStartInvalid, "The period start is a date as yyyy-MM-dd.", "periodStart", "period-start"));
            }

            return Json(await reader.PeriodAsync(returnCode, start, http.RequestAborted).ConfigureAwait(false));
        });

    /// <summary>
    /// Authenticates the caller and checks its read access, then answers with <paramref name="read"/>; a refused read
    /// becomes 404 or 400, or 503 when the server is busy with other reconciliations. The scope <c>reporting.read</c> is the routes' declared operation, which <c>MapContract</c>
    /// checks before this runs.
    /// </summary>
    private static async Task<IResult> ReadAsync(HttpContext http, Func<TaxReturnReader, Task<IResult>> read)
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
            var services = http.RequestServices;
            var reader = new TaxReturnReader(services.GetRequiredService<ModuleCatalog>(), scope, services.GetRequiredService<TaxReturnReadOptions>())
            {
                Slots = services.GetRequiredService<VatReconciliationSlots>(),
            };
            return await read(reader).ConfigureAwait(false);
        }
        catch (TaxReturnReadException e) when (e.Error.Code == TaxReturnErrors.ReconciliationBusy)
        {
            http.Response.Headers.RetryAfter = VatReconciliationSlots.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            return ContractEndpoints.Refusal(StatusCodes.Status503ServiceUnavailable, e.Error);
        }
        catch (TaxReturnReadException e)
        {
            var status = e.Error.Code is TaxReturnErrors.ReturnUnknown or FinanceErrors.CompanyNotFound ? StatusCodes.Status404NotFound : StatusCodes.Status400BadRequest;
            return ContractEndpoints.Refusal(status, e.Error);
        }
        catch (ReadLimitExceededException e)
        {
            return ContractEndpoints.Refusal(StatusCodes.Status500InternalServerError, new TypedError(ContractErrorCodes.ReadTooManyRows, e.Message, rule: "read-row-cap"));
        }
    }

    private static IResult Json<T>(T value) => Results.Json(value, ContractJson.Options);
}

/// <summary>The query of <c>GET /tax-returns/{returnCode}/first-period-change</c>.</summary>
/// <param name="FirstPeriod">The proposed first period.</param>
public sealed record TaxFirstPeriodChangeQuery(
    [Hint("en", "The proposed first period, the first day of a period, as yyyy-MM-dd.")] DateOnly FirstPeriod);

/// <summary>The query of <c>GET /vat/reconciliation/{returnCode}</c>.</summary>
/// <param name="From">The first day a period of the range may start on.</param>
/// <param name="To">The last day a period of the range may start on.</param>
public sealed record VatReconciliationQuery(
    [Hint("en", "Read the periods that start on or after this day, as yyyy-MM-dd.")] DateOnly From,
    [Hint("en", "Read the periods that start on or before this day, as yyyy-MM-dd; at most 24 periods.")] DateOnly To);
