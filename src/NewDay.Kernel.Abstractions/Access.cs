using System.Security.Claims;

namespace NewDay.Kernel;

/// <summary>
/// Who may run which command: the one answer REST endpoints, MCP tools and the UI use. Every command
/// needs exactly one OAuth scope (derived from its contract name), and the caller's roles in the target
/// company must allow it. Implemented by the host's token service; surfaces only call it.
/// </summary>
public interface ICommandAccess
{
    /// <summary>The scope a command needs, e.g. <c>setup.admin</c> for <c>company.create</c>; null when no scope covers it (such a command is always refused).</summary>
    /// <param name="contractName">The command's contract name.</param>
    string? RequiredScope(string contractName);

    /// <summary>
    /// What each scope allows, in words a person understands, by scope and language (e.g. <c>setup.admin</c> →
    /// <c>{ en: Company setup, et: Ettevõtte seadistus }</c>), for the UI metadata, so a refusal names a missing
    /// permission in plain words (spec <c>docs/specs/explain-palette-et.md</c> decision 11). Empty by default (one
    /// shared empty dictionary, not one per call).
    /// </summary>
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> ScopeLabels => System.Collections.Frozen.FrozenDictionary<string, IReadOnlyDictionary<string, string>>.Empty;

    /// <summary>
    /// True when the caller's token carries the scope the command needs: use it to filter the MCP tool
    /// list and the UI command palette. The meta tools <see cref="MetaTools.Simulate"/> and
    /// <see cref="MetaTools.Explain"/> are visible to every authenticated caller; they check the inner
    /// command per call. Says nothing about a company: <see cref="AuthorizeAsync"/> decides that per call.
    /// </summary>
    /// <param name="caller">The authenticated caller.</param>
    /// <param name="contractName">A command contract name or a meta tool name.</param>
    bool IsVisible(ClaimsPrincipal caller, string contractName);

    /// <summary>
    /// Decides whether the caller may run the command in the company and, if so, builds the
    /// <see cref="CommandContext"/> from the token (tenant, actor, on-behalf-of), never from the payload.
    /// </summary>
    /// <param name="caller">The caller as authenticated from its access token.</param>
    /// <param name="contractName">The command's contract name.</param>
    /// <param name="company">The target company; null for tenant-level commands such as <c>company.create</c>.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<AccessDecision> AuthorizeAsync(ClaimsPrincipal caller, string contractName, CompanyId? company, CancellationToken cancellationToken = default);
}

/// <summary>Names of MCP tools that are not commands.</summary>
public static class MetaTools
{
    /// <summary>Runs any command as a dry run.</summary>
    public const string Simulate = "simulate";

    /// <summary>Explains a number: the entries, commands and actors behind it.</summary>
    public const string Explain = "explain";

    /// <summary>Executes a plan of commands atomically, every step or none (spec mcp-parity decision 7).</summary>
    public const string ExecutePlan = "execute_plan";
}

/// <summary>Why access was refused, so a surface can map it to its own status (HTTP 401, 403, 400).</summary>
public enum AccessDenial
{
    /// <summary>Access was granted.</summary>
    None,

    /// <summary>No valid token (HTTP 401).</summary>
    Unauthenticated,

    /// <summary>Authenticated but not allowed (HTTP 403).</summary>
    Forbidden,

    /// <summary>The request is malformed, e.g. a company-level command without a company (HTTP 400).</summary>
    Invalid,
}

/// <summary>The outcome of <see cref="ICommandAccess.AuthorizeAsync"/>: a context to run the command in, or a typed refusal.</summary>
/// <param name="Context">The command context when allowed; null when refused.</param>
/// <param name="Error">The refusal (codes in <see cref="AccessErrorCodes"/>); null when allowed.</param>
/// <param name="Denial">The kind of refusal.</param>
public sealed record AccessDecision(CommandContext? Context, TypedError? Error, AccessDenial Denial)
{
    /// <summary>True when the command may run.</summary>
    public bool Allowed => Denial == AccessDenial.None && Context is not null;

