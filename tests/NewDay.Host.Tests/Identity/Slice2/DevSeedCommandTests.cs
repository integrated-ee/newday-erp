using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host.Identity;
using NewDay.Kernel;
using Npgsql;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// #196, spec section 6: the dev seed issues identity commands instead of writing the identity tables, so the
/// dev users, roles and permission sets have records, history and audit like any other data, and a restart
/// is a duplicate. A Slice 1 database (rows written directly) upgrades in place. Needs Docker.
/// </summary>
public sealed class DevSeedCommandTests(Postgres postgres) : IClassFixture<Postgres>
{
    private static readonly TenantId Dev = new(DevTenant.TenantId);
    private static readonly LinkedIdentity AdminIdentity = new(DevTenant.DevIssuer, DevTenant.Admin);
    private static readonly LinkedIdentity AccountantIdentity = new(DevTenant.DevIssuer, DevTenant.Accountant);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IKernel KernelOf(IdentityTestHost host) => host.App.Services.GetRequiredService<IKernel>();

    private static async Task<T?> StateAsync<T>(IdentityTestHost host, StreamId record)
        where T : class =>
        (await Assert.IsAssignableFrom<IStateStore>(KernelOf(host)).GetStateAsync(Dev, record, Ct))?.State as T;

    private static async Task<IReadOnlyList<StoredRecordVersion>> VersionsAsync(IdentityTestHost host, StreamId record) =>
        await Assert.IsAssignableFrom<IKernelHistory>(KernelOf(host)).ReadRecordVersionsAsync(Dev, record, Ct);

    /// <summary>
    /// The services stream's commands the dev Accountant gets, one by one (spec services J62: every resource, project
    /// and entry command, but not calendar.* or project.set-posting-setup, which are setup.admin commands and stay with
    /// the admin; a project.* wildcard would overlap project.set-posting-setup and give the accountant's token setup.admin).
    /// Declared before <see cref="Bookkeeping"/>, which spreads it.
    /// </summary>
    private static readonly string[] Services =
    [
        "resource.create", "resource.update", "resource.set-price",
        "project.create", "project.update", "project.complete-milestone",
        "project.invoice-time-and-expenses", "project.invoice-billing-plan", "project.post-wip",
        "project-entry.record-time", "project-entry.record-expense", "project-entry.approve", "project-entry.reject", "project-entry.reverse",
    ];

    /// <summary>
    /// The bank commands the dev Accountant gets (spec slice-4/internal-commands IC10, #288): statements, entries and
    /// payment files, all payment.post; bank-account.* stays setup.admin. Declared before <see cref="Bookkeeping"/>.
    /// </summary>
    private static readonly string[] Bank = ["bank-statement.*", "bank-entry.*", "payment-file.*"];

    /// <summary>
    /// Spec inbox-hand-on IN105: the pending bank imports a person confirms or rejects (payment.post, after <see cref="Bank"/>).
    /// Declared before <see cref="Bookkeeping"/>, which spreads it.
    /// </summary>
    private static readonly string[] BankImports = ["bank-import.confirm", "bank-import.reject"];

    /// <summary>
    /// The e-invoicing commands the dev Accountant gets, one by one (IC10): e-invoice.* would also cover e-invoice.set-up
    /// (setup.admin) and the internal record commands. Spec ui-permissions U91 (#346, #310): then e-invoice.accept-duplicate.
    /// Declared before <see cref="Bookkeeping"/>.
    /// </summary>
    private static readonly string[] EInvoicing =
    [
        "e-invoice.send", "e-invoice.assign-vendor", "e-invoice.propose-purchase-invoice", "e-invoice.discard-inbound", "e-invoice.reopen-inbound",
        "e-invoice.accept-duplicate",
    ];

    /// <summary>The dev seed's Bookkeeping patterns: those since the purchases, CRM, payments and month-end streams, then <see cref="Services"/>, <c>contract.*</c> (spec contracts C38), <c>email.send</c>, <c>reporting.read</c>, <see cref="Bank"/>, <see cref="BankImports"/>, <see cref="EInvoicing"/>, the approval commands (spec policy-engine decision 13), <c>documents.preview</c> (spec mcp-parity M1, #632) and <c>cost.adjust</c> (#481).</summary>
    private static readonly string[] Bookkeeping =
    [
        "customer.*", "sales.*", "vendor.*", "purchase.*", "contact.*", "crm.*", "payment.*", "settlement.*", "journal.*", "revaluation.*",
        .. Services,
        "contract.*",

        // Spec email E46: sending documents by email.
        "email.send",

        "reporting.read",

        .. Bank,
        .. BankImports,
        .. EInvoicing,


        // Spec policy-engine decision 13: every person role approves, rejects and dismisses notices (approval.decide).
        "approval.approve", "approval.reject", "notice.dismiss",

        // Spec sales-assistant (#582), "Changes to other specs": crm.manage and the follow-up feedback commands.
        "sales-account.*", "follow-up.record", "follow-up.manage-all", "follow-up.complete", "follow-up.snooze", "follow-up.dismiss", "follow-up.reopen", "follow-up.preview",

        // Spec mcp-parity M1 (Villem, #632, option a): the accountant previews a posted document; the exact name, so
        // Bookkeeping gains documents.write only through it. Right before cost.adjust, as the seed places it.
        "documents.preview",

        // #481 (Villem, 4 Dec 2026): cost adjustment is accounting work (value only), so the accountant clears the
        // cost.pending close blocker herself; an exact name, and last, so an upgraded database (I49) has the same order.
        "cost.adjust",
    ];

