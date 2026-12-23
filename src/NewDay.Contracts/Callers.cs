using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>Which surface a call came through.</summary>
public enum ApiSurface
{
    /// <summary>Not stamped: a caller built outside the two surfaces' resolution reads as a redacted reader (fail closed).</summary>
    Unknown = -1,

    /// <summary>The REST API (the web app, integrations).</summary>
    Rest,

    /// <summary>The MCP server (external agents such as Claude).</summary>
    Mcp,
}

/// <summary>
/// Who is calling: the kernel context the caller's commands run in (tenant, company, actor), the scopes
/// the caller was granted, and, for an agent, the person it acts for.
/// </summary>
/// <param name="Context">Tenant, company and actor; the actor is recorded with every committed command.</param>
/// <param name="Scopes">The scopes granted to the caller.</param>
/// <param name="OnBehalfOf">The person an agent acts for, or null.</param>
public sealed record Caller(CommandContext Context, IReadOnlySet<string> Scopes, string? OnBehalfOf = null)
{
    /// <summary>The surface the call came through, stamped by NewDay.Contracts after resolving the caller (spec agent-redaction decision 1).</summary>
    public ApiSurface Surface { get; init; } = ApiSurface.Unknown;

    /// <summary>True when the caller sees untrusted text: a person on REST (spec agent-redaction decision 1); an unstamped caller does not.</summary>
    public bool SeesUntrustedText => Context.Actor.Kind == ActorKind.Person && Surface == ApiSurface.Rest;
}

/// <summary>
/// Resolves the caller of a request from its authenticated session. The identity module (#46, #47)
/// implements it from the token; until then <see cref="DevelopmentCallerContext"/> serves local runs.
/// </summary>
public interface ICallerContext
{
    /// <summary>Resolves the caller, or returns null when the request is not authenticated.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="surface">The surface the request came through.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    ValueTask<Caller?> ResolveAsync(HttpContext http, ApiSurface surface, CancellationToken cancellationToken);
}

/// <summary>
/// Decides whether a caller may use a command (simulate or execute it, and see its MCP tool). The
/// identity module implements it from the caller's scopes; <see cref="AllowAllCommandAccess"/> serves
/// local runs.
/// </summary>
public interface ICommandAccessPolicy
{
    /// <summary>Returns null when the caller may use the command, otherwise the refusal (e.g. <c>auth.missing-scope</c> naming the scope).</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="command">The command.</param>
    TypedError? Check(Caller caller, CommandContract command);

    /// <summary>
    /// Whether the caller may use the command, for listing what it may run (<c>GET /me/commands</c>): the same decision
    /// as <see cref="Check"/>, but nothing was attempted, so an implementation that records refusals need not record
    /// these. The default asks <see cref="Check"/>.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="command">The command.</param>
    bool Permits(Caller caller, CommandContract command) => Check(caller, command) is null;

    /// <summary>
    /// True when the command acts on the tenant, not on one company, and so runs with no company in its context whatever
    /// company the caller names (spec company-archive decision 5, CA22): the same context the access check gives it on a
    /// command route. The default is false: the command keeps the caller's company.
    /// </summary>
    /// <param name="command">The command's contract name.</param>
    bool RunsWithoutCompany(string command) => false;

    /// <summary>
    /// True for a command that whoever approves a plan must be allowed to run wherever the plan carries it, not only as one of
    /// its steps: also as a follow-up, or in a schedule the plan saves (spec identity I61). The default is false: the steps
    /// alone count.
    /// </summary>
    /// <param name="command">The command's contract name.</param>
    bool IsGuarded(string command) => false;

    /// <summary>
    /// Returns null when the caller may use a route operation that is authorized like a command but is not one (a
    /// <see cref="RouteOperation"/>, e.g. <c>attachment.upload</c>), otherwise the refusal. The route and
    /// <c>GET /me/commands</c> both decide through it. The default refuses (<see cref="ContractErrorCodes.NoAccessPolicy"/>),
    /// so a policy that does not know operations fails closed.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="operation">The operation's name.</param>
    TypedError? CheckOperation(Caller caller, string operation) =>
        new(ContractErrorCodes.NoAccessPolicy, $"The access policy of this server does not decide route operations, so {operation} is refused.", rule: "access-policy-installed");

    /// <summary>
    /// Whether the caller may use the route operation, for listing it in <c>GET /me/commands</c>: the same decision as
    /// <see cref="CheckOperation"/>, without recording a refusal. The default asks <see cref="CheckOperation"/>.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="operation">The operation's name.</param>
    bool PermitsOperation(Caller caller, string operation) => CheckOperation(caller, operation) is null;
}

/// <summary>
/// A route of a hosted module that is authorized like a command without being one (e.g. <c>attachment.upload</c>,
/// <c>POST /attachments/content</c>; <c>files.upload</c>, <c>POST /files</c>). Registered as a service by the module, so
/// <c>GET /me/commands</c> lists it when the caller may use it and the web offers its controls only then.
/// </summary>
/// <param name="Name">The operation's name, as the scope catalog and the roles know it.</param>
public sealed record RouteOperation(string Name);

