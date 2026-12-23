using NewDay.Kernel;

namespace NewDay.Host.Identity;

/// <summary>A role given to a member: the role's name and the companies it applies to.</summary>
/// <param name="Role">The role's name, e.g. <c>Accountant</c>; must be defined (<see cref="DefineRole"/>).</param>
/// <param name="Companies">The companies; null for every company of the tenant (needed for tenant-level commands). Never an empty list.</param>
public sealed record RoleGrant(
    [Label("en", "Role"), Label("et", "Roll")] string Role,
    [Label("en", "Companies"), Label("et", "Ettevõtted"), Hint("en", "Left empty, the role applies to every company."), Hint("et", "Tühjaks jättes kehtib roll kõigis ettevõtetes.")] IReadOnlyList<Guid>? Companies = null);

/// <summary>
/// Defines a permission set, or saves a new version of it: the commands it allows, as command patterns
/// (<see cref="CommandPattern"/>). A definition equal to the current one saves nothing.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Name">Unique name in the tenant; not empty, at most 100 characters, no <c>/</c>.</param>
/// <param name="Commands">Command patterns: <c>*</c>, a module wildcard such as <c>sales.*</c>, or a contract name.</param>
[ContractName("identity.define-permission-set")]
[Label("en", "Define permission set")]
[Label("et", "Määra õiguste komplekt")]
public sealed record DefinePermissionSet(
    Guid CommandId,
    [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "Commands"), Label("et", "Käsud")] IReadOnlyList<string> Commands) : Command(CommandId);

/// <summary>Defines a role, or saves a new version of it: a named bundle of existing permission sets. A definition equal to the current one saves nothing.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Name">Unique name in the tenant; not empty, at most 100 characters, no <c>/</c>.</param>
/// <param name="PermissionSets">Names of defined permission sets.</param>
[ContractName("identity.define-role")]
[Label("en", "Define role")]
[Label("et", "Määra roll")]
public sealed record DefineRole(
    Guid CommandId,
    [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "Permission sets"), Label("et", "Õiguste komplektid")] IReadOnlyList<string> PermissionSets) : Command(CommandId);

/// <summary>
/// Invites a person into the tenant: a pending invitation with the roles they get once they accept it by
/// signing in (with the same verified email, or through the invite link). Inviting an email that has a
/// pending invitation cancels the older one.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="InvitationId">The new invitation's id, chosen by the caller; not empty, unused.</param>
/// <param name="Email">The person's email; stored trimmed and lower-cased. Not already an active member's.</param>
/// <param name="ExpiresOn">The last day the invitation can be accepted (the design's default is 7 days ahead).</param>
/// <param name="Roles">The roles the person gets; each defined, each once. May be empty (sign in, do nothing).</param>
/// <param name="DisplayName">The person's name as the tenant knows them; optional (the provider's name is used otherwise).</param>
/// <param name="LinkKeyHash">
/// For an invite link: base64url (no padding) of SHA-256 over the UTF-8 bytes of a key the server made
/// (<see cref="InviteLinkKeys"/>); null for an invitation accepted by verified email only. Server-filled: not in the
/// generated contracts, refused when a client sends it (#264); the link endpoint issues
/// <see cref="IssueInvitationLink"/> instead.
/// </param>
[ContractName("identity.invite-person")]
[Label("en", "Invite person")]
[Label("et", "Kutsu inimene")]
public sealed record InvitePerson(
    Guid CommandId,
    [Label("en", "Invitation"), Label("et", "Kutse"), NewId] Guid InvitationId,
    [Label("en", "Email"), Label("et", "E-post")] string Email,
    [Label("en", "Expires on"), Label("et", "Aegub")] DateOnly ExpiresOn,
    [Label("en", "Roles"), Label("et", "Rollid")] IReadOnlyList<RoleGrant> Roles,
    [Label("en", "Name"), Label("et", "Nimi")] string? DisplayName = null,
    [ServerFilled, Label("en", "Invite link key hash"), Label("et", "Kutselingi võtme räsi")] string? LinkKeyHash = null) : Command(CommandId);

