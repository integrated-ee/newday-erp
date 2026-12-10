using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Kernel;
using OpenIddict.Validation.AspNetCore;

namespace NewDay.Host.Identity;

/// <summary>Authorization of REST command endpoints.</summary>
public static class CommandEndpointExtensions
{
    private static readonly object ContextKey = new();

    /// <summary>
    /// Requires the caller to be allowed to run <paramref name="contractName"/>: authenticates the bearer
    /// token, takes the company from the route value <c>companyId</c> or the <see cref="IdentityPaths.CompanyHeader"/>
    /// header, and asks <see cref="ICommandAccess"/>. On success the handler reads the context with
    /// <see cref="GetCommandContext"/>; otherwise the response is the <see cref="TypedError"/> as JSON with
    /// 401 (plus a <c>WWW-Authenticate: Bearer</c> challenge), 403 or 400.
    /// </summary>
    /// <typeparam name="TBuilder">The endpoint builder.</typeparam>
    /// <param name="builder">The endpoint.</param>
    /// <param name="contractName">The command's contract name.</param>
    public static TBuilder RequireCommand<TBuilder>(this TBuilder builder, string contractName)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(contractName);
        builder.AddEndpointFilter(async (invocation, next) =>
        {
            var http = invocation.HttpContext;
            var authentication = await http.AuthenticateAsync(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme).ConfigureAwait(false);
            if (!authentication.Succeeded)
            {
                return new ChallengeResult(new TypedError(AccessErrorCodes.Unauthenticated, "A valid bearer access token is required."));
            }

            CompanyId? company = null;
            var raw = http.Request.RouteValues.TryGetValue("companyId", out var routeValue) && routeValue is not null
                ? Convert.ToString(routeValue, System.Globalization.CultureInfo.InvariantCulture)
                : http.Request.Headers[IdentityPaths.CompanyHeader].FirstOrDefault();
            if (!string.IsNullOrEmpty(raw))
            {
                if (!Guid.TryParse(raw, out var companyId) || companyId == Guid.Empty)
                {
                    return Results.Json(
                        new TypedError(AccessErrorCodes.CompanyRequired, $"'{raw}' is not a company id.", field: "companyId"),
                        statusCode: StatusCodes.Status400BadRequest);
                }

                company = new CompanyId(companyId);
            }

            var access = http.RequestServices.GetRequiredService<ICommandAccess>();
            var decision = await access.AuthorizeAsync(authentication.Principal, contractName, company, http.RequestAborted).ConfigureAwait(false);
            if (!decision.Allowed)
            {
                return decision.Denial switch
                {
                    AccessDenial.Unauthenticated => new ChallengeResult(decision.Error!),
                    AccessDenial.Invalid => Results.Json(decision.Error, statusCode: StatusCodes.Status400BadRequest),
                    _ => Results.Json(decision.Error, statusCode: StatusCodes.Status403Forbidden),
                };
            }

            var context = decision.Context!;
            if (Guid.TryParse(http.Request.Headers[IdentityPaths.CorrelationHeader].FirstOrDefault(), out var correlation))
            {
                context = context with { CorrelationId = correlation };
            }

            http.Items[ContextKey] = context;
            return await next(invocation).ConfigureAwait(false);
        });
        return builder;
    }

    /// <summary>The command context resolved by <see cref="RequireCommand"/>.</summary>
    /// <param name="httpContext">The request.</param>
    /// <exception cref="InvalidOperationException">The endpoint does not use <see cref="RequireCommand"/>.</exception>
    public static CommandContext GetCommandContext(this HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        return httpContext.Items.TryGetValue(ContextKey, out var value) && value is CommandContext context
            ? context
            : throw new InvalidOperationException("No command context: the endpoint must use RequireCommand.");
    }

    /// <summary>401 with the bearer challenge and the typed error as the body.</summary>
    private sealed class ChallengeResult(TypedError error) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            await httpContext.ChallengeAsync(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme).ConfigureAwait(false);
            if (!httpContext.Response.HasStarted)
            {
                httpContext.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await httpContext.Response.WriteAsJsonAsync(error, httpContext.RequestAborted).ConfigureAwait(false);
            }
        }
    }
}
