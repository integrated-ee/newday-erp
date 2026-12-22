using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Kernel;

namespace NewDay.Host.Identity;

/// <summary>
/// Authorizes a schedule's principal at run time (spec X15, X23) over the identity store, with the same
/// rules as a token: an active membership in the company, a role whose scopes allow the command, and for
/// an agent its own ceiling intersected with its owner's current permissions. Allowed: the context the
/// occurrence runs in (the principal, and the person an agent acts for). Denied: a typed
/// <see cref="AccessErrorCodes"/> error.
/// <para>
/// A role for every company covers only the tenant's companies: those the installed company list has
/// (the kernel's companies) or a role assignment of the tenant names. A schedule in any other company id
/// is refused, as there is no such company to work in.
/// </para>
/// </summary>
public sealed class IdentitySchedulePrincipals : ISchedulePrincipals
{
    /// <summary>The entity of the tenant-wide company list (as <c>GET /companies</c> reads it).</summary>
    private const string CompanyEntity = "company";

    private readonly ScopeCatalog _catalog;
    private readonly IServiceScopeFactory _scopes;

    /// <summary>Creates the check.</summary>
    /// <param name="catalog">The scope catalog (which scope a command needs).</param>
    /// <param name="scopes">Creates the scope the identity store is read in.</param>
    public IdentitySchedulePrincipals(ScopeCatalog catalog, IServiceScopeFactory scopes)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
    }

    /// <inheritdoc />
    public Task<AccessDecision> AuthorizeAsync(TenantId tenant, CompanyId company, Actor runAs, Actor? onBehalfOf, string contractName, CancellationToken cancellationToken = default) =>
        DecideAsync(tenant, company, runAs, onBehalfOf, contractName, schedule: true, cancellationToken);

    /// <inheritdoc />
    public async Task<TypedError?> RefusalOfAsync(TenantId tenant, CompanyId company, Actor actor, Actor? onBehalfOf, string contractName, CancellationToken cancellationToken = default) =>
        (await DecideAsync(tenant, company, actor, onBehalfOf, contractName, schedule: false, cancellationToken).ConfigureAwait(false)).Error;

    /// <summary>The decision. A schedule runs no tenant-level command; an approval may, with a role for every company, as a token.</summary>
    private async Task<AccessDecision> DecideAsync(TenantId tenant, CompanyId company, Actor runAs, Actor? onBehalfOf, string contractName, bool schedule, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(runAs);
        ArgumentException.ThrowIfNullOrWhiteSpace(contractName);
        if (_catalog.ScopeFor(contractName) is null)
        {
            return Deny(AccessErrorCodes.UnknownCommand, $"No scope covers the command '{contractName}', so it cannot be authorized.", "scope-catalog");
        }

        var tenantLevel = _catalog.IsTenantLevel(contractName);
        if (schedule && tenantLevel)
        {
            return Deny(AccessErrorCodes.NotPermitted, $"'{contractName}' acts on the whole tenant; a schedule runs in one company.", "role");
        }

        var kind = runAs.Kind switch
        {
            ActorKind.Person => PrincipalKinds.Person,
            ActorKind.Agent => PrincipalKinds.Agent,
            ActorKind.Plugin => PrincipalKinds.Service,
            _ => null,
        };
        if (kind is null || !Guid.TryParse(runAs.Id, out var principalId))
        {
            return Deny(AccessErrorCodes.NoMembership, $"The schedule runs as {runAs.Kind} '{runAs.Id}', which is not a principal of the tenant.", null);
        }

        var services = _scopes.CreateAsyncScope();
        await using (services.ConfigureAwait(false))
        {
            var principal = await services.ServiceProvider.GetRequiredService<IdentityDirectory>()
                .ResolveAsync(kind, tenant.Value, principalId, cancellationToken).ConfigureAwait(false);
            if (principal is null)
            {
                return Deny(
                    AccessErrorCodes.NoMembership,
                    kind == PrincipalKinds.Agent
                        ? "The agent the schedule runs as is paused, or the person it acts for no longer has access to this tenant."
                        : "The principal the schedule runs as has no active membership in this tenant any more.",
                    null);
            }

            // An agent's schedule runs for the person it acted for when it was saved; if the agent now acts for someone
            // else, that person never asked for this work.
            if (onBehalfOf?.Id != principal.OwnerPersonId?.ToString("D"))
            {
                return Deny(AccessErrorCodes.NotPermitted, "The schedule was saved for another person than the one its principal now acts for; save it again.", "on-behalf-of");
            }

            if (!principal.Allows(contractName, company, tenantLevel))
            {
                return Deny(AccessErrorCodes.NotPermitted, $"No role of the schedule's principal in company {company} allows '{contractName}'.", "role");
            }

            var named = principal.Grants.Any(g => g.Companies is { } listed && listed.Contains(company.Value) && g.Covers(contractName, company, tenantLevel));
            if (!named && !await IsCompanyOfTenantAsync(services.ServiceProvider, tenant, company, cancellationToken).ConfigureAwait(false))
            {
                return Deny(AccessErrorCodes.NotPermitted, $"{company} is not a company of this tenant.", "company-of-tenant");
            }

            return AccessDecision.Allow(CommandAccess.ContextOf(principal, company));
        }
    }

    /// <summary>True when the kernel's company list has the company, or a role assignment of the tenant names it.</summary>
    private static async Task<bool> IsCompanyOfTenantAsync(IServiceProvider services, TenantId tenant, CompanyId company, CancellationToken cancellationToken)
    {
        var named = await services.GetRequiredService<IdentityDbContext>().RoleAssignments
            .Where(a => a.TenantId == tenant.Value && a.Companies != null)
            .Select(a => a.Companies)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (named.Any(c => c!.Contains(company.Value)))
        {
            return true;
        }

        var catalog = services.GetService<ModuleCatalog>();
        var kernel = services.GetService<IKernel>();
        var query = catalog?.Queries.FirstOrDefault(q => q.Scope == ReadScopeKind.Tenant && q.Entity == CompanyEntity);
        if (catalog is null || query is null || kernel is not IStateStore state || kernel is not IKernelHistory history)
        {
            return false;
        }

        var readModels = services.GetService<IReadModelStore>() ?? kernel as IReadModelStore;
        if (readModels is null)
        {
            return false;
        }

        // The tenant scope (no company) sorts names in the invariant order (list-usability-2 section 7).
        var scope = new ReadScope(tenant, new CompanyId(Guid.Empty), state, readModels, new ExplainService(catalog, history)) { Collation = TextCollation.Invariant };
        string? after = null;
        do
        {
            var page = await query.Read(scope, new QueryRequest(new Dictionary<string, string>(), after, QueryDefinition.MaxLimit), cancellationToken).ConfigureAwait(false);
            if (page.Rows.Any(r => IdOf(r) == company.Value.ToString("D")))
            {
                return true;
            }

            after = page.Next;
        }
        while (after is not null);
        return false;
    }

    /// <summary>The <c>Id</c> of a list row (every query row type has one).</summary>
    private static string? IdOf(object row) => row.GetType().GetProperty("Id")?.GetValue(row) switch
    {
        Guid g => g.ToString("D"),
        var other => other?.ToString(),
    };

    private static AccessDecision Deny(string code, string message, string? rule) =>
        AccessDecision.Deny(AccessDenial.Forbidden, new TypedError(code, message, null, rule));
}
