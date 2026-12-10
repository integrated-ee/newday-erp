using Microsoft.Extensions.Hosting;

namespace NewDay.Contracts;

/// <summary>
/// Who a principal is, for display (<c>GET /principals/{id}</c>, ADR 0009 item 1): a person, an agent with
/// the person it acts for, or an integration.
/// </summary>
/// <param name="Id">The principal id, as explain and history write actors.</param>
/// <param name="Kind">The actor kind explain and history write: <c>person</c>, <c>agent</c> or <c>plugin</c> (an integration).</param>
/// <param name="Name">The display name: a person's name, an agent's or integration's client name.</param>
/// <param name="Email">A person's email; null for agents and integrations.</param>
/// <param name="OnBehalfOf">For an agent, the person it acts for; null otherwise.</param>
public sealed record PrincipalResponse(string Id, string Kind, string Name, string? Email, PrincipalOwnerResponse? OnBehalfOf);

/// <summary>The person an agent acts for, in <see cref="PrincipalResponse.OnBehalfOf"/>.</summary>
/// <param name="Id">The person's principal id.</param>
/// <param name="Kind">Always <c>person</c>.</param>
/// <param name="Name">The person's display name.</param>
/// <param name="Email">The person's email, or null.</param>
public sealed record PrincipalOwnerResponse(string Id, string Kind, string Name, string? Email);

/// <summary>
/// Resolves principals of the caller's tenant for display. Identity implements it from its store; the
/// <see cref="DevelopmentPrincipalDirectory"/> serves local runs without identity.
/// </summary>
public interface IPrincipalDirectory
{
    /// <summary>The principal with this id in the caller's tenant, or null when there is none (or the id is malformed).</summary>
    /// <param name="caller">The caller; its tenant scopes the search.</param>
    /// <param name="id">The principal id.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    ValueTask<PrincipalResponse?> FindAsync(Caller caller, string id, CancellationToken cancellationToken);
}

/// <summary>
/// Names the <see cref="DevelopmentCallerContext"/>'s person and agent in the Development and Testing
/// environments, until identity replaces it; anywhere else it finds nobody (fail closed).
/// </summary>
public sealed class DevelopmentPrincipalDirectory : IPrincipalDirectory
{
    private static readonly PrincipalOwnerResponse Owner = new(DevelopmentCallerContext.PersonId, "person", "Developer", null);

    private readonly bool _enabled;

    /// <summary>Creates the stand-in.</summary>
    /// <param name="environment">The host environment.</param>
    public DevelopmentPrincipalDirectory(IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        _enabled = DevelopmentCallerContext.IsDevelopment(environment);
    }

    /// <inheritdoc />
    public ValueTask<PrincipalResponse?> FindAsync(Caller caller, string id, CancellationToken cancellationToken)
    {
        PrincipalResponse? found = !_enabled
            ? null
            : id switch
            {
                DevelopmentCallerContext.PersonId => new(Owner.Id, Owner.Kind, Owner.Name, Owner.Email, null),
                DevelopmentCallerContext.AgentId => new(DevelopmentCallerContext.AgentId, "agent", "Development agent", null, Owner),
                _ => null,
            };
        return ValueTask.FromResult(found);
    }
}
