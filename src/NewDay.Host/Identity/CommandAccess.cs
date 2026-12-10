using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NewDay.Kernel;
using OpenIddict.Abstractions;

namespace NewDay.Host.Identity;

/// <summary>
/// <see cref="ICommandAccess"/> over the token's claims and the identity store. Checks, in order: a valid
/// token, a scope that covers the command, the token carries it, a company when the command needs one,
/// the principal is still an active member (for an agent: the agent is active and its owner is), and a
/// role of the principal in that company allows the command (for an agent: its own ceiling and its owner's
/// roles). Every refusal is logged with its code.
/// </summary>
public sealed partial class CommandAccess : ICommandAccess
{
    private readonly ScopeCatalog _catalog;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<CommandAccess> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="catalog">The scope catalog.</param>
    /// <param name="scopes">Creates a scope per call for the identity store.</param>
    /// <param name="logger">Logs refusals.</param>
    public CommandAccess(ScopeCatalog catalog, IServiceScopeFactory scopes, ILogger<CommandAccess> logger)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public string? RequiredScope(string contractName) => _catalog.ScopeFor(contractName);

    /// <inheritdoc />
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> ScopeLabels => _catalog.Labels;

    /// <inheritdoc />
    public bool IsVisible(ClaimsPrincipal caller, string contractName)
    {
        ArgumentNullException.ThrowIfNull(caller);
        if (TokenIdentity.From(caller) is null)
        {
            return false;
        }

        if (contractName is MetaTools.Simulate or MetaTools.Explain or MetaTools.ExecutePlan)
        {
            return true;
        }

        return _catalog.ScopeFor(contractName) is { } scope && caller.HasScope(scope);
    }

    /// <inheritdoc />
    public async Task<AccessDecision> AuthorizeAsync(ClaimsPrincipal caller, string contractName, CompanyId? company, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentException.ThrowIfNullOrWhiteSpace(contractName);

        var token = TokenIdentity.From(caller);
        ResolvedPrincipal? principal = null;
        if (token is not null)
        {
            var scopeServices = _scopes.CreateAsyncScope();
            await using (scopeServices.ConfigureAwait(false))
            {
                principal = await scopeServices.ServiceProvider.GetRequiredService<IdentityDirectory>()
                    .ResolveAsync(token.Kind, token.Tenant, token.Subject, cancellationToken).ConfigureAwait(false);
            }
        }

        return Decide(caller, token, principal, contractName, company);
    }

    /// <summary>
    /// The decision itself, without I/O: <paramref name="principal"/> is the token's principal as read from
    /// the store (null when it has no access any more). <paramref name="logRefusal"/> is false when the decision only
    /// lists what the caller may run (<c>GET /me/commands</c>): nothing was attempted, so a refusal is not logged.
    /// </summary>
    internal AccessDecision Decide(ClaimsPrincipal caller, TokenIdentity? token, ResolvedPrincipal? principal, string contractName, CompanyId? company, bool logRefusal = true)
    {

        if (token is null)
        {
            return Refuse(logRefusal, AccessDenial.Unauthenticated, AccessErrorCodes.Unauthenticated, "A valid access token is required.", contractName, null);
        }

        if (_catalog.ScopeFor(contractName) is not { } scope)
        {
            return Refuse(logRefusal, AccessDenial.Forbidden, AccessErrorCodes.UnknownCommand,
                $"No scope covers the command '{contractName}', so it cannot be authorized.", contractName, token, rule: "scope-catalog");
        }

        if (!caller.HasScope(scope))
        {
            return Refuse(logRefusal, AccessDenial.Forbidden, AccessErrorCodes.MissingScope,
                $"The command '{contractName}' needs the scope '{scope}', which the token does not carry. Sign in again and request '{scope}'.",
                contractName, token, rule: scope, args: new Dictionary<string, string>(StringComparer.Ordinal) { ["command"] = contractName, ["scope"] = scope });
        }

        var tenantLevel = _catalog.IsTenantLevel(contractName);
        if (!tenantLevel && company is null)
        {
            return Refuse(logRefusal, AccessDenial.Invalid, AccessErrorCodes.CompanyRequired,
                $"The command '{contractName}' runs in a company: name it in the route or the {IdentityPaths.CompanyHeader} header.",
                contractName, token, field: "companyId");
        }

        if (principal is null)
        {
            return Refuse(logRefusal, AccessDenial.Forbidden, AccessErrorCodes.NoMembership,
                token.Kind == PrincipalKinds.Agent
                    ? "The agent is paused, or the person it acts for no longer has access to this tenant."
                    : "The caller has no active membership in this tenant.",
                contractName, token);
        }

        if (!principal.Allows(contractName, company, tenantLevel))
        {
            return Refuse(logRefusal, AccessDenial.Forbidden, AccessErrorCodes.NotPermitted,
                tenantLevel
                    ? $"No tenant-wide role of the caller allows '{contractName}'."
                    : $"No role of the caller in company {company} allows '{contractName}'.",
                contractName, token, rule: "role");
        }

        var contextCompany = RunsWithoutCompany(contractName) ? null : company;
        return AccessDecision.Allow(ContextOf(principal, contextCompany, AuthenticationMethodsOf(caller), SignedInAtOf(caller)));
    }

