using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Kernel;
using OpenIddict.Abstractions;
using OpenIddict.Validation.AspNetCore;

namespace NewDay.Host.Identity;

/// <summary>
/// The caller of a REST or MCP request, from its bearer token: tenant and actor from the token, the
/// company from the <see cref="IdentityPaths.CompanyHeader"/> header or, when the principal works in
/// exactly one company, that company. Reads the principal from the store once per request and keeps it
/// for <see cref="IdentityCommandAccessPolicy"/>.
/// </summary>
/// <param name="access">The decision core.</param>
internal sealed class IdentityCallerContext(CommandAccess access) : ICallerContext
{
    private static readonly object ResolutionKey = new();

    public async ValueTask<Caller?> ResolveAsync(HttpContext http, ApiSurface surface, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        var authentication = await http.AuthenticateAsync(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme).ConfigureAwait(false);
        if (!authentication.Succeeded || TokenIdentity.From(authentication.Principal) is not { } token)
        {
            return null;
        }

        var principal = await http.RequestServices.GetRequiredService<IdentityDirectory>()
            .ResolveAsync(token.Kind, token.Tenant, token.Subject, cancellationToken).ConfigureAwait(false);

        var header = http.Request.Headers[IdentityPaths.CompanyHeader].FirstOrDefault();
        CompanyId? company = null;
        if (!string.IsNullOrEmpty(header))
        {
            company = Guid.TryParse(header, out var id) && id != Guid.Empty ? new CompanyId(id) : null;
        }
        else if (principal is { AllCompanies: false, Companies: [var only] })
        {
            company = new CompanyId(only);
        }

        http.Items[ResolutionKey] = new Resolution(authentication.Principal, token, principal, company);

        var context = principal is not null
            ? CommandAccess.ContextOf(principal, company, CommandAccess.AuthenticationMethodsOf(authentication.Principal), CommandAccess.SignedInAtOf(authentication.Principal))
            : new CommandContext(new TenantId(token.Tenant), new CompanyId(company?.Value ?? Guid.Empty), new Actor(token.Subject.ToString("D"), PrincipalKinds.ToActorKind(token.Kind)!.Value));
        if (Guid.TryParse(http.Request.Headers[IdentityPaths.CorrelationHeader].FirstOrDefault(), out var correlation))
        {
            context = context with { CorrelationId = correlation };
        }

        return new Caller(
            context,
            authentication.Principal.GetScopes().ToHashSet(StringComparer.Ordinal),
            context.OnBehalfOf?.Id);
    }

    /// <summary>
    /// Decides for the request's resolved caller; refuses when the caller was not resolved by this class. A listing
    /// (<paramref name="logRefusal"/> false) does not log the refusals.
    /// </summary>
    internal AccessDecision Decide(HttpContext? http, string contractName, bool logRefusal = true) =>
        http?.Items[ResolutionKey] is Resolution r
            ? access.Decide(r.User, r.Token, r.Principal, contractName, r.Company, logRefusal)
            : AccessDecision.Deny(AccessDenial.Unauthenticated, new TypedError(AccessErrorCodes.Unauthenticated, "A valid access token is required."));

    /// <summary>Whether the request's resolved caller has a grant in the request's company; null when it may read.</summary>
    internal static TypedError? DecideRead(HttpContext? http)
    {
        if (http?.Items[ResolutionKey] is not Resolution r)
        {
            return new TypedError(AccessErrorCodes.Unauthenticated, "A valid access token is required.");
        }

        if (r.Principal is null)
        {
            return new TypedError(
                AccessErrorCodes.NoMembership,
                r.Token.Kind == PrincipalKinds.Agent
                    ? "The agent is paused, or the person it acts for no longer has access."
                    : "The caller has no active membership in this tenant.",
                rule: "membership");
        }

        if (r.Company is not { } company)
        {
            return new TypedError(
                AccessErrorCodes.CompanyRequired,
                $"Reading the books needs a company: name it in the {IdentityPaths.CompanyHeader} header.",
                "companyId",
                "company-required");
        }

        return r.Principal.AllCompanies || r.Principal.Companies.Contains(company.Value)
            ? null
            : new TypedError(AccessErrorCodes.NotPermitted, $"The caller has no role in company {company}.", "companyId", "company-member");
    }

