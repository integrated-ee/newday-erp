using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Host.Tests.Identity.IdentityGivens;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// The identity module's commands (docs/specs/slice-2/identity.md, sections 1 to 4): permission sets, roles,
/// invitations, acceptance, roles of members and revocation, as pure handlers over versioned records. Every
/// scenario runs simulate and execute through the <see cref="Scenario"/> DSL, which fails when they disagree
/// or when a simulation writes anything (design rule 3). No database.
/// </summary>
public sealed class IdentityCommandTests
{
    // ---- 1. Permission sets and roles ---------------------------------------------------------------

    [Fact]
    public void I1_a_permission_set_is_a_versioned_record_of_its_command_patterns()
    {
        var result = Scenario.For(new IdentityModule()).As(Tenant)
            .When(new DefinePermissionSet(NewId(), "Bookkeeping", ["customer.*", "sales.*"]))
            .ThenState(IdentityStreams.PermissionSet("Bookkeeping"), new PermissionSetState("Bookkeeping", ["customer.*", "sales.*"]));

        Assert.Equal(1, Versions(result, IdentityStreams.PermissionSet("Bookkeeping")));
    }

    [Theory]
    [InlineData("Sales.*")]
    [InlineData("sales.")]
    [InlineData("")]
    [InlineData("sales.**")]
    public void I2_a_permission_set_with_an_invalid_command_pattern_is_refused_on_that_pattern(string bad) =>
        Scenario.For(new IdentityModule()).As(Tenant)
            .When(new DefinePermissionSet(NewId(), "Bookkeeping", ["sales.*", bad]))
            .ThenRefused(IdentityErrors.InvalidCommandPattern, "commands[1]");

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a/b")]
    public void I3_a_permission_set_or_role_needs_a_name_that_can_key_its_record(string name)
    {
        Scenario.For(new IdentityModule()).As(Tenant)
            .When(new DefinePermissionSet(NewId(), name, ["*"]))
            .ThenRefused(IdentityErrors.InvalidName, "name");
        With()
            .When(new DefineRole(NewId(), name, ["Everything"]))
            .ThenRefused(IdentityErrors.InvalidName, "name");
    }

    [Fact]
    public void I3_a_name_longer_than_100_characters_is_refused()
    {
        var name = new string('n', 101);
        Scenario.For(new IdentityModule()).As(Tenant)
            .When(new DefinePermissionSet(NewId(), name, ["*"]))
            .ThenRefused(IdentityErrors.InvalidName, "name");
        Scenario.For(new IdentityModule()).As(Tenant)
            .When(new DefinePermissionSet(NewId(), new string('n', 100), ["*"]))
            .ThenState(IdentityStreams.PermissionSet(new string('n', 100)), new PermissionSetState(new string('n', 100), ["*"]));
    }

    [Fact]
    public void I4_a_role_bundles_defined_permission_sets()
    {
        Scenario.For(new IdentityModule()).As(Tenant)
            .GivenExecuted(new DefinePermissionSet(NewId(), "Bookkeeping", ["customer.*", "sales.*"]))
            .When(new DefineRole(NewId(), "Accountant", ["Bookkeeping"]))
            .ThenState(IdentityStreams.Role("Accountant"), new RoleState("Accountant", ["Bookkeeping"]));
    }

    [Fact]
    public void I4_a_role_naming_an_undefined_permission_set_is_refused_on_that_set() =>
        Scenario.For(new IdentityModule()).As(Tenant)
            .GivenExecuted(new DefinePermissionSet(NewId(), "Bookkeeping", ["customer.*", "sales.*"]))
            .When(new DefineRole(NewId(), "Accountant", ["Bookkeeping", "Nope"]))
            .ThenRefused(IdentityErrors.UnknownPermissionSet, "permissionSets[1]");

    [Fact]
    public void I5_redefining_a_role_unchanged_saves_nothing_and_a_change_saves_version_2()
    {
        var unchanged = With().When(new DefineRole(NewId(), "Accountant", ["Bookkeeping"]));
        Assert.True(unchanged.Executed.Succeeded, "An unchanged definition is accepted");
        Assert.Empty(unchanged.Executed.Records);
        Assert.Equal(1, Versions(unchanged, IdentityStreams.Role("Accountant")));

        var changed = With()
            .When(new DefineRole(NewId(), "Accountant", ["Bookkeeping", "Everything"]))
            .ThenState(IdentityStreams.Role("Accountant"), new RoleState("Accountant", ["Bookkeeping", "Everything"]));
        Assert.Equal(2, Versions(changed, IdentityStreams.Role("Accountant")));
    }