/// <summary>
/// Decides whether a caller may read the books and record histories of its company through
/// <c>POST /explain</c> and <c>GET /history/…</c>. Commands are authorized per command by
/// <see cref="ICommandAccessPolicy"/>; reads have no command, so this seam says whether the caller
/// belongs to the company it names, and which records only some of its members may read. Identity
/// implements it; <see cref="AllowAllReadAccess"/> serves local runs.
/// </summary>
public interface IReadAccessPolicy
{
    /// <summary>Returns null when the caller may read in its context's company, otherwise the refusal (HTTP 403, or 400 for a missing company).</summary>
    /// <param name="caller">The caller.</param>
    TypedError? CheckRead(Caller caller);

    /// <summary>
    /// Returns null when the caller may read the history of <paramref name="record"/>, otherwise the refusal (answered as
    /// not found, so whether the record exists is not given away). Called after <see cref="CheckRead"/>.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="record">The record whose history is asked for.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    ValueTask<TypedError?> CheckHistoryAsync(Caller caller, StreamId record, CancellationToken cancellationToken) => ValueTask.FromResult<TypedError?>(null);

    /// <summary>
    /// Returns null when the caller may see what is about to be shown of <paramref name="record"/>, otherwise the refusal. A
    /// route that answers with the record says then that there is none, so whether it exists is not given away; an answer
    /// that is about more than it names it without its contents. For records whose contents decide who may read them: it is
    /// asked with what would be shown, so it needs no read of its own.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="record">
    /// The record the contents are of. The commands of a plan are those of the approval the plan has, or would have if it
    /// had to wait (<see cref="Approvals.Id"/>).
    /// </param>
    /// <param name="states">
    /// What would be shown: every state of the record's history, its state or view now, an event, or a part of it: one step
    /// or follow-up of an approval (a <see cref="ProposedStep"/> or the <see cref="Command"/>). Empty when there is no such
    /// record.
    /// </param>
    TypedError? CheckContents(Caller caller, StreamId record, IReadOnlyCollection<object> states) => null;

    /// <summary>
    /// Whether the caller may read the stored text of an error with this code: its message and why a next step was suggested. A
    /// schedule run stored before #741 holds such texts (spec currencies §8, erratum #958). To anyone else the error is shown by
    /// its codes. The default is true.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="code">The error's code.</param>
    bool MayReadErrorText(Caller caller, string code) => true;
}

/// <summary>
/// Lets every caller read in the Development and Testing environments, until identity replaces it.
/// Anywhere else it refuses every read (<see cref="ContractErrorCodes.NoAccessPolicy"/>), so a server
/// that installed a real caller but no read policy fails closed.
/// </summary>
public sealed class AllowAllReadAccess : IReadAccessPolicy
{
    private readonly bool _enabled;

    /// <summary>Creates the policy.</summary>
    /// <param name="environment">The host environment.</param>
    public AllowAllReadAccess(IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        _enabled = DevelopmentCallerContext.IsDevelopment(environment);
    }

    /// <inheritdoc />
    public TypedError? CheckRead(Caller caller) =>
        _enabled
            ? null
            : new TypedError(ContractErrorCodes.NoAccessPolicy, "No read access policy is installed on this server, so reading is refused.", rule: "access-policy-installed");
}

/// <summary>
/// Which companies a caller may read (and so which <c>GET /companies</c> lists): identity implements it
/// from the principal's roles; <see cref="AllCompaniesInDevelopment"/> serves local runs.
/// </summary>
public interface ICompanyAccess
{
    /// <summary>The companies the caller may work in.</summary>
    /// <param name="caller">The caller.</param>
    CompanyScope Readable(Caller caller);
}

/// <summary>A set of companies: every company of the tenant, or the listed ones.</summary>
/// <param name="All">True for every company of the tenant.</param>
/// <param name="Companies">The companies when <paramref name="All"/> is false.</param>
public sealed record CompanyScope(bool All, IReadOnlySet<Guid> Companies)
{
    /// <summary>No company.</summary>
    public static CompanyScope None { get; } = new(false, new HashSet<Guid>());

    /// <summary>Every company.</summary>
    public static CompanyScope Every { get; } = new(true, new HashSet<Guid>());

    /// <summary>True when the scope contains the company.</summary>
    /// <param name="company">The company id.</param>
    public bool Contains(Guid company) => All || Companies.Contains(company);
}

/// <summary>
/// Every company in the Development and Testing environments, until identity replaces it; no company
/// anywhere else (fail closed).
/// </summary>
public sealed class AllCompaniesInDevelopment : ICompanyAccess
{
    private readonly bool _enabled;

    /// <summary>Creates the stand-in.</summary>
    /// <param name="environment">The host environment.</param>
    public AllCompaniesInDevelopment(IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        _enabled = DevelopmentCallerContext.IsDevelopment(environment);
    }