/// <summary>Cancels a pending invitation (the compensating command of <see cref="InvitePerson"/>).</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="InvitationId">The invitation; must be pending.</param>
[ContractName("identity.cancel-invitation")]
[Label("en", "Cancel invitation")]
[Label("et", "Tühista kutse")]
public sealed record CancelInvitation(
    Guid CommandId,
    [Label("en", "Invitation"), Label("et", "Kutse")] Guid InvitationId) : Command(CommandId);

/// <summary>
/// Accepts an invitation for a person who just signed in: links their identity (issuer and immutable
/// subject) to the person and makes them an active member with the invitation's roles. Issued only by the
/// token service at sign-in; REST and MCP refuse it (<see cref="AccessErrorCodes.InternalCommand"/>).
/// Accepted when the invitation is pending, <paramref name="AcceptedOn"/> is not after its expiry, and either
/// <paramref name="EmailVerified"/> is true and <paramref name="Email"/> equals the invitation's email
/// (normalized), or <paramref name="LinkKey"/> hashes to its link key hash.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="InvitationId">The invitation.</param>
/// <param name="PersonId">The person: the existing person with this identity, or a new id from the token service.</param>
/// <param name="Issuer">The identity provider's issuer, e.g. the Entra token's <c>iss</c> (it contains the Entra tenant id).</param>
/// <param name="Subject">The provider's immutable subject, e.g. Entra's <c>oid</c>. Never an email.</param>
/// <param name="Email">The email the provider reported.</param>
/// <param name="EmailVerified">Whether the provider vouches for <paramref name="Email"/>.</param>
/// <param name="AcceptedOn">Today (UTC), from the token service's clock.</param>
/// <param name="DisplayName">The name the provider reported; used when the invitation has none.</param>
/// <param name="LinkKey">The key from the invite link, when the person came through it; otherwise null.</param>
[ContractName("identity.accept-invitation")]
[InternalCommand]
[Label("en", "Accept invitation")]
[Label("et", "Võta kutse vastu")]
public sealed record AcceptInvitation(
    Guid CommandId,
    [Label("en", "Invitation"), Label("et", "Kutse")] Guid InvitationId,
    [Label("en", "Person"), Label("et", "Isik")] Guid PersonId,
    [Label("en", "Issuer"), Label("et", "Väljastaja")] string Issuer,
    [Label("en", "Subject"), Label("et", "Subjekt")] string Subject,
    [Label("en", "Email"), Label("et", "E-post")] string Email,
    [Label("en", "Email verified"), Label("et", "E-post kinnitatud")] bool EmailVerified,
    [Label("en", "Accepted on"), Label("et", "Vastu võetud")] DateOnly AcceptedOn,
    [Label("en", "Name"), Label("et", "Nimi")] string? DisplayName = null,
    [Label("en", "Invite link key"), Label("et", "Kutselingi võti")] string? LinkKey = null) : Command(CommandId);

/// <summary>
/// Gives an active member a role for some or all companies. A member holds each role once: assigning a
/// role they hold replaces its companies; assigning it with the same companies saves nothing.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="PersonId">The member.</param>
/// <param name="Role">The role's name; must be defined.</param>
/// <param name="Companies">The companies; null for every company. Never an empty list.</param>
[ContractName("identity.assign-role")]
[Label("en", "Assign role")]
[Label("et", "Määra roll isikule")]
public sealed record AssignRole(
    Guid CommandId,
    [Label("en", "Person"), Label("et", "Isik")] Guid PersonId,
    [Label("en", "Role"), Label("et", "Roll")] string Role,
    [Label("en", "Companies"), Label("et", "Ettevõtted"), Hint("en", "Left empty, the role applies to every company."), Hint("et", "Tühjaks jättes kehtib roll kõigis ettevõtetes.")] IReadOnlyList<Guid>? Companies = null) : Command(CommandId);

