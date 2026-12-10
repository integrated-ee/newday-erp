using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Host.Tests.Identity.IdentityGivens;

namespace NewDay.Host.Tests.Identity.InviteLinks;

/// <summary>Well-formed invite link keys for kernel tests: 43 base64url characters, as the server makes them.</summary>
internal static class LinkKeys
{
    /// <summary>The key made of 32 bytes of <paramref name="seed"/>.</summary>
    public static string Key(int seed) =>
        Convert.ToBase64String(Enumerable.Repeat((byte)seed, 32).ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static readonly string K1 = Key(1);

    public static readonly string K2 = Key(2);

    /// <summary>A link for invitation <paramref name="invitation"/> with key <paramref name="key"/>, issued on <paramref name="on"/> (default Nov10).</summary>
    public static IssueInvitationLink Issue(string key, Guid? invitation = null, DateOnly? on = null) =>
        new(NewId(), invitation ?? I, LinkKeyHash(key), on ?? Nov10);

    /// <summary>Mari accepting through the link: another email, not verified, so only the key can let her in.</summary>
    public static AcceptInvitation AcceptByLink(string key, Guid? person = null, DateOnly? on = null, LinkedIdentity? identity = null, Guid? invitation = null) =>
        AcceptMari(invitation: invitation, person: person, email: "mm@personal.example", verified: false, on: on, linkKey: key, identity: identity);
}

/// <summary>
/// docs/specs/platform-hooks-invites.md Q7–Q13 (#264): <c>identity.issue-invitation-link</c> sets the hash of a
/// server-made key on a pending invitation; the latest link is the only one that works, once, until the invitation
/// expires. Every scenario simulates and executes through <see cref="Scenario"/>, which fails when they disagree. No
/// database.
/// </summary>
public sealed class InvitationLinkCommandTests
{
    // ---- Q7: a link on a pending invitation -------------------------------------------------------------

    [Fact]
    public void Q7_a_link_saves_the_next_invitation_version_with_only_the_hash_changed()
    {
        var result = With(InviteMari())
            .When(LinkKeys.Issue(LinkKeys.K1))
            .ThenState(IdentityStreams.Invitation(I), MariInvitation() with { LinkKeyHash = LinkKeyHash(LinkKeys.K1) });

        Assert.Equal(2, Versions(result, IdentityStreams.Invitation(I)));
        var saved = Assert.Single(result.Executed.Records);
        Assert.Equal(IdentityStreams.Invitation(I), saved.Record);
        Assert.DoesNotContain(result.Kernel.RecordVersions, v => v.Record.Category == IdentityStreams.MembershipCategory);
    }

    [Fact]
    public void Q7_the_link_lets_mari_in_with_another_unverified_email()
    {
        var result = With(InviteMari(), LinkKeys.Issue(LinkKeys.K1))
            .When(LinkKeys.AcceptByLink(LinkKeys.K1));

        Assert.True(result.Executed.Succeeded, KernelJson.Canonical(result.Executed.Errors));
        Assert.Equal(InvitationStatus.Accepted, result.Kernel.State<InvitationState>(IdentityStreams.Invitation(I))?.Status);
        Assert.Equal(MemberStatus.Active, result.Kernel.State<MembershipState>(IdentityStreams.Membership(P))?.Status);
    }

    [Fact]
    public void Q7_without_a_link_the_same_acceptance_is_refused()
    {
        // The control for the test above: the key, not the unverified email, let her in.
        With(InviteMari())
            .When(LinkKeys.AcceptByLink(LinkKeys.K1))
            .ThenRefused(IdentityErrors.InvitationMismatch, "email");
    }

    // ---- Q8: the latest link wins ---------------------------------------------------------------------------

    [Fact]
    public void Q8_a_second_link_replaces_the_first()
    {
        var result = With(InviteMari(), LinkKeys.Issue(LinkKeys.K1))
            .When(LinkKeys.Issue(LinkKeys.K2))
            .ThenState(IdentityStreams.Invitation(I), MariInvitation() with { LinkKeyHash = LinkKeyHash(LinkKeys.K2) });

        Assert.Equal(3, Versions(result, IdentityStreams.Invitation(I)));
    }

    [Fact]
    public void Q8_the_first_link_stops_working_and_the_second_works()
    {
        var given = With(InviteMari(), LinkKeys.Issue(LinkKeys.K1), LinkKeys.Issue(LinkKeys.K2));

        given.When(LinkKeys.AcceptByLink(LinkKeys.K1)).ThenRefused(IdentityErrors.InvitationMismatch, "email");
        Assert.True(given.When(LinkKeys.AcceptByLink(LinkKeys.K2)).Executed.Succeeded);
    }

    // ---- Q9: refusals -----------------------------------------------------------------------------------------