    [Fact]
    public void I5_redefining_a_permission_set_saves_a_new_version_unless_unchanged()
    {
        var unchanged = With().When(new DefinePermissionSet(NewId(), "Bookkeeping", ["customer.*", "sales.*"]));
        Assert.Empty(unchanged.Executed.Records);

        var changed = With()
            .When(new DefinePermissionSet(NewId(), "Bookkeeping", ["customer.*"]))
            .ThenState(IdentityStreams.PermissionSet("Bookkeeping"), new PermissionSetState("Bookkeeping", ["customer.*"]));
        Assert.Equal(2, Versions(changed, IdentityStreams.PermissionSet("Bookkeeping")));
    }

    // ---- 2. Invitations ------------------------------------------------------------------------------

    [Fact]
    public void I6_an_invitation_is_pending_with_the_normalized_email_the_roles_and_the_expiry()
    {
        var result = With()
            .When(InviteMari())
            .ThenState(IdentityStreams.Invitation(I), MariInvitation());

        Assert.Equal(1, Versions(result, IdentityStreams.Invitation(I)));
        Assert.DoesNotContain(result.Kernel.RecordVersions, v => v.Record.Category == IdentityStreams.MembershipCategory);
    }

    [Theory]
    [InlineData("mari")]
    [InlineData("a@b@c.example")]
    [InlineData("mari maasikas@example.com")]
    [InlineData("a/b@example.com")]
    [InlineData("@example.com")]
    [InlineData("mari@")]
    [InlineData("")]
    [InlineData("   ")]
    public void I7_an_invalid_email_is_refused(string email) =>
        With().When(InviteMari(email: email)).ThenRefused(IdentityErrors.InvalidEmail, "email");

    [Fact]
    public void I8_an_invitation_with_an_undefined_role_is_refused_on_that_role() =>
        With().When(InviteMari(roles: [new RoleGrant("Accountant", [C1]), new RoleGrant("Nope")]))
            .ThenRefused(IdentityErrors.UnknownRole, "roles[1].role");

    [Fact]
    public void I8_an_invitation_naming_a_role_twice_is_refused() =>
        With().When(InviteMari(roles: [new RoleGrant("Admin"), new RoleGrant("Admin", [C1])]))
            .ThenRefused(IdentityErrors.DuplicateRole, "roles[1].role");

    [Fact]
    public void I8_an_empty_company_list_or_an_empty_company_id_is_refused_null_means_every_company()
    {
        With().When(InviteMari(roles: [new RoleGrant("Accountant", [])]))
            .ThenRefused(IdentityErrors.InvalidCompanies, "roles[0].companies");
        With().When(InviteMari(roles: [new RoleGrant("Accountant", [C1, Guid.Empty])]))
            .ThenRefused(IdentityErrors.InvalidCompanies, "roles[0].companies");
        With().When(InviteMari(roles: [new RoleGrant("Admin", null)]))
            .ThenState(IdentityStreams.Invitation(I), MariInvitation() with { Roles = [new RoleGrant("Admin", null)] });
    }

    [Fact]
    public void I8_an_invitation_with_no_roles_is_accepted_the_person_can_sign_in_and_do_nothing() =>
        With().When(InviteMari(roles: []))
            .ThenState(IdentityStreams.Invitation(I), MariInvitation() with { Roles = [] });

    [Fact]
    public void I9_an_invitation_needs_a_new_id()
    {
        With().When(InviteMari(invitation: Guid.Empty)).ThenRefused(IdentityErrors.InvitationIdRequired, "invitationId");
        With(InviteMari()).When(InviteMari(email: "someone.else@example.com")).ThenRefused(IdentityErrors.InvitationExists, "invitationId");
    }