    /// <summary>An allowed decision.</summary>
    /// <param name="context">The context to run the command in.</param>
    public static AccessDecision Allow(CommandContext context) => new(context ?? throw new ArgumentNullException(nameof(context)), null, AccessDenial.None);

    /// <summary>A refused decision.</summary>
    /// <param name="denial">The kind of refusal; not <see cref="AccessDenial.None"/>.</param>
    /// <param name="error">The typed error.</param>
    public static AccessDecision Deny(AccessDenial denial, TypedError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (denial == AccessDenial.None)
        {
            throw new ArgumentException("A refusal needs a denial kind.", nameof(denial));
        }

        return new(null, error, denial);
    }
}

/// <summary>Error codes of authorization refusals. Stable: never rename a shipped code.</summary>
public static class AccessErrorCodes
{
    /// <summary>No valid access token. HTTP 401.</summary>
    [Text("en", "Sign in to continue.")]
    [Text("et", "Jätkamiseks logi sisse.")]
    public const string Unauthenticated = "auth.unauthenticated";

    /// <summary>The token lacks the scope the command needs; <see cref="TypedError.Rule"/> names the scope. HTTP 403.</summary>
    [Text("en", "You do not have permission to {command:command} ({scope:scope}). Ask an administrator of this company to give it to you.")]
    [Text("et", "Sul pole õigust toimingule {command:command} ({scope:scope}). Palu seda selle ettevõtte administraatorilt.")]
    public const string MissingScope = "auth.missing-scope";

    /// <summary>
    /// No role of the caller in the target company allows the command; or, with the argument <c>askerCommand</c>, someone
    /// who asked for a plan that approves another approval may not run that command now (spec policy-engine decision 16).
    /// HTTP 403.
    /// </summary>
    [Text("en", "[Someone who asked for a plan in this approval may not run {askerCommand:command} now. ]This action needs a role in this company that allows it. Ask an administrator of this company.")]
    [Text("et", "[Keegi, kes palus selles kinnituses olevat plaani, ei tohi praegu käivitada käsku {askerCommand:command}. ]Selleks toiminguks on vaja selles ettevõttes rolli, mis seda lubab. Pöördu selle ettevõtte administraatori poole.")]
    public const string NotPermitted = "auth.not-permitted";

    /// <summary>The caller has no active membership in the token's tenant, or its agent principal is paused. HTTP 403.</summary>
    [Text("en", "You no longer have access to this organisation.")]
    [Text("et", "Sul pole enam juurdepääsu sellele organisatsioonile.")]
    public const string NoMembership = "auth.no-membership";

    /// <summary>No scope covers the command, so nobody may run it. HTTP 403.</summary>
    [Text("en", "Nobody can be allowed to run this action.")]
    [Text("et", "Seda toimingut ei saa kellelegi lubada.")]
    public const string UnknownCommand = "auth.unknown-command";

    /// <summary>A company-level command was sent without a company, or the company id is malformed. HTTP 400.</summary>
    [Text("en", "Choose a company first.")]
    [Text("et", "Vali kõigepealt ettevõte.")]
    public const string CompanyRequired = "auth.company-required";

    /// <summary>
    /// The command is issued only by the platform itself (e.g. the token service accepting an invitation
    /// at sign-in), never by a REST or MCP caller, whatever its scopes and roles. HTTP 403.
    /// </summary>
    [Text("en", "Only the system itself runs this action.")]
    [Text("et", "Seda toimingut käivitab ainult süsteem ise.")]
    public const string InternalCommand = "auth.internal-command";

    /// <summary>
    /// The plan approves an approval that approves another one, and this installation has no service that says what the
    /// people who asked for those plans may do now, so nothing is approved (spec policy-engine decision 16). HTTP 403.
    /// </summary>
    [Text("en", "This installation cannot check what the people who asked for the plans in this approval may do, so it cannot be approved. Approve the inner approval on its own.")]
    [Text("et", "See paigaldus ei saa kontrollida, mida selles kinnituses olevaid plaane palunud inimesed teha tohivad, seega ei saa seda kinnitada. Kinnita sisemine kinnitus eraldi.")]
    public const string AskersNotCheckable = "auth.askers-not-checkable";
}
