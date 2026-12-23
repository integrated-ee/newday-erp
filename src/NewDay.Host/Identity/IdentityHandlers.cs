using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using NewDay.Kernel;

namespace NewDay.Host.Identity;

/// <summary>
/// The lookup record of a normalized email in a tenant (<c>identity.email/{tenant}:{email}</c>): its pending invitation and the person
/// who is an active member with it. Handlers cannot list records, so the invite and accept rules read this instead.
/// Saved only by the identity handlers, alongside the invitation or membership it describes.
/// </summary>
/// <param name="Email">The normalized email.</param>
/// <param name="PendingInvitation">The one pending invitation for it, or null.</param>
/// <param name="ActivePerson">The active member with this email, or null.</param>
[Label("en", "Email address of a person"), Label("et", "Isiku e-posti aadress")]
public sealed record EmailIndexState(string Email, Guid? PendingInvitation, Guid? ActivePerson);

/// <summary>
/// The lookup record of a linked identity in a tenant (<c>identity.linked-identity/{tenant}:{hash}</c>): the person it belongs to in the
/// tenant. A person keeps the identity they were first linked with, and an identity never belongs to two persons.
/// </summary>
/// <param name="Issuer">The issuer.</param>
/// <param name="Subject">The subject.</param>
/// <param name="PersonId">The person.</param>
[Label("en", "Linked sign-in identity"), Label("et", "Seotud sisselogimise identiteet")]
public sealed record LinkedIdentityIndexState(string Issuer, string Subject, Guid PersonId);

/// <summary>
/// Which tenant made an identity record (<c>identity.owner/{category}:{key}</c>). The kernel's identity records are
/// keyed without a tenant, so a command of one tenant may neither read nor change another tenant's record (review of
/// PR #261, M2): a record owned elsewhere counts as missing, and its name or id cannot be reused.
/// </summary>
/// <param name="Tenant">The tenant whose command first saved the record.</param>
[Label("en", "Owner of an identity record"), Label("et", "Identiteedi kirje omanik")]
public sealed record RecordOwnerState(Guid Tenant);

/// <summary>The identity module's pure handlers (spec sections 1 to 4).</summary>
internal static class IdentityHandlers
{
    /// <summary>The longest permission set or role name.</summary>
    internal const int MaxNameLength = 100;

    /// <summary>Lookup records of normalized emails.</summary>
    internal const string EmailCategory = "identity.email";

    /// <summary>Lookup records of linked identities.</summary>
    internal const string LinkedIdentityCategory = "identity.linked-identity";

    /// <summary>The owning tenant of each permission set, role, invitation and membership.</summary>
    internal const string OwnerCategory = "identity.owner";

    internal static StreamId OwnerRecord(StreamId record) => StreamId.For(OwnerCategory, record.Category + ":" + record.Key);

    /// <summary>True when another tenant's command made <paramref name="record"/>.</summary>
    internal static bool Foreign(IReadContext reads, StreamId record) =>
        reads.Get<RecordOwnerState>(OwnerRecord(record)) is { } owner && owner.Tenant != reads.Context.Tenant.Value;

    /// <summary>The lookup record of an email in a tenant: <c>identity.email/{tenant}:{email}</c>.</summary>
    internal static StreamId EmailRecord(TenantId tenant, string normalizedEmail) =>
        StreamId.For(EmailCategory, tenant.Value.ToString("D") + ":" + normalizedEmail);

    /// <summary>The lookup record of an identity in a tenant: <c>identity.linked-identity/{tenant}:{hash}</c>.</summary>
    internal static StreamId LinkedIdentityRecord(TenantId tenant, string issuer, string subject) =>
        StreamId.For(LinkedIdentityCategory, tenant.Value.ToString("D") + ":" + IdentityKey(issuer, subject));

