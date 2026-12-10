using CsCheck;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Host.Tests.Identity.IdentityGivens;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec section 4, property: random sequences of identity commands over a few emails, persons, invitations and
/// roles, checked step by step against a small reference model of the spec's rules. Every step also runs
/// simulate before execute and must agree with it; at the end, replaying the kernel gives the same records.
/// No database.
/// </summary>
public sealed class IdentityPropertyTests
{
    private static readonly string[] Emails = ["a@x.test", "b@x.test", "c@x.test"];
    private static readonly Guid[] Persons = [new("00000000-0000-4000-8000-0000000000f1"), new("00000000-0000-4000-8000-0000000000f2"), new("00000000-0000-4000-8000-0000000000f3")];
    private static readonly Guid[] Invitations = [.. Enumerable.Range(1, 5).Select(i => new Guid($"00000000-0000-4000-8000-0000000000e{i}"))];
    private static readonly string[] Roles = ["Admin", "Accountant"];

    /// <summary>Each person's own identity; the generator sometimes offers another person's.</summary>
    private static LinkedIdentity IdentityOf(int person) => new(EntraIssuer, "oid-" + person);

    private static readonly Gen<RoleGrant> GrantGen =
        Gen.Select(Gen.Int[0, 1], Gen.Bool, (role, all) => new RoleGrant(Roles[role], all ? null : [C1]));

    private static readonly Gen<Command> CommandGen = Gen.OneOf<Command>(
        // Invite: an invitation id, an email, up to two distinct roles, an expiry before or after the acceptance day.
        Gen.Select(Gen.Int[0, Invitations.Length - 1], Gen.Int[0, Emails.Length - 1], Gen.Int[0, 3], Gen.Bool, (inv, email, roles, late) =>
            (Command)new InvitePerson(NewId(), Invitations[inv], Emails[email].ToUpperInvariant(), late ? Nov13 : Nov10.AddDays(-1),
                roles switch { 0 => [], 1 => [new RoleGrant("Admin")], 2 => [new RoleGrant("Accountant", [C1])], _ => [new RoleGrant("Accountant", [C1]), new RoleGrant("Admin")] })),
        Gen.Int[0, Invitations.Length - 1].Select(inv => (Command)new CancelInvitation(NewId(), Invitations[inv])),
        // Accept: an invitation, a person with (usually) their own identity, an email (usually right), verified or not.
        Gen.Select(Gen.Int[0, Invitations.Length - 1], Gen.Int[0, Persons.Length - 1], Gen.Int[0, 5], Gen.Int[0, Emails.Length - 1], Gen.Int[0, 4], (inv, person, identity, email, verified) =>
            (Command)new AcceptInvitation(NewId(), Invitations[inv], Persons[person], EntraIssuer, IdentityOf(identity < Persons.Length ? identity : person).Subject,
                Emails[email], verified > 0, Nov10, "Name " + person)),
        Gen.Select(Gen.Int[0, Persons.Length - 1], GrantGen, (person, grant) => (Command)new AssignRole(NewId(), Persons[person], grant.Role, grant.Companies)),
        Gen.Select(Gen.Int[0, Persons.Length - 1], Gen.Int[0, 1], (person, role) => (Command)new RemoveRole(NewId(), Persons[person], Roles[role])),
        Gen.Int[0, Persons.Length - 1].Select(person => (Command)new RevokeMembership(NewId(), Persons[person])));

    [Fact]
    public void Identity_records_always_follow_the_reference_model()
    {
        CommandGen.Array[1, 30].Sample(
            commands =>
            {
                var kernel = new InMemoryKernel(new IdentityModule());
                foreach (var setup in RolesAndSets())
                {
                    Check(kernel.Execute(Tenant, CommandPlan.Of(setup)).Succeeded, "setup must commit");
                }

                var model = new Model();
                foreach (var command in commands)
                {
                    var plan = CommandPlan.Of(command);
                    var simulated = kernel.Simulate(Tenant, plan);
                    var executed = kernel.Execute(Tenant, plan);
                    Check(simulated.Succeeded == executed.Succeeded, $"simulate and execute disagree on {Describe(command)}");

                    var expected = model.Apply(command);
                    if (expected is null)
                    {
                        Check(executed.Succeeded, $"{Describe(command)} must be accepted; got {KernelJson.Canonical(executed.Errors)}");
                    }
                    else
                    {
                        Check(!executed.Succeeded, $"{Describe(command)} must be refused {expected}");
                        Check(executed.Errors.Any(e => e.Code == expected), $"{Describe(command)} must be refused {expected}; got {KernelJson.Canonical(executed.Errors)}");
                    }

                    model.AssertMatches(kernel, Describe(command));
                }

                model.AssertMatches(kernel.Replay(), "replay");
            },
            iter: 300);
    }