/// <summary>Takes a role away from an active member (the compensating command of <see cref="AssignRole"/>).</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="PersonId">The member.</param>
/// <param name="Role">The role's name; the member must hold it.</param>
[ContractName("identity.remove-role")]
[Label("en", "Remove role")]
[Label("et", "Eemalda roll")]
public sealed record RemoveRole(
    Guid CommandId,
    [Label("en", "Person"), Label("et", "Isik")] Guid PersonId,
    [Label("en", "Role"), Label("et", "Roll")] string Role) : Command(CommandId);

/// <summary>
/// Ends a person's membership of the tenant: from the next call on, their tokens, refreshes and agents get
/// nothing here. The roles stay on the record for history. A new invitation brings the person back.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="PersonId">The member; must be active.</param>
[ContractName("identity.revoke-membership")]
[Label("en", "Revoke membership")]
[Label("et", "Lõpeta liikmesus")]
public sealed record RevokeMembership(
    Guid CommandId,
    [Label("en", "Person"), Label("et", "Isik")] Guid PersonId) : Command(CommandId);

/// <summary>A permission set as stored: <c>identity.permission-set/{name}</c>.</summary>
/// <param name="Name">The name.</param>
/// <param name="Commands">The command patterns, as given.</param>
[Label("en", "Permission set"), Label("et", "Õiguste komplekt")]
public sealed record PermissionSetState(string Name, IReadOnlyList<string> Commands);

/// <summary>A role as stored: <c>identity.role/{name}</c>.</summary>
/// <param name="Name">The name.</param>
/// <param name="PermissionSets">The permission sets, as given.</param>
[Label("en", "Role"), Label("et", "Roll")]
public sealed record RoleState(string Name, IReadOnlyList<string> PermissionSets);

/// <summary>Where an invitation stands.</summary>
public enum InvitationStatus
{
    /// <summary>Waiting for the person to sign in.</summary>
    Pending,

    /// <summary>Accepted; bound to the first identity that accepted it.</summary>
    Accepted,

    /// <summary>Cancelled, or superseded by a newer invitation for the same email.</summary>
    Cancelled,
}

/// <summary>Where a membership stands.</summary>
public enum MemberStatus
{
    /// <summary>The person may work in the tenant (as far as their roles allow).</summary>
    Active,

    /// <summary>Ended; grants nothing.</summary>
    Revoked,
}

/// <summary>A person's identity at their provider: the issuer and the provider's immutable subject.</summary>
/// <param name="Issuer">The issuer, e.g. <c>https://login.microsoftonline.com/{tid}/v2.0</c>, or <see cref="DevTenant.DevIssuer"/>.</param>
/// <param name="Subject">The subject, e.g. Entra's <c>oid</c>, or a dev user's sign-in name.</param>
public sealed record LinkedIdentity(string Issuer, string Subject);

/// <summary>An invitation as stored: <c>identity.invitation/{invitationId}</c>.</summary>
/// <param name="InvitationId">The id.</param>
/// <param name="Email">The invited email, normalized (trimmed, lower-case).</param>
/// <param name="DisplayName">The name given at invite, or null.</param>
/// <param name="ExpiresOn">The last day it can be accepted.</param>
/// <param name="Roles">The roles it gives, as invited.</param>
/// <param name="Status">Where it stands.</param>
/// <param name="LinkKeyHash">The invite link's key hash, or null.</param>
/// <param name="PersonId">Once accepted: the person it was bound to.</param>
/// <param name="Identity">Once accepted: the identity that accepted it (the admin sees which one).</param>
/// <param name="AcceptedOn">Once accepted: the day.</param>
[Label("en", "Invitation"), Label("et", "Kutse")]
public sealed record InvitationState(
    Guid InvitationId,
    string Email,
    string? DisplayName,
    DateOnly ExpiresOn,
    IReadOnlyList<RoleGrant> Roles,
    InvitationStatus Status,
    string? LinkKeyHash,
    Guid? PersonId = null,
    LinkedIdentity? Identity = null,
    DateOnly? AcceptedOn = null);

