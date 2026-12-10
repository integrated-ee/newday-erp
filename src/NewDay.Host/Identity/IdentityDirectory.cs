using Microsoft.EntityFrameworkCore;
using NewDay.Kernel;

namespace NewDay.Host.Identity;

/// <summary>Kinds of principal as written in the <see cref="NewDayClaims.Kind"/> claim.</summary>
internal static class PrincipalKinds
{
    public const string Person = "person";
    public const string Agent = "agent";
    public const string Service = "service";

    public static ActorKind? ToActorKind(string? kind) => kind switch
    {
        Person => ActorKind.Person,
        Agent => ActorKind.Agent,
        Service => ActorKind.Plugin,
        _ => null,
    };
}

/// <summary>A role assignment resolved to the commands it allows.</summary>
/// <param name="Companies">The companies; null for every company of the tenant.</param>
/// <param name="Commands">Command patterns from the role's permission sets.</param>
internal sealed record Grant(IReadOnlyList<Guid>? Companies, IReadOnlyList<string> Commands)
{
    public bool Covers(string contractName, CompanyId? company, bool tenantLevel) =>
        (tenantLevel ? Companies is null : Companies is null || (company is { } c && Companies.Contains(c.Value)))
        && Commands.Any(p => CommandPattern.Matches(p, contractName));
}

/// <summary>
/// A principal as it stands now in the store: who it is, what its roles allow, and for an agent its
/// own ceiling and owner. Built fresh for every token issue and every command, so a suspended
/// membership, paused agent or removed role takes effect at once.
/// </summary>
internal sealed record ResolvedPrincipal(
    Guid Id,
    string Kind,
    TenantRecord Tenant,
    string DisplayName,
    IReadOnlyList<Grant> Grants,
    IReadOnlyList<string>? AgentCommands,
    Guid? OwnerPersonId)
{
    /// <summary>True when the principal may run the command in the company.</summary>
    public bool Allows(string contractName, CompanyId? company, bool tenantLevel) =>
        (AgentCommands is null || AgentCommands.Any(p => CommandPattern.Matches(p, contractName)))
        && Grants.Any(g => g.Covers(contractName, company, tenantLevel));

    /// <summary>True when the principal could run at least one command of the scope somewhere in the tenant (a tenant-level one only through a role for every company).</summary>
    public bool CanHold(ScopeDefinition scope, ScopeCatalog catalog) =>
        scope.Commands.Any(s =>
            (AgentCommands is null || AgentCommands.Any(a => CommandPattern.Overlaps(s, a)))
            && Grants.Any(g => (g.Companies is null || !catalog.IsTenantLevelPattern(s)) && g.Commands.Any(c => CommandPattern.Overlaps(s, c))));

    /// <summary>True when some grant covers every company.</summary>
    public bool AllCompanies => Grants.Any(g => g.Companies is null);

    /// <summary>The companies named by the grants.</summary>
    public IReadOnlyList<Guid> Companies => AllCompanies
        ? []
        : Grants.SelectMany(g => g.Companies ?? []).Distinct().Order().ToArray();
}