    /// <inheritdoc />
    public CompanyScope Readable(Caller caller) => _enabled ? CompanyScope.Every : CompanyScope.None;
}

/// <summary>
/// Turns the static contracts into a tenant's contracts: the hook for tenant custom fields (#36),
/// which add members to the static schemas. Used by <c>GET /contracts</c> and MCP <c>tools/list</c>.
/// </summary>
public interface ITenantContractOverlay
{
    /// <summary>Returns the caller's tenant's contracts.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="contracts">The static contracts generated from the records.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    ValueTask<ContractSet> ApplyAsync(Caller caller, ContractSet contracts, CancellationToken cancellationToken);
}

/// <summary>
/// The caller of local development and tests, until identity (#46, #47) replaces it: a fixed tenant and
/// company; a person on REST and an agent acting for that person on MCP. It answers only in the
/// Development and Testing environments; anywhere else every request is unauthenticated, so a server
/// that forgot to install identity refuses every call instead of letting everyone in. The person on REST counts as
/// signed in at the time of the request (<see cref="CommandContext.SignedInAt"/>, #813), as a person with a fresh token
/// would, so a local run without identity can still run the commands only a person signed in may run (a VAT filing);
/// the agent on MCP has no sign-in time.
/// </summary>
public sealed class DevelopmentCallerContext : ICallerContext
{
    /// <summary>The person's id.</summary>
    public const string PersonId = "dev-user";

    /// <summary>The agent's id.</summary>
    public const string AgentId = "dev-agent";

    private static readonly IReadOnlySet<string> NoScopes = new HashSet<string>(StringComparer.Ordinal);

    private readonly bool _enabled;
    private readonly TimeProvider _time;

    /// <summary>Creates the caller context.</summary>
    /// <param name="environment">The host environment.</param>
    /// <param name="time">The clock the person's sign-in time is read from (the request's time); the system clock when null.</param>
    public DevelopmentCallerContext(IHostEnvironment environment, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(environment);
        _enabled = IsDevelopment(environment);
        _time = time ?? TimeProvider.System;
    }

    /// <summary>True in the environments the development stand-ins answer in: Development and Testing.</summary>
    /// <param name="environment">The host environment.</param>
    public static bool IsDevelopment(IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return environment.IsDevelopment() || environment.IsEnvironment("Testing");
    }

    /// <summary>The development tenant.</summary>
    public static TenantId Tenant { get; } = new(new Guid("00000000-0000-0000-0000-00000000d0a1"));

    /// <summary>The development company.</summary>
    public static CompanyId Company { get; } = new(new Guid("00000000-0000-0000-0000-00000000d0c1"));

    /// <inheritdoc />
    public ValueTask<Caller?> ResolveAsync(HttpContext http, ApiSurface surface, CancellationToken cancellationToken)
    {
        if (!_enabled)
        {
            return ValueTask.FromResult<Caller?>(null);
        }

        var caller = surface == ApiSurface.Mcp
            ? new Caller(new CommandContext(Tenant, Company, new Actor(AgentId, ActorKind.Agent)), NoScopes, PersonId)
            : new Caller(new CommandContext(Tenant, Company, new Actor(PersonId, ActorKind.Person), SignedInAt: _time.GetUtcNow()), NoScopes);
        return ValueTask.FromResult<Caller?>(caller);
    }
}

/// <summary>
/// Lets every caller use every command in the Development and Testing environments, until identity
/// replaces it. Anywhere else it refuses every command (<see cref="ContractErrorCodes.NoAccessPolicy"/>),
/// so a server that installed a real caller but forgot the policy fails closed.
/// </summary>
public sealed class AllowAllCommandAccess : ICommandAccessPolicy
{
    private readonly bool _enabled;

    /// <summary>Creates the policy.</summary>
    /// <param name="environment">The host environment.</param>
    public AllowAllCommandAccess(IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        _enabled = DevelopmentCallerContext.IsDevelopment(environment);
    }

    /// <inheritdoc />
    public TypedError? Check(Caller caller, CommandContract command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return _enabled
            ? null
            : new TypedError(ContractErrorCodes.NoAccessPolicy, $"No access policy is installed on this server, so {command.Name} is refused.", rule: "access-policy-installed");
    }

    /// <inheritdoc />
    public TypedError? CheckOperation(Caller caller, string operation) =>
        _enabled
            ? null
            : new TypedError(ContractErrorCodes.NoAccessPolicy, $"No access policy is installed on this server, so {operation} is refused.", rule: "access-policy-installed");
}

/// <summary>Serves the static contracts unchanged, for a host that shows no company its custom fields (the default is <see cref="CustomFieldContractOverlay"/>).</summary>
public sealed class StaticContractOverlay : ITenantContractOverlay
{
    /// <inheritdoc />
    public ValueTask<ContractSet> ApplyAsync(Caller caller, ContractSet contracts, CancellationToken cancellationToken) =>
        ValueTask.FromResult(contracts);
}