    [Fact]
    public void Q9_a_link_for_an_unknown_invitation_is_refused() =>
        With().When(LinkKeys.Issue(LinkKeys.K1, invitation: NewId())).ThenRefused(IdentityErrors.InvitationNotFound, "invitationId");

    [Fact]
    public void Q9_a_link_for_an_accepted_or_cancelled_invitation_is_refused()
    {
        With(InviteMari(), AcceptMari()).When(LinkKeys.Issue(LinkKeys.K1)).ThenRefused(IdentityErrors.InvitationNotPending, "invitationId");
        With(InviteMari(), new CancelInvitation(NewId(), I)).When(LinkKeys.Issue(LinkKeys.K1)).ThenRefused(IdentityErrors.InvitationNotPending, "invitationId");
    }

    [Fact]
    public void Q9_a_link_after_the_last_day_is_refused_and_on_the_last_day_is_saved()
    {
        With(InviteMari()).When(LinkKeys.Issue(LinkKeys.K1, on: Nov13.AddDays(1))).ThenRefused(IdentityErrors.InvitationExpired, "issuedOn");
        With(InviteMari())
            .When(LinkKeys.Issue(LinkKeys.K1, on: Nov13))
            .ThenState(IdentityStreams.Invitation(I), MariInvitation() with { LinkKeyHash = LinkKeyHash(LinkKeys.K1) });
    }

    /// <summary>Hashes the server never makes: empty, short, long, or not base64url.</summary>
    private static readonly string[] Malformed =
    [
        "",
        "k1",
        new string('A', 42),
        new string('A', 44),
        new string('A', 42) + "+",
        new string('A', 42) + "=",
    ];

    public static TheoryData<string> MalformedHashes() => new(Malformed);

    /// <summary>The same without the empty text: on an invitation, a blank hash keeps meaning "no link" (slice-2 identity).</summary>
    public static TheoryData<string> MalformedInviteHashes() => new(Malformed.Where(h => h.Length > 0));

    [Theory]
    [MemberData(nameof(MalformedHashes))]
    public void Q9_a_link_with_a_hash_the_server_never_makes_is_refused(string hash) =>
        With(InviteMari())
            .When(new IssueInvitationLink(NewId(), I, hash, Nov10))
            .ThenRefused(IdentityErrors.InvalidLinkKeyHash, "linkKeyHash");

    [Theory]
    [MemberData(nameof(MalformedInviteHashes))]
    public void Q9_an_invitation_from_trusted_code_with_a_malformed_hash_is_refused_too(string hash) =>
        With().When(InviteMari(linkKeyHash: hash)).ThenRefused(IdentityErrors.InvalidLinkKeyHash, "linkKeyHash");

    [Fact]
    public void Q9_an_invitation_with_a_well_formed_hash_from_trusted_code_still_saves_it() =>
        With()
            .When(InviteMari(linkKeyHash: LinkKeyHash(LinkKeys.K1)))
            .ThenState(IdentityStreams.Invitation(I), MariInvitation() with { LinkKeyHash = LinkKeyHash(LinkKeys.K1) });

    [Fact]
    public void Q9_the_first_failure_is_reported_first()
    {
        var cancelled = With(InviteMari(), new CancelInvitation(NewId(), I)).When(new IssueInvitationLink(NewId(), I, "k1", Nov13.AddDays(1)));
        var expired = With(InviteMari()).When(new IssueInvitationLink(NewId(), I, "k1", Nov13.AddDays(1)));

        Assert.Equal(IdentityErrors.InvitationNotPending, cancelled.Executed.Errors[0].Code);
        Assert.Equal(IdentityErrors.InvitationExpired, expired.Executed.Errors[0].Code);
        Assert.Contains(expired.Executed.Errors, e => e.Code == IdentityErrors.InvalidLinkKeyHash);
    }

    // ---- Q10: the grant ceiling --------------------------------------------------------------------------------

    private static readonly Guid Admin = new("00000000-0000-4000-8000-00000000ad02");
    private static readonly Guid ForAdmin = new("00000000-0000-4000-8000-00000000a0a1");
    private static readonly Guid ForAccountant = new("00000000-0000-4000-8000-00000000a0a2");

    private static CommandContext As(Guid person, CommandContext? tenant = null) =>
        (tenant ?? Tenant) with { Actor = new Actor(person.ToString("D"), ActorKind.Person) };

    /// <summary>Mari (P) is Accountant for C1; <see cref="Admin"/> is Admin; two pending invitations, for [Admin] and for [Accountant for C1].</summary>
    private static InMemoryKernel WithMembersAndInvitations()
    {
        var kernel = new InMemoryKernel(new IdentityModule());
        var adminInvitation = NewId();
        Command[] setup =
        [
            .. RolesAndSets(),
            InviteMari(),
            AcceptMari(),
            InviteMari(invitation: adminInvitation, email: "admin@example.com", roles: [new RoleGrant("Admin")]),
            AcceptMari(invitation: adminInvitation, person: Admin, email: "admin@example.com", identity: new LinkedIdentity(EntraIssuer, "admin")),
            InviteMari(invitation: ForAdmin, email: "boss@example.com", roles: [new RoleGrant("Admin")]),
            InviteMari(invitation: ForAccountant, email: "helper@example.com", roles: [new RoleGrant("Accountant", [C1])]),
        ];
        foreach (var command in setup)
        {
            Assert.True(kernel.Execute(Tenant, CommandPlan.Of(command)).Succeeded, command.GetType().Name);
        }

        return kernel;
    }