/// <summary>A person's membership of the tenant as stored: <c>identity.membership/{personId}</c>.</summary>
/// <param name="PersonId">The person.</param>
/// <param name="Email">The email of the invitation they accepted, normalized.</param>
/// <param name="DisplayName">The invitation's display name, else the provider's, else the email.</param>
/// <param name="Status">Active or revoked.</param>
/// <param name="Identity">The identity linked to the person.</param>
/// <param name="Roles">The roles, in the order they were given.</param>
/// <param name="InvitationId">The invitation that last made them a member.</param>
[Label("en", "Membership"), Label("et", "Liikmesus")]
public sealed record MembershipState(
    Guid PersonId,
    string Email,
    string DisplayName,
    MemberStatus Status,
    LinkedIdentity Identity,
    IReadOnlyList<RoleGrant> Roles,
    Guid InvitationId);

/// <summary>The identity module's record categories and ids.</summary>
public static class IdentityStreams
{
    /// <summary>Permission sets, keyed by name.</summary>
    public const string PermissionSetCategory = "identity.permission-set";

    /// <summary>Roles, keyed by name.</summary>
    public const string RoleCategory = "identity.role";

    /// <summary>Invitations, keyed by id.</summary>
    public const string InvitationCategory = "identity.invitation";

    /// <summary>Memberships, keyed by person id.</summary>
    public const string MembershipCategory = "identity.membership";

    /// <summary>The record of a permission set.</summary>
    /// <param name="name">A valid name (no <c>/</c>).</param>
    public static StreamId PermissionSet(string name) => StreamId.For(PermissionSetCategory, name);

    /// <summary>The record of a role.</summary>
    /// <param name="name">A valid name (no <c>/</c>).</param>
    public static StreamId Role(string name) => StreamId.For(RoleCategory, name);

    /// <summary>The record of an invitation.</summary>
    /// <param name="invitationId">The id.</param>
    public static StreamId Invitation(Guid invitationId) => StreamId.For(InvitationCategory, invitationId);

    /// <summary>The record of a person's membership.</summary>
    /// <param name="personId">The person.</param>
    public static StreamId Membership(Guid personId) => StreamId.For(MembershipCategory, personId);
}

/// <summary>Error codes of the identity module and the token service's sign-in. Stable: never rename a shipped code.</summary>
public static class IdentityErrors
{
    /// <summary>A permission set or role name is empty, blank, longer than 100 characters or contains <c>/</c>. Field <c>name</c>.</summary>
    [Text("en", "The name is empty, longer than 100 characters or contains '/'.")]
    [Text("et", "Nimi on tühi, pikem kui 100 märki või sisaldab märki '/'.")]
    public const string InvalidName = "identity.invalid-name";

    /// <summary>A permission set's command is not a valid command pattern. Field <c>commands[i]</c>.</summary>
    [Text("en", "A command pattern is not valid.")]
    [Text("et", "Käsumuster ei sobi.")]
    public const string InvalidCommandPattern = "identity.invalid-command-pattern";

    /// <summary>A role names a permission set that is not defined. Field <c>permissionSets[i]</c>.</summary>
    [Text("en", "The permission set is not defined.")]
    [Text("et", "Sellist õiguste komplekti pole.")]
    [NextStep("en", "Define the permission set first.")]
    [NextStep("et", "Loo kõigepealt õiguste komplekt.")]
    public const string UnknownPermissionSet = "identity.unknown-permission-set";

    /// <summary>The email is empty or not of the form local@domain without spaces or <c>/</c>. Field <c>email</c>.</summary>
    [Text("en", "The email address is not valid.")]
    [Text("et", "E-posti aadress ei sobi.")]
    public const string InvalidEmail = "identity.invalid-email";

    /// <summary>The invitation id is empty. Field <c>invitationId</c>.</summary>
    [Text("en", "The invitation needs an id.")]
    [Text("et", "Kutsel peab olema tunnus.")]
    public const string InvitationIdRequired = "identity.invitation-id-required";

    /// <summary>An invitation with this id exists. Field <c>invitationId</c>.</summary>
    [Text("en", "An invitation with this id already exists.")]
    [Text("et", "Selle tunnusega kutse on juba olemas.")]
    public const string InvitationExists = "identity.invitation-exists";