    [Fact]
    public void I10_inviting_an_active_member_is_refused_with_assign_role_as_the_next_step()
    {
        var result = With(InviteMari(), AcceptMari())
            .When(InviteMari(invitation: NewId(), email: "MARI.MAASIKAS@example.com"))
            .ThenRefused(IdentityErrors.AlreadyMember, "email");

        var error = Assert.Single(result.Executed.Errors, e => e.Code == IdentityErrors.AlreadyMember);
        Assert.Equal("identity.assign-role", error.Suggestion?.Command);
    }

    [Fact]
    public void I11_inviting_an_email_again_cancels_the_older_pending_invitation()
    {
        var j = NewId();
        var result = With(InviteMari())
            .When(InviteMari(invitation: j, roles: [new RoleGrant("Admin")], displayName: null))
            .ThenState(IdentityStreams.Invitation(j), new InvitationState(j, MariEmail, null, Nov13, [new RoleGrant("Admin")], InvitationStatus.Pending, null))
            .ThenState(IdentityStreams.Invitation(I), MariInvitation(InvitationStatus.Cancelled));
        Assert.Equal(2, Versions(result, IdentityStreams.Invitation(I)));

        With(InviteMari(), InviteMari(invitation: j))
            .When(AcceptMari(invitation: I))
            .ThenRefused(IdentityErrors.InvitationNotPending, "invitationId");
    }

    [Fact]
    public void I12_a_pending_invitation_can_be_cancelled_once()
    {
        With(InviteMari())
            .When(new CancelInvitation(NewId(), I))
            .ThenState(IdentityStreams.Invitation(I), MariInvitation(InvitationStatus.Cancelled));
        With(InviteMari(), new CancelInvitation(NewId(), I))
            .When(new CancelInvitation(NewId(), I))
            .ThenRefused(IdentityErrors.InvitationNotPending, "invitationId");
        With()
            .When(new CancelInvitation(NewId(), NewId()))
            .ThenRefused(IdentityErrors.InvitationNotFound, "invitationId");
    }

    [Fact]
    public void I12_an_accepted_invitation_cannot_be_cancelled() =>
        With(InviteMari(), AcceptMari())
            .When(new CancelInvitation(NewId(), I))
            .ThenRefused(IdentityErrors.InvitationNotPending, "invitationId");

    // ---- 3. Accepting an invitation ------------------------------------------------------------------

    [Fact]
    public void I13_accepting_binds_the_invitation_to_the_identity_and_makes_an_active_member_with_its_roles()
    {
        var result = With(InviteMari())
            .When(AcceptMari())
            .ThenState(IdentityStreams.Invitation(I), MariInvitation(InvitationStatus.Accepted) with { PersonId = P, Identity = MariIdentity, AcceptedOn = Nov10 })
            .ThenState(IdentityStreams.Membership(P), new MembershipState(P, MariEmail, "Mari Maasikas", MemberStatus.Active, MariIdentity, [new RoleGrant("Accountant", [C1])], I));

        Assert.Equal(1, Versions(result, IdentityStreams.Membership(P)));
    }

    [Fact]
    public void I14_the_matching_email_must_be_verified()
    {
        With(InviteMari()).When(AcceptMari(verified: false)).ThenRefused(IdentityErrors.InvitationMismatch, "email");
        With(InviteMari()).When(AcceptMari(email: "mari@contoso.example")).ThenRefused(IdentityErrors.InvitationMismatch, "email");
    }

    [Fact]
    public void I14_a_refused_acceptance_changes_nothing()
    {
        var result = With(InviteMari()).When(AcceptMari(verified: false)).ThenRefused(IdentityErrors.InvitationMismatch, "email");

        Assert.Equal(1, Versions(result, IdentityStreams.Invitation(I)));
        Assert.Null(result.Kernel.State<MembershipState>(IdentityStreams.Membership(P)));
    }

    [Fact]
    public void I15_the_invite_link_key_accepts_whatever_email_the_provider_reports()
    {
        With(InviteMari(linkKeyHash: LinkKeyHash("k1")))
            .When(AcceptMari(email: "mm@personal.example", verified: false, linkKey: "k1"))
            .ThenState(IdentityStreams.Membership(P), new MembershipState(P, MariEmail, "Mari Maasikas", MemberStatus.Active, MariIdentity, [new RoleGrant("Accountant", [C1])], I));

        With(InviteMari(linkKeyHash: LinkKeyHash("k1")))
            .When(AcceptMari(email: "mm@personal.example", verified: false, linkKey: "k2"))
            .ThenRefused(IdentityErrors.InvitationMismatch, "email");
    }