    /// <summary>
    /// True when the command runs with no company in its context: a tenant-level command, except a personal-data one, which
    /// is tenant-level (an erasure or export spans every company, #51) but looks its subjects up in the company the caller
    /// names, when it names one (spec personal-data open question 12 (a)).
    /// </summary>
    /// <param name="contractName">The command's contract name.</param>
    internal bool RunsWithoutCompany(string contractName) =>
        _catalog.IsTenantLevel(contractName) && !contractName.StartsWith("person-data.", StringComparison.Ordinal);

    /// <summary>The command context of a principal in a company (empty company id when none).</summary>
    internal static CommandContext ContextOf(ResolvedPrincipal principal, CompanyId? company, IReadOnlyList<string>? authenticationMethods = null, DateTimeOffset? signedInAt = null) => new(
        new TenantId(principal.Tenant.Id),
        new CompanyId(company?.Value ?? Guid.Empty),
        new Actor(principal.Id.ToString("D"), PrincipalKinds.ToActorKind(principal.Kind)!.Value),
        OnBehalfOf: principal.OwnerPersonId is { } owner ? new Actor(owner.ToString("D"), ActorKind.Person) : null,
        AuthenticationMethods: authenticationMethods,
        SignedInAt: principal.Kind == PrincipalKinds.Person ? signedInAt : null);

    /// <summary>When the person behind a token last signed in (its <c>auth_time</c>), or null when the token has none (spec bank B98).</summary>
    /// <param name="caller">The token's principal.</param>
    internal static DateTimeOffset? SignedInAtOf(ClaimsPrincipal caller) =>
        long.TryParse(caller.GetClaim(NewDayClaims.AuthenticationTime), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : null;

    /// <summary>The <c>amr</c> values of a token (how the person proved who they are at sign-in), or null when it has none.</summary>
    /// <param name="caller">The token's principal.</param>
    internal static IReadOnlyList<string>? AuthenticationMethodsOf(ClaimsPrincipal caller) =>
        caller.GetClaims(NewDayClaims.AuthenticationMethods) is { Length: > 0 } methods ? [.. methods] : null;
    private AccessDecision Refuse(bool log, AccessDenial denial, string code, string message, string contractName, TokenIdentity? token, string? field = null, string? rule = null, IReadOnlyDictionary<string, string>? args = null)
    {
        if (log)
        {
            LogRefused(contractName, code, token);
        }

        return AccessDecision.Deny(denial, new TypedError(code, message, field, rule, args: args));
    }

    /// <summary>Logs a refusal of a command or route operation with its code (event 4601), as every attempted refusal is.</summary>
    internal void LogRefused(string contractName, string code, TokenIdentity? token) =>
        LogRefusal(_logger, contractName, code, token?.Subject.ToString("D") ?? "anonymous", token?.Kind ?? "-", token?.Tenant.ToString("D") ?? "-");

    [LoggerMessage(EventId = 4601, Level = LogLevel.Warning, Message = "Refused {Command} with {Code} for {Kind} {Principal} in tenant {Tenant}")]
    private static partial void LogRefusal(ILogger logger, string command, string code, string principal, string kind, string tenant);
}

/// <summary>The New Day claims of a validated access token.</summary>
/// <param name="Subject">The principal id.</param>
/// <param name="Kind">The principal kind (<see cref="PrincipalKinds"/>).</param>
/// <param name="Tenant">The tenant id.</param>
internal sealed record TokenIdentity(Guid Subject, string Kind, Guid Tenant)
{
    /// <summary>Reads the claims; null when the principal is not authenticated or a claim is missing or malformed.</summary>
    public static TokenIdentity? From(ClaimsPrincipal principal)
    {
        if (principal.Identity is not { IsAuthenticated: true })
        {
            return null;
        }

        var kind = principal.GetClaim(NewDayClaims.Kind);
        return Guid.TryParse(principal.GetClaim(OpenIddictConstants.Claims.Subject), out var subject)
            && Guid.TryParse(principal.GetClaim(NewDayClaims.Tenant), out var tenant)
            && PrincipalKinds.ToActorKind(kind) is not null
                ? new TokenIdentity(subject, kind!, tenant)
                : null;
    }
}