    /// <summary>A role is not defined. Field <c>roles[i].role</c> or <c>role</c>.</summary>
    [Text("en", "The role is not defined.")]
    [Text("et", "Sellist rolli pole.")]
    [NextStep("en", "Define the role first.")]
    [NextStep("et", "Loo kõigepealt roll.")]
    public const string UnknownRole = "identity.unknown-role";

    /// <summary>An invitation names a role twice. Field <c>roles[i].role</c>.</summary>
    [Text("en", "The invitation names a role twice.")]
    [Text("et", "Kutses on sama roll kaks korda.")]
    public const string DuplicateRole = "identity.duplicate-role";

    /// <summary>A company list is empty or holds an empty id (null means every company). Field <c>roles[i].companies</c> or <c>companies</c>.</summary>
    [Text("en", "The list of companies is empty or has an empty id.")]
    [Text("et", "Ettevõtete loend on tühi või sisaldab tühja tunnust.")]
    public const string InvalidCompanies = "identity.invalid-companies";

    /// <summary>The email (invite, field <c>email</c>) or the person (accept, field <c>personId</c>) is already an active member.</summary>
    [Text("en", "This person is already a member.")]
    [Text("et", "See inimene on juba liige.")]
    [NextStep("en", "Give the member the roles instead.")]
    [NextStep("et", "Anna liikmele hoopis need rollid.")]
    public const string AlreadyMember = "identity.already-member";

    /// <summary>No invitation has this id. Field <c>invitationId</c>.</summary>
    [Text("en", "There is no such invitation.")]
    [Text("et", "Sellist kutset pole.")]
    public const string InvitationNotFound = "identity.invitation-not-found";

    /// <summary>The invitation was accepted or cancelled already. Field <c>invitationId</c>.</summary>
    [Text("en", "The invitation was already accepted or cancelled.")]
    [Text("et", "Kutse on juba vastu võetud või tühistatud.")]
    [NextStep("en", "Send a new invitation.")]
    [NextStep("et", "Saada uus kutse.")]
    public const string InvitationNotPending = "identity.invitation-not-pending";

    /// <summary>The invitation expired before the day of acceptance. Field <c>acceptedOn</c>.</summary>
    [Text("en", "The invitation has expired.")]
    [Text("et", "Kutse on aegunud.")]
    [NextStep("en", "Send a new invitation.")]
    [NextStep("et", "Saada uus kutse.")]
    public const string InvitationExpired = "identity.invitation-expired";

    /// <summary>Neither a verified matching email nor a matching invite link key. Field <c>email</c>.</summary>
    [Text("en", "This sign-in does not match the invitation.")]
    [Text("et", "See sisselogimine ei vasta kutsele.")]
    public const string InvitationMismatch = "identity.invitation-mismatch";

    /// <summary>The identity is already linked to another person in the tenant. Field <c>subject</c>.</summary>
    [Text("en", "This sign-in is already linked to another person.")]
    [Text("et", "See sisselogimine on juba seotud teise inimesega.")]
    public const string IdentityLinked = "identity.identity-linked";

    /// <summary>The person id is empty. Field <c>personId</c>.</summary>
    [Text("en", "The person needs an id.")]
    [Text("et", "Inimesel peab olema tunnus.")]
    public const string PersonIdRequired = "identity.person-id-required";

    /// <summary>The issuer or subject is empty. Field <c>issuer</c> or <c>subject</c>.</summary>
    [Text("en", "The sign-in identity is missing.")]
    [Text("et", "Sisselogimise identiteet puudub.")]
    public const string IdentityRequired = "identity.identity-required";

    /// <summary>The person has no active membership. Field <c>personId</c>.</summary>
    [Text("en", "This person is not a member.")]
    [Text("et", "See inimene ei ole liige.")]
    [NextStep("en", "Invite the person first.")]
    [NextStep("et", "Kutsu inimene kõigepealt liikmeks.")]
    public const string NotAMember = "identity.not-a-member";