    private static string Describe(Command command) => command.GetType().Name + " " + KernelJson.Canonical(command);

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new ScenarioFailedException(message);
        }
    }

    /// <summary>The spec's rules (sections 2 to 4), as plainly as they can be written.</summary>
    private sealed class Model
    {
        private readonly Dictionary<Guid, InvitationState> _invitations = [];
        private readonly Dictionary<Guid, MembershipState> _members = [];

        /// <summary>Applies a command; returns the error code the spec expects, or null when it is accepted.</summary>
        public string? Apply(Command command) => command switch
        {
            InvitePerson c => Invite(c),
            CancelInvitation c => Cancel(c),
            AcceptInvitation c => Accept(c),
            AssignRole c => Assign(c),
            RemoveRole c => Remove(c),
            RevokeMembership c => Revoke(c),
            _ => throw new InvalidOperationException(command.GetType().Name),
        };

        private string? Invite(InvitePerson c)
        {
            var email = c.Email.Trim().ToLowerInvariant();
            if (_invitations.ContainsKey(c.InvitationId))
            {
                return IdentityErrors.InvitationExists;
            }

            if (_members.Values.Any(m => m.Status == MemberStatus.Active && m.Email == email))
            {
                return IdentityErrors.AlreadyMember;
            }

            foreach (var older in _invitations.Values.Where(i => i.Status == InvitationStatus.Pending && i.Email == email).ToArray())
            {
                _invitations[older.InvitationId] = older with { Status = InvitationStatus.Cancelled };
            }

            _invitations[c.InvitationId] = new InvitationState(c.InvitationId, email, c.DisplayName, c.ExpiresOn, c.Roles, InvitationStatus.Pending, c.LinkKeyHash);
            return null;
        }

        private string? Cancel(CancelInvitation c)
        {
            if (!_invitations.TryGetValue(c.InvitationId, out var invitation))
            {
                return IdentityErrors.InvitationNotFound;
            }

            if (invitation.Status != InvitationStatus.Pending)
            {
                return IdentityErrors.InvitationNotPending;
            }

            _invitations[c.InvitationId] = invitation with { Status = InvitationStatus.Cancelled };
            return null;
        }

        private string? Accept(AcceptInvitation c)
        {
            if (!_invitations.TryGetValue(c.InvitationId, out var invitation))
            {
                return IdentityErrors.InvitationNotFound;
            }

            if (invitation.Status != InvitationStatus.Pending)
            {
                return IdentityErrors.InvitationNotPending;
            }

            if (c.AcceptedOn > invitation.ExpiresOn)
            {
                return IdentityErrors.InvitationExpired;
            }

            if (!(c.EmailVerified && string.Equals(c.Email.Trim().ToLowerInvariant(), invitation.Email, StringComparison.Ordinal)))
            {
                return IdentityErrors.InvitationMismatch;
            }

            var identity = new LinkedIdentity(c.Issuer, c.Subject);
            var linkedToOther = _members.Values.Any(m => m.Identity == identity && m.PersonId != c.PersonId);
            var personHasOther = _members.TryGetValue(c.PersonId, out var existing) && existing.Identity != identity;
            if (linkedToOther || personHasOther)
            {
                return IdentityErrors.IdentityLinked;
            }

            if (existing is { Status: MemberStatus.Active })
            {
                return IdentityErrors.AlreadyMember;
            }

            _invitations[c.InvitationId] = invitation with { Status = InvitationStatus.Accepted, PersonId = c.PersonId, Identity = identity, AcceptedOn = c.AcceptedOn };
            _members[c.PersonId] = new MembershipState(
                c.PersonId, invitation.Email, invitation.DisplayName ?? c.DisplayName ?? invitation.Email, MemberStatus.Active, identity, invitation.Roles, invitation.InvitationId);
            return null;
        }

        private string? Assign(AssignRole c)
        {
            if (!_members.TryGetValue(c.PersonId, out var member) || member.Status != MemberStatus.Active)
            {
                return IdentityErrors.NotAMember;
            }

            var grant = new RoleGrant(c.Role, c.Companies);
            var index = member.Roles.ToList().FindIndex(r => r.Role == c.Role);
            var roles = member.Roles.ToList();
            if (index < 0)
            {
                roles.Add(grant);
            }
            else
            {
                roles[index] = grant;
            }

            _members[c.PersonId] = member with { Roles = roles };
            return null;
        }

        private string? Remove(RemoveRole c)
        {
            if (!_members.TryGetValue(c.PersonId, out var member) || member.Status != MemberStatus.Active)
            {
                return IdentityErrors.NotAMember;
            }

            if (member.Roles.All(r => r.Role != c.Role))
            {
                return IdentityErrors.RoleNotAssigned;
            }

            _members[c.PersonId] = member with { Roles = [.. member.Roles.Where(r => r.Role != c.Role)] };
            return null;
        }

        private string? Revoke(RevokeMembership c)
        {
            if (!_members.TryGetValue(c.PersonId, out var member) || member.Status != MemberStatus.Active)
            {
                return IdentityErrors.NotAMember;
            }

            _members[c.PersonId] = member with { Status = MemberStatus.Revoked };
            return null;
        }

        public void AssertMatches(InMemoryKernel kernel, string after)
        {
            foreach (var id in Invitations)
            {
                var expected = KernelJson.Canonical(_invitations.GetValueOrDefault(id));
                var actual = KernelJson.Canonical(kernel.State<InvitationState>(IdentityStreams.Invitation(id)));
                Check(expected == actual, $"After {after}: invitation {id} must be {expected}; got {actual}");
            }

            foreach (var id in Persons)
            {
                var expected = KernelJson.Canonical(_members.GetValueOrDefault(id));
                var actual = KernelJson.Canonical(kernel.State<MembershipState>(IdentityStreams.Membership(id)));
                Check(expected == actual, $"After {after}: membership {id} must be {expected}; got {actual}");
            }

            // At most one pending invitation per email; no identity linked to two persons.
            Check(_invitations.Values.Where(i => i.Status == InvitationStatus.Pending).GroupBy(i => i.Email).All(g => g.Count() == 1), "one pending invitation per email");
            Check(_members.Values.GroupBy(m => m.Identity).All(g => g.Count() == 1), "one person per identity");
        }
    }
}
