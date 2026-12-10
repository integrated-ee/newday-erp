using Microsoft.EntityFrameworkCore;
using NewDay.Contracts;

namespace NewDay.Host.Identity;

/// <summary>
/// Names the principals of the caller's tenant for display (ADR 0009 item 1): a person who has, or had, a
/// membership in the tenant (history must still name people who left), an agent principal of the tenant
/// with its client's name and its owner, and a service client's principal (kind <c>plugin</c>). Principals
/// of other tenants are not found.
/// </summary>
/// <param name="db">The identity store.</param>
internal sealed class IdentityPrincipalDirectory(IdentityDbContext db) : IPrincipalDirectory
{
    public async ValueTask<PrincipalResponse?> FindAsync(Caller caller, string id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        if (!Guid.TryParse(id, out var principalId) || principalId == Guid.Empty)
        {
            return null;
        }

        var tenant = caller.Context.Tenant.Value;
        if (await PersonAsync(tenant, principalId, cancellationToken).ConfigureAwait(false) is { } person)
        {
            return new PrincipalResponse(person.Id, person.Kind, person.Name, person.Email, null);
        }

        var agent = await db.AgentPrincipals.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == principalId && a.TenantId == tenant, cancellationToken).ConfigureAwait(false);
        if (agent is not null)
        {
            var client = await db.Clients.AsNoTracking()
                .FirstOrDefaultAsync(c => c.ClientId == agent.ClientId, cancellationToken).ConfigureAwait(false);
            var owner = await PersonAsync(tenant, agent.OwnerPersonId, cancellationToken).ConfigureAwait(false);
            return new PrincipalResponse(agent.Id.ToString("D"), PrincipalKinds.Agent, client?.DisplayName ?? agent.DisplayName, null, owner);
        }

        var service = await db.Clients.AsNoTracking()
            .FirstOrDefaultAsync(c => c.PrincipalId == principalId && c.TenantId == tenant && c.Kind == ClientKind.Service, cancellationToken)
            .ConfigureAwait(false);
        return service is null ? null : new PrincipalResponse(principalId.ToString("D"), "plugin", service.DisplayName, null, null);
    }

    /// <summary>A person with any membership (active or not) in the tenant, or null.</summary>
    private async Task<PrincipalOwnerResponse?> PersonAsync(Guid tenant, Guid personId, CancellationToken cancellationToken)
    {
        var member = await db.Memberships.AsNoTracking()
            .AnyAsync(m => m.TenantId == tenant && m.PersonId == personId, cancellationToken).ConfigureAwait(false);
        if (!member)
        {
            return null;
        }

        var person = await db.Persons.AsNoTracking().FirstOrDefaultAsync(p => p.Id == personId, cancellationToken).ConfigureAwait(false);
        return person is null ? null : new PrincipalOwnerResponse(person.Id.ToString("D"), PrincipalKinds.Person, person.DisplayName, string.IsNullOrEmpty(person.Email) ? null : person.Email);
    }
}