    /// <summary>A stream key for an identity: base64url of SHA-256 over issuer, a line feed and subject (an issuer contains '/').</summary>
    internal static string IdentityKey(string issuer, string subject) =>
        Base64Url(SHA256.HashData(Encoding.UTF8.GetBytes(issuer + "\n" + subject)));

    /// <summary>An email as stored and compared: trimmed and lower-cased (invariant culture).</summary>
    internal static string NormalizeEmail(string? email) => (email ?? "").Trim().ToLowerInvariant();

    /// <summary>local@domain: one '@' with text on both sides, no white space and no '/'.</summary>
    internal static bool IsValidEmail(string normalized)
    {
        var at = normalized.IndexOf('@', StringComparison.Ordinal);
        return at > 0
            && at < normalized.Length - 1
            && normalized.IndexOf('@', at + 1) < 0
            && !normalized.Contains('/', StringComparison.Ordinal)
            && !normalized.Any(char.IsWhiteSpace)
            && !normalized.Any(char.IsControl);
    }

    internal static bool IsValidName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= MaxNameLength && !name.Contains('/', StringComparison.Ordinal);

    // ---- 1. Permission sets and roles ----------------------------------------------------------------

    public static Decision DefinePermissionSet(DefinePermissionSet c, IReadContext reads)
    {
        var errors = new List<TypedError>();
        if (!IsValidName(c.Name))
        {
            errors.Add(InvalidName());
        }

        var commands = c.Commands ?? [];
        for (var i = 0; i < commands.Count; i++)
        {
            if (!CommandPattern.IsValid(commands[i]))
            {
                errors.Add(new TypedError(
                    IdentityErrors.InvalidCommandPattern,
                    $"'{commands[i]}' is not a command pattern: use '*', a module wildcard such as 'sales.*', or a contract name.",
                    Field("commands", i),
                    "command-pattern"));
            }
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var stream = IdentityStreams.PermissionSet(c.Name);
        if (Foreign(reads, stream))
        {
            return Decision.Refuse(NameTaken());
        }

        // A set may be in roles given for every company, so its patterns must be the issuer's for every company
        // (re-review of PR #261, major 1: otherwise redefining one's own set to '*' escapes the grant ceiling).
        for (var i = 0; i < commands.Count; i++)
        {
            if (Uncovered(reads, [(commands[i], null)]) is not null)
            {
                return Decision.Refuse(new TypedError(
                    IdentityErrors.GrantExceedsOwn,
                    $"You may not define a permission set that allows '{commands[i]}': your own roles do not allow it for every company.",
                    Field("commands", i),
                    "grant-ceiling"));
            }
        }

        var current = reads.Get<PermissionSetState>(stream);
        return current is not null && current.Name == c.Name && current.Commands.SequenceEqual(commands, StringComparer.Ordinal)
            ? Decision.None
            : Decision.Save(stream, new PermissionSetState(c.Name, [.. commands])).AndOwn(reads, stream);
    }

    public static Decision DefineRole(DefineRole c, IReadContext reads)
    {
        var errors = new List<TypedError>();
        if (!IsValidName(c.Name))
        {
            errors.Add(InvalidName());
        }

        var sets = c.PermissionSets ?? [];
        for (var i = 0; i < sets.Count; i++)
        {
            if (!IsValidName(sets[i]) || reads.Get<PermissionSetState>(IdentityStreams.PermissionSet(sets[i])) is null || Foreign(reads, IdentityStreams.PermissionSet(sets[i])))
            {
                errors.Add(new TypedError(
                    IdentityErrors.UnknownPermissionSet,
                    $"There is no permission set '{sets[i]}'.",
                    Field("permissionSets", i),
                    "permission-set-defined",
                    new SuggestedCommand(NameOf<DefinePermissionSet>(), "Define the permission set first.")));
            }
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var stream = IdentityStreams.Role(c.Name);
        if (Foreign(reads, stream))
        {
            return Decision.Refuse(NameTaken());
        }

        for (var i = 0; i < sets.Count; i++)
        {
            var patterns = reads.Get<PermissionSetState>(IdentityStreams.PermissionSet(sets[i]))?.Commands ?? [];
            if (Uncovered(reads, patterns.Select(p => (p, (IReadOnlyList<Guid>?)null))) is { } pattern)
            {
                return Decision.Refuse(new TypedError(
                    IdentityErrors.GrantExceedsOwn,
                    $"You may not put '{sets[i]}' in a role: it allows '{pattern}', which your own roles do not allow for every company.",
                    Field("permissionSets", i),
                    "grant-ceiling"));
            }
        }

        var current = reads.Get<RoleState>(stream);
        return current is not null && current.Name == c.Name && current.PermissionSets.SequenceEqual(sets, StringComparer.Ordinal)
            ? Decision.None
            : Decision.Save(stream, new RoleState(c.Name, [.. sets])).AndOwn(reads, stream);
    }

    // ---- 2. Invitations --------------------------------------------------------------------------------

    public static Decision Invite(InvitePerson c, IReadContext reads)
    {
        var errors = new List<TypedError>();
        if (c.InvitationId == Guid.Empty)
        {
            errors.Add(new TypedError(IdentityErrors.InvitationIdRequired, "The invitation needs a new id.", "invitationId", "id-required"));
        }
        else if (reads.Get<InvitationState>(IdentityStreams.Invitation(c.InvitationId)) is not null)
        {
            errors.Add(new TypedError(IdentityErrors.InvitationExists, $"Invitation {c.InvitationId:D} already exists.", "invitationId", "invitation-unique"));
        }

        var email = NormalizeEmail(c.Email);
        var emailValid = IsValidEmail(email);
        if (!emailValid)
        {
            errors.Add(new TypedError(IdentityErrors.InvalidEmail, $"'{c.Email}' is not an email address (local@domain, no spaces).", "email", "email-format"));
        }

        var roles = c.Roles ?? [];
        CheckGrants(roles, reads, errors);
        for (var i = 0; i < roles.Count; i++)
        {
            if (roles[i] is { } grant && RoleDefined(grant.Role, reads) && ExceedsOwn(reads, grant.Role, grant.Companies) is { } exceeded)
            {
                errors.Add(GrantExceedsOwn(grant.Role, exceeded, Field("roles", i) + ".role"));
            }
        }

        // A blank hash means "no link" (spec open question 15); any other must have the shape the server makes.
        if (!string.IsNullOrWhiteSpace(c.LinkKeyHash) && !InviteLinkKeys.IsWellFormedHash(c.LinkKeyHash))
        {
            errors.Add(InvalidLinkKeyHash());
        }

        var index = emailValid ? reads.Get<EmailIndexState>(EmailRecord(reads.Context.Tenant, email)) : null;
        if (index?.ActivePerson is { } member)
        {
            errors.Add(new TypedError(
                IdentityErrors.AlreadyMember,
                $"{email} is already a member of the tenant.",
                "email",
                "not-a-member",
                new SuggestedCommand(NameOf<AssignRole>(), $"Give person {member:D} the roles instead.")));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var invitation = new InvitationState(
            c.InvitationId,
            email,
            string.IsNullOrWhiteSpace(c.DisplayName) ? null : c.DisplayName.Trim(),
            c.ExpiresOn,
            [.. roles],
            InvitationStatus.Pending,
            string.IsNullOrWhiteSpace(c.LinkKeyHash) ? null : c.LinkKeyHash);
        var decision = Decision.Save(IdentityStreams.Invitation(c.InvitationId), invitation).AndOwn(reads, IdentityStreams.Invitation(c.InvitationId));

        // At most one pending invitation per email: a new one supersedes the older (spec I11).
        if (index?.PendingInvitation is { } older
            && reads.Get<InvitationState>(IdentityStreams.Invitation(older)) is { Status: InvitationStatus.Pending } pending)
        {
            decision = decision.AndSave(IdentityStreams.Invitation(older), pending with { Status = InvitationStatus.Cancelled });
        }

        return decision.AndSave(EmailRecord(reads.Context.Tenant, email), new EmailIndexState(email, c.InvitationId, index?.ActivePerson));
    }

    public static Decision Cancel(CancelInvitation c, IReadContext reads)
    {
        if (Pending(c.InvitationId, reads, out var invitation) is { } refusal)
        {
            return Decision.Refuse(refusal);
        }

        return Decision.Save(IdentityStreams.Invitation(c.InvitationId), invitation! with { Status = InvitationStatus.Cancelled })
            .AndSaveIndex(reads, invitation!.Email, i => i with { PendingInvitation = i.PendingInvitation == c.InvitationId ? null : i.PendingInvitation });
    }

    /// <summary>
    /// Sets the link key hash of a pending invitation, replacing the older one (#264, spec Q7–Q13). The refusals come
    /// in the spec's order; the grant ceiling applies because a link lets any identity in.
    /// </summary>
    public static Decision IssueLink(IssueInvitationLink c, IReadContext reads)
    {
        if (Pending(c.InvitationId, reads, out var invitation) is { } refusal)
        {
            return Decision.Refuse(refusal);
        }

        var errors = new List<TypedError>();
        if (c.IssuedOn > invitation!.ExpiresOn)
        {
            errors.Add(new TypedError(
                IdentityErrors.InvitationExpired,
                string.Create(CultureInfo.InvariantCulture, $"The invitation expired on {invitation.ExpiresOn:yyyy-MM-dd}; send a new one."),
                "issuedOn",
                "invitation-not-expired",
                new SuggestedCommand(NameOf<InvitePerson>(), "Send a new invitation.")));
        }

        var wanted = invitation.Roles.SelectMany(r => PatternsOf(r.Role, reads).Select(p => (p, r.Companies)));
        if (Uncovered(reads, wanted) is { } exceeded)
        {
            errors.Add(new TypedError(
                IdentityErrors.GrantExceedsOwn,
                $"You may not make a link for this invitation: it allows '{exceeded}', which your own roles do not (for those companies).",
                "invitationId",
                "grant-ceiling"));
        }

        if (!InviteLinkKeys.IsWellFormedHash(c.LinkKeyHash))
        {
            errors.Add(InvalidLinkKeyHash());
        }

        return errors.Count > 0
            ? Decision.Refuse(errors)
            : Decision.Save(IdentityStreams.Invitation(c.InvitationId), invitation with { LinkKeyHash = c.LinkKeyHash });
    }

    // ---- 3. Accepting an invitation ----------------------------------------------------------------------

    public static Decision Accept(AcceptInvitation c, IReadContext reads)
    {
        if (c.PersonId == Guid.Empty)
        {
            return Decision.Refuse(new TypedError(IdentityErrors.PersonIdRequired, "The acceptance needs the person's id.", "personId", "id-required"));
        }

        if (string.IsNullOrWhiteSpace(c.Issuer) || string.IsNullOrWhiteSpace(c.Subject))
        {
            return Decision.Refuse(new TypedError(
                IdentityErrors.IdentityRequired,
                "The acceptance needs the provider's issuer and subject.",
                string.IsNullOrWhiteSpace(c.Issuer) ? "issuer" : "subject",
                "identity-required"));
        }

        if (Pending(c.InvitationId, reads, out var invitation) is { } refusal)
        {
            return Decision.Refuse(refusal);
        }

        if (c.AcceptedOn > invitation!.ExpiresOn)
        {
            return Decision.Refuse(new TypedError(
                IdentityErrors.InvitationExpired,
                string.Create(CultureInfo.InvariantCulture, $"The invitation expired on {invitation.ExpiresOn:yyyy-MM-dd}; ask for a new one."),
                "acceptedOn",
                "invitation-not-expired"));
        }

        var emailMatches = c.EmailVerified && string.Equals(NormalizeEmail(c.Email), invitation.Email, StringComparison.Ordinal);
        if (!emailMatches && !InviteLinkKeys.Matches(invitation.LinkKeyHash, c.LinkKey))
        {
            return Decision.Refuse(new TypedError(
                IdentityErrors.InvitationMismatch,
                "The invitation is for another email, the provider did not verify the email, and no valid invite link was used.",
                "email",
                "invitation-match"));
        }

        var identity = new LinkedIdentity(c.Issuer, c.Subject);
        var identityRecord = LinkedIdentityRecord(reads.Context.Tenant, c.Issuer, c.Subject);
        var linked = reads.Get<LinkedIdentityIndexState>(identityRecord);
        var membership = reads.Get<MembershipState>(IdentityStreams.Membership(c.PersonId));
        if (membership is not null && Foreign(reads, IdentityStreams.Membership(c.PersonId)))
        {
            // One kernel database holds one tenant's identity records; a person of another tenant cannot join here.
            return Decision.Refuse(new TypedError(
                IdentityErrors.AlreadyMember, $"Person {c.PersonId:D} is a member of another tenant.", "personId", "one-tenant-per-person"));
        }

        if ((linked is not null && linked.PersonId != c.PersonId) || (membership is not null && membership.Identity != identity))
        {
            return Decision.Refuse(new TypedError(
                IdentityErrors.IdentityLinked,
                "This identity belongs to another person in the tenant, or the person signs in with another identity.",
                "subject",
                "one-identity-one-person"));
        }

        if (membership is { Status: MemberStatus.Active })
        {
            return Decision.Refuse(new TypedError(IdentityErrors.AlreadyMember, $"Person {c.PersonId:D} is already a member.", "personId", "not-a-member"));
        }

        var name = invitation.DisplayName ?? (string.IsNullOrWhiteSpace(c.DisplayName) ? null : c.DisplayName.Trim()) ?? invitation.Email;
        var decision = Decision
            .Save(IdentityStreams.Invitation(c.InvitationId), invitation with
            {
                Status = InvitationStatus.Accepted,
                PersonId = c.PersonId,
                Identity = identity,
                AcceptedOn = c.AcceptedOn,
            })
            .AndSave(IdentityStreams.Membership(c.PersonId), new MembershipState(
                c.PersonId, invitation.Email, name, MemberStatus.Active, identity, [.. invitation.Roles], invitation.InvitationId))
            .AndOwn(reads, IdentityStreams.Membership(c.PersonId))
            .AndSaveIndex(reads, invitation.Email, i => i with
            {
                PendingInvitation = i.PendingInvitation == c.InvitationId ? null : i.PendingInvitation,
                ActivePerson = c.PersonId,
            });
        return linked is null
            ? decision.AndSave(identityRecord, new LinkedIdentityIndexState(c.Issuer, c.Subject, c.PersonId))
            : decision;
    }

    // ---- 4. Roles of members and offboarding ---------------------------------------------------------------

    public static Decision Assign(AssignRole c, IReadContext reads)
    {
        var errors = new List<TypedError>();
        var member = ActiveMember(c.PersonId, reads, errors);
        if (!RoleDefined(c.Role, reads))
        {
            errors.Add(UnknownRole(c.Role, "role"));
        }

        if (c.Companies is { } companies && (companies.Count == 0 || companies.Contains(Guid.Empty)))
        {
            errors.Add(InvalidCompanies("companies"));
        }
        else if (RoleDefined(c.Role, reads) && ExceedsOwn(reads, c.Role, c.Companies) is { } exceeded)
        {
            errors.Add(GrantExceedsOwn(c.Role, exceeded, "role"));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var grant = new RoleGrant(c.Role, c.Companies is null ? null : [.. c.Companies]);
        var roles = member!.Roles.ToList();
        var index = roles.FindIndex(r => r.Role == c.Role);
        if (index >= 0 && SameCompanies(roles[index].Companies, grant.Companies))
        {
            return Decision.None;
        }

        if (index >= 0)
        {
            roles[index] = grant;
        }
        else
        {
            roles.Add(grant);
        }

        return Decision.Save(IdentityStreams.Membership(c.PersonId), member with { Roles = roles });
    }

    public static Decision Remove(RemoveRole c, IReadContext reads)
    {
        var errors = new List<TypedError>();
        var member = ActiveMember(c.PersonId, reads, errors);
        if (member is not null && member.Roles.All(r => r.Role != c.Role))
        {
            errors.Add(new TypedError(IdentityErrors.RoleNotAssigned, $"The member does not hold the role '{c.Role}'.", "role", "role-held"));
        }
        else if (member is not null && Uncovered(reads, HeldBy(member, reads)) is { } pattern)
        {
            // Nobody demotes someone who holds what they do not (decision of the re-review of PR #261).
            errors.Add(GrantExceedsOwn(c.Role, pattern, "role"));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        return Decision.Save(IdentityStreams.Membership(c.PersonId), member! with { Roles = [.. member.Roles.Where(r => r.Role != c.Role)] });
    }

    public static Decision Revoke(RevokeMembership c, IReadContext reads)
    {
        var errors = new List<TypedError>();
        var member = ActiveMember(c.PersonId, reads, errors);
        if (member is not null && Uncovered(reads, HeldBy(member, reads)) is { } pattern)
        {
            errors.Add(new TypedError(
                IdentityErrors.GrantExceedsOwn,
                $"You may not revoke this member: their roles allow '{pattern}', which yours do not.",
                "personId",
                "grant-ceiling"));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        return Decision.Save(IdentityStreams.Membership(c.PersonId), member! with { Status = MemberStatus.Revoked })
            .AndSaveIndex(reads, member!.Email, i => i with { ActivePerson = i.ActivePerson == c.PersonId ? null : i.ActivePerson });
    }

    /// <summary>
    /// Refuses the kernel's generic <c>record.restore-version</c> on identity records: restoring a membership would
    /// re-admit a person without an invitation (spec I28). Identity changes go through identity commands.
    /// </summary>
    internal sealed class GenericRestoreGuard : ICommandValidator<RestoreRecordVersion>
    {
        public IEnumerable<TypedError> Validate(RestoreRecordVersion command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            return command.Record is { } record && record.StartsWith(IdentityModule.ModuleName + ".", StringComparison.Ordinal)
                ?
                [
                    new TypedError(
                        IdentityErrors.RestoreNotAllowed,
                        "Identity records change only through identity commands (invite, assign or remove a role, revoke).",
                        "record",
                        "identity-through-commands"),
                ]
                : [];
        }
    }

    // ---- helpers ---------------------------------------------------------------------------------------------

    private static TypedError? Pending(Guid invitationId, IReadContext reads, out InvitationState? invitation)
    {
        invitation = invitationId == Guid.Empty || Foreign(reads, IdentityStreams.Invitation(invitationId))
            ? null
            : reads.Get<InvitationState>(IdentityStreams.Invitation(invitationId));
        if (invitation is null)
        {
            return new TypedError(IdentityErrors.InvitationNotFound, $"There is no invitation {invitationId:D}.", "invitationId", "invitation-exists");
        }

        if (invitation.Status == InvitationStatus.Pending
            && reads.Get<EmailIndexState>(EmailRecord(reads.Context.Tenant, invitation.Email))?.PendingInvitation != invitationId)
        {
            // Pending, but not in this tenant: a sign-in for one tenant never accepts another's invitation (spec, open question 18).
            invitation = null;
            return new TypedError(IdentityErrors.InvitationNotFound, $"There is no invitation {invitationId:D}.", "invitationId", "invitation-exists");
        }

        return invitation.Status == InvitationStatus.Pending
            ? null
            : new TypedError(
                IdentityErrors.InvitationNotPending,
                $"The invitation was {(invitation.Status == InvitationStatus.Accepted ? "accepted" : "cancelled")} already.",
                "invitationId",
                "invitation-pending",
                new SuggestedCommand(NameOf<InvitePerson>(), "Send a new invitation."));
    }

    private static MembershipState? ActiveMember(Guid personId, IReadContext reads, List<TypedError> errors)
    {
        var member = personId == Guid.Empty || Foreign(reads, IdentityStreams.Membership(personId))
            ? null
            : reads.Get<MembershipState>(IdentityStreams.Membership(personId));
        if (member is { Status: MemberStatus.Active })
        {
            return member;
        }

        errors.Add(new TypedError(
            IdentityErrors.NotAMember,
            $"Person {personId:D} is not an active member of the tenant.",
            "personId",
            "active-member",
            new SuggestedCommand(NameOf<InvitePerson>(), "Invite the person first.")));
        return null;
    }

    private static void CheckGrants(IReadOnlyList<RoleGrant> roles, IReadContext reads, List<TypedError> errors)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < roles.Count; i++)
        {
            var grant = roles[i];
            var field = Field("roles", i);
            if (grant is null || !RoleDefined(grant.Role, reads))
            {
                errors.Add(UnknownRole(grant?.Role, field + ".role"));
            }
            else if (!seen.Add(grant.Role))
            {
                errors.Add(new TypedError(IdentityErrors.DuplicateRole, $"The role '{grant.Role}' is given twice.", field + ".role", "role-once"));
            }

            if (grant?.Companies is { } companies && (companies.Count == 0 || companies.Contains(Guid.Empty)))
            {
                errors.Add(InvalidCompanies(field + ".companies"));
            }
        }
    }

    private static bool RoleDefined(string? role, IReadContext reads) =>
        IsValidName(role) && reads.Get<RoleState>(IdentityStreams.Role(role!)) is not null && !Foreign(reads, IdentityStreams.Role(role!));

    /// <summary>
    /// The grant ceiling (review of PR #261, minor 7): a person may give a role only when their own active roles
    /// cover every pattern of it, for at least the same companies; <c>identity.admin</c> alone is no licence to grant
    /// Admin. An agent is bounded by the person it acts for. The system actor (seed, setup) has no ceiling, nor has a
    /// caller whose id is not a principal id (test fixtures): every principal of the token service has a GUID id.
    /// Returns the first pattern not covered, or null.
    /// </summary>
    private static string? ExceedsOwn(IReadContext reads, string role, IReadOnlyList<Guid>? companies) =>
        Uncovered(reads, PatternsOf(role, reads).Select(p => (p, companies)));

    /// <summary>
    /// The first of <paramref name="wanted"/> (a pattern and the companies it would apply to; null for every company)
    /// that the issuer's own active roles do not cover, or null; null as well for an issuer without a ceiling.
    /// </summary>
    private static string? Uncovered(IReadContext reads, IEnumerable<(string Pattern, IReadOnlyList<Guid>? Companies)> wanted)
    {
        var context = reads.Context;
        var actor = context.Actor.Kind switch
        {
            ActorKind.System => null,
            ActorKind.Agent => context.OnBehalfOf ?? context.Actor,
            _ => context.Actor,
        };
        if (actor is null || !Guid.TryParse(actor.Id, out var personId))
        {
            return null;
        }

        var own = ActiveMemberOrNull(personId, reads)?.Roles
            .Select(r => (r.Companies, Patterns: PatternsOf(r.Role, reads)))
            .ToArray() ?? [];
        foreach (var (pattern, companies) in wanted)
        {
            if (!own.Any(g => CompaniesCover(g.Companies, companies) && g.Patterns.Any(held => CommandPattern.Covers(held, pattern))))
            {
                return pattern;
            }
        }

        return null;
    }

    /// <summary>The patterns of a member's roles with the companies each applies to (what removing or revoking takes away).</summary>
    private static IEnumerable<(string Pattern, IReadOnlyList<Guid>? Companies)> HeldBy(MembershipState member, IReadContext reads, string? onlyRole = null) =>
        member.Roles
            .Where(r => onlyRole is null || r.Role == onlyRole)
            .SelectMany(r => PatternsOf(r.Role, reads).Select(p => (p, r.Companies)));

    private static MembershipState? ActiveMemberOrNull(Guid personId, IReadContext reads) =>
        Foreign(reads, IdentityStreams.Membership(personId)) ? null
        : reads.Get<MembershipState>(IdentityStreams.Membership(personId)) is { Status: MemberStatus.Active } member ? member : null;

    private static string[] PatternsOf(string role, IReadContext reads) =>
        RoleDefined(role, reads)
            ? [.. reads.Get<RoleState>(IdentityStreams.Role(role))!.PermissionSets
                .Where(set => IsValidName(set) && !Foreign(reads, IdentityStreams.PermissionSet(set)))
                .SelectMany(set => reads.Get<PermissionSetState>(IdentityStreams.PermissionSet(set))?.Commands ?? [])]
            : [];

    /// <summary>Whether a holder's companies (null: every company) include the granted ones.</summary>
    private static bool CompaniesCover(IReadOnlyList<Guid>? held, IReadOnlyList<Guid>? granted) =>
        held is null || (granted is not null && granted.All(held.Contains));

    private static Decision AndOwn(this Decision decision, IReadContext reads, StreamId record) =>
        reads.Get<RecordOwnerState>(OwnerRecord(record)) is null
            ? decision.AndSave(OwnerRecord(record), new RecordOwnerState(reads.Context.Tenant.Value))
            : decision;

    private static TypedError InvalidLinkKeyHash() => new(
        IdentityErrors.InvalidLinkKeyHash,
        string.Create(CultureInfo.InvariantCulture, $"An invite link key hash is {InviteLinkKeys.KeyLength} base64url characters, as the server makes it."),
        "linkKeyHash",
        "link-key-hash-format");

    private static TypedError NameTaken() => new(
        IdentityErrors.NameTaken, "Another tenant uses this name; pick another.", "name", "name-unique");

    private static TypedError GrantExceedsOwn(string role, string pattern, string field) => new(
        IdentityErrors.GrantExceedsOwn,
        $"You may not give the role '{role}': it allows '{pattern}', which your own roles do not (for those companies).",
        field,
        "grant-ceiling");

    private static bool SameCompanies(IReadOnlyList<Guid>? a, IReadOnlyList<Guid>? b) =>
        a is null || b is null ? a is null && b is null : a.SequenceEqual(b);

    private static Decision AndSaveIndex(this Decision decision, IReadContext reads, string email, Func<EmailIndexState, EmailIndexState> change)
    {
        var record = EmailRecord(reads.Context.Tenant, email);
        var current = reads.Get<EmailIndexState>(record) ?? new EmailIndexState(email, null, null);
        var next = change(current);
        return next == current ? decision : decision.AndSave(record, next);
    }

    private static TypedError InvalidName() => new(
        IdentityErrors.InvalidName,
        string.Create(CultureInfo.InvariantCulture, $"The name must not be empty, longer than {MaxNameLength} characters or contain '/'."),
        "name",
        "name-format");

    private static TypedError UnknownRole(string? role, string field) => new(
        IdentityErrors.UnknownRole,
        $"There is no role '{role}'.",
        field,
        "role-defined",
        new SuggestedCommand(NameOf<DefineRole>(), "Define the role first."));

    private static TypedError InvalidCompanies(string field) => new(
        IdentityErrors.InvalidCompanies,
        "List the companies the role applies to, or leave the list out for every company; an empty list or an empty id is not allowed.",
        field,
        "companies-not-empty");

    private static string Field(string name, int index) => string.Create(CultureInfo.InvariantCulture, $"{name}[{index}]");

    private static string NameOf<TCommand>()
        where TCommand : Command => ContractNameAttribute.Of(typeof(TCommand))!;

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