    private static StreamId[] SeededRecords() =>
    [
        IdentityStreams.PermissionSet("Everything"),
        IdentityStreams.PermissionSet("Bookkeeping"),
        IdentityStreams.Role("Admin"),
        IdentityStreams.Role("Accountant"),
        IdentityStreams.Membership(DevTenant.AdminPersonId),
        IdentityStreams.Membership(DevTenant.AccountantPersonId),
    ];

    [Fact]
    public async Task I32_the_dev_seed_creates_roles_sets_and_members_through_identity_commands_as_the_seed()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);

        Assert.Equal(KernelJson.Canonical(new PermissionSetState("Everything", ["*"])), KernelJson.Canonical(await StateAsync<PermissionSetState>(host, IdentityStreams.PermissionSet("Everything"))));
        Assert.Equal(KernelJson.Canonical(new PermissionSetState("Bookkeeping", Bookkeeping)), KernelJson.Canonical(await StateAsync<PermissionSetState>(host, IdentityStreams.PermissionSet("Bookkeeping"))));
        Assert.Equal(KernelJson.Canonical(new RoleState("Admin", ["Everything"])), KernelJson.Canonical(await StateAsync<RoleState>(host, IdentityStreams.Role("Admin"))));
        Assert.Equal(KernelJson.Canonical(new RoleState("Accountant", ["Bookkeeping"])), KernelJson.Canonical(await StateAsync<RoleState>(host, IdentityStreams.Role("Accountant"))));

        var admin = await StateAsync<MembershipState>(host, IdentityStreams.Membership(DevTenant.AdminPersonId)) ?? throw new InvalidOperationException("admin@dev must have a membership record");
        Assert.Equal(
            KernelJson.Canonical(new MembershipState(DevTenant.AdminPersonId, DevTenant.Admin, "Dev Admin", MemberStatus.Active, AdminIdentity, [new RoleGrant("Admin")], admin.InvitationId)),
            KernelJson.Canonical(admin));
        var accountant = await StateAsync<MembershipState>(host, IdentityStreams.Membership(DevTenant.AccountantPersonId)) ?? throw new InvalidOperationException("accountant@dev must have a membership record");
        Assert.Equal(
            KernelJson.Canonical(new MembershipState(DevTenant.AccountantPersonId, DevTenant.Accountant, "Dev Accountant", MemberStatus.Active, AccountantIdentity, [new RoleGrant("Accountant", [DevTenant.DemoCompanyId])], accountant.InvitationId)),
            KernelJson.Canonical(accountant));
        Assert.NotEqual(admin.InvitationId, accountant.InvitationId);
        Assert.Equal(InvitationStatus.Accepted, (await StateAsync<InvitationState>(host, IdentityStreams.Invitation(admin.InvitationId)))?.Status);

        // Every seeded record was saved by a command of the system actor "seed", and the memberships by acceptances.
        var history = Assert.IsAssignableFrom<IKernelHistory>(KernelOf(host));
        foreach (var record in SeededRecords())
        {
            var versions = await VersionsAsync(host, record);
            var audit = await history.FindAuditAsync(Dev, [.. versions.Select(v => v.CommandId)], Ct);
            Assert.NotEmpty(audit);
            Assert.All(audit, a => Assert.Equal(new Actor("seed", ActorKind.System), a.Actor));
            Assert.All(audit, a => Assert.StartsWith("identity.", a.CommandName, StringComparison.Ordinal));
        }

        var adminAudit = await history.FindAuditAsync(Dev, [(await VersionsAsync(host, IdentityStreams.Membership(DevTenant.AdminPersonId)))[0].CommandId], Ct);
        Assert.Equal("identity.accept-invitation", Assert.Single(adminAudit).CommandName);
    }

    [Fact]
    public async Task I32_the_dev_users_still_sign_in_as_in_Slice_1_and_the_tables_match_the_records()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);

        var admin = await host.SignInWebAsync(DevTenant.Admin, "openid setup.admin identity.admin");
        var accountant = await host.SignInWebAsync(DevTenant.Accountant, "openid customer.write sales.post");
        var adminMe = await host.MeAsync(admin.RequireAccessToken());
        var accountantMe = await host.MeAsync(accountant.RequireAccessToken());

        Assert.Equal(DevTenant.AdminPersonId.ToString("D"), adminMe.Subject);
        Assert.True(adminMe.AllCompanies);
        Assert.Contains(NewDayScopes.IdentityAdmin, admin.Scopes);
        Assert.Equal(DevTenant.AccountantPersonId.ToString("D"), accountantMe.Subject);
        Assert.Equal([DevTenant.DemoCompanyId], accountantMe.Companies);

        // Spec services J62: the dev Accountant reaches the services stream's five scopes.
        var services = await host.SignInWebAsync(DevTenant.Accountant, "openid resource.write project.write project.post time.write time.approve");
        Assert.Equal(
            [NewDayScopes.ProjectPost, NewDayScopes.ProjectWrite, NewDayScopes.ResourceWrite, NewDayScopes.TimeApprove, NewDayScopes.TimeWrite],
            services.Scopes.Where(s => s.Contains('.', StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray());

        await using var scope = host.App.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        Assert.Equal(2, await db.Memberships.CountAsync(m => m.TenantId == DevTenant.TenantId, Ct));
        Assert.Equal(2, await db.Persons.CountAsync(p => p.Issuer == DevTenant.DevIssuer, Ct));
    }

    [Fact]
    public async Task I33_a_restart_saves_no_new_versions()
    {
        var database = await postgres.CreateDatabaseAsync();
        var before = new Dictionary<StreamId, int>();
        await using (var first = await IdentityTestHost.StartOnDatabaseAsync(database))
        {
            foreach (var record in SeededRecords())
            {
                before[record] = (await VersionsAsync(first, record)).Count;
            }
        }

        await using var second = await IdentityTestHost.StartOnDatabaseAsync(database);
        foreach (var record in SeededRecords())
        {
            Assert.True(before[record] >= 1, $"{record} must have been seeded");
            Assert.Equal(before[record], (await VersionsAsync(second, record)).Count);
        }

        await using var scope = second.App.Services.CreateAsyncScope();
        Assert.Equal(2, await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Memberships.CountAsync(m => m.TenantId == DevTenant.TenantId, Ct));
    }

    [Fact]
    public async Task I49_a_restart_adds_the_seeded_patterns_a_permission_set_lacks_and_removes_none()
    {
        // [SCENARIO] A dev database seeded before the purchases, CRM and payments streams, and changed by an admin
        // since: Bookkeeping lacks the newer patterns and has one the seed never had.
        var database = await postgres.CreateDatabaseAsync();
        var record = IdentityStreams.PermissionSet("Bookkeeping");
        int before;
        await using (var first = await IdentityTestHost.StartOnDatabaseAsync(database))
        {
            var context = new CommandContext(Dev, new CompanyId(Guid.Empty), new Actor("test-admin", ActorKind.System));
            var changed = await KernelOf(first).ExecuteAsync(context, new DefinePermissionSet(Guid.NewGuid(), "Bookkeeping", ["customer.*", "sales.*", "tax.*"]), Ct);
            Assert.True(changed.Committed && changed.Succeeded, $"Test setup must redefine Bookkeeping; got {KernelJson.Canonical(changed.Errors)}");
            before = (await VersionsAsync(first, record)).Count;
        }

        await using (var second = await IdentityTestHost.StartOnDatabaseAsync(database))
        {
            Assert.Equal(
                KernelJson.Canonical(new PermissionSetState("Bookkeeping", ["customer.*", "sales.*", "tax.*", "vendor.*", "purchase.*", "contact.*", "crm.*", "payment.*", "settlement.*", "journal.*", "revaluation.*", .. Services, "contract.*", "email.send", "reporting.read", .. Bank, .. BankImports, .. EInvoicing, "approval.approve", "approval.reject", "notice.dismiss", "sales-account.*", "follow-up.record", "follow-up.manage-all", "follow-up.complete", "follow-up.snooze", "follow-up.dismiss", "follow-up.reopen", "follow-up.preview" /* spec sales-assistant, #582 */, "documents.preview" /* spec mcp-parity M1, #632 */, "cost.adjust"])),
                KernelJson.Canonical(await StateAsync<PermissionSetState>(second, record)));
            var versions = await VersionsAsync(second, record);
            Assert.Equal(before + 1, versions.Count);
            var audit = Assert.Single(await Assert.IsAssignableFrom<IKernelHistory>(KernelOf(second)).FindAuditAsync(Dev, [versions[^1].CommandId], Ct));
            Assert.Equal(new Actor("seed", ActorKind.System), audit.Actor);
            Assert.Equal("identity.define-permission-set", audit.CommandName);

            // The accountant's token now reaches the newer scopes.
            var accountant = await second.SignInWebAsync(DevTenant.Accountant, "openid vendor.write purchase.post crm.write payment.post e-invoice.send e-invoice.inbound");
            Assert.Equal(
                [NewDayScopes.CrmWrite, NewDayScopes.EInvoiceInbound, NewDayScopes.EInvoiceSend, NewDayScopes.PaymentPost, NewDayScopes.PurchasePost, NewDayScopes.VendorWrite],
                accountant.Scopes.Where(s => s.Contains('.', StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray());
        }

        await using var third = await IdentityTestHost.StartOnDatabaseAsync(database);
        Assert.Equal(before + 1, (await VersionsAsync(third, record)).Count);
    }

    [Fact]
    public async Task I34_a_Slice_1_database_with_directly_seeded_rows_upgrades_and_keeps_the_dev_users()
    {
        // [SCENARIO] Dev Azure has a Slice 1 identity store: its tables exist (so nothing is created at startup)
        // and its dev users were written straight into them. This version must start on it, keep the person ids
        // (tokens, audit and agents refer to them), and not duplicate a membership.
        var database = await postgres.CreateDatabaseAsync();
        await using (var connection = new NpgsqlConnection(database))
        {
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(Slice1IdentityStore.Schema + "\n" + Slice1IdentityStore.DevSeedRows, connection);
            await command.ExecuteNonQueryAsync(Ct);
        }

        await using var host = await IdentityTestHost.StartOnDatabaseAsync(database);

        var admin = await host.SignInWebAsync(DevTenant.Admin, "openid identity.admin");
        Assert.Equal(DevTenant.AdminPersonId.ToString("D"), (await host.MeAsync(admin.RequireAccessToken())).Subject);
        var accountant = await host.SignInWebAsync(DevTenant.Accountant, "openid customer.write");
        Assert.Equal([DevTenant.DemoCompanyId], (await host.MeAsync(accountant.RequireAccessToken())).Companies);

        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            Assert.Equal(1, await db.Memberships.CountAsync(m => m.TenantId == DevTenant.TenantId && m.PersonId == DevTenant.AdminPersonId, Ct));
            Assert.Equal(1, await db.Memberships.CountAsync(m => m.TenantId == DevTenant.TenantId && m.PersonId == DevTenant.AccountantPersonId, Ct));
            Assert.Equal(2, await db.Persons.CountAsync(p => p.Issuer == DevTenant.DevIssuer, Ct));
        }

        Assert.Equal(MemberStatus.Active, (await StateAsync<MembershipState>(host, IdentityStreams.Membership(DevTenant.AdminPersonId)))?.Status);
        Assert.Equal(MemberStatus.Active, (await StateAsync<MembershipState>(host, IdentityStreams.Membership(DevTenant.AccountantPersonId)))?.Status);
        // The Slice 1 rows had Bookkeeping [customer.*, sales.*]; the record has the seed's current patterns.
        Assert.Equal(KernelJson.Canonical(new PermissionSetState("Bookkeeping", Bookkeeping)), KernelJson.Canonical(await StateAsync<PermissionSetState>(host, IdentityStreams.PermissionSet("Bookkeeping"))));

        // And the slice's own flows work on the upgraded store: an admin revokes the accountant.
        await ExecuteRevokeAsync(host, admin.RequireAccessToken(), DevTenant.AccountantPersonId);
        using var me = await host.GetAsync(IdentityPaths.Me, accountant.RequireAccessToken());
        Assert.Equal(AccessErrorCodes.NoMembership, (await IdentityTestHost.ReadErrorAsync(me, System.Net.HttpStatusCode.Forbidden)).Code);
    }

    private static async Task ExecuteRevokeAsync(IdentityTestHost host, string token, Guid person)
    {
        var body = new System.Text.Json.Nodes.JsonObject { ["commandId"] = Guid.NewGuid(), ["personId"] = person };
        using var response = await host.PostCommandAsync("/commands/identity.revoke-membership", token, body: body.ToJsonString());
        var text = await response.Content.ReadAsStringAsync(Ct);
        IdentityTestHost.ExpectStatus(response.StatusCode, System.Net.HttpStatusCode.OK, $"identity.revoke-membership must execute; got {response.StatusCode}: {text}");
    }
}