    [Fact]
    public void I15_a_link_key_is_worth_nothing_for_an_invitation_without_a_link() =>
        With(InviteMari())
            .When(AcceptMari(email: "mm@personal.example", verified: false, linkKey: "k1"))
            .ThenRefused(IdentityErrors.InvitationMismatch, "email");

    [Fact]
    public void I16_an_invitation_can_be_accepted_up_to_and_including_its_expiry_day()
    {
        With(InviteMari()).When(AcceptMari(on: Nov13.AddDays(1))).ThenRefused(IdentityErrors.InvitationExpired, "acceptedOn");
        With(InviteMari()).When(AcceptMari(on: Nov13))
            .ThenState(IdentityStreams.Invitation(I), MariInvitation(InvitationStatus.Accepted) with { PersonId = P, Identity = MariIdentity, AcceptedOn = Nov13 });
    }

    [Fact]
    public void I17_only_a_pending_invitation_can_be_accepted()
    {
        var k = NewId();
        With(InviteMari(), AcceptMari())
            .When(AcceptMari(person: Q, identity: new LinkedIdentity(EntraIssuer, "another-oid")))
            .ThenRefused(IdentityErrors.InvitationNotPending, "invitationId");
        With(InviteMari(invitation: k), new CancelInvitation(NewId(), k))
            .When(AcceptMari(invitation: k))
            .ThenRefused(IdentityErrors.InvitationNotPending, "invitationId");
        With()
            .When(AcceptMari(invitation: NewId()))
            .ThenRefused(IdentityErrors.InvitationNotFound, "invitationId");
    }

    [Fact]
    public void I18_one_identity_belongs_to_one_person_in_the_tenant()
    {
        var l = NewId();
        var other = InviteMari(invitation: l, email: "other@example.com");

        With(InviteMari(), AcceptMari(), other)
            .When(AcceptMari(invitation: l, person: Q, email: "other@example.com"))
            .ThenRefused(IdentityErrors.IdentityLinked, "subject");
        With(InviteMari(), AcceptMari(), other)
            .When(AcceptMari(invitation: l, person: P, email: "other@example.com"))
            .ThenRefused(IdentityErrors.AlreadyMember, "personId");
    }

    [Fact]
    public void I18_a_person_keeps_the_identity_they_were_linked_with()
    {
        // [SCENARIO] P was revoked; a new invitation accepted as P with someone else's identity would hand P's
        // history (and the audit's "who") to another login.
        var m = NewId();
        With(InviteMari(), AcceptMari(), new RevokeMembership(NewId(), P), InviteMari(invitation: m))
            .When(AcceptMari(invitation: m, identity: new LinkedIdentity(EntraIssuer, "someone-elses-oid")))
            .ThenRefused(IdentityErrors.IdentityLinked, "subject");
    }

    [Fact]
    public void I19_a_revoked_person_who_accepts_a_new_invitation_is_active_again_with_only_its_roles()
    {
        var m = NewId();
        var result = With(InviteMari(), AcceptMari(), new RevokeMembership(NewId(), P), InviteMari(invitation: m, roles: [new RoleGrant("Admin")]))
            .When(AcceptMari(invitation: m))
            .ThenState(IdentityStreams.Membership(P), new MembershipState(P, MariEmail, "Mari Maasikas", MemberStatus.Active, MariIdentity, [new RoleGrant("Admin")], m));

        Assert.Equal(3, Versions(result, IdentityStreams.Membership(P)));
    }

    [Fact]
    public void I20_the_display_name_is_the_invitations_else_the_providers_else_the_email()
    {
        With(InviteMari(displayName: null))
            .When(AcceptMari(displayName: "Mari M"))
            .ThenState(IdentityStreams.Membership(P), new MembershipState(P, MariEmail, "Mari M", MemberStatus.Active, MariIdentity, [new RoleGrant("Accountant", [C1])], I));
        With(InviteMari(displayName: null))
            .When(AcceptMari(displayName: null))
            .ThenState(IdentityStreams.Membership(P), new MembershipState(P, MariEmail, MariEmail, MemberStatus.Active, MariIdentity, [new RoleGrant("Accountant", [C1])], I));
    }