    /// <summary>
    /// <see cref="DecideRead"/> for an attempted route operation (a member operation): a refusal is logged with its code,
    /// as <see cref="CommandAccess"/> logs a refused command.
    /// </summary>
    internal TypedError? DecideOperationRead(HttpContext? http, string operation)
    {
        var refused = DecideRead(http);
        if (refused is not null)
        {
            access.LogRefused(operation, refused.Code, (http?.Items[ResolutionKey] as Resolution)?.Token);
        }

        return refused;
    }

    /// <summary>The companies the request's resolved principal has a role in; none when it was not resolved.</summary>
    internal static CompanyScope ReadableCompanies(HttpContext? http) =>
        http?.Items[ResolutionKey] is Resolution { Principal: { } principal }
            ? principal.AllCompanies ? CompanyScope.Every : new CompanyScope(false, principal.Companies.ToHashSet())
            : CompanyScope.None;

    /// <summary>True when the command runs with no company in its context (<see cref="CommandAccess.RunsWithoutCompany"/>).</summary>
    internal bool RunsWithoutCompany(string contractName) => access.RunsWithoutCompany(contractName);

    private sealed record Resolution(System.Security.Claims.ClaimsPrincipal User, TokenIdentity Token, ResolvedPrincipal? Principal, CompanyId? Company);
}

/// <summary>The companies a caller may work in: those its principal has a role in, or every company for a tenant-wide role.</summary>
/// <param name="http">The current request.</param>
internal sealed class IdentityCompanyAccess(IHttpContextAccessor http) : ICompanyAccess
{
    public CompanyScope Readable(Caller caller) => IdentityCallerContext.ReadableCompanies(http.HttpContext);
}

/// <summary>
/// Whether a caller may read (explain, record history) in the company of its request: its principal
/// needs a grant for that company, as for any command there. Reads have no command, so the command
/// policy cannot decide them. What manages access and personal data (<see cref="ScopeCatalog.IsGuarded"/>)
/// is read only with <c>identity.admin</c>.
/// </summary>
/// <param name="http">The current request.</param>
/// <param name="services">The root services (the kernel's state, for record owners).</param>
/// <param name="scopes">Says which commands and records are guarded.</param>
internal sealed class IdentityReadAccessPolicy(IHttpContextAccessor http, IServiceProvider services, ScopeCatalog scopes) : IReadAccessPolicy
{
    public TypedError? CheckRead(Caller caller) => IdentityCallerContext.DecideRead(http.HttpContext);

    /// <summary>
    /// Who changed memberships, roles and permission sets (and the invitation link key hashes), and whose personal data was
    /// exported or erased, is for people who manage them: the history of an <c>identity.*</c> or <c>person-data.*</c> record
    /// needs <c>identity.admin</c> (security review of PR #261, spec identity I61), and an identity record another tenant
    /// owns is not found (re-review, major 2).
    /// </summary>
    public async ValueTask<TypedError?> CheckHistoryAsync(Caller caller, StreamId record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        if (!scopes.IsGuarded(record.Category))
        {
            return null;
        }

        if (GuardedRefusal(caller) is { } refusal)
        {
            return refusal;
        }

        if (!record.Category.StartsWith(IdentityModule.ModuleName + ".", StringComparison.Ordinal))
        {
            return null;
        }

        var tenant = caller.Context.Tenant;
        var notFound = new TypedError(AccessErrorCodes.NotPermitted, "The record belongs to another tenant.", "record", "same-tenant");
        if (record.Category is IdentityHandlers.EmailCategory or IdentityHandlers.LinkedIdentityCategory)
        {
            return record.Key.StartsWith(tenant.Value.ToString("D") + ":", StringComparison.Ordinal) ? null : notFound;
        }

        if (services.GetService<IKernel>() is not IStateStore state)
        {
            return null;
        }

        var ownerRecord = record.Category == IdentityHandlers.OwnerCategory ? record : IdentityHandlers.OwnerRecord(record);
        var owner = (await state.GetStateAsync(tenant, ownerRecord, cancellationToken).ConfigureAwait(false))?.State as RecordOwnerState;
        return owner is null || owner.Tenant == tenant.Value ? null : notFound;
    }