/// <summary>Reads principals, memberships and grants from the identity store.</summary>
/// <param name="db">The store.</param>
/// <param name="time">The clock (for validity dates).</param>
internal sealed class IdentityDirectory(IdentityDbContext db, TimeProvider time)
{
    private DateOnly Today => DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);

    /// <summary>The person's active membership in the tenant, or null.</summary>
    public async Task<MembershipRecord?> ActiveMembershipAsync(Guid tenantId, Guid personId, CancellationToken cancellationToken)
    {
        var today = Today;
        var membership = await db.Memberships.AsNoTracking()
            .FirstOrDefaultAsync(m => m.TenantId == tenantId && m.PersonId == personId, cancellationToken)
            .ConfigureAwait(false);
        return membership is { Status: MembershipStatus.Active } && membership.ValidFrom <= today && (membership.ValidTo is null || membership.ValidTo >= today)
            ? membership
            : null;
    }

    /// <summary>The person's active memberships, newest tenant first.</summary>
    public async Task<IReadOnlyList<TenantRecord>> TenantsOfAsync(Guid personId, CancellationToken cancellationToken)
    {
        var today = Today;
        var memberships = await db.Memberships.AsNoTracking()
            .Where(m => m.PersonId == personId && m.Status == MembershipStatus.Active)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var tenantIds = memberships
            .Where(m => m.ValidFrom <= today && (m.ValidTo is null || m.ValidTo >= today))
            .Select(m => m.TenantId)
            .ToArray();
        return await db.Tenants.AsNoTracking().Where(t => tenantIds.Contains(t.Id)).OrderBy(t => t.Slug).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A person, or null.</summary>
    public Task<PersonRecord?> PersonAsync(Guid personId, CancellationToken cancellationToken) =>
        db.Persons.AsNoTracking().FirstOrDefaultAsync(p => p.Id == personId, cancellationToken);

    /// <summary>The person linked to this identity at its provider, or null.</summary>
    public Task<PersonRecord?> PersonByIdentityAsync(string issuer, string subject, CancellationToken cancellationToken) =>
        db.Persons.AsNoTracking().FirstOrDefaultAsync(p => p.Issuer == issuer && p.Subject == subject, cancellationToken);

    /// <summary>The tenant with this slug, or null.</summary>
    public Task<TenantRecord?> TenantBySlugAsync(string slug, CancellationToken cancellationToken) =>
        db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Slug == slug, cancellationToken);

    /// <summary>Up to two tenants, to tell whether there is only one.</summary>
    public async Task<IReadOnlyList<TenantRecord>> SomeTenantsAsync(CancellationToken cancellationToken) =>
        await db.Tenants.AsNoTracking().OrderBy(t => t.Slug).Take(2).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>A person's membership rows, whatever their status.</summary>
    public async Task<IReadOnlyList<MembershipRecord>> MembershipsOfAsync(Guid personId, CancellationToken cancellationToken) =>
        await db.Memberships.AsNoTracking().Where(m => m.PersonId == personId).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>A tenant by id, or null.</summary>
    public Task<TenantRecord?> TenantAsync(Guid tenantId, CancellationToken cancellationToken) =>
        db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tenantId, cancellationToken);

    /// <summary>A dev person by sign-in name (email), or null.</summary>
    public Task<PersonRecord?> DevPersonAsync(string email, CancellationToken cancellationToken) =>
        db.Persons.AsNoTracking().FirstOrDefaultAsync(p => p.Issuer == DevTenant.DevIssuer && p.Subject == email, cancellationToken);

    /// <summary>Every dev person, by sign-in name.</summary>
    public async Task<IReadOnlyList<PersonRecord>> DevPersonsAsync(CancellationToken cancellationToken) =>
        await db.Persons.AsNoTracking().Where(p => p.Issuer == DevTenant.DevIssuer).OrderBy(p => p.Subject)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>The agent principal of a client for an owner, or null.</summary>
    public Task<AgentPrincipalRecord?> FindAgentAsync(Guid tenantId, string clientId, Guid ownerPersonId, CancellationToken cancellationToken) =>
        db.AgentPrincipals.AsNoTracking()
            .FirstOrDefaultAsync(a => a.TenantId == tenantId && a.ClientId == clientId && a.OwnerPersonId == ownerPersonId, cancellationToken);

    /// <summary>The client's registration, or null.</summary>
    public Task<ClientRecord?> ClientAsync(string clientId, CancellationToken cancellationToken) =>
        db.Clients.AsNoTracking().FirstOrDefaultAsync(c => c.ClientId == clientId, cancellationToken);

    /// <summary>A person in a tenant, or null when the person has no active membership there.</summary>
    public async Task<ResolvedPrincipal?> ResolvePersonAsync(Guid tenantId, Guid personId, CancellationToken cancellationToken)
    {
        var tenant = await db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tenantId, cancellationToken).ConfigureAwait(false);
        var person = await PersonAsync(personId, cancellationToken).ConfigureAwait(false);
        if (tenant is null || person is null || await ActiveMembershipAsync(tenantId, personId, cancellationToken).ConfigureAwait(false) is null)
        {
            return null;
        }

        var grants = await GrantsAsync(tenantId, personId, cancellationToken).ConfigureAwait(false);
        return new(personId, PrincipalKinds.Person, tenant, person.DisplayName, grants, null, null);
    }

    /// <summary>An active agent principal whose owner is an active member, or null. Its grants are its owner's.</summary>
    public async Task<ResolvedPrincipal?> ResolveAgentAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken)
    {
        var agent = await db.AgentPrincipals.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == agentId && a.TenantId == tenantId, cancellationToken).ConfigureAwait(false);
        if (agent is not { Active: true })
        {
            return null;
        }

        var client = await ClientAsync(agent.ClientId, cancellationToken).ConfigureAwait(false);
        var owner = await ResolvePersonAsync(tenantId, agent.OwnerPersonId, cancellationToken).ConfigureAwait(false);
        if (client is not { Active: true, Kind: ClientKind.Agent } || owner is null)
        {
            return null;
        }

        return new(agent.Id, PrincipalKinds.Agent, owner.Tenant, agent.DisplayName, owner.Grants, agent.Commands, owner.Id);
    }

    /// <summary>An active service principal, or null.</summary>
    public async Task<ResolvedPrincipal?> ResolveServiceAsync(Guid tenantId, Guid principalId, CancellationToken cancellationToken)
    {
        var client = await db.Clients.AsNoTracking()
            .FirstOrDefaultAsync(c => c.PrincipalId == principalId && c.TenantId == tenantId && c.Kind == ClientKind.Service, cancellationToken)
            .ConfigureAwait(false);
        var tenant = await db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tenantId, cancellationToken).ConfigureAwait(false);
        if (client is not { Active: true } || tenant is null)
        {
            return null;
        }

        var grants = await GrantsAsync(tenantId, principalId, cancellationToken).ConfigureAwait(false);
        return new(principalId, PrincipalKinds.Service, tenant, client.DisplayName, grants, null, null);
    }

    /// <summary>Resolves the principal a token names.</summary>
    public Task<ResolvedPrincipal?> ResolveAsync(string kind, Guid tenantId, Guid principalId, CancellationToken cancellationToken) => kind switch
    {
        PrincipalKinds.Person => ResolvePersonAsync(tenantId, principalId, cancellationToken),
        PrincipalKinds.Agent => ResolveAgentAsync(tenantId, principalId, cancellationToken),
        PrincipalKinds.Service => ResolveServiceAsync(tenantId, principalId, cancellationToken),
        _ => Task.FromResult<ResolvedPrincipal?>(null),
    };

    /// <summary>
    /// The agent principal of a client for an owner, created on first consent. A new agent's own
    /// ceiling is every command, so its effective permission is its owner's until an admin narrows it.
    /// </summary>
    public async Task<AgentPrincipalRecord> EnsureAgentAsync(Guid tenantId, ClientRecord client, PersonRecord owner, CancellationToken cancellationToken)
    {
        var existing = await FindAgentAsync(tenantId, client.ClientId, owner.Id, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            return existing;
        }

        var agent = new AgentPrincipalRecord
        {
            Id = Guid.CreateVersion7(time.GetUtcNow()),
            TenantId = tenantId,
            ClientId = client.ClientId,
            OwnerPersonId = owner.Id,
            DisplayName = $"{client.DisplayName} for {owner.DisplayName}",
            Commands = [CommandPattern.All],
            Active = true,
        };
        db.AgentPrincipals.Add(agent);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return agent;
        }
        catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            // Another request created it first (unique index on tenant, client, owner).
            db.Entry(agent).State = EntityState.Detached;
            return await db.AgentPrincipals.AsNoTracking()
                .FirstAsync(a => a.TenantId == tenantId && a.ClientId == client.ClientId && a.OwnerPersonId == owner.Id, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private async Task<IReadOnlyList<Grant>> GrantsAsync(Guid tenantId, Guid principalId, CancellationToken cancellationToken)
    {
        var today = Today;
        var assignments = (await db.RoleAssignments.AsNoTracking()
                .Where(a => a.TenantId == tenantId && a.PrincipalId == principalId)
                .ToListAsync(cancellationToken).ConfigureAwait(false))
            .Where(a => a.ValidFrom <= today && (a.ValidTo is null || a.ValidTo >= today))
            .ToArray();
        if (assignments.Length == 0)
        {
            return [];
        }

        var roleNames = assignments.Select(a => a.Role).Distinct().ToArray();
        var roles = await db.Roles.AsNoTracking()
            .Where(r => r.TenantId == tenantId && roleNames.Contains(r.Name))
            .ToDictionaryAsync(r => r.Name, StringComparer.Ordinal, cancellationToken).ConfigureAwait(false);
        var setNames = roles.Values.SelectMany(r => r.PermissionSets).Distinct().ToArray();
        var sets = await db.PermissionSets.AsNoTracking()
            .Where(p => p.TenantId == tenantId && setNames.Contains(p.Name))
            .ToDictionaryAsync(p => p.Name, StringComparer.Ordinal, cancellationToken).ConfigureAwait(false);

        return assignments
            .Where(a => roles.ContainsKey(a.Role))
            .Select(a => new Grant(
                a.Companies,
                roles[a.Role].PermissionSets.Where(sets.ContainsKey).SelectMany(s => sets[s].Commands).Where(CommandPattern.IsValid).Distinct().ToArray()))
            .ToArray();
    }
}