    [Fact]
    public void I21_an_acceptance_needs_a_person_an_issuer_and_a_subject()
    {
        With(InviteMari()).When(AcceptMari(person: Guid.Empty)).ThenRefused(IdentityErrors.PersonIdRequired, "personId");
        With(InviteMari()).When(AcceptMari(identity: new LinkedIdentity("", MariOid))).ThenRefused(IdentityErrors.IdentityRequired, "issuer");
        With(InviteMari()).When(AcceptMari(identity: new LinkedIdentity(EntraIssuer, "  "))).ThenRefused(IdentityErrors.IdentityRequired, "subject");
    }

    // ---- 4. Roles of members and offboarding ----------------------------------------------------------

    [Fact]
    public void I22_assigning_a_role_adds_it_assigning_a_held_role_replaces_its_companies()
    {
        With(InviteMari(), AcceptMari())
            .When(new AssignRole(NewId(), P, "Admin"))
            .ThenState(IdentityStreams.Membership(P), new MembershipState(P, MariEmail, "Mari Maasikas", MemberStatus.Active, MariIdentity, [new RoleGrant("Accountant", [C1]), new RoleGrant("Admin")], I));

        var replaced = With(InviteMari(), AcceptMari(), new AssignRole(NewId(), P, "Admin"))
            .When(new AssignRole(NewId(), P, "Accountant", [C1, C2]))
            .ThenState(IdentityStreams.Membership(P), new MembershipState(P, MariEmail, "Mari Maasikas", MemberStatus.Active, MariIdentity, [new RoleGrant("Accountant", [C1, C2]), new RoleGrant("Admin")], I));
        Assert.Equal(3, Versions(replaced, IdentityStreams.Membership(P)));
    }

    [Fact]
    public void I22_assigning_a_role_exactly_as_held_saves_nothing()
    {
        var result = With(InviteMari(), AcceptMari()).When(new AssignRole(NewId(), P, "Accountant", [C1]));

        Assert.True(result.Executed.Succeeded, "An assignment that changes nothing is accepted");
        Assert.Empty(result.Executed.Records);
        Assert.Equal(1, Versions(result, IdentityStreams.Membership(P)));
    }

    [Fact]
    public void I23_a_role_goes_only_to_an_active_member_and_must_be_defined()
    {
        With(InviteMari(), AcceptMari()).When(new AssignRole(NewId(), P, "Nope")).ThenRefused(IdentityErrors.UnknownRole, "role");
        With(InviteMari(), AcceptMari()).When(new AssignRole(NewId(), Q, "Admin")).ThenRefused(IdentityErrors.NotAMember, "personId");
        With(InviteMari(), AcceptMari(), new RevokeMembership(NewId(), P)).When(new AssignRole(NewId(), P, "Admin")).ThenRefused(IdentityErrors.NotAMember, "personId");
        With(InviteMari(), AcceptMari()).When(new AssignRole(NewId(), P, "Admin", [])).ThenRefused(IdentityErrors.InvalidCompanies, "companies");
        With(InviteMari()).When(new AssignRole(NewId(), P, "Admin")).ThenRefused(IdentityErrors.NotAMember, "personId");
    }

    [Fact]
    public void I24_removing_a_role_takes_it_away_once()
    {
        With(InviteMari(), AcceptMari(), new AssignRole(NewId(), P, "Admin"))
            .When(new RemoveRole(NewId(), P, "Admin"))
            .ThenState(IdentityStreams.Membership(P), new MembershipState(P, MariEmail, "Mari Maasikas", MemberStatus.Active, MariIdentity, [new RoleGrant("Accountant", [C1])], I));
        With(InviteMari(), AcceptMari())
            .When(new RemoveRole(NewId(), P, "Admin"))
            .ThenRefused(IdentityErrors.RoleNotAssigned, "role");
        With(InviteMari(), AcceptMari(), new RevokeMembership(NewId(), P))
            .When(new RemoveRole(NewId(), P, "Accountant"))
            .ThenRefused(IdentityErrors.NotAMember, "personId");
    }