    /// <summary>The member does not hold the role. Field <c>role</c>.</summary>
    [Text("en", "The member does not have this role.")]
    [Text("et", "Liikmel pole seda rolli.")]
    public const string RoleNotAssigned = "identity.role-not-assigned";

    /// <summary>The role gives a permission the issuer's own roles do not (for those companies): no one grants more than they hold. Field <c>roles[i].role</c> or <c>role</c>.</summary>
    [Text("en", "You cannot give permissions that you do not have yourself.")]
    [Text("et", "Sa ei saa anda õigusi, mida sul endal pole.")]
    public const string GrantExceedsOwn = "identity.grant-exceeds-own";

    /// <summary>Another tenant's permission set or role has this name (one kernel database holds one tenant's identity records). Field <c>name</c>.</summary>
    [Text("en", "This name is already in use.")]
    [Text("et", "See nimi on juba kasutusel.")]
    public const string NameTaken = "identity.name-taken";

    /// <summary>An invite link key hash is not of the shape <see cref="InviteLinkKeys.Hash"/> makes (43 base64url characters). Field <c>linkKeyHash</c>.</summary>
    [Text("en", "The invite link key is not valid.")]
    [Text("et", "Kutse lingi võti ei sobi.")]
    public const string InvalidLinkKeyHash = "identity.invalid-link-key-hash";

    /// <summary>A retried link request: the link was made and shown once and cannot be shown again; ask again with a new command id. HTTP 409.</summary>
    [Text("en", "This invite link was already shown once and cannot be shown again.")]
    [Text("et", "Seda kutse linki on juba korra näidatud ja seda ei saa uuesti näidata.")]
    [NextStep("en", "Create a new invite link.")]
    [NextStep("et", "Loo uus kutse link.")]
    public const string LinkAlreadyIssued = "identity.link-already-issued";

    /// <summary>Only a signed-in person may create an invite link; an agent's token is refused. HTTP 403.</summary>
    [Text("en", "Only a person can create an invite link.")]
    [Text("et", "Kutse linki saab luua ainult inimene.")]
    public const string LinkNeedsPerson = "identity.link-needs-person";

    /// <summary>
    /// A person's token issued to a client other than the web app (<see cref="DevTenant.WebClientId"/>) may not fetch an
    /// invite link: a link is a bearer credential and only the first-party web app shows it (#284). HTTP 403, rule
    /// <c>link-needs-web-app</c>.
    /// </summary>
    [Text("en", "Invite links can only be created in the New Day web app.")]
    [Text("et", "Kutse linki saab luua ainult New Day veebirakenduses.")]
    [NextStep("en", "Open the New Day web app and create the invite link there.")]
    [NextStep("et", "Ava New Day veebirakendus ja loo kutse link seal.")]
    public const string LinkNeedsWebApp = "identity.link-needs-web-app";

    /// <summary>The kernel's generic <c>record.restore-version</c> may not set an identity record back. Field <c>record</c>.</summary>
    [Text("en", "Users and permissions cannot be set back to an earlier version.")]
    [Text("et", "Kasutajaid ja õigusi ei saa varasemale versioonile taastada.")]
    public const string RestoreNotAllowed = "identity.restore-not-allowed";

    /// <summary>Sign-in refused: the provider's user has no invitation (and is no member). Shown on the sign-in error page.</summary>
    [Text("en", "You have not been invited to this organisation.")]
    [Text("et", "Sind pole sellesse organisatsiooni kutsutud.")]
    public const string NotInvited = "identity.not-invited";

    /// <summary>Sign-in refused: the user's Entra directory is not in <c>Identity:Entra:AllowedTenants</c>.</summary>
    [Text("en", "Your organisation's directory may not sign in here.")]
    [Text("et", "Sinu organisatsiooni kataloogist ei saa siia sisse logida.")]
    public const string UnknownTenant = "identity.unknown-tenant";

    /// <summary>Sign-in refused by the upstream provider itself (e.g. a disabled account); nothing is created.</summary>
    [Text("en", "The sign-in service refused the sign-in.")]
    [Text("et", "Sisselogimise teenus keeldus sisselogimisest.")]
    public const string ProviderRefused = "identity.provider-refused";

