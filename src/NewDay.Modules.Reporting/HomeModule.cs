using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host;
using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.Modules.Reporting;

/// <summary>
/// The home module (spec docs/specs/home-key-figures.md): declares and serves <c>GET /home/key-figures</c>
/// (<c>get_key_figures</c>, route operation <see cref="KeyFiguresService.Operation"/>, an MCP read tool), whose figures
/// <see cref="KeyFiguresService"/> reads from finance, payments, bank and tax returns. Its own module, so the reporting
/// module's routes stay its six and the home page's composition has one owner.
/// </summary>
public sealed class HomeModule : IHostedModule
{
    /// <summary>The module's name.</summary>
    public const string ModuleName = "home";

    /// <inheritdoc />
    public string Name => ModuleName;

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.About(ModuleTexts.About(null, "Home", "Avaleht", "The key figures on the home page: money in bank and cash, receivables, payables and the work queue.", "Avalehe põhinäitajad: raha pangas ja kassas, nõuded, võlad ja tööjärjekord."));
        builder.Endpoint(HomeEndpoints.KeyFigures);
    }

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, HostedModuleContext context)
    {
        // The read uses the host's kernel; no services of its own.
    }

    /// <inheritdoc />
    public void MapRoutes(IEndpointRouteBuilder routes) => routes.MapContract(HomeEndpoints.KeyFigures, (Delegate)HomeEndpoints.KeyFiguresAsync);
}

/// <summary>The home module's route, declared once and mapped from its declaration (spec generated-module-routes).</summary>
internal static class HomeEndpoints
{
    /// <summary>
    /// <c>GET /home/key-figures</c>: a member read (<c>home.read</c>, which the identity policy permits every member);
    /// the financial sections inside need <c>reporting.read</c> and are null without it.
    /// </summary>
    public static readonly EndpointContract KeyFigures = new(
        "GET",
        KeyFiguresService.Path,
        "get_key_figures",
        "Key figures",
        "The company's key figures as of a day (today when left out): money in bank and cash, open receivables and payables with what is overdue and due within 7 days, the balance sheet totals, profit this month and this year next to last year, the VAT of the period to file next, and what waits for a person. Every figure carries a link to the list or report behind it. A section the caller may not read (it needs reporting.read) is null.",
        null,
        typeof(KeyFigures),
        "The key figures.",
        [],
        [
            new EndpointRefusal(
                400,
                $"The request is not valid ({ContractErrorCodes.InvalidPayload}, {AccessErrorCodes.CompanyRequired}) or the date is refused ({ReportingErrors.PeriodInvalid} on asOf)."),
            new EndpointRefusal(401, $"Not signed in ({AccessErrorCodes.Unauthenticated})."),
            new EndpointRefusal(403, $"The caller has no membership ({AccessErrorCodes.NoMembership}) or no role in the company ({AccessErrorCodes.NotPermitted})."),
            new EndpointRefusal(500, $"The read would exceed the row cap ({ContractErrorCodes.ReadTooManyRows})."),
            new EndpointRefusal(503, $"No kernel is configured on this server ({ContractErrorCodes.ReadUnavailable})."),
        ])
    {
        Query = typeof(KeyFiguresQuery),
        Operation = KeyFiguresService.Operation,
        AgentReadable = true,
    };

    /// <summary>
    /// Answers the route: the caller's read access to its company is checked (the route operation was checked before the
    /// handler ran), then <see cref="KeyFiguresService"/> reads with the caller's permissions; a
    /// <see cref="ReportException"/> becomes 400.
    /// </summary>
    public static async Task<IResult> KeyFiguresAsync(HttpContext http)
    {
        var (caller, refusal) = await ContractEndpoints.ReadCallerAsync(http).ConfigureAwait(false);
        if (caller is null)
        {
            return refusal!;
        }

        DateOnly? asOf = null;
        if (http.Request.Query.TryGetValue("asOf", out var values) && values.Count > 0 && !string.IsNullOrEmpty(values[0]))
        {
            if (!DateOnly.TryParseExact(values[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                return ContractEndpoints.Refusal(StatusCodes.Status400BadRequest, new TypedError(
                    ContractErrorCodes.InvalidPayload, "asOf is a date as yyyy-MM-dd.", "asOf", "key-figures-request"));
            }

            asOf = date;
        }

        if (await ContractEndpoints.ReadScopeOfAsync(http, caller).ConfigureAwait(false) is not { } scope)
        {
            return ContractEndpoints.Refusal(StatusCodes.Status503ServiceUnavailable, new TypedError(
                ContractErrorCodes.ReadUnavailable, "Reading is not available on this server: no kernel is configured.", rule: "kernel-installed"));
        }

        var services = http.RequestServices;
        var policy = services.GetRequiredService<ICommandAccessPolicy>();
        try
        {
            var figures = await new KeyFiguresService(services.GetRequiredService<ModuleCatalog>(), scope, operation => policy.PermitsOperation(caller, operation))
                .ReadAsync(new KeyFiguresRequest(asOf), http.RequestAborted).ConfigureAwait(false);
            return Results.Json(figures, ContractJson.Options);
        }
        catch (ReportException e)
        {
            return Results.Json(new ErrorResponse(e.Errors), ContractJson.Options, contentType: null, statusCode: StatusCodes.Status400BadRequest);
        }
        catch (ReadLimitExceededException e)
        {
            return ContractEndpoints.Refusal(StatusCodes.Status500InternalServerError, new TypedError(ContractErrorCodes.ReadTooManyRows, e.Message, rule: "read-row-cap"));
        }
    }
}