    [Fact]
    public void I25_revoking_ends_the_membership_and_keeps_the_roles_for_history()
    {
        var result = With(InviteMari(), AcceptMari())
            .When(new RevokeMembership(NewId(), P))
            .ThenState(IdentityStreams.Membership(P), new MembershipState(P, MariEmail, "Mari Maasikas", MemberStatus.Revoked, MariIdentity, [new RoleGrant("Accountant", [C1])], I));
        Assert.Equal(2, Versions(result, IdentityStreams.Membership(P)));

        With(InviteMari(), AcceptMari(), new RevokeMembership(NewId(), P))
            .When(new RevokeMembership(NewId(), P))
            .ThenRefused(IdentityErrors.NotAMember, "personId");
        With().When(new RevokeMembership(NewId(), Q)).ThenRefused(IdentityErrors.NotAMember, "personId");
    }

    [Fact]
    public void I25_a_revoked_email_can_be_invited_again()
    {
        var m = NewId();
        With(InviteMari(), AcceptMari(), new RevokeMembership(NewId(), P))
            .When(InviteMari(invitation: m))
            .ThenState(IdentityStreams.Invitation(m), MariInvitation() with { InvitationId = m });
    }

    [Fact]
    public void I28_the_kernels_generic_restore_cannot_set_an_identity_record_back()
    {
        // [SCENARIO] Restoring membership version 1 after a revocation would re-admit the person without an
        // invitation; identity changes go through identity commands only.
        With(InviteMari(), AcceptMari(), new RevokeMembership(NewId(), P))
            .When(new RestoreRecordVersion(NewId(), IdentityStreams.Membership(P).ToString(), 1))
            .ThenRefused(IdentityErrors.RestoreNotAllowed, "record");
        With(new DefineRole(NewId(), "Accountant", ["Bookkeeping", "Everything"]))
            .When(new RestoreRecordVersion(NewId(), IdentityStreams.Role("Accountant").ToString(), 1))
            .ThenRefused(IdentityErrors.RestoreNotAllowed, "record");
    }

    // ---- Kernel rules: idempotent retries -------------------------------------------------------------

    [Fact]
    public void A_retried_invitation_returns_the_stored_result_and_saves_nothing_new()
    {
        var kernel = new InMemoryKernel(new IdentityModule());
        foreach (var command in RolesAndSets())
        {
            Assert.True(kernel.Execute(Tenant, CommandPlan.Of(command)).Succeeded);
        }

        var invite = InviteMari();
        var first = kernel.Execute(Tenant, CommandPlan.Of(invite));
        var again = kernel.Execute(Tenant, CommandPlan.Of(invite));

        Assert.True(first.Committed && first.Succeeded, ResultTextOf(first));
        Assert.True(again.Duplicate, "The same command id again is a duplicate");
        Assert.Single(kernel.RecordVersions, v => v.Record == IdentityStreams.Invitation(I));
    }

    [Fact]
    public void The_identity_commands_are_tenant_level_and_carry_their_labels_in_both_languages()
    {
        var catalog = ModuleCatalog.Build([new IdentityModule()]);
        string[] expected =
        [
            "identity.accept-invitation", "identity.assign-role", "identity.cancel-invitation", "identity.define-permission-set",
            "identity.define-role", "identity.invite-person", "identity.issue-invitation-link", "identity.remove-role",
            "identity.revoke-membership",
        ];

        Assert.Equal(expected, catalog.Commands.Values.Where(n => n.StartsWith("identity.", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        Assert.All(expected, name => Assert.True(ScopeCatalog.Default.IsTenantLevel(name), $"{name} must be tenant-level"));
        Assert.All(expected, name => Assert.Equal(NewDayScopes.IdentityAdmin, ScopeCatalog.Default.ScopeFor(name)));

        var contracts = NewDay.Contracts.ContractSet.Generate(catalog);
        foreach (var name in expected)
        {
            var contract = contracts.FindCommand(name) ?? throw new InvalidOperationException($"{name} must have a generated contract");
            Assert.True(contract.Labels.ContainsKey("en") && contract.Labels.ContainsKey("et"), $"{name} needs an English and an Estonian label");
            Assert.All(
                contract.Fields.Where(f => f.Path != "commandId"),
                f => Assert.True(f.Labels.ContainsKey("et"), $"{name}: field {f.Path} needs an Estonian label"));
        }
    }

    private static string ResultTextOf(ExecutionResult result) => KernelJson.Canonical(result.Errors);
}
