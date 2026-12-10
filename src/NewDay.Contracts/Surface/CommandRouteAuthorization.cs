using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>
/// A declared route authorized by a command (<see cref="EndpointContract.Command"/>, spec <c>docs/specs/mcp-parity.md</c>
/// decision 8): the caller must be permitted that command, decided exactly as <c>POST /commands/{name}</c> decides it, before
/// the route's handler runs. <c>MapContract</c> checks it on REST; the route's MCP tool checks it before it reads the
/// arguments (GR32) and the route then does not check it again.
/// </summary>
public static class CommandRouteAuthorization
{
    /// <summary>
    /// Null when the caller may use <paramref name="command"/>, otherwise the refusal to answer instead of running the
    /// handler: 401 without a caller, otherwise exactly the error and status <c>POST /commands/{command}</c> gives the same
    /// caller before reading its body (403 for the access policy's refusal or a command of a feature the tenant has not
    /// turned on, 404 for a command this tenant does not have).
    /// </summary>
    /// <param name="http">The request.</param>
    /// <param name="command">The command's contract name, e.g. <c>bank-statement.import</c>.</param>
    public static async ValueTask<IResult?> RefusalAsync(HttpContext http, string command)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        if (await ContractEndpoints.CallerAsync(http).ConfigureAwait(false) is not { } caller)
        {
            return ContractEndpoints.Unauthenticated();
        }

        // An MCP tool call checked this command for its caller before reading the arguments (GR32): once per call.
        if (http.Items.TryGetValue(ContractRouteMarker.CheckedCommandKey, out var checkedCommand)
            && string.Equals(checkedCommand as string, command, StringComparison.Ordinal))
        {
            return null;
        }

        return await CommandGateway.CommandRefusalAsync(http.RequestServices, caller, command, http.RequestAborted).ConfigureAwait(false) is { } refused
            ? ContractEndpoints.Refusal(refused.Status, refused.Error)
            : null;
    }
}

/// <summary>The command check of a command-authorized route.</summary>
internal static partial class CommandGateway
{
    /// <summary>
    /// Null when <paramref name="caller"/> may run <paramref name="command"/>, otherwise the status and error
    /// <see cref="RunCommandAsync"/> refuses it with before reading any input: the command of a feature the tenant has not
    /// turned on (403), a command the caller's contracts do not have (404), the access policy's refusal (403).
    /// </summary>
    /// <param name="services">The request's services.</param>
    /// <param name="caller">The caller.</param>
    /// <param name="command">The command's contract name.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    internal static async Task<(int Status, TypedError Error)?> CommandRefusalAsync(IServiceProvider services, Caller caller, string command, CancellationToken cancellationToken)
    {
        var contracts = await ContractsForAsync(services, caller, cancellationToken).ConfigureAwait(false);
        if (contracts.FindCommand(command) is not { } contract)
        {
            return HiddenByFeature(services, command, field: null) is { } hidden
                ? (HttpStatus.Forbidden, hidden)
                : (HttpStatus.NotFound, UnknownCommand(command, field: null));
        }

        return services.GetRequiredService<ICommandAccessPolicy>().Check(caller, contract) is { } denied
            ? (HttpStatus.Forbidden, denied)
            : null;
    }
}