    private static ExecutionResult Run(InMemoryKernel kernel, CommandContext context, Command command)
    {
        var plan = CommandPlan.Of(command);
        var simulated = kernel.Simulate(context, plan);
        var executed = kernel.Execute(context, plan);
        Assert.Equal(KernelJson.Canonical(simulated.Errors), KernelJson.Canonical(executed.Errors));
        Assert.Equal(simulated.Succeeded, executed.Succeeded);
        return executed;
    }

    [Fact]
    public void Q10_an_accountant_cannot_make_a_link_that_lets_anyone_in_as_admin()
    {
        var kernel = WithMembersAndInvitations();

        var refused = Run(kernel, As(P), LinkKeys.Issue(LinkKeys.K1, invitation: ForAdmin));

        Assert.Contains(refused.Errors, e => e.Code == IdentityErrors.GrantExceedsOwn && e.Field == "invitationId");
        Assert.Null(kernel.State<InvitationState>(IdentityStreams.Invitation(ForAdmin))?.LinkKeyHash);
    }

    [Fact]
    public void Q10_within_the_ceiling_a_link_is_saved_and_an_admin_may_link_any_invitation()
    {
        var kernel = WithMembersAndInvitations();

        Assert.True(Run(kernel, As(P), LinkKeys.Issue(LinkKeys.K1, invitation: ForAccountant)).Succeeded);
        Assert.True(Run(kernel, As(Admin), LinkKeys.Issue(LinkKeys.K2, invitation: ForAdmin)).Succeeded);
        Assert.Equal(LinkKeyHash(LinkKeys.K1), kernel.State<InvitationState>(IdentityStreams.Invitation(ForAccountant))?.LinkKeyHash);
        Assert.Equal(LinkKeyHash(LinkKeys.K2), kernel.State<InvitationState>(IdentityStreams.Invitation(ForAdmin))?.LinkKeyHash);
    }

    // ---- Q11: tenant isolation ----------------------------------------------------------------------------------

    [Fact]
    public void Q11_another_tenant_cannot_link_this_tenants_invitation()
    {
        var kernel = WithMembersAndInvitations();
        var otherTenant = Tenant with { Tenant = new TenantId(new Guid("00000000-0000-4000-8000-0000000000e4")) };
        var before = KernelJson.Canonical(kernel.State<InvitationState>(IdentityStreams.Invitation(ForAccountant)));
        var versions = kernel.RecordVersions.Count(v => v.Record == IdentityStreams.Invitation(ForAccountant));

        var refused = Run(kernel, otherTenant, LinkKeys.Issue(LinkKeys.K1, invitation: ForAccountant));

        Assert.Contains(refused.Errors, e => e.Code == IdentityErrors.InvitationNotFound && e.Field == "invitationId");
        Assert.Equal(before, KernelJson.Canonical(kernel.State<InvitationState>(IdentityStreams.Invitation(ForAccountant))));
        Assert.Equal(versions, kernel.RecordVersions.Count(v => v.Record == IdentityStreams.Invitation(ForAccountant)));
    }

    // ---- Q12, Q13: single use, and expiry --------------------------------------------------------------------------

    [Fact]
    public void Q12_a_used_link_lets_nobody_else_in_and_cannot_be_renewed()
    {
        var used = With(InviteMari(), LinkKeys.Issue(LinkKeys.K1), LinkKeys.AcceptByLink(LinkKeys.K1));

        used.When(LinkKeys.AcceptByLink(LinkKeys.K1, person: Q, identity: new LinkedIdentity(EntraIssuer, "someone-else")))
            .ThenRefused(IdentityErrors.InvitationNotPending, "invitationId");
        used.When(LinkKeys.Issue(LinkKeys.K2)).ThenRefused(IdentityErrors.InvitationNotPending, "invitationId");
    }

    [Fact]
    public void Q13_a_link_expires_with_its_invitation()
    {
        var linked = With(InviteMari(), LinkKeys.Issue(LinkKeys.K1));

        linked.When(LinkKeys.AcceptByLink(LinkKeys.K1, on: Nov13.AddDays(1))).ThenRefused(IdentityErrors.InvitationExpired, "acceptedOn");
        Assert.True(linked.When(LinkKeys.AcceptByLink(LinkKeys.K1, on: Nov13)).Executed.Succeeded);
    }
}
