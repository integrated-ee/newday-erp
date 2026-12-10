using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.Host;

/// <summary>
/// Maps a declared <see cref="EndpointContract"/> as a route (spec <c>docs/specs/platform-hooks-invites.md</c> Q38, #285):
/// the method and the path are read from the contract, never written a second time, and the endpoint carries the
/// contract as metadata, so the route and the generated OpenAPI cannot drift apart.
/// </summary>
public static class EndpointContractRoutes
{
    /// <summary>
    /// Maps <paramref name="handler"/> at the contract's method and path, with the contract as endpoint metadata.
    /// Secure by default: when identity is installed the route requires a valid bearer access token (the API policy, as
    /// the generic command and read surface does), so a route mapped here is never anonymous by oversight. A handler
    /// that authenticates the token itself (e.g. to answer the typed 401 its contract declares) passes
    /// <paramref name="authenticatesItself"/>; a public route says so with <c>AllowAnonymous()</c>. When the contract
    /// names a route operation (<see cref="EndpointContract.Operation"/>), the caller must be permitted it by
    /// <c>ICommandAccessPolicy.CheckOperation</c> before the handler runs (spec generated-module-routes GR9, GR10); when it
    /// names a command instead (<see cref="EndpointContract.Command"/>), the caller must be permitted that command by
    /// <c>ICommandAccessPolicy.Check</c>, refused as <c>POST /commands/{name}</c> refuses (spec mcp-parity decision 8).
    /// </summary>
    /// <param name="routes">Where to map the route.</param>
    /// <param name="contract">The declared contract.</param>
    /// <param name="handler">The request handler.</param>
    /// <param name="authenticatesItself">True when the handler authenticates the caller itself; no authorization is added.</param>
    /// <returns>The route's builder, e.g. for <c>AllowAnonymous()</c>.</returns>
    public static RouteHandlerBuilder MapContract(this IEndpointRouteBuilder routes, EndpointContract contract, Delegate handler, bool authenticatesItself = false)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(contract);
        ArgumentNullException.ThrowIfNull(handler);
        var route = routes.MapMethods(contract.Path, [contract.Method], handler)
            .WithName(contract.OperationId)
            .WithMetadata(contract, ContractRouteMarker.Instance);

        // A declared route operation authorizes the route before its handler runs (spec generated-module-routes GR9,
        // GR10): no caller is 401, a refusal is 403 (400 for auth.company-required) with exactly the policy's error, as
        // GET /me/commands decides it.
        if (contract.Operation is { } operation)
        {
            route.AddEndpointFilter(async (context, next) =>
                await ContractEndpoints.OperationRefusalAsync(context.HttpContext, operation).ConfigureAwait(false) is { } refusal
                    ? refusal
                    : await next(context).ConfigureAwait(false));
        }
        else if (contract.Command is { } command)
        {
            // A route authorized by a command (spec mcp-parity decision 8) refuses exactly as POST /commands/{command}
            // refuses the same caller, before its handler runs.
            route.AddEndpointFilter(async (context, next) =>
                await CommandRouteAuthorization.RefusalAsync(context.HttpContext, command).ConfigureAwait(false) is { } refusal
                    ? refusal
                    : await next(context).ConfigureAwait(false));
        }

        // Without identity there is no authentication to require (the development stand-ins), as for the generic surface.
        return authenticatesItself || routes.ServiceProvider.GetService<IdentityRuntime>() is null
            ? route
            : route.RequireAuthorization(NewDayIdentity.ApiPolicy);
    }
}