    /// <summary>
    /// A guarded record is for who may read its history, also where its state is shown elsewhere. An approval or a schedule is
    /// read by every member unless something of it that is shown carries a guarded command: then it is for who may read that
    /// command's own history (spec identity I61). Asked with one step or follow-up of an approval, or with a command of a plan,
    /// it answers for that one alone. To anyone else one that does not exist, or whose commands cannot be told, is refused as
    /// well, so the refusal says nothing about the record.
    /// </summary>
    public TypedError? CheckContents(Caller caller, StreamId record, IReadOnlyCollection<object> states)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(states);
        if (GuardedRefusal(caller) is not { } refusal)
        {
            return null;
        }

        var open = !scopes.IsGuarded(record.Category)
            && (!CarriedCommands.AreIn(record.Category)
                || (states.Count > 0 && states.All(s => CarriedCommands.Of(s) is { } commands && !commands.Any(scopes.IsGuarded))));
        return open ? null : refusal;
    }

    /// <summary>The stored text of an error about access or personal data is for who may read those commands' own history (spec identity I61).</summary>
    public bool MayReadErrorText(Caller caller, string code)
    {
        ArgumentNullException.ThrowIfNull(caller);
        return !scopes.IsGuardedError(code) || GuardedRefusal(caller) is null;
    }

    /// <summary>The one right that opens what is guarded; null when the caller has it.</summary>
    private static TypedError? GuardedRefusal(Caller caller) =>
        caller.Scopes.Contains(NewDayScopes.IdentityAdmin)
            ? null
            : new TypedError(AccessErrorCodes.MissingScope, "Records about access and personal data need the scope 'identity.admin'.", rule: NewDayScopes.IdentityAdmin);
}

/// <summary>
/// Which commands a REST or MCP caller may use (and so which MCP tools it sees): the same decision as
/// <see cref="ICommandAccess"/> — scope in the token, membership, and a role in the company.
/// </summary>
/// <param name="callers">The caller context that resolved the request.</param>
/// <param name="http">The current request.</param>
/// <param name="scopes">Says which commands are guarded.</param>
internal sealed class IdentityCommandAccessPolicy(IdentityCallerContext callers, IHttpContextAccessor http, ScopeCatalog scopes) : ICommandAccessPolicy
{
    public TypedError? Check(Caller caller, CommandContract command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Internal)
        {
            // Issued only by the platform itself (e.g. the token service's acceptance at sign-in), whatever the caller holds.
            return new TypedError(
                AccessErrorCodes.InternalCommand,
                $"The command '{command.Name}' is issued only by the platform itself, never over REST or MCP.",
                rule: "internal-command");
        }

        return callers.Decide(http.HttpContext, command.Name).Error;
    }

    /// <inheritdoc />
    public bool RunsWithoutCompany(string command) => callers.RunsWithoutCompany(command);

    /// <summary>A command about who may do what or about a person's data, as the scope catalogue says (spec identity I61).</summary>
    public bool IsGuarded(string command) => scopes.IsGuarded(command);

    /// <summary>The same decision as <see cref="Check"/>, without logging a refusal: listing attempts nothing (spec ui-permissions U82).</summary>
    public bool Permits(Caller caller, CommandContract command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return !command.Internal && callers.Decide(http.HttpContext, command.Name, logRefusal: false).Error is null;
    }

    /// <summary>
    /// The route operation's decision: scope, membership and a role in the company, as for a command. A member operation
    /// (<see cref="MemberOperations"/>) needs only what any read of the company needs: a membership with a role there.
    /// </summary>
    public TypedError? CheckOperation(Caller caller, string operation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        return MemberOperations.All.Contains(operation)
            ? callers.DecideOperationRead(http.HttpContext, operation)
            : callers.Decide(http.HttpContext, operation).Error;
    }

    /// <summary>The same decision as <see cref="CheckOperation"/>, without logging a refusal (listing attempts nothing).</summary>
    public bool PermitsOperation(Caller caller, string operation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        return MemberOperations.All.Contains(operation)
            ? IdentityCallerContext.DecideRead(http.HttpContext) is null
            : callers.Decide(http.HttpContext, operation, logRefusal: false).Error is null;
    }
}