    /// <summary>The upstream sign-in could not be verified (ID token, nonce, state or correlation); no detail is shown.</summary>
    [Text("en", "Sign-in failed. Try again.")]
    [Text("et", "Sisselogimine ebaõnnestus. Proovi uuesti.")]
    public const string SignInFailed = "identity.sign-in-failed";
}

/// <summary>Names of the identity module's reads and views.</summary>
public static class IdentityReadNames
{
    /// <summary>The people of the tenant: members and pending invitations (query and grid view).</summary>
    public const string People = "identity.people";
}

/// <summary>
/// The identity module: permission sets, roles, invitations and memberships as versioned records, changed
/// only by <c>identity.*</c> commands with pure handlers (design rule 1; #196). The token service issues
/// <see cref="AcceptInvitation"/> at sign-in; everything else is an admin's command (scope <c>identity.admin</c>).
/// <see cref="NewDayHost.CreateBuilder"/> installs it when the module list has none.
/// </summary>
public sealed class IdentityModule : IHostModule
{
    /// <summary>The module name.</summary>
    public const string ModuleName = "identity";

    private readonly bool _demoData;

    /// <summary>Creates the module.</summary>
    /// <param name="demoData">
    /// Whether to declare the demo data generator's source kind (docs/specs/demo-data.md 1.3): only where the server takes
    /// demo data (<see cref="DemoData.Allowed"/>), so a server that refuses it does not offer the kind either.
    /// <see cref="NewDayHost.CreateBuilder"/> sets it from the host's rule.
    /// </param>
    public IdentityModule(bool demoData = false) => _demoData = demoData;

    /// <summary>Whether the module declares the <c>demo</c> source kind.</summary>
    public bool DemoData => _demoData;

    /// <inheritdoc />
    public string Name => ModuleName;

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.About(ModuleTexts.About(null, "Users and permissions", "Kasutajad ja õigused", "People, agents, memberships, roles and permission sets.", "Inimesed, agendid, liikmesused, rollid ja õiguste komplektid."));

        builder
            .Record<PermissionSetState>(IdentityStreams.PermissionSetCategory)
            .Record<RoleState>(IdentityStreams.RoleCategory)
            .Record<InvitationState>(IdentityStreams.InvitationCategory)
            .Record<MembershipState>(IdentityStreams.MembershipCategory)
            .Record<EmailIndexState>(IdentityHandlers.EmailCategory)
            .Record<LinkedIdentityIndexState>(IdentityHandlers.LinkedIdentityCategory)
            .Record<RecordOwnerState>(IdentityHandlers.OwnerCategory)
            .Handle<DefinePermissionSet>(IdentityHandlers.DefinePermissionSet)
            .Handle<DefineRole>(IdentityHandlers.DefineRole)
            .Handle<InvitePerson>(IdentityHandlers.Invite)
            .Handle<CancelInvitation>(IdentityHandlers.Cancel)
            .Handle<IssueInvitationLink>(IdentityHandlers.IssueLink)
            .Handle<AcceptInvitation>(IdentityHandlers.Accept)
            .Handle<AssignRole>(IdentityHandlers.Assign)
            .Handle<RemoveRole>(IdentityHandlers.Remove)
            .Handle<RevokeMembership>(IdentityHandlers.Revoke)
            .Validate(new IdentityHandlers.GenericRestoreGuard())
            .Provide(KernelSlots.CompanyMember, new IdentityCompanyMembers())
            .Endpoint(InvitationLinkEndpoint.Contract);

        // The demo data generator's source kind (docs/specs/demo-data.md 1.3): only where the server takes demo data;
        // nothing to look up. Elsewhere the gateway refuses a demo source with 403 before reading it.
        if (_demoData)
        {
            builder.SourceKind(new SourceKindDefinition(NewDay.Contracts.DemoSources.Kind, static (_, _, _) => Task.FromResult(true)));
        }

        IdentityReads.Register(builder);
    }
}
