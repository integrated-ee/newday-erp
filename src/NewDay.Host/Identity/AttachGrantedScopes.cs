using OpenIddict.Server;
using static OpenIddict.Server.OpenIddictServerEvents;

namespace NewDay.Host.Identity;

/// <summary>
/// Always returns the granted scopes in token responses. OpenIddict omits <c>scope</c> when it equals
/// the request (RFC 6749 §5.1 allows that), but clients such as MCP hosts decide which tools to offer
/// from it, so New Day always states it.
/// </summary>
internal sealed class AttachGrantedScopes : IOpenIddictServerHandler<ProcessSignInContext>
{
    public static OpenIddictServerHandlerDescriptor Descriptor { get; }
        = OpenIddictServerHandlerDescriptor.CreateBuilder<ProcessSignInContext>()
            .UseSingletonHandler<AttachGrantedScopes>()
            .SetOrder(OpenIddictServerHandlers.AttachSignInParameters.Descriptor.Order + 1)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    public ValueTask HandleAsync(ProcessSignInContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.EndpointType == OpenIddictServerEndpointType.Token
            && context.Response.AccessToken is { Length: > 0 }
            && string.IsNullOrEmpty(context.Response.Scope)
            && context.AccessTokenPrincipal is { } principal)
        {
            context.Response.Scope = string.Join(' ', OpenIddict.Abstractions.OpenIddictExtensions.GetScopes(principal));
        }

        return ValueTask.CompletedTask;
    }
}
